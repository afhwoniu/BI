using System.Text.Json;
using Bi.Application.Charts;
using Bi.Application.Permissions;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// 阶段4 权限基础用例：权限码判定、生效权限计算、最后管理员保护、数据范围规则 → 行级过滤条件、数据集裁决
/// </summary>
public class PermissionRulesTests
{
    // ---------- PermissionCatalog ----------

    [Theory]
    [InlineData(new[] { "*" }, "chart.view", true)]
    [InlineData(new[] { "chart.view" }, "chart.view", true)]
    [InlineData(new[] { "chart.design" }, "chart.view", true)]      // design 隐含 view
    [InlineData(new[] { "datasource.manage" }, "datasource.view", true)]
    [InlineData(new[] { "chart.design" }, "panel.view", false)]
    [InlineData(new[] { "chart.view" }, "chart.design", false)]
    [InlineData(new[] { "chart.view" }, "user.manage", false)]
    [InlineData(new string[] { }, "chart.view", false)]
    [InlineData(new[] { "*" }, "anything.at.all", true)]
    // 跨模块包含：设计数据集要能选数据源；设计图表/面板/报表要能选数据集；设计面板/报表、配预警要能选图表
    [InlineData(new[] { "dataset.design" }, "datasource.view", true)]
    [InlineData(new[] { "alert.manage" }, "datasource.view", true)]
    [InlineData(new[] { "chart.design" }, "dataset.view", true)]
    [InlineData(new[] { "panel.design" }, "dataset.view", true)]
    [InlineData(new[] { "panel.design" }, "chart.view", true)]
    [InlineData(new[] { "report.design" }, "chart.view", true)]
    [InlineData(new[] { "alert.manage" }, "chart.view", true)]
    // 不在包含关系里的不放大
    [InlineData(new[] { "chart.design" }, "datasource.view", false)]
    [InlineData(new[] { "dataset.design" }, "chart.view", false)]
    [InlineData(new[] { "alert.manage" }, "dataset.view", false)]
    public void Satisfies_Should_Follow_Wildcard_And_Implication(string[] granted, string required, bool expected)
        => Assert.Equal(expected, PermissionCatalog.Satisfies(granted, required));

    [Fact]
    public void ParsePermissions_Should_Normalize_And_Drop_Unknown()
    {
        var codes = PermissionCatalog.ParsePermissions("""["Chart.Design", " chart.view ", "nope.xyz", "chart.view"]""");
        Assert.Equal(new[] { "chart.design", "chart.view" }, codes);
        Assert.Empty(PermissionCatalog.ParsePermissions("not json"));
        Assert.Empty(PermissionCatalog.ParsePermissions(null));
    }

    [Fact]
    public void Catalog_Should_Have_Unique_Codes_And_Valid_Presets()
    {
        var codes = PermissionCatalog.Items.Select(i => i.Code).ToList();
        Assert.Equal(codes.Count, codes.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var (code, _, permissions) in PermissionCatalog.PresetRoles)
        {
            Assert.Contains(PermissionCatalog.PresetRoles, p => p.Code == code);
            foreach (var permission in permissions)
                Assert.True(PermissionCatalog.TryNormalize(permission, out _), $"预置角色 {code} 含未知权限 {permission}");
        }
        Assert.Contains(PermissionCatalog.PresetRoles, p => p.Permissions.Contains(PermissionCatalog.All));   // 必须有人能管全部
    }

    // ---------- PermissionService.Build ----------

    [Fact]
    public void Build_Should_Union_Enabled_Role_Permissions()
    {
        var snapshot = PermissionService.Build(7, true, new List<PermissionService.RoleInput>
        {
            new("designer", true, """["chart.design","panel.design"]"""),
            new("viewer", true, """["kpi.view"]"""),
            new("disabledRole", false, """["user.manage"]"""),
        });
        Assert.Equal(new[] { "chart.design", "kpi.view", "panel.design" }, snapshot.Permissions.OrderBy(p => p).ToList());
        Assert.Equal(new[] { "designer", "viewer" }, snapshot.RoleCodes);
        Assert.False(snapshot.Has(PermissionCodes.UserManage));
        Assert.True(snapshot.Has(PermissionCodes.PanelView));
    }

