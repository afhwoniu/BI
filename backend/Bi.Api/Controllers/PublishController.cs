using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using System.Security.Claims;
using Bi.Api.Auth;
using Bi.Application.Permissions;

namespace Bi.Api.Controllers;

/// <summary>
/// 发布管理控制器
/// </summary>
[ApiController]
[Route("api/v1/publishes")]
[Authorize]
[HasPermission(PermissionCodes.PublishView)]
public class PublishController : ControllerBase
{
    private readonly BiDbContext _db;
    private readonly IPermissionService _permissionService;

    public PublishController(BiDbContext db, IPermissionService permissionService)
    {
        _db = db;
        _permissionService = permissionService;
    }

    /// <summary>
    /// 获取发布列表（带「挂在哪个门户菜单」，发布管理页展示用）
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetPublishList([FromQuery] string? objectType = null)
    {
        var query = _db.Publishes.AsQueryable();
        if (!string.IsNullOrEmpty(objectType))
            query = query.Where(p => p.ObjectType == objectType);

        var rows = await query
            .OrderByDescending(p => p.CreatedAt)
            .ToListAsync();
        // 每条发布被哪些门户菜单挂着（一条发布可以被多个菜单引用）
        var menuNames = await _db.Menus.Where(m => m.PublishId != null)
            .Select(m => new { m.PublishId, m.Name })
            .ToListAsync();
        var menuByPublish = menuNames.GroupBy(m => m.PublishId!.Value)
            .ToDictionary(g => g.Key, g => string.Join("、", g.Select(x => x.Name)));

        var list = rows.Select(p => new
        {
            p.Id, p.Title, p.ObjectType, p.ObjectId, p.AccessScope,
            p.AccessToken, p.AllowedRoles,
            HasPassword = !string.IsNullOrEmpty(p.AccessPassword),
            p.IsEnabled, p.ViewCount, p.LastViewedAt,
            p.ExpireAt, p.CreatedAt, p.Remark,
            MenuNames = menuByPublish.GetValueOrDefault(p.Id)
        });

        return Ok(new { code = 0, message = "success", data = list });
    }

    /// <summary>
    /// 获取发布详情
    /// </summary>
    [HttpGet("{id}")]
    public async Task<IActionResult> GetPublish(long id)
    {
        var publish = await _db.Publishes.FindAsync(id);
        if (publish == null)
            return NotFound(new { code = 404, message = "发布记录不存在" });

        return Ok(new { code = 0, message = "success", data = publish });
    }

    /// <summary>
    /// 创建发布
    /// </summary>
    [HasPermission(PermissionCodes.PublishManage)]
    [HttpPost]
    public async Task<IActionResult> CreatePublish([FromBody] PublishCreateDto dto)
    {
        var userId = long.Parse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "0");

        // 发布前校验：对象存在、发布的人自己有这类内容的查看权限（以前按编号就能发，发个不存在的编号也能存进去）
        var invalid = await DenyIfObjectInvalidAsync(dto.ObjectType, dto.ObjectId, userId);
        if (invalid != null) return invalid;

        var scope = string.IsNullOrWhiteSpace(dto.AccessScope) ? "private" : dto.AccessScope.Trim();
        var publish = new BiPublish
        {
            Title = dto.Title,
            ObjectType = dto.ObjectType,
            ObjectId = dto.ObjectId,
            AccessScope = scope,
            AccessToken = GenerateToken(),
            AccessPassword = string.IsNullOrWhiteSpace(dto.AccessPassword) ? null : dto.AccessPassword.Trim(),
            ExpireAt = dto.ExpireAt,
            IsEnabled = true,
            PublishedBy = userId,
            AllowedRoles = scope == "role" && !string.IsNullOrWhiteSpace(dto.AllowedRoles) ? dto.AllowedRoles.Trim() : null,
            Remark = dto.Remark,
            CreatedAt = DateTime.UtcNow
        };

        _db.Publishes.Add(publish);
        await _db.SaveChangesAsync();

