using System.Text.RegularExpressions;

namespace Bi.Application.Charts;

/// <summary>数据集输出列的语义（底层类型 + 推断或人工设置的角色/聚合）</summary>
public sealed record DatasetColumnInfo(
    string Name,
    string? Alias,
    string DataType,
    string Role,
    string Agg,
    IReadOnlyList<object?>? Samples = null);

/// <summary>
/// 按数据集输出列的语义生成一份"可直接出图"的默认图表定义。
/// 用于 AI 另存图表等场景；生成结果只是起点，可在设计器里继续调整。
/// </summary>
public static class ChartAutoSpecBuilder
{
    private static readonly Regex TimeOfTypePattern = new(@"timestamp|datetime|time", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex DateOnlyTypePattern = new(@"(?<![a-z])date(?![a-z])", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex GroupByPattern = new(@"\bGROUP\s+BY\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly HashSet<string> SeriesCapableTypes = new(StringComparer.OrdinalIgnoreCase)
        { "bar", "line", "area", "stacked_bar", "heatmap" };

    private static readonly HashSet<string> ValidAggs = new(StringComparer.OrdinalIgnoreCase)
        { "sum", "count", "count_distinct", "avg", "max", "min" };

    /// <summary>SQL 是否带 GROUP BY（带分组时首列通常是分组键，即使它是数值列）</summary>
    public static bool HasGroupBy(string? sql) => !string.IsNullOrEmpty(sql) && GroupByPattern.IsMatch(sql);

    /// <summary>
    /// 生成默认图表定义。
    /// 行维度：优先日期列（带默认粒度）→ 第一个维度列 → 带 GROUP BY 时的首列（分组键）；KPI 不设维度。
    /// 系列维度：行维度之外还有维度列时取第一个（仅多系列类型）。
    /// 度量：数值度量列（最多 maxMeasures 个）；一个都没有时退化为计数。
    /// </summary>
    public static ChartSpecV2 Build(
        IReadOnlyList<DatasetColumnInfo> columns, string chartType, bool firstColumnIsGroupKey,
        string? title = null, int maxMeasures = 3)
    {
        var spec = new ChartSpecV2 { Title = title };
        if (columns.Count == 0) return spec;

        DatasetColumnInfo? rowCol = null;
        if (!string.Equals(chartType, "kpi", StringComparison.OrdinalIgnoreCase))
        {
            var first = columns[0];
            rowCol = columns.FirstOrDefault(c => c.Role == "date")
                ?? columns.FirstOrDefault(c => c.Role == "dim")
                ?? (firstColumnIsGroupKey && first.Role == "measure" ? first : null);
            if (rowCol != null) spec.Dimensions.Add(ToDimension(rowCol));

            var seriesCol = columns.FirstOrDefault(c => c.Role == "dim" && c.Name != rowCol?.Name);
            if (rowCol != null && seriesCol != null && SeriesCapableTypes.Contains(chartType))
                spec.SeriesDimension = ToDimension(seriesCol);
        }

        foreach (var m in columns.Where(c => c.Role == "measure" && c.Name != rowCol?.Name).Take(maxMeasures))
        {
            var agg = ValidAggs.Contains(m.Agg) ? m.Agg.ToLowerInvariant() : "sum";
            spec.Measures.Add(new ChartSpecMeasure
            {
                Field = m.Name,
                Alias = DisplayAlias(m),
                Agg = agg,
                Format = new ChartSpecFormat { Decimals = agg == "avg" ? 1 : 0 }
            });
        }
        if (spec.Measures.Count == 0)
        {
            spec.Measures.Add(new ChartSpecMeasure { Field = "*", Alias = "记录数", Agg = "count", Format = new ChartSpecFormat() });
        }
        return spec;
    }

    private static ChartSpecDimension ToDimension(DatasetColumnInfo c) => new()
    {
        Field = c.Name,
        Alias = DisplayAlias(c),
        Granularity = c.Role == "date" ? PickGranularity(c) : null
    };

    /// <summary>
    /// 日期列的默认粒度：DATE 类型或采样值都在零点（上游已按天聚合）→ 日；否则 → 月
    /// </summary>
    private static string PickGranularity(DatasetColumnInfo c)
    {
        var type = c.DataType ?? string.Empty;
        if (!TimeOfTypePattern.IsMatch(type) && DateOnlyTypePattern.IsMatch(type)) return "day";
        var dates = (c.Samples ?? Array.Empty<object?>()).OfType<DateTime>().ToList();
        if (dates.Count > 0 && dates.All(d => d.TimeOfDay == TimeSpan.Zero)) return "day";
        return "month";
    }

    /// <summary>显示别名：有中文名且与列名不同时才需要</summary>
    private static string? DisplayAlias(DatasetColumnInfo c)
        => string.IsNullOrWhiteSpace(c.Alias) || c.Alias.Trim() == c.Name ? null : c.Alias.Trim();
}
