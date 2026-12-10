using Bi.Api.Models;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Data.Common;
using Npgsql;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using Bi.Api.Auth;
using Bi.Application.Permissions;
using Bi.Application.Sql;

namespace Bi.Api.Controllers;

/// <summary>
/// 数据源管理控制器
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
[Authorize]
[HasPermission(PermissionCodes.DatasourceView)]
public class DatasourceController : ControllerBase
{
    private readonly BiDbContext _db;
    private readonly ManagementDbOptions _management;

    public DatasourceController(BiDbContext db, ManagementDbOptions management)
    {
        _db = db;
        _management = management;
    }

    /// <summary>
    /// 获取数据源列表
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<List<DatasourceDto>>>> GetList()
    {
        var list = await _db.Datasources
            .OrderByDescending(d => d.CreatedAt)
            .Select(d => new DatasourceDto
            {
                Id = d.Id,
                Name = d.Name,
                Type = d.Type,
                IsEnabled = d.IsEnabled,
                Remark = d.Remark,
                CreatedAt = d.CreatedAt,
                UpdatedAt = d.UpdatedAt
            })
            .ToListAsync();
        return Ok(ApiResponse<List<DatasourceDto>>.Success(list));
    }

    /// <summary>
    /// 获取数据源详情
    /// </summary>
    [HasPermission(PermissionCodes.DatasourceManage)]
    [HttpGet("{id}")]
    public async Task<ActionResult<ApiResponse<DatasourceDetailDto>>> GetById(long id)
    {
        var ds = await _db.Datasources.FindAsync(id);
        if (ds == null)
            return Ok(ApiResponse<DatasourceDetailDto>.Fail("数据源不存在", 404));

        return Ok(ApiResponse<DatasourceDetailDto>.Success(new DatasourceDetailDto
        {
            Id = ds.Id,
            Name = ds.Name,
            Type = ds.Type,
            ConnString = ds.ConnString, // 连接串只对有数据源管理权限的账号返回（本接口需要 datasource.manage）
            IsEnabled = ds.IsEnabled,
            Remark = ds.Remark,
            CreatedAt = ds.CreatedAt,
            PermissionFields = ToPermissionDto(ds.PermissionFields)
        }));
    }

