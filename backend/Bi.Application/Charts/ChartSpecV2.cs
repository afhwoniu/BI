using System.Text.Json;

namespace Bi.Application.Charts;

/// <summary>
/// 图表定义 v2（存于 bi_chart.config_json，带 "version": 2 标记）。
/// 旧版（无 version）由 ChartSpecMigrator 自动转换为 v2。
/// </summary>
public class ChartSpecV2
{
    /// <summary>定义版本，恒为 2</summary>
    public int Version { get; set; } = 2;

    /// <summary>图表标题（空则用图表名）</summary>
    public string? Title { get; set; }

    /// <summary>行维度（X轴/分类），0-2 个；第 1 个为分组维度</summary>
    public List<ChartSpecDimension> Dimensions { get; set; } = new();

    /// <summary>系列拆分维度（二级维度，可选）：其每个取值成为一条系列</summary>
    public ChartSpecDimension? SeriesDimension { get; set; }

    /// <summary>度量列表（1-N 个）</summary>
    public List<ChartSpecMeasure> Measures { get; set; } = new();

    /// <summary>图表级预筛选（保存于图表定义，随查询生效）</summary>
    public List<ChartSpecFilter> Filters { get; set; } = new();

    /// <summary>排序</summary>
    public ChartSpecSort? Sort { get; set; }

    /// <summary>TOP N</summary>
    public ChartSpecTopN? TopN { get; set; }

    /// <summary>同环比配置</summary>
    public ChartSpecCompare? Compare { get; set; }

    /// <summary>样式</summary>
    public ChartSpecStyle Style { get; set; } = new();

    /// <summary>点击行为（阶段6 下钻与明细）；空 = 沿用面板联动</summary>
    public ChartSpecClick? Click { get; set; }

    /// <summary>表格配置（图表类型为 table 时生效）；空 = 基本表</summary>
    public ChartSpecTable? Table { get; set; }
}

/// <summary>
/// 表格配置。四种形态（Mode）：
///  matrix 基本表-矩阵：连续表格、完整细边框；
///  split  基本表-分体：表头与表体之间留间距，无外框和竖线，只有横向细分隔线；
///  group  分组表格：行维度纵向合并，上级分组后带小计行；
///  pivot  交叉表格：行维度 × 列维度（系列维度）× 度量。
/// </summary>
public class ChartSpecTable
{
    /// <summary>matrix / split / group / pivot（其它值按 matrix）</summary>
    public string Mode { get; set; } = "matrix";

    /// <summary>末尾显示合计行</summary>
    public bool ShowTotal { get; set; } = false;

    /// <summary>分组表格：每个上级分组后显示小计行（需要至少 2 个行维度）</summary>
    public bool ShowSubtotal { get; set; } = true;

    /// <summary>斑马纹</summary>
    public bool Zebra { get; set; } = false;

    /// <summary>交叉表格：列维度的取值上限（5-60），超出并入"其他"</summary>
    public int MaxColumns { get; set; } = 60;

    /// <summary>交叉表格：每个度量后显示行合计列</summary>
    public bool ShowRowTotal { get; set; } = true;

    /// <summary>第一列显示序号：数据行从 1 开始编号，小计、合计行空着</summary>
    public bool ShowRowNumber { get; set; } = false;

    /// <summary>列设置（按度量别名）</summary>
    public List<ChartSpecTableColumn> Columns { get; set; } = new();

    /// <summary>条件格式（按度量别名）</summary>
    public List<ChartSpecTableRule> Rules { get; set; } = new();

    public static string NormalizeMode(string? mode)
    {
        var m = (mode ?? string.Empty).Trim().ToLowerInvariant();
        return m is "matrix" or "split" or "group" or "pivot" ? m : "matrix";
    }
}

/// <summary>表格的列设置</summary>
public class ChartSpecTableColumn
{
    /// <summary>度量别名（对应 measures[].alias）</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>上级表头分组名（空 = 不分组）</summary>
    public string? Group { get; set; }

