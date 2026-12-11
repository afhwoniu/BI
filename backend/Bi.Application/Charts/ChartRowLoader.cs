using Bi.Application.Sql;

namespace Bi.Application.Charts;

/// <summary>图表查询里的一步</summary>
public enum ChartQueryStep
{
    /// <summary>主查询（带系列维度的 TOP N：名单内的类别 × 全部系列）</summary>
    Main,

    /// <summary>带系列维度的 TOP N：按类别合计排出来的前 N 个类别</summary>
    TopCategories,

    /// <summary>TOP N 的「其他」</summary>
    Other
}

/// <summary>
/// 执行图表查询的一步。调用方接上 SQL 网关，按步骤给各自的用途名称（审计和慢查询日志里能分开看）。
/// </summary>
public delegate Task<BusinessQueryResult> ChartQueryExecutor(
    string sql, List<BusinessSqlParam> parameters, ChartQueryStep step, int maxRows);

/// <summary>一次图表查询取回的最终行集，以及后面还要用的查询（同环比的平移查询）</summary>
public sealed class ChartRowSet
{
    /// <summary>最终行集：主查询的行；开了「其他」时末尾追加了「其他」的行。整形、表格建模、缓存都用这一份</summary>
    public List<Dictionary<string, object?>> Rows { get; set; } = new();

    /// <summary>有没有哪一步撞到行数上限</summary>
    public bool Truncated { get; set; }

    /// <summary>实际执行的主查询和它的参数（同环比的平移查询原样复用，只平移日期参数）</summary>
    public string MainSql { get; set; } = string.Empty;

    public List<BusinessSqlParam> MainParameters { get; set; } = new();

    /// <summary>带系列的 TOP N：「其他」查询（名单之外的全部类别按系列合计）；没有则 null</summary>
    public string? OtherSql { get; set; }

    public List<BusinessSqlParam>? OtherParameters { get; set; }

    /// <summary>平移查询时「其他」要不要跟着再查一遍（TOP N 才需要，否则对比线上「其他」没有值）</summary>
    public bool ShiftOther { get; set; }

    /// <summary>带系列的 TOP N：「只取前 N 个类别」的条件。表格的小计、行合计回库重算时要带上（只算名单内的类别）</summary>
    public string? CategoryFilterSql { get; set; }

    public List<BusinessSqlParam> CategoryFilterParams { get; set; } = new();

    /// <summary>
    /// 不带系列的 TOP N：给同环比的平移查询用的主查询——和 <see cref="MainSql"/> 只差在内层多了「只取本期名单内的类别」的条件。
    /// 主查询取的是「前 N 名」，平移到上期原样再跑一遍就成了上期自己的前 N 名，和图上画的本期名单对不上；
    /// 所以上期只查本期这 N 个类别。其余情况为 null（平移查询原样复用 <see cref="MainSql"/>）。
    /// </summary>
    public string? ShiftMainSql { get; set; }

    /// <summary><see cref="ShiftMainSql"/> 的参数（筛选参数 + 名单参数）</summary>
    public List<BusinessSqlParam>? ShiftMainParameters { get; set; }

    /// <summary>不带系列的 TOP N：给平移查询用的「其他」——上期里本期名单之外的全部类别合成一行；其余情况为 null</summary>
    public string? ShiftOtherSql { get; set; }
}

/// <summary>
/// 图表取数的统一入口：执行主查询、补上「其他」行，得到最终行集。
/// 图表查询、草稿预览、导出、门户、AI 问数原来各写了一遍「执行主查询 → 行数够了再查其他」，这里收拢成一处；
/// 带系列维度的 TOP N 要查三步，也只有这里知道顺序。
/// </summary>
public static class ChartRowLoader
{
    /// <summary>带系列的 TOP N：「其他」按系列取值一行一行地回来，给个上限兜底</summary>
    private const int OtherRowsLimit = 1000;

