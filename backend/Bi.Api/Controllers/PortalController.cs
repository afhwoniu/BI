using Bi.Api.Models;
using Bi.Application.Charts;
using Bi.Application.Services;
using Bi.Application.Sql;
using Bi.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using System.Security.Claims;
using System.Text.Json;
using Bi.Api.Auth;
using Bi.Application.Permissions;
using Bi.Application.Portal;

namespace Bi.Api.Controllers;

/// <summary>
/// 门户访问控制器（公开访问发布内容）
/// </summary>
[ApiController]
[Route("api/v1/portal")]
public class PortalController : ControllerBase
{
    private readonly BiDbContext _db;
    private readonly IBusinessSqlGateway _sqlGateway;
    private readonly IDataPermissionService _dataPermission;
    private readonly Bi.Application.Charts.ChartParamResolver _chartParamResolver;
    private readonly Bi.Application.Params.ParamOptionsResolver _optionsResolver;

    public PortalController(BiDbContext db, IBusinessSqlGateway sqlGateway, IDataPermissionService dataPermission,
        Bi.Application.Charts.ChartParamResolver chartParamResolver, Bi.Application.Params.ParamOptionsResolver optionsResolver)
    {
        _db = db;
        _sqlGateway = sqlGateway;
        _dataPermission = dataPermission;
        _chartParamResolver = chartParamResolver;
        _optionsResolver = optionsResolver;
    }

    /// <summary>
    /// 获取公开菜单树（仅公开已启用的发布项与外部链接，自动保留其父级目录并裁剪空目录）
    /// </summary>
    [HttpGet("menus")]
    public async Task<IActionResult> GetPublicMenus()
    {
        var allMenus = await _db.Menus
            .Include(m => m.Publish)
            .Where(m => m.IsVisible)
            .OrderBy(m => m.SortOrder)
            .ToListAsync();

        // 停用、已过期、指向对象已被删除的发布不出现（以前过期的还挂在菜单上）
        var validPublishIds = await ValidPublishIdsAsync(allMenus);

        var keepIds = new HashSet<long>();
        foreach (var m in allMenus)
        {
            if (m.PublishId != null && !validPublishIds.Contains(m.PublishId.Value)) continue;
            if (IsPublicAccessibleLeaf(m))
                keepIds.Add(m.Id);
        }

        IncludeAncestors(allMenus, keepIds);
        var validMenus = allMenus.Where(m => keepIds.Contains(m.Id)).ToList();
        var tree = BuildTree(validMenus, 0);
        return Ok(new { code = 0, message = "success", data = tree });
    }

    /// <summary>
    /// 获取当前登录用户可访问的门户菜单树：公开项 ∪ 当前用户角色授权项（保留父级目录）。
    /// 避免登录用户反而丢失公开菜单，也避免只勾选子菜单时父级目录缺失导致菜单不显示。
    /// </summary>
    [HasPermission(PermissionCodes.PortalView)]
    [HttpGet("user-menus")]
    [Authorize]
    public async Task<IActionResult> GetUserMenus()
    {
        var userId = CurrentUser.Id(HttpContext) ?? 0;

        var roleIds = (await _db.UserRoles
            .Where(ur => ur.UserId == userId)
            .Select(ur => ur.RoleId)
            .ToListAsync()).ToHashSet();

        var roleMenuIds = roleIds.Count == 0
            ? new HashSet<long>()
            : (await _db.RoleMenus
                .Where(rm => roleIds.Contains(rm.RoleId))
                .Select(rm => rm.MenuId)
                .Distinct()
                .ToListAsync()).ToHashSet();

        var allMenus = await _db.Menus
            .Include(m => m.Publish)
            .Where(m => m.IsVisible)
            .OrderBy(m => m.SortOrder)
            .ToListAsync();

        // 停用、已过期、指向对象已被删除的发布不出现（与公开菜单同一套有效性判断）
        var validPublishIds = await ValidPublishIdsAsync(allMenus);

        var keepIds = new HashSet<long>();
        foreach (var m in allMenus)
        {
            if (m.PublishId != null && !validPublishIds.Contains(m.PublishId.Value)) continue;
            if (IsPublicAccessibleLeaf(m))
            {
                keepIds.Add(m.Id);
                continue;
            }
            if (!roleMenuIds.Contains(m.Id)) continue;
            if (CanUserAccessMenuPublish(m, userId, roleIds))
                keepIds.Add(m.Id);
        }

        IncludeAncestors(allMenus, keepIds);
        var validMenus = allMenus.Where(m => keepIds.Contains(m.Id)).ToList();
        var tree = BuildTree(validMenus, 0);
        return Ok(new { code = 0, message = "success", data = tree });
    }

