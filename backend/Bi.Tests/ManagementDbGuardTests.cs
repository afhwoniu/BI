using Bi.Api.Controllers;
using Bi.Api.Models;
using Bi.Application.Services;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// 业务数据源不能指向 BI 管理库自己。
/// 起因：开发库里曾把管理库登记成了 1 号数据源，图表和 AI 问数都能直接查 sys_user、发布令牌这些表。
/// </summary>
public class ManagementDbGuardTests
{
    // 测试用的假连接，不是任何真实的库
    private const string Management = "Host=mgmt.example.com;Port=41827;Database=bi_manage;Username=bi;Password=pw-1";

    // ---------- 比对规则 ----------

    [Fact]
    public void SameDatabase_Is_Rejected_Even_If_Keyword_Order_And_Case_Differ()
    {
        var reason = ManagementDbGuard.RejectReason("postgres", "Database=BI_MANAGE;Host=MGMT.EXAMPLE.COM;Port=41827;Username=me;Password=pw-2", Management);
        Assert.Equal(ManagementDbGuard.RejectMessage, reason);
    }

    [Fact]
    public void Type_Alias_Postgresql_Is_Treated_As_Postgres()
    {
        Assert.NotNull(ManagementDbGuard.RejectReason("PostgreSQL", "Host=mgmt.example.com;Port=41827;Database=bi_manage", Management));
    }

    [Fact]
    public void Port_Defaults_To_5432_When_Either_Side_Omits_It()
    {
        const string management = "Host=db.internal;Database=bi";
        Assert.NotNull(ManagementDbGuard.RejectReason("postgres", "Host=DB.INTERNAL;Database=BI;Username=me;Password=pw", management));
    }

    [Fact]
    public void Same_Host_Different_Database_Is_Allowed()
    {
        Assert.Null(ManagementDbGuard.RejectReason("postgres", "Host=mgmt.example.com;Port=41827;Database=cdr", Management));
    }

    [Fact]
    public void Same_Database_Different_Host_Is_Allowed()
    {
        Assert.Null(ManagementDbGuard.RejectReason("postgres", "Host=other.example.com;Port=41827;Database=bi_manage", Management));
    }

    [Fact]
    public void Same_Host_Different_Port_Is_Allowed()
    {
        Assert.Null(ManagementDbGuard.RejectReason("postgres", "Host=mgmt.example.com;Port=5432;Database=bi_manage", Management));
    }

    [Fact]
    public void Multi_Host_Management_Connection_Matches_Any_Of_Its_Hosts()
    {
        const string management = "Host=a.example.com,b.example.com;Port=41827;Database=bi";
        Assert.NotNull(ManagementDbGuard.RejectReason("postgres", "Host=B.example.com;Port=41827;Database=bi", management));
        Assert.Null(ManagementDbGuard.RejectReason("postgres", "Host=c.example.com;Port=41827;Database=bi", management));
    }

    [Fact]
    public void Other_Database_Types_Are_Not_Blocked()
    {
        // 管理库是 PostgreSQL，MySQL / SQL Server 的数据源连不上它，不拦
        Assert.Null(ManagementDbGuard.RejectReason("mysql", "Server=mgmt.example.com;Port=41827;Database=bi_manage", Management));
        Assert.Null(ManagementDbGuard.RejectReason("doris", "Server=mgmt.example.com;Port=41827;Database=bi_manage", Management));
        Assert.Null(ManagementDbGuard.RejectReason("sqlserver", "Server=mgmt.example.com,41827;Database=bi_manage", Management));
    }

    [Fact]
    public void Nothing_Is_Blocked_When_The_Management_Connection_Is_Not_Configured()
    {
        Assert.Null(ManagementDbGuard.RejectReason("postgres", "Host=mgmt.example.com;Port=41827;Database=bi_manage", null));
        Assert.Null(ManagementDbGuard.RejectReason("postgres", "Host=mgmt.example.com;Port=41827;Database=bi_manage", ""));
    }

    [Fact]
    public void Strings_That_Cannot_Be_Parsed_Are_Left_To_The_Other_Checks()
    {
        // 解析不了、类型不合法、空连接串：都不是这里该报的错，交给后面各自的校验
        Assert.Null(ManagementDbGuard.RejectReason("postgres", "not a connection string at all", Management));
        Assert.Null(ManagementDbGuard.RejectReason("oracle", "Host=mgmt.example.com;Port=41827;Database=bi_manage", Management));
        Assert.Null(ManagementDbGuard.RejectReason("postgres", "", Management));
    }

    // ---------- 数据源接口 ----------

    private static DatasourceController CreateController(TestBiDbContext db, string management = Management)
        => new(db, new ManagementDbOptions { ConnString = management });

