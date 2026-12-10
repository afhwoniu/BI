using System.Globalization;
using System.Text.Json;
using Bi.Application.Sql;

namespace Bi.Application.Charts;

/// <summary>
/// 表格的展示模型（前端渲染器与导出共用）：列 + 行。
/// 行里的单元格从左到右排列，被上方纵向合并覆盖的位置不占位（与 HTML 的 rowspan 一致），每个单元格带所在列号 Col。
/// </summary>
public class ChartTableResult
{
    /// <summary>matrix / split / group / pivot（形态不满足条件时已回落成 matrix）</summary>
    public string Mode { get; set; } = "matrix";

    public List<ChartTableColumn> Columns { get; set; } = new();

    public List<ChartTableRow> Rows { get; set; } = new();

    /// <summary>需要告知用户的说明（如列维度取值过多已并入"其他"）</summary>
    public string? Notice { get; set; }

    /// <summary>数据行数（不含小计、合计）</summary>
    public int DataRowCount { get; set; }

    public bool Zebra { get; set; }
}

public class ChartTableColumn
{
    /// <summary>列的唯一键：行维度 dim:序号；度量 = 输出别名；交叉表 = 别名␁列取值</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>表头文字（交叉表里列维度的取值）</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>上级表头分组名（空 = 没有上级，单层表头）</summary>
    public string? Group { get; set; }

    /// <summary>dim 行维度 / measure 度量 / rowtotal 交叉表的行合计</summary>
    public string Kind { get; set; } = "measure";

    /// <summary>度量在图表定义里的别名（列设置、条件格式按它对应）</summary>
    public string? MeasureKey { get; set; }

    public ChartSpecFormat? Format { get; set; }

    /// <summary>能否由下级相加得到小计/合计（求和、计数）</summary>
    public bool Additive { get; set; }

    public bool Hidden { get; set; }

    /// <summary>left / right / center</summary>
    public string? Align { get; set; }

    /// <summary>列宽（像素）</summary>
    public int? Width { get; set; }
}

public class ChartTableRow
{
    /// <summary>data 数据 / subtotal 小计 / total 合计</summary>
    public string Kind { get; set; } = "data";

    /// <summary>小计的分组深度（按前 Level 个行维度分组）；其余为 0</summary>
    public int Level { get; set; }

    public List<ChartTableCell> Cells { get; set; } = new();

    /// <summary>第一个行维度的取值（点击联动用）；小计、合计行没有</summary>
    public string? Category { get; set; }
}

public class ChartTableCell
{
    /// <summary>所在列在 Columns 里的序号</summary>
    public int Col { get; set; }

    public string Key { get; set; } = string.Empty;

    public object? Value { get; set; }

    public int RowSpan { get; set; } = 1;

    public int ColSpan { get; set; } = 1;

    /// <summary>静态文字（"小计"/"合计"），不是数据</summary>
    public bool IsLabel { get; set; }
}

/// <summary>补充查询的结果，按"类别:级别"存放</summary>
public sealed class ChartTableExtra
{
    private readonly Dictionary<string, List<Dictionary<string, object?>>> _rows = new(StringComparer.Ordinal);

    public void Add(string kind, int level, List<Dictionary<string, object?>> rows) => _rows[$"{kind}:{level}"] = rows;

    public List<Dictionary<string, object?>>? Get(string kind, int level)
        => _rows.TryGetValue($"{kind}:{level}", out var rows) ? rows : null;
}

/// <summary>
/// 表格模型构建（纯函数，不连库）：查询结果 + 图表定义 → 列、行、小计/合计、合并信息。
/// 小计/合计：可加度量（求和、计数）在内存里把下级相加；非可加度量（平均、去重计数、最大最小、公式）
/// 必须用 ChartQueryEngine 生成的补充查询按分组级别回库重新聚合后的结果，不能相加。
/// </summary>
public static class TableModelBuilder
{
    public const string OtherLabel = "其他";
    public const string SubtotalLabel = "小计";
    public const string TotalLabel = "合计";

    /// <summary>交叉表列键里别名与列取值之间的分隔符</summary>
    private const string KeySep = "\u0001";

    private sealed class Leaf
    {
        public string[] Dims = Array.Empty<string>();

        /// <summary>TOP N 合并出来的"其他"行：固定排在最后</summary>
        public bool IsOther;

        /// <summary>列键 → 值。非交叉表：度量别名；交叉表："别名␁列取值"</summary>
        public Dictionary<string, object?> Vals = new(StringComparer.Ordinal);

        /// <summary>交叉表里并进"其他"列的原始值在内存里的累计（别名 → 合计）</summary>
        public Dictionary<string, decimal>? OverflowSum;
    }

    private sealed class Node
    {
        public string Key = string.Empty;
        public Dictionary<string, Node> ByKey = new(StringComparer.Ordinal);
        /// <summary>排序后的子节点</summary>
        public List<Node> Children = new();
        /// <summary>最末一级：这个维度组合对应的那一行数据</summary>
        public Leaf? Leaf;
        public bool HasValue;
        public decimal Sum;
        /// <summary>这个分组（或它下面的某一行）是 TOP N 合并出来的「其他」：固定排在同级最后</summary>
        public bool IsOther;
    }

