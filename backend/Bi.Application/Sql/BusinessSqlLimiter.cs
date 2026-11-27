namespace Bi.Application.Sql;

/// <summary>
/// 业务SQL行数限制的方言化包装
/// </summary>
public static class BusinessSqlLimiter
{
    /// <summary>
    /// 对SQL施加行数上限。
    /// - postgres/mysql/doris：Wrap 模式为子查询包装后 LIMIT；Append 模式为尾加 LIMIT。
    /// - sqlserver：统一 TOP 包装（T-SQL 不支持 LIMIT）。
    /// </summary>
    public static string Apply(string sql, string dbType, int maxRows, BusinessRowLimitMode mode = BusinessRowLimitMode.Wrap)
    {
        maxRows = ClampMaxRows(maxRows);
        var type = BusinessDbConnectionFactory.NormalizeType(dbType);
        var trimmed = sql.Trim().TrimEnd(';').TrimEnd();

        if (type == "sqlserver")
            return $"SELECT TOP {maxRows} * FROM ({trimmed}) AS __gw";

        return mode switch
        {
            BusinessRowLimitMode.Append => $"{trimmed} LIMIT {maxRows}",
            _ => $"SELECT * FROM ({trimmed}) __gw LIMIT {maxRows}"
        };
    }

    /// <summary>
    /// 对SQL施加分页（LIMIT/OFFSET 语义）。
    /// - postgres/mysql/doris：尾加 LIMIT n OFFSET m。
    /// - sqlserver：包装后 OFFSET ... FETCH NEXT ...（无 ORDER BY 时补 ORDER BY (SELECT NULL)）。
    /// </summary>
    public static string ApplyPaging(string sql, string dbType, int limit, int offset, bool hasOrderBy)
    {
        limit = Math.Clamp(limit, 1, BusinessQueryRequest.HardMaxRows);
        offset = Math.Max(0, offset);
        var type = BusinessDbConnectionFactory.NormalizeType(dbType);
        var trimmed = sql.Trim().TrimEnd(';').TrimEnd();

        if (type == "sqlserver")
        {
            var order = hasOrderBy ? string.Empty : "ORDER BY (SELECT NULL) ";
            return $"SELECT * FROM ({trimmed}) __gw {order}OFFSET {offset} ROWS FETCH NEXT {limit} ROWS ONLY";
        }

        return $"{trimmed} LIMIT {limit} OFFSET {offset}";
    }

    /// <summary>行数钳制</summary>
    public static int ClampMaxRows(int maxRows)
        => Math.Clamp(maxRows, 1, BusinessQueryRequest.HardMaxRows);
}
