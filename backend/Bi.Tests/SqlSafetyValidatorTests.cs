using Bi.Application.Sql;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// SQL安全校验器用例：放行合法只读查询，拦截写操作/多语句/危险函数，不误拒字符串字面量
/// </summary>
public class SqlSafetyValidatorTests
{
    // ---------- 应当放行 ----------

    [Theory]
    [InlineData("SELECT * FROM t")]
    [InlineData("select 1")]
    [InlineData("  SELECT\n a,b FROM t\n")]
    [InlineData("SELECT a FROM t")]
    [InlineData("SELECT COUNT(*) FROM 门诊患者 WHERE 科室 = '内科'")]
    [InlineData("WITH x AS (SELECT 1 AS n) SELECT * FROM x")]
    [InlineData("with t2 as (select id from t) select * from t2")]
    [InlineData("SELECT a FROM t -- 行注释")]
    [InlineData("SELECT /* 块注释 */ a FROM t")]
    [InlineData("/*\n多行注释\n*/ SELECT a FROM t")]
    [InlineData("SELECT a FROM t;")]
    [InlineData("SELECT a FROM t   ;  ")]
    public void Validate_Should_Allow_Readonly_Queries(string sql)
    {
        var result = SqlSafetyValidator.Validate(sql);
        Assert.True(result.IsSafe, $"应放行但被拒: {result.Reason}");
    }

    [Fact]
    public void Validate_Should_Not_Reject_Keywords_Inside_String_Literals()
    {
        // 字面量里出现危险词不应误拒（旧校验器会误拦）
        Assert.True(SqlSafetyValidator.Validate("SELECT * FROM t WHERE remark = '请先delete再insert'").IsSafe);
        Assert.True(SqlSafetyValidator.Validate("SELECT * FROM t WHERE remark LIKE '%delete%'").IsSafe);
        Assert.True(SqlSafetyValidator.Validate("SELECT 'INSERT INTO x' AS s").IsSafe);
    }

    [Fact]
    public void Validate_Should_Allow_Escaped_Quote_In_Literal()
    {
        Assert.True(SqlSafetyValidator.Validate("SELECT * FROM t WHERE name = 'a''b; DROP TABLE x'").IsSafe);
    }

    [Fact]
    public void Validate_Should_Allow_Comment_Splitting_As_Comment()
    {
        // 注释被剥离后是合法查询
        Assert.True(SqlSafetyValidator.Validate("SELECT a FROM t /* 中间注释 */ WHERE b = 1").IsSafe);
    }

    // ---------- 应当拦截：多语句 ----------

    [Theory]
    [InlineData("SELECT 1; DROP TABLE t")]
    [InlineData("SELECT 1;\nDELETE FROM t")]
    [InlineData("SELECT 1 ;DELETE FROM t")]
    [InlineData("SELECT a FROM t; UPDATE t SET a = 1; --")]
    public void Validate_Should_Reject_Multiple_Statements(string sql)
    {
        Assert.False(SqlSafetyValidator.Validate(sql).IsSafe);
    }

    // ---------- 应当拦截：写操作 / DDL / 管理 ----------

    [Theory]
    [InlineData("DELETE FROM t")]
    [InlineData("UPDATE t SET a = 1")]
    [InlineData("INSERT INTO t(a) VALUES(1)")]
    [InlineData("TRUNCATE TABLE t")]
    [InlineData("DROP TABLE t")]
    [InlineData("ALTER TABLE t ADD c INT")]
    [InlineData("CREATE TABLE t2(id INT)")]
    [InlineData("GRANT SELECT ON t TO u")]
    [InlineData("EXEC xp_cmdshell 'dir'")]
    [InlineData("EXECUTE sp_configure 'x', 1")]
    [InlineData("CALL some_proc()")]
    [InlineData("SET GLOBAL max_connections = 1")]
    [InlineData("BACKUP DATABASE x TO DISK='\\\\host\\share\\b.bak'")]
    [InlineData("COPY t TO PROGRAM 'cmd'")]
    [InlineData("BULK INSERT t FROM '\\\\host\\share\\f'")]
    public void Validate_Should_Reject_Write_Or_Admin_Statements(string sql)
    {
        Assert.False(SqlSafetyValidator.Validate(sql).IsSafe, $"应拦截: {sql}");
    }

