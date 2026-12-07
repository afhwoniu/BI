using Bi.Application.Permissions;
using Bi.Application.Sql;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// AI 路径的行级约束改写：基表引用被包成只含本人机构/科室范围内行的子查询；
/// 判断不了的一律拒绝；受限账号只能用白名单函数。
/// </summary>
public class RowFilterSqlRewriterTests
{
    private static readonly PermissionFieldMap Map = PermissionFieldMap.Parse("""{"org":"org_code","dept":"dept_code","exemptTables":["dict"]}""");

    private static readonly List<DataPermissionFilter> Filters = new()
    {
        new() { ScopeKind = "org", AllowedValues = new() { "H03", "H05" } },
        new() { ScopeKind = "dept", AllowedValues = new() { "内科" } },
    };

    /// <summary>业务库的表结构（表名 → 字段）。不在表里的表按"没有机构/科室字段"处理</summary>
    private static readonly Dictionary<string, string[]> Tables = new(StringComparer.OrdinalIgnoreCase)
    {
        ["visit"] = new[] { "id", "org_code", "dept_code", "amount" },
        ["orders"] = new[] { "id", "org_code", "dept_code", "amount" },
        ["county"] = new[] { "id", "org_id", "dept_code", "cnt" },
        ["dict"] = new[] { "code", "name" },
        ["person"] = new[] { "id", "name" },
    };

    /// <summary>第 n 个被处理的基表用的参数前缀是 __rp_n_</summary>
    private const string First = "__bi_rp.org_code IN (@__rp_0_org_0, @__rp_0_org_1) AND __bi_rp.dept_code IN (@__rp_0_dept_0)";
    private const string Second = "__bi_rp.org_code IN (@__rp_1_org_0, @__rp_1_org_1) AND __bi_rp.dept_code IN (@__rp_1_dept_0)";

    private static Task<IReadOnlyDictionary<string, string>?> Columns(string table)
        => Task.FromResult<IReadOnlyDictionary<string, string>?>(
            Tables.TryGetValue(table, out var columns)
                ? columns.ToDictionary(column => column, column => column == "org_id" ? "integer" : "varchar")
                : new Dictionary<string, string>());

    private static Task<RowFilterSqlRewrite> Run(
        string sql, string db = "mysql", PermissionFieldMap? map = null, List<DataPermissionFilter>? filters = null,
        Func<string, Task<IReadOnlyDictionary<string, string>?>>? lookup = null)
        => RowFilterSqlRewriter.RewriteAsync(sql, map ?? Map, filters ?? Filters, db, lookup ?? Columns);

    private static async Task AssertDenied(string sql, string? contains = null, string db = "mysql",
        Func<string, Task<IReadOnlyDictionary<string, string>?>>? lookup = null)
    {
        var error = await Assert.ThrowsAsync<RowPermissionDeniedException>(() => Run(sql, db, lookup: lookup));
        if (contains != null) Assert.Contains(contains, error.Message);
    }

    // ---------- 基本改写 ----------

    [Fact]
    public async Task Should_Wrap_Simple_Table_And_Keep_Name_Alias()
    {
        var result = await Run("SELECT * FROM visit");
        Assert.Equal($"SELECT * FROM (SELECT * FROM visit AS __bi_rp WHERE {First}) AS visit", result.Sql);
        Assert.Equal(1, result.FilteredTables);
        Assert.Equal(0, result.DeniedTables);
        Assert.Equal(new[] { "__rp_0_org_0", "__rp_0_org_1", "__rp_0_dept_0" }, result.Parameters.Select(p => p.Name).ToArray());
        Assert.Equal(new object?[] { "H03", "H05", "内科" }, result.Parameters.Select(p => p.Value).ToArray());
    }

    [Fact]
    public async Task Should_Keep_Original_Alias_And_Qualified_References()
    {
        var result = await Run("SELECT v.id, v.amount FROM visit v WHERE v.amount > 1");
        Assert.Equal($"SELECT v.id, v.amount FROM (SELECT * FROM visit AS __bi_rp WHERE {First}) AS v WHERE v.amount > 1", result.Sql);

        result = await Run("SELECT v.id FROM visit AS v");
        Assert.Equal($"SELECT v.id FROM (SELECT * FROM visit AS __bi_rp WHERE {First}) AS v", result.Sql);

        result = await Run("SELECT v.id FROM `visit` AS v, `orders`");
        Assert.Equal($"SELECT v.id FROM (SELECT * FROM `visit` AS __bi_rp WHERE {First}) AS v, (SELECT * FROM `orders` AS __bi_rp WHERE {Second}) AS `orders`", result.Sql);
    }

