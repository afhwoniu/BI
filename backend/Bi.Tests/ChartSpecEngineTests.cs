using System.Text.Json;
using Bi.Application.Charts;
using Bi.Application.Sql;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// ChartSpec v2 解析/迁移 与 查询引擎 SQL 生成、结果整形的用例
/// </summary>
public class ChartSpecAndEngineTests
{
    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
        { "科室", "月份", "费用", "医生", "就诊日期", "就诊月份" };

    private static ChartSpecV2 NewSpec(Action<ChartSpecV2>? setup = null)
    {
        var spec = new ChartSpecV2();
        setup?.Invoke(spec);
        return spec;
    }

    // ---------- v1 → v2 迁移 ----------

    [Fact]
    public void Parse_Should_Migrate_V1_Config()
    {
        var v1 = """
        {
          "dimensions": [{"field":"科室","alias":"科室名"}],
          "measures": [{"field":"费用","alias":"总费用","aggType":"sum"}],
          "preFilters": [{"field":"月份","operator":"=","value":"2026-01","enabled":true}],
          "compare": {"yoyEnabled":true,"momEnabled":false,"dateField":"就诊日期","dateGranularity":"month"},
          "title": "门诊费用"
        }
        """;
        var spec = ChartSpecV2Parser.Parse(v1);

        Assert.Equal(2, spec.Version);
        Assert.Equal("门诊费用", spec.Title);
        Assert.Single(spec.Dimensions);
        Assert.Equal("科室", spec.Dimensions[0].Field);
        Assert.Single(spec.Measures);
        Assert.Equal("sum", spec.Measures[0].Agg);
        Assert.Single(spec.Filters);
        Assert.NotNull(spec.Compare);
        Assert.True(spec.Compare!.YoyEnabled);
        Assert.Equal("就诊日期", spec.Compare.DateField);
    }

    [Fact]
    public void Parse_Should_Read_V2_Config()
    {
        var specIn = NewSpec(s =>
        {
            s.Title = "t";
            s.Dimensions.Add(new ChartSpecDimension { Field = "月份", Alias = "月" });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用", Alias = "金额", Agg = "sum" });
            s.TopN = new ChartSpecTopN { Enabled = true, Count = 5, ShowOther = true };
        });
        var json = ChartSpecV2Parser.Serialize(specIn);
        var spec = ChartSpecV2Parser.Parse(json);

        Assert.Equal(2, spec.Version);
        Assert.NotNull(spec.TopN);
        Assert.True(spec.TopN!.Enabled);
        Assert.Equal(5, spec.TopN.Count);
        Assert.Single(spec.Measures);
    }

    [Fact]
    public void Parse_Should_Tolerate_Invalid_Json()
    {
        var spec = ChartSpecV2Parser.Parse("{not valid json");
        Assert.Empty(spec.Dimensions);
        Assert.Empty(spec.Measures);
    }

    // ---------- 引擎：基础 SQL ----------

