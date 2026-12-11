using System.Text.Json;
using Bi.Application.Sql;

namespace Bi.Application.Params;

/// <summary>一个下拉选项（值 + 显示名）。组织树来源的值是组织节点ID（字符串形式）</summary>
public sealed record ParamOption(string Value, string Label);

/// <summary>
/// 参数的值域来源配置（存 bi_param_def.options_config，jsonb）。
/// 四种来源：static（固定列表）/ orgTree（组织机构树）/ datasetField（数据集字段去重值）/ datasetColumns（数据集两列，可级联）。
/// </summary>
public sealed record ParamOptionsConfig
{
    /// <summary>来源种类：static / orgTree / datasetField / datasetColumns</summary>
    public string Source { get; init; } = "static";

    /// <summary>static：固定选项（值 + 显示名）</summary>
    public List<ParamOption> Options { get; init; } = new();

    /// <summary>datasetField / datasetColumns：取值的数据集</summary>
    public long? DatasetId { get; init; }

    /// <summary>datasetField：去重字段；datasetColumns：值列</summary>
    public string? ValueField { get; init; }

    /// <summary>datasetColumns：显示名列（不填 = 用值列）</summary>
    public string? LabelField { get; init; }

    /// <summary>级联：父参数的编码（同时是值域数据集 SQL 里的参数名）；父参数没选值时绑 NULL，SQL 不过滤</summary>
    public string? ParentParam { get; init; }

    public static readonly string[] ValidSources = { "static", "orgTree", "datasetField", "datasetColumns" };

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static ParamOptionsConfig? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<ParamOptionsConfig>(json, JsonOptions); }
        catch { return null; }
    }

    public string Serialize() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>保存前的校验（不含"数据集存在"这种要查库的检查，调用方补）。返回 null 表示通过</summary>
    public static string? Validate(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        var cfg = Parse(json);
        if (cfg == null) return "值域配置不是合法的 JSON";
        if (!ValidSources.Contains(cfg.Source))
            return $"值域来源 \"{cfg.Source}\" 不在支持范围（{string.Join("/", ValidSources)}）";

        switch (cfg.Source)
        {
            case "static":
                if (cfg.Options.Count == 0) return "固定列表至少要有一个选项";
                if (cfg.Options.Count > 500) return $"固定列表最多 500 个选项";
                foreach (var opt in cfg.Options)
                {
                    if (string.IsNullOrWhiteSpace(opt.Value)) return "固定选项存在空的取值";
                    if (opt.Value.Length > 200) return $"固定选项取值 \"{opt.Value[..40]}…\" 过长";
                }
                break;
            case "datasetField":
            case "datasetColumns":
                if (cfg.DatasetId is not > 0) return "数据集来源要选择数据集";
                if (string.IsNullOrWhiteSpace(cfg.ValueField)) return "数据集来源要选择取值字段";
                if (!SqlIdentifier.IsValidName(cfg.ValueField)) return $"取值字段 \"{cfg.ValueField}\" 名字不合法";
                if (cfg.Source == "datasetColumns" && !string.IsNullOrWhiteSpace(cfg.LabelField)
                    && !SqlIdentifier.IsValidName(cfg.LabelField))
                    return $"显示名字段 \"{cfg.LabelField}\" 名字不合法";
                if (!string.IsNullOrWhiteSpace(cfg.ParentParam) && !IsValidParamCode(cfg.ParentParam))
                    return $"级联父参数编码 \"{cfg.ParentParam}\" 不合法（字母开头的字母数字下划线，≤64）";
                break;
        }
        return null;
    }

    /// <summary>参数编码规则：字母或下划线开头，字母数字下划线，1–64（与地址参数 ?f.编码 对齐）</summary>
    public static bool IsValidParamCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 64) return false;
        return char.IsLetter(code[0]) || code[0] == '_';
    }
}

/// <summary>
/// 数据集的 SQL 参数定义（存 bi_dataset.sql_params，jsonb）。SQL 里写 @名字，执行时参数化绑定。
/// 定义了 SQL 参数的数据集只能当"值域"用（下拉选项），不能建图表——见方案 3.5。
/// </summary>
public sealed record DatasetSqlParamDef
{
    /// <summary>参数名（SQL 里的 @名字；也是级联时接收的父参数编码）</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>类型（预留：目前都按字符串绑定）</summary>
    public string Type { get; init; } = "string";

