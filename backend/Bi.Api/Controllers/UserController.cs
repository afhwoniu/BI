using Bi.Api.Auth;
using Bi.Api.Models;
using Bi.Application.Permissions;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bi.Api.Controllers;

/// <summary>
/// 用户管理控制器（需要"用户与角色"权限）。
/// 本人改资料、改密码走 /auth/profile 与 /auth/change-password。
/// </summary>
[ApiController]
[Route("api/v1/users")]
[Authorize]
[HasPermission(PermissionCodes.UserManage)]
public class UserController : ControllerBase
{
    private readonly BiDbContext _db;
    private readonly IPermissionService _permissionService;

    public UserController(BiDbContext db, IPermissionService permissionService)
    {
        _db = db;
        _permissionService = permissionService;
    }

    /// <summary>
    /// 获取用户列表（含角色）
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<List<UserListItem>>>> GetUserList([FromQuery] long? orgId = null, [FromQuery] string? keyword = null)
    {
        var query = _db.SysUsers.AsNoTracking();
        if (orgId.HasValue)
            query = query.Where(u => u.OrgId == orgId);
        if (!string.IsNullOrWhiteSpace(keyword))
            query = query.Where(u => u.Username.Contains(keyword) || (u.RealName != null && u.RealName.Contains(keyword)));

        var users = await query
            .OrderByDescending(u => u.CreatedAt)
            .Select(u => new UserListItem
            {
                Id = u.Id, Username = u.Username, RealName = u.RealName, Email = u.Email, Phone = u.Phone, Avatar = u.Avatar,
                IsEnabled = u.IsEnabled, LastLoginAt = u.LastLoginAt, OrgId = u.OrgId,
                OrgName = u.Org != null ? u.Org.OrgName : null, CreatedAt = u.CreatedAt
            })
            .ToListAsync();
        var ids = users.Select(u => u.Id).ToList();

        var roleLinks = await (from ur in _db.UserRoles.AsNoTracking()
                               join r in _db.Roles.AsNoTracking() on ur.RoleId equals r.Id
                               where ids.Contains(ur.UserId)
                               select new { ur.UserId, r.Id, r.RoleName }).ToListAsync();
        var byUser = roleLinks.GroupBy(x => x.UserId).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var user in users)
        {
            if (!byUser.TryGetValue(user.Id, out var roles)) continue;
            user.RoleIds = roles.Select(x => x.Id).ToList();
            user.RoleNames = roles.Select(x => x.RoleName).ToList();
        }

