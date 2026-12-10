using Bi.Application.Sql;
using Bi.Domain.Entities;

namespace Bi.Application.Charts;

/// <summary>
/// 把一张表格图表查出来并建好表格模型。图表导出与报表导出共用：同一条 SQL 网关、同一个行数上限、同一份截断提示。
/// </summary>
public sealed class ChartTableExportService(IBusinessSqlGateway sqlGateway)
{
    /// <param name="run">由 <see cref="ChartRunPreparer"/> 准备好的查询计划（已含行级约束和参数筛选）</param>
    /// <returns>没有可导出的表格数据时返回 null</returns>
    public async Task<ChartTableResult?> BuildTableAsync(long chartId, ChartRun run, long userId)
    {
        var datasource = run.Datasource;
        var plan = run.Plan;
        var rowSet = await ChartRowLoader.LoadAsync(plan, TableExporter.MaxExportRows, async (sql, parameters, step, maxRows) =>
            await sqlGateway.ExecuteAsync(new BusinessQueryRequest
            {
                Sql = sql,
                Parameters = parameters,
                MaxRows = maxRows,
                DatasourceType = datasource.Type,
                ConnString = datasource.ConnString,
                DatasourceId = datasource.Id,
                ChartId = chartId,
                Purpose = step switch
                {
                    ChartQueryStep.TopCategories => "ChartExportTop",
                    ChartQueryStep.Other => "ChartExportOther",
                    _ => "ChartExport"
                },
                UserId = userId
            }));
        var rows = rowSet.Rows;

        var table = await ChartTableRunner.BuildAsync(run.Spec, plan, rows, TableExec(datasource, chartId, userId), rowSet);
        if (table == null) return null;
        if (rowSet.Truncated || rows.Count >= TableExporter.MaxExportRows)
            table.Notice = string.IsNullOrEmpty(table.Notice)
                ? $"数据超过 {TableExporter.MaxExportRows:N0} 行上限，只导出了前面的部分；请先加筛选再导出"
                : $"{table.Notice}；数据超过 {TableExporter.MaxExportRows:N0} 行上限，只导出了前面的部分；请先加筛选再导出";
        return table;
    }

    /// <summary>表格补充查询的执行器：小计、行合计、列合计的回库重算，走同一个网关，筛选条件（含行级约束）与主查询相同</summary>
    private Func<string, List<BusinessSqlParam>, Task<List<Dictionary<string, object?>>>> TableExec(
        Datasource datasource, long? chartId, long? userId)
        => async (sql, parameters) => (await sqlGateway.ExecuteAsync(new BusinessQueryRequest
        {
            Sql = sql,
            Parameters = parameters,
            MaxRows = 5000,
            DatasourceType = datasource.Type,
            ConnString = datasource.ConnString,
            DatasourceId = datasource.Id,
            ChartId = chartId,
            Purpose = "ChartExportTableQuery",
            UserId = userId
        })).Rows;
}