    /// <summary>
    /// 执行图表查询，得到最终行集。
    /// 没有系列维度时与原来的行为一样：主查询限 N 行，正好返回 N 行才说明还有剩下的，去查「其他」。
    /// </summary>
    /// <param name="plan">查询计划</param>
    /// <param name="mainMaxRows">主查询的行数上限</param>
    /// <param name="exec">执行器（接 SQL 网关）</param>
    public static async Task<ChartRowSet> LoadAsync(ChartQueryPlan plan, int mainMaxRows, ChartQueryExecutor exec)
    {
        if (!plan.TopNByCategory)
        {
            var set = new ChartRowSet { MainSql = plan.MainSql, MainParameters = plan.Parameters.ToList() };
            var main = await exec(plan.MainSql, plan.Parameters, ChartQueryStep.Main, mainMaxRows);
            set.Rows = main.Rows;
            set.Truncated = main.Truncated;

            if (plan.OtherSql != null && plan.NeedOtherWhenFull && set.Rows.Count == plan.TopNRows)
            {
                var other = await exec(plan.OtherSql, plan.OtherParameters ?? new List<BusinessSqlParam>(), ChartQueryStep.Other, 2);
                var otherRow = other.Rows.FirstOrDefault();
                // 正好只有前 N 个类别、没有剩下的数据时，「其他」这一行也回来了，只是没有数（见 OtherHasValue）：不算
                if (otherRow != null && OtherHasValue(otherRow)) set.Rows.Add(otherRow);
            }
            // 同环比的平移查询要用「只取本期名单」的那一份，取完名单就备好
            WithShiftMembers(plan, set);
            return set;
        }

        // 带系列维度的 TOP N：① 前 N 个类别 → ② 名单内的类别 × 全部系列 → ③ 名单之外的「其他」
        var top = await exec(plan.TopCategoriesSql!, plan.Parameters, ChartQueryStep.TopCategories, plan.TopNRows + 1);
        var filter = ChartQueryEngine.BuildCategoryFilter(plan, top.Rows);
        var byCategory = new ChartRowSet { Truncated = top.Truncated };
        WithCategoryFilter(plan, byCategory, filter);

        var rows = await exec(byCategory.MainSql, byCategory.MainParameters, ChartQueryStep.Main, mainMaxRows);
        byCategory.Rows = rows.Rows;
        byCategory.Truncated |= rows.Truncated;

        if (byCategory.OtherSql != null)
        {
            var other = await exec(byCategory.OtherSql, byCategory.OtherParameters!, ChartQueryStep.Other, OtherRowsLimit);
            byCategory.Rows.AddRange(other.Rows);
            byCategory.Truncated |= other.Truncated;
        }
        return byCategory;
    }

    /// <summary>
    /// 趋势同环比的平移查询：主查询再查一遍，只把日期区间的两个参数平移到上期 / 去年同期。
    /// TOP N（带不带系列都一样）仍然只查本期的前 N 个类别（「其他」也跟着再查一遍），上下两期才对得上：
    /// 带系列的用的是取数时就带了名单条件的主查询，不带系列的用 <see cref="ChartRowSet.ShiftMainSql"/>。
    /// 没有可平移的日期区间时返回 null。
    /// </summary>
    public static async Task<ChartRowSet?> LoadShiftedAsync(
        ChartRowSet current, DateRangeInfo range, int yearShift, int dayShift, int mainMaxRows, ChartQueryExecutor exec)
    {
        if (range.StartParam == null || range.EndParam == null
            || range.StartValue == null || range.EndValue == null)
            return null;

        // 参数各复制一份再改值：不改 current 里的（环比还要从本期区间出发再平移一次）
        var newStart = range.StartValue.Value.AddYears(yearShift).AddDays(dayShift);
        var newEnd = range.EndValue.Value.AddYears(yearShift).AddDays(dayShift);
        var mainSql = current.ShiftMainSql ?? current.MainSql;
        var parameters = (current.ShiftMainParameters ?? current.MainParameters)
            .Select(p => new BusinessSqlParam(p.Name,
                string.Equals(p.Name, range.StartParam, StringComparison.Ordinal) ? newStart
                : string.Equals(p.Name, range.EndParam, StringComparison.Ordinal) ? newEnd
                : p.Value))
            .ToList();

        var set = new ChartRowSet { MainSql = mainSql, MainParameters = parameters };
        var main = await exec(mainSql, parameters, ChartQueryStep.Main, mainMaxRows);
        set.Rows = main.Rows;

        var otherSql = current.ShiftOtherSql ?? current.OtherSql;
        if (current.ShiftOther && otherSql != null)
        {
            // 同名参数在一条语句里只用一次，「其他」那一条给它自己的一份
            var other = await exec(otherSql, parameters.Select(p => new BusinessSqlParam(p.Name, p.Value)).ToList(),
                ChartQueryStep.Other, OtherRowsLimit);
            // 不带系列的「其他」不分组合计，上期名单之外一条数据都没有时也会回来一行（没有数）：不算。
            // 不滤掉的话对比线上会多出一条全是空点的线（带系列的按系列分组，没有数据就没有行，不用管）
            var otherRows = current.ShiftOtherSql != null ? other.Rows.Where(OtherHasValue).ToList() : other.Rows;
            set.Rows.AddRange(otherRows);
        }
        return set;
    }

    /// <summary>
    /// 不带系列的 TOP N：「其他」是一条不分组的合计，没有剩下的数据时数据库也会回来一行——写死的「其他」两个字还在，度量全是空。
    /// 这样的一行不算数：本期多了它，图上会多出一个没有值的「其他」；上期多了它，对比线上会多出一条全是空点的线。
    /// </summary>
    private static bool OtherHasValue(Dictionary<string, object?> otherRow)
        => otherRow.Values.Any(v => v != null && v is not DBNull
            && !string.Equals(v.ToString(), ChartQueryEngine.OtherLabel, StringComparison.Ordinal));

