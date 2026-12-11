using Bi.Api.Auth;
using Bi.Api.Models;
using Bi.Application.Charts;
using Bi.Application.Params;
using Bi.Application.Permissions;
using Bi.Application.Services;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bi.Api.Controllers;

/// <summary>
/// 阶段9 AI 加持：基于数据集的智能问数与一句话生成分析面板。
/// AI 只产出 ChartSpec（字段、聚合、筛选），SQL 全部由查询引擎按数据集定义生成——
/// 字段白名单、行级数据权限、缓存与限行都和手工图表同一套。
/// </summary>
[ApiController]
[Route("api/v1/ai")]
[Authorize]
[HasPermission(PermissionCodes.AiUse)]
public class AiDatasetController : ControllerBase
{
    private readonly BiDbContext _db;
    private readonly ILlmService _llmService;
    private readonly IBusinessSqlGateway _sqlGateway;
    private readonly IDataPermissionService _dataPermission;
    private readonly ChartParamResolver _chartParamResolver;
    private readonly ILogger<AiDatasetController> _logger;

    public AiDatasetController(BiDbContext db, ILlmService llmService, IBusinessSqlGateway sqlGateway,
        IDataPermissionService dataPermission, ChartParamResolver chartParamResolver, ILogger<AiDatasetController> logger)
    {
        _db = db;
        _llmService = llmService;
        _sqlGateway = sqlGateway;
        _dataPermission = dataPermission;
        _chartParamResolver = chartParamResolver;
        _logger = logger;
    }

    /// <summary>
    /// 数据集智能问数：自然语言 → ChartSpec（维度/度量/筛选）→ 查询引擎执行。
    /// 传 currentSpecJson 即为"自然语言改图"（在当前定义上按指令调整）。
    /// </summary>
    [HttpPost("dataset-chat")]
    public async Task<ActionResult<ApiResponse<AiDatasetChatResult>>> DatasetChat([FromBody] DatasetChatRequest request)
    {
        if (string.IsNullOrWhiteSpace(request?.Question))
            return Ok(ApiResponse<AiDatasetChatResult>.Fail("请输入问题"));
        var dataset = await LoadDatasetAsync(request.DatasetId);
        if (dataset == null) return Ok(ApiResponse<AiDatasetChatResult>.Fail("数据集不存在"));
        // SQL 参数数据集只能当下拉值域（参数中心），AI 问数不适用
        if (DatasetSqlParamDef.HasSqlParams(dataset.SqlParams))
            return Ok(ApiResponse<AiDatasetChatResult>.Fail(DatasetSqlParamDef.OptionsOnlyMessage));

        var userId = CurrentUser.Id(HttpContext);
        var userFilters = await _dataPermission.GetUserFiltersAsync(userId, HttpContext.RequestAborted);
        // 与预览同一套语义：受数据范围限制的账号访问未声明机构/科室列的数据集直接拒绝
        var rowDecision = RowPermissionResolver.ResolveForDataset(dataset.PermissionFields, userFilters, dataset.Fields.Select(f => f.FieldName));
        if (rowDecision.Denied) return Ok(ApiResponse<AiDatasetChatResult>.Fail(rowDecision.Reason!));

        var prompt = BuildPrompt(dataset, request.Question, request.CurrentSpecJson);
        var llm = await CallLlmAsync(prompt, HttpContext.RequestAborted);
        if (llm == null) return Ok(ApiResponse<AiDatasetChatResult>.Fail("AI 服务不可用或返回为空，请检查系统配置"));

        var spec = ParseSpec(llm, out var parseWarnings);
        var allowedFields = BuildAllowed(dataset);
        SanitizeSpec(spec, allowedFields, parseWarnings);
        if (spec.Measures.Count == 0 && spec.Dimensions.Count == 0)
            return Ok(ApiResponse<AiDatasetChatResult>.Fail("AI 未能生成有效的图表定义，请换个问法（解析提示：" + string.Join("；", parseWarnings) + "）"));

        var result = await ExecuteAsync(dataset, spec, userId, HttpContext.RequestAborted);
        if (result == null) return Ok(ApiResponse<AiDatasetChatResult>.Fail("查询执行失败，请稍后重试"));

        return Ok(ApiResponse<AiDatasetChatResult>.Success(new AiDatasetChatResult
        {
            SpecJson = ChartSpecV2Parser.Serialize(spec),
            Result = result,
            Recommendation = ChartRecommenderOf(result.RawData, spec),
            Notes = parseWarnings.Count > 0 ? parseWarnings : null
        }));
    }

