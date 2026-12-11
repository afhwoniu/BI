using System.Text.Json;
using Bi.Application.Permissions;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Bi.Application.Charts;

/// <summary>
/// 阶段5 参数统一：图表查询入口直接收 params，由服务端解析成字段筛选。
/// 一次解析覆盖面板、报表、单独图表页、门户、大屏——它们只负责收集"哪个角色填了什么值"。
/// </summary>

/// <summary>一个参数的取值（来源：URL/页面筛选器/API 调用方）。机构、科室传 sys_org 节点 id。</summary>
public sealed record ChartParamInput
{
    /// <summary>参数标识（面板/报表的筛选角色 id），仅用于提示与默认取值</summary>
    public string Key { get; init; } = string.Empty;

    /// <summary>语义角色：time / org / dept / doctor / patient / custom</summary>
    public string Role { get; init; } = "custom";

    /// <summary>手动绑定的物理字段（面板/报表的绑定矩阵）；不传则按数据集的参数字段映射自动匹配</summary>
    public string? Field { get; init; }

    public JsonElement? Value { get; init; }

    /// <summary>必填：取不到值（含默认值）时返回"待选择"，不查询全量</summary>
    public bool Required { get; init; }

    /// <summary>默认值来源：fixed / currentUserOrg / currentUserDept / currentMonth</summary>
    public string? DefaultSource { get; init; }

    /// <summary>DefaultSource=fixed 时的默认值（多值用逗号分隔）</summary>
    public string? DefaultValue { get; init; }

    public string? Label { get; init; }
}

/// <summary>解析结果：追加到外部筛选的条件 + 待选择提示 + 跳过说明；Error 非空时调用方必须拒绝查询</summary>
public sealed record ChartParamOutcome
{
    public List<ChartFilterSpec> Filters { get; init; } = new();
    public List<string> Pending { get; init; } = new();
    public List<string> Hints { get; init; } = new();

    /// <summary>解析失败原因（参数越权、节点不存在等）；可变：解析过程中逐个设置</summary>
    public string? Error { get; set; }

    public bool HasPending => Pending.Count > 0;
}

/// <summary>
/// 数据集上的"参数字段映射"：角色 → 输出列。存 bi_dataset.param_schema（jsonb，原先只存未用）。
/// 格式：{"roles":[{"key":"time","field":"charge_time"},{"key":"doctor","field":"doctor_name"}]}。
/// 机构/科室不填时回落到数据权限的机构列/科室列，时间不填时回落到第一个日期角色字段——
/// 所以常见数据集一个都不用填。
/// </summary>
public sealed record DatasetParamMap
{
    public const int MaxRoles = 20;
    private static readonly HashSet<string> StandardRoles = new(StringComparer.OrdinalIgnoreCase)
        { "time", "org", "dept", "doctor", "patient" };

    private IReadOnlyDictionary<string, string> Fields { get; init; } = new Dictionary<string, string>();

    public string? FieldFor(string roleKey)
        => Fields.TryGetValue((roleKey ?? string.Empty).Trim().ToLowerInvariant(), out var field) ? field : null;

