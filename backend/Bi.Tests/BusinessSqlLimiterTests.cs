using Bi.Application.Sql;
using Xunit;

namespace Bi.Tests;

public class BusinessSqlLimiterTests
{
    // ---------- Apply：行数上限 ----------

    [Fact]
    public void Apply_Should_Append_Limit_For_Postgres_In_Append_Mode()
    {
        var sql = BusinessSqlLimiter.Apply("SELECT * FROM t", "postgres", 100, BusinessRowLimitMode.Append);
        Assert.Equal("SELECT * FROM t LIMIT 100", sql);
    }

    [Fact]
    public void Apply_Should_Append_Limit_For_Mysql_And_Doris()
    {
        Assert.Equal("SELECT 1 LIMIT 5", BusinessSqlLimiter.Apply("SELECT 1", "MySQL", 5, BusinessRowLimitMode.Append));
        Assert.Equal("SELECT 1 LIMIT 5", BusinessSqlLimiter.Apply("SELECT 1", "Doris", 5, BusinessRowLimitMode.Append));
    }

    [Fact]
    public void Apply_Should_Wrap_For_Postgres_In_Wrap_Mode()
    {
        var sql = BusinessSqlLimiter.Apply("SELECT * FROM t ORDER BY x", "postgres", 50, BusinessRowLimitMode.Wrap);
        Assert.Equal("SELECT * FROM (SELECT * FROM t ORDER BY x) __gw LIMIT 50", sql);
    }

    [Fact]
    public void Apply_Should_Wrap_With_Top_For_SqlServer()
    {
        // T-SQL 不支持 LIMIT，统一 TOP 包装
        var sql = BusinessSqlLimiter.Apply("SELECT * FROM t ORDER BY x", "SQLServer", 50, BusinessRowLimitMode.Append);
        Assert.Equal("SELECT TOP 50 * FROM (SELECT * FROM t ORDER BY x) AS __gw", sql);
        var sql2 = BusinessSqlLimiter.Apply("SELECT * FROM t", "mssql", 50, BusinessRowLimitMode.Wrap);
        Assert.Equal("SELECT TOP 50 * FROM (SELECT * FROM t) AS __gw", sql2);
    }

    [Fact]
    public void Apply_Should_Strip_Trailing_Semicolon()
    {
        var sql = BusinessSqlLimiter.Apply("SELECT * FROM t;", "postgres", 10, BusinessRowLimitMode.Append);
        Assert.Equal("SELECT * FROM t LIMIT 10", sql);
    }

    [Fact]
    public void Apply_Should_Clamp_MaxRows()
    {
        Assert.Contains("LIMIT 1", BusinessSqlLimiter.Apply("SELECT 1", "postgres", 0, BusinessRowLimitMode.Append));
        Assert.Contains("LIMIT 1", BusinessSqlLimiter.Apply("SELECT 1", "postgres", -5, BusinessRowLimitMode.Append));
        var big = BusinessSqlLimiter.Apply("SELECT 1", "postgres", 999_999, BusinessRowLimitMode.Append);
        Assert.Contains($"LIMIT {BusinessQueryRequest.HardMaxRows}", big);
    }

    [Fact]
    public void Apply_Should_Reject_Unknown_DbType()
    {
        Assert.Throws<ArgumentException>(() => BusinessSqlLimiter.Apply("SELECT 1", "oracle", 10));
    }

    // ---------- ApplyPaging：LIMIT/OFFSET ----------

    [Fact]
    public void ApplyPaging_Should_Append_Limit_Offset_For_Postgres()
    {
        var sql = BusinessSqlLimiter.ApplyPaging("SELECT * FROM t", "postgres", 20, 40, hasOrderBy: false);
        Assert.Equal("SELECT * FROM t LIMIT 20 OFFSET 40", sql);
    }

    [Fact]
    public void ApplyPaging_Should_Append_Limit_Offset_For_Mysql()
    {
        var sql = BusinessSqlLimiter.ApplyPaging("SELECT * FROM t", "mysql", 20, 0, hasOrderBy: false);
        Assert.Equal("SELECT * FROM t LIMIT 20 OFFSET 0", sql);
    }

    [Fact]
    public void ApplyPaging_Should_Use_Offset_Fetch_For_SqlServer_With_OrderBy()
    {
        var sql = BusinessSqlLimiter.ApplyPaging("SELECT * FROM t ORDER BY x", "sqlserver", 20, 40, hasOrderBy: true);
        Assert.Equal("SELECT * FROM (SELECT * FROM t ORDER BY x) __gw OFFSET 40 ROWS FETCH NEXT 20 ROWS ONLY", sql);
    }

    [Fact]
    public void ApplyPaging_Should_Add_Dummy_Order_For_SqlServer_Without_OrderBy()
    {
        var sql = BusinessSqlLimiter.ApplyPaging("SELECT * FROM t", "sqlserver", 20, 0, hasOrderBy: false);
        Assert.Equal("SELECT * FROM (SELECT * FROM t) __gw ORDER BY (SELECT NULL) OFFSET 0 ROWS FETCH NEXT 20 ROWS ONLY", sql);
    }

    [Fact]
    public void ApplyPaging_Should_Clamp_And_Normalize_Offset()
    {
        var sql = BusinessSqlLimiter.ApplyPaging("SELECT 1", "postgres", 0, -10, hasOrderBy: false);
        Assert.Equal("SELECT 1 LIMIT 1 OFFSET 0", sql);
    }

    // ---------- 连接工厂类型归一 ----------

    [Theory]
    [InlineData("PostgreSQL", "postgres")]
    [InlineData("postgres", "postgres")]
    [InlineData("SQLServer", "sqlserver")]
    [InlineData("mssql", "sqlserver")]
    [InlineData("MySQL", "mysql")]
    [InlineData("Doris", "mysql")]
    public void NormalizeType_Should_Map_All_Frontend_Values(string input, string expected)
    {
        Assert.Equal(expected, BusinessDbConnectionFactory.NormalizeType(input));
    }

    [Theory]
    [InlineData("oracle")]
    [InlineData("")]
    [InlineData(null)]
    public void NormalizeType_Should_Reject_Unknown(string? input)
    {
        Assert.Throws<ArgumentException>(() => BusinessDbConnectionFactory.NormalizeType(input));
    }
}