        return Ok(ApiResponse<List<UserListItem>>.Success(users));
    }

    /// <summary>
    /// 获取用户角色
    /// </summary>
    [HttpGet("{id}/roles")]
    public async Task<ActionResult<ApiResponse<List<long>>>> GetUserRoles(long id)
    {
        if (!await _db.SysUsers.AnyAsync(u => u.Id == id))
            return Ok(ApiResponse<List<long>>.Fail("用户不存在", 404));
        var roleIds = await _db.UserRoles.Where(ur => ur.UserId == id).Select(ur => ur.RoleId).ToListAsync();
        return Ok(ApiResponse<List<long>>.Success(roleIds));
    }

    /// <summary>
    /// 创建用户（密码必填；不能给他人授予自己没有的权限）
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<ApiResponse<long>>> CreateUser([FromBody] UserCreateDto dto)
    {
        var username = (dto.Username ?? string.Empty).Trim();
        var error = UserAdminRules.ValidateUsername(username)
                    ?? UserAdminRules.ValidatePassword(dto.Password, username)
                    ?? UserAdminRules.ValidateRealName(dto.RealName);
        if (error != null) return Ok(ApiResponse<long>.Fail(error));

        if (await _db.SysUsers.AnyAsync(u => u.Username == username))
            return Ok(ApiResponse<long>.Fail("用户名已存在"));
        if (dto.OrgId.HasValue && !await _db.Orgs.AnyAsync(o => o.Id == dto.OrgId))
            return Ok(ApiResponse<long>.Fail("所属组织不存在"));

        var roleIds = (dto.RoleIds ?? new List<long>()).Distinct().ToList();
        var assignError = await ValidateAssignableAsync(roleIds);
        if (assignError != null) return Ok(ApiResponse<long>.Fail(assignError, 403));

        var user = new SysUser
        {
            Username = username,
            PasswordHash = PasswordHasher.Hash(dto.Password!),
            RealName = string.IsNullOrWhiteSpace(dto.RealName) ? null : dto.RealName!.Trim(),
            Email = string.IsNullOrWhiteSpace(dto.Email) ? null : dto.Email!.Trim(),
            Phone = string.IsNullOrWhiteSpace(dto.Phone) ? null : dto.Phone!.Trim(),
            OrgId = dto.OrgId,
            IsEnabled = dto.IsEnabled ?? true,
            CreatedAt = DateTime.UtcNow
        };
        _db.SysUsers.Add(user);
        await _db.SaveChangesAsync();

        if (roleIds.Count > 0)
        {
            foreach (var roleId in roleIds)
                _db.UserRoles.Add(new SysUserRole { UserId = user.Id, RoleId = roleId });
            await _db.SaveChangesAsync();
        }

        return Ok(ApiResponse<long>.Success(user.Id, "创建成功"));
    }

    /// <summary>
    /// 更新用户：资料、启用状态、密码（传了才改）、角色（传了才改）。
    /// 不能停用自己；不能让系统里不再有任何能管理用户与角色的账号。
    /// </summary>
    [HttpPut("{id}")]
    public async Task<ActionResult<ApiResponse<bool>>> UpdateUser(long id, [FromBody] UserCreateDto dto)
    {
        var currentUserId = CurrentUser.Id(HttpContext) ?? 0;
        var user = await _db.SysUsers.Include(u => u.UserRoles).FirstOrDefaultAsync(u => u.Id == id);
        if (user == null) return Ok(ApiResponse<bool>.Fail("用户不存在", 404));

        var error = UserAdminRules.ValidateRealName(dto.RealName)
                    ?? (string.IsNullOrEmpty(dto.Password) ? null : UserAdminRules.ValidatePassword(dto.Password, user.Username));
        if (error != null) return Ok(ApiResponse<bool>.Fail(error));
        if (dto.OrgId.HasValue && !await _db.Orgs.AnyAsync(o => o.Id == dto.OrgId))
            return Ok(ApiResponse<bool>.Fail("所属组织不存在"));

        var roleIds = dto.RoleIds?.Distinct().ToList();
        if (roleIds != null)
        {
            var assignError = await ValidateAssignableAsync(roleIds);
            if (assignError != null) return Ok(ApiResponse<bool>.Fail(assignError, 403));
        }

        var disable = dto.IsEnabled.HasValue && !dto.IsEnabled.Value;
        if (disable && id == currentUserId)
            return Ok(ApiResponse<bool>.Fail("不能停用当前登录的账号"));

        // 不能改权限超出自己的别人的账号（否则可以改掉管理员的面貌/密码来接管它）
        if (id != currentUserId && await ExceedsCallerAsync(user.UserRoles.Select(ur => ur.RoleId)))
            return Ok(ApiResponse<bool>.Fail("不能修改权限高于自己的账号", 403));

        // 预判：改完之后这个账号还能不能管用户；不能的话，别人里至少要还有一个能管的
        var stillManages = disable ? false : await ManagesUsersAfterAsync(user, roleIds);
        if (!stillManages)
        {
            var rows = await LoadUserRoleRowsAsync();
            if (UserAdminRules.UserManagers(rows, excludeUserId: id).Count == 0)
                return Ok(ApiResponse<bool>.Fail("不能操作：这样改完之后系统里就没有任何账号能管理用户与角色了。请先给其他账号分配相应权限。"));
        }

        user.RealName = string.IsNullOrWhiteSpace(dto.RealName) ? null : dto.RealName!.Trim();
        user.Email = string.IsNullOrWhiteSpace(dto.Email) ? null : dto.Email!.Trim();
        user.Phone = string.IsNullOrWhiteSpace(dto.Phone) ? null : dto.Phone!.Trim();
        user.OrgId = dto.OrgId;
        if (dto.IsEnabled.HasValue) user.IsEnabled = dto.IsEnabled.Value;
        if (!string.IsNullOrEmpty(dto.Password)) user.PasswordHash = PasswordHasher.Hash(dto.Password);
        user.UpdatedAt = DateTime.UtcNow;

        if (roleIds != null)
        {
            var existing = user.UserRoles.ToList();
            _db.UserRoles.RemoveRange(existing);
            foreach (var roleId in roleIds)
                _db.UserRoles.Add(new SysUserRole { UserId = id, RoleId = roleId });
        }

        await _db.SaveChangesAsync();
        return Ok(ApiResponse<bool>.Success(true, "更新成功"));
    }

    /// <summary>
    /// 删除用户（不能删除自己；不能删掉最后一个能管理用户与角色的账号）
    /// </summary>
    [HttpDelete("{id}")]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteUser(long id)
    {
        var currentUserId = CurrentUser.Id(HttpContext) ?? 0;
        if (id == currentUserId)
            return Ok(ApiResponse<bool>.Fail("不能删除当前登录的账号"));

        var user = await _db.SysUsers.FindAsync(id);
        if (user == null) return Ok(ApiResponse<bool>.Fail("用户不存在", 404));

        var targetRoleIds = await _db.UserRoles.Where(ur => ur.UserId == id).Select(ur => ur.RoleId).ToListAsync();
        if (await ExceedsCallerAsync(targetRoleIds))
            return Ok(ApiResponse<bool>.Fail("不能删除权限高于自己的账号", 403));

        var rows = await LoadUserRoleRowsAsync();
        if (UserAdminRules.UserManagers(rows, excludeUserId: id).Count == 0)
            return Ok(ApiResponse<bool>.Fail("不能删除：这是系统里唯一能管理用户与角色的账号。请先给其他账号分配相应权限。"));

        _db.UserRoles.RemoveRange(_db.UserRoles.Where(ur => ur.UserId == id));
        _db.SysUsers.Remove(user);
        await _db.SaveChangesAsync();
        return Ok(ApiResponse<bool>.Success(true, "删除成功"));
    }

    // ---------- 私有 ----------

    /// <summary>这些角色授予的权限里，有没有当前账号自己都没有的（有则不能动持有它们的账号）。没有任何角色的账号按可管理处理</summary>
    private async Task<bool> ExceedsCallerAsync(IEnumerable<long> roleIds)
    {
        var ids = roleIds.Distinct().ToList();
        if (ids.Count == 0) return false;
        var stored = await _db.Roles.AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => r.Permissions).ToListAsync();
        var me = await _permissionService.GetAsync(CurrentUser.Id(HttpContext) ?? 0, HttpContext.RequestAborted);
        return stored.SelectMany(PermissionCatalog.ParsePermissions).Any(code => !PermissionCatalog.Satisfies(me.Permissions, code));
    }

    /// <summary>要分配的角色必须都存在，且不能授予调用者自己没有的权限</summary>
    private async Task<string?> ValidateAssignableAsync(List<long> roleIds)
    {
        if (roleIds.Count == 0) return null;
        var roles = await _db.Roles.AsNoTracking()
            .Where(r => roleIds.Contains(r.Id))
            .Select(r => new { r.Id, r.RoleName, r.Permissions })
            .ToListAsync();
        if (roles.Count != roleIds.Count) return "有不存在的角色，请刷新后重试";

        var me = await _permissionService.GetAsync(CurrentUser.Id(HttpContext) ?? 0, HttpContext.RequestAborted);
        foreach (var role in roles)
        {
            if (UserAdminRules.Exceeds(me.Permissions, PermissionCatalog.ParsePermissions(role.Permissions)))
                return $"不能给他人授予自己没有的权限（角色「{role.RoleName}」包含当前账号没有的权限）";
        }
        return null;
    }

    /// <summary>按给定角色（null = 不改角色）计算，用户改完后是否还能管理用户与角色</summary>
    private async Task<bool> ManagesUsersAfterAsync(SysUser user, List<long>? newRoleIds)
    {
        if (!user.IsEnabled) return false;
        var roleIds = newRoleIds ?? user.UserRoles.Select(ur => ur.RoleId).ToList();
        if (roleIds.Count == 0) return false;
        var roles = await _db.Roles.AsNoTracking()
            .Where(r => roleIds.Contains(r.Id))
            .Select(r => new { r.IsEnabled, r.Permissions })
            .ToListAsync();
        return roles.Any(r => UserAdminRules.GrantsUserManage(r.IsEnabled, r.Permissions));
    }

    private Task<List<UserAdminRules.UserRoleRow>> LoadUserRoleRowsAsync() =>
        (from ur in _db.UserRoles.AsNoTracking()
         join r in _db.Roles.AsNoTracking() on ur.RoleId equals r.Id
         join u in _db.SysUsers.AsNoTracking() on ur.UserId equals u.Id
         select new UserAdminRules.UserRoleRow(u.Id, u.IsEnabled, r.Id, r.IsEnabled, r.Permissions)).ToListAsync();
}

public class UserListItem
{
    public long Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public string? RealName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Avatar { get; set; }
    public bool IsEnabled { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public long? OrgId { get; set; }
    public string? OrgName { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<long> RoleIds { get; set; } = new();
    public List<string> RoleNames { get; set; } = new();
}

public class UserCreateDto
{
    public string Username { get; set; } = string.Empty;

    /// <summary>创建时必填；更新时传了才改</summary>
    public string? Password { get; set; }
    public string? RealName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public long? OrgId { get; set; }
    public bool? IsEnabled { get; set; }

    /// <summary>传 null 表示不改角色；传空列表表示清空角色</summary>
    public List<long>? RoleIds { get; set; }
}