    /// <summary>没有父取值时的默认值（绑定这个；空则绑 NULL）</summary>
    public string? DefaultValue { get; init; }

    /// <summary>说明</summary>
    public string? Description { get; init; }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static List<DatasetSqlParamDef> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new List<DatasetSqlParamDef>();
        try { return JsonSerializer.Deserialize<List<DatasetSqlParamDef>>(json, JsonOptions) ?? new List<DatasetSqlParamDef>(); }
        catch { return new List<DatasetSqlParamDef>(); }
    }

    public static string Serialize(List<DatasetSqlParamDef> defs) => JsonSerializer.Serialize(defs, JsonOptions);

    /// <summary>保存前的校验：JSON 形状、名字合法且不重复、数量上限。返回 null 表示通过</summary>
    public static string? Validate(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        List<DatasetSqlParamDef>? defs;
        try { defs = JsonSerializer.Deserialize<List<DatasetSqlParamDef>>(json, JsonOptions); }
        catch { return "SQL 参数定义不是合法的 JSON 数组"; }
        if (defs == null || defs.Count == 0) return null;
        if (defs.Count > 10) return "SQL 参数最多 10 个";
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in defs)
        {
            if (string.IsNullOrWhiteSpace(d.Name)) return "SQL 参数存在空名字";
            if (!SqlIdentifier.IsValidName(d.Name)) return $"SQL 参数名 \"{d.Name}\" 不合法";
            if (!seen.Add(d.Name)) return $"SQL 参数名 \"{d.Name}\" 重复";
        }
        return null;
    }

    /// <summary>SQL 里声明的 @名字 都要出现在定义里（防止拼 SQL 时被漏绑）。返回第一个没声明的名字</summary>
    public static string? FindUnDeclaredPlaceholder(string sql, List<DatasetSqlParamDef> defs)
    {
        var declared = defs.Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // 把字符串字面量先替换成占位，避免 SQL 文本里的 '部门@dept' 误报
        var placeholder = SqlSafetyValidator.NormalizeForInspectionPublic(sql, out _);
        foreach (System.Text.RegularExpressions.Match m in
            System.Text.RegularExpressions.Regex.Matches(placeholder, @"@([A-Za-z_][A-Za-z0-9_]*)"))
        {
            if (!declared.Contains(m.Groups[1].Value))
                return m.Groups[1].Value;
        }
        return null;
    }

    /// <summary>定义了 SQL 参数的数据集只能当值域用的提示语（图表/AI 各入口共用一句）</summary>
    public const string OptionsOnlyMessage = "该数据集定义了 SQL 参数（供下拉值域用），只能用作筛选取值，不能建图表";

    /// <summary>有没有声明 SQL 参数（决定数据集能不能建图表）</summary>
    public static bool HasSqlParams(string? sqlParamsJson) => Parse(sqlParamsJson).Count > 0;

    /// <summary>
    /// 组装绑定参数：parentValues 里有对应父参数的取值 → 逗号拼接绑定；没有 → 用默认值，再没有 → NULL。
    /// 返回 null 表示该 SQL 没有参数定义，不需要绑定。
    /// </summary>
    public static List<BusinessSqlParam>? Bind(
        string? sqlParamsJson,
        IReadOnlyDictionary<string, List<string>>? parentValues)
    {
        var defs = Parse(sqlParamsJson);
        if (defs.Count == 0) return null;
        var result = new List<BusinessSqlParam>();
        foreach (var d in defs)
        {
            object? value = null;
            if (parentValues != null && parentValues.TryGetValue(d.Name, out var vals) && vals.Count > 0)
                value = string.Join(",", vals); // 多选父参数：逗号拼接的一个字符串，SQL 里自己拆（FIND_IN_SET 等）
            else if (!string.IsNullOrWhiteSpace(d.DefaultValue))
                value = d.DefaultValue;
            result.Add(new BusinessSqlParam(d.Name, value));
        }
        return result;
    }
}