    [Fact]
    public async Task Should_Wrap_Every_Base_Table_In_From_List_And_Joins()
    {
        var result = await Run("SELECT * FROM visit v JOIN orders c ON c.id = v.id, dict d");
        Assert.Equal(
            $"SELECT * FROM (SELECT * FROM visit AS __bi_rp WHERE {First}) AS v JOIN (SELECT * FROM orders AS __bi_rp WHERE {Second}) AS c ON c.id = v.id, dict d",
            result.Sql);
        Assert.Equal(2, result.FilteredTables);
    }

    [Fact]
    public async Task Join_On_Condition_Followed_By_Comma_Is_Still_A_From_List()
    {
        // MySQL 允许 JOIN ... ON 条件, 表：ON 之后、同层的逗号仍然引出一张表
        var result = await Run("SELECT * FROM dict d JOIN visit v ON v.dept_code = d.code, person p");
        Assert.Equal(
            $"SELECT * FROM dict d JOIN (SELECT * FROM visit AS __bi_rp WHERE {First}) AS v ON v.dept_code = d.code, (SELECT * FROM person AS __bi_rp WHERE 1 = 0) AS p",
            result.Sql);
        Assert.Equal(1, result.DeniedTables);
    }

    [Fact]
    public async Task Should_Wrap_Tables_Inside_Subqueries()
    {
        var result = await Run("SELECT * FROM person p WHERE p.id IN (SELECT id FROM visit WHERE amount > 5)");
        Assert.Equal(
            $"SELECT * FROM (SELECT * FROM person AS __bi_rp WHERE 1 = 0) AS p WHERE p.id IN (SELECT id FROM (SELECT * FROM visit AS __bi_rp WHERE {Second}) AS visit WHERE amount > 5)",
            result.Sql);

        result = await Run("SELECT * FROM person p WHERE EXISTS (SELECT 1 FROM visit s WHERE s.id = p.id)");
        Assert.Contains($"EXISTS (SELECT 1 FROM (SELECT * FROM visit AS __bi_rp WHERE {Second}) AS s WHERE s.id = p.id)", result.Sql);

        // 标量子查询里的表也会被处理
        result = await Run("SELECT (SELECT MAX(amount) FROM visit), p.id FROM person p");
        Assert.Contains($"(SELECT MAX(amount) FROM (SELECT * FROM visit AS __bi_rp WHERE {First}) AS visit), p.id FROM (SELECT * FROM person AS __bi_rp WHERE 1 = 0) AS p", result.Sql);
    }

    [Fact]
    public async Task Should_Wrap_Tables_Inside_Derived_Tables()
    {
        var result = await Run("SELECT * FROM (SELECT org_code, SUM(amount) AS a FROM visit GROUP BY org_code) AS t, person p");
        Assert.Equal($"SELECT * FROM (SELECT org_code, SUM(amount) AS a FROM (SELECT * FROM visit AS __bi_rp WHERE {First}) AS visit GROUP BY org_code) AS t, (SELECT * FROM person AS __bi_rp WHERE 1 = 0) AS p", result.Sql);
    }

    [Fact]
    public async Task Should_Wrap_Tables_In_Parenthesized_Joins()
    {
        // 括号内的关联：括号紧跟在 FROM 后面，不能当成函数调用，里面的第二张表也必须被处理
        var result = await Run("SELECT * FROM (person p JOIN visit v ON v.id = p.id), dict d");
        Assert.Equal($"SELECT * FROM ((SELECT * FROM person AS __bi_rp WHERE 1 = 0) AS p JOIN (SELECT * FROM visit AS __bi_rp WHERE {Second}) AS v ON v.id = p.id), dict d", result.Sql);

        result = await Run("SELECT * FROM (visit v, person p)");
        Assert.Equal(2, result.FilteredTables + result.DeniedTables);
    }

    [Fact]
    public async Task Should_Leave_Exempt_Tables_Alone_Only_When_Unqualified()
    {
        var result = await Run("SELECT * FROM dict");
        Assert.Equal("SELECT * FROM dict", result.Sql);
        Assert.Equal(0, result.FilteredTables + result.DeniedTables);

        // 带了前缀就不按豁免处理（取不到字段结构 → 空结果）
        result = await Run("SELECT * FROM other_schema.dict");
        Assert.Contains("(SELECT * FROM other_schema.dict AS __bi_rp WHERE 1 = 0) AS dict", result.Sql);
        Assert.Equal(1, result.DeniedTables);
    }

    // ---------- CTE / 表函数 ----------

