using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bi.Application.Permissions;

/// <summary>
/// 某个用户当前生效的功能权限。每次请求从库里取，角色的增删改立即生效，不依赖登录时写进令牌的内容。
/// </summary>
public sealed record UserPermissionSnapshot
{
    public long UserId { get; init; }

    /// <summary>用户是否还存在（被删除后令牌未过期的请求应当拒绝）</summary>
    public bool Exists { get; init; }

    public bool IsEnabled { get; init; }

    public List<string> RoleCodes { get; init; } = new();

    /// <summary>生效的权限码（已含 "*" 或只读默认集）</summary>
    public List<string> Permissions { get; init; } = new();

    public bool Has(string code) => Exists && IsEnabled && PermissionCatalog.Satisfies(Permissions, code);
}

public interface IPermissionService
{
    Task<UserPermissionSnapshot> GetAsync(long userId, CancellationToken ct = default);
}

/// <summary>
/// 功能权限服务。注册为 scoped：同一个请求内只查一次库（令牌校验与策略授权都会用到）。
/// </summary>
public class PermissionService : IPermissionService
{
    private readonly BiDbContext _db;
    private UserPermissionSnapshot? _cached;

    public PermissionService(BiDbContext db)
    {
        _db = db;
    }

    public async Task<UserPermissionSnapshot> GetAsync(long userId, CancellationToken ct = default)
    {
        if (userId <= 0) return new UserPermissionSnapshot { UserId = userId };
        if (_cached != null && _cached.UserId == userId) return _cached;

        var user = await _db.SysUsers
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new
            {
                u.IsEnabled,
                Roles = u.UserRoles
                    .Where(ur => ur.Role != null)
                    .Select(ur => new RoleInput(ur.Role!.RoleCode, ur.Role.IsEnabled, ur.Role.Permissions))
                    .ToList()
            })
            .FirstOrDefaultAsync(ct);

        _cached = user == null
            ? new UserPermissionSnapshot { UserId = userId }
            : Build(userId, user.IsEnabled, user.Roles);
        return _cached;
    }

    /// <summary>角色的原始信息（编码 / 是否启用 / permissions 列原文）</summary>
    public sealed record RoleInput(string Code, bool IsEnabled, string? PermissionsJson);

    /// <summary>
    /// 由角色列表算出生效权限：启用角色的权限码取并集；没有任何启用的角色时按只读默认集放行；
    /// 角色里含 "*" 的，直接生效为全部权限。
    /// </summary>
    public static UserPermissionSnapshot Build(long userId, bool isEnabled, IReadOnlyList<RoleInput> roles)
    {
        var enabled = roles.Where(r => r.IsEnabled).ToList();
        var codes = enabled
            .Select(r => r.Code)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var permissions = new List<string>();
        var hasAll = false;
        foreach (var role in enabled)
        {
            foreach (var code in PermissionCatalog.ParsePermissions(role.PermissionsJson))
            {
                if (code == PermissionCatalog.All) hasAll = true;
                else if (!permissions.Contains(code, StringComparer.OrdinalIgnoreCase)) permissions.Add(code);
            }
        }

        if (hasAll) permissions = new List<string> { PermissionCatalog.All };
        else if (enabled.Count == 0) permissions.AddRange(PermissionCatalog.ViewerDefaults);

        return new UserPermissionSnapshot
        {
            UserId = userId,
            Exists = true,
            IsEnabled = isEnabled,
            RoleCodes = codes,
            Permissions = permissions
        };
    }
}