    [Fact]
    public async Task Create_Rejects_The_Management_Database_And_Writes_Nothing()
    {
        await using var db = CreateDb();
        var controller = CreateController(db);

        var action = await controller.Create(new DatasourceCreateDto
        {
            Name = "管理库", Type = "PostgreSQL",
            ConnString = "Host=mgmt.example.com;Port=41827;Database=bi_manage;Username=me;Password=pw"
        });

        var response = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(action.Result).Value;
        var body = Assert.IsType<ApiResponse<long>>(response);
        Assert.NotEqual(0, body.Code);
        Assert.Equal(ManagementDbGuard.RejectMessage, body.Message);
        Assert.False(await db.Datasources.AnyAsync());
    }

    [Fact]
    public async Task Create_Accepts_An_Ordinary_Business_Database()
    {
        await using var db = CreateDb();
        var controller = CreateController(db);

        var action = await controller.Create(new DatasourceCreateDto
        {
            Name = "CDR", Type = "MySQL",
            ConnString = "Server=cdr.example.com;Port=9030;Database=cdr;User ID=ro;Password=pw"
        });

        var response = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(action.Result).Value;
        var body = Assert.IsType<ApiResponse<long>>(response);
        Assert.Equal(0, body.Code);
        Assert.Equal(1, await db.Datasources.CountAsync());
    }

    [Fact]
    public async Task Update_Cannot_Redirect_An_Existing_Datasource_To_The_Management_Database()
    {
        await using var db = CreateDb();
        db.Datasources.Add(new Datasource { Name = "业务库", Type = "postgres", ConnString = "Host=business.example.com;Database=cdr", IsEnabled = true });
        await db.SaveChangesAsync();
        var controller = CreateController(db);
        var stored = await db.Datasources.SingleAsync();
        var before = stored.ConnString;

        var action = await controller.Update(stored.Id, new DatasourceUpdateDto
        {
            Name = "业务库", Type = "postgres",
            ConnString = "Host=mgmt.example.com;Port=41827;Database=bi_manage;Username=me;Password=pw"
        });

        var response = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(action.Result).Value;
        var body = Assert.IsType<ApiResponse<bool>>(response);
        Assert.Equal(ManagementDbGuard.RejectMessage, body.Message);
        db.ChangeTracker.Clear();
        Assert.Equal(before, (await db.Datasources.SingleAsync()).ConnString);
    }

    [Fact]
    public async Task TestConnection_Explains_Why_Instead_Of_Trying_To_Connect()
    {
        await using var db = CreateDb();
        var controller = CreateController(db);

        var action = await controller.TestConnection(new DatasourceTestDto
        {
            Type = "postgres",
            ConnString = "Host=mgmt.example.com;Port=41827;Database=bi_manage;Username=me;Password=pw"
        });

        var response = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(action.Result).Value;
        var body = Assert.IsType<ApiResponse<string>>(response);
        Assert.Equal(ManagementDbGuard.RejectMessage, body.Message);
    }

    // ---------- 备份导入 ----------

    [Fact]
    public async Task Import_Skips_Datasources_Pointing_At_The_Management_Database()
    {
        await using var db = CreateDb();
        var service = new BackupService(db, NullLogger<BackupService>.Instance, new ManagementDbOptions { ConnString = Management });

        var result = await service.ImportAsync(new BackupData
        {
            Datasources =
            [
                new DatasourceBackup { Name = "管理库", Type = "postgres", ConnString = "Host=mgmt.example.com;Port=41827;Database=bi_manage;Password=pw", IsEnabled = true },
                new DatasourceBackup { Name = "CDR", Type = "mysql", ConnString = "Server=cdr.example.com;Database=cdr;Password=pw", IsEnabled = true }
            ]
        });

        Assert.True(result.Success);
        Assert.Equal(1, result.DatasourcesImported);
        Assert.Contains("指向 BI 管理库", result.Message);
        Assert.Equal("CDR", (await db.Datasources.SingleAsync()).Name);
    }

    [Fact]
    public async Task Import_Keeps_The_Stored_Datasource_When_A_Backup_Would_Overwrite_It_With_The_Management_Database()
    {
        await using var db = CreateDb();
        db.Datasources.Add(new Datasource { Name = "业务库", Type = "postgres", ConnString = "Host=business.example.com;Database=cdr", IsEnabled = true });
        await db.SaveChangesAsync();
        var service = new BackupService(db, NullLogger<BackupService>.Instance, new ManagementDbOptions { ConnString = Management });

        await service.ImportAsync(new BackupData
        {
            Datasources = [new DatasourceBackup { Name = "业务库", Type = "postgres", ConnString = "Host=mgmt.example.com;Port=41827;Database=bi_manage;Password=pw", IsEnabled = true }]
        }, overwrite: true);

        db.ChangeTracker.Clear();
        Assert.Equal("Host=business.example.com;Database=cdr", (await db.Datasources.SingleAsync()).ConnString);
    }

    private static TestBiDbContext CreateDb()
        => new(new DbContextOptionsBuilder<BiDbContext>()
            .UseInMemoryDatabase($"bi-management-guard-{Guid.NewGuid():N}").Options);

    private sealed class TestBiDbContext : BiDbContext
    {
        public TestBiDbContext(DbContextOptions<BiDbContext> options) : base(options) { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<KnowledgeChunk>().Ignore(e => e.Embedding);
        }
    }
}
