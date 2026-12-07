namespace Bi.Domain.Entities;

/// <summary>
/// 数据集实体 - 对应bi_dataset表
/// </summary>
public class Dataset : BaseEntity
{
    /// <summary>
    /// 数据集名称
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 所属数据源ID
    /// </summary>
    public long DatasourceId { get; set; }

    /// <summary>
    /// SQL语句
    /// </summary>
    public string SqlText { get; set; } = string.Empty;

    /// <summary>
    /// 参数定义JSON
    /// </summary>
    public string? ParamSchema { get; set; }

    /// <summary>
    /// 备注说明
    /// </summary>
    public string? Remark { get; set; }

    /// <summary>
    /// 数据权限字段JSON：{"org":"机构列名","dept":"科室列名"}（行级过滤用；null=未声明）
    /// </summary>
    public string? PermissionFields { get; set; }

    /// <summary>
    /// 行级计算字段（阶段7）：JSON 数组 [{"name":"年龄段","expr":"CASE … END"}]。
    /// 表达式对同一行的字段做四则/分段/拼接/日期提取（与数据源方言相关），
    /// 查询时基础 SQL 外包一层 SELECT 使其成为输出列，图表、筛选、参数都能用。
    /// </summary>
    public string? CalcFields { get; set; }

    /// <summary>
    /// 关联数据源
    /// </summary>
    public virtual Datasource? Datasource { get; set; }

    /// <summary>
    /// 关联字段列表
    /// </summary>
    public virtual ICollection<DatasetField> Fields { get; set; } = new List<DatasetField>();

    /// <summary>
    /// 关联图表列表
    /// </summary>
    public virtual ICollection<Chart> Charts { get; set; } = new List<Chart>();
}

