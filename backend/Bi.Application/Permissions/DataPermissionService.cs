using System.Text.Json;
using System.Text.RegularExpressions;
using Bi.Application.Sql;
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
    /// <summary>占位列名（由调用方映射到数据集/数据源实际的机构列/科室列）</summary>
    public string ColumnName { get; init; } = string.Empty;

    /// <summary>该维度含义（org=机构, dept=科室）</summary>
    public string ScopeKind { get; init; } = "org";

    /// <summary>允许的取值集合（该列必须等于其中之一）</summary>
    public List<string> AllowedValues { get; init; } = new();

    /// <summary>没有任何可访问的取值 = 拒绝全部。这不是"不加过滤"，调用方必须按拒绝处理。</summary>
    public bool DenyAll => AllowedValues.Count == 0;
}

/// <summary>
/// 数据权限服务：按当前用户的角色数据范围规则生产行级过滤条件。
/// </summary>
public interface IDataPermissionService
{
    /// <summary>
    /// 取当前用户的行级过滤条件。返回空列表 = 该用户不受行级限制。
    /// 列表非空时每一项都必须落到查询上（包括取值为空的项，那是"拒绝全部"）。
    /// </summary>
    Task<List<DataPermissionFilter>> GetUserFiltersAsync(long? userId, CancellationToken ct = default);
}

/// <summary>
/// 数据权限服务真实实现：按用户角色的数据范围规则生成行级过滤条件。
/// 规则维度：org=按机构, dept=按科室；范围模式：subtree（本机构及下级）/ self（仅本节点）/ values（指定取值）。
/// 同一维度多条规则取并集；一个用户的所有启用角色都没有规则 = 不限制。
/// </summary>
public class DataPermissionService : IDataPermissionService
{
    private readonly BiDbContext _db;
    private readonly ILogger<DataPermissionService> _logger;
    private readonly Dictionary<long, List<DataPermissionFilter>> _memo = new();

    public DataPermissionService(BiDbContext db, ILogger<DataPermissionService> logger)
    {
        _db = db;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<List<DataPermissionFilter>> GetUserFiltersAsync(long? userId, CancellationToken ct = default)
    {
        // 匿名访问（公开分享的门户）没有行级限制
        if (userId is null || userId <= 0) return new List<DataPermissionFilter>();

        // 注册为 scoped：同一个请求内（功能权限校验 + 多个执行点）只算一次
        if (_memo.TryGetValue(userId.Value, out var cached)) return new List<DataPermissionFilter>(cached);

        List<DataPermissionFilter> result;
        var user = await _db.SysUsers
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new
            {
                u.IsEnabled,
                u.OrgId,
                Rules = u.UserRoles
                    .Where(ur => ur.Role != null && ur.Role.IsEnabled)
                    .SelectMany(ur => ur.Role!.DataRules)
                    .Select(r => new RuleInput(r.ScopeKind, r.ScopeMode, r.AllowedValues))
                    .ToList()
            })
            .FirstOrDefaultAsync(ct);

        if (user == null)
        {
            // 用户不存在：按"没有任何可访问数据"处理，而不是放行
            result = new List<DataPermissionFilter> { new DataPermissionFilter { ScopeKind = "org", ColumnName = "__org__" } };
        }
        else if (!user.IsEnabled || user.Rules.Count == 0)
        {
            // 已禁用的账号到不了这里（令牌校验已拦截）；没有任何规则 = 不限制
            result = new List<DataPermissionFilter>();
        }
        else
        {
            List<OrgInput> orgs = new();
            if (user.Rules.Any(r => r.ScopeMode is "subtree" or "self"))
            {
                orgs = await _db.Orgs
                    .AsNoTracking()
                    .Select(o => new OrgInput(o.Id, o.ParentId, o.DataValues))
                    .ToListAsync(ct);
            }
            result = Build(user.OrgId, user.Rules, orgs);
        }

        _memo[userId.Value] = result;
        return new List<DataPermissionFilter>(result);
    }

    /// <summary>角色数据规则的原始信息</summary>
    public sealed record RuleInput(string ScopeKind, string ScopeMode, string? AllowedValuesJson);

