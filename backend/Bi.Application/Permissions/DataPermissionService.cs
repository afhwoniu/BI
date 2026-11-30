namespace Bi.Application.Permissions;

/// <summary>
/// 行级数据过滤条件：约束某个"范围列"（机构列/科室列）上的允许取值。
/// 查询引擎与 AI 执行点把它转换为参数化的过滤条件追加到 SQL。
/// </summary>
public class DataPermissionFilter
{
    /// <summary>约束的列名（数据集声明的机构列/科室列，或数据源声明的物理列）</summary>
    public string ColumnName { get; init; } = string.Empty;

    /// <summary>该维度含义（org=机构, dept=科室），用于日志与诊断</summary>
    public string ScopeKind { get; init; } = "org";

    /// <summary>允许的取值集合（该列必须等于其中之一）；空集合=拒绝全部</summary>
    public List<string> AllowedValues { get; init; } = new();

    /// <summary>是否为空条件（空条件不加过滤）</summary>
    public bool IsEmpty => string.IsNullOrEmpty(ColumnName) || AllowedValues.Count == 0;
}

/// <summary>
/// 数据权限服务：按当前用户的角色数据范围规则生产行级过滤条件。
/// 规则维度（阶段4落地）：本机构及下级 / 本科室 / 指定机构或科室取值。
/// </summary>
public interface IDataPermissionService
{
    /// <summary>
    /// 取当前用户的行级过滤条件。
    /// 返回空列表 = 该用户不受行级限制（如管理员/查看全量数据的角色）。
    /// </summary>
    /// <param name="userId">当前用户ID（null 时视为未登录/匿名）</param>
    Task<List<DataPermissionFilter>> GetUserFiltersAsync(long? userId, CancellationToken ct = default);
}

/// <summary>
/// 阶段0 占位实现：始终返回空列表（不限制）。
/// 阶段4 将替换为基于 sys_role 数据范围规则的真实实现，
/// 并在 ChartQueryEngine / AI 执行点强制生效。
/// </summary>
public class NoopDataPermissionService : IDataPermissionService
{
    public Task<List<DataPermissionFilter>> GetUserFiltersAsync(long? userId, CancellationToken ct = default)
        => Task.FromResult(new List<DataPermissionFilter>());
}
