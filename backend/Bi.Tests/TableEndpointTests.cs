using System.IO;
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
using NPOI.XSSF.UserModel;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// 多端方案阶段5：表格的查询与导出接口。用内存数据库跑真实控制器，业务库换成记录调用的桩：
/// 查询返回表格模型、非可加度量的小计回库重算、导出带上当前筛选与行级数据权限、非表格不能导出。
/// </summary>
public class TableEndpointTests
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

    private sealed class NoopCache : IChartCacheService
    {
        public Task<List<Dictionary<string, object>>?> GetAsync(long chartId, string? filterJson) => Task.FromResult<List<Dictionary<string, object>>?>(null);
        public Task SetAsync(long chartId, string? filterJson, List<Dictionary<string, object>> data, TimeSpan? expiration = null) => Task.CompletedTask;
        public Task ClearChartCacheAsync(long chartId) => Task.CompletedTask;
        public Task ClearAllCacheAsync() => Task.CompletedTask;
        public CacheStats GetStats() => new();
    }

    /// <summary>记录每一条下发的 SQL，并按 SQL 形状返回不同的行</summary>
    private sealed class RecordingGateway(Func<string, List<Dictionary<string, object?>>> answer) : IBusinessSqlGateway
    {
        public List<(string Sql, string Purpose)> Calls { get; } = new();

        public Task<BusinessQueryResult> ExecuteAsync(BusinessQueryRequest request, CancellationToken ct = default)
        {
            Calls.Add((request.Sql, request.Purpose));
            return Task.FromResult(new BusinessQueryResult { Rows = answer(request.Sql) });
        }

        public Task<object?> ExecuteScalarAsync(BusinessQueryRequest request, CancellationToken ct = default)
            => Task.FromResult<object?>(null);

        public void EnsureSafe(string sql) { }
    }

    private sealed class StubDataPerm(params DataPermissionFilter[] filters) : IDataPermissionService
    {
        public Task<List<DataPermissionFilter>> GetUserFiltersAsync(long? userId, CancellationToken ct = default)
            => Task.FromResult(filters.ToList());
    }

    private const string GroupTableJson =
        """{"version":2,"dimensions":[{"field":"dept","alias":"科室"},{"field":"doctor","alias":"医生"}],"measures":[{"field":"cnt","alias":"人次","agg":"sum"},{"field":"fee","alias":"均价","agg":"avg"}],"table":{"mode":"group","showTotal":true,"showRowNumber":true,"rules":[{"key":"人次","type":"dataBar"}]}}""";

    private static Dictionary<string, object?> Row(params (string Key, object? Value)[] cells)
        => cells.ToDictionary(c => c.Key, c => c.Value);

    /// <summary>主查询 → 科室/医生的行；只按科室分组的 → 小计；不带分组的 → 合计</summary>
    private static List<Dictionary<string, object?>> Answer(string sql)
    {
        if (!sql.Contains("GROUP BY"))
            return [Row(("人次", 45m), ("均价", 150m))];
        if (sql.Contains("GROUP BY dept") && !sql.Contains("GROUP BY dept, doctor"))
            return [Row(("dept", "内科"), ("人次", 40m), ("均价", 200m)), Row(("dept", "外科"), ("人次", 5m), ("均价", 50m))];
        return
        [
            Row(("dept", "内科"), ("doctor", "甲"), ("人次", 10m), ("均价", 100m)),
            Row(("dept", "内科"), ("doctor", "乙"), ("人次", 30m), ("均价", 300m)),
            Row(("dept", "外科"), ("doctor", "丙"), ("人次", 5m), ("均价", 50m))
        ];
    }

    private static async Task<(ChartController Controller, RecordingGateway Gateway, long TableId, long BarId, long DatasetId)> CreateAsync(
        params DataPermissionFilter[] userFilters)
    {
        var options = new DbContextOptionsBuilder<BiDbContext>()
            .UseInMemoryDatabase($"bi-table-endpoint-{Guid.NewGuid():N}")
            .Options;
        var db = new TestBiDbContext(options);
        var datasource = new Datasource { Name = "测试库", Type = "mysql", ConnString = "Host=UnitTest" };
        db.Datasources.Add(datasource);
        await db.SaveChangesAsync();
        // 数据集把"机构"声明在 dept 列上：行级数据权限的约束落在这列
        var dataset = new Dataset { Name = "门诊", DatasourceId = datasource.Id, SqlText = "SELECT * FROM visit", PermissionFields = """{"org":"dept"}""" };
        db.Datasets.Add(dataset);
        await db.SaveChangesAsync();
        foreach (var (name, type) in new[] { ("dept", "varchar"), ("doctor", "varchar"), ("cnt", "int"), ("fee", "decimal") })
            db.DatasetFields.Add(new DatasetField { DatasetId = dataset.Id, FieldName = name, DataType = type, Role = name is "cnt" or "fee" ? "measure" : "dim" });
        var now = DateTime.UtcNow;
        db.Charts.AddRange(
            new Chart { Name = "科室医生:人次/均价", DatasetId = dataset.Id, ChartType = "table", ConfigJson = GroupTableJson, CreatedAt = now, UpdatedAt = now },
            new Chart { Name = "科室人次", DatasetId = dataset.Id, ChartType = "bar", ConfigJson = """{"version":2,"dimensions":[{"field":"dept"}],"measures":[{"field":"cnt"}]}""", CreatedAt = now, UpdatedAt = now });
        await db.SaveChangesAsync();
        var chartIds = await db.Charts.OrderBy(c => c.Id).Select(c => c.Id).ToListAsync();
        var datasetId = dataset.Id;
        db.ChangeTracker.Clear();

        var gateway = new RecordingGateway(Answer);
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "7")], "TestAuth"))
        };
        var controller = new ChartController(db, new NoopCache(), gateway, new StubDataPerm(userFilters), new ChartParamResolver(db), NullLogger<ChartController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
        return (controller, gateway, chartIds[0], chartIds[1], datasetId);
    }

    private static ApiResponse<ChartQueryResult> OkBody(ActionResult<ApiResponse<ChartQueryResult>> result)
        => Assert.IsType<ApiResponse<ChartQueryResult>>(Assert.IsType<OkObjectResult>(result.Result!).Value);

    [Fact]
    public async Task Query_Returns_Table_Model_And_Recalculates_Average_Subtotals_Through_The_Gateway()
    {
        var (controller, gateway, tableId, _, _) = await CreateAsync();

        var body = OkBody(await controller.Query(tableId, new ChartQueryDto { SkipCache = true }));

        Assert.Equal(0, body.Code);
        var table = Assert.IsType<ChartTableResult>(body.Data!.Table);
        Assert.Equal("group", table.Mode);
        Assert.Equal(["序号", "科室", "医生", "人次", "均价"], table.Columns.Select(c => c.Label));
        // 组内按人次倒序；小计里的均价用的是回库重算的 200，不是 100 + 300
        Assert.Equal(["data", "data", "subtotal", "data", "total"], table.Rows.Select(r => r.Kind));
        Assert.Equal([1, "乙", 30m, 300m], table.Rows[0].Cells.Where(c => c.Col != 1).Select(c => c.Value));   // 第 2 格是科室，被下面的行纵向合并覆盖
        Assert.Equal(["小计", 40m, 200m], table.Rows[2].Cells.Select(c => c.Value));
        Assert.Equal(["合计", 45m, 150m], table.Rows[^1].Cells.Select(c => c.Value));

        // 主查询按两个行维度分组；小计、合计各回库一次，都带着同一个用途标识，方便审计里认出来
        Assert.Equal(["ChartQuery", "ChartTableQuery", "ChartTableQuery"], gateway.Calls.Select(c => c.Purpose));
        Assert.Contains("GROUP BY dept, doctor", gateway.Calls[0].Sql);
        Assert.Contains("GROUP BY dept", gateway.Calls[1].Sql);
        Assert.Contains("AVG(fee)", gateway.Calls[2].Sql);
    }

    [Fact]
    public async Task Export_Follows_Current_Filters_And_Row_Permissions_And_Skips_Cache()
    {
        // 行级数据权限：只能看内科
        var (controller, gateway, tableId, barId, _) = await CreateAsync(
            new DataPermissionFilter { ScopeKind = "org", AllowedValues = ["内科"] });

        var file = Assert.IsType<FileContentResult>(await controller.Export(tableId, new ChartExportDto { Format = "xlsx" }));
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", file.ContentType);
        Assert.Equal("科室医生人次均价.xlsx", file.FileDownloadName);        // 文件名去掉了 : 和 /
        Assert.Equal((byte)0x50, file.FileContents[0]);                      // xlsx 是 zip 包，以 PK 开头
        Assert.Equal((byte)0x4B, file.FileContents[1]);

        // 定义里的条件格式跟着导出：人次的数据条只盖数据行（乙 30、甲 10、丙 5），小计、合计不盖
        using (var wb = new XSSFWorkbook(new MemoryStream(file.FileContents)))
        {
            var sheet = (XSSFSheet)wb.GetSheetAt(0);
            Assert.Equal("序号", sheet.GetRow(1).GetCell(0).StringCellValue);
            var cf = (XSSFSheetConditionalFormatting)sheet.SheetConditionalFormatting;
            Assert.Equal(1, cf.NumConditionalFormattings);
            Assert.Equal(["D3:D4", "D6"], cf.GetConditionalFormattingAt(0).GetFormattingRanges().Select(r => r.FormatAsString()));
        }

        // 行级约束进了主查询，小计/合计的重算查询用的是同一份筛选
        Assert.Contains("dept IN (@p0)", gateway.Calls[0].Sql);
        Assert.All(gateway.Calls, c => Assert.Contains("dept IN (@p0)", c.Sql));
        Assert.Equal("ChartExport", gateway.Calls[0].Purpose);
        Assert.Equal(["ChartExportTableQuery", "ChartExportTableQuery"], gateway.Calls.Skip(1).Select(c => c.Purpose));

        var csv = Assert.IsType<FileContentResult>(await controller.Export(tableId, new ChartExportDto { Format = "csv" }));
        Assert.Equal("text/csv; charset=utf-8", csv.ContentType);
        Assert.Equal("科室医生人次均价.csv", csv.FileDownloadName);
        Assert.Equal([0xEF, 0xBB, 0xBF], csv.FileContents.Take(3));

        // 用户自己带的筛选也会带进导出
        gateway.Calls.Clear();
        await controller.Export(tableId, new ChartExportDto { Filters = [new FilterCondition { Field = "doctor", Operator = "=", Value = "乙" }] });
        Assert.Contains("doctor = @p", gateway.Calls[0].Sql);

        // 不是表格的图表不能导出
        var rejected = Assert.IsType<ObjectResult>(await controller.Export(barId, new ChartExportDto()));
        Assert.Equal(400, rejected.StatusCode);
    }

    [Fact]
    public async Task Export_Is_Denied_When_Row_Permission_Cannot_Be_Enforced()
    {
        // 数据范围是空的（什么都看不到）：导出被拒绝，一条 SQL 都不下发
        var (controller, gateway, tableId, _, _) = await CreateAsync(
            new DataPermissionFilter { ScopeKind = "org", AllowedValues = [] });

        var rejected = Assert.IsType<ObjectResult>(await controller.Export(tableId, new ChartExportDto()));

        Assert.Equal(400, rejected.StatusCode);
        Assert.Empty(gateway.Calls);
    }

    [Fact]
    public async Task ExportPreview_Exports_The_Draft_And_Reports_Missing_Required_Param()
    {
        var (controller, gateway, _, _, datasetId) = await CreateAsync();

        // 设计器里还没保存的草稿：按提交的定义导出，文件名里的 / 去掉
        var file = Assert.IsType<FileContentResult>(await controller.ExportPreview(new ChartExportPreviewDto
        {
            DatasetId = datasetId,
            SpecJson = GroupTableJson,
            Title = "草稿/表"
        }));
        Assert.Equal("草稿表.xlsx", file.FileDownloadName);
        Assert.Contains("GROUP BY dept, doctor", gateway.Calls[0].Sql);
        Assert.Equal("ChartExportPreview", gateway.Calls[0].Purpose);

        // 必填参数没给值：不查全量，提示先选择
        gateway.Calls.Clear();
        var pending = Assert.IsType<ObjectResult>(await controller.ExportPreview(new ChartExportPreviewDto
        {
            DatasetId = datasetId,
            SpecJson = GroupTableJson,
            Params = [new ChartParamDto { Key = "dept", Role = "custom", Field = "dept", Required = true }]
        }));
        Assert.Equal(400, pending.StatusCode);
        Assert.Contains("请先选择", pending.Value!.GetType().GetProperty("message")!.GetValue(pending.Value)!.ToString());
        Assert.Empty(gateway.Calls);
    }
}