    [Fact]
    public async Task Should_Not_Wrap_Cte_Names_But_Wrap_Tables_In_Their_Body()
    {
        var result = await Run("WITH v AS (SELECT * FROM visit) SELECT * FROM v JOIN person p ON p.id = v.id");
        Assert.Equal($"WITH v AS (SELECT * FROM (SELECT * FROM visit AS __bi_rp WHERE {First}) AS visit) SELECT * FROM v JOIN (SELECT * FROM person AS __bi_rp WHERE 1 = 0) AS p ON p.id = v.id", result.Sql);

        // CTE 名与真实表同名：CTE 优先，不能当成基表去包
        result = await Run("WITH visit AS (SELECT 1 AS id) SELECT * FROM visit");
        Assert.Equal("WITH visit AS (SELECT 1 AS id) SELECT * FROM visit", result.Sql);
    }

    [Fact]
    public async Task Should_Handle_Recursive_Cte_With_Column_List_And_Multiple_Ctes()
    {
        var sql = "WITH RECURSIVE t(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM t WHERE n < 3), u AS (SELECT * FROM t) SELECT n FROM u";
        var result = await Run(sql);
        Assert.Equal(sql, result.Sql);
        Assert.Equal(0, result.FilteredTables + result.DeniedTables);
    }

    [Fact]
    public async Task Cte_Scope_Ends_With_Its_Paren()
    {
        // 子查询里的 CTE，在外面引用到的仍是真实表
        var result = await Run("SELECT (WITH visit AS (SELECT 1) SELECT * FROM visit) AS a, x.id FROM visit x");
        Assert.Equal(1, result.FilteredTables);
        Assert.Contains("FROM (SELECT * FROM visit AS __bi_rp WHERE", result.Sql);
    }

    [Fact]
    public async Task Should_Leave_Table_Functions_Alone_When_Allowed()
    {
        var result = await Run("SELECT * FROM generate_series(1, 3) AS g", "postgres");
        Assert.Equal("SELECT * FROM generate_series(1, 3) AS g", result.Sql);
        Assert.Equal(0, result.FilteredTables + result.DeniedTables);

        result = await Run("SELECT * FROM UNNEST(ARRAY[1, 2]) WITH ORDINALITY AS u", "postgres");
        Assert.Equal("SELECT * FROM UNNEST(ARRAY[1, 2]) WITH ORDINALITY AS u", result.Sql);

        result = await Run("SELECT * FROM STRING_SPLIT('a,b', ',')", "sqlserver");
        Assert.Equal("SELECT * FROM STRING_SPLIT('a,b', ',')", result.Sql);
    }

    [Fact]
    public async Task Should_Not_Mistake_With_For_A_Cte_Clause()
    {
        var result = await Run("SELECT org_code, SUM(amount) AS a FROM visit GROUP BY org_code WITH ROLLUP");
        Assert.Contains("(SELECT * FROM visit AS __bi_rp WHERE", result.Sql);
    }

    // ---------- 拒绝：表不含所需字段 / 结构取不到 ----------

    [Fact]
    public async Task Should_Return_No_Rows_For_Tables_Missing_A_Required_Column()
    {
        // county 有 dept_code 但没有 org_code：不能只过滤科室
        var result = await Run("SELECT * FROM county");
        Assert.Equal("SELECT * FROM (SELECT * FROM county AS __bi_rp WHERE 1 = 0) AS county", result.Sql);
        Assert.Equal(1, result.DeniedTables);
        Assert.Empty(result.Parameters);
    }

    [Fact]
    public async Task Should_Deny_When_Table_Structure_Cannot_Be_Read()
    {
        await AssertDenied("SELECT * FROM visit", lookup: _ => Task.FromException<IReadOnlyDictionary<string, string>?>(new InvalidOperationException("连接失败")));
        await AssertDenied("SELECT * FROM visit", lookup: _ => Task.FromResult<IReadOnlyDictionary<string, string>?>(null));
    }

    [Fact]
    public async Task Should_Deny_Integer_Column_With_Non_Numeric_Values()
    {
        var filters = new List<DataPermissionFilter> { new() { ScopeKind = "org", AllowedValues = new() { "县医院" } } };
        var map = PermissionFieldMap.Parse("""{"org":"org_id"}""");
        var result = await Run("SELECT * FROM county", map: map, filters: filters);
        Assert.Contains("WHERE 1 = 0", result.Sql);
    }

    // ---------- 拒绝：无法安全分析的写法 ----------