    [Fact]
    public void Build_Should_Collapse_All_When_Any_Role_Has_Wildcard()
    {
        var snapshot = PermissionService.Build(1, true, new List<PermissionService.RoleInput>
        {
            new("admin", true, """["*"]"""),
            new("viewer", true, """["kpi.view"]"""),
        });
        Assert.Equal(new[] { "*" }, snapshot.Permissions);
        Assert.True(snapshot.Has(PermissionCodes.SystemManage));
    }

    [Fact]
    public void Build_Should_Fallback_To_Viewer_Defaults_Without_Roles()
    {
        var snapshot = PermissionService.Build(3, true, new List<PermissionService.RoleInput>());
        Assert.Equal(PermissionCatalog.ViewerDefaults.OrderBy(p => p).ToList(), snapshot.Permissions.OrderBy(p => p).ToList());
        Assert.True(snapshot.Has(PermissionCodes.ChartView));
        Assert.False(snapshot.Has(PermissionCodes.ChartDesign));
        Assert.Empty(snapshot.RoleCodes);
    }

    // ---------- UserAdminRules ----------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("123456")]
    [InlineData("admin123")]
    [InlineData("has space")]
    public void ValidatePassword_Should_Reject_Missing_Or_Weak(string? password)
        => Assert.NotNull(UserAdminRules.ValidatePassword(password, "zhangsan"));

    [Fact]
    public void ValidatePassword_Should_Accept_Strong_And_Reject_Username()
    {
        Assert.Null(UserAdminRules.ValidatePassword("Zy@2026ylx", "zhangsan"));
        Assert.NotNull(UserAdminRules.ValidatePassword("zhangsan", "zhangsan"));
        Assert.NotNull(UserAdminRules.ValidatePassword("a".PadLeft(5, 'x') + new string('b', 60), "zhangsan"));
    }

    [Fact]
    public void UserManagers_Should_Predict_Lockout()
    {
        var rows = new List<UserAdminRules.UserRoleRow>
        {
            new(1, true, 10, true, """["*"]"""),      // admin
            new(2, true, 11, true, """["chart.design"]"""),
            new(3, true, 11, true, """["user.manage"]"""),
            new(4, false, 10, true, """["*"]"""),     // 被停用的账号不算
        };
        Assert.Equal(new long[] { 1, 3 }, UserAdminRules.UserManagers(rows).OrderBy(x => x).ToArray());
        Assert.Equal(new long[] { 1 }, UserAdminRules.UserManagers(rows, excludeUserId: 3).OrderBy(x => x).ToArray());
        Assert.Empty(UserAdminRules.UserManagers(rows, excludeUserId: 1, overrideRole: (11, false, null)));
        Assert.Equal(new long[] { 1 }, UserAdminRules.UserManagers(rows, excludeUserId: 3, overrideRole: (11, true, """["chart.view"]""")));
    }

    [Fact]
    public void Exceeds_Should_Forbid_Granting_What_Caller_Lacks()
    {
        Assert.False(UserAdminRules.Exceeds(new[] { "*" }, new[] { "system.manage" }));
        Assert.False(UserAdminRules.Exceeds(new[] { "chart.design", "user.manage" }, new[] { "chart.view", "user.manage" }));
        Assert.True(UserAdminRules.Exceeds(new[] { "chart.design" }, new[] { "chart.design", "system.manage" }));
        Assert.Equal(new[] { "system.manage" }, UserAdminRules.NewlyAdded(new[] { "chart.design" }, new[] { "chart.design", "system.manage" }));
    }

    [Fact]
    public void ValidateDataRules_Should_Normalize_And_Reject_Bad_Input()
    {
        var error = UserAdminRules.ValidateDataRules(new List<UserAdminRules.DataRuleInput>
        {
            new("org", "subtree", null), new(" dept ", "VALUES", new List<string> { " 内科 ", "内科", "" }), new("dept", "self", null)
        }, out var rules);
        Assert.Null(error);
        Assert.Equal(3, rules.Count);
        Assert.Equal(("dept", "values"), (rules[1].ScopeKind, rules[1].ScopeMode));
        Assert.Equal(new[] { "内科" }, rules[1].Values);

        Assert.NotNull(UserAdminRules.ValidateDataRules(new[] { new UserAdminRules.DataRuleInput("ward", "self", null) }, out _));
        Assert.NotNull(UserAdminRules.ValidateDataRules(new[] { new UserAdminRules.DataRuleInput("org", "everywhere", null) }, out _));
        Assert.NotNull(UserAdminRules.ValidateDataRules(new[] { new UserAdminRules.DataRuleInput("org", "values", new List<string>()) }, out _));
    }

