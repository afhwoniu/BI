using System.Text;
using Bi.Application.Charts;
using Bi.Application.Sql;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// 多端方案阶段5：四种表格形态。查询引擎的多行维度与补充查询、表格模型（层级排序 / 小计合计 / 合并 / 交叉表）、Excel 与 CSV 导出。
/// </summary>
public class TableChartTests
{
    private static Dictionary<string, object?> Row(params (string Key, object? Value)[] cells)
        => cells.ToDictionary(c => c.Key, c => c.Value);

    private static ChartQueryPlan PlanOf(ChartSpecV2 spec, string chartType = "table", string dbType = "mysql")
        => ChartQueryEngine.BuildPlan(spec, "SELECT 1", dbType, null, null, chartType: chartType);

    private static ChartSpecV2 Spec(Action<ChartSpecV2>? setup = null)
    {
        var spec = new ChartSpecV2();
        setup?.Invoke(spec);
        return spec;
    }

    private static ChartSpecDimension Dim(string field, string? alias = null, string? grain = null)
        => new() { Field = field, Alias = alias ?? field, Granularity = grain };

    private static ChartSpecMeasure M(string field, string alias, string agg = "sum", ChartSpecFormat? format = null)
        => new() { Field = field, Alias = alias, Agg = agg, Format = format };

    private const string Sep = "\u0001";

    private static (string Text, int RowSpan) Span(ChartTableCell c) => (Convert.ToString(c.Value) ?? "", c.RowSpan);
    private static List<Dictionary<string, object?>> Many(params Dictionary<string, object?>[] rows) => [.. rows];

    // ---------- 查询引擎 ----------