    public static readonly DatasetParamMap Empty = new();

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static DatasetParamMap Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Empty;
        try
        {
            var raw = JsonSerializer.Deserialize<ParamMapDto>(json, JsonOptions);
            if (raw?.Roles == null) return Empty;
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in raw.Roles)
            {
                var key = (entry.Key ?? string.Empty).Trim().ToLowerInvariant();
                var field = (entry.Field ?? string.Empty).Trim();
                if (key.Length > 0 && field.Length > 0 && !fields.ContainsKey(key)) fields[key] = field;
            }
            return new DatasetParamMap { Fields = fields };
        }
        catch
        {
            return Empty;
        }
    }

    /// <summary>保存前的校验：JSON 形状、取值合法性。返回 null 表示通过。</summary>
    public static string? Validate(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        ParamMapDto? raw;
        try
        {
            raw = JsonSerializer.Deserialize<ParamMapDto>(json, JsonOptions);
        }
        catch
        {
            return "参数字段映射不是合法的 JSON";
        }
        if (raw?.Roles == null) return null;
        if (raw.Roles.Count > MaxRoles) return $"参数字段映射最多 {MaxRoles} 条";

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in raw.Roles)
        {
            var key = (entry.Key ?? string.Empty).Trim();
            var field = (entry.Field ?? string.Empty).Trim();
            if (key.Length == 0) return "参数字段映射里存在空的参数角色";
            if (key.Length > 64) return $"参数角色 \"{key}\" 过长（最多 64 个字符）";
            if (!seen.Add(key)) return $"参数角色 \"{key}\" 重复";
            if (field.Length == 0) return $"参数角色 \"{key}\" 没有选择字段";
            if (!SqlIdentifier.IsValidName(field)) return $"参数角色 \"{key}\" 的字段名 \"{field}\" 不合法";
            if (field.Length > 128) return $"参数角色 \"{key}\" 的字段名过长";
        }
        return null;
    }

    private sealed class ParamMapDto
    {
        public List<ParamEntryDto>? Roles { get; set; }
    }

    private sealed class ParamEntryDto
    {
        public string? Key { get; set; }
        public string? Field { get; set; }
    }
}

/// <summary>参数解析的纯函数核心（不碰数据库；组织行与用户数据范围由调用方取好传入）</summary>
public static class ChartParamCore
{
    /// <summary>
    /// 把参数取值解析成字段筛选。
    /// org/dept 传节点 id：展开"本节点及下级"，翻译成业务取值（data_values 的并集），
    /// 并核对不超出当前账号的数据范围——越出即拒绝，不做交集。
    /// </summary>
    public static ChartParamOutcome Resolve(
        IReadOnlyList<ChartParamInput> inputs,
        DatasetParamMap paramMap,
        IReadOnlyCollection<string> datasetColumns,
        PermissionFieldMap permissionMap,
        string? defaultTimeField,
        IReadOnlyList<DataPermissionService.OrgInput> orgs,
        IReadOnlyList<DataPermissionFilter> userFilters,
        long? userOrgId,
        IReadOnlyList<DatasetField>? datasetFields = null)
    {
        var outcome = new ChartParamOutcome();
        var columns = new HashSet<string>(
            datasetColumns.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()),
            StringComparer.OrdinalIgnoreCase);

