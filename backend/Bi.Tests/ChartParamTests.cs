using System.Text.Json;
using Bi.Application.Charts;
using Bi.Application.Permissions;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// 阶段5 参数统一用例：数据集参数字段映射、参数 → 字段筛选（时间区间/机构节点翻译与数据范围核对/自定义字段）、必填缺失
/// </summary>
public class ChartParamTests
{
    private static JsonElement Json(string s) => JsonSerializer.SerializeToElement(s);
    private static string Raw(object? value) => ((JsonElement)value!).GetRawText();

    /// <summary>筛选取值（数组展开成字符串列表；与进查询引擎的值一致，不依赖 JSON 原文的转义方式）</summary>
    private static List<string> ValuesOf(object? value)
    {
        var el = (JsonElement)value!;
        return el.ValueKind == JsonValueKind.Array
            ? el.EnumerateArray().Select(x => x.ToString()).ToList()
            : new List<string> { el.ToString() };
    }
    private static JsonElement JsonArr(params object[] items) => JsonSerializer.SerializeToElement(items);

    private static Dataset DatasetOf(params (string Name, string Type, string Role)[] fields) => new()
    {
        Fields = fields.Select(f => new DatasetField { FieldName = f.Name, DataType = f.Type, Role = f.Role }).ToList()
    };

    private static List<DataPermissionService.OrgInput> Orgs() => new()
    {
        new(1, 0, """["医共体医院A","医共体医院B"]"""),
        new(2, 1, """["医共体医院A"]"""),
        new(3, 1, """["医共体医院B"]"""),
        new(4, 0, null),
        new(9, 0, """["内科","外科"]"""),
    };

    private static ChartParamOutcome Resolve(
        Dataset dataset, params ChartParamInput[] inputs)
        => ChartParamCore.Resolve(inputs, DatasetParamMap.Parse(dataset.ParamSchema),
            dataset.Fields.Select(f => f.FieldName).ToList(),
            PermissionFieldMap.Parse(dataset.PermissionFields),
            dataset.Fields.FirstOrDefault(f => f.Role == "date")?.FieldName,
            Orgs(), new List<DataPermissionFilter>(), null, dataset.Fields.ToList());

    // ---------- DatasetParamMap ----------

    [Fact]
    public void ParamMap_Should_Parse_And_Fall_Back_By_Role()
    {
        var map = DatasetParamMap.Parse("""{"roles":[{"key":"time","field":"charge_time"},{"key":"doctor","field":"doctor_name"}]}""");
        Assert.Equal("charge_time", map.FieldFor("time"));
        Assert.Equal("doctor_name", map.FieldFor("DOCTOR"));   // 不区分大小写
        Assert.Null(map.FieldFor("dept"));

        Assert.Null(DatasetParamMap.Parse("not json").FieldFor("time"));
        Assert.Null(DatasetParamMap.Parse(null).FieldFor("time"));
    }

    [Theory]
    [InlineData("""{"roles":[{"key":"","field":"a"}]}""", "参数角色")]
    [InlineData("""{"roles":[{"key":"time","field":""}]}""", "没有选择字段")]
    [InlineData("""{"roles":[{"key":"time","field":"a b"}]}""", "不合法")]
    [InlineData("""{"roles":[{"key":"time","field":"a"},{"key":"TIME","field":"b"}]}""", "重复")]
    [InlineData("not json", "JSON")]
    public void ParamMap_Validate_Should_Reject_Bad_Declarations(string json, string expected)
    {
        var error = DatasetParamMap.Validate(json);
        Assert.NotNull(error);
        Assert.Contains(expected, error);
    }

    [Fact]
    public void ParamMap_Validate_Should_Accept_Empty_And_Valid()
    {
        Assert.Null(DatasetParamMap.Validate(null));
        Assert.Null(DatasetParamMap.Validate("  "));
        Assert.Null(DatasetParamMap.Validate("""{"roles":[{"key":"time","field":"charge_time"}]}"""));
    }

    // ---------- 时间参数 ----------

