using System.Text.Json;
using System.Text.Json.Nodes;
using Bi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Bi.Application.Params;

/// <summary>
/// 筛选器的"引用式参数"：面板/报表 config_json 的 filterRoles 里允许出现 {"id":"dept","param":"dept"} 这种引用，
/// 读取时补全成完整定义（名称/控件/默认值/值域来源），保存时还原成纯引用——定义只在参数中心存一份，
/// 改名称、默认值，所有引用处自动跟着变（方案 3.7）。
/// </summary>
public static class ParamFilterRef
{
    /// <summary>补全后条目上标记"来自参数中心"的字段名（前端据此知道这是全局参数，不展示默认值编辑等本地配置）</summary>
    public const string RefFlag = "isGlobal";
    public const string ParamKey = "param";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// 把 configJson 里的参数引用补全成完整筛选器定义（面板/报表详情、门户内容读取时调用）。
    /// 引用的参数已停用/删除时保留原样（前端不渲染没有补全出来的引用条目——补全失败时加 disabled 标记）。
    /// </summary>
    public static async Task<string?> ExpandAsync(
        Bi.Infrastructure.Data.BiDbContext db, string? configJson, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(configJson) || !configJson.Contains(ParamKey)) return configJson;

        JsonObject root;
        try
        {
            var node = JsonNode.Parse(configJson);
            if (node is not JsonObject obj) return configJson;
            root = obj;
        }
        catch { return configJson; }

        if (root["filterRoles"] is not JsonArray roles || roles.Count == 0) return configJson;

        // 一次调用只查一遍参数表
        var defs = await db.ParamDefs.AsNoTracking().ToListAsync(ct);
        var byCode = defs.GroupBy(d => d.Code, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var changed = false;
        for (var i = 0; i < roles.Count; i++)
        {
            if (roles[i] is not JsonObject role || role[ParamKey]?.GetValue<string>() is not { Length: > 0 } code) continue;
            if (!byCode.TryGetValue(code, out var def))
            {
                // 引用的参数没了：标记停用，前端显示成不可用
                role["disabled"] = true;
                changed = true;
                continue;
            }
            roles[i] = BuildExpanded(role, def);
            changed = true;
        }
        if (!changed) return configJson;

        root["filterRoles"] = roles;
        return root.ToJsonString(JsonOptions);
    }

    /// <summary>引用条目 → 完整筛选器定义（保留条目原来的 id，绑定矩阵不受影响）</summary>
    private static JsonObject BuildExpanded(JsonObject original, BiParamDef def)
    {
        var cfg = ParamOptionsConfig.Parse(def.OptionsConfig);
        var expanded = new JsonObject
        {
            ["id"] = original["id"]?.GetValue<string>() ?? def.Code,
            [ParamKey] = def.Code,
            ["label"] = def.Name,
            ["role"] = def.Role,
            ["type"] = def.ControlType,
            ["required"] = def.IsRequired,
            ["multi"] = def.IsMulti,
            ["defaultSource"] = def.DefaultSource,
            ["defaultValue"] = def.DefaultValue,
            [RefFlag] = true,
        };
        // 值域来源 → 前端 FilterRole 的选项来源字段（datasetColumns 对前端是 datasetField + labelField）
        switch (cfg?.Source)
        {
            case "static":
                expanded["optionsSource"] = "static";
                expanded["options"] = new JsonArray(cfg.Options
                    .Select(o => JsonValue.Create(o.Value))
                    .ToArray());
                break;
            case "orgTree":
                expanded["optionsSource"] = "orgTree";
                expanded["parentParam"] = string.IsNullOrWhiteSpace(cfg.ParentParam) ? null : cfg.ParentParam;
                break;
            case "datasetField":
            case "datasetColumns":
                expanded["optionsSource"] = "datasetField";
                expanded["optionsDatasetId"] = cfg.DatasetId;
                expanded["optionsField"] = cfg.ValueField;
                if (cfg.Source == "datasetColumns" && !string.IsNullOrWhiteSpace(cfg.LabelField))
                    expanded["labelField"] = cfg.LabelField;
                expanded["parentParam"] = string.IsNullOrWhiteSpace(cfg.ParentParam) ? null : cfg.ParentParam;
                break;
        }
        return expanded;
    }