    /// <summary>
    /// 图表查询接口命中结果缓存时用：缓存里只有行，而同环比的平移查询还要「只取前 N 个类别」的条件——
    /// 从行里把类别名单归并出来（末尾「其他」那些行不算名单内的类别），带不带系列都一样。
    /// </summary>
    public static ChartRowSet Restore(ChartQueryPlan plan, List<Dictionary<string, object?>> rows)
    {
        // 进缓存时空值被换成了占位对象（new object()），换回 null：不然空的维度值整形后成了一个叫「System.Object」的类别
        foreach (var r in rows)
            foreach (var key in r.Keys.ToList())
                if (r[key] is { } v && v.GetType() == typeof(object)) r[key] = null;

        var set = new ChartRowSet { Rows = rows, MainSql = plan.MainSql, MainParameters = plan.Parameters.ToList() };
        // 不带系列的 TOP N：平移查询要的「只取本期名单」的条件也从行里归并出来
        if (!plan.TopNByCategory)
        {
            WithShiftMembers(plan, set);
            return set;
        }

        return WithCategoryFilter(plan, set, ChartQueryEngine.BuildCategoryFilter(plan, CollectMembers(plan, rows)));
    }

    /// <summary>这一行是不是「其他」：第一个维度的值等于「其他」（名单之外全部类别的合计行）</summary>
    private static bool IsOtherRow(ChartQueryPlan plan, Dictionary<string, object?> r)
        => string.Equals(
            r.TryGetValue(plan.TableDims[0].Field, out var v) ? v?.ToString() : null,
            ChartQueryEngine.OtherLabel, StringComparison.Ordinal);

    /// <summary>从最终行集里归并出名单内的类别（一行一个；末尾的「其他」行是名单之外全部类别的合计，不算名单内的类别）</summary>
    private static List<Dictionary<string, object?>> CollectMembers(ChartQueryPlan plan, List<Dictionary<string, object?>> rows)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var members = new List<Dictionary<string, object?>>();
        foreach (var r in rows)
        {
            if (IsOtherRow(plan, r)) continue;
            var key = string.Join("\u0001", plan.TableDims.Select(d => r.TryGetValue(d.Field, out var x) ? x?.ToString() ?? "\0" : "\0"));
            if (seen.Add(key)) members.Add(r);
        }
        return members;
    }

    /// <summary>
    /// 不带系列的 TOP N：给同环比的平移查询另备一份查询（<see cref="ChartRowSet.ShiftMainSql"/>、<see cref="ChartRowSet.ShiftOtherSql"/>）。
    /// 主查询取的是「本期前 N 名」，平移到上期原样再跑一遍就成了上期自己的前 N 名，和图上画的本期名单对不上：
    /// 上期排不进前 N 的类别被并进了上期的「其他」，对比线上没有值。
    /// 所以平移查询只查本期名单内的类别；上期的「其他」也按本期的名单算（名单之外的全部），本期没有「其他」行就不用查。
    /// </summary>
    private static void WithShiftMembers(ChartQueryPlan plan, ChartRowSet set)
    {
        if (plan.TopNRows <= 0 || plan.TopNByCategory || set.Rows.Count == 0) return;

        var filter = ChartQueryEngine.BuildCategoryFilter(plan, CollectMembers(plan, set.Rows));
        set.ShiftMainSql = ChartQueryEngine.ApplyCategoryFilter(plan, plan.MainSql, filter.Sql, negate: false);
        set.ShiftMainParameters = plan.Parameters.Concat(filter.Parameters).ToList();

        if (plan.OtherTotalSql != null && OtherIsComparable(plan) && IsOtherRow(plan, set.Rows[^1]))
        {
            set.ShiftOtherSql = ChartQueryEngine.ApplyCategoryFilter(plan, plan.OtherTotalSql, filter.Sql, negate: true);
            set.ShiftOther = true;
        }
    }

    /// <summary>
    /// 上期的「其他」能不能和本期的比。维度带日期粒度时不能：类别名里带着年份，上期没有和本期同名的类别，
    /// 「本期名单之外」在上期就是上期的全部数据——而本期的「其他」只是其中几个时间点，两个数不能比（对比线上留空）。
    /// </summary>
    private static bool OtherIsComparable(ChartQueryPlan plan)
        => plan.TableDims.Count > 0 && !ChartQueryEngine.HasGrain(plan.TableDims[0]);

    private static ChartRowSet WithCategoryFilter(
        ChartQueryPlan plan, ChartRowSet set, (string Sql, List<BusinessSqlParam> Parameters) filter)
    {
        set.CategoryFilterSql = filter.Sql;
        set.CategoryFilterParams = filter.Parameters;
        set.MainSql = ChartQueryEngine.ApplyCategoryFilter(plan, plan.MainSql, filter.Sql, negate: false);
        set.MainParameters = plan.Parameters.Concat(filter.Parameters).ToList();
        if (plan.OtherSql != null)
        {
            set.OtherSql = ChartQueryEngine.ApplyCategoryFilter(plan, plan.OtherSql, filter.Sql, negate: true);
            set.OtherParameters = set.MainParameters.ToList();
            // 上期的「其他」没有对比意义时（维度带日期粒度）不跟着查，见 OtherIsComparable
            set.ShiftOther = OtherIsComparable(plan);
        }
        return set;
    }
}
