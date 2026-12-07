using Bi.Api.Swagger;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.Swagger;
using Swashbuckle.AspNetCore.SwaggerGen;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// Swagger 文档必须能完整生成：任何一个 action 让生成器抛异常，/swagger/v1/swagger.json 都会整份 500，
/// 而页面上只会看到"服务器内部错误"，不跑一遍发现不了。
/// </summary>
public class SwaggerDocumentTests
{
    private static ServiceProvider BuildApiServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        // Swashbuckle 的配置类要用宿主环境（取入口程序集）
        services.AddSingleton<IWebHostEnvironment>(new TestWebHostEnvironment());
        // 只要控制器的应用模型来生成文档，不实例化控制器，所以不需要注册业务依赖
        services.AddControllers().AddApplicationPart(typeof(SwaggerSetup).Assembly);
        services.AddBiSwagger();
        return services.BuildServiceProvider();
    }

    private sealed class TestWebHostEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = typeof(SwaggerSetup).Assembly.GetName().Name ?? "Bi.Api";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public string WebRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    [Fact]
    public void Swagger_Can_Generate_Document_For_All_Actions()
    {
        using var provider = BuildApiServices();

        var groups = provider.GetRequiredService<IApiDescriptionGroupCollectionProvider>().ApiDescriptionGroups;
        var actions = groups.Items.SelectMany(g => g.Items).ToList();
        Assert.NotEmpty(actions);

        // 上传接口直接以 IFormFile 作参数：Swashbuckle 遇到会抛 "Error reading parameter(s) ... [FromForm] attribute used with IFormFile"。
        // 按方法签名找（ApiExplorer 层已经把文件参数摘掉了，ParameterDescriptions 里看不到）
        var uploads = actions.Where(a => a.ActionDescriptor is ControllerActionDescriptor cad
            && cad.MethodInfo.GetParameters().Any(p => p.ParameterType == typeof(IFormFile))).ToList();
        Assert.NotEmpty(uploads);
        // 文件参数（及其被展开的属性参数）不能再留在参数列表里，否则会变成一堆表单字段
        Assert.All(uploads, u => Assert.DoesNotContain(u.ParameterDescriptions,
            p => p.Source != null && p.Source.CanAcceptDataFrom(BindingSource.Form) && IsFileRelated(p)));

        var swagger = provider.GetRequiredService<ISwaggerProvider>().GetSwagger("v1");
        Assert.NotEmpty(swagger.Paths);

        foreach (var upload in uploads)
        {
            var path = "/" + upload.RelativePath;
            Assert.True(swagger.Paths.ContainsKey(path), $"文档缺少上传接口 {path}");
            var operation = swagger.Paths[path].Operations[HttpMethod(upload.HttpMethod ?? "GET")];
            Assert.True(operation.RequestBody.Content.ContainsKey("multipart/form-data"), $"{path} 应生成 multipart/form-data 请求体");
            var schema = operation.RequestBody.Content["multipart/form-data"].Schema;
            // 文件字段是二进制，同 action 的其他表单字段保留
            var fileField = Assert.Single(schema.Properties, kv => kv.Value.Format == "binary");
            Assert.Contains(fileField.Key, schema.Required);
            Assert.DoesNotContain(schema.Properties, kv => kv.Key is "ContentType" or "FileName" or "ContentDisposition" or "Length");
        }

        // 知识库上传：title / categoryId / datasourceId 是普通表单字段
        var uploadDoc = swagger.Paths["/api/v1/Knowledge/documents/upload"].Operations[OperationType.Post];
        var uploadProps = uploadDoc.RequestBody.Content["multipart/form-data"].Schema.Properties;
        Assert.Equal(["categoryId", "datasourceId", "file", "title"], uploadProps.Keys.Order(StringComparer.Ordinal));
    }

    private static bool IsFileRelated(ApiParameterDescription p)
        => p.Type == typeof(IFormFile) || p.ModelMetadata?.ContainerType == typeof(IFormFile);

    private static OperationType HttpMethod(string method) => method.ToUpperInvariant() switch
    {
        "GET" => OperationType.Get,
        "POST" => OperationType.Post,
        "PUT" => OperationType.Put,
        "DELETE" => OperationType.Delete,
        _ => OperationType.Get
    };
}
