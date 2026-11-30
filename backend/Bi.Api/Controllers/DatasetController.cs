using Bi.Api.Models;
using Bi.Application.Charts;
using Bi.Application.Services;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bi.Api.Controllers;

/// <summary>
/// 数据集管理控制器
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
[Authorize]
public partial class DatasetController : ControllerBase
{
    private readonly BiDbContext _db;
    private readonly IBusinessSqlGateway _sqlGateway;
    private readonly ISchemaService _schemaService;
    private readonly ILogger<DatasetController> _logger;

    public DatasetController(BiDbContext db, IBusinessSqlGateway sqlGateway, ISchemaService schemaService, ILogger<DatasetController> logger)
    {
        _db = db;
        _sqlGateway = sqlGateway;
        _schemaService = schemaService;
        _logger = logger;
    }

    /// <summary>
    /// 获取数据集列表
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<List<DatasetDto>>>> GetList()
    {
        var list = await _db.Datasets
            .Include(d => d.Datasource)
            .OrderByDescending(d => d.CreatedAt)
            .Select(d => new DatasetDto
            {
                Id = d.Id,
                Name = d.Name,
                DatasourceId = d.DatasourceId,
                DatasourceName = d.Datasource != null ? d.Datasource.Name : null,
                Remark = d.Remark,
                CreatedAt = d.CreatedAt,
                UpdatedAt = d.UpdatedAt
            })
            .ToListAsync();
        return Ok(ApiResponse<List<DatasetDto>>.Success(list));
    }

    /// <summary>
    /// 获取数据集详情
    /// </summary>
    [HttpGet("{id}")]
    public async Task<ActionResult<ApiResponse<DatasetDetailDto>>> GetById(long id)
    {
        var ds = await _db.Datasets
            .Include(d => d.Fields)
            .FirstOrDefaultAsync(d => d.Id == id);
        if (ds == null)
            return Ok(ApiResponse<DatasetDetailDto>.Fail("数据集不存在", 404));

        return Ok(ApiResponse<DatasetDetailDto>.Success(new DatasetDetailDto
        {
            Id = ds.Id,
            Name = ds.Name,
            DatasourceId = ds.DatasourceId,
            SqlText = ds.SqlText,
            ParamSchema = ds.ParamSchema,
            Remark = ds.Remark,
            Fields = ds.Fields.OrderBy(f => f.SortOrder).Select(f => new DatasetFieldDto
            {
                Id = f.Id,
                FieldName = f.FieldName,
                FieldAlias = f.FieldAlias,
                DataType = f.DataType,
                Role = f.Role,
                AggType = f.AggType,
                SortOrder = f.SortOrder
            }).ToList()
        }));
    }