    /// <summary>不显示这一列（导出时也不导出）</summary>
    public bool Hidden { get; set; } = false;

    /// <summary>列宽（像素，空 = 自动）</summary>
    public int? Width { get; set; }

    /// <summary>left / right / center（空：度量右对齐、其余左对齐）</summary>
    public string? Align { get; set; }
}

/// <summary>
/// 表格的条件格式（按度量别名；交叉表里作用于该度量的各个列）。
/// 数据条、色阶只看数据行（合计不应撑大刻度）；阈值高亮对小计、合计行同样生效。
/// </summary>
public class ChartSpecTableRule
{
    /// <summary>度量别名</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>dataBar 数据条 / colorScale 色阶 / highlight 阈值高亮</summary>
    public string Type { get; set; } = "dataBar";

    /// <summary>颜色：数据条、色阶的主色；高亮时的文字颜色</summary>
    public string? Color { get; set; }

    /// <summary>高亮的比较方式：大于、大于等于、小于、小于等于、等于、不等于、between（介于）</summary>
    public string? Operator { get; set; }

    /// <summary>高亮的阈值（between 时是下限）</summary>
    public double? Value { get; set; }

    /// <summary>高亮 between 的上限</summary>
    public double? Value2 { get; set; }

    /// <summary>色阶的低端颜色；高亮时的背景色</summary>
    public string? BgColor { get; set; }
}

/// <summary>
/// 点击行为配置。一次点击 = 产生一组参数值：
///  - linkage：面板内其他图表按角色筛选（默认行为）
///  - drill：本图表沿路径下钻（月 → 日，机构 → 科室 → 医生），前端带面包屑
///  - navigate：跳转面板/报表/URL，按映射带参数
///  - detail：查看明细（明细数据集 + 字段对应），统一明细接口执行
/// </summary>
public class ChartSpecClick
{
    /// <summary>linkage / drill / navigate / detail；空视为 linkage</summary>
    public string? Action { get; set; }

    /// <summary>下钻路径（维度字段序列，含日期粒度）；drill 时必填，首级应与行维度一致</summary>
    public List<ChartSpecDimension> DrillPath { get; set; } = new();

    /// <summary>查看明细的配置</summary>
    public ChartSpecDetail? Detail { get; set; }

    /// <summary>跳转配置</summary>
    public ChartSpecNavigate? Navigate { get; set; }
}

/// <summary>明细配置：明细数据集与字段对应</summary>
public class ChartSpecDetail
{
    /// <summary>明细数据集（一条 = 一行明细）</summary>
    public long DatasetId { get; set; }

    /// <summary>图表字段 → 明细数据集字段；空 = 同名字段自动对应</summary>
    public Dictionary<string, string> Mappings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>跳转配置</summary>
public class ChartSpecNavigate
{
    /// <summary>panel / report / url</summary>
    public string Type { get; set; } = "panel";

    /// <summary>面板/报表 id，或完整 URL（url 类型）</summary>
    public string Target { get; set; } = string.Empty;

    /// <summary>点击的维度字段 → 目标页面的筛选角色ID：把类目值带成目标页 f.&lt;roleId&gt;=值</summary>
    public Dictionary<string, string> ParamMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>维度定义</summary>
public class ChartSpecDimension
{
    /// <summary>物理字段名（必须是数据集输出列）</summary>
    public string Field { get; set; } = string.Empty;

    /// <summary>显示别名（默认取字段中文名）</summary>
    public string? Alias { get; set; }

    /// <summary>日期粒度：year/quarter/month/week/day；仅日期字段设置</summary>
    public string? Granularity { get; set; }
}

/// <summary>度量定义</summary>
public class ChartSpecMeasure
{
    /// <summary>物理字段名；"*" 表示计数（配合 agg=count）；formula 度量忽略此字段</summary>
    public string Field { get; set; } = string.Empty;