    [Fact]
    public void Time_Param_Should_Build_HalfOpen_Range_Including_Full_Last_Day()
    {
        var ds = DatasetOf(("charge_time", "timestamp", "date"), ("dept_name", "text", "dim"));
        var outcome = Resolve(ds, new ChartParamInput { Key = "time", Role = "time", Value = Json("2026-02-01,2026-02-28") });

        Assert.Null(outcome.Error);
        Assert.Empty(outcome.Pending);
        // 两条条件：>= 开始日 且 < 结束日次日（带时分秒的列也含结束日全天；参数中心的边界约定）
        Assert.Equal(2, outcome.Filters.Count);
        Assert.Equal("charge_time", outcome.Filters[0].Field);
        Assert.Equal(">=", outcome.Filters[0].Operator);
        Assert.Equal("2026-02-01", outcome.Filters[0].Value?.ToString());
        Assert.Equal("charge_time", outcome.Filters[1].Field);
        Assert.Equal("<", outcome.Filters[1].Operator);
        Assert.Equal("2026-03-01", outcome.Filters[1].Value?.ToString());
    }

    [Fact]
    public void Time_Param_Should_Swap_Reversed_Range_And_Treat_Single_Day_As_Range()
    {
        var ds = DatasetOf(("d", "date", "date"));
        var range = Resolve(ds, new ChartParamInput { Key = "t", Role = "time", Value = JsonArr("2026-03-10", "2026-03-01") });
        Assert.Equal(2, range.Filters.Count);
        Assert.Equal("2026-03-01", range.Filters[0].Value?.ToString());
        Assert.Equal("2026-03-11", range.Filters[1].Value?.ToString());   // 单日/结束日的次日

        var single = Resolve(ds, new ChartParamInput { Key = "t", Role = "time", Value = Json("2026-03-05") });
        Assert.Equal(2, single.Filters.Count);
        Assert.Equal("2026-03-05", single.Filters[0].Value?.ToString());
        Assert.Equal("2026-03-06", single.Filters[1].Value?.ToString());
    }

    [Fact]
    public void Time_Param_Invalid_Value_Should_Be_Skipped_With_Hint()
    {
        var ds = DatasetOf(("d", "date", "date"));
        var outcome = Resolve(ds, new ChartParamInput { Key = "t", Role = "time", Value = Json("不是日期") });
        Assert.Null(outcome.Error);
        Assert.Empty(outcome.Filters);
        Assert.Contains(outcome.Hints, h => h.Contains("无法解析"));
    }

    [Fact]
    public void Time_Param_CurrentMonth_Default()
    {
        var ds = DatasetOf(("d", "date", "date"));
        var outcome = Resolve(ds, new ChartParamInput { Key = "t", Role = "time", Required = true, DefaultSource = "currentMonth" });
        Assert.Null(outcome.Error);
        Assert.Empty(outcome.Pending);
        Assert.Equal(2, outcome.Filters.Count);
        Assert.Equal(DateTime.Today.ToString("yyyy-MM-01"), outcome.Filters[0].Value?.ToString());
        Assert.Equal(DateTime.Today.AddDays(1).ToString("yyyy-MM-dd"), outcome.Filters[1].Value?.ToString()); // < 次日
    }

    // ---------- 机构/科室参数 ----------

    [Fact]
    public void Org_Param_Should_Expand_Subtree_And_Translate_Values()
    {
        var ds = DatasetOf(("hospital_name", "text", "dim"), ("charge_time", "timestamp", "date"));
        ds.PermissionFields = """{"org":"hospital_name"}""";
        var outcome = Resolve(ds, new ChartParamInput { Key = "org", Role = "org", Value = Json("1") }); // 根节点 → 下级并集

        Assert.Null(outcome.Error);
        var f = outcome.Filters.Single();
        Assert.Equal("hospital_name", f.Field);
        Assert.Equal("in", f.Operator);
        var values = ValuesOf(f.Value);
        Assert.Contains("医共体医院A", values);
        Assert.Contains("医共体医院B", values);
    }

