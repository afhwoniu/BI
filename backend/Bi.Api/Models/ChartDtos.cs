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
}

/// <summary>
/// 更新图表请求
/// </summary>
public class ChartUpdateDto
{
    public string Name { get; set; } = string.Empty;
    public long DatasetId { get; set; }
    public string ChartType { get; set; } = "bar";
    public string ConfigJson { get; set; } = "{}";
    public string? Remark { get; set; }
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
}

/// <summary>
/// 系列数据
/// </summary>
public class SeriesData
{
    public string Name { get; set; } = string.Empty;
    public List<object?> Data { get; set; } = new();
}

