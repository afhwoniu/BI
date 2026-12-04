using System.Text.Json;
using Bi.Application.Charts;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// 数据集字段语义推断 与 默认图表定义生成 的用例
/// </summary>
public class DatasetInferenceTests
{
    private static List<object?> Increasing(int count = 20) => Enumerable.Range(1, count).Select(i => (object?)i).ToList();

    // ---------- 类型优先 ----------

    [Fact]
    public void DateTime_Column_Is_Date_Dimension()
    {
        var (role, agg) = DatasetFieldInference.InferRoleAndAgg("datetime", "regdate", Increasing(), "挂号时间");
        Assert.Equal("date", role);
        Assert.Equal("none", agg);
    }

    [Fact]
    public void NonNumeric_Column_Is_Dimension()
    {
        var (role, agg) = DatasetFieldInference.InferRoleAndAgg("varchar(60)", "deptname", new List<object?> { "内科", "外科" }, "科室名称");
        Assert.Equal("dim", role);
        Assert.Equal("none", agg);
    }

    [Fact]
    public void Interval_Type_Is_Not_Treated_As_Numeric()
    {
        // 旧规则用无边界匹配，"interval"/"point" 里含 int 会被当成数值
        Assert.Equal("dim", DatasetFieldInference.InferRoleAndAgg("interval", "duration_slot", new List<object?>()).Role);
        Assert.Equal("dim", DatasetFieldInference.InferRoleAndAgg("point", "location", new List<object?>()).Role);
        Assert.Equal("measure", DatasetFieldInference.InferRoleAndAgg("bigint(20)", "total_cnt", new List<object?>()).Role);
    }

    // ---------- 数值列的语义 ----------

    [Theory]
    [InlineData("sexcode", "性别代码")]
    [InlineData("addflag", "加床标志 0=否 1=是")]
    [InlineData("chargecategorycode", "收费项目类型编码")]
    [InlineData("stat_month", "统计月份")]
    [InlineData("operationroomno", "手术间")]
    public void Numeric_Category_Columns_Are_Dimensions(string name, string comment)
    {
        var (role, _) = DatasetFieldInference.InferRoleAndAgg("bigint(20)", name, Increasing(), comment);
        Assert.Equal("dim", role);
    }

    [Fact]
    public void LowCardinality_ForeignKey_Is_Dimension()
    {
        // 科室ID = 1,2,3 反复出现：外键/代码列，当维度用
        var samples = Enumerable.Range(0, 30).Select(i => (object?)(i % 3 + 1)).ToList();
        var (role, _) = DatasetFieldInference.InferRoleAndAgg("int(11)", "dept_id", samples);
        Assert.Equal("dim", role);
    }

    [Fact]
    public void LowCardinality_Quantity_Still_Sum_Measure()
    {
        // 数量只有 1/2/3 几种取值，但它是明确的"量"
        var samples = Enumerable.Range(0, 30).Select(i => (object?)(i % 3 + 1)).ToList();
        var (role, agg) = DatasetFieldInference.InferRoleAndAgg("decimal(10,2)", "quantity", samples, "数量");
        Assert.Equal("measure", role);
        Assert.Equal("sum", agg);
    }

    [Fact]
    public void LowCardinality_Days_Still_Average_Measure()
    {
        var samples = Enumerable.Range(0, 30).Select(i => (object?)(i % 7 + 1)).ToList();
        var (role, agg) = DatasetFieldInference.InferRoleAndAgg("int(11)", "los", samples, "住院天数");
        Assert.Equal("measure", role);
        Assert.Equal("avg", agg);
    }

    [Theory]
    [InlineData("visitnumberid", "就诊号")]
    [InlineData("applyno", "申请单号")]
    [InlineData("patient_id", "患者标识")]
    [InlineData("serialno", "流水号")]
    [InlineData("empiseqid", "患者唯一id序号 由empi反向更新")]
    public void Id_Like_Columns_Are_Distinct_Count_Measures(string name, string comment)
    {
        var (role, agg) = DatasetFieldInference.InferRoleAndAgg("bigint(20)", name, Increasing(), comment);
        Assert.Equal("measure", role);
        Assert.Equal("count_distinct", agg);
    }

    [Theory]
    [InlineData("currentage", "当前年龄", "avg")]
    [InlineData("price", "单价", "avg")]
    [InlineData("total_fee", "总费用", "sum")]
    [InlineData("value", "", "sum")]
    [InlineData("readmissionnumber", "住院次数", "sum")]
    public void Plain_Numeric_Columns_Get_Default_Aggregate(string name, string comment, string expected)
    {
        var (role, agg) = DatasetFieldInference.InferRoleAndAgg("float", name, Increasing(), comment);
        Assert.Equal("measure", role);
        Assert.Equal(expected, agg);
    }

    [Fact]
    public void Single_Numeric_Column_Is_Not_Forced_To_Dimension()
    {
        // AI 另存图表里出现过的场景：结果只有一列 value，旧规则"首列当维度"会把它标成维度
        var (role, _) = DatasetFieldInference.InferRoleAndAgg("decimal(10,2)", "value", Increasing(), null);
        Assert.Equal("measure", role);
    }

    [Fact]
    public void High_Uniqueness_Alone_Does_Not_Make_Distinct_Count()
    {
        // 旧规则：50 行采样里几乎全不重复的整数 → 去重计数；金额/年龄这类列会被误判
        var (role, agg) = DatasetFieldInference.InferRoleAndAgg("decimal(12,2)", "totalmoney", Increasing(50), "总金额");
        Assert.Equal(("measure", "sum"), (role, agg));
    }

