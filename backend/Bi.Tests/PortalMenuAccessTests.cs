using System.Security.Claims;
using System.Text.Json;
using Bi.Api.Controllers;
using Bi.Application.Charts;
using Bi.Application.Permissions;
using Bi.Application.Portal;
using Bi.Application.Services;
using Bi.Application.Params;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// 门户与菜单阶段 1（后端）：
/// 一步到位（发布 + 菜单 + 角色授权一次写齐）、两处角色设置同步、
/// 过期/对象被删的发布不再出现在门户菜单、防环、发布校验、
/// 门户取数补同环比与 KPI 对比、门户设置、备份带门户。
/// </summary>
public class PortalMenuAccessTests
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

    /// <summary>按「用途名」回数据的假网关：门户取数的同环比验证靠它区分主查询和对比查询</summary>
    private sealed class StubGateway : IBusinessSqlGateway
    {
        private readonly Func<BusinessQueryRequest, BusinessQueryResult> _answer;
        public StubGateway(Func<BusinessQueryRequest, BusinessQueryResult>? answer = null) => _answer = answer ?? (_ => new BusinessQueryResult());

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
    {
        var options = new DbContextOptionsBuilder<BiDbContext>()
            .UseInMemoryDatabase($"bi-portal-stage1-{Guid.NewGuid():N}")
            .Options;
        return new TestBiDbContext(options);
    }

    private static PortalController CreatePortal(BiDbContext db, long? userId = null, IBusinessSqlGateway? gateway = null)
    {
        var http = new DefaultHttpContext();
        if (userId.HasValue)
        {
            var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, userId.Value.ToString()) }, "TestAuth");
            http.User = new ClaimsPrincipal(identity);
        }
        return new PortalController(db, gateway ?? new StubGateway(), new StubDataPerm(), new ChartParamResolver(db),
            new ParamOptionsResolver(db, gateway ?? new StubGateway(), new StubDataPerm(), new MemoryCache(new MemoryCacheOptions())))
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
    }

    private static MenuController CreateMenu(BiDbContext db, long userId = 1, IPermissionService? perm = null)
    {
        var http = new DefaultHttpContext();
        http.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString()) }, "TestAuth"));
        return new MenuController(db, perm ?? new StubPerm("*"))
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
    }

    private static RoleController CreateRole(BiDbContext db, long userId = 1)
    {
        var http = new DefaultHttpContext();
        http.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString()) }, "TestAuth"));
        return new RoleController(db, new StubPerm("*"))
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
    }

    private static PublishController CreatePublish(BiDbContext db, long userId = 1)
    {
        var http = new DefaultHttpContext();
        http.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString()) }, "TestAuth"));
        return new PublishController(db, new StubPerm("*"))
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
    }

    private static JsonElement ToJson(IActionResult result)
    {
        var ok = Assert.IsType<OkObjectResult>(result);
        var json = JsonSerializer.Serialize(ok.Value);
        return JsonDocument.Parse(json).RootElement;
    }

    private static (long PanelId, long RoleId) SeedPanelAndRole(BiDbContext db, string panelName = "测试面板", string roleCode = "viewer")
    {
        var panel = new Panel { Name = panelName, PanelType = "pc_dashboard" };
        var role = new SysRole { RoleCode = roleCode, RoleName = roleCode };
        db.Panels.Add(panel);
        db.Roles.Add(role);
        db.SaveChanges();
        return (panel.Id, role.Id);
    }

    // ---------- 一步到位 ----------

    [Fact]
    public async Task OneStep_Menu_Save_Creates_Publish_Menu_And_Role_Auths()
    {
        await using var db = CreateDb();
        var (reportId, roleId) = SeedPanelAndRole(db, panelName: "占位", roleCode: "viewer");
        var report = new BiReport { Id = 0, Name = "门诊月报", ReportType = "monthly" };
        db.Reports.Add(report);
        await db.SaveChangesAsync();

        // 一个请求把报表挂到菜单并授权给 viewer：发布 + 菜单 + 授权一次写齐
        var json = ToJson(await CreateMenu(db).CreateMenu(new MenuCreateDto
        {
            Name = "门诊月报",
            MenuType = "publish",
            ObjectType = "report",
            ObjectId = report.Id,
            RoleIds = [roleId]
        }));
        var menuId = json.GetProperty("data").GetProperty("id").GetInt64();
        var publishId = json.GetProperty("data").GetProperty("publishId").GetInt64();

        var publish = await db.Publishes.FindAsync(publishId);
        Assert.NotNull(publish);
        Assert.Equal("report", publish!.ObjectType);
        Assert.Equal(report.Id, publish.ObjectId);
        Assert.Equal("role", publish.AccessScope);
        Assert.Equal("门诊月报", publish.Title);
        Assert.Equal("门户菜单", publish.Remark);
        Assert.Equal(7 * 0 + 1, publish.PublishedBy);   // 发布人是操作的人
        Assert.Equal(16, publish.AccessToken!.Length);   // 分享令牌已生成
        Assert.Contains(roleId.ToString(), publish.AllowedRoles);

        var menu = await db.Menus.FindAsync(menuId);
        Assert.Equal("publish", menu!.MenuType);
        Assert.Equal(publishId, menu.PublishId);
        Assert.True(await db.RoleMenus.AnyAsync(rm => rm.MenuId == menuId && rm.RoleId == roleId));
    }

    [Fact]
    public async Task Screen_Menu_Creates_Panel_Publish()
    {
        await using var db = CreateDb();
        var screen = new Panel { Name = "门诊大屏", PanelType = "big_screen" };
        db.Panels.Add(screen);
        await db.SaveChangesAsync();

        var json = ToJson(await CreateMenu(db).CreateMenu(new MenuCreateDto
        {
            Name = "门诊大屏",
            MenuType = "screen",
            ObjectType = "panel",
            ObjectId = screen.Id
        }));
        var publishId = json.GetProperty("data").GetProperty("publishId").GetInt64();
        var publish = await db.Publishes.FindAsync(publishId);
        Assert.Equal("panel", publish!.ObjectType);   // 大屏菜单也是一条面板的发布，打开时走大屏页
        Assert.Equal("public", publish.AccessScope);  // 没选角色 = 所有人
        Assert.Null(publish.AllowedRoles);
    }

    [Fact]
    public async Task Create_Menu_With_Missing_Object_Is_Rejected()
    {
        await using var db = CreateDb();

        var result = await CreateMenu(db).CreateMenu(new MenuCreateDto
        {
            Name = "幽灵菜单",
            MenuType = "publish",
            ObjectType = "report",
            ObjectId = 99999
        });
        Assert.IsType<BadRequestObjectResult>(result);
        Assert.False(await db.Menus.AnyAsync(m => m.Name == "幽灵菜单"));
        Assert.False(await db.Publishes.AnyAsync(p => p.Title == "幽灵菜单"));
    }

    // ---------- 两处角色设置同步 ----------

    [Fact]
    public async Task Role_Menu_Sync_Updates_Publish_AllowedRoles()
    {
        await using var db = CreateDb();
        var (panelId, role1) = SeedPanelAndRole(db, roleCode: "role_a");
        var role2 = new SysRole { RoleCode = "role_b", RoleName = "b" };
        db.Roles.Add(role2);
        var publish = new BiPublish { Title = "科室看板", ObjectType = "panel", ObjectId = panelId, AccessScope = "role", AllowedRoles = $"[{role1}]", AccessToken = "tok_sync", IsEnabled = true, PublishedBy = 9 };
        db.Publishes.Add(publish);
        await db.SaveChangesAsync();
        var menu = new SysMenu { Name = "科室看板", MenuType = "publish", PublishId = publish.Id };
        db.Menus.Add(menu);
        db.RoleMenus.Add(new SysRoleMenu { RoleId = role1, MenuId = menu.Id });
        await db.SaveChangesAsync();

        // 角色管理里给 role_b 也勾上这个菜单：role_b 的授权整表替换（role_a 对这个菜单的授权不动），
        // 发布范围取各角色授权的并集，role_b 马上能看到
        await CreateRole(db).SetRoleMenus(role2.Id, [menu.Id]);

        Assert.True(await db.RoleMenus.AnyAsync(rm => rm.RoleId == role1 && rm.MenuId == menu.Id));
        Assert.True(await db.RoleMenus.AnyAsync(rm => rm.RoleId == role2.Id && rm.MenuId == menu.Id));
        var after = await db.Publishes.FindAsync(publish.Id);
        Assert.Contains(role1.ToString(), after!.AllowedRoles);
        Assert.Contains(role2.Id.ToString(), after.AllowedRoles);

        // role_b 再把这个菜单取消勾选（授权列表变空）：发布范围里也拿掉 role_b
        await CreateRole(db).SetRoleMenus(role2.Id, []);
        var afterRemove = await db.Publishes.FindAsync(publish.Id);
        Assert.DoesNotContain(role2.Id.ToString(), afterRemove!.AllowedRoles);
        Assert.Contains(role1.ToString(), afterRemove.AllowedRoles);
    }

    // ---------- 可见性 ----------

    [Fact]
    public async Task Expired_Or_ObjectDeleted_Publish_Hidden_From_Portal_Menus()
    {
        await using var db = CreateDb();
        var (panelId, _) = SeedPanelAndRole(db, panelName: "还在的面板");

        var ok = new BiPublish { Title = "有效", ObjectType = "panel", ObjectId = panelId, AccessScope = "public", AccessToken = "tok_ok", IsEnabled = true, PublishedBy = 9 };
        var expired = new BiPublish { Title = "过期", ObjectType = "panel", ObjectId = panelId, AccessScope = "public", AccessToken = "tok_exp", IsEnabled = true, ExpireAt = DateTime.UtcNow.AddDays(-1), PublishedBy = 9 };
        var deleted = new BiPublish { Title = "对象没了", ObjectType = "panel", ObjectId = 424242, AccessScope = "public", AccessToken = "tok_del", IsEnabled = true, PublishedBy = 9 };
        var disabled = new BiPublish { Title = "停用", ObjectType = "panel", ObjectId = panelId, AccessScope = "public", AccessToken = "tok_dis", IsEnabled = false, PublishedBy = 9 };
        db.Publishes.AddRange(ok, expired, deleted, disabled);
        await db.SaveChangesAsync();
        foreach (var p in new[] { ok, expired, deleted, disabled })
            db.Menus.Add(new SysMenu { Name = p.Title, MenuType = "publish", PublishId = p.Id });
        await db.SaveChangesAsync();

        var json = ToJson(await CreatePortal(db).GetPublicMenus());
        var roots = json.GetProperty("data");
        Assert.Equal(1, roots.GetArrayLength());
        Assert.Equal("有效", roots[0].GetProperty("Name").GetString());
    }

    // ---------- 防环 / 删除清授权 / 取消发布检查 ----------

    [Fact]
    public async Task Menu_Parent_Cycle_Is_Rejected()
    {
        await using var db = CreateDb();
        var root = new SysMenu { Name = "一级", MenuType = "folder" };
        db.Menus.Add(root);
        await db.SaveChangesAsync();
        var child = new SysMenu { Name = "二级", MenuType = "folder", ParentId = root.Id };
        db.Menus.Add(child);
        await db.SaveChangesAsync();

        var ctrl = CreateMenu(db);
        // 把一级挂到二级下面：整棵树成环，拒绝
        var result = await ctrl.UpdateMenu(root.Id, new MenuCreateDto { Name = root.Name, ParentId = child.Id, MenuType = "folder" });
        Assert.IsType<BadRequestObjectResult>(result);
        // 拖拽排序同理
        var reorder = await ctrl.Reorder([new MenuReorderItem { Id = root.Id, ParentId = child.Id, SortOrder = 0 }]);
        Assert.IsType<BadRequestObjectResult>(reorder);
        // 库里没动
        Assert.Equal(0, (await db.Menus.FindAsync(root.Id))!.ParentId);
    }

    [Fact]
    public async Task Delete_Menu_Clears_Role_Menus()
    {
        await using var db = CreateDb();
        var (panelId, roleId) = SeedPanelAndRole(db);
        var json = ToJson(await CreateMenu(db).CreateMenu(new MenuCreateDto
        {
            Name = "待删除", MenuType = "publish", ObjectType = "panel", ObjectId = panelId, RoleIds = [roleId]
        }));
        var menuId = json.GetProperty("data").GetProperty("id").GetInt64();
        Assert.True(await db.RoleMenus.AnyAsync(rm => rm.MenuId == menuId));

        await CreateMenu(db).DeleteMenu(menuId);

        Assert.False(await db.RoleMenus.AnyAsync(rm => rm.MenuId == menuId));
        // 发布记录保留（在发布管理里还能看到、还能取消）
        Assert.True(await db.Publishes.AnyAsync(p => p.Title == "待删除"));
    }

    [Fact]
    public async Task Unpublish_Blocked_While_Menu_References()
    {
        await using var db = CreateDb();
        var (panelId, _) = SeedPanelAndRole(db);
        var json = ToJson(await CreateMenu(db).CreateMenu(new MenuCreateDto
        {
            Name = "在用中", MenuType = "publish", ObjectType = "panel", ObjectId = panelId
        }));
        var publishId = json.GetProperty("data").GetProperty("publishId").GetInt64();

        var result = await CreatePublish(db).DeletePublish(publishId);
        Assert.IsType<BadRequestObjectResult>(result);
        Assert.True(await db.Publishes.AnyAsync(p => p.Id == publishId));
    }

    // ---------- 门户取数补同环比 / KPI ----------

    /// <summary>按用途名回答：主查询给本期值，对比查询给上期值，KPI 给 cur/prev/yoy 一行</summary>
    private static StubGateway CompareGateway() => new(request =>
    {
        var rows = request.Purpose switch
        {
            "PortalQuery" => new List<Dictionary<string, object?>> { new() { ["科室"] = "内科", ["金额"] = 100m } },
            "PortalCompare" => new List<Dictionary<string, object?>> { new() { ["科室"] = "内科", ["金额"] = 80m } },
            "PortalQueryKpi" => new List<Dictionary<string, object?>> { new() { ["cur"] = 120m, ["prev"] = 100m, ["yoy"] = 90m } },
            _ => new List<Dictionary<string, object?>>()
        };
        return new BusinessQueryResult { Rows = rows };
    });

    /// <summary>建一套 数据源→数据集→图表（带同比，筛 2025-03，去年同期 2024-03）</summary>
    private static async Task<Chart> SeedCompareChartAsync(BiDbContext db, bool withDimension)
    {
        var datasource = new Datasource { Name = $"ds{Guid.NewGuid():N}", Type = "mysql", ConnString = "server=x" };
        db.Datasources.Add(datasource);
        await db.SaveChangesAsync();
        var dataset = new Dataset { Name = $"ds数据{Guid.NewGuid():N}", DatasourceId = datasource.Id, SqlText = "SELECT 科室, 费用, 就诊日期 FROM t" };
        db.Datasets.Add(dataset);
        await db.SaveChangesAsync();
        db.DatasetFields.AddRange(
            new DatasetField { DatasetId = dataset.Id, FieldName = "科室", DataType = "varchar", Role = "dim" },
            new DatasetField { DatasetId = dataset.Id, FieldName = "费用", DataType = "decimal", Role = "measure", AggType = "sum" },
            new DatasetField { DatasetId = dataset.Id, FieldName = "就诊日期", DataType = "datetime", Role = "date" });
        var spec = withDimension
            ? """{"version":2,"dimensions":[{"field":"科室"}],"measures":[{"field":"费用","agg":"sum","alias":"金额"}],"compare":{"yoyEnabled":true,"momEnabled":false,"dateField":"就诊日期"},"filters":[{"field":"就诊日期","operator":"between","value":["2025-03-01","2025-03-31"]}]}"""
            : """{"version":2,"measures":[{"field":"费用","agg":"sum","alias":"金额"}],"compare":{"yoyEnabled":true,"momEnabled":false,"dateField":"就诊日期"},"filters":[{"field":"就诊日期","operator":"between","value":["2025-03-01","2025-03-31"]}]}""";
        var chart = new Chart { Name = $"同比图{Guid.NewGuid():N}", DatasetId = dataset.Id, ChartType = "bar", ConfigJson = spec };
        db.Charts.Add(chart);
        await db.SaveChangesAsync();
        return chart;
    }

    [Fact]
    public async Task Portal_Query_Returns_Compare_Series_And_Kpi()
    {
        await using var db = CreateDb();

        // 带维度的图：同比线（去年同期 2024-03 的内科）
        var trendChart = await SeedCompareChartAsync(db, withDimension: true);
        db.Publishes.Add(new BiPublish { Title = "趋势", ObjectType = "chart", ObjectId = trendChart.Id, AccessScope = "public", AccessToken = "tok_trend", IsEnabled = true, PublishedBy = 9 });
        // 无维度的图：KPI 条件聚合
        var kpiChart = await SeedCompareChartAsync(db, withDimension: false);
        db.Publishes.Add(new BiPublish { Title = "KPI", ObjectType = "chart", ObjectId = kpiChart.Id, AccessScope = "public", AccessToken = "tok_kpi", IsEnabled = true, PublishedBy = 9 });
        await db.SaveChangesAsync();

        var json = ToJson(await CreatePortal(db, gateway: CompareGateway()).QueryByToken("tok_trend", new PortalQueryDto { ChartId = trendChart.Id }));
        var data = json.GetProperty("data");
        Assert.True(data.TryGetProperty("YoySeries", out var yoy) && yoy.GetArrayLength() == 1, "同比系列缺失");
        Assert.Contains("同比", yoy[0].GetProperty("Name").GetString());
        Assert.Equal(80m, yoy[0].GetProperty("Data")[0].GetDecimal());   // 同比线有上期值（以前门户里是空的）

        var kpiJson = ToJson(await CreatePortal(db, gateway: CompareGateway()).QueryByToken("tok_kpi", new PortalQueryDto { ChartId = kpiChart.Id }));
        var kpi = kpiJson.GetProperty("data").GetProperty("Kpi");
        Assert.Equal(120m, kpi.GetProperty("Current").GetDecimal());
        Assert.Equal(100m, kpi.GetProperty("Previous").GetDecimal());
        Assert.Equal(90m, kpi.GetProperty("Yoy").GetDecimal());
    }

    // ---------- 门户设置 ----------

    [Fact]
    public async Task Portal_Settings_Roundtrip()
    {
        await using var db = CreateDb();
        var menu = new SysMenu { Name = "综合看板", MenuType = "folder" };
        db.Menus.Add(menu);
        await db.SaveChangesAsync();

        await CreateMenu(db).SavePortalSettings(new PortalSettingsDto { Name = "县医院门户", HomeMenuId = menu.Id, Logo = "DataBoard" });

        var json = ToJson(await CreatePortal(db).GetSettings());
        var settings = json.GetProperty("data");
        Assert.Equal("县医院门户", settings.GetProperty("Name").GetString());
        Assert.Equal(menu.Id, settings.GetProperty("HomeMenuId").GetInt64());
        Assert.Equal("DataBoard", settings.GetProperty("Logo").GetString());
        // 首页清掉 = 回欢迎页
        await CreateMenu(db).SavePortalSettings(new PortalSettingsDto { Name = "县医院门户", HomeMenuId = 0 });
        var after = ToJson(await CreatePortal(db).GetSettings()).GetProperty("data");
        var home = after.GetProperty("HomeMenuId");
        Assert.True(home.ValueKind == JsonValueKind.Null || home.GetInt64() == 0);
    }

    // ---------- 备份 ----------

    [Fact]
    public async Task Backup_Roundtrip_Menus_Publishes_Role_Auths()
    {
        var db1 = CreateDb();
        var (panelId, role1Id) = SeedPanelAndRole(db1, panelName: "月度面板", roleCode: "viewer");
        var publish = new BiPublish { Title = "月度看板", ObjectType = "panel", ObjectId = panelId, AccessScope = "role", AccessToken = "tok_backup", IsEnabled = true, PublishedBy = 9, AllowedRoles = $"[{role1Id}]" };
        db1.Publishes.Add(publish);
        await db1.SaveChangesAsync();
        var menu = new SysMenu { Name = "月度看板", MenuType = "publish", PublishId = publish.Id, SortOrder = 3 };
        db1.Menus.Add(menu);
        await db1.SaveChangesAsync();
        db1.RoleMenus.Add(new SysRoleMenu { RoleId = role1Id, MenuId = menu.Id });
        await db1.SaveChangesAsync();

        var exported = await new BackupService(db1, NullLogger(), new ManagementDbOptions()).ExportAsync();
        Assert.Single(exported.Publishes);
        Assert.Single(exported.Menus);
        Assert.Single(exported.RoleMenuAuths);

        // 导入到另一个库：面板同名、角色同编码（对象本身不在这次导入范围，先在目标库备好）
        await using var db2 = CreateDb();
        var role2 = new SysRole { RoleCode = "viewer", RoleName = "数据查看者" };
        db2.Panels.Add(new Panel { Name = "月度面板", PanelType = "pc_dashboard" });
        db2.Roles.Add(role2);
        await db2.SaveChangesAsync();

        var oldToken = publish.AccessToken;
        var import = await new BackupService(db2, NullLogger(), new ManagementDbOptions()).ImportAsync(exported, overwrite: false);
        Assert.True(import.Success, import.Message);
        Assert.Equal(1, import.PublishesImported);
        Assert.Equal(1, import.MenusImported);
        Assert.Equal(1, import.RoleMenusImported);

        var importedPublish = await db2.Publishes.SingleAsync();
        Assert.Equal("role", importedPublish.AccessScope);
        Assert.Contains(role2.Id.ToString(), importedPublish.AllowedRoles);   // 角色按编码对回新库的编号
        Assert.NotEqual(oldToken, importedPublish.AccessToken);               // 令牌重新生成
        Assert.Null(importedPublish.AccessPassword);                          // 密码不迁库
        var importedMenu = await db2.Menus.SingleAsync();
        Assert.Equal("publish", importedMenu.MenuType);
        Assert.Equal(importedPublish.Id, importedMenu.PublishId);
        Assert.True(await db2.RoleMenus.AnyAsync(rm => rm.MenuId == importedMenu.Id && rm.RoleId == role2.Id));
    }

    private static Microsoft.Extensions.Logging.Abstractions.NullLogger<BackupService> NullLogger()
        => new();
}
