using Bi.Api.Controllers;
using Bi.Api.Models;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// 面板复制：名称、类型、配置、备注和全部卡片（三端布局、筛选绑定、排序）都带过去，原件不变。
/// </summary>
public class PanelCopyTests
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

    /// <summary>两张图、一个三张卡片的面板（第三张卡片指向一个已经不存在的图）</summary>
    private sealed record Seed(TestBiDbContext Db, PanelController Controller, Panel Source, long ChartA, long ChartB);

    private static async Task<Seed> SeedAsync(string panelName = "门诊运行监控")
    {
        var db = new TestBiDbContext(new DbContextOptionsBuilder<BiDbContext>()
            .UseInMemoryDatabase($"bi-panel-copy-{Guid.NewGuid():N}").Options);
        var dataset = new Dataset { Name = "门诊", DatasourceId = 1, SqlText = "SELECT 1" };
        db.Datasets.Add(dataset);
        await db.SaveChangesAsync();
        var chartA = new Chart { Name = "门诊人次", DatasetId = dataset.Id, ChartType = "bar" };
        var chartB = new Chart { Name = "收费金额", DatasetId = dataset.Id, ChartType = "pie" };
        db.Charts.AddRange(chartA, chartB);
        await db.SaveChangesAsync();

        var panel = new Panel
        {
            Name = panelName,
            PanelType = "big_screen",
            ConfigJson = """{"version":2,"filterRoles":[{"id":"time","role":"time","type":"daterange"}]}""",
            Remark = "挂在门诊大厅的屏上",
            Items =
            [
                new PanelItem
                {
                    ChartId = chartA.Id, LayoutJson = """{"x":0,"y":0,"w":12,"h":10}""",
                    ScreenLayoutJson = """{"x":0,"y":0,"w":24,"h":20}""", MobileLayoutJson = null,
                    ConfigJson = """{"bindings":{"time":"visit_date"}}""", SortOrder = 1
                },
                new PanelItem
                {
                    ChartId = chartB.Id, LayoutJson = """{"x":12,"y":0,"w":12,"h":10}""",
                    ScreenLayoutJson = null, MobileLayoutJson = """{"x":0,"y":10,"w":4,"h":8}""",
                    ConfigJson = null, SortOrder = 2
                },
                new PanelItem { ChartId = 999_999, LayoutJson = """{"x":0,"y":10,"w":24,"h":6}""", SortOrder = 3 }
            ]
        };
        db.Panels.Add(panel);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return new Seed(db, new PanelController(db), panel, chartA.Id, chartB.Id);
    }

    private static T Value<T>(ActionResult<ApiResponse<T>> action)
        => Assert.IsType<ApiResponse<T>>(Assert.IsType<OkObjectResult>(action.Result).Value).Data!;

    [Fact]
    public async Task Copy_Brings_Everything_Over_And_Leaves_The_Source_Alone()
    {
        var seed = await SeedAsync();

        var result = Value(await seed.Controller.Copy(seed.Source.Id, null));

        Assert.NotEqual(seed.Source.Id, result.Id);
        Assert.Equal("门诊运行监控 副本", result.Name);
        Assert.Equal(2, result.ItemCount);
        Assert.Equal(1, result.SkippedItems);

        var copy = (await seed.Db.Panels.Include(p => p.Items).FirstOrDefaultAsync(p => p.Id == result.Id))!;
        Assert.Equal("big_screen", copy.PanelType);
        Assert.Equal(seed.Source.ConfigJson, copy.ConfigJson);
        Assert.Equal("挂在门诊大厅的屏上", copy.Remark);
        var items = copy.Items.OrderBy(i => i.SortOrder).ToList();
        Assert.Equal(2, items.Count);
        Assert.Equal(seed.ChartA, items[0].ChartId);
        Assert.Equal("""{"x":0,"y":0,"w":12,"h":10}""", items[0].LayoutJson);
        Assert.Equal("""{"x":0,"y":0,"w":24,"h":20}""", items[0].ScreenLayoutJson);
        Assert.Null(items[0].MobileLayoutJson);
        Assert.Equal("""{"bindings":{"time":"visit_date"}}""", items[0].ConfigJson);
        Assert.Equal(1, items[0].SortOrder);
        Assert.Equal(seed.ChartB, items[1].ChartId);
        Assert.Null(items[1].ScreenLayoutJson);
        Assert.Equal("""{"x":0,"y":10,"w":4,"h":8}""", items[1].MobileLayoutJson);
        Assert.Null(items[1].ConfigJson);

        // 原件不变：还是三张卡片，第三张（图已不存在）也原样留着
        seed.Db.ChangeTracker.Clear();
        var source = (await seed.Db.Panels.Include(p => p.Items).FirstOrDefaultAsync(p => p.Id == seed.Source.Id))!;
        Assert.Equal("门诊运行监控", source.Name);
        Assert.Equal(3, source.Items.Count);
    }

    [Fact]
    public async Task Copy_Uses_A_Numbered_Name_When_The_Default_Is_Taken()
    {
        var seed = await SeedAsync("大屏");

        var first = Value(await seed.Controller.Copy(seed.Source.Id, null));
        var second = Value(await seed.Controller.Copy(seed.Source.Id, null));

        Assert.Equal("大屏 副本", first.Name);
        Assert.Equal("大屏 副本 2", second.Name);
    }

    [Fact]
    public async Task Copy_Accepts_A_Custom_Name_And_Rejects_Too_Long_Ones()
    {
        var seed = await SeedAsync();

        var custom = Value(await seed.Controller.Copy(seed.Source.Id, new PanelCopyDto { Name = "  大屏（新）  " }));
        Assert.Equal("大屏（新）", custom.Name);

        var action = await seed.Controller.Copy(seed.Source.Id, new PanelCopyDto { Name = new string('长', 101) });
        var body = Assert.IsType<ApiResponse<PanelCopyResultDto>>(Assert.IsType<OkObjectResult>(action.Result).Value);
        Assert.NotEqual(0, body.Code);
        Assert.Contains("100", body.Message);
        Assert.Equal(2, await seed.Db.Panels.CountAsync());
    }

    [Fact]
    public async Task Default_Copy_Name_Of_A_Long_Panel_Name_Still_Fits_The_Column()
    {
        var seed = await SeedAsync(new string('长', 100));

        var result = Value(await seed.Controller.Copy(seed.Source.Id, null));

        Assert.True(result.Name.Length <= 100);
        Assert.EndsWith(" 副本", result.Name);
    }

    [Fact]
    public async Task Copy_Of_A_Missing_Panel_Returns_Not_Found()
    {
        var seed = await SeedAsync();

        var action = await seed.Controller.Copy(999, null);

        var body = Assert.IsType<ApiResponse<PanelCopyResultDto>>(Assert.IsType<OkObjectResult>(action.Result).Value);
        Assert.Equal(404, body.Code);
        Assert.Equal("面板不存在", body.Message);
    }
}