    /// <summary>
    /// 新增数据集
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<ApiResponse<long>>> Create([FromBody] DatasetCreateDto dto)
    {
        // SQL安全校验（统一网关校验器）
        var validation = SqlSafetyValidator.Validate(dto.SqlText);
        if (!validation.IsSafe)
            return Ok(ApiResponse<long>.Fail($"SQL语句仅允许SELECT查询（{validation.Reason}）"));

        var entity = new Dataset
        {
            Name = dto.Name,
            DatasourceId = dto.DatasourceId,
            SqlText = dto.SqlText,
            ParamSchema = dto.ParamSchema,
            Remark = dto.Remark,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _db.Datasets.Add(entity);
        await _db.SaveChangesAsync();

        // 保存字段
        if (dto.Fields != null && dto.Fields.Count > 0)
        {
            var fields = dto.Fields.Select((f, i) => new DatasetField
            {
                DatasetId = entity.Id,
                FieldName = f.FieldName,
                FieldAlias = f.FieldAlias,
                DataType = f.DataType,
                Role = f.Role,
                AggType = f.AggType,
                SortOrder = i,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            }).ToList();
            _db.DatasetFields.AddRange(fields);
            await _db.SaveChangesAsync();
        }

        return Ok(ApiResponse<long>.Success(entity.Id));
    }

    /// <summary>
    /// 更新数据集
    /// </summary>
    [HttpPut("{id}")]
    public async Task<ActionResult<ApiResponse<bool>>> Update(long id, [FromBody] DatasetUpdateDto dto)
    {
        var validation = SqlSafetyValidator.Validate(dto.SqlText);
        if (!validation.IsSafe)
            return Ok(ApiResponse<bool>.Fail($"SQL语句仅允许SELECT查询（{validation.Reason}）"));

        var entity = await _db.Datasets.Include(d => d.Fields).FirstOrDefaultAsync(d => d.Id == id);
        if (entity == null)
            return Ok(ApiResponse<bool>.Fail("数据集不存在", 404));

        entity.Name = dto.Name;
        entity.DatasourceId = dto.DatasourceId;
        entity.SqlText = dto.SqlText;
        entity.ParamSchema = dto.ParamSchema;
        entity.Remark = dto.Remark;
        entity.UpdatedAt = DateTime.UtcNow;

        // 更新字段：先删后加
        _db.DatasetFields.RemoveRange(entity.Fields);
        if (dto.Fields != null && dto.Fields.Count > 0)
        {
            var fields = dto.Fields.Select((f, i) => new DatasetField
            {
                DatasetId = entity.Id,
                FieldName = f.FieldName,
                FieldAlias = f.FieldAlias,
                DataType = f.DataType,
                Role = f.Role,
                AggType = f.AggType,
                SortOrder = i,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            }).ToList();
            _db.DatasetFields.AddRange(fields);
        }

        await _db.SaveChangesAsync();
        return Ok(ApiResponse<bool>.Success(true));
    }

    /// <summary>
    /// 删除数据集
    /// </summary>
    [HttpDelete("{id}")]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(long id)
    {
        var entity = await _db.Datasets.Include(d => d.Fields).FirstOrDefaultAsync(d => d.Id == id);
        if (entity == null)
            return Ok(ApiResponse<bool>.Fail("数据集不存在", 404));

        // 检查是否有关联图表
        var hasCharts = await _db.Charts.AnyAsync(c => c.DatasetId == id);
        if (hasCharts)
            return Ok(ApiResponse<bool>.Fail("该数据集下存在图表，无法删除"));

        _db.DatasetFields.RemoveRange(entity.Fields);
        _db.Datasets.Remove(entity);
        await _db.SaveChangesAsync();
        return Ok(ApiResponse<bool>.Success(true));
    }

    /// <summary>
    /// 按数据集 SQL 的真实输出列同步字段：新增缺失列、删除已不存在的列；
    /// 相同字段名的人工设置（别名/角色/聚合/格式/说明）全部保留，仅修正排序与底层类型。
    /// 新增列走语义推断：底层列类型 + 字段名 + 值采样 判定角色与默认聚合；
    /// 输出列能对应到底层表列时自动取列注释作为中文名与说明。
    /// </summary>
    [HttpPost("{id}/sync-fields")]
    public async Task<ActionResult<ApiResponse<List<DatasetFieldDto>>>> SyncFields(long id)
    {
        var dataset = await _db.Datasets.Include(d => d.Fields).FirstOrDefaultAsync(d => d.Id == id);
        if (dataset == null)
            return Ok(ApiResponse<List<DatasetFieldDto>>.Fail("数据集不存在", 404));

        var datasource = await _db.Datasources.FindAsync(dataset.DatasourceId);
        if (datasource == null)
            return Ok(ApiResponse<List<DatasetFieldDto>>.Fail("数据源不存在"));

        try
        {
            // 执行数据集 SQL 采样（50 行：列名/类型 + 值样本供编号列识别）
            var result = await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
            {
                Sql = dataset.SqlText,
                MaxRows = 50,
                DatasourceType = datasource.Type,
                ConnString = datasource.ConnString,
                DatasourceId = datasource.Id,
                Purpose = "DatasetSync",
                UserId = CurrentUser.Id(HttpContext)
            });

            // 底层列注释映射（输出列名 → 注释），用于中文名推断；失败时静默降级为字段名
            var commentMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var tableNames = SqlFieldExtractor.ExtractTableNames(dataset.SqlText).Take(5);
                foreach (var table in tableNames)
                {
                    var columns = await _schemaService.GetColumnsAsync(datasource.Id, table);
                    foreach (var col in columns)
                    {
                        if (string.IsNullOrWhiteSpace(col.Comment)) continue;
                        if (!commentMap.ContainsKey(col.Name.Trim()))
                            commentMap[col.Name.Trim()] = col.Comment.Trim();
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "底层列注释获取失败（中文名推断降级为字段名）: datasetId={DatasetId}", dataset.Id);
            }

            var existing = dataset.Fields.ToDictionary(f => f.FieldName, StringComparer.OrdinalIgnoreCase);
            var synced = new List<DatasetField>();
            var added = 0;
            var removed = 0;

            for (int i = 0; i < result.Columns.Count; i++)
            {
                var colName = result.Columns[i];
                var colType = i < result.ColumnTypes.Count ? result.ColumnTypes[i] : "";

                if (existing.TryGetValue(colName, out var f))
                {
                    // 保留人工设置：别名/角色/聚合/格式/说明不动，仅同步底层类型与排序
                    f.DataType = colType;
                    f.SortOrder = i;
                    f.UpdatedAt = DateTime.UtcNow;
                    synced.Add(f);
                }
                else
                {
                    // 新列：语义推断（角色/聚合）+ 中文别名（列注释）
                    var samples = result.Rows.Select(r => r.TryGetValue(colName, out var v) ? v : null).ToList();
                    var (role, agg) = DatasetFieldInference.InferRoleAndAgg(colType, colName, samples);
                    commentMap.TryGetValue(colName, out var comment);

                    synced.Add(new DatasetField
                    {
                        DatasetId = dataset.Id,
                        FieldName = colName,
                        FieldAlias = string.IsNullOrEmpty(comment) ? colName : comment,
                        DataType = colType,
                        Role = role,
                        AggType = agg,
                        IsFilterable = true,
                        Description = comment,
                        SortOrder = i,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    });
                    _db.DatasetFields.Add(synced[^1]);
                    added++;
                }
            }

            var liveNames = result.Columns.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var removedFields = dataset.Fields.Where(f => !liveNames.Contains(f.FieldName)).ToList();
            if (removedFields.Count > 0)
            {
                _db.DatasetFields.RemoveRange(removedFields);
                removed = removedFields.Count;
            }

            foreach (var f in synced.Where(x => x.Id == 0)) _db.DatasetFields.Add(f);
            await _db.SaveChangesAsync();

            if (added > 0 || removed > 0)
                _logger.LogInformation("数据集字段已同步: datasetId={DatasetId}, 新增={Added}, 移除={Removed}, 总数={Total}",
                    dataset.Id, added, removed, synced.Count);

            return Ok(ApiResponse<List<DatasetFieldDto>>.Success(synced
                .OrderBy(f => f.SortOrder)
                .Select(f => new DatasetFieldDto
                {
                    Id = f.Id,
                    FieldName = f.FieldName,
                    FieldAlias = f.FieldAlias,
                    DataType = f.DataType,
                    Role = f.Role,
                    AggType = f.AggType,
                    SortOrder = f.SortOrder,
                    ValueFormat = f.ValueFormat,
                    Description = f.Description,
                    IsFilterable = f.IsFilterable
                }).ToList(), $"字段同步完成：新增 {added}，移除 {removed}，共 {synced.Count} 个字段"));
        }
        catch (BusinessSqlRejectException ex)
        {
            return Ok(ApiResponse<List<DatasetFieldDto>>.Fail(ex.Message));
        }
        catch (Exception ex)
        {
            return Ok(ApiResponse<List<DatasetFieldDto>>.Fail($"字段同步失败: {ex.Message}"));
        }
    }

