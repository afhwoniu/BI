using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bi.Application.Portal;

/// <summary>
/// 发布记录的有效性检查（门户菜单、分享链接共用）：
/// 发布停用、已过期、指向的面板/报表/图表已被删除的，都不该再出现在门户菜单里。
/// </summary>
public static class PublishChecks
{
    /// <summary>发布是否已过期（没设过期时间 = 不过期）</summary>
    public static bool IsExpired(BiPublish publish)
        => publish.ExpireAt.HasValue && publish.ExpireAt < DateTime.UtcNow;

    /// <summary>
    /// 批量判断哪些发布指向的对象还存在（面板/报表/图表按各自的表查一次，避免逐条查库）。
    /// 返回「对象还存在」的发布编号集合。
    /// </summary>
    public static async Task<HashSet<long>> ExistingObjectPublishIdsAsync(
        BiDbContext db, IEnumerable<BiPublish> publishes, CancellationToken ct = default)
    {
        var result = new HashSet<long>();
        var list = publishes.Where(p => p.Id > 0).DistinctBy(p => p.Id).ToList();
        if (list.Count == 0) return result;

        foreach (var group in list.GroupBy(p => p.ObjectType))
        {
            var ids = group.Select(p => p.ObjectId).Distinct().ToList();
            var existing = group.Key switch
            {
                "panel" => await db.Panels.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct),
                "report" => await db.Reports.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct),
                "chart" => await db.Charts.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct),
                _ => new List<long>()
            };
            var existingSet = existing.ToHashSet();
            foreach (var p in group.Where(p => existingSet.Contains(p.ObjectId)))
                result.Add(p.Id);
        }
        return result;
    }

    /// <summary>单个发布指向的对象是否存在（发布前的校验用）</summary>
    public static async Task<bool> ObjectExistsAsync(BiDbContext db, string objectType, long objectId, CancellationToken ct = default)
        => objectType switch
        {
            "panel" => await db.Panels.AsNoTracking().AnyAsync(p => p.Id == objectId, ct),
            "report" => await db.Reports.AsNoTracking().AnyAsync(r => r.Id == objectId, ct),
            "chart" => await db.Charts.AsNoTracking().AnyAsync(c => c.Id == objectId, ct),
            _ => false
        };

    /// <summary>发布对象类型对应的查看权限码（校验发布的人自己能不能看到这个对象）</summary>
    public static string? ViewPermissionOf(string objectType) => objectType switch
    {
        "panel" => Bi.Application.Permissions.PermissionCodes.PanelView,
        "report" => Bi.Application.Permissions.PermissionCodes.ReportView,
        "chart" => Bi.Application.Permissions.PermissionCodes.ChartView,
        _ => null
    };
}
