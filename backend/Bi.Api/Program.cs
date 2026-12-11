using System.Text;
using Bi.Api.Auth;
using Bi.Api.Controllers;
using Bi.Api.Middlewares;
using Bi.Api.Services;
using Bi.Api.Swagger;
using Bi.Application.Services;
using Bi.Application.Sql;
using Bi.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Serilog;

// 配置Serilog
Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .WriteTo.File("logs/bi-platform-.log", rollingInterval: RollingInterval.Day)
    .CreateLogger();

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();

// 添加数据库上下文
builder.Services.AddDbContext<BiDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("BiManagement"),
        npgsqlOptions => npgsqlOptions.UseVector()));

// 管理库自己的连接：给「业务数据源不能指向管理库」的校验用（见 ManagementDbGuard）
builder.Services.AddSingleton(new ManagementDbOptions
{
    ConnString = builder.Configuration.GetConnectionString("BiManagement")
});

// 注册系统配置服务
builder.Services.AddScoped<IConfigService, ConfigService>();

// 注册报表服务
builder.Services.AddScoped<IReportService, ReportService>();

// 注册图表缓存服务
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<IChartCacheService, MemoryChartCacheService>();

// 注册慢查询服务
builder.Services.AddScoped<ISlowQueryService, SlowQueryService>();

// 注册业务库SQL统一网关（所有业务数据源SQL执行必须经由网关：校验/限行/超时/审计）
builder.Services.AddScoped<IBusinessSqlGateway, BusinessSqlGateway>();
// 阶段5 参数统一：图表查询的 params → 字段筛选（机构节点翻译、数据范围核对、必填校验）
builder.Services.AddScoped<Bi.Application.Charts.ChartParamResolver>();
// 参数中心：下拉选项解析（固定列表/组织树/数据集字段/数据集两列级联），60 秒缓存
builder.Services.AddScoped<Bi.Application.Params.ParamOptionsResolver>();
// 查询准备（定义、行级权限、参数 → 查询计划）与导出建表：图表查询/导出与报表导出共用同一段
builder.Services.AddScoped<Bi.Application.Charts.ChartRunPreparer>();
builder.Services.AddScoped<Bi.Application.Charts.ChartTableExportService>();
builder.Services.AddScoped<Bi.Application.Reports.ReportExporter>();

// 数据权限（阶段4真实实现：按角色数据范围规则生成行级过滤条件）
builder.Services.AddScoped<Bi.Application.Permissions.IDataPermissionService, Bi.Application.Permissions.DataPermissionService>();

// 注册备份还原服务
builder.Services.AddScoped<IBackupService, BackupService>();

// 注册智能BI服务
builder.Services.AddScoped<ISchemaService, SchemaService>();
builder.Services.AddHttpClient<ILlmService, DeepSeekLlmService>();
builder.Services.AddScoped<PptGeneratorService>(); // PPT生成服务（使用ShapeCrawler）