        return Ok(new { code = 0, message = "发布成功", data = new { id = publish.Id, token = publish.AccessToken } });
    }

    /// <summary>
    /// 更新发布
    /// </summary>
    [HasPermission(PermissionCodes.PublishManage)]
    [HttpPut("{id}")]
    public async Task<IActionResult> UpdatePublish(long id, [FromBody] PublishCreateDto dto)
    {
        var publish = await _db.Publishes.FindAsync(id);
        if (publish == null)
            return NotFound(new { code = 404, message = "发布记录不存在" });

        var userId = long.Parse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "0");
        // 对象类型编辑时不让改（与界面一致），但仍校验一遍存在与查看权限，防止绕过界面直接发请求
        var invalid = await DenyIfObjectInvalidAsync(dto.ObjectType, dto.ObjectId, userId);
        if (invalid != null) return invalid;

        var scope = string.IsNullOrWhiteSpace(dto.AccessScope) ? publish.AccessScope : dto.AccessScope.Trim();
        publish.Title = dto.Title;
        publish.AccessScope = scope;
        if (dto.ClearPassword)
            publish.AccessPassword = null;
        else if (!string.IsNullOrWhiteSpace(dto.AccessPassword))
            publish.AccessPassword = dto.AccessPassword.Trim();
        publish.ExpireAt = dto.ExpireAt;
        publish.AllowedRoles = scope == "role" && !string.IsNullOrWhiteSpace(dto.AllowedRoles) ? dto.AllowedRoles.Trim() : null;
        publish.Remark = dto.Remark;
        publish.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync();
        return Ok(new { code = 0, message = "更新成功" });
    }

    /// <summary>
    /// 删除发布（取消发布）。有门户菜单在用时不删——菜单项会变成悬空的，
    /// 提示先把对应菜单项删掉或改挂其它内容。
    /// </summary>
    [HasPermission(PermissionCodes.PublishManage)]
    [HttpDelete("{id}")]
    public async Task<IActionResult> DeletePublish(long id)
    {
        var publish = await _db.Publishes.FindAsync(id);
        if (publish == null)
            return NotFound(new { code = 404, message = "发布记录不存在" });

        var usingMenus = await _db.Menus.Where(m => m.PublishId == id).Select(m => m.Name).ToListAsync();
        if (usingMenus.Count > 0)
            return BadRequest(new { code = 400, message = $"有门户菜单在用这份发布（{string.Join("、", usingMenus)}），请先在菜单管理里删除对应菜单项或改挂其它内容" });

        _db.Publishes.Remove(publish);
        await _db.SaveChangesAsync();
        return Ok(new { code = 0, message = "取消发布成功" });
    }

    /// <summary>
    /// 启用/禁用发布
    /// </summary>
    [HasPermission(PermissionCodes.PublishManage)]
    [HttpPut("{id}/toggle")]
    public async Task<IActionResult> TogglePublish(long id)
    {
        var publish = await _db.Publishes.FindAsync(id);
        if (publish == null)
            return NotFound(new { code = 404, message = "发布记录不存在" });

        publish.IsEnabled = !publish.IsEnabled;
        publish.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        return Ok(new { code = 0, message = publish.IsEnabled ? "已启用" : "已禁用" });
    }

    /// <summary>
    /// 重新生成访问Token
    /// </summary>
    [HasPermission(PermissionCodes.PublishManage)]
    [HttpPost("{id}/regenerate-token")]
    public async Task<IActionResult> RegenerateToken(long id)
    {
        var publish = await _db.Publishes.FindAsync(id);
        if (publish == null)
            return NotFound(new { code = 404, message = "发布记录不存在" });

        publish.AccessToken = GenerateToken();
        publish.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        return Ok(new { code = 0, message = "Token已更新", data = new { token = publish.AccessToken } });
    }

    private static string GenerateToken() => Guid.NewGuid().ToString("N")[..16];

    /// <summary>
    /// 对象不存在、类型未知、或发布的人没有这类内容的查看权限时，返回拒绝结果；通过返回 null。
    /// 发布的人要能看得到自己发出去的东西，不然发出去的链接他自己打开是 403。
    /// </summary>
    private async Task<IActionResult?> DenyIfObjectInvalidAsync(string objectType, long objectId, long userId)
    {
        var viewPermission = Bi.Application.Portal.PublishChecks.ViewPermissionOf(objectType);
        if (viewPermission == null)
            return BadRequest(new { code = 400, message = $"未知的对象类型：{objectType}" });

        if (!await Bi.Application.Portal.PublishChecks.ObjectExistsAsync(_db, objectType, objectId))
            return BadRequest(new { code = 400, message = $"要发布的{objectType switch { "panel" => "面板", "report" => "报表", _ => "图表" }}不存在（编号 {objectId}）" });

        var snapshot = await _permissionService.GetAsync(userId);
        if (!snapshot.Has(viewPermission))
            return StatusCode(403, new { code = 403, message = "你没有查看这类内容的权限，不能发布它" });
        return null;
    }
}

public class PublishCreateDto
{
    public string Title { get; set; } = string.Empty;
    public string ObjectType { get; set; } = "report";
    public long ObjectId { get; set; }
    public string? AccessScope { get; set; }
    public string? AccessPassword { get; set; }
    public bool ClearPassword { get; set; }
    public DateTime? ExpireAt { get; set; }
    public string? AllowedRoles { get; set; }
    public string? Remark { get; set; }
}

