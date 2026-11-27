using Bi.Api.Models;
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

    public DatasetController(BiDbContext db, IBusinessSqlGateway sqlGateway)
    {
        _db = db;
        _sqlGateway = sqlGateway;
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
                preview.Columns.Add(new ColumnInfo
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