// Embedding服务：根据配置选择OpenAI或Ollama
var embeddingProvider = builder.Configuration["Embedding:Provider"] ?? "openai";
if (embeddingProvider.Equals("ollama", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddHttpClient<IEmbeddingService, OllamaEmbeddingService>();
}
else
{
    builder.Services.AddHttpClient<IEmbeddingService, OpenAiEmbeddingService>();
}

builder.Services.AddScoped<IKpiRetrieverService, KpiRetrieverService>();

// 知识库相关服务
builder.Services.AddScoped<IDocumentParserService, DocumentParserService>();
builder.Services.AddSingleton<ITextChunkerService, TextChunkerService>();
builder.Services.AddScoped<IKnowledgeService, KnowledgeService>();

// 文档处理后台服务（异步处理分块和向量化）
// BackgroundServices:Enabled=false 时不启动后台任务（同机再起一个调试实例时用它，避免定时任务被重复执行）
var backgroundServicesEnabled = builder.Configuration.GetValue("BackgroundServices:Enabled", true);
if (backgroundServicesEnabled)
    builder.Services.AddHostedService<DocumentProcessingService>();

// 统一检索服务（RAG）
builder.Services.AddScoped<IUnifiedSearchService, UnifiedSearchService>();

// 知识库测试服务
builder.Services.AddScoped<IKnowledgeTestService, KnowledgeTestService>();

// ASR语音识别服务
builder.Services.AddHttpClient<IAsrService, ZhipuAsrService>();

// 预警模块服务（建表已迁移至 EF 迁移 SyncAlertTablesAndSnapshot，不再需要 SchemaInitializer）
builder.Services.AddScoped<IAlertEngineService, AlertEngineService>();
if (backgroundServicesEnabled)
{
    builder.Services.AddHostedService<AlertSchedulerService>();
    builder.Services.AddHostedService<AlertNotificationDispatcherService>();
}

// 功能权限：每次请求从库里取当前用户的角色权限
builder.Services.AddScoped<Bi.Application.Permissions.IPermissionService, Bi.Application.Permissions.PermissionService>();

// 添加JWT认证
var jwtSection = builder.Configuration.GetSection("Jwt");
    var secretKey = jwtSection["Secret"] ?? throw new InvalidOperationException("Jwt:Secret 未配置，拒绝启动。请在 appsettings.json 中配置！");
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtSection["Issuer"],
            ValidAudience = jwtSection["Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey))
        };
        // 令牌有效期内被禁用或删除的用户立即失效
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                if (!long.TryParse(context.Principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var userId) || userId <= 0) return;
                var permissionService = context.HttpContext.RequestServices.GetService<Bi.Application.Permissions.IPermissionService>();
                if (permissionService == null) return;
                var snapshot = await permissionService.GetAsync(userId, context.HttpContext.RequestAborted);
                if (!snapshot.Exists || !snapshot.IsEnabled)
                    context.Fail("用户不存在或已被禁用");
            }
        };
    });

// 添加CORS
var corsOrigins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? new[] { "http://localhost:5173" };
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
        policy.WithOrigins(corsOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials());
});

// 添加控制器
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    });

// 功能权限校验：[HasPermission("xxx")] 按需生成策略；授权失败返回统一 JSON
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, JsonAuthorizationResultHandler>();

// 添加Swagger
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddBiSwagger();

var app = builder.Build();

// 配置HTTP管道
app.UseGlobalExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "BI Platform API v1"));
}

app.UseCors("AllowFrontend");

// 启用静态文件服务（用于访问上传的图片等资源）
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

// 自动迁移数据库（开发环境）
// 注意：迁移失败会让应用启动失败（不再吞异常掩盖模型与库的差异）；生产环境请用 dotnet ef migrations script 生成的脚本执行。
if (app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<BiDbContext>();
    db.Database.Migrate();

    // 初始化默认系统配置
    var configService = scope.ServiceProvider.GetRequiredService<IConfigService>();
    configService.InitializeDefaultsAsync().GetAwaiter().GetResult();
}

// 权限数据预置（幂等，任何环境都执行）：预置三个角色；已有用户的库里给 admin 账号补上管理员角色；全新库创建初始管理员。
// 初始管理员密码取 Security:InitialAdminPassword；未配置时开发环境沿用 admin123，其他环境随机生成并只在日志里出现一次。
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<BiDbContext>();
    var initialPassword = builder.Configuration["Security:InitialAdminPassword"];
    if (string.IsNullOrWhiteSpace(initialPassword))
    {
        initialPassword = app.Environment.IsDevelopment()
            ? "admin123"
            : Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));
    }
    var seedNotes = await Bi.Application.Permissions.RoleSeeder.SeedAsync(db, PasswordHasher.Hash, initialPassword);
    foreach (var note in seedNotes) Log.Information("权限预置: {Note}", note);
}

Log.Information("智能BI可视化平台启动成功，监听端口: 11510");
app.Run();
