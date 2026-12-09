namespace Bi.Application.Charts;

/// <summary>
/// 表格条件格式的判定（纯函数）。页面渲染器与导出按同一套规则：
/// 规则按度量别名作用到列上（交叉表里一个度量的各个列取值都算）；
/// 数据条、色阶只看数据行（合计不应撑大刻度）；阈值高亮对小计、合计行同样生效。
/// </summary>
public static class TableRules
{
    public const string DataBar = "dataBar";
    public const string ColorScale = "colorScale";
    public const string Highlight = "highlight";

    /// <summary>数据条、色阶的默认主色（渲染器默认色板的首色）</summary>
    public const string DefaultColor = "#5470C6";

    /// <summary>色阶默认的低端颜色</summary>
    public const string DefaultScaleLow = "#EEF3FF";

    /// <summary>高亮没有填任何颜色时的默认文字颜色</summary>
    public const string DefaultHighlight = "#F56C6C";

    public static string NormalizeType(string? type)
    {
        var t = (type ?? string.Empty).Trim();
        if (t.Equals(ColorScale, StringComparison.OrdinalIgnoreCase)) return ColorScale;
        if (t.Equals(Highlight, StringComparison.OrdinalIgnoreCase)) return Highlight;
        return DataBar;
    }

    /// <summary>规则是否作用在这一列上（按度量别名；序号列、维度列没有度量别名）</summary>
    public static bool AppliesTo(ChartSpecTableRule rule, ChartTableColumn? column)
        => column != null && !string.IsNullOrWhiteSpace(rule.Key)
            && string.Equals(rule.Key.Trim(), column.MeasureKey, StringComparison.OrdinalIgnoreCase);

    /// <summary>阈值是否命中（空值不调用；没填阈值的规则不命中）</summary>
    public static bool Matches(ChartSpecTableRule rule, decimal value)
    {
        // 阈值按双精度比较：极大的 double 换成 decimal 会溢出
        var v = (double)value;
        var a = rule.Value;
        var b = rule.Value2;
        return (rule.Operator ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            ">" or "gt" => a != null && v > a.Value,
            ">=" or "gte" => a != null && v >= a.Value,
            "<" or "lt" => a != null && v < a.Value,
            "<=" or "lte" => a != null && v <= a.Value,
            "=" or "==" or "eq" => a != null && v == a.Value,
            "!=" or "<>" or "ne" => a != null && v != a.Value,
            "between" => a != null && b != null && v >= a.Value && v <= b.Value,
            _ => false
        };
    }

    /// <summary>在色阶上的位置（0 到 1）：按这一列数据行的最小值、最大值算；全部相同按满格</summary>
    public static double ScalePosition(decimal value, decimal min, decimal max)
        => max > min ? Math.Clamp((double)(value - min) / (double)(max - min), 0, 1) : 1;

    /// <summary>"#RRGGBB"（或带透明度的 8 位）→ RGB；写得不合法返回 null</summary>
    public static byte[]? HexToRgb(string? hex)
    {
        var s = (hex ?? string.Empty).Trim().TrimStart('#');
        if (s.Length == 8) s = s[..6];
        if (s.Length != 6) return null;
        for (var i = 0; i < 6; i++)
            if (!Uri.IsHexDigit(s[i])) return null;
        return [Convert.ToByte(s[..2], 16), Convert.ToByte(s[2..4], 16), Convert.ToByte(s[4..6], 16)];
    }

    /// <summary>
    /// 数据条、色阶的高端颜色 = 主色掺 60%：纯色压在数字上，字看不清。
    /// 页面渲染器按同样的比例调（浅色底上等于向白色调淡）。
    /// </summary>
    public const double TintRatio = 0.6;

    private static readonly byte[] White = [255, 255, 255];

    /// <summary>主色向白色调淡（ratio 是主色占的比例）</summary>
    public static byte[] Blend(byte[] color, double ratio)
    {
        ratio = Math.Clamp(ratio, 0, 1);
        return new[]
        {
            (byte)Math.Round(White[0] + (color[0] - White[0]) * ratio),
            (byte)Math.Round(White[1] + (color[1] - White[1]) * ratio),
            (byte)Math.Round(White[2] + (color[2] - White[2]) * ratio)
        };
    }

    /// <summary>色阶的两端颜色</summary>
    public static (byte[] Low, byte[] High) ScaleColors(ChartSpecTableRule rule)
        => (HexToRgb(rule.BgColor) ?? HexToRgb(DefaultScaleLow)!, Blend(HexToRgb(rule.Color) ?? HexToRgb(DefaultColor)!, TintRatio));

    /// <summary>高亮的文字色、背景色；两个都没填时文字用默认色</summary>
    public static (byte[]? Font, byte[]? Fill) HighlightColors(ChartSpecTableRule rule)
    {
        var font = HexToRgb(rule.Color);
        var fill = HexToRgb(rule.BgColor);
        return (font ?? (fill == null ? HexToRgb(DefaultHighlight) : null), fill);
    }
}
