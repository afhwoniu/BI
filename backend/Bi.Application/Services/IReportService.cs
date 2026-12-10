using Bi.Domain.Entities;

namespace Bi.Application.Services;

/// <summary>
/// 报表服务接口
/// </summary>
public interface IReportService
{
    /// <summary>
    /// 获取报表列表
    /// </summary>
    Task<List<ReportListDto>> GetListAsync();

    /// <summary>
    /// 获取报表详情（包含所有页面和元素）
    /// </summary>
    Task<ReportDetailDto?> GetByIdAsync(long id);

    /// <summary>
    /// 创建报表
    /// </summary>
    Task<BiReport> CreateAsync(ReportCreateDto dto, long userId = 0);

    /// <summary>
    /// 复制报表：名称、类型、封面、报表设置、备注和全部页面与元素；元素继续引用原来的图表和面板。
    /// 「已发布」标记不带过去——发布记录和门户菜单按编号指向旧报表，新报表不会被它们指到。
    /// 名称不填时用「原名 副本」。报表不存在时返回 null；名称不合法时抛 <see cref="ReportValidationException"/>。
    /// </summary>
    Task<ReportDetailDto?> CopyAsync(long id, string? name, long userId);

    /// <summary>
    /// 一次性保存整份报表（报表设置、全部页面与元素）。设计器用：页面的增删改、排序、复制和元素的拖动都在这一个请求里落库。
    /// 文本元素在这里做 HTML 白名单清洗；内容不合法时抛 <see cref="ReportValidationException"/>。
    /// </summary>
    Task<ReportDetailDto> SaveDocumentAsync(long reportId, ReportDocumentDto dto);

    /// <summary>
    /// 更新报表
    /// </summary>
    Task<bool> UpdateAsync(long id, ReportUpdateDto dto);

    /// <summary>
    /// 删除报表
    /// </summary>
    Task<bool> DeleteAsync(long id);

    /// <summary>
    /// 保存报表页面
    /// </summary>
    Task<BiReportPage> SavePageAsync(long reportId, ReportPageDto dto);

    /// <summary>
    /// 删除页面
    /// </summary>
    Task<bool> DeletePageAsync(long pageId);

    /// <summary>
    /// 保存页面元素
    /// </summary>
    Task<BiReportItem> SaveItemAsync(long pageId, ReportItemDto dto);

    /// <summary>
    /// 删除元素
    /// </summary>
    Task<bool> DeleteItemAsync(long itemId);

    /// <summary>
    /// 获取报表渲染数据（包含图表数据）
    /// </summary>
    Task<ReportRenderDto?> GetRenderDataAsync(long id);
}

#region DTOs

public class ReportListDto
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ReportType { get; set; } = "report";
    public string? CoverImage { get; set; }
    public bool IsPublished { get; set; }
    public int PageCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class ReportDetailDto
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ReportType { get; set; } = "report";
    public string? CoverImage { get; set; }
    public string ConfigJson { get; set; } = "{}";
    public string? Remark { get; set; }
    public bool IsPublished { get; set; }
    public DateTime? PublishedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public List<ReportPageDetailDto> Pages { get; set; } = new();
}

public class ReportPageDetailDto
{
    public long Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public string ConfigJson { get; set; } = "{}";
    public List<ReportItemDetailDto> Items { get; set; } = new();
}

public class ReportItemDetailDto
{
    public long Id { get; set; }
    public string ItemType { get; set; } = "chart";
    public long? ChartId { get; set; }
    public string? ChartName { get; set; }
    public long? PanelId { get; set; }
    public string? PanelName { get; set; }
    public string? TextContent { get; set; }
    public string? ImageUrl { get; set; }
    public string LayoutJson { get; set; } = "{}";
    public string StyleJson { get; set; } = "{}";
    public string? ConfigJson { get; set; }
    public int SortOrder { get; set; }
    /// <summary>图表元素的类型与定义：设计器预览用，省掉逐个取图表详情</summary>
    public string? ChartType { get; set; }
    public string? ChartConfig { get; set; }
}

/// <summary>
/// 整份报表（设计器保存用）。页面、元素带 Id 的是更新已有的，不带的是新建；这次没出现的页面和元素删除。
/// </summary>
public class ReportDocumentDto
{
    public string Name { get; set; } = string.Empty;
    public string ReportType { get; set; } = "report";
    public string? CoverImage { get; set; }
    /// <summary>报表级配置：筛选角色、纸张与页边距、抬头页脚</summary>
    public string ConfigJson { get; set; } = "{}";
    public string? Remark { get; set; }
    public List<ReportPageDocumentDto> Pages { get; set; } = new();
}

