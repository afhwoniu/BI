using Bi.Application.Sql;

namespace Bi.Application.Charts;

/// <summary>
/// 查询计划：由引擎生成的可执行 SQL 集合（全部参数化），由控制器经统一网关执行。
/// </summary>
public class ChartQueryPlan
{
    /// <summary>主查询（含维度/系列/度量/筛选/排序/TOP N 限行）</summary>
    public string MainSql { get; set; } = string.Empty;

    public List<BusinessSqlParam> Parameters { get; set; } = new();

    /// <summary>TOP N 的"其他"合并查询（仅 TopN.Enabled 且 ShowOther 且无系列拆分时生成）</summary>
    public string? OtherSql { get; set; }

    public List<BusinessSqlParam>? OtherParameters { get; set; }

    /// <summary>主查询返回行数等于 TopN.Count 时才需要执行 OtherSql</summary>
    public bool NeedOtherWhenFull { get; set; }

    /// <summary>是否含系列拆分维度</summary>
    public bool HasSeriesSplit { get; set; }

    /// <summary>KPI 条件聚合查询（本期/上期/去年同期一条 SQL；仅无维度且 Compare 启用时生成）</summary>
    public string? KpiCompareSql { get; set; }

    public List<BusinessSqlParam>? KpiCompareParameters { get; set; }

    /// <summary>
    /// 日期范围信息（来自外部筛选中与 Compare.DateField 匹配的范围条件）。
    /// 趋势同环比通过平移这些参数值实现。
    /// </summary>
    public DateRangeInfo? DateRange { get; set; }

    /// <summary>被跳过的配置项说明（字段不在白名单等）</summary>
    public List<string> Skipped { get; set; } = new();

    /// <summary>排序输出列序号（1 起，0=未排序）</summary>
    public int SortOrdinal { get; set; }

    /// <summary>排序方向</summary>
    public string SortDir { get; set; } = "DESC";

    /// <summary>TopN 生效行数</summary>
    public int TopNRows { get; set; }
}

/// <summary>日期范围（来自外部筛选的 between / >=+<= 组合）</summary>
public class DateRangeInfo
{
    public string DateField { get; set; } = string.Empty;

    /// <summary>起始/结束参数名（主查询 Parameters 中对应项）</summary>
    public string? StartParam { get; set; }
    public string? EndParam { get; set; }

    public DateTime? StartValue { get; set; }
    public DateTime? EndValue { get; set; }
}

/// <summary>KPI 同环比结果</summary>
public class KpiCompareResult
{
    public decimal? Current { get; set; }
    public decimal? Previous { get; set; }
    public decimal? Yoy { get; set; }
    public decimal? MomRate { get; set; }
    public decimal? YoyRate { get; set; }
}

/// <summary>
/// 图表查询引擎：ChartSpec v2 → 可执行 SQL 计划 + 结果整形。
/// 纯函数（不连库），便于单元测试；执行由控制器经统一 SQL 网关完成。
/// </summary>
public static class ChartQueryEngine
{
    private const int MaxSeries = 12;
    private const string OtherLabel = "其他";

    private static readonly HashSet<string> AllowedAggs = new(StringComparer.OrdinalIgnoreCase)
        { "sum", "count", "count_distinct", "avg", "max", "min" };

