using System.Globalization;
using System.Text.Json;
using Bi.Application.Charts;
using Bi.Application.Sql;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// 体验优化阶段 C（T3）：带系列维度的 TOP N 按「类别」取前 N。
/// 以前是把「类别 × 系列」的组合行硬截断，一个类别可能只剩部分系列，也没有「其他」。
/// 现在：① 按类别合计排出前 N 个类别；② 主查询只取这些类别的全部系列；③ 名单之外的并成「其他」，按系列合计，排在最后。
/// 后来补上：不带系列的 TOP N 加同环比时，平移查询也沿用本期的名单（原来查的是上期自己的前 N 名，和本期名单对不上）。
/// </summary>
public class TopNByCategoryTests
{
    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
        { "科室", "性别", "医生", "费用", "人次", "类型", "就诊日期", "月份" };

    private static Dictionary<string, object?> Row(params (string Key, object? Value)[] cells)
        => cells.ToDictionary(c => c.Key, c => c.Value);

    /// <summary>月份 × 科室（系列）× 费用，带 TOP N。withSeries = false 用来对照「不带系列时行为不变」</summary>
    private static ChartSpecV2 Spec(int count = 3, bool showOther = true, bool withSeries = true, string? sortField = null, Action<ChartSpecV2>? extra = null)
    {
        var spec = new ChartSpecV2();
        spec.Dimensions.Add(new ChartSpecDimension { Field = "科室" });
        if (withSeries) spec.SeriesDimension = new ChartSpecDimension { Field = "性别" };
        spec.Measures.Add(new ChartSpecMeasure { Field = "费用", Agg = "sum" });
        if (sortField != null) spec.Sort = new ChartSpecSort { Field = sortField, Dir = "desc" };
        spec.TopN = new ChartSpecTopN { Enabled = true, Count = count, ShowOther = showOther };
        extra?.Invoke(spec);
        return spec;
    }

    private static ChartQueryPlan Plan(ChartSpecV2 spec, string dialect = "mysql", List<ChartFilterSpec>? filters = null, string? chartType = null)
        => ChartQueryEngine.BuildPlan(spec, "SELECT 1", dialect, filters, Allowed, chartType: chartType);

    private const string Inner = "SELECT * FROM (SELECT 1) AS t";

    // ---------- 查询计划 ----------

    [Fact]
    public void Plan_Ranks_Categories_Without_The_Series_And_Keeps_All_Their_Series()
    {
        var plan = Plan(Spec(count: 5));

        Assert.True(plan.TopNByCategory);
        Assert.Equal(5, plan.TopNRows);
        // ① 类别合计：不带系列分组，排序依据的度量在类别内跨系列求和；并列按类别名定先后；LIMIT N
        Assert.Equal($"SELECT 科室 AS 科室, SUM(费用) AS 费用 FROM ({Inner}) AS t GROUP BY 科室 ORDER BY 2 DESC, 1 DESC LIMIT 5", plan.TopCategoriesSql);
        // ② 主查询：类别 × 系列，不限行（名单出来后由取数入口补上「只取这些类别」的条件）
        Assert.Equal($"SELECT 科室 AS 科室, 性别 AS 性别, SUM(费用) AS 费用 FROM ({Inner}) AS t GROUP BY 科室, 性别 ORDER BY 3 DESC, 1 DESC, 2 DESC", plan.MainSql);
        // ③「其他」：名单之外的全部类别，按系列合计
        Assert.Equal($"SELECT '其他' AS 科室, 性别 AS 性别, SUM(费用) AS 费用 FROM ({Inner}) AS t GROUP BY 性别", plan.OtherSql);
        // 不再按「主查询正好 N 行」判断要不要查其他
        Assert.False(plan.NeedOtherWhenFull);
        Assert.Empty(plan.Skipped);
    }

    [Theory]
    [InlineData("postgres", "GROUP BY 科室 ORDER BY 2 DESC, 1 DESC LIMIT 5")]
    [InlineData("mysql", "GROUP BY 科室 ORDER BY 2 DESC, 1 DESC LIMIT 5")]
    // SQL Server 不支持 LIMIT：主查询用 TOP，排序放在外层
    [InlineData("sqlserver", "SELECT TOP 5 * FROM (SELECT 科室 AS 科室, SUM(费用) AS 费用 FROM (SELECT * FROM (SELECT 1) AS t) AS t GROUP BY 科室) __gw ORDER BY 2 DESC, 1 DESC")]
    public void Plan_Top_Categories_Sql_For_Each_Dialect(string dialect, string expected)
    {
        var plan = Plan(Spec(count: 5), dialect);

        Assert.Contains(expected, plan.TopCategoriesSql);
        Assert.Contains("GROUP BY 科室, 性别", plan.MainSql);
        Assert.DoesNotContain("LIMIT", plan.MainSql);
    }

    [Fact]
    public void Plan_Follows_The_Configured_Sort_And_Carries_Filters_Into_All_Three_Queries()
    {
        // 按类别名称排：取的就是名称排序后的前 N 个
        var byName = Plan(Spec(sortField: "dimension"));
        Assert.Contains("GROUP BY 科室 ORDER BY 1 DESC LIMIT 3", byName.TopCategoriesSql);

        // 日期粒度的维度指定了「按维度排」：听排序依据的（降序 = 时间上最晚的 N 个）
        var byTime = Spec(sortField: "dimension");
        byTime.Dimensions[0].Granularity = "month";
        Assert.EndsWith("GROUP BY DATE_FORMAT(科室, '%Y-%m') ORDER BY 1 DESC LIMIT 3", Plan(byTime).TopCategoriesSql);

        // 图表自己的筛选（这里是行级权限那种外部筛选）三个查询用的是同一份
        var filters = new List<ChartFilterSpec> { new() { Field = "科室", Operator = "=", Value = "内科" } };
        var plan = Plan(Spec(), filters: filters);
        // 图表自己的筛选、数据权限的行级约束都在内层查询里，三个查询原样带着
        Assert.Contains("AS t WHERE 科室 = @p0) AS t GROUP BY 科室 ORDER BY 2 DESC, 1 DESC LIMIT 3", plan.TopCategoriesSql);
        Assert.Contains("AS t WHERE 科室 = @p0) AS t GROUP BY 科室, 性别 ORDER BY", plan.MainSql);
        Assert.Contains("AS t WHERE 科室 = @p0) AS t GROUP BY 性别", plan.OtherSql);
        Assert.True(plan.FilteredHasWhere);
    }

    [Fact]
    public void Plan_Without_Series_Keeps_The_Old_Behaviour()
    {
        var plan = Plan(Spec(count: 10, withSeries: false));

        Assert.False(plan.TopNByCategory);
        Assert.Null(plan.TopCategoriesSql);
        // 主查询限 N 行，正好 N 行才去查「其他」
        Assert.Contains("ORDER BY 2 DESC, 1 DESC LIMIT 10", plan.MainSql);
        Assert.Contains("LIMIT 10, 100000", plan.OtherSql);
        Assert.True(plan.NeedOtherWhenFull);
        Assert.False(ChartQueryEngine.IsTopNByCategory(Spec(withSeries: false)));
        Assert.True(ChartQueryEngine.IsTopNByCategory(Spec()));
    }

    [Fact]
    public void Plan_Without_Other_Has_No_Other_Query()
    {
        var plan = Plan(Spec(showOther: false));

        Assert.True(plan.TopNByCategory);
        Assert.NotNull(plan.TopCategoriesSql);
        Assert.Null(plan.OtherSql);
    }