    [Theory]
    [InlineData("mysql", "SELECT 'it\\'s' FROM visit")]                 // 反斜杠加引号：两种理解边界不同
    [InlineData("mysql", "SELECT * FROM /*! visit */")]                 // MySQL 可执行注释
    [InlineData("mysql", "SELECT \"a\\\"b\" FROM visit")]
    [InlineData("postgres", "SELECT $$ ' $$ FROM visit")]                // PG 美元引号
    [InlineData("postgres", "SELECT $tag$ from x $tag$ FROM visit")]
    [InlineData("mysql", "SELECT * FROM")]
    [InlineData("mysql", "SELECT 1 FROM 'x'")]
    [InlineData("mysql", "SELECT * FROM visit WHERE amount = @__rp_0_org_0")]   // 与改写器生成的参数名冲突
    public async Task Should_Deny_Ambiguous_Or_Unparseable_Sql(string db, string sql)
        => await AssertDenied(sql, db: db);

    [Fact]
    public async Task Should_Deny_Unknown_Function_At_From_Position()
    {
        await AssertDenied("SELECT * FROM my_table_function(1) AS f", "my_table_function");
        // SQL Server 只认内置的几个；用户自定义的表值函数可能读任意表
        await AssertDenied("SELECT * FROM dbo.my_table_function(1) AS f", "my_table_function", db: "sqlserver");
    }

    // ---------- 函数白名单 ----------

    [Theory]
    [InlineData("SELECT * FROM visit WHERE table_to_xml('visit', true, true, '') IS NOT NULL")]
    [InlineData("SELECT query_to_xml('select * from visit', true, true, '')")]
    [InlineData("SELECT lo_get(12345)")]
    [InlineData("SELECT pg_read_file('/etc/passwd')")]
    [InlineData("SELECT \"query_to_xml\"('select 1')")]
    [InlineData("SELECT pg_catalog.query_to_xml('select 1')")]
    public async Task Should_Deny_Functions_Outside_The_Allowlist(string sql)
        => await AssertDenied(sql, db: "postgres");

    [Fact]
    public async Task Cte_Named_Like_A_Dangerous_Function_Must_Not_Whitelist_It()
    {
        await AssertDenied("WITH query_to_xml AS (SELECT 1) SELECT query_to_xml('select * from visit', true, true, '')", "query_to_xml", "postgres");
    }

    [Fact]
    public async Task Should_Allow_Common_Functions()
    {
        var result = await Run(
            "SELECT id, ROW_NUMBER() OVER (PARTITION BY org_code ORDER BY id) AS rn, CAST(amount AS DECIMAL(10,2)) AS amt, COUNT(DISTINCT dept_code) AS c, CONCAT(dept_code, '-') AS d FROM visit GROUP BY id, amount, dept_code");
        Assert.Equal(1, result.FilteredTables);

        // EXTRACT / SUBSTRING 参数里的 FROM 不是表引用
        result = await Run("SELECT EXTRACT(YEAR FROM created_at) AS y, SUBSTRING(dept_code FROM 1 FOR 2) AS s FROM visit");
        Assert.Equal(1, result.FilteredTables);

        // a IS [NOT] DISTINCT FROM b 里的 FROM 也不是
        result = await Run("SELECT * FROM visit WHERE amount IS NOT DISTINCT FROM 1");
        Assert.Equal(1, result.FilteredTables);
    }

    // ---------- 方言差异 ----------

    [Fact]
    public async Task Mysql_Hash_Comment_And_Double_Dash_Rules()
    {
        // # 到行尾是注释：换行之后的 FROM 仍然是真代码
        var result = await Run("SELECT 1 # ' 不配对的引号\n FROM visit");
        Assert.Equal(1, result.FilteredTables);

        // -- 后面不是空白：是两个负号，不是注释
        result = await Run("SELECT 1--1 FROM visit");
        Assert.Equal(1, result.FilteredTables);

        // -- 后面是空白：注释到行尾，里面的 FROM 不算
        result = await Run("SELECT 1 -- FROM visit\n");
        Assert.Equal("SELECT 1 -- FROM visit\n", result.Sql);
    }

    [Fact]
    public async Task Postgres_Double_Dash_Is_Always_A_Comment()
    {
        var result = await Run("SELECT 1--1\nFROM visit", "postgres");
        Assert.Equal(1, result.FilteredTables);
    }

