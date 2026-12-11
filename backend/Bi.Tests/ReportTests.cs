using System.IO;
using System.IO.Compression;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Bi.Api.Controllers;
using Bi.Api.Models;
using Bi.Application.Charts;
using Bi.Application.Permissions;
using Bi.Application.Reports;
using Bi.Application.Services;
using Bi.Application.Params;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NPOI.XSSF.UserModel;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// 多端方案阶段6：报表。整份文档一次保存（页面增删改排序、元素挪动、文本清洗与校验）、
/// 渲染数据带上面板引用与图表定义、整份报表导出（多 Sheet / CSV / 压缩包，带行级权限）、门户取数归属校验。
/// 用内存数据库跑真实的服务与控制器，业务库换成按 SQL 形状返回的桩。
/// </summary>
public class ReportTests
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

    /// <summary>下发给业务库的一条 SQL；Values 是参数值（筛选条件走参数，不拼进语句）</summary>
    private sealed record GatewayCall(string Sql, string Purpose, List<string> Values);

    /// <summary>记录每一条下发的 SQL，并按 SQL 形状返回不同的行</summary>
    private sealed class RecordingGateway(Func<string, List<Dictionary<string, object?>>> answer) : IBusinessSqlGateway
    {
        public List<GatewayCall> Calls { get; } = new();

        public Task<BusinessQueryResult> ExecuteAsync(BusinessQueryRequest request, CancellationToken ct = default)
        {
            Calls.Add(new GatewayCall(request.Sql, request.Purpose,
                (request.Parameters ?? []).Select(p => p.Value?.ToString() ?? string.Empty).ToList()));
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

    private const string TableJson =
        """{"version":2,"dimensions":[{"field":"dept","alias":"科室"}],"measures":[{"field":"cnt","alias":"人次","agg":"sum"}],"table":{"mode":"matrix","showTotal":true}}""";
    private const string BarJson =
        """{"version":2,"dimensions":[{"field":"dept"}],"measures":[{"field":"cnt"}]}""";

    private static Dictionary<string, object?> Row(params (string Key, object? Value)[] cells)
        => cells.ToDictionary(c => c.Key, c => c.Value);

    /// <summary>不带 GROUP BY 的 → 合计；带 GROUP BY 的 → 两个科室</summary>
    private static List<Dictionary<string, object?>> Answer(string sql)
        => sql.Contains("GROUP BY")
            ? [Row(("dept", "内科"), ("人次", 40m)), Row(("dept", "外科"), ("人次", 5m))]
            : [Row(("人次", 45m))];

    private sealed record Seed(TestBiDbContext Db, long TableChartId, long BarChartId, long PanelId, long PanelBarChartId);

    /// <summary>一张表格图、一张柱图、一个引用了这两张图的面板</summary>
    private static async Task<Seed> SeedAsync()
    {
        var db = new TestBiDbContext(new DbContextOptionsBuilder<BiDbContext>()
            .UseInMemoryDatabase($"bi-report-{Guid.NewGuid():N}").Options);
        var datasource = new Datasource { Name = "测试库", Type = "mysql", ConnString = "Host=UnitTest" };
        db.Datasources.Add(datasource);
        await db.SaveChangesAsync();
        var dataset = new Dataset { Name = "门诊", DatasourceId = datasource.Id, SqlText = "SELECT * FROM visit", PermissionFields = """{"org":"dept"}""" };
        db.Datasets.Add(dataset);
        await db.SaveChangesAsync();
        foreach (var (name, type, role) in new[] { ("dept", "varchar", "dim"), ("cnt", "int", "measure") })
            db.DatasetFields.Add(new DatasetField { DatasetId = dataset.Id, FieldName = name, DataType = type, Role = role });

        var now = DateTime.UtcNow;
        var table = new Chart { Name = "科室人次表", DatasetId = dataset.Id, ChartType = "table", ConfigJson = TableJson, CreatedAt = now, UpdatedAt = now };
        var bar = new Chart { Name = "科室柱图", DatasetId = dataset.Id, ChartType = "bar", ConfigJson = BarJson, CreatedAt = now, UpdatedAt = now };
        var panelBar = new Chart { Name = "面板里的柱图", DatasetId = dataset.Id, ChartType = "bar", ConfigJson = BarJson, CreatedAt = now, UpdatedAt = now };
        var panel = new Panel
        {
            Name = "门诊面板", PanelType = "pc_dashboard", ConfigJson = "{}",
            Items =
            [
                new PanelItem { Chart = panelBar, LayoutJson = """{"x":0,"y":0,"w":6,"h":12}""", SortOrder = 1 },
                new PanelItem { Chart = table, LayoutJson = """{"x":6,"y":0,"w":6,"h":12}""", SortOrder = 2, ConfigJson = """{"bindings":{"org":"dept"}}""" }
            ]
        };
        db.Panels.Add(panel);
        db.Charts.Add(bar);
        await db.SaveChangesAsync();
        var seed = new Seed(db, table.Id, bar.Id, panel.Id, panelBar.Id);
        db.ChangeTracker.Clear();
        return seed;
    }

    private static ReportService Service(BiDbContext db) => new(db, NullLogger<ReportService>.Instance);

    private static ReportController Controller(Seed seed, RecordingGateway gateway, params DataPermissionFilter[] userFilters)
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "7")], "TestAuth"))
        };
        var perm = new StubDataPerm(userFilters);
        return new ReportController(Service(seed.Db),
            new ReportExporter(seed.Db, new ChartRunPreparer(perm, new ChartParamResolver(seed.Db)), new ChartTableExportService(gateway)))
        { ControllerContext = new ControllerContext { HttpContext = http } };
    }

    private static ReportItemDocumentDto Text(string html) => new() { ItemType = "text", TextContent = html, LayoutJson = """{"x":10,"y":20,"width":120,"height":40}""" };
    private static ReportItemDocumentDto ChartItem(long chartId) => new() { ItemType = "chart", ChartId = chartId, LayoutJson = """{"x":0,"y":0,"width":180,"height":60}""" };
    private static ReportItemDocumentDto PanelItem(long panelId) => new() { ItemType = "panel", PanelId = panelId, LayoutJson = """{"x":0,"y":70,"width":180,"height":100}""" };

    // ---------- 整份文档保存 ----------

    [Fact]
    public async Task Create_Records_The_Real_Creator()
    {
        var seed = await SeedAsync();
        var report = await Service(seed.Db).CreateAsync(new ReportCreateDto { Name = "月报" }, userId: 5);

        Assert.Equal(5, report.CreatedBy);
        Assert.Single(report.Pages);
    }

    [Fact]
    public async Task SaveDocument_Creates_Pages_And_Items_And_Cleans_Text()
    {
        var seed = await SeedAsync();
        var service = Service(seed.Db);
        var report = await service.CreateAsync(new ReportCreateDto { Name = "门诊月报" }, 5);
        var firstPage = report.Pages[0];

        var saved = await service.SaveDocumentAsync(report.Id, new ReportDocumentDto
        {
            Name = "门诊月报",
            ConfigJson = """{"version":2,"filterRoles":[],"layout":{"unit":"mm","paper":"A4"}}""",
            Pages =
            [
                new ReportPageDocumentDto
                {
                    Id = firstPage.Id, Title = "概况",
                    Items = [Text("<p>说明</p><script>alert(1)</script>"), ChartItem(seed.TableChartId)]
                },
                new ReportPageDocumentDto { Title = "明细", Items = [PanelItem(seed.PanelId)] }
            ]
        });

        Assert.Equal(2, saved.Pages.Count);
        var page1 = saved.Pages[0];
        Assert.Equal(firstPage.Id, page1.Id);
        Assert.Equal("概况", page1.Title);
        Assert.Equal("<p>说明</p>", page1.Items[0].TextContent);
        Assert.Equal("table", page1.Items[1].ChartType);
        Assert.Equal(TableJson, page1.Items[1].ChartConfig);
        var page2 = saved.Pages[1];
        Assert.True(page2.Id > 0);
        Assert.Equal("panel", page2.Items[0].ItemType);
        Assert.Equal("门诊面板", page2.Items[0].PanelName);
        Assert.Null(page2.Items[0].ConfigJson);
    }

    [Fact]
    public async Task SaveDocument_Renames_Reorders_Copies_Moves_And_Deletes()
    {
        var seed = await SeedAsync();
        var service = Service(seed.Db);
        var report = await service.CreateAsync(new ReportCreateDto { Name = "月报" }, 5);
        var first = await service.SaveDocumentAsync(report.Id, new ReportDocumentDto
        {
            Name = "月报",
            Pages =
            [
                new ReportPageDocumentDto { Title = "甲", Items = [Text("<p>甲一</p>"), Text("<p>甲二</p>")] },
                new ReportPageDocumentDto { Title = "乙", Items = [Text("<p>乙一</p>")] }
            ]
        });
        var pageA = first.Pages[0];
        var pageB = first.Pages[1];

        // 甲页：删掉第二个元素、把第一个元素挪到乙页、再加一个复制的；乙页改名；两页调换顺序
        var second = await service.SaveDocumentAsync(report.Id, new ReportDocumentDto
        {
            Name = "月报（改）",
            Pages =
            [
                new ReportPageDocumentDto
                {
                    Id = pageB.Id, Title = "乙（明细）",
                    Items =
                    [
                        new ReportItemDocumentDto { Id = pageA.Items[0].Id, ItemType = "text", TextContent = "<p>甲一</p>", LayoutJson = pageA.Items[0].LayoutJson },
                        new ReportItemDocumentDto { Id = pageB.Items[0].Id, ItemType = "text", TextContent = "<p>乙一</p>", LayoutJson = pageB.Items[0].LayoutJson },
                        Text("<p>甲一</p>")
                    ]
                },
                new ReportPageDocumentDto { Id = pageA.Id, Title = "甲", Items = [] }
            ]
        });

        Assert.Equal("月报（改）", second.Name);
        Assert.Equal(["乙（明细）", "甲"], second.Pages.Select(p => p.Title));
        Assert.Equal(pageA.Id, second.Pages[1].Id);
        // 挪过来的元素保留原 Id 和顺序；复制出来的元素是新 Id
        Assert.Equal([pageA.Items[0].Id, pageB.Items[0].Id], second.Pages[0].Items.Take(2).Select(i => i.Id));
        Assert.True(second.Pages[0].Items[2].Id > 0 && second.Pages[0].Items.All(i => i.Id != pageA.Items[1].Id));
        Assert.Empty(second.Pages[1].Items);
        Assert.Equal(3, await seed.Db.ReportItems.CountAsync(i => i.Page!.ReportId == report.Id));
    }

    [Fact]
    public async Task SaveDocument_Keeps_At_Least_One_Page()
    {
        var seed = await SeedAsync();
        var service = Service(seed.Db);
        var report = await service.CreateAsync(new ReportCreateDto { Name = "月报" }, 5);

        var saved = await service.SaveDocumentAsync(report.Id, new ReportDocumentDto { Name = "月报", Pages = [] });

        var page = Assert.Single(saved.Pages);
        Assert.Equal("第1页", page.Title);
    }

    [Fact]
    public async Task SaveDocument_Rejects_Bad_Content_Without_Writing()
    {
        var seed = await SeedAsync();
        var service = Service(seed.Db);
        var report = await service.CreateAsync(new ReportCreateDto { Name = "月报" }, 5);
        var before = await service.GetByIdAsync(report.Id);

        async Task Rejects(ReportDocumentDto dto, string reasonPart)
        {
            var ex = await Assert.ThrowsAsync<ReportValidationException>(() => service.SaveDocumentAsync(report.Id, dto));
            Assert.Contains(reasonPart, ex.Message);
        }

        await Rejects(new ReportDocumentDto { Name = "  ", Pages = [] }, "报表名称");
        await Rejects(new ReportDocumentDto { Name = "月报", ConfigJson = "{写坏的", Pages = [] }, "不是合法的 JSON");
        await Rejects(new ReportDocumentDto
        {
            Name = "月报",
            Pages = [new ReportPageDocumentDto { Title = "甲", Items = [new ReportItemDocumentDto { ItemType = "chart", LayoutJson = "[1,2" }] }]
        }, "不是合法的 JSON");
        await Rejects(new ReportDocumentDto
        {
            Name = "月报",
            Pages = [new ReportPageDocumentDto { Title = "甲", Items = [new ReportItemDocumentDto { ItemType = "video" }] }]
        }, "不认识的元素类型");
        // SVG 里可以带脚本，不当作内嵌图片
        await Rejects(new ReportDocumentDto
        {
            Name = "月报",
            Pages = [new ReportPageDocumentDto { Title = "甲", Items = [new ReportItemDocumentDto { ItemType = "image", ConfigJson = """{"src":"data:image/svg+xml;base64,PHN2Zz4="}""" }] }]
        }, "内嵌图片");
        await Rejects(new ReportDocumentDto
        {
            Name = "月报",
            ConfigJson = "{\"layout\":{\"header\":{\"logo\":\"data:image/png;base64,AAAA\\u0000\"}}}",
            Pages = []
        }, "不支持的字符");

        var after = await service.GetByIdAsync(report.Id);
        Assert.Equal(before!.Pages.Count, after!.Pages.Count);
        Assert.Equal(before.Pages[0].Items.Count, after.Pages[0].Items.Count);
        Assert.Equal(before.ConfigJson, after.ConfigJson);
    }

    // ---------- 渲染数据 ----------

    [Fact]
    public async Task RenderData_Carries_Panel_Chart_Definition_And_Cleans_Legacy_Text()
    {
        var seed = await SeedAsync();
        var db = seed.Db;
        var report = new BiReport
        {
            Name = "旧报表",
            // 清洗功能上线前存进去的原文，输出时也要洗
            Pages = [new BiReportPage { Title = "第一页", Items =
            [
                new BiReportItem { ItemType = "text", TextContent = "<b onclick=\"x()\">说明</b><script>alert(1)</script>", LayoutJson = "{}" },
                new BiReportItem { ItemType = "chart", ChartId = seed.TableChartId, LayoutJson = "{}" },
                new BiReportItem { ItemType = "panel", PanelId = seed.PanelId, LayoutJson = "{}" }
            ] }]
        };
        db.Reports.Add(report);
        await db.SaveChangesAsync();

        var render = await Service(db).GetRenderDataAsync(report.Id);

        var items = Assert.Single(render!.Pages).Items;
        Assert.Equal("<b>说明</b>", items[0].TextContent);
        Assert.Equal("table", items[1].ChartType);
        Assert.Equal(TableJson, items[1].ChartConfig);
        var panel = items[2].Panel!;
        Assert.Equal(seed.PanelId, panel.Id);
        Assert.Equal("门诊面板", panel.Name);
        Assert.Equal([seed.PanelBarChartId, seed.TableChartId], panel.Items.Select(i => i.ChartId));
        Assert.Equal(["bar", "table"], panel.Items.Select(i => i.ChartType));
        Assert.Equal("""{"bindings":{"org":"dept"}}""", panel.Items[1].ConfigJson);
    }

    [Fact]
    public async Task Legacy_SaveItem_Cleans_Text_Too()
    {
        var seed = await SeedAsync();
        var service = Service(seed.Db);
        var report = await service.CreateAsync(new ReportCreateDto { Name = "月报" }, 5);

        var item = await service.SaveItemAsync(report.Pages[0].Id, new ReportItemDto
        {
            ItemType = "text", TextContent = "<p>说明</p><img src=x onerror=alert(1)>", ConfigJson = "   "
        });

        Assert.Equal("<p>说明</p><img src=\"x\">", item.TextContent);
        Assert.Null(item.ConfigJson);
    }

    [Fact]
    public async Task Legacy_Save_Endpoints_Reject_Ids_From_Other_Reports_And_Pages()
    {
        // 保存页面、保存元素带 id 是"更新已有的"：必须属于路径里的报表 / 页面，否则会把别家报表的内容改掉
        var seed = await SeedAsync();
        var service = Service(seed.Db);
        var mine = await service.CreateAsync(new ReportCreateDto { Name = "甲" }, 5);
        var other = await service.CreateAsync(new ReportCreateDto { Name = "乙" }, 5);
        var otherPage = other.Pages[0];
        var otherItem = await service.SaveItemAsync(otherPage.Id, new ReportItemDto { ItemType = "text", TextContent = "<p>乙</p>" });

        // 用甲报表的路径去存乙报表的页面：拒绝，乙的页面标题没变
        var error = await Assert.ThrowsAsync<ReportValidationException>(() =>
            service.SavePageAsync(mine.Id, new ReportPageDto { Id = otherPage.Id, Title = "改坏了", SortOrder = 1, ConfigJson = "{}" }));
        Assert.Contains("不属于", error.Message);
        Assert.Equal("第1页", (await service.GetByIdAsync(other.Id))!.Pages[0].Title);
        // 用甲报表第一页的路径去存乙报表的元素：拒绝，内容没变
        var error2 = await Assert.ThrowsAsync<ReportValidationException>(() =>
            service.SaveItemAsync(mine.Pages[0].Id, new ReportItemDto { Id = otherItem.Id, ItemType = "text", TextContent = "<p>改坏了</p>" }));
        Assert.Contains("不属于", error2.Message);
        Assert.Equal("<p>乙</p>", (await service.GetByIdAsync(other.Id))!.Pages[0].Items[0].TextContent);
        // 接口上给 400 和原因
        var rejected = Assert.IsType<BadRequestObjectResult>(
            await Controller(seed, new RecordingGateway(Answer)).SavePage(mine.Id, new ReportPageDto { Id = otherPage.Id, Title = "改坏了", SortOrder = 1, ConfigJson = "{}" }));
        Assert.Contains("不属于", (string)rejected.Value!.GetType().GetProperty("message")!.GetValue(rejected.Value)!);
    }

    // ---------- 整份报表导出 ----------

    private static async Task<(ReportController Controller, long ReportId, RecordingGateway Gateway, Seed Seed)> ExportableAsync(
        params DataPermissionFilter[] userFilters)
    {
        var seed = await SeedAsync();
        var service = Service(seed.Db);
        var report = await service.CreateAsync(new ReportCreateDto { Name = "门诊月报" }, 5);
        await service.SaveDocumentAsync(report.Id, new ReportDocumentDto
        {
            Name = "门诊月报",
            Pages =
            [
                // 柱图不是表格：不出现在导出里
                new ReportPageDocumentDto { Title = "明细", Items = [ChartItem(seed.BarChartId), ChartItem(seed.TableChartId)] },
                new ReportPageDocumentDto { Title = "明细", Items = [PanelItem(seed.PanelId)] }
            ]
        });
        var gateway = new RecordingGateway(Answer);
        return (Controller(seed, gateway, userFilters), report.Id, gateway, seed);
    }

    [Fact]
    public async Task Export_Xlsx_Writes_One_Sheet_Per_Table_In_Page_Order()
    {
        var (controller, reportId, gateway, _) = await ExportableAsync();

        var result = await controller.Export(reportId, new ReportExportDto
        {
            Format = "xlsx",
            FilterNote = "统计期间：2025-02-01 至 2025-02-28"
        });

        var file = Assert.IsType<FileContentResult>(result);
        Assert.Equal("门诊月报.xlsx", file.FileDownloadName);
        using var wb = new XSSFWorkbook(new MemoryStream(file.FileContents));
        // 两页同名：第二张表的 Sheet 名自动加序号
        Assert.Equal(["明细", "明细(2)"], Enumerable.Range(0, wb.NumberOfSheets).Select(wb.GetSheetName));
        var sheet = wb.GetSheetAt(0);
        Assert.Equal("门诊月报", sheet.GetRow(0).GetCell(0).StringCellValue);
        Assert.Equal("第 1 页 · 明细", sheet.GetRow(1).GetCell(0).StringCellValue);
        Assert.Equal("统计期间：2025-02-01 至 2025-02-28", sheet.GetRow(2).GetCell(0).StringCellValue);
        Assert.StartsWith("导出时间：", sheet.GetRow(3).GetCell(0).StringCellValue);
        Assert.Equal("科室", sheet.GetRow(4).GetCell(0).StringCellValue);
        Assert.Equal(45d, sheet.GetRow(sheet.LastRowNum).GetCell(1).NumericCellValue);
        // 第二页是面板引用：面板里的柱图不导出，只导出那张表格图；只有一张表的页不写来源
        var second = wb.GetSheetAt(1);
        Assert.Equal("门诊月报", second.GetRow(0).GetCell(0).StringCellValue);
        Assert.Equal("第 2 页 · 明细", second.GetRow(1).GetCell(0).StringCellValue);
        // 表头 + 两个科室 + 合计
        Assert.Equal("科室", second.GetRow(4).GetCell(0).StringCellValue);
        Assert.Equal("内科", second.GetRow(5).GetCell(0).StringCellValue);
        Assert.Equal(45d, second.GetRow(second.LastRowNum).GetCell(1).NumericCellValue);
        Assert.Equal("科室", second.GetRow(4).GetCell(0).StringCellValue);
        Assert.Equal(2, gateway.Calls.Count(c => c.Purpose == "ChartExport"));
    }

    [Fact]
    public async Task Export_Keeps_The_Rules_Of_Each_Table_And_Registers_The_Style_Difference_Once()
    {
        // 一张带数据条的表 + 一张不带规则的表：数据条跟着各自的表，样式差异占位整个工作簿只登记一次
        var seed = await SeedAsync();
        var now = DateTime.UtcNow;
        var styled = new Chart
        {
            Name = "带数据条的表", DatasetId = seed.Db.Datasets.First().Id, ChartType = "table",
            ConfigJson = """{"version":2,"dimensions":[{"field":"dept","alias":"科室"}],"measures":[{"field":"cnt","alias":"人次","agg":"sum"}],"table":{"mode":"matrix","showTotal":true,"rules":[{"key":"人次","type":"dataBar"}]}}""",
            CreatedAt = now, UpdatedAt = now
        };
        seed.Db.Charts.Add(styled);
        await seed.Db.SaveChangesAsync();
        var service = Service(seed.Db);
        var report = await service.CreateAsync(new ReportCreateDto { Name = "月报" }, 5);
        await service.SaveDocumentAsync(report.Id, new ReportDocumentDto
        {
            Name = "月报",
            Pages =
            [
                new ReportPageDocumentDto { Title = "甲", Items = [ChartItem(styled.Id)] },
                new ReportPageDocumentDto { Title = "乙", Items = [PanelItem(seed.PanelId)] }
            ]
        });

        var file = Assert.IsType<FileContentResult>(await Controller(seed, new RecordingGateway(Answer)).Export(report.Id, new ReportExportDto()));

        var bytes = file.FileContents;
        using var wb = new XSSFWorkbook(new MemoryStream(bytes));
        Assert.Equal(1, ((XSSFSheet)wb.GetSheetAt(0)).SheetConditionalFormatting.NumConditionalFormattings);
        Assert.Equal(0, ((XSSFSheet)wb.GetSheetAt(1)).SheetConditionalFormatting.NumConditionalFormattings);
        // NPOI 写出的规则带着 dxfId="0"：样式表里必须有这个样式差异，否则 Excel 打开时报文件损坏；只补一次
        Assert.NotNull(wb.GetStylesSource().GetDxfAt(0));
        using var zip = new ZipArchive(new MemoryStream(bytes));
        var styles = new StreamReader(zip.GetEntry("xl/styles.xml")!.Open()).ReadToEnd();
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(styles, "<dxf>"));
    }

    [Fact]
    public async Task Export_Csv_Single_Table_Downloads_Directly()
    {
        var seed = await SeedAsync();
        var service = Service(seed.Db);
        var report = await service.CreateAsync(new ReportCreateDto { Name = "门诊月报" }, 5);
        await service.SaveDocumentAsync(report.Id, new ReportDocumentDto
        {
            Name = "门诊月报",
            Pages = [new ReportPageDocumentDto { Title = "明细", Items = [ChartItem(seed.TableChartId)] }]
        });
        var gateway = new RecordingGateway(Answer);

        var result = await Controller(seed, gateway).Export(report.Id, new ReportExportDto { Format = "csv" });

        var file = Assert.IsType<FileContentResult>(result);
        Assert.Equal("门诊月报.csv", file.FileDownloadName);
        var text = Encoding.UTF8.GetString(file.FileContents);
        Assert.StartsWith("\uFEFF科室,人次\r\n内科,40\r\n外科,5\r\n合计,45\r\n", text);
    }

    [Fact]
    public async Task Export_Csv_With_Several_Tables_Is_A_Zip()
    {
        var (controller, reportId, _, _) = await ExportableAsync();

        var result = await controller.Export(reportId, new ReportExportDto { Format = "csv" });

        var file = Assert.IsType<FileContentResult>(result);
        Assert.Equal("门诊月报.zip", file.FileDownloadName);
        Assert.Equal("application/zip", file.ContentType);
        using var zip = new ZipArchive(new MemoryStream(file.FileContents));
        Assert.Equal(["01-明细.csv", "02-明细.csv"], zip.Entries.Select(e => e.FullName));
        using var reader = new StreamReader(zip.Entries[0].Open(), Encoding.UTF8);
        Assert.StartsWith("\uFEFF科室,人次", reader.ReadToEnd());
    }

    [Fact]
    public async Task Export_Passes_The_Query_Parameters_Of_Each_Table()
    {
        var (controller, reportId, gateway, seed) = await ExportableAsync();

        await controller.Export(reportId, new ReportExportDto
        {
            Queries = [new ReportTableQueryDto { ChartId = seed.TableChartId, Params = [new ChartParamDto { Key = "dept", Role = "custom", Field = "dept", Value = JsonSerializer.SerializeToElement("内科") }] }]
        });

        // 两张表走的是同一个图表，参数只给了一张：按出现顺序，第一张带筛选、第二张不带；筛选值走 SQL 参数，不拼进语句
        var exports = gateway.Calls.Where(c => c.Purpose == "ChartExport").ToList();
        Assert.Equal(2, exports.Count);
        Assert.Contains(exports[0].Values, v => v == "内科");
        Assert.DoesNotContain("内科", exports[0].Sql);
        Assert.DoesNotContain(exports[1].Values, v => v == "内科");
    }

    [Fact]
    public async Task Export_Is_Rejected_When_A_Required_Param_Is_Missing()
    {
        var (controller, reportId, gateway, seed) = await ExportableAsync();

        var result = await controller.Export(reportId, new ReportExportDto
        {
            Queries = [new ReportTableQueryDto { ChartId = seed.TableChartId, Params = [new ChartParamDto { Key = "dept", Role = "custom", Field = "dept", Required = true }] }]
        });

        var error = Assert.IsType<ObjectResult>(result);
        Assert.Equal(400, error.StatusCode);
        Assert.Contains("请先选择", (string)error.Value!.GetType().GetProperty("message")!.GetValue(error.Value)!);
        Assert.DoesNotContain(gateway.Calls, c => c.Purpose == "ChartExport");
    }

    [Fact]
    public async Task Export_Is_Rejected_When_Row_Permission_Cannot_Be_Enforced()
    {
        // 受限账号 + 没有声明机构列的数据集：整份导出都不出文件，不会悄悄跳过被拒绝的那张表
        var seed = await SeedAsync();
        var dataset = new Dataset { Name = "未声明", DatasourceId = seed.Db.Datasources.First().Id, SqlText = "SELECT * FROM visit" };
        seed.Db.Datasets.Add(dataset);
        await seed.Db.SaveChangesAsync();
        seed.Db.DatasetFields.Add(new DatasetField { DatasetId = dataset.Id, FieldName = "dept", DataType = "varchar", Role = "dim" });
        var now = DateTime.UtcNow;
        var chart = new Chart { Name = "未声明机构列的表", DatasetId = dataset.Id, ChartType = "table", ConfigJson = TableJson, CreatedAt = now, UpdatedAt = now };
        seed.Db.Charts.Add(chart);
        await seed.Db.SaveChangesAsync();
        var service = Service(seed.Db);
        var report = await service.CreateAsync(new ReportCreateDto { Name = "月报" }, 5);
        await service.SaveDocumentAsync(report.Id, new ReportDocumentDto
        {
            Name = "月报",
            Pages = [new ReportPageDocumentDto { Title = "甲", Items = [ChartItem(seed.TableChartId), ChartItem(chart.Id)] }]
        });
        var gateway = new RecordingGateway(Answer);
        var restricted = new DataPermissionFilter { ColumnName = "dept", ScopeKind = "org", AllowedValues = ["内科"] };

        var result = await Controller(seed, gateway, restricted).Export(report.Id, new ReportExportDto { Format = "xlsx" });

        var error = Assert.IsType<ObjectResult>(result);
        Assert.Equal(400, error.StatusCode);
        var message = (string)error.Value!.GetType().GetProperty("message")!.GetValue(error.Value)!;
        Assert.Contains("未声明机构列的表", message);
        Assert.Contains("数据范围", message);
    }

    [Fact]
    public async Task Export_Applies_The_Row_Permission_Of_The_Caller()
    {
        // 受限账号（只能看内科）导出：行级约束进每张表的查询，与页面上的取数是同一条路径；允许的取值走 SQL 参数
        var (controller, reportId, gateway, _) = await ExportableAsync(
            new DataPermissionFilter { ScopeKind = "org", AllowedValues = ["内科"] });

        var file = Assert.IsType<FileContentResult>(await controller.Export(reportId, new ReportExportDto { Format = "xlsx" }));

        Assert.Equal((byte)0x50, file.FileContents[0]);
        Assert.Equal(2, gateway.Calls.Count(c => c.Purpose == "ChartExport"));
        var exports = gateway.Calls.Where(c => c.Purpose.StartsWith("ChartExport")).ToList();
        Assert.All(exports, c => Assert.Contains("dept IN (@p0)", c.Sql));
        Assert.All(exports, c => Assert.Contains("内科", c.Values));
        Assert.All(exports, c => Assert.DoesNotContain("内科", c.Sql));
    }

    [Fact]
    public async Task Export_Without_Any_Table_Is_Rejected()
    {
        var seed = await SeedAsync();
        var service = Service(seed.Db);
        var report = await service.CreateAsync(new ReportCreateDto { Name = "月报" }, 5);
        await service.SaveDocumentAsync(report.Id, new ReportDocumentDto
        {
            Name = "月报",
            Pages = [new ReportPageDocumentDto { Title = "甲", Items = [ChartItem(seed.BarChartId), Text("<p>只有文字和柱图</p>")] }]
        });

        var result = await Controller(seed, new RecordingGateway(Answer)).Export(report.Id, new ReportExportDto());

        var error = Assert.IsType<ObjectResult>(result);
        Assert.Equal(400, error.StatusCode);
        Assert.Contains("没有可导出的表格", (string)error.Value!.GetType().GetProperty("message")!.GetValue(error.Value)!);
    }

    // ---------- 门户取数 ----------

    private static JsonElement ToJson(IActionResult result)
    {
        var ok = Assert.IsType<OkObjectResult>(result);
        return System.Text.Json.JsonSerializer.SerializeToElement(ok.Value);
    }

    [Fact]
    public async Task Portal_Query_Accepts_Panel_Charts_Of_A_Report_And_Rejects_Others()
    {
        var seed = await SeedAsync();
        var db = seed.Db;
        var report = new BiReport
        {
            Name = "月报",
            Pages = [new BiReportPage { Title = "第一页", Items =
            [
                new BiReportItem { ItemType = "chart", ChartId = seed.TableChartId, LayoutJson = "{}" },
                new BiReportItem { ItemType = "panel", PanelId = seed.PanelId, LayoutJson = "{}" }
            ] }]
        };
        db.Reports.Add(report);
        db.Publishes.Add(new BiPublish
        {
            Title = "公开月报", ObjectType = "report", ObjectId = report.Id, AccessScope = "public",
            AccessToken = "tok_report", IsEnabled = true, PublishedBy = 1
        });
        await db.SaveChangesAsync();
        var gateway = new RecordingGateway(Answer);
        var portal = new PortalController(db, gateway, new StubDataPerm(), new ChartParamResolver(db),
            new ParamOptionsResolver(db, gateway, new StubDataPerm(), new MemoryCache(new MemoryCacheOptions())))
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };

        // 报表自己的图表、面板引用里的图表都能取数
        foreach (var chartId in new[] { seed.TableChartId, seed.PanelBarChartId })
        {
            var ok = ToJson(await portal.QueryByToken("tok_report", new PortalQueryDto { ChartId = chartId }));
            Assert.True(ok.GetProperty("code").GetInt32() == 0, ok.GetProperty("message").GetString());
        }
        // 不在报表里的图表被拒绝
        var before = gateway.Calls.Count;
        Assert.IsType<BadRequestObjectResult>(await portal.QueryByToken("tok_report", new PortalQueryDto { ChartId = seed.BarChartId }));
        Assert.Equal(before, gateway.Calls.Count);

        // 门户拿到的报表内容与登录态的渲染数据一致：带图表类型与定义、面板定义
        var content = ToJson(await portal.ViewByToken("tok_report", null, null)).GetProperty("data").GetProperty("Content");
        var items = content.GetProperty("Pages")[0].GetProperty("Items");
        Assert.Equal("table", items[0].GetProperty("ChartType").GetString());
        Assert.Equal("pc_dashboard", items[1].GetProperty("Panel").GetProperty("PanelType").GetString());
        Assert.Equal(seed.PanelId, items[1].GetProperty("Panel").GetProperty("Id").GetInt64());
        Assert.Equal(0, content.GetProperty("Pages")[0].GetProperty("SortOrder").GetInt32());
    }

    // ---------- 复制 ----------

    /// <summary>一份两页的报表：第一页有文字和表格图，第二页引用面板；带报表设置和备注</summary>
    private static async Task<ReportDetailDto> SeedReportAsync(Seed seed, string name = "门诊月报")
    {
        var service = Service(seed.Db);
        var report = await service.CreateAsync(new ReportCreateDto { Name = name, Remark = "每月出" }, 5);
        return await service.SaveDocumentAsync(report.Id, new ReportDocumentDto
        {
            Name = name,
            ConfigJson = """{"version":2,"filterRoles":[],"layout":{"unit":"mm","paper":"A4"}}""",
            Remark = "每月出",
            Pages =
            [
                new ReportPageDocumentDto
                {
                    Id = report.Pages[0].Id, Title = "概况",
                    Items = [Text("<p>说明</p>"), ChartItem(seed.TableChartId)]
                },
                new ReportPageDocumentDto { Title = "明细", Items = [PanelItem(seed.PanelId)] }
            ]
        });
    }

    [Fact]
    public async Task Copy_Brings_Pages_Items_And_Settings_Over_Without_The_Published_Flag()
    {
        var seed = await SeedAsync();
        var source = await SeedReportAsync(seed);
        // 原件已经发布：副本不能带着「已发布」标记
        var published = (await seed.Db.Reports.FindAsync(source.Id))!;
        published.IsPublished = true;
        published.PublishedAt = DateTime.UtcNow;
        await seed.Db.SaveChangesAsync();

        var copy = await Service(seed.Db).CopyAsync(source.Id, null, 9);

        Assert.NotNull(copy);
        Assert.NotEqual(source.Id, copy.Id);
        Assert.Equal("门诊月报 副本", copy.Name);
        Assert.Equal(source.ConfigJson, copy.ConfigJson);
        Assert.Equal("每月出", copy.Remark);
        Assert.False(copy.IsPublished);
        Assert.Null(copy.PublishedAt);
        Assert.Equal(2, copy.Pages.Count);
        var page1 = copy.Pages[0];
        Assert.Equal("概况", page1.Title);
        Assert.Equal(2, page1.Items.Count);
        Assert.Equal("<p>说明</p>", page1.Items[0].TextContent);
        Assert.Equal(seed.TableChartId, page1.Items[1].ChartId);
        Assert.Equal(source.Pages[0].Items[1].LayoutJson, page1.Items[1].LayoutJson);
        // 元素是新的记录，不是原件上的那些
        Assert.NotEqual(source.Pages[0].Items[0].Id, page1.Items[0].Id);
        Assert.Equal("panel", copy.Pages[1].Items[0].ItemType);
        Assert.Equal(seed.PanelId, copy.Pages[1].Items[0].PanelId);

        // 原件一个字都没变
        seed.Db.ChangeTracker.Clear();
        var original = await seed.Db.Reports.Include(r => r.Pages).ThenInclude(p => p.Items).FirstAsync(r => r.Id == source.Id);
        Assert.Equal("门诊月报", original.Name);
        Assert.True(original.IsPublished);
        Assert.Equal(3, original.Pages.SelectMany(p => p.Items).Count());
        Assert.Equal(9, (await seed.Db.Reports.FindAsync(copy.Id))!.CreatedBy);
    }

    [Fact]
    public async Task Copy_Uses_A_Numbered_Name_When_The_Default_Is_Taken()
    {
        var seed = await SeedAsync();
        var source = await SeedReportAsync(seed);
        var service = Service(seed.Db);

        var first = await service.CopyAsync(source.Id, null, 9);
        var second = await service.CopyAsync(source.Id, null, 9);

        Assert.Equal("门诊月报 副本", first!.Name);
        Assert.Equal("门诊月报 副本 2", second!.Name);
    }

    [Fact]
    public async Task Copy_Accepts_A_Custom_Name_And_Rejects_Too_Long_Ones()
    {
        var seed = await SeedAsync();
        var source = await SeedReportAsync(seed);
        var service = Service(seed.Db);

        var custom = await service.CopyAsync(source.Id, "  归档版  ", 9);
        Assert.Equal("归档版", custom!.Name);

        var tooLong = await Assert.ThrowsAsync<ReportValidationException>(
            () => service.CopyAsync(source.Id, new string('长', 201), 9));
        Assert.Contains("200", tooLong.Message);
    }

    [Fact]
    public async Task Default_Copy_Name_Of_A_Long_Report_Name_Still_Fits_The_Column()
    {
        var seed = await SeedAsync();
        var longName = new string('长', 200);
        var source = await SeedReportAsync(seed, longName);

        var copy = await Service(seed.Db).CopyAsync(source.Id, null, 9);

        Assert.True(copy!.Name.Length <= 200);
        Assert.EndsWith(" 副本", copy.Name);
    }

    [Fact]
    public async Task Copy_Through_The_Controller_Returns_The_New_Id_Or_Not_Found()
    {
        var seed = await SeedAsync();
        var source = await SeedReportAsync(seed);
        var controller = Controller(seed, new RecordingGateway(Answer));

        var ok = ToJson(await controller.Copy(source.Id, null));
        Assert.Equal(0, ok.GetProperty("code").GetInt32());
        var data = ok.GetProperty("data");
        Assert.NotEqual(source.Id, data.GetProperty("id").GetInt64());
        Assert.Equal("门诊月报 副本", data.GetProperty("name").GetString());
        Assert.Equal(2, data.GetProperty("pageCount").GetInt32());

        Assert.IsType<NotFoundObjectResult>(await controller.Copy(999, null));
        var tooLong = Assert.IsType<BadRequestObjectResult>(
            await controller.Copy(source.Id, new ReportCopyDto { Name = new string('长', 201) }));
        Assert.Contains("200", tooLong.Value!.ToString());
    }
}
