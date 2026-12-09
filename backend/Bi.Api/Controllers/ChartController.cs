using Bi.Api.Models;
using Bi.Application.Charts;
using Bi.Application.Services;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Bi.Api.Auth;
using Bi.Application.Permissions;

namespace Bi.Api.Controllers;

/// <summary>
/// 图表管理控制器（v2：ChartSpec 定义 + 查询引擎 + 统一网关执行）
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
[Authorize]
[HasPermission(PermissionCodes.ChartView)]
public class ChartController : ControllerBase
{
    private readonly BiDbContext _db;
    private readonly IChartCacheService _cacheService;
    private readonly IBusinessSqlGateway _sqlGateway;
    private readonly Bi.Application.Permissions.IDataPermissionService _dataPermission;
    private readonly ChartParamResolver _chartParamResolver;
    private readonly ILogger<ChartController> _logger;

    public ChartController(BiDbContext db, IChartCacheService cacheService, IBusinessSqlGateway sqlGateway,
        Bi.Application.Permissions.IDataPermissionService dataPermission, ChartParamResolver chartParamResolver,
        ILogger<ChartController> logger)
    {
        _db = db;
        _cacheService = cacheService;
        _sqlGateway = sqlGateway;
        _dataPermission = dataPermission;
        _chartParamResolver = chartParamResolver;
        _logger = logger;
    }

    /// <summary>
    /// 获取图表列表
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<List<ChartDto>>>> GetList()
    {
        var list = await _db.Charts
            .Include(c => c.Dataset)
            .OrderByDescending(c => c.UpdatedAt)
            .Select(c => new ChartDto
            {
                Id = c.Id,
                Name = c.Name,
                DatasetId = c.DatasetId,
                DatasetName = c.Dataset != null ? c.Dataset.Name : null,
                ChartType = c.ChartType,
                Remark = c.Remark,
                Category = c.Category,
                UpdatedAt = c.UpdatedAt,
                CreatedAt = c.CreatedAt
            })
            .ToListAsync();
        return Ok(ApiResponse<List<ChartDto>>.Success(list));
    }

    /// <summary>
    /// 获取图表详情
    /// </summary>
    [HttpGet("{id}")]
    public async Task<ActionResult<ApiResponse<ChartDetailDto>>> GetById(long id)
    {
        var chart = await _db.Charts
            .Include(c => c.Dataset)
                .ThenInclude(d => d!.Fields)
            .FirstOrDefaultAsync(c => c.Id == id);

        if (chart == null)
            return Ok(ApiResponse<ChartDetailDto>.Fail("图表不存在", 404));

        return Ok(ApiResponse<ChartDetailDto>.Success(new ChartDetailDto
        {
            Id = chart.Id,
            Name = chart.Name,
            DatasetId = chart.DatasetId,
            DatasetName = chart.Dataset?.Name,
            ChartType = chart.ChartType,
            ConfigJson = chart.ConfigJson,
            Remark = chart.Remark,
            Category = chart.Category,
            CreatedAt = chart.CreatedAt,
            Fields = chart.Dataset?.Fields.OrderBy(f => f.SortOrder).Select(f => new DatasetFieldDto
            {
                Id = f.Id,
                FieldName = f.FieldName,
                FieldAlias = f.FieldAlias,
                DataType = f.DataType,
                Role = f.Role,
                AggType = f.AggType,
                SortOrder = f.SortOrder
            }).ToList() ?? new List<DatasetFieldDto>()
        }));
    }