    /// <summary>显示别名</summary>
    public string? Alias { get; set; }

    /// <summary>聚合：sum/count/count_distinct/avg/max/min/formula（阶段7 计算度量）</summary>
    public string Agg { get; set; } = "sum";

    /// <summary>
    /// 计算度量的公式（agg=formula 时）：对其他度量的聚合值做四则运算，
    /// 度量用 [[度量别名]] 引用（如 [[总费用]] / NULLIF([[就诊人次]], 0)）。始终按当前粒度重新聚合。
    /// </summary>
    public string? Formula { get; set; }

    /// <summary>数值格式</summary>
    public ChartSpecFormat? Format { get; set; }
}

/// <summary>数值格式</summary>
public class ChartSpecFormat
{
    /// <summary>number=数值, percent=百分比</summary>
    public string Type { get; set; } = "number";

    /// <summary>小数位（0-4）；空 = 自动（显示时最多 2 位）</summary>
    public int? Decimals { get; set; }

    /// <summary>单位后缀（如 "万元"）</summary>
    public string? Unit { get; set; }
}

/// <summary>图表预筛选</summary>
public class ChartSpecFilter
{
    public string Field { get; set; } = string.Empty;
    public string Operator { get; set; } = "=";
    public object? Value { get; set; }
    public bool Enabled { get; set; } = true;
}

/// <summary>排序定义</summary>
public class ChartSpecSort
{
    /// <summary>排序对象："dimension"（按第一维度）或度量字段名/度量别名</summary>
    public string Field { get; set; } = "";

    /// <summary>asc/desc</summary>
    public string Dir { get; set; } = "desc";
}

/// <summary>TOP N</summary>
public class ChartSpecTopN
{
    public bool Enabled { get; set; }

    /// <summary>保留前 N 行（1-100）</summary>
    public int Count { get; set; } = 10;

    /// <summary>剩余行合并为一行"其他"</summary>
    public bool ShowOther { get; set; } = true;
}

/// <summary>同环比配置</summary>
public class ChartSpecCompare
{
    public bool YoyEnabled { get; set; }
    public bool MomEnabled { get; set; }

    /// <summary>日期字段（参与同环比对比的物理列）</summary>
    public string? DateField { get; set; }

    /// <summary>对比粒度：year/quarter/month/week/day（环比区间推算依据）</summary>
    public string Granularity { get; set; } = "month";
}

/// <summary>样式</summary>
public class ChartSpecStyle
{
    public bool ShowLegend { get; set; } = true;
    public bool ShowLabel { get; set; }

    /// <summary>柱/条堆叠</summary>
    public bool Stack { get; set; }

    /// <summary>自定义色板（空=默认色板）</summary>
    public List<string> Colors { get; set; } = new();

    /// <summary>X轴标签旋转角度（0/30/45/90）</summary>
    public int XAxisRotate { get; set; }

    /// <summary>Y轴名称</summary>
    public string? YAxisName { get; set; }

    /// <summary>仪表盘量程上限（空或<=0 用渲染端默认 100）</summary>
    public double? GaugeMax { get; set; }
}

/// <summary>
/// ChartSpec v2 解析：读取 configJson，自动识别并迁移旧版定义。
/// </summary>
public static class ChartSpecV2Parser
{
    public static ChartSpecV2 Parse(string? configJson) => ParseCore(configJson, out _);

    /// <summary>
    /// 解析图表定义；定义非法（不是 JSON、字段类型不对等）时返回 false 并给出原因，调用方据此直接报错。
    /// 不能悄悄当成空定义去查——预览会退化成"无可用维度/度量"的基础数据，看不出是定义写坏了。
    /// </summary>
    public static bool TryParse(string? configJson, out ChartSpecV2 spec, out string? error)
    {
        spec = ParseCore(configJson, out error);
        return error == null;
    }

    private static ChartSpecV2 ParseCore(string? configJson, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(configJson) || configJson == "{}")
            return new ChartSpecV2();

