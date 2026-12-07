using System.Text.Json;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bi.Application.Permissions;

/// <summary>
/// 启动时的权限数据预置（幂等）：
///  1. 三个预置角色不存在就创建，已存在的不覆盖（管理员可能改过权限）；
///  2. 一个用户都没有时创建初始管理员；
///  3. 已有用户的库里，如果没有任何人能管用户与角色，就把 admin 角色补给 admin 账号（没有则补给最早的启用账号），
///     避免启用权限校验后谁都进不了用户管理。
/// </summary>
public static class RoleSeeder
{
    public static async Task<List<string>> SeedAsync(
        BiDbContext db,
        Func<string, string> hashPassword,
        string? initialAdminPassword,
        CancellationToken ct = default)
    {
        var notes = new List<string>();

        for (var index = 0; index < PermissionCatalog.PresetRoles.Count; index++)
        {
            var preset = PermissionCatalog.PresetRoles[index];
            var exists = await db.Roles.AnyAsync(r => r.RoleCode == preset.Code, ct);
            if (exists) continue;

            db.Roles.Add(new SysRole
            {
                RoleCode = preset.Code,
                RoleName = preset.Name,
                Permissions = JsonSerializer.Serialize(preset.Permissions),
                SortOrder = index,
                IsEnabled = true
            });
            notes.Add($"创建预置角色 {preset.Name}");
        }
        if (notes.Count > 0) await db.SaveChangesAsync(ct);

        var adminRole = await db.Roles.FirstOrDefaultAsync(r => r.RoleCode == "admin", ct);
        if (adminRole == null) return notes; // 理论上不会发生：上面刚补过

        if (!await db.SysUsers.AnyAsync(ct))
        {
            var admin = new SysUser
            {
                Username = "admin",
                PasswordHash = hashPassword(string.IsNullOrWhiteSpace(initialAdminPassword) ? "admin123" : initialAdminPassword),
                RealName = "系统管理员",
                IsEnabled = true
            };
            db.SysUsers.Add(admin);
            await db.SaveChangesAsync(ct);
            db.UserRoles.Add(new SysUserRole { UserId = admin.Id, RoleId = adminRole.Id });
            await db.SaveChangesAsync(ct);
            notes.Add("创建初始管理员账号 admin");
            return notes;
        }

        if (await HasUserManagerAsync(db, ct)) return notes;

        var target = await db.SysUsers.FirstOrDefaultAsync(u => u.Username == "admin", ct)
                     ?? await db.SysUsers.Where(u => u.IsEnabled).OrderBy(u => u.Id).FirstOrDefaultAsync(ct);
        if (target == null) return notes;

        if (!await db.UserRoles.AnyAsync(ur => ur.UserId == target.Id && ur.RoleId == adminRole.Id, ct))
        {
            db.UserRoles.Add(new SysUserRole { UserId = target.Id, RoleId = adminRole.Id });
            await db.SaveChangesAsync(ct);
        }
        notes.Add($"为账号 {target.Username} 补上系统管理员角色（此前没有任何账号能管理用户与角色）");
        return notes;
    }

    /// <summary>
    /// 是否还有启用的用户，通过启用角色持有 "*" 或 user.manage。
    /// permissions 列在库里是 jsonb，不能在 SQL 里做字符串比较，取回内存里按权限码规则判断。
    /// </summary>
    public static async Task<bool> HasUserManagerAsync(BiDbContext db, CancellationToken ct = default)
    {
        var rows = await (from ur in db.UserRoles.AsNoTracking()
                          join r in db.Roles.AsNoTracking() on ur.RoleId equals r.Id
                          join u in db.SysUsers.AsNoTracking() on ur.UserId equals u.Id
                          select new UserAdminRules.UserRoleRow(u.Id, u.IsEnabled, r.Id, r.IsEnabled, r.Permissions))
            .ToListAsync(ct);
        return UserAdminRules.UserManagers(rows).Count > 0;
    }
}