    /// <summary>
    /// 一句话生成分析面板：AI 从多个角度生成 2-4 个图表（按推荐类型），创建图表与分析面板。
    /// 需要面板设计权限；图表与面板的数据访问按查看者权限过滤。
    /// </summary>
    [HasPermission(PermissionCodes.PanelDesign)]
    [HttpPost("dataset-panel")]
    public async Task<ActionResult<ApiResponse<AiDatasetPanelResult>>> DatasetPanel([FromBody] DatasetPanelRequest request)
    {
        if (string.IsNullOrWhiteSpace(request?.Question))
            return Ok(ApiResponse<AiDatasetPanelResult>.Fail("请描述想要的分析内容"));
        var dataset = await LoadDatasetAsync(request.DatasetId);
        if (dataset == null) return Ok(ApiResponse<AiDatasetPanelResult>.Fail("数据集不存在"));
        // SQL 参数数据集只能当下拉值域（参数中心），AI 生成面板不适用
        if (DatasetSqlParamDef.HasSqlParams(dataset.SqlParams))
            return Ok(ApiResponse<AiDatasetPanelResult>.Fail(DatasetSqlParamDef.OptionsOnlyMessage));

        var userId = CurrentUser.Id(HttpContext);
        var userFilters = await _dataPermission.GetUserFiltersAsync(userId, HttpContext.RequestAborted);
        var rowDecision = RowPermissionResolver.ResolveForDataset(dataset.PermissionFields, userFilters, dataset.Fields.Select(f => f.FieldName));
        if (rowDecision.Denied) return Ok(ApiResponse<AiDatasetPanelResult>.Fail(rowDecision.Reason!));

        var prompt = BuildPanelPrompt(dataset, request.Question, request.Title);
        var llm = await CallLlmAsync(prompt, HttpContext.RequestAborted);
        if (llm == null) return Ok(ApiResponse<AiDatasetPanelResult>.Fail("AI 服务不可用或返回为空，请检查系统配置"));

        // 解析 {"charts":[{...},{...}]} 或 {"title":...,"charts":[...]}
        var chartsJson = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(ExtractJson(llm));
            var chartsEl = doc.RootElement.TryGetProperty("charts", out var c) ? c : doc.RootElement;
            if (chartsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in chartsEl.EnumerateArray())
                    chartsJson.Add(item.GetRawText());
            }
        }
        catch
        {
            return Ok(ApiResponse<AiDatasetPanelResult>.Fail("AI 返回的面板定义无法解析，请换个描述"));
        }
        if (chartsJson.Count == 0)
            return Ok(ApiResponse<AiDatasetPanelResult>.Fail("AI 未能生成任何图表定义，请换个描述"));

        var allowedFields = BuildAllowed(dataset);
        var now = DateTime.UtcNow;
        var chartIds = new List<long>();
        var panelCharts = new List<(string Title, ChartSpecV2 Spec, ChartQueryResult Result)>();
        foreach (var chartJson in chartsJson.Take(4))
        {
            var spec = ParseSpec(chartJson, out _);
            SanitizeSpec(spec, allowedFields, new List<string>());
            if (spec.Measures.Count == 0 || (spec.Dimensions.Count == 0 && string.IsNullOrWhiteSpace(spec.Measures[0].Formula)))
                continue;
            var result = await ExecuteAsync(dataset, spec, userId, HttpContext.RequestAborted);
            if (result == null) continue;
            var recommendation = ChartRecommenderOf(result.RawData, spec);
            // AI 给的类型优先，其次推荐器
            var chartType = spec.Style is null ? "bar" : GuessType(spec, recommendation);
            spec.Title = string.IsNullOrWhiteSpace(spec.Title) ? (request.Title ?? "AI图表") : spec.Title;
            var entity = new Chart
            {
                Name = spec.Title,
                DatasetId = dataset.Id,
                ChartType = chartType,
                ConfigJson = ChartSpecV2Parser.Serialize(spec),
                Remark = "AI生成分析面板",
                Category = Chart.AiGeneratedCategory,
                CreatedAt = now,
                UpdatedAt = now
            };
            _db.Charts.Add(entity);
            await _db.SaveChangesAsync(HttpContext.RequestAborted);
            chartIds.Add(entity.Id);
            panelCharts.Add((spec.Title, spec, result));
        }
        if (panelCharts.Count == 0)
            return Ok(ApiResponse<AiDatasetPanelResult>.Fail("AI 生成的图表定义都无效，请换个描述"));

        var panel = new Panel
        {
            Name = string.IsNullOrWhiteSpace(request.Title) ? $"AI面板·{request.Question![..Math.Min(12, request.Question.Length)]}" : request.Title!.Trim(),
            PanelType = "pc_dashboard",
            ConfigJson = JsonSerializer.Serialize(new { version = 2, filterRoles = Array.Empty<object>(), linkageEnabled = true }),
            Remark = "由AI智能分析生成",
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.Panels.Add(panel);
        await _db.SaveChangesAsync(HttpContext.RequestAborted);
        for (var i = 0; i < panelCharts.Count; i++)
        {
            _db.PanelItems.Add(new PanelItem
            {
                PanelId = panel.Id,
                ChartId = panelCharts[i].Spec is null ? 0 : chartIds[i],
                LayoutJson = JsonSerializer.Serialize(new { x = (i % 2) * 6, y = (i / 2) * 8, w = 6, h = 8 }),
                ConfigJson = "{}",
                SortOrder = i,
                CreatedAt = now
            });
        }
        await _db.SaveChangesAsync(HttpContext.RequestAborted);

        return Ok(ApiResponse<AiDatasetPanelResult>.Success(new AiDatasetPanelResult
        {
            PanelId = panel.Id,
            PanelName = panel.Name,
            ChartIds = chartIds
        }));
    }

    // ---------- 私有 ----------

    private async Task<Dataset?> LoadDatasetAsync(long id)
        => id <= 0 ? null : await _db.Datasets
            .Include(d => d.Datasource)
            .Include(d => d.Fields)
            .FirstOrDefaultAsync(d => d.Id == id);

    private HashSet<string> BuildAllowed(Dataset dataset)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in dataset.Fields)
        {
            if (!string.IsNullOrWhiteSpace(f.FieldName)) set.Add(f.FieldName);
            if (!string.IsNullOrWhiteSpace(f.FieldAlias)) set.Add(f.FieldAlias);
        }
        foreach (var c in DatasetCalcFields.Parse(dataset.CalcFields)) set.Add(c.Name);
        return set;
    }

    /// <summary>字段清单提示（字段名/别名/角色/类型 + 计算字段），AI 只能引用这些字段</summary>
    private string BuildFieldCatalog(Dataset dataset)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var f in dataset.Fields)
        {
            var role = f.Role switch
            {
                "date" => "日期（可给粒度 granularity: year/quarter/month/week/day）",
                "measure" => $"数值度量（聚合可用 {f.AggType}）",
                _ => "维度（分类）"
            };
            sb.AppendLine($"- {f.FieldName}（{f.FieldAlias ?? f.FieldName}，{f.DataType}）：{role}");
        }
        foreach (var c in DatasetCalcFields.Parse(dataset.CalcFields))
            sb.AppendLine($"- {c.Name}（计算字段）：维度（分类）");
        return sb.ToString();
    }

    internal string BuildPrompt(Dataset dataset, string question, string? currentSpecJson)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("你是医院数据分析助手。根据用户问题和数据集字段，输出一个图表定义 JSON。");
        sb.AppendLine();
        sb.AppendLine("数据集可用字段：");
        sb.AppendLine(BuildFieldCatalog(dataset));
        sb.AppendLine("输出 JSON 格式（只输出 JSON，不要多余文字）：");
        sb.AppendLine("""{"title":"图表标题","dimensions":[{"field":"字段名","alias":"显示名","granularity":"month"}],"seriesDimension":{"field":"字段名"},"measures":[{"field":"字段名","alias":"显示名","agg":"sum"}],"filters":[{"field":"字段名","operator":"=","value":"值"}]}""");
        sb.AppendLine("规则：");
        sb.AppendLine("1. field 只能是上面列出的字段名（原样，不要翻译）；");
        sb.AppendLine("2. agg 只能是 sum/count/count_distinct/avg/max/min；数值字段用 sum，编号/单号类用 count_distinct；");
        sb.AppendLine("3. 金额类问题先 SUM 金额字段；人次/单量类问题对单号字段 count_distinct；");
        sb.AppendLine("4. 时间字段做趋势时给 granularity（月用 month，日用 day）；");
        sb.AppendLine("5. 不要编造字段；需要条件时用 filters（operator 只能 = != > < >= <= like in between）。");
        if (!string.IsNullOrWhiteSpace(currentSpecJson))
        {
            sb.AppendLine("当前图表定义（用户会让你在此基础上调整，例如\"按周看\"\"只看内科\"\"再加一个度量\"）：");
            sb.AppendLine(currentSpecJson);
            sb.AppendLine("按指令修改后输出完整的图表定义 JSON。");
        }
        sb.AppendLine();
        sb.AppendLine($"用户问题：{question}");
        return sb.ToString();
    }

    internal string BuildPanelPrompt(Dataset dataset, string question, string? title)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("你是医院数据分析助手。围绕用户想要的分析主题，从不同角度设计 2-4 个图表，输出 JSON。");
        sb.AppendLine();
        sb.AppendLine("数据集可用字段：");
        sb.AppendLine(BuildFieldCatalog(dataset));
        sb.AppendLine("输出 JSON 格式（只输出 JSON）：");
        sb.AppendLine("""{"charts":[{"title":"图表标题","spec":{"title":"图表标题","dimensions":[{"field":"字段名","alias":"显示名","granularity":"month"}],"measures":[{"field":"字段名","alias":"显示名","agg":"sum"}]}}]}""");
        sb.AppendLine("规则：字段只能用列出的字段名；角度要互补（例如 构成占比、趋势、Top 排名、科室对比）；2-4 个图表。");
        sb.AppendLine();
        sb.AppendLine($"分析主题：{question}");
        if (!string.IsNullOrWhiteSpace(title)) sb.AppendLine($"面板名称：{title}");
        return sb.ToString();
    }

    private async Task<string?> CallLlmAsync(string prompt, CancellationToken ct)
    {
        try
        {
            var response = await _llmService.ChatAsync(new List<LlmMessage> { LlmMessage.System(prompt) }, new LlmOptions
            {
                Temperature = 0.2,
                MaxTokens = 2048,
                BusinessType = AiBusinessType.Bi
            });
            return string.IsNullOrWhiteSpace(response.Content) ? null : response.Content;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "数据集智能问数调用 LLM 失败");
            return null;
        }
    }

    /// <summary>从 LLM 回复里提取 JSON（```json 块或首个 {...}）</summary>
    internal static string ExtractJson(string text)
    {
        var fence = Regex.Match(text, "```(?:json)?\\s*([\\s\\S]*?)```");
        if (fence.Success) return fence.Groups[1].Value.Trim();
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        return start >= 0 && end > start ? text[start..(end + 1)] : text.Trim();
    }

    internal static ChartSpecV2 ParseSpec(string llmText, out List<string> warnings)
    {
        warnings = new List<string>();
        try
        {
            // 定义里的字段类型不对（如小数位写成非数字）时给出具体原因，不笼统报"没有可用配置"
            if (!ChartSpecV2Parser.TryParse(ExtractJson(llmText), out var spec, out var parseError))
            {
                warnings.Add($"AI 返回的定义无法使用：{parseError}");
                return spec;
            }
            if (spec.Dimensions.Count == 0 && spec.Measures.Count == 0 && spec.Filters.Count == 0)
                warnings.Add("AI 返回的定义里没有可用配置");
            return spec;
        }
        catch
        {
            warnings.Add("AI 返回的定义不是合法 JSON");
            return new ChartSpecV2();
        }
    }

    /// <summary>把 AI 生成的 spec 修到白名单内：非法字段剔除并记录说明</summary>
    internal static void SanitizeSpec(ChartSpecV2 spec, HashSet<string> allowedFields, List<string> warnings)
    {
        var before = spec.Dimensions.Count;
        spec.Dimensions = spec.Dimensions.Where(d => IsAllowed(d.Field, allowedFields)).ToList();
        if (spec.Dimensions.Count < before) warnings.Add($"AI 引用了数据集里没有的字段作维度，已剔除（剩 {spec.Dimensions.Count} 个维度）");
        if (spec.SeriesDimension != null && !IsAllowed(spec.SeriesDimension.Field, allowedFields)) spec.SeriesDimension = null;
        var measuresBefore = spec.Measures.Count;
        spec.Measures = spec.Measures.Where(m => m.Agg == "formula" || string.IsNullOrWhiteSpace(m.Field) || IsAllowed(m.Field, allowedFields)).ToList();
        if (spec.Measures.Count < measuresBefore) warnings.Add($"AI 引用了数据集里没有的字段作度量，已剔除（剩 {spec.Measures.Count} 个度量）");
        spec.Filters = spec.Filters.Where(f => IsAllowed(f.Field, allowedFields)).ToList();
        foreach (var d in spec.Dimensions.Where(d => string.IsNullOrWhiteSpace(d.Alias))) d.Alias = d.Field;
    }

    private static bool IsAllowed(string? field, HashSet<string> allowedFields)
        => !string.IsNullOrWhiteSpace(field) && allowedFields.Contains(field.Trim());

    private async Task<ChartQueryResult?> ExecuteAsync(Dataset dataset, ChartSpecV2 spec, long? userId, CancellationToken ct)
    {
        try
        {
            var datasource = dataset.Datasource!;
            var calcBase = DatasetCalcFields.Prepare(dataset, datasource.Type);
            var allowedFields = BuildAllowed(dataset);
            foreach (var name in calcBase.Names) allowedFields.Add(name);
            var plan = ChartQueryEngine.BuildPlan(spec, calcBase.Sql, datasource.Type, new List<ChartFilterSpec>(), allowedFields,
                userId: userId, datasourceId: dataset.Id);
            // 取数走统一的入口：开了 TOP N 时「其他」行也会带上（以前这里漏了，AI 配出来的图没有「其他」）。
            // 传给网关的是数据源的编号：网关按它检查「数据源存在且启用」，传数据集编号会对不上
            var rowSet = await ChartRowLoader.LoadAsync(plan, 2000, async (sql, parameters, step, maxRows) =>
                await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
                {
                    Sql = sql,
                    Parameters = parameters,
                    MaxRows = maxRows,
                    DatasourceType = datasource.Type,
                    ConnString = datasource.ConnString,
                    DatasourceId = datasource.Id,
                    Purpose = step switch
                    {
                        ChartQueryStep.TopCategories => "AiDatasetChatTop",
                        ChartQueryStep.Other => "AiDatasetChatOther",
                        _ => "AiDatasetChat"
                    },
                    UserId = userId
                }, ct));
            var result2 = ChartQueryEngine.Reshape(spec, datasource.Type, rowSet.Rows, null, null, null);
            return new ChartQueryResult
            {
                Categories = result2.Categories,
                Series = result2.Series.Select(s => new SeriesData { Name = s.Name, Data = s.Data }).ToList(),
                RawData = result2.RawData,
                Truncated = rowSet.Truncated || result2.Truncated,
                Skipped = plan.Skipped.Count > 0 ? plan.Skipped : null,
                ParamMap = ChartParamRoleMap.Build(dataset)
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "数据集智能问数执行失败");
            return null;
        }
    }

    private static ChartRecommendation ChartRecommenderOf(List<Dictionary<string, object?>> rows, ChartSpecV2 spec)
        => new ChartRecommender().Recommend(rows, spec.Dimensions.Select(d => d.Field).ToList(), spec.Measures.Select(m => m.Field).ToList());

    private static string GuessType(ChartSpecV2 spec, ChartRecommendation recommendation)
    {
        var t = recommendation.ChartType;
        if (t == "indicator") return "kpi";
        return spec.Dimensions.Count > 0 && !string.IsNullOrWhiteSpace(spec.Dimensions[0].Granularity) ? "line" : (t == "pie" || t == "bar" || t == "line" || t == "table" ? t : "bar");
    }
}