    /// <summary>
    /// 创建图表
    /// </summary>
    [HasPermission(PermissionCodes.ChartDesign)]
    [HttpPost]
    public async Task<ActionResult<ApiResponse<long>>> Create([FromBody] ChartCreateDto dto)
    {
        var entity = new Chart
        {
            Name = dto.Name,
            DatasetId = dto.DatasetId,
            ChartType = dto.ChartType,
            ConfigJson = dto.ConfigJson,
            Remark = dto.Remark,
            Category = NormalizeCategory(dto.Category),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _db.Charts.Add(entity);
        await _db.SaveChangesAsync();
        return Ok(ApiResponse<long>.Success(entity.Id));
    }

    /// <summary>
    /// 更新图表
    /// </summary>
    [HasPermission(PermissionCodes.ChartDesign)]
    [HttpPut("{id}")]
    public async Task<ActionResult<ApiResponse<bool>>> Update(long id, [FromBody] ChartUpdateDto dto)
    {
        var entity = await _db.Charts.FindAsync(id);
        if (entity == null)
            return Ok(ApiResponse<bool>.Fail("图表不存在", 404));

        entity.Name = dto.Name;
        entity.DatasetId = dto.DatasetId;
        entity.ChartType = dto.ChartType;
        entity.ConfigJson = dto.ConfigJson;
        entity.Remark = dto.Remark;
        entity.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync();
        await _cacheService.ClearChartCacheAsync(id);
        return Ok(ApiResponse<bool>.Success(true));
    }

    /// <summary>
    /// 删除图表（被面板/报表/预警规则引用时拒绝）
    /// </summary>
    [HasPermission(PermissionCodes.ChartDesign)]
    [HttpDelete("{id}")]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(long id)
    {
        var entity = await _db.Charts.FindAsync(id);
        if (entity == null)
            return Ok(ApiResponse<bool>.Fail("图表不存在", 404));

        var usedInPanel = await _db.PanelItems.AnyAsync(p => p.ChartId == id);
        var usedInReport = await _db.ReportItems.AnyAsync(r => r.ChartId == id);
        var usedInAlert = await _db.AlertRules.AnyAsync(r => r.ChartId == id);
        if (usedInPanel || usedInReport || usedInAlert)
            return Ok(ApiResponse<bool>.Fail("该图表被面板/报表/预警规则引用，无法删除"));

        _db.Charts.Remove(entity);
        await _db.SaveChangesAsync();
        await _cacheService.ClearChartCacheAsync(id);
        return Ok(ApiResponse<bool>.Success(true));
    }

    /// <summary>分类名规范化：去首尾空白，空串按"未分类"（null）处理</summary>
    private static string? NormalizeCategory(string? category)
    {
        var trimmed = category?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    /// <summary>
    /// 批量归类（图表管理里勾选后"移动到分类"；分类名留空 = 移出分类）。
    /// 只改分类、不动更新时间：列表按更新时间排序，归个类不应该让图表跑到最前面。
    /// </summary>
    [HasPermission(PermissionCodes.ChartDesign)]
    [HttpPut("category/assign")]
    public async Task<ActionResult<ApiResponse<bool>>> AssignCategory([FromBody] ChartCategoryAssignDto dto)
    {
        var ids = dto.Ids?.Distinct().ToList() ?? new List<long>();
        if (ids.Count == 0)
            return Ok(ApiResponse<bool>.Fail("没有选择图表"));

        var category = NormalizeCategory(dto.Category);
        if (category != null && category.Length > 50)
            return Ok(ApiResponse<bool>.Fail("分类名称最多 50 个字"));

        var charts = await _db.Charts.Where(c => ids.Contains(c.Id)).ToListAsync();
        foreach (var chart in charts)
            chart.Category = category;
        await _db.SaveChangesAsync();
        return Ok(ApiResponse<bool>.Success(true));
    }

    /// <summary>
    /// 分类改名：该分类下的图表全部改到新名称（新名称已存在时就合并进那个分类）。
    /// </summary>
    [HasPermission(PermissionCodes.ChartDesign)]
    [HttpPut("category/rename")]
    public async Task<ActionResult<ApiResponse<bool>>> RenameCategory([FromBody] ChartCategoryRenameDto dto)
    {
        var from = NormalizeCategory(dto.From);
        var to = NormalizeCategory(dto.To);
        if (from == null || to == null)
            return Ok(ApiResponse<bool>.Fail("请填写原分类名和新分类名"));
        if (to.Length > 50)
            return Ok(ApiResponse<bool>.Fail("分类名称最多 50 个字"));
        if (string.Equals(from, to, StringComparison.Ordinal))
            return Ok(ApiResponse<bool>.Success(true));

        var charts = await _db.Charts.Where(c => c.Category == from).ToListAsync();
        foreach (var chart in charts)
            chart.Category = to;
        await _db.SaveChangesAsync();
        return Ok(ApiResponse<bool>.Success(true));
    }

    /// <summary>
    /// 查询图表被引用的位置（面板/报表/预警规则）
    /// </summary>
    [HttpGet("{id}/usages")]
    public async Task<ActionResult<ApiResponse<List<ChartUsageDto>>>> Usages(long id)
    {
        var usages = new List<ChartUsageDto>();

        usages.AddRange(await _db.PanelItems
            .Include(i => i.Panel)
            .Where(i => i.ChartId == id)
            .Select(i => new ChartUsageDto { Type = "panel", Id = i.PanelId, Name = i.Panel!.Name })
            .ToListAsync());

        usages.AddRange(await _db.ReportItems
            .Include(i => i.Page).ThenInclude(p => p!.Report)
            .Where(i => i.ChartId == id)
            .Select(i => new ChartUsageDto { Type = "report", Id = i.Page!.ReportId, Name = i.Page.Report!.Name })
            .ToListAsync());

        usages.AddRange(await _db.AlertRules
            .Where(r => r.ChartId == id)
            .Select(r => new ChartUsageDto { Type = "alert", Id = r.Id, Name = r.RuleName })
            .ToListAsync());

        return Ok(ApiResponse<List<ChartUsageDto>>.Success(usages));
    }

    /// <summary>
    /// 图表查询（v2 引擎：日期粒度/系列拆分/排序/TOP N/同环比/KPI 条件聚合）
    /// </summary>
    [HttpPost("{id}/query")]
    public async Task<ActionResult<ApiResponse<ChartQueryResult>>> Query(long id, [FromBody] ChartQueryDto? dto)
    {
        var chart = await _db.Charts
            .Include(c => c.Dataset).ThenInclude(d => d!.Datasource)
            .Include(c => c.Dataset).ThenInclude(d => d!.Fields)
            .FirstOrDefaultAsync(c => c.Id == id);

        if (chart?.Dataset?.Datasource == null)
            return Ok(ApiResponse<ChartQueryResult>.Fail("图表或关联数据无效"));

        var skipCache = dto?.SkipCache ?? false;
        var userId = CurrentUser.Id(HttpContext);

        try
        {
            // 阶段6 下钻：前端把行维度换成下钻路径的下一级并覆盖查询定义；字段白名单与行级权限照常生效
            var specJson = string.IsNullOrWhiteSpace(dto?.SpecJson) ? chart.ConfigJson : dto.SpecJson;
            var (run, prepareError, pending) = await PrepareRunAsync(chart.Dataset, chart.ChartType, specJson, dto?.Filters, dto?.Params, "查询");
            if (run == null)
                return Ok(pending != null
                    ? ApiResponse<ChartQueryResult>.Success(new ChartQueryResult { PendingParams = pending })
                    : ApiResponse<ChartQueryResult>.Fail(prepareError!));
            var spec = run.Spec;
            var ds = run.Ds;
            var datasource = run.Datasource;
            var external = run.External;
            var plan = run.Plan;

            // 缓存键 = 外部筛选 + 行级约束 + 定义覆盖（下钻换维度时筛选可能不变，不能共用普通查询的缓存）
            var filterJson = external.Count > 0 || !string.IsNullOrWhiteSpace(dto?.SpecJson)
                ? JsonSerializer.Serialize(new { f = external, s = dto?.SpecJson })
                : null;

            // 主查询（带缓存：缓存合并"其他"行后的最终行集，命中后直接整形）
            List<Dictionary<string, object?>> rows;
            var cached = skipCache ? null : await _cacheService.GetAsync(id, filterJson);
            if (cached != null)
            {
                rows = cached;
            }
            else
            {
                var main = await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
                {
                    Sql = plan.MainSql,
                    Parameters = plan.Parameters,
                    MaxRows = 5000,
                    DatasourceType = datasource.Type,
                    ConnString = datasource.ConnString,
                    DatasourceId = datasource.Id,
                    ChartId = id,
                    Purpose = "ChartQuery",
                    UserId = userId
                });
                rows = main.Rows;

                if (plan.OtherSql != null && plan.NeedOtherWhenFull && rows.Count == plan.TopNRows)
                {
                    var other = await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
                    {
                        Sql = plan.OtherSql,
                        Parameters = plan.OtherParameters,
                        MaxRows = 2,
                        DatasourceType = datasource.Type,
                        ConnString = datasource.ConnString,
                        DatasourceId = datasource.Id,
                        ChartId = id,
                        Purpose = "ChartQueryOther",
                        UserId = userId
                    });
                    var otherRow = other.Rows.FirstOrDefault();
                    if (otherRow != null) rows.Add(otherRow);
                }

                // null 值替换为占位对象，避免缓存序列化差异（与旧实现一致）
                await _cacheService.SetAsync(id, filterJson,
                    rows.Select(d => d.ToDictionary(k => k.Key, k => k.Value ?? new object())).ToList());
            }

            // 趋势同环比：平移日期区间参数再查
            List<Dictionary<string, object?>>? yoyRows = null, momRows = null;
            if (spec.Dimensions.Count > 0 && plan.DateRange != null && spec.Compare != null)
            {
                if (spec.Compare.YoyEnabled)
                {
                    var y = ChartQueryEngine.BuildShiftedQuery(plan, plan.DateRange, yearShift: -1, dayShift: 0);
                    if (y != null)
                        yoyRows = (await ExecuteChartQueryAsync(y.Value.Sql, y.Value.Params, datasource, id, userId)).Rows;
                }
                if (spec.Compare.MomEnabled)
                {
                    var spanDays = plan.DateRange.StartValue.HasValue && plan.DateRange.EndValue.HasValue
                        ? (plan.DateRange.EndValue.Value - plan.DateRange.StartValue.Value).Days + 1
                        : 30;
                    var m = ChartQueryEngine.BuildShiftedQuery(plan, plan.DateRange, yearShift: 0, dayShift: -spanDays);
                    if (m != null)
                        momRows = (await ExecuteChartQueryAsync(m.Value.Sql, m.Value.Params, datasource, id, userId)).Rows;
                }
            }

            // KPI 条件聚合（本期/上期/去年同期）
            KpiCompareResult? kpi = null;
            if (plan.KpiCompareSql != null)
            {
                var kr = await ExecuteChartQueryAsync(plan.KpiCompareSql, plan.KpiCompareParameters, datasource, id, userId);
                kpi = ChartQueryEngine.ParseKpiRow(kr.Rows);
            }

            var result2 = ChartQueryEngine.Reshape(spec, datasource.Type, rows, null, yoyRows, momRows);
            var resp = new ChartQueryResult
            {
                ParamMap = Bi.Application.Charts.ChartParamRoleMap.Build(ds),
                Categories = result2.Categories,
                Series = result2.Series.Select(s => new SeriesData { Name = s.Name, Data = s.Data }).ToList(),
                RawData = result2.RawData,
                YoySeries = result2.YoySeries?.Select(s => new SeriesData { Name = s.Name, Data = s.Data }).ToList(),
                MomSeries = result2.MomSeries?.Select(s => new SeriesData { Name = s.Name, Data = s.Data }).ToList(),
                Kpi = kpi,
                Truncated = result2.Truncated,
                SpecJson = ChartSpecV2Parser.Serialize(spec),
                Skipped = plan.Skipped.Count > 0 ? plan.Skipped : null
            };

            // 表格类型：整理成表格模型（多维行、小计/合计、交叉表），渲染器直接按它画
            if (ChartQueryEngine.IsTableType(chart.ChartType))
                resp.Table = await ChartTableRunner.BuildAsync(spec, plan, rows, TableExec(datasource, id, userId, "ChartTableQuery"));

            return Ok(ApiResponse<ChartQueryResult>.Success(resp));
        }
        catch (BusinessSqlRejectException ex)
        {
            return Ok(ApiResponse<ChartQueryResult>.Fail(ex.Message));
        }
        catch (Exception ex)
        {
            return Ok(ApiResponse<ChartQueryResult>.Fail($"查询失败: {ex.Message}"));
        }
    }

