namespace Bi.Api.Models;

using Bi.Application.Charts;
/// <summary>
/// 图表列表DTO
/// </summary>
public class ChartDto
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public long DatasetId { get; set; }
    public string? DatasetName { get; set; }
    public string ChartType { get; set; } = "bar";
    public string? Remark { get; set; }
    /// <summary>所属分类（空 = 未分类）</summary>
    public string? Category { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// 图表详情DTO
/// </summary>
public class ChartDetailDto
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public long DatasetId { get; set; }
    public string? DatasetName { get; set; }
    public string ChartType { get; set; } = "bar";
    public string ConfigJson { get; set; } = "{}";
    public string? Remark { get; set; }
    public string? Category { get; set; }
    public DateTime CreatedAt { get; set; }
    /// <summary>
    /// 数据集字段列表
    /// </summary>
    public List<DatasetFieldDto> Fields { get; set; } = new();
}

/// <summary>
/// 创建图表请求
/// </summary>
public class ChartCreateDto
{
    public string Name { get; set; } = string.Empty;
    public long DatasetId { get; set; }
    public string ChartType { get; set; } = "bar";
    public string ConfigJson { get; set; } = "{}";
    public string? Remark { get; set; }
    public string? Category { get; set; }
}

/// <summary>
/// 更新图表请求。
/// 不含分类：改分类只走"批量归类"接口——这样老版本前端保存图表时不会把分类清空。
/// </summary>
public class ChartUpdateDto
{
    public string Name { get; set; } = string.Empty;
    public long DatasetId { get; set; }
    public string ChartType { get; set; } = "bar";
    public string ConfigJson { get; set; } = "{}";
    public string? Remark { get; set; }
}

/// <summary>批量归类：分类名留空 = 移出分类</summary>
public class ChartCategoryAssignDto
{
    public List<long> Ids { get; set; } = new();
    public string? Category { get; set; }
}

/// <summary>分类改名：该分类下的图表全部改到新名称</summary>
public class ChartCategoryRenameDto
{
    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
}

/// <summary>
/// 图表查询请求
/// </summary>
public class ChartQueryDto
{
    /// <summary>
    /// 额外筛选条件（可选）
    /// </summary>
    public List<FilterCondition>? Filters { get; set; }

    /// <summary>参数（阶段5 参数统一）：服务端按数据集的字段映射解析成筛选，机构/科室传组织节点ID并核对数据范围</summary>
    public List<ChartParamDto>? Params { get; set; }

    /// <summary>查询定义覆盖（阶段6 下钻用：前端把行维度换成下钻路径的下一级）；空 = 用已保存的定义。字段白名单与行级权限照常生效</summary>
    public string? SpecJson { get; set; }

    /// <summary>
    /// 是否跳过缓存（强制刷新）
    /// </summary>
    public bool? SkipCache { get; set; }
}

/// <summary>一个参数的取值。Role 是语义角色（time/org/dept/doctor/patient/custom）；机构、科室的 Value 传组织节点ID</summary>
public class ChartParamDto
{
    public string Key { get; set; } = string.Empty;
    public string? Role { get; set; }

    /// <summary>手动绑定的物理字段（绑定矩阵）；不传则按数据集的参数字段映射自动匹配</summary>
    public string? Field { get; set; }
    public System.Text.Json.JsonElement? Value { get; set; }
    public bool Required { get; set; }

    /// <summary>默认值来源：fixed / currentUserOrg / currentUserDept / currentMonth。"当前用户"只按登录令牌解析，不接受传入值</summary>
    public string? DefaultSource { get; set; }
    public string? DefaultValue { get; set; }
    public string? Label { get; set; }
}

/// <summary>API 入参 → 解析器输入</summary>
public static class ChartParamDtoExtensions
{
    public static ChartParamInput ToInput(this ChartParamDto dto) => new()
    {
        Key = dto.Key,
        Role = dto.Role ?? "custom",
        Field = string.IsNullOrWhiteSpace(dto.Field) ? null : dto.Field.Trim(),
        Value = dto.Value,
        Required = dto.Required,
        DefaultSource = dto.DefaultSource,
        DefaultValue = dto.DefaultValue,
        Label = dto.Label
    };
}