    [Theory]
    [InlineData("mysql")]
    [InlineData("postgres")]
    [InlineData("sqlserver")]
    public void Table_Plan_Uses_Up_To_Three_Row_Dims(string dbType)
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室"), Dim("doctor", "医生"), Dim("ward", "病区"), Dim("extra", "多余")];
            s.SeriesDimension = Dim("kind", "医保类型");
            s.Measures = [M("cnt", "人次")];
        });

        var plan = PlanOf(spec, dbType: dbType);

        Assert.Equal(["dept", "doctor", "ward"], plan.TableDims.Select(d => d.Field));
        Assert.Equal(3, plan.DimExprs.Count);
        Assert.Contains("dept AS dept, doctor AS doctor, ward AS ward, kind AS kind, SUM(cnt) AS 人次 FROM (SELECT * FROM (SELECT 1) AS t) AS t GROUP BY dept, doctor, ward, kind", plan.MainSql);
        // 列序：3 个行维度、系列、度量；并列时按各维度补次序键
        Assert.Contains("ORDER BY 5 DESC, 1 DESC, 2 DESC, 3 DESC, 4 DESC", plan.MainSql);
        Assert.Contains("表格最多支持 3 个行维度，多余的 1 个维度已忽略", plan.Skipped);
        Assert.Equal(["人次"], plan.MeasureAliases);
        Assert.Equal(["SUM(cnt) AS 人次"], plan.MeasureParts);
        Assert.Equal("SELECT * FROM (SELECT 1) AS t", plan.FilteredSql);
    }

    [Fact]
    public void Non_Table_Chart_Still_Uses_Only_First_Dim()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室"), Dim("doctor", "医生")];
            s.Measures = [M("cnt", "人次")];
        });

        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql", null, null);
        Assert.Single(plan.TableDims);
        Assert.Contains("dept AS dept, SUM(cnt) AS 人次 FROM (SELECT * FROM (SELECT 1) AS t) AS t GROUP BY dept ORDER BY 2 DESC, 1 DESC", plan.MainSql);
        Assert.Contains("当前仅支持 1 个行维度，多余的 1 个维度已忽略", plan.Skipped);
    }

    [Fact]
    public void Table_Sorts_By_Any_Row_Dim_And_By_Second_Measure()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室"), Dim("doctor", "医生")];
            s.Measures = [M("cnt", "人次"), M("fee", "费用")];
            s.Sort = new ChartSpecSort { Field = "doctor", Dir = "asc" };   // 按第二个行维度排：落到第 1 列
        });
        Assert.Contains("ORDER BY 1 ASC, 2 ASC", PlanOf(spec).MainSql);

        spec.Sort = new ChartSpecSort { Field = "费用", Dir = "desc" };
        Assert.Contains("ORDER BY 4 DESC, 1 DESC, 2 DESC", PlanOf(spec).MainSql);
    }

    [Fact]
    public void Table_Subtotal_Queries_Only_When_A_Measure_Is_Not_Additive()
    {
        ChartSpecV2 Group(string agg, bool topN = false) => Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室"), Dim("doctor", "医生"), Dim("ward", "病区")];
            s.Measures = [M("cnt", "人次"), M("fee", "均价", agg)];
            s.Table = new ChartSpecTable { Mode = "group", ShowTotal = true };
            s.TopN = new ChartSpecTopN { Enabled = topN };
        });

        // 求和、计数在内存里相加即可：不产生补充查询
        Assert.Empty(PlanOf(Group("sum")).TableQueries);

        var plan = PlanOf(Group("avg"));
        // 3 个行维度：按前 1 个、前 2 个维度各重算一次小计，外加整表合计
        Assert.Equal([("subtotal", 1), ("subtotal", 2), ("total", 0)], plan.TableQueries.Select(q => (q.Kind, q.Level)));
        Assert.Contains("SELECT dept AS dept, SUM(cnt) AS 人次, AVG(fee) AS 均价 FROM (SELECT * FROM (SELECT 1) AS t) AS t GROUP BY dept", plan.TableQueries[0].Sql);
        Assert.Contains("SELECT dept AS dept, doctor AS doctor, SUM(cnt) AS 人次, AVG(fee) AS 均价 FROM (SELECT * FROM (SELECT 1) AS t) AS t GROUP BY dept, doctor", plan.TableQueries[1].Sql);
        Assert.Contains("SELECT SUM(cnt) AS 人次, AVG(fee) AS 均价 FROM (SELECT * FROM (SELECT 1) AS t) AS t", plan.TableQueries[2].Sql);

        // 补充查询带着与主查询相同的筛选（行级数据权限的约束也在里面）
        var filtered = ChartQueryEngine.BuildPlan(Group("avg"), "SELECT 1", "mysql",
            [new ChartFilterSpec { Field = "dept", Operator = "=", Value = "内科" }], null, chartType: "table");
        Assert.Contains("WHERE dept = @p0) AS t GROUP BY dept, doctor", filtered.TableQueries[1].Sql);

        // 交叉表：行合计按全部行维度重算
        var pivot = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室")];
            s.SeriesDimension = Dim("m", "月份");
            s.Measures = [M("fee", "均价", "avg")];
            s.Table = new ChartSpecTable { Mode = "pivot", ShowTotal = true };
        });
        Assert.Equal([("rowtotal", 1), ("total", 0)], PlanOf(pivot).TableQueries.Select(q => (q.Kind, q.Level)));

        // TOP N 截断后小计只按显示出来的数据算，不回库
        Assert.Empty(PlanOf(Group("avg", topN: true)).TableQueries);
    }

    [Fact]
    public void Table_Extra_Queries_Use_Original_Parameter_Values()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室"), Dim("doctor", "医生")];
            s.Measures = [M("fee", "均价", "avg")];
            s.Table = new ChartSpecTable { Mode = "group", ShowTotal = true };
        });
        var plan = ChartQueryEngine.BuildPlan(spec, "SELECT 1", "mysql",
            [new ChartFilterSpec { Field = "月份", Operator = "=", Value = "2026-01" }], null, chartType: "table");

        // 同环比平移会就地改写主查询的参数值；补充查询用的是快照
        plan.Parameters[0].Value = "2025-01";
        Assert.Equal(2, plan.TableQueries.Count);
        Assert.All(plan.TableQueries, q => Assert.Equal("2026-01", Assert.Single(q.Parameters).Value));
    }

    [Fact]
    public void Pivot_Overflow_Queries_Group_By_Kept_Column_Values()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室")];
            s.SeriesDimension = Dim("m", "月份");
            s.Measures = [M("cnt", "人次")];
            s.Table = new ChartSpecTable { Mode = "pivot", ShowTotal = true };
        });
        var queries = ChartQueryEngine.BuildPivotTableQueries(PlanOf(spec), ["2026-01", "2026-02"]);

        Assert.Equal(["overflow", "columntotal"], queries.Select(q => q.Kind));
        Assert.Contains("dept AS dept, CASE WHEN m IN (@ov0, @ov1) THEN m ELSE '其他' END AS m, SUM(cnt) AS 人次 FROM (SELECT * FROM (SELECT 1) AS t) AS t GROUP BY dept, CASE WHEN m IN (@ov0, @ov1) THEN m ELSE '其他' END",
            queries[0].Sql);
        Assert.Contains("SELECT CASE WHEN m IN (@ov0, @ov1) THEN m ELSE '其他' END AS m, SUM(cnt) AS 人次 FROM (SELECT * FROM (SELECT 1) AS t) AS t GROUP BY CASE", queries[1].Sql);
        Assert.Equal(["2026-01", "2026-02"], queries[0].Parameters.Select(p => p.Value));
    }

    // ---------- 表格模型：基本表 ----------

    [Fact]
    public void Matrix_Rows_Sorted_By_Measure_With_Total_Row()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室")];
            s.Measures = [M("cnt", "人次"), M("fee", "费用")];
            s.Table = new ChartSpecTable { Mode = "matrix", ShowTotal = true };
        });
        var rows = new List<Dictionary<string, object?>>
        {
            Row(("dept", "内科"), ("人次", 1m), ("费用", 10.5m)),
            Row(("dept", "外科"), ("人次", 2m), ("费用", null))
        };

        var table = TableModelBuilder.Build(spec, PlanOf(spec), rows)!;

        Assert.Equal("matrix", table.Mode);
        Assert.Equal(["dim:0", "人次", "费用"], table.Columns.Select(c => c.Key));
        Assert.Equal(["科室", "人次", "费用"], table.Columns.Select(c => c.Label));
        Assert.Equal(["data", "data", "total"], table.Rows.Select(r => r.Kind));
        Assert.Equal(["外科", "内科"], table.Rows.Take(2).Select(r => r.Category));
        Assert.Equal(["外科", 2m, null], table.Rows[0].Cells.Select(c => c.Value));
        Assert.Equal(["内科", 1m, 10.5m], table.Rows[1].Cells.Select(c => c.Value));
        Assert.Equal("合计", table.Rows[2].Cells[0].Value);
        Assert.Equal([3m, 10.5m], table.Rows[2].Cells.Skip(1).Select(c => c.Value));   // 空值不计入合计
        Assert.Equal(2, table.DataRowCount);
    }

    [Fact]
    public void Matrix_Repeats_All_Row_Dims_And_Treats_Column_Dim_As_Last_Row_Dim()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室"), Dim("doctor", "医生")];
            s.SeriesDimension = Dim("kind", "医保类型");
            s.Measures = [M("cnt", "人次")];
            s.Table = new ChartSpecTable { Mode = "split" };
        });
        var rows = new List<Dictionary<string, object?>>
        {
            Row(("dept", "内科"), ("doctor", "甲"), ("kind", "自费"), ("人次", 3m)),
            Row(("dept", "内科"), ("doctor", "甲"), ("kind", "医保"), ("人次", 4m))
        };

        var table = TableModelBuilder.Build(spec, PlanOf(spec), rows)!;

        Assert.Equal("split", table.Mode);
        Assert.Equal(["科室", "医生", "医保类型", "人次"], table.Columns.Select(c => c.Label));
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(["内科", "甲", "医保", 4m], table.Rows[0].Cells.Select(c => c.Value));
    }

    [Fact]
    public void Legacy_Table_With_Series_Dim_Renders_As_Pivot()
    {
        // 老的表格图表没有表格配置，但带系列维度：以前就是按"行 × 列取值"画的，现在仍然按交叉表显示
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室")];
            s.SeriesDimension = Dim("m", "月份");
            s.Measures = [M("cnt", "人次")];
        });
        var rows = new List<Dictionary<string, object?>>
        {
            Row(("dept", "内科"), ("m", "1月"), ("人次", 10m)),
            Row(("dept", "内科"), ("m", "2月"), ("人次", 20m))
        };

        var table = TableModelBuilder.Build(spec, PlanOf(spec), rows)!;

        Assert.Equal("pivot", table.Mode);
        Assert.Equal(["科室", "2月", "1月", "合计"], table.Columns.Select(c => c.Label));
        Assert.Equal(["人次", "人次", "人次"], table.Columns.Skip(1).Select(c => c.Group));
        Assert.Equal([20m, 10m, 30m], table.Rows[0].Cells.Skip(1).Select(c => c.Value));
    }

    // ---------- 表格模型：分组表格 ----------

    [Fact]
    public void Group_Merges_Dim_Cells_Adds_Subtotals_And_Sorts_Each_Level()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室"), Dim("doctor", "医生")];
            s.Measures = [M("cnt", "人次")];
            s.Table = new ChartSpecTable { Mode = "group" };
        });
        var rows = new List<Dictionary<string, object?>>
        {
            Row(("dept", "内科"), ("doctor", "乙"), ("人次", 20m)),
            Row(("dept", "内科"), ("doctor", "甲"), ("人次", 30m)),
            Row(("dept", "外科"), ("doctor", "丙"), ("人次", 45m)),
            Row(("dept", "外科"), ("doctor", "丁"), ("人次", 5m)),
            Row(("dept", "儿科"), ("doctor", "戊"), ("人次", 50m))
        };

        var table = TableModelBuilder.Build(spec, PlanOf(spec), rows)!;

        Assert.Equal("group", table.Mode);
        // 三个科室合计都是 50：并列时按名称倒序（方向同主排序），所以是 外科、内科、儿科；科室内按人次倒序。
        // 儿科只有一行：不另起小计行
        Assert.Equal(
            ["data", "data", "subtotal", "data", "data", "subtotal", "data"],
            table.Rows.Select(r => r.Kind));

        var first = table.Rows[0];
        Assert.Equal(3, first.Cells[0].RowSpan);                 // 丙、丁、小计三行被"外科"这一格覆盖
        Assert.Equal(["外科", "丙", 45m], first.Cells.Select(c => c.Value));
        Assert.Equal(["丁", 5m], table.Rows[1].Cells.Select(c => c.Value));   // 被覆盖的位置不占位
        var sub = table.Rows[2];
        Assert.Equal((1, 1), (sub.Level, sub.Cells[0].Col));
        Assert.Null(sub.Category);
        Assert.Equal(((object?)"小计", 1, true), (sub.Cells[0].Value, sub.Cells[0].ColSpan, sub.Cells[0].IsLabel));
        Assert.Equal([50m, 50m], table.Rows.Where(r => r.Kind == "subtotal").Select(r => r.Cells[1].Value));
        Assert.Equal(["儿科", "戊", 50m], table.Rows[6].Cells.Select(c => c.Value));
        Assert.Equal(5, table.DataRowCount);
    }

    [Fact]
    public void Group_Three_Levels_Nests_Merges_And_Subtotals()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室"), Dim("ward", "病区"), Dim("doctor", "医生")];
            s.Measures = [M("cnt", "人次")];
            s.Table = new ChartSpecTable { Mode = "group" };
        });
        var rows = new List<Dictionary<string, object?>>
        {
            Row(("dept", "内科"), ("ward", "一病区"), ("doctor", "甲"), ("人次", 1m)),
            Row(("dept", "内科"), ("ward", "一病区"), ("doctor", "乙"), ("人次", 2m)),
            Row(("dept", "内科"), ("ward", "二病区"), ("doctor", "丙"), ("人次", 3m)),
            Row(("dept", "外科"), ("ward", "三病区"), ("doctor", "丁"), ("人次", 9m))
        };

        var table = TableModelBuilder.Build(spec, PlanOf(spec), rows)!;

        // 外科(9) 在前；内科(6) 里 二病区(3) 与一病区(3) 并列，按名称倒序 → 二病区在前；一病区内 乙(2) 在甲(1) 前。
        // 外科、二病区各只有一行数据，不另起小计；只有一病区（两行）和内科自己带小计
        Assert.Equal(
            ["data", "data", "data", "data", "subtotal", "subtotal"],
            table.Rows.Select(r => r.Kind));

        Assert.Equal([("外科", 1), ("三病区", 1)], table.Rows[0].Cells.Take(2).Select(Span));
        // "内科"这一格覆盖整个分组块：丙、乙、甲、一病区小计，再加上它自己的小计
        Assert.Equal([("内科", 5), ("二病区", 1)], table.Rows[1].Cells.Take(2).Select(Span));
        Assert.Equal([("一病区", 3), ("乙", 1)], table.Rows[2].Cells.Take(2).Select(Span));
        var wardSub = table.Rows[4];
        Assert.Equal((2, 2, 1), (wardSub.Level, wardSub.Cells[0].Col, wardSub.Cells[0].ColSpan));
        Assert.Equal(3m, wardSub.Cells[1].Value);
        // 科室小计：科室格被合并覆盖，"小计"写在下一列并横跨剩下的两个维度列
        var deptSub = table.Rows[5];
        Assert.Equal((1, 1, 2), (deptSub.Level, deptSub.Cells[0].Col, deptSub.Cells[0].ColSpan));
        Assert.Equal(6m, deptSub.Cells[1].Value);
    }

    [Fact]
    public void Group_Subtotal_Of_Average_Uses_Recomputed_Value_Not_Sum()
    {
        ChartSpecV2 Make(bool total) => Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室"), Dim("doctor", "医生")];
            s.Measures = [M("cnt", "人次"), M("fee", "均价", "avg")];
            s.Table = new ChartSpecTable { Mode = "group", ShowTotal = total };
        });
        var rows = new List<Dictionary<string, object?>>
        {
            Row(("dept", "内科"), ("doctor", "甲"), ("人次", 10m), ("均价", 100m)),
            Row(("dept", "内科"), ("doctor", "乙"), ("人次", 30m), ("均价", 300m))
        };

        // 没有回库重算的结果：平均的小计留空（不能把 100 + 300 当成小计），人次照常相加
        var noExtra = TableModelBuilder.Build(Make(false), PlanOf(Make(false)), rows)!;
        var plainSub = Assert.Single(noExtra.Rows.Skip(2));
        Assert.Equal(["小计", 40m, null], plainSub.Cells.Select(c => c.Value));

        var extra = new ChartTableExtra();
        extra.Add("subtotal", 1, [Row(("dept", "内科"), ("人次", 40m), ("均价", 250m))]);
        extra.Add("total", 0, [Row(("人次", 40m), ("均价", 250m))]);
        var withExtra = TableModelBuilder.Build(Make(true), PlanOf(Make(true)), rows, extra)!;
        Assert.Equal(250m, withExtra.Rows[2].Cells[2].Value);
        Assert.Equal(("total", 2), (withExtra.Rows[^1].Kind, withExtra.Rows[^1].Cells[0].ColSpan));
        Assert.Equal([40m, 250m], withExtra.Rows[^1].Cells.Skip(1).Select(c => c.Value));
    }

    // ---------- 表格模型：交叉表格 ----------

    [Fact]
    public void Pivot_Spreads_Column_Dim_Values_And_Adds_Row_And_Column_Totals()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室")];
            s.SeriesDimension = Dim("m", "月份");
            s.Measures = [M("cnt", "人次"), M("fee", "费用")];
            s.Table = new ChartSpecTable { Mode = "pivot", ShowTotal = true };
        });
        var rows = new List<Dictionary<string, object?>>
        {
            Row(("dept", "内科"), ("m", "1月"), ("人次", 10m), ("费用", 100m)),
            Row(("dept", "内科"), ("m", "2月"), ("人次", 20m), ("费用", 250m)),
            Row(("dept", "外科"), ("m", "1月"), ("人次", 5m), ("费用", 60m)),
            Row(("dept", "外科"), ("m", "3月"), ("人次", 8m), ("费用", null))
        };

        var table = TableModelBuilder.Build(spec, PlanOf(spec), rows)!;

        Assert.Equal("pivot", table.Mode);
        // 列：行维度，然后每个度量下面是各个月份（按第一个度量的合计从大到小：2月 20、1月 15、3月 8）和行合计
        Assert.Equal(
            ["科室", "2月", "1月", "3月", "合计", "2月", "1月", "3月", "合计"],
            table.Columns.Select(c => c.Label));
        Assert.Equal([null, "人次", "人次", "人次", "人次", "费用", "费用", "费用", "费用"], table.Columns.Select(c => c.Group));
        Assert.Equal(["dim", "measure", "measure", "measure", "rowtotal", "measure", "measure", "measure", "rowtotal"], table.Columns.Select(c => c.Kind));
        Assert.Equal($"人次{Sep}1月", table.Columns[2].Key);

        // 行按人次的行合计倒序：内科 30、外科 13
        Assert.Equal(["data", "data", "total"], table.Rows.Select(r => r.Kind));
        Assert.Equal(["内科", 20m, 10m, null, 30m, 250m, 100m, null, 350m], table.Rows[0].Cells.Select(c => c.Value));
        Assert.Equal(["外科", null, 5m, 8m, 13m, null, 60m, null, 60m], table.Rows[1].Cells.Select(c => c.Value));
        Assert.Equal(["合计", 20m, 15m, 8m, 43m, 250m, 160m, null, 410m], table.Rows[2].Cells.Select(c => c.Value));
        Assert.Equal((0, 1), (table.Rows[2].Cells[0].Col, table.Rows[2].Cells[0].ColSpan));
        Assert.Equal(Enumerable.Range(0, 9), table.Rows[2].Cells.Select(c => c.Col));
    }

    [Fact]
    public void Pivot_Orders_Date_Grain_Columns_By_Time()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室")];
            s.SeriesDimension = Dim("visit_date", "月份", "month");
            s.Measures = [M("cnt", "人次")];
            s.Table = new ChartSpecTable { Mode = "pivot" };
        });
        var rows = new List<Dictionary<string, object?>>
        {
            Row(("dept", "内科"), ("visit_date", "2026-03"), ("人次", 30m)),
            Row(("dept", "内科"), ("visit_date", "2026-01"), ("人次", 100m)),
            Row(("dept", "内科"), ("visit_date", "2026-02"), ("人次", 20m))
        };

        var table = TableModelBuilder.Build(spec, PlanOf(spec), rows)!;

        Assert.Equal(["科室", "2026-01", "2026-02", "2026-03", "合计"], table.Columns.Select(c => c.Label));
    }

    [Fact]
    public void Pivot_Caps_Columns_And_Merges_Overflow_Into_Other()
    {
        ChartSpecV2 Make(string agg) => Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室")];
            s.SeriesDimension = Dim("m", "月份");
            s.Measures = [M("cnt", "人次"), M("fee", "均价", agg)];
            s.Table = new ChartSpecTable { Mode = "pivot", MaxColumns = 5 };
        });
        var rows = new List<Dictionary<string, object?>>();
        for (var i = 1; i <= 9; i++)
        {
            rows.Add(Row(("dept", "内科"), ("m", $"{i}月"), ("人次", (decimal)i), ("均价", (decimal)(i * 10))));
            rows.Add(Row(("dept", "外科"), ("m", $"{i}月"), ("人次", (decimal)i), ("均价", (decimal)(i * 10))));
        }

        // 保留人次合计最大的 5 个月（9、8、7、6、5 月），1–4 月并进"其他"；可加度量在内存里相加
        var sum = TableModelBuilder.Build(Make("sum"), PlanOf(Make("sum")), rows)!;
        Assert.Equal(["9月", "8月", "7月", "6月", "5月", "其他", "合计"], sum.Columns.Where(c => c.Group == "人次").Select(c => c.Label));
        Assert.Equal("列维度取值超过 5 个，其余 4 个已并入“其他”", sum.Notice);
        Assert.Equal([10m, 45m], sum.Rows[0].Cells.Skip(6).Take(2).Select(c => c.Value));   // 1+2+3+4；行合计

        // 平均不能相加：没有回库重算时"其他"列与行合计留空
        var avg = Make("avg");
        var avgTable = TableModelBuilder.Build(avg, PlanOf(avg), rows)!;
        Assert.Equal(90m, avgTable.Rows[0].Cells[8].Value);    // 9 月的平均
        Assert.Null(avgTable.Rows[0].Cells[13].Value);        // "其他"列
        Assert.Null(avgTable.Rows[0].Cells[14].Value);        // 行合计

        // 回库重算后用它的结果
        var extra = new ChartTableExtra();
        extra.Add("overflow", 1, [Row(("dept", "内科"), ("m", "其他"), ("人次", 10m), ("均价", 25m))]);
        extra.Add("rowtotal", 1, [Row(("dept", "内科"), ("人次", 45m), ("均价", 33m))]);
        var rebuilt = TableModelBuilder.Build(avg, PlanOf(avg), rows, extra)!;
        Assert.Equal([25m, 33m], rebuilt.Rows[0].Cells.Skip(13).Select(c => c.Value));
    }

    [Fact]
    public void Pivot_Column_Total_Of_Average_Uses_Recomputed_Value()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室")];
            s.SeriesDimension = Dim("m", "月份");
            s.Measures = [M("cnt", "人次"), M("fee", "均价", "avg")];
            s.Table = new ChartSpecTable { Mode = "pivot", ShowTotal = true, ShowRowTotal = false };
        });
        var rows = new List<Dictionary<string, object?>>
        {
            Row(("dept", "内科"), ("m", "1月"), ("人次", 10m), ("均价", 100m)),
            Row(("dept", "外科"), ("m", "1月"), ("人次", 30m), ("均价", 400m))
        };
        var extra = new ChartTableExtra();
        extra.Add("columntotal", 0, [Row(("m", "1月"), ("人次", 40m), ("均价", 325m))]);
        extra.Add("total", 0, [Row(("人次", 40m), ("均价", 325m))]);

        var table = TableModelBuilder.Build(spec, PlanOf(spec), rows, extra)!;

        // 列合计 = 整表在这个列取值上的平均，不是 100 + 400
        Assert.Equal([40m, 325m], table.Rows[^1].Cells.Skip(1).Select(c => c.Value));
    }

    [Fact]
    public async Task Runner_Recalculates_Column_Totals_Even_Without_Overflow_And_Skips_All_Extras_Under_Top_N()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室")];
            s.SeriesDimension = Dim("m", "月份");
            s.Measures = [M("fee", "均价", "avg")];
            s.Table = new ChartSpecTable { Mode = "pivot", ShowTotal = true, ShowRowTotal = true };
        });
        var rows = new List<Dictionary<string, object?>>
        {
            Row(("dept", "内科"), ("m", "1月"), ("均价", 100m)),
            Row(("dept", "外科"), ("m", "2月"), ("均价", 400m))
        };
        var ran = new List<string>();
        Task<List<Dictionary<string, object?>>> Exec(string sql, List<BusinessSqlParam> _)
        {
            ran.Add(sql);
            // 按 SQL 的形状回数：没有分组 = 整表合计；带"其他"但不含行维度 = 列合计；其余 = 行合计
            if (!sql.Contains("GROUP BY")) return Task.FromResult(Many(Row(("均价", 250m))));
            if (sql.Contains("'其他'") && !sql.Contains("AS dept"))
                return Task.FromResult(Many(Row(("m", "1月"), ("均价", 110m)), Row(("m", "2月"), ("均价", 390m))));
            return Task.FromResult(Many(Row(("dept", "内科"), ("均价", 120m)), Row(("dept", "外科"), ("均价", 380m))));
        }

        // 列取值只有 2 个，没有并入"其他"：仍然回库算了行合计、列合计、整表合计
        var table = (await ChartTableRunner.BuildAsync(spec, PlanOf(spec), rows, Exec))!;

        Assert.Equal(3, ran.Count);
        // 列取值按第一个度量的合计从大到小排，行也一样
        Assert.Equal(["2月", "1月", "合计"], table.Columns.Skip(1).Select(c => c.Label));
        Assert.Equal(new object?[] { 400m, null, 380m }, table.Rows[0].Cells.Skip(1).Select(c => c.Value).ToArray());
        Assert.Equal(new object?[] { null, 100m, 120m }, table.Rows[1].Cells.Skip(1).Select(c => c.Value).ToArray());
        Assert.Equal(new object?[] { 390m, 110m, 250m }, table.Rows[2].Cells.Skip(1).Select(c => c.Value).ToArray());

        // TOP N 截断后小计、合计只按显示出来的数据算：一条补充查询都不发，非可加度量的行合计、合计格留空
        spec.TopN = new ChartSpecTopN { Enabled = true, Count = 1 };
        ran.Clear();
        var truncated = (await ChartTableRunner.BuildAsync(spec, PlanOf(spec), rows, Exec))!;

        Assert.Empty(ran);
        Assert.All(truncated.Rows, r => Assert.Null(r.Cells[^1].Value));
        Assert.Equal(new object?[] { null, null, null }, truncated.Rows[^1].Cells.Skip(1).Select(c => c.Value).ToArray());
    }

    [Fact]
    public void Csv_Flattens_Two_Level_Header_To_Parent_Child()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室")];
            s.Measures = [M("cnt", "人次"), M("fee", "费用"), M("rate", "占比")];
            s.Table = new ChartSpecTable
            {
                Columns = [new ChartSpecTableColumn { Key = "费用", Group = "收入" }, new ChartSpecTableColumn { Key = "占比", Group = "收入" }]
            };
        });
        var table = TableModelBuilder.Build(spec, PlanOf(spec), [Row(("dept", "内科"), ("人次", 1m), ("费用", 2m), ("占比", 3m))])!;

        var lines = Encoding.UTF8.GetString(TableExporter.ToCsv(table)).Split("\r\n");

        // CSV 只有一行表头：两层表头拼成"上级-本列"，没有上级的只写自己的列名
        Assert.Equal("\uFEFF科室,人次,收入-费用,收入-占比", lines[0]);
        Assert.Equal("内科,1,2,3", lines[1]);
        Assert.Equal([""], lines.Skip(2));
    }

    [Fact]
    public void Top_N_Other_Row_Stays_Last_And_Mode_Falls_Back_With_Notice()
    {
        var top = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室")];
            s.Measures = [M("cnt", "人次")];
            s.TopN = new ChartSpecTopN { Enabled = true, Count = 2 };
            s.Table = new ChartSpecTable { ShowTotal = true };
        });
        // "其他"行是查询接在最后的那一行
        var table = TableModelBuilder.Build(top, PlanOf(top),
        [
            Row(("dept", "内科"), ("人次", 3m)),
            Row(("dept", "外科"), ("人次", 5m)),
            Row(("dept", "其他"), ("人次", 999m))
        ])!;
        Assert.Equal(["外科", "内科", "其他"], table.Rows.Take(3).Select(r => r.Category));
        Assert.Equal(("total", (object?)1007m), (table.Rows[^1].Kind, table.Rows[^1].Cells[1].Value));

        // 交叉表没有列维度、分组表只有一个行维度：按基本表显示并说明原因
        var noSeries = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室")];
            s.Measures = [M("cnt", "人次")];
            s.Table = new ChartSpecTable { Mode = "pivot" };
        });
        var fallback = TableModelBuilder.Build(noSeries, PlanOf(noSeries), [])!;
        Assert.Equal(("matrix", "交叉表格需要行维度和列维度（系列维度），当前按基本表显示"), (fallback.Mode, fallback.Notice));

        var oneDim = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室")];
            s.Measures = [M("cnt", "人次")];
            s.Table = new ChartSpecTable { Mode = "group" };
        });
        Assert.Equal("matrix", TableModelBuilder.Build(oneDim, PlanOf(oneDim), [])!.Mode);

        // 一个维度、度量都没有：没有表格模型
        var empty = new ChartSpecV2();
        Assert.Null(TableModelBuilder.Build(empty, PlanOf(empty), []));
    }

    [Fact]
    public void Table_Columns_Carry_Settings_And_Cell_Text_Formatting()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室")];
            s.Measures =
            [
                M("cnt", "人次", format: new ChartSpecFormat { Decimals = 0 }),
                M("fee", "费用", format: new ChartSpecFormat { Unit = "元" }),
                M("rate", "占比", "avg", new ChartSpecFormat { Type = "percent" })
            ];
            s.Table = new ChartSpecTable
            {
                Columns =
                [
                    new ChartSpecTableColumn { Key = "费用", Group = "收入", Hidden = true, Width = 120, Align = "center" },
                    new ChartSpecTableColumn { Key = "占比", Group = "收入" }
                ]
            };
        });
        var table = TableModelBuilder.Build(spec, PlanOf(spec), [Row(("dept", "内科"), ("人次", 1234.6m), ("费用", 12345.678m), ("rate", 12.5))])!;

        Assert.Null(table.Columns[1].Group);
        Assert.Equal(("收入", true, 120, "center"), (table.Columns[2].Group, table.Columns[2].Hidden, table.Columns[2].Width ?? 0, table.Columns[2].Align));
        Assert.Equal(("占比", false), (table.Columns[3].MeasureKey, table.Columns[3].Additive));

        Assert.Equal("1,235", TableModelBuilder.FormatCell(table.Columns[1], 1234.6m));        // 指定 0 位小数
        Assert.Equal("136", TableModelBuilder.FormatCell(table.Columns[1], 136m));
        Assert.Equal("12,345.68元", TableModelBuilder.FormatCell(table.Columns[2], 12345.678m)); // 自动：最多 2 位 + 千分位 + 单位
        Assert.Equal("12.50%", TableModelBuilder.FormatCell(table.Columns[3], 12.5));             // 百分比与前端 toFixed 一致
        Assert.Equal("", TableModelBuilder.FormatCell(table.Columns[1], null));
        Assert.Equal("", TableModelBuilder.FormatCell(table.Columns[1], new object()));            // 缓存层的空占位
        Assert.Equal("2026-02-01", TableModelBuilder.CellText(new DateTime(2026, 2, 1, 0, 0, 0)));
        Assert.Equal("2026-02-01 08:30:00", TableModelBuilder.CellText(new DateTime(2026, 2, 1, 8, 30, 0)));

        // 两层表头：没有分组的列在上一层直接占两行；隐藏的列不占表头
        var header = TableExporter.BuildHeaderRows(table.Columns.Where(c => !c.Hidden).ToList());
        Assert.Equal(2, header.Count);
        Assert.Equal([("科室", 1, 2), ("人次", 1, 2), ("收入", 1, 1)], header[0].Select(h => (h.Label, h.ColSpan, h.RowSpan)));
        Assert.Equal(["占比"], header[1].Select(h => h.Label));
    }

    // ---------- 导出 ----------

    [Fact]
    public void Xlsx_Has_Title_Merged_Group_Cells_Subtotals_And_Number_Formats()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室"), Dim("doctor", "医生")];
            s.Measures =
            [
                M("cnt", "人次", format: new ChartSpecFormat { Decimals = 0 }),
                M("fee", "费用", format: new ChartSpecFormat { Unit = "元" })
            ];
            s.Table = new ChartSpecTable { Mode = "group", ShowTotal = true };
        });
        var table = TableModelBuilder.Build(spec, PlanOf(spec),
        [
            Row(("dept", "内科"), ("doctor", "甲"), ("人次", 20m), ("费用", 2000m)),
            Row(("dept", "内科"), ("doctor", "乙"), ("人次", 30m), ("费用", 4000m)),
            Row(("dept", "外科"), ("doctor", "丙"), ("人次", 45m), ("费用", 4500.5m))
        ])!;

        var bytes = TableExporter.ToXlsx(table, "各科室医生人次/月度:汇总");

        using var wb = new XSSFWorkbook(new MemoryStream(bytes));
        var sheet = wb.GetSheetAt(0);
        Assert.Equal("各科室医生人次月度汇总", sheet.SheetName);          // 去掉 Excel 工作表名里不允许的 / 和 :
        Assert.Equal("各科室医生人次/月度:汇总", sheet.GetRow(0).GetCell(0).StringCellValue);
        Assert.Equal(["科室", "医生", "人次", "费用"], Enumerable.Range(0, 4).Select(i => sheet.GetRow(1).GetCell(i).StringCellValue));
        // 合并区域：标题横跨 4 列；"内科"纵跨 乙、甲、小计三行
        var merged = sheet.MergedRegions.Select(r => r.FormatAsString()).ToList();
        Assert.Contains("A1:D1", merged);
        Assert.Contains("A3:A5", merged);
        // 小计行（第 5 行）：加粗，数值是数字格而不是文字
        var sub = sheet.GetRow(4);
        Assert.Equal("小计", sub.GetCell(1).StringCellValue);
        Assert.True(wb.GetFontAt(sub.GetCell(1).CellStyle.FontIndex).IsBold);
        Assert.Equal((CellType.Numeric, 50.0), (sub.GetCell(2).CellType, sub.GetCell(2).NumericCellValue));
        // 合计行（第 7 行：外科只有一行数据，不另起小计）
        Assert.Equal("合计", sheet.GetRow(6).GetCell(0).StringCellValue);
        Assert.Equal((95.0, true), (sheet.GetRow(6).GetCell(2).NumericCellValue, wb.GetFontAt(sheet.GetRow(6).GetCell(2).CellStyle.FontIndex).IsBold));
        Assert.Equal(10500.5, sheet.GetRow(6).GetCell(3).NumericCellValue);
        // 数值格式与屏幕上一致
        Assert.Equal("#,0", sheet.GetRow(2).GetCell(2).CellStyle.GetDataFormatString());
        Assert.Equal("#,0.##\"元\"", sheet.GetRow(2).GetCell(3).CellStyle.GetDataFormatString());
    }

    [Fact]
    public void Xlsx_Hides_Columns_And_Writes_Two_Level_Header()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室")];
            s.Measures = [M("cnt", "人次"), M("fee", "费用"), M("rate", "占比")];
            s.Table = new ChartSpecTable
            {
                Columns =
                [
                    new ChartSpecTableColumn { Key = "费用", Group = "收入", Hidden = true },
                    new ChartSpecTableColumn { Key = "占比", Group = "收入" }
                ]
            };
        });
        var table = TableModelBuilder.Build(spec, PlanOf(spec), [Row(("dept", "内科"), ("人次", 1m), ("费用", 2m), ("占比", 3m))])!;

        using var wb = new XSSFWorkbook(new MemoryStream(TableExporter.ToXlsx(table, null)));
        var sheet = wb.GetSheetAt(0);

        Assert.Equal("表格", sheet.SheetName);
        Assert.Equal(3, Enumerable.Range(0, 3).Count(i => sheet.GetRow(0).GetCell(i) != null));   // 只有 3 列：科室、人次、占比
        Assert.Equal("科室", sheet.GetRow(0).GetCell(0).StringCellValue);
        Assert.Equal("收入", sheet.GetRow(0).GetCell(2).StringCellValue);
        // 第二层表头只有"占比"一格：科室、人次在上一层纵向占了两行
        Assert.Equal([CellType.Blank, CellType.Blank], new[] { sheet.GetRow(1).GetCell(0), sheet.GetRow(1).GetCell(1) }.Select(c => c.CellType));
        Assert.Equal("占比", sheet.GetRow(1).GetCell(2).StringCellValue);
        Assert.Contains("A1:A2", sheet.MergedRegions.Select(r => r.FormatAsString()));
        Assert.Equal(["内科", 1.0, 3.0], Enumerable.Range(0, 3).Select(i =>
        {
            var c = sheet.GetRow(2).GetCell(i);
            return c.CellType == CellType.Numeric ? (object)c.NumericCellValue : c.StringCellValue;
        }));
    }

    [Fact]
    public void Csv_Has_Bom_Quotes_Fields_Repeats_Merged_Cells_And_Guards_Formulas()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室"), Dim("doctor", "医生")];
            s.Measures =
            [
                M("cnt", "人次", format: new ChartSpecFormat { Decimals = 0 }),
                M("fee", "费用", format: new ChartSpecFormat { Unit = "元" })
            ];
            s.Table = new ChartSpecTable { Mode = "group", ShowTotal = true };
        });
        var table = TableModelBuilder.Build(spec, PlanOf(spec),
        [
            Row(("dept", "内科,一区"), ("doctor", "甲"), ("人次", 20m), ("费用", 2000m)),
            Row(("dept", "内科,一区"), ("doctor", "乙"), ("人次", 30m), ("费用", null)),
            Row(("dept", "=外科"), ("doctor", "丙"), ("人次", 45m), ("费用", 4500.5m))
        ])!;

        var bytes = TableExporter.ToCsv(table);
        var text = Encoding.UTF8.GetString(bytes);
        var lines = text.Split("\r\n");

        Assert.Equal([0xEF, 0xBB, 0xBF], bytes.Take(3));                     // UTF-8 BOM：Excel 直接打开中文不乱码
        Assert.Equal("\uFEFF科室,医生,人次,费用", lines[0]);                 // 表头是列名；单位跟着数值走
        // 被纵向合并覆盖的位置把上一格的内容重复写出，CSV 的每一行都是完整数据
        Assert.Equal("\"内科,一区\",乙,30,", lines[1]);                      // 含逗号的加引号；空值留空
        Assert.Equal("\"内科,一区\",甲,20,\"2,000元\"", lines[2]);
        Assert.Equal("\"内科,一区\",小计,50,\"2,000元\"", lines[3]);
        Assert.Equal("'=外科,丙,45,\"4,500.5元\"", lines[4]);               // 以 = 开头的文字前面加单引号，防止被当成公式；只有一行的分组没有小计行
        Assert.Equal("合计,,95,\"6,500.5元\"", lines[5]);                  // "合计"横跨两个维度列：后一列留空
        Assert.Equal([""], lines.Skip(6));                                   // 以 CRLF 结束
    }

    // ---------- 序号列 ----------

    [Fact]
    public void Row_Numbers_Prepend_A_Column_And_Skip_Subtotal_Rows()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室")];
            s.Measures = [M("cnt", "人次")];
            s.Table = new ChartSpecTable { ShowRowNumber = true, ShowTotal = true };
        });
        var table = TableModelBuilder.Build(spec, PlanOf(spec), [Row(("dept", "内科"), ("人次", 20m)), Row(("dept", "外科"), ("人次", 45m))])!;

        Assert.Equal(["序号", "科室", "人次"], table.Columns.Select(c => c.Label));
        Assert.Equal("rownum", table.Columns[0].Key);
        Assert.Equal([(1, "外科"), (2, "内科")], table.Rows.Take(2).Select(r => (Convert.ToInt32(r.Cells[0].Value), Convert.ToString(r.Cells[1].Value))));   // 行序同普通表格：默认按度量降序
        Assert.Equal([2, 2], table.Rows.Take(2).Select(r => r.Cells[2].Col));   // 原来的列都往后挪了一位
        // 合计行不编号：序号列空着，"合计"落在科室列上
        Assert.Equal(["合计", "65"], table.Rows[2].Cells.Select(c => Convert.ToString(c.Value)));
        Assert.Equal(1, table.Rows[2].Cells[0].Col);

        using var wb = new XSSFWorkbook(new MemoryStream(TableExporter.ToXlsx(table, null)));
        var sheet = wb.GetSheetAt(0);
        Assert.Equal(["序号", "科室", "人次"], Enumerable.Range(0, 3).Select(i => sheet.GetRow(0).GetCell(i).StringCellValue));
        Assert.Equal((1.0, "0"), (sheet.GetRow(1).GetCell(0).NumericCellValue, sheet.GetRow(1).GetCell(0).CellStyle.GetDataFormatString()));   // 不带千分位
        Assert.Equal(CellType.Blank, sheet.GetRow(3).GetCell(0).CellType);

        var csv = Encoding.UTF8.GetString(TableExporter.ToCsv(table)).Split("\r\n");
        Assert.Equal("\uFEFF序号,科室,人次", csv[0]);
        Assert.Equal("1,外科,45", csv[1]);
        Assert.Equal("2,内科,20", csv[2]);
        Assert.Equal(",合计,65", csv[3]);
    }

    // ---------- 条件格式 ----------

    [Fact]
    public void Rule_Matching_Scale_And_Colors()
    {
        ChartSpecTableRule R(string op, double? v, double? v2 = null)
            => new() { Key = "人次", Type = "highlight", Operator = op, Value = v, Value2 = v2 };

        Assert.True(TableRules.Matches(R("<", 0), -0.5m));
        Assert.False(TableRules.Matches(R("<", 0), 0m));
        Assert.True(TableRules.Matches(R("between", 10, 20), 20m));
        Assert.False(TableRules.Matches(R("between", 10, 20), 20.01m));
        Assert.False(TableRules.Matches(R(">", null), 100m));          // 没填阈值：不命中
        Assert.Equal([true, false], new[] { TableRules.Matches(R("=", 0.1), 0.1m), TableRules.Matches(R("!=", 0.1), 0.1m) });

        Assert.Equal(0.5, TableRules.ScalePosition(15m, 10m, 20m));
        Assert.Equal(1.0, TableRules.ScalePosition(25m, 10m, 20m));    // 超出刻度按满格
        Assert.Equal(1.0, TableRules.ScalePosition(5m, 5m, 5m));        // 全部相同按满格

        Assert.Equal([0x54, 0x70, 0xC6], TableRules.HexToRgb("#5470C6"));
        Assert.Equal([0x54, 0x70, 0xC6], TableRules.HexToRgb("5470C680"));   // 带透明度的只取颜色
        Assert.Null(TableRules.HexToRgb("#12"));
        Assert.Null(TableRules.HexToRgb("红色"));
        // 主色掺 60%：数据条、色阶的高端不是纯色，数字压在上面还看得清
        Assert.Equal([152, 169, 221], TableRules.Blend(TableRules.HexToRgb("#5470C6")!, TableRules.TintRatio));
        var (low, high) = TableRules.ScaleColors(new ChartSpecTableRule { Type = "colorScale" });
        Assert.Equal([0xEE, 0xF3, 0xFF], low);
        Assert.Equal([152, 169, 221], high);

        Assert.Equal(["colorScale", "highlight", "dataBar", "dataBar"], new[] { "ColorScale", "highlight", "xyz", null }.Select(TableRules.NormalizeType));
        var column = new ChartTableColumn { MeasureKey = "人次" };
        Assert.True(TableRules.AppliesTo(new ChartSpecTableRule { Key = " 人次 " }, column));     // 忽略大小写和首尾空格
        Assert.False(TableRules.AppliesTo(new ChartSpecTableRule { Key = "费用" }, column));
        Assert.False(TableRules.AppliesTo(new ChartSpecTableRule { Key = "人次" }, new ChartTableColumn()));    // 维度列、序号列没有度量别名
    }

    [Fact]
    public void Xlsx_Applies_Highlight_Data_Bars_And_Color_Scales()
    {
        var spec = Spec(s =>
        {
            s.Dimensions = [Dim("dept", "科室"), Dim("doctor", "医生")];
            s.Measures = [M("cnt", "人次"), M("fee", "费用"), M("fee", "均价", "avg")];
            s.Table = new ChartSpecTable
            {
                Mode = "group", ShowTotal = true,
                Rules =
                [
                    new ChartSpecTableRule { Key = "人次", Type = "highlight", Operator = ">", Value = 25, Color = "#FF0000" },
                    new ChartSpecTableRule { Key = "费用", Type = "dataBar" },
                    // 同一列上排在前面的规则优先：费用的色阶不再生效（与页面一致）
                    new ChartSpecTableRule { Key = "费用", Type = "colorScale" },
                    new ChartSpecTableRule { Key = "均价", Type = "colorScale", Color = "#5470C6" }
                ]
            };
        });
        var table = TableModelBuilder.Build(spec, PlanOf(spec),
        [
            Row(("dept", "内科"), ("doctor", "甲"), ("人次", 20m), ("费用", 2000m), ("均价", 100m)),
            Row(("dept", "内科"), ("doctor", "乙"), ("人次", 30m), ("费用", 4000m), ("均价", 300m)),
            Row(("dept", "外科"), ("doctor", "丙"), ("人次", 45m), ("费用", 4500m), ("均价", 50m))
        ])!;

        using var wb = new XSSFWorkbook(new MemoryStream(TableExporter.ToXlsx(table, null, spec.Table.Rules)));
        var sheet = wb.GetSheetAt(0);
        // 行序：乙 30、甲 20、内科小计 50、外科 45、合计 95
        byte[]? FontColor(int row) => ((XSSFFont)wb.GetFontAt(sheet.GetRow(row).GetCell(2).CellStyle.FontIndex)).GetXSSFColor()?.RGB;
        Assert.Equal([255, 0, 0], FontColor(1));     // 乙 30
        Assert.NotEqual([255, 0, 0], FontColor(2));  // 甲 20：没到阈值
        Assert.Equal([255, 0, 0], FontColor(3));     // 小计 50：小计、合计行同样按阈值高亮
        Assert.Equal([255, 0, 0], FontColor(5));     // 合计 95

        // 数据条、色阶只盖数据行：分组表里小计行夹在中间，所以是一段一段的；每一列一条规则
        var cf = (XSSFSheetConditionalFormatting)((XSSFSheet)sheet).SheetConditionalFormatting;
        Assert.Equal(2, cf.NumConditionalFormattings);
        string[] Ranges(int i) => cf.GetConditionalFormattingAt(i).GetFormattingRanges().Select(r => r.FormatAsString()).ToArray();
        Assert.Equal(["D2:D3", "D5"], Ranges(0));         // 费用：数据条（外科只有一行，是单独一格）
        Assert.Equal(["E2:E3", "E5"], Ranges(1));         // 均价：色阶
        // NPOI 写出的规则带着 dxfId="0"：样式表里必须有这个样式差异，否则 Excel 打开时报文件损坏
        Assert.NotNull(wb.GetStylesSource().GetDxfAt(0));
        Assert.NotNull(((XSSFConditionalFormattingRule)cf.GetConditionalFormattingAt(0).GetRule(0)).DataBarFormatting);
        var scale = ((XSSFConditionalFormattingRule)cf.GetConditionalFormattingAt(1).GetRule(0)).ColorScaleFormatting;
        Assert.Equal(2, scale.NumControlPoints);
        Assert.Equal([0xEE, 0xF3, 0xFF], scale.Colors[0].RGB);
        Assert.Equal([152, 169, 221], scale.Colors[1].RGB);

        // 不带规则导出时什么条件格式都没有
        using var plain = new XSSFWorkbook(new MemoryStream(TableExporter.ToXlsx(table, null)));
        Assert.Equal(0, ((XSSFSheet)plain.GetSheetAt(0)).SheetConditionalFormatting.NumConditionalFormattings);
    }
}