    [Fact]
    public void Date_Grain_Top_N_Picks_Time_Points_By_Value_And_Shows_Them_In_Time_Order()
    {
        // 维度带日期粒度、没指定排序依据：TOP N 按数值挑时间点（以前取的是时间上最早的 N 个），显示仍按时间先后。
        // 带系列：挑前 N 个时间点按合计从大到小；主查询还是按时间先后排
        var trend = Spec(count: 3);
        trend.Dimensions[0].Granularity = "month";
        var plan = Plan(trend);
        Assert.Equal($"SELECT DATE_FORMAT(科室, '%Y-%m') AS 科室, SUM(费用) AS 费用 FROM ({Inner}) AS t GROUP BY DATE_FORMAT(科室, '%Y-%m') ORDER BY 2 DESC, 1 DESC LIMIT 3", plan.TopCategoriesSql);
        Assert.Equal($"SELECT DATE_FORMAT(科室, '%Y-%m') AS 科室, 性别 AS 性别, SUM(费用) AS 费用 FROM ({Inner}) AS t GROUP BY DATE_FORMAT(科室, '%Y-%m'), 性别 ORDER BY 1 ASC, 2 ASC", plan.MainSql);
        Assert.Equal((1, "ASC"), (plan.SortOrdinal, plan.SortDir));

        // 用户选了「升序」：按合计从小到大取前 N 个
        var ascending = Spec(count: 3);
        ascending.Dimensions[0].Granularity = "month";
        ascending.Sort = new ChartSpecSort { Dir = "asc" };
        Assert.Contains("ORDER BY 2 ASC, 1 ASC LIMIT 3", Plan(ascending).TopCategoriesSql);

        // 不带系列：主查询按数值挑前 N 个，「其他」用同一个排序取后面的行；显示用的排序还是按时间升序
        var flat = Spec(count: 5, withSeries: false);
        flat.Dimensions[0].Granularity = "month";
        var flatPlan = Plan(flat);
        var grouped = $"SELECT DATE_FORMAT(科室, '%Y-%m') AS 科室, SUM(费用) AS 费用 FROM ({Inner}) AS t GROUP BY DATE_FORMAT(科室, '%Y-%m')";
        Assert.Equal($"{grouped} ORDER BY 2 DESC, 1 DESC LIMIT 5", flatPlan.MainSql);
        Assert.Equal($"SELECT '其他' AS 科室, SUM(费用) AS 费用 FROM ({grouped} ORDER BY 2 DESC, 1 DESC LIMIT 5, 100000) AS t", flatPlan.OtherSql);
        Assert.Equal((1, "ASC"), (flatPlan.SortOrdinal, flatPlan.SortDir));

        // SQL Server：TOP 取前 N，「其他」接在同一个排序后面
        var sqlServer = Plan(flat, "sqlserver");
        Assert.Contains("SELECT TOP 5 * FROM (", sqlServer.MainSql);
        Assert.EndsWith("__gw ORDER BY 2 DESC, 1 DESC", sqlServer.MainSql);
        Assert.Contains("__gw ORDER BY 2 DESC, 1 DESC OFFSET 5 ROWS", sqlServer.OtherSql);
    }

    [Fact]
    public void Rows_Picked_By_Value_Are_Shown_In_Time_Order()
    {
        // 不带系列的月度图，TOP 3：数据库按数值从大到小给回 4、3、5 月；整形时按时间先后排成 3、4、5 月
        var spec = Spec(count: 3, withSeries: false, showOther: false);
        spec.Dimensions[0].Granularity = "month";
        var rows = new List<Dictionary<string, object?>>
        {
            Row(("科室", "2025-04"), ("费用", 90m)), Row(("科室", "2025-03"), ("费用", 80m)), Row(("科室", "2025-05"), ("费用", 70m)),
        };

        var result = ChartQueryEngine.Reshape(spec, "mysql", rows, null, null, null);

        Assert.Equal(new[] { "2025-03", "2025-04", "2025-05" }, result.Categories);
        Assert.Equal(new List<object?> { 80m, 90m, 70m }, result.Series[0].Data);
    }

    // ---------- 「只取这些类别」的条件 ----------

    [Fact]
    public void Category_Filter_Uses_Parameters_And_Has_Only_True_False_Outcomes()
    {
        var plan = Plan(Spec());

        var two = ChartQueryEngine.BuildCategoryFilter(plan, [Row(("科室", "内科")), Row(("科室", "外科"))]);
        // 等值比较包在 CASE WHEN 里：直接写 a = @x 时，a 为空的行条件是「未知」，会被 NOT (…) 丢掉，进不了「其他」
        Assert.Equal("CASE WHEN 科室 IN (@tc0, @tc1) THEN 1 ELSE 0 END = 1", two.Sql);
        Assert.Equal([("@tc0", "内科"), ("@tc1", "外科")], two.Parameters.Select(p => (p.Name, p.Value)).ToArray());

        // 维度值为空的类别是一个正经类别：用 IS NULL 匹配，整个条件仍然只有真、假两种结果
        var withNull = ChartQueryEngine.BuildCategoryFilter(plan, [Row(("科室", "内科")), Row(("科室", null))]);
        Assert.Equal("CASE WHEN 科室 IN (@tc0) OR 科室 IS NULL THEN 1 ELSE 0 END = 1", withNull.Sql);
        Assert.Single(withNull.Parameters);

        // 一个类别都没有（没有任何数据）：条件恒为假
        var empty = ChartQueryEngine.BuildCategoryFilter(plan, []);
        Assert.Equal("1 = 0", empty.Sql);
        Assert.Empty(empty.Parameters);

        // 参数名各不相同，也不和筛选条件的参数（@p0…）重名：同一个参数在一条 SQL 里只用一次
        Assert.Equal(two.Parameters.Count, two.Parameters.Select(p => p.Name).Distinct().Count());
    }

    [Fact]
    public void Category_Filter_For_Multiple_Row_Dims_Matches_The_Whole_Combination()
    {
        var spec = Spec();
        spec.Dimensions.Add(new ChartSpecDimension { Field = "医生" });
        var plan = Plan(spec, chartType: "table");

        var filter = ChartQueryEngine.BuildCategoryFilter(plan,
        [
            Row(("科室", "内科"), ("医生", "张医生")),
            Row(("科室", "外科"), ("医生", null)),
        ]);

        // 一个类别一个条件；类别之间是「或」，超过一个时整体加括号（和别的条件拼接、取反时才不会被拆开）
        const string expected =
            "(CASE WHEN 科室 = @tc0_0 AND 医生 = @tc0_1 THEN 1 ELSE 0 END = 1" +
            " OR CASE WHEN 科室 = @tc1_0 AND 医生 IS NULL THEN 1 ELSE 0 END = 1)";
        Assert.Equal(expected, filter.Sql);
        Assert.Equal([("@tc0_0", "内科"), ("@tc0_1", "张医生"), ("@tc1_0", "外科")], filter.Parameters.Select(p => (p.Name, p.Value)).ToArray());

        // 取反时不再套一层括号
        Assert.Contains($"AS t WHERE NOT {expected}) AS t GROUP BY 性别", ChartQueryEngine.ApplyCategoryFilter(plan, plan.OtherSql!, filter.Sql, negate: true));
    }

    [Fact]
    public void Category_Filter_Keeps_Values_As_They_Came_And_Treats_Cache_Placeholders_As_Null()
    {
        var spec = Spec();
        spec.Dimensions[0].Field = "月份";
        var plan = Plan(spec);

        var filter = ChartQueryEngine.BuildCategoryFilter(plan,
        [
            Row(("月份", 202501L)),
            Row(("月份", new object())),   // 结果缓存里顶替 null 的占位对象
            Row(("月份", "2025-03")),
        ]);

        Assert.Equal([202501L, "2025-03"], filter.Parameters.Select(p => p.Value).ToArray());
        // 参数值不能是 null（会被当成「没有给参数」），空的类别走 IS NULL
        Assert.Equal("CASE WHEN 月份 IN (@tc0, @tc1) OR 月份 IS NULL THEN 1 ELSE 0 END = 1", filter.Sql);
    }