    [Fact]
    public void Org_Param_Should_Fall_Back_To_Permission_Org_Column()
    {
        var ds = DatasetOf(("机构", "text", "dim"));
        ds.PermissionFields = """{"org":"机构"}""";
        var outcome = Resolve(ds, new ChartParamInput { Key = "org", Role = "org", Value = Json("2") });
        Assert.Equal("机构", outcome.Filters.Single().Field);
    }

    [Fact]
    public void Org_Param_Missing_Node_Or_Empty_Values_Should_Be_Rejected()
    {
        var ds = DatasetOf(("hospital_name", "text", "dim"));
        ds.PermissionFields = """{"org":"hospital_name"}""";
        var missing = Resolve(ds, new ChartParamInput { Key = "org", Role = "org", Value = Json("999") });
        Assert.NotNull(missing.Error);
        Assert.Contains("不存在", missing.Error);

        var noValues = Resolve(ds, new ChartParamInput { Key = "org", Role = "org", Value = Json("4") }); // 节点存在但没配业务取值
        Assert.NotNull(noValues.Error);
        Assert.Contains("业务取值", noValues.Error);
    }

    [Fact]
    public void Org_Param_Out_Of_Data_Scope_Should_Be_Rejected_Not_Intersected()
    {
        var ds = DatasetOf(("hospital_name", "text", "dim"));
        var userFilters = new List<DataPermissionFilter> { new() { ScopeKind = "org", AllowedValues = new() { "医共体医院B" } } };
        var outcome = ChartParamCore.Resolve(
            new[] { new ChartParamInput { Key = "org", Role = "org", Value = Json("2") } }, // A 医院，超出 B 账号的范围
            DatasetParamMap.Empty, new[] { "hospital_name" }, PermissionFieldMap.Parse("""{"org":"hospital_name"}"""), null,
            Orgs(), userFilters, null, ds.Fields.ToList());

        Assert.NotNull(outcome.Error);
        Assert.Contains("数据范围", outcome.Error);
        Assert.Empty(outcome.Filters);
    }

    [Fact]
    public void Org_Param_Within_Data_Scope_Should_Pass()
    {
        var ds = DatasetOf(("hospital_name", "text", "dim"));
        var userFilters = new List<DataPermissionFilter> { new() { ScopeKind = "org", AllowedValues = new() { "医共体医院A" } } };
        var outcome = ChartParamCore.Resolve(
            new[] { new ChartParamInput { Key = "org", Role = "org", Value = Json("2") } },
            DatasetParamMap.Empty, new[] { "hospital_name" }, PermissionFieldMap.Parse("""{"org":"hospital_name"}"""), null,
            Orgs(), userFilters, null, ds.Fields.ToList());

        Assert.Null(outcome.Error);
        Assert.Single(outcome.Filters);
    }

    [Fact]
    public void Org_Param_CurrentUserOrg_Default_Uses_Token_Org_Not_Input()
    {
        var ds = DatasetOf(("hospital_name", "text", "dim"));
        ds.PermissionFields = """{"org":"hospital_name"}""";
        // 就算调用方伪造了别的默认值，也只按登录令牌的 orgId 解析
        var outcome = ChartParamCore.Resolve(
            new[] { new ChartParamInput { Key = "org", Role = "org", DefaultSource = "currentUserOrg", DefaultValue = "999" } },
            DatasetParamMap.Empty, new[] { "hospital_name" }, PermissionFieldMap.Parse("""{"org":"hospital_name"}"""), null,
            Orgs(), new List<DataPermissionFilter>(), userOrgId: 3, ds.Fields.ToList());

        Assert.Null(outcome.Error);
        Assert.Equal(new List<string> { "医共体医院B" }, ValuesOf(outcome.Filters.Single().Value));
    }

    // ---------- 解析服务：「当前用户所在机构」的默认值 ----------

    private sealed class TestBiDbContext : BiDbContext
    {
        public TestBiDbContext(DbContextOptions<BiDbContext> options) : base(options) { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<KnowledgeChunk>().Ignore(e => e.Embedding);
        }
    }