    [Fact]
    public void Validate_Should_Reject_SelectInto()
    {
        Assert.False(SqlSafetyValidator.Validate("SELECT * INTO newtable FROM t").IsSafe);
        Assert.False(SqlSafetyValidator.Validate("SELECT * INTO OUTFILE '/tmp/x' FROM t").IsSafe);
        Assert.False(SqlSafetyValidator.Validate("SELECT * INTO DUMPFILE '/tmp/x' FROM t").IsSafe);
    }

    [Fact]
    public void Validate_Should_Reject_DataModifying_Cte()
    {
        // PostgreSQL 可写 CTE：外表是 WITH 开头，内部是 DELETE
        Assert.False(SqlSafetyValidator.Validate(
            "WITH moved AS (DELETE FROM t RETURNING *) SELECT count(*) FROM moved").IsSafe);
        Assert.False(SqlSafetyValidator.Validate(
            "WITH x AS (UPDATE t SET a = 1 RETURNING *) SELECT * FROM x").IsSafe);
    }

    [Fact]
    public void Validate_Should_Reject_Comment_Split_Keyword()
    {
        // 注释拆词绕过手法：剥离注释后还原成 DELETE
        Assert.False(SqlSafetyValidator.Validate("DEL/**/ETE FROM t").IsSafe);
        Assert.False(SqlSafetyValidator.Validate("SEL/**/ECT 1; DELETE FROM t").IsSafe);
    }

    // ---------- 应当拦截：危险函数 ----------

    [Theory]
    [InlineData("SELECT pg_read_file('/etc/passwd')")]
    [InlineData("SELECT lo_import('/etc/passwd')")]
    [InlineData("SELECT lo_get(12345)")]
    [InlineData("SELECT set_config('search_path', 'public', false)")]
    [InlineData("SELECT * FROM dblink('dbname=x', 'select 1') AS t(id int)")]
    [InlineData("SELECT * FROM OPENROWSET('SQLNCLI', 'x', 'select 1')")]
    [InlineData("SELECT LOAD_FILE('/etc/passwd')")]
    [InlineData("SELECT BENCHMARK(1000000, MD5('x'))")]
    [InlineData("SELECT SLEEP(10)")]
    [InlineData("SELECT pg_sleep(9999)")]
    public void Validate_Should_Reject_Dangerous_Functions(string sql)
    {
        Assert.False(SqlSafetyValidator.Validate(sql).IsSafe);
    }

    [Fact]
    public void Validate_Should_Reject_Non_Select_Start()
    {
        Assert.False(SqlSafetyValidator.Validate("(SELECT 1) UNION (SELECT 2)").IsSafe); // 与旧校验行为一致：不支持括号开头
        Assert.False(SqlSafetyValidator.Validate("EXPLAIN SELECT 1").IsSafe);
    }

    [Fact]
    public void Validate_Should_Reject_Empty_And_Unbalanced()
    {
        Assert.False(SqlSafetyValidator.Validate("").IsSafe);
        Assert.False(SqlSafetyValidator.Validate("   ").IsSafe);
        Assert.False(SqlSafetyValidator.Validate(null).IsSafe);
        Assert.False(SqlSafetyValidator.Validate("SELECT '未闭合").IsSafe);
    }

    [Fact]
    public void EnsureSafe_Should_Throw_BusinessSqlRejectException()
    {
        Assert.Throws<BusinessSqlRejectException>(() => SqlSafetyValidator.EnsureSafe("DELETE FROM t"));
        SqlSafetyValidator.EnsureSafe("SELECT 1"); // 不抛
    }
}