        try
        {
            using var doc = JsonDocument.Parse(configJson);
            var isV2 = doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("version", out var ver)
                && ver.TryGetInt32(out var v) && v >= 2;

            if (isV2)
            {
                var spec = JsonSerializer.Deserialize<ChartSpecV2>(configJson, JsonOpts);
                return spec ?? new ChartSpecV2();
            }
            return ChartSpecMigrator.MigrateFromV1(doc.RootElement);
        }
        catch (JsonException ex)
        {
            error = $"图表定义无法解析：{ex.Message}";
            return new ChartSpecV2();
        }
    }

    public static string Serialize(ChartSpecV2 spec)
        => JsonSerializer.Serialize(spec, JsonOpts);

    internal static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };
}

/// <summary>
/// 旧版图表配置 → ChartSpec v2 迁移器。
/// 旧版形状：{ dimensions:[{field,alias}], measures:[{field,alias,aggType}], preFilters:[{field,operator,value,enabled}], compare?:{...}, title? }
/// 还有 AI 保存的简版：{ dimensions:[{field,alias}], measures:[{field,alias,aggType}], title? }（save-as-chart）。
/// </summary>
public static class ChartSpecMigrator
{
    public static ChartSpecV2 MigrateFromV1(JsonElement root)
    {
        var spec = new ChartSpecV2();

        if (root.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String)
            spec.Title = title.GetString();

        if (root.TryGetProperty("dimensions", out var dims) && dims.ValueKind == JsonValueKind.Array)
        {
            foreach (var d in dims.EnumerateArray())
            {
                var field = d.TryGetProperty("field", out var f) ? f.GetString() : null;
                if (string.IsNullOrWhiteSpace(field)) continue;
                var alias = d.TryGetProperty("alias", out var a) ? a.GetString() : null;
                spec.Dimensions.Add(new ChartSpecDimension { Field = field, Alias = alias });
            }
        }

        if (root.TryGetProperty("measures", out var ms) && ms.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in ms.EnumerateArray())
            {
                var field = m.TryGetProperty("field", out var f) ? f.GetString() : null;
                if (string.IsNullOrWhiteSpace(field)) continue;
                var alias = m.TryGetProperty("alias", out var a) ? a.GetString() : null;
                var agg = m.TryGetProperty("aggType", out var ag) ? ag.GetString()
                    : m.TryGetProperty("agg", out var ag2) ? ag2.GetString() : "sum";
                spec.Measures.Add(new ChartSpecMeasure { Field = field, Alias = alias, Agg = agg ?? "sum" });
            }
        }

        if (root.TryGetProperty("preFilters", out var pf) && pf.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in pf.EnumerateArray())
            {
                var field = f.TryGetProperty("field", out var ff) ? ff.GetString() : null;
                if (string.IsNullOrWhiteSpace(field)) continue;
                spec.Filters.Add(new ChartSpecFilter
                {
                    Field = field,
                    Operator = f.TryGetProperty("operator", out var op) ? op.GetString() ?? "=" : "=",
                    Value = f.TryGetProperty("value", out var v) ? (object?)v.Clone() : null,
                    Enabled = !f.TryGetProperty("enabled", out var en) || en.ValueKind != JsonValueKind.False
                });
            }
        }

        if (root.TryGetProperty("compare", out var cmp) && cmp.ValueKind == JsonValueKind.Object)
        {
            spec.Compare = new ChartSpecCompare
            {
                YoyEnabled = cmp.TryGetProperty("yoyEnabled", out var y) && y.ValueKind == JsonValueKind.True,
                MomEnabled = cmp.TryGetProperty("momEnabled", out var mo) && mo.ValueKind == JsonValueKind.True,
                DateField = cmp.TryGetProperty("dateField", out var df) ? df.GetString() : null,
                Granularity = cmp.TryGetProperty("dateGranularity", out var g) ? g.GetString() ?? "month" : "month"
            };
        }

        return spec;
    }
}