    private sealed class Ctx
    {
        public ChartSpecV2 Spec = new();
        public ChartSpecTable Cfg = new();
        public string Mode = "matrix";
        public bool IsPivot;
        public bool ShowSubtotal;
        /// <summary>显示用的行维度（非交叉表里列维度作为最后一列行维度显示）</summary>
        public List<ChartSpecDimension> RowDims = new();
        /// <summary>真正的行维度个数（RowDims 里超出这个数的是列维度）</summary>
        public int RealDimCount;
        /// <summary>按类别取前 N（带系列的 TOP N）：行维度为空的类别显示成「(空)」</summary>
        public bool LabelNullDims;
        /// <summary>带系列的 TOP N 按类别取前 N：名单之外的类别并成「其他」，它没有后面几级行维度</summary>
        public bool ByCategory;
        public List<string> Aliases = new();
        public List<ChartSpecMeasure> Defs = new();
        public bool[] Additive = Array.Empty<bool>();
        public bool TopNWithOther;
        public List<string> Notices = new();

        // 交叉表
        public int Cap;
        public bool Overflow;
        public List<string> SeriesOrder = new();
        public HashSet<string> KeptSet = new(StringComparer.Ordinal);
        public List<object> KeptRaw = new();
    }

    /// <summary>
    /// 构建表格模型。
    /// </summary>
    /// <param name="extra">补充查询的结果（没有则非可加度量的小计/合计留空）</param>
    public static ChartTableResult? Build(
        ChartSpecV2 spec, ChartQueryPlan plan,
        List<Dictionary<string, object?>> rows, ChartTableExtra? extra = null)
    {
        if (plan.MeasureAliases.Count == 0) return null;

        var ctx = Analyze(spec, plan, rows);
        var leaves = BuildLeaves(ctx, plan, rows, extra);
        var ordered = OrderLeaves(ctx, leaves);
        var n = ctx.RowDims.Count;

        var result = new ChartTableResult
        {
            Mode = ctx.Mode,
            Notice = ctx.Notices.Count > 0 ? string.Join("；", ctx.Notices) : null,
            DataRowCount = ordered.Count,
            Zebra = ctx.Cfg.Zebra
        };

        var settings = new Dictionary<string, Bi.Application.Charts.ChartSpecTableColumn>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in ctx.Cfg.Columns)
            if (!string.IsNullOrWhiteSpace(c.Key) && !settings.ContainsKey(c.Key.Trim()))
                settings[c.Key.Trim()] = c;

        for (var i = 0; i < n; i++)
            result.Columns.Add(new ChartTableColumn { Key = $"dim:{i}", Label = DimLabel(ctx.RowDims[i]), Kind = "dim" });

        // 交叉表的列：每个度量下列维度的各个取值，最后是该度量的行合计
        var pivotCols = new List<(string Key, string Label, string Kind, int Measure)>();
        if (ctx.IsPivot)
        {
            for (var j = 0; j < ctx.Aliases.Count; j++)
            {
                foreach (var sv in ctx.SeriesOrder)
                    pivotCols.Add((PivotKey(ctx.Aliases[j], sv), sv, "measure", j));
                if (ctx.Overflow)
                    pivotCols.Add((PivotKey(ctx.Aliases[j], OtherLabel), OtherLabel, "other", j));
                if (ctx.Cfg.ShowRowTotal)
                    pivotCols.Add((PivotKey(ctx.Aliases[j], TotalLabel), TotalLabel, "rowtotal", j));
            }
            foreach (var (key, label, kind, j) in pivotCols)
            {
                // 交叉表都是两层表头：上层是度量名，下层是列维度的取值（或"其他""合计"）
                var column = NewMeasureColumn(ctx, settings, j, key, label, kind == "rowtotal" ? "rowtotal" : "measure");
                column.Group = MeasureLabel(ctx.Defs[j]);
                result.Columns.Add(column);
            }
        }
        else
        {
            for (var j = 0; j < ctx.Aliases.Count; j++)
                result.Columns.Add(NewMeasureColumn(ctx, settings, j, ctx.Aliases[j], MeasureLabel(ctx.Defs[j]), "measure"));
        }

        var lk = new Lookups(ctx, extra, n);
        if (ctx.Mode == "group")
            EmitGroups(ctx, ordered, result.Rows, lk);
        else
            EmitFlat(ctx, ordered, pivotCols, result.Rows, lk);
        if (ctx.Cfg.ShowTotal && n > 0)
            result.Rows.Add(BuildTotalRow(ctx, ordered, pivotCols, lk));

