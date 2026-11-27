using Bi.Application.Sql;
using Xunit;

namespace Bi.Tests;

public class SqlIdentifierTests
{
    [Theory]
    [InlineData("科室名称")]
    [InlineData("field_1")]
    [InlineData("_private")]
    [InlineData("PatientName")]
    [InlineData("患者360")]
    [InlineData("a")]
    public void IsValidName_Should_Accept_Common_Identifiers(string name)
    {
        Assert.True(SqlIdentifier.IsValidName(name));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("a;b")]
    [InlineData("a'b")]
    [InlineData("a b")]
    [InlineData("a-b")]
    [InlineData("a)b")]
    [InlineData("a\"b")]
    [InlineData("a`b")]
    [InlineData("a--b")]
    [InlineData("/*x*/")]
    public void IsValidName_Should_Reject_Dangerous_Characters(string? name)
    {
        Assert.False(SqlIdentifier.IsValidName(name));
    }

    [Fact]
    public void IsValidName_Should_Reject_Too_Long()
    {
        Assert.False(SqlIdentifier.IsValidName(new string('a', 129)));
        Assert.True(SqlIdentifier.IsValidName(new string('a', 128)));
    }

    [Fact]
    public void EnsureValidName_Should_Throw_For_Invalid()
    {
        Assert.Throws<BusinessSqlRejectException>(() => SqlIdentifier.EnsureValidName("a; DROP TABLE t"));
        Assert.Equal("ok", SqlIdentifier.EnsureValidName("ok"));
    }

    [Theory]
    [InlineData("postgres", "科室", "\"科室\"")]
    [InlineData("postgresql", "dept", "\"dept\"")]
    [InlineData("sqlserver", "dept", "[dept]")]
    [InlineData("mssql", "科室", "[科室]")]
    [InlineData("mysql", "dept", "`dept`")]
    [InlineData("doris", "科室", "`科室`")]
    public void Quote_Should_Use_Dialect_Syntax(string dbType, string name, string expected)
    {
        Assert.Equal(expected, SqlIdentifier.Quote(name, dbType));
    }

    [Fact]
    public void Quote_Should_Throw_For_Invalid_Name()
    {
        Assert.Throws<BusinessSqlRejectException>(() => SqlIdentifier.Quote("a;b", "postgres"));
    }

    [Theory]
    [InlineData("sum", "SUM")]
    [InlineData("Sum", "SUM")]
    [InlineData("COUNT", "COUNT")]
    [InlineData("avg", "AVG")]
    [InlineData("max", "MAX")]
    [InlineData("min", "MIN")]
    [InlineData(null, "SUM")]     // 缺省按 SUM（与旧行为一致）
    [InlineData("", "SUM")]
    public void TryNormalizeAggregate_Should_Accept_Whitelist(string? agg, string expected)
    {
        Assert.True(SqlIdentifier.TryNormalizeAggregate(agg, out var canonical));
        Assert.Equal(expected, canonical);
    }

    [Theory]
    [InlineData("drop")]
    [InlineData("exec")]
    [InlineData("count(*)")]
    [InlineData("SUM(1); DROP TABLE t")]
    public void TryNormalizeAggregate_Should_Reject_Non_Whitelist(string? agg)
    {
        Assert.False(SqlIdentifier.TryNormalizeAggregate(agg, out _));
    }

    [Theory]
    [InlineData("=", true)]
    [InlineData("!=", true)]
    [InlineData("<>", true)]
    [InlineData(">", true)]
    [InlineData("<", true)]
    [InlineData(">=", true)]
    [InlineData("<=", true)]
    [InlineData("like", true)]
    [InlineData("in", true)]
    [InlineData("between", true)]
    [InlineData("notnull", true)]
    [InlineData("isnull", true)]
    [InlineData("or", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("= 1 OR 1=1", false)]
    [InlineData("=; DROP TABLE t", false)]
    public void IsAllowedOperator_Should_Match_Whitelist(string? op, bool expected)
    {
        Assert.Equal(expected, SqlIdentifier.IsAllowedOperator(op));
    }

    [Theory]
    [InlineData("desc", "DESC")]
    [InlineData("DESC", "DESC")]
    [InlineData("asc", "ASC")]
    [InlineData("Asc", "ASC")]
    [InlineData("desc; DROP TABLE t", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void SanitizeOrderDirection_Should_Only_Allow_Asc_Desc(string? dir, string? expected)
    {
        Assert.Equal(expected, SqlIdentifier.SanitizeOrderDirection(dir));
    }
}
