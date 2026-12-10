using System.Runtime.CompilerServices;
using System.Security.Claims;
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
/// 传给 SQL 网关的 DatasourceId 必须是「数据源」的编号：网关按它检查数据源存在且启用。
/// 有三处曾经传成了「数据集」的编号：数据集字段取值、图表明细的两次查询、数据集智能问数。
/// 库里数据源和数据集都很少时两个编号常常凑巧相同，问题看不出来；数据集一多（比如样例数据集 #14 起）就被网关拒绝。
/// 这里建两个数据源，数据集用的是第二个，两个编号一定不同；网关桩记下每次请求带的编号。
/// 顺带把「带系列 + TOP N」在真实控制器里的取数顺序（前 N 个类别 → 主查询 → 其他）走一遍。
/// </summary>
public class DatasourceIdPassingTests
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

    /// <summary>
    /// 网关桩：记下每次请求的数据源编号和用途；编号不是「存在且启用」的数据源就像真网关一样拒绝。
    /// 数据：内科 门诊 30 / 住院 20，外科 门诊 5 / 住院 8，儿科（名单之外）门诊 7。
    /// </summary>
    private sealed class CheckingGateway : IBusinessSqlGateway
    {
        public HashSet<long> UsableDatasourceIds { get; } = new();
        public List<(long DatasourceId, string Purpose)> Calls { get; } = new();

        private void Check(BusinessQueryRequest request)
        {
            Calls.Add((request.DatasourceId, request.Purpose));
            if (request.DatasourceId > 0 && !UsableDatasourceIds.Contains(request.DatasourceId))
                throw new BusinessSqlRejectException($"数据源不存在或已禁用（编号 {request.DatasourceId}）");
        }

        public Task<BusinessQueryResult> ExecuteAsync(BusinessQueryRequest request, CancellationToken ct = default)
        {
            Check(request);
            // 三步查询靠 SQL 的样子区分：「其他」那一条带字面量「其他」，主查询按类别和系列分组
            var isOther = request.Sql.Contains("其他", StringComparison.Ordinal);
            var isMain = request.Sql.Contains("GROUP BY dept, kind", StringComparison.Ordinal);
            List<Dictionary<string, object?>> rows = isOther
                ? [Row("其他", "门诊", 7)]
                : isMain
                    ? [Row("内科", "门诊", 30), Row("内科", "住院", 20), Row("外科", "门诊", 5), Row("外科", "住院", 8)]
                    : [Row("内科", null, 50), Row("外科", null, 13), Row("儿科", null, 7)];
            return Task.FromResult(new BusinessQueryResult { Rows = rows, Columns = ["dept", "kind", "cnt"] });
        }

        public Task<object?> ExecuteScalarAsync(BusinessQueryRequest request, CancellationToken ct = default)
        {
            Check(request);
            return Task.FromResult<object?>(3L);
        }

        public void EnsureSafe(string sql) { }

        private static Dictionary<string, object?> Row(string dept, string? kind, int cnt) => new() { ["dept"] = dept, ["kind"] = kind, ["cnt"] = cnt };
    }

    private sealed class NoRestriction : IDataPermissionService
    {
        public Task<List<DataPermissionFilter>> GetUserFiltersAsync(long? userId, CancellationToken ct = default)
            => Task.FromResult(new List<DataPermissionFilter>());
    }

    /// <summary>大模型桩：固定回一份「科室 × 类型，取前 2 个类别 + 其他」的定义</summary>
    private sealed class FixedLlm(string reply) : ILlmService
    {
        public Task<LlmResponse> ChatAsync(List<LlmMessage> messages, LlmOptions? options = null)
            => Task.FromResult(new LlmResponse { Content = reply });

        public async IAsyncEnumerable<string> ChatStreamAsync(List<LlmMessage> messages, LlmOptions? options = null)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task<LlmToolResponse> ChatWithToolsAsync(List<LlmMessage> messages, List<LlmTool> tools, LlmOptions? options = null)
            => throw new NotSupportedException();
    }

    private const string TopNSeriesJson =
        """{"version":2,"dimensions":[{"field":"dept"}],"seriesDimension":{"field":"kind"},"measures":[{"field":"cnt","agg":"sum"}],"topN":{"enabled":true,"count":2,"showOther":true}}""";

    private sealed record Fixture(
        CheckingGateway Gateway, Datasource Used, Dataset Dataset, Chart Chart,
        ChartController Charts, DatasetController Datasets, AiDatasetController Ai);

    private static ControllerContext HttpContext()
        => new()
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "7")], "TestAuth"))
            }
        };

    private static async Task<Fixture> CreateAsync()
    {
        var options = new DbContextOptionsBuilder<BiDbContext>()
            .UseInMemoryDatabase($"bi-datasource-id-{Guid.NewGuid():N}")
            .Options;
        var db = new TestBiDbContext(options);

        // 两个数据源，数据集用的是第二个：「数据集的编号」和「数据源的编号」不是一回事
        var unused = new Datasource { Name = "别的库", Type = "mysql", ConnString = "Host=Unused", IsEnabled = true };
        var used = new Datasource { Name = "门诊库", Type = "mysql", ConnString = "Host=Used", IsEnabled = true };
        db.Datasources.AddRange(unused, used);
        await db.SaveChangesAsync();
        Assert.NotEqual(unused.Id, used.Id);

        var datasets = Enumerable.Range(1, 3)
            .Select(i => new Dataset { Name = $"门诊人次{i}", DatasourceId = used.Id, SqlText = "SELECT * FROM visit" })
            .ToList();
        db.Datasets.AddRange(datasets);
        await db.SaveChangesAsync();
        var dataset = datasets.First(d => d.Id != used.Id);
        Assert.NotEqual(dataset.Id, used.Id);

        foreach (var (name, type, role) in new[] { ("dept", "varchar", "dim"), ("kind", "varchar", "dim"), ("cnt", "int", "measure") })
            db.DatasetFields.Add(new DatasetField { DatasetId = dataset.Id, FieldName = name, DataType = type, Role = role });

        var now = DateTime.UtcNow;
        var chart = new Chart
        {
            Name = "科室人次", DatasetId = dataset.Id, ChartType = "bar", CreatedAt = now, UpdatedAt = now,
            // 点了查看明细：明细数据集就是它自己用的那个数据集
            ConfigJson = """{"version":2,"dimensions":[{"field":"dept"}],"measures":[{"field":"cnt"}],"click":{"action":"detail","detail":{"datasetId":""" + dataset.Id + "}}}"
        };
        db.Charts.Add(chart);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var gateway = new CheckingGateway();
        gateway.UsableDatasourceIds.Add(unused.Id);
        gateway.UsableDatasourceIds.Add(used.Id);

        var charts = new ChartController(db, new NoopCache(), gateway, new NoRestriction(), new ChartParamResolver(db), NullLogger<ChartController>.Instance)
        {
            ControllerContext = HttpContext()
        };
        var datasetsController = new DatasetController(db, gateway, null!, new NoRestriction(), NullLogger<DatasetController>.Instance)
        {
            ControllerContext = HttpContext()
        };
        var ai = new AiDatasetController(db, new FixedLlm(TopNSeriesJson), gateway, new NoRestriction(), new ChartParamResolver(db),
            NullLogger<AiDatasetController>.Instance)
        {
            ControllerContext = HttpContext()
        };
        return new Fixture(gateway, used, dataset, chart, charts, datasetsController, ai);
    }

    private static ApiResponse<T> Body<T>(ActionResult<ApiResponse<T>> result)
        => Assert.IsType<ApiResponse<T>>(Assert.IsType<OkObjectResult>(result.Result!).Value);

    /// <summary>三步查询的先后和各自的用途名称（审计、慢查询日志里按它分开看），每一步带的都是数据源的编号</summary>
    private static void AssertTopMainOther(CheckingGateway gateway, string purpose, long datasourceId)
        => Assert.Equal(
            [(datasourceId, purpose + "Top"), (datasourceId, purpose), (datasourceId, purpose + "Other")],
            gateway.Calls);

    [Fact]
    public async Task Field_Values_Pass_The_Datasource_Id()
    {
        var f = await CreateAsync();

        var values = Body(await f.Datasets.GetFieldValues(f.Dataset.Id, "dept"));

        Assert.Equal(0, values.Code);
        Assert.Equal([(f.Used.Id, "DatasetParamOptions")], f.Gateway.Calls);
    }

    [Fact]
    public async Task Chart_Detail_Passes_The_Datasource_Id_For_Both_Queries()
    {
        var f = await CreateAsync();

        var detail = Body(await f.Charts.Detail(f.Chart.Id, new ChartDetailRequest()));

        Assert.Equal(0, detail.Code);
        Assert.Equal(3, detail.Data!.Total);
        // 分页那一条 + 数总数那一条（总数走的是 ExecuteScalar）
        Assert.Equal([(f.Used.Id, "ChartDetail"), (f.Used.Id, "ChartDetailCount")], f.Gateway.Calls);
    }

    [Fact]
    public async Task Ai_Dataset_Chat_Passes_The_Datasource_Id_And_Runs_Top_Main_Other()
    {
        var f = await CreateAsync();

        var chat = Body(await f.Ai.DatasetChat(new DatasetChatRequest { DatasetId = f.Dataset.Id, Question = "各科室门诊住院人次，取前两名" }));

        Assert.Equal(0, chat.Code);
        AssertTopMainOther(f.Gateway, "AiDatasetChat", f.Used.Id);
        // 每个类别的全部系列都在，「其他」排在最后、每个系列一个值
        Assert.Equal(["内科", "外科", "其他"], chat.Data!.Result!.Categories);
        // 系列按名称排序（住 < 门），每个类别的全部系列都在；「其他」只有门诊有数据
        Assert.Equal(["住院", "门诊"], chat.Data.Result.Series.Select(s => s.Name));
        Assert.Equal([20, 8, null], chat.Data.Result.Series[0].Data);
        Assert.Equal([30, 5, 7], chat.Data.Result.Series[1].Data);
    }

    [Fact]
    public async Task Chart_Preview_Runs_Top_Main_Other()
    {
        var f = await CreateAsync();

        var preview = Body(await f.Charts.Preview(new ChartPreviewDto { DatasetId = f.Dataset.Id, ChartType = "bar", SpecJson = TopNSeriesJson }));

        Assert.Equal(0, preview.Code);
        AssertTopMainOther(f.Gateway, "ChartPreview", f.Used.Id);
        Assert.Equal(["内科", "外科", "其他"], preview.Data!.Categories);
        Assert.Equal([20, 8, null], preview.Data.Series[0].Data);
        Assert.Equal([30, 5, 7], preview.Data.Series[1].Data);
    }

    [Fact]
    public async Task A_Dataset_Id_That_Is_Not_A_Datasource_Is_Rejected_By_The_Gateway()
    {
        // 反过来验证桩的行为：编号对不上时真网关会拒绝，所以上面几处必须传对（不是「传错了也没事」）
        var f = await CreateAsync();
        f.Gateway.UsableDatasourceIds.Clear();

        var detail = Body(await f.Charts.Detail(f.Chart.Id, new ChartDetailRequest()));

        Assert.NotEqual(0, detail.Code);
        Assert.Contains("数据源不存在或已禁用", detail.Message);
    }

    private sealed class NoopCache : IChartCacheService
    {
        public Task<List<Dictionary<string, object>>?> GetAsync(long chartId, string? filterJson) => Task.FromResult<List<Dictionary<string, object>>?>(null);
        public Task SetAsync(long chartId, string? filterJson, List<Dictionary<string, object>> data, TimeSpan? expiration = null) => Task.CompletedTask;
        public Task ClearChartCacheAsync(long chartId) => Task.CompletedTask;
        public Task ClearAllCacheAsync() => Task.CompletedTask;
        public CacheStats GetStats() => new();
    }
}
