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

    /// <summary>
    /// 不带系列的 TOP N：「其他」的另一种算法——名单之外的全部类别合成一行（不分系列、不排序）。
    /// 只给同环比的平移查询用：上期的「其他」要按「本期的名单」算；<see cref="OtherSql"/> 取的是「第 N 名之后」的行，
    /// 平移到上期就成了上期自己的前 N 之外，和图上画的本期名单对不上。没有则 null。
    /// </summary>
    public string? OtherTotalSql { get; set; }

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

    /// <summary>真正进了 WHERE 的行级数据权限约束条数（供 ChartRowPermission.IsEnforced 兜底核对）</summary>
    public int RowPermissionFilters { get; set; }

    /// <summary>排序输出列序号（1 起，0=未排序）</summary>
    public int SortOrdinal { get; set; }

    /// <summary>排序方向</summary>
    public string SortDir { get; set; } = "DESC";

    /// <summary>TopN 生效行数</summary>
    public int TopNRows { get; set; }

    /// <summary>
    /// 带系列维度的 TOP N：按「类别」取前 N 个——每个类别的全部系列都保留，而不是把 类别×系列 的组合行硬截断
    /// （那样一个类别可能只剩部分系列）。这时 <see cref="MainSql"/> 和 <see cref="OtherSql"/> 只是模板，
    /// 要等 <see cref="TopCategoriesSql"/> 查出名单、补上「只取这些类别」的条件以后才能执行（见 ChartRowLoader）。
    /// </summary>
    public bool TopNByCategory { get; set; }

    /// <summary>带系列的 TOP N：按类别合计排出来的前 N 个类别（一行一个类别；TopNByCategory 时才有）</summary>
    public string? TopCategoriesSql { get; set; }

    /// <summary><see cref="FilteredSql"/> 里有没有 WHERE 条件（往后面追加条件时要知道该接 WHERE 还是 AND）</summary>
    public bool FilteredHasWhere { get; set; }

    // ---------- 表格（图表类型 table）：多维查询与补充重算所需的信息 ----------

    /// <summary>进入查询的行维度（已过白名单；表格最多 3 个，其余图表 1 个）</summary>
    public List<ChartSpecDimension> TableDims { get; set; } = new();

    /// <summary>行维度的查询表达式（与 TableDims 一一对应）</summary>
    public List<string> DimExprs { get; set; } = new();

    /// <summary>系列维度（交叉表格的列维度）的输出列名；无则 null</summary>
    public string? SeriesField { get; set; }

    /// <summary>系列维度的查询表达式；无则 null</summary>
    public string? SeriesExpr { get; set; }

    /// <summary>进入查询的度量（被跳过的不在其中；全部失效时是补上的"记录数"）</summary>
    public List<ChartSpecMeasure> TableMeasures { get; set; } = new();

    /// <summary>度量的输出别名（已去重，与 TableMeasures 一一对应）</summary>
    public List<string> MeasureAliases { get; set; } = new();

    /// <summary>度量的 SELECT 片段（AGG AS 别名，与 MeasureAliases 一一对应）</summary>
    public List<string> MeasureParts { get; set; } = new();

    /// <summary>带 WHERE 的内层查询（SELECT * FROM (数据集) AS t WHERE …）：表格的重算查询复用同一份筛选（含行级权限）</summary>
    public string FilteredSql { get; set; } = string.Empty;

    /// <summary>WHERE 参数的快照：主查询执行后参数值可能被同环比平移改写，补充查询必须用原始值</summary>
    public List<BusinessSqlParam> ParamSnapshot { get; set; } = new();

    /// <summary>表格的补充查询（小计 / 行合计 / 合计的重算；只在含非可加度量且未启用 TOP N 时生成）</summary>
    public List<ChartTableQuery> TableQueries { get; set; } = new();
}

/// <summary>表格的补充重算查询</summary>
public class ChartTableQuery
{
    /// <summary>subtotal 分组小计（Level = 分组深度）/ rowtotal 交叉表行合计 / total 合计 / columntotal 交叉表各列合计 / overflow 交叉表"其他"列</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>subtotal：分组深度（按前 Level 个行维度分组）；rowtotal / overflow：行维度个数；其余 0</summary>
    public int Level { get; set; }

    public string Sql { get; set; } = string.Empty;

    public List<BusinessSqlParam> Parameters { get; set; } = new();

    public ChartTableQuery(string kind, int level, string sql, List<BusinessSqlParam> parameters)
    {
        Kind = kind;
        Level = level;
        Sql = sql;
        Parameters = parameters;
    }
}

/// <summary>日期范围（来自外部筛选的 between / >=+< 组合）</summary>
public class DateRangeInfo
{
    public string DateField { get; set; } = string.Empty;

    /// <summary>起始/结束参数名（主查询 Parameters 中对应项）</summary>
    public string? StartParam { get; set; }
    public string? EndParam { get; set; }

    public DateTime? StartValue { get; set; }
    public DateTime? EndValue { get; set; }

    /// <summary>
    /// EndValue 是不是"排他"边界（true = 来自「&lt; 结束日次日」的条件，区间含 EndValue 前一天全天；
    /// false = 来自 BETWEEN 的"含结束日"写法）。同环比的平移与环比步长按它区分，KPI 对比区间统一按含结束日全天算。
    /// </summary>
    public bool EndExclusive { get; set; }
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
    /// <summary>表格类型支持的行维度上限（其余图表 1 个）</summary>
    public const int MaxTableDims = 3;
    /// <summary>交叉表格列维度（系列维度）取值上限</summary>
    public const int MaxPivotColumns = 60;
    /// <summary>TOP N 合并出来的那一类叫「其他」；也是交叉表里溢出列的名字</summary>
    public const string OtherLabel = "其他";
    private const string TotalLabel = "合计";

    private static readonly HashSet<string> AllowedAggs = new(StringComparer.OrdinalIgnoreCase)
        { "sum", "count", "count_distinct", "avg", "max", "min" };