    /// <summary>
    /// 生成查询计划。
    /// </summary>
    /// <param name="spec">图表定义 v2</param>
    /// <param name="baseSql">数据集 SQL</param>
    /// <param name="dbType">方言：postgres/sqlserver/mysql</param>
    /// <param name="externalFilters">外部筛选（面板筛选器/URL 参数等）</param>
    /// <param name="allowedFields">数据集输出列白名单（字段名+别名）</param>
    public static ChartQueryPlan BuildPlan(
        ChartSpecV2 spec, string baseSql, string dbType,
        List<ChartFilterSpec>? externalFilters, HashSet<string>? allowedFields,
        long? userId = null, long? chartId = null, long datasourceId = 0)
    {
        var plan = new ChartQueryPlan();
        var dialect = BusinessDbConnectionFactory.NormalizeType(dbType);
        var parameters = new List<BusinessSqlParam>();
        var paramIndex = 0;

        // ---------- 维度 ----------
        var dim = spec.Dimensions.FirstOrDefault();
        if (dim != null && !IsAcceptableField(dim.Field, allowedFields))
        {
            plan.Skipped.Add($"维度 \"{dim.Field}\" 不在数据集字段白名单中，已忽略");
            dim = null;
        }

        var seriesDim = spec.SeriesDimension;
        if (seriesDim != null && !IsAcceptableField(seriesDim.Field, allowedFields))
        {
            plan.Skipped.Add($"系列维度 \"{seriesDim.Field}\" 不在数据集字段白名单中，已忽略");
            seriesDim = null;
        }
        if (seriesDim != null && dim == null)
        {
            plan.Skipped.Add("系列维度需要至少一个行维度，已忽略");
            seriesDim = null;
        }
        if (spec.Dimensions.Count > 1)
            plan.Skipped.Add($"当前仅支持 1 个行维度，多余的 {spec.Dimensions.Count - 1} 个维度已忽略");

        // ---------- 度量 ----------
        var measureParts = new List<string>();   // SQL 片段
        var measureAliases = new List<string>(); // 输出别名（合法标识符）
        foreach (var m in spec.Measures)
        {
            if (!AllowedAggs.Contains(m.Agg))
            {
                plan.Skipped.Add($"度量 \"{m.Field}\" 聚合 \"{m.Agg}\" 不在白名单（SUM/COUNT/COUNT_DISTINCT/AVG/MAX/MIN），已跳过");
                continue;
            }
            if (m.Field != "*" && !IsAcceptableField(m.Field, allowedFields))
            {
                plan.Skipped.Add($"度量字段 \"{m.Field}\" 不在数据集字段白名单中，已跳过");
                continue;
            }

            var alias = ResolveAlias(m, measureAliases);
            measureAliases.Add(alias);
            measureParts.Add(BuildAggSql(m, alias));
        }

        if (dim == null && measureParts.Count == 0)
        {
            // 没有可用维度与度量：与旧行为一致，对基础 SQL 限行返回
            plan.MainSql = BusinessSqlLimiter.Apply(baseSql, dbType, 1000, BusinessRowLimitMode.Append);
            plan.Skipped.Add("无可用维度/度量，已退化为基础数据预览");
            return plan;
        }

        // ---------- WHERE（图表预筛选 + 外部筛选，参数化） ----------
        // 与同环比日期字段同名的筛选视为"期间范围"，不进 WHERE：
        //  - 有维度：限定主查询区间，趋势同环比靠平移该区间参数再查
        //  - 无维度（KPI）：期间只作为条件聚合的区间依据（否则上期/同比恒为 0）
        var compareDateField = spec.Compare?.DateField;
        if (compareDateField != null && !IsAcceptableField(compareDateField, allowedFields))
        {
            plan.Skipped.Add($"同环比日期字段 \"{compareDateField}\" 不在数据集字段白名单中，同环比已忽略");
            compareDateField = null;
        }

        var whereParts = new List<string>();
        DateRangeInfo? dateRange = null;

        var allFilters = new List<ChartFilterSpec>();
        foreach (var f in spec.Filters.Where(x => x.Enabled))
            allFilters.Add(new ChartFilterSpec { Field = f.Field, Operator = f.Operator, Value = f.Value });
        foreach (var f in externalFilters ?? new List<ChartFilterSpec>())
            allFilters.Add(f);

        foreach (var f in allFilters)
        {
            var isDateRangeFilter = compareDateField != null
                && string.Equals(f.Field, compareDateField, StringComparison.OrdinalIgnoreCase);

            if (isDateRangeFilter && dim == null)
            {
                // KPI 场景：仅提取区间值
                var r = ExtractDateRange(f);
                if (r != null)
                {
                    dateRange ??= new DateRangeInfo { DateField = compareDateField };
                    dateRange.StartValue ??= r.StartValue;
                    dateRange.EndValue ??= r.EndValue;
                    continue;
                }
                // 无法解析为区间的日期条件按普通筛选处理
            }

            var indexBefore = paramIndex;
            if (ChartSqlBuilder.TryBuildCondition(f, allowedFields, parameters, ref paramIndex, out var cond, out var skip))
            {
                whereParts.Add(cond!);

                if (isDateRangeFilter && dim != null)
                {
                    // 记录该条件刚追加的参数名，供同环比平移
                    var appended = parameters.Skip(indexBefore).ToList();
                    if (appended.Count >= 2)
                    {
                        dateRange ??= new DateRangeInfo { DateField = compareDateField };
                        dateRange.StartParam = appended[0].Name;
                        dateRange.EndParam = appended[1].Name;
                        dateRange.StartValue ??= AsDateTime(appended[0].Value);
                        dateRange.EndValue ??= AsDateTime(appended[1].Value);
                    }
                    else if (appended.Count == 1)
                    {
                        dateRange ??= new DateRangeInfo { DateField = compareDateField };
                        var op = (f.Operator ?? "").Trim();
                        if (op is ">=" or ">")
                        {
                            dateRange.StartParam = appended[0].Name;
                            dateRange.StartValue ??= AsDateTime(appended[0].Value);
                        }
                        else
                        {
                            dateRange.EndParam = appended[0].Name;
                            dateRange.EndValue ??= AsDateTime(appended[0].Value);
                        }
                    }
                }
            }
            else if (skip != null)
            {
                plan.Skipped.Add(skip);
            }
        }

        if (dateRange != null) plan.DateRange = dateRange;

        // ---------- SELECT / GROUP BY ----------
        var inner = $"SELECT * FROM ({baseSql.Trim().TrimEnd(';')}) AS t";
        if (whereParts.Count > 0)
            inner += $" WHERE {string.Join(" AND ", whereParts)}";

        if (dim == null)
        {
            // 无维度：整表聚合（一条 SQL 出全部度量）
            plan.MainSql = $"SELECT {string.Join(", ", measureParts)} FROM ({inner}) AS t";
            plan.Parameters = parameters;
            BuildKpiCompareIfNeeded(spec, baseSql, dbType, allowedFields, plan, whereParts, parameters);
            return plan;
        }

        var dimExpr = DateGrainExpr(dim.Field, dim.Granularity, dialect);
        var selectParts = new List<string> { $"{dimExpr} AS {dim.Field}" };
        var groupParts = new List<string> { dimExpr };

        if (seriesDim != null)
        {
            var sExpr = DateGrainExpr(seriesDim.Field, seriesDim.Granularity, dialect);
            selectParts.Add($"{sExpr} AS {seriesDim.Field}");
            groupParts.Add(sExpr);
            plan.HasSeriesSplit = true;
            if (spec.TopN is { Enabled: true, ShowOther: true })
                plan.Skipped.Add("启用系列维度时 TOP N 不做\"其他\"合并（其余分组直接丢弃）");
        }

        selectParts.AddRange(measureParts);

        var innerWithGroup =
            $"SELECT {string.Join(", ", selectParts)} FROM ({inner}) AS t" +
            (groupParts.Count > 0 ? $" GROUP BY {string.Join(", ", groupParts)}" : "");

        // ---------- 排序 + TOP N ----------
        var sort = spec.Sort;
        var dir = SqlIdentifier.SanitizeOrderDirection(sort?.Dir) ?? "DESC";
        var ordinal = ResolveSortOrdinal(sort?.Field, dim.Field, measureAliases, seriesDim != null ? 2 : 1);
        plan.SortOrdinal = ordinal;
        plan.SortDir = dir;

        var orderedInner = ordinal > 0
            ? $"{innerWithGroup} ORDER BY {ordinal} {dir}"
            : innerWithGroup;

        var topN = spec.TopN;
        if (topN is { Enabled: true })
        {
            var n = Math.Clamp(topN.Count <= 0 ? 10 : topN.Count, 1, 100);
            plan.TopNRows = n;
            plan.MainSql = dialect switch
            {
                "sqlserver" => $"SELECT TOP {n} * FROM ({innerWithGroup}) __gw ORDER BY {ordinal} {dir}",
                _ => $"{orderedInner} LIMIT {n}"
            };

            // "其他"合并：仅无系列拆分且 ShowOther 时生成
            if (!plan.HasSeriesSplit && topN.ShowOther)
            {
                var otherInner = dialect switch
                {
                    "sqlserver" => $"SELECT * FROM ({innerWithGroup}) __gw ORDER BY {ordinal} {dir} OFFSET {n} ROWS",
                    "postgres" => $"{orderedInner} OFFSET {n}",
                    _ => $"{orderedInner} LIMIT {n}, 18446744073709551615"
                };
                // 剩余行折叠为一行"其他"：度量在剩余行上重新 SUM
                var otherSelect = new List<string> { $"'{OtherLabel}' AS {dim.Field}" };
                foreach (var alias in measureAliases)
                    otherSelect.Add($"SUM({alias}) AS {alias}");

                plan.OtherSql = $"SELECT {string.Join(", ", otherSelect)} FROM ({otherInner}) AS t";
                plan.OtherParameters = parameters.ToList();
                plan.NeedOtherWhenFull = true;
            }
        }
        else
        {
            plan.MainSql = orderedInner;
        }

        plan.Parameters = parameters;
        return plan;
    }

