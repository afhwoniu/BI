using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Bi.Application.Permissions;
using Bi.Application.Portal;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Bi.Api.Auth;

namespace Bi.Api.Controllers;

/// <summary>
/// 菜单管理控制器。
/// 门户菜单的保存在这里一步做完：建发布记录 + 建菜单项 + 角色授权（两层访问数据，见 PortalMenuAccess）。
/// </summary>
[ApiController]
[Route("api/v1/menus")]
[Authorize]
public class MenuController : ControllerBase
{
    private readonly BiDbContext _db;
    private readonly IPermissionService _permissionService;

    public MenuController(BiDbContext db, IPermissionService permissionService)
    {
        _db = db;
        _permissionService = permissionService;
    }

    /// <summary>
    /// 获取菜单树（管理用）：带发布记录的状态（范围、启用、过期、对象是否存在），
    /// 菜单管理页用它标出「发布已停用 / 已过期 / 内容已被删除」的菜单项。
    /// </summary>
    [HttpGet("tree")]
    public async Task<IActionResult> GetMenuTree()
    {
        var allMenus = await _db.Menus
            .Include(m => m.Publish)
            .OrderBy(m => m.SortOrder)
            .ToListAsync();

        // 发布指向的对象还在不在：按类型各查一次，菜单管理页标异常用
        var existingPublishIds = await PublishChecks.ExistingObjectPublishIdsAsync(
            _db, allMenus.Where(m => m.Publish != null).Select(m => m.Publish!));

        var tree = BuildAdminTree(allMenus, 0, existingPublishIds);
        return Ok(new { code = 0, message = "success", data = tree });
    }

    /// <summary>
    /// 获取菜单列表（平铺，管理用）
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetMenuList()
    {
        var menus = await _db.Menus
            .OrderBy(m => m.SortOrder)
            .Select(m => new
            {
                m.Id,
                m.Name,
                m.ParentId,
                m.MenuType,
                m.Icon,
                m.LinkUrl,
                m.PublishId,
                m.SortOrder,
                m.IsVisible,
                m.Remark
            })
            .ToListAsync();

        return Ok(new { code = 0, message = "success", data = menus });
    }

    /// <summary>
    /// 创建菜单。类型是「发布内容 / 大屏」时一步到位：给 ObjectId 就由后端同时建发布记录，
    /// 角色授权和发布范围一次写齐（要同时具备 菜单管理 + 管理发布 两个权限）；
    /// 给 PublishId 则是挂一条已有的发布（要求操作的人自己能访问这条发布）。
    /// </summary>
    [HasPermission(PermissionCodes.MenuManage)]
    [HttpPost]
    public async Task<IActionResult> CreateMenu([FromBody] MenuCreateDto dto)
    {
        var type = (dto.MenuType ?? "folder").Trim();
        if (type != "folder" && type != "link" && type != "publish" && type != "screen")
            return BadRequest(new { code = 400, message = $"未知的菜单类型：{type}" });

        if (dto.ParentId > 0 && !await _db.Menus.AnyAsync(m => m.Id == dto.ParentId))
            return BadRequest(new { code = 400, message = "上级菜单不存在" });

        long? publishId = dto.PublishId;
        BiPublish? publish = null;

        if (type == "publish" || type == "screen")
        {
            // 一步到位：直接选对象，由后端建发布记录（大屏菜单也是一条面板的发布，打开时走大屏页）
            if (dto.ObjectId is long objectId && !string.IsNullOrWhiteSpace(dto.ObjectType))
            {
                publish = await CreatePublishForMenuAsync(dto, type, objectId);
                if (publish == null) return BadRequest(new { code = 400, message = _lastCreatePublishError ?? "无法创建发布记录" });
                publishId = publish.Id;
            }
            else if (publishId is long existingId)
            {
                // 旧用法：挂已有的发布。要求这条发布还在，且操作的人自己能访问它
                publish = await _db.Publishes.FirstOrDefaultAsync(p => p.Id == existingId);
                if (publish == null)
                    return BadRequest(new { code = 400, message = "要挂的发布记录不存在" });
                var denied = await DenyIfCannotAccessAsync(publish);
                if (denied != null) return denied;
            }
            else
            {
                return BadRequest(new { code = 400, message = "请选择要发布的对象" });
            }
        }

        var menu = new SysMenu
        {
            Name = dto.Name,
            ParentId = dto.ParentId,
            MenuType = type,
            Icon = dto.Icon,
            LinkUrl = dto.LinkUrl,
            PublishId = publishId,
            SortOrder = dto.SortOrder,
            IsVisible = dto.IsVisible ?? true,
            // 门户筛选组（参数中心）：这一项（或这个目录）的筛选栏显示哪些参数；空 = 继承上级
            ParamCodes = SerializeParamCodes(dto.ParamCodes),
            Remark = type == "publish" || type == "screen" ? (publish?.Remark ?? dto.Remark) : dto.Remark,
            CreatedAt = DateTime.UtcNow
        };

        _db.Menus.Add(menu);
        await _db.SaveChangesAsync();

        // 角色授权 + 发布范围一次写齐（公开范围时授权为空）
        if (type == "publish" || type == "screen")
            await PortalMenuAccess.SetMenuRolesAsync(_db, menu.Id, dto.RoleIds ?? new List<long>());

        return Ok(new { code = 0, message = "创建成功", data = new { id = menu.Id, publishId = publishId } });
    }