/// <summary>
/// 筛选条件
/// </summary>
public class FilterCondition
{
    public string Field { get; set; } = string.Empty;
    public string Operator { get; set; } = "="; // =, !=, >, <, >=, <=, like, in
    public object? Value { get; set; }
}

/// <summary>
/// 图表查询结果（v2）
/// </summary>
public class ChartQueryResult
{
    public List<string> Categories { get; set; } = new();
    public List<SeriesData> Series { get; set; } = new();
    public List<Dictionary<string, object?>> RawData { get; set; } = new();

    /// <summary>
    /// 同比数据（去年同期）
    /// </summary>
    public List<SeriesData>? YoySeries { get; set; }

    /// <summary>
    /// 环比数据（上期）
    /// </summary>
    public List<SeriesData>? MomSeries { get; set; }

    /// <summary>KPI 同环比结果（仅 KPI 卡且启用同环比时返回）</summary>
    public KpiCompareResult? Kpi { get; set; }

    /// <summary>是否因达到行数上限而截断</summary>
    public bool Truncated { get; set; }

    /// <summary>图表定义 v2（规范化的 config_json，前端渲染器读取样式/格式）</summary>
    public string? SpecJson { get; set; }

    /// <summary>构建时被跳过的配置项说明（字段不在白名单等）</summary>
    public List<string>? Skipped { get; set; }

    /// <summary>必填参数没有取到值（含默认值）：不执行查询，前端据此显示"请选择"</summary>
    public List<string>? PendingParams { get; set; }

    /// <summary>本次查询被忽略的参数说明（如数据集接不住"院区"）：前端在卡片上标"未按 X 筛选"，让没生效看得见</summary>
    public List<string>? IgnoredParams { get; set; }

    /// <summary>数据集的"角色 → 字段"映射（阶段6：点击联动据此把维度字段翻译成语义角色，跨数据集联动）</summary>
    public Dictionary<string, string>? ParamMap { get; set; }

    /// <summary>表格模型（仅图表类型为 table 时返回；渲染器与导出共用）</summary>
    public Bi.Application.Charts.ChartTableResult? Table { get; set; }
}

/// <summary>导出表格（已保存的图表）</summary>
public class ChartExportDto
{
    /// <summary>xlsx / csv</summary>
    public string Format { get; set; } = "xlsx";

    /// <summary>参数（与查询接口同一套解析）</summary>
    public List<ChartParamDto>? Params { get; set; }

    /// <summary>筛选条件</summary>
    public List<FilterCondition>? Filters { get; set; }

    /// <summary>查询定义覆盖（下钻后导出当前看到的那张表）</summary>
    public string? SpecJson { get; set; }
}

/// <summary>导出表格（设计器里尚未保存的草稿）</summary>
public class ChartExportPreviewDto
{
    public string Format { get; set; } = "xlsx";
    public long DatasetId { get; set; }
    public string SpecJson { get; set; } = "{}";
    /// <summary>文件名（一般用图表名称）</summary>
    public string? Title { get; set; }
    public List<ChartParamDto>? Params { get; set; }
    public List<FilterCondition>? Filters { get; set; }
}

/// <summary>图表明细请求（阶段6：查看明细，通用通道）</summary>
public class ChartDetailRequest
{
    /// <summary>参数（角色语义，服务端按明细数据集的字段映射解析；自动带上当前全部参数，尤其时间范围）</summary>
    public List<ChartParamDto>? Params { get; set; }

    /// <summary>筛选（前端按"图表字段 → 明细字段"映射换算后的字段筛选）</summary>
    public List<FilterCondition>? Filters { get; set; }

    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

/// <summary>图表明细结果</summary>
public class ChartDetailResult
{
    public List<string> Columns { get; set; } = new();
    public List<string> ColumnTypes { get; set; } = new();
    public List<Dictionary<string, object?>> Rows { get; set; } = new();
    public long Total { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }

    /// <summary>必填参数缺失：服务端未执行查询</summary>
    public List<string>? PendingParams { get; set; }
}

/// <summary>
/// 系列数据
/// </summary>
public class SeriesData
{
    public string Name { get; set; } = string.Empty;
    public List<object?> Data { get; set; } = new();
}

