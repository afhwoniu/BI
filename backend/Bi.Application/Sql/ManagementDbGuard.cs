using Npgsql;

namespace Bi.Application.Sql;

/// <summary>
/// BI 管理库自己的连接信息：启动时从配置（ConnectionStrings:BiManagement）取一次。
/// 用来识别“把管理库登记成业务数据源”的情况——管理库里存着账号、密码哈希和发布令牌，
/// 一旦成了业务数据源，图表和 AI 问数都能直接查它。
/// </summary>
public sealed class ManagementDbOptions
{
    /// <summary>管理库的连接串；配置里没有时为空，此时不做识别</summary>
    public string? ConnString { get; set; }
}

/// <summary>
/// 业务数据源不能指向 BI 管理库自己。
/// 比对“主机 + 端口 + 库名”三项：三项都相同就认定是同一个库。
/// </summary>
public static class ManagementDbGuard
{
    /// <summary>拒绝时给用户看的原因</summary>
    public const string RejectMessage =
        "这个连接指向的是 BI 管理库自己。管理库里存着账号、密码哈希和发布令牌，不能当业务数据源用（图表和 AI 问数都能直接查它）。请换成业务库的连接。";

    /// <summary>
    /// 判断一个业务数据源的连接是不是指向 BI 管理库自己：是则返回拒绝原因，否则返回 null。
    /// 类型不合法、连接串解析不了、没配置管理库连接等情况一律不拦——交给后面各自的校验去报错，
    /// 这里只负责“看得出是管理库”的那一种。
    /// </summary>
    public static string? RejectReason(string? type, string? connString, string? managementConnString)
    {
        if (string.IsNullOrWhiteSpace(connString) || string.IsNullOrWhiteSpace(managementConnString)) return null;

        string normalized;
        try { normalized = BusinessDbConnectionFactory.NormalizeType(type); }
        catch (ArgumentException) { return null; }

        // 管理库是 PostgreSQL，别的类型连不上它
        if (normalized != "postgres") return null;

        var target = ParsePostgres(connString);
        var management = ParsePostgres(managementConnString);
        if (target is null || management is null) return null;

        var sameHost = target.Value.Hosts.Any(h => management.Value.Hosts.Contains(h, StringComparer.OrdinalIgnoreCase));
        var samePort = target.Value.Port == management.Value.Port;
        var sameDatabase = target.Value.Database.Length > 0
            && string.Equals(target.Value.Database, management.Value.Database, StringComparison.OrdinalIgnoreCase);
        return sameHost && samePort && sameDatabase ? RejectMessage : null;
    }

    /// <summary>
    /// 取出 PostgreSQL 连接里的主机、端口、库名。多主机写法（Host=a,b）拆开比较；
    /// 端口没写时 Npgsql 的默认值是 5432。解析不了（关键字不认识等）返回 null。
    /// </summary>
    private static (string[] Hosts, int Port, string Database)? ParsePostgres(string connString)
    {
        try
        {
            var builder = new NpgsqlConnectionStringBuilder(connString);
            var hosts = (builder.Host ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return (hosts, builder.Port, builder.Database ?? string.Empty);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