        if (ctx.Cfg.ShowRowNumber) AddRowNumbers(result);
        return result;
    }

    /// <summary>序号列的键</summary>
    public const string RowNumberKey = "rownum";
    public const string RowNumberLabel = "序号";

    /// <summary>
    /// 第一列加序号：数据行从 1 开始顺序编号，小计、合计行空着。
    /// 整张表建完之后再加，前面各步的列号都不用管它。
    /// </summary>
    private static void AddRowNumbers(ChartTableResult table)
    {
        table.Columns.Insert(0, new ChartTableColumn { Key = RowNumberKey, Label = RowNumberLabel, Kind = "rownum", Align = "center", Width = 56 });
        var no = 0;
        foreach (var row in table.Rows)
        {
            foreach (var c in row.Cells) c.Col++;
            if (row.Kind != "data") continue;
            row.Cells.Insert(0, new ChartTableCell { Col = 0, Key = RowNumberKey, Value = ++no });
        }
    }

    // ---------- 上下文 ----------

    private static Ctx Analyze(ChartSpecV2 spec, ChartQueryPlan plan, List<Dictionary<string, object?>> rows)
    {
        var cfg = spec.Table ?? new ChartSpecTable();
        var ctx = new Ctx
        {
            Spec = spec,
            Cfg = cfg,
            Mode = ChartSpecTable.NormalizeMode(cfg.Mode),
            TopNWithOther = spec.TopN is { Enabled: true } && plan.OtherSql != null
        };
        ctx.Aliases.AddRange(plan.MeasureAliases);
        ctx.Defs.AddRange(plan.TableMeasures);
        ctx.Additive = ctx.Defs.Select(ChartQueryEngine.IsAdditiveMeasure).ToArray();

        // 老的表格图表没有表格配置，但带了系列维度：一直都是按"行 × 列取值"画的，继续按交叉表显示
        if (spec.Table == null && plan.SeriesField != null && plan.TableDims.Count > 0)
            ctx.Mode = "pivot";

        if (ctx.Mode == "pivot")
        {
            if (plan.SeriesField == null || plan.TableDims.Count == 0)
            {
                ctx.Mode = "matrix";
                ctx.Notices.Add("交叉表格需要行维度和列维度（系列维度），当前按基本表显示");
            }
            else
            {
                ctx.IsPivot = true;
            }
        }
        if (ctx.Mode == "group")
        {
            if (plan.TableDims.Count < 2)
            {
                ctx.Mode = "matrix";
                ctx.Notices.Add("分组表格需要至少 2 个行维度，当前按基本表显示");
            }
            else
            {
                ctx.ShowSubtotal = cfg.ShowSubtotal;
            }
        }

        ctx.RowDims.AddRange(plan.TableDims);
        ctx.RealDimCount = plan.TableDims.Count;
        ctx.LabelNullDims = plan.TopNByCategory;
        ctx.ByCategory = plan.TopNByCategory;
        // 基本表/分组表里列维度没有专门的去处：作为最后一个行维度列显示，否则同一维度组合会出现多行
        if (!ctx.IsPivot && plan.SeriesField != null && spec.SeriesDimension != null)
            ctx.RowDims.Add(spec.SeriesDimension);

        if (ctx.IsPivot) AnalyzePivot(ctx, plan, rows);
        return ctx;
    }

    /// <summary>列维度取值的顺序（日期粒度按时间先后，其余按第一个度量的合计从大到小）与保留范围</summary>
    private static void AnalyzePivot(Ctx ctx, ChartQueryPlan plan, List<Dictionary<string, object?>> rows)
    {
        var sField = plan.SeriesField!;
        var firstAlias = ctx.Aliases[0];
        var order = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var totals = new Dictionary<string, decimal>();
        var raw = new Dictionary<string, object?>();
        foreach (var r in rows)
        {
            var rawValue = Get(r, sField);
            var sv = CellText(rawValue);
            if (seen.Add(sv))
            {
                order.Add(sv);
                totals[sv] = 0;
                raw[sv] = rawValue;
            }
            totals[sv] += Num(Get(r, firstAlias)) ?? 0;
        }

        if (HasGrain(ctx.Spec.SeriesDimension!))
            order.Sort(StringComparer.Ordinal);
        else
            order = order.OrderByDescending(sv => totals[sv]).ThenBy(sv => sv, StringComparer.Ordinal).ToList();

        ctx.Cap = Math.Clamp(ctx.Cfg.MaxColumns <= 0 ? ChartQueryEngine.MaxPivotColumns : ctx.Cfg.MaxColumns, 5, ChartQueryEngine.MaxPivotColumns);
        ctx.SeriesOrder = order.Take(ctx.Cap).ToList();
        ctx.KeptSet = new HashSet<string>(ctx.SeriesOrder, StringComparer.Ordinal);
        // 比较用的是列的原始值（取值可能来自带粒度的表达式，也可能是原始列里的数字、日期）
        ctx.KeptRaw = ctx.SeriesOrder.Select(sv => Clean(raw[sv]) ?? sv).ToList();
        if (order.Count > ctx.Cap)
        {
            ctx.Overflow = true;
            ctx.Notices.Add($"列维度取值超过 {ctx.Cap} 个，其余 {order.Count - ctx.Cap} 个已并入“{OtherLabel}”");
        }
    }

    /// <summary>
    /// 交叉表保留了哪些列维度取值（原始值）、有没有并进"其他"的取值。
    /// "其他"列的回库重算要等主查询回来、定下保留范围之后才能生成，所以单独暴露出来。
    /// </summary>
    public static (IReadOnlyList<object> Kept, bool Overflow) ResolvePivotColumns(
        ChartSpecV2 spec, ChartQueryPlan plan, List<Dictionary<string, object?>> rows)
    {
        var ctx = Analyze(spec, plan, rows);
        return (ctx.KeptRaw, ctx.Overflow);
    }

    // ---------- 数据行 ----------

    private static List<Leaf> BuildLeaves(
        Ctx ctx, ChartQueryPlan plan, List<Dictionary<string, object?>> rows, ChartTableExtra? extra)
    {
        var leaves = new List<Leaf>();
        if (!ctx.IsPivot)
        {
            // TOP N 合并出来的「其他」行在最后，可能不止一行（带系列维度时每个系列取值一行）。
            // 从最后一行往前数，连续的、类别名是「其他」的行就是它——不能按「行数 = N + 1」认，带系列后行数不再是 N + 1
            var firstOther = FirstOtherRow(plan, rows);
            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var leaf = new Leaf
                {
                    Dims = DimValues(ctx, r),
                    IsOther = ctx.TopNWithOther && i >= firstOther
                };
                foreach (var alias in ctx.Aliases)
                    leaf.Vals[alias] = Clean(Get(r, alias));
                leaves.Add(leaf);
            }
            return leaves;
        }

        // 交叉表：一行数据 = 一个行维度组合，列维度的各个取值摊到这一行的不同列上
        var sField = plan.SeriesField!;
        var byDims = new Dictionary<string, Leaf>(StringComparer.Ordinal);
        Leaf LeafOf(string[] dimVals)
        {
            var key = string.Join(KeySep, dimVals);
            if (!byDims.TryGetValue(key, out var leaf))
            {
                // 「其他」类别（名单之外的全部类别）单独一行，排在最后；它只有第一级的名字，后面几级留空
                var isOther = ctx.ByCategory && dimVals.Length > 0 && dimVals[0] == OtherLabel;
                if (isOther) dimVals = dimVals.Select((v, i) => i == 0 ? v : string.Empty).ToArray();
                leaf = new Leaf { Dims = dimVals, IsOther = isOther };
                byDims[key] = leaf;
                leaves.Add(leaf);
            }
            return leaf;
        }

        foreach (var r in rows)
        {
            var leaf = LeafOf(DimValues(ctx, r));
            var sv = CellText(Get(r, sField));
            if (ctx.KeptSet.Contains(sv))
            {
                for (var j = 0; j < ctx.Aliases.Count; j++)
                    leaf.Vals[PivotKey(ctx.Aliases[j], sv)] = Clean(Get(r, ctx.Aliases[j]));
            }
            else
            {
                // 没保留下来的取值并进"其他"列：可加度量先在内存里累计，含非可加度量时下面用回库重算的结果
                leaf.OverflowSum ??= new Dictionary<string, decimal>(StringComparer.Ordinal);
                for (var j = 0; j < ctx.Aliases.Count; j++)
                {
                    if (!ctx.Additive[j]) continue;
                    leaf.OverflowSum.TryGetValue(ctx.Aliases[j], out var sum);
                    leaf.OverflowSum[ctx.Aliases[j]] = sum + (Num(Get(r, ctx.Aliases[j])) ?? 0);
                }
            }
        }

        var overflowRows = extra?.Get("overflow", ctx.RowDims.Count);
        if (overflowRows != null)
        {
            foreach (var r in overflowRows)
            {
                var leaf = LeafOf(DimValues(ctx, r));
                for (var j = 0; j < ctx.Aliases.Count; j++)
                    leaf.Vals[PivotKey(ctx.Aliases[j], OtherLabel)] = Clean(Get(r, ctx.Aliases[j]));
                leaf.OverflowSum = null;
            }
        }
        else
        {
            foreach (var leaf in leaves)
            {
                if (leaf.OverflowSum == null) continue;
                foreach (var (alias, sum) in leaf.OverflowSum)
                    leaf.Vals[PivotKey(alias, OtherLabel)] = sum;
            }
        }
        return leaves;
    }

    // ---------- 排序 ----------

    /// <summary>
    /// 层级排序：每一级分组各自排序（日期粒度按时间先后；指定按维度名则按名称；其余按排序度量的合计，方向同图表定义），
    /// 组内再按同样规则排下一级。数值并列的按名称排（方向同主排序），保证每次查询的顺序相同。
    /// </summary>
    private static List<Leaf> OrderLeaves(Ctx ctx, List<Leaf> leaves)
    {
        var n = ctx.RowDims.Count;
        if (n == 0 || leaves.Count < 2) return leaves;

        var root = new Node();
        foreach (var leaf in leaves)
        {
            var node = root;
            var path = PathOf(ctx, leaf);
            foreach (var dim in path)
            {
                if (!node.ByKey.TryGetValue(dim, out var child))
                {
                    child = new Node { Key = dim };
                    node.ByKey[child.Key] = child;
                }
                node = child;
            }
            node.Leaf = leaf;
            // 「其他」记在它那个分组上（多级行维度时它是第一级「其他」下面的一个分组），排序时把这个分组挪到最后。
            // 它下面的系列行不记：记了会被当成「其他」挪到最后，组内就不按数值排了
            if (!leaf.IsOther) continue;
            root.ByKey[path[0]].IsOther = true;
        }

        // 排序依据：指定了度量别名/字段名就用那个度量，否则第一个度量
        var sortField = ctx.Spec.Sort?.Field?.Trim();
        var configured = !string.IsNullOrEmpty(sortField);
        var sortIdx = Array.FindIndex(ctx.Aliases.ToArray(), a => string.Equals(a, sortField, StringComparison.OrdinalIgnoreCase));
        if (sortIdx < 0 && configured)
            sortIdx = ctx.Defs.FindIndex(m => string.Equals(MeasureLabel(m), sortField, StringComparison.OrdinalIgnoreCase)
                || string.Equals(m.Field, sortField, StringComparison.OrdinalIgnoreCase));
        var sortAlias = ctx.Aliases[Math.Max(0, sortIdx)];
        var byName = (!configured && HasGrain(ctx.RowDims[0]))
            || (configured && (sortField == "dimension" || ctx.RowDims.Any(d => string.Equals(d.Field, sortField, StringComparison.OrdinalIgnoreCase))));
        var asc = string.Equals(SqlIdentifier.SanitizeOrderDirection(ctx.Spec.Sort?.Dir) ?? "DESC", "ASC", StringComparison.OrdinalIgnoreCase);

        void Aggregate(Node node)
        {
            if (node.Leaf != null)
            {
                var v = LeafNum(node.Leaf, sortAlias);
                node.Sum = v ?? 0;
                node.HasValue = v.HasValue;
                return;
            }
            node.Sum = 0;
            node.HasValue = false;
            foreach (var child in node.ByKey.Values)
            {
                Aggregate(child);
                node.Sum += child.Sum;
                node.HasValue |= child.HasValue;
            }
        }
        Aggregate(root);

        void Order(Node node, int depth)
        {
            if (node.ByKey.Count == 0) return;
            IEnumerable<Node> children = node.ByKey.Values;
            // 按名称排时用这一级自己的维度判断：带日期粒度的一级始终按时间先后
            var levelByName = byName || (!configured && HasGrain(ctx.RowDims[depth - 1]));
            if (node.ByKey.Count > 1)
            {
                if (levelByName)
                {
                    children = asc
                        ? children.OrderBy(c => c.Key, StringComparer.Ordinal)
                        : children.OrderByDescending(c => c.Key, StringComparer.Ordinal);
                }
                else
                {
                    // 全空的分组排最后；合计相同的按名称排
                    var nonNullFirst = children.OrderBy(c => c.HasValue ? 0 : 1);
                    children = asc
                        ? nonNullFirst.ThenBy(c => c.Sum).ThenBy(c => c.Key, StringComparer.Ordinal)
                        : nonNullFirst.ThenByDescending(c => c.Sum).ThenByDescending(c => c.Key, StringComparer.Ordinal);
                }
            }
            node.Children = children.ToList();
            // TOP N 的「其他」固定在最后（它的合计通常最大，按数值排会跑到最前面）
            var other = node.Children.FirstOrDefault(c => c.IsOther);
            if (other != null)
            {
                node.Children.Remove(other);
                node.Children.Add(other);
            }
            foreach (var child in node.Children)
                Order(child, depth + 1);
        }
        Order(root, 1);

        var ordered = new List<Leaf>(leaves.Count);
        void Flatten(Node node)
        {
            if (node.Leaf != null)
            {
                ordered.Add(node.Leaf);
                return;
            }
            foreach (var child in node.Children) Flatten(child);
        }
        Flatten(root);
        return ordered;
    }

    // ---------- 取值 ----------

    /// <summary>补充查询结果的小计/合计按"维度取值␁…␁[列取值]"建索引，供回表查找</summary>
    private sealed class Lookups
    {
        private readonly Ctx _ctx;
        private readonly Dictionary<int, Dictionary<string, Dictionary<string, object?>>> _subtotals = new();
        private Dictionary<string, Dictionary<string, object?>>? _rowTotal;
        private Dictionary<string, Dictionary<string, object?>>? _columnTotal;
        private Dictionary<string, object?>? _total;
        private readonly ChartTableExtra? _extra;

        public Lookups(Ctx ctx, ChartTableExtra? extra, int dimCount)
        {
            _ctx = ctx;
            _extra = extra;
            _total = extra?.Get("total", 0)?.FirstOrDefault();
            if (extra == null) return;

            for (var level = 1; level < dimCount; level++)
            {
                var rows = extra.Get("subtotal", level);
                if (rows == null) continue;
                var map = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
                foreach (var r in rows) map.TryAdd(string.Join(KeySep, DimPrefix(ctx, r, level)), r);
                _subtotals[level] = map;
            }
            var rt = extra.Get("rowtotal", dimCount);
            if (rt != null)
            {
                _rowTotal = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
                foreach (var r in rt) _rowTotal.TryAdd(string.Join(KeySep, DimValues(ctx, r)), r);
            }
            // 带系列的 TOP N：「其他」那一组（分组表）的小计、那一行（交叉表）的行合计 = 名单之外的全部数据重新聚合，
            // 是单独一次查询算出来的（只按名单内的类别回库重算的那两次查不到它）
            var other = extra.Get("other", 1)?.FirstOrDefault();
            if (other != null)
            {
                if (!_subtotals.TryGetValue(1, out var firstLevel))
                    _subtotals[1] = firstLevel = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
                firstLevel.TryAdd(OtherLabel, other);
                _rowTotal ??= new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
                _rowTotal.TryAdd(OtherLabel, other);
            }
            var ct = extra.Get("columntotal", 0);
            if (ct != null)
            {
                _columnTotal = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
                foreach (var r in ct) _columnTotal.TryAdd(CellText(Get(r, _ctx.Spec.SeriesDimension?.Field ?? "")), r);
            }
        }

        /// <summary>某一级分组的小计值（没有回库重算过则为 null）</summary>
        public object? Subtotal(int level, string pathKey, string alias)
            => _subtotals.TryGetValue(level, out var map) && map.TryGetValue(pathKey, out var r) ? Clean(Get(r, alias)) : null;

        /// <summary>交叉表一个行组合的行合计（非可加度量的那个值）</summary>
        public object? RowTotal(string pathKey, string alias)
            => _rowTotal != null && _rowTotal.TryGetValue(pathKey, out var r) ? Clean(Get(r, alias)) : null;

        /// <summary>交叉表某一列的合计（非可加度量的那个值）</summary>
        public object? ColumnTotal(string seriesValue, string alias)
            => _columnTotal != null && _columnTotal.TryGetValue(seriesValue, out var r) ? Clean(Get(r, alias)) : null;

        /// <summary>整表的合计（非可加度量的那个值）</summary>
        public object? Total(string alias) => _total != null ? Clean(Get(_total, alias)) : null;

        /// <summary>是否做过回库重算（TOP N 截断时不做，非可加度量的小计/合计只能留空）</summary>
        public bool HasExtra => _extra != null;
    }

    /// <summary>一个分组的度量值：可加度量把组内各行相加，非加度量用回库重算的结果</summary>
    private static object? GroupValue(Ctx ctx, Node node, int j, Lookups lk, string pathKey, int level)
    {
        var alias = ctx.Aliases[j];
        if (!ctx.Additive[j]) return lk.Subtotal(level, pathKey, alias);
        var (sum, has) = SumNode(node, l => LeafNum(l, alias));
        return has ? sum : null;
    }

    /// <summary>一个分组里各行在某个度量上的合计（全为空时 has = false）</summary>
    private static (decimal Sum, bool Has) SumNode(Node node, Func<Leaf, decimal?> leafValue)
    {
        if (node.Leaf != null)
        {
            var v = leafValue(node.Leaf);
            return (v ?? 0, v.HasValue);
        }
        decimal sum = 0;
        var has = false;
        foreach (var child in node.Children)
        {
            var (s, h) = SumNode(child, leafValue);
            sum += s;
            has |= h;
        }
        return (sum, has);
    }

    /// <summary>交叉表一个行组合在某一度量上的合计（各列相加）</summary>
    private static (decimal Sum, bool Has) LeafSeriesSum(Leaf leaf, string alias)
    {
        var sum = 0m;
        var has = false;
        var prefix = alias + KeySep;
        foreach (var (key, v) in leaf.Vals)
        {
            if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var num = Num(v);
            if (num.HasValue)
            {
                sum += num.Value;
                has = true;
            }
        }
        return (sum, has);
    }

    // ---------- 输出行 ----------

    private static void EmitFlat(Ctx ctx, List<Leaf> ordered, List<(string Key, string Label, string Kind, int Measure)> pivotCols,
        List<ChartTableRow> rows, Lookups lk)
    {
        var n = ctx.RowDims.Count;
        foreach (var leaf in ordered)
        {
            var row = new ChartTableRow { Category = n > 0 ? leaf.Dims[0] : null };
            for (var i = 0; i < n; i++)
                row.Cells.Add(new ChartTableCell { Col = i, Key = $"dim:{i}", Value = leaf.Dims[i] });
            if (!ctx.IsPivot)
            {
                for (var j = 0; j < ctx.Aliases.Count; j++)
                    row.Cells.Add(new ChartTableCell { Col = n + j, Key = ctx.Aliases[j], Value = leaf.Vals.GetValueOrDefault(ctx.Aliases[j]) });
            }
            else
            {
                var pathKey = string.Join(KeySep, leaf.Dims);
                for (var c = 0; c < pivotCols.Count; c++)
                {
                    var (key, _, kind, j) = pivotCols[c];
                    object? v;
                    if (kind == "rowtotal")
                    {
                        var (sum, has) = LeafSeriesSum(leaf, ctx.Aliases[j]);
                        v = ctx.Additive[j] ? (has ? sum : null) : lk.RowTotal(pathKey, ctx.Aliases[j]);
                    }
                    else
                    {
                        v = leaf.Vals.GetValueOrDefault(key);
                    }
                    row.Cells.Add(new ChartTableCell { Col = n + c, Key = key, Value = v });
                }
            }
            rows.Add(row);
        }
    }

    /// <summary>分组表格：行维度纵向合并，每个上级分组后面跟一行小计</summary>
    private static void EmitGroups(Ctx ctx, List<Leaf> ordered, List<ChartTableRow> rows, Lookups lk)
    {
        var root = new Node();
        foreach (var leaf in ordered)
        {
            var node = root;
            foreach (var key in PathOf(ctx, leaf))
            {
                if (!node.ByKey.TryGetValue(key, out var child))
                {
                    child = new Node { Key = key };
                    node.ByKey[child.Key] = child;
                    node.Children.Add(child);
                }
                node = child;
            }
            node.Leaf = leaf;
        }
        foreach (var top in root.Children) EmitGroup(ctx, top, 1, new List<ChartTableCell>(), new List<string>(), rows, lk);
    }

    /// <summary>
    /// 一行数据挂在分组树的哪条路径上。带系列的 TOP N：「其他」是名单之外全部类别的合计，没有中间几级行维度，
    /// 直接挂它每个系列的行（科室 → 其他 → 门诊 / 住院），不再多出一层空白的医生。
    /// </summary>
    private static string[] PathOf(Ctx ctx, Leaf leaf)
        => leaf.IsOther && ctx.ByCategory && !ctx.IsPivot && leaf.Dims.Length > 2
            ? [leaf.Dims[0], leaf.Dims[^1]]
            : leaf.Dims;

    /// <summary>一个分组块占的行数：下级各块之和，加上自己的小计行</summary>
    private static int Height(Node node, bool showSubtotal)
        => node.Leaf != null
            ? 1
            : node.Children.Sum(c => Height(c, showSubtotal)) + (ShowsSubtotal(node, showSubtotal) ? 1 : 0);

    /// <summary>只有一行数据的分组不显示小计：那一行就是它的小计，再写一遍没有信息量</summary>
    private static bool ShowsSubtotal(Node node, bool showSubtotal)
        => showSubtotal && !IsSingleLeaf(node);

    private static bool IsSingleLeaf(Node node)
        => node.Leaf != null || (node.Children.Count == 1 && IsSingleLeaf(node.Children[0]));

    /// <param name="pending">要放在这个分组块第一行开头的单元格（上级分组的合并单元格）</param>
    /// <param name="path">从第一级到上一级的取值</param>
    private static void EmitGroup(Ctx ctx, Node node, int depth, List<ChartTableCell> pending, List<string> path,
        List<ChartTableRow> rows, Lookups lk)
    {
        var n = ctx.RowDims.Count;
        if (node.Leaf != null)
        {
            var leaf = node.Leaf;
            var row = new ChartTableRow { Category = leaf.Dims[0] };
            foreach (var p in pending) row.Cells.Add(new ChartTableCell { Col = p.Col, Key = p.Key, Value = p.Value, RowSpan = p.RowSpan });
            // 「其他」下面直接是系列行（路径比别的行短）：系列名仍然写在最后一列（列维度那一列），跳过的几列留空，和别的分组对得齐
            var leafPath = PathOf(ctx, leaf);
            var col = depth - 1;
            for (; col < n - 1 && leafPath.Length < n; col++)
                row.Cells.Add(new ChartTableCell { Col = col, Key = $"dim:{col}", Value = null });
            row.Cells.Add(new ChartTableCell { Col = col, Key = $"dim:{col}", Value = node.Key });
            for (var j = 0; j < ctx.Aliases.Count; j++)
                row.Cells.Add(new ChartTableCell { Col = n + j, Key = ctx.Aliases[j], Value = leaf.Vals.GetValueOrDefault(ctx.Aliases[j]) });
            rows.Add(row);
            return;
        }

        var first = new List<ChartTableCell>(pending)
        {
            new ChartTableCell { Col = depth - 1, Key = $"dim:{depth - 1}", Value = node.Key, RowSpan = Height(node, ctx.ShowSubtotal) }
        };
        var childPath = new List<string>(path) { node.Key };
        foreach (var child in node.Children)
        {
            EmitGroup(ctx, child, depth + 1, first, childPath, rows, lk);
            first = new List<ChartTableCell>(); // 只有分组块的第一行带这个分组的单元格，其余行被它纵向合并覆盖
        }

        if (!ShowsSubtotal(node, ctx.ShowSubtotal)) return;
        var sub = new ChartTableRow { Kind = "subtotal", Level = depth };
        // 本组及上级的单元格被纵向合并覆盖，"小计"写在下一列并横跨剩下的维度列
        sub.Cells.Add(new ChartTableCell { Col = depth, Key = "label", Value = SubtotalLabel, ColSpan = n - depth, IsLabel = true });
        var pathKey = string.Join(KeySep, childPath);
        for (var j = 0; j < ctx.Aliases.Count; j++)
            sub.Cells.Add(new ChartTableCell { Col = n + j, Key = ctx.Aliases[j], Value = GroupValue(ctx, node, j, lk, pathKey, depth) });
        rows.Add(sub);
    }

    private static ChartTableRow BuildTotalRow(Ctx ctx, List<Leaf> ordered,
        List<(string Key, string Label, string Kind, int Measure)> pivotCols, Lookups lk)
    {
        var n = ctx.RowDims.Count;
        var row = new ChartTableRow { Kind = "total" };
        row.Cells.Add(new ChartTableCell { Col = 0, Key = "label", Value = TotalLabel, ColSpan = n, IsLabel = true });
        var stem = StemOf(ordered);
        if (!ctx.IsPivot)
        {
            for (var j = 0; j < ctx.Aliases.Count; j++)
            {
                var alias = ctx.Aliases[j];
                var (s, h) = SumNode(stem, l => LeafNum(l, alias));
                row.Cells.Add(new ChartTableCell { Col = n + j, Key = alias, Value = ctx.Additive[j] ? (h ? s : null) : lk.Total(alias) });
            }
            return row;
        }

        for (var c = 0; c < pivotCols.Count; c++)
        {
            var (key, label, kind, j) = pivotCols[c];
            var alias = ctx.Aliases[j];
            // 行合计列的总计 = 各行的行合计相加（可加），或回库算的整表合计（非可加）；其余列 = 该列相加，或回库算的列合计
            var (s, h) = SumNode(stem, l => kind == "rowtotal" ? LeafSeriesNum(l, alias) : Num(l.Vals.GetValueOrDefault(key)));
            var v = ctx.Additive[j] ? (h ? s : null) : (kind == "rowtotal" ? lk.Total(alias) : lk.ColumnTotal(label, alias));
            row.Cells.Add(new ChartTableCell { Col = n + c, Key = key, Value = v });
        }
        return row;
    }

    /// <summary>把排序后的各行挂到一个根下面，复用分组的求和</summary>
    private static Node StemOf(List<Leaf> ordered)
    {
        var stem = new Node();
        foreach (var leaf in ordered) stem.Children.Add(new Node { Leaf = leaf });
        return stem;
    }

    private static ChartTableColumn NewMeasureColumn(Ctx ctx, Dictionary<string, ChartSpecTableColumn> settings,
        int j, string key, string label, string kind)
    {
        var m = ctx.Defs[j];
        var measureKey = !string.IsNullOrWhiteSpace(m.Alias) ? m.Alias : m.Field;
        settings.TryGetValue(measureKey, out var s);
        var group = s?.Group?.Trim();
        return new ChartTableColumn
        {
            Key = key,
            Label = label,
            Group = string.IsNullOrEmpty(group) ? null : group,
            Kind = kind,
            MeasureKey = measureKey,
            Format = m.Format,
            Additive = ctx.Additive[j],
            Hidden = s?.Hidden == true,
            Align = string.IsNullOrWhiteSpace(s?.Align) ? null : s!.Align!.Trim().ToLowerInvariant(),
            Width = s?.Width
        };
    }

    // ---------- 文字与数值 ----------

    /// <summary>单元格的显示文字：空为 ""，日期按 ISO 格式（带时间部分的保留时间），其余 ToString</summary>
    public static string CellText(object? v)
    {
        v = Clean(v);
        switch (v)
        {
            case null: return string.Empty;
            case string s: return s;
            case DateTime dt:
                return dt.TimeOfDay == TimeSpan.Zero ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            case DateTimeOffset dto:
                return dto.TimeOfDay == TimeSpan.Zero ? dto.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : dto.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            case bool b: return b ? "true" : "false";
            default: return Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty;
        }
    }

    /// <summary>去掉缓存层的占位、统一 JSON 元素</summary>
    public static object? Clean(object? v)
    {
        if (v == null || v == DBNull.Value) return null;
        if (v is JsonElement je)
        {
            return je.ValueKind switch
            {
                JsonValueKind.String => je.GetString(),
                JsonValueKind.Number => je.TryGetDecimal(out var d) ? d : je.GetDouble(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Null => null,
                _ => je.GetRawText()
            };
        }
        // 图表缓存把 null 换成了空对象占位，命中缓存时取出来的是它
        if (v is string or IConvertible && v is not Enum) return v;
        return null;
    }

    /// <summary>数值（不能转成数字的为 null）</summary>
    public static decimal? Num(object? v)
    {
        v = Clean(v);
        if (v == null) return null;
        try
        {
            switch (v)
            {
                case decimal d: return d;
                case double db: return double.IsFinite(db) ? (decimal)db : null;
                case float f: return float.IsFinite(f) ? (decimal)f : null;
                case string s:
                    return decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : null;
                default:
                    return v is IConvertible ? Convert.ToDecimal(v, CultureInfo.InvariantCulture) : null;
            }
        }
        catch
        {
            return null;
        }
    }

    private static decimal? LeafNum(Leaf leaf, string alias)
        // 交叉表的值按"别名␁列取值"存：没有按别名存的值，就取各列相加
        => leaf.Vals.ContainsKey(alias) ? Num(leaf.Vals[alias]) : LeafSeriesNum(leaf, alias);

    private static decimal? LeafSeriesNum(Leaf leaf, string alias)
    {
        var (sum, has) = LeafSeriesSum(leaf, alias);
        return has ? sum : null;
    }

    /// <summary>与图表渲染器一致的单元格文字（导出用）：小数位留空 = 最多 2 位并带千分位，百分比 = 数值 + %，可带单位</summary>
    public static string FormatCell(ChartTableColumn col, object? v)
    {
        v = Clean(v);
        if (v == null) return string.Empty;
        // 序号按原样显示：走数值格式会带出千分位（第 1000 行显示成 1,000）
        if (col.Kind == "dim" || col.Kind == "rownum") return CellText(v);
        var num = Num(v);
        if (num == null) return CellText(v);

        var fmt = col.Format;
        var unit = fmt?.Unit ?? string.Empty;
        if (string.Equals(fmt?.Type, "percent", StringComparison.OrdinalIgnoreCase))
        {
            // 与前端 toFixed 一致：没有指定小数位时固定 2 位
            var digits = fmt!.Decimals ?? 2;
            return Math.Round(num.Value, digits).ToString("F" + digits, CultureInfo.InvariantCulture) + "%" + unit;
        }
        var text = fmt?.Decimals switch
        {
            null => num.Value.ToString("#,0.##", CultureInfo.InvariantCulture),
            0 => num.Value.ToString("#,0", CultureInfo.InvariantCulture),
            { } d => num.Value.ToString("#,0." + new string('0', d), CultureInfo.InvariantCulture)
        };
        return text + unit;
    }

    // ---------- 小工具 ----------

    private static object? Get(Dictionary<string, object?> r, string key) => r.TryGetValue(key, out var v) ? v : null;

    /// <summary>一行数据的各个行维度（含作为最后一列显示的列维度）的显示文字</summary>
    private static string[] DimValues(Ctx ctx, Dictionary<string, object?> r)
    {
        var values = new string[ctx.RowDims.Count];
        for (var i = 0; i < values.Length; i++) values[i] = DimText(ctx, Get(r, ctx.RowDims[i].Field), i);
        return values;
    }

    /// <summary>一行数据的前 count 个行维度的显示文字（补充查询的结果只有前几级维度）</summary>
    private static string[] DimPrefix(Ctx ctx, Dictionary<string, object?> r, int count)
    {
        var values = new string[count];
        for (var i = 0; i < count; i++) values[i] = DimText(ctx, Get(r, ctx.RowDims[i].Field), i);
        return values;
    }

    /// <summary>
    /// 维度单元格的文字。按类别取前 N（带系列的 TOP N）时，行维度为空的类别显示成「(空)」：
    /// 它是一个正经类别，参与排名、也可能并入「其他」，留一片空白看不出这是一行数据。
    /// </summary>
    private static string DimText(Ctx ctx, object? value, int index)
    {
        var text = CellText(value);
        return text.Length == 0 && ctx.LabelNullDims && index < ctx.RealDimCount ? ChartQueryEngine.NullLabel : text;
    }

    /// <summary>
    /// 「其他」行从第几行开始：从最后一行往前数，连续的、第一个维度是「其他」的行。
    /// 带系列维度时「其他」每个系列取值一行，所以是一个连续的块；数不到就返回行数（没有「其他」）。
    /// </summary>
    private static int FirstOtherRow(ChartQueryPlan plan, List<Dictionary<string, object?>> rows)
    {
        if (plan.TableDims.Count == 0) return rows.Count;
        var firstDim = plan.TableDims[0].Field;
        var i = rows.Count;
        while (i > 0 && string.Equals(CellText(Get(rows[i - 1], firstDim)), OtherLabel, StringComparison.Ordinal)) i--;
        return i;
    }

    private static string PivotKey(string alias, string seriesValue) => alias + KeySep + seriesValue;

    private static string DimLabel(ChartSpecDimension d) => !string.IsNullOrWhiteSpace(d.Alias) ? d.Alias : d.Field;

    private static string MeasureLabel(ChartSpecMeasure m)
        => !string.IsNullOrWhiteSpace(m.Alias) ? m.Alias : (m.Field == "*" ? "计数" : m.Field);

    private static bool HasGrain(ChartSpecDimension d)
        => !string.IsNullOrWhiteSpace(d.Granularity) && !string.Equals(d.Granularity.Trim(), "none", StringComparison.OrdinalIgnoreCase);
}
