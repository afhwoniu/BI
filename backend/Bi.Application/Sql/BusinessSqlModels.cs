namespace Bi.Application.Sql;

/// <summary>
/// 业务库SQL查询参数（网关内部转换为 DbParameter，杜绝字符串拼接）
/// </summary>
public sealed class BusinessSqlParam
{
    public BusinessSqlParam() { }

    public BusinessSqlParam(string name, object? value)
    {
        Name = name;
        Value = value;
    }

    /// <summary>参数名（不带 @ 前缀，网关统一添加）</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>参数值（null 转为 DBNull）</summary>
    public object? Value { get; set; }
}

/// <summary>行数限制策略</summary>
public enum BusinessRowLimitMode
{
    /// <summary>尾加 LIMIT n（仅用于代码内部构建的SQL，且末尾无注释）</summary>
    Append,

    /// <summary>子查询包装（默认；用于来源不可控的SQL，如数据集SQL、大模型SQL）</summary>
    Wrap
}

/// <summary>
/// 业务库SQL查询请求
/// </summary>
public sealed class BusinessQueryRequest
{
    /// <summary>网关强制行数硬上限</summary>
    public const int HardMaxRows = 100_000;

    /// <summary>要执行的SQL（仅允许单条只读查询，执行前强制校验）</summary>
    public string Sql { get; set; } = string.Empty;

    /// <summary>参数列表（可为空）</summary>
    public List<BusinessSqlParam>? Parameters { get; set; }

    /// <summary>行数上限（null 时不额外限行，但读取仍受 HardMaxRows 保护）</summary>
    public int? MaxRows { get; set; }

    /// <summary>行数限制策略（默认子查询包装）</summary>
    public BusinessRowLimitMode RowLimitMode { get; set; } = BusinessRowLimitMode.Wrap;

    /// <summary>超时秒数（null 时读取配置 data.queryTimeoutSeconds，默认30）</summary>
    public int? TimeoutSeconds { get; set; }

    /// <summary>数据源类型（postgres/sqlserver/mysql/doris 等，大小写不敏感）</summary>
    public string DatasourceType { get; set; } = string.Empty;

    /// <summary>数据源连接字符串</summary>
    public string ConnString { get; set; } = string.Empty;

    /// <summary>数据源ID（审计用）</summary>
    public long DatasourceId { get; set; }

    /// <summary>执行用途（审计用，如 ChartQuery / DatasetPreview / AiChat / Drill）</summary>
    public string Purpose { get; set; } = "unknown";

    /// <summary>操作用户ID（审计用）</summary>
    public long? UserId { get; set; }

    /// <summary>关联图表ID（慢查询日志用，可为空）</summary>
    public long? ChartId { get; set; }
}

/// <summary>
/// 业务库SQL查询结果
/// </summary>
public sealed class BusinessQueryResult
{
    public List<string> Columns { get; set; } = new();

    /// <summary>各列的数据库类型名（与 Columns 一一对应）</summary>
    public List<string> ColumnTypes { get; set; } = new();

    public List<Dictionary<string, object?>> Rows { get; set; } = new();

    public int RowCount => Rows.Count;

    /// <summary>是否因达到行数上限而截断</summary>
    public bool Truncated { get; set; }

    public long ElapsedMs { get; set; }

    /// <summary>实际执行的SQL（含行数包装后的最终形态）</summary>
    public string ExecutedSql { get; set; } = string.Empty;
}

/// <summary>
/// SQL被安全校验拒绝时抛出
/// </summary>
public class BusinessSqlRejectException : Exception
{
    public BusinessSqlRejectException(string message) : base(message) { }
}
