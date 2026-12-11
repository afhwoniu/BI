using System.Security.Claims;
using System.Text.Json;
using Bi.Api.Controllers;
using Bi.Application.Charts;
using Bi.Application.Permissions;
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
/// 多端方案阶段4：门户菜单合并（公开 ∪ 角色授权并保留父级目录）、报表 ConfigJson 透出与发布默认私有/密码保护。
/// </summary>
public class PortalMenuAndPublishTests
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
        public Task<BusinessQueryResult> ExecuteAsync(BusinessQueryRequest request, CancellationToken ct = default)
            => Task.FromResult(new BusinessQueryResult());

        public Task<object?> ExecuteScalarAsync(BusinessQueryRequest request, CancellationToken ct = default)
            => Task.FromResult<object?>(null);

        public void EnsureSafe(string sql) { }
    }

    private sealed class StubDataPerm : IDataPermissionService
    {
        public Task<List<DataPermissionFilter>> GetUserFiltersAsync(long? userId, CancellationToken ct = default)
            => Task.FromResult(new List<DataPermissionFilter>());
    }

    /// <summary>固定的功能权限：给什么码有什么码（校验发布/挂菜单的人自己的查看权限用）</summary>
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
            .UseInMemoryDatabase($"bi-portal-p4-{Guid.NewGuid():N}")
            .Options;
        return new TestBiDbContext(options);
    }

    private static PortalController CreatePortal(BiDbContext db, long? userId = null)
    {
        var http = new DefaultHttpContext();
        if (userId.HasValue)
        {
            var identity = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, userId.Value.ToString())
            }, "TestAuth");
            http.User = new ClaimsPrincipal(identity);
        }
        return new PortalController(db, new StubGateway(), new StubDataPerm(), new ChartParamResolver(db),
            new ParamOptionsResolver(db, new StubGateway(), new StubDataPerm(), new MemoryCache(new MemoryCacheOptions())))
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
    }

    private static PublishController CreatePublish(BiDbContext db, long userId = 1, IPermissionService? perm = null)
    {
        var http = new DefaultHttpContext();
        http.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString())
        }, "TestAuth"));
        return new PublishController(db, perm ?? new StubPerm("*"))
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

    [Fact]
    public async Task PortalMenus_Merges_Public_And_Role_And_Preserves_Parent_Folders()
    {
        await using var db = CreateDb();

        var roleA = new SysRole { RoleCode = "dept_a", RoleName = "科室A" };
        var roleB = new SysRole { RoleCode = "dept_b", RoleName = "科室B" };
        db.Roles.AddRange(roleA, roleB);
        await db.SaveChangesAsync();

        // 发布指向的对象要真实存在（对象已被删除的发布不会再出现在门户菜单里）
        var panel = new Panel { Name = "看板面板", PanelType = "pc_dashboard" };
        db.Panels.Add(panel);
        await db.SaveChangesAsync();

        var pubPublic = new BiPublish { Title = "公开看板", ObjectType = "panel", ObjectId = panel.Id, AccessScope = "public", AccessToken = "tok_pub", IsEnabled = true, PublishedBy = 99 };
        var pubRoleA = new BiPublish { Title = "科室A内部", ObjectType = "panel", ObjectId = panel.Id, AccessScope = "role", AllowedRoles = $"[{roleA.Id}]", AccessToken = "tok_ra", IsEnabled = true, PublishedBy = 99 };
        var pubRoleB = new BiPublish { Title = "科室B内部", ObjectType = "panel", ObjectId = panel.Id, AccessScope = "role", AllowedRoles = $"[{roleB.Id}]", AccessToken = "tok_rb", IsEnabled = true, PublishedBy = 99 };
        var pubDisabled = new BiPublish { Title = "已停用公开", ObjectType = "panel", ObjectId = panel.Id, AccessScope = "public", AccessToken = "tok_dis", IsEnabled = false, PublishedBy = 99 };
        var pubOtherPrivate = new BiPublish { Title = "他人私有", ObjectType = "panel", ObjectId = panel.Id, AccessScope = "private", AccessToken = "tok_priv", IsEnabled = true, PublishedBy = 99 };
        db.Publishes.AddRange(pubPublic, pubRoleA, pubRoleB, pubDisabled, pubOtherPrivate);
        await db.SaveChangesAsync();

        // 目录结构：公共目录 -> 公开项 / 停用项；内部目录 -> 科室A项 / 科室B项 / 他人私有项
        var folderPub = new SysMenu { Name = "公共展示", ParentId = 0, MenuType = "folder", SortOrder = 1, IsVisible = true };
        var folderInner = new SysMenu { Name = "内部分析", ParentId = 0, MenuType = "folder", SortOrder = 2, IsVisible = true };
        db.Menus.AddRange(folderPub, folderInner);
        await db.SaveChangesAsync();

        var mPub = new SysMenu { Name = "医院总览", ParentId = folderPub.Id, MenuType = "publish", PublishId = pubPublic.Id, SortOrder = 1, IsVisible = true };
        var mDis = new SysMenu { Name = "已停用", ParentId = folderPub.Id, MenuType = "publish", PublishId = pubDisabled.Id, SortOrder = 2, IsVisible = true };
        var mRoleA = new SysMenu { Name = "A科月报", ParentId = folderInner.Id, MenuType = "publish", PublishId = pubRoleA.Id, SortOrder = 1, IsVisible = true };
        var mRoleB = new SysMenu { Name = "B科月报", ParentId = folderInner.Id, MenuType = "publish", PublishId = pubRoleB.Id, SortOrder = 2, IsVisible = true };
        var mPriv = new SysMenu { Name = "他人私有", ParentId = folderInner.Id, MenuType = "publish", PublishId = pubOtherPrivate.Id, SortOrder = 3, IsVisible = true };
        db.Menus.AddRange(mPub, mDis, mRoleA, mRoleB, mPriv);
        await db.SaveChangesAsync();

        // 用户10：无角色菜单授权；用户20：属于 roleA，且仅勾选子菜单 mRoleA（故意不勾选父目录 folderInner）+ 误配 mPriv
        db.UserRoles.Add(new SysUserRole { UserId = 20, RoleId = roleA.Id });
        db.RoleMenus.AddRange(
            new SysRoleMenu { RoleId = roleA.Id, MenuId = mRoleA.Id },
            new SysRoleMenu { RoleId = roleA.Id, MenuId = mPriv.Id }
        );
        await db.SaveChangesAsync();

        // 1. 匿名：只看得到 公共展示 -> 医院总览，不含空目录 内部分析，不含停用项
        var anonJson = ToJson(await CreatePortal(db, null).GetPublicMenus());
        var anonRoots = anonJson.GetProperty("data");
        Assert.Equal(1, anonRoots.GetArrayLength());
        Assert.Equal("公共展示", anonRoots[0].GetProperty("Name").GetString());
        Assert.Equal(1, anonRoots[0].GetProperty("Children").GetArrayLength());
        Assert.Equal("医院总览", anonRoots[0].GetProperty("Children")[0].GetProperty("Name").GetString());

        // 2. 登录无角色菜单的用户10：仍能看到公开菜单，不会登录反而变空
        var noRoleJson = ToJson(await CreatePortal(db, 10).GetUserMenus());
        var noRoleRoots = noRoleJson.GetProperty("data");
        Assert.Equal(1, noRoleRoots.GetArrayLength());
        Assert.Equal("公共展示", noRoleRoots[0].GetProperty("Name").GetString());

        // 3. 登录有角色菜单的用户20：合并 公共展示 + 内部分析（自动补回父目录），且过滤掉他人私有与科室B
        var userJson = ToJson(await CreatePortal(db, 20).GetUserMenus());
        var userRoots = userJson.GetProperty("data");
        Assert.Equal(2, userRoots.GetArrayLength());
        Assert.Equal("公共展示", userRoots[0].GetProperty("Name").GetString());
        Assert.Equal("内部分析", userRoots[1].GetProperty("Name").GetString());
        var innerChildren = userRoots[1].GetProperty("Children");
        Assert.Equal(1, innerChildren.GetArrayLength());
        Assert.Equal("A科月报", innerChildren[0].GetProperty("Name").GetString());
    }

    [Fact]
    public async Task ViewByToken_Report_Returns_Report_Page_And_Item_ConfigJson()
    {
        await using var db = CreateDb();
        var report = new BiReport
        {
            Name = "月度运营报表",
            ReportType = "monthly",
            ConfigJson = """{"version":2,"filterRoles":[{"id":"fr_time","role":"time","label":"统计月份"}]}"""
        };
        db.Reports.Add(report);
        await db.SaveChangesAsync();

        var page = new BiReportPage
        {
            ReportId = report.Id,
            Title = "第一页",
            SortOrder = 1,
            ConfigJson = """{"paper":"A4","orientation":"portrait"}"""
        };
        db.ReportPages.Add(page);
        await db.SaveChangesAsync();

        db.ReportItems.Add(new BiReportItem
        {
            PageId = page.Id,
            ItemType = "text",
            TextContent = "<p>概况</p>",
            LayoutJson = """{"x":10,"y":10,"width":180,"height":30}""",
            StyleJson = "{}",
            ConfigJson = """{"bindings":{"fr_time":"visit_date"}}""",
            SortOrder = 1
        });
        db.Publishes.Add(new BiPublish
        {
            Title = "公开月报",
            ObjectType = "report",
            ObjectId = report.Id,
            AccessScope = "public",
            AccessToken = "tok_rpt_cfg",
            IsEnabled = true,
            PublishedBy = 1
        });
        await db.SaveChangesAsync();

        var json = ToJson(await CreatePortal(db, null).ViewByToken("tok_rpt_cfg"));
        var content = json.GetProperty("data").GetProperty("Content");
        Assert.Contains("fr_time", content.GetProperty("ConfigJson").GetString());
        var p0 = content.GetProperty("Pages")[0];
        Assert.Contains("A4", p0.GetProperty("ConfigJson").GetString());
        var i0 = p0.GetProperty("Items")[0];
        Assert.Contains("visit_date", i0.GetProperty("ConfigJson").GetString());
    }

    [Fact]
    public async Task PublishController_Defaults_Private_Exposes_AllowedRoles_And_Preserves_Password_On_Edit()
    {
        await using var db = CreateDb();
        var ctrl = CreatePublish(db, userId: 7);

        // 发布前会校验对象存在：先建一个真实的面板
        var panel = new Panel { Name = "发布校验用面板", PanelType = "pc_dashboard" };
        db.Panels.Add(panel);
        await db.SaveChangesAsync();

        // 1. 不传 AccessScope 时默认 private；设访问密码
        var createJson = ToJson(await ctrl.CreatePublish(new PublishCreateDto
        {
            Title = "私有测试发布",
            ObjectType = "panel",
            ObjectId = panel.Id,
            AccessPassword = "sec-123"
        }));
        var pubId = createJson.GetProperty("data").GetProperty("id").GetInt64();

        // 2. 更新为按角色访问且不传新密码：保留原密码、写入 AllowedRoles
        ToJson(await ctrl.UpdatePublish(pubId, new PublishCreateDto
        {
            Title = "角色测试发布",
            ObjectType = "panel",
            ObjectId = panel.Id,
            AccessScope = "role",
            AllowedRoles = "[1,2]",
            AccessPassword = ""
        }));

        var listJson = ToJson(await ctrl.GetPublishList("panel"));
        var row = listJson.GetProperty("data")[0];
        Assert.Equal("role", row.GetProperty("AccessScope").GetString());
        Assert.Equal("[1,2]", row.GetProperty("AllowedRoles").GetString());
        Assert.True(row.GetProperty("HasPassword").GetBoolean());
        Assert.False(row.TryGetProperty("AccessPassword", out _));

        var saved = await db.Publishes.FindAsync(pubId);
        Assert.Equal("sec-123", saved!.AccessPassword);

        // 3. 显式 ClearPassword 且切回 private：清密码、清 AllowedRoles
        ToJson(await ctrl.UpdatePublish(pubId, new PublishCreateDto
        {
            Title = "私有发布",
            ObjectType = "panel",
            ObjectId = panel.Id,
            AccessScope = "private",
            ClearPassword = true
        }));
        var after = await db.Publishes.FindAsync(pubId);
        Assert.Null(after!.AccessPassword);
        Assert.Null(after.AllowedRoles);
    }
}