    /// <summary>
    /// 草稿预览：按提交的图表定义直接查询，不落库（新设计器自动预览用）
    /// </summary>
    [HasPermission(PermissionCodes.ChartDesign)]
    [HttpPost("preview")]
    public async Task<ActionResult<ApiResponse<ChartQueryResult>>> Preview([FromBody] ChartPreviewDto dto)
    {
        var dataset = await _db.Datasets
            .Include(d => d.Datasource)
            .Include(d => d.Fields)
            .FirstOrDefaultAsync(d => d.Id == dto.DatasetId);

        if (dataset?.Datasource == null)
            return Ok(ApiResponse<ChartQueryResult>.Fail("数据集或数据源不存在"));

        var userId = CurrentUser.Id(HttpContext);
        try
        {
            // 定义写坏了直接报错，不退化成"基础数据预览"
            var (run, prepareError, pending) = await PrepareRunAsync(dataset, dto.ChartType, dto.SpecJson, dto.Filters, dto.Params, "预览");
            if (run == null)
                return Ok(pending != null
                    ? ApiResponse<ChartQueryResult>.Success(new ChartQueryResult { PendingParams = pending })
                    : ApiResponse<ChartQueryResult>.Fail(prepareError!));
            var spec = run.Spec;
            var datasource = run.Datasource;
            var plan = run.Plan;

            var main = await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
            {
                Sql = plan.MainSql,
                Parameters = plan.Parameters,
                MaxRows = 2000,
                DatasourceType = datasource.Type,
                ConnString = datasource.ConnString,
                DatasourceId = datasource.Id,
                Purpose = "ChartPreview",
                UserId = userId
            });
            var rows = main.Rows;

            if (plan.OtherSql != null && plan.NeedOtherWhenFull && rows.Count == plan.TopNRows)
            {
                var other = await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
                {
                    Sql = plan.OtherSql,
                    Parameters = plan.OtherParameters,
                    MaxRows = 2,
                    DatasourceType = dataset.Datasource.Type,
                    ConnString = dataset.Datasource.ConnString,
                    DatasourceId = dataset.Id,
                    Purpose = "ChartPreviewOther",
                    UserId = userId
                });
                var otherRow = other.Rows.FirstOrDefault();
                if (otherRow != null) rows.Add(otherRow);
            }