    // ---------- DataPermissionService.Build ----------

    private static readonly List<DataPermissionService.OrgInput> Orgs = new()
    {
        new(1, 0, """["H01"]"""),            // 医共体
        new(2, 1, """["H02"]"""),            // 县医院
        new(3, 1, """["H03"]"""),            // 卫生院甲
        new(4, 3, null),                     // 卫生院甲的科室（没有配置取值）
        new(5, 1, """["H05","H005"]"""),     // 卫生院乙：两个取值
    };

    [Fact]
    public void Build_Should_Return_Nothing_Without_Rules()
    {
        Assert.Empty(DataPermissionService.Build(3, new List<DataPermissionService.RuleInput>(), Orgs));
        Assert.Empty(DataPermissionService.Build(3, null, Orgs));
    }

    [Fact]
    public void Build_Subtree_Should_Collect_Own_And_Children_Values()
    {
        var filters = DataPermissionService.Build(1, new[] { new DataPermissionService.RuleInput("org", "subtree", null) }, Orgs);
        var filter = Assert.Single(filters);
        Assert.Equal("org", filter.ScopeKind);
        Assert.Equal(new[] { "H005", "H01", "H02", "H03", "H05" }, filter.AllowedValues);
        Assert.False(filter.DenyAll);
    }

    [Fact]
    public void Build_Self_And_Values_Should_Union()
    {
        var filters = DataPermissionService.Build(3, new List<DataPermissionService.RuleInput>
        {
            new("org", "self", null),
            new("org", "values", """["H09","H03"]"""),
            new("dept", "values", """["内科"]"""),
        }, Orgs);
        Assert.Equal(2, filters.Count);
        Assert.Equal(new[] { "H03", "H09" }, filters[0].AllowedValues);
        Assert.Equal(new[] { "内科" }, filters[1].AllowedValues);

        // 所在节点没有配置业务取值：受限制但没有可访问的取值（不是"不加过滤"）
        filters = DataPermissionService.Build(4, new[] { new DataPermissionService.RuleInput("dept", "self", null) }, Orgs);
        Assert.True(Assert.Single(filters).DenyAll);
    }

    [Fact]
    public void Build_Should_Deny_When_User_Has_No_Org_Or_Bad_Values()
    {
        var filter = Assert.Single(DataPermissionService.Build(null, new[] { new DataPermissionService.RuleInput("org", "subtree", null) }, Orgs));
        Assert.True(filter.DenyAll);
        filter = Assert.Single(DataPermissionService.Build(2, new[] { new DataPermissionService.RuleInput("org", "values", "broken json") }, Orgs));
        Assert.True(filter.DenyAll);
    }

    [Fact]
    public void Build_Should_Not_Loop_On_Cyclic_Org_Data()
    {
        var cyclic = new List<DataPermissionService.OrgInput> { new(1, 2, """["A"]"""), new(2, 1, """["B"]""") };
        var filter = Assert.Single(DataPermissionService.Build(1, new[] { new DataPermissionService.RuleInput("org", "subtree", null) }, cyclic));
        Assert.Equal(new[] { "A", "B" }, filter.AllowedValues);
    }

    // ---------- PermissionFieldMap / RowPermissionResolver ----------

    [Fact]
    public void PermissionFieldMap_Should_Parse_Normalize_And_Reject_Bad_Json()
    {
        var map = PermissionFieldMap.Parse("""{"org":" 机构名称 ","dept":null,"exemptTables":["dict","DICT","", " "] }""");
        Assert.Equal("机构名称", map.Org);
        Assert.Null(map.Dept);
        Assert.Equal(new[] { "dict" }, map.ExemptTables);
        Assert.False(map.IsEmpty);
        Assert.True(PermissionFieldMap.Parse("{ broken").IsEmpty);
        Assert.True(PermissionFieldMap.Parse(null).IsEmpty);
        Assert.Null(PermissionFieldMap.ToJson(new PermissionFieldMap()));             // 空声明不落库
        Assert.NotNull(PermissionFieldMap.Validate(new PermissionFieldMap { Org = "a; DROP" }));
        Assert.Null(PermissionFieldMap.Validate(new PermissionFieldMap { Org = "org_code", Dept = "科室" }));
    }