    /// <summary>
    /// 生成趋势同环比的平移查询 SQL 与参数（在主查询基础上，把日期范围参数平移到同比/环比区间）。
    /// 返回 null 表示无法平移（无日期范围信息）。
    /// </summary>
    public static (string Sql, List<BusinessSqlParam> Params)? BuildShiftedQuery(
        ChartQueryPlan plan, DateRangeInfo range, int yearShift, int dayShift)
    {
        if (range.StartParam == null || range.EndParam == null
            || range.StartValue == null || range.EndValue == null)
            return null;

        var newStart = range.StartValue.Value.AddYears(yearShift).AddDays(dayShift);
        var newEnd = range.EndValue.Value.AddYears(yearShift).AddDays(dayShift);

        var parms = plan.Parameters.ToList();
        foreach (var p in parms)
        {
            if (p.Name == range.StartParam) p.Value = newStart;
            if (p.Name == range.EndParam) p.Value = newEnd;
        }
        return (plan.MainSql, parms);
    }

    /// <summary>
    /// 结果整形：按计划把行数据转换为 categories/series/rawData，处理系列拆分与"其他"合并。
    /// </summary>
    /// <param name="dimField">行维度字段名（输出列名）</param>
    /// <param name="seriesField">系列维度字段名（无拆分为 null）</param>
    /// <param name="measures">度量定义（取别名作系列名）</param>
    public static ChartQueryResultV2 Reshape(
        ChartSpecV2 spec, string dbType,
        List<Dictionary<string, object?>> rows, Dictionary<string, object?>? otherRow,
        List<Dictionary<string, object?>>? yoyRows, List<Dictionary<string, object?>>? momRows)
    {
        var result = new ChartQueryResultV2 { RawData = rows };
        var dim = spec.Dimensions.FirstOrDefault();
        var seriesDim = spec.SeriesDimension;
        var dialect = BusinessDbConnectionFactory.NormalizeType(dbType);

        if (dim == null)
            return result;

        string DimVal(Dictionary<string, object?> r) =>
            r.TryGetValue(dim.Field, out var v) ? v?.ToString() ?? string.Empty : string.Empty;

        if (seriesDim == null)
        {
            // 常规：每行一个类别，每度量一条系列
            result.Categories = rows.Select(DimVal).ToList();
            foreach (var m in spec.Measures)
            {
                var alias = MeasureAlias(m);
                result.Series.Add(new SeriesDataV2
                {
                    Name = alias,
                    Data = rows.Select(r => r.TryGetValue(alias, out var v) ? v : null).ToList()
                });
            }

            // "其他"行追加
            if (otherRow != null && otherRow.Count > 0)
            {
                result.Categories.Add(OtherLabel);
                foreach (var m in spec.Measures)
                {
                    var alias = MeasureAlias(m);
                    var s = result.Series.FirstOrDefault(x => x.Name == alias);
                    if (s != null)
                        s.Data.Add(otherRow.TryGetValue(alias, out var v) ? v : null);
                }
                result.RawData.Add(otherRow);
            }
        }
        else
        {
            // 系列拆分：每 seriesDim 值一条系列
            var categories = new List<string>();
            var seenCats = new HashSet<string>(StringComparer.Ordinal);
            var seriesValues = new List<string>();
            var seenSeries = new HashSet<string>(StringComparer.Ordinal);
            var cell = new Dictionary<string, object?>(); // "cat\u0001series" -> 度量值

            foreach (var r in rows)
            {
                var cat = DimVal(r);
                var sv = r.TryGetValue(seriesDim.Field, out var svv) ? svv?.ToString() ?? "空" : "空";
                if (seenCats.Add(cat) && cat.Length > 0) categories.Add(cat);
                if (seenSeries.Add(sv) && seriesValues.Count < MaxSeries) seriesValues.Add(sv);
                cell[$"{cat}\u0001{sv}"] = r.TryGetValue(MeasureAlias(spec.Measures.FirstOrDefault() ?? new ChartSpecMeasure()), out var v) ? v : null;
            }
            if (seriesValues.Count >= MaxSeries)
                seriesValues.Add($"{OtherLabel}({seriesValues.Count - MaxSeries + 1}+)");

            result.Categories = categories;
            var measureAlias = MeasureAlias(spec.Measures.FirstOrDefault() ?? new ChartSpecMeasure());
            foreach (var sv in seriesValues)
            {
                var data = new List<object?>();
                foreach (var cat in categories)
                {
                    if (sv.StartsWith(OtherLabel) && sv.Contains('+'))
                    {
                        // 合并溢出系列：取所有未列入前 MaxSeries-1 个系列值的合计
                        var known = seriesValues.Take(MaxSeries - 1).ToHashSet(StringComparer.Ordinal);
                        var overflowSum = rows
                            .Where(r => !known.Contains(r.TryGetValue(seriesDim.Field, out var s2) ? s2?.ToString() ?? "空" : "空"))
                            .Where(r => DimVal(r) == cat)
                            .Select(r => r.TryGetValue(measureAlias, out var v) ? v : null)
                            .OfType<IConvertible>().Select(x => x.ToDecimal(null)).Sum();
                        data.Add(overflowSum);
                    }
                    else
                    {
                        data.Add(cell.TryGetValue($"{cat}\u0001{sv}", out var v) ? v : null);
                    }
                }
                result.Series.Add(new SeriesDataV2 { Name = sv, Data = data });
            }
        }

        // 趋势同环比对齐：按类别名匹配平移区间的同名类别
        AlignShifted(result, yoyRows, dim.Field, seriesDim?.Field, spec, dialect, isYoy: true);
        AlignShifted(result, momRows, dim.Field, seriesDim?.Field, spec, dialect, isYoy: false);

        return result;
    }

