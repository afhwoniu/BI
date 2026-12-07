using Bi.Application.Sql;

namespace Bi.Application.Permissions;

/// <summary>
/// 受数据范围限制的账号无法安全地执行查询（缺少机构/科室字段声明、没有可访问取值、无法确认表结构等）。
/// 继承网关的拒绝异常：各个执行点已有的 catch (BusinessSqlRejectException) 会统一把原因返回给用户，
/// 不会被当成"SQL 写错了"去让 AI 重写。
/// </summary>
public sealed class RowPermissionDeniedException : BusinessSqlRejectException
{
    public RowPermissionDeniedException(string message) : base(message) { }
}