    [Fact]
    public void Category_Filter_Is_Added_Inside_The_Inner_Query_Beside_The_Existing_Filters()
    {
        var filters = new List<ChartFilterSpec> { new() { Field = "科室", Operator = "=", Value = "内科" } };
        var withWhere = Plan(Spec(), filters: filters);
        var noWhere = Plan(Spec());
        const string filter = "CASE WHEN 科室 IN (@tc0) THEN 1 ELSE 0 END = 1";

        // 图表自己的筛选、数据权限的行级约束都在内层的 WHERE 里，原样保留；条件之后接着是内层查询的收尾「) AS t」
        Assert.Contains($"AS t WHERE 科室 = @p0 AND {filter}) AS t GROUP BY 科室, 性别", ChartQueryEngine.ApplyCategoryFilter(withWhere, withWhere.MainSql, filter, negate: false));
        Assert.Contains($"AS t WHERE 科室 = @p0 AND NOT ({filter})) AS t GROUP BY 性别", ChartQueryEngine.ApplyCategoryFilter(withWhere, withWhere.OtherSql!, filter, negate: true));
        Assert.Contains($"AS t WHERE {filter}) AS t GROUP BY 科室, 性别", ChartQueryEngine.ApplyCategoryFilter(noWhere, noWhere.MainSql, filter, negate: false));
        Assert.Contains($"AS t WHERE NOT ({filter})) AS t GROUP BY 性别", ChartQueryEngine.ApplyCategoryFilter(noWhere, noWhere.OtherSql!, filter, negate: true));

        // 条件要加在内层查询上：给的 SQL 里找不到内层查询就明确报错，不能悄悄拼出一条错的
        Assert.Throws<InvalidOperationException>(() => ChartQueryEngine.ApplyCategoryFilter(noWhere, "SELECT 1", filter, negate: false));
    }

    // ---------- 取数 ----------

    /// <summary>
    /// 假的执行器：记下每一步的 SQL 和参数，按步骤回固定的数据。
    /// 数据：内科 男 30 / 女 20、外科 男 5 / 女 8、儿科 男 1；取前 2 个类别，「其他」= 儿科。
    /// </summary>
    private sealed class FakeExecutor
    {
        public List<(ChartQueryStep Step, string Sql, List<BusinessSqlParam> Parameters, int MaxRows)> Calls { get; } = new();

        public List<Dictionary<string, object?>> TopRows { get; set; } = [Row(("科室", "内科"), ("费用", 50m)), Row(("科室", "外科"), ("费用", 13m))];

        public List<Dictionary<string, object?>> MainRows { get; set; } =
        [
            Row(("科室", "内科"), ("性别", "男"), ("费用", 30m)), Row(("科室", "内科"), ("性别", "女"), ("费用", 20m)),
            Row(("科室", "外科"), ("性别", "男"), ("费用", 5m)), Row(("科室", "外科"), ("性别", "女"), ("费用", 8m)),
        ];

        public List<Dictionary<string, object?>> OtherRows { get; set; } = [Row(("科室", "其他"), ("性别", "男"), ("费用", 1m))];

        public Task<BusinessQueryResult> Exec(string sql, List<BusinessSqlParam> parameters, ChartQueryStep step, int maxRows)
        {
            Calls.Add((step, sql, parameters.ToList(), maxRows));
            return Task.FromResult(new BusinessQueryResult
            {
                Rows = step switch
                {
                    ChartQueryStep.TopCategories => TopRows,
                    ChartQueryStep.Other => OtherRows,
                    _ => MainRows,
                }
            });
        }
    }

    [Fact]
    public async Task Load_Runs_Top_Then_Main_Then_Other_And_Appends_Other_Rows()
    {
        var db = new FakeExecutor();

        var set = await ChartRowLoader.LoadAsync(Plan(Spec(count: 2)), 4321, db.Exec);

        Assert.Equal([ChartQueryStep.TopCategories, ChartQueryStep.Main, ChartQueryStep.Other], db.Calls.Select(c => c.Step).ToArray());
        // 主查询：「前 N 个类别」的条件补在内层，参数 = 筛选参数 + 名单参数；行数上限用的是调用方给的
        var main = db.Calls[1];
        Assert.Contains($"AS t WHERE CASE WHEN 科室 IN (@tc0, @tc1) THEN 1 ELSE 0 END = 1) AS t GROUP BY 科室, 性别", main.Sql);
        Assert.Equal(["@tc0", "@tc1"], main.Parameters.Select(p => p.Name).ToArray());
        Assert.Equal(4321, main.MaxRows);
        // 「其他」：名单之外的全部类别，条件取反
        Assert.Contains("AS t WHERE NOT (CASE WHEN 科室 IN (@tc0, @tc1) THEN 1 ELSE 0 END = 1)) AS t GROUP BY 性别", db.Calls[2].Sql);
        // 最终行集 = 主查询的行 + 「其他」的行；平移查询（同环比）时「其他」也要跟着查
        Assert.Equal(5, set.Rows.Count);
        Assert.Equal("其他", set.Rows[^1]["科室"]);
        Assert.True(set.ShiftOther);
        Assert.Equal("CASE WHEN 科室 IN (@tc0, @tc1) THEN 1 ELSE 0 END = 1", set.CategoryFilterSql);
        Assert.False(set.Truncated);
    }

    [Fact]
    public async Task Load_Without_Series_Behaves_As_Before()
    {
        var legacy = Spec(count: 4, withSeries: false);
        var plan = Plan(legacy);
        Assert.Contains("LIMIT 4", plan.MainSql);

        // 主查询正好 N 行：说明还有剩下的，去查「其他」，追加成最后一行
        var full = new FakeExecutor();
        var set = await ChartRowLoader.LoadAsync(plan, 5000, full.Exec);
        Assert.Equal([ChartQueryStep.Main, ChartQueryStep.Other], full.Calls.Select(c => c.Step).ToArray());
        Assert.Equal(5, set.Rows.Count);
        Assert.Equal(2, full.Calls[1].MaxRows);
        // 图上有「其他」行：平移查询（同环比）时上期的「其他」也要查
        Assert.True(set.ShiftOther);

        // 不足 N 行：没有剩下的，不查
        var short_ = new FakeExecutor { MainRows = [Row(("科室", "内科")), Row(("科室", "外科"))] };
        set = await ChartRowLoader.LoadAsync(plan, 5000, short_.Exec);
        Assert.Equal([ChartQueryStep.Main], short_.Calls.Select(c => c.Step).ToArray());
        Assert.Equal(2, set.Rows.Count);
        // 图上没有「其他」，对比线上也就没有它
        Assert.False(set.ShiftOther);
        Assert.Null(set.ShiftOtherSql);

        // 正好 N 个类别、没有剩下的：「其他」查询也回来一行，但没有数（度量全是空）——不算，图上不出现「其他」
        var exact = new FakeExecutor { OtherRows = [Row(("科室", "其他"), ("费用", null))] };
        set = await ChartRowLoader.LoadAsync(plan, 5000, exact.Exec);
        Assert.Equal([ChartQueryStep.Main, ChartQueryStep.Other], exact.Calls.Select(c => c.Step).ToArray());
        Assert.Equal(4, set.Rows.Count);
        Assert.DoesNotContain(set.Rows, r => Equals(r["科室"], "其他"));
        Assert.False(set.ShiftOther);
    }

    [Fact]
    public async Task Empty_Previous_Period_Puts_No_Other_Row_On_The_Compare_Line()
    {
        // 上期一条数据都没有（比如同比查去年、数据只有今年）：带名单条件的查询回来 0 行；
        // 不分组的「其他」合计却会回来一行（没有数）——不算，不然对比线上多出一条全是空点的线
        var spec = Spec(count: 3, withSeries: false);
        var db = new FakeExecutor
        {
            MainRows = [Row(("科室", "口腔科"), ("费用", 48m)), Row(("科室", "普外科"), ("费用", 46m)), Row(("科室", "妇产科"), ("费用", 44m))],
            OtherRows = [Row(("科室", "其他"), ("费用", 300m))],
        };
        var current = await ChartRowLoader.LoadAsync(Plan(spec), 5000, db.Exec);
        var range = new DateRangeInfo { StartParam = "@p0", EndParam = "@p1", StartValue = new DateTime(2025, 3, 1), EndValue = new DateTime(2025, 3, 31) };
        db.MainRows = [];
        db.OtherRows = [Row(("科室", "其他"), ("费用", null))];

        var lastYear = await ChartRowLoader.LoadShiftedAsync(current, range, yearShift: -1, dayShift: 0, 5000, db.Exec);

        // 「其他」照样查了，空的那一行没有并进来：一行都没有，对比线就不出现（和带系列的一样）
        Assert.Contains(db.Calls, c => c.Step == ChartQueryStep.Other);
        Assert.Empty(lastYear!.Rows);
        var result = ChartQueryEngine.Reshape(spec, "mysql", current.Rows, null, lastYear.Rows, null);
        Assert.Null(result.YoySeries);
        // 本期自己的「其他」行不受影响
        Assert.Equal("其他", current.Rows[^1]["科室"]);
    }

