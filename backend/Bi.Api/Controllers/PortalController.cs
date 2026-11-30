using Bi.Api.Models;
using Bi.Application.Charts;
using Bi.Application.Services;
using Bi.Application.Sql;
using Bi.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text.Json;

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

    public PortalController(BiDbContext db, IBusinessSqlGateway sqlGateway)
    {
        _db = db;
        _sqlGateway = sqlGateway;
    }

    /// <summary>
    /// 获取公开菜单树
    /// </summary>
    [HttpGet("menus")]
    public async Task<IActionResult> GetPublicMenus()
    {
        var allMenus = await _db.Menus
            .Include(m => m.Publish)
            .Where(m => m.IsVisible)
            .OrderBy(m => m.SortOrder)
            .ToListAsync();

        // 过滤掉关联了已禁用发布的菜单
        var validMenus = allMenus.Where(m =>
            m.PublishId == null ||
            (m.Publish != null && m.Publish.IsEnabled && m.Publish.AccessScope == "public")
        ).ToList();

        var tree = BuildTree(validMenus, 0);
        return Ok(new { code = 0, message = "success", data = tree });
    }

    /// <summary>
    /// 获取当前用户可访问的菜单树（基于角色权限）
    /// </summary>
    [HttpGet("user-menus")]
    [Authorize]
    public async Task<IActionResult> GetUserMenus()
    {
        var userId = long.Parse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "0");

        // 获取用户角色
        var roleIds = await _db.UserRoles.Where(ur => ur.UserId == userId).Select(ur => ur.RoleId).ToListAsync();

        // 获取角色对应的菜单ID
        var menuIds = await _db.RoleMenus.Where(rm => roleIds.Contains(rm.RoleId)).Select(rm => rm.MenuId).Distinct().ToListAsync();

        // 获取菜单
        var allMenus = await _db.Menus
            .Include(m => m.Publish)
            .Where(m => m.IsVisible && menuIds.Contains(m.Id))
            .OrderBy(m => m.SortOrder)
            .ToListAsync();

        // 过滤掉关联了已禁用发布的菜单
        var validMenus = allMenus.Where(m =>
            m.PublishId == null ||
            (m.Publish != null && m.Publish.IsEnabled)
        ).ToList();

        var tree = BuildTree(validMenus, 0);
        return Ok(new { code = 0, message = "success", data = tree });
    }

    /// <summary>
    /// 通过Token访问发布内容。
    /// 访问范围校验：public 匿名可访问；private 仅发布者本人（登录）；role 需登录且角色在 AllowedRoles 内。
    /// </summary>
    [HttpGet("view/{token}")]
    public async Task<IActionResult> ViewByToken(string token, [FromQuery] string? password = null)
    {
        var publish = await _db.Publishes.FirstOrDefaultAsync(p => p.AccessToken == token);
        if (publish == null)
            return NotFound(new { code = 404, message = "内容不存在或链接已失效" });

        if (!publish.IsEnabled)
            return BadRequest(new { code = 400, message = "该内容已被禁用" });

        if (publish.ExpireAt.HasValue && publish.ExpireAt < DateTime.UtcNow)
            return BadRequest(new { code = 400, message = "该链接已过期" });

        // ★ 访问范围校验（此前任何拿到链接的人都能匿名访问 private/role 发布）
        var scope = publish.AccessScope ?? "private";
        var isAuthenticated = User.Identity?.IsAuthenticated == true;
        long? userId = null;
        List<long> userRoleIds = new();
        if (isAuthenticated)
        {
            userId = long.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : null;
            if (userId.HasValue)
                userRoleIds = await _db.UserRoles.Where(ur => ur.UserId == userId.Value).Select(ur => ur.RoleId).ToListAsync();
        }

        if (scope != "public")
        {
            if (!isAuthenticated)
                return Unauthorized(new { code = 401, message = "该内容需要登录后访问" });

            if (scope == "private")
            {
                if (publish.PublishedBy != userId)
                    return StatusCode(403, new { code = 403, message = "该内容为私有，仅发布者可访问" });
            }
            else if (scope == "role")
            {
                var allowedRoles = ParseAllowedRoles(publish.AllowedRoles);
                if (allowedRoles.Count == 0 || !allowedRoles.Any(id => userRoleIds.Contains(id)))
                    return StatusCode(403, new { code = 403, message = "您没有权限访问该内容" });
            }
        }

        if (!string.IsNullOrEmpty(publish.AccessPassword) && publish.AccessPassword != password)
            return Unauthorized(new { code = 401, message = "访问密码错误", needPassword = true });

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

    private async Task<object?> GetReportContent(long reportId)
    {
        var report = await _db.Reports
            .Include(r => r.Pages)
            .ThenInclude(p => p.Items)
            .FirstOrDefaultAsync(r => r.Id == reportId);

        if (report == null) return null;

        return new
        {
            report.Id, report.Name, report.ReportType, report.CoverImage,
            Pages = report.Pages.OrderBy(p => p.SortOrder).Select(p => new
            {
                p.Id, p.Title, p.SortOrder,
                Items = p.Items.OrderBy(i => i.SortOrder).Select(i => new
                {
                    i.Id, i.ItemType, i.ChartId, i.PanelId, i.TextContent,
                    i.ImageUrl, i.LayoutJson, i.StyleJson
                })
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
            panel.Id, panel.Name, panel.PanelType, panel.ConfigJson,
            Items = panel.Items.OrderBy(i => i.SortOrder).Select(i => new
            {
                i.Id, i.ChartId, i.LayoutJson,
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

        // 校验该图表确实属于此发布对象
        var belongs = publish.ObjectType switch
        {
            "chart" => publish.ObjectId == chartId,
            "panel" => await _db.PanelItems.AnyAsync(i => i.PanelId == publish.ObjectId && i.ChartId == chartId),
            "report" => await _db.ReportItems.AnyAsync(i => i.Page!.ReportId == publish.ObjectId && i.ChartId == chartId),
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
            var external = dto.Filters?
                .Select(f => new ChartFilterSpec { Field = f.Field, Operator = f.Operator, Value = f.Value })
                .ToList();

            var plan = ChartQueryEngine.BuildPlan(spec, chart.Dataset.SqlText, chart.Dataset.Datasource.Type,
                external, allowedFields, userId: null, chartId: chartId, datasourceId: chart.Dataset.Datasource.Id);

            var gw = await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
            {
                Sql = plan.MainSql,
                Parameters = plan.Parameters,
                MaxRows = 5000,
                DatasourceType = chart.Dataset.Datasource.Type,
                ConnString = chart.Dataset.Datasource.ConnString,
                DatasourceId = chart.Dataset.Datasource.Id,
                ChartId = chartId,
                Purpose = "PortalQuery",
                UserId = null
            });

            var rows = gw.Rows;
            if (plan.OtherSql != null && plan.NeedOtherWhenFull && rows.Count == plan.TopNRows)
            {
                var other = await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
                {
                    Sql = plan.OtherSql,
                    Parameters = plan.OtherParameters,
                    MaxRows = 2,
                    DatasourceType = chart.Dataset.Datasource.Type,
                    ConnString = chart.Dataset.Datasource.ConnString,
                    DatasourceId = chart.Dataset.Datasource.Id,
                    ChartId = chartId,
                    Purpose = "PortalQueryOther",
                    UserId = null
                });
                var otherRow = other.Rows.FirstOrDefault();
                if (otherRow != null) rows.Add(otherRow);
            }

            var result2 = ChartQueryEngine.Reshape(spec, chart.Dataset.Datasource.Type, rows, null, null, null);
            var resp = new ChartQueryResult
            {
                Categories = result2.Categories,
                Series = result2.Series.Select(s => new SeriesData { Name = s.Name, Data = s.Data }).ToList(),
                RawData = result2.RawData,
                YoySeries = result2.YoySeries?.Select(s => new SeriesData { Name = s.Name, Data = s.Data }).ToList(),
                MomSeries = result2.MomSeries?.Select(s => new SeriesData { Name = s.Name, Data = s.Data }).ToList(),
                SpecJson = ChartSpecV2Parser.Serialize(spec),
                Truncated = result2.Truncated
            };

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

    private List<object> BuildTree(List<Bi.Domain.Entities.SysMenu> menus, long parentId)
    {
        return menus
            .Where(m => m.ParentId == parentId)
            .Select(m => new
            {
                m.Id, m.Name, m.MenuType, m.Icon, m.LinkUrl,
                m.PublishId, PublishToken = m.Publish?.AccessToken,
                ObjectType = m.Publish?.ObjectType,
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
}
