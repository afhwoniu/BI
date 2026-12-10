using Bi.Application.Services;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// 禁用的数据源不能查。
/// 起因：数据源的「启用」开关以前只影响 AI 选数据源时的下拉列表，已有的图表、带着编号的请求照样能查。
/// 所有业务查询都经过 SQL 网关，所以关卡设在网关；读表结构、慢查询 EXPLAIN 不走网关，各自把关。
/// 用的都是连不上的假连接：被拦下的请求在打开连接之前就抛「拒绝」，没被拦下的会抛连接错误，两者能区分开。
/// </summary>
public class BusinessSqlGatewayDatasourceTests
{
    // 本机 1 端口没有服务：真去连的话立刻被拒
    private const string Unreachable = "Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x;Timeout=2";

    private static BusinessQueryRequest Query(long datasourceId) => new()
    {
        Sql = "SELECT 1",
        DatasourceType = "postgres",
        ConnString = Unreachable,
        DatasourceId = datasourceId,
        Purpose = "test"
    };

    private static BusinessSqlGateway CreateGateway(TestBiDbContext db)
        => new(new StubConfig(), new StubSlowQuery(), NullLogger<BusinessSqlGateway>.Instance, db);

    // ---------- SQL 网关 ----------

    [Fact]
    public async Task Disabled_Datasource_Is_Rejected_Before_Any_Connection_Is_Opened()
    {
        await using var db = CreateDb();
        var datasource = await AddDatasourceAsync(db, "旧库", isEnabled: false);
        var gateway = CreateGateway(db);

        var query = await Assert.ThrowsAsync<BusinessSqlRejectException>(() => gateway.ExecuteAsync(Query(datasource.Id)));
        Assert.Contains("已禁用", query.Message);
        Assert.Contains("旧库", query.Message);

        var scalar = await Assert.ThrowsAsync<BusinessSqlRejectException>(() => gateway.ExecuteScalarAsync(Query(datasource.Id)));
        Assert.Contains("已禁用", scalar.Message);
    }

    [Fact]
    public async Task Removed_Datasource_Is_Rejected_Too()
    {
        await using var db = CreateDb();

        var ex = await Assert.ThrowsAsync<BusinessSqlRejectException>(() => CreateGateway(db).ExecuteAsync(Query(999)));

        Assert.Contains("不存在或已被删除", ex.Message);
    }

    [Fact]
    public async Task Enabled_Datasource_Passes_The_Check_And_Reaches_The_Database()
    {
        await using var db = CreateDb();
        var datasource = await AddDatasourceAsync(db, "在用的库", isEnabled: true);

        // 没被网关拦下：错误来自数据库连接（这里是连不上），不是「拒绝」
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => CreateGateway(db).ExecuteAsync(Query(datasource.Id)));