    [Fact]
    public async Task Shifted_Query_Keeps_The_Current_Members_And_Moves_Only_The_Date_Range()
    {
        var spec = Spec(count: 2);
        spec.Compare = new ChartSpecCompare { YoyEnabled = true, DateField = "就诊日期" };
        var filters = new List<ChartFilterSpec>
        {
            new() { Field = "就诊日期", Operator = "between", Value = JsonSerializer.SerializeToElement(new[] { "2025-01-01", "2025-03-31" }) }
        };
        var plan = Plan(spec, filters: filters);
        Assert.NotNull(plan.DateRange);

        var db = new FakeExecutor();
        var current = await ChartRowLoader.LoadAsync(plan, 5000, db.Exec);
        db.Calls.Clear();

        var lastYear = await ChartRowLoader.LoadShiftedAsync(current, plan.DateRange!, yearShift: -1, dayShift: 0, 5000, db.Exec);

        Assert.NotNull(lastYear);
        // SQL 原样（名单条件还在：去年同期仍然只查本期的前 N 个类别，两期才对得上），只平移日期参数
        Assert.Equal(current.MainSql, lastYear!.MainSql);
        var mainCall = db.Calls.Single(c => c.Step == ChartQueryStep.Main);
        Assert.Equal(current.MainSql, mainCall.Sql);
        // 筛选条件的参数名是 @p0、@p1（带 @），名单的参数名是 tc0、tc1
        var dates = mainCall.Parameters.Where(p => p.Name.TrimStart('@').StartsWith('p')).Select(p => Assert.IsType<DateTime>(p.Value).Year).ToList();
        Assert.Equal([2024, 2024], dates);
        Assert.Equal(["内科", "外科"], mainCall.Parameters.Where(p => p.Name.TrimStart('@').StartsWith("tc")).Select(p => p.Value).ToArray());
        // 「其他」也平移着再查一遍，对比线上才有「其他」的值
        Assert.Contains(db.Calls, c => c.Step == ChartQueryStep.Other && c.Sql == current.OtherSql);
        Assert.Equal(current.Rows.Count, lastYear.Rows.Count);
        // 本期的参数没有被平移改掉（环比还要从本期出发再平移）：还是筛选给的原值
        Assert.Equal(["2025-01-01", "2025-03-31"], current.MainParameters.Where(p => p.Name.TrimStart('@').StartsWith('p')).Select(p => p.Value).ToArray());

        // 没有可平移的日期区间（只给了上限）时不查
        var half = Plan(spec, filters: [new() { Field = "就诊日期", Operator = "<=", Value = "2025-03-31" }]);
        var none = await ChartRowLoader.LoadShiftedAsync(current, half.DateRange!, 0, -30, 5000, db.Exec);
        Assert.Null(none);
    }

    // ---------- 不带系列的 TOP N：同环比沿用本期的名单 ----------
    //
    // 主查询取的是「本期前 N 名」。以前平移查询把它原样再跑一遍，取到的就是上期自己的前 N 名，和图上画的本期名单对不上：
    // 本期进了前 N、上期没进的类别，在上期被并进了「其他」，对比线上没有值。
    // 现在平移查询只查本期名单内的类别，上期的「其他」也按本期的名单算。

    [Fact]
    public void Plan_Without_Series_Builds_The_Other_Total_For_Shifted_Periods()
    {
        var plan = Plan(Spec(count: 10, withSeries: false));

        // 「其他」有两种算法：本期取「第 N 名之后的行」；上期要按本期的名单算，另备一条不限名次的，名单由取数入口补上
        var grouped = $"SELECT 科室 AS 科室, SUM(费用) AS 费用 FROM ({Inner}) AS t GROUP BY 科室";
        Assert.Equal($"SELECT '其他' AS 科室, SUM(费用) AS 费用 FROM ({grouped} ORDER BY 2 DESC, 1 DESC LIMIT 10, 100000) AS t", plan.OtherSql);
        Assert.Equal($"SELECT '其他' AS 科室, SUM(费用) AS 费用 FROM ({grouped}) AS t", plan.OtherTotalSql);

        // 不合并「其他」、带系列、没开 TOP N：都用不上
        Assert.Null(Plan(Spec(count: 10, withSeries: false, showOther: false)).OtherTotalSql);
        Assert.Null(Plan(Spec()).OtherTotalSql);
        var noTop = Spec(withSeries: false);
        noTop.TopN = null;
        Assert.Null(Plan(noTop).OtherTotalSql);
    }

    [Fact]
    public async Task Load_Without_Series_Prepares_Shift_Queries_That_Keep_The_Current_Members()
    {
        // 不带系列的 TOP 4：主查询给回本期的前 4 名，末尾追加上「其他」
        var plan = Plan(Spec(count: 4, withSeries: false));
        var db = new FakeExecutor
        {
            MainRows =
            [
                Row(("科室", "口腔科"), ("费用", 48m)), Row(("科室", "普外科"), ("费用", 46m)),
                Row(("科室", "妇产科"), ("费用", 44m)), Row(("科室", "中医科"), ("费用", 40m)),
            ],
            OtherRows = [Row(("科室", "其他"), ("费用", 300m))],
        };

        var set = await ChartRowLoader.LoadAsync(plan, 5000, db.Exec);

        // 本期照旧：取前 N 的主查询、「其他」查询都没有变，也没有多查
        Assert.Equal([plan.MainSql, plan.OtherSql!], db.Calls.Select(c => c.Sql).ToArray());
        Assert.Equal(plan.MainSql, set.MainSql);
        Assert.Equal(5, set.Rows.Count);

        // 给平移查询用的主查询：只在内层多了「只取本期这 4 个类别」的条件，排序、限行都照旧
        const string members = "CASE WHEN 科室 IN (@tc0, @tc1, @tc2, @tc3) THEN 1 ELSE 0 END = 1";
        var grouped = $"SELECT 科室 AS 科室, SUM(费用) AS 费用 FROM ({Inner} WHERE {members}) AS t GROUP BY 科室";
        Assert.Equal($"{grouped} ORDER BY 2 DESC, 1 DESC LIMIT 4", set.ShiftMainSql);
        // 参数 = 筛选参数 + 名单参数；「其他」那一行不算名单内的类别
        Assert.Equal(["口腔科", "普外科", "妇产科", "中医科"], set.ShiftMainParameters!.Select(p => p.Value).ToArray());
        // 给平移查询用的「其他」：本期名单之外的全部类别合成一行（条件取反），不限名次
        var rest = $"SELECT 科室 AS 科室, SUM(费用) AS 费用 FROM ({Inner} WHERE NOT ({members})) AS t GROUP BY 科室";
        Assert.Equal($"SELECT '其他' AS 科室, SUM(费用) AS 费用 FROM ({rest}) AS t", set.ShiftOtherSql);
        Assert.True(set.ShiftOther);
        // 表格小计、行合计用的名单条件不受影响（不带系列的 TOP N 不重算它们）
        Assert.Null(set.CategoryFilterSql);
    }

