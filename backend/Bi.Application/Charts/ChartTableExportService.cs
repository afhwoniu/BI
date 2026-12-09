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
        var main = await sqlGateway.ExecuteAsync(new BusinessQueryRequest
        {
            Sql = plan.MainSql,
            Parameters = plan.Parameters,
            MaxRows = TableExporter.MaxExportRows,
            DatasourceType = datasource.Type,
            ConnString = datasource.ConnString,
            DatasourceId = datasource.Id,
            ChartId = chartId,
            Purpose = "ChartExport",
            UserId = userId
        });
        var rows = main.Rows;
        if (plan.OtherSql != null && plan.NeedOtherWhenFull && rows.Count == plan.TopNRows)
        {
            var other = await sqlGateway.ExecuteAsync(new BusinessQueryRequest
            {
                Sql = plan.OtherSql,
                Parameters = plan.OtherParameters,
                MaxRows = 2,
                DatasourceType = datasource.Type,
                ConnString = datasource.ConnString,
                DatasourceId = datasource.Id,
                ChartId = chartId,
                Purpose = "ChartExportOther",
                UserId = userId
            });
            var otherRow = other.Rows.FirstOrDefault();
            if (otherRow != null) rows.Add(otherRow);
        }

        var table = await ChartTableRunner.BuildAsync(run.Spec, plan, rows, TableExec(datasource, chartId, userId));
        if (table == null) return null;
        if (main.Truncated || rows.Count >= TableExporter.MaxExportRows)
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