    /// <summary>
    /// 新增数据源
    /// </summary>
    [HasPermission(PermissionCodes.DatasourceManage)]
    [HttpPost]
    public async Task<ActionResult<ApiResponse<long>>> Create([FromBody] DatasourceCreateDto dto)
    {
        var error = Validate(dto.Name, dto.Type, dto.ConnString, dto.PermissionFields, out var permissionFields);
        if (error != null) return Ok(ApiResponse<long>.Fail(error));
        // 业务数据源不能是 BI 管理库自己
        var rejected = ManagementDbGuard.RejectReason(dto.Type, dto.ConnString, _management.ConnString);
        if (rejected != null) return Ok(ApiResponse<long>.Fail(rejected));

        var entity = new Datasource
        {
            Name = dto.Name.Trim(),
            Type = dto.Type,
            ConnString = dto.ConnString,
            PermissionFields = permissionFields,
            Remark = dto.Remark,
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _db.Datasources.Add(entity);
        await _db.SaveChangesAsync();
        return Ok(ApiResponse<long>.Success(entity.Id));
    }

    /// <summary>
    /// 更新数据源
    /// </summary>
    [HasPermission(PermissionCodes.DatasourceManage)]
    [HttpPut("{id}")]
    public async Task<ActionResult<ApiResponse<bool>>> Update(long id, [FromBody] DatasourceUpdateDto dto)
    {
        var entity = await _db.Datasources.FindAsync(id);
        if (entity == null)
            return Ok(ApiResponse<bool>.Fail("数据源不存在", 404));

        var connString = string.IsNullOrEmpty(dto.ConnString) ? entity.ConnString : dto.ConnString;
        var error = Validate(dto.Name, dto.Type, connString, dto.PermissionFields, out var permissionFields);
        if (error != null) return Ok(ApiResponse<bool>.Fail(error));
        // 业务数据源不能是 BI 管理库自己（按改完之后的连接判断）
        var rejected = ManagementDbGuard.RejectReason(dto.Type, connString, _management.ConnString);
        if (rejected != null) return Ok(ApiResponse<bool>.Fail(rejected));

        entity.Name = dto.Name!.Trim();
        entity.Type = dto.Type!;
        if (!string.IsNullOrEmpty(dto.ConnString))
            entity.ConnString = dto.ConnString;
        if (dto.PermissionFields != null) entity.PermissionFields = permissionFields;
        entity.Remark = dto.Remark;
        entity.IsEnabled = dto.IsEnabled;
        entity.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync();
        return Ok(ApiResponse<bool>.Success(true));
    }

    /// <summary>
    /// 删除数据源
    /// </summary>
    [HasPermission(PermissionCodes.DatasourceManage)]
    [HttpDelete("{id}")]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(long id)
    {
        var entity = await _db.Datasources.FindAsync(id);
        if (entity == null)
            return Ok(ApiResponse<bool>.Fail("数据源不存在", 404));

        // 检查是否有关联数据集
        var hasDatasets = await _db.Datasets.AnyAsync(d => d.DatasourceId == id);
        if (hasDatasets)
            return Ok(ApiResponse<bool>.Fail("该数据源下存在数据集，无法删除"));

        _db.Datasources.Remove(entity);
        await _db.SaveChangesAsync();
        return Ok(ApiResponse<bool>.Success(true));
    }

    /// <summary>
    /// 测试数据源连接
    /// </summary>
    [HasPermission(PermissionCodes.DatasourceManage)]
    [HttpPost("test")]
    public async Task<ActionResult<ApiResponse<string>>> TestConnection([FromBody] DatasourceTestDto dto)
    {
        // 测试连接和保存用的是同一个入口：指向管理库的连接在这里就直接说明原因
        var rejected = ManagementDbGuard.RejectReason(dto.Type, dto.ConnString, _management.ConnString);
        if (rejected != null) return Ok(ApiResponse<string>.Fail(rejected));

        try
        {
            using var conn = CreateConnection(dto.Type, dto.ConnString);
            await conn.OpenAsync();
            await conn.CloseAsync();
            return Ok(ApiResponse<string>.Success("连接成功"));
        }
        catch (Exception ex)
        {
            return Ok(ApiResponse<string>.Fail($"连接失败: {ex.Message}"));
        }
    }

    /// <summary>名称 / 类型 / 连接串 / 权限字段声明的校验；通过时 permissionFields 是要落库的 JSON（没声明为 null）</summary>
    private static string? Validate(string? name, string? type, string? connString, PermissionFieldDto? fields, out string? permissionFields)
    {
        permissionFields = null;
        if (string.IsNullOrWhiteSpace(name)) return "请填写数据源名称";
        if (string.IsNullOrWhiteSpace(connString)) return "连接字符串不能为空";
        try
        {
            BusinessDbConnectionFactory.NormalizeType(type);
        }
        catch (ArgumentException)
        {
            return "不支持的数据源类型";
        }

        var map = new PermissionFieldMap { Org = fields?.Org, Dept = fields?.Dept, ExemptTables = fields?.ExemptTables ?? new List<string>() };
        var error = PermissionFieldMap.Validate(map);
        if (error != null) return error;
        permissionFields = PermissionFieldMap.ToJson(map);
        return null;
    }

    private static PermissionFieldDto ToPermissionDto(string? json)
    {
        var map = PermissionFieldMap.Parse(json);
        return new PermissionFieldDto { Org = map.Org, Dept = map.Dept, ExemptTables = map.ExemptTables };
    }

    private static DbConnection CreateConnection(string type, string connString)
    {
        return type.ToLower() switch
        {
            "postgres" or "postgresql" => new NpgsqlConnection(connString),
            "sqlserver" or "mssql" => new SqlConnection(connString),
            "mysql" => new MySqlConnection(EnsureMySqlConnStringParams(connString)),
            "doris" => new MySqlConnection(EnsureMySqlConnStringParams(connString)),  // Doris使用MySQL协议
            _ => throw new ArgumentException($"不支持的数据源类型: {type}")
        };
    }

    /// <summary>
    /// 确保MySQL连接字符串包含必要的参数，避免COM_RESET_CONNECTION错误
    /// </summary>
    private static string EnsureMySqlConnStringParams(string connString)
    {
        if (connString.Contains("ConnectionReset", StringComparison.OrdinalIgnoreCase))
            return connString;
        return connString.TrimEnd(';') + ";ConnectionReset=false;AllowUserVariables=true;CharSet=utf8mb4";
    }
}

