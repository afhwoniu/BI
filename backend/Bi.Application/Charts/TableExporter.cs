using System.Text;
using NPOI.HSSF.Util;
using NPOI.OpenXmlFormats.Spreadsheet;
using NPOI.SS.UserModel;
using NPOI.SS.Util;
using NPOI.XSSF.UserModel;

namespace Bi.Application.Charts;

/// <summary>表头的一格</summary>
public sealed record TableHeaderCell(string Label, int ColSpan, int RowSpan);

/// <summary>
/// 表格导出：Excel（.xlsx，多级表头、纵向合并、小计/合计样式）与 CSV（UTF-8 带 BOM，Excel 打开中文不乱码；两层表头拼成"上级-本列"）。
/// </summary>
public static class TableExporter
{
    /// <summary>一次导出的最大行数（再多的数据请先加筛选）</summary>
    public const int MaxExportRows = 50_000;

    /// <summary>
    /// 表头行：有上级分组时是两层（上行 = 分组名横跨它的列，没有分组的列上行直接纵向占两行），否则一层。
    /// 前端渲染器按同样的规则由列定义推出来。
    /// </summary>
    public static List<List<TableHeaderCell>> BuildHeaderRows(IReadOnlyList<ChartTableColumn> columns)
    {
        if (!columns.Any(c => !string.IsNullOrEmpty(c.Group)))
            return new List<List<TableHeaderCell>> { columns.Select(c => new TableHeaderCell(c.Label, 1, 1)).ToList() };

        var top = new List<TableHeaderCell>();
        var second = new List<TableHeaderCell>();
        var i = 0;
        while (i < columns.Count)
        {
            var group = columns[i].Group;
            if (string.IsNullOrEmpty(group))
            {
                top.Add(new TableHeaderCell(columns[i].Label, 1, 2));
                i++;
                continue;
            }
            var j = i;
            while (j < columns.Count && string.Equals(columns[j].Group, group, StringComparison.Ordinal)) j++;
            top.Add(new TableHeaderCell(group, j - i, 1));
            for (var k = i; k < j; k++) second.Add(new TableHeaderCell(columns[k].Label, 1, 1));
            i = j;
        }
        return new List<List<TableHeaderCell>> { top, second };
    }

    // ---------- Excel ----------

    /// <summary>工作簿里的一张表；<see cref="Notes"/> 是表上方的说明行，第一行是标题，其余是小字说明</summary>
    public sealed record XlsxSheet(string Name, IReadOnlyList<string> Notes, ChartTableResult Table, IReadOnlyList<ChartSpecTableRule>? Rules = null);

    /// <param name="rules">图表定义里的条件格式：数据条、色阶、阈值高亮跟着导出，和页面上看到的一致</param>
    public static byte[] ToXlsx(ChartTableResult table, string? title, IReadOnlyList<ChartSpecTableRule>? rules = null)
        => ToXlsxWorkbook([new XlsxSheet(SafeSheetName(title), string.IsNullOrWhiteSpace(title) ? [] : [title!], table, rules)]);

    /// <summary>多张表放进同一个工作簿，每张表一个 Sheet（报表导出用）；Sheet 名重复时自动加序号</summary>
    public static byte[] ToXlsxWorkbook(IReadOnlyList<XlsxSheet> sheets)
    {
        var wb = new XSSFWorkbook();
        var dxfRegistered = false;
        try
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in sheets)
            {
                var rules = (source.Rules ?? []).Where(r => !string.IsNullOrWhiteSpace(r.Key)).ToList();
                var name = SafeSheetName(source.Name);
                for (var n = 2; !used.Add(name); n++) name = SafeSheetName($"{source.Name}({n})");
                // NPOI 写出的条件格式规则带着 dxfId="0"，却没在样式表里登记这个样式差异：styles.xml 里没有 dxfs 时，
                // Excel 打开会报"发现不可读取的内容"。先补一个空的样式差异占住 0 号位（数据条、色阶画在规则自己身上，用不到它）。
                // 样式差异登记在整个工作簿上：多 Sheet 只需补一次，每个 Sheet 各补一次会多出空记录
                if (!dxfRegistered && rules.Any(r => TableRules.NormalizeType(r.Type) != TableRules.Highlight))
                {
                    wb.GetStylesSource().PutDxf(new CT_Dxf());
                    dxfRegistered = true;
                }
                WriteSheet(wb, name, source.Notes, source.Table, rules);
            }

