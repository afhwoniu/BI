using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Bi.Application.Permissions;

/// <summary>
/// 行级数据过滤条件：约束某个"范围列"（机构列/科室列）上的允许取值。
/// 查询引擎与 AI 执行点把它转换为参数化的过滤条件追加到 SQL。
/// </summary>
public class DataPermissionFilter
{
    /// <summary>约束的列名（由调用方映射到数据集/数据源实际机构列/科室列）</summary>
    public string ColumnName { get; init; } = string.Empty;

    /// <summary>该维度含义（org=机构, dept=科室），用于日志与诊断</summary>
    public string ScopeKind { get; init; } = "org";

    /// <summary>允许的取值集合（该列必须等于其中之一）；空集合=拒绝全部</summary>
    public List<string> AllowedValues { get; init; } = new();

    /// <summary>是否为空条件（空条件不加过滤）</summary>
    public bool IsEmpty => string.IsNullOrEmpty(ColumnName) || AllowedValues.Count == 0;
}

/// <summary>
/// 数据权限服务：按当前用户的角色数据范围规则生产行级过滤条件。
/// </summary>
public interface IDataPermissionService
{
    /// <summary>
    /// 取当前用户的行级过滤条件。返回空列表 = 该用户不受行级限制。
    /// </summary>
    Task<List<DataPermissionFilter>> GetUserFiltersAsync(long? userId, CancellationToken ct = default);
}

/// <summary>
/// 数据权限服务真实实现：按用户角色的数据范围规则生成行级过滤条件。
/// 规则维度：org=按机构（本机构及下级）, dept=按科室；范围模式：subtree/self/values。
/// 未声明权限字段的数据集或数据源，对受限用户默认拒绝（由调用方处理）。
/// </summary>
public class DataPermissionService : IDataPermissionService
{
    private readonly BiDbContext _db;
    private readonly ILogger<DataPermissionService> _logger;

    public DataPermissionService(BiDbContext db, ILogger<DataPermissionService> logger)
    {
        _db = db;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<List<DataPermissionFilter>> GetUserFiltersAsync(long? userId, CancellationToken ct = default)
    {
        if (userId == null || userId <= 0)
            return new List<DataPermissionFilter>();

        var user = await _db.SysUsers
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role).ThenInclude(r => r!.DataRules)
            .FirstOrDefaultAsync(u => u.Id == userId, ct);

        if (user == null || !user.IsEnabled) return new List<DataPermissionFilter>();

        var allRules = user.UserRoles
            .Where(ur => ur.Role != null && ur.Role.IsEnabled)
            .SelectMany(ur => ur.Role!.DataRules)
            .ToList();

        if (allRules.Count == 0)
            return new List<DataPermissionFilter>(); // 无规则 = 不限制（管理员/查看全量角色）

        // 按维度合并取值（org 和 dept 分开收集，同维度取并集）
        var orgValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var deptValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool restrictOrg = false, restrictDept = false;

        foreach (var rule in allRules)
        {
            if (rule.ScopeKind == "org")
            {
                restrictOrg = true;
                CollectValues(rule, user.OrgId, orgValues, ct);
            }
            else if (rule.ScopeKind == "dept")
            {
                restrictDept = true;
                CollectValues(rule, user.OrgId, deptValues, ct);
            }
        }

        var result = new List<DataPermissionFilter>();
        if (restrictOrg)
        {
            result.Add(new DataPermissionFilter
            {
                ColumnName = "__org__", // 由调用方映射到数据集/数据源实际机构列
                ScopeKind = "org",
                AllowedValues = orgValues.ToList()
            });
        }
        if (restrictDept)
        {
            result.Add(new DataPermissionFilter
            {
                ColumnName = "__dept__",
                ScopeKind = "dept",
                AllowedValues = deptValues.ToList()
            });
        }
        return result;
    }

    /// <summary>
    /// 根据规则模式收集允许取值。
    /// subtree：从用户的 OrgId 收集本机构及所有下级机构的 data_values。
    /// self：仅本机构/科室的 data_values。
    /// values：直接从规则读取 AllowedValues JSON。
    /// </summary>
    private void CollectValues(DataRule rule, long? userOrgId, HashSet<string> target, CancellationToken ct)
    {
        switch (rule.ScopeMode)
        {
            case "values":
                // 指定取值：直接从规则 JSON 解析
                if (!string.IsNullOrEmpty(rule.AllowedValues))
                {
                    try
                    {
                        var values = System.Text.Json.JsonSerializer.Deserialize<List<string>>(rule.AllowedValues);
                        if (values != null) foreach (var v in values) target.Add(v);
                    }
                    catch { /* JSON 解析失败忽略 */ }
                }
                break;

            case "subtree":
            case "self":
                // 从组织树收集
                if (userOrgId.HasValue)
                {
                    var orgIds = new List<long> { userOrgId.Value };
                    if (rule.ScopeMode == "subtree")
                    {
                        // 递归收集下级机构
                        var childIds = CollectChildOrgIds(userOrgId.Value, ct);
                        orgIds.AddRange(childIds);
                    }
                    foreach (var org in _db.Orgs.Where(o => orgIds.Contains(o.Id) && o.DataValues != null))
                    {
                        try
                        {
                            var values = System.Text.Json.JsonSerializer.Deserialize<List<string>>(org.DataValues!);
                            if (values != null) foreach (var v in values) target.Add(v);
                        }
                        catch { }
                    }
                }
                break;
        }
    }

    private List<long> CollectChildOrgIds(long parentId, CancellationToken ct)
    {
        var result = new List<long>();
        var queue = new Queue<long>();
        queue.Enqueue(parentId);
        while (queue.Count > 0)
        {
            var pid = queue.Dequeue();
            var children = _db.Orgs.Where(o => o.ParentId == pid).Select(o => o.Id).ToList();
            foreach (var childId in children)
            {
                if (!result.Contains(childId))
                {
                    result.Add(childId);
                    queue.Enqueue(childId);
                }
            }
        }
        return result;
    }
}
