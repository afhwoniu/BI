using Bi.Api.Controllers;
using Bi.Api.Models;
using Bi.Application.Services;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// 图表分类：创建时归档、批量归类、分类改名。
/// 用内存数据库跑真实的控制器逻辑（EF 变更跟踪、保存、列表投影），不依赖任何外部数据库。
/// </summary>
public class ChartCategoryTests
{
    private sealed class TestBiDbContext : BiDbContext
    {
        public TestBiDbContext(DbContextOptions<BiDbContext> options) : base(options) { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            // pgvector 的向量类型只有 PostgreSQL 驱动能映射；内存库里用不到，直接不映射
            modelBuilder.Entity<KnowledgeChunk>().Ignore(e => e.Embedding);
        }
    }

    private sealed class NoopCache : IChartCacheService
    {
        public Task<List<Dictionary<string, object>>?> GetAsync(long chartId, string? filterJson) => Task.FromResult<List<Dictionary<string, object>>?>(null);
        public Task SetAsync(long chartId, string? filterJson, List<Dictionary<string, object>> data, TimeSpan? expiration = null) => Task.CompletedTask;
        public Task ClearChartCacheAsync(long chartId) => Task.CompletedTask;
        public Task ClearAllCacheAsync() => Task.CompletedTask;
        public CacheStats GetStats() => new();
    }

    private static readonly DateTime Old = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static async Task<(ChartController Controller, BiDbContext Db)> CreateAsync()
    {
        var options = new DbContextOptionsBuilder<BiDbContext>()
            .UseInMemoryDatabase($"bi-chart-category-{Guid.NewGuid():N}")
            .Options;
        var db = new TestBiDbContext(options);
        // 图表 → 数据集 → 数据源：列表/详情会带出数据集名称，内存库按内连接处理必填关联，所以关联的对象要真的存在
        var datasource = new Datasource { Name = "测试数据源", Type = "postgresql", ConnString = "Host=UnitTest" };
        db.Datasources.Add(datasource);
        await db.SaveChangesAsync();
        var dataset = new Dataset { Name = "测试数据集", DatasourceId = datasource.Id, SqlText = "SELECT 1" };
        db.Datasets.Add(dataset);
        await db.SaveChangesAsync();
        // 归类不应改变更新时间，所以给每张图表一个固定的旧时间，方便断言
        db.Charts.AddRange(
            new Chart { Name = "门诊人次", DatasetId = dataset.Id, Category = null, CreatedAt = Old, UpdatedAt = Old },
            new Chart { Name = "收费金额", DatasetId = dataset.Id, Category = "运营", CreatedAt = Old, UpdatedAt = Old },
            new Chart { Name = "床位使用率", DatasetId = dataset.Id, Category = "运营", CreatedAt = Old, UpdatedAt = Old },
            new Chart { Name = "药占比", DatasetId = dataset.Id, Category = "质控", CreatedAt = Old, UpdatedAt = Old });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        // 归类/改名/列表/创建/保存不碰下面这些依赖
        var controller = new ChartController(db, new NoopCache(), null!, null!, null!, NullLogger<ChartController>.Instance);
        return (controller, db);
    }

    private static long IdOf(BiDbContext db, string name) => db.Charts.Single(c => c.Name == name).Id;

    private static long DatasetIdOf(BiDbContext db) => db.Datasets.Single().Id;

    /// <summary>控制器返回 Ok(响应体)：取出里面的统一响应</summary>
    private static ApiResponse<T> Value<T>(ActionResult<ApiResponse<T>> result)
        => Assert.IsType<ApiResponse<T>>(Assert.IsType<OkObjectResult>(result.Result!).Value);

    private static async Task<Dictionary<string, string?>> CategoriesByNameAsync(BiDbContext db)
    {
        db.ChangeTracker.Clear();
        return await db.Charts.ToDictionaryAsync(c => c.Name, c => c.Category);
    }

    // ---------- 创建 ----------

    [Fact]
    public async Task Create_Should_Store_Trimmed_Category_And_Blank_Means_None()
    {
        var (controller, db) = await CreateAsync();
        var datasetId = DatasetIdOf(db);

        var created = Value(await controller.Create(new ChartCreateDto { Name = "新图表", DatasetId = datasetId, Category = "  财务  " }));
        Assert.Equal(0, created.Code);
        Assert.Equal("财务", (await db.Charts.FindAsync(created.Data))!.Category);

        var blank = Value(await controller.Create(new ChartCreateDto { Name = "没分类", DatasetId = datasetId, Category = "   " }));
        Assert.Null((await db.Charts.FindAsync(blank.Data))!.Category);
    }

    // ---------- 批量归类 ----------

    [Fact]
    public async Task Assign_Should_Move_Selected_Charts_Only_And_Keep_UpdatedAt()
    {
        var (controller, db) = await CreateAsync();
        var target = new List<long> { IdOf(db, "门诊人次"), IdOf(db, "药占比") };

        var result = Value(await controller.AssignCategory(new ChartCategoryAssignDto { Ids = target, Category = " 财务 " }));

        Assert.Equal(0, result.Code);
        Assert.Equal(
            new Dictionary<string, string?> { ["门诊人次"] = "财务", ["收费金额"] = "运营", ["床位使用率"] = "运营", ["药占比"] = "财务" },
            await CategoriesByNameAsync(db));
        db.ChangeTracker.Clear();
        Assert.All(await db.Charts.ToListAsync(), c => Assert.Equal(Old, c.UpdatedAt));
    }

