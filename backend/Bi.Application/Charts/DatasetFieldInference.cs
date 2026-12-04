using System.Text.RegularExpressions;
using Bi.Application.Services;
using Bi.Application.Sql;
using Microsoft.Extensions.Logging;

namespace Bi.Application.Charts;

/// <summary>
/// 数据集字段推断：按底层列类型、列名/列注释与值采样判定角色/默认聚合/中文别名。
/// 规则只给出初始建议——设计器和数据集里都能手动改角色，人工设置始终优先于推断结果。
/// </summary>
public static class DatasetFieldInference
{
    // 英文词模式带边界，只对列名匹配（注释拼在后面会破坏 $ 锚点）；中文词对"列名 + 注释"匹配。

    /// <summary>
    /// 编号/单号类：数值列但语义是"标识"，最常用的度量是去重计数（人次/人数/单数）
    /// </summary>
    private static readonly Regex IdNamePattern = new(@"(id|no|num|number|sn|seq)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex IdWordPattern = new(@"(编号|病案号|登记号|流水号|就诊号|住院号|门诊号|单号|号码|证件号)", RegexOptions.Compiled);

    /// <summary>
    /// 类别/代码/标志类：数值列但语义是"分类"，当维度用
    /// </summary>
    private static readonly Regex CategoricalPattern = new(
        @"(代码|编码|标志|类型|类别|分类|等级|级别|是否|状态|性别|血型|婚姻|民族|职业|途径|方式|手术间|房间号|床号"
        + @"|flag|type|kind|class|categor|status|level|sex|gender|grade|code)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// 数值型的年月日等"时间部件"列（宽表常见）：当维度用
    /// </summary>
    private static readonly Regex DatePartNamePattern = new(@"(^|_)(year|month|quarter|week|weekday)($|_)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex DatePartWordPattern = new(@"年份|月份|季度|周次", RegexOptions.Compiled);

    /// <summary>
    /// 均值类度量：求和没有业务含义，默认取平均
    /// </summary>
    private static readonly Regex AverageNamePattern = new(@"days?|price|score|percent|ratio|age$|(^|_)(age|los|rate)($|_)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AverageWordPattern = new(@"(年龄|住院日|天数|率|占比|比例|分数|评分|得分|单价|均价|岁)", RegexOptions.Compiled);

    /// <summary>
    /// 明确的"量"：即使取值很少（数量=1/2/3）也仍是度量
    /// </summary>
    private static readonly Regex QuantityNamePattern = new(@"amount|qty|(^|_)(total|sum|fee|count)s?($|_)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex QuantityWordPattern = new(@"(数量|金额|费用|次数|人次|例数|总额|总量|实收)", RegexOptions.Compiled);

    /// <summary>日期类底层类型</summary>
    private static readonly Regex DateTypePattern = new(
        @"(date|time|timestamp)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>数值类底层类型（int/integer/bigint/numeric/decimal/double/float/real/number/money…）</summary>
    private static readonly Regex NumericTypePattern = new(
        @"(?<![a-z])(int|integer|bigint|smallint|tinyint|numeric|decimal|double|float|real|number|money|serial)(?![a-z])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// 推断字段角色与默认聚合。
    /// </summary>
    /// <param name="columnType">底层列类型（驱动返回的 GetDataTypeName）</param>
    /// <param name="columnName">列名</param>
    /// <param name="samples">值采样（可空）</param>
    /// <param name="comment">列注释/中文名（可空）；能比英文列名更准确地说明语义</param>
    /// <returns>(role: dim/measure/date, agg: 默认聚合)</returns>
    public static (string Role, string Agg) InferRoleAndAgg(
        string columnType, string columnName, IReadOnlyList<object?> samples, string? comment = null)
    {
        var type = columnType ?? string.Empty;
        var name = columnName ?? string.Empty;
        // 字段名和列注释一起看：中文名往往比英文列名更能说明语义
        var semantic = $"{name} {comment}".Trim();

        bool IdLike() => IdNamePattern.IsMatch(name) || IdWordPattern.IsMatch(semantic);
        bool Quantity() => QuantityNamePattern.IsMatch(name) || QuantityWordPattern.IsMatch(semantic);
        bool Average() => AverageNamePattern.IsMatch(name) || AverageWordPattern.IsMatch(semantic);

        // 1. 日期/时间 → 日期维度（可切粒度）
        if (DateTypePattern.IsMatch(type))
            return ("date", "none");

        // 2. 非数值 → 维度
        if (!NumericTypePattern.IsMatch(type))
            return ("dim", "none");

        // 3. 数值列里的"类别"：代码/标志/类型/年月等 → 维度
        if (CategoricalPattern.IsMatch(semantic) || DatePartNamePattern.IsMatch(name) || DatePartWordPattern.IsMatch(semantic))
            return ("dim", "none");

        // 4. 低基数且明显重复的数值列基本是外键/代码（如 科室ID = 1,2,3）→ 维度；
        //    名字里带明确"量"或均值语义的除外（数量=1/2/3 仍是度量）
        if (IsLowCardinality(samples) && !Quantity() && !Average())
            return ("dim", "none");

        // 5. 明确的"量" → 求和（先于编号类：住院次数、申请数量这类名字里也带 number/单号）
        if (Quantity())
            return ("measure", Average() ? "avg" : "sum");

        // 6. 编号/单号类 → 去重计数度量（人次/人数/单数）
        if (IdLike())
            return ("measure", "count_distinct");

        // 7. 均值类 → 平均；其余数值 → 求和
        return Average() ? ("measure", "avg") : ("measure", "sum");
    }

    /// <summary>
    /// 采样是否呈"低基数重复"（外键/代码列特征）：非空样本 ≥ 10、去重数 ≤ 30 且明显重复。
    /// </summary>
    private static bool IsLowCardinality(IReadOnlyList<object?> samples)
    {
        if (samples.Count < 10) return false;
        var nonNull = samples.Where(s => s != null).ToList();
        if (nonNull.Count < 10) return false;
        var distinct = nonNull.Select(s => s!.ToString()).Distinct(StringComparer.Ordinal).Count();
        return distinct <= 30 && distinct < nonNull.Count * 0.8;
    }

    /// <summary>
    /// 取数据集 SQL 涉及的底层表列注释（输出列名 → 注释，最多看前 5 张表），用于中文别名与语义推断。
    /// 取不到时返回空映射并记告警，调用方降级为用列名。
    /// </summary>
    public static async Task<Dictionary<string, string>> LoadCommentMapAsync(
        ISchemaService schemaService, long datasourceId, string sql, ILogger? logger, CancellationToken ct = default)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var table in SqlFieldExtractor.ExtractTableNames(sql).Take(5))
            {
                foreach (var col in await schemaService.GetColumnsAsync(datasourceId, table))
                {
                    if (string.IsNullOrWhiteSpace(col.Comment)) continue;
                    var key = col.Name.Trim();
                    if (!map.ContainsKey(key)) map[key] = col.Comment.Trim();
                }
            }
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "底层列注释获取失败（中文名推断降级为字段名）: datasourceId={DatasourceId}", datasourceId);
        }
        return map;
    }

    /// <summary>
    /// 去掉列注释里的取值说明（如"性别代码 sys_codeitems.collectcode=01_102"、"挂号类型名称 ddm"），
    /// 剩下的部分才适合当中文名，也避免说明文字干扰语义判断。
    /// </summary>
    public static string StripCommentNoise(string? comment)
    {
        if (string.IsNullOrWhiteSpace(comment)) return string.Empty;
        return CommentNoisePattern.Replace(comment, "").Trim();
    }

    private static readonly Regex CommentNoisePattern = new(@"\s+(?:sys_codeitems|ddm)\b.*$", RegexOptions.Compiled);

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