    private static bool IsPublicAccessibleLeaf(Bi.Domain.Entities.SysMenu m)
    {
        if (m.PublishId != null)
            return m.Publish != null && m.Publish.IsEnabled && m.Publish.AccessScope == "public";
        return string.Equals(m.MenuType, "link", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(m.LinkUrl);
    }

    private static bool CanUserAccessMenuPublish(Bi.Domain.Entities.SysMenu m, long userId, HashSet<long> roleIds)
    {
        if (m.PublishId == null)
            return !string.Equals(m.MenuType, "folder", StringComparison.OrdinalIgnoreCase);
        if (m.Publish == null || !m.Publish.IsEnabled)
            return false;
        var scope = m.Publish.AccessScope ?? "private";
        if (scope == "public") return true;
        if (scope == "private") return m.Publish.PublishedBy == userId;
        if (scope == "role")
        {
            var allowed = ParseAllowedRoles(m.Publish.AllowedRoles);
            return allowed.Any(roleIds.Contains);
        }
        return false;
    }

    private static void IncludeAncestors(List<Bi.Domain.Entities.SysMenu> allMenus, HashSet<long> keepIds)
    {
        var byId = allMenus.ToDictionary(m => m.Id);
        foreach (var id in keepIds.ToList())
        {
            var cur = byId.GetValueOrDefault(id);
            var guard = 0;
            while (cur != null && cur.ParentId > 0 && guard++ < 32)
            {
                if (!byId.TryGetValue(cur.ParentId, out var parent)) break;
                keepIds.Add(parent.Id);
                cur = parent;
            }
        }
    }

    /// <summary>
    /// 菜单挂的发布里，哪些还有效：启用、没过期、指向的面板/报表/图表还在。
    /// 不在集合里的（停用 / 过期 / 对象已删除）不出现在门户菜单里，菜单管理页会单独标出来。
    /// </summary>
    private async Task<HashSet<long>> ValidPublishIdsAsync(List<Bi.Domain.Entities.SysMenu> allMenus)
    {
        var publishes = allMenus.Where(m => m.Publish != null).Select(m => m.Publish!).ToList();
        var existing = await PublishChecks.ExistingObjectPublishIdsAsync(_db, publishes);
        return publishes
            .Where(p => p.IsEnabled && !PublishChecks.IsExpired(p) && existing.Contains(p.Id))
            .Select(p => p.Id)
            .ToHashSet();
    }

    /// <summary>
    /// 门户设置（匿名可读，都是展示用的）：名称、图标、首页菜单。
    /// 存在系统配置表，菜单管理页右上角「门户设置」写入；没配置时给默认值。
    /// </summary>
    [HttpGet("settings")]
    public async Task<IActionResult> GetSettings()
    {
        var keys = new[] { Bi.Api.Controllers.PortalSettings.NameKey, Bi.Api.Controllers.PortalSettings.LogoKey, Bi.Api.Controllers.PortalSettings.HomeMenuKey, Bi.Api.Controllers.PortalSettings.ParamsKey };
        var configs = await _db.SysConfigs.AsNoTracking()
            .Where(c => keys.Contains(c.ConfigKey))
            .ToDictionaryAsync(c => c.ConfigKey, c => c.ConfigValue);

        long? homeMenuId = long.TryParse(configs.GetValueOrDefault(Bi.Api.Controllers.PortalSettings.HomeMenuKey), out var home) && home > 0 ? home : null;
        return Ok(new
        {
            code = 0,
            message = "success",
            data = new
            {
                Name = configs.GetValueOrDefault(Bi.Api.Controllers.PortalSettings.NameKey),
                Logo = configs.GetValueOrDefault(Bi.Api.Controllers.PortalSettings.LogoKey),
                HomeMenuId = homeMenuId,
                // 门户筛选组（参数中心）：筛选栏显示哪些参数
                ParamCodes = ParseParamCodes(configs.GetValueOrDefault(Bi.Api.Controllers.PortalSettings.ParamsKey)),
                DefaultName = Bi.Api.Controllers.PortalSettings.DefaultName
            }
        });
    }

    /// <summary>
    /// 门户筛选栏用的参数定义（匿名可读）：启用参数的编码、名称、控件、默认值、值域来源。
    /// 选项值经 /portal/params/options 单独取（要发布令牌；数据集来源还要求"允许公开取值"）。
    /// </summary>
    [HttpGet("params")]
    public async Task<IActionResult> GetPortalParams()
    {
        var defs = await _db.ParamDefs.AsNoTracking()
            .Where(p => p.IsEnabled)
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Id)
            .ToListAsync();
        var data = defs.Select(d => new
        {
            d.Id, d.Code, d.Name, d.Role, d.ControlType,
            Required = d.IsRequired,
            Multi = d.IsMulti,
            d.DefaultSource, d.DefaultValue,
            IsEnabled = d.IsEnabled,
            Options = Bi.Application.Params.ParamOptionsConfig.Parse(d.OptionsConfig)
        });
        return Ok(new { code = 0, message = "success", data });
    }