            List<Dictionary<string, object?>>? yoyRows = null, momRows = null;
            if (spec.Dimensions.Count > 0 && plan.DateRange != null && spec.Compare != null)
            {
                if (spec.Compare.YoyEnabled)
                {
                    var y = ChartQueryEngine.BuildShiftedQuery(plan, plan.DateRange, yearShift: -1, dayShift: 0);
                    if (y != null)
                        yoyRows = (await ExecuteChartQueryAsync(y.Value.Sql, y.Value.Params, dataset.Datasource, null, userId)).Rows;
                }
                if (spec.Compare.MomEnabled)
                {
                    var spanDays = plan.DateRange.StartValue.HasValue && plan.DateRange.EndValue.HasValue
                        ? (plan.DateRange.EndValue.Value - plan.DateRange.StartValue.Value).Days + 1
                        : 30;
                    var m = ChartQueryEngine.BuildShiftedQuery(plan, plan.DateRange, yearShift: 0, dayShift: -spanDays);
                    if (m != null)
                        momRows = (await ExecuteChartQueryAsync(m.Value.Sql, m.Value.Params, dataset.Datasource, null, userId)).Rows;
                }
            }

            KpiCompareResult? kpi = null;
            if (plan.KpiCompareSql != null)
            {
                var kr = await ExecuteChartQueryAsync(plan.KpiCompareSql, plan.KpiCompareParameters, dataset.Datasource, null, userId);
                kpi = ChartQueryEngine.ParseKpiRow(kr.Rows);
            }

            var result2 = ChartQueryEngine.Reshape(spec, dataset.Datasource.Type, rows, null, yoyRows, momRows);
            var resp = new ChartQueryResult
            {
                ParamMap = Bi.Application.Charts.ChartParamRoleMap.Build(dataset),
                Categories = result2.Categories,
                Series = result2.Series.Select(s => new SeriesData { Name = s.Name, Data = s.Data }).ToList(),
                RawData = result2.RawData,
                YoySeries = result2.YoySeries?.Select(s => new SeriesData { Name = s.Name, Data = s.Data }).ToList(),
                MomSeries = result2.MomSeries?.Select(s => new SeriesData { Name = s.Name, Data = s.Data }).ToList(),
                Kpi = kpi,
                Truncated = result2.Truncated,
                SpecJson = ChartSpecV2Parser.Serialize(spec),
                Skipped = plan.Skipped.Count > 0 ? plan.Skipped : null
            };