        foreach (var raw in inputs ?? Array.Empty<ChartParamInput>())
        {
            if (raw == null) continue;
            var role = NormalizeRole(raw.Role);
            var label = string.IsNullOrWhiteSpace(raw.Label) ? raw.Key : raw.Label!;

            var field = ResolveField(raw, role, paramMap, columns, permissionMap, defaultTimeField, outcome, label);
            if (field == null) continue;

            // ---------- 取值：显式取值 > 默认值 ----------
            var hasExplicit = HasValue(raw.Value);
            List<string> values;
            if (hasExplicit)
            {
                var (parsed, error) = ParseValues(raw.Value!.Value, role);
                if (error != null)
                {
                    outcome.Error = $"{label}：{error}";
                    return outcome;
                }
                values = parsed;
            }
            else
            {
                var (defaultValue, defaultError) = ResolveDefault(raw, role, userOrgId);
                if (defaultError != null)
                {
                    outcome.Error = defaultError;
                    return outcome;
                }
                values = defaultValue;
                if (values.Count == 0)
                {
                    if (raw.Required)
                    {
                        outcome.Pending.Add(label);
                        continue;
                    }
                    outcome.Hints.Add($"参数「{label}」未填写，未生效");
                    continue;
                }
            }

            if (values.Count == 0)
            {
                if (raw.Required) { outcome.Pending.Add(label); continue; }
                outcome.Hints.Add($"参数「{label}」未填写，未生效");
                continue;
            }

            // ---------- 按角色落成筛选 ----------
            switch (role)
            {
                case "time":
                {
                    var start = values.Count > 0 ? values[0] : null;
                    var end = values.Count > 1 ? values[1] : values[0];
                    if (start == null || end == null || !DateTime.TryParse(start, out var s) || !DateTime.TryParse(end, out var e))
                    {
                        outcome.Hints.Add($"参数「{label}」的日期无法解析（期望 2026-02-01 或 2026-02-01,2026-02-28），已忽略");
                        continue;
                    }
                    if (s > e) (s, e) = (e, s);
                    // 含开始日、含结束日全天：落成 >= 开始日 且 < 结束日次日。
                    // 以前是 BETWEEN 结束日当天零点，带时分秒的列会漏掉结束日白天的数据（"今日/本月/今年"都受影响）。
                    // 拆成两条独立条件后，查询引擎的日期区间提取（同环比平移用）按参数名各取一条，平移语义不变。
                    outcome.Filters.Add(new ChartFilterSpec
                    {
                        Field = field,
                        Operator = ">=",
                        Value = JsonSerializer.SerializeToElement(s.Date.ToString("yyyy-MM-dd"))
                    });
                    outcome.Filters.Add(new ChartFilterSpec
                    {
                        Field = field,
                        Operator = "<",
                        Value = JsonSerializer.SerializeToElement(e.Date.AddDays(1).ToString("yyyy-MM-dd"))
                    });
                    break;
                }
                case "org":
                case "dept":
                {
                    // 取值两种形态：数字 = 组织节点ID（展开本节点及下级再翻译），非数字 = 直接是业务取值（点击联动传类目值）
                    var nodeIds = new List<long>();
                    var directValues = new List<string>();
                    foreach (var v in values)
                    {
                        if (long.TryParse(v, out var id) && id > 0) nodeIds.Add(id);
                        else directValues.Add(v);
                    }

                    List<string> translated = directValues;
                    if (nodeIds.Count > 0)
                    {
                        var (fromNodes, missing, _) = TranslateOrgValues(nodeIds, orgs);
                        if (missing.Count > 0)
                        {
                            outcome.Error = $"{label}：组织节点不存在或已被删除";
                            return outcome;
                        }
                        if (fromNodes.Count == 0 && directValues.Count == 0)
                        {
                            outcome.Error = $"{label}：所选组织（含下级）没有配置业务取值，无法过滤数据。请在\"组织机构\"里为相应节点填写业务取值";
                            return outcome;
                        }
                        translated = fromNodes.Concat(directValues).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    }

                    // 数据范围核对：越出即拒绝
                    var scopeFilter = userFilters?.FirstOrDefault(f =>
                        string.Equals(f.ScopeKind, role, StringComparison.OrdinalIgnoreCase));
                    if (scopeFilter != null)
                    {
                        var allowed = new HashSet<string>(scopeFilter.AllowedValues, StringComparer.OrdinalIgnoreCase);
                        if (scopeFilter.DenyAll || translated.Any(v => !allowed.Contains(v)))
                        {
                            outcome.Error = $"参数「{label}」超出了您可访问的数据范围，已拒绝查询";
                            return outcome;
                        }
                    }

                    outcome.Filters.Add(BuildValuesFilter(field, translated, IntegerColumn(field, translated, datasetFields)));
                    break;
                }
                default:
                {
                    outcome.Filters.Add(BuildValuesFilter(field, values, IntegerColumn(field, values, datasetFields)));
                    break;
                }
            }
        }