    /// <summary>
    /// 匿名页面的参数取值：?token=发布令牌 &code=参数编码，父参数取值用 ?f.编码=值1,值2。
    /// 门户筛选栏、匿名打开的大屏/报表里自带的筛选控件都走这里。
    /// 令牌必须是有效发布（有访问密码的还要密码正确）；参数要在门户筛选组里（门户设置或可见菜单配过），
    /// 或者这个令牌发布的内容（面板/报表的筛选器）确实在用；
    /// 数据集来源的值域还要求该数据集开了"允许公开取值"——不然匿名访客能借下拉把取值拉一遍。
    /// </summary>
    [HttpGet("params/options")]
    public async Task<IActionResult> GetPortalParamOptions([FromQuery] string? token, [FromQuery] string? code,
        [FromHeader(Name = "X-Access-Password")] string? headerPassword, [FromQuery] string? password = null)
    {
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(code))
            return Ok(new { code = -1, message = "缺少发布令牌或参数编码", data = (object?)null });

        var publish = await _db.Publishes.FirstOrDefaultAsync(p => p.AccessToken == token);
        if (publish == null || !publish.IsEnabled)
            return Ok(new { code = -1, message = "内容不存在或链接已失效", data = (object?)null });
        if (publish.ExpireAt.HasValue && publish.ExpireAt < DateTime.UtcNow)
            return Ok(new { code = -1, message = "该链接已过期", data = (object?)null });
        // 设了访问密码的：取值也要密码正确（与查看/取数同一套校验），不让密码门被下拉绕过去
        var denied = await CheckAccessAsync(publish, password ?? headerPassword);
        if (denied != null)
            return Ok(new { code = -1, message = denied.Message, data = (object?)null });

        // 参数要在门户筛选组里：门户设置配过，或当前可见的门户菜单（含上级目录）配过
        var def = await _db.ParamDefs.AsNoTracking().FirstOrDefaultAsync(p => p.Code == code && p.IsEnabled);
        if (def == null)
            return Ok(new { code = -1, message = "参数不存在或已停用", data = (object?)null });
        // …或者这个令牌发布的内容（面板/报表的筛选器）确实在用：单独发布的大屏、报表链接不经过门户菜单，
        // 匿名页面上也得能取到自己筛选器的选项
        if (!await IsParamInPortalAsync(code) && !await IsParamUsedByPublishAsync(publish, code))
            return Ok(new { code = -1, message = "该参数不在门户筛选组里，这个发布内容也没有用到它", data = (object?)null });

