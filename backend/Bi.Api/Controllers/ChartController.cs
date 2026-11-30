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

namespace Bi.Api.Controllers;

/// <summary>
/// 图表管理控制器（v2：ChartSpec 定义 + 查询引擎 + 统一网关执行）
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
[Authorize]
public class ChartController : ControllerBase
{
    private readonly BiDbContext _db;
    private readonly IChartCacheService _cacheService;
    private readonly IBusinessSqlGateway _sqlGateway;
    private readonly Bi.Application.Permissions.IDataPermissionService _dataPermission;
    private readonly ILogger<ChartController> _logger;

    public ChartController(BiDbContext db, IChartCacheService cacheService, IBusinessSqlGateway sqlGateway,
        Bi.Application.Permissions.IDataPermissionService dataPermission, ILogger<ChartController> logger)
    {
        _db = db;
        _cacheService = cacheService;
        _sqlGateway = sqlGateway;
        _dataPermission = dataPermission;
        _logger = logger;
    }

    /// <summary>解析数据集的权限字段映射 JSON</summary>
    private static PermissionFieldMapping? ParsePermissionFields(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<PermissionFieldMapping>(json,
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch { return null; }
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
        var filterJson = dto?.Filters != null ? JsonSerializer.Serialize(dto.Filters) : null;
        var userId = CurrentUser.Id(HttpContext);

        try
        {
            var spec = ChartSpecV2Parser.Parse(chart.ConfigJson);
            var ds = chart.Dataset;
            var datasource = ds.Datasource;
            var allowedFields = BuildAllowedFields(ds.Fields);
            var external = dto?.Filters?
                .Select(f => new ChartFilterSpec { Field = f.Field, Operator = f.Operator, Value = f.Value })
                .ToList();

            // ★ 数据权限：取行级过滤条件并追加为强制筛选（有权限字段声明的数据集才生效）
            var permFilters = await _dataPermission.GetUserFiltersAsync(userId);
            if (permFilters.Count > 0)
            {
                var permissionFields = ParsePermissionFields(ds.PermissionFields);
                if (permissionFields != null)
                {
                    foreach (var pf in permFilters)
                    {
                        var colName = pf.ScopeKind switch
                        {
                            "org" => permissionFields.Org,
                            "dept" => permissionFields.Dept,
                            _ => null
                        };
                        if (!string.IsNullOrEmpty(colName))
                            external ??= new List<ChartFilterSpec>();
                            external.Add(new ChartFilterSpec
                            {
                                Field = colName,
                                Operator = "in",
                                Value = System.Text.Json.JsonSerializer.SerializeToElement(pf.AllowedValues)
                            });
                    }
                }
                else
                {
                    // 数据集未声明权限字段，对受限用户默认拒绝
                    return Ok(ApiResponse<ChartQueryResult>.Fail("该数据集未配置数据权限字段，无法执行查询。请联系管理员在数据集中声明机构/科室字段。"));
                }
            }

            var plan = ChartQueryEngine.BuildPlan(spec, ds.SqlText, datasource.Type, external, allowedFields,
                userId: userId, chartId: id, datasourceId: datasource.Id);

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
            var spec = ChartSpecV2Parser.Parse(string.IsNullOrWhiteSpace(dto.SpecJson) ? "{}" : dto.SpecJson);
            var allowedFields = BuildAllowedFields(dataset.Fields);
            var external = dto.Filters?
                .Select(f => new ChartFilterSpec { Field = f.Field, Operator = f.Operator, Value = f.Value })
                .ToList();

            var plan = ChartQueryEngine.BuildPlan(spec, dataset.SqlText, dataset.Datasource.Type, external, allowedFields,
                userId: userId, datasourceId: dataset.Id);

            var main = await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
            {
                Sql = plan.MainSql,
                Parameters = plan.Parameters,
                MaxRows = 2000,
                DatasourceType = dataset.Datasource.Type,
                ConnString = dataset.Datasource.ConnString,
                DatasourceId = dataset.Id,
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

    // ---------- 私有 ----------

    /// <summary>构建数据集字段白名单（字段名 + 别名）</summary>
    private static HashSet<string>? BuildAllowedFields(IEnumerable<DatasetField> fields)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in fields)
        {
            if (!string.IsNullOrWhiteSpace(f.FieldName)) set.Add(f.FieldName);
            if (!string.IsNullOrWhiteSpace(f.FieldAlias)) set.Add(f.FieldAlias);
        }
        return set;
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

    /// <summary>外部筛选条件</summary>
    public List<FilterCondition>? Filters { get; set; }
}

/// <summary>图表引用位置</summary>
public class ChartUsageDto
{
    /// <summary>引用类型：panel/report/alert</summary>
    public string Type { get; set; } = string.Empty;
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

/// <summary>数据集权限字段映射</summary>
public class PermissionFieldMapping
{
    public string? Org { get; set; }
    public string? Dept { get; set; }

    public bool IsEmpty => string.IsNullOrEmpty(Org) && string.IsNullOrEmpty(Dept);
}