    [Fact]
    public void StripCommentNoise_Removes_Value_Domain_Notes()
    {
        Assert.Equal("性别代码", DatasetFieldInference.StripCommentNoise("性别代码 sys_codeitems.collectcode=01_102"));
        Assert.Equal("挂号类型名称", DatasetFieldInference.StripCommentNoise("挂号类型名称 ddm"));
        Assert.Equal("总费用", DatasetFieldInference.StripCommentNoise("  总费用  "));
        Assert.Equal(string.Empty, DatasetFieldInference.StripCommentNoise(null));
    }

    // ---------- 默认图表定义 ----------

    private static DatasetColumnInfo Col(string name, string role, string agg = "none", string type = "varchar(50)",
        string? alias = null, List<object?>? samples = null)
        => new(name, alias, type, role, agg, samples);

    [Fact]
    public void Build_Single_Value_Column_For_Kpi_Has_No_Dimension()
    {
        var spec = ChartAutoSpecBuilder.Build(new[] { Col("value", "measure", "sum", "decimal(10,2)") }, "kpi", false, "急诊人次");

        Assert.Empty(spec.Dimensions);
        var m = Assert.Single(spec.Measures);
        Assert.Equal("value", m.Field);
        Assert.Equal("sum", m.Agg);
        Assert.Equal(2, spec.Version);
    }

    [Fact]
    public void Build_Bar_With_Date_Column_Uses_Month_Grain()
    {
        var columns = new[]
        {
            Col("regdate", "date", type: "datetime", alias: "挂号时间"),
            Col("patientid", "dim", alias: "患者标识"),
            Col("total_fee", "measure", "sum", "decimal(12,2)", "总费用")
        };
        var spec = ChartAutoSpecBuilder.Build(columns, "bar", true, "门诊费用");

        var dim = Assert.Single(spec.Dimensions);
        Assert.Equal("regdate", dim.Field);
        Assert.Equal("month", dim.Granularity);
        Assert.Equal("挂号时间", dim.Alias);
        Assert.Equal("total_fee", Assert.Single(spec.Measures).Field);
        // 行维度是日期，另一个维度列作系列
        Assert.Equal("patientid", spec.SeriesDimension?.Field);
    }

    [Fact]
    public void Build_Date_Only_Or_Midnight_Samples_Use_Day_Grain()
    {
        var midnights = Enumerable.Range(1, 5).Select(d => (object?)new DateTime(2025, 1, d)).ToList();

        var dateOnly = ChartAutoSpecBuilder.Build(new[] { Col("stat_date", "date", type: "date", samples: midnights), Col("cnt", "measure", "sum", "bigint") }, "line", true);
        Assert.Equal("day", Assert.Single(dateOnly.Dimensions).Granularity);

        var midnight = ChartAutoSpecBuilder.Build(new[] { Col("stat_date", "date", type: "datetime", samples: midnights), Col("cnt", "measure", "sum", "bigint") }, "line", true);
        Assert.Equal("day", Assert.Single(midnight.Dimensions).Granularity);
    }

    [Fact]
    public void Build_Grouped_First_Column_Is_Dimension_Even_If_Numeric()
    {
        var columns = new[]
        {
            Col("dept_id", "measure", "sum", "int(11)", samples: Increasing()),
            Col("patient_id", "measure", "count_distinct", "bigint(20)"),
            Col("cnt", "measure", "sum", "bigint(20)")
        };

        var grouped = ChartAutoSpecBuilder.Build(columns, "bar", firstColumnIsGroupKey: true);
        Assert.Equal("dept_id", Assert.Single(grouped.Dimensions).Field);
        Assert.Equal(2, grouped.Measures.Count); // dept_id 作了维度，不再重复当度量
        Assert.DoesNotContain(grouped.Measures, m => m.Field == "dept_id");

        var notGrouped = ChartAutoSpecBuilder.Build(columns, "bar", firstColumnIsGroupKey: false);
        Assert.Empty(notGrouped.Dimensions);
        Assert.Equal(3, notGrouped.Measures.Count);
    }

    [Fact]
    public void Build_Falls_Back_To_Count_When_No_Measure()
    {
        var spec = ChartAutoSpecBuilder.Build(new[] { Col("deptname", "dim", alias: "科室名称") }, "pie", true);

        var m = Assert.Single(spec.Measures);
        Assert.Equal("*", m.Field);
        Assert.Equal("count", m.Agg);
        Assert.Null(spec.SeriesDimension); // 饼图不拆系列
    }

    [Fact]
    public void Build_Does_Not_Exceed_Max_Measures()
    {
        var columns = Enumerable.Range(1, 6).Select(i => Col($"m{i}", "measure", "sum", "decimal")).ToList();
        Assert.Equal(3, ChartAutoSpecBuilder.Build(columns, "kpi", false).Measures.Count);
    }

    [Theory]
    [InlineData("SELECT dept, COUNT(*) c FROM t GROUP BY dept", true)]
    [InlineData("select dept, count(*) c from t group by dept", true)]
    [InlineData("SELECT SUM(x) AS value FROM t", false)]
    [InlineData(null, false)]
    public void HasGroupBy_Detects_Grouping(string? sql, bool expected)
    {
        Assert.Equal(expected, ChartAutoSpecBuilder.HasGroupBy(sql));
    }

    [Fact]
    public void Gauge_Max_Survives_Spec_Round_Trip()
    {
        var spec = new ChartSpecV2();
        spec.Measures.Add(new ChartSpecMeasure { Field = "los", Agg = "avg" });
        spec.Style.GaugeMax = 30;

        var back = ChartSpecV2Parser.Parse(ChartSpecV2Parser.Serialize(spec));
        Assert.Equal(30, back.Style.GaugeMax);
    }
}