        try
        {
            var parentValues = CollectParentValues();
            var options = await _optionsResolver.ResolveAsync(def, parentValues, userId: null,
                requirePublicOptions: true, ct: HttpContext.RequestAborted);
            return Ok(new { code = 0, message = "success", data = options });
        }
        catch (Bi.Application.Params.ParamOptionsException ex)
        {
            return Ok(new { code = -1, message = ex.Message, data = (object?)null });
        }
        catch (BusinessSqlRejectException ex)
        {
            return Ok(new { code = -1, message = ex.Message, data = (object?)null });
        }
        catch (Exception ex)
        {
            return Ok(new { code = -1, message = $"取值失败: {ex.Message}", data = (object?)null });
        }
    }

    /// <summary>参数是否在门户筛选组里：门户设置配过，或任何可见菜单（含上级目录）配过</summary>
    private async Task<bool> IsParamInPortalAsync(string code)
    {
        var paramsJson = await _db.SysConfigs.AsNoTracking()
            .Where(c => c.ConfigKey == Bi.Api.Controllers.PortalSettings.ParamsKey)
            .Select(c => c.ConfigValue)
            .FirstOrDefaultAsync();
        if (ParseParamCodes(paramsJson).Contains(code, StringComparer.OrdinalIgnoreCase)) return true;

        var menuCodes = await _db.Menus.AsNoTracking()
            .Where(m => m.IsVisible && m.ParamCodes != null)
            .Select(m => m.ParamCodes)
            .ToListAsync();
        return menuCodes.Any(json => ParseParamCodes(json).Contains(code, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 参数是否被这个发布内容用到：面板/报表自己的筛选器引用了它；报表里引用的面板，面板的筛选器也算。
    /// 图表类发布没有筛选器，一律不算。
    /// </summary>
    private async Task<bool> IsParamUsedByPublishAsync(Bi.Domain.Entities.BiPublish publish, string code)
    {
        switch (publish.ObjectType)
        {
            case "panel":
            {
                var config = await _db.Panels.AsNoTracking()
                    .Where(p => p.Id == publish.ObjectId)
                    .Select(p => p.ConfigJson)
                    .FirstOrDefaultAsync();
                return Bi.Application.Params.ParamFilterRef.ReferencesParam(config, code);
            }
            case "report":
            {
                var config = await _db.Reports.AsNoTracking()
                    .Where(r => r.Id == publish.ObjectId)
                    .Select(r => r.ConfigJson)
                    .FirstOrDefaultAsync();
                if (Bi.Application.Params.ParamFilterRef.ReferencesParam(config, code)) return true;
                var panelIds = await _db.ReportItems.AsNoTracking()
                    .Where(i => i.Page!.ReportId == publish.ObjectId && i.PanelId != null)
                    .Select(i => i.PanelId!.Value)
                    .Distinct()
                    .ToListAsync();
                if (panelIds.Count == 0) return false;
                var panelConfigs = await _db.Panels.AsNoTracking()
                    .Where(p => panelIds.Contains(p.Id))
                    .Select(p => p.ConfigJson)
                    .ToListAsync();
                return panelConfigs.Any(c => Bi.Application.Params.ParamFilterRef.ReferencesParam(c, code));
            }
            default:
                return false;
        }
    }

    /// <summary>查询串里 f.开头的键收集成父参数取值（值按逗号拆）</summary>
    private Dictionary<string, List<string>> CollectParentValues()
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, values) in Request.Query)
        {
            if (!key.StartsWith("f.", StringComparison.Ordinal)) continue;
            var paramCode = key[2..];
            if (paramCode.Length == 0) continue;
            var vals = values
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .SelectMany(v => v.Split(','))
                .Select(v => v.Trim())
                .Where(v => v.Length > 0)
                .ToList();
            if (vals.Count > 0) result[paramCode] = vals;
        }
        return result;
    }

    /// <summary>解析 JSON 数组字符串为编码列表；坏格式返回空列表</summary>
    private static List<string> ParseParamCodes(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new List<string>();
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
        }
        catch
        {
            return new List<string>();
        }
    }

    /// <summary>
    /// 通过Token访问发布内容。
    /// 访问范围校验：public 匿名可访问；private 仅发布者本人（登录）；role 需登录且角色在 AllowedRoles 内。
    /// 访问密码优先取请求头 X-Access-Password（不进 URL，避免留在访问日志和浏览器历史里），兼容旧的查询参数写法。
    /// </summary>
    [HttpGet("view/{token}")]
    public async Task<IActionResult> ViewByToken(string token, [FromQuery] string? password = null,
        [FromHeader(Name = "X-Access-Password")] string? headerPassword = null)
    {
        password ??= headerPassword;
        var publish = await _db.Publishes.FirstOrDefaultAsync(p => p.AccessToken == token);
        if (publish == null)
            return NotFound(new { code = 404, message = "内容不存在或链接已失效" });

        if (!publish.IsEnabled)
            return BadRequest(new { code = 400, message = "该内容已被禁用" });

        if (publish.ExpireAt.HasValue && publish.ExpireAt < DateTime.UtcNow)
            return BadRequest(new { code = 400, message = "该链接已过期" });

        if (await CheckAccessAsync(publish, password) is { } viewDenied) return ToActionResult(viewDenied);

        // 更新访问统计
        publish.ViewCount++;
        publish.LastViewedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        // 根据对象类型返回不同内容
        object? content = null;
        switch (publish.ObjectType)
        {
            case "report":
                content = await GetReportContent(publish.ObjectId);
                break;
            case "panel":
                content = await GetPanelContent(publish.ObjectId);
                break;
            case "chart":
                content = await GetChartContent(publish.ObjectId);
                break;
        }

        return Ok(new { code = 0, message = "success", data = new
        {
            publish.Id, publish.Title, publish.ObjectType, publish.ObjectId,
            Content = content
        }});
    }

    /// <summary>访问被拒绝的原因</summary>
    private sealed record AccessDenial(int Code, string Message, bool NeedPassword = false);

    /// <summary>
    /// 访问范围校验（查看与取数共用）：public 匿名可访问；private 仅发布者本人（登录）；role 需登录且角色在 AllowedRoles 内；
    /// 设了访问密码的还要密码正确。通过返回 null。
    /// </summary>
    private async Task<AccessDenial?> CheckAccessAsync(Bi.Domain.Entities.BiPublish publish, string? password)
    {
        var scope = publish.AccessScope ?? "private";
        if (scope != "public")
        {
            if (User.Identity?.IsAuthenticated != true)
                return new AccessDenial(401, "该内容需要登录后访问");

            var userId = CurrentUser.Id(HttpContext);
            if (scope == "private")
            {
                if (publish.PublishedBy != userId)
                    return new AccessDenial(403, "该内容为私有，仅发布者可访问");
            }
            else if (scope == "role")
            {
                var allowedRoles = ParseAllowedRoles(publish.AllowedRoles);
                if (allowedRoles.Count == 0)
                    return new AccessDenial(403, "您没有权限访问该内容");
                var uid = userId ?? 0;
                var userRoleIds = await _db.UserRoles.Where(ur => ur.UserId == uid).Select(ur => ur.RoleId).ToListAsync();
                if (!allowedRoles.Any(id => userRoleIds.Contains(id)))
                    return new AccessDenial(403, "您没有权限访问该内容");
            }
        }

        if (!string.IsNullOrEmpty(publish.AccessPassword) && publish.AccessPassword != password)
            return new AccessDenial(401, "访问密码错误", NeedPassword: true);
        return null;
    }

    /// <summary>查看接口：按 HTTP 状态码返回，门户页面据此提示登录 / 输入访问密码</summary>
    private IActionResult ToActionResult(AccessDenial denial) => denial.Code switch
    {
        401 => Unauthorized(new { code = 401, message = denial.Message, needPassword = denial.NeedPassword }),
        403 => StatusCode(403, new { code = 403, message = denial.Message }),
        _ => BadRequest(new { code = denial.Code, message = denial.Message }),
    };

    private async Task<object?> GetReportContent(long reportId)
    {
        // 与登录态的 /reports/{id}/render 同一份数据：图表的类型与定义、面板引用的整个面板、清洗过的文本
        var render = await new ReportService(_db, NullLogger<ReportService>.Instance).GetRenderDataAsync(reportId);
        if (render == null) return null;

        var order = 0;
        return new
        {
            render.Id, render.Name, render.ReportType, render.CoverImage, render.ConfigJson,
            Pages = render.Pages.Select(p => new
            {
                p.Id, p.Title, SortOrder = order++, p.ConfigJson, p.Items
            })
        };
    }

    private async Task<object?> GetPanelContent(long panelId)
    {
        var panel = await _db.Panels
            .Include(p => p.Items)
            .ThenInclude(i => i.Chart)
            .FirstOrDefaultAsync(p => p.Id == panelId);

        if (panel == null) return null;

        return new
        {
            panel.Id, panel.Name, panel.PanelType,
            // 引用式参数（参数中心）：filterRoles 里的引用补全成完整定义（匿名访客拿到的和登录侧一致）
            ConfigJson = await Bi.Application.Params.ParamFilterRef.ExpandAsync(_db, panel.ConfigJson),
            Items = panel.Items.OrderBy(i => i.SortOrder).Select(i => new
            {
                i.Id, i.ChartId, i.LayoutJson, i.ScreenLayoutJson, i.MobileLayoutJson, i.ConfigJson,
                ChartName = i.Chart?.Name,
                ChartType = i.Chart?.ChartType
            })
        };
    }

    private async Task<object?> GetChartContent(long chartId)
    {
        var chart = await _db.Charts.FindAsync(chartId);
        if (chart == null) return null;

        return new { chart.Id, chart.Name, chart.ChartType, chart.ConfigJson };
    }

    /// <summary>
    /// 门户匿名取数通道：token 即授权。
    /// 仅允许查询该发布对象内的图表（panel 的子项 / chart 本身），经统一 SQL 网关执行（校验/限行/审计）。
    /// </summary>
    [HttpPost("query/{token}")]
    public async Task<IActionResult> QueryByToken(string token, [FromBody] PortalQueryDto dto)
    {
        if (dto?.ChartId is not long chartId)
            return BadRequest(new { code = 400, message = "缺少图表ID" });

        var publish = await _db.Publishes.FirstOrDefaultAsync(p => p.AccessToken == token);
        if (publish == null || !publish.IsEnabled)
            return NotFound(new { code = 404, message = "内容不存在或链接已失效" });
        if (publish.ExpireAt.HasValue && publish.ExpireAt < DateTime.UtcNow)
            return BadRequest(new { code = 400, message = "该链接已过期" });

        // 与查看接口同一套范围校验（此前取数接口只认 token，私有/角色范围和访问密码都能被绕过）
        var denied = await CheckAccessAsync(publish, dto.Password);
        if (denied != null)
        {
            // 取数接口返回 200 + 业务码，由门户页面自行提示（返回 401 会被前端当成"登录过期"而跳到登录页）
            return Ok(new { code = -1, message = denied.Message, needPassword = denied.NeedPassword, data = (object?)null });
        }

        // 校验该图表确实属于此发布对象
        var belongs = publish.ObjectType switch
        {
            "chart" => publish.ObjectId == chartId,
            "panel" => await _db.PanelItems.AnyAsync(i => i.PanelId == publish.ObjectId && i.ChartId == chartId),
            "report" => await _db.ReportItems.AnyAsync(i => i.Page!.ReportId == publish.ObjectId && i.ChartId == chartId)
                // 报表里的面板引用：被引用面板的子项图表也属于这份报表
                || await _db.ReportItems.AnyAsync(ri => ri.Page!.ReportId == publish.ObjectId && ri.PanelId != null
                    && _db.PanelItems.Any(pi => pi.PanelId == ri.PanelId && pi.ChartId == chartId)),
            _ => false
        };
        if (!belongs)
            return BadRequest(new { code = 400, message = "该图表不属于此发布内容" });

        var chart = await _db.Charts
            .Include(c => c.Dataset).ThenInclude(d => d!.Datasource)
            .Include(c => c.Dataset).ThenInclude(d => d!.Fields)
            .FirstOrDefaultAsync(c => c.Id == chartId);
        if (chart?.Dataset?.Datasource == null)
            return NotFound(new { code = 404, message = "图表或关联数据无效" });

        try
        {
            var spec = ChartSpecV2Parser.Parse(chart.ConfigJson);
            var allowedFields = BuildChartAllowedFields(chart.Dataset.Fields);
            var calcBase = Bi.Application.Charts.DatasetCalcFields.Prepare(chart.Dataset, chart.Dataset.Datasource.Type);
            var datasetSql = calcBase.Sql;
            foreach (var name in calcBase.Names) allowedFields.Add(name);
            var external = dto.Filters?
                .Select(f => new ChartFilterSpec { Field = f.Field, Operator = f.Operator, Value = f.Value })
                .ToList() ?? new List<ChartFilterSpec>();

            // 行级数据权限：需要登录的发布（私有/角色范围）按当前账号的数据范围过滤；公开分享不做行过滤，匿名访问不限制
            var portalUserId = CurrentUser.Id(HttpContext);
            var rowFiltered = (publish.AccessScope ?? "private") != "public";
            RowPermissionDecision? rowDecision = null;
            List<Bi.Application.Permissions.DataPermissionFilter> portalUserFilters = new();
            if (rowFiltered)
            {
                portalUserFilters = await _dataPermission.GetUserFiltersAsync(portalUserId, HttpContext.RequestAborted);
                rowDecision = ChartRowPermission.Apply(portalUserFilters, chart.Dataset, external);
                if (rowDecision.Denied)
                    return Ok(new { code = -1, message = rowDecision.Reason, data = (object?)null });
            }

            // 参数（阶段5 参数统一）：门户/大屏的 URL 参数与登录侧同一套解析；公开分享没有数据范围限制
            var paramOutcome = await _chartParamResolver.ResolveAsync(
                dto.Params?.Select(p => p.ToInput()).ToList(), chart.Dataset, portalUserFilters, portalUserId, HttpContext.RequestAborted);
            if (paramOutcome.Error != null)
                return Ok(new { code = -1, message = paramOutcome.Error, data = (object?)null });
            external.AddRange(paramOutcome.Filters);
            if (paramOutcome.HasPending)
                return Ok(new { code = 0, message = "success", data = new ChartQueryResult { PendingParams = paramOutcome.Pending, SpecJson = ChartSpecV2Parser.Serialize(spec) } });

            var plan = ChartQueryEngine.BuildPlan(spec, datasetSql, chart.Dataset.Datasource.Type,
                external, allowedFields, userId: portalUserId, chartId: chartId, datasourceId: chart.Dataset.Datasource.Id,
                chartType: chart.ChartType);

            // 与图表查询同一道兜底：行级约束必须真的进了这次的查询计划
            if (rowDecision != null && !ChartRowPermission.IsEnforced(plan, rowDecision))
                return Ok(new { code = -1, message = "行级数据权限未能生效，已拒绝查询。请联系管理员检查数据集的机构/科室字段设置。", data = (object?)null });

            // 取数走统一的入口：主查询、「其他」、带系列的 TOP N 的前 N 个类别
            var datasource = chart.Dataset.Datasource;
            var rowSet = await ChartRowLoader.LoadAsync(plan, 5000, async (sql, parameters, step, maxRows) =>
                await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
                {
                    Sql = sql,
                    Parameters = parameters,
                    MaxRows = maxRows,
                    DatasourceType = datasource.Type,
                    ConnString = datasource.ConnString,
                    DatasourceId = datasource.Id,
                    ChartId = chartId,
                    Purpose = step switch
                    {
                        ChartQueryStep.TopCategories => "PortalQueryTop",
                        ChartQueryStep.Other => "PortalQueryOther",
                        _ => "PortalQuery"
                    },
                    UserId = portalUserId
                }));
            var rows = rowSet.Rows;

            // KPI 条件聚合与趋势同环比：和工作台的图表查询同一套。以前门户取数不算这些，
            // 同一张图挂到门户或大屏上，KPI 卡片的同比/环比箭头、趋势图的对比线就没了
            KpiCompareResult? kpi = null;
            if (plan.KpiCompareSql != null)
            {
                var kr = await ChartExec(datasource, chartId, portalUserId, "PortalQueryKpi")(plan.KpiCompareSql, plan.KpiCompareParameters, ChartQueryStep.Main, 10);
                kpi = ChartQueryEngine.ParseKpiRow(kr.Rows);
            }
            var (yoyRows, momRows) = await LoadCompareRowsAsync(spec, plan, rowSet, datasource, chartId, portalUserId);

            var result2 = ChartQueryEngine.Reshape(spec, datasource.Type, rows, null, yoyRows, momRows);
            var resp = new ChartQueryResult
            {
                Categories = result2.Categories,
                Series = result2.Series.Select(s => new SeriesData { Name = s.Name, Data = s.Data }).ToList(),
                RawData = result2.RawData,
                YoySeries = result2.YoySeries?.Select(s => new SeriesData { Name = s.Name, Data = s.Data }).ToList(),
                MomSeries = result2.MomSeries?.Select(s => new SeriesData { Name = s.Name, Data = s.Data }).ToList(),
                Kpi = kpi,
                SpecJson = ChartSpecV2Parser.Serialize(spec),
                Truncated = result2.Truncated,
                // 被忽略的参数带回门户：卡片上标"未按 X 筛选"（匿名访客也能看见没生效）
                IgnoredParams = paramOutcome.Hints.Count > 0 ? paramOutcome.Hints : null
            };

            // 表格类型：与登录侧查询同一套表格模型（多维行、小计/合计、交叉表）；补充查询沿用上面的筛选与行级约束
            if (ChartQueryEngine.IsTableType(chart.ChartType))
                resp.Table = await ChartTableRunner.BuildAsync(spec, plan, rows, async (sql, parameters) =>
                    (await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
                    {
                        Sql = sql,
                        Parameters = parameters,
                        MaxRows = 5000,
                        DatasourceType = chart.Dataset.Datasource.Type,
                        ConnString = chart.Dataset.Datasource.ConnString,
                        DatasourceId = chart.Dataset.Datasource.Id,
                        ChartId = chartId,
                        Purpose = "PortalQueryTable",
                        UserId = portalUserId
                    })).Rows, rowSet);

            // 更新访问统计（轻量：仅计数）
            publish.ViewCount++;
            publish.LastViewedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();

            return Ok(new { code = 0, message = "success", data = resp });
        }
        catch (Exception ex)
        {
            return Ok(new { code = -1, message = $"查询失败: {ex.Message}" });
        }
    }

    /// <summary>
    /// 构建图表字段白名单（与 ChartController 相同逻辑）
    /// </summary>
    private static HashSet<string>? BuildChartAllowedFields(IEnumerable<Bi.Domain.Entities.DatasetField> fields)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in fields)
        {
            if (!string.IsNullOrWhiteSpace(f.FieldName)) set.Add(f.FieldName);
            if (!string.IsNullOrWhiteSpace(f.FieldAlias)) set.Add(f.FieldAlias);
        }
        return set;
    }

    /// <summary>
    /// 门户取数的执行器：与 ChartController 的 ChartExec 同构，用途名前缀区分（审计和慢查询日志里能分开看）。
    /// </summary>
    private ChartQueryExecutor ChartExec(Bi.Domain.Entities.Datasource datasource, long chartId, long? userId, string purpose)
        => async (sql, parameters, step, maxRows) => await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
        {
            Sql = sql,
            Parameters = parameters,
            MaxRows = maxRows,
            DatasourceType = datasource.Type,
            ConnString = datasource.ConnString,
            DatasourceId = datasource.Id,
            ChartId = chartId,
            Purpose = step switch
            {
                ChartQueryStep.TopCategories => purpose + "Top",
                ChartQueryStep.Other => purpose + "Other",
                _ => purpose
            },
            UserId = userId
        });

    /// <summary>
    /// 趋势同环比：把本期的日期区间平移到上期 / 去年同期，主查询各再查一遍（与 ChartController 同一套）。
    /// TOP N（带不带系列都一样）仍只查本期的前 N 个类别，上下两期才对得上。
    /// </summary>
    private async Task<(List<Dictionary<string, object?>>? Yoy, List<Dictionary<string, object?>>? Mom)> LoadCompareRowsAsync(
        ChartSpecV2 spec, ChartQueryPlan plan, ChartRowSet rowSet, Bi.Domain.Entities.Datasource datasource, long chartId, long? userId)
    {
        if (spec.Dimensions.Count == 0 || plan.DateRange == null || spec.Compare == null) return (null, null);

        var compareExec = ChartExec(datasource, chartId, userId, "PortalCompare");
        List<Dictionary<string, object?>>? yoy = null, mom = null;
        if (spec.Compare.YoyEnabled)
            yoy = (await ChartRowLoader.LoadShiftedAsync(rowSet, plan.DateRange, yearShift: -1, dayShift: 0, 5000, compareExec))?.Rows;
        if (spec.Compare.MomEnabled)
        {
            // 环比步长 = 本期区间长度（天）；排他边界（来自「< 结束日次日」）不再加一，旧 BETWEEN 写法加一
            var spanDays = plan.DateRange.StartValue.HasValue && plan.DateRange.EndValue.HasValue
                ? (int)Math.Ceiling((plan.DateRange.EndValue.Value - plan.DateRange.StartValue.Value).TotalDays)
                    + (plan.DateRange.EndExclusive ? 0 : 1)
                : 30;
            mom = (await ChartRowLoader.LoadShiftedAsync(rowSet, plan.DateRange, yearShift: 0, dayShift: -spanDays, 5000, compareExec))?.Rows;
        }
        return (yoy, mom);
    }

    private List<object> BuildTree(List<Bi.Domain.Entities.SysMenu> menus, long parentId)
    {
        return menus
            .Where(m => m.ParentId == parentId)
            .Select(m => new
            {
                m.Id, m.Name, m.MenuType, m.Icon, m.LinkUrl,
                m.PublishId, PublishToken = m.Publish?.AccessToken,
                ObjectType = m.Publish?.ObjectType,
                // 对象编号给前端：登录用户在门户里走登录态接口取数（能下钻、看明细）；令牌还是给匿名 / 设了密码的用
                ObjectId = m.Publish?.ObjectId,
                // 设了访问密码的内容不走登录态（密码是额外的一道门，登录了也不该绕过去）
                HasPassword = !string.IsNullOrEmpty(m.Publish?.AccessPassword),
                // 门户筛选组（参数中心）：这项菜单（或目录）的筛选栏显示哪些参数；null = 继承上级
                ParamCodes = ParseParamCodes(m.ParamCodes),
                Children = BuildTree(menus, m.Id)
            })
            .Cast<object>()
            .ToList();
    }

    /// <summary>解析 AllowedRoles（角色ID数组的 JSON 字符串），解析失败视为空（拒绝访问）</summary>
    private static List<long> ParseAllowedRoles(string? allowedRolesJson)
    {
        if (string.IsNullOrWhiteSpace(allowedRolesJson)) return new List<long>();
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<long>>(allowedRolesJson) ?? new List<long>();
        }
        catch
        {
            return new List<long>();
        }
    }
}


/// <summary>门户匿名取数请求</summary>
public class PortalQueryDto
{
    /// <summary>图表ID（必须属于该发布对象）</summary>
    public long ChartId { get; set; }

    /// <summary>筛选条件（参数化执行）</summary>
    public List<FilterCondition>? Filters { get; set; }

    /// <summary>参数（阶段5 参数统一），与登录侧的图表查询同一套解析</summary>
    public List<ChartParamDto>? Params { get; set; }

    /// <summary>访问密码（发布内容设了密码时必须带上）</summary>
    public string? Password { get; set; }
}
