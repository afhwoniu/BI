using System.Text.RegularExpressions;

namespace Bi.Application.Sql;

/// <summary>
/// SQL标识符/白名单帮助类：用于把客户端传入的字段名等安全地放入SQL
/// </summary>
public static class SqlIdentifier
{
    /// <summary>允许的聚合函数（大写）</summary>
    public static readonly string[] AllowedAggregates = { "SUM", "COUNT", "AVG", "MAX", "MIN" };

    /// <summary>允许的比较操作符（与前端候选集一致）</summary>
    private static readonly HashSet<string> AllowedOperators = new(StringComparer.Ordinal)
    {
        "=", "!=", "<>", ">", "<", ">=", "<=", "like", "in", "between", "notnull", "isnull"
    };

    private static readonly Regex NameRegex = new(@"^[\w\u4e00-\u9fa5]{1,128}$", RegexOptions.Compiled);

    /// <summary>
    /// 标识符（字段名/表名/别名）合法性：仅允许中英文、数字、下划线，长度1-128。
    /// 拒绝引号、分号、括号、空格、连字符等一切可能改变SQL结构的字符。
    /// </summary>
    public static bool IsValidName(string? name)
        => !string.IsNullOrWhiteSpace(name) && NameRegex.IsMatch(name);

    /// <summary>
    /// 校验标识符，不合法时抛出异常。
    /// </summary>
    public static string EnsureValidName(string? name, string kind = "字段")
    {
        if (!IsValidName(name))
            throw new BusinessSqlRejectException($"不合法的{kind}名: {(name?.Length > 50 ? name[..50] + "..." : name)}");
        return name!;
    }

    /// <summary>
    /// 按方言给标识符加引号（名称必须先通过 IsValidName 校验）。
    /// postgres: "name"；sqlserver: [name]；mysql/doris: `name`
    /// </summary>
    public static string Quote(string name, string dbType)
    {
        if (!IsValidName(name))
            throw new BusinessSqlRejectException($"不合法的标识符: {name}");
        return BusinessDbConnectionFactory.NormalizeType(dbType) switch
        {
            "postgres" => $"\"{name}\"",
            "sqlserver" => $"[{name}]",
            _ => $"`{name}`"
        };
    }

    /// <summary>
    /// 归一化聚合函数名，不在白名单时返回 false。
    /// </summary>
    public static bool TryNormalizeAggregate(string? agg, out string canonical)
    {
        canonical = (agg ?? string.Empty).Trim().ToUpperInvariant();
        if (canonical.Length == 0) canonical = "SUM";
        if (Array.IndexOf(AllowedAggregates, canonical) >= 0) return true;
        canonical = string.Empty;
        return false;
    }

    /// <summary>
    /// 操作符是否在白名单内（= != <> > < >= <= like in between notnull isnull）
    /// </summary>
    public static bool IsAllowedOperator(string? op)
        => !string.IsNullOrWhiteSpace(op) && AllowedOperators.Contains(op.Trim());

    /// <summary>
    /// 排序方向归一化：仅允许 asc/desc（大小写不敏感），其它返回 null。
    /// </summary>
    public static string? SanitizeOrderDirection(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return null;
        return dir.Trim().ToLowerInvariant() switch
        {
            "asc" => "ASC",
            "desc" => "DESC",
            _ => null
        };
    }
}
