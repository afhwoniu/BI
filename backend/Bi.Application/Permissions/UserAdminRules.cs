using System.Text.RegularExpressions;

namespace Bi.Application.Permissions;

/// <summary>
/// 用户与角色管理的校验规则，以及"不能把最后一个能管用户的人弄没了"的保护（纯函数，便于单元测试）。
/// </summary>
public static class UserAdminRules
{
    public const int MinPasswordLength = 6;
    public const int MaxPasswordLength = 64;

    /// <summary>常见弱口令（含曾经写在登录页上的默认密码）</summary>
    private static readonly HashSet<string> WeakPasswords = new(StringComparer.OrdinalIgnoreCase)
    {
        "123456", "1234567", "12345678", "123456789", "1234567890", "111111", "000000", "666666", "888888",
        "password", "admin", "admin123", "qwerty", "abc123", "1qaz2wsx", "a123456", "aa123456", "123123", "520520",
    };

    private static readonly Regex UsernameRegex = new(@"^[\w@.-]{2,32}$", RegexOptions.Compiled);
    private static readonly Regex RoleCodeRegex = new(@"^[a-z][a-z0-9_]{1,31}$", RegexOptions.Compiled);

    /// <summary>校验新密码：必填、6–64 位、不含空白、不与用户名相同、不是常见弱口令。通过返回 null。</summary>
    public static string? ValidatePassword(string? password, string? username)
    {
        if (string.IsNullOrEmpty(password)) return "请设置密码";
        if (password.Length < MinPasswordLength) return $"密码长度不能少于 {MinPasswordLength} 位";
        if (password.Length > MaxPasswordLength) return $"密码长度不能超过 {MaxPasswordLength} 位";
        if (password.Any(char.IsWhiteSpace)) return "密码不能包含空白字符";
        if (!string.IsNullOrWhiteSpace(username) && string.Equals(password.Trim(), username.Trim(), StringComparison.OrdinalIgnoreCase))
            return "密码不能与用户名相同";
        if (WeakPasswords.Contains(password.Trim())) return "密码过于简单，请换一个（不能是 123456、admin123 这类常见密码）";
        return null;
    }

    /// <summary>用户名：2–32 位，字母/数字/下划线/@/./-</summary>
    public static string? ValidateUsername(string? username)
    {
        var name = (username ?? string.Empty).Trim();
        if (!UsernameRegex.IsMatch(name)) return "用户名需为 2–32 位，只能包含字母、数字、下划线和 @ . -";
        return null;
    }

    /// <summary>姓名：可不填，填写时不超过 32 个字符</summary>
    public static string? ValidateRealName(string? realName)
        => realName != null && realName.Trim().Length > 32 ? "姓名不能超过 32 个字符" : null;

    /// <summary>角色编码：小写字母开头，2–32 位，小写字母/数字/下划线</summary>
    public static string? ValidateRoleCode(string? code)
    {
        var value = (code ?? string.Empty).Trim();
        if (!RoleCodeRegex.IsMatch(value)) return "角色编码需为 2–32 位，以字母开头，只能包含小写字母、数字和下划线";
        return null;
    }

    /// <summary>校验一组权限码并归一；不在目录里的返回错误</summary>
    public static string? ValidatePermissions(IEnumerable<string?>? codes, out List<string> normalized)
    {
        normalized = new List<string>();
        if (codes == null) return null;
        foreach (var code in codes)
        {
            if (!PermissionCatalog.TryNormalize(code, out var item))
                return $"未知的权限码：{code}";
            if (!normalized.Contains(item, StringComparer.OrdinalIgnoreCase)) normalized.Add(item);
        }
        return null;
    }

    /// <summary>数据规则的输入形状</summary>
    public sealed record DataRuleInput(string? ScopeKind, string? ScopeMode, List<string>? AllowedValues);

    public const int MaxDataRuleValues = 500;

    /// <summary>校验角色的数据规则并归一：维度 org/dept；模式 subtree/self/values；指定取值时 1–500 个非空字符串</summary>
    public static string? ValidateDataRules(IEnumerable<DataRuleInput>? rules, out List<(string ScopeKind, string ScopeMode, List<string> Values)> normalized)
    {
        normalized = new List<(string, string, List<string>)>();
        if (rules == null) return null;
        foreach (var rule in rules)
        {
            var kind = (rule?.ScopeKind ?? string.Empty).Trim().ToLowerInvariant();
            if (kind is not ("org" or "dept")) return "数据范围的维度只能是机构（org）或科室（dept）";

            var mode = (rule?.ScopeMode ?? string.Empty).Trim().ToLowerInvariant();
            if (mode is not ("subtree" or "self" or "values")) return "数据范围的模式只能是本机构及下级（subtree）、仅本节点（self）或指定取值（values）";

            var values = new List<string>();
            if (mode == "values")
            {
                values = (rule!.AllowedValues ?? new List<string>())
                    .Where(v => !string.IsNullOrWhiteSpace(v))
                    .Select(v => v.Trim())
                    .Where(v => v.Length <= 200)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (values.Count == 0) return "指定取值的数据范围至少要填一个取值";
                if (values.Count > MaxDataRuleValues) return $"单个规则的取值不能超过 {MaxDataRuleValues} 个";
            }
            normalized.Add((kind, mode, values));
        }
        return null;
    }

    /// <summary>一个"用户-角色"对应关系是否让这个用户具备用户与角色的管理能力</summary>
    public static bool GrantsUserManage(bool roleEnabled, string? permissionsJson)
        => roleEnabled && PermissionCatalog.Satisfies(PermissionCatalog.ParsePermissions(permissionsJson), PermissionCodes.UserManage);

    /// <summary>当前库里全部"用户-角色"对应关系</summary>
    public sealed record UserRoleRow(long UserId, bool UserEnabled, long RoleId, bool RoleEnabled, string? PermissionsJson);

    /// <summary>
    /// 现在还能管理用户与角色的启用账号。
    /// excludeUserId：预判"停用/删除某个用户之后"；overrideRole：预判"修改某个角色的权限或停用它之后"。
    /// </summary>
    public static HashSet<long> UserManagers(
        IEnumerable<UserRoleRow> rows, long? excludeUserId = null, (long RoleId, bool Enabled, string? PermissionsJson)? overrideRole = null)
    {
        var result = new HashSet<long>();
        foreach (var row in rows)
        {
            if (!row.UserEnabled || row.UserId == excludeUserId) continue;
            var roleEnabled = row.RoleEnabled;
            var permissions = row.PermissionsJson;
            if (overrideRole is { } o && o.RoleId == row.RoleId)
            {
                roleEnabled = o.Enabled;
                permissions = o.PermissionsJson;
            }
            if (GrantsUserManage(roleEnabled, permissions)) result.Add(row.UserId);
        }
        return result;
    }

    /// <summary>某个角色授予的权限里，是否有调用者自己都没有的（不能把自己没有的权限授给别人）</summary>
    public static bool Exceeds(IReadOnlyCollection<string> callerPermissions, IEnumerable<string> rolePermissions)
    {
        if (callerPermissions.Contains(PermissionCatalog.All, StringComparer.OrdinalIgnoreCase)) return false;
        return rolePermissions.Any(code => !PermissionCatalog.Satisfies(callerPermissions, code));
    }

    /// <summary>改角色权限时只看"新增"的部分：原来就有、这次没动的权限不算越权</summary>
    public static IEnumerable<string> NewlyAdded(IEnumerable<string> before, IEnumerable<string> after)
    {
        var old = new HashSet<string>(before, StringComparer.OrdinalIgnoreCase);
        return after.Where(code => !old.Contains(code));
    }
}
