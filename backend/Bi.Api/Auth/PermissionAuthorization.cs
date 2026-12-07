using System.Security.Claims;
using System.Text;
using Bi.Application.Permissions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Bi.Api.Auth;

/// <summary>要求当前用户拥有某个功能权限码</summary>
public sealed class PermissionRequirement : IAuthorizationRequirement
{
    public PermissionRequirement(string code)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>
/// 按需生成名为 "perm:{权限码}" 的策略，这样控制器上不必逐个注册策略。
/// 其他名字的策略仍交给默认提供程序。
/// </summary>
public sealed class PermissionPolicyProvider : DefaultAuthorizationPolicyProvider
{
    public const string Prefix = "perm:";

    public PermissionPolicyProvider(IOptions<AuthorizationOptions> options) : base(options)
    {
    }

    public override Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (!string.IsNullOrEmpty(policyName) && policyName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
        var policy = new AuthorizationPolicyBuilder(Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new PermissionRequirement(policyName[Prefix.Length..]))
                .Build();
            return Task.FromResult<AuthorizationPolicy?>(policy);
        }
        return base.GetPolicyAsync(policyName);
    }
}

/// <summary>控制器或方法上标注 [HasPermission("chart.design")] 即要求该权限码</summary>
public sealed class HasPermissionAttribute : AuthorizeAttribute
{
    public HasPermissionAttribute(string code)
    {
        Policy = PermissionPolicyProvider.Prefix + code;
    }
}

/// <summary>每次请求从库里取用户当前的角色权限来判断，角色的增删改立即生效</summary>
public sealed class PermissionAuthorizationHandler : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (!long.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) || userId <= 0) return;

        // 授权中间件会把当前 HttpContext 放进 Resource
        if (context.Resource is not HttpContext httpContext) return;
        var permissionService = httpContext.RequestServices.GetService<IPermissionService>();
        if (permissionService == null) return;

        var snapshot = await permissionService.GetAsync(userId, httpContext.RequestAborted);
        if (snapshot.Has(requirement.Code)) context.Succeed(requirement);
    }
}

/// <summary>
/// 授权失败时返回统一的 JSON 响应体（{code, message}），而不是空正文的 401/403。
/// </summary>
public sealed class JsonAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Succeeded)
        {
            await next(context);
            return;
        }

        var schemes = policy.AuthenticationSchemes.ToArray();
        var authenticationService = context.RequestServices.GetRequiredService<IAuthenticationService>();
        if (authorizeResult.Challenged)
        {
            // 交给认证方案写 401 与 WWW-Authenticate，再补统一响应体
            await authenticationService.ChallengeAsync(context, schemes.FirstOrDefault(), properties: null);
            await WriteAsync(context, 401, "未登录或登录已过期，请重新登录");
            return;
        }

        await authenticationService.ForbidAsync(context, schemes.FirstOrDefault(), properties: null);
        var required = policy.Requirements.OfType<PermissionRequirement>()
            .Select(r => PermissionCatalog.Items.FirstOrDefault(i => i.Code == r.Code)?.Name ?? r.Code)
            .Distinct()
            .ToList();
        var message = required.Count > 0 ? $"没有操作权限（需要：{string.Join("、", required)}）" : "没有操作权限";
        await WriteAsync(context, 403, message);
    }

    private static async Task WriteAsync(HttpContext context, int code, string message)
    {
        if (context.Response.HasStarted) return;
        context.Response.ContentType = "application/json;charset=utf-8";
        var json = $"{{\"code\":{code},\"message\":{System.Text.Json.JsonSerializer.Serialize(message)},\"data\":null}}";
        await context.Response.WriteAsync(json, Encoding.UTF8);
    }
}