    private static Dataset DatasetWith(string? permissionFields, params string[] columns) => new()
    {
        PermissionFields = permissionFields,
        Fields = columns.Select(c => new DatasetField { FieldName = c, DataType = "text" }).ToList()
    };

    [Fact]
    public void ResolveForDataset_Should_Be_Unrestricted_Without_User_Filters()
    {
        var decision = RowPermissionResolver.ResolveForDataset(null, new List<DataPermissionFilter>(), new[] { "a" });
        Assert.False(decision.Denied);
        Assert.Empty(decision.Constraints);
    }

    [Fact]
    public void ResolveForDataset_Should_Produce_Constraints_When_Declared()
    {
        var filters = new List<DataPermissionFilter>
        {
            new() { ScopeKind = "org", AllowedValues = new() { "H03" } },
            new() { ScopeKind = "dept", AllowedValues = new() { "内科", "外科" } },
        };
        var decision = RowPermissionResolver.ResolveForDataset("""{"org":"机构","dept":"科室"}""", filters, new[] { "机构", "科室", "费用" });
        Assert.False(decision.Denied);
        Assert.Equal(2, decision.Constraints.Count);
        Assert.Equal("机构", decision.Constraints[0].Field);
        Assert.Equal(new[] { "内科", "外科" }, decision.Constraints[1].Values);
    }

    [Theory]
    [InlineData(null)]                               // 没声明
    [InlineData("""{"org":"不存在的列"}""")]        // 声明的列不是输出列
    [InlineData("""{"dept":"科室"}""")]             // 声明了科室却没声明机构
    public void ResolveForDataset_Should_Deny_When_Constraint_Cannot_Land(string? permissionFields)
    {
        var filters = new List<DataPermissionFilter> { new() { ScopeKind = "org", AllowedValues = new() { "H03" } } };
        var decision = RowPermissionResolver.ResolveForDataset(permissionFields, filters, new[] { "机构", "科室" });
        Assert.True(decision.Denied);
        Assert.False(string.IsNullOrEmpty(decision.Reason));
    }

    [Fact]
    public void ResolveForDataset_Should_Deny_When_No_Allowed_Values()
    {
        var filters = new List<DataPermissionFilter> { new() { ScopeKind = "org", AllowedValues = new List<string>() } };
        var decision = RowPermissionResolver.ResolveForDataset("""{"org":"机构"}""", filters, new[] { "机构" });
        Assert.True(decision.Denied);
    }

    [Fact]
    public void ResolveForDatasource_Should_Require_Every_Restricted_Kind()
    {
        var filters = new List<DataPermissionFilter> { new() { ScopeKind = "dept", AllowedValues = new() { "内科" } } };
        Assert.True(RowPermissionResolver.ResolveForDatasource("""{"org":"org_code"}""", filters).Denied);
        Assert.False(RowPermissionResolver.ResolveForDatasource("""{"org":"org_code","dept":"dept_code"}""", filters).Denied);
        Assert.False(RowPermissionResolver.ResolveForDatasource(null, new List<DataPermissionFilter>()).Denied);
    }

    [Fact]
    public void WrapDatasetSql_Should_Add_Parameterized_Row_Filter()
    {
        var parameters = new List<BusinessSqlParam>();
        var filters = new List<DataPermissionFilter> { new() { ScopeKind = "org", AllowedValues = new() { "H03", "H05" } } };
        var sql = RowPermissionResolver.WrapDatasetSql("SELECT * FROM visit;", """{"org":"机构"}""", filters, "mysql", parameters);

        Assert.Equal("SELECT * FROM (SELECT * FROM visit) AS t WHERE t.机构 IN (@__rpv_0_0, @__rpv_0_1)", sql);
        Assert.Equal(new object?[] { "H03", "H05" }, parameters.Select(p => p.Value).ToArray());

        var pg = RowPermissionResolver.WrapDatasetSql("SELECT * FROM visit", """{"org":"机构"}""", filters, "postgres", new List<BusinessSqlParam>());
        Assert.Contains("CAST(t.机构 AS TEXT) IN (@__rpv_0_0, @__rpv_0_1)", pg);

        var denied = Assert.Throws<RowPermissionDeniedException>(() =>
            RowPermissionResolver.WrapDatasetSql("SELECT 1", null, filters, "mysql", new List<BusinessSqlParam>()));
        Assert.Contains("机构", denied.Message);
    }

    // ---------- 与查询引擎的衔接 ----------

