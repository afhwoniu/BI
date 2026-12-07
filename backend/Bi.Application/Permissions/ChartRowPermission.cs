using System.Text.Json;
using Bi.Application.Charts;
using Bi.Application.Sql;
using Bi.Domain.Entities;

namespace Bi.Application.Permissions;

/// <summary>
/// 图表路径的行级约束：把用户的数据范围落成数据集输出列上的参数化 IN 条件，交给查询引擎与普通筛选一起执行。
/// 图表查询、草稿预览、门户取数都走这里，保证三条入口的过滤口径一致。
/// </summary>
public static class ChartRowPermission
{
    /// <summary>
    /// 把行级约束追加到外部筛选上（异步入口：内部取当前账号的数据范围）。
    /// 返回的裁决为"拒绝"时调用方不得执行查询；否则必须把追加后的 external 交给查询引擎。
    /// </summary>
    public static async Task<RowPermissionDecision> ApplyAsync(
        IDataPermissionService dataPermission, Dataset dataset, long? userId,
        List<ChartFilterSpec> external, CancellationToken ct = default)
    {
        var filters = await dataPermission.GetUserFiltersAsync(userId, ct);
        return Apply(filters, dataset, external);
    }

    /// <summary>
    /// 同步核心：调用方已取好数据范围时使用（参数解析要复用同一份 userFilters，避免查两次库）。
    /// </summary>
    public static RowPermissionDecision Apply(
        IReadOnlyList<DataPermissionFilter> userFilters, Dataset dataset, List<ChartFilterSpec> external)
    {
        ArgumentNullException.ThrowIfNull(external);
        var decision = RowPermissionResolver.ResolveForDataset(dataset.PermissionFields, userFilters, dataset.Fields.Select(f => f.FieldName));
        if (decision.Denied) return decision;

        foreach (var constraint in decision.Constraints)
        {
            // 整数列传数字参数（PG 的整数列不接受文本参数）
            var field = dataset.Fields.FirstOrDefault(f => string.Equals(f.FieldName?.Trim(), constraint.Field, StringComparison.OrdinalIgnoreCase));
            var asInteger = DataPermissionService.IsIntegerType(field?.DataType) && DataPermissionService.IsAllInteger(constraint.Values);
            var values = constraint.Values.Select(v => DataPermissionService.ToParameterValue(v, asInteger)).ToList();
            external.Add(new ChartFilterSpec { Field = constraint.Field, Operator = "in", Value = JsonSerializer.SerializeToElement(values), IsRowPermission = true });
        }
        return decision;
    }

    /// <summary>
    /// 兜底核对：每一条行级约束都真正进了查询计划的 WHERE（任何一条被引擎跳过都视为没生效）。
    /// 按条数精确核对，不能只数参数个数——用户自己带的筛选条件也会产生参数，可能凑够数。
    /// </summary>
    public static bool IsEnforced(ChartQueryPlan plan, RowPermissionDecision decision)
        => plan.RowPermissionFilters == decision.Constraints.Count;
}