/// <summary>数据集智能问数请求（阶段9）</summary>
public class DatasetChatRequest
{
    public long DatasetId { get; set; }
    public string Question { get; set; } = string.Empty;

    /// <summary>当前图表定义：传入即为"自然语言改图"轮次</summary>
    public string? CurrentSpecJson { get; set; }
}

/// <summary>数据集智能问数结果</summary>
public class AiDatasetChatResult
{
    /// <summary>AI 生成的图表定义 v2（可直接保存为图表或在设计器里继续调整）</summary>
    public string SpecJson { get; set; } = string.Empty;
    public ChartQueryResult? Result { get; set; }

    /// <summary>按查询结果推荐的图表类型（ChartRecommender）</summary>
    public ChartRecommendation? Recommendation { get; set; }

    /// <summary>解析/修正说明</summary>
    public List<string>? Notes { get; set; }
}

/// <summary>一句话生成分析面板请求（阶段9）</summary>
public class DatasetPanelRequest
{
    public long DatasetId { get; set; }
    public string Question { get; set; } = string.Empty;
    public string? Title { get; set; }
}

/// <summary>一句话生成分析面板结果</summary>
public class AiDatasetPanelResult
{
    public long PanelId { get; set; }
    public string PanelName { get; set; } = string.Empty;
    public List<long> ChartIds { get; set; } = new();
}