    private static TestBiDbContext CreateDb()
        => new(new DbContextOptionsBuilder<BiDbContext>()
            .UseInMemoryDatabase($"bi-chart-param-{Guid.NewGuid():N}").Options);

    [Fact]
    public async Task Resolver_CurrentUserOrg_Default_Follows_The_Accounts_Organization()
    {
        // 账号 7 属于组织节点 42：默认值按 42 解析；以前把账号 ID 7 当成组织节点，节点不存在直接报错
        await using var db = CreateDb();
        db.Orgs.Add(new SysOrg { Id = 42, OrgCode = "H005", OrgName = "医共体医院B", DataValues = """["医共体医院B"]""" });
        db.SysUsers.Add(new SysUser { Id = 7, Username = "zhang", OrgId = 42 });
        await db.SaveChangesAsync();
        var dataset = DatasetOf(("hospital_name", "text", "dim"));
        dataset.PermissionFields = """{"org":"hospital_name"}""";

        var outcome = await new ChartParamResolver(db).ResolveAsync(
            [new ChartParamInput { Key = "org", Role = "org", DefaultSource = "currentUserOrg" }],
            dataset, new List<DataPermissionFilter>(), userId: 7);

        Assert.Null(outcome.Error);
        Assert.Equal(new List<string> { "医共体医院B" }, ValuesOf(outcome.Filters.Single().Value));
    }

    [Fact]
    public async Task Resolver_CurrentUserOrg_Default_Without_An_Organization_Reports_Why()
    {
        // 账号没有所属组织（或匿名访问）：说明原因，不悄悄放行成全量数据
        await using var db = CreateDb();
        db.SysUsers.Add(new SysUser { Id = 8, Username = "noorg", OrgId = null });
        await db.SaveChangesAsync();
        var dataset = DatasetOf(("hospital_name", "text", "dim"));
        dataset.PermissionFields = """{"org":"hospital_name"}""";

        foreach (var userId in new long?[] { 8, null })
        {
            var outcome = await new ChartParamResolver(db).ResolveAsync(
                [new ChartParamInput { Key = "org", Role = "org", DefaultSource = "currentUserOrg" }],
                dataset, new List<DataPermissionFilter>(), userId);

            Assert.Contains("没有所属组织", outcome.Error);
            Assert.Empty(outcome.Filters);
        }
    }

    [Fact]
    public void Org_Param_Integer_Column_Should_Produce_Number_Parameters()
    {
        var ds = DatasetOf(("org_code", "integer", "dim"));
        var orgs = new List<DataPermissionService.OrgInput> { new(7, 0, "[101,102]") };
        var outcome = ChartParamCore.Resolve(
            new[] { new ChartParamInput { Key = "org", Role = "org", Value = Json("7") } },
            DatasetParamMap.Empty, new[] { "org_code" }, PermissionFieldMap.Parse("""{"org":"org_code"}"""), null,
            orgs, new List<DataPermissionFilter>(), null, ds.Fields.ToList());
        Assert.Null(outcome.Error);
        Assert.Equal(new long[] { 101, 102 }, ((JsonElement)outcome.Filters.Single().Value!).EnumerateArray().Select(x => x.GetInt64()).ToArray());
    }

    // ---------- 自定义参数与字段解析 ----------

    [Fact]
    public void Custom_Param_Should_Use_Manual_Field_Then_Dataset_Map()
    {
        var ds = DatasetOf(("doctor_name", "text", "dim"));
        ds.ParamSchema = """{"roles":[{"key":"doctor","field":"doctor_name"}]}""";

        var manual = Resolve(ds, new ChartParamInput { Key = "fr_doc", Role = "doctor", Field = "doctor_name", Value = Json("张三") });
        var f = manual.Filters.Single();
        Assert.Equal("doctor_name", f.Field);
        Assert.Equal("=", f.Operator);

        var mapped = Resolve(ds, new ChartParamInput { Key = "doctor", Role = "doctor", Value = JsonArr("张三", "李四") });
        var mf = mapped.Filters.Single();
        Assert.Equal("in", mf.Operator);
        Assert.Equal(new List<string> { "张三", "李四" }, ValuesOf(mf.Value));
    }