    [Fact]
    public void Engine_Should_Apply_Row_Constraint_And_Pass_Enforced_Check()
    {
        var dataset = DatasetWith("""{"org":"机构","dept":"科室"}""", "机构", "科室", "费用");
        var filters = new List<DataPermissionFilter>
        {
            new() { ScopeKind = "org", AllowedValues = new() { "H03" } },
            new() { ScopeKind = "dept", AllowedValues = new() { "内科", "外科" } },
        };
        var external = new List<ChartFilterSpec>();
        var decision = ChartRowPermission.ApplyAsync(new StubDataPermission(filters), dataset, 9, external).GetAwaiter().GetResult();

        Assert.False(decision.Denied);
        Assert.Equal(2, external.Count);
        Assert.All(external, f => Assert.Equal("in", f.Operator));

        var spec = new ChartSpecV2();
        spec.Dimensions.Add(new ChartSpecDimension { Field = "科室" });
        spec.Measures.Add(new ChartSpecMeasure { Field = "费用", Agg = "sum" });
        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT * FROM visit", "mysql", external, ChartRowPermissionTestHelpers.Allowed(dataset));
        Assert.Contains("WHERE 机构 IN (@p0) AND 科室 IN (@p1, @p2)", plan.MainSql);
        Assert.True(ChartRowPermission.IsEnforced(plan, decision));

        // 约束被引擎跳过（例如字段不在白名单里）时，兜底核对必须报"没生效"
        var skipped = ChartQueryEngine.BuildPlan(spec, "SELECT * FROM visit", "mysql", external, new HashSet<string>());
        Assert.False(ChartRowPermission.IsEnforced(skipped, decision));

        // 不能只数参数个数：行级约束一条没进 WHERE，但用户自带的筛选凑出了 3 个参数，不能判为"已生效"
        var userFilters = new List<ChartFilterSpec>
        {
            new() { Field = "科室", Operator = "in", Value = JsonSerializer.SerializeToElement(new[] { "内科", "外科", "骨科" }) },
        };
        var padded = ChartQueryEngine.BuildPlan(spec, "SELECT * FROM visit", "mysql", userFilters, new HashSet<string> { "科室" });
        Assert.Equal(3, padded.Parameters.Count);
        Assert.False(ChartRowPermission.IsEnforced(padded, decision));

        // 标记只能由服务端设置：JSON 里带上也无效
        var forged = JsonSerializer.Deserialize<ChartFilterSpec>("""{"field":"机构","operator":"in","isRowPermission":true,"value":["H03"]}""")!;
        Assert.False(forged.IsRowPermission);
        var forgedPlan = ChartQueryEngine.BuildPlan(spec, "SELECT * FROM visit", "mysql", new List<ChartFilterSpec> { forged }, new HashSet<string> { "机构" });
        Assert.Equal(0, forgedPlan.RowPermissionFilters);
    }

    [Fact]
    public void Engine_Fallback_Should_Not_Bypass_Filters()
    {
        // 没有可用维度/度量时退化为"基础 SQL 限行"：筛选条件仍然要生效
        var spec = new ChartSpecV2();
        spec.Dimensions.Add(new ChartSpecDimension { Field = "不存在的列" });
        var external = new List<ChartFilterSpec> { new() { Field = "机构", Operator = "in", Value = JsonSerializer.SerializeToElement(new[] { "H03" }) } };
        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT * FROM visit", "mysql", external, new HashSet<string> { "机构" });
        Assert.Equal("SELECT * FROM (SELECT * FROM visit) AS t WHERE 机构 IN (@p0) LIMIT 1000", plan.MainSql);
        Assert.Single(plan.Parameters);

        // 没有筛选时与旧行为一致
        var plain = ChartQueryEngine.BuildPlan(spec, "SELECT * FROM visit", "mysql", null, new HashSet<string>());
        Assert.Equal("SELECT * FROM visit LIMIT 1000", plain.MainSql);
    }

    private sealed class StubDataPermission(List<DataPermissionFilter> filters) : IDataPermissionService
    {
        public Task<List<DataPermissionFilter>> GetUserFiltersAsync(long? userId, CancellationToken ct = default)
            => Task.FromResult(filters);
    }
}

internal static class ChartRowPermissionTestHelpers
{
    public static HashSet<string> Allowed(Dataset dataset)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in dataset.Fields) set.Add(field.FieldName);
        return set;
    }
}
