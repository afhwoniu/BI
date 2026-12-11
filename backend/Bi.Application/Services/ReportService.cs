using System.Text.Json;
using System.Text.RegularExpressions;
using Bi.Application.Reports;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Bi.Application.Services;

/// <summary>
/// 报表服务实现
/// </summary>
public partial class ReportService : IReportService
{
    private static readonly HashSet<string> ItemTypes = new(StringComparer.OrdinalIgnoreCase) { "chart", "panel", "text", "image", "table", "shape" };

    /// <summary>图片元素内嵌图片的上限（存进 jsonb）：Logo、插图够用，也挡住把超大文件塞进报表</summary>
    private const int MaxInlineImageChars = 1_500_000;

    [GeneratedRegex("^data:image/(png|jpeg|gif|webp);base64,[A-Za-z0-9+/=\\s]+$", RegexOptions.IgnoreCase)]
    private static partial Regex InlineImagePattern();

    private readonly BiDbContext _db;
    private readonly ILogger<ReportService> _logger;

    public ReportService(BiDbContext db, ILogger<ReportService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<List<ReportListDto>> GetListAsync()
    {
        return await _db.Reports
            .OrderByDescending(r => r.UpdatedAt)
            .Select(r => new ReportListDto
            {
                Id = r.Id,
                Name = r.Name,
                ReportType = r.ReportType,
                CoverImage = r.CoverImage,
                IsPublished = r.IsPublished,
                PageCount = r.Pages.Count,
                CreatedAt = r.CreatedAt,
                UpdatedAt = r.UpdatedAt
            })
            .ToListAsync();
    }

    public async Task<ReportDetailDto?> GetByIdAsync(long id)
    {
        var report = await _db.Reports
            .Include(r => r.Pages).ThenInclude(p => p.Items).ThenInclude(i => i.Chart)
            .Include(r => r.Pages).ThenInclude(p => p.Items).ThenInclude(i => i.Panel)
            .FirstOrDefaultAsync(r => r.Id == id);

        if (report == null) return null;

        return new ReportDetailDto
        {
            Id = report.Id,
            Name = report.Name,
            ReportType = report.ReportType,
            CoverImage = report.CoverImage,
            // 引用式参数（参数中心）：filterRoles 里的引用在读取时补全成完整定义（设计器与查看页同一份）
            ConfigJson = await Bi.Application.Params.ParamFilterRef.ExpandAsync(_db, report.ConfigJson),
            Remark = report.Remark,
            IsPublished = report.IsPublished,
            PublishedAt = report.PublishedAt,
            CreatedAt = report.CreatedAt,
            UpdatedAt = report.UpdatedAt,
            Pages = report.Pages.OrderBy(p => p.SortOrder).Select(p => new ReportPageDetailDto
            {
                Id = p.Id,
                Title = p.Title,
                SortOrder = p.SortOrder,
                ConfigJson = p.ConfigJson,
                Items = p.Items.OrderBy(i => i.SortOrder).Select(i => new ReportItemDetailDto
                {
                    Id = i.Id,
                    ItemType = i.ItemType,
                    ChartId = i.ChartId,
                    ChartName = i.Chart?.Name,
                    ChartType = i.Chart?.ChartType,
                    ChartConfig = i.Chart?.ConfigJson,
                    PanelId = i.PanelId,
                    PanelName = i.Panel?.Name,
                    TextContent = RichTextSanitizer.Sanitize(i.TextContent),
                    ImageUrl = i.ImageUrl,
                    LayoutJson = i.LayoutJson,
                    StyleJson = i.StyleJson,
                    ConfigJson = i.ConfigJson,
                    SortOrder = i.SortOrder
                }).ToList()
            }).ToList()
        };
    }

    public async Task<BiReport> CreateAsync(ReportCreateDto dto, long userId = 0)
    {
        var report = new BiReport
        {
            Name = (dto.Name ?? string.Empty).Trim(),
            ReportType = dto.ReportType,
            CoverImage = dto.CoverImage,
            ConfigJson = NormalizeJson(dto.ConfigJson, nullable: false, "报表设置")!,
            Remark = dto.Remark,
            CreatedBy = userId,
            CreatedAt = DateTime.UtcNow
        };

        // 创建默认第一页
        report.Pages.Add(new BiReportPage
        {
            Title = "第1页",
            SortOrder = 1,
            CreatedAt = DateTime.UtcNow
        });

        _db.Reports.Add(report);
        await _db.SaveChangesAsync();

        _logger.LogInformation("创建报表: {Name}, ID: {Id}", report.Name, report.Id);
        return report;
    }

    /// <summary>报表名称的最大长度（见 SaveDocumentAsync 的校验）</summary>
    private const int MaxNameLength = 200;

    /// <summary>给「 副本」和序号留出的位置：「 副本 999」一共 8 个字符</summary>
    private const int CopySuffixReserve = 8;

    public async Task<ReportDetailDto?> CopyAsync(long id, string? name, long userId)
    {
        var source = await _db.Reports
            .Include(r => r.Pages).ThenInclude(p => p.Items)
            .FirstOrDefaultAsync(r => r.Id == id);
        if (source == null) return null;

        var newName = string.IsNullOrWhiteSpace(name) ? await NextCopyNameAsync(source.Name) : name!.Trim();
        if (newName.Length == 0) throw new ReportValidationException("请填写报表名称");
        if (newName.Length > MaxNameLength) throw new ReportValidationException($"报表名称不能超过 {MaxNameLength} 个字符");

        // 页面和元素按原样复制（位置、样式、绑定、引用的图表和面板都不变）；文本顺手再清洗一次
        var now = DateTime.UtcNow;
        var copy = new BiReport
        {
            Name = newName,
            ReportType = source.ReportType,
            CoverImage = source.CoverImage,
            ConfigJson = source.ConfigJson,
            Remark = source.Remark,
            IsPublished = false,
            PublishedAt = null,
            CreatedBy = userId,
            CreatedAt = now
        };
        foreach (var page in source.Pages.OrderBy(p => p.SortOrder))
        {
            var pageCopy = new BiReportPage
            {
                Title = page.Title,
                SortOrder = page.SortOrder,
                ConfigJson = page.ConfigJson,
                CreatedAt = now,
                UpdatedAt = now
            };
            foreach (var item in page.Items.OrderBy(i => i.SortOrder))
            {
                pageCopy.Items.Add(new BiReportItem
                {
                    ItemType = item.ItemType,
                    ChartId = item.ChartId,
                    PanelId = item.PanelId,
                    TextContent = RichTextSanitizer.Sanitize(item.TextContent),
                    ImageUrl = item.ImageUrl,
                    LayoutJson = item.LayoutJson,
                    StyleJson = item.StyleJson,
                    ConfigJson = item.ConfigJson,
                    SortOrder = item.SortOrder,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }
            copy.Pages.Add(pageCopy);
        }

        _db.Reports.Add(copy);
        await _db.SaveChangesAsync();

        _logger.LogInformation("复制报表: {SourceId} → {Id}，{Pages} 页", id, copy.Id, copy.Pages.Count);
        return await GetByIdAsync(copy.Id);
    }

    /// <summary>
    /// 副本的默认名称：「原名 副本」；已经有同名的就依次用「原名 副本 2」「原名 副本 3」……
    /// 原名太长时先截短原名（给后缀留位置），保证不超过列宽、序号也不会被截掉。
    /// </summary>
    private async Task<string> NextCopyNameAsync(string sourceName)
    {
        var stem = sourceName.Trim();
        if (stem.Length > MaxNameLength - CopySuffixReserve)
            stem = stem[..(MaxNameLength - CopySuffixReserve)];
        var baseName = $"{stem} 副本";

        var taken = (await _db.Reports.AsNoTracking()
            .Where(r => r.Name.StartsWith(baseName))
            .Select(r => r.Name)
            .ToListAsync())
            .ToHashSet(StringComparer.Ordinal);

        if (!taken.Contains(baseName)) return baseName;
        for (var n = 2; n < 1000; n++)
        {
            var candidate = $"{baseName} {n}";
            if (!taken.Contains(candidate)) return candidate;
        }
        // 同一份报表复制了近千次：用一段随机串保证不重名（实际走不到这里）
        return $"{baseName} {Guid.NewGuid():N}"[..MaxNameLength];
    }

    /// <summary>
    /// 一次性保存整份报表。先把交上来的内容全部校验、归一化，再动实体：任何一处不合法都不会落一半。
    /// 页面的增删改、排序、复制和元素的拖动都走这里，不再逐页逐元素发请求。
    /// </summary>
    public async Task<ReportDetailDto> SaveDocumentAsync(long reportId, ReportDocumentDto dto)
    {
        var name = (dto.Name ?? string.Empty).Trim();
        if (name.Length == 0) throw new ReportValidationException("请填写报表名称");
        if (name.Length > 200) throw new ReportValidationException("报表名称不能超过 200 个字符");

        var configJson = Bi.Application.Params.ParamFilterRef.Compress(
            NormalizeJson(dto.ConfigJson, nullable: false, "报表设置")!)!;
        ValidateLogo(configJson);
        var pagesIn = dto.Pages ?? new List<ReportPageDocumentDto>();
        if (pagesIn.Count == 0) pagesIn.Add(new ReportPageDocumentDto { Title = "第1页" });
        if (pagesIn.Count > 50) throw new ReportValidationException("一份报表最多 50 页");

        // ---- 校验与归一化（这时还没读数据库，不合法的直接拒绝） ----
        for (var p = 0; p < pagesIn.Count; p++)
        {
            var pageIn = pagesIn[p];
            var title = (pageIn.Title ?? string.Empty).Trim();
            if (title.Length > 200) throw new ReportValidationException($"第 {p + 1} 页的标题不能超过 200 个字符");
            pageIn.Title = title.Length == 0 ? $"第{p + 1}页" : title;
            pageIn.ConfigJson = NormalizeJson(pageIn.ConfigJson, nullable: false, $"「{pageIn.Title}」的页面设置")!;

            var itemsIn = pageIn.Items ?? new List<ReportItemDocumentDto>();
            if (itemsIn.Count > 200) throw new ReportValidationException($"「{pageIn.Title}」的元素不能超过 200 个");
            for (var n = 0; n < itemsIn.Count; n++)
            {
                var item = itemsIn[n];
                var type = (item.ItemType ?? string.Empty).Trim().ToLowerInvariant();
                if (!ItemTypes.Contains(type)) throw new ReportValidationException($"「{pageIn.Title}」里有不认识的元素类型：{item.ItemType}");
                item.ItemType = type;
                item.LayoutJson = NormalizeJson(item.LayoutJson, nullable: false, $"「{pageIn.Title}」里元素的位置")!;
                item.StyleJson = NormalizeJson(item.StyleJson, nullable: false, $"「{pageIn.Title}」里元素的样式")!;
                item.ConfigJson = NormalizeJson(item.ConfigJson, nullable: true, $"「{pageIn.Title}」里元素的配置");
                item.SortOrder = n;
                // 文本元素一律清洗：能执行脚本、冒充界面的内容在存库前就去掉
                item.TextContent = RichTextSanitizer.Sanitize(item.TextContent);
                if (type == "image") ValidateImage(item);
            }
        }

        var report = await _db.Reports
            .Include(r => r.Pages).ThenInclude(p => p.Items)
            .FirstOrDefaultAsync(r => r.Id == reportId);
        if (report == null) throw new ReportValidationException("报表不存在");

        var now = DateTime.UtcNow;
        report.Name = name;
        report.ReportType = dto.ReportType;
        report.CoverImage = dto.CoverImage;
        report.ConfigJson = configJson;
        report.Remark = dto.Remark;
        report.UpdatedAt = now;

        // ---- 删除：这次没交上来的页面与元素。元素按 Id 全局保留，从一个页面挪到另一个页面的元素不算删除 ----
        var keptPageIds = pagesIn.Where(x => x.Id is > 0).Select(x => x.Id!.Value).ToHashSet();
        var keptItemIds = pagesIn.SelectMany(x => x.Items ?? new()).Where(x => x.Id is > 0).Select(x => x.Id!.Value).ToHashSet();
        foreach (var page in report.Pages.ToList())
        {
            if (!keptPageIds.Contains(page.Id))
            {
                _db.ReportItems.RemoveRange(page.Items.ToList());
                _db.ReportPages.Remove(page);
                continue;
            }
            _db.ReportItems.RemoveRange(page.Items.Where(i => !keptItemIds.Contains(i.Id)).ToList());
        }

        var existingPages = report.Pages.Where(p => keptPageIds.Contains(p.Id)).ToDictionary(p => p.Id);
        var existingItems = report.Pages.SelectMany(p => p.Items).Where(i => keptItemIds.Contains(i.Id)).ToDictionary(i => i.Id);

        // ---- 更新与新建（按交上来的顺序重新编号） ----
        var order = 1;
        foreach (var pageIn in pagesIn)
        {
            BiReportPage page;
            if (pageIn.Id is > 0 && existingPages.TryGetValue(pageIn.Id.Value, out var foundPage))
            {
                page = foundPage;
            }
            else
            {
                page = new BiReportPage { CreatedAt = now };
                report.Pages.Add(page);
            }
            page.Title = pageIn.Title;
            page.ConfigJson = pageIn.ConfigJson;
            page.SortOrder = order++;
            page.UpdatedAt = now;

            foreach (var itemIn in pageIn.Items ?? new())
            {
                BiReportItem item;
                if (itemIn.Id is > 0 && existingItems.TryGetValue(itemIn.Id.Value, out var foundItem))
                {
                    item = foundItem;
                    if (!page.Items.Contains(item))
                    {
                        foreach (var other in report.Pages) other.Items.Remove(item);
                        page.Items.Add(item);
                    }
                }
                else
                {
                    item = new BiReportItem { CreatedAt = now };
                    page.Items.Add(item);
                }
                item.ItemType = itemIn.ItemType;
                item.ChartId = itemIn.ChartId;
                item.PanelId = itemIn.PanelId;
                item.TextContent = itemIn.TextContent;
                item.ImageUrl = itemIn.ImageUrl;
                item.LayoutJson = itemIn.LayoutJson;
                item.StyleJson = itemIn.StyleJson;
                item.ConfigJson = itemIn.ConfigJson;
                item.SortOrder = itemIn.SortOrder;
                item.UpdatedAt = now;
            }
        }

        await _db.SaveChangesAsync();
        _logger.LogInformation("保存报表文档: {Id}，{Pages} 页", reportId, pagesIn.Count);
        return (await GetByIdAsync(reportId))!;
    }

    public async Task<bool> UpdateAsync(long id, ReportUpdateDto dto)
    {
        var report = await _db.Reports.FindAsync(id);
        if (report == null) return false;

        report.Name = dto.Name;
        report.ReportType = dto.ReportType;
        report.CoverImage = dto.CoverImage;
        // 引用式参数：带 isGlobal 标记的筛选器还原成纯引用，定义只在参数中心存一份
        report.ConfigJson = Bi.Application.Params.ParamFilterRef.Compress(
            NormalizeJson(dto.ConfigJson, nullable: false, "报表设置")!)!;
        report.Remark = dto.Remark;
        report.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> DeleteAsync(long id)
    {
        var report = await _db.Reports.FindAsync(id);
        if (report == null) return false;

        _db.Reports.Remove(report);
        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<BiReportPage> SavePageAsync(long reportId, ReportPageDto dto)
    {
        BiReportPage page;

        if (dto.Id.HasValue && dto.Id > 0)
        {
            page = await _db.ReportPages.FindAsync(dto.Id.Value)
                ?? throw new ReportValidationException("页面不存在");
            // 页面必须属于路径里的这份报表：带了别家报表的页面 ID 来，不能把它改掉
            if (page.ReportId != reportId) throw new ReportValidationException("页面不属于这份报表");
            page.Title = dto.Title;
            page.SortOrder = dto.SortOrder;
            page.ConfigJson = NormalizeJson(dto.ConfigJson, nullable: false, "页面设置")!;
            page.UpdatedAt = DateTime.UtcNow;
        }
        else
        {
            page = new BiReportPage
            {
                ReportId = reportId,
                Title = dto.Title,
                SortOrder = dto.SortOrder,
                ConfigJson = NormalizeJson(dto.ConfigJson, nullable: false, "页面设置")!,
                CreatedAt = DateTime.UtcNow
            };
            _db.ReportPages.Add(page);
        }

        await _db.SaveChangesAsync();
        return page;
    }

    public async Task<bool> DeletePageAsync(long pageId)
    {
        var page = await _db.ReportPages.FindAsync(pageId);
        if (page == null) return false;

        _db.ReportPages.Remove(page);
        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<BiReportItem> SaveItemAsync(long pageId, ReportItemDto dto)
    {
        BiReportItem item;

        var text = RichTextSanitizer.Sanitize(dto.TextContent);
        var configJson = NormalizeJson(dto.ConfigJson, nullable: true, "元素配置");
        var layoutJson = NormalizeJson(dto.LayoutJson, nullable: false, "元素位置")!;
        var styleJson = NormalizeJson(dto.StyleJson, nullable: false, "元素样式")!;

        if (dto.Id.HasValue && dto.Id > 0)
        {
            item = await _db.ReportItems.FindAsync(dto.Id.Value)
                ?? throw new ReportValidationException("元素不存在");
            // 元素必须属于路径里的这个页面
            if (item.PageId != pageId) throw new ReportValidationException("元素不属于这个页面");
        }
        else
        {
            item = new BiReportItem { PageId = pageId, CreatedAt = DateTime.UtcNow };
            _db.ReportItems.Add(item);
        }

        item.ItemType = dto.ItemType;
        item.ChartId = dto.ChartId;
        item.PanelId = dto.PanelId;
        item.TextContent = text;
        item.ImageUrl = dto.ImageUrl;
        item.LayoutJson = layoutJson;
        item.StyleJson = styleJson;
        item.ConfigJson = configJson;
        item.SortOrder = dto.SortOrder;
        item.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync();
        return item;
    }

    public async Task<bool> DeleteItemAsync(long itemId)
    {
        var item = await _db.ReportItems.FindAsync(itemId);
        if (item == null) return false;

        _db.ReportItems.Remove(item);
        await _db.SaveChangesAsync();
        return true;
    }

    /// <summary>
    /// 渲染数据：页面与元素的定义、图表元素的类型与定义、面板引用的整个面板定义。
    /// 不含查询结果：图表数据由前端按当前的筛选逐个查询，行级权限在查询接口上生效。
    /// </summary>
    public async Task<ReportRenderDto?> GetRenderDataAsync(long id)
    {
        var report = await _db.Reports
            .Include(r => r.Pages).ThenInclude(p => p.Items).ThenInclude(i => i.Chart)
            .Include(r => r.Pages).ThenInclude(p => p.Items).ThenInclude(i => i.Panel).ThenInclude(p => p!.Items).ThenInclude(pi => pi.Chart)
            .FirstOrDefaultAsync(r => r.Id == id);

        if (report == null) return null;

        var result = new ReportRenderDto
        {
            Id = report.Id,
            Name = report.Name,
            ReportType = report.ReportType,
            CoverImage = report.CoverImage,
            // 引用式参数：报表设置与面板引用里的 filterRoles 引用都补全成完整定义（门户/查看页同一份）
            ConfigJson = await Bi.Application.Params.ParamFilterRef.ExpandAsync(_db, report.ConfigJson),
            Pages = new List<ReportPageRenderDto>()
        };

        var pageNumber = 0;
        foreach (var page in report.Pages.OrderBy(p => p.SortOrder))
        {
            var pageRender = new ReportPageRenderDto
            {
                Id = page.Id,
                Title = page.Title,
                SortOrder = pageNumber++,
                ConfigJson = page.ConfigJson,
                Items = new List<ReportItemRenderDto>()
            };

            var order = 0;
            foreach (var item in page.Items.OrderBy(i => i.SortOrder))
            {
                var itemRender = new ReportItemRenderDto
                {
                    Id = item.Id,
                    ItemType = item.ItemType,
                    ChartId = item.ChartId,
                    PanelId = item.PanelId,
                    LayoutJson = item.LayoutJson,
                    StyleJson = item.StyleJson,
                    ConfigJson = item.ConfigJson,
                    TextContent = RichTextSanitizer.Sanitize(item.TextContent),
                    ImageUrl = item.ImageUrl,
                    SortOrder = order++
                };

                if (item.ItemType == "chart" && item.ChartId.HasValue && item.Chart != null)
                {
                    itemRender.ChartType = item.Chart.ChartType;
                    itemRender.ChartConfig = item.Chart.ConfigJson;
                }
                if (item.ItemType == "panel" && item.PanelId.HasValue && item.Panel != null)
                {
                    itemRender.Panel = new ReportPanelRenderDto
                    {
                        Id = item.Panel.Id,
                        Name = item.Panel.Name,
                        PanelType = item.Panel.PanelType,
                        // 面板引用在令牌模式（匿名门户）下是整份嵌入给 PanelViewer 的：引用式筛选器同样要补全
                        ConfigJson = await Bi.Application.Params.ParamFilterRef.ExpandAsync(_db, item.Panel.ConfigJson),
                        Items = item.Panel.Items.OrderBy(pi => pi.SortOrder).Select(pi => new ReportPanelItemRenderDto
                        {
                            Id = pi.Id,
                            ChartId = pi.ChartId,
                            ChartName = pi.Chart?.Name,
                            ChartType = pi.Chart?.ChartType,
                            LayoutJson = pi.LayoutJson,
                            ScreenLayoutJson = pi.ScreenLayoutJson,
                            MobileLayoutJson = pi.MobileLayoutJson,
                            ConfigJson = pi.ConfigJson,
                            SortOrder = pi.SortOrder
                        }).ToList()
                    };
                }

                pageRender.Items.Add(itemRender);
            }

            result.Pages.Add(pageRender);
        }

        return result;
    }

    // ---------- 内部 ----------

    /// <summary>
    /// jsonb 列不接受空串和写坏的 JSON：空的按 "{}"（或 null）处理，写坏的在这里报出来，不让它变成数据库错误。
    /// </summary>
    private static string? NormalizeJson(string? raw, bool nullable, string label)
    {
        if (string.IsNullOrWhiteSpace(raw)) return nullable ? null : "{}";
        var text = raw.Trim();
        if (text.Contains("\\u0000", StringComparison.OrdinalIgnoreCase))
            throw new ReportValidationException($"{label}里有不支持的字符（\\u0000）");
        try
        {
            using var _ = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw new ReportValidationException($"{label}不是合法的 JSON");
        }
        return text;
    }

    /// <summary>图片元素：地址列只有 500 个字符，内嵌图片放在元素配置里，只认位图格式（SVG 里可以带脚本）</summary>
    private static void ValidateImage(ReportItemDocumentDto item)
    {
        if ((item.ImageUrl?.Length ?? 0) > 500)
            throw new ReportValidationException("图片地址过长：本地图片请用「内嵌到报表」，不要填成长串地址");
        if (item.ConfigJson == null) return;

        string? source = null;
        try
        {
            using var doc = JsonDocument.Parse(item.ConfigJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("src", out var src)
                && src.ValueKind == JsonValueKind.String)
                source = src.GetString();
        }
        catch (JsonException)
        {
            // NormalizeJson 已经校验过格式
        }
        if (string.IsNullOrWhiteSpace(source)) return;

        if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            if (source.Length > MaxInlineImageChars || !InlineImagePattern().IsMatch(source))
                throw new ReportValidationException("内嵌图片只支持 PNG / JPEG / GIF / WebP，且不超过 1 MB");
        }
        else if (RichTextSanitizer.SafeUrl(source) == null)
        {
            throw new ReportValidationException("图片地址只支持 http / https 或站内路径");
        }
    }

    /// <summary>报表设置里抬头用的 Logo（layout.header.logo）：规则与图片元素的内嵌图片相同</summary>
    private static void ValidateLogo(string configJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(configJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("layout", out var layout)
                || layout.ValueKind != JsonValueKind.Object
                || !layout.TryGetProperty("header", out var header)
                || header.ValueKind != JsonValueKind.Object
                || !header.TryGetProperty("logo", out var logo)
                || logo.ValueKind != JsonValueKind.String)
                return;
            var source = logo.GetString();
            if (string.IsNullOrWhiteSpace(source) || !source.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return;
            if (source.Length > MaxInlineImageChars || !InlineImagePattern().IsMatch(source))
                throw new ReportValidationException("抬头的 Logo 只支持 PNG / JPEG / GIF / WebP，且不超过 1 MB");
        }
        catch (JsonException)
        {
            // NormalizeJson 已经校验过格式
        }
    }
}
