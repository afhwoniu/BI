using System.Text.Json;
using Bi.Application.Sql;
using Bi.Domain.Entities;

namespace Bi.Application.Charts;

/// <summary>一个行级计算字段：对同一行的字段做四则/分段/拼接/日期提取，查询时成为输出列</summary>
public sealed record DatasetCalcField
{
    /// <summary>输出列名（合法标识符，不与基础输出列重名）</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>SQL 表达式（与数据源方言相关；引用基础 SQL 的输出列）</summary>
    public string Expr { get; init; } = string.Empty;
}

/// <summary>
/// 行级计算字段（阶段7）：存 bi_dataset.calc_fields（jsonb）。
/// 生效方式 = 基础 SQL 外包一层 SELECT（t.* 加表达式列），之后就是普通输出列——
/// 图表维度/度量/筛选、参数映射、AI（阶段9 基于数据集问数时）都能用。
/// </summary>
public static class DatasetCalcFields
{
    public const int MaxFields = 30;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static List<DatasetCalcField> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new List<DatasetCalcField>();
        try
        {
            var raw = JsonSerializer.Deserialize<List<DatasetCalcField>>(json, JsonOptions);
            return raw ?? new List<DatasetCalcField>();
        }
        catch
        {
            return new List<DatasetCalcField>();
        }
    }

    /// <summary>保存前校验：数量、名称合法且不重复、表达式非空且不含注释/分号。返回 null 表示通过。</summary>
    public static string? Validate(string? json, IEnumerable<string> baseColumns)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        List<DatasetCalcField>? fields;
        try
        {
            fields = JsonSerializer.Deserialize<List<DatasetCalcField>>(json, JsonOptions);
        }
        catch
        {
            return "计算字段不是合法的 JSON";
        }
        if (fields == null || fields.Count == 0) return null;
        if (fields.Count > MaxFields) return $"计算字段最多 {MaxFields} 个";

        var columns = new HashSet<string>(baseColumns.Where(c => !string.IsNullOrWhiteSpace(c)), StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in fields)
        {
            var name = (field.Name ?? string.Empty).Trim();
            var expr = (field.Expr ?? string.Empty).Trim();
            if (name.Length == 0) return "存在没有名称的计算字段";
            if (name.Length > 64) return $"计算字段名 \"{name}\" 过长（最多 64 个字符）";
            if (!SqlIdentifier.IsValidName(name)) return $"计算字段名 \"{name}\" 不合法（只能是中英文、数字、下划线）";
            if (!seen.Add(name)) return $"计算字段名 \"{name}\" 重复";
            if (columns.Contains(name)) return $"计算字段名 \"{name}\" 与数据集已有的输出列重名";
            if (expr.Length == 0) return $"计算字段 \"{name}\" 的表达式为空";
            if (expr.Length > 2000) return $"计算字段 \"{name}\" 的表达式过长（最多 2000 个字符）";
            if (expr.Contains(';') || expr.Contains("--") || expr.Contains("/*"))
                return $"计算字段 \"{name}\" 的表达式不能包含分号或注释";
        }
        return null;
    }

    /// <summary>字段列表里有计算字段时，把基础 SQL 包一层 SELECT 使表达式成为输出列（各方言的引号标识符）</summary>
    public static string Wrap(string baseSql, IReadOnlyList<DatasetCalcField> fields, string dbType)
    {
        if (fields.Count == 0) return baseSql;
        var dialect = BusinessDbConnectionFactory.NormalizeType(dbType);
        var quoted = dialect switch
        {
            "mysql" => "`{0}`",
            "sqlserver" => "[{0}]",
            _ => "\"{0}\""
        };
        // <表达式> AS <名称>：各方言通用；外层再包一层，保证包装后仍是一个"源"
        var extras = string.Join(", ", fields.Select(f => $"{f.Expr.Trim()} AS {string.Format(quoted, f.Name)}"));
        return $"SELECT * FROM (SELECT t.*, {extras} FROM ({baseSql.Trim().TrimEnd(';')}) AS t) AS __bi_cf";
    }

    /// <summary>数据集的查询基础 SQL 与计算字段名（无计算字段时原样返回）</summary>
    public static (string Sql, List<string> Names) Prepare(Dataset dataset, string dbType)
    {
        var fields = Parse(dataset.CalcFields);
        return fields.Count == 0
            ? (dataset.SqlText, new List<string>())
            : (Wrap(dataset.SqlText, fields, dbType), fields.Select(f => f.Name).ToList());
    }

    /// <summary>试运行校验：把表达式放进 SELECT 里跑一条 1 行查询（经统一网关，只读；数据库会报出未知列/类型错误）。
    /// 返回错误（null=通过）与实际输出列（用于重名检查）。</summary>
    public static (string? Error, List<string> Columns) ValidateByRun(
        string baseSql, IReadOnlyList<DatasetCalcField> fields, string dbType, string connString, long datasourceId,
        IBusinessSqlGateway gateway, long? userId, CancellationToken ct = default)
    {
        var columns = new List<string>();
        if (fields.Count == 0) return (null, columns);
        var wrapped = Wrap(baseSql, fields, dbType);
        var probe = $"SELECT * FROM ({wrapped.Trim().TrimEnd(';')}) AS __bi_probe";
        probe = BusinessSqlLimiter.Apply(probe, dbType, 1, BusinessRowLimitMode.Append);
        try
        {
            var result = gateway.ExecuteAsync(new BusinessQueryRequest
            {
                Sql = probe,
                MaxRows = 1,
                DatasourceType = dbType,
                ConnString = connString,
                DatasourceId = datasourceId,
                Purpose = "CalcFieldsValidate",
                UserId = userId
            }, ct).GetAwaiter().GetResult();
            columns.AddRange(result.Columns);
            return (null, columns);
        }
        catch (BusinessSqlRejectException ex)
        {
            return (ex.Message, columns);
        }
    }
}