    /// <summary>组织节点的原始信息（id / 父节点 / 业务取值 JSON）</summary>
    public sealed record OrgInput(long Id, long ParentId, string? DataValuesJson);

    /// <summary>
    /// 由规则算出过滤条件（纯函数）。org 与 dept 两个维度各自取所有规则的并集；
    /// 规则里取不到任何值时，该维度仍是"受限制但没有可访问取值"（AllowedValues 为空）。
    /// </summary>
    public static List<DataPermissionFilter> Build(long? userOrgId, IReadOnlyList<RuleInput> rules, IReadOnlyList<OrgInput>? orgs)
    {
        var result = new List<DataPermissionFilter>();
        if (rules == null || rules.Count == 0) return result;
        orgs ??= Array.Empty<OrgInput>();

        var childIds = new Dictionary<long, List<long>>();
        var valuesByOrg = new Dictionary<long, List<string>>();
        foreach (var org in orgs)
        {
            if (!childIds.TryGetValue(org.ParentId, out var children)) childIds[org.ParentId] = children = new List<long>();
            children.Add(org.Id);
            valuesByOrg[org.Id] = ParseValues(org.DataValuesJson);
        }

        foreach (var kind in new[] { "org", "dept" })
        {
            var kindRules = rules.Where(r => string.Equals(r.ScopeKind, kind, StringComparison.OrdinalIgnoreCase)).ToList();
            if (kindRules.Count == 0) continue;

            var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rule in kindRules)
            {
                if (string.Equals(rule.ScopeMode, "values", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var v in ParseValues(rule.AllowedValuesJson)) values.Add(v);
                }
                else if (string.Equals(rule.ScopeMode, "subtree", StringComparison.OrdinalIgnoreCase)
                         || string.Equals(rule.ScopeMode, "self", StringComparison.OrdinalIgnoreCase))
                {
                    if (!userOrgId.HasValue) continue;
                    var queue = new Queue<long>();
                    var visited = new HashSet<long>();
                    queue.Enqueue(userOrgId.Value);
                    while (queue.Count > 0)
                    {
                        var id = queue.Dequeue();
                        if (!visited.Add(id)) continue;
                        if (valuesByOrg.TryGetValue(id, out var orgValues))
                            foreach (var v in orgValues) values.Add(v);
                        if (rule.ScopeMode.Equals("subtree", StringComparison.OrdinalIgnoreCase)
                            && childIds.TryGetValue(id, out var children))
                            foreach (var child in children) queue.Enqueue(child);
                    }
                }
            }

            result.Add(new DataPermissionFilter
            {
                ColumnName = kind == "org" ? "__org__" : "__dept__",
                ScopeKind = kind,
                AllowedValues = values.OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToList()
            });
        }
        return result;
    }

    private static readonly Regex IntegerLike = new(@"^-?\d{1,18}$", RegexOptions.Compiled);

    /// <summary>解析取值 JSON 数组：去空白、去空串；格式不对时返回空列表（= 拒绝全部）</summary>
    public static List<string> ParseValues(string? json)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            var items = JsonSerializer.Deserialize<List<string>>(json);
            if (items == null) return result;
            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item)) continue;
                var value = item.Trim();
                if (value.Length > 200) continue;
                result.Add(value);
            }
        }
        catch
        {
            // 取值格式不对：按没有取值处理
        }
        return result;
    }

    /// <summary>取值全是整数写法时按 long 传参（PG 的整数列不接受文本参数），否则按字符串传</summary>
    public static bool IsAllInteger(IEnumerable<string> values) => values.Any() && values.All(v => IntegerLike.IsMatch(v));

    /// <summary>数据集字段的底层类型是否整数类型</summary>
    public static bool IsIntegerType(string? dataType)
    {
        if (string.IsNullOrWhiteSpace(dataType)) return false;
        var type = dataType.Trim().ToLowerInvariant();
        return type is "integer" or "int" or "int4" or "int2" or "int8" or "smallint" or "bigint" or "tinyint"
            or "int16" or "int32" or "int64" or "largeint" or "mediumint" or "short" or "long";
    }

    /// <summary>取值 → 参数值</summary>
    public static object ToParameterValue(string value, bool asInteger)
    {
        if (asInteger && long.TryParse(value, out var number)) return number;
        return value;
    }
}