    /// <summary>按底层列类型判断是否数值列（度量）</summary>

    /// <summary>
    /// 预览数据集
    /// </summary>
    [HttpPost("preview")]
    public async Task<ActionResult<ApiResponse<DatasetPreviewResult>>> Preview([FromBody] DatasetPreviewDto dto)
    {
        var validation = SqlSafetyValidator.Validate(dto.SqlText);
        if (!validation.IsSafe)
            return Ok(ApiResponse<DatasetPreviewResult>.Fail($"SQL语句仅允许SELECT查询（{validation.Reason}）"));

        var datasource = await _db.Datasources.FindAsync(dto.DatasourceId);
        if (datasource == null)
            return Ok(ApiResponse<DatasetPreviewResult>.Fail("数据源不存在"));

        try
        {
            // 行数上限钳制 1..10000
            var maxRows = Math.Clamp(dto.MaxRows <= 0 ? 100 : dto.MaxRows, 1, 10000);
            var request = new BusinessQueryRequest
            {
                Sql = dto.SqlText,
                MaxRows = maxRows,
                RowLimitMode = BusinessRowLimitMode.Append,
                TimeoutSeconds = 30,
                DatasourceType = datasource.Type,
                ConnString = datasource.ConnString,
                DatasourceId = datasource.Id,
                Purpose = "DatasetPreview",
                UserId = CurrentUser.Id(HttpContext)
            };
            var result = await _sqlGateway.ExecuteAsync(request);

            var preview = new DatasetPreviewResult();
            for (int i = 0; i < result.Columns.Count; i++)
            {
                preview.Columns.Add(new Bi.Api.Models.ColumnInfo
                {
                    Name = result.Columns[i],
                    DataType = i < result.ColumnTypes.Count ? result.ColumnTypes[i] : ""
                });
            }
            preview.Rows = result.Rows;
            preview.TotalRows = result.Rows.Count;

            return Ok(ApiResponse<DatasetPreviewResult>.Success(preview));
        }
        catch (BusinessSqlRejectException ex)
        {
            return Ok(ApiResponse<DatasetPreviewResult>.Fail(ex.Message));
        }
        catch (Exception ex)
        {
            return Ok(ApiResponse<DatasetPreviewResult>.Fail($"执行失败: {ex.Message}"));
        }
    }
}
