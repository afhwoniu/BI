using System.Security.Claims;
using System.Text.Json;
using Bi.Api.Controllers;
using Bi.Api.Models;
using Bi.Application.Charts;
using Bi.Application.Permissions;
using Bi.Application.Services;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// 体验优化阶段 A（S1）：禁用的数据源不能查——图表查询接口这一段。
/// 这个接口是先读结果缓存、再走 SQL 网关的：只在网关里把关的话，禁用以后缓存里的结果还会被返回一段时间。
/// 用内存数据库跑真实控制器，网关和缓存换成记录调用的桩。
/// </summary>
public class ChartQueryDatasourceTests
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

    /// <summary>每次都"命中"的缓存：返回一行一看就知道来自缓存的数据，并记下被读了多少次</summary>
    private sealed class HitCache : IChartCacheService
    {
        public int Reads { get; private set; }

        public Task<List<Dictionary<string, object>>?> GetAsync(long chartId, string? filterJson)
        {
            Reads++;
            return Task.FromResult<List<Dictionary<string, object>>?>([new() { ["dept"] = "缓存里的科室", ["cnt"] = 999 }]);
        }

        public Task SetAsync(long chartId, string? filterJson, List<Dictionary<string, object>> data, TimeSpan? expiration = null) => Task.CompletedTask;
        public Task ClearChartCacheAsync(long chartId) => Task.CompletedTask;
        public Task ClearAllCacheAsync() => Task.CompletedTask;
        public CacheStats GetStats() => new();
    }

    /// <summary>记下实际执行了几条 SQL 的网关桩</summary>
    private sealed class CountingGateway : IBusinessSqlGateway
    {
        public int Calls { get; private set; }

        public Task<BusinessQueryResult> ExecuteAsync(BusinessQueryRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new BusinessQueryResult
            {
                Rows = [new() { ["dept"] = "现查的科室", ["cnt"] = 1 }], Columns = ["dept", "cnt"]
            });
        }

        public Task<object?> ExecuteScalarAsync(BusinessQueryRequest request, CancellationToken ct = default) => Task.FromResult<object?>(null);

        public void EnsureSafe(string sql) { }
    }

    private sealed class NoRestriction : IDataPermissionService
    {
        public Task<List<DataPermissionFilter>> GetUserFiltersAsync(long? userId, CancellationToken ct = default)
            => Task.FromResult(new List<DataPermissionFilter>());
    }

    private const string BarJson = """{"version":2,"dimensions":[{"field":"dept"}],"measures":[{"field":"cnt"}]}""";

    private static async Task<(ChartController Controller, HitCache Cache, CountingGateway Gateway, long DatasetId, long BarId, long TableId)> CreateAsync(bool enabled)
    {
        var options = new DbContextOptionsBuilder<BiDbContext>()
            .UseInMemoryDatabase($"bi-chart-query-datasource-{Guid.NewGuid():N}")
            .Options;
        var db = new TestBiDbContext(options);
        var datasource = new Datasource { Name = "门诊库", Type = "mysql", ConnString = "Host=UnitTest", IsEnabled = enabled };
        db.Datasources.Add(datasource);
        await db.SaveChangesAsync();
        var dataset = new Dataset { Name = "门诊人次", DatasourceId = datasource.Id, SqlText = "SELECT * FROM visit" };
        db.Datasets.Add(dataset);
        await db.SaveChangesAsync();
        foreach (var (name, type, role) in new[] { ("dept", "varchar", "dim"), ("cnt", "int", "measure") })
            db.DatasetFields.Add(new DatasetField { DatasetId = dataset.Id, FieldName = name, DataType = type, Role = role });
        var now = DateTime.UtcNow;
        db.Charts.AddRange(
            new Chart { Name = "科室人次", DatasetId = dataset.Id, ChartType = "bar", ConfigJson = BarJson, CreatedAt = now, UpdatedAt = now },
            new Chart { Name = "科室人次表", DatasetId = dataset.Id, ChartType = "table", ConfigJson = BarJson, CreatedAt = now, UpdatedAt = now });
        await db.SaveChangesAsync();
        var chartIds = await db.Charts.OrderBy(c => c.Id).Select(c => c.Id).ToListAsync();
        db.ChangeTracker.Clear();

        var cache = new HitCache();
        var gateway = new CountingGateway();
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "7")], "TestAuth"))
        };
        var controller = new ChartController(db, cache, gateway, new NoRestriction(), new ChartParamResolver(db), NullLogger<ChartController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
        return (controller, cache, gateway, dataset.Id, chartIds[0], chartIds[1]);
    }

    private static ApiResponse<ChartQueryResult> Body(ActionResult<ApiResponse<ChartQueryResult>> result)
        => Assert.IsType<ApiResponse<ChartQueryResult>>(Assert.IsType<OkObjectResult>(result.Result!).Value);

    [Fact]
    public async Task Enabled_DataSource_Serves_The_Cached_Result_Without_Running_Sql()
    {
        var (controller, cache, gateway, _, barId, _) = await CreateAsync(enabled: true);

        var body = Body(await controller.Query(barId, new ChartQueryDto()));

        Assert.Equal(0, body.Code);
        // 数据来自缓存（不是网关现查的"现查的科室"），一条 SQL 都没执行
        Assert.Contains(body.Data!.Categories, c => c == "缓存里的科室");
        Assert.Equal(1, cache.Reads);
        Assert.Equal(0, gateway.Calls);
    }

    [Fact]
    public async Task Disabled_DataSource_Is_Rejected_Before_The_Cache_Is_Read()
    {
        var (controller, cache, gateway, _, barId, _) = await CreateAsync(enabled: false);

        var body = Body(await controller.Query(barId, new ChartQueryDto()));

        Assert.NotEqual(0, body.Code);
        Assert.Contains("门诊库", body.Message);
        Assert.Contains("已禁用", body.Message);
        Assert.Equal(0, cache.Reads);
        Assert.Equal(0, gateway.Calls);
    }

    [Fact]
    public async Task Disabled_DataSource_Is_Rejected_Even_When_The_Cache_Is_Skipped()
    {
        var (controller, _, gateway, _, barId, _) = await CreateAsync(enabled: false);

        var body = Body(await controller.Query(barId, new ChartQueryDto { SkipCache = true }));

        Assert.NotEqual(0, body.Code);
        Assert.Contains("已禁用", body.Message);
        Assert.Equal(0, gateway.Calls);
    }

    [Fact]
    public async Task Disabled_DataSource_Rejects_Preview_And_Export_Too()
    {
        var (controller, _, gateway, datasetId, _, tableId) = await CreateAsync(enabled: false);

        var preview = Body(await controller.Preview(new ChartPreviewDto { DatasetId = datasetId, ChartType = "bar", SpecJson = BarJson }));
        Assert.NotEqual(0, preview.Code);
        Assert.Contains("已禁用", preview.Message);

        var export = await controller.Export(tableId, new ChartExportDto());
        var exportObject = Assert.IsType<ObjectResult>(export);
        Assert.Equal(400, exportObject.StatusCode);
        // 导出的错误体是匿名对象 { code, message }：转成 JSON 再读 message
        using var exportJson = JsonDocument.Parse(JsonSerializer.Serialize(exportObject.Value));
        Assert.Contains("已禁用", exportJson.RootElement.GetProperty("message").GetString());

        Assert.Equal(0, gateway.Calls);
    }
}
