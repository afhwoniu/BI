using System.Text.RegularExpressions;

namespace Bi.Application.Charts;

/// <summary>
/// 数据集字段推断：按底层列类型、字段名与值采样判定角色/默认聚合/中文别名。
/// 人工设置（别名/角色/聚合）始终优先于推断结果。
/// </summary>
public static class DatasetFieldInference
{
    /// <summary>编号/代码类字段名模式（这类数值列不适合求和，默认去重计数）</summary>
    private static readonly Regex IdLikePattern = new(
        @"(_id$|_no$|_num$|_code$|^id$|^no$|^code$|编号|号码|证件号|病案号|登记号|流水号|就诊号|住院号|门诊号)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>日期类底层类型模式</summary>
    private static readonly Regex DateTypePattern = new(
        @"(date|time|timestamp)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>数值类底层类型模式</summary>
    private static readonly Regex NumericTypePattern = new(
        @"(int|numeric|decimal|double|float|real|number|money)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// 推断字段角色与默认聚合。
    /// </summary>
    /// <param name="columnType">底层列类型（驱动返回的 GetDataTypeName）</param>
    /// <param name="columnName">列名</param>
    /// <param name="samples">值采样（可空）</param>
    /// <returns>(role: dim/measure/date, agg: 默认聚合)</returns>
    public static (string Role, string Agg) InferRoleAndAgg(
        string columnType, string columnName, IReadOnlyList<object?> samples)
    {
        var type = columnType ?? string.Empty;
        var name = columnName ?? string.Empty;

        // 1. 日期/时间 → 日期维度（可切粒度）
        if (DateTypePattern.IsMatch(type))
            return ("date", "none");

        // 2. 非数值 → 维度
        if (!NumericTypePattern.IsMatch(type))
            return ("dim", "none");

        // 3. 数值列：编号/代码类 → 去重计数度量
        if (IdLikePattern.IsMatch(name))
            return ("measure", "count_distinct");

        // 4. 值采样：高唯一率整数列（且列名无明显金额/数量语义）→ 去重计数度量
        if (samples.Count >= 10)
        {
            var nonNull = samples.Where(s => s != null).ToList();
            if (nonNull.Count > 0)
            {
                var distinct = nonNull.Select(s => s!.ToString()).Distinct(StringComparer.Ordinal).Count();
                var uniqueness = (double)distinct / nonNull.Count;
                var allInteger = nonNull.All(s => long.TryParse(s!.ToString(), out _));
                if (uniqueness >= 0.95 && allInteger)
                    return ("measure", "count_distinct");
            }
        }

        // 5. 普通数值 → 求和度量
        return ("measure", "sum");
    }

    /// <summary>
    /// 从底层表列注释中解析中文名：构建 输出列名(lower) → 注释 映射。
    /// 多表同名列取第一个非空注释。
    /// </summary>
    /// <param name="tableNames">数据集 SQL 涉及的底层表名</param>
    /// <param name="columnsByTable">每表的列信息（来自 SchemaService）</param>
    public static Dictionary<string, string> BuildCommentMap(
        IEnumerable<string> tableNames,
        Func<string, IReadOnlyList<(string Name, string? Comment)>> getColumns)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in tableNames)
        {
            foreach (var col in getColumns(table))
            {
                if (string.IsNullOrWhiteSpace(col.Comment)) continue;
                var key = col.Name.Trim();
                if (!map.ContainsKey(key))
                    map[key] = col.Comment.Trim();
            }
        }
        return map;
    }
}
