using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Bi.Api.Swagger;

/// <summary>
/// Swagger 配置。单独成类是为了能在单元测试里生成一遍完整文档：
/// 任何一个 action 让生成器抛异常，/swagger/v1/swagger.json 都会整份 500。
/// </summary>
public static class SwaggerSetup
{
    public static IServiceCollection AddBiSwagger(this IServiceCollection services)
    {
        // 上传接口直接以 IFormFile 作参数，Swashbuckle 原生处理不了，见下方两个类
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IApiDescriptionProvider, FormFileParameterProvider>());

        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "智能BI可视化平台 API",
                Version = "v1",
                Description = "基于ASP.NET Core 9的智能BI可视化系统后端API"
            });
            options.OperationFilter<FileUploadOperationFilter>();
            options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Description = "JWT授权，请输入: Bearer {token}",
                Name = "Authorization",
                In = ParameterLocation.Header,
                Type = SecuritySchemeType.ApiKey,
                Scheme = "Bearer"
            });
            options.AddSecurityRequirement(new OpenApiSecurityRequirement
            {
                {
                    new OpenApiSecurityScheme
                    {
                        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
                    },
                    Array.Empty<string>()
                }
            });
        });
        return services;
    }
}

/// <summary>
/// Swashbuckle 遇到直接以 IFormFile 作参数的 action 会抛
/// "Error reading parameter(s) ... [FromForm] attribute used with IFormFile"，整份文档因此 500。
/// 这里在 ApiExplorer 层把文件参数从参数列表里摘掉，请求体再由 <see cref="FileUploadOperationFilter"/> 补回来。
/// </summary>
public sealed class FormFileParameterProvider : IApiDescriptionProvider
{
    // 晚于默认的 DefaultApiDescriptionProvider（-1000）：按 Order 升序依次调用 OnProvidersExecuting，拿到的已是填充好的描述
    public int Order => -900;

    public void OnProvidersExecuting(ApiDescriptionProviderContext context)
    {
        foreach (var api in context.Results)
        {
            for (var i = api.ParameterDescriptions.Count - 1; i >= 0; i--)
            {
                if (IsFileParameter(api.ParameterDescriptions[i]))
                    api.ParameterDescriptions.RemoveAt(i);
            }
        }
    }

    public void OnProvidersExecuted(ApiDescriptionProviderContext context)
    {
    }

    // 显式标了 [FromForm] 的 IFormFile 参数会被 ApiExplorer 展开成一组属性参数（ContentType / Name / FileName …），
    // 它们仍指回原参数，所以要按参数签名判断，不能只看 Type
    private static bool IsFileParameter(ApiParameterDescription description)
        => IsFileType(description.Type)
           || (description.ParameterDescriptor is ControllerParameterDescriptor { ParameterInfo: { } parameterInfo }
               && IsFileType(parameterInfo.ParameterType));

    private static bool IsFileType(Type? type)
        => type != null
           && (typeof(IFormFile).IsAssignableFrom(type) || typeof(IFormFileCollection).IsAssignableFrom(type));
}

/// <summary>给带 IFormFile 参数的 action 生成 multipart/form-data 请求体（文件字段 type=string format=binary）。</summary>
public sealed class FileUploadOperationFilter : IOperationFilter
{
    private const string MediaType = "multipart/form-data";

    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var fileParameters = context.MethodInfo.GetParameters()
            .Where(p => p.ParameterType == typeof(IFormFile))
            .ToList();
        if (fileParameters.Count == 0) return;

        operation.RequestBody ??= new OpenApiRequestBody();
        operation.RequestBody.Content ??= new Dictionary<string, OpenApiMediaType>();
        if (!operation.RequestBody.Content.TryGetValue(MediaType, out var multipart))
        {
            multipart = new OpenApiMediaType();
            operation.RequestBody.Content[MediaType] = multipart;
        }
        multipart.Schema ??= new OpenApiSchema();
        multipart.Schema.Type ??= "object";
        multipart.Schema.Properties ??= new Dictionary<string, OpenApiSchema>();

        foreach (var parameter in fileParameters)
        {
            // 表单字段名：显式指定的名字优先，否则用参数名
            var name = parameter.GetCustomAttribute<FromFormAttribute>()?.Name;
            if (string.IsNullOrEmpty(name)) name = parameter.Name!;
            multipart.Schema.Properties[name] = new OpenApiSchema { Type = "string", Format = "binary", Description = "要上传的文件" };
            (multipart.Schema.Required ??= new HashSet<string>()).Add(name);
        }
    }
}
