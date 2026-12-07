using System.Text.Json;

namespace Bi.Application.Sql;

/// <summary>图表度量定义</summary>
public class ChartMeasureSpec
{
    public string Field { get; set; } = string.Empty;
    public string Agg { get; set; } = "sum";
}

/// <summary>图表筛选条件</summary>
public class ChartFilterSpec
{
    public string Field { get; set; } = string.Empty;
    public string Operator { get; set; } = "=";
    public object? Value { get; set; }

    /// <summary>
    /// 由服务端的行级数据权限追加的条件（用户请求里带不上：外部筛选是逐个字段拷贝进来的，JSON 也不认这个属性）。
    /// 查询引擎据此统计真正进了 WHERE 的行级约束条数，调用方用 ChartRowPermission.IsEnforced 兜底核对。
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsRowPermission { get; set; }
}

/// <summary>图表聚合SQL构建参数</summary>
public class ChartSqlSpec
{
    public string BaseSql { get; set; } = string.Empty;
    public string DbType { get; set; } = string.Empty;

    public List<string> Dimensions { get; set; } = new();
    public List<ChartMeasureSpec> Measures { get; set; } = new();
    public List<ChartFilterSpec> PreFilters { get; set; } = new();
    public List<ChartFilterSpec> Filters { get; set; } = new();

    /// <summary>
    /// 允许的字段白名单（数据集字段名+别名）。null 时仅做字符集校验。
    /// 不在白名单内的维度/度量/筛选字段将被跳过。
    /// </summary>
    public HashSet<string>? AllowedFields { get; set; }
}

/// <summary>图表聚合SQL构建结果（SQL + 参数）</summary>
public class ChartSqlBuildResult
{
    public string Sql { get; set; } = string.Empty;
    public List<BusinessSqlParam> Parameters { get; set; } = new();
}

/// <summary>
/// 图表聚合SQL构建器：维度/度量/筛选全部经过白名单校验，筛选值走参数化。
/// 替代 ChartController 中直接字符串拼接的 BuildAggregationSql/BuildFilterCondition。
/// </summary>
public static class ChartSqlBuilder
{
    public static ChartSqlBuildResult Build(ChartSqlSpec spec, Action<string>? onSkipped = null)
    {
        var dimensions = new List<string>();
        foreach (var d in spec.Dimensions)
        {
            if (IsAcceptableField(d, spec.AllowedFields))
                dimensions.Add(d);
            else
                onSkipped?.Invoke($"维度字段 \"{d}\" 不合法或不在数据集字段白名单中，已跳过");
        }

        var selects = new List<string>(dimensions);
        foreach (var m in spec.Measures)
        {
            if (!SqlIdentifier.TryNormalizeAggregate(m.Agg, out var agg))
            {
                onSkipped?.Invoke($"度量 \"{m.Field}\" 聚合函数 \"{m.Agg}\" 不在白名单（SUM/COUNT/AVG/MAX/MIN），已跳过");
                continue;
            }
            if (!IsAcceptableField(m.Field, spec.AllowedFields))
            {
                onSkipped?.Invoke($"度量字段 \"{m.Field}\" 不合法或不在数据集字段白名单中，已跳过");
                continue;
            }
            selects.Add($"{agg}({m.Field}) AS {m.Field}");
        }

        // 无可用维度且无可用度量时，与旧行为一致：直接对基础SQL限行返回
        if (selects.Count == 0)
        {
            return new ChartSqlBuildResult
            {
                Sql = BusinessSqlLimiter.Apply(spec.BaseSql, spec.DbType, 1000, BusinessRowLimitMode.Append)
            };
        }

        var sql = $"SELECT {string.Join(", ", selects)} FROM ({spec.BaseSql.Trim().TrimEnd(';')}) AS t";
        var parameters = new List<BusinessSqlParam>();
        var whereParts = new List<string>();
        var paramIndex = 0;

        foreach (var f in spec.PreFilters)
        {
            if (TryBuildCondition(f, spec.AllowedFields, parameters, ref paramIndex, out var condition, out var skip))
                whereParts.Add(condition!);
            else if (skip != null)
                onSkipped?.Invoke(skip);
        }
        foreach (var f in spec.Filters)
        {
            if (TryBuildCondition(f, spec.AllowedFields, parameters, ref paramIndex, out var condition, out var skip))
                whereParts.Add(condition!);
            else if (skip != null)
                onSkipped?.Invoke(skip);
        }

        if (whereParts.Count > 0)
            sql += $" WHERE {string.Join(" AND ", whereParts)}";

        if (dimensions.Count > 0)
            sql += $" GROUP BY {string.Join(", ", dimensions)}";

        return new ChartSqlBuildResult { Sql = sql, Parameters = parameters };
    }