    /// <summary>
    /// 保存前的还原：带 isGlobal 标记的条目压缩成纯引用 {"id","param"}，避免把某个时刻的定义快照存回面板/报表。
    /// 其余条目（本地筛选器）原样保留。
    /// </summary>
    public static string? Compress(string? configJson)
    {
        if (string.IsNullOrWhiteSpace(configJson) || !configJson.Contains(RefFlag) && !configJson.Contains(ParamKey))
            return configJson;

        try
        {
            if (JsonNode.Parse(configJson) is not JsonObject root
                || root["filterRoles"] is not JsonArray roles
                || roles.Count == 0) return configJson;

            var changed = false;
            var result = new JsonArray();
            foreach (var node in roles)
            {
                if (node is JsonObject role
                    && (role[RefFlag]?.GetValue<bool>() == true || role[ParamKey] is not null))
                {
                    var code = role[ParamKey]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(code))
                    {
                        result.Add(new JsonObject
                        {
                            ["id"] = role["id"]?.GetValue<string>() ?? code,
                            [ParamKey] = code,
                        });
                        changed = true;
                        continue;
                    }
                }
                result.Add(node?.DeepClone());
            }
            if (!changed) return configJson;
            root["filterRoles"] = result;
            return root.ToJsonString(JsonOptions);
        }
        catch
        {
            // 配置不是合法 JSON：原样返回（保存校验会另行处理）
            return configJson;
        }
    }

    /// <summary>
    /// 这份面板/报表配置是否用到某个参数：筛选器引用了它（条目的 param 等于参数编码），
    /// 或旧式机构/科室筛选器的语义角色就是它（匿名页面上这类筛选器借用同名预置参数的值域）。
    /// 匿名取值的门用：不在门户筛选组里的参数，只要这个发布内容确实在用，也可以取。
    /// </summary>
    public static bool ReferencesParam(string? configJson, string code)
    {
        if (string.IsNullOrWhiteSpace(configJson) || string.IsNullOrWhiteSpace(code)) return false;
        try
        {
            if (JsonNode.Parse(configJson) is not JsonObject root || root["filterRoles"] is not JsonArray roles) return false;
            static bool Is(JsonNode? node, string code)
                => node?.GetValue<string>() is { Length: > 0 } v && string.Equals(v, code, StringComparison.OrdinalIgnoreCase);
            var roleAllowsLegacy = code is "org" or "dept";
            return roles.Any(node => node is JsonObject role
                && (Is(role[ParamKey], code) || (roleAllowsLegacy && Is(role["role"], code))));
        }
        catch
        {
            // 配置不是合法 JSON：按没用到处理
            return false;
        }
    }

    /// <summary>某参数编码被面板/报表的筛选器引用的次数（删除参数前检查用；jsonb 列不能 LIKE，取回内存判断）</summary>
    public static async Task<int> CountReferencesAsync(Bi.Infrastructure.Data.BiDbContext db, string code, CancellationToken ct = default)
    {
        var needle = $"\"{ParamKey}\":\"{code}\"";
        var needleSpaced = $"\"{ParamKey}\": \"{code}\"";
        var panelCount = await db.Panels.AsNoTracking().Select(p => new { p.Id, p.ConfigJson }).ToListAsync(ct);
        var reportCount = await db.Reports.AsNoTracking().Select(r => new { r.Id, r.ConfigJson }).ToListAsync(ct);
        var menuCount = await db.Menus.AsNoTracking().Select(m => new { m.Id, m.ParamCodes }).ToListAsync(ct);
        int Count(IEnumerable<string?> texts) => texts.Count(t => t != null && (t.Contains(needle, StringComparison.Ordinal) || t.Contains(needleSpaced, StringComparison.Ordinal)));
        var fromMenus = menuCount.Count(m => m.ParamCodes != null
            && ParseCodes(m.ParamCodes).Contains(code, StringComparer.OrdinalIgnoreCase));
        return Count(panelCount.Select(p => p.ConfigJson)) + Count(reportCount.Select(r => r.ConfigJson)) + fromMenus;
    }

    /// <summary>解析 JSON 数组字符串；坏格式返回空列表</summary>
    public static List<string> ParseCodes(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new List<string>();
        try { return JsonSerializer.Deserialize<List<string>>(json, JsonOptions) ?? new List<string>(); }
        catch { return new List<string>(); }
    }
}