    /// <summary>解析 KPI 条件聚合结果行（cur/prev/yoy）</summary>
    public static KpiCompareResult? ParseKpiRow(List<Dictionary<string, object?>> rows)
    {
        if (rows.Count == 0) return null;
        var r = rows[0];
        var res = new KpiCompareResult();
        if (r.TryGetValue("cur", out var c)) res.Current = ToDecimal(c);
        if (r.TryGetValue("prev", out var p))
        {
            res.Previous = ToDecimal(p);
            if (res.Current.HasValue && res.Previous is { } pv && pv != 0)
                res.MomRate = (res.Current.Value - pv) / Math.Abs(pv) * 100;
        }
        if (r.TryGetValue("yoy", out var y))
        {
            res.Yoy = ToDecimal(y);
            if (res.Current.HasValue && res.Yoy is { } yv && yv != 0)
                res.YoyRate = (res.Current.Value - yv) / Math.Abs(yv) * 100;
        }
        return res;
    }

    // ---------- 内部 ----------

    private static void AlignShifted(
        ChartQueryResultV2 result, List<Dictionary<string, object?>>? shiftedRows,
        string dimField, string? seriesField, ChartSpecV2 spec, string dialect, bool isYoy)
    {
        if (shiftedRows == null || shiftedRows.Count == 0) return;

        var measureAlias = MeasureAlias(spec.Measures.FirstOrDefault() ?? new ChartSpecMeasure());
        string Val(Dictionary<string, object?> r, string key)
            => r.TryGetValue(key, out var v) ? v?.ToString() ?? string.Empty : string.Empty;

        if (seriesField == null)
        {
            // 按类别名对齐：yoy 系列的下标与 categories 对齐（缺失补 null）
            var map = shiftedRows.ToDictionary(r => Val(r, dimField), r => r.TryGetValue(measureAlias, out var v) ? v : null);
            var series = new SeriesDataV2
            {
                Name = $"{MeasureAliasOrFirst(spec)}（{(isYoy ? "同比" : "环比")}）",
                Data = result.Categories.Select(c => map.TryGetValue(c, out var v) ? v : null).ToList()
            };
            if (isYoy) result.YoySeries = new List<SeriesDataV2> { series };
            else result.MomSeries = new List<SeriesDataV2> { series };
        }
        else
        {
            // 系列拆分模式：汇总各系列值合计形成一条对比线
            var byCat = shiftedRows
                .GroupBy(r => Val(r, dimField))
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(r => r.TryGetValue(measureAlias, out var v) ? v : null)
                        .OfType<IConvertible>().Select(x => x.ToDecimal(null)).Sum());
            var series = new SeriesDataV2
            {
                Name = $"{MeasureAliasOrFirst(spec)}（{(isYoy ? "同比" : "环比")}）",
                Data = result.Categories.Select(c => byCat.TryGetValue(c, out var v) ? (object?)v : null).ToList()
            };
            if (isYoy) result.YoySeries = new List<SeriesDataV2> { series };
            else result.MomSeries = new List<SeriesDataV2> { series };
        }
    }

    private static void BuildKpiCompareIfNeeded(
        ChartSpecV2 spec, string baseSql, string dbType, HashSet<string>? allowedFields,
        ChartQueryPlan plan, List<string> whereParts, List<BusinessSqlParam> whereParams)
    {
        var cmp = spec.Compare;
        if (cmp == null || (!cmp.YoyEnabled && !cmp.MomEnabled)) return;
        if (string.IsNullOrEmpty(cmp.DateField) || !IsAcceptableField(cmp.DateField, allowedFields)) return;
        if (plan.DateRange?.StartValue == null || plan.DateRange?.EndValue == null) return;

        var m = spec.Measures.FirstOrDefault();
        if (m == null || !AllowedAggs.Contains(m.Agg)) return;
        if (m.Field != "*" && !IsAcceptableField(m.Field, allowedFields)) return;

        var dateCol = cmp.DateField;
        var start = plan.DateRange.StartValue.Value;
        var end = plan.DateRange.EndValue.Value;
        var span = end - start;
        var pi = whereParams.Count;

        var cs = $"@ks{pi}";
        var ce = $"@ke{pi}";
        var ps = $"@kp{pi}";
        var pe = $"@kq{pi}";
        var ys = $"@ky1{pi}";
        var ye = $"@ky2{pi}";

        string AggCase()
        {
            var curInner = $"CASE WHEN {dateCol} >= {cs} AND {dateCol} < {ce} THEN {(m.Field == "*" ? "1" : m.Field)} END";
            var prevInner = $"CASE WHEN {dateCol} >= {ps} AND {dateCol} < {pe} THEN {(m.Field == "*" ? "1" : m.Field)} END";
            var yoyInner = $"CASE WHEN {dateCol} >= {ys} AND {dateCol} < {ye} THEN {(m.Field == "*" ? "1" : m.Field)} END";
            return m.Agg.ToLowerInvariant() switch
            {
                "sum" => $"SUM({curInner}) AS cur, SUM({prevInner}) AS prev, SUM({yoyInner}) AS yoy",
                "count" => $"COUNT({curInner}) AS cur, COUNT({prevInner}) AS prev, COUNT({yoyInner}) AS yoy",
                "count_distinct" => $"COUNT(DISTINCT {curInner}) AS cur, COUNT(DISTINCT {prevInner}) AS prev, COUNT(DISTINCT {yoyInner}) AS yoy",
                "avg" => $"AVG({curInner}) AS cur, AVG({prevInner}) AS prev, AVG({yoyInner}) AS yoy",
                "max" => $"MAX({curInner}) AS cur, MAX({prevInner}) AS prev, MAX({yoyInner}) AS yoy",
                "min" => $"MIN({curInner}) AS cur, MIN({prevInner}) AS prev, MIN({yoyInner}) AS yoy",
                _ => $"SUM({curInner}) AS cur, SUM({prevInner}) AS prev, SUM({yoyInner}) AS yoy"
            };
        }

        // 期间筛选（与日期字段同名的条件）不进 WHERE，仅作为三区间的切分依据；
        // 其他筛选（如科室）随 whereParts 生效于三个区间。
        var whereSql = whereParts.Count > 0 ? $" WHERE {string.Join(" AND ", whereParts)}" : string.Empty;
        plan.KpiCompareSql = $"SELECT {AggCase()} FROM ({baseSql.Trim().TrimEnd(';')}) AS t{whereSql}";
        plan.KpiCompareParameters = new List<BusinessSqlParam>(whereParams)
        {
            new(cs, start), new(ce, end),
            new(ps, start - span), new(pe, end - span),
            new(ys, start.AddYears(-1)), new(ye, end.AddYears(-1))
        };
    }

    /// <summary>按方言生成日期粒度表达式</summary>
    private static string DateGrainExpr(string col, string? granularity, string dialect)
    {
        var g = (granularity ?? string.Empty).ToLowerInvariant();
        if (g.Length == 0 || g == "none") return col;

        return (dialect, g) switch
        {
            ("mysql", "year") => $"DATE_FORMAT({col}, '%Y')",
            ("mysql", "quarter") => $"CONCAT(YEAR({col}), '-Q', QUARTER({col}))",
            ("mysql", "month") => $"DATE_FORMAT({col}, '%Y-%m')",
            ("mysql", "week") => $"DATE_FORMAT({col}, '%x-W%v')",
            ("mysql", "day") => $"DATE_FORMAT({col}, '%Y-%m-%d')",

            ("postgres", "year") => $"to_char({col}, 'YYYY')",
            ("postgres", "quarter") => $"to_char({col}, 'YYYY-\"Q\"Q')",
            ("postgres", "month") => $"to_char({col}, 'YYYY-MM')",
            ("postgres", "week") => $"to_char({col}, 'IYYY-\"W\"IW')",
            ("postgres", "day") => $"to_char({col}, 'YYYY-MM-DD')",

            ("sqlserver", "year") => $"FORMAT({col}, 'yyyy')",
            ("sqlserver", "quarter") => $"CONCAT(FORMAT({col}, 'yyyy'), '-Q', FORMAT({col}, 'Q'))",
            ("sqlserver", "month") => $"FORMAT({col}, 'yyyy-MM')",
            ("sqlserver", "week") => $"CONCAT(FORMAT({col}, 'yyyy'), '-W', RIGHT('0' + CAST(DATEPART(WEEK, {col}) AS varchar(2)), 2))",
            ("sqlserver", "day") => $"FORMAT({col}, 'yyyy-MM-dd')",

            _ => col
        };
    }

    private static string BuildAggSql(ChartSpecMeasure m, string alias)
    {
        var col = m.Field == "*" ? "*" : m.Field;
        return m.Agg.ToLowerInvariant() switch
        {
            "count" => $"COUNT({col}) AS {alias}",
            "count_distinct" => $"COUNT(DISTINCT {col}) AS {alias}",
            "avg" => $"AVG({col}) AS {alias}",
            "max" => $"MAX({col}) AS {alias}",
            "min" => $"MIN({col}) AS {alias}",
            _ => $"SUM({col}) AS {alias}"
        };
    }

    private static bool IsAcceptableField(string? field, HashSet<string>? allowedFields)
    {
        if (!SqlIdentifier.IsValidName(field)) return false;
        if (allowedFields == null) return true;
        return allowedFields.Contains(field, StringComparer.OrdinalIgnoreCase);
    }

    private static string ResolveAlias(ChartSpecMeasure m, List<string> used)
    {
        var cand = !string.IsNullOrWhiteSpace(m.Alias) && SqlIdentifier.IsValidName(m.Alias)
            ? m.Alias!
            : m.Field == "*" ? "count" : m.Field;
        var final = cand;
        var i = 2;
        while (used.Contains(final, StringComparer.OrdinalIgnoreCase))
            final = $"{cand}{i++}";
        return final;
    }

    private static string MeasureAlias(ChartSpecMeasure m)
    {
        return !string.IsNullOrWhiteSpace(m.Alias) && SqlIdentifier.IsValidName(m.Alias)
            ? m.Alias!
            : m.Field == "*" ? "count" : m.Field;
    }

    private static string MeasureAliasOrFirst(ChartSpecV2 spec)
        => spec.Measures.Count > 0 ? MeasureAlias(spec.Measures[0]) : "数值";

    private static int ResolveSortOrdinal(string? sortField, string dimField, List<string> measureAliases, int seriesOffset)
    {
        if (string.IsNullOrWhiteSpace(sortField) || sortField == "measure")
            return 1 + measureAliases.Count + (seriesOffset - 1); // 第一个度量列
        if (sortField == "dimension") return 1;
        // 度量别名或字段名匹配
        for (int i = 0; i < measureAliases.Count; i++)
            if (string.Equals(measureAliases[i], sortField, StringComparison.OrdinalIgnoreCase))
                return 1 + measureAliases.Count + (seriesOffset - 1) + i;
        if (string.Equals(sortField, dimField, StringComparison.OrdinalIgnoreCase))
            return 1;
        return 1 + measureAliases.Count + (seriesOffset - 1); // 缺省按第一个度量
    }

    /// <summary>把筛选参数值解析为日期（JsonElement 传入时多为字符串）</summary>
    private static DateTime? AsDateTime(object? value)
    {
        if (value == null) return null;
        if (value is DateTime dt) return dt;
        return DateTime.TryParse(value.ToString(), out var d) ? d : null;
    }

    /// <summary>从单个筛选条件提取日期区间；无法解析为区间时返回 null（按普通筛选处理）</summary>
    private static DateRangeInfo? ExtractDateRange(ChartFilterSpec f)
    {
        var op = (f.Operator ?? "").Trim().ToLowerInvariant();
        var range = new DateRangeInfo { DateField = f.Field };

        if (op == "between" && f.Value is System.Text.Json.JsonElement je && je.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            var arr = je.EnumerateArray().ToList();
            if (arr.Count >= 2
                && DateTime.TryParse(arr[0].GetString(), out var s)
                && DateTime.TryParse(arr[1].GetString(), out var e))
            {
                range.StartValue = s;
                range.EndValue = e;
                return range;
            }
            return null;
        }
        if (op is ">=" or ">")
        {
            if (DateTime.TryParse(f.Value?.ToString(), out var s))
            {
                range.StartValue = s;
                return range;
            }
            return null;
        }
        if (op is "<=" or "<")
        {
            if (DateTime.TryParse(f.Value?.ToString(), out var e))
            {
                range.EndValue = e;
                return range;
            }
        }
        return null;
    }

    private static decimal? ToDecimal(object? value)
    {
        if (value == null || value == DBNull.Value) return null;
        if (value is decimal d) return d;
        if (value is double db) return (decimal)db;
        if (value is float f) return (decimal)f;
        if (value is int i) return i;
        if (value is long l) return l;
        if (decimal.TryParse(value.ToString(), out var parsed)) return parsed;
        return null;
    }
}

/// <summary>查询引擎返回的行列结构（含同环比）</summary>
public class ChartQueryResultV2
{
    public List<string> Categories { get; set; } = new();
    public List<SeriesDataV2> Series { get; set; } = new();
    public List<Dictionary<string, object?>> RawData { get; set; } = new();
    public List<SeriesDataV2>? YoySeries { get; set; }
    public List<SeriesDataV2>? MomSeries { get; set; }
    public KpiCompareResult? Kpi { get; set; }
    public bool Truncated { get; set; }
}

public class SeriesDataV2
{
    public string Name { get; set; } = string.Empty;
    public List<object?> Data { get; set; } = new();
}