    [Fact]
    public void Custom_Param_Unbound_Field_Should_Hint_Or_Pend()
    {
        var ds = DatasetOf(("dept_name", "text", "dim"));
        var hinted = Resolve(ds, new ChartParamInput { Key = "fr_x", Role = "custom", Value = Json("v") });
        Assert.Empty(hinted.Filters);
        Assert.Contains(hinted.Hints, h => h.Contains("没有可用的字段"));

        var pended = Resolve(ds, new ChartParamInput { Key = "fr_x", Role = "custom", Required = true, Label = "医生" });
        Assert.Empty(pended.Filters);
        Assert.Contains("医生", pended.Pending);
    }

    [Fact]
    public void Bound_Field_Not_In_Columns_Should_Be_Rejected()
    {
        var ds = DatasetOf(("dept_name", "text", "dim"));
        var outcome = Resolve(ds, new ChartParamInput { Key = "x", Role = "custom", Field = "not_a_column", Value = Json("v") });
        Assert.NotNull(outcome.Error);
        Assert.Contains("不是数据集的输出列", outcome.Error);
    }

    [Fact]
    public void Required_Param_Without_Value_Should_Pend_And_Not_Query()
    {
        var ds = DatasetOf(("dept_name", "text", "dim"));
        var outcome = Resolve(ds, new ChartParamInput { Key = "dept", Role = "dept", Required = true, Label = "科室" });
        Assert.Null(outcome.Error);
        Assert.Empty(outcome.Filters);
        Assert.Equal(new List<string> { "科室" }, outcome.Pending);
        Assert.True(outcome.HasPending);
    }

    [Fact]
    public void Empty_Inputs_Should_Return_Noop()
    {
        var ds = DatasetOf(("dept_name", "text", "dim"));
        var outcome = ChartParamCore.Resolve(null, DatasetParamMap.Empty, new[] { "dept_name" },
            PermissionFieldMap.Parse(null), null, Orgs(), new List<DataPermissionFilter>(), null);
        Assert.Null(outcome.Error);
        Assert.Empty(outcome.Filters);
    }

    // ---------- 与查询引擎的衔接 ----------

    [Fact]
    public void Param_Filters_Should_Flow_Through_The_Query_Engine()
    {
        var ds = DatasetOf(("dept_name", "text", "dim"), ("amount", "decimal", "measure"), ("charge_time", "timestamp", "date"));
        ds.PermissionFields = """{"dept":"dept_name"}""";
        var outcome = Resolve(ds,
            new ChartParamInput { Key = "dept", Role = "dept", Value = Json("9") },   // 科室参数传组织节点ID（节点9 = 内科/外科）
            new ChartParamInput { Key = "time", Role = "time", Value = Json("2026-02-01,2026-02-28") });
        Assert.Null(outcome.Error);
        Assert.Equal(3, outcome.Filters.Count);   // 科室 IN + 时间两条（>= 开始 / < 结束日次日）

        var spec = new ChartSpecV2();
        spec.Dimensions.Add(new ChartSpecDimension { Field = "dept_name" });
        spec.Measures.Add(new ChartSpecMeasure { Field = "amount", Agg = "sum" });
        var allowed = new HashSet<string>(ds.Fields.Select(f => f.FieldName));
        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT * FROM visit", "mysql", outcome.Filters, allowed);
        Assert.Contains("dept_name IN (@p0, @p1)", plan.MainSql);
        // 时间参数落成两条独立条件（>= 开始 且 < 结束日次日），参数顺序不变
        Assert.Contains("charge_time >= @p2", plan.MainSql);
        Assert.Contains("charge_time < @p3", plan.MainSql);
        Assert.Equal(4, plan.Parameters.Count);
    }
}
