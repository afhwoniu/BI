using System.IO.Compression;
using Bi.Application.Charts;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bi.Application.Reports;

/// <summary>报表导出里的一张表：前端按页面当前的筛选组装好的参数，与该图表的查询请求是同一套</summary>
public sealed class ReportTableQuery
{
    public long ChartId { get; set; }
    public List<ChartParamInput>? Parameters { get; set; }
    public List<ChartFilterSpec>? Filters { get; set; }
}

public sealed record ReportExportFile(string FileName, string ContentType, byte[] Bytes);

/// <summary>导出没能进行：Status 是给前端的 HTTP 状态码（400 = 数据或参数问题，500 = 执行失败）</summary>
public sealed class ReportExportException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>
/// 报表整份导出：按页面顺序，把报表里的表格元素（图表元素里表格类型的图表，以及面板引用里的表格图表）各导成一张表。
/// 每张表都走图表导出同一套准备与查询：参数解析、SQL 网关、行级数据权限都与页面上看到的一致；
/// 任何一张被拒绝（行级权限没能生效、必填参数没给）整份导出都不出文件。
/// </summary>
public sealed class ReportExporter(BiDbContext db, ChartRunPreparer preparer, ChartTableExportService tables)
{
    private const string XlsxType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const string CsvType = "text/csv; charset=utf-8";
    private const string ZipType = "application/zip";

    public async Task<ReportExportFile> ExportAsync(long reportId, string? format, string? filterNote,
        IReadOnlyList<ReportTableQuery>? queries, long userId, CancellationToken ct)
    {
        var report = await db.Reports
            .Include(r => r.Pages).ThenInclude(p => p.Items).ThenInclude(i => i.Chart)
            .Include(r => r.Pages).ThenInclude(p => p.Items).ThenInclude(i => i.Panel).ThenInclude(p => p!.Items).ThenInclude(pi => pi.Chart)
            .FirstOrDefaultAsync(r => r.Id == reportId, ct);
        if (report == null) throw new ReportExportException(404, "报表不存在");

        // 导出目标：按页面、元素的顺序记下 (图表 ID, 来源说明)
        var pages = report.Pages.OrderBy(p => p.SortOrder).ToList();
        var targets = new List<(long ChartId, int PageIndex, string PageTitle, string Source)>();
        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            foreach (var item in page.Items.OrderBy(x => x.SortOrder))
            {
                if (item.ItemType == "chart" && item.ChartId is > 0 && ChartQueryEngine.IsTableType(item.Chart?.ChartType))
                {
                    targets.Add((item.ChartId.Value, i, page.Title, item.Chart!.Name));
                }
                else if (item.ItemType == "panel" && item.PanelId is > 0 && item.Panel != null)
                {
                    foreach (var panelItem in item.Panel.Items.OrderBy(x => x.SortOrder))
                    {
                        if (panelItem.ChartId is > 0 && ChartQueryEngine.IsTableType(panelItem.Chart?.ChartType))
                            targets.Add((panelItem.ChartId.Value, i, page.Title, $"面板「{item.Panel.Name}」· {panelItem.Chart!.Name}"));
                    }
                }
            }
        }

        var chartIds = targets.Select(t => t.ChartId).Distinct().ToList();
        var charts = await db.Charts
            .Where(c => chartIds.Contains(c.Id))
            .Include(c => c.Dataset).ThenInclude(d => d!.Datasource)
            .Include(c => c.Dataset).ThenInclude(d => d!.Fields)
            .ToDictionaryAsync(c => c.Id, ct);
        // 每张表的参数按图表 ID 对应。同一张图在报表里出现多次（比如图表元素和面板引用里都有它）时各自的绑定可能不同，
        // 前端按页面顺序每个位置传一条，这里按出现顺序逐个对应，用过的不再用
        var remaining = new List<ReportTableQuery>(queries ?? []);

