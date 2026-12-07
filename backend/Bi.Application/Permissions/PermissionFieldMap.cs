using System.Text.Json;
using Bi.Application.Sql;

namespace Bi.Application.Permissions;

/// <summary>
/// 机构/科室字段声明的通用形状，存在 bi_dataset.permission_fields 和 bi_datasource.permission_fields 两处：
///  - 数据集上写的是数据集的"输出列名"（图表查询在外层过滤）；
///  - 数据源上写的是业务库的"物理列名"（AI 生成的 SQL 按 FROM/JOIN 改写）。
/// 解析不出来一律按"未声明"处理（受数据范围限制的账号默认拒绝），不抛异常。
/// </summary>
public sealed record PermissionFieldMap
{
    /// <summary>机构字段</summary>
    public string? Org { get; init; }

    /// <summary>科室字段</summary>
    public string? Dept { get; init; }

    /// <summary>仅数据源使用：不含机构/科室字段的字典表等，不做行过滤</summary>
    public List<string> ExemptTables { get; init; } = new();

    /// <summary>没有声明任何机构/科室字段</summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(Org) && string.IsNullOrWhiteSpace(Dept);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>解析 JSON；格式不对或内容不合法时返回空声明</summary>
    public static PermissionFieldMap Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new PermissionFieldMap();
        try
        {
            var raw = JsonSerializer.Deserialize<PermissionFieldMap>(json, JsonOptions);
            if (raw == null) return new PermissionFieldMap();
            return new PermissionFieldMap
            {
                Org = CleanField(raw.Org),
                Dept = CleanField(raw.Dept),
                ExemptTables = (raw.ExemptTables ?? new List<string>())
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .Select(t => t.Trim())
                    .Where(t => t.Length <= 128)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList()
            };
        }
        catch
        {
            return new PermissionFieldMap();
        }
    }

    public static string? ToJson(PermissionFieldMap? map)
    {
        if (map == null) return null;
        var normalized = Parse(JsonSerializer.Serialize(map, JsonOptions));
        if (normalized.IsEmpty && normalized.ExemptTables.Count == 0) return null;
        return JsonSerializer.Serialize(normalized, JsonOptions);
    }

    /// <summary>声明内容是否都能安全地写进 SQL（字段名须是合法标识符）</summary>
    public static string? Validate(PermissionFieldMap? map)
    {
        if (map == null) return null;
        if (!string.IsNullOrWhiteSpace(map.Org) && !SqlIdentifier.IsValidName(map.Org)) return "机构字段名不合法（只能是中英文、数字、下划线）";
        if (!string.IsNullOrWhiteSpace(map.Dept) && !SqlIdentifier.IsValidName(map.Dept)) return "科室字段名不合法（只能是中英文、数字、下划线）";
        // permission_fields 列是 varchar(200)
        var json = ToJson(map);
        if (json != null && json.Length > MaxStoredLength) return $"数据权限配置太长（连豁免表在内最多 {MaxStoredLength} 个字符），请减少豁免表";
        return null;
    }

    /// <summary>permission_fields 列的长度上限</summary>
    public const int MaxStoredLength = 200;

    /// <summary>取某一范围维度对应的字段名</summary>
    public string? ColumnFor(string scopeKind) => scopeKind switch
    {
        "org" => CleanField(Org),
        "dept" => CleanField(Dept),
        _ => null
    };

    private static string? CleanField(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length > 128 ? null : trimmed;
    }
}