    /// <summary>
    /// 更新菜单。发布内容 / 大屏类型：改名称时同步发布标题，带 ObjectId 时改挂的对象，
    /// 角色授权按表单整体替换（两层一起写）；改成目录 / 链接时摘掉发布关联、清掉授权。
    /// </summary>
    [HasPermission(PermissionCodes.MenuManage)]
    [HttpPut("{id}")]
    public async Task<IActionResult> UpdateMenu(long id, [FromBody] MenuCreateDto dto)
    {
        var menu = await _db.Menus.FindAsync(id);
        if (menu == null)
            return NotFound(new { code = 404, message = "菜单不存在" });

        var type = (dto.MenuType ?? menu.MenuType).Trim();
        if (type != "folder" && type != "link" && type != "publish" && type != "screen")
            return BadRequest(new { code = 400, message = $"未知的菜单类型：{type}" });

        // 父级不能是自己或自己的子孙（会成环，整棵菜单就找不到了）
        if (dto.ParentId > 0 && await PortalMenuAccess.WouldMakeCycleAsync(_db, id, dto.ParentId))
            return BadRequest(new { code = 400, message = "不能把菜单挂到它自己或它的下级下面" });

        var oldType = menu.MenuType;
        menu.Name = dto.Name;
        menu.ParentId = dto.ParentId;
        menu.MenuType = type;
        menu.Icon = dto.Icon;
        menu.LinkUrl = dto.LinkUrl;
        menu.SortOrder = dto.SortOrder;
        menu.IsVisible = dto.IsVisible ?? menu.IsVisible;
        menu.ParamCodes = SerializeParamCodes(dto.ParamCodes);
        menu.Remark = dto.Remark;
        menu.UpdatedAt = DateTime.UtcNow;

        if (type == "publish" || type == "screen")
        {
            var publish = menu.PublishId is long pid ? await _db.Publishes.FirstOrDefaultAsync(p => p.Id == pid) : null;

            if (publish == null)
            {
                // 以前没有发布关联（或被摘掉过）：带 ObjectId 就补建一条，带 PublishId 就挂上去
                if (dto.ObjectId is long objectId && !string.IsNullOrWhiteSpace(dto.ObjectType))
                {
                    publish = await CreatePublishForMenuAsync(dto, type, objectId);
                    if (publish == null) return BadRequest(new { code = 400, message = _lastCreatePublishError ?? "无法创建发布记录" });
                    menu.PublishId = publish.Id;
                }
                else if (dto.PublishId is long attachId)
                {
                    publish = await _db.Publishes.FirstOrDefaultAsync(p => p.Id == attachId);
                    if (publish == null) return BadRequest(new { code = 400, message = "要挂的发布记录不存在" });
                    var denied = await DenyIfCannotAccessAsync(publish);
                    if (denied != null) return denied;
                    menu.PublishId = attachId;
                }
                else
                {
                    return BadRequest(new { code = 400, message = "请选择要发布的对象" });
                }
            }
            else
            {
                // 已有发布关联：名称同步为发布标题；带 ObjectId 就改挂的对象（校验存在 + 操作的人能看）
                if (dto.ObjectId is long newObjectId && !string.IsNullOrWhiteSpace(dto.ObjectType) && newObjectId != publish.ObjectId)
                {
                    var error = await DenyIfObjectInvalidAsync(dto.ObjectType, newObjectId);
                    if (error != null) return error;
                    publish.ObjectType = dto.ObjectType!;
                    publish.ObjectId = newObjectId;
                }
                publish.Title = dto.Name;
                publish.UpdatedAt = DateTime.UtcNow;
            }

            menu.Remark = dto.Remark ?? menu.Remark;
        }
        else if (oldType == "publish" || oldType == "screen")
        {
            // 从发布内容 / 大屏改成目录 / 链接：摘掉关联，角色授权对它已经没有意义
            menu.PublishId = null;
            await PortalMenuAccess.SetMenuRolesAsync(_db, id, new List<long>());
        }

        await _db.SaveChangesAsync();

        if (type == "publish" || type == "screen")
            await PortalMenuAccess.SetMenuRolesAsync(_db, id, dto.RoleIds ?? new List<long>());

        return Ok(new { code = 0, message = "更新成功" });
    }