        var sheets = new List<TableExporter.XlsxSheet>();
        var csvFiles = new List<(string Name, byte[] Bytes)>();
        var now = DateTime.Now;
        try
        {
            foreach (var (chartId, pageIndex, pageTitle, source) in targets)
            {
                if (!charts.TryGetValue(chartId, out var chart) || chart.Dataset == null)
                    throw new ReportExportException(400, $"报表引用的图表不存在或数据无效：{source}");
                if (!ChartQueryEngine.IsTableType(chart.ChartType)) continue;

                var queryIndex = remaining.FindIndex(q => q.ChartId == chartId);
                var query = queryIndex < 0 ? null : remaining[queryIndex];
                if (queryIndex >= 0) remaining.RemoveAt(queryIndex);
                var (run, error, pending) = await preparer.PrepareAsync(chart.Dataset, chart.ChartType, chart.ConfigJson,
                    query?.Filters, query?.Parameters, userId, ct, "导出");
                if (run == null)
                    throw new ReportExportException(400, $"「{chart.Name}」：{(pending != null ? $"请先选择：{string.Join("、", pending)}" : error)}");

                var table = await tables.BuildTableAsync(chart.Id, run, userId);
                if (table == null) throw new ReportExportException(400, $"「{chart.Name}」没有可导出的表格数据");

                var pageTables = targets.Count(t => t.PageIndex == pageIndex);
                var name = pageTables > 1 ? $"{pageTitle}-{source}" : pageTitle;
                var notes = new List<string> { report.Name };
                if (pages.Count > 1) notes.Add($"第 {pageIndex + 1} 页 · {pageTitle}");
                if (pageTables > 1) notes.Add(source);
                if (!string.IsNullOrWhiteSpace(filterNote)) notes.Add(filterNote.Trim());
                notes.Add($"导出时间：{now:yyyy-MM-dd HH:mm}");
                sheets.Add(new TableExporter.XlsxSheet(name, notes, table, run.Spec.Table?.Rules));
            }
        }
        catch (BusinessSqlRejectException ex)
        {
            throw new ReportExportException(400, ex.Message);
        }
        catch (ReportExportException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ReportExportException(500, $"导出失败：{ex.Message}");
        }

        if (sheets.Count == 0)
            throw new ReportExportException(400, "报表里没有可导出的表格：只有表格类型的图表会导出");

        var csv = string.Equals((format ?? "xlsx").Trim(), "csv", StringComparison.OrdinalIgnoreCase);
        var fileName = SafeFileName(report.Name);
        if (!csv) return new ReportExportFile($"{fileName}.xlsx", XlsxType, TableExporter.ToXlsxWorkbook(sheets));

        foreach (var sheet in sheets) csvFiles.Add((sheet.Name, TableExporter.ToCsv(sheet.Table)));
        if (csvFiles.Count == 1) return new ReportExportFile($"{fileName}.csv", CsvType, csvFiles[0].Bytes);

        // 多张表的 CSV 各自是独立文件：打成一个压缩包，文件名前面带序号，解压后仍按页面顺序排列
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var i = 0; i < csvFiles.Count; i++)
            {
                var entry = zip.CreateEntry($"{i + 1:00}-{SafeFileName(csvFiles[i].Name)}.csv", CompressionLevel.Fastest);
                await using var stream = entry.Open();
                await stream.WriteAsync(csvFiles[i].Bytes, ct);
            }
        }
        return new ReportExportFile($"{fileName}.zip", ZipType, ms.ToArray());
    }

    /// <summary>文件名：去掉操作系统不允许的字符</summary>
    public static string SafeFileName(string? name)
    {
        var forbidden = new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };
        var text = new string((name ?? string.Empty).Where(ch => Array.IndexOf(forbidden, ch) < 0 && !char.IsControl(ch)).ToArray()).Trim();
        if (text.Length > 80) text = text[..80];
        return text.Length == 0 ? "报表" : text;
    }
}
