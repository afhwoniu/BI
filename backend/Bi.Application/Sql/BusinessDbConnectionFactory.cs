using System.Data.Common;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using Npgsql;

namespace Bi.Application.Sql;

/// <summary>
/// 业务数据库连接工厂（全后端唯一一份，替代各控制器/服务里的重复拷贝）
/// </summary>
public static class BusinessDbConnectionFactory
{
    /// <summary>
    /// 归一化数据源类型：postgres/postgresql → postgres；sqlserver/mssql → sqlserver；mysql/doris → mysql
    /// </summary>
    public static string NormalizeType(string? type)
    {
        return (type ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "postgres" or "postgresql" => "postgres",
            "sqlserver" or "mssql" => "sqlserver",
            "mysql" or "doris" => "mysql",
            _ => throw new ArgumentException($"不支持的数据源类型: {type}")
        };
    }

    /// <summary>
    /// 按数据源类型创建连接
    /// </summary>
    public static DbConnection Create(string type, string connString)
    {
        return NormalizeType(type) switch
        {
            "postgres" => new NpgsqlConnection(connString),
            "sqlserver" => new SqlConnection(connString),
            "mysql" => new MySqlConnection(EnsureMySqlConnStringParams(connString)),
            _ => throw new ArgumentException($"不支持的数据源类型: {type}")
        };
    }

    /// <summary>
    /// 确保MySQL连接字符串包含必要的参数，避免COM_RESET_CONNECTION错误
    /// </summary>
    public static string EnsureMySqlConnStringParams(string connString)
    {
        if (connString.Contains("ConnectionReset", StringComparison.OrdinalIgnoreCase))
            return connString;
        return connString.TrimEnd(';') + ";ConnectionReset=false;AllowUserVariables=true;CharSet=utf8mb4";
    }
}
