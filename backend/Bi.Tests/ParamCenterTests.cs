using System.Security.Claims;
using System.Text.Json;
using Bi.Api.Controllers;
using Bi.Api.Models;
using Bi.Application.Charts;
using Bi.Application.Params;
using Bi.Application.Permissions;
using Bi.Application.Services;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// 参数中心（阶段 1 后端底座）：
/// 默认值规则、时间参数边界（含结束日全天）、KPI 同环比的对比区间修正（本期不再少算最后一天、主查询带期间筛选）、
/// 引用式筛选器的补全/还原、参数 CRUD 与删除保护、对照表落点、取值（固定列表/组织树级联）、
/// 仅值域数据集（不能建图表）、门户筛选组与匿名取值的门。
/// </summary>
public class ParamCenterTests
{
    private sealed class TestBiDbContext : BiDbContext
    {
        public TestBiDbContext(DbContextOptions<BiDbContext> options) : base(options) { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<KnowledgeChunk>().Ignore(e => e.Embedding);
        }
    }

    private sealed class StubGateway : IBusinessSqlGateway
    {
        private readonly Func<BusinessQueryRequest, BusinessQueryResult> _answer;
        public StubGateway(Func<BusinessQueryRequest, BusinessQueryResult>? answer = null)
            => _answer = answer ?? (_ => new BusinessQueryResult());

        public Task<BusinessQueryResult> ExecuteAsync(BusinessQueryRequest request, CancellationToken ct = default)
            => Task.FromResult(_answer(request));

        public Task<object?> ExecuteScalarAsync(BusinessQueryRequest request, CancellationToken ct = default)
            => Task.FromResult<object?>(null);

        public void EnsureSafe(string sql) { }
    }

    private sealed class StubDataPerm : IDataPermissionService
    {
        public Task<List<DataPermissionFilter>> GetUserFiltersAsync(long? userId, CancellationToken ct = default)
            => Task.FromResult(new List<DataPermissionFilter>());
    }

    /// <summary>固定的功能权限：给什么码有什么码</summary>
    private sealed class StubPerm : IPermissionService
    {
        private readonly string[] _permissions;
        public StubPerm(params string[] permissions) => _permissions = permissions;

        public Task<UserPermissionSnapshot> GetAsync(long userId, CancellationToken ct = default)
            => Task.FromResult(new UserPermissionSnapshot
            {
                UserId = userId,
                Exists = true,
                IsEnabled = true,
                Permissions = _permissions.ToList()
            });
    }

    private static TestBiDbContext CreateDb()
        => new(new DbContextOptionsBuilder<BiDbContext>()
            .UseInMemoryDatabase($"bi-param-center-{Guid.NewGuid():N}")
            .Options);

