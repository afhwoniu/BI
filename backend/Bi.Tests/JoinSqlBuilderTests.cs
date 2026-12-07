using Xunit;

namespace Bi.Tests;

/// <summary>
/// 阶段8 可视化表关联：JoinSqlBuilder 的元数据校验、方言引号、重名输出改名、关联顺序校验、同名关联推荐
/// </summary>
public class JoinSqlBuilderTests
{
    private static readonly Dictionary<string, IReadOnlyCollection<string>> Meta = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ab_outfee"] = new[] { "visit_no", "hospital_name", "deptcode", "amount", "charge_time" },
        ["mdm_department"] = new[] { "deptcode", "deptname", "parentcode", "isdeleted" },
        ["mdm_hospital"] = new[] { "hospital_code", "hospital_name" }
    };

    private static Bi.Application.Sql.JoinBuildResult Build(
        List<Bi.Application.Sql.JoinTableRef> tables,
        List<Bi.Application.Sql.JoinRelation> relations,
        List<Bi.Application.Sql.JoinOutputColumn> outputs, string dbType = "postgres")
        => Bi.Application.Sql.JoinSqlBuilder.Build(
            new Bi.Application.Sql.JoinDefinition { Tables = tables, Relations = relations, Outputs = outputs },
            t => Meta.TryGetValue(t, out var cols) ? cols : Array.Empty<string>(),
            dbType);

    private static List<Bi.Application.Sql.JoinOutputColumn> Outputs(params (string Table, string Column)[] cols)
        => cols.Select(c => new Bi.Application.Sql.JoinOutputColumn { Table = c.Table, Column = c.Column }).ToList();

    [Fact]
    public void Build_Should_Generate_Quoted_Select_Join()
    {
        var result = Build(
            new() { new("ab_outfee"), new("mdm_department") },
            new() { new() { JoinType = "left", LeftTable = "ab_outfee", LeftColumn = "deptcode", RightTable = "mdm_department", RightColumn = "deptcode" } },
            Outputs(("ab_outfee", "visit_no"), ("ab_outfee", "amount"), ("mdm_department", "deptname")));

        Assert.Empty(result.Warnings);
        var expected = "SELECT t0.\"visit_no\" AS \"visit_no\", t0.\"amount\" AS \"amount\", t1.\"deptname\" AS \"deptname\""
            + " FROM \"ab_outfee\" t0 LEFT JOIN \"mdm_department\" t1 ON t0.\"deptcode\" = t1.\"deptcode\"";
        Assert.Equal(expected, result.Sql.TrimEnd());
        Assert.Equal(new[] { "visit_no", "amount", "deptname" }, result.Columns);
    }

    [Fact]
    public void Build_Should_Use_Dialect_Quoting()
    {
        var result = Build(
            new() { new("ab_outfee") }, new(),
            Outputs(("ab_outfee", "amount")), "mysql");
        Assert.Contains("`ab_outfee`", result.Sql);
        Assert.Contains("`amount`", result.Sql);
    }

    [Fact]
    public void Duplicate_Output_Names_Should_Be_Renamed_With_Warning()
    {
        var result = Build(
            new() { new("ab_outfee"), new("mdm_hospital") },
            new() { new() { JoinType = "inner", LeftTable = "ab_outfee", LeftColumn = "hospital_name", RightTable = "mdm_hospital", RightColumn = "hospital_name" } },
            Outputs(("ab_outfee", "hospital_name"), ("mdm_hospital", "hospital_name")));

        Assert.Single(result.Warnings);
        Assert.Contains("自动改名", result.Warnings[0]);
        Assert.Equal(new[] { "hospital_name", "hospital_name_2" }, result.Columns);
        Assert.Contains("t1.\"hospital_name\" AS \"hospital_name_2\"", result.Sql);
    }

    [Fact]
    public void Unknown_Table_Column_Should_Be_Rejected()
    {
        var r1 = Build(new() { new("nope") }, new(), Outputs(("nope", "x")));
        Assert.Contains("不存在", r1.Warnings.FirstOrDefault() ?? string.Empty);

        var r2 = Build(new() { new("ab_outfee") }, new(), Outputs(("ab_outfee", "not_a_col")));
        Assert.Contains("没有列", r2.Warnings.FirstOrDefault() ?? string.Empty);
    }

    [Fact]
    public void Relation_Out_Of_Order_Should_Be_Rejected()
    {
        // 表3 依赖表2，但表2 在它之后才被关联
        var result = Build(
            new() { new("ab_outfee"), new("mdm_hospital"), new("mdm_department") },
            new()
            {
                new() { JoinType = "left", LeftTable = "mdm_hospital", LeftColumn = "hospital_code", RightTable = "mdm_department", RightColumn = "deptcode" },
                new() { JoinType = "left", LeftTable = "ab_outfee", LeftColumn = "hospital_name", RightTable = "mdm_hospital", RightColumn = "hospital_name" }
            },
            Outputs(("ab_outfee", "visit_no")));
        Assert.Contains("从主表出发", result.Warnings.FirstOrDefault() ?? string.Empty);
        Assert.Empty(result.Sql);
    }

    [Fact]
    public void Bad_Join_Type_And_Bad_Identifiers_Should_Be_Rejected()
    {
        var r1 = Build(new() { new("ab_outfee"), new("mdm_department") },
            new() { new() { JoinType = "full", LeftTable = "ab_outfee", LeftColumn = "deptcode", RightTable = "mdm_department", RightColumn = "deptcode" } },
            Outputs(("ab_outfee", "visit_no")));
        Assert.Contains("不支持", r1.Warnings.FirstOrDefault() ?? string.Empty);

        var r2 = Build(new() { new("ab_outfee") }, new(), Outputs(("ab_outfee", "a; b")));
        Assert.Contains("不合法", r2.Warnings.FirstOrDefault() ?? string.Empty);
    }

    [Fact]
    public void RecommendRelations_Should_Match_Same_Named_Columns_And_Skip_Generic()
    {
        var recs = Bi.Application.Sql.JoinSqlBuilder.RecommendRelations(Meta["ab_outfee"], Meta["mdm_department"]);
        Assert.Equal(new[] { "deptcode" }, recs.Select(r => r.LeftColumn).ToArray());
    }
}
