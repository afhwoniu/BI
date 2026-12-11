using Bi.Application.Params;

namespace Bi.Api.Models;

/// <summary>参数定义（读取）。options 是结构化后的值域配置，前端按 source 渲染控件</summary>
public class ParamDefDto
{
    public long Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>语义角色：time/org/dept/doctor/patient/custom</summary>
    public string Role { get; set; } = "custom";

    /// <summary>控件类型：input/select/date/daterange</summary>
    public string ControlType { get; set; } = "daterange";

    public bool Required { get; set; }
    public bool Multi { get; set; }

    /// <summary>默认值规则码（ParamDefaultValue.Sources 之一；空 = 不设默认值）</summary>
    public string? DefaultSource { get; set; }

    /// <summary>DefaultSource=fixed 时的默认值（多值逗号分隔；机构/科室填组织节点ID）</summary>
    public string? DefaultValue { get; set; }

    /// <summary>值域来源配置（结构化）：source = static/orgTree/datasetField/datasetColumns</summary>
    public ParamOptionsConfig? Options { get; set; }

    public int SortOrder { get; set; }
    public bool IsEnabled { get; set; }
    public bool IsPreset { get; set; }

    /// <summary>是否被面板/报表/门户引用（引用中的不可删）</summary>
    public bool Referenced { get; set; }

    public string? Remark { get; set; }
}

/// <summary>参数定义（保存）。编码唯一；预置参数的编码/角色不可改、不可删</summary>
public class ParamDefSaveDto
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Role { get; set; } = "custom";
    public string ControlType { get; set; } = "daterange";
    public bool Required { get; set; }
    public bool Multi { get; set; }
    public string? DefaultSource { get; set; }
    public string? DefaultValue { get; set; }

    /// <summary>值域配置 JSON（形状见 ParamOptionsConfig）</summary>
    public string? OptionsConfig { get; set; }

    public int SortOrder { get; set; }
    public bool IsEnabled { get; set; } = true;
    public string? Remark { get; set; }
}

/// <summary>对照表里一个数据集 × 一个参数的落点</summary>
public class FieldMatrixCell
{
    /// <summary>参数编码</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>落点字段（数据集输出列名）；null = 未配（看 auto 有没有自动来源）</summary>
    public string? Field { get; set; }

    /// <summary>自动来源：paramMap(参数映射)/org(数据权限机构列)/dept(数据权限科室列)/date(第一个日期字段)；null = 无自动来源（标红）</summary>
    public string? Auto { get; set; }
}

/// <summary>对照表一行（一个数据集）</summary>
public class FieldMatrixRow
{
    public long DatasetId { get; set; }
    public string DatasetName { get; set; } = string.Empty;

    /// <summary>输出列（字段名 + 别名 + 角色），供格子里选字段</summary>
    public List<FieldMatrixField> Fields { get; set; } = new();

    /// <summary>该数据集能不能当"值域数据集"用（有没有声明 SQL 参数）</summary>
    public bool HasSqlParams { get; set; }

    public List<FieldMatrixCell> Cells { get; set; } = new();
}

/// <summary>对照表里可选的一个输出列</summary>
public class FieldMatrixField
{
    public string Name { get; set; } = string.Empty;
    public string? Alias { get; set; }
    public string Role { get; set; } = "dim";
}

/// <summary>保存某个数据集的参数映射（对照表格子里改完提交）</summary>
public class FieldMatrixSaveDto
{
    /// <summary>key = 参数编码，field = 落点字段（null/空 = 清掉这条映射，回到自动来源）</summary>
    public List<FieldMatrixCell> Mappings { get; set; } = new();
}
