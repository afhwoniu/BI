using System.Text;
using System.Text.RegularExpressions;

namespace Bi.Application.Sql;

/// <summary>
/// SQL安全校验结果
/// </summary>
public readonly record struct SqlValidationResult(bool IsSafe, string Reason)
{
    public static SqlValidationResult Success() => new(true, "ok");
    public static SqlValidationResult Fail(string reason) => new(false, reason);
}

/// <summary>
/// 业务库SQL安全校验器（只读、单语句）
///
/// 校验思路：先把字符串字面量与注释规范化掉（避免字面量里出现 INSERT/DELETE 等词被误拒），
/// 再做三项检查：
///   1. 仅允许单条语句（分号只能出现在末尾）；
///   2. 必须以 SELECT 或 WITH 开头；
///   3. 词元级拒绝危险关键字与危险函数（精确匹配词元，不做子串匹配）。
/// 传入数据库前必须调用本类校验；数据库侧建议同时使用只读账号兜底。
/// </summary>
public static class SqlSafetyValidator
{
    /// <summary>危险语句关键字（词元精确匹配，大小写不敏感）</summary>
    private static readonly HashSet<string> DenyKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        // DML
        "INSERT", "UPDATE", "DELETE", "MERGE", "TRUNCATE", "WRITETEXT", "READTEXT", "UPDATETEXT",
        // DDL
        "DROP", "ALTER", "CREATE", "COMMENT", "RENAME", "PURGE",
        // 权限/事务/会话
        "GRANT", "REVOKE", "SET", "RESET", "USE", "KILL", "SHUTDOWN",
        "BEGIN", "COMMIT", "ROLLBACK", "SAVEPOINT", "RELEASE", "PREPARE", "DEALLOCATE",
        "LOCK", "UNLOCK", "LISTEN", "NOTIFY", "UNLISTEN", "DISCARD",
        // 备份/维护/批量
        "BACKUP", "RESTORE", "CHECKPOINT", "VACUUM", "REINDEX", "CLUSTER",
        "COPY", "BULK", "IMPORT", "LOAD", "HANDLER", "OUTFILE", "DUMPFILE",
        // 写入形态的 SELECT 扩展（SELECT ... INTO）
        "INTO",
        // 其它
        "EXEC", "EXECUTE", "CALL", "DECLARE", "WAITFOR", "ATTACH", "DETACH", "PRAGMA",
    };

    /// <summary>危险函数（词元精确匹配，大小写不敏感）</summary>
    private static readonly HashSet<string> DenyFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        // PostgreSQL 文件/大对象/服务端控制
        "PG_READ_FILE", "PG_READ_BINARY_FILE", "PG_LS_DIR", "PG_STAT_FILE", "PG_RELOAD_CONF",
        "PG_PROMOTE", "PG_SWITCH_XLOG", "PG_SWITCH_WAL", "PG_TERMINATE_BACKEND",
        "PG_CREATE_PHYSICAL_REPLICATION_SLOT", "PG_CREATE_LOGICAL_REPLICATION_SLOT",
        "PG_DROP_REPLICATION_SLOT", "PG_LOGICAL_SLOT_GET_CHANGES",
        "LO_IMPORT", "LO_EXPORT", "LO_GET", "LO_PUT", "LO_CREATE", "LO_UNLINK",
        "SET_CONFIG", "PG_SLEEP", "PG_SLEEP_FOR", "PG_SLEEP_UNTIL",
        // 跨库
        "DBLINK", "DBLINK_EXEC", "DBLINK_CONNECT", "DBLINK_SEND_QUERY",
        // SQL Server
        "XP_CMDSHELL", "XP_DIRTREE", "XP_REGREAD", "XP_REGWRITE", "XP_SERVICECONTROL",
        "SP_CONFIGURE", "SP_EXECUTESQL", "SP_OACREATE", "SP_ADDJOB", "SP_ADD_EXTENDEDPROC",
        "OPENROWSET", "OPENQUERY", "OPENDATASOURCE", "OPENXML",
        // MySQL
        "LOAD_FILE", "BENCHMARK", "SLEEP", "GET_LOCK", "RELEASE_LOCK", "IS_FREE_LOCK",
    };

    /// <summary>词元：英文字母/下划线开头，后接字母/数字/下划线</summary>
    private static readonly Regex TokenRegex = new("[A-Za-z_][A-Za-z0-9_]*", RegexOptions.Compiled);

    /// <summary>
    /// 校验SQL是否为安全的只读单语句查询。不抛异常。
    /// </summary>
    public static SqlValidationResult Validate(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return SqlValidationResult.Fail("SQL语句为空");

        var normalized = NormalizeForInspection(sql, out var balanced);
        if (!balanced)
            return SqlValidationResult.Fail("SQL格式不合法（引号未闭合）");

        var trimmed = normalized.Trim();
        if (trimmed.EndsWith(';'))
            trimmed = trimmed[..^1].TrimEnd();

        if (trimmed.Contains(';'))
            return SqlValidationResult.Fail("不允许多条SQL语句");

        // 首个词元必须是 SELECT / WITH
        var firstMatch = TokenRegex.Match(trimmed);
        if (!firstMatch.Success || firstMatch.Index != 0)
        {
            // 允许前导空白已被 Trim 处理；非词元开头（如括号、注释残留）一律拒绝
            return SqlValidationResult.Fail("仅允许执行查询语句（需以 SELECT 或 WITH 开头）");
        }
        var first = firstMatch.Value.ToUpperInvariant();
        if (first is not ("SELECT" or "WITH"))
            return SqlValidationResult.Fail($"仅允许执行查询语句（SELECT/WITH），检测到 {first}");

        // 词元级危险关键字扫描
        foreach (Match m in TokenRegex.Matches(trimmed))
        {
            var token = m.Value.ToUpperInvariant();
            if (DenyKeywords.Contains(token))
                return SqlValidationResult.Fail($"检测到禁止的关键字: {token}");
            if (DenyFunctions.Contains(token))
                return SqlValidationResult.Fail($"检测到禁止的函数: {token}");
        }

        return SqlValidationResult.Success();
    }

    /// <summary>
    /// 校验SQL，不通过时抛出 BusinessSqlRejectException。
    /// </summary>
    public static void EnsureSafe(string? sql)
    {
        var result = Validate(sql);
        if (!result.IsSafe)
            throw new BusinessSqlRejectException(result.Reason);
    }

    /// <summary>
    /// 供外部检查 SQL 文本用的规范化：去掉注释、字符串字面量与引号标识符的内容替换为占位（结构保留）。
    /// 返回的文本仅用于校验，不能用于执行。
    /// </summary>
    public static string NormalizeForInspectionPublic(string sql, out bool balanced)
        => NormalizeForInspection(sql, out balanced);

    /// <summary>
    /// 规范化SQL用于检查：去掉注释、把字符串字面量与引号标识符的内容替换为占位。
    /// 返回的文本仅用于校验，不能用于执行。
    /// </summary>
    private static string NormalizeForInspection(string sql, out bool balanced)
    {
        var sb = new StringBuilder(sql.Length);
        balanced = true;
        int i = 0;
        bool inSingle = false, inDouble = false, inBacktick = false, inBracket = false;

        while (i < sql.Length)
        {
            char c = sql[i];

            if (inSingle)
            {
                if (c == '\'' && i + 1 < sql.Length && sql[i + 1] == '\'') { i += 2; continue; } // '' 转义
                if (c == '\\' && i + 1 < sql.Length) { i += 2; continue; }                        // MySQL 反斜杠转义
                if (c == '\'') { inSingle = false; sb.Append('\''); i++; continue; }
                i++; continue; // 字面量内容丢弃
            }
            if (inDouble)
            {
                if (c == '"') { inDouble = false; sb.Append('"'); i++; continue; }
                i++; continue; // 引号标识符内容丢弃
            }
            if (inBacktick)
            {
                if (c == '`') { inBacktick = false; sb.Append('`'); i++; continue; }
                i++; continue;
            }
            if (inBracket)
            {
                if (c == ']') { inBracket = false; sb.Append(']'); i++; continue; }
                i++; continue;
            }

            switch (c)
            {
                case '\'': inSingle = true; sb.Append('\''); i++; continue;
                case '"': inDouble = true; sb.Append('"'); i++; continue;
                case '`': inBacktick = true; sb.Append('`'); i++; continue;
                case '[': inBracket = true; sb.Append('['); i++; continue;
                case '-' when i + 1 < sql.Length && sql[i + 1] == '-':
                    while (i < sql.Length && sql[i] != '\n') i++;
                    continue;
                case '/' when i + 1 < sql.Length && sql[i + 1] == '*':
                    i += 2;
                    while (i + 1 < sql.Length && !(sql[i] == '*' && sql[i + 1] == '/')) i++;
                    i = Math.Min(i + 2, sql.Length);
                    continue;
                default:
                    sb.Append(c);
                    i++;
                    continue;
            }
        }

        if (inSingle || inDouble || inBacktick || inBracket)
            balanced = false;

        return sb.ToString();
    }
}
