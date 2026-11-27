namespace Bi.Application.Sql;

/// <summary>
/// 业务库SQL统一网关：所有需要在业务数据源上执行SQL的代码必须经由本网关，
/// 网关负责安全校验、方言化限行、超时、取消与审计。
/// </summary>
public interface IBusinessSqlGateway
{
    /// <summary>
    /// 执行只读查询并返回全部行（受行数上限保护）。
    /// 校验不通过时抛 BusinessSqlRejectException；数据库错误原样抛出。
    /// </summary>
    Task<BusinessQueryResult> ExecuteAsync(BusinessQueryRequest request, CancellationToken ct = default);

    /// <summary>
    /// 执行只读查询并返回第一行第一列（无结果返回 null）。
    /// </summary>
    Task<object?> ExecuteScalarAsync(BusinessQueryRequest request, CancellationToken ct = default);

    /// <summary>
    /// 仅做安全校验不执行（用于保存前的校验、语法预验证前的预检）。
    /// </summary>
    void EnsureSafe(string sql);
}