    private static DefaultHttpContext HttpContextWith(long? userId)
    {
        var http = new DefaultHttpContext();
        if (userId.HasValue)
            http.User = new ClaimsPrincipal(new[]
            {
                new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, userId.Value.ToString()) }, "TestAuth")
            });
        return http;
    }

    /// <summary>序列化控制器结果再按名取（大小写不敏感，兼容匿名对象的小写与 ApiResponse 的大写）</summary>
    private static JsonElement Prop(JsonElement element, string name)
    {
        foreach (var p in element.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                return p.Value;
        throw new Xunit.Sdk.XunitException($"结果里没有 {name}");
    }

    private static JsonElement ToJson(object? value)
        => JsonDocument.Parse(JsonSerializer.Serialize(value)).RootElement.Clone();

    /// <summary>
    /// ActionResult&lt;ApiResponse&gt; 的载荷：控制器里 return Ok(...) 时包在 .Result（OkObjectResult）里，
    /// 只有隐式从 T 转换时 .Value 才有东西。统一都从 OkObjectResult 里取。
    /// </summary>
    private static JsonElement Payload<T>(ActionResult<T> result)
        => ToJson(Assert.IsType<OkObjectResult>(result.Result).Value);

    /// <summary>IActionResult（Ok(...)）→ 序列化里面的匿名对象</summary>
    private static JsonElement ToResultJson(IActionResult? result)
        => ToJson(Assert.IsType<OkObjectResult>(result).Value);

    // ---------- 默认值规则 ----------

    [Fact]
    public void DefaultValueRules_ProduceExpectedRanges()
    {
        var today = new DateTime(2026, 12, 11);   // 周五
        List<string> R(string source)
        {
            var (values, error) = ParamDefaultValue.Resolve(source, null, "time", today);
            Assert.Null(error);
            return values;
        }

        Assert.Equal(new[] { "2026-12-11", "2026-12-11" }, R("today"));
        Assert.Equal(new[] { "2026-12-10", "2026-12-10" }, R("yesterday"));
        Assert.Equal(new[] { "2026-12-07", "2026-12-11" }, R("thisWeek"));     // 本周一 ~ 今天
        Assert.Equal(new[] { "2026-12-05", "2026-12-11" }, R("last7Days"));    // 近 7 天
        Assert.Equal(new[] { "2026-12-01", "2026-12-11" }, R("thisMonth"));
        Assert.Equal(new[] { "2026-12-01", "2026-12-11" }, R("currentMonth")); // 旧写法兼容
        Assert.Equal(new[] { "2026-11-01", "2026-11-30" }, R("lastMonth"));
        Assert.Equal(new[] { "2026-10-01", "2026-12-11" }, R("thisQuarter"));  // Q4
        Assert.Equal(new[] { "2026-01-01", "2026-12-11" }, R("thisYear"));
        Assert.Equal(new[] { "2025-01-01", "2025-12-31" }, R("lastYear"));

        var (fixedValues, fixedError) = ParamDefaultValue.Resolve("fixed", "2025-01-01,2025-03-31", "time", today);
        Assert.Null(fixedError);
        Assert.Equal(new[] { "2025-01-01", "2025-03-31" }, fixedValues);
    }

    [Fact]
    public void DefaultValueRules_DateRangeOnNonTimeRole_IsRejected()
    {
        var (values, error) = ParamDefaultValue.Resolve("thisMonth", null, "dept", DateTime.Today);
        Assert.NotNull(error);                       // "本月"配给科室参数要报错
        Assert.Empty(values);
        var (empty, noError) = ParamDefaultValue.Resolve("", null, "dept", DateTime.Today);
        Assert.Null(noError);                        // 没配默认值：不报错
        Assert.Empty(empty);
    }

    // ---------- 时间参数边界：>= 开始 且 < 结束日次日 ----------

    [Fact]
    public void TimeParam_EmitsHalfOpenRange_IncludingFullLastDay()
    {
        var inputs = new List<ChartParamInput>
        {
            new() { Key = "time", Role = "time", Value = JsonSerializer.SerializeToElement("2025-01-01,2025-01-15") }
        };
        var outcome = ChartParamCore.Resolve(inputs, DatasetParamMap.Empty, new HashSet<string> { "charge_time" },
            PermissionFieldMap.Parse(null), "charge_time",
            new List<DataPermissionService.OrgInput>(), new List<DataPermissionFilter>(), null);
        Assert.Null(outcome.Error);

        Assert.Equal(2, outcome.Filters.Count);
        var start = outcome.Filters[0];
        var end = outcome.Filters[1];
        Assert.Equal(">=", start.Operator);
        Assert.Equal("<", end.Operator);
        Assert.Equal("2025-01-01", start.Value?.ToString());
        Assert.Equal("2025-01-16", end.Value?.ToString());   // 排他边界：结束日 + 1 天

        // 日期写反了也能解析（区间自动对调）
        var swapped = ChartParamCore.Resolve(new List<ChartParamInput>
        {
            new() { Key = "time", Role = "time", Value = JsonSerializer.SerializeToElement("2025-01-15,2025-01-01") }
        }, DatasetParamMap.Empty, new HashSet<string> { "charge_time" }, PermissionFieldMap.Parse(null), "charge_time",
            new List<DataPermissionService.OrgInput>(), new List<DataPermissionFilter>(), null);
        Assert.Equal("2025-01-01", swapped.Filters[0].Value?.ToString());
        Assert.Equal("2025-01-16", swapped.Filters[1].Value?.ToString());
    }

    // ---------- KPI 同环比：本期含最后一天、主查询带期间筛选、对比 SQL 不带期间条件 ----------

    [Fact]
    public void KpiCompare_CoversFullLastDay_And_MainQueryKeepsPeriodFilter()
    {
        var inputs = new List<ChartParamInput>
        {
            new() { Key = "time", Role = "time", Value = JsonSerializer.SerializeToElement("2025-01-01,2025-01-15") }
        };
        var outcome = ChartParamCore.Resolve(inputs, DatasetParamMap.Empty, new HashSet<string> { "charge_time" },
            PermissionFieldMap.Parse(null), "charge_time",
            new List<DataPermissionService.OrgInput>(), new List<DataPermissionFilter>(), null);

        var spec = new ChartSpecV2
        {
            Measures = { new ChartSpecMeasure { Field = "*", Agg = "count" } },
            Compare = new ChartSpecCompare { DateField = "charge_time", MomEnabled = true }
        };
        var allowedFields = new HashSet<string> { "charge_time" };
        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT charge_time FROM src", "postgres",
            outcome.Filters, allowedFields);

        // 主查询带期间筛选（以前 KPI 开同环比时被跳过，返回全量）
        Assert.Contains(">=", plan.MainSql);
        Assert.Contains("<", plan.MainSql);
        // 对比 SQL 的外层 WHERE 不带期间条件（否则上期被夹回本期）
        Assert.NotNull(plan.KpiCompareSql);
        Assert.DoesNotContain("@p0", plan.KpiCompareSql);
        Assert.DoesNotContain("@p1", plan.KpiCompareSql);

        // 本期区间含最后一天：ce = 2025-01-16（排他）；上期 = 紧挨着的等长区间 [2024-12-17, 2025-01-01)
        Assert.Equal(new DateTime(2025, 1, 1), plan.DateRange!.StartValue);
        Assert.Equal(new DateTime(2025, 1, 16), plan.DateRange.EndValue);
        Assert.True(plan.DateRange.EndExclusive);

        var curStart = plan.KpiCompareParameters!.First(p => p.Name.StartsWith("@ks"));
        var curEnd = plan.KpiCompareParameters.First(p => p.Name.StartsWith("@ke"));
        var prevStart = plan.KpiCompareParameters.First(p => p.Name.StartsWith("@kp"));
        var prevEnd = plan.KpiCompareParameters.First(p => p.Name.StartsWith("@kq"));
        Assert.Equal(new DateTime(2025, 1, 1), curStart.Value);
        Assert.Equal(new DateTime(2025, 1, 16), curEnd.Value);
        Assert.Equal(new DateTime(2024, 12, 17), prevStart.Value);
        Assert.Equal(new DateTime(2025, 1, 1), prevEnd.Value);
    }

    // ---------- 引用式筛选器：补全 / 还原 ----------

    [Fact]
    public async Task FilterRef_ExpandAndCompress_RoundTrip()
    {
        var db = CreateDb();
        db.ParamDefs.Add(new BiParamDef
        {
            Code = "dept", Name = "科室", Role = "dept", ControlType = "select", IsMulti = true,
            DefaultSource = "currentUserDept", DefaultValue = "7",
            OptionsConfig = "{\"source\":\"orgTree\",\"parentParam\":\"org\"}", IsPreset = true
        });
        // 注意："gone" 故意不种进库里——它模拟"引用的参数已被删除"
        await db.SaveChangesAsync();

        var config = JsonSerializer.Serialize(new
        {
            version = 2,
            filterRoles = new object[]
            {
                new { id = "dept", param = "dept" },
                new { id = "fr_local", label = "本地筛选", role = "custom", type = "input" },
                new { id = "gone", param = "gone" }
            }
        });

        var expanded = await ParamFilterRef.ExpandAsync(db, config);
        var root = JsonDocument.Parse(expanded!).RootElement;
        var roles = root.GetProperty("filterRoles");
        Assert.Equal(3, roles.GetArrayLength());

        var dept = roles[0];
        Assert.Equal("dept", dept.GetProperty("id").GetString());
        Assert.Equal("科室", dept.GetProperty("label").GetString());          // 补全出名称
        Assert.Equal("dept", dept.GetProperty("role").GetString());
        Assert.True(dept.GetProperty("isGlobal").GetBoolean());
        Assert.True(dept.GetProperty("multi").GetBoolean());
        Assert.Equal("orgTree", dept.GetProperty("optionsSource").GetString());
        Assert.Equal("org", dept.GetProperty("parentParam").GetString());

        Assert.Equal("本地筛选", roles[1].GetProperty("label").GetString());  // 本地筛选器原样
        Assert.True(roles[2].TryGetProperty("disabled", out _));              // 引用的参数已删除：标记停用

        // 还原：全局的压回纯引用，本地的原样，disabled 的引用保留
        var compressed = ParamFilterRef.Compress(expanded);
        var back = JsonDocument.Parse(compressed!).RootElement.GetProperty("filterRoles");
        Assert.Equal(3, back.GetArrayLength());
        Assert.Equal("dept", back[0].GetProperty("param").GetString());
        Assert.False(back[0].TryGetProperty("label", out _));                 // 不存快照
        Assert.True(back[1].TryGetProperty("label", out _));                  // 本地的保留
        Assert.Equal("gone", back[2].GetProperty("param").GetString());
    }

    // ---------- 参数 CRUD 与删除保护 ----------

    private static ParamController ParamControllerOf(TestBiDbContext db) => new(db,
        new ParamOptionsResolver(db, new StubGateway(), new StubDataPerm(), new MemoryCache(new MemoryCacheOptions())));

    [Fact]
    public async Task ParamCrud_CreateListAndDuplicateCodeIsRejected()
    {
        var db = CreateDb();
        db.ParamDefs.Add(new BiParamDef { Code = "dept", Name = "科室", Role = "dept", ControlType = "select", IsPreset = true });
        await db.SaveChangesAsync();

        var ctrl = ParamControllerOf(db);
        ctrl.ControllerContext = new ControllerContext { HttpContext = HttpContextWith(1) };

        var bad = await ctrl.Create(new ParamDefSaveDto { Code = "dept", Name = "重复编码", Role = "dept", ControlType = "select" });
        Assert.Equal(-1, Prop(Payload(bad), "code").GetInt32());

        var ok = await ctrl.Create(new ParamDefSaveDto
        {
            Code = "visit_type", Name = "就诊类型", Role = "custom", ControlType = "select",
            OptionsConfig = "{\"source\":\"static\",\"options\":[{\"value\":\"门诊\",\"label\":\"门诊\"},{\"value\":\"住院\",\"label\":\"住院\"}]}"
        });
        Assert.Equal(0, Prop(Payload(ok), "code").GetInt32());

        var list = await ctrl.GetList();
        var data = Prop(Payload(list), "data");
        Assert.Equal(2, data.GetArrayLength());   // 预置 1 + 新建 1
        var preset = data.EnumerateArray().First(x => Prop(x, "code").GetString() == "dept");
        Assert.True(Prop(preset, "isPreset").GetBoolean());
    }

    [Fact]
    public async Task ParamDelete_PresetAndReferencedAreBlocked()
    {
        var db = CreateDb();
        var preset = new BiParamDef { Code = "dept", Name = "科室", Role = "dept", ControlType = "select", IsPreset = true };
        var custom = new BiParamDef { Code = "custom_a", Name = "被引用的", Role = "custom", ControlType = "select" };
        db.ParamDefs.AddRange(preset, custom);
        // 面板里引用了 custom_a
        db.Panels.Add(new Panel
        {
            Name = "引用面板", PanelType = "pc_dashboard",
            ConfigJson = "{\"version\":2,\"filterRoles\":[{\"id\":\"custom_a\",\"param\":\"custom_a\"}]}"
        });
        await db.SaveChangesAsync();

        var ctrl = ParamControllerOf(db);
        ctrl.ControllerContext = new ControllerContext { HttpContext = HttpContextWith(1) };

        var presetDenied = await ctrl.Delete(preset.Id);
        Assert.Equal(-1, Prop(Payload(presetDenied), "code").GetInt32());

        var referencedDenied = await ctrl.Delete(custom.Id);
        Assert.Equal(-1, Prop(Payload(referencedDenied), "code").GetInt32());

        var free = new BiParamDef { Code = "custom_b", Name = "没人用的", Role = "custom", ControlType = "input" };
        db.ParamDefs.Add(free);
        await db.SaveChangesAsync();
        var ok = await ctrl.Delete(free.Id);
        Assert.Equal(0, Prop(Payload(ok), "code").GetInt32());
    }

    // ---------- 取值：固定列表 / 组织树级联 ----------

    [Fact]
    public async Task Options_Static_And_OrgTreeCascade()
    {
        var db = CreateDb();
        var orgA = new SysOrg { OrgName = "医共体医院A", ParentId = 0, IsEnabled = true };
        var orgB = new SysOrg { OrgName = "医共体医院B", ParentId = 0, IsEnabled = true };
        db.Orgs.AddRange(orgA, orgB);
        await db.SaveChangesAsync();
        db.Orgs.AddRange(
            new SysOrg { OrgName = "内科", ParentId = orgA.Id, IsEnabled = true },
            new SysOrg { OrgName = "外科", ParentId = orgA.Id, IsEnabled = true },
            new SysOrg { OrgName = "检验科", ParentId = orgB.Id, IsEnabled = true });
        db.ParamDefs.AddRange(
            new BiParamDef { Code = "visit_type", Name = "就诊类型", Role = "custom", ControlType = "select", OptionsConfig = "{\"source\":\"static\",\"options\":[{\"value\":\"门诊\",\"label\":\"门诊\"}]}" },
            new BiParamDef { Code = "dept", Name = "科室", Role = "dept", ControlType = "select", IsMulti = true, OptionsConfig = "{\"source\":\"orgTree\",\"parentParam\":\"org\"}" });
        await db.SaveChangesAsync();

        var ctrl = ParamControllerOf(db);
        var http = HttpContextWith(1);
        http.Request.QueryString = new QueryString("?code=visit_type");
        ctrl.ControllerContext = new ControllerContext { HttpContext = http };

        var staticOptions = Prop(Payload(await ctrl.GetOptions("visit_type")), "data");
        Assert.Equal("门诊", Prop(staticOptions[0], "value").GetString());

        // 级联：传 f.org=A 的节点编号 → 只列 A 的子节点
        var http2 = HttpContextWith(1);
        http2.Request.QueryString = new QueryString($"?code=dept&f.org={orgA.Id}");
        ctrl.ControllerContext = new ControllerContext { HttpContext = http2 };
        var cascade = Prop(Payload(await ctrl.GetOptions("dept")), "data");
        Assert.Equal(2, cascade.GetArrayLength());
        Assert.Contains(cascade.EnumerateArray(), x => Prop(x, "label").GetString() == "内科");
        Assert.DoesNotContain(cascade.EnumerateArray(), x => Prop(x, "label").GetString() == "检验科");
    }

    // ---------- 对照表：落点保存与校验 ----------

    [Fact]
    public async Task FieldMatrix_SaveValidatesColumns_AndPersistsParamSchema()
    {
        var db = CreateDb();
        var ds = new Dataset { Name = "收费明细", SqlText = "SELECT dept_name FROM t", PermissionFields = "{\"org\":\"hospital_name\",\"dept\":\"dept_name\"}" };
        ds.Fields.Add(new DatasetField { FieldName = "dept_name", Role = "dim" });
        db.Datasets.Add(ds);
        db.ParamDefs.Add(new BiParamDef { Code = "dept", Name = "科室", Role = "dept", ControlType = "select" });
        await db.SaveChangesAsync();

        var ctrl = ParamControllerOf(db);
        ctrl.ControllerContext = new ControllerContext { HttpContext = HttpContextWith(1) };

        // 不是输出列的字段被拒绝
        var bad = await ctrl.SaveFieldMatrix(ds.Id, new FieldMatrixSaveDto { Mappings = { new FieldMatrixCell { Code = "dept", Field = "no_such_col" } } });
        Assert.Equal(-1, Prop(Payload(bad), "code").GetInt32());

        var ok = await ctrl.SaveFieldMatrix(ds.Id, new FieldMatrixSaveDto { Mappings = { new FieldMatrixCell { Code = "dept", Field = "dept_name" } } });
        Assert.Equal(0, Prop(Payload(ok), "code").GetInt32());

        var saved = await db.Datasets.AsNoTracking().FirstAsync(d => d.Id == ds.Id);
        Assert.Contains("dept_name", saved.ParamSchema);

        // 对照表读取：映射了的格子 auto=paramMap；没映射的科室能靠数据权限列自动接上
        var matrix = await ctrl.GetFieldMatrix();
        var row = Prop(Payload(matrix), "data").EnumerateArray().First();
        var cell = Prop(row, "cells").EnumerateArray().First(c => Prop(c, "code").GetString() == "dept");
        Assert.Equal("paramMap", Prop(cell, "auto").GetString());
    }

    // ---------- 仅值域数据集：不能建图表 ----------

    [Fact]
    public async Task OptionsOnlyDataset_RejectsChartCreateAndPreparer()
    {
        var db = CreateDb();
        var datasource = new Datasource { Name = "业务库", Type = "postgres", ConnString = "x", IsEnabled = true };
        db.Datasources.Add(datasource);
        await db.SaveChangesAsync();
        var ds = new Dataset { Name = "医生名单", DatasourceId = datasource.Id, SqlText = "SELECT doctor FROM t WHERE @dept IS NULL", SqlParams = "[{\"name\":\"dept\"}]" };
        db.Datasets.Add(ds);
        await db.SaveChangesAsync();

        var chartCtrl = new ChartController(db, new MemoryChartCacheServiceStub(), new StubGateway(),
            new StubDataPerm(), new ChartParamResolver(db), NullLogger<ChartController>.Instance);
        chartCtrl.ControllerContext = new ControllerContext { HttpContext = HttpContextWith(1) };
        var created = await chartCtrl.Create(new ChartCreateDto { Name = "不该建出来", DatasetId = ds.Id, ChartType = "bar", ConfigJson = "{}" });
        var createdJson = Payload(created);
        Assert.Equal(-1, Prop(createdJson, "code").GetInt32());
        Assert.Contains("值域", Prop(createdJson, "message").GetString());

        // 查询准备器兜底：就算图已经存在（老数据），查询也会被拒绝
        var preparer = new ChartRunPreparer(new StubDataPerm(), new ChartParamResolver(db));
        var dsWithRelations = await db.Datasets.Include(d => d.Datasource).FirstAsync(d => d.Id == ds.Id);
        var (run, error, _) = await preparer.PrepareAsync(dsWithRelations, "bar", "{}", null, null, 1, CancellationToken.None, "查询");
        Assert.Null(run);
        Assert.Contains("值域", error);
    }

    /// <summary>内存图表缓存桩：测试里不需要真的缓存</summary>
    private sealed class MemoryChartCacheServiceStub : IChartCacheService
    {
        public Task<List<Dictionary<string, object>>?> GetAsync(long chartId, string? filterJson)
            => Task.FromResult<List<Dictionary<string, object>>?>(null);

        public Task SetAsync(long chartId, string? filterJson, List<Dictionary<string, object>> data, TimeSpan? expiration = null)
            => Task.CompletedTask;

        public Task ClearChartCacheAsync(long chartId) => Task.CompletedTask;

        public Task ClearAllCacheAsync() => Task.CompletedTask;

        public CacheStats GetStats() => new CacheStats();
    }

    // ---------- 门户筛选组与匿名取值 ----------

    [Fact]
    public async Task PortalSettings_ParamCodes_RoundTrip_And_AnonymousOptionsGate()
    {
        var db = CreateDb();
        var datasource = new Datasource { Name = "业务库", Type = "postgres", ConnString = "x", IsEnabled = true };
        db.Datasources.Add(datasource);
        await db.SaveChangesAsync();
        var ds = new Dataset { Name = "医生名单", DatasourceId = datasource.Id, SqlText = "SELECT doctor FROM t", IsPublicOptions = false };
        db.Datasets.Add(ds);
        await db.SaveChangesAsync();
        db.ParamDefs.Add(new BiParamDef
        {
            Code = "dept", Name = "科室", Role = "dept", ControlType = "select",
            OptionsConfig = $"{{\"source\":\"datasetColumns\",\"datasetId\":{ds.Id},\"valueField\":\"doctor\"}}"
        });
        db.Publishes.Add(new BiPublish { Title = "门诊概览", ObjectType = "panel", ObjectId = 2, AccessScope = "public", AccessToken = "tok_pub", IsEnabled = true, PublishedBy = 1 });
        await db.SaveChangesAsync();

        var menuCtrl = new MenuController(db, new StubPerm(PermissionCodes.MenuManage));
        menuCtrl.ControllerContext = new ControllerContext { HttpContext = HttpContextWith(1) };
        var saved = ToResultJson(await menuCtrl.SavePortalSettings(new PortalSettingsDto { Name = "数据门户", ParamCodes = new List<string> { "time", "org", "dept" } }));
        Assert.Equal(0, Prop(saved, "code").GetInt32());

        var portalCtrl = new PortalController(db, new StubGateway(), new StubDataPerm(), new ChartParamResolver(db),
            new ParamOptionsResolver(db, new StubGateway(), new StubDataPerm(), new MemoryCache(new MemoryCacheOptions())));
        portalCtrl.ControllerContext = new ControllerContext { HttpContext = HttpContextWith(null) };

        // 设置读回来带筛选组；GET /portal/params 只出启用的参数
        var settings = Prop(ToResultJson(await portalCtrl.GetSettings()), "data");
        Assert.Equal(3, Prop(settings, "paramCodes").GetArrayLength());
        var portalParams = Prop(ToResultJson(await portalCtrl.GetPortalParams()), "data");
        Assert.Equal("dept", Prop(portalParams[0], "code").GetString());

        // 匿名取值：数据集没开"允许公开取值" → 拒绝；开了 → 返回选项（走桩网关回两行）
        var http = HttpContextWith(null);
        http.Request.QueryString = new QueryString("?token=tok_pub&code=dept");
        portalCtrl.ControllerContext = new ControllerContext { HttpContext = http };
        var denied = ToResultJson(await portalCtrl.GetPortalParamOptions("tok_pub", "dept", headerPassword: null));
        Assert.Equal(-1, Prop(denied, "code").GetInt32());

        var tracked = await db.Datasets.FirstAsync(d => d.Id == ds.Id);
        tracked.IsPublicOptions = true;
        await db.SaveChangesAsync();

        var answering = new ParamOptionsResolver(db,
            new StubGateway(_ => new BusinessQueryResult
            {
                Columns = { "param_value", "param_label" },
                Rows = new List<Dictionary<string, object?>>
                {
                    new() { ["param_value"] = "张医生", ["param_label"] = "张医生" },
                    new() { ["param_value"] = "李医生", ["param_label"] = "李医生" }
                }
            }),
            new StubDataPerm(), new MemoryCache(new MemoryCacheOptions()));
        var anonymousCtrl = new PortalController(db, new StubGateway(), new StubDataPerm(), new ChartParamResolver(db), answering)
        {
            ControllerContext = new ControllerContext { HttpContext = HttpContextWith(null) }
        };
        var allowed = ToResultJson(await anonymousCtrl.GetPortalParamOptions("tok_pub", "dept", headerPassword: null));
        Assert.Equal(0, Prop(allowed, "code").GetInt32());
        Assert.Equal("张医生", Prop(Prop(allowed, "data")[0], "value").GetString());
    }

    // ---------- 匿名取值：发布内容自己用到的参数（单独发布的大屏/报表链接不经过门户菜单） ----------

    [Fact]
    public void FilterRef_ReferencesParam_MatchesReferenceAndLegacyOrgRoles()
    {
        const string config = "{\"version\":2,\"filterRoles\":[" +
            "{\"id\":\"time\",\"param\":\"time\"}," +
            "{\"id\":\"fr_dept\",\"param\":\"dept\"}," +
            "{\"id\":\"fr_org\",\"label\":\"机构\",\"role\":\"org\",\"type\":\"select\"}," +
            "{\"id\":\"fr_x\",\"label\":\"备注\",\"role\":\"custom\",\"type\":\"input\"}]}";
        // 引用式条目：条目编号与参数编码不同也认
        Assert.True(ParamFilterRef.ReferencesParam(config, "time"));
        Assert.True(ParamFilterRef.ReferencesParam(config, "dept"));
        Assert.True(ParamFilterRef.ReferencesParam(config, "TIME"));      // 编码不分大小写
        // 旧式机构/科室筛选器：匿名页面上借用同名预置参数的值域
        Assert.True(ParamFilterRef.ReferencesParam(config, "org"));
        // 自定义角色、别的参数编码、没有筛选器的配置、坏 JSON 都不算
        Assert.False(ParamFilterRef.ReferencesParam(config, "ward"));
        Assert.False(ParamFilterRef.ReferencesParam(config, "fr_x"));
        Assert.False(ParamFilterRef.ReferencesParam("{}", "time"));
        Assert.False(ParamFilterRef.ReferencesParam("not json", "time"));
        Assert.False(ParamFilterRef.ReferencesParam(null, "time"));
    }

    [Fact]
    public async Task AnonymousOptions_ParamUsedByPublishedContent_IsAllowedOutsidePortalGroup()
    {
        var db = CreateDb();
        // 两个公司（顶级）节点，各带科室；科室里"呼吸内科"两家重名
        var orgA = new SysOrg { OrgName = "医共体医院A", ParentId = 0, OrgType = "company", IsEnabled = true };
        var orgB = new SysOrg { OrgName = "医共体医院B", ParentId = 0, OrgType = "company", IsEnabled = true };
        db.Orgs.AddRange(orgA, orgB);
        await db.SaveChangesAsync();
        // 两个医院都有"呼吸内科"：不选院区时下拉里要带上级名称区分开
        db.Orgs.AddRange(
            new SysOrg { OrgName = "呼吸内科", ParentId = orgA.Id, IsEnabled = true },
            new SysOrg { OrgName = "呼吸内科", ParentId = orgB.Id, IsEnabled = true },
            new SysOrg { OrgName = "内科", ParentId = orgA.Id, IsEnabled = true });
        db.ParamDefs.AddRange(
            new BiParamDef { Code = "org", Name = "院区", Role = "org", ControlType = "select", OptionsConfig = "{\"source\":\"orgTree\"}" },
            new BiParamDef { Code = "dept", Name = "科室", Role = "dept", ControlType = "select", OptionsConfig = "{\"source\":\"orgTree\",\"parentParam\":\"org\"}" },
            new BiParamDef { Code = "ward", Name = "病区", Role = "custom", ControlType = "select", OptionsConfig = "{\"source\":\"static\",\"options\":[{\"value\":\"一病区\"}]}" });

        // 单独发布的大屏：筛选器引用了 org/dept（dept 的条目编号与编码不同）
        var screen = new Panel
        {
            Name = "门诊大屏",
            ConfigJson = "{\"version\":2,\"filterRoles\":[{\"id\":\"org\",\"param\":\"org\"},{\"id\":\"fr_dept\",\"param\":\"dept\"}]}"
        };
        // 只有本地建的旧式机构筛选器的面板
        var legacy = new Panel
        {
            Name = "旧面板",
            ConfigJson = "{\"version\":2,\"filterRoles\":[{\"id\":\"fr_org\",\"label\":\"机构\",\"role\":\"org\",\"type\":\"select\"}]}"
        };
        // 被报表引用的面板：报表自己没筛选器，参数是它在用
        var referenced = new Panel
        {
            Name = "被引用的面板",
            ConfigJson = "{\"version\":2,\"filterRoles\":[{\"id\":\"ward\",\"param\":\"ward\"}]}"
        };
        var page = new BiReportPage { Title = "第 1 页" };
        var report = new BiReport { Name = "月报", Pages = { page } };
        db.Panels.AddRange(screen, legacy, referenced);
        db.Reports.Add(report);
        await db.SaveChangesAsync();
        db.ReportItems.Add(new BiReportItem { PageId = page.Id, ItemType = "panel", PanelId = referenced.Id });
        db.Publishes.AddRange(
            new BiPublish { Title = "门诊大屏", ObjectType = "panel", ObjectId = screen.Id, AccessScope = "public", AccessToken = "tok_screen", IsEnabled = true, PublishedBy = 1 },
            new BiPublish { Title = "旧面板", ObjectType = "panel", ObjectId = legacy.Id, AccessScope = "public", AccessToken = "tok_legacy", IsEnabled = true, PublishedBy = 1 },
            new BiPublish { Title = "月报", ObjectType = "report", ObjectId = report.Id, AccessScope = "public", AccessToken = "tok_report", IsEnabled = true, PublishedBy = 1 });
        await db.SaveChangesAsync();

        var ctrl = new PortalController(db, new StubGateway(), new StubDataPerm(), new ChartParamResolver(db),
            new ParamOptionsResolver(db, new StubGateway(), new StubDataPerm(), new MemoryCache(new MemoryCacheOptions())))
        {
            ControllerContext = new ControllerContext { HttpContext = HttpContextWith(null) }
        };
        async Task<JsonElement> Options(string token, string code, string? query = null)
        {
            var http = HttpContextWith(null);
            http.Request.QueryString = new QueryString(query ?? $"?token={token}&code={code}");
            ctrl.ControllerContext = new ControllerContext { HttpContext = http };
            return ToResultJson(await ctrl.GetPortalParamOptions(token, code, headerPassword: null));
        }

        // 没配门户筛选组：内容自己引用的参数可以取；院区只列顶级节点
        var org = await Options("tok_screen", "org");
        Assert.Equal(0, Prop(org, "code").GetInt32());
        Assert.Equal(2, Prop(org, "data").GetArrayLength());

        var dept = await Options("tok_screen", "dept");
        Assert.Equal(0, Prop(dept, "code").GetInt32());
        var labels = Prop(dept, "data").EnumerateArray().Select(x => Prop(x, "label").GetString()).ToList();
        Assert.Equal(3, labels.Count);
        Assert.Contains("医共体医院A·呼吸内科", labels);                   // 重名的带上级名称
        Assert.Contains("医共体医院B·呼吸内科", labels);
        Assert.Contains("内科", labels);                                  // 不重名的不加

        // 级联：选了院区 A → 只列 A 的科室
        var cascaded = await Options("tok_screen", "dept", $"?token=tok_screen&code=dept&f.org={orgA.Id}");
        Assert.Equal(2, Prop(cascaded, "data").GetArrayLength());
        Assert.DoesNotContain(Prop(cascaded, "data").EnumerateArray(), x => Prop(x, "label").GetString()!.Contains("医共体医院B"));

        // 内容没用到、也不在门户筛选组里的参数：不给取
        var denied = await Options("tok_screen", "ward");
        Assert.Equal(-1, Prop(denied, "code").GetInt32());
        Assert.Contains("没有用到", Prop(denied, "message").GetString());

        // 旧式机构筛选器：借用预置参数 org 的值域；没建的科室不给
        Assert.Equal(0, Prop(await Options("tok_legacy", "org"), "code").GetInt32());
        Assert.Equal(-1, Prop(await Options("tok_legacy", "dept"), "code").GetInt32());

        // 报表：自己没筛选器，引用的面板用到的参数也能取；面板没用到的不给
        Assert.Equal(0, Prop(await Options("tok_report", "ward"), "code").GetInt32());
        Assert.Equal(-1, Prop(await Options("tok_report", "dept"), "code").GetInt32());
    }

    // ---------- 备份带参数定义 ----------

    [Fact]
    public async Task Backup_ParamsRoundTrip_WithDatasetNameMapping()
    {
        var db1 = CreateDb();
        var datasource = new Datasource { Name = "业务库", Type = "postgres", ConnString = "x", IsEnabled = true };
        db1.Datasources.Add(datasource);
        await db1.SaveChangesAsync();
        var ds1 = new Dataset { Name = "医生名单", DatasourceId = datasource.Id, SqlText = "SELECT doctor FROM t", IsPublicOptions = true, SqlParams = "[{\"name\":\"dept\"}]" };
        db1.Datasets.Add(ds1);
        await db1.SaveChangesAsync();
        db1.ParamDefs.Add(new BiParamDef
        {
            Code = "dept", Name = "科室", Role = "dept", ControlType = "select",
            OptionsConfig = $"{{\"source\":\"datasetColumns\",\"datasetId\":{ds1.Id},\"valueField\":\"doctor\",\"labelField\":\"doctor\"}}"
        });
        db1.Menus.Add(new SysMenu { Name = "门诊运行", MenuType = "folder", ParamCodes = "[\"time\",\"dept\"]" });
        await db1.SaveChangesAsync();

        var exported = await new BackupService(db1, NullLogger<BackupService>.Instance, new ManagementDbOptions()).ExportAsync();
        Assert.Single(exported.Params);
        Assert.Equal("医生名单", exported.Params[0].OptionsDatasetName);   // 导出时解析出数据集名

        var db2 = CreateDb();   // 另一个库：数据集会拿到新编号
        db2.Datasources.Add(new Datasource { Name = "业务库", Type = "postgres", ConnString = "y", IsEnabled = true });
        await db2.SaveChangesAsync();
        var import = await new BackupService(db2, NullLogger<BackupService>.Instance, new ManagementDbOptions()).ImportAsync(exported, overwrite: false);
        Assert.True(import.Success);
        Assert.Equal(1, import.ParamsImported);

        var importedParam = await db2.ParamDefs.AsNoTracking().SingleAsync(p => p.Code == "dept");
        var cfg = ParamOptionsConfig.Parse(importedParam.OptionsConfig);
        var newDataset = await db2.Datasets.AsNoTracking().SingleAsync(d => d.Name == "医生名单");
        Assert.Equal(newDataset.Id, cfg!.DatasetId);                       // datasetId 映射成了新库的编号
        Assert.True(newDataset.IsPublicOptions);                            // 数据集的新列也跟着导过来

        var importedMenu = await db2.Menus.AsNoTracking().SingleAsync(m => m.Name == "门诊运行");
        Assert.Contains("time", Bi.Application.Params.ParamFilterRef.ParseCodes(importedMenu.ParamCodes));
    }
}