            if (ChartQueryEngine.IsTableType(dto.ChartType))
                resp.Table = await ChartTableRunner.BuildAsync(spec, plan, rows, TableExec(datasource, null, userId, "ChartPreviewTableQuery"));

            return Ok(ApiResponse<ChartQueryResult>.Success(resp));
        }
        catch (BusinessSqlRejectException ex)
        {
            return Ok(ApiResponse<ChartQueryResult>.Fail(ex.Message));
        }
        catch (Exception ex)
        {
            return Ok(ApiResponse<ChartQueryResult>.Fail($"预览失败: {ex.Message}"));
        }
    }

    /// <summary>
    /// 导出表格（Excel / CSV）。与查询接口同一套参数解析、SQL 网关和行级数据权限：页面上看不到的数据，导出里也没有。
    /// 带上 specJson 时按覆盖后的定义导出（下钻后导出当前看到的那张表）。
    /// </summary>
    [HttpPost("{id}/export")]
    public async Task<IActionResult> Export(long id, [FromBody] ChartExportDto? dto)
    {
        var chart = await _db.Charts
            .Include(c => c.Dataset).ThenInclude(d => d!.Datasource)
            .Include(c => c.Dataset).ThenInclude(d => d!.Fields)
            .FirstOrDefaultAsync(c => c.Id == id);
        if (chart?.Dataset == null)
            return ExportError(404, "图表或关联数据无效");
        if (!ChartQueryEngine.IsTableType(chart.ChartType))
            return ExportError(400, "只有表格类型的图表可以导出");

        var userId = CurrentUser.Id(HttpContext);
        try
        {
            var specJson = string.IsNullOrWhiteSpace(dto?.SpecJson) ? chart.ConfigJson : dto.SpecJson;
            var (run, error, pending) = await PrepareRunAsync(chart.Dataset, chart.ChartType, specJson, dto?.Filters, dto?.Params, "导出");
            if (run == null)
                return ExportError(400, pending != null ? $"请先选择：{string.Join("、", pending)}" : error!);

            var datasource = run.Datasource;
            var plan = run.Plan;
            var main = await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
            {
                Sql = plan.MainSql,
                Parameters = plan.Parameters,
                MaxRows = TableExporter.MaxExportRows,
                DatasourceType = datasource.Type,
                ConnString = datasource.ConnString,
                DatasourceId = datasource.Id,
                ChartId = id,
                Purpose = "ChartExport",
                UserId = userId
            });
            var rows = main.Rows;
            if (plan.OtherSql != null && plan.NeedOtherWhenFull && rows.Count == plan.TopNRows)
            {
                var other = await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
                {
                    Sql = plan.OtherSql,
                    Parameters = plan.OtherParameters,
                    MaxRows = 2,
                    DatasourceType = datasource.Type,
                    ConnString = datasource.ConnString,
                    DatasourceId = datasource.Id,
                    ChartId = id,
                    Purpose = "ChartExportOther",
                    UserId = userId
                });
                var otherRow = other.Rows.FirstOrDefault();
                if (otherRow != null) rows.Add(otherRow);
            }

            var table = await ChartTableRunner.BuildAsync(run.Spec, plan, rows, TableExec(datasource, id, userId, "ChartExportTableQuery"));
            if (table == null)
                return ExportError(400, "该图表没有可导出的表格数据");
            if (main.Truncated || rows.Count >= TableExporter.MaxExportRows)
                table.Notice = string.IsNullOrEmpty(table.Notice)
                    ? $"数据超过 {TableExporter.MaxExportRows:N0} 行上限，只导出了前面的部分；请先加筛选再导出"
                    : $"{table.Notice}；数据超过 {TableExporter.MaxExportRows:N0} 行上限，只导出了前面的部分；请先加筛选再导出";

            return ExportFile(table, chart.Name, dto?.Format, run.Spec.Table?.Rules);
        }
        catch (BusinessSqlRejectException ex)
        {
            return ExportError(400, ex.Message);
        }
        catch (Exception ex)
        {
            return ExportError(500, $"导出失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 导出设计器里尚未保存的表格草稿（所见即所得）。
    /// </summary>
    [HasPermission(PermissionCodes.ChartDesign)]
    [HttpPost("export-preview")]
    public async Task<IActionResult> ExportPreview([FromBody] ChartExportPreviewDto dto)
    {
        var dataset = await _db.Datasets
            .Include(d => d.Datasource)
            .Include(d => d.Fields)
            .FirstOrDefaultAsync(d => d.Id == dto.DatasetId);
        if (dataset?.Datasource == null)
            return ExportError(404, "数据集或数据源不存在");

        var userId = CurrentUser.Id(HttpContext);
        try
        {
            // 草稿的定义里不带图表类型；这个接口只在表格形态下调用，所以按表格查询
            var (run, error, pending) = await PrepareRunAsync(dataset, "table", dto.SpecJson, dto.Filters, dto.Params, "导出");
            if (run == null)
                return ExportError(400, pending != null ? $"请先选择：{string.Join("、", pending)}" : error!);

            var datasource = run.Datasource;
            var plan = run.Plan;
            var main = await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
            {
                Sql = plan.MainSql,
                Parameters = plan.Parameters,
                MaxRows = TableExporter.MaxExportRows,
                DatasourceType = datasource.Type,
                ConnString = datasource.ConnString,
                DatasourceId = datasource.Id,
                Purpose = "ChartExportPreview",
                UserId = userId
            });
            var rows = main.Rows;
            if (plan.OtherSql != null && plan.NeedOtherWhenFull && rows.Count == plan.TopNRows)
            {
                var other = await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
                {
                    Sql = plan.OtherSql,
                    Parameters = plan.OtherParameters,
                    MaxRows = 2,
                    DatasourceType = datasource.Type,
                    ConnString = datasource.ConnString,
                    DatasourceId = datasource.Id,
                    Purpose = "ChartExportPreviewOther",
                    UserId = userId
                });
                var otherRow = other.Rows.FirstOrDefault();
                if (otherRow != null) rows.Add(otherRow);
            }

            var table = await ChartTableRunner.BuildAsync(run.Spec, plan, rows, TableExec(datasource, null, userId, "ChartExportPreviewTableQuery"));
            if (table == null)
                return ExportError(400, "当前配置没有可导出的表格数据");
            if (main.Truncated || rows.Count >= TableExporter.MaxExportRows)
                table.Notice = $"数据超过 {TableExporter.MaxExportRows:N0} 行上限，只导出了前面的部分；请先加筛选再导出";

            return ExportFile(table, dto.Title, dto.Format, run.Spec.Table?.Rules);
        }
        catch (BusinessSqlRejectException ex)
        {
            return ExportError(400, ex.Message);
        }
        catch (Exception ex)
        {
            return ExportError(500, $"导出失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 查看明细（阶段6）：图表声明了明细数据集（spec.click.detail）后，按当前全部参数与筛选返回分页明细。
    /// 参数按明细数据集的字段映射解析（时间/机构/科室自动带上）；筛选必须是明细数据集的输出列；
    /// 行级权限按明细数据集的声明执行（受限账号访问未声明的明细数据集会被拒绝）；分页限行，网关记审计。
    /// </summary>
    [HttpPost("{id}/detail")]
    public async Task<ActionResult<ApiResponse<ChartDetailResult>>> Detail(long id, [FromBody] ChartDetailRequest? dto)
    {
        var chart = await _db.Charts
            .Include(c => c.Dataset).ThenInclude(d => d!.Datasource)
            .FirstOrDefaultAsync(c => c.Id == id);
        if (chart?.Dataset?.Datasource == null)
            return Ok(ApiResponse<ChartDetailResult>.Fail("图表或关联数据无效"));

        var spec = ChartSpecV2Parser.Parse(chart.ConfigJson);
        var detailConfig = spec.Click?.Detail;
        if (!string.Equals(spec.Click?.Action, "detail", StringComparison.OrdinalIgnoreCase) || detailConfig == null || detailConfig.DatasetId <= 0)
            return Ok(ApiResponse<ChartDetailResult>.Fail("该图表没有配置查看明细"));

        var target = await _db.Datasets
            .Include(d => d.Datasource)
            .Include(d => d.Fields)
            .FirstOrDefaultAsync(d => d.Id == detailConfig.DatasetId);
        if (target?.Datasource == null)
            return Ok(ApiResponse<ChartDetailResult>.Fail("明细数据集不存在"));

        var userId = CurrentUser.Id(HttpContext);
        var page = Math.Max(dto?.Page ?? 1, 1);
        var pageSize = Math.Clamp(dto?.PageSize ?? 20, 1, 200);
        try
        {
            var userFilters = await _dataPermission.GetUserFiltersAsync(userId, HttpContext.RequestAborted);
            var parameters = new List<BusinessSqlParam>();
            var calcBase = DatasetCalcFields.Prepare(target, target.Datasource.Type);
            var innerSql = calcBase.Sql.Trim().TrimEnd(';');

            // ★ 行级数据权限：与数据集预览同一套语义（受限账号访问未声明机构/科室列的明细数据集会被拒绝）
            if (userFilters.Count > 0)
                innerSql = RowPermissionResolver.WrapDatasetSql(innerSql, target.PermissionFields, userFilters, target.Datasource.Type, parameters);

            // WHERE = 参数筛选（按明细数据集的字段映射解析）+ 用户筛选（前端按"图表字段 → 明细字段"映射换算）
            var paramOutcome = await _chartParamResolver.ResolveAsync(
                dto?.Params?.Select(p => p.ToInput()).ToList(), target, userFilters, userId, HttpContext.RequestAborted);
            if (paramOutcome.Error != null)
                return Ok(ApiResponse<ChartDetailResult>.Fail(paramOutcome.Error));
            if (paramOutcome.HasPending)
                return Ok(ApiResponse<ChartDetailResult>.Success(new ChartDetailResult { PendingParams = paramOutcome.Pending }));

            var allowedFields = BuildAllowedFields(target.Fields);
            foreach (var name in calcBase.Names) allowedFields.Add(name);
            var whereParts = new List<string>();
            var paramIndex = 0;
            var allFilters = new List<ChartFilterSpec>();
            allFilters.AddRange(paramOutcome.Filters);
            foreach (var f in dto?.Filters ?? new List<FilterCondition>())
                allFilters.Add(new ChartFilterSpec { Field = f.Field, Operator = f.Operator, Value = f.Value });
            foreach (var f in allFilters)
            {
                if (ChartSqlBuilder.TryBuildCondition(f, allowedFields, parameters, ref paramIndex, out var cond, out var skip))
                    whereParts.Add(cond!);
                else
                    return Ok(ApiResponse<ChartDetailResult>.Fail(skip ?? $"筛选字段 \"{f.Field}\" 不在明细数据集的输出列中，请检查明细字段映射"));
            }

            var baseSql = $"SELECT * FROM ({innerSql}) AS t" + (whereParts.Count > 0 ? $" WHERE {string.Join(" AND ", whereParts)}" : string.Empty);
            var offset = (page - 1) * pageSize;
            var dialect = BusinessDbConnectionFactory.NormalizeType(target.Datasource.Type);
            var pageSql = dialect == "sqlserver"
                ? $"{baseSql} ORDER BY (SELECT NULL) OFFSET {offset} ROWS FETCH NEXT {pageSize} ROWS ONLY"
                : $"{baseSql} LIMIT {pageSize} OFFSET {offset}";
            var countSql = $"SELECT COUNT(*) FROM ({baseSql}) AS c";

            var data = await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
            {
                Sql = pageSql,
                Parameters = parameters,
                MaxRows = pageSize,
                DatasourceType = target.Datasource.Type,
                ConnString = target.Datasource.ConnString,
                DatasourceId = target.Id,
                ChartId = id,
                Purpose = "ChartDetail",
                UserId = userId
            }, HttpContext.RequestAborted);
            var totalValue = await _sqlGateway.ExecuteScalarAsync(new BusinessQueryRequest
            {
                Sql = countSql,
                Parameters = parameters,
                DatasourceType = target.Datasource.Type,
                ConnString = target.Datasource.ConnString,
                DatasourceId = target.Id,
                ChartId = id,
                Purpose = "ChartDetailCount",
                UserId = userId
            }, HttpContext.RequestAborted);

            return Ok(ApiResponse<ChartDetailResult>.Success(new ChartDetailResult
            {
                Columns = data.Columns,
                ColumnTypes = data.ColumnTypes,
                Rows = data.Rows,
                Total = ToLong(totalValue),
                Page = page,
                PageSize = pageSize
            }));
        }
        catch (BusinessSqlRejectException ex)
        {
            return Ok(ApiResponse<ChartDetailResult>.Fail(ex.Message));
        }
        catch (Exception ex)
        {
            return Ok(ApiResponse<ChartDetailResult>.Fail($"明细查询失败: {ex.Message}"));
        }
    }

    private static long ToLong(object? value)
        => value == null || value == DBNull.Value ? 0 : (long.TryParse(value.ToString(), out var n) ? n : 0);

    // ---------- 私有 ----------

    /// <summary>构建数据集字段白名单（字段名 + 别名）</summary>
    private static HashSet<string> BuildAllowedFields(IEnumerable<DatasetField> fields)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in fields)
        {
            if (!string.IsNullOrWhiteSpace(f.FieldName)) set.Add(f.FieldName);
            if (!string.IsNullOrWhiteSpace(f.FieldAlias)) set.Add(f.FieldAlias);
        }
        return set;
    }

    /// <summary>一次查询的准备结果（查询、预览、导出共用）</summary>
    private sealed class ChartRun
    {
        public ChartSpecV2 Spec = new();
        public Dataset Ds = null!;
        public Datasource Datasource = null!;
        public List<ChartFilterSpec> External = new();
        public ChartQueryPlan Plan = new();
    }

    /// <summary>
    /// 解析定义、加行级数据权限约束、解析参数，生成查询计划。查询、预览、导出走同一套，导出不会多查到一点数据。
    /// </summary>
    /// <param name="chartType">图表类型；表格时行维度放开到 3 个</param>
    /// <returns>Run 为 null 时：Pending 非空 = 必填参数没有取到值（没有查询）；否则 Error 是给用户的原因</returns>
    private async Task<(ChartRun? Run, string? Error, List<string>? Pending)> PrepareRunAsync(
        Dataset ds, string? chartType, string? specJson, List<FilterCondition>? filters, List<ChartParamDto>? p, string deniedVerb)
    {
        var datasource = ds.Datasource;
        if (datasource == null) return (null, "图表或关联数据无效", null);

        // 定义写坏了直接报错，不退化成"基础数据预览"
        if (!ChartSpecV2Parser.TryParse(string.IsNullOrWhiteSpace(specJson) ? "{}" : specJson, out var spec, out var parseError))
            return (null, parseError, null);

        var allowedFields = BuildAllowedFields(ds.Fields);
        // ★ 计算字段（阶段7）：基础 SQL 外包一层 SELECT 使表达式成为输出列，白名单同步扩展
        var calcBase = DatasetCalcFields.Prepare(ds, datasource.Type);
        var baseSql = calcBase.Sql;
        foreach (var name in calcBase.Names) allowedFields.Add(name);
        var external = filters?
            .Select(f => new ChartFilterSpec { Field = f.Field, Operator = f.Operator, Value = f.Value })
            .ToList() ?? new List<ChartFilterSpec>();

        var userId = CurrentUser.Id(HttpContext);

        // ★ 数据权限：当前账号受数据范围限制时，约束作为强制筛选追加；落不到数据集的输出列上就拒绝（不会跳过这一条）
        var userFilters = await _dataPermission.GetUserFiltersAsync(userId, HttpContext.RequestAborted);
        var rowDecision = ChartRowPermission.Apply(userFilters, ds, external);
        if (rowDecision.Denied) return (null, rowDecision.Reason, null);

        // ★ 参数（阶段5 参数统一）：服务端解析成字段筛选。机构/科室传组织节点ID并核对数据范围（越出即拒绝）；
        //   必填参数缺失时返回"待选择"，不查询全量
        var paramOutcome = await _chartParamResolver.ResolveAsync(
            p?.Select(x => x.ToInput()).ToList(), ds, userFilters, userId, HttpContext.RequestAborted);
        if (paramOutcome.Error != null) return (null, paramOutcome.Error, null);
        external.AddRange(paramOutcome.Filters);
        if (paramOutcome.HasPending) return (null, null, paramOutcome.Pending);

        var plan = ChartQueryEngine.BuildPlan(spec, baseSql, datasource.Type, external, allowedFields,
            userId: userId, datasourceId: datasource.Id, chartType: chartType);
        if (!ChartRowPermission.IsEnforced(plan, rowDecision))
            return (null, $"行级数据权限未能生效，已拒绝{deniedVerb}。请联系管理员检查数据集的机构/科室字段设置。", null);

        return (new ChartRun { Spec = spec, Ds = ds, Datasource = datasource, External = external, Plan = plan }, null, null);
    }

    /// <summary>表格补充查询的执行器：小计、行合计、列合计的回库重算，走同一个网关，筛选条件（含行级约束）与主查询相同</summary>
    private Func<string, List<BusinessSqlParam>, Task<List<Dictionary<string, object?>>>> TableExec(
        Datasource datasource, long? chartId, long? userId, string purpose)
        => async (sql, parameters) => (await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
        {
            Sql = sql,
            Parameters = parameters,
            MaxRows = 5000,
            DatasourceType = datasource.Type,
            ConnString = datasource.ConnString,
            DatasourceId = datasource.Id,
            ChartId = chartId,
            Purpose = purpose,
            UserId = userId
        })).Rows;

    /// <summary>导出失败时也返回 HTTP 状态码 + JSON（前端按二进制接收，要能读出原因）</summary>
    private IActionResult ExportError(int status, string message)
        => StatusCode(status, new { code = -1, message });

    private IActionResult ExportFile(ChartTableResult table, string? name, string? format, IReadOnlyList<ChartSpecTableRule>? rules = null)
    {
        var csv = string.Equals((format ?? "xlsx").Trim(), "csv", StringComparison.OrdinalIgnoreCase);
        var bytes = csv ? TableExporter.ToCsv(table) : TableExporter.ToXlsx(table, name, rules);
        return File(bytes,
            csv ? "text/csv; charset=utf-8" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"{SafeFileName(name)}.{(csv ? "csv" : "xlsx")}");
    }

    /// <summary>文件名：去掉操作系统不允许的字符</summary>
    private static string SafeFileName(string? name)
    {
        var forbidden = new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };
        var chars = (name ?? string.Empty).Where(ch => Array.IndexOf(forbidden, ch) < 0 && !char.IsControl(ch)).ToArray();
        var text = new string(chars).Trim();
        if (text.Length > 80) text = text[..80];
        return text.Length == 0 ? "表格" : text;
    }

    private async Task<BusinessQueryResult> ExecuteChartQueryAsync(
        string sql, List<BusinessSqlParam>? parameters, Datasource datasource, long? chartId, long? userId)
    {
        return await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
        {
            Sql = sql,
            Parameters = parameters,
            MaxRows = 5000,
            DatasourceType = datasource.Type,
            ConnString = datasource.ConnString,
            DatasourceId = datasource.Id,
            ChartId = chartId,
            Purpose = "ChartCompare",
            UserId = userId
        });
    }
}

/// <summary>图表草稿预览请求</summary>
public class ChartPreviewDto
{
    /// <summary>数据集ID</summary>
    public long DatasetId { get; set; }

    /// <summary>图表定义 v2 的 JSON（草稿，未保存）</summary>
    public string SpecJson { get; set; } = "{}";

    /// <summary>草稿的图表类型（表格时行维度放开到 3 个并返回表格模型）；不传按普通图表</summary>
    public string? ChartType { get; set; }

    /// <summary>外部筛选条件</summary>
    public List<FilterCondition>? Filters { get; set; }

    /// <summary>参数（阶段5 参数统一），与 /chart/{id}/query 同一套解析</summary>
    public List<ChartParamDto>? Params { get; set; }
}

/// <summary>图表引用位置</summary>
public class ChartUsageDto
{
    /// <summary>引用类型：panel/report/alert</summary>
    public string Type { get; set; } = string.Empty;
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
}
