namespace Bi.Domain.Entities;

/// <summary>
/// 参数定义表（参数中心） - 对应bi_param_def表。
/// 全系统的筛选参数在这里统一定义：面板、报表、门户的筛选器按编码引用它，读取时由服务端补全成完整定义。
/// 值域（下拉选项）不存选项清单本身，存"来源配置"（options_config）：固定列表 / 组织机构树 / 数据集字段 / 数据集两列（SQL）。
/// </summary>
public class BiParamDef : BaseEntity
{
    /// <summary>
    /// 参数编码（唯一，引用它的地方用它；地址参数 ?f.编码=值 也用它）。预置参数的编码不可改
    /// </summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>
    /// 显示名称（筛选器标签）
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 语义角色：time/org/dept/doctor/patient/custom（服务端据此决定筛选怎么落、机构科室要展开组织树）
    /// </summary>
    public string Role { get; set; } = "custom";

    /// <summary>
    /// 控件类型：input/select/date/daterange（统计期间用 daterange，前端配快捷按钮）
    /// </summary>
    public string ControlType { get; set; } = "daterange";

    /// <summary>
    /// 必填：取不到值（含默认值）时服务端返回"待选择"，不查询全量
    /// </summary>
    public bool IsRequired { get; set; }

    /// <summary>
    /// 多选（仅 select / 组织树类值域）
    /// </summary>
    public bool IsMulti { get; set; }

    /// <summary>
    /// 默认值规则码：fixed/today/yesterday/thisWeek/last7Days/last30Days/thisMonth/currentMonth(旧)/lastMonth/thisQuarter/thisYear/lastYear/currentUserOrg/currentUserDept
    /// </summary>
    public string? DefaultSource { get; set; }

    /// <summary>
    /// 默认值（DefaultSource=fixed 时用；多值逗号分隔；机构/科室填组织节点ID）
    /// </summary>
    public string? DefaultValue { get; set; }

    /// <summary>
    /// 值域来源配置（JSON）。{"source":"static","options":[{"value":"门诊","label":"门诊"}]}
    /// / {"source":"orgTree"} / {"source":"datasetField","datasetId":16,"valueField":"dept_name"}
    /// / {"source":"datasetColumns","datasetId":16,"valueField":"value","labelField":"label","parentParam":"dept"}
    /// parentParam = 级联的父参数编码（SQL 参数名同名）
    /// </summary>
    public string? OptionsConfig { get; set; }

    /// <summary>
    /// 排序顺序（筛选栏上的先后）
    /// </summary>
    public int SortOrder { get; set; }

    /// <summary>
    /// 是否启用（停用后引用处不再显示该控件）
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// 是否预置（预置参数不可删除、编码不可改）
    /// </summary>
    public bool IsPreset { get; set; }

    /// <summary>
    /// 备注
    /// </summary>
    public string? Remark { get; set; }
}