    /// <summary>图表类型是否为表格（表格走多维查询）</summary>
    public static bool IsTableType(string? chartType)
        => string.Equals(chartType, "table", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 生成查询计划。
    /// </summary>
    /// <param name="spec">图表定义 v2</param>
    /// <param name="baseSql">数据集 SQL</param>
    /// <param name="dbType">方言：postgres/sqlserver/mysql</param>
    /// <param name="externalFilters">外部筛选（面板筛选器/URL 参数等）</param>
    /// <param name="allowedFields">数据集输出列白名单（字段名+别名）</param>
    /// <param name="chartType">图表类型；table 时行维度放开到 3 个并生成表格的补充查询</param>
    public static ChartQueryPlan BuildPlan(
        ChartSpecV2 spec, string baseSql, string dbType,
        List<ChartFilterSpec>? externalFilters, HashSet<string>? allowedFields,
        long? userId = null, long? chartId = null, long datasourceId = 0, string? chartType = null)
    {
        var plan = new ChartQueryPlan();
        var dialect = BusinessDbConnectionFactory.NormalizeType(dbType);
        var parameters = new List<BusinessSqlParam>();
        var paramIndex = 0;

        // ---------- 维度 ----------
        // 只看前 maxDims 个位置上的维度（位置靠后的不顶替失效的）：其余图表 1 个，表格 1-3 个
        var tableMode = IsTableType(chartType);
        var maxDims = tableMode ? MaxTableDims : 1;
        var dims = new List<ChartSpecDimension>();
        for (var i = 0; i < spec.Dimensions.Count; i++)
        {
            if (i >= maxDims)
            {
                plan.Skipped.Add(tableMode
                    ? $"表格最多支持 {MaxTableDims} 个行维度，多余的 {spec.Dimensions.Count - maxDims} 个维度已忽略"
                    : $"当前仅支持 1 个行维度，多余的 {spec.Dimensions.Count - 1} 个维度已忽略");
                break;
            }
            var d = spec.Dimensions[i];
            if (!IsAcceptableField(d.Field, allowedFields))
            {
                plan.Skipped.Add($"维度 \"{d.Field}\" 不在数据集字段白名单中，已忽略");
                continue;
            }
            dims.Add(d);
        }
        var dim = dims.FirstOrDefault();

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

        // ---------- 度量 ----------
        // 先收集普通度量的聚合片段（公式度量引用它们的聚合 SQL），再展开公式度量
        var measureParts = new List<string>();   // SQL 片段
        var measureAliases = new List<string>(); // 输出别名（合法标识符）
        var measureDefs = new List<ChartSpecMeasure>(); // 与 measureAliases 一一对应的度量定义
        var formulaMeasures = new List<ChartSpecMeasure>();
        foreach (var m in spec.Measures)
        {
            var isFormula = string.Equals(m.Agg, "formula", StringComparison.OrdinalIgnoreCase);
            if (isFormula && string.IsNullOrWhiteSpace(m.Formula))
            {
                plan.Skipped.Add($"计算度量 \"{m.Alias ?? m.Field}\" 没有公式，已跳过");
                continue;
            }
            if (isFormula)
            {
                formulaMeasures.Add(m);
                continue;
            }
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
            measureDefs.Add(m);
            measureParts.Add(BuildAggSql(m, alias));
        }

        // 公式度量（阶段7 聚合级计算度量）：引用其他度量的别名（写法 [[别名]]），展开成对应聚合 SQL；
        // 始终按当前粒度重新聚合（不是对聚合结果再求和）。函数白名单外的标识符拒绝。
        foreach (var m in formulaMeasures)
        {
            var expanded = ExpandFormula(m.Formula!, measureAliases, measureParts, spec.Measures, out var error);
            if (error != null)
            {
                plan.Skipped.Add($"计算度量 \"{m.Alias ?? m.Field}\"：{error}");
                continue;
            }
            var alias = ResolveAlias(m, measureAliases);
            measureAliases.Add(alias);
            measureDefs.Add(m);
            measureParts.Add($"{expanded} AS {alias}");
        }

        if (dim != null && measureParts.Count == 0)
        {
            // 维度可用但度量全部被跳过（如字段已从数据集中删除）：退化为按维度计数。
            // 否则会生成"只选一列却按第 2 列排序"的非法 SQL（ORDER BY: ordinal exceeds number of items in select list）
            var fallback = new ChartSpecMeasure { Field = "*", Alias = "记录数", Agg = "count" };
            var fallbackAlias = ResolveAlias(fallback, measureAliases);
            measureAliases.Add(fallbackAlias);
            measureDefs.Add(fallback);
            measureParts.Add(BuildAggSql(fallback, fallbackAlias));
            plan.Skipped.Add("没有可用的度量，已退化为按维度计数（COUNT(*)）");
        }

        // 表格模型要按"实际进了查询的维度和度量"来建（被跳过的不占位置）
        plan.TableDims = dims;
        plan.TableMeasures = measureDefs;
        plan.MeasureAliases = measureAliases;
        plan.MeasureParts = measureParts;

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
        // KPI（无维度）对比 SQL 的外层 WHERE：与主查询的 WHERE 相同，但不含"作为本期区间依据"的时间条件——
        // 否则上期/去年同期会被外层条件夹回本期，三个区间全变成同一个数。
        // 时间参数（主查询）照常带期间筛选，KPI 的本期值和图上数值一致（不再返回全量）。
        var compareWhereParts = new List<string>();
        var compareWhereParams = new List<BusinessSqlParam>();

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
                // KPI 场景：提取区间值；同时把条件带进主查询的 WHERE（图上数值与同环比的本期一致，导出不再是全量），
                // 但不进对比 SQL 的外层 WHERE（见 compareWhereParts 的注释）
                var r = ExtractDateRange(f);
                if (r != null)
                {
                    dateRange ??= new DateRangeInfo { DateField = compareDateField };
                    dateRange.StartValue ??= r.StartValue;
                    dateRange.EndValue ??= r.EndValue;
                    dateRange.EndExclusive |= r.EndExclusive;
                    if (ChartSqlBuilder.TryBuildCondition(f, allowedFields, parameters, ref paramIndex, out var kpiCond, out _))
                    {
                        whereParts.Add(kpiCond!);
                        if (f.IsRowPermission) plan.RowPermissionFilters++;
                    }
                    continue;
                }
                // 无法解析为区间的日期条件按普通筛选处理
            }

            var indexBefore = paramIndex;
            if (ChartSqlBuilder.TryBuildCondition(f, allowedFields, parameters, ref paramIndex, out var cond, out var skip))
            {
                whereParts.Add(cond!);
                compareWhereParts.Add(cond!);
                foreach (var p in parameters.Skip(indexBefore))
                    compareWhereParams.Add(new BusinessSqlParam(p.Name, p.Value));
                if (f.IsRowPermission) plan.RowPermissionFilters++;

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
        plan.FilteredSql = inner;
        plan.FilteredHasWhere = whereParts.Count > 0;
        plan.ParamSnapshot = parameters.Select(p => new BusinessSqlParam(p.Name, p.Value)).ToList();
        plan.SeriesField = seriesDim?.Field;
        plan.SeriesExpr = seriesDim == null ? null : DateGrainExpr(seriesDim.Field, seriesDim.Granularity, dialect);

        if (dim == null && measureParts.Count == 0)
        {
            // 没有可用维度与度量：对基础 SQL 限行返回。
            // 有筛选时（包括数据权限的行级约束）必须先套上条件再限行，不能因为图表退化就绕过过滤；没有筛选时与旧行为一致
            plan.MainSql = whereParts.Count > 0
                ? BusinessSqlLimiter.Apply(inner, dbType, 1000, BusinessRowLimitMode.Append)
                : BusinessSqlLimiter.Apply(baseSql, dbType, 1000, BusinessRowLimitMode.Append);
            plan.Parameters = parameters;
            plan.Skipped.Add("无可用维度/度量，已退化为基础数据预览");
            return plan;
        }

        if (dim == null)
        {
            // 无维度：整表聚合（一条 SQL 出全部度量）
            plan.MainSql = $"SELECT {string.Join(", ", measureParts)} FROM ({inner}) AS t";
            plan.Parameters = parameters;
            BuildKpiCompareIfNeeded(spec, baseSql, dbType, allowedFields, plan, compareWhereParts, compareWhereParams);
            return plan;
        }

        // 行维度各占一列（表格 1-3 个，其余图表 1 个），其后是系列列、度量列
        var dimExprs = new List<string>();
        foreach (var d in dims)
            dimExprs.Add(DateGrainExpr(d.Field, d.Granularity, dialect));
        plan.DimExprs = dimExprs;

        var selectParts = new List<string>();
        var groupParts = new List<string>();
        for (var i = 0; i < dims.Count; i++)
        {
            selectParts.Add($"{dimExprs[i]} AS {dims[i].Field}");
            groupParts.Add(dimExprs[i]);
        }

        if (seriesDim != null)
        {
            var seriesExpr = plan.SeriesExpr!;
            selectParts.Add($"{seriesExpr} AS {seriesDim.Field}");
            groupParts.Add(seriesExpr);
            plan.HasSeriesSplit = true;
        }

        selectParts.AddRange(measureParts);

        var innerWithGroup =
            $"SELECT {string.Join(", ", selectParts)} FROM ({inner}) AS t" +
            (groupParts.Count > 0 ? $" GROUP BY {string.Join(", ", groupParts)}" : "");

        // ---------- 排序 + TOP N ----------
        // 缺省排序：日期粒度维度按时间升序（趋势图），其余按第一个度量降序（排名/对比）
        var sort = spec.Sort;
        var explicitField = !string.IsNullOrWhiteSpace(sort?.Field);
        // 用户选的方向（没选就是降序）
        var sortDir = SqlIdentifier.SanitizeOrderDirection(sort?.Dir) ?? "DESC";
        var dir = sortDir;
        var leadColumns = dims.Count + (seriesDim != null ? 1 : 0);
        var ordinal = ResolveSortOrdinal(sort?.Field, dims.Select(d => d.Field), measureAliases, leadColumns);
        if (!explicitField && HasGrain(dim))
        {
            ordinal = 1;
            dir = "ASC";
        }
        plan.SortOrdinal = ordinal;
        plan.SortDir = dir;

        var orderBy = BuildOrderBy(ordinal, dir, seriesDim != null, dims.Count);
        var orderedInner = ordinal > 0
            ? $"{innerWithGroup} {orderBy}"
            : innerWithGroup;

        var topN = spec.TopN;
        // 打开了 TOP N、第一个维度带日期粒度、又没有指定排序依据：挑哪几个时间点按数值算——
        // 第一个度量（带系列的是各系列相加的合计）按用户选的方向排，取前 N 个；挑出来以后仍然按时间先后显示。
        // 不这么定的话，取到的是时间上最早的 N 个时间点，和「TOP」的本意对不上。
        // 指定了排序依据（比如按维度排）就听排序依据的。
        var topByMeasure = topN is { Enabled: true } && !explicitField && HasGrain(dim);
        if (topN is { Enabled: true } && seriesDim != null)
        {
            // 带系列维度的 TOP N：按「类别」取前 N 个，每个类别的全部系列都保留（见 ChartQueryPlan.TopNByCategory）。
            // 分三步查，由 ChartRowLoader 执行：① 类别合计排名取前 N 个类别；② 主查询只取名单内的类别（类别 × 系列）；
            // ③ 勾了「其他」时，名单之外的全部类别按系列合计。不用 CTE 和 IN 子查询：MySQL 5.7、Doris 都能跑，
            // 同环比的平移查询也能沿用本期的名单（只平移日期参数），上下两期才对得上。
            var n = Math.Clamp(topN.Count <= 0 ? 10 : topN.Count, 1, 100);
            plan.TopNRows = n;
            plan.TopNByCategory = true;

            // 类别合计：不带系列分组，所以排序依据的度量是在类别内跨系列求和（平均这类非可加度量则是重新聚合）。
            // 列里没有系列列，排序列的序号要按「维度之后就是度量」重新算；方向与主查询一致（上面已经定好）。
            // 日期粒度的维度是例外：主查询按时间先后排，挑前 N 个按数值（方向用用户选的）
            var categoryOrdinal = ResolveSortOrdinal(sort?.Field, dims.Select(d => d.Field), measureAliases, dims.Count);
            var categoryDir = topByMeasure ? sortDir : dir;
            var categoryOrderBy = BuildOrderBy(categoryOrdinal, categoryDir, false, dims.Count);
            var categoryGrouped =
                $"SELECT {string.Join(", ", selectParts.Take(dims.Count))}, {string.Join(", ", measureParts)} FROM ({inner}) AS t" +
                $" GROUP BY {string.Join(", ", groupParts.Take(dims.Count))}";
            plan.TopCategoriesSql = dialect switch
            {
                "sqlserver" => $"SELECT TOP {n} * FROM ({categoryGrouped}) __gw {categoryOrderBy}",
                // 排序带着 LIMIT：Doris 会丢弃派生表里不带 LIMIT 的排序
                _ => $"{categoryGrouped} {categoryOrderBy} LIMIT {n}"
            };

            // 主查询和「其他」查询先留成模板（内层是 plan.FilteredSql 原文），名单出来后由 ApplyCategoryFilter 补条件
            plan.MainSql = $"{innerWithGroup} {orderBy}";
            if (topN.ShowOther)
            {
                plan.OtherSql =
                    $"SELECT '{OtherLabel}' AS {dims[0].Field}, {plan.SeriesExpr} AS {seriesDim!.Field}, {string.Join(", ", measureParts)}" +
                    $" FROM ({inner}) AS t GROUP BY {plan.SeriesExpr}";
                plan.OtherParameters = parameters.ToList();
            }
        }
        else if (topN is { Enabled: true })
        {
            var n = Math.Clamp(topN.Count <= 0 ? 10 : topN.Count, 1, 100);
            plan.TopNRows = n;
            // 挑前 N 个用的排序：平时就是显示的排序；日期粒度按数值挑，挑完由取回后的排序（SortRows）再按时间先后排
            var topOrderBy = topByMeasure
                ? BuildOrderBy(ResolveSortOrdinal(null, dims.Select(d => d.Field), measureAliases, dims.Count), sortDir, false, dims.Count)
                : orderBy;
            var topOrderedInner = $"{innerWithGroup} {topOrderBy}";
            plan.MainSql = dialect switch
            {
                "sqlserver" => $"SELECT TOP {n} * FROM ({innerWithGroup}) __gw {topOrderBy}",
                _ => $"{topOrderedInner} LIMIT {n}"
            };

            // "其他"合并：仅无系列拆分且 ShowOther 时生成
            if (!plan.HasSeriesSplit && topN.ShowOther)
            {
                // 和取前 N 的那条用同一个排序（连并列时的次序也一样）：边界上数值相同的行才不会两边都算、或者两边都不算
                var otherInner = dialect switch
                {
                    "sqlserver" => $"SELECT * FROM ({innerWithGroup}) __gw {topOrderBy} OFFSET {n} ROWS",
                    "postgres" => $"{topOrderedInner} OFFSET {n}",
                    // 取 TOP N 之后的全部行：偏移量后的行数上限取网关硬上限。
                    // 不能写 ulong.MaxValue（MySQL 官方写法），Doris 等按有符号整数解析会直接语法报错
                    _ => $"{topOrderedInner} LIMIT {n}, {BusinessQueryRequest.HardMaxRows}"
                };
                // 剩余行折叠为一行"其他"：度量在剩余行上重新 SUM
                var otherSelect = new List<string> { $"'{OtherLabel}' AS {dim.Field}" };
                foreach (var alias in measureAliases)
                    otherSelect.Add($"SUM({alias}) AS {alias}");

                plan.OtherSql = $"SELECT {string.Join(", ", otherSelect)} FROM ({otherInner}) AS t";
                plan.OtherParameters = parameters.ToList();
                plan.NeedOtherWhenFull = true;
                // 同环比的平移查询算上期的「其他」时用这一条：不带「第 N 名之后」，名单由取数入口按本期的名单补上（见 ChartRowLoader）
                plan.OtherTotalSql = $"SELECT {string.Join(", ", otherSelect)} FROM ({innerWithGroup}) AS t";
            }
        }
        else
        {
            plan.MainSql = orderedInner;
        }

        // ---------- 表格：小计 / 行合计 / 合计的重算查询 ----------
        // 求和、计数可以直接把下级相加；平均、去重计数、最大最小、公式度量必须回到库里按分组级别重新聚合
        if (tableMode)
            BuildTableQueries(spec, dims, seriesDim, inner, plan);

        plan.Parameters = parameters;
        return plan;
    }

    /// <summary>
    /// 生成表格在计划阶段就能确定的补充查询：分组小计（按前 Level 个行维度）、交叉表的行合计（按全部行维度）、合计。
    /// 只在含非可加度量时生成——求和、计数可以直接把下级相加；平均、去重计数、最大最小、公式度量必须回到库里按分组级别重新聚合。
    /// 不带系列的 TOP N 截断后小计没有意义，不生成；带系列的 TOP N 是「前 N 个类别 + 其他」，数据是全的，
    /// 照常生成，执行时由 ChartTableRunner 给小计、行合计带上「只取名单内的类别」的条件（合计是全部数据的）。
    /// </summary>
    /// <param name="plan">查询计划（这里要看它是不是按类别取前 N）</param>
    private static void BuildTableQueries(
        ChartSpecV2 spec, List<ChartSpecDimension> dims, ChartSpecDimension? seriesDim,
        string inner, ChartQueryPlan plan)
    {
        if (spec.TopN is { Enabled: true } && !plan.TopNByCategory) return;
        if (plan.TableMeasures.All(IsAdditiveMeasure)) return;

        var cfg = spec.Table ?? new ChartSpecTable();
        var mode = ChartSpecTable.NormalizeMode(cfg.Mode);
        var isPivot = mode == "pivot" && seriesDim != null;
        string DimSelect(int count) => string.Join(", ", dims.Take(count).Select((d, i) => $"{plan.DimExprs[i]} AS {d.Field}"));
        string DimGroup(int count) => string.Join(", ", plan.DimExprs.Take(count));
        var measures = string.Join(", ", plan.MeasureParts);

        if (mode == "group" && cfg.ShowSubtotal && dims.Count >= 2)
        {
            // 带系列维度时最后一个行维度下面还有一层系列行，它也是一级分组，也要小计；不带系列时它下面直接是数据行，不用
            var lastLevel = seriesDim != null ? dims.Count : dims.Count - 1;
            for (var level = 1; level <= lastLevel; level++)
                plan.TableQueries.Add(new ChartTableQuery("subtotal", level,
                    $"SELECT {DimSelect(level)}, {measures} FROM ({inner}) AS t GROUP BY {DimGroup(level)}",
                    plan.ParamSnapshot));
        }
        if (isPivot && cfg.ShowRowTotal)
            plan.TableQueries.Add(new ChartTableQuery("rowtotal", dims.Count,
                $"SELECT {DimSelect(dims.Count)}, {measures} FROM ({inner}) AS t GROUP BY {DimGroup(dims.Count)}",
                plan.ParamSnapshot));
        // 带系列的 TOP N：「其他」这一组（分组表的小计）或这一行（交叉表的行合计）是名单之外的全部数据重新聚合，
        // 上面的查询算不到它。执行时由 ChartTableRunner 把「只取名单内的类别」的条件取反
        if (plan.TopNByCategory && plan.OtherSql != null && ((mode == "group" && cfg.ShowSubtotal) || (isPivot && cfg.ShowRowTotal)))
            plan.TableQueries.Add(new ChartTableQuery("other", 1,
                $"SELECT '{OtherLabel}' AS {dims[0].Field}, {measures} FROM ({inner}) AS t",
                plan.ParamSnapshot));
        if (cfg.ShowTotal)
            plan.TableQueries.Add(new ChartTableQuery("total", 0,
                $"SELECT {measures} FROM ({inner}) AS t",
                plan.ParamSnapshot));
    }

    /// <summary>
    /// 交叉表的列维度取值超过上限时，其余取值并成"其他"列。可加度量在内存里相加即可；
    /// 含非可加度量时要回到库里重算：按行维度 + "是否在保留的取值里"分组，各列的合计同理。
    /// </summary>
    /// <param name="keptSeries">保留下来的列维度取值（原始值，按出现顺序）</param>
    public static List<ChartTableQuery> BuildPivotTableQueries(ChartQueryPlan plan, IReadOnlyList<object> keptSeries)
    {
        var result = new List<ChartTableQuery>();
        if (plan.SeriesExpr == null || keptSeries.Count == 0) return result;

        var parameters = new List<BusinessSqlParam>(plan.ParamSnapshot);
        var names = new List<string>();
        for (var i = 0; i < keptSeries.Count; i++)
        {
            var name = $"@ov{i}";
            parameters.Add(new BusinessSqlParam(name, keptSeries[i]));
            names.Add(name);
        }
        // 比较的是列的原始值：取值可能来自带粒度的表达式（已是字符串），也可能是原始列（数字、日期）
        var expr = plan.SeriesExpr;
        var bucket = $"CASE WHEN {expr} IN ({string.Join(", ", names)}) THEN {expr} ELSE '{OtherLabel}' END";
        var dims = plan.TableDims;
        string DimSelect() => string.Join(", ", dims.Select((d, i) => $"{plan.DimExprs[i]} AS {d.Field}"));
        string DimGroup() => string.Join(", ", plan.DimExprs);
        var measures = string.Join(", ", plan.MeasureParts);

        result.Add(new ChartTableQuery("overflow", dims.Count,
            $"SELECT {DimSelect()}, {bucket} AS {plan.SeriesField}, {measures} FROM ({plan.FilteredSql}) AS t GROUP BY {DimGroup()}, {bucket}",
            parameters));
        result.Add(new ChartTableQuery("columntotal", 0,
            $"SELECT {bucket} AS {plan.SeriesField}, {measures} FROM ({plan.FilteredSql}) AS t GROUP BY {bucket}",
            parameters.ToList()));
        return result;
    }

    /// <summary>度量能否通过把下级分组的值相加得到小计/合计（求和、计数可以；平均、去重、最大最小、公式不行）</summary>
    public static bool IsAdditiveMeasure(ChartSpecMeasure m)
    {
        var agg = (m.Agg ?? "sum").Trim().ToLowerInvariant();
        return agg is "sum" or "count";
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
        var result = new ChartQueryResultV2();
        var dim = spec.Dimensions.FirstOrDefault();
        var seriesDim = spec.SeriesDimension;
        var dialect = BusinessDbConnectionFactory.NormalizeType(dbType);

        if (dim == null)
        {
            // 无维度（KPI / 仪表盘）：整表聚合成一行，每个度量一条只有一个数据点的系列
            var total = rows.FirstOrDefault() ?? new Dictionary<string, object?>();
            result.RawData = rows;
            result.Categories.Add(TotalLabel);
            foreach (var m in spec.Measures)
            {
                var alias = MeasureAlias(m);
                result.Series.Add(new SeriesDataV2
                {
                    Name = alias,
                    Data = new List<object?> { total.TryGetValue(alias, out var v) ? v : null }
                });
            }
            return result;
        }

        // 排序兜底：派生表里的 ORDER BY 并非所有数据库都保证生效（Doris 会丢弃无 LIMIT 子查询里的排序），
        // 取回后按图表定义的排序规则再排一次，保证输出顺序稳定
        rows = SortRows(spec, rows, dim, seriesDim);
        result.RawData = rows;

        // 按类别取前 N 时，维度值为空的类别是一个正经类别（参与排名、可能进「其他」），显示成「(空)」而不是一片空白
        var labelNull = IsTopNByCategory(spec);
        string DimVal(Dictionary<string, object?> r) =>
            r.TryGetValue(dim.Field, out var v) ? v?.ToString() ?? string.Empty : string.Empty;
        string DimLabel(string v) => v.Length == 0 && labelNull ? NullLabel : v;

        if (seriesDim == null)
        {
            // 常规：每行一个类别，每度量一条系列
            result.Categories = rows.Select(r => DimLabel(DimVal(r))).ToList();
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
            // 系列拆分：每 seriesDim 值一条系列；超过 MaxSeries 的取值合并成一条"其他(n+)"
            var categories = new List<string>();
            // 与 categories 一一对应的原始取值：空的类别显示成「(空)」，查值时还得用它原来的名字（空串）
            var rawCats = new List<string>();
            var seenCats = new HashSet<string>(StringComparer.Ordinal);
            var seriesValues = new List<string>();
            var seenSeries = new HashSet<string>(StringComparer.Ordinal);
            var cell = new Dictionary<string, object?>(); // "cat\u0001series" -> 度量值
            var measureAlias = MeasureAlias(spec.Measures.FirstOrDefault() ?? new ChartSpecMeasure());
            string SeriesVal(Dictionary<string, object?> r)
                => r.TryGetValue(seriesDim.Field, out var svv) ? svv?.ToString() ?? "空" : "空";

            var overflow = 0;
            foreach (var r in rows)
            {
                var cat = DimVal(r);
                var sv = SeriesVal(r);
                // 没有名字的类别平时不列出来（点不出来、也没法当筛选值）；按类别取前 N 时它是「(空)」，要列出来
                if (seenCats.Add(cat) && (cat.Length > 0 || labelNull))
                {
                    categories.Add(DimLabel(cat));
                    rawCats.Add(cat);
                }
                if (seenSeries.Add(sv))
                {
                    if (seriesValues.Count < MaxSeries) seriesValues.Add(sv);
                    else overflow++;
                }
                cell[$"{cat}\u0001{sv}"] = r.TryGetValue(measureAlias, out var v) ? v : null;
            }
            if (overflow > 0) seriesValues.Add($"{OtherLabel}({overflow}+)");

            result.Categories = categories;
            foreach (var sv in seriesValues)
            {
                var data = new List<object?>(categories.Count);
                for (var i = 0; i < categories.Count; i++)
                {
                    var cat = rawCats[i];
                    if (sv.StartsWith(OtherLabel) && sv.Contains('+'))
                    {
                        // 合并溢出系列：取所有未单独列出的系列值在当前类别上的合计
                        var known = new HashSet<string>(seriesValues.Where(x => !(x.StartsWith(OtherLabel) && x.Contains('+'))), StringComparer.Ordinal);
                        var overflowSum = rows
                            .Where(r => !known.Contains(SeriesVal(r)))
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
            // 每行一个类别：对比系列的下标与 categories（也就是行）一一对应，按「类别名」到平移区间的行里找同名的，缺失补 null。
            // 表格有多个行维度时，一行是一个「维度值的组合」，整个组合都相同才是同一个类别——只按第一个维度找的话，
            // 上期同一个科室的男、女两行就重名了（以前在这里报「已添加了相同的键」，整张表查不出来）。
            // 按类别取前 N 时空的类别显示成「(空)」，对齐时也用这个名字去找
            var nullLabel = IsTopNByCategory(spec) ? NullLabel : null;
            var dimFields = spec.Dimensions.Select(d => d.Field).ToList();
            string Part(Dictionary<string, object?> r, string field)
            {
                var k = Val(r, field);
                return k.Length == 0 && nullLabel != null ? NullLabel : k;
            }
            string Cat(Dictionary<string, object?> r) => string.Join("\u0001", dimFields.Select(f => Part(r, f)));
            var map = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var r in shiftedRows)
            {
                var key = Cat(r);
                if (!map.ContainsKey(key)) map[key] = r.TryGetValue(measureAlias, out var v) ? v : null;
            }
            var series = new SeriesDataV2
            {
                Name = $"{MeasureAliasOrFirst(spec)}（{(isYoy ? "同比" : "环比")}）",
                Data = result.RawData.Select(r => map.TryGetValue(Cat(r), out var v) ? v : null).ToList()
            };
            if (isYoy) result.YoySeries = new List<SeriesDataV2> { series };
            else result.MomSeries = new List<SeriesDataV2> { series };
        }
        else
        {
            // 系列拆分模式：汇总各系列值合计形成一条对比线
            // 按类别取前 N 时空的类别显示成「(空)」，对齐时也用这个名字去找
            var nullLabel = IsTopNByCategory(spec) ? NullLabel : null;
            string Cat(Dictionary<string, object?> r)
            {
                var k = Val(r, dimField);
                return k.Length == 0 && nullLabel != null ? nullLabel : k;
            }
            var byCat = shiftedRows
                .GroupBy(Cat)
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
        ChartQueryPlan plan, List<string> compareWhereParts, List<BusinessSqlParam> compareWhereParams)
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
        // 本期区间统一按"含结束日全天"算：EndExclusive=true 时 EndValue 已是排他边界（来自「< 结束日次日」），
        // 否则（旧 BETWEEN 写法）EndValue 是"含结束日"，排他边界再加一天——修掉"本期少算最后一天"的错。
        var endEx = plan.DateRange.EndExclusive
            ? plan.DateRange.EndValue.Value
            : plan.DateRange.EndValue.Value.AddDays(1);
        var span = endEx - start;
        var pi = compareWhereParams.Count;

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

        // 外层 WHERE 只带非时间的筛选（如科室）；本期的时间条件只作三区间的切分依据——
        // 不带进去的话上期/去年同期会被夹回本期。本期区间 = [start, endEx)，上期 = 前移一个等长区间，去年同期 = 平移一年。
        var whereSql = compareWhereParts.Count > 0 ? $" WHERE {string.Join(" AND ", compareWhereParts)}" : string.Empty;
        plan.KpiCompareSql = $"SELECT {AggCase()} FROM ({baseSql.Trim().TrimEnd(';')}) AS t{whereSql}";
        plan.KpiCompareParameters = new List<BusinessSqlParam>(compareWhereParams)
        {
            new(cs, start), new(ce, endEx),
            new(ps, start - span), new(pe, endEx - span),
            new(ys, start.AddYears(-1)), new(ye, endEx.AddYears(-1))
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

    // ---------- 阶段7 计算度量 ----------

    /// <summary>公式里允许出现的词（函数与其余固定词）；度量引用用 [[别名]]，展开后不允许再出现其他裸词</summary>
    private static readonly HashSet<string> FormulaAllowedWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SUM", "COUNT", "COUNT_DISTINCT", "AVG", "MIN", "MAX",
        "NULLIF", "COALESCE", "CAST", "CASE", "WHEN", "THEN", "ELSE", "END", "AS"
    };

    /// <summary>
    /// 展开计算度量公式：[[度量别名]] → 对应度量的聚合 SQL；其余只允许白名单函数与运算符。
    /// 返回 error 非空时调用方必须跳过该度量（不能把未校验的表达式放进 SQL）。
    /// </summary>
    private static string? ExpandFormula(
        string formula, List<string> measureAliases, List<string> measureParts,
        List<ChartSpecMeasure> specMeasures, out string? error)
    {
        error = null;
        var text = formula?.Trim() ?? string.Empty;
        if (text.Length == 0) { error = "公式为空"; return null; }
        if (text.Contains(';') || text.Contains("--") || text.Contains("/*")) { error = "公式不能包含分号或注释"; return null; }

        // [[别名]] → 聚合 SQL（AS 之前的部分）。白名单校验先于展开：只看用户写的原文（展开后的聚合里本来就有真实列名）
        var cleaned = System.Text.RegularExpressions.Regex.Replace(text, @"\[\[[^\[\]]*\]\]", " ");
        var words = System.Text.RegularExpressions.Regex.Matches(cleaned, @"[A-Za-z_][A-Za-z0-9_]*");
        foreach (System.Text.RegularExpressions.Match w in words)
        {
            if (!FormulaAllowedWords.Contains(w.Value))
            {
                error = $"公式里出现了不允许的标识符 \"{w.Value}\"（只能引用度量 [[别名]] 与聚合函数）";
                return null;
            }
        }

        var result = text;
        var refs = System.Text.RegularExpressions.Regex.Matches(text, @"\[\[([^\[\]]+)\]\]");
        if (refs.Count == 0) { error = "公式里没有引用任何度量（用 [[度量别名]]）"; return null; }
        foreach (System.Text.RegularExpressions.Match r in refs)
        {
            var refName = r.Groups[1].Value.Trim();
            var idx = -1;
            for (var i = 0; i < measureAliases.Count; i++)
            {
                if (string.Equals(measureAliases[i], refName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(SpecAliasOf(specMeasures, measureAliases[i]), refName, StringComparison.OrdinalIgnoreCase))
                { idx = i; break; }
            }
            if (idx < 0) { error = $"引用了不存在的度量 \"[[{refName}]]\""; return null; }
            var part = measureParts[idx];
            var asIdx = part.LastIndexOf(" AS ", StringComparison.OrdinalIgnoreCase);
            var aggSql = asIdx > 0 ? part[..asIdx] : part;
            result = result.Replace(r.Value, $"({aggSql})");
        }
        return result;
    }

    /// <summary>度量在规格里的展示别名（用于公式引用匹配）</summary>
    private static string? SpecAliasOf(List<ChartSpecMeasure> specMeasures, string engineAlias)
        => specMeasures.FirstOrDefault(m => string.Equals(m.Alias, engineAlias, StringComparison.OrdinalIgnoreCase))?.Alias
           ?? engineAlias;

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

    /// <param name="dimFields">行维度的输出列名（按任意一个维度排序都落在第 1 列）</param>
    /// <param name="leadColumns">维度列与系列列的总数（其后是第 1 个度量）</param>
    private static int ResolveSortOrdinal(string? sortField, IEnumerable<string> dimFields, List<string> measureAliases, int leadColumns)
    {
        // 列序：维度(1..n)、[系列]、度量…；leadColumns = 度量之前有多少列
        var firstMeasure = 1 + leadColumns;
        if (string.IsNullOrWhiteSpace(sortField) || sortField == "measure")
            return firstMeasure; // 第一个度量列
        if (sortField == "dimension") return 1;
        // 度量别名或字段名匹配
        for (int i = 0; i < measureAliases.Count; i++)
            if (string.Equals(measureAliases[i], sortField, StringComparison.OrdinalIgnoreCase))
                return firstMeasure + i;
        if (dimFields.Any(f => string.Equals(f, sortField, StringComparison.OrdinalIgnoreCase)))
            return 1;
        return firstMeasure; // 缺省按第一个度量
    }

    /// <summary>
    /// ORDER BY 子句。只按度量排序时数值相同的类别没有确定的先后（数据库每次返回的并列顺序可能不同，
    /// TOP N 截断与"其他"合并都会跟着变），所以补上各维度列、系列列作为次序键，方向与主排序一致。
    /// </summary>
    private static string BuildOrderBy(int ordinal, string dir, bool hasSeries, int dimCount)
    {
        var parts = new List<string> { $"{ordinal} {dir}" };
        for (var col = 1; col <= dimCount; col++)
            if (col != ordinal) parts.Add($"{col} {dir}");
        var seriesCol = dimCount + 1;
        if (hasSeries && seriesCol != ordinal) parts.Add($"{seriesCol} {dir}");
        return "ORDER BY " + string.Join(", ", parts);
    }

    /// <summary>
    /// 维度是否带有效的日期粒度（年 / 季 / 月 / 周 / 日）。
    /// 带日期粒度时类别名里带着年份，两期的类别名永远对不上，同环比对不齐。
    /// </summary>
    public static bool HasGrain(ChartSpecDimension dim)
        => !string.IsNullOrWhiteSpace(dim.Granularity) && !string.Equals(dim.Granularity.Trim(), "none", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 取回后的结果排序，规则与 BuildPlan 一致：指定按维度 → 按维度值；指定度量 → 按该度量；
    /// 缺省 → 日期粒度维度按时间升序，其余按第一个度量降序。空值始终排在最后；
    /// 数值并列的类别按维度值排（方向同主排序），与 SQL 里的次序键一致，保证每次查询顺序相同。
    /// </summary>
    private static List<Dictionary<string, object?>> SortRows(
        ChartSpecV2 spec, List<Dictionary<string, object?>> rows, ChartSpecDimension dim, ChartSpecDimension? seriesDim)
    {
        if (rows.Count < 2) return rows;

        var sortField = spec.Sort?.Field?.Trim();
        var configured = !string.IsNullOrEmpty(sortField);
        var defaultAsc = !configured && HasGrain(dim);
        var byDim = defaultAsc
            || (configured && (sortField == "dimension" || string.Equals(sortField, dim.Field, StringComparison.OrdinalIgnoreCase)));

        string? measureAlias = null;
        if (!byDim)
        {
            var target = configured
                ? spec.Measures.FirstOrDefault(x => string.Equals(MeasureAlias(x), sortField, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(x.Field, sortField, StringComparison.OrdinalIgnoreCase))
                : null;
            measureAlias = MeasureAlias(target ?? spec.Measures.FirstOrDefault() ?? new ChartSpecMeasure());
        }

        var dir = defaultAsc ? "ASC" : (SqlIdentifier.SanitizeOrderDirection(spec.Sort?.Dir) ?? "DESC");
        var ascending = string.Equals(dir, "ASC", StringComparison.OrdinalIgnoreCase);

        string DimValue(Dictionary<string, object?> r, string field)
            => r.TryGetValue(field, out var v) ? v?.ToString() ?? string.Empty : string.Empty;
        decimal? MeasureValue(Dictionary<string, object?> r)
            => measureAlias != null && r.TryGetValue(measureAlias, out var v) ? ToDecimal(v) : null;

        // TOP N 合并出来的"其他"行不参与排序，固定在最后（它的合计通常最大，按数值排会跑到最前面）
        var otherRows = rows.Where(r => string.Equals(DimValue(r, dim.Field), OtherLabel, StringComparison.Ordinal)).ToList();
        if (otherRows.Count > 0) rows = rows.Where(r => !otherRows.Contains(r)).ToList();
        if (rows.Count < 2)
        {
            rows.AddRange(otherRows);
            return rows;
        }

        // 其余的行维度（表格最多 3 个）：第一个维度相同的行，再按后面几个维度定先后。
        // 不排的话下级的先后就是数据库返回的顺序，Doris 每次都可能不一样（2026-12-10 实测：同一份定义连查 4 次 4 种顺序）。
        // 只有一个行维度的图表这里是空的，排序与原来完全一样
        var restDimFields = spec.Dimensions.Skip(1).Select(d => d.Field).ToList();

        List<Dictionary<string, object?>> sorted;
        if (seriesDim == null)
        {
            // 一行一个类别
            if (byDim)
            {
                var byName = ascending
                    ? rows.OrderBy(r => DimValue(r, dim.Field), StringComparer.Ordinal)
                    : rows.OrderByDescending(r => DimValue(r, dim.Field), StringComparer.Ordinal);
                sorted = ThenRestDims(byName).ToList();
            }
            else
            {
                var nonNullFirst = rows.OrderBy(r => MeasureValue(r).HasValue ? 0 : 1);
                var byValue = ascending
                    ? nonNullFirst.ThenBy(r => MeasureValue(r)).ThenBy(r => DimValue(r, dim.Field), StringComparer.Ordinal)
                    : nonNullFirst.ThenByDescending(r => MeasureValue(r)).ThenByDescending(r => DimValue(r, dim.Field), StringComparer.Ordinal);
                sorted = ThenRestDims(byValue).ToList();
            }
        }
        else
        {
            // 系列拆分：类别按维度值（或该类别各系列的合计）排序，类别内按后面几个行维度、再按系列值排序
            var groups = rows.GroupBy(r => DimValue(r, dim.Field)).ToList();
            IOrderedEnumerable<IGrouping<string, Dictionary<string, object?>>> orderedGroups;
            if (byDim)
            {
                orderedGroups = ascending
                    ? groups.OrderBy(g => g.Key, StringComparer.Ordinal)
                    : groups.OrderByDescending(g => g.Key, StringComparer.Ordinal);
            }
            else
            {
                // 全空的类别排最后；合计相同的类别按类别名排
                var nonEmptyFirst = groups.OrderBy(g => g.Any(r => MeasureValue(r).HasValue) ? 0 : 1);
                orderedGroups = ascending
                    ? nonEmptyFirst.ThenBy(g => g.Sum(r => MeasureValue(r) ?? 0)).ThenBy(g => g.Key, StringComparer.Ordinal)
                    : nonEmptyFirst.ThenByDescending(g => g.Sum(r => MeasureValue(r) ?? 0)).ThenByDescending(g => g.Key, StringComparer.Ordinal);
            }
            var withinKeys = restDimFields.Append(seriesDim.Field).ToList();
            List<Dictionary<string, object?>> Within(IEnumerable<Dictionary<string, object?>> group)
            {
                var ordered = group.OrderBy(r => DimValue(r, withinKeys[0]), StringComparer.Ordinal);
                foreach (var key in withinKeys.Skip(1))
                    ordered = ordered.ThenBy(r => DimValue(r, key), StringComparer.Ordinal);
                return ordered.ToList();
            }
            sorted = orderedGroups.SelectMany(Within).ToList();
            // 「其他」的几行（每个系列取值一行）那一条查询没写排序，数据库给什么顺序就是什么顺序；也按系列值排一下，每次查询的先后才一样
            otherRows = Within(otherRows);
        }
        sorted.AddRange(otherRows);
        return sorted;

        IOrderedEnumerable<Dictionary<string, object?>> ThenRestDims(IOrderedEnumerable<Dictionary<string, object?>> source)
        {
            foreach (var field in restDimFields)
                source = source.ThenBy(r => DimValue(r, field), StringComparer.Ordinal);
            return source;
        }
    }

    // ---------- 带系列维度的 TOP N：按类别取前 N ----------

    /// <summary>按类别取前 N 时，维度值为空的类别显示成这个（它照常参与排名，也可能并入「其他」）</summary>
    public const string NullLabel = "(空)";

    /// <summary>图表是否按「类别」取前 N：开了 TOP N 且带系列维度。这时只列前 N 个类别，每个类别的全部系列都保留</summary>
    public static bool IsTopNByCategory(ChartSpecV2 spec)
        => spec.TopN is { Enabled: true } && spec.SeriesDimension != null;

    /// <summary>
    /// 「只取这些类别」的条件。memberRows 是前 N 个类别（<see cref="ChartQueryPlan.TopCategoriesSql"/> 查出来的行，
    /// 或从结果行里归并出来的类别）。同一个参数在一条 SQL 里只用一次，所以每个取值各起一个参数名。
    /// 维度值为空的类别用 IS NULL 匹配；等值比较包在 CASE WHEN 里，让整个条件只有真、假两种结果——
    /// 直接写 NOT (a = @x) 时，a 为空的行整个条件是「未知」，会被查询丢掉：这些行既进不了前 N，也进不了「其他」。
    /// 名单是空的（没有任何数据）时返回 1 = 0。
    /// </summary>
    public static (string Sql, List<BusinessSqlParam> Parameters) BuildCategoryFilter(
        ChartQueryPlan plan, IReadOnlyList<Dictionary<string, object?>> memberRows)
    {
        var parameters = new List<BusinessSqlParam>();
        var exprs = plan.DimExprs;
        var members = new List<object?[]>();
        foreach (var r in memberRows)
        {
            var keys = new object?[plan.TableDims.Count];
            for (var i = 0; i < keys.Length; i++)
                keys[i] = KeyValue(r.TryGetValue(plan.TableDims[i].Field, out var v) ? v : null);
            members.Add(keys);
        }
        // 参数名和引擎里其它参数一样带 @（@p0、@ov0），网关加参数时统一处理
        string Add(object? value, string name)
        {
            parameters.Add(new BusinessSqlParam(name, value!));
            return name;
        }
        // 一个类别 = 一个只有真、假两种结果的条件（见方法说明）
        string Match(string cond) => $"CASE WHEN {cond} THEN 1 ELSE 0 END = 1";

        if (exprs.Count == 1)
        {
            // 一个行维度：非空的取值放进 IN 列表，空的类别用 IS NULL
            var conds = new List<string>();
            var names = new List<string>();
            for (var i = 0; i < members.Count; i++)
                if (members[i][0] != null) names.Add(Add(members[i][0], $"@tc{names.Count}"));
            if (names.Count > 0) conds.Add($"{exprs[0]} IN ({string.Join(", ", names)})");
            if (names.Count < members.Count) conds.Add($"{exprs[0]} IS NULL");
            return conds.Count == 0 ? ("1 = 0", parameters) : (Match(string.Join(" OR ", conds)), parameters);
        }

        // 多个行维度（表格多级分组）：类别 = 行维度的组合，逐个类别写「每个维度都相等」
        var memberSql = new List<string>();
        for (var mi = 0; mi < members.Count; mi++)
        {
            var conds = new string[exprs.Count];
            for (var i = 0; i < exprs.Count; i++)
                conds[i] = members[mi][i] == null
                    ? $"{exprs[i]} IS NULL"
                    : $"{exprs[i]} = {Add(members[mi][i], $"@tc{mi}_{i}")}";
            memberSql.Add(Match(string.Join(" AND ", conds)));
        }
        // 类别之间是「或」的关系：超过一个时整体加括号（和别的条件拼接、取反时才不会被拆开）
        return (memberSql.Count == 0 ? "1 = 0" : memberSql.Count == 1 ? memberSql[0] : "(" + string.Join(" OR ", memberSql) + ")", parameters);
    }

    /// <summary>
    /// 把「只取这些类别」的条件加进一条查询模板：条件加在内层（先过滤明细行，再分组），
    /// 图表自己的筛选和数据权限的行级约束（都在内层的 WHERE 里）原样保留。negate = true 取名单之外的全部（「其他」）。
    /// </summary>
    public static string ApplyCategoryFilter(ChartQueryPlan plan, string sql, string filterSql, bool negate)
    {
        var inner = plan.FilteredSql;
        if (sql.IndexOf(inner, StringComparison.Ordinal) < 0)
            throw new InvalidOperationException("查询里找不到筛选后的内层查询，加不上「只取前 N 个类别」的条件");
        // 名单条件自己带了一层括号（多个类别用 OR 连接）时不再套一层
        var condition = negate ? (filterSql.StartsWith('(') ? $"NOT {filterSql}" : $"NOT ({filterSql})") : filterSql;
        return sql.Replace(inner, inner + (plan.FilteredHasWhere ? " AND " : " WHERE ") + condition);
    }

    /// <summary>
    /// 维度取值原样带回去当参数：空就是空；字符串、数字、日期直接用（它们本来就是从同一个字段读出来的）；
    /// 其它类型当空处理——比如结果缓存里用来顶替 null 的占位对象。
    /// </summary>
    private static object? KeyValue(object? value)
    {
        if (value == null || value is DBNull) return null;
        if (value is string || value is IConvertible) return value;
        return null;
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
                // 「< 结束日次日」的写法（时间参数的统一落法）：EndValue 是排他边界，区间含结束日全天
                range.EndExclusive = op == "<";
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