        return outcome;
    }

    // ---------- 字段解析 ----------

    private static string? ResolveField(
        ChartParamInput input, string role, DatasetParamMap paramMap, HashSet<string> columns,
        PermissionFieldMap permissionMap, string? defaultTimeField, ChartParamOutcome outcome, string label)
    {
        string? field;
        var explicitField = !string.IsNullOrWhiteSpace(input.Field);
        if (explicitField)
        {
            field = input.Field!.Trim();
            if (!SqlIdentifier.IsValidName(field) || !columns.Contains(field))
            {
                outcome.Error = $"参数「{label}」绑定的字段 \"{field}\" 不是数据集的输出列，请检查绑定设置";
                return null;
            }
            return field;
        }

        field = role switch
        {
            "org" => paramMap.FieldFor("org") ?? permissionMap.Org,
            "dept" => paramMap.FieldFor("dept") ?? permissionMap.Dept,
            "time" => paramMap.FieldFor("time") ?? defaultTimeField,
            "doctor" => paramMap.FieldFor("doctor"),
            "patient" => paramMap.FieldFor("patient"),
            _ => paramMap.FieldFor(input.Key)
        };

        if (string.IsNullOrWhiteSpace(field) || !SqlIdentifier.IsValidName(field) || !columns.Contains(field))
        {
            if (input.Required)
                outcome.Pending.Add(label);
            else
                outcome.Hints.Add($"参数「{label}」没有可用的字段（数据集未声明，也未手动绑定），已忽略");
            return null;
        }
        return field;
    }

    private static string NormalizeRole(string? role)
    {
        var value = (role ?? "custom").Trim().ToLowerInvariant();
        return value is "time" or "org" or "dept" or "doctor" or "patient" ? value : "custom";
    }

    private static bool HasValue(JsonElement? value)
    {
        if (value == null) return false;
        var el = value.Value;
        return el.ValueKind switch
        {
            JsonValueKind.Undefined => false,
            JsonValueKind.Null => false,
            JsonValueKind.String => !string.IsNullOrWhiteSpace(el.GetString()),
            JsonValueKind.Array => el.EnumerateArray().Any(x => x.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)),
            _ => true
        };
    }

    /// <summary>取值统一成字符串列表：字符串按逗号拆分（时间区间、多选粘贴都靠它），数组逐个取</summary>
    private static (List<string> Values, string? Error) ParseValues(JsonElement value, string role)
    {
        var result = new List<string>();
        void addScalar(JsonElement el)
        {
            switch (el.ValueKind)
            {
                case JsonValueKind.String:
                    var text = el.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        if (role == "time" || role == "org" || role == "dept")
                            result.AddRange(text.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0));
                        else
                            result.Add(text.Trim());
                    }
                    break;
                case JsonValueKind.Number:
                    result.Add(el.GetRawText());
                    break;
                case JsonValueKind.True or JsonValueKind.False:
                    result.Add(el.GetBoolean() ? "true" : "false");
                    break;
            }
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray()) addScalar(item);
        }
        else addScalar(value);

        return (result, null);
    }

    private static (List<string> Values, string? Error) ResolveDefault(ChartParamInput input, string role, long? userOrgId)
    {
        // 「当前用户」两类要查账号所属组织，在这里单独解析（其余规则交给 ParamDefaultValue 纯函数）
        switch ((input.DefaultSource ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "currentuserorg" or "currentuserdept":
                if (role is not ("org" or "dept"))
                    return (new List<string>(), $"参数「{input.Label ?? input.Key}」的默认值来源是当前用户组织，但参数角色不是机构/科室");
                if (userOrgId is null or <= 0)
                    return (new List<string>(), "当前账号没有所属组织，无法应用\"当前用户组织\"默认值");
                return (new List<string> { userOrgId.Value.ToString() }, null);
            default:
                return Bi.Application.Params.ParamDefaultValue.Resolve(input.DefaultSource, input.DefaultValue, role, DateTime.Today);
        }
    }

    /// <summary>节点 id → 本节点及下级（环安全）→ 各节点业务取值的并集。missing=节点不存在；noValues=没有任何业务取值的选中节点（仅用于提示，父节点靠下级取值是常态）</summary>
    public static (List<string> Values, HashSet<long> Missing, HashSet<long> NoValues) TranslateOrgValues(
        IReadOnlyList<long> nodeIds, IReadOnlyList<DataPermissionService.OrgInput> orgs)
    {
        var byId = orgs.ToDictionary(o => o.Id, o => o);
        var children = new Dictionary<long, List<long>>();
        foreach (var org in orgs)
        {
            if (org.ParentId > 0)
            {
                if (!children.TryGetValue(org.ParentId, out var list)) children[org.ParentId] = list = new();
                list.Add(org.Id);
            }
        }

        var visited = new HashSet<long>();
        var missing = new HashSet<long>();
        foreach (var id in nodeIds)
        {
            if (!byId.ContainsKey(id)) { missing.Add(id); continue; }
            // 本节点及下级（BFS，环安全）
            var queue = new Queue<long>();
            queue.Enqueue(id);
            visited.Add(id);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (!children.TryGetValue(current, out var kids)) continue;
                foreach (var kid in kids)
                {
                    if (visited.Add(kid)) queue.Enqueue(kid);
                }
            }
        }

        var values = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in visited)
        {
            foreach (var v in ParseOrgValues(byId[id].DataValuesJson))
            {
                if (seen.Add(v)) values.Add(v);
            }
        }

        var noValues = new HashSet<long>(nodeIds.Where(id => byId.ContainsKey(id)
            && ParseOrgValues(byId[id].DataValuesJson).Count == 0));
        return (values, missing, noValues);
    }

    /// <summary>组织业务取值解析：容忍字符串数组与数字数组（整数编码的组织列）；坏格式按没有取值处理</summary>
    private static List<string> ParseOrgValues(string? json)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            var el = JsonSerializer.Deserialize<JsonElement>(json);
            if (el.ValueKind != JsonValueKind.Array) return result;
            foreach (var item in el.EnumerateArray())
            {
                var text = item.ValueKind switch
                {
                    JsonValueKind.String => item.GetString(),
                    JsonValueKind.Number => item.GetRawText(),
                    _ => null
                };
                if (!string.IsNullOrWhiteSpace(text)) result.Add(text.Trim());
            }
        }
        catch
        {
            // 取值格式不对：按没有取值处理
        }
        return result;
    }

    /// <summary>组装取值筛选：单值 =（值用标量，引擎的 = 分支不认数组），多值 in；整数列传数字参数（PG 的整数列不接受文本参数）</summary>
    private static ChartFilterSpec BuildValuesFilter(string field, List<string> values, bool asInteger)
    {
        IEnumerable<object> typed = values;
        if (asInteger)
        {
            var numbers = values.Select(v => long.TryParse(v, out var n) ? (object?)n : null).ToList();
            if (numbers.All(n => n != null)) typed = numbers.Select(n => n!).ToList();
        }
        var list = typed.ToList();
        return new ChartFilterSpec
        {
            Field = field,
            Operator = list.Count == 1 ? "=" : "in",
            Value = JsonSerializer.SerializeToElement(list.Count == 1 ? list[0] : list)
        };
    }

    /// <summary>解析出的字段在数据集里是不是整数类型的列，且这批取值全是整数（整数列传数字参数，PG 的整数列不接受文本参数）</summary>
    private static bool IntegerColumn(string field, List<string> values, IReadOnlyList<DatasetField>? datasetFields)
    {
        var dataType = datasetFields?
            .FirstOrDefault(f => string.Equals(f.FieldName?.Trim(), field, StringComparison.OrdinalIgnoreCase))?.DataType;
        return DataPermissionService.IsIntegerType(dataType) && DataPermissionService.IsAllInteger(values);
    }
}

