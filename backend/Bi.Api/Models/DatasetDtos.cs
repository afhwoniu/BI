namespace Bi.Api.Models;

/// <summary>
/// 数据集列表DTO
/// </summary>
public class DatasetDto
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public long DatasourceId { get; set; }
    public string? DatasourceName { get; set; }
    public string? Remark { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// 数据集详情DTO
/// </summary>
public class DatasetDetailDto
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public long DatasourceId { get; set; }
    public string SqlText { get; set; } = string.Empty;
    public string? ParamSchema { get; set; }
    public string? Remark { get; set; }
    public List<DatasetFieldDto> Fields { get; set; } = new();

    /// <summary>数据权限：哪个输出列是机构列、哪个是科室列</summary>
    public PermissionFieldDto? PermissionFields { get; set; }

    /// <summary>行级计算字段（阶段7）：JSON 数组 [{"name","expr"}]，详情原样带回</summary>
    public string? CalcFields { get; set; }
}

/// <summary>
/// 数据集字段DTO
/// </summary>
public class DatasetFieldDto
{
    public long Id { get; set; }
    public string FieldName { get; set; } = string.Empty;
    public string? FieldAlias { get; set; }
    public string DataType { get; set; } = string.Empty;
    public string Role { get; set; } = "dim";
    public string AggType { get; set; } = "none";
    public int SortOrder { get; set; }

    /// <summary>数值格式JSON：{"type":"number|percent","decimals":0,"unit":""}</summary>
    public string? ValueFormat { get; set; }

    /// <summary>字段说明（业务口径）</summary>
    public string? Description { get; set; }

    /// <summary>是否可作为筛选字段（请求里不带 = 保持原值）</summary>
    public bool? IsFilterable { get; set; }
}

/// <summary>
/// 创建数据集请求
/// </summary>
public class DatasetCreateDto
{
    public string Name { get; set; } = string.Empty;
    public long DatasourceId { get; set; }
    public string SqlText { get; set; } = string.Empty;
    public string? ParamSchema { get; set; }
    public string? Remark { get; set; }
    public List<DatasetFieldDto>? Fields { get; set; }

    /// <summary>数据权限：哪个输出列是机构列、哪个是科室列</summary>
    public PermissionFieldDto? PermissionFields { get; set; }

    /// <summary>行级计算字段（阶段7）：JSON 数组 [{"name","expr"}]，保存时校验并试运行</summary>
    public string? CalcFields { get; set; }
}

/// <summary>
/// 更新数据集请求
/// </summary>
public class DatasetUpdateDto
{
    public string Name { get; set; } = string.Empty;
    public long DatasourceId { get; set; }
    public string SqlText { get; set; } = string.Empty;
    public string? ParamSchema { get; set; }
    public string? Remark { get; set; }
    public List<DatasetFieldDto>? Fields { get; set; }

    /// <summary>数据权限：哪个输出列是机构列、哪个是科室列；传 null 表示不改</summary>
    public PermissionFieldDto? PermissionFields { get; set; }

    /// <summary>行级计算字段（阶段7）；传 null 表示不改</summary>
    public string? CalcFields { get; set; }
}

/// <summary>
/// 预览请求
/// </summary>
public class DatasetPreviewDto
{
    public long DatasourceId { get; set; }
    public string SqlText { get; set; } = string.Empty;
    public int MaxRows { get; set; } = 100;

    /// <summary>表单里当前选择的数据权限列：受数据范围限制的账号预览时按它过滤行</summary>
    public PermissionFieldDto? PermissionFields { get; set; }
}

/// <summary>
/// 预览结果
/// </summary>
public class DatasetPreviewResult
{
    // 复用 SchemaService 的列信息类型：API 层再定义同名 ColumnInfo 会让 Swagger 的 schemaId 冲突
    public List<global::Bi.Application.Services.ColumnInfo> Columns { get; set; } = new();
    public List<Dictionary<string, object?>> Rows { get; set; } = new();
    public int TotalRows { get; set; }
}

/// <summary>
/// 修改单个数据集字段请求（未传的属性保持不变）
/// </summary>
public class DatasetFieldPatchDto
{
    /// <summary>字段角色：dim / measure / date</summary>
    public string? Role { get; set; }

    /// <summary>默认聚合：sum / count / count_distinct / avg / max / min / none</summary>
    public string? AggType { get; set; }

    public string? FieldAlias { get; set; }

    /// <summary>数值格式JSON：{"type":"number|percent","decimals":0,"unit":""}</summary>
    public string? ValueFormat { get; set; }

    /// <summary>字段说明（业务口径）</summary>
    public string? Description { get; set; }

    /// <summary>是否可作为筛选字段</summary>
    public bool? IsFilterable { get; set; }
}