    [Theory]
    [InlineData(0, -31, "2025-01-29", "2025-02-28")]     // 环比：整体往前挪本期的天数（31 天）
    [InlineData(-1, 0, "2024-03-01", "2024-03-31")]      // 同比：挪一年
    public async Task Shifted_Query_Without_Series_Queries_Only_The_Current_Members(
        int yearShift, int dayShift, string expectStart, string expectEnd)
    {
        var spec = Spec(count: 3, withSeries: false);
        spec.Compare = new ChartSpecCompare { YoyEnabled = true, MomEnabled = true, DateField = "就诊日期" };
        var filters = new List<ChartFilterSpec>
        {
            new() { Field = "就诊日期", Operator = "between", Value = JsonSerializer.SerializeToElement(new[] { "2025-03-01", "2025-03-31" }) }
        };
        var plan = Plan(spec, filters: filters);
        // 本期（3 月）：口腔科 48、普外科 46、妇产科 44，其余并成「其他」
        var db = new FakeExecutor
        {
            MainRows = [Row(("科室", "口腔科"), ("费用", 48m)), Row(("科室", "普外科"), ("费用", 46m)), Row(("科室", "妇产科"), ("费用", 44m))],
            OtherRows = [Row(("科室", "其他"), ("费用", 200m))],
        };
        var current = await ChartRowLoader.LoadAsync(plan, 5000, db.Exec);
        db.Calls.Clear();
        // 上期：本期这 3 个类别的值，和上期里名单之外的全部。
        // 口腔科、妇产科在上期排不进前 3（上期另有呼吸内科 60、皮肤科 50），以前它们被并进上期的「其他」，对比线上没有值
        db.MainRows = [Row(("科室", "口腔科"), ("费用", 28m)), Row(("科室", "普外科"), ("费用", 46m)), Row(("科室", "妇产科"), ("费用", 26m))];
        db.OtherRows = [Row(("科室", "其他"), ("费用", 160m))];

        var last = await ChartRowLoader.LoadShiftedAsync(current, plan.DateRange!, yearShift, dayShift, 5000, db.Exec);

        // 主查询用的是带名单条件的那一份，不是本期取前 N 的那条（那条平移到上期取的就是上期自己的前 N 名）
        var main = db.Calls.Single(c => c.Step == ChartQueryStep.Main);
        Assert.Equal(current.ShiftMainSql, main.Sql);
        Assert.NotEqual(plan.MainSql, main.Sql);
        Assert.Contains("科室 IN (@tc0, @tc1, @tc2)", main.Sql);
        // 日期参数平移到上期，名单还是本期的 3 个类别
        var dates = main.Parameters.Where(p => p.Name.TrimStart('@').StartsWith('p')).Select(p => Assert.IsType<DateTime>(p.Value)).ToList();
        Assert.Equal(
            [DateTime.ParseExact(expectStart, "yyyy-MM-dd", CultureInfo.InvariantCulture), DateTime.ParseExact(expectEnd, "yyyy-MM-dd", CultureInfo.InvariantCulture)],
            dates);
        Assert.Equal(["口腔科", "普外科", "妇产科"], main.Parameters.Where(p => p.Name.TrimStart('@').StartsWith("tc")).Select(p => p.Value).ToArray());
        // 「其他」：上期里本期名单之外的全部（不是上期自己的第 3 名之后）；图表自己的筛选（日期区间）原样带着
        var other = db.Calls.Single(c => c.Step == ChartQueryStep.Other);
        Assert.Equal(current.ShiftOtherSql, other.Sql);
        Assert.Contains("AND NOT (CASE WHEN 科室 IN (@tc0, @tc1, @tc2) THEN 1 ELSE 0 END = 1)) AS t GROUP BY 科室) AS t", other.Sql);
        // 本期的参数没有被平移改掉：还是筛选给的原值
        Assert.Equal(["2025-03-01", "2025-03-31"], current.ShiftMainParameters!.Where(p => p.Name.TrimStart('@').StartsWith('p')).Select(p => p.Value).ToArray());

        // 图上：本期的每个类别和「其他」在环比线上都有值
        var result = ChartQueryEngine.Reshape(spec, "mysql", current.Rows, null, null, last!.Rows);
        Assert.Equal(["口腔科", "普外科", "妇产科", "其他"], result.Categories);
        Assert.Equal(new List<object?> { 48m, 46m, 44m, 200m }, result.Series[0].Data);
        Assert.Equal(new List<object?> { 28m, 46m, 26m, 160m }, result.MomSeries![0].Data);
    }

    [Fact]
    public async Task Shift_Queries_For_A_Table_With_Several_Row_Dims_Match_Whole_Combinations()
    {
        // 两个行维度的表格（不带系列）：TOP N 取的是「科室 × 医生」的组合，名单也按组合算
        var spec = Spec(count: 2, withSeries: false);
        spec.Dimensions.Add(new ChartSpecDimension { Field = "医生" });
        var plan = Plan(spec, chartType: "table");
        var db = new FakeExecutor
        {
            MainRows = [Row(("科室", "内科"), ("医生", "张医生"), ("费用", 30m)), Row(("科室", "内科"), ("医生", null), ("费用", 20m))],
            OtherRows = [Row(("科室", "其他"), ("费用", 8m))],
        };

        var set = await ChartRowLoader.LoadAsync(plan, 5000, db.Exec);

        // 空的医生不占参数，走 IS NULL；类别之间是「或」，整体带一层括号，取反时不再套
        const string members =
            "(CASE WHEN 科室 = @tc0_0 AND 医生 = @tc0_1 THEN 1 ELSE 0 END = 1" +
            " OR CASE WHEN 科室 = @tc1_0 AND 医生 IS NULL THEN 1 ELSE 0 END = 1)";
        Assert.Contains($"AS t WHERE {members}) AS t GROUP BY 科室, 医生 ORDER BY", set.ShiftMainSql);
        Assert.Contains($"AS t WHERE NOT {members}) AS t GROUP BY 科室, 医生) AS t", set.ShiftOtherSql);
        Assert.Equal(["内科", "张医生", "内科"], set.ShiftMainParameters!.Select(p => p.Value).ToArray());
        Assert.True(set.ShiftOther);
    }

    [Fact]
    public void Restore_From_Cached_Rows_Also_Prepares_The_Shift_Queries_Without_Series()
    {
        // 图表查询接口命中结果缓存时没有取数这一步：平移查询要的名单条件也只能从缓存的行里归并出来
        var plan = Plan(Spec(count: 2, withSeries: false));
        var cached = new List<Dictionary<string, object?>>
        {
            Row(("科室", "内科"), ("费用", 50m)), Row(("科室", "外科"), ("费用", 13m)), Row(("科室", "其他"), ("费用", 1m)),
        };

        var set = ChartRowLoader.Restore(plan, cached);

        Assert.Equal(plan.MainSql, set.MainSql);
        Assert.Contains("AS t WHERE CASE WHEN 科室 IN (@tc0, @tc1) THEN 1 ELSE 0 END = 1) AS t GROUP BY 科室 ORDER BY 2 DESC, 1 DESC LIMIT 2", set.ShiftMainSql);
        Assert.Equal(["内科", "外科"], set.ShiftMainParameters!.Select(p => p.Value).ToArray());
        Assert.Contains("WHERE NOT (CASE WHEN 科室 IN (@tc0, @tc1) THEN 1 ELSE 0 END = 1)) AS t GROUP BY 科室) AS t", set.ShiftOtherSql);
        Assert.True(set.ShiftOther);
        Assert.Null(set.CategoryFilterSql);
    }

    [Fact]
    public async Task Date_Grain_Top_N_Does_Not_Compare_Other()
    {
        // 维度带日期粒度：类别名里带着年份（2025-03），上期没有同名的时间点，名单里的类别本来就没有对比值；
        // 「其他」也不能比——上期「名单之外」是上期的全部数据，而本期的「其他」只是没排进前 N 的几个时间点。对比线上留空。
        var flat = Spec(count: 3, withSeries: false);
        flat.Dimensions[0].Granularity = "month";
        var db = new FakeExecutor
        {
            MainRows = [Row(("科室", "2025-03"), ("费用", 90m)), Row(("科室", "2025-04"), ("费用", 80m)), Row(("科室", "2025-05"), ("费用", 70m))],
        };
        var set = await ChartRowLoader.LoadAsync(Plan(flat), 5000, db.Exec);
        Assert.Equal("其他", set.Rows[^1]["科室"]);   // 图上有「其他」
        // 名单条件照常备着：上期没有这些类别，对比线自然是空的
        Assert.Contains("DATE_FORMAT(科室, '%Y-%m') IN (@tc0, @tc1, @tc2)", set.ShiftMainSql);
        Assert.Null(set.ShiftOtherSql);
        Assert.False(set.ShiftOther);

        // 带系列也一样（以前这里会给「其他」一个上期的合计，和本期的「其他」不是一回事）
        var trend = Spec(count: 3);
        trend.Dimensions[0].Granularity = "month";
        set = await ChartRowLoader.LoadAsync(Plan(trend), 5000, db.Exec);
        Assert.NotNull(set.OtherSql);
        Assert.False(set.ShiftOther);

        // 维度不带日期粒度时照常对比（上一组测试）；系列维度带日期粒度不影响：类别是按第一个维度对齐的
        var byDept = Spec(count: 3);
        byDept.SeriesDimension!.Granularity = "month";
        set = await ChartRowLoader.LoadAsync(Plan(byDept), 5000, db.Exec);
        Assert.True(set.ShiftOther);
    }

