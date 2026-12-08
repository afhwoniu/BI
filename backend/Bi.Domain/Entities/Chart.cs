namespace Bi.Domain.Entities;

/// <summary>
/// 图表实体 - 对应bi_chart表
/// </summary>
public class Chart : BaseEntity
{
    /// <summary>
    /// 图表名称
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 关联数据集ID
    /// </summary>
    public long DatasetId { get; set; }

    /// <summary>
    /// 图表类型：bar/line/pie/table/kpi等
    /// </summary>
    public string ChartType { get; set; } = "bar";

    /// <summary>
    /// 图表配置JSON
    /// </summary>
    public string ConfigJson { get; set; } = "{}";

    /// <summary>
    /// 备注说明
    /// </summary>
    public string? Remark { get; set; }

    /// <summary>
    /// 所属分类（图表管理里按分类归档）。一级分类，名称自由填写；
    /// 分类清单就是图表上出现过的名称，没有单独的分类表
    /// </summary>
    public string? Category { get; set; }

    /// <summary>AI 问数另存的图表默认归入这个分类，免得和手工建的图表混在一起</summary>
    public const string AiGeneratedCategory = "AI 生成";

    /// <summary>
    /// 关联数据集
    /// </summary>
    public virtual Dataset? Dataset { get; set; }

    /// <summary>
    /// 关联面板项
    /// </summary>
    public virtual ICollection<PanelItem> PanelItems { get; set; } = new List<PanelItem>();
}