    [Fact]
    public async Task Postgres_Should_Cast_Text_Columns_And_Compare_Integers_Directly()
    {
        var result = await Run("SELECT * FROM visit", "postgres");
        Assert.Equal(
            "SELECT * FROM (SELECT * FROM visit AS __bi_rp WHERE CAST(__bi_rp.org_code AS TEXT) IN (@__rp_0_org_0, @__rp_0_org_1) AND CAST(__bi_rp.dept_code AS TEXT) IN (@__rp_0_dept_0)) AS visit",
            result.Sql);
        Assert.All(result.Parameters, p => Assert.IsType<string>(p.Value));

        var filters = new List<DataPermissionFilter> { new() { ScopeKind = "org", AllowedValues = new() { "3", "5" } } };
        result = await Run("SELECT * FROM county", "postgres", PermissionFieldMap.Parse("""{"org":"org_id"}"""), filters);
        Assert.Contains("__bi_rp.org_id IN (@__rp_0_org_0, @__rp_0_org_1)", result.Sql);
        Assert.Equal(new object?[] { 3L, 5L }, result.Parameters.Select(p => p.Value).ToArray());
    }

    [Fact]
    public async Task Postgres_Table_Keyword_And_Only()
    {
        // (TABLE t) 等价于 (SELECT * FROM t)；PG 的文本列转成文本再比较
        var result = await Run("SELECT * FROM (TABLE visit) AS t", "postgres");
        Assert.Equal(
            "SELECT * FROM (TABLE (SELECT * FROM visit AS __bi_rp WHERE CAST(__bi_rp.org_code AS TEXT) IN (@__rp_0_org_0, @__rp_0_org_1) AND CAST(__bi_rp.dept_code AS TEXT) IN (@__rp_0_dept_0)) AS visit) AS t",
            result.Sql);

        result = await Run("SELECT * FROM ONLY visit", "postgres");
        Assert.Equal(1, result.FilteredTables);
    }

    [Fact]
    public async Task SqlServer_Hints_And_Bracket_Names()
    {
        var result = await Run("SELECT * FROM visit WITH (NOLOCK) AS v", "sqlserver");
        Assert.Equal($"SELECT * FROM (SELECT * FROM visit AS __bi_rp WHERE {First}) AS v WITH (NOLOCK)", result.Sql);

        result = await Run("SELECT * FROM visit AS v WITH (NOLOCK)", "sqlserver");
        Assert.Equal($"SELECT * FROM (SELECT * FROM visit AS __bi_rp WHERE {First}) AS v WITH (NOLOCK)", result.Sql);

        // 旧式提示：别名在提示之后
        result = await Run("SELECT * FROM visit (NOLOCK) AS v", "sqlserver");
        Assert.Equal($"SELECT * FROM (SELECT * FROM visit AS __bi_rp WHERE {First}) AS v (NOLOCK)", result.Sql);

        // 带了 schema 前缀的字典表不再按豁免处理
        result = await Run("SELECT * FROM visit (NOLOCK) JOIN [dbo].[dict] d ON d.code = 1", "sqlserver");
        Assert.Contains(
            $"(SELECT * FROM visit AS __bi_rp WHERE {First}) AS visit (NOLOCK) JOIN (SELECT * FROM [dbo].[dict] AS __bi_rp WHERE 1 = 0) AS d ON d.code = 1",
            result.Sql);
    }

    [Fact]
    public async Task Mysql_Dual_Straight_Join_And_Index_Hints()
    {
        var result = await Run("SELECT 1 FROM DUAL WHERE EXISTS (SELECT 1 FROM visit)");
        Assert.Contains("FROM DUAL WHERE EXISTS (SELECT 1 FROM (SELECT * FROM visit AS __bi_rp WHERE", result.Sql);

        result = await Run("SELECT * FROM dict d STRAIGHT_JOIN visit v ON v.dept_code = d.code");
        Assert.Contains($"STRAIGHT_JOIN (SELECT * FROM visit AS __bi_rp WHERE {First}) AS v ON", result.Sql);

        result = await Run("SELECT * FROM visit PARTITION (p0, p1) FORCE INDEX (idx_org)");
        Assert.Contains($") AS visit PARTITION (p0, p1) FORCE INDEX (idx_org)", result.Sql);
    }

    [Fact]
    public async Task Should_Preserve_Comments_Whitespace_And_Lateral_Subqueries()
    {
        var result = await Run("SELECT * -- 明细\n  FROM person p, LATERAL (SELECT * FROM visit\n WHERE visit.id = p.id) x");
        Assert.Contains("-- 明细\n", result.Sql);
        Assert.Contains($"LATERAL (SELECT * FROM (SELECT * FROM visit AS __bi_rp WHERE {Second}) AS visit\n WHERE visit.id = p.id) x", result.Sql);
    }

    [Fact]
    public async Task Should_Require_User_Filters()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => RowFilterSqlRewriter.RewriteAsync("SELECT 1", Map, new List<DataPermissionFilter>(), "mysql", Columns));
    }
}