public class ReportPageDocumentDto
{
    public long? Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string ConfigJson { get; set; } = "{}";
    public List<ReportItemDocumentDto> Items { get; set; } = new();
}

public class ReportItemDocumentDto
{
    public long? Id { get; set; }
    public string ItemType { get; set; } = "chart";
    public long? ChartId { get; set; }
    public long? PanelId { get; set; }
    public string? TextContent { get; set; }
    public string? ImageUrl { get; set; }
    /// <summary>位置与尺寸（毫米）：{"x","y","width","height"}</summary>
    public string LayoutJson { get; set; } = "{}";
    public string StyleJson { get; set; } = "{}";
    /// <summary>元素配置：筛选角色绑定 {"bindings":{"角色ID":"字段"}}，图片元素的内嵌图片 {"src":"data:image/..."}</summary>
    public string? ConfigJson { get; set; }
    public int SortOrder { get; set; }
}

/// <summary>报表内容不合法（名称、JSON 格式、引用等），原因可以直接给用户看</summary>
public sealed class ReportValidationException(string message) : Exception(message);

public class ReportCreateDto
{
    public string Name { get; set; } = string.Empty;
    public string ReportType { get; set; } = "report";
    public string? CoverImage { get; set; }
    public string ConfigJson { get; set; } = "{}";
    public string? Remark { get; set; }
}

public class ReportUpdateDto
{
    public string Name { get; set; } = string.Empty;
    public string ReportType { get; set; } = "report";
    public string? CoverImage { get; set; }
    public string ConfigJson { get; set; } = "{}";
    public string? Remark { get; set; }
}

public class ReportPageDto
{
    public long? Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public string ConfigJson { get; set; } = "{}";
}

public class ReportItemDto
{
    public long? Id { get; set; }
    public string ItemType { get; set; } = "chart";
    public long? ChartId { get; set; }
    public long? PanelId { get; set; }
    public string? TextContent { get; set; }
    public string? ImageUrl { get; set; }
    public string LayoutJson { get; set; } = "{}";
    public string StyleJson { get; set; } = "{}";

    /// <summary>元素配置JSON：筛选角色绑定 {"bindings":{"角色ID":"物理字段名"}}（阶段5 参数统一）</summary>
    public string? ConfigJson { get; set; }

    public int SortOrder { get; set; }
}

public class ReportRenderDto
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ReportType { get; set; } = "report";
    public string? CoverImage { get; set; }
    public string ConfigJson { get; set; } = "{}";
    public List<ReportPageRenderDto> Pages { get; set; } = new();
}

public class ReportPageRenderDto
{
    public long Id { get; set; }
    public string Title { get; set; } = string.Empty;
    /// <summary>页序（从 0 起，按报表里的顺序）</summary>
    public int SortOrder { get; set; }
    public string ConfigJson { get; set; } = "{}";
    public List<ReportItemRenderDto> Items { get; set; } = new();
}

public class ReportItemRenderDto
{
    public long Id { get; set; }
    public string ItemType { get; set; } = "chart";
    public long? ChartId { get; set; }
    public long? PanelId { get; set; }
    public string LayoutJson { get; set; } = "{}";
    public string StyleJson { get; set; } = "{}";

    /// <summary>元素配置JSON：筛选角色绑定（渲染端据此把报表级参数落到该图表）</summary>
    public string? ConfigJson { get; set; }
    public object? ChartData { get; set; }
    public string? ChartType { get; set; }
    public string? ChartConfig { get; set; }

    /// <summary>文本内容：输出前已按白名单清洗（存库前清洗过一次，这里再洗一次是为了覆盖清洗功能上线前的旧数据）</summary>
    public string? TextContent { get; set; }
    public string? ImageUrl { get; set; }
    public int SortOrder { get; set; }

    /// <summary>面板引用的面板定义（含子项）：渲染端直接拿它展示，不用再取一次面板详情</summary>
    public ReportPanelRenderDto? Panel { get; set; }
}

/// <summary>被报表引用的面板：字段与面板详情接口一致</summary>
public class ReportPanelRenderDto
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string PanelType { get; set; } = "pc_dashboard";
    public string ConfigJson { get; set; } = "{}";
    public List<ReportPanelItemRenderDto> Items { get; set; } = new();
}

public class ReportPanelItemRenderDto
{
    public long Id { get; set; }
    public long? ChartId { get; set; }
    public string? ChartName { get; set; }
    public string? ChartType { get; set; }
    public string LayoutJson { get; set; } = "{}";
    public string? ScreenLayoutJson { get; set; }
    public string? MobileLayoutJson { get; set; }
    public string? ConfigJson { get; set; }
    public int SortOrder { get; set; }
}

#endregion