/// <summary>
/// 数据集的"角色 → 字段"映射（机构/科室取权限列兜底、时间取第一个日期角色字段、其余取参数字段映射）。
/// 图表查询结果带给前端：点击联动时据此把维度字段翻译成语义角色（跨数据集联动）。
/// </summary>
public static class ChartParamRoleMap
{
    public static Dictionary<string, string> Build(Dataset dataset)
    {
        var map = DatasetParamMap.Parse(dataset.ParamSchema);
        var permissionMap = PermissionFieldMap.Parse(dataset.PermissionFields);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void set(string role, string? field)
        {
            if (!string.IsNullOrWhiteSpace(field) && SqlIdentifier.IsValidName(field)) result[role] = field;
        }
        set("time", map.FieldFor("time") ?? dataset.Fields.FirstOrDefault(f => string.Equals(f.Role, "date", StringComparison.OrdinalIgnoreCase))?.FieldName);
        set("org", map.FieldFor("org") ?? permissionMap.Org);
        set("dept", map.FieldFor("dept") ?? permissionMap.Dept);
        set("doctor", map.FieldFor("doctor"));
        set("patient", map.FieldFor("patient"));
        return result;
    }
}

/// <summary>
/// 参数解析服务：负责取组织行等数据库数据，解析本身在 <see cref="ChartParamCore"/>（纯函数，可单测）。
/// </summary>
public sealed class ChartParamResolver(Bi.Infrastructure.Data.BiDbContext db)
{
    /// <param name="userFilters">当前账号的数据范围（图表路径已经取过，直接传入复用）</param>
    /// <param name="userId">当前账号的 ID（匿名访问为空）。「当前用户所在机构」的默认值按它查出账号所属的组织节点</param>
    public async Task<ChartParamOutcome> ResolveAsync(
        IReadOnlyList<ChartParamInput>? inputs, Dataset dataset,
        IReadOnlyList<DataPermissionFilter> userFilters, long? userId, CancellationToken ct = default)
    {
        if (inputs == null || inputs.Count == 0) return new ChartParamOutcome();

        bool hasRole(ChartParamInput i, string role) => string.Equals((i.Role ?? string.Empty).Trim(), role, StringComparison.OrdinalIgnoreCase);
        bool hasSource(ChartParamInput i, string source) => string.Equals((i.DefaultSource ?? string.Empty).Trim(), source, StringComparison.OrdinalIgnoreCase);
        bool wantsUserOrg(ChartParamInput i) => hasSource(i, "currentUserOrg") || hasSource(i, "currentUserDept");

        var needsOrgs = inputs.Any(i => hasRole(i, "org") || hasRole(i, "dept") || wantsUserOrg(i));
        var orgs = needsOrgs
            ? await db.Orgs.AsNoTracking()
                .Select(o => new DataPermissionService.OrgInput(o.Id, o.ParentId, o.DataValues))
                .ToListAsync(ct)
            : new List<DataPermissionService.OrgInput>();

        // 「当前用户所在机构」：取账号所属的组织节点 ID。
        // 这里以前直接把账号 ID 当成组织 ID 传下去，只有两者恰好相等时才碰巧对；界面会预填真实机构，所以平时看不出来，
        // 一旦请求不带值、靠服务端兜底，就会按错误的节点解析（多半报"节点不存在"）。只有真的用到这个默认值时才查一次账号。
        long? userOrgId = null;
        if (userId is > 0 && inputs.Any(wantsUserOrg))
            userOrgId = await db.SysUsers.AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => u.OrgId)
                .FirstOrDefaultAsync(ct);

        var map = DatasetParamMap.Parse(dataset.ParamSchema);
        // 计算字段也可以是参数的目标字段
        var columns = dataset.Fields.Select(f => f.FieldName)
            .Concat(DatasetCalcFields.Parse(dataset.CalcFields).Select(f => f.Name))
            .ToList();
        var permissionMap = PermissionFieldMap.Parse(dataset.PermissionFields);
        var defaultTimeField = dataset.Fields
            .FirstOrDefault(f => string.Equals(f.Role, "date", StringComparison.OrdinalIgnoreCase))?.FieldName;

        return ChartParamCore.Resolve(inputs, map, columns, permissionMap, defaultTimeField, orgs, userFilters, userOrgId,
            dataset.Fields.ToList());
    }
}