        Assert.IsNotType<BusinessSqlRejectException>(ex);
    }

    [Fact]
    public async Task Request_Without_A_Datasource_Id_Is_Not_Checked()
    {
        await using var db = CreateDb();

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => CreateGateway(db).ExecuteAsync(Query(0)));

        Assert.IsNotType<BusinessSqlRejectException>(ex);
    }

    [Fact]
    public async Task State_Is_Remembered_Only_Inside_One_Request()
    {
        await using var db = CreateDb();
        var datasource = await AddDatasourceAsync(db, "旧库", isEnabled: false);
        var firstRequest = CreateGateway(db);
        await Assert.ThrowsAsync<BusinessSqlRejectException>(() => firstRequest.ExecuteAsync(Query(datasource.Id)));

        // 中途把数据源启用：同一个请求里的后续查询仍按开头查到的状态（一个请求只查一次库）
        datasource.IsEnabled = true;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<BusinessSqlRejectException>(() => firstRequest.ExecuteAsync(Query(datasource.Id)));

        // 下一个请求（新的网关实例）立刻看到新状态
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => CreateGateway(db).ExecuteAsync(Query(datasource.Id)));
        Assert.IsNotType<BusinessSqlRejectException>(ex);
    }

    // ---------- 表结构浏览 ----------

    [Fact]
    public async Task Schema_Does_Not_Read_Tables_From_A_Disabled_Datasource()
    {
        await using var db = CreateDb();
        var datasource = await AddDatasourceAsync(db, "旧库", isEnabled: false);
        var schema = CreateSchema(db);

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => schema.GetTablesAsync(datasource.Id));

        Assert.Contains("已禁用", ex.Message);
        var columns = await Assert.ThrowsAsync<ArgumentException>(() => schema.GetColumnsAsync(datasource.Id, "t1"));
        Assert.Contains("已禁用", columns.Message);
    }

    [Fact]
    public async Task Schema_Cache_Is_Not_Served_After_The_Datasource_Is_Disabled()
    {
        await using var db = CreateDb();
        var datasource = await AddDatasourceAsync(db, "旧库", isEnabled: false);
        var cache = new MemoryCache(new MemoryCacheOptions());
        cache.Set($"schema_tables_{datasource.Id}", new List<TableInfo> { new() { Name = "secret_table", Type = "TABLE" } });
        var schema = new SchemaService(db, cache, NullLogger<SchemaService>.Instance);

        await Assert.ThrowsAsync<ArgumentException>(() => schema.GetTablesAsync(datasource.Id));
    }

    // ---------- 慢查询分析 ----------

    [Fact]
    public async Task Explain_Is_Not_Run_Against_A_Disabled_Datasource()
    {
        await using var db = CreateDb();
        var datasource = await AddDatasourceAsync(db, "旧库", isEnabled: false);
        db.SlowQueryLogs.Add(new SlowQueryLog { DatasourceId = datasource.Id, SqlText = "SELECT 1", Datasource = datasource });
        await db.SaveChangesAsync();
        var service = new SlowQueryService(db, NullLogger<SlowQueryService>.Instance);

        var result = await service.AnalyzeQueryAsync((await db.SlowQueryLogs.SingleAsync()).Id);

        Assert.Contains("已禁用", result);
    }

    private static SchemaService CreateSchema(TestBiDbContext db)
        => new(db, new MemoryCache(new MemoryCacheOptions()), NullLogger<SchemaService>.Instance);

    private static async Task<Datasource> AddDatasourceAsync(TestBiDbContext db, string name, bool isEnabled)
    {
        var datasource = new Datasource { Name = name, Type = "postgres", ConnString = Unreachable, IsEnabled = isEnabled };
        db.Datasources.Add(datasource);
        await db.SaveChangesAsync();
        return datasource;
    }

    private static TestBiDbContext CreateDb()
        => new(new DbContextOptionsBuilder<BiDbContext>()
            .UseInMemoryDatabase($"bi-gateway-datasource-{Guid.NewGuid():N}").Options);

    private sealed class TestBiDbContext : BiDbContext
    {
        public TestBiDbContext(DbContextOptions<BiDbContext> options) : base(options) { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<KnowledgeChunk>().Ignore(e => e.Embedding);
        }
    }

    private sealed class StubConfig : IConfigService
    {
        public Task<string?> GetAsync(string key, string? defaultValue = null) => Task.FromResult(defaultValue);

        public Task<T?> GetAsync<T>(string key, T? defaultValue = default) => Task.FromResult(defaultValue);

        public Task SetAsync(string key, string? value, bool isEncrypted = false) => Task.CompletedTask;

        public Task<List<SysConfig>> GetByGroupAsync(string group) => Task.FromResult(new List<SysConfig>());

        public Task SaveBatchAsync(List<SysConfig> configs) => Task.CompletedTask;

        public Task RefreshCacheAsync() => Task.CompletedTask;

        public Task InitializeDefaultsAsync() => Task.CompletedTask;
    }

    private sealed class StubSlowQuery : ISlowQueryService
    {
        public Task LogSlowQueryAsync(long datasourceId, long? chartId, string sql, long executionTimeMs, string? executedBy)
            => Task.CompletedTask;

        public Task<List<SlowQueryLog>> GetSlowQueriesAsync(int page = 1, int pageSize = 20, bool? resolved = null)
            => Task.FromResult(new List<SlowQueryLog>());

        public Task<string> AnalyzeQueryAsync(long logId) => Task.FromResult(string.Empty);

        public Task MarkResolvedAsync(long logId, string? suggestion) => Task.CompletedTask;

        public long GetThresholdMs() => 3000;
    }
}