            using var ms = new MemoryStream();
            wb.Write(ms, leaveOpen: true);
            return ms.ToArray();
        }
        finally
        {
            wb.Close();
        }
    }

    private static void WriteSheet(XSSFWorkbook wb, string sheetName, IReadOnlyList<string> notes, ChartTableResult table,
        IReadOnlyList<ChartSpecTableRule> rules)
    {
        var columns = table.Columns.Where(c => !c.Hidden).ToList();
        // 原列号 → 显示列号（隐藏的列是 -1）
        var visible = new int[table.Columns.Count];
        for (var i = 0; i < visible.Length; i++) visible[i] = table.Columns[i].Hidden ? -1 : columns.IndexOf(table.Columns[i]);

        var sheet = wb.CreateSheet(sheetName)!;
        var styles = new StyleCache(wb);
        var widths = new int[Math.Max(columns.Count, 1)];
        for (var c = 0; c < columns.Count; c++) widths[c] = columns[c].Width is { } px ? Math.Clamp(px / 7, 6, 80) : 0;
        void Note(int col, string? text)
        {
            if (text == null) return;
            widths[col] = Math.Max(widths[col], Math.Min(60, DisplayWidth(text) + 2));
        }

        var rowIdx = 0;
        // 表上方的说明行：第一行是标题，其余是小字说明（所在页、筛选条件等），都横跨整张表
        foreach (var note in notes)
        {
            var text = SafeText(note);
            if (text.Length == 0) continue;
            var r = sheet.CreateRow(rowIdx);
            var cell = r.CreateCell(0);
            cell.SetCellValue(text);
            cell.CellStyle = rowIdx == 0
                ? styles.Get(FontKind.Title, FillKind.None, null, HorizontalAlignment.Left, BorderKind.None)
                : styles.Get(FontKind.Note, FillKind.None, null, HorizontalAlignment.Left, BorderKind.None);
            if (columns.Count > 1) sheet.AddMergedRegion(new CellRangeAddress(rowIdx, rowIdx, 0, columns.Count - 1));
            rowIdx++;
        }

        // 表头
        var headStyle = styles.Get(FontKind.Bold, FillKind.Header, null, HorizontalAlignment.Center, BorderKind.Grid);
        // 上一层纵向跨下来的格占着的列：这一层不放新的表头格，但要补一个带边框的空格
        var held = new bool[columns.Count];
        foreach (var headerRow in BuildHeaderRows(columns))
        {
            var r = sheet.CreateRow(rowIdx);
            r.HeightInPoints = 20;
            var col = 0;
            foreach (var h in headerRow)
            {
                while (col < held.Length && held[col]) col++;
                var cell = r.CreateCell(col);
                cell.SetCellValue(SafeText(h.Label));
                cell.CellStyle = headStyle;
                for (var k = col; k < col + h.ColSpan; k++)
                {
                    Note(k, h.Label);
                    if (h.RowSpan > 1)
                    {
                        held[k] = true;
                        sheet.AddMergedRegion(new CellRangeAddress(rowIdx, rowIdx + h.RowSpan - 1, k, k));
                    }
                }
                if (h.ColSpan > 1) sheet.AddMergedRegion(new CellRangeAddress(rowIdx, rowIdx, col, col + h.ColSpan - 1));
                col += h.ColSpan;
            }
            for (var k = 0; k < held.Length; k++)
                if (held[k] && r.GetCell(k) == null) r.CreateCell(k).CellStyle = headStyle;
            rowIdx++;
        }
        sheet.CreateFreezePane(0, rowIdx);
        var firstDataRow = rowIdx;

        // 数据（斑马纹按数据行交替，小计/合计行不参与）
        var lines = PlaceRows(table.Rows, table.Columns.Count);
        var dataNo = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var row = table.Rows[i];
            var zebra = table.Zebra && row.Kind == "data" && (++dataNo) % 2 == 0;
            var fill = row.Kind switch { "subtotal" => FillKind.Subtotal, "total" => FillKind.Total, _ => zebra ? FillKind.Zebra : FillKind.None };
            var border = row.Kind switch { "subtotal" => BorderKind.TopThin, "total" => BorderKind.TopDouble, _ => BorderKind.Grid };
            var bold = row.Kind != "data" ? FontKind.Bold : FontKind.Normal;
            var r = sheet.CreateRow(rowIdx);
            var line = lines[i];
            for (var absCol = 0; absCol < line.Length; absCol++)
            {
                var placed = line[absCol];
                var col = visible[absCol];
                if (col < 0) continue;

                var cell0 = placed.Cell;
                var column = table.Columns[absCol];
                var number = !placed.Covered && column.Kind != "dim" && !cell0.IsLabel ? TableModelBuilder.Num(cell0.Value) : null;
                var align = HorizontalAlignment.Left;
                if (column.Kind != "dim" && !cell0.IsLabel)
                    align = column.Align switch { "left" => HorizontalAlignment.Left, "center" => HorizontalAlignment.Center, _ => HorizontalAlignment.Right };
                else if (column.Align == "center") align = HorizontalAlignment.Center;
                else if (column.Align == "right") align = HorizontalAlignment.Right;

                var cell = r.CreateCell(col);
                if (!placed.Covered)
                {
                    var text = number != null ? TableModelBuilder.FormatCell(column, cell0.Value) : TableModelBuilder.CellText(cell0.Value);
                    if (number != null) cell.SetCellValue((double)number.Value);
                    else cell.SetCellValue(SafeText(text));
                    Note(col, text);
                    if (cell0.RowSpan > 1)
                        sheet.AddMergedRegion(new CellRangeAddress(rowIdx, rowIdx + cell0.RowSpan - 1, col, col + cell0.ColSpan - 1));
                    else if (cell0.ColSpan > 1)
                        sheet.AddMergedRegion(new CellRangeAddress(rowIdx, rowIdx, col, col + cell0.ColSpan - 1));
                }
                // 被合并覆盖的位置也要有同样的边框，否则 Excel 里合并区域的右、下边框不显示；阈值高亮写进单元格样式
                var (fontColor, fillColor) = placed.Covered ? (null, null) : HighlightStyle(table, rules, absCol, cell0, number);
                cell.CellStyle = styles.Get(bold, fill, number != null ? NumberFormat(column) : null, align, border, fontColor, fillColor);
            }
            rowIdx++;
        }

        // 数据条、色阶用 Excel 自己的条件格式：数值保留，筛选后条的长短仍然对得上
        AddVisualRules(sheet, table, visible, firstDataRow, rules);

        if (!string.IsNullOrEmpty(table.Notice))
        {
            var r = sheet.CreateRow(rowIdx);
            var cell = r.CreateCell(0);
            cell.SetCellValue(table.Notice);
            cell.CellStyle = styles.Get(FontKind.Note, FillKind.None, null, HorizontalAlignment.Left, BorderKind.None);
            if (columns.Count > 1) sheet.AddMergedRegion(new CellRangeAddress(rowIdx, rowIdx, 0, columns.Count - 1));
        }

        for (var c = 0; c < columns.Count; c++)
            sheet.SetColumnWidth(c, Math.Max(widths[c], c == 0 && notes.Count > 0 ? 20 : 8) * 256);
    }

    // ---------- CSV ----------

    public static byte[] ToCsv(ChartTableResult table)
    {
        var columns = table.Columns.Where(c => !c.Hidden).ToList();
        // 原列号 → 显示列号（隐藏的列是 -1）
        var visible = new int[table.Columns.Count];
        for (var i = 0; i < visible.Length; i++) visible[i] = table.Columns[i].Hidden ? -1 : columns.IndexOf(table.Columns[i]);

        var sb = new StringBuilder("\uFEFF");
        // CSV 只有一行表头：两层表头拼成"上级-本列"（如 收费金额-男）。
        // 导入别的工具后第一行就是完整的列名，可以直接筛选、透视
        var twoLevel = columns.Any(c => !string.IsNullOrEmpty(c.Group));
        var labels = columns.Select(c => twoLevel && !string.IsNullOrEmpty(c.Group) ? $"{c.Group}-{c.Label}" : c.Label);
        sb.Append(string.Join(",", labels.Select(l => Field(l, false)))).Append("\r\n");

        // CSV 没有合并单元格：被纵向合并覆盖的位置把上一格的内容重复写出，CSV 的每一行都自成一行的完整数据；
        // 被横向合并覆盖的位置（"合计"横跨几个维度列）留空
        var lines = PlaceRows(table.Rows, table.Columns.Count);
        for (var r = 0; r < lines.Length; r++)
        {
            var line = new string[columns.Count];
            for (var absCol = 0; absCol < lines[r].Length; absCol++)
            {
                var placed = lines[r][absCol];
                var col = visible[absCol];
                if (col < 0 || (placed.Covered && !placed.Repeat)) continue;

                var column = table.Columns[absCol];
                var text = TableModelBuilder.FormatCell(column, placed.Cell.Value);
                var numeric = column.Kind != "dim" && !placed.Cell.IsLabel && TableModelBuilder.Num(placed.Cell.Value) != null;
                line[col] = Field(text, numeric);
            }
            for (var k = 0; k < line.Length; k++) line[k] ??= string.Empty;
            sb.Append(string.Join(",", line)).Append("\r\n");
        }
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    /// <summary>CSV 的一个字段：必要时加引号；以 = + - @ 开头的文字前面加单引号，防止被 Excel 当公式执行</summary>
    private static string Field(string text, bool numeric)
    {
        if (!numeric && text.Length > 0 && "=+-@\t\r".IndexOf(text[0]) >= 0) text = "'" + text;
        if (text.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 || (text.Length > 0 && (text[0] == ' ' || text[^1] == ' ')))
            text = "\"" + text.Replace("\"", "\"\"") + "\"";
        return text;
    }

    // ---------- 内部 ----------

    private sealed class Placed
    {
        public ChartTableCell Cell = new();
        /// <summary>这个位置被左边/上面跨过来的单元格覆盖</summary>
        public bool Covered;

        /// <summary>是被上面纵向合并覆盖的（CSV 里要重复写出上一格的内容）</summary>
        public bool Repeat;
    }

    /// <summary>把各行按列号摊开；被合并覆盖的位置记下覆盖它的那一格</summary>
    private static Placed[][] PlaceRows(List<ChartTableRow> rows, int colCount)
    {
        var spanUntil = new int[colCount];            // 每一列被纵向合并覆盖到哪一行（不含）
        var spanCell = new ChartTableCell?[colCount];
        var result = new Placed[rows.Count][];
        for (var r = 0; r < rows.Count; r++)
        {
            var line = new Placed[colCount];
            foreach (var cell in rows[r].Cells)
            {
                line[cell.Col] = new Placed { Cell = cell };
                for (var c = cell.Col + 1; c < cell.Col + cell.ColSpan; c++) line[c] = new Placed { Cell = cell, Covered = true };
                if (cell.RowSpan > 1)
                    for (var c = cell.Col; c < cell.Col + cell.ColSpan; c++)
                    {
                        spanUntil[c] = r + cell.RowSpan;
                        spanCell[c] = cell;
                    }
            }
            for (var c = 0; c < colCount; c++)
                line[c] ??= new Placed { Cell = spanCell[c] ?? new ChartTableCell { Col = c }, Covered = true, Repeat = true };
            result[r] = line;
        }
        return result;
    }

    // ---------- 条件格式 ----------

    /// <summary>OOXML 里的颜色是 4 个字节（透明度 + RGB）：只给 3 个字节时 NPOI 写出 6 位，不符合架构</summary>
    private static XSSFColor Argb(byte[] rgb) => new([0xFF, .. rgb]);

    /// <summary>阈值高亮命中的单元格应使用的文字色、背景色（没命中返回空）；小计、合计行同样生效</summary>
    private static (byte[]? Font, byte[]? Fill) HighlightStyle(ChartTableResult table, IReadOnlyList<ChartSpecTableRule> rules,
        int absCol, ChartTableCell cell, decimal? number)
    {
        if (rules.Count == 0 || number == null || cell.IsLabel || absCol >= table.Columns.Count) return (null, null);
        var column = table.Columns[absCol];
        foreach (var rule in rules)
        {
            if (TableRules.NormalizeType(rule.Type) == TableRules.Highlight && TableRules.AppliesTo(rule, column) && TableRules.Matches(rule, number.Value))
                return TableRules.HighlightColors(rule);
        }
        return (null, null);
    }

    /// <summary>
    /// 数据条、色阶：用 Excel 自己的条件格式（数值保留，筛选后仍然成立）。只盖数据行（合计不应撑大刻度），
    /// 每一列按自己的最小值到最大值算；一列上有多条时只用排在前面的那条。与页面渲染器一致。
    /// 分组表里小计行夹在中间，数据行是一段一段的。
    /// </summary>
    private static void AddVisualRules(ISheet sheet, ChartTableResult table, int[] visible, int firstDataRow,
        IReadOnlyList<ChartSpecTableRule> rules)
    {
        var wanted = rules.Where(r => TableRules.NormalizeType(r.Type) != TableRules.Highlight).ToList();
        if (wanted.Count == 0) return;

        var runs = new List<(int From, int To)>();
        for (var i = 0; i < table.Rows.Count; i++)
        {
            if (table.Rows[i].Kind != "data") continue;
            var at = firstDataRow + i;
            if (runs.Count > 0 && runs[^1].To == at - 1) runs[^1] = (runs[^1].From, at);
            else runs.Add((at, at));
        }
        if (runs.Count == 0) return;

        // 数据条、色阶是 xlsx 才有的条件格式，接口在 XSSF 的专有类型上
        var cf = (XSSFSheetConditionalFormatting)((XSSFSheet)sheet).SheetConditionalFormatting;
        // 规则用到的样式差异占位由 ToXlsxWorkbook 在整个工作簿上登记一次
        var done = new HashSet<int>();
        foreach (var rule in wanted)
        {
            var color = TableRules.HexToRgb(rule.Color) ?? TableRules.HexToRgb(TableRules.DefaultColor)!;
            for (var i = 0; i < table.Columns.Count; i++)
            {
                if (visible[i] < 0 || done.Contains(i) || !TableRules.AppliesTo(rule, table.Columns[i])) continue;
                done.Add(i);
                var ranges = runs.Select(run => new CellRangeAddress(run.From, run.To, visible[i], visible[i])).ToArray();
                if (TableRules.NormalizeType(rule.Type) == TableRules.DataBar)
                {
                    // 条的长短是 Excel 的默认规则（最小的 10%、最大的 90%），页面渲染器按同样的比例画
                    var bar = cf.CreateConditionalFormattingRule(Argb(TableRules.Blend(color, TableRules.TintRatio)));
                    cf.AddConditionalFormatting(ranges, bar);
                    continue;
                }
                var scaleRule = cf.CreateConditionalFormattingColorScaleRule();
                var scale = ((XSSFConditionalFormattingRule)scaleRule).CreateColorScaleFormatting();
                var min = scale.CreateThreshold();
                min.RangeType = RangeType.MIN;
                var max = scale.CreateThreshold();
                max.RangeType = RangeType.MAX;
                var (low, high) = TableRules.ScaleColors(rule);
                scale.NumControlPoints = 2;
                scale.Thresholds = new IConditionalFormattingThreshold[] { min, max };
                scale.Colors = new IColor[] { Argb(low), Argb(high) };
                cf.AddConditionalFormatting(ranges, scaleRule);
            }
        }
    }

    private static string NumberFormat(ChartTableColumn col)
    {
        if (col.Kind == "rownum") return "0";
        var fmt = col.Format;
        var digits = fmt?.Decimals switch
        {
            null => "##",
            0 => string.Empty,      // "#,0." 会让 Excel 在整数后面显示一个小数点
            { } d => new string('0', d)
        };
        if (string.Equals(fmt?.Type, "percent", StringComparison.OrdinalIgnoreCase))
            return "0" + (digits.Length == 0 ? string.Empty : "." + digits) + "\"%\"" + Quote(fmt!.Unit);
        return "#,0" + (digits.Length == 0 ? string.Empty : "." + digits) + Quote(fmt?.Unit);
    }

    private static string Quote(string? unit)
        => string.IsNullOrEmpty(unit) ? string.Empty : "\"" + unit.Replace("\"", "\"\"") + "\"";

    private enum FontKind { Normal, Bold, Title, Note }
    private enum FillKind { None, Header, Subtotal, Total, Zebra }
    private enum BorderKind { None, Grid, TopThin, TopDouble }

    private sealed class StyleCache
    {
        private readonly IWorkbook _wb;
        private readonly Dictionary<string, ICellStyle> _styles = new();
        private readonly Dictionary<string, IFont> _fonts = new();

        public StyleCache(IWorkbook wb) => _wb = wb;

        public ICellStyle Get(FontKind font, FillKind fill, string? numberFormat, HorizontalAlignment align, BorderKind border,
            byte[]? fontColor = null, byte[]? fillColor = null)
        {
            var key = $"{font}|{fill}|{numberFormat}|{align}|{border}|{Hex(fontColor)}|{Hex(fillColor)}";
            if (_styles.TryGetValue(key, out var style)) return style;

            style = _wb.CreateCellStyle();
            style.SetFont(Font(font, fontColor));
            // 条件格式的背景色优先于斑马纹、小计的底色
            var rgb = fillColor ?? fill switch
            {
                FillKind.Header => new byte[] { 0xEB, 0xEF, 0xF5 },
                FillKind.Subtotal => new byte[] { 0xF2, 0xF4, 0xF8 },
                FillKind.Total => new byte[] { 0xE4, 0xEA, 0xF3 },
                FillKind.Zebra => new byte[] { 0xF7, 0xF8, 0xFA },
                _ => null
            };
            if (rgb != null)
            {
                // ICellStyle 的前景色只有调色板索引；自定义灰度要走 XSSF 的扩展
                var xstyle = (XSSFCellStyle)style;
                xstyle.SetFillForegroundColor(Argb(rgb));
                style.FillPattern = FillPattern.SolidForeground;
            }
            if (numberFormat != null) style.DataFormat = _wb.CreateDataFormat().GetFormat(numberFormat);
            style.Alignment = align;
            style.VerticalAlignment = VerticalAlignment.Center;
            if (border != BorderKind.None)
            {
                style.BorderBottom = BorderStyle.Thin;
                style.BorderLeft = BorderStyle.Thin;
                style.BorderRight = BorderStyle.Thin;
                style.BorderTop = border == BorderKind.TopDouble ? BorderStyle.Double
                    : border == BorderKind.TopThin ? BorderStyle.Medium : BorderStyle.Thin;
            }
            _styles[key] = style;
            return style;
        }

        private IFont Font(FontKind kind, byte[]? color)
        {
            var key = kind + "|" + Hex(color);
            if (_fonts.TryGetValue(key, out var font)) return font;
            font = _wb.CreateFont();
            font.FontName = "微软雅黑";
            switch (kind)
            {
                case FontKind.Title:
                    font.IsBold = true;
                    font.FontHeightInPoints = 14;
                    break;
                case FontKind.Bold:
                    font.IsBold = true;
                    font.FontHeightInPoints = 10;
                    break;
                case FontKind.Note:
                    font.IsItalic = true;
                    font.Color = HSSFColor.Grey50Percent.Index;
                    font.FontHeightInPoints = 9;
                    break;
                default:
                    font.FontHeightInPoints = 10;
                    break;
            }
            // 同一种字体的颜色是共享的：带颜色的单独建一份
            if (color != null) ((XSSFFont)font).SetColor(Argb(color));
            _fonts[key] = font;
            return font;
        }

        private static string Hex(byte[]? rgb) => rgb == null ? "" : Convert.ToHexString(rgb);
    }

    private static string SafeSheetName(string? title)
    {
        var name = new StringBuilder();
        foreach (var ch in (title ?? string.Empty))
        {
            if ("\\/?*[]:".IndexOf(ch) >= 0 || char.IsControl(ch)) continue;
            name.Append(ch);
            if (name.Length >= 31) break;
        }
        var text = name.ToString().Trim();
        return text.Length == 0 ? "表格" : text;
    }

    /// <summary>Excel 的单元格里不能出现控制字符</summary>
    private static string SafeText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return new string(text.Where(ch => !char.IsControl(ch) || ch == '\t' || ch == '\n' || ch == '\r').ToArray());
    }

    /// <summary>文字的显示宽度：汉字等全角字符算 2</summary>
    private static int DisplayWidth(string text)
    {
        var width = 0;
        foreach (var ch in text) width += ch >= 0x2E80 ? 2 : 1;
        return width;
    }
}