    /// <summary>
    /// 删除菜单（要先删完子菜单）。角色授权连带清掉；发布记录保留，
    /// 在「发布管理」里能看到它（备注「门户菜单」、没有菜单在用），要不要取消发布在那里决定。
    /// </summary>
    [HasPermission(PermissionCodes.MenuManage)]
    [HttpDelete("{id}")]
    public async Task<IActionResult> DeleteMenu(long id)
    {
        var menu = await _db.Menus.FindAsync(id);
        if (menu == null)
            return NotFound(new { code = 404, message = "菜单不存在" });

        // 检查是否有子菜单
        var hasChildren = await _db.Menus.AnyAsync(m => m.ParentId == id);
        if (hasChildren)
            return BadRequest(new { code = 400, message = "请先删除子菜单" });

        // 连带清掉角色授权（发布记录保留，见方法说明）
        _db.RoleMenus.RemoveRange(_db.RoleMenus.Where(rm => rm.MenuId == id));
        _db.Menus.Remove(menu);
        await _db.SaveChangesAsync();
        return Ok(new { code = 0, message = "删除成功" });
    }

    /// <summary>
    /// 拖拽排序：一批菜单的新父级和顺序。父级成环或不存在时整个拒绝（一个都不写），不会留下一半。
    /// </summary>
    [HasPermission(PermissionCodes.MenuManage)]
    [HttpPut("reorder")]
    public async Task<IActionResult> Reorder([FromBody] List<MenuReorderItem> items)
    {
        if (items == null || items.Count == 0)
            return Ok(new { code = 0, message = "没有要改的" });

        var ids = items.Select(i => i.Id).Distinct().ToList();
        var menus = await _db.Menus.Where(m => ids.Contains(m.Id)).ToDictionaryAsync(m => m.Id);
        if (menus.Count != ids.Count)
            return BadRequest(new { code = 400, message = "有菜单不存在" });

        // 先在内存里把新结构摆出来，逐个成环检查（挂到自己的下级下面整棵菜单就断了）
        foreach (var item in items)
        {
            if (item.ParentId > 0 && !menus.ContainsKey(item.ParentId) && !await _db.Menus.AnyAsync(m => m.Id == item.ParentId))
                return BadRequest(new { code = 400, message = "上级菜单不存在" });
            if (await PortalMenuAccess.WouldMakeCycleAsync(_db, item.Id, item.ParentId))
                return BadRequest(new { code = 400, message = $"「{menus[item.Id].Name}」不能挂到它自己或它的下级下面" });
        }

        foreach (var item in items)
        {
            var menu = menus[item.Id];
            menu.ParentId = item.ParentId;
            menu.SortOrder = item.SortOrder;
            menu.UpdatedAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync();
        return Ok(new { code = 0, message = "排序已保存" });
    }

    /// <summary>
    /// 门户设置（名称、图标、首页菜单）：写系统配置表，不建表不加字段。
    /// </summary>
    [HasPermission(PermissionCodes.MenuManage)]
    [HttpPut("portal-settings")]
    public async Task<IActionResult> SavePortalSettings([FromBody] PortalSettingsDto dto)
    {
        await UpsertConfigAsync(PortalSettings.NameKey, dto.Name);
        await UpsertConfigAsync(PortalSettings.LogoKey, dto.Logo);
        await UpsertConfigAsync(PortalSettings.HomeMenuKey,
            dto.HomeMenuId is long id && id > 0 ? id.ToString() : null);
        // 门户筛选组（参数中心）：编码列表存 JSON 数组，空 = 清掉（筛选栏不显示）
        var codes = (dto.ParamCodes ?? new List<string>())
            .Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct().ToList();
        await UpsertConfigAsync(PortalSettings.ParamsKey,
            codes.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(codes));
        return Ok(new { code = 0, message = "保存成功" });
    }

    // ---------- 私有 ----------

    /// <summary>门户菜单自动建的发布记录的备注</summary>
    public const string PublishRemarkForMenu = "门户菜单";

    private string? _lastCreatePublishError;

    /// <summary>给菜单建一条发布记录：范围 = 表单选的（有角色=按角色，否则=所有人），备注「门户菜单」</summary>
    private async Task<BiPublish?> CreatePublishForMenuAsync(MenuCreateDto dto, string menuType, long objectId)
    {
        _lastCreatePublishError = null;
        var objectType = dto.ObjectType!.Trim();
        // 大屏菜单挂的也是面板：前端传 panel，后端不额外设类型
        if (objectType != "panel" && objectType != "report" && objectType != "chart")
        {
            _lastCreatePublishError = $"未知的对象类型：{objectType}";
            return null;
        }

        var userId = CurrentUser.Id(HttpContext) ?? 0;
        var error = await ObjectInvalidReasonAsync(objectType, objectId);
        if (error != null) { _lastCreatePublishError = error; return null; }

        var roleIds = (dto.RoleIds ?? new List<long>()).Distinct().ToList();
        var scope = roleIds.Count > 0 ? "role" : "public";

        var publish = new BiPublish
        {
            Title = dto.Name,
            ObjectType = objectType,
            ObjectId = objectId,
            AccessScope = scope,
            AccessToken = Guid.NewGuid().ToString("N")[..16],
            IsEnabled = true,
            PublishedBy = userId,
            AllowedRoles = scope == "role" ? System.Text.Json.JsonSerializer.Serialize(roleIds.OrderBy(x => x)) : null,
            Remark = PublishRemarkForMenu,
            CreatedAt = DateTime.UtcNow
        };
        _db.Publishes.Add(publish);
        await _db.SaveChangesAsync();
        return publish;
    }

    /// <summary>对象不存在、类型未知、或操作的人没有这类对象的查看权限时，返回拒绝原因文字；通过返回 null</summary>
    private async Task<string?> ObjectInvalidReasonAsync(string objectType, long objectId)
    {
        var viewPermission = PublishChecks.ViewPermissionOf(objectType);
        if (viewPermission == null)
            return $"未知的对象类型：{objectType}";

        var label = objectType switch { "panel" => "面板", "report" => "报表", _ => "图表" };
        if (!await PublishChecks.ObjectExistsAsync(_db, objectType, objectId))
            return $"要发布的{label}不存在（编号 {objectId}）";

        var userId = CurrentUser.Id(HttpContext) ?? 0;
        var snapshot = await _permissionService.GetAsync(userId);
        if (!snapshot.Has(viewPermission))
            return "你没有查看这类内容的权限，不能把它挂到门户菜单上";
        return null;
    }

    /// <summary>同上，包成给前端的结果（更新菜单时直接拒绝这次保存）</summary>
    private async Task<IActionResult?> DenyIfObjectInvalidAsync(string objectType, long objectId)
        => await ObjectInvalidReasonAsync(objectType, objectId) is { } reason
            ? BadRequest(new { code = 400, message = reason })
            : null;

    /// <summary>挂已有发布时：要求操作的人自己能访问这条发布（公开 / 自己发的 / 角色允许）</summary>
    private async Task<IActionResult?> DenyIfCannotAccessAsync(BiPublish publish)
    {
        if ((publish.AccessScope ?? "private") == "public") return null;

        var userId = CurrentUser.Id(HttpContext) ?? 0;
        if (publish.PublishedBy == userId) return null;

        if ((publish.AccessScope ?? "private") == "role")
        {
            var allowed = ParseAllowedRoles(publish.AllowedRoles);
            if (allowed.Count > 0)
            {
                var userRoleIds = await _db.UserRoles.Where(ur => ur.UserId == userId).Select(ur => ur.RoleId).ToListAsync();
                if (allowed.Any(userRoleIds.Contains)) return null;
            }
        }
        return StatusCode(403, new { code = 403, message = "这条发布不是公开的，也不是你发布的，你不能把它挂到菜单上" });
    }

    private async Task UpsertConfigAsync(string key, string? value)
    {
        var config = await _db.SysConfigs.FirstOrDefaultAsync(c => c.ConfigKey == key);
        if (string.IsNullOrWhiteSpace(value))
        {
            if (config != null) _db.SysConfigs.Remove(config);
        }
        else if (config == null)
        {
            _db.SysConfigs.Add(new SysConfig
            {
                ConfigKey = key,
                ConfigValue = value,
                ConfigGroup = ConfigGroups.Basic,
                DisplayName = PortalSettings.DisplayNameOf(key),
                SortOrder = 0
            });
        }
        else
        {
            config.ConfigValue = value;
            config.UpdatedAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync();
    }

    private List<object> BuildAdminTree(List<SysMenu> menus, long parentId, HashSet<long> existingPublishIds)
    {
        return menus
            .Where(m => m.ParentId == parentId)
            .Select(m => new
            {
                m.Id, m.Name, m.ParentId, m.MenuType, m.Icon, m.LinkUrl,
                m.PublishId, m.SortOrder, m.IsVisible, m.Remark,
                // 门户筛选组（参数中心）：编辑表单里预填
                ParamCodes = ParseParamCodes(m.ParamCodes),
                Publish = m.Publish == null ? null : new
                {
                    m.Publish.Id,
                    m.Publish.Title,
                    m.Publish.ObjectType,
                    m.Publish.ObjectId,
                    m.Publish.AccessScope,
                    m.Publish.IsEnabled,
                    m.Publish.ExpireAt,
                    Expired = PublishChecks.IsExpired(m.Publish),
                    ObjectExists = existingPublishIds.Contains(m.Publish.Id),
                    HasPassword = !string.IsNullOrEmpty(m.Publish.AccessPassword),
                    // 允许的角色解析成编号给前端，编辑表单里能预填「指定角色」
                    AllowedRoleIds = ParseAllowedRoles(m.Publish.AllowedRoles)
                },
                Children = BuildAdminTree(menus, m.Id, existingPublishIds)
            })
            .Cast<object>()
            .ToList();
    }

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

    /// <summary>门户筛选组：JSON 数组 → 编码列表（坏格式按未配置处理）</summary>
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

    /// <summary>门户筛选组：编码列表 → JSON 数组落库（空 = 存 null，表示继承上级/门户设置）</summary>
    private static string? SerializeParamCodes(List<string>? codes)
    {
        var list = (codes ?? new List<string>())
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return list.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(list);
    }
}

public class MenuCreateDto
{
    public string Name { get; set; } = string.Empty;
    public long ParentId { get; set; }
    public string? MenuType { get; set; }
    public string? Icon { get; set; }
    public string? LinkUrl { get; set; }

    /// <summary>旧用法：挂一条已有的发布记录</summary>
    public long? PublishId { get; set; }

    public int SortOrder { get; set; }
    public bool? IsVisible { get; set; }
    public string? Remark { get; set; }

    /// <summary>一步到位：菜单类型是 发布内容/大屏 时，直接选对象（panel/report/chart），后端同时建发布记录</summary>
    public string? ObjectType { get; set; }

    public long? ObjectId { get; set; }

    /// <summary>可见范围的角色编号：空 = 所有人（公开）；有值 = 指定角色（发布范围 + 菜单授权一次写齐）</summary>
    public List<long>? RoleIds { get; set; }

    /// <summary>门户筛选组（参数中心）：这项菜单（或目录）的筛选栏显示哪些参数；空 = 继承上级/门户设置</summary>
    public List<string>? ParamCodes { get; set; }
}

/// <summary>拖拽排序的一项：新父级 + 新顺序</summary>
public class MenuReorderItem
{
    public long Id { get; set; }
    public long ParentId { get; set; }
    public int SortOrder { get; set; }
}

/// <summary>门户设置的读写与键名（读在 PortalController，匿名；写在这里，要菜单管理权限）</summary>
public class PortalSettingsDto
{
    /// <summary>门户名称（空 = 用默认「数据门户」）</summary>
    public string? Name { get; set; }

    /// <summary>门户图标（Element Plus 图标名；空 = 默认）</summary>
    public string? Logo { get; set; }

    /// <summary>首页菜单编号（null 或 0 = 欢迎页）</summary>
    public long? HomeMenuId { get; set; }

    /// <summary>门户筛选组（参数中心）：门户筛选栏默认显示哪些参数编码；空 = 不显示筛选栏</summary>
    public List<string>? ParamCodes { get; set; }
}

/// <summary>门户设置的键名与默认值（读写共用）</summary>
public static class PortalSettings
{
    public const string NameKey = "portal.name";
    public const string LogoKey = "portal.logo";
    public const string HomeMenuKey = "portal.home_menu_id";
    public const string ParamsKey = "portal.params";

    public const string DefaultName = "数据门户";

    public static string DisplayNameOf(string key) => key switch
    {
        NameKey => "门户名称",
        LogoKey => "门户图标",
        HomeMenuKey => "门户首页菜单",
        ParamsKey => "门户筛选组",
        _ => key
    };
}