    [Theory]
    [InlineData(true)]    // 带 TOP N：「其他」一行也要对上
    [InlineData(false)]   // 不带 TOP N：以前这个写法直接报「已添加了相同的键」，整张表查不出来
    public void Compare_Line_Of_A_Table_With_Several_Row_Dims_Matches_Whole_Combinations(bool withTopN)
    {
        // 两个行维度的表格（科室 × 性别）加环比：上期同一个科室有男、女两行，只按科室对齐就重名了；要整个组合都相同才算同一个类别
        var spec = Spec(count: 4, withSeries: false, showOther: withTopN);
        if (!withTopN) spec.TopN = null;
        spec.Dimensions.Add(new ChartSpecDimension { Field = "性别" });
        var rows = new List<Dictionary<string, object?>>
        {
            Row(("科室", "内科"), ("性别", "男"), ("费用", 30m)), Row(("科室", "内科"), ("性别", "女"), ("费用", 20m)),
            Row(("科室", "外科"), ("性别", "男"), ("费用", 5m)), Row(("科室", "外科"), ("性别", "女"), ("费用", 8m)),
        };
        // 上期：每个组合自己的值（同一个科室的男、女不是同一个数）；外科女上期没有
        var last = new List<Dictionary<string, object?>>
        {
            Row(("科室", "内科"), ("性别", "女"), ("费用", 25m)), Row(("科室", "内科"), ("性别", "男"), ("费用", 10m)),
            Row(("科室", "外科"), ("性别", "男"), ("费用", 9m)),
        };
        if (withTopN)
        {
            rows.Add(Row(("科室", "其他"), ("费用", 3m)));
            last.Add(Row(("科室", "其他"), ("费用", 7m)));
        }

        var result = ChartQueryEngine.Reshape(spec, "mysql", rows, null, null, last);

        // 每一行的对比值 = 上期同一个组合的值；上期没有这个组合就是空（按数值从大到小排，「其他」在最后）
        Assert.Equal(["内科/男", "内科/女", "外科/女", "外科/男"], result.RawData.Take(4).Select(r => r["科室"] + "/" + r["性别"]));
        var expected = new List<object?> { 10m, 25m, null, 9m };
        if (withTopN) expected.Add(7m);
        Assert.Equal(expected, result.MomSeries![0].Data);
        Assert.Equal(expected.Count, result.Categories.Count);
    }

    [Fact]
    public void Restore_From_Cached_Rows_Rebuilds_The_Member_Filter()
    {
        var plan = Plan(Spec(count: 2));
        // 图表查询接口的缓存里只有行（null 被换成了占位对象），末尾是「其他」
        var cached = new List<Dictionary<string, object?>>
        {
            Row(("科室", "内科"), ("性别", "男"), ("费用", 30m)),
            Row(("科室", "内科"), ("性别", "女"), ("费用", new object())),   // 空值在缓存里是占位对象
            Row(("科室", new object()), ("性别", "男"), ("费用", 5m)),
            Row(("科室", "其他"), ("性别", "男"), ("费用", 1m)),
        };

        var set = ChartRowLoader.Restore(plan, cached);

        Assert.Same(cached, set.Rows);
        Assert.Equal("CASE WHEN 科室 IN (@tc0) OR 科室 IS NULL THEN 1 ELSE 0 END = 1", set.CategoryFilterSql);
        // 空的类别不占参数：它在条件里走 IS NULL
        Assert.Equal(["内科"], set.CategoryFilterParams.Select(p => p.Value).ToArray());
        Assert.Contains("AS t WHERE CASE WHEN 科室 IN (@tc0) OR 科室 IS NULL THEN 1 ELSE 0 END = 1) AS t GROUP BY 科室, 性别", set.MainSql);
        Assert.True(set.ShiftOther);

        // 不带系列：表格用的名单条件不设（不带系列的 TOP N 不重算小计），平移查询用的条件另放一份（见下一组测试）
        var plain = ChartRowLoader.Restore(Plan(Spec(withSeries: false)), cached);
        Assert.Null(plain.CategoryFilterSql);
        Assert.Same(cached, plain.Rows);
        Assert.NotNull(plain.ShiftMainSql);

        // 缓存里顶替 null 的占位对象换回 null（带不带系列都换）：不换的话，命中缓存时空的类别成了「System.Object」，
        // 而没命中时它是「(空)」，同一个图表两次查询的结果对不上
        Assert.Null(cached[1]["费用"]);
        Assert.Null(cached[2]["科室"]);
        Assert.Equal(30m, cached[0]["费用"]);
        Assert.Equal("男", cached[3]["性别"]);
        Assert.Equal(["内科", "(空)", "其他"], ChartQueryEngine.Reshape(Spec(count: 2), "mysql", cached, null, null, null).Categories);
        // 不带 TOP N 的图表也一样：空的类别平时不列出来（以前命中缓存时会多出一个「System.Object」）
        var plainSpec = Spec();
        plainSpec.TopN = null;
        var cachedPlain = new List<Dictionary<string, object?>> { Row(("科室", new object()), ("性别", "男"), ("费用", 2)) };
        ChartRowLoader.Restore(Plan(plainSpec), cachedPlain);
        Assert.Null(cachedPlain[0]["科室"]);
        Assert.Equal([], ChartQueryEngine.Reshape(plainSpec, "mysql", cachedPlain, null, null, null).Categories);
    }

    // ---------- 结果整形 ----------

