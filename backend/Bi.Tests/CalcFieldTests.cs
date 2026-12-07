// 阶段7 计算字段 单元测试：解析/校验/包装、公式度量展开与白名单
using System.Text.Json;
using Bi.Application.Charts;
using Bi.Application.Permissions;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Xunit;

namespace Bi.Tests;

public class CalcFieldTests
{
    // ---------- DatasetCalcFields ----------

    [Fact]
    public void CalcFields_Parse_And_Validate()
    {
        var json = """[{"name":"金额分段","expr":"CASE WHEN amount > 100 THEN '高' ELSE '低' END"},{"name":"姓名","expr":"doctor_name"}]""";
        var fields = DatasetCalcFields.Parse(json);
        Assert.Equal(2, fields.Count);
        Assert.Equal("金额分段", fields[0].Name);

        Assert.Empty(DatasetCalcFields.Parse(null));
        Assert.Empty(DatasetCalcFields.Parse("not json"));

        // 合法
        Assert.Null(DatasetCalcFields.Validate(json, new[] { "amount", "doctor_name" }));
        // 名称非法
        Assert.Contains("不合法", DatasetCalcFields.Validate("""[{"name":"a b","expr":"1"}]""", Array.Empty<string>()));
        // 重名（与基础输出列）
        Assert.Contains("重名", DatasetCalcFields.Validate("""[{"name":"amount","expr":"1"}]""", new[] { "amount" }));
        // 重复
        Assert.Contains("重复", DatasetCalcFields.Validate("""[{"name":"x","expr":"1"},{"name":"x","expr":"2"}]""", Array.Empty<string>()));
        // 分号
        Assert.Contains("分号", DatasetCalcFields.Validate("""[{"name":"x","expr":"1; DROP"}]""", Array.Empty<string>()));
        // 注释
        Assert.Contains("注释", DatasetCalcFields.Validate("""[{"name":"x","expr":"1 -- c"}]""", Array.Empty<string>()));
        // 空表达式
        Assert.Contains("为空", DatasetCalcFields.Validate("""[{"name":"x","expr":"  "}]""", Array.Empty<string>()));
    }

    [Fact]
    public void CalcFields_Wrap_Should_Add_Expression_Columns()
    {
        var fields = new List<DatasetCalcField>
        {
            new() { Name = "年龄段", Expr = "CASE WHEN age > 60 THEN '老' ELSE '中' END" }
        };
        var wrapped = DatasetCalcFields.Wrap("SELECT * FROM visit", fields, "postgres");
        Assert.Contains("""SELECT * FROM (SELECT t.*, CASE WHEN age > 60 THEN '老' ELSE '中' END AS "年龄段" FROM (SELECT * FROM visit) AS t) AS __bi_cf""", wrapped);

        var mysql = DatasetCalcFields.Wrap("SELECT 1", fields, "mysql");
        Assert.Contains("`年龄段`", mysql);
        var sqlserver = DatasetCalcFields.Wrap("SELECT 1", fields, "sqlserver");
        Assert.Contains("[年龄段]", sqlserver);

        Assert.Equal("SELECT * FROM visit", DatasetCalcFields.Wrap("SELECT * FROM visit", new List<DatasetCalcField>(), "postgres"));
    }

    [Fact]
    public void Prepare_Should_Pass_Through_Without_Calc()
    {
        var ds = new Dataset { SqlText = "SELECT 1" };
        var (sql, names) = DatasetCalcFields.Prepare(ds, "postgres");
        Assert.Equal("SELECT 1", sql);
        Assert.Empty(names);

        ds.CalcFields = """[{"name":"x","expr":"1 + 1"}]""";
        var (sql2, names2) = DatasetCalcFields.Prepare(ds, "postgres");
        Assert.Contains("1 + 1", sql2);
        Assert.Equal(new List<string> { "x" }, names2);
    }

    // ---------- 公式度量 ----------

    private static ChartQueryPlan BuildPlanOf(ChartSpecV2 spec) => ChartQueryEngine.BuildPlan(spec, "SELECT * FROM t", "mysql", null, null);

    [Fact]
    public void Formula_Measure_Should_Expand_Referenced_Aggregates()
    {
        var spec = new ChartSpecV2();
        spec.Measures.Add(new ChartSpecMeasure { Field = "amount", Alias = "总费用", Agg = "sum" });
        spec.Measures.Add(new ChartSpecMeasure { Field = "visit_no", Alias = "就诊人次", Agg = "count_distinct" });
        spec.Measures.Add(new ChartSpecMeasure { Field = "", Alias = "人均费用", Agg = "formula", Formula = "[[总费用]] / NULLIF([[就诊人次]], 0)" });

        var plan = BuildPlanOf(spec);
        Assert.Contains("SUM(amount) AS 总费用", plan.MainSql);
        Assert.Contains("COUNT(DISTINCT visit_no) AS 就诊人次", plan.MainSql);
        // 公式展开成对应聚合 SQL（按当前粒度重新聚合），且除零由 NULLIF 保护
        Assert.Contains("AS 人均费用", plan.MainSql);
        Assert.Contains("(SUM(amount)) / NULLIF(", plan.MainSql);
        Assert.Contains("(COUNT(DISTINCT visit_no))", plan.MainSql);
        Assert.DoesNotContain("formula", plan.MainSql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Formula_Measure_Unknown_Ref_Should_Be_Skipped()
    {
        var spec = new ChartSpecV2();
        spec.Measures.Add(new ChartSpecMeasure { Field = "amount", Alias = "总费用", Agg = "sum" });
        spec.Measures.Add(new ChartSpecMeasure { Field = "", Alias = "人均", Agg = "formula", Formula = "[[不存在]] / 2" });
        var plan = BuildPlanOf(spec);
        Assert.Contains(plan.Skipped, s => s.Contains("不存在的度量"));
        Assert.DoesNotContain("人均", plan.MainSql);
    }

    [Theory]
    [InlineData("[[总费用]]; DROP TABLE x")]
    [InlineData("[[总费用]] -- 注释")]
    [InlineData("SUM(amount) + 1")]           // 没有引用任何度量
    [InlineData("[[总费用]] + unknown_fn(1)")] // 白名单外的函数
    public void Formula_Measure_Illegal_Should_Be_Skipped(string formula)
    {
        var spec = new ChartSpecV2();
        spec.Measures.Add(new ChartSpecMeasure { Field = "amount", Alias = "总费用", Agg = "sum" });
        spec.Measures.Add(new ChartSpecMeasure { Field = "", Alias = "计算", Agg = "formula", Formula = formula });
        var plan = BuildPlanOf(spec);
        Assert.NotEmpty(plan.Skipped.Where(s => s.Contains("计算度量")));
        // SQL 里没有公式产物（只有普通度量）
        Assert.DoesNotContain("unknown_fn", plan.MainSql);
        Assert.DoesNotContain("DROP", plan.MainSql);
    }
}
