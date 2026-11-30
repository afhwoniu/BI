using System.Text.Json;
using Bi.Application.Sql;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// 图表聚合SQL构建器用例：字段白名单、聚合白名单、筛选参数化
/// </summary>
public class ChartSqlBuilderTests
{
    private static ChartSqlSpec NewSpec(HashSet<string>? allowed = null, bool noWhitelist = false) => new()
    {
        BaseSql = "SELECT * FROM fact_visit",
        DbType = "mysql",
        AllowedFields = noWhitelist ? null : allowed ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "科室", "月份", "费用", "医生", "就诊日期"
        }
    };

    private static ChartSqlBuildResult Build(ChartSqlSpec spec, List<string>? skipped = null)
        => ChartSqlBuilder.Build(spec, skipped == null ? null : skipped.Add);

    [Fact]
    public void Build_Should_Produce_GroupBy_Sql_Without_Params()
    {
        var spec = NewSpec();
        spec.Dimensions.Add("科室");
        spec.Measures.Add(new ChartMeasureSpec { Field = "费用", Agg = "sum" });

        var result = Build(spec);

        Assert.Equal("SELECT 科室, SUM(费用) AS 费用 FROM (SELECT * FROM fact_visit) AS t GROUP BY 科室", result.Sql);
        Assert.Empty(result.Parameters);
    }

    [Fact]
    public void Build_Should_Parameterize_Equality_Filter()
    {
        var spec = NewSpec();
        spec.Dimensions.Add("月份");
        spec.Measures.Add(new ChartMeasureSpec { Field = "费用", Agg = "SUM" });
        spec.Filters.Add(new ChartFilterSpec { Field = "科室", Operator = "=", Value = "心内科' OR 1=1 --" });

        var result = Build(spec);

        Assert.Contains("WHERE 科室 = @p0 GROUP BY 月份", result.Sql);
        Assert.DoesNotContain("OR 1=1", result.Sql); // 取值不进SQL文本
        Assert.Single(result.Parameters);
        Assert.Equal("心内科' OR 1=1 --", result.Parameters[0].Value);
    }

    [Fact]
    public void Build_Should_Wrap_Like_Value_With_Wildcards()
    {
        var spec = NewSpec();
        spec.Dimensions.Add("科室");
        spec.Measures.Add(new ChartMeasureSpec { Field = "费用" });
        spec.Filters.Add(new ChartFilterSpec { Field = "医生", Operator = "like", Value = "王" });

        var result = Build(spec);

        Assert.Contains("医生 LIKE @p0", result.Sql);
        Assert.Equal("%王%", result.Parameters[0].Value);
    }

    [Fact]
    public void Build_Should_Parameterize_Each_In_Value_From_JsonArray()
    {
        var spec = NewSpec();
        spec.Dimensions.Add("月份");
        spec.Measures.Add(new ChartMeasureSpec { Field = "费用" });
        spec.Filters.Add(new ChartFilterSpec
        {
            Field = "科室",
            Operator = "in",
            Value = JsonSerializer.SerializeToElement(new[] { "内科", "外科" })
        });

        var result = Build(spec);

        Assert.Contains("科室 IN (@p0, @p1)", result.Sql);
        Assert.Equal(2, result.Parameters.Count);
        Assert.Equal("内科", result.Parameters[0].Value);
        Assert.Equal("外科", result.Parameters[1].Value);
    }

    [Fact]
    public void Build_Should_Split_Comma_Separated_In_Value()
    {
        var spec = NewSpec();
        spec.Dimensions.Add("月份");
        spec.Measures.Add(new ChartMeasureSpec { Field = "费用" });
        spec.Filters.Add(new ChartFilterSpec { Field = "科室", Operator = "in", Value = " 内科 , 外科" });

        var result = Build(spec);

        Assert.Contains("科室 IN (@p0, @p1)", result.Sql);
        Assert.Equal("内科", result.Parameters[0].Value);
        Assert.Equal("外科", result.Parameters[1].Value);
    }

    [Fact]
    public void Build_Should_Parameterize_Between()
    {
        var spec = NewSpec();
        spec.Dimensions.Add("科室");
        spec.Measures.Add(new ChartMeasureSpec { Field = "费用" });
        spec.Filters.Add(new ChartFilterSpec
        {
            Field = "就诊日期",
            Operator = "between",
            Value = JsonSerializer.SerializeToElement(new[] { "2026-01-01", "2026-01-31" })
        });

        var result = Build(spec);

        Assert.Contains("就诊日期 BETWEEN @p0 AND @p1", result.Sql);
        Assert.Equal("2026-01-01", result.Parameters[0].Value);
        Assert.Equal("2026-01-31", result.Parameters[1].Value);
    }

    [Fact]
    public void Build_Should_Skip_Between_With_Less_Than_Two_Values()
    {
        var skipped = new List<string>();
        var spec = NewSpec();
        spec.Dimensions.Add("科室");
        spec.Measures.Add(new ChartMeasureSpec { Field = "费用" });
        spec.Filters.Add(new ChartFilterSpec
        {
            Field = "就诊日期",
            Operator = "between",
            Value = JsonSerializer.SerializeToElement(new[] { "2026-01-01" })
        });

        var result = Build(spec, skipped);

        Assert.DoesNotContain("WHERE", result.Sql);
        Assert.Single(skipped);
    }

    [Theory]
    [InlineData("notnull", "IS NOT NULL")]
    [InlineData("isnull", "IS NULL")]
    public void Build_Should_Support_Null_Operators_Without_Params(string op, string sqlOp)
    {
        var spec = NewSpec();
        spec.Dimensions.Add("月份");
        spec.Measures.Add(new ChartMeasureSpec { Field = "费用" });
        spec.Filters.Add(new ChartFilterSpec { Field = "科室", Operator = op, Value = null });

        var result = Build(spec);

        Assert.Contains($"WHERE 科室 {sqlOp}", result.Sql);
        Assert.Empty(result.Parameters);
    }

    [Theory]
    [InlineData(">", ">")]
    [InlineData("<", "<")]
    [InlineData(">=", ">=")]
    [InlineData("<=", "<=")]
    [InlineData("!=", "<>")]
    public void Build_Should_Support_Comparison_Operators(string op, string sqlOp)
    {
        var spec = NewSpec();
        spec.Dimensions.Add("月份");
        spec.Measures.Add(new ChartMeasureSpec { Field = "费用" });
        spec.Filters.Add(new ChartFilterSpec { Field = "费用", Operator = op, Value = 100 });

        var result = Build(spec);

        Assert.Contains($"WHERE 费用 {sqlOp} @p0", result.Sql);
        Assert.Equal(100, result.Parameters[0].Value);
    }

    [Fact]
    public void Build_Should_Skip_Filter_With_Operator_Not_In_Whitelist()
    {
        var skipped = new List<string>();
        var spec = NewSpec();
        spec.Dimensions.Add("月份");
        spec.Measures.Add(new ChartMeasureSpec { Field = "费用" });
        spec.Filters.Add(new ChartFilterSpec { Field = "科室", Operator = "= 1 OR 1=1", Value = "x" });

        var result = Build(spec, skipped);

        Assert.DoesNotContain("WHERE", result.Sql);
        Assert.Contains(skipped, s => s.Contains("操作符"));
    }

    [Fact]
    public void Build_Should_Skip_Filter_With_Invalid_Field_Name()
    {
        var skipped = new List<string>();
        var spec = NewSpec();
        spec.Dimensions.Add("月份");
        spec.Measures.Add(new ChartMeasureSpec { Field = "费用" });
        spec.Filters.Add(new ChartFilterSpec { Field = "科室; DROP TABLE t", Operator = "=", Value = "x" });

        var result = Build(spec, skipped);

        Assert.DoesNotContain("DROP", result.Sql);
        Assert.Contains(skipped, s => s.Contains("不合法"));
    }

    [Fact]
    public void Build_Should_Skip_Filter_Field_Not_In_Dataset_Whitelist()
    {
        var skipped = new List<string>();
        var spec = NewSpec();
        spec.Dimensions.Add("月份");
        spec.Measures.Add(new ChartMeasureSpec { Field = "费用" });
        spec.Filters.Add(new ChartFilterSpec { Field = "密码", Operator = "=", Value = "x" });

        var result = Build(spec, skipped);

        Assert.DoesNotContain("WHERE", result.Sql);
        Assert.Empty(result.Parameters);
        Assert.Contains(skipped, s => s.Contains("密码") && s.Contains("白名单"));
    }

    [Fact]
    public void Build_Should_Skip_Panel_Link_Placeholder_Field()
    {
        // 面板联动使用的占位字段：不在数据集字段中，应跳过而不是拼进SQL导致其它图表报错
        var skipped = new List<string>();
        var spec = NewSpec();
        spec.Dimensions.Add("月份");
        spec.Measures.Add(new ChartMeasureSpec { Field = "费用" });
        spec.Filters.Add(new ChartFilterSpec { Field = "_drill_dim_", Operator = "=", Value = "内科" });

        var result = Build(spec, skipped);

        Assert.DoesNotContain("_drill_dim_", result.Sql);
        Assert.Single(skipped);
    }

    [Fact]
    public void Build_Should_Skip_Dimension_And_Measure_Not_In_Whitelist()
    {
        var skipped = new List<string>();
        var spec = NewSpec();
        spec.Dimensions.Add("不存在的维度");
        spec.Measures.Add(new ChartMeasureSpec { Field = "不存在的度量" });
        spec.Measures.Add(new ChartMeasureSpec { Field = "费用", Agg = "sum" });

        var result = Build(spec, skipped);

        Assert.Equal("SELECT SUM(费用) AS 费用 FROM (SELECT * FROM fact_visit) AS t", result.Sql);
        Assert.Equal(2, skipped.Count);
    }

    [Fact]
    public void Build_Should_Match_Whitelist_Case_Insensitively()
    {
        var spec = NewSpec(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "DeptName" });
        spec.Dimensions.Add("deptname");

        var result = Build(spec);

        Assert.Contains("GROUP BY deptname", result.Sql);
    }

    [Fact]
    public void Build_Should_Skip_Measure_With_Non_Whitelist_Aggregate()
    {
        var skipped = new List<string>();
        var spec = NewSpec();
        spec.Dimensions.Add("科室");
        spec.Measures.Add(new ChartMeasureSpec { Field = "费用", Agg = "DROP" });

        var result = Build(spec, skipped);

        Assert.DoesNotContain("DROP", result.Sql);
        Assert.Contains(skipped, s => s.Contains("聚合函数"));
    }

    [Fact]
    public void Build_Should_Return_Limited_Base_Sql_When_Nothing_Usable()
    {
        var spec = NewSpec();

        var result = Build(spec);

        Assert.Equal("SELECT * FROM fact_visit LIMIT 1000", result.Sql);
    }

    [Fact]
    public void Build_Should_Combine_PreFilters_And_Filters_With_Unique_Param_Names()
    {
        var spec = NewSpec();
        spec.Dimensions.Add("科室");
        spec.Measures.Add(new ChartMeasureSpec { Field = "费用" });
        spec.PreFilters.Add(new ChartFilterSpec { Field = "就诊日期", Operator = ">=", Value = "2026-01-01" });
        spec.Filters.Add(new ChartFilterSpec { Field = "医生", Operator = "=", Value = "王医生" });
        spec.Filters.Add(new ChartFilterSpec { Field = "费用", Operator = ">", Value = 50 });

        var result = Build(spec);

        Assert.Contains("WHERE 就诊日期 >= @p0 AND 医生 = @p1 AND 费用 > @p2 GROUP BY 科室", result.Sql);
        Assert.Equal(new[] { "@p0", "@p1", "@p2" }, result.Parameters.Select(p => p.Name).ToArray());
    }

    [Fact]
    public void Build_Should_Accept_Any_Valid_Field_When_No_Whitelist_Provided()
    {
        var spec = NewSpec(noWhitelist: true);
        spec.Dimensions.Add("任意字段");
        spec.Measures.Add(new ChartMeasureSpec { Field = "任意度量" });

        var result = Build(spec);

        Assert.Contains("GROUP BY 任意字段", result.Sql);
    }
}
