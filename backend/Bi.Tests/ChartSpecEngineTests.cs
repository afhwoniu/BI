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

    [Fact]
    public void Parse_Should_Accept_Null_Decimals_And_Report_Invalid_Json()
    {
        // 设计器里"小数位"留空 = 自动。以前这里反序列化失败，整份定义被悄悄当成空的，预览退化成基础数据
        var spec = ChartSpecV2Parser.Parse("""{"version":2,"dimensions":[{"field":"科室"}],"measures":[{"field":"费用","agg":"sum","format":{"type":"number","decimals":null,"unit":""}}]}""");
        Assert.Single(spec.Dimensions);
        var measure = Assert.Single(spec.Measures);
        Assert.NotNull(measure.Format);
        Assert.Null(measure.Format!.Decimals);

        // 真正非法的定义给出原因，调用方直接报错
        Assert.False(ChartSpecV2Parser.TryParse("""{"version":2,"measures":[{"field":"费用","format":{"decimals":"abc"}}]}""", out var broken, out var error));
        Assert.Contains("图表定义无法解析", error);
        Assert.Empty(broken.Measures);

        Assert.True(ChartSpecV2Parser.TryParse("{}", out var empty, out var noError));
        Assert.Null(noError);
        Assert.Empty(empty.Measures);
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

        // 度量相同时按维度列定先后，TOP N 截取的行才固定
        Assert.Contains("ORDER BY 2 DESC, 1 DESC LIMIT 10", plan.MainSql);
        Assert.NotNull(plan.OtherSql);
        Assert.Contains("'其他' AS 科室", plan.OtherSql!);
        Assert.Contains("LIMIT 10, 100000", plan.OtherSql); // 偏移后的行数上限取网关硬上限（ulong.MaxValue 在 Doris 上语法报错）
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

        Assert.Contains("ORDER BY 2 DESC, 1 DESC LIMIT 10", plan.MainSql);
        Assert.Contains("OFFSET 10", plan.OtherSql);
    }

    [Fact]
    public void Build_Should_Rank_Categories_And_Merge_Other_When_Series_Split()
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
        // 带系列维度的 TOP N：按类别（月份）合计排出前 N 个，每个类别的全部系列都保留；名单之外的并成「其他」。
        // 以前是把「类别 × 系列」的组合行硬截断，也不出「其他」
        Assert.True(plan.TopNByCategory);
        Assert.Contains("GROUP BY 月份, 科室", plan.MainSql);
        Assert.DoesNotContain("LIMIT", plan.MainSql);
        Assert.Contains("GROUP BY 月份 ORDER BY 2 DESC, 1 DESC LIMIT 10", plan.TopCategoriesSql);
        Assert.NotNull(plan.OtherSql);
        Assert.Contains("GROUP BY 科室", plan.OtherSql);
        Assert.Empty(plan.Skipped);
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
    public void Build_Should_Aggregate_Whole_Table_When_No_Dimension()
    {
        // KPI / 仪表盘不放维度：整表聚合成一行，不能带 GROUP BY / ORDER BY
        var spec = NewSpec(s =>
        {
            s.Measures.Add(new ChartSpecMeasure { Field = "费用", Alias = "总费用", Agg = "sum" });
            s.Sort = new ChartSpecSort { Field = "", Dir = "desc" }; // 设计器的默认值
        });

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", null, Allowed);

        Assert.Equal("SELECT SUM(费用) AS 总费用 FROM (SELECT * FROM (SELECT 1) AS t) AS t", plan.MainSql);
        Assert.Empty(plan.Parameters);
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

        // 非日期筛选（科室）必须生效于 KPI 的三个区间；期间条件只作区间切分依据、不再进对比 SQL 的外层 WHERE
        // （主查询仍带期间筛选，见下），否则上期/去年同期会被夹回本期
        Assert.NotNull(plan.KpiCompareSql);
        Assert.Contains("WHERE 科室 = @p2", plan.KpiCompareSql);   // @p0/@p1 是期间条件，不进对比 SQL
        Assert.DoesNotContain("@p0", plan.KpiCompareSql);          // 外层 WHERE 不含期间条件（区间表达式里的日期列是三区间的切分依据，应当存在）
        Assert.Contains("内科", plan.KpiCompareParameters!.Select(x => x.Value).Cast<string>());
        Assert.Equal(7, plan.KpiCompareParameters!.Count); // 科室 1 个 + 区间 6 个

        // 主查询照常带期间筛选：KPI 图上数值与同环比里的本期一致，不再返回全量。
        // （这里喂的是静态 BETWEEN 筛选，落法仍是 BETWEEN；时间参数才落成 >= / < 结束日次日，见 ParamCenterTests）
        Assert.Contains("就诊日期 BETWEEN @p0 AND @p1", plan.MainSql);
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
    public void Reshape_Should_Keep_Other_Row_Last_When_Merged_Into_Rows()
    {
        // 预览/查询接口把 TOP N 的"其他"行并进 rows 再整形：它的合计通常最大，不能被排序带到最前面
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "科室" });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用", Alias = "费用" });
            s.TopN = new ChartSpecTopN { Enabled = true, Count = 2, ShowOther = true };
        });
        var rows = new List<Dictionary<string, object?>>
        {
            new() { ["科室"] = "其他", ["费用"] = 500m },
            new() { ["科室"] = "内科", ["费用"] = 100m },
            new() { ["科室"] = "外科", ["费用"] = 80m }
        };

        var result = ChartQueryEngine.Reshape(spec, "mysql", rows, null, null, null);

        Assert.Equal(new[] { "内科", "外科", "其他" }, result.Categories);
        Assert.Equal(new List<object?> { 100m, 80m, 500m }, result.Series[0].Data);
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
            new() { ["月份"] = "2026-02", ["科室"] = "内科", ["费用"] = 25m } // 两个月合计不同（30 / 25），类别顺序不依赖并列规则
        };

        var result = ChartQueryEngine.Reshape(spec, "mysql", rows, null, null, null);

        Assert.Equal(new[] { "2026-01", "2026-02" }, result.Categories);
        Assert.Equal(2, result.Series.Count);

        var neike = result.Series.First(s => s.Name == "内科");
        Assert.Equal(new List<object?> { 10m, 25m }, neike.Data);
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
            s.Sort = new ChartSpecSort { Field = "dimension", Dir = "asc" }; // 固定类别顺序，下面的断言按下标对齐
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

    // ---------- 无维度 / 默认排序（样例图表在 Doris 数据源上实测暴露） ----------

    [Fact]
    public void Reshape_Should_Emit_One_Point_Per_Measure_When_No_Dimension()
    {
        // KPI / 仪表盘不放行维度：整表聚合成一行，每个度量一条只有一个点的系列
        var spec = NewSpec(s =>
        {
            s.Measures.Add(new ChartSpecMeasure { Field = "就诊号", Alias = "挂号人次" });
            s.Measures.Add(new ChartSpecMeasure { Field = "患者", Alias = "患者人数" });
        });
        var rows = new List<Dictionary<string, object?>> { new() { ["挂号人次"] = 501m, ["患者人数"] = 185m } };

        var result = ChartQueryEngine.Reshape(spec, "mysql", rows, null, null, null);

        Assert.Equal(new[] { "合计" }, result.Categories);
        Assert.Equal(2, result.Series.Count);
        Assert.Equal(new List<object?> { 501m }, result.Series[0].Data);
        Assert.Equal(new List<object?> { 185m }, result.Series[1].Data);

        // 没有数据时也给一个空点，渲染端显示"-"而不是整体"暂无数据"
        var empty = ChartQueryEngine.Reshape(spec, "mysql", new List<Dictionary<string, object?>>(), null, null, null);
        Assert.Equal(2, empty.Series.Count);
        Assert.All(empty.Series, s => Assert.Equal(new List<object?> { null }, s.Data));
    }

    [Fact]
    public void Reshape_Should_Sort_By_First_Measure_Desc_By_Default()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "科室" });
            s.Measures.Add(new ChartSpecMeasure { Field = "人次", Alias = "人次" });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用", Alias = "费用" });
            s.Sort = new ChartSpecSort { Field = "", Dir = "desc" }; // 设计器的默认值 = 未指定排序依据
        });
        var rows = new List<Dictionary<string, object?>>
        {
            new() { ["科室"] = "内科", ["人次"] = 10m, ["费用"] = 999m },
            new() { ["科室"] = "外科", ["人次"] = 30m, ["费用"] = 1m },
            new() { ["科室"] = "儿科", ["人次"] = null, ["费用"] = 5m }
        };

        var result = ChartQueryEngine.Reshape(spec, "mysql", rows, null, null, null);

        Assert.Equal(new[] { "外科", "内科", "儿科" }, result.Categories); // 按第一个度量降序，空值最后
        Assert.Equal(new List<object?> { 30m, 10m, null }, result.Series[0].Data);
    }

    [Fact]
    public void Reshape_Should_Sort_Time_Series_Chronologically_By_Default()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "月份", Granularity = "month" });
            s.Measures.Add(new ChartSpecMeasure { Field = "人次", Alias = "人次" });
            s.Sort = new ChartSpecSort { Field = "", Dir = "desc" };
        });
        var rows = new List<Dictionary<string, object?>> // 数据库返回的顺序是乱的
        {
            new() { ["月份"] = "2025-03", ["人次"] = 69m },
            new() { ["月份"] = "2025-01", ["人次"] = 77m },
            new() { ["月份"] = "2025-02", ["人次"] = 54m }
        };

        var result = ChartQueryEngine.Reshape(spec, "mysql", rows, null, null, null);

        Assert.Equal(new[] { "2025-01", "2025-02", "2025-03" }, result.Categories);
        Assert.Equal(new List<object?> { 77m, 54m, 69m }, result.Series[0].Data);
    }

    [Fact]
    public void Reshape_Series_Should_Order_Categories_By_Total()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "病区" });
            s.SeriesDimension = new ChartSpecDimension { Field = "性别" };
            s.Measures.Add(new ChartSpecMeasure { Field = "人次", Alias = "人次" });
        });
        var rows = new List<Dictionary<string, object?>>
        {
            new() { ["病区"] = "骨科病区", ["性别"] = "男", ["人次"] = 2m },
            new() { ["病区"] = "骨科病区", ["性别"] = "女", ["人次"] = 4m },
            new() { ["病区"] = "ICU病区", ["性别"] = "男", ["人次"] = 4m },
            new() { ["病区"] = "ICU病区", ["性别"] = "女", ["人次"] = 7m },
            new() { ["病区"] = "康复病区", ["性别"] = "男", ["人次"] = 4m },
            new() { ["病区"] = "康复病区", ["性别"] = "女", ["人次"] = 3m }
        };

        var result = ChartQueryEngine.Reshape(spec, "mysql", rows, null, null, null);

        // 类别按各系列合计降序：ICU 11、康复 7、骨科 6
        Assert.Equal(new[] { "ICU病区", "康复病区", "骨科病区" }, result.Categories);
        Assert.Equal(new List<object?> { 7m, 3m, 4m }, result.Series.First(s => s.Name == "女").Data);
        Assert.Equal(new List<object?> { 4m, 4m, 2m }, result.Series.First(s => s.Name == "男").Data);
    }

    [Fact]
    public void Reshape_Series_Should_Merge_Overflow_Values_Into_Other()
    {
        // 系列取值超过 MaxSeries(12)：前 12 个单独成系列，其余合并成"其他(n+)"，第 12 个不能被重复计入
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "月份" });
            s.SeriesDimension = new ChartSpecDimension { Field = "科室" };
            s.Measures.Add(new ChartSpecMeasure { Field = "人次", Alias = "人次" });
        });
        var rows = new List<Dictionary<string, object?>>();
        for (var i = 14; i >= 1; i--)
        {
            rows.Add(new() { ["月份"] = "2026-01", ["科室"] = $"S{i:00}", ["人次"] = (decimal)i });
            rows.Add(new() { ["月份"] = "2026-02", ["科室"] = $"S{i:00}", ["人次"] = (decimal)i * 10 });
        }

        var result = ChartQueryEngine.Reshape(spec, "mysql", rows, null, null, null);

        Assert.Equal(13, result.Series.Count);
        Assert.Equal(new[] { "S01", "S02" }, result.Series.Take(2).Select(s => s.Name));
        Assert.Equal("其他(2+)", result.Series.Last().Name); // 只有 S13、S14 被合并
        // 类别按合计降序：2026-02(130+140) 在前，2026-01(13+14) 在后
        Assert.Equal(new List<object?> { 270m, 27m }, result.Series.Last().Data);
        Assert.Equal(new List<object?> { 120m, 12m }, result.Series.First(s => s.Name == "S12").Data);
    }

    [Fact]
    public void Build_Should_Sort_By_First_Measure_Ordinal_With_Multiple_Measures()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "科室" });
            s.Measures.Add(new ChartSpecMeasure { Field = "医生", Alias = "医生" });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用", Alias = "费用" });
        });

        // 列序：维度(1)、度量1(2)、度量2(3)；旧算法按"1 + 度量个数"算成了第 3 列
        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", null, Allowed);
        Assert.Contains("ORDER BY 2 DESC", plan.MainSql);

        var withSeries = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "科室" });
            s.SeriesDimension = new ChartSpecDimension { Field = "医生" };
            s.Measures.Add(new ChartSpecMeasure { Field = "费用" });
        });
        var plan2 = ChartQueryEngine.BuildPlan(withSeries, "SELECT 1", "mysql", null, Allowed);
        Assert.Contains("ORDER BY 3 DESC", plan2.MainSql); // 维度(1)、系列(2)、度量(3)
    }

    [Fact]
    public void Build_Should_Fall_Back_To_Count_When_All_Measures_Are_Invalid()
    {
        // 改过数据集 SQL 后度量字段已不存在：不能生成"只选一列却按第 2 列排序"的非法 SQL
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "科室" });
            s.Measures.Add(new ChartSpecMeasure { Field = "已删除的字段", Alias = "金额", Agg = "sum" });
        });

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", null, Allowed);

        Assert.Contains("COUNT(*) AS 记录数", plan.MainSql);
        Assert.Contains("ORDER BY 2", plan.MainSql);
        Assert.Contains(plan.Skipped, s => s.Contains("已删除的字段"));
        Assert.Contains(plan.Skipped, s => s.Contains("已退化为按维度计数"));
    }

    [Fact]
    public void Build_Time_Series_Should_Default_To_Dimension_Asc()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "就诊月份", Granularity = "month" });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用" });
            s.Sort = new ChartSpecSort { Field = "", Dir = "desc" }; // 未指定排序依据
        });
        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", null, Allowed);
        Assert.Contains("ORDER BY 1 ASC", plan.MainSql);

        // 明确按度量排则尊重用户设置
        spec.Sort = new ChartSpecSort { Field = "费用", Dir = "asc" };
        plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", null, Allowed);
        Assert.Contains("ORDER BY 2 ASC", plan.MainSql);
    }

    // ---------- 并列值的次序键（Doris 上同一查询每次返回的并列顺序不同） ----------

    [Fact]
    public void Build_Should_Add_Dimension_And_Series_As_Tiebreaker()
    {
        // 按度量排：维度(、系列)作次序键，方向与主排序一致
        var plain = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "科室" });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用" });
        });
        Assert.Contains("ORDER BY 2 DESC, 1 DESC", ChartQueryEngine.BuildPlan(plain, "SELECT 1", "mysql", null, Allowed).MainSql);

        var withSeries = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "月份" });
            s.SeriesDimension = new ChartSpecDimension { Field = "科室" };
            s.Measures.Add(new ChartSpecMeasure { Field = "费用" });
            s.Sort = new ChartSpecSort { Field = "", Dir = "asc" };
        });
        Assert.Contains("ORDER BY 3 ASC, 1 ASC, 2 ASC", ChartQueryEngine.BuildPlan(withSeries, "SELECT 1", "postgres", null, Allowed).MainSql);

        // 按维度排：只补系列列
        withSeries.Sort = new ChartSpecSort { Field = "dimension", Dir = "desc" };
        Assert.Contains("ORDER BY 1 DESC, 2 DESC", ChartQueryEngine.BuildPlan(withSeries, "SELECT 1", "postgres", null, Allowed).MainSql);

        // SQL Server 的 TOP N 也带次序键
        var top = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "科室" });
            s.Measures.Add(new ChartSpecMeasure { Field = "费用" });
            s.TopN = new ChartSpecTopN { Enabled = true, Count = 5, ShowOther = false };
        });
        Assert.Contains("SELECT TOP 5 * FROM (", ChartQueryEngine.BuildPlan(top, "SELECT 1", "sqlserver", null, Allowed).MainSql);
        Assert.Contains("ORDER BY 2 DESC, 1 DESC", ChartQueryEngine.BuildPlan(top, "SELECT 1", "sqlserver", null, Allowed).MainSql);
    }

    [Fact]
    public void Reshape_Should_Order_Tied_Categories_The_Same_Way_Regardless_Of_Row_Order()
    {
        var spec = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "病区" });
            s.SeriesDimension = new ChartSpecDimension { Field = "性别" };
            s.Measures.Add(new ChartSpecMeasure { Field = "人次", Alias = "人次" });
        });
        var rows = new List<Dictionary<string, object?>>
        {
            new() { ["病区"] = "康复病区", ["性别"] = "男", ["人次"] = 4m },
            new() { ["病区"] = "ICU病区", ["性别"] = "女", ["人次"] = 7m },
            new() { ["病区"] = "骨科病区", ["性别"] = "男", ["人次"] = 2m },
            new() { ["病区"] = "内科病区", ["性别"] = "女", ["人次"] = 4m },
            new() { ["病区"] = "康复病区", ["性别"] = "女", ["人次"] = 3m },
            new() { ["病区"] = "ICU病区", ["性别"] = "男", ["人次"] = 4m },
            new() { ["病区"] = "骨科病区", ["性别"] = "女", ["人次"] = 4m },
            new() { ["病区"] = "内科病区", ["性别"] = "男", ["人次"] = 3m }
        };
        // ICU 11；康复 7、内科 7、骨科 6 并列附近，数据库每次返回的先后不同
        var shuffled = new List<Dictionary<string, object?>>(new[] { rows[3], rows[0], rows[7], rows[6], rows[1], rows[4], rows[2], rows[5] });

        var a = ChartQueryEngine.Reshape(spec, "mysql", rows, null, null, null);
        var b = ChartQueryEngine.Reshape(spec, "mysql", shuffled, null, null, null);

        // 合计相同的类别按类别名倒序（方向同主排序：康 U+5EB7 在 内 U+5185 之后）
        var expected = new[] { "ICU病区", "康复病区", "内科病区", "骨科病区" };
        Assert.Equal(expected, a.Categories);
        Assert.Equal(expected, b.Categories);
        Assert.Equal(a.Series.Select(s => s.Name), b.Series.Select(s => s.Name));
        Assert.Equal(a.Series.SelectMany(s => s.Data).ToList(), b.Series.SelectMany(s => s.Data).ToList());

        // 无系列拆分时同理
        var plain = NewSpec(s =>
        {
            s.Dimensions.Add(new ChartSpecDimension { Field = "病区" });
            s.Measures.Add(new ChartSpecMeasure { Field = "人次", Alias = "人次" });
        });
        var flat = new List<Dictionary<string, object?>>
        {
            new() { ["病区"] = "康复病区", ["人次"] = 7m },
            new() { ["病区"] = "ICU病区", ["人次"] = 11m },
            new() { ["病区"] = "内科病区", ["人次"] = 7m }
        };
        var expectedFlat = new[] { "ICU病区", "康复病区", "内科病区" };
        Assert.Equal(expectedFlat, ChartQueryEngine.Reshape(plain, "mysql", flat, null, null, null).Categories);
        Assert.Equal(expectedFlat, ChartQueryEngine.Reshape(plain, "mysql", new List<Dictionary<string, object?>>(new[] { flat[2], flat[0], flat[1] }), null, null, null).Categories);

        // 升序时次序键也升序：并列的 内科(7)、康复(7) 按名称升序
        plain.Sort = new ChartSpecSort { Field = "", Dir = "asc" };
        Assert.Equal(new[] { "内科病区", "康复病区", "ICU病区" }, ChartQueryEngine.Reshape(plain, "mysql", flat, null, null, null).Categories);
    }
}