    [Fact]
    public async Task Assign_With_Blank_Category_Should_Move_Out_Of_Category()
    {
        var (controller, db) = await CreateAsync();
        var id = IdOf(db, "收费金额");

        var result = Value(await controller.AssignCategory(new ChartCategoryAssignDto { Ids = [id] }));

        Assert.Equal(0, result.Code);
        Assert.Null((await CategoriesByNameAsync(db))["收费金额"]);
        Assert.Equal("运营", (await db.Charts.SingleAsync(c => c.Name == "床位使用率")).Category);
    }

    [Fact]
    public async Task Assign_Should_Ignore_Duplicate_And_Missing_Ids()
    {
        var (controller, db) = await CreateAsync();
        var id = IdOf(db, "门诊人次");

        var result = Value(await controller.AssignCategory(new ChartCategoryAssignDto { Ids = [id, id, 999999], Category = "财务" }));

        Assert.Equal(0, result.Code);
        Assert.Equal("财务", (await CategoriesByNameAsync(db))["门诊人次"]);
        Assert.Equal(4, await db.Charts.CountAsync());
    }

    [Fact]
    public async Task Assign_Should_Reject_Empty_Selection_And_Too_Long_Name()
    {
        var (controller, _) = await CreateAsync();

        var none = Value(await controller.AssignCategory(new ChartCategoryAssignDto { Category = "财务" }));
        Assert.Equal("没有选择图表", none.Message);

        // ids 传 null（请求体里 "ids": null）也要当成没选
        var nul = Value(await controller.AssignCategory(new ChartCategoryAssignDto { Ids = null!, Category = "财务" }));
        Assert.Equal("没有选择图表", nul.Message);

        var tooLong = Value(await controller.AssignCategory(new ChartCategoryAssignDto { Ids = [1], Category = new string('一', 51) }));
        Assert.Equal("分类名称最多 50 个字", tooLong.Message);

        var longest = Value(await controller.AssignCategory(new ChartCategoryAssignDto { Ids = [1], Category = new string('一', 50) }));
        Assert.Equal(0, longest.Code);
    }

    // ---------- 分类改名 ----------

    [Fact]
    public async Task Rename_Should_Move_All_Charts_And_Merge_Into_Existing_Category()
    {
        var (controller, db) = await CreateAsync();

        var result = Value(await controller.RenameCategory(new ChartCategoryRenameDto { From = "运营", To = "质控" }));

        Assert.Equal(0, result.Code);
        Assert.Equal(
            new Dictionary<string, string?> { ["门诊人次"] = null, ["收费金额"] = "质控", ["床位使用率"] = "质控", ["药占比"] = "质控" },
            await CategoriesByNameAsync(db));
    }

    [Fact]
    public async Task Rename_Should_Reject_Blank_And_Too_Long_Names()
    {
        var (controller, _) = await CreateAsync();

        foreach (var (oldName, newName) in new[] { ("", "新名"), ("  ", "新名"), ("运营", ""), ("运营", "  ") })
        {
            var result = Value(await controller.RenameCategory(new ChartCategoryRenameDto { From = oldName, To = newName }));
            Assert.Equal("请填写原分类名和新分类名", result.Message);
        }

        var tooLong = Value(await controller.RenameCategory(new ChartCategoryRenameDto { From = "运营", To = new string('一', 51) }));
        Assert.Equal("分类名称最多 50 个字", tooLong.Message);
    }

    [Fact]
    public async Task Rename_To_Same_Name_Should_Succeed_Without_Changes()
    {
        var (controller, db) = await CreateAsync();

        var result = Value(await controller.RenameCategory(new ChartCategoryRenameDto { From = "运营", To = " 运营 " }));

        Assert.Equal(0, result.Code);
        Assert.Equal(2, await db.Charts.CountAsync(c => c.Category == "运营"));
    }

    // ---------- 与保存图表的关系 ----------

    [Fact]
    public async Task Update_Should_Not_Clear_Category()
    {
        var (controller, db) = await CreateAsync();
        var id = IdOf(db, "收费金额");
        var datasetId = DatasetIdOf(db);

        // 设计器保存图表走 PUT /chart/{id}（请求体里没有分类），分类另外走批量归类
        var updated = Value(await controller.Update(id, new ChartUpdateDto { Name = "收费金额（改）", DatasetId = datasetId, ChartType = "line" }));
        Assert.Equal(0, updated.Code);
        Assert.Equal("运营", (await CategoriesByNameAsync(db))["收费金额（改）"]);

        var assigned = Value(await controller.AssignCategory(new ChartCategoryAssignDto { Ids = [id], Category = "财务" }));
        Assert.Equal(0, assigned.Code);
        Assert.Equal("财务", (await CategoriesByNameAsync(db))["收费金额（改）"]);
    }

    [Fact]
    public async Task List_And_Detail_Should_Return_Category()
    {
        var (controller, db) = await CreateAsync();

        var list = Value(await controller.GetList());
        Assert.Equal(0, list.Code);
        Assert.Equal(4, list.Data!.Count);
        Assert.Equal(
            new Dictionary<string, string?> { ["门诊人次"] = null, ["收费金额"] = "运营", ["床位使用率"] = "运营", ["药占比"] = "质控" },
            list.Data.ToDictionary(c => c.Name, c => c.Category));
        Assert.All(list.Data, c => Assert.Equal("测试数据集", c.DatasetName));

        var detail = Value(await controller.GetById(IdOf(db, "药占比")));
        Assert.Equal(0, detail.Code);
        Assert.Equal("质控", detail.Data!.Category);
        Assert.Equal("测试数据集", detail.Data.DatasetName);
    }

    [Fact]
    public void Ai_Generated_Category_Name_Should_Be_Stable()
    {
        // 名称改了，已有的 AI 图表仍留在旧分类里，所以不要轻易改
        Assert.Equal("AI 生成", Chart.AiGeneratedCategory);
    }
}