    [Fact]
    public void Reshape_Puts_Other_Last_With_One_Value_Per_Series()
    {
        // 取数入口交给整形的行：主查询的行（顺序不定）+ 末尾「其他」的行
        var rows = new List<Dictionary<string, object?>>
        {
            Row(("科室", "外科"), ("性别", "女"), ("费用", 8)),
            Row(("科室", "内科"), ("性别", "男"), ("费用", 30)),
            Row(("科室", "内科"), ("性别", "女"), ("费用", 20)),
            Row(("科室", "外科"), ("性别", "男"), ("费用", 5)),
            Row(("科室", "其他"), ("性别", "男"), ("费用", 7)),
            Row(("科室", "其他"), ("性别", "女"), ("费用", 3)),
        };

        var result = ChartQueryEngine.Reshape(Spec(count: 2), "mysql", rows, null, null, null);

        // 类别按合计从大到小，「其他」固定在最后；每个类别两个系列都在
        Assert.Equal(["内科", "外科", "其他"], result.Categories);
        Assert.Equal(["女", "男"], result.Series.Select(s => s.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal([30, 5, 7], result.Series.Single(s => s.Name == "男").Data);
        Assert.Equal([20, 8, 3], result.Series.Single(s => s.Name == "女").Data);
    }

    [Fact]
    public void Reshape_Shows_An_Empty_Category_As_空_Instead_Of_Dropping_It()
    {
        var rows = new List<Dictionary<string, object?>>
        {
            Row(("科室", (object?)null), ("性别", "男"), ("费用", 1)),
            Row(("科室", "内科"), ("性别", "男"), ("费用", 30)),
            Row(("科室", "其他"), ("性别", "男"), ("费用", 7)),
        };

        var result = ChartQueryEngine.Reshape(Spec(count: 2), "mysql", rows, null, null, null);
        Assert.Equal(["内科", "(空)", "其他"], result.Categories);

        // 不带系列的 TOP N：和原来一样，没有名字的类别留一片空白
        var plain = Spec(count: 2, withSeries: false);
        var flat = ChartQueryEngine.Reshape(plain, "mysql", rows, null, null, null);
        Assert.Equal(["内科", "", "其他"], flat.Categories);
        var noTopN = Spec(count: 2);
        noTopN.TopN = null;
        var trend = ChartQueryEngine.Reshape(noTopN, "mysql", rows.Take(2).ToList(), null, null, null);
        Assert.Equal(["内科"], trend.Categories);
    }

    [Fact]
    public void Reshape_Orders_Lower_Level_Rows_By_The_Second_Dimension_Every_Time()
    {
        // 分组表：科室 → 医生。以前同一个科室里医生的先后就是数据库返回的顺序（Doris 每次都可能不一样）
        var spec = new ChartSpecV2();
        spec.Dimensions = [new() { Field = "科室" }, new() { Field = "医生" }];
        spec.Measures = [new() { Field = "人次", Agg = "sum" }];
        var a = new List<Dictionary<string, object?>>
        {
            Row(("科室", "内科"), ("医生", "张"), ("人次", 3)), Row(("科室", "内科"), ("医生", "李"), ("人次", 1)),
            Row(("科室", "外科"), ("医生", "王"), ("人次", 9)), Row(("科室", "外科"), ("医生", "赵"), ("人次", 2)),
        };
        var b = new List<Dictionary<string, object?>>
        {
            Row(("科室", "外科"), ("医生", "赵"), ("人次", 2)), Row(("科室", "内科"), ("医生", "李"), ("人次", 1)),
            Row(("科室", "内科"), ("医生", "张"), ("人次", 3)), Row(("科室", "外科"), ("医生", "王"), ("人次", 9)),
        };

        string Text(List<Dictionary<string, object?>> r) => string.Join("|", r.Select(x => $"{x["科室"]}/{x["医生"]}"));
        // 按度量从大到小排；度量相同的再按后面的行维度定先后。两种输入顺序得到同一个结果
        Assert.Equal("外科/王|内科/张|外科/赵|内科/李", Text(ChartQueryEngine.Reshape(spec, "mysql", a, null, null, null).RawData));
        Assert.Equal(Text(ChartQueryEngine.Reshape(spec, "mysql", a, null, null, null).RawData), Text(ChartQueryEngine.Reshape(spec, "mysql", b, null, null, null).RawData));
    }

    // ---------- 表格模型：四种形态下「其他」都在最后、合计是对的 ----------

    private static ChartSpecV2 TableSpec(string mode, string agg = "sum")
    {
        var spec = new ChartSpecV2();
        spec.Dimensions = [new() { Field = "科室" }];
        if (mode == "group") spec.Dimensions.Add(new() { Field = "医生" });
        spec.SeriesDimension = new() { Field = "类型" };
        spec.Measures = [new() { Field = "人次", Alias = "人次", Agg = agg }];
        spec.TopN = new ChartSpecTopN { Enabled = true, Count = 2, ShowOther = true };
        spec.Table = new ChartSpecTable { Mode = mode, ShowTotal = true, ShowSubtotal = true, ShowRowTotal = true };
        return spec;
    }

    /// <summary>取数入口会给出的行：两个类别的全部系列 + 末尾的「其他」（每个系列一行）</summary>
    private static List<Dictionary<string, object?>> TableRows(string mode) => mode == "group"
        ? [
            Row(("科室", "内科"), ("医生", "张"), ("类型", "门诊"), ("人次", 30m)), Row(("科室", "内科"), ("医生", "张"), ("类型", "住院"), ("人次", 20m)),
            Row(("科室", "外科"), ("医生", "李"), ("类型", "门诊"), ("人次", 5m)), Row(("科室", "外科"), ("医生", "李"), ("类型", "住院"), ("人次", 8m)),
            Row(("科室", "其他"), ("类型", "门诊"), ("人次", 7m)), Row(("科室", "其他"), ("类型", "住院"), ("人次", 3m)),
        ]
        : [
            Row(("科室", "内科"), ("类型", "门诊"), ("人次", 30m)), Row(("科室", "内科"), ("类型", "住院"), ("人次", 20m)),
            Row(("科室", "外科"), ("类型", "门诊"), ("人次", 5m)), Row(("科室", "外科"), ("类型", "住院"), ("人次", 8m)),
            Row(("科室", "其他"), ("类型", "门诊"), ("人次", 7m)), Row(("科室", "其他"), ("类型", "住院"), ("人次", 3m)),
        ];

    [Theory]
    [InlineData("matrix")]
    [InlineData("split")]
    public async Task Table_Flat_Other_Rows_Are_Last_And_Total_Covers_Them(string mode)
    {
        var spec = TableSpec(mode);
        var plan = Plan(spec, chartType: "table");

        var table = (await ChartTableRunner.BuildAsync(spec, plan, TableRows(mode)))!;

        var data = table.Rows.Where(r => r.Kind == "data").ToList();
        Assert.Equal(["内科", "内科", "外科", "外科", "其他", "其他"], data.Select(r => Convert.ToString(r.Cells[0].Value) ?? "").ToArray());
        // 合计 = 前 N 个类别 + 其他 = 全部数据
        Assert.Equal(73m, table.Rows[^1].Cells[^1].Value);
        Assert.Equal("total", table.Rows[^1].Kind);
    }

    [Fact]
    public async Task Table_Group_Other_Block_Is_Last()
    {
        var spec = TableSpec("group");
        var plan = Plan(spec, chartType: "table");

        var table = (await ChartTableRunner.BuildAsync(spec, plan, TableRows("group")))!;

        // 三个科室分组：内科、外科在前，「其他」那个分组在最后（每组的名称只在它的第一行里，往上合并）
        Assert.Equal(["内科", "外科", "其他", "合计"], table.Rows.Where(r => r.Cells.Any(c => c.Col == 0)).Select(r => r.Cells[0].Value).ToArray());

        // 「其他」是名单之外全部「科室 × 医生」的合计，没有医生这一级：下面直接是它每个系列的行，
        // 系列名仍然写在「类型」那一列（跳过的「医生」列留空），和别的分组对得齐；只带一行自己的小计
        string Line(ChartTableRow r) => $"{r.Kind}{(r.Level > 0 ? r.Level.ToString() : "")}: " + string.Join(" | ", r.Cells.Select(c => $"{c.Col}={c.Value}{(c.ColSpan > 1 ? $"（跨{c.ColSpan}列）" : "")}{(c.RowSpan > 1 ? $"（纵{c.RowSpan}行）" : "")}"));
        var lines = table.Rows.Select(Line).ToList();
        Assert.Equal(12, lines.Count);
        Assert.Equal("data: 0=其他（纵3行） | 1= | 2=门诊 | 3=7", lines[8]);
        Assert.Equal("data: 1= | 2=住院 | 3=3", lines[9]);
        Assert.Equal("subtotal1: 1=小计（跨2列） | 3=10", lines[10]);
        // 合计 = 前 N 个类别 + 其他 = 全部数据
        Assert.Equal("total: 0=合计（跨3列） | 3=73", lines[11]);

        // 交叉表（两个行维度）：「其他」也是单独一行，后面几级留空
        var pivotSpec = TableSpec("group", agg: "avg");
        pivotSpec.Table = new ChartSpecTable { Mode = "pivot", ShowRowTotal = true, ShowTotal = true };
        var pivot = (await ChartTableRunner.BuildAsync(pivotSpec, Plan(pivotSpec, chartType: "table"), TableRows("group")))!;
        var other = pivot.Rows.Single(r => r.Cells.Any(c => c.Col == 0 && Equals(c.Value, "其他")));
        // 科室 | 医生 | 门诊 | 住院 | 行合计（平均值没有回库重算，留空）
        Assert.Equal(new object?[] { "其他", "", 7m, 3m, null }, other.Cells.Select(c => c.Value).ToArray());
        Assert.Same(pivot.Rows[^2], other);
    }

    [Fact]
    public async Task Table_Pivot_Other_Row_Is_Last_With_Each_Series_And_Row_Total()
    {
        var spec = TableSpec("pivot");
        var plan = Plan(spec, chartType: "table");

        var table = (await ChartTableRunner.BuildAsync(spec, plan, TableRows("pivot")))!;

        Assert.Equal(["人次␁门诊", "人次␁住院", "人次␁合计"], table.Columns.Skip(1).Select(c => c.Key.Replace('\u0001', '␁')).ToArray());
        Assert.Equal(["内科", "外科", "其他"], table.Rows.Where(r => r.Kind == "data").Select(r => Convert.ToString(r.Cells[0].Value) ?? "").ToArray());
        Assert.Equal(new object?[] { 7m, 3m, 10m }, table.Rows[2].Cells.Skip(1).Select(c => c.Value).ToArray());
        // 合计行：各列相加 + 行合计的总计
        Assert.Equal(new object?[] { 42m, 31m, 73m }, table.Rows[3].Cells.Skip(1).Select(c => c.Value).ToArray());
    }

    /// <summary>
    /// 表格回库重算用的假执行器：按先后顺序找第一个 SQL 里出现的标记，回它对应的数据；都不符合回空（格子留空）。
    /// 带分组的（小计 / 行合计 / 列合计）、条件取反的（「其他」）、整表的（合计）各回各的。
    /// </summary>
    private sealed class RecomputeExec
    {
        public List<(string Sql, List<BusinessSqlParam> Parameters)> Calls { get; } = new();
        public List<(string Marker, List<Dictionary<string, object?>> Rows)> Answers { get; set; } = [];

        public Task<List<Dictionary<string, object?>>> Run(string sql, List<BusinessSqlParam> parameters)
        {
            Calls.Add((sql, parameters));
            var answer = Answers.Select(a => (Hit: sql.Contains(a.Marker), a.Rows)).FirstOrDefault(t => t.Hit);
            return Task.FromResult(answer.Rows ?? []);
        }
    }

    private const string GroupFilter =
        "(CASE WHEN 科室 = @tc0_0 AND 医生 = @tc0_1 THEN 1 ELSE 0 END = 1" +
        " OR CASE WHEN 科室 = @tc1_0 AND 医生 = @tc1_1 THEN 1 ELSE 0 END = 1)";

    [Fact]
    public async Task Table_With_Avg_Recalculates_Subtotals_For_The_Members_And_Total_For_Everything()
    {
        var spec = TableSpec("group", agg: "avg");
        var plan = Plan(spec, chartType: "table");
        // 名单由取数入口定下来，表格建模时从它的结果里拿「只取名单内的类别」的条件。
        // 名单里的每个类别是「科室 + 医生」的组合（和类别合计查询的输出一样）
        var set = await ChartRowLoader.LoadAsync(plan, 5000,
            new FakeExecutor { TopRows = [Row(("科室", "内科"), ("医生", "张")), Row(("科室", "外科"), ("医生", "李"))] }.Exec);
        var db = new RecomputeExec
        {
            // 平均不能把下级相加：每个科室的小计、科室里每个医生的小计、「其他」的小计、整表的合计都是库里重新聚合出来的
            Answers =
            [
                ("NOT (", [Row(("科室", "其他"), ("人次", 5m))]),
                ("GROUP BY 科室, 医生", [Row(("科室", "内科"), ("医生", "张"), ("人次", 25m)), Row(("科室", "外科"), ("医生", "李"), ("人次", 6.5m))]),
                ("GROUP BY 科室", [Row(("科室", "内科"), ("人次", 20m)), Row(("科室", "外科"), ("人次", 7m))]),
                ("FROM (", [Row(("人次", 12m))]),
            ],
        };

        var table = (await ChartTableRunner.BuildAsync(spec, plan, TableRows("group"), db.Run, set))!;

        // 小计按名单内的类别回库重算（带上条件，不取反）：每个科室一行小计，科室里每个医生一行小计
        //（带系列时医生下面还有一层系列行，所以最后一个行维度也要小计）
        Assert.Equal(["subtotal", "subtotal", "other", "total"], plan.TableQueries.Select(q => q.Kind).ToArray());
        Assert.Equal([1, 2, 1, 0], plan.TableQueries.Select(q => q.Level).ToArray());
        Assert.Equal(4, db.Calls.Count);
        var (sql, parameters) = db.Calls[0];
        Assert.Equal($"AS t WHERE {GroupFilter}) AS t GROUP BY 科室", sql[sql.IndexOf("AS t WHERE", StringComparison.Ordinal)..]);
        Assert.Equal(["@tc0_0", "@tc0_1", "@tc1_0", "@tc1_1"], parameters.Skip(plan.ParamSnapshot.Count).Select(p => p.Name).ToArray());
        Assert.EndsWith($"AS t WHERE {GroupFilter}) AS t GROUP BY 科室, 医生", db.Calls[1].Sql);
        // 「其他」的小计 = 名单之外的全部数据：同一份条件取反
        Assert.Contains($"AS t WHERE NOT {GroupFilter}) AS t", db.Calls[2].Sql);
        Assert.Equal(parameters.Count, db.Calls[2].Parameters.Count);
        // 合计是全部数据的（前 N 个 + 其他），不带条件
        Assert.DoesNotContain("CASE WHEN", db.Calls[3].Sql);
        Assert.Equal(plan.ParamSnapshot.Count, db.Calls[3].Parameters.Count);

        // 内科：张医生的小计、内科的小计；外科同理；然后是「其他」的小计，最后是整表合计
        Assert.Equal([25m, 20m, 6.5m, 7m, 5m], table.Rows.Where(r => r.Kind == "subtotal").Select(r => r.Cells[^1].Value).ToArray());
        Assert.Equal(12m, table.Rows[^1].Cells[^1].Value);

        // 回库没有结果（比如数据库里一条数据都没有）：格子留空，不拿别的数顶替
        var empty = await ChartTableRunner.BuildAsync(spec, plan, TableRows("group"), new RecomputeExec().Run, set);
        Assert.Equal(new object?[] { null, null, null, null, null, null }, empty!.Rows.Where(r => r.Kind != "data").Select(r => r.Cells[^1].Value).ToArray());

        // 不带系列的 TOP N 还是和原来一样：截断后不回库重算
        var plainSpec = new ChartSpecV2
        {
            Dimensions = [new() { Field = "科室" }, new() { Field = "医生" }],
            Measures = [new() { Field = "人次", Alias = "人次", Agg = "avg" }],
            TopN = new ChartSpecTopN { Enabled = true, Count = 2 },
            Table = new ChartSpecTable { Mode = "group", ShowSubtotal = true, ShowTotal = true }
        };
        var legacy = new RecomputeExec();
        await ChartTableRunner.BuildAsync(plainSpec, Plan(plainSpec, chartType: "table"), TableRows("group"), legacy.Run, new ChartRowSet());
        Assert.Empty(legacy.Calls);
    }

    [Fact]
    public async Task Table_Pivot_With_Avg_Gets_The_Other_Row_Total_From_Its_Own_Query()
    {
        var spec = TableSpec("pivot", agg: "avg");
        var plan = Plan(spec, chartType: "table");
        var set = await ChartRowLoader.LoadAsync(plan, 5000,
            new FakeExecutor { TopRows = [Row(("科室", "内科")), Row(("科室", "外科"))] }.Exec);
        var db = new RecomputeExec
        {
            Answers =
            [
                ("NOT (", [Row(("科室", "其他"), ("人次", 4.5m))]),
                ("GROUP BY", [Row(("科室", "内科"), ("人次", 20m)), Row(("科室", "外科"), ("人次", 9m))]),
                ("FROM (", [Row(("人次", 12m))]),
            ],
        };

        var table = (await ChartTableRunner.BuildAsync(spec, plan, TableRows("pivot"), db.Run, set))!;

        // 行合计按名单内的类别回库重算（带上条件），「其他」那一行的行合计用取反的条件单独查
        Assert.Equal(["rowtotal", "other", "total"], plan.TableQueries.Select(q => q.Kind).ToArray());
        Assert.Contains("AS t WHERE CASE WHEN 科室 IN (@tc0, @tc1) THEN 1 ELSE 0 END = 1) AS t GROUP BY 科室", db.Calls[0].Sql);
        Assert.Contains("AS t WHERE NOT (CASE WHEN 科室 IN (@tc0, @tc1) THEN 1 ELSE 0 END = 1)) AS t", db.Calls[1].Sql);
        // 三个类别的行合计（平均值是库里重新聚合的，不是把门诊、住院相加）
        Assert.Equal([20m, 9m, 4.5m], table.Rows.Where(r => r.Kind == "data").Select(r => r.Cells[^1].Value).ToArray());
        // 合计行：行合计的总计是整表重新聚合的；列合计没有回库结果，留空
        Assert.Equal(new object?[] { null, null, 12m }, table.Rows[^1].Cells.Skip(1).Select(c => c.Value).ToArray());
    }
}
