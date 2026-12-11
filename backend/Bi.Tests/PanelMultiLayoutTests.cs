using System.Text.Json;
using Bi.Api.Controllers;
using Bi.Api.Models;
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
/// 多端方案阶段2：面板三端独立布局（PC / 大屏 / 手机）与启用端配置。
/// 用内存数据库跑真实控制器，覆盖面板列表/详情/保存、空白 jsonb 归一化、门户内容返回两份布局和筛选绑定。
/// </summary>
public class PanelMultiLayoutTests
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

    private static async Task<(PanelController PanelCtrl, PortalController PortalCtrl, BiDbContext Db, long ChartId)> CreateAsync()
    {
        var options = new DbContextOptionsBuilder<BiDbContext>()
            .UseInMemoryDatabase($"bi-panel-multi-{Guid.NewGuid():N}")
            .Options;
        var db = new TestBiDbContext(options);

        var ds = new Datasource { Name = "测试库", Type = "postgresql", ConnString = "Host=UnitTest" };
        db.Datasources.Add(ds);
        await db.SaveChangesAsync();
        var dataset = new Dataset { Name = "测试集", DatasourceId = ds.Id, SqlText = "SELECT 1" };
        db.Datasets.Add(dataset);
        await db.SaveChangesAsync();
        var chart = new Chart { Name = "门诊人次", DatasetId = dataset.Id, ChartType = "bar" };
        db.Charts.Add(chart);
        await db.SaveChangesAsync();

        var panelCtrl = new PanelController(db);
        var portalCtrl = new PortalController(db, new StubGateway(), new StubDataPerm(), new ChartParamResolver(db),
            new ParamOptionsResolver(db, new StubGateway(), new StubDataPerm(), new MemoryCache(new MemoryCacheOptions())))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        return (panelCtrl, portalCtrl, db, chart.Id);
    }

    private static T Value<T>(ActionResult<ApiResponse<T>> result)
    {
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var body = Assert.IsType<ApiResponse<T>>(ok.Value);
        Assert.Equal(0, body.Code);
        return body.Data!;
    }

    [Fact]
    public async Task Save_And_Read_Persists_Three_Device_Layouts_And_Normalizes_Blank_Jsonb_To_Null()
    {
        var (ctrl, _, db, chartId) = await CreateAsync();
        var configJson = """{"version":2,"devices":{"pc":{"enabled":true,"theme":"light"},"screen":{"enabled":true,"theme":"dark","designWidth":1920,"designHeight":1080},"mobile":{"enabled":false,"theme":"light"}}}""";

        var panelId = Value(await ctrl.Create(new PanelCreateDto
        {
            Name = "多端测试面板",
            PanelType = "pc_dashboard",
            ConfigJson = configJson
        }));

        Value(await ctrl.Update(panelId, new PanelUpdateDto
        {
            Name = "多端测试面板",
            PanelType = "pc_dashboard",
            ConfigJson = configJson,
            Items = new List<PanelItemUpdateDto>
            {
                new()
                {
                    ChartId = chartId,
                    LayoutJson = """{"x":0,"y":0,"w":6,"h":8}""",
                    ScreenLayoutJson = """{"x":0,"y":0,"w":12,"h":10}""",
                    MobileLayoutJson = """{"x":0,"y":0,"w":4,"h":8,"hidden":true}""",
                    ConfigJson = """{"bindings":{"fr_time":"visit_date"}}""",
                    SortOrder = 1
                },
                new()
                {
                    ChartId = chartId,
                    LayoutJson = """{"x":6,"y":0,"w":6,"h":8}""",
                    // 空白串必须归一化为 null，避免 PostgreSQL jsonb 列解析失败
                    ScreenLayoutJson = "   ",
                    MobileLayoutJson = "",
                    ConfigJson = " ",
                    SortOrder = 2
                }
            }
        }));

        // 列表返回 ConfigJson（供列表页判断各端启用状态）
        var list = Value(await ctrl.GetList());
        var row = Assert.Single(list);
        Assert.Equal(configJson, row.ConfigJson);

        // 详情返回三份布局
        var detail = Value(await ctrl.GetById(panelId));
        Assert.Equal(2, detail.Items.Count);
        Assert.Equal("""{"x":0,"y":0,"w":12,"h":10}""", detail.Items[0].ScreenLayoutJson);
        Assert.Equal("""{"x":0,"y":0,"w":4,"h":8,"hidden":true}""", detail.Items[0].MobileLayoutJson);
        Assert.Null(detail.Items[1].ScreenLayoutJson);
        Assert.Null(detail.Items[1].MobileLayoutJson);
        Assert.Null(detail.Items[1].ConfigJson);

        // 核对库里确实是 null
        var stored = await db.PanelItems.OrderBy(i => i.SortOrder).ToListAsync();
        Assert.Null(stored[1].ScreenLayoutJson);
        Assert.Null(stored[1].MobileLayoutJson);
    }

    [Fact]
    public async Task Portal_ViewByToken_Returns_Screen_Mobile_Layouts_And_Item_Bindings()
    {
        var (panelCtrl, portalCtrl, db, chartId) = await CreateAsync();
        var panelId = Value(await panelCtrl.Create(new PanelCreateDto { Name = "公开面板", PanelType = "pc_dashboard" }));
        Value(await panelCtrl.Update(panelId, new PanelUpdateDto
        {
            Name = "公开面板",
            PanelType = "pc_dashboard",
            ConfigJson = """{"version":2}""",
            Items = new List<PanelItemUpdateDto>
            {
                new()
                {
                    ChartId = chartId,
                    LayoutJson = """{"x":0,"y":0,"w":6,"h":8}""",
                    ScreenLayoutJson = """{"x":2,"y":0,"w":10,"h":9}""",
                    MobileLayoutJson = """{"x":0,"y":0,"w":4,"h":8}""",
                    ConfigJson = """{"bindings":{"fr_org":"org_code"}}""",
                    SortOrder = 1
                }
            }
        }));

        db.Publishes.Add(new BiPublish
        {
            Title = "公开大屏",
            ObjectType = "panel",
            ObjectId = panelId,
            AccessToken = "tok-screen-test",
            AccessScope = "public",
            IsEnabled = true
        });
        await db.SaveChangesAsync();

        var ok = Assert.IsType<OkObjectResult>(await portalCtrl.ViewByToken("tok-screen-test"));
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(ok.Value, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        var item = doc.RootElement.GetProperty("data").GetProperty("content").GetProperty("items")[0];
        Assert.Equal("""{"x":2,"y":0,"w":10,"h":9}""", item.GetProperty("screenLayoutJson").GetString());
        Assert.Equal("""{"x":0,"y":0,"w":4,"h":8}""", item.GetProperty("mobileLayoutJson").GetString());
        Assert.Equal("""{"bindings":{"fr_org":"org_code"}}""", item.GetProperty("configJson").GetString());
    }
}
