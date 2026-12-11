using System.Text.Json;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bi.Application.Portal;

/// <summary>
/// 门户菜单的两层访问数据由这一处统一写：
/// ① 菜单的角色授权（sys_role_menu，角色管理里「菜单授权」勾的）；
/// ② 发布记录的允许范围（bi_publish.allowed_roles，发布的范围选「指定角色」时）。
/// 非公开的门户内容两层数据都要满足才看得到（见 PortalController 的可见性判断）。
/// 以前这两层要分别在菜单管理、角色管理、发布管理三个页面手工各配一遍，少配任何一处都看不到还没有提示；
/// 现在菜单管理的一步到位保存和角色管理的「菜单授权」都落到这里，两边改哪边都保持一致。
/// </summary>
public static class PortalMenuAccess
{
    /// <summary>把角色授权到菜单上：整表替换这个菜单的 sys_role_menu，并让发布记录的允许范围与之一致</summary>
    public static async Task SetMenuRolesAsync(BiDbContext db, long menuId, IReadOnlyCollection<long> roleIds, CancellationToken ct = default)
    {
        var ids = roleIds.Distinct().ToList();
        var validIds = await db.Roles.AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct);

        db.RoleMenus.RemoveRange(db.RoleMenus.Where(rm => rm.MenuId == menuId));
        foreach (var roleId in validIds)
            db.RoleMenus.Add(new SysRoleMenu { RoleId = roleId, MenuId = menuId });

        // 先落库再同步发布范围：同步要按「引用这条发布的全部菜单的授权并集」重算，读的是库里的事实
        await db.SaveChangesAsync(ct);

        var menu = await db.Menus.AsNoTracking().FirstOrDefaultAsync(m => m.Id == menuId, ct);
        if (menu?.PublishId != null)
            await SyncPublishRolesAsync(db, menu.PublishId.Value, ct);
    }

    /// <summary>
    /// 让发布记录的允许范围与「引用这条发布的全部菜单的角色授权的并集」一致。
    /// 并集为空或范围不是「指定角色」时清掉 allowed_roles。
    /// 一条发布可能被多个菜单引用（老的配置方式允许），所以按并集算，不能直接覆盖。
    /// </summary>
    public static async Task SyncPublishRolesAsync(BiDbContext db, long publishId, CancellationToken ct = default)
    {
        var publish = await db.Publishes.FirstOrDefaultAsync(p => p.Id == publishId, ct);
        if (publish == null) return;

        // 同一条发布引用的全部菜单（包括本条之外还有别的菜单挂它的情况）
        var menuIds = await db.Menus.AsNoTracking()
            .Where(m => m.PublishId == publishId)
            .Select(m => m.Id).ToListAsync(ct);

        var roleIds = menuIds.Count == 0
            ? new List<long>()
            : await db.RoleMenus.AsNoTracking()
                .Where(rm => menuIds.Contains(rm.MenuId))
                .Select(rm => rm.RoleId).Distinct().ToListAsync(ct);

        if ((publish.AccessScope ?? "private") != "role" || roleIds.Count == 0)
        {
            if (publish.AllowedRoles != null)
            {
                publish.AllowedRoles = null;
                publish.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
            }
            return;
        }

        var json = JsonSerializer.Serialize(roleIds.OrderBy(x => x));
        if (publish.AllowedRoles != json)
        {
            publish.AllowedRoles = json;
            publish.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>一批菜单里引用到的发布编号（角色管理整表替换后，对这些发布做同步）</summary>
    public static async Task<List<long>> PublishIdsOfMenusAsync(BiDbContext db, IEnumerable<long> menuIds, CancellationToken ct = default)
    {
        var ids = menuIds.Distinct().ToList();
        return ids.Count == 0
            ? new List<long>()
            : await db.Menus.AsNoTracking().Where(m => ids.Contains(m.Id) && m.PublishId != null)
                .Select(m => m.PublishId!.Value).Distinct().ToListAsync(ct);
    }

    /// <summary>
    /// 把菜单挂到另一个父级下会不会成环：沿着新父级往上走，如果走回到自己就是环。
    /// menuId = 0（新建）时永远不成环。
    /// </summary>
    public static async Task<bool> WouldMakeCycleAsync(BiDbContext db, long menuId, long newParentId, CancellationToken ct = default)
    {
        if (menuId <= 0 || newParentId <= 0) return false;
        if (menuId == newParentId) return true;

        var parents = await db.Menus.AsNoTracking().Select(m => new { m.Id, m.ParentId }).ToListAsync(ct);
        var byId = parents.ToDictionary(m => m.Id);
        var current = newParentId;
        var guard = 0;
        while (byId.TryGetValue(current, out var node) && guard++ < 64)
        {
            if (node.Id == menuId) return true;
            if (node.ParentId <= 0) return false;
            current = node.ParentId;
        }
        return false;
    }
}