    [Fact]
    public void Build_Should_Produce_GroupBy_With_Measure()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "月份" });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用", Alias = "金额", Agg = "sum" });
        });

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT * FROM fact", "mysql", null, Allowed);

        // 无粒度时维度直接输出列（col AS col 保持输出列名稳定）
        Assert.StartsWith("SELECT 月份 AS 月份, SUM(费用) AS 金额", plan.MainSql);
        Assert.Contains("GROUP BY 月份", plan.MainSql);
        Assert.Contains("FROM (SELECT * FROM fact) AS t", plan.MainSql);
    }

    [Fact]
    public void Build_Should_Not_Truncate_When_No_Granularity()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "科室" });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用" });
        });

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", null, Allowed);

        Assert.StartsWith("SELECT 科室 AS 科室, SUM(费用) AS 费用 FROM", plan.MainSql);
        Assert.DoesNotContain("DATE_FORMAT", plan.MainSql);
    }

    // ---------- 日期粒度 ----------

    [Theory]
    [InlineData("mysql", "month", "DATE_FORMAT(就诊日期, '%Y-%m')")]
    [InlineData("mysql", "year", "DATE_FORMAT(就诊日期, '%Y')")]
    [InlineData("mysql", "day", "DATE_FORMAT(就诊日期, '%Y-%m-%d')")]
    [InlineData("mysql", "quarter", "QUARTER")]
    [InlineData("postgres", "month", "to_char(就诊日期, 'YYYY-MM')")]
    [InlineData("sqlserver", "month", "FORMAT(就诊日期, 'yyyy-MM')")]
    [InlineData("sqlserver", "day", "FORMAT(就诊日期, 'yyyy-MM-dd')")]
    public void Build_Should_Apply_Granularity_By_Dialect(string dbType, string grain, string expected)
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "就诊日期", Granularity = grain });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用" });
        });

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", dbType, null, Allowed);

        Assert.Contains(expected, plan.MainSql);
        Assert.Contains("GROUP BY", plan.MainSql);
    }

    // ---------- 聚合 ----------

    [Fact]
    public void Build_Should_Support_Count_Distinct()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "科室" });
            s.Measures.Add(new ChartSpecMeasure { Field = "医生", Alias = "医生数", Agg = "count_distinct" });
        });

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", null, Allowed);

        Assert.Contains("COUNT(DISTINCT 医生) AS 医生数", plan.MainSql);
    }

    [Fact]
    public void Build_Should_Count_Star()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "科室" });
            s.Measures.Add(new ChartSpecMeasure { Field = "*", Alias = "人次", Agg = "count" });
        });

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", null, Allowed);

        Assert.Contains("COUNT(*) AS 人次", plan.MainSql);
    }

    // ---------- 筛选 ----------

    [Fact]
    public void Build_Should_Parameterize_Filters()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "月份" });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用" });
            s.Filters.Add(new ChartSpecFilter { Field = "科室", Operator = "=", Value = "内科" });
        });
        var external = new List<ChartFilterSpec>
        {
            new() { Field = "医生", Operator = "like", Value = "王" }
        };

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", external, Allowed);

        Assert.Contains("科室 = @p0", plan.MainSql);
        Assert.Contains("医生 LIKE @p1", plan.MainSql);
        Assert.Equal("内科", plan.Parameters[0].Value);
        Assert.Equal("%王%", plan.Parameters[1].Value);
    }

    [Fact]
    public void Build_Should_Skip_Filter_With_Unknown_Field()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "月份" });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用" });
            s.Filters.Add(new ChartSpecFilter { Field = "_drill_dim_", Operator = "=", Value = "x" });
        });

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", null, Allowed);

        Assert.DoesNotContain("WHERE", plan.MainSql);
        Assert.NotEmpty(plan.Skipped);
    }

    // ---------- 排序与 TOP N ----------

    [Fact]
    public void Build_Should_Apply_TopN_Limit_Mysql()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "科室" });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用" });
            s.Sort = new ChartSpecSort { Field = "", Dir = "desc" };
            s.TopN = new ChartSpecTopN { Enabled = true, Count = 10, ShowOther = true };
        });

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", null, Allowed);

        Assert.Contains("ORDER BY 2 DESC LIMIT 10", plan.MainSql);
        Assert.NotNull(plan.OtherSql);
        Assert.Contains("'其他' AS 科室", plan.OtherSql!);
        Assert.Contains("LIMIT 10, 18446744073709551615", plan.OtherSql);
        Assert.True(plan.NeedOtherWhenFull);
    }

    [Fact]
    public void Build_Should_Apply_TopN_SqlServer()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "科室" });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用" });
            s.TopN = new ChartSpecTopN { Enabled = true, Count = 5, ShowOther = false };
        });

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "sqlserver", null, Allowed);

        Assert.Contains("SELECT TOP 5 * FROM", plan.MainSql);
        Assert.Null(plan.OtherSql); // ShowOther=false
    }

    [Fact]
    public void Build_Should_Offset_Other_For_Postgres()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "科室" });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用" });
            s.TopN = new ChartSpecTopN { Enabled = true, Count = 10, ShowOther = true };
        });

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "postgres", null, Allowed);

        Assert.Contains("ORDER BY 2 DESC LIMIT 10", plan.MainSql);
        Assert.Contains("OFFSET 10", plan.OtherSql);
    }

    [Fact]
    public void Build_Should_Disable_Other_When_Series_Split()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "月份" });
            s.SeriesDimension = new ChartSpecDimension { Field = "科室" };
            s.Measures.Add(new ChartSpecMeasure { Field = "费用" });
            s.TopN = new ChartSpecTopN { Enabled = true, Count = 10, ShowOther = true };
        });

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", null, Allowed);

        Assert.True(plan.HasSeriesSplit);
        Assert.Null(plan.OtherSql);
        Assert.Contains("GROUP BY 月份, 科室", plan.MainSql);
        Assert.NotEmpty(plan.Skipped); // 提示 TOP N 不做其他合并
    }

    // ---------- 系列拆分 ----------

    [Fact]
    public void Build_Should_Group_By_Series_Dimension()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "月份" });
            s.SeriesDimension = new ChartSpecDimension { Field = "科室" };
            s.Measures.Add(new ChartSpecMeasure { Field = "费用" });
        });

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "postgres", null, Allowed);

        Assert.True(plan.HasSeriesSplit);
        Assert.Contains("AS 月份", plan.MainSql);
        Assert.Contains("AS 科室", plan.MainSql);
        Assert.Contains("GROUP BY 月份, 科室", plan.MainSql);
    }

    // ---------- 白名单 ----------

    [Fact]
    public void Build_Should_Ignore_Unknown_Dimension_And_Degenerate()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "不存在的列" });
            s.Measures.Add(new ChartSpecMeasure { Field = "也不存在" });
        });

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", null, Allowed);

        Assert.Contains("LIMIT 1000", plan.MainSql); // 退化为预览
        Assert.NotEmpty(plan.Skipped);
    }

    // ---------- KPI 条件聚合 ----------

    [Fact]
    public void Build_Should_Generate_Kpi_Compare_With_Date_Range()
    {
        var spec = NewSpec(s =>
        {
            s.Measures.Add(new ChartSpecMeasure { Field = "费用", Alias = "总费用", Agg = "sum" });
            s.Compare = new ChartSpecCompare
            {
                YoyEnabled = true,
                MomEnabled = true,
                DateField = "就诊日期",
                Granularity = "month"
            };
        });
        var external = new List<ChartFilterSpec>
        {
            new() { Field = "就诊日期", Operator = "between", Value = JsonSerializer.SerializeToElement(new[] { "2026-01-01", "2026-01-31" }) }
        };

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", external, Allowed);

        Assert.NotNull(plan.KpiCompareSql);
        Assert.Contains("SUM(CASE WHEN 就诊日期 >= @ks", plan.KpiCompareSql);
        Assert.Contains("AS cur, SUM(CASE WHEN", plan.KpiCompareSql);
        Assert.Contains("AS prev", plan.KpiCompareSql);
        Assert.Contains("AS yoy", plan.KpiCompareSql);
        // 期间筛选（与日期字段同名）不进 WHERE/参数，仅作区间切分依据：参数 = 6 个区间值
        Assert.Equal(6, plan.KpiCompareParameters!.Count);
        Assert.DoesNotContain("WHERE", plan.KpiCompareSql);
    }

    [Fact]
    public void Build_Should_Keep_NonDate_Filters_In_Kpi_Compare()
    {
        var spec = NewSpec(s =>
        {
            s.Measures.Add(new ChartSpecMeasure { Field = "费用", Alias = "总费用", Agg = "sum" });
            s.Compare = new ChartSpecCompare
            {
                YoyEnabled = true,
                MomEnabled = true,
                DateField = "就诊日期",
                Granularity = "month"
            };
        });
        var external = new List<ChartFilterSpec>
        {
            new() { Field = "就诊日期", Operator = "between", Value = JsonSerializer.SerializeToElement(new[] { "2026-01-01", "2026-01-31" }) },
            new() { Field = "科室", Operator = "=", Value = "内科" }
        };

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", external, Allowed);

        // 非日期筛选（科室）必须生效于 KPI 的三个区间
        Assert.NotNull(plan.KpiCompareSql);
        Assert.Contains("WHERE 科室 = @p0", plan.KpiCompareSql);
        Assert.Contains("内科", plan.KpiCompareParameters!.Select(x => x.Value).Cast<string>());
        Assert.Equal(7, plan.KpiCompareParameters!.Count); // 科室 1 个 + 区间 6 个
    }

    [Fact]
    public void Build_Should_Shift_Date_Params_For_Trend_Compare()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "就诊月份" });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用", Alias = "金额", Agg = "sum" });
            s.Compare = new ChartSpecCompare { YoyEnabled = true, DateField = "就诊日期", Granularity = "month" };
        });
        var external = new List<ChartFilterSpec>
        {
            new() { Field = "就诊日期", Operator = "between", Value = JsonSerializer.SerializeToElement(new[] { "2026-01-01", "2026-01-31" }) }
        };

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", external, Allowed);

        // 趋势场景：日期范围进 WHERE，参数名被记录，可整体平移到去年同期再查
        Assert.NotNull(plan.DateRange);
        Assert.NotNull(plan.DateRange!.StartParam);
        Assert.NotNull(plan.DateRange.EndParam);

        var shifted = ChartQueryEngine.BuildShiftedQuery(plan, plan.DateRange, yearShift: -1, dayShift: 0);
        Assert.NotNull(shifted);
        Assert.Equal(plan.MainSql, shifted!.Value.Sql); // SQL 不变，仅参数平移
        var p = shifted.Value.Params.ToDictionary(x => x.Name, x => x.Value);
        Assert.Contains(p.Values, v => v is DateTime d && d.Year == 2025); // 平移到 2025
    }

    [Fact]
    public void Build_Should_Not_Generate_Kpi_Compare_Without_Date_Range()
    {
        var spec = NewSpec(s =>
        {
            s.Measures.Add(new ChartSpecMeasure { Field = "费用", Agg = "sum" });
            s.Compare = new ChartSpecCompare { YoyEnabled = true, DateField = "就诊日期" };
        });

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", null, Allowed);

        Assert.Null(plan.KpiCompareSql); // 无日期范围筛选，同环比不可用
    }

    // ---------- Reshape ----------

    [Fact]
    public void Reshape_Should_Append_Other_Row()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "科室" });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用", Alias = "费用" });
            s.TopN = new ChartSpecTopN { Enabled = true, Count = 2, ShowOther = true };
        });

        var rows = new List<Dictionary<string, object?>>
        {
            new() { ["科室"] = "内科", ["费用"] = 100m },
            new() { ["科室"] = "外科", ["费用"] = 80m }
        };
        var other = new Dictionary<string, object?> { ["科室"] = "其他", ["费用"] = 20m };

        var result = ChartQueryEngine.Reshape(spec, "mysql", rows, other, null, null);

        Assert.Equal(new[] { "内科", "外科", "其他" }, result.Categories);
        Assert.Single(result.Series);
        Assert.Equal(new List<object?> { 100m, 80m, 20m }, result.Series[0].Data);
        Assert.Equal(3, result.RawData.Count);
    }

    [Fact]
    public void Reshape_Should_Split_Series()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "月份" });
            s.SeriesDimension = new ChartSpecDimension { Field = "科室" };
            s.Measures.Add(new ChartSpecMeasure { Field = "费用", Alias = "费用" });
        });

        var rows = new List<Dictionary<string, object?>>
        {
            new() { ["月份"] = "2026-01", ["科室"] = "内科", ["费用"] = 10m },
            new() { ["月份"] = "2026-01", ["科室"] = "外科", ["费用"] = 20m },
            new() { ["月份"] = "2026-02", ["科室"] = "内科", ["费用"] = 30m }
        };

        var result = ChartQueryEngine.Reshape(spec, "mysql", rows, null, null, null);

        Assert.Equal(new[] { "2026-01", "2026-02" }, result.Categories);
        Assert.Equal(2, result.Series.Count);

        var neike = result.Series.First(s => s.Name == "内科");
        Assert.Equal(new List<object?> { 10m, 30m }, neike.Data);
        var waike = result.Series.First(s => s.Name == "外科");
        Assert.Equal(new List<object?> { 20m, null }, waike.Data);
    }

    [Fact]
    public void Reshape_Should_Align_Yoy_By_Category()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "月份" });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用", Alias = "费用" });
            s.Compare = new ChartSpecCompare { YoyEnabled = true, DateField = "就诊日期" };
        });

        var rows = new List<Dictionary<string, object?>>
        {
            new() { ["月份"] = "2026-01", ["费用"] = 100m },
            new() { ["月份"] = "2026-02", ["费用"] = 200m }
        };
        var yoyRows = new List<Dictionary<string, object?>>
        {
            new() { ["月份"] = "2025-01", ["费用"] = 90m },   // 类别名不匹配 → 对齐为 null
            new() { ["月份"] = "2026-01", ["费用"] = 95m }    // 平移后按 2025 区间应产生 2025 类别，这里验证对齐逻辑
        };

        var result = ChartQueryEngine.Reshape(spec, "mysql", rows, null, yoyRows, null);

        Assert.NotNull(result.YoySeries);
        var yoy = result.YoySeries![0];
        Assert.Equal("费用（同比）", yoy.Name);
        // "2026-01" 命中 yoyRows 中同名类别 95；"2026-02" 无同名 → null
        Assert.Equal(95m, yoy.Data[0]);
        Assert.Null(yoy.Data[1]);
    }

    [Fact]
    public void ParseKpiRow_Should_Compute_Rates()
    {
        var rows = new List<Dictionary<string, object?>>
        {
            new() { ["cur"] = 120m, ["prev"] = 100m, ["yoy"] = 80m }
        };

        var kpi = ChartQueryEngine.ParseKpiRow(rows);

        Assert.NotNull(kpi);
        Assert.Equal(120m, kpi!.Current);
        Assert.Equal(100m, kpi.Previous);
        Assert.Equal(80m, kpi.Yoy);
        Assert.Equal(20m, kpi.MomRate);
        Assert.Equal(50m, kpi.YoyRate);
    }
}
