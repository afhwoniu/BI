namespace Bi.Api.Models;

/// <summary>
/// 机构/科室字段声明。数据集上填数据集的输出列名（图表查询在外层过滤）；
/// 数据源上填业务库的物理列名（AI 生成的 SQL 按 FROM/JOIN 改写）。
/// </summary>
public class PermissionFieldDto
{
    /// <summary>机构字段</summary>
    public string? Org { get; set; }

    /// <summary>科室字段</summary>
    public string? Dept { get; set; }

    /// <summary>仅数据源使用：不含机构/科室字段的字典表等，不做行过滤</summary>
    public List<string>? ExemptTables { get; set; }
}