    private static bool IsAcceptableField(string? field, HashSet<string>? allowedFields)
    {
        if (!SqlIdentifier.IsValidName(field)) return false;
        if (allowedFields == null) return true;
        return allowedFields.Contains(field, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 构建单个筛选条件（操作符白名单 + 取值参数化 + 字段白名单）。
    /// 供 ChartSqlBuilder 与 ChartQueryEngine 共用。
    /// </summary>
    public static bool TryBuildCondition(
        ChartFilterSpec f, HashSet<string>? allowedFields, List<BusinessSqlParam> parameters, ref int index,
        out string? condition, out string? skipReason)
    {
        condition = null;
        skipReason = null;

        if (f == null || string.IsNullOrWhiteSpace(f.Field))
        {
            skipReason = "存在空字段名的筛选条件，已跳过";
            return false;
        }
        if (!SqlIdentifier.IsValidName(f.Field))
        {
            skipReason = $"筛选字段 \"{f.Field}\" 不合法，已跳过";
            return false;
        }
        // 筛选字段必须落在数据集输出列内（白名单）；面板联动的占位字段（如 _drill_dim_）不在此列，跳过而不报错
        if (!IsAcceptableField(f.Field, allowedFields))
        {
            skipReason = $"筛选字段 \"{f.Field}\" 不在数据集字段白名单中，已跳过";
            return false;
        }
        var op = (f.Operator ?? "=").Trim();
        if (!SqlIdentifier.IsAllowedOperator(op))
        {
            skipReason = $"筛选操作符 \"{op}\" 不在白名单，已跳过";
            return false;
        }

        var sqlOp = op.ToLowerInvariant() switch
        {
            "=" => "=",
            "!=" or "<>" => "<>",
            ">" => ">",
            "<" => "<",
            ">=" => ">=",
            "<=" => "<=",
            "like" => "LIKE",
            "in" => "IN",
            "between" => "BETWEEN",
            "notnull" => "IS NOT NULL",
            "isnull" => "IS NULL",
            _ => "="
        };

        if (sqlOp is "IS NOT NULL" or "IS NULL")
        {
            condition = $"{f.Field} {sqlOp}";
            return true;
        }

        if (sqlOp == "IN")
        {
            var values = NormalizeList(f.Value);
            if (values.Count == 0)
            {
                skipReason = $"筛选条件 {f.Field} IN 的取值为空，已跳过";
                return false;
            }
            var names = new List<string>();
            foreach (var v in values)
            {
                var name = $"@p{index++}";
                parameters.Add(new BusinessSqlParam(name, v));
                names.Add(name);
            }
            condition = $"{f.Field} IN ({string.Join(", ", names)})";
            return true;
        }

        if (sqlOp == "BETWEEN")
        {
            var values = NormalizeList(f.Value);
            if (values.Count < 2)
            {
                skipReason = $"筛选条件 {f.Field} BETWEEN 需要两个取值，已跳过";
                return false;
            }
            var p1 = $"@p{index++}";
            var p2 = $"@p{index++}";
            parameters.Add(new BusinessSqlParam(p1, values[0]));
            parameters.Add(new BusinessSqlParam(p2, values[1]));
            condition = $"{f.Field} BETWEEN {p1} AND {p2}";
            return true;
        }

        var scalar = NormalizeScalar(f.Value);
        if (sqlOp == "LIKE")
        {
            var name = $"@p{index++}";
            parameters.Add(new BusinessSqlParam(name, scalar == null ? null : $"%{scalar}%"));
            condition = $"{f.Field} LIKE {name}";
            return true;
        }

        var pname = $"@p{index++}";
        parameters.Add(new BusinessSqlParam(pname, scalar));
        condition = $"{f.Field} {sqlOp} {pname}";
        return true;
    }

    /// <summary>把 JsonElement / IEnumerable / 标量统一转成可作参数的 CLR 值</summary>
    private static object? NormalizeScalar(object? value)
    {
        if (value == null) return null;
        if (value is JsonElement je)
        {
            return je.ValueKind switch
            {
                JsonValueKind.String => je.GetString(),
                JsonValueKind.Number => je.TryGetInt64(out var l) ? l : je.GetDecimal(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Null => null,
                _ => je.ToString()
            };
        }
        return value;
    }

    /// <summary>把数组类取值（JsonElement 数组 / IEnumerable / 逗号分隔字符串）转成参数值列表</summary>
    private static List<object?> NormalizeList(object? value)
    {
        var result = new List<object?>();
        if (value == null) return result;

        if (value is JsonElement je && je.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in je.EnumerateArray())
                result.Add(NormalizeScalar(item));
            return result;
        }
        if (value is string s)
        {
            // 与前端 panel/Preview 联动一致：逗号分隔字符串拆为多值
            result.AddRange(s.Split(',').Select(v => (object?)v.Trim()));
            return result;
        }
        if (value is System.Collections.IEnumerable enumerable and not string)
        {
            foreach (var item in enumerable)
                result.Add(NormalizeScalar(item));
            return result;
        }
        result.Add(NormalizeScalar(value));
        return result;
    }
}
