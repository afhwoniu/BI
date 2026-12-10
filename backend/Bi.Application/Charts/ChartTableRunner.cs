using Bi.Application.Sql;

namespace Bi.Application.Charts;

/// <summary>
/// 表格查询的收尾：执行补充查询（小计 / 行合计 / 列合计 / "其他"列的回库重算），再构建表格模型。
/// </summary>
public static class ChartTableRunner
{
    /// <summary>
    /// <param name="exec">执行一条补充查询（SQL、参数）；null = 不回库重算，非可加度量的小计/合计留空</param>
    /// <param name="rowSet">
    /// ChartRowLoader 取回的结果（可选）。带系列的 TOP N 时它带着「只取前 N 个类别」的条件：
    /// 小计、行合计按名单内的类别回库重算（和表里列出来的行对得上），合计是全部数据的（前 N 个 + 其他）
    /// </param>
    /// </summary>
    public static async Task<ChartTableResult?> BuildAsync(
        ChartSpecV2 spec, ChartQueryPlan plan,
        List<Dictionary<string, object?>> rows,
        Func<string, List<BusinessSqlParam>, Task<List<Dictionary<string, object?>>>>? exec = null,
        ChartRowSet? rowSet = null)
    {
        if (plan.MeasureAliases.Count == 0) return null;

        var extra = new ChartTableExtra();
        var cfg = spec.Table ?? new ChartSpecTable();
        var pivot = ChartSpecTable.NormalizeMode(cfg.Mode) == "pivot" && plan.SeriesExpr != null;
        var categoryFilter = plan.TopNByCategory ? rowSet?.CategoryFilterSql : null;
        var categoryParams = categoryFilter != null && rowSet != null ? rowSet.CategoryFilterParams : null;
        var hasFilter = categoryFilter != null && categoryParams != null;

        // 全是可加度量时在内存里相加即可，不用多查。
        // 不带系列的 TOP N 截断后小计/合计只按显示出来的数据算，不回库；带系列的 TOP N 是「前 N 个类别 + 其他」，可以回库算
        var recompute = exec != null
            && (spec.TopN is not { Enabled: true } || categoryFilter != null)
            && !plan.TableMeasures.All(ChartQueryEngine.IsAdditiveMeasure);
        if (recompute)
        {
            foreach (var q in plan.TableQueries)
            {
                // 「其他」的小计 / 行合计靠「只取名单内的类别」的条件取反来算：没有这个条件就不查（留空），不能拿全部数据的合计顶替
                if (q.Kind == "other" && !hasFilter) continue;

                var sql = q.Sql;
                var parameters = q.Parameters;
                // 小计、行合计只算名单内的类别（和表里列出来的行对得上）；「其他」的那一份算名单之外的（条件取反）；
                // 合计是全部数据的（前 N 个 + 其他），不带条件
                if (hasFilter && q.Kind != "total")
                {
                    sql = ChartQueryEngine.ApplyCategoryFilter(plan, q.Sql, categoryFilter!, negate: q.Kind == "other");
                    parameters = q.Parameters.Concat(categoryParams!).ToList();
                }
                extra.Add(q.Kind, q.Level, await exec!(sql, parameters) ?? new List<Dictionary<string, object?>>());
            }

            if (pivot)
            {
                // "其他"列和合计行里的列合计都要在主查询回来、定下保留范围之后才能生成
                var (kept, overflow) = TableModelBuilder.ResolvePivotColumns(spec, plan, rows);
                // 列合计与有没有并入"其他"无关：只要显示合计行就要回库算（非可加度量不能把各列相加）
                if (overflow || cfg.ShowTotal)
                {
                    foreach (var q in ChartQueryEngine.BuildPivotTableQueries(plan, kept))
                    {
                        if (q.Kind == "columntotal" && !cfg.ShowTotal) continue;
                        if (q.Kind == "overflow" && !overflow) continue;
                        extra.Add(q.Kind, q.Level, await exec!(q.Sql, q.Parameters) ?? new List<Dictionary<string, object?>>());
                    }
                }
            }
        }

        return TableModelBuilder.Build(spec, plan, rows, extra);
    }
}
