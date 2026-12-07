using Bi.Application.Charts;
using Bi.Application.Sql;
using Bi.Domain.Entities;

namespace Bi.Application.Permissions;

/// <summary>一条行级约束：数据集的某个输出列必须落在给定取值之内</summary>
public sealed record RowPermissionConstraint(string ScopeKind, string Field, IReadOnlyList<string> Values);

/// <summary>
/// 行级权限的裁决：受限制的账号要么带约束查询，要么被拒绝（数据集没有声明对应的列、或没有任何可访问取值）。
/// </summary>
public sealed record RowPermissionDecision
{
    /// <summary>是否被拒绝查询</summary>
    public bool Denied { get; init; }

    /// <summary>拒绝原因（给用户看的提示，同时说明管理员要怎么修）</summary>
    public string? Reason { get; init; }

    /// <summary>必须追加到查询上的约束</summary>
    public List<RowPermissionConstraint> Constraints { get; init; } = new();

    public static readonly RowPermissionDecision Unrestricted = new();
}

/// <summary>
/// 把用户的行级过滤条件落到某个数据集上（纯函数）。
/// 原则：受限制的账号只要有一项条件落不下去就拒绝，绝不"跳过这一项"。
/// </summary>
public static class RowPermissionResolver
{
    private static string KindName(string kind) => kind == "dept" ? "科室" : "机构";

    /// <summary>
    /// 数据集路径（图表查询 / 草稿预览 / 门户取数 / 数据集预览）。
    /// 数据集用 permission_fields 声明哪个输出列是机构列、哪个是科室列。
    /// </summary>
    public static RowPermissionDecision ResolveForDataset(
        string? permissionFieldsJson, IReadOnlyList<DataPermissionFilter> userFilters, IEnumerable<string> datasetColumns)
    {
        if (userFilters == null || userFilters.Count == 0) return RowPermissionDecision.Unrestricted;

        var map = PermissionFieldMap.Parse(permissionFieldsJson);
        var columns = new HashSet<string>(datasetColumns.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()),
            StringComparer.OrdinalIgnoreCase);
        var constraints = new List<RowPermissionConstraint>();

        foreach (var filter in userFilters)
        {
            var kind = filter.ScopeKind ?? "org";
            var column = map.ColumnFor(kind);
            if (string.IsNullOrEmpty(column))
            {
                return Deny($"当前账号的数据范围受{KindName(kind)}限制，但该数据集没有声明{KindName(kind)}列，无法查询。请管理员编辑数据集，在\"数据权限\"里选择{KindName(kind)}列。");
            }

            // 条件里用的是数据集的输出列名，必须确实存在、且能安全地写进 SQL
            if (!columns.TryGetValue(column, out var fieldName) || !SqlIdentifier.IsValidName(fieldName))
            {
                return Deny($"数据集声明的{KindName(kind)}列\"{column}\"不是当前的输出列（SQL 或字段可能已变化），出于数据安全已拒绝查询。请管理员重新同步字段并检查数据集的\"数据权限\"设置。");
            }

            if (filter.DenyAll)
            {
                return Deny($"当前账号所属{KindName(kind)}没有可访问的数据取值（没有配置业务取值，或规则里没有指定取值），无法查询。请管理员在\"组织管理\"里为所属{KindName(kind)}填写业务取值，或调整角色的数据范围。");
            }

            constraints.Add(new RowPermissionConstraint(kind, fieldName, filter.AllowedValues));
        }

        return new RowPermissionDecision { Constraints = constraints };
    }

    /// <summary>
    /// 数据源路径（AI 问数）。数据源用 permission_fields 声明业务库里的物理列名。
    /// 只判断"能不能查"，具体的行过滤由 RowFilterSqlRewriter 改写 SQL 完成。
    /// </summary>
    public static RowPermissionDecision ResolveForDatasource(string? permissionFieldsJson, IReadOnlyList<DataPermissionFilter> userFilters)
    {
        if (userFilters == null || userFilters.Count == 0) return RowPermissionDecision.Unrestricted;

        var map = PermissionFieldMap.Parse(permissionFieldsJson);
        foreach (var filter in userFilters)
        {
            var kind = filter.ScopeKind ?? "org";
            if (string.IsNullOrEmpty(map.ColumnFor(kind)))
            {
                return Deny($"当前账号的数据范围受{KindName(kind)}限制，但该数据源没有声明{KindName(kind)}字段，无法使用智能分析。请管理员编辑数据源，在\"数据权限\"里填写业务表中的{KindName(kind)}字段名。");
            }
            if (filter.DenyAll)
            {
                return Deny($"当前账号所属{KindName(kind)}没有可访问的数据取值，无法使用智能分析。请管理员在\"组织管理\"里为所属{KindName(kind)}填写业务取值，或调整角色的数据范围。");
            }
        }
        return new RowPermissionDecision();
    }

    /// <summary>
    /// 数据集预览：把整条 SQL 包一层，按声明的输出列加行过滤（输出列在执行前不知道，列名不存在时由数据库报错）。
    /// 只在调用方受数据范围限制时使用。
    /// </summary>
    public static string WrapDatasetSql(
        string sql, string? permissionFieldsJson, IReadOnlyList<DataPermissionFilter> userFilters, string dbType,
        List<BusinessSqlParam> parameters)
    {
        var map = PermissionFieldMap.Parse(permissionFieldsJson);
        var declared = new List<string>();
        if (map.Org != null) declared.Add(map.Org);
        if (map.Dept != null) declared.Add(map.Dept);

        var decision = ResolveForDataset(permissionFieldsJson, userFilters, declared);
        if (decision.Denied) throw new RowPermissionDeniedException(decision.Reason!);

        var dialect = BusinessDbConnectionFactory.NormalizeType(dbType);
        var conditions = new List<string>();
        for (var i = 0; i < decision.Constraints.Count; i++)
        {
            var constraint = decision.Constraints[i];
            var prefix = $"__rpv_{i}_";
            for (var j = 0; j < constraint.Values.Count; j++)
                parameters.Add(new BusinessSqlParam(prefix + j, constraint.Values[j]));
            var column = $"t.{constraint.Field}";
            var left = dialect == "postgres" ? $"CAST({column} AS TEXT)" : column;
            conditions.Add($"{left} IN ({string.Join(", ", Enumerable.Range(0, constraint.Values.Count).Select(j => "@" + prefix + j))})");
        }

        return $"SELECT * FROM ({sql.Trim().TrimEnd(';')}) AS t WHERE {string.Join(" AND ", conditions)}";
    }

    private static RowPermissionDecision Deny(string reason) => new() { Denied = true, Reason = reason };
}
