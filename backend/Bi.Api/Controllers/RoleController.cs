using System.Text.Json;
using Bi.Api.Auth;
using Bi.Api.Models;
using Bi.Application.Permissions;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bi.Api.Controllers;

/// <summary>
/// 角色管理控制器：查看对所有登录用户开放，增删改需要"用户与角色"权限。
/// 一个角色同时带功能权限码（决定能进哪些模块）、数据范围规则（决定能看到哪些行）和菜单授权。
/// </summary>
[ApiController]
[Route("api/v1/roles")]
[Authorize]
public class RoleController : ControllerBase
{
    private readonly BiDbContext _db;
    private readonly IPermissionService _permissionService;

    public RoleController(BiDbContext db, IPermissionService permissionService)
    {
        _db = db;
        _permissionService = permissionService;
    }

    /// <summary>
    /// 获取角色列表（含权限码）
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<List<RoleListItem>>>> GetRoleList([FromQuery] bool includeDisabled = true)
    {
        var roles = await _db.Roles.AsNoTracking()
            .Where(r => includeDisabled || r.IsEnabled)
            .OrderBy(r => r.SortOrder)
            .Select(r => new RoleListItem
            {
                Id = r.Id, RoleCode = r.RoleCode, RoleName = r.RoleName, Remark = r.Remark, SortOrder = r.SortOrder,
                IsEnabled = r.IsEnabled, CreatedAt = r.CreatedAt, RawPermissions = r.Permissions,
                DataRuleCount = r.DataRules.Count,
                UserCount = r.UserRoles.Count
            })
            .ToListAsync();
        foreach (var role in roles)
        {
            role.Permissions = PermissionCatalog.ParsePermissions(role.RawPermissions);
            role.IsPreset = PermissionCatalog.PresetRoles.Any(p => p.Code == role.RoleCode);
        }
        return Ok(ApiResponse<List<RoleListItem>>.Success(roles));
    }

    /// <summary>
    /// 权限码目录：供角色权限矩阵使用（按模块分组，含预置角色编码）
    /// </summary>
    [HttpGet("catalog")]
    public IActionResult GetCatalog()
    {
        var groups = PermissionCatalog.Items
            .GroupBy(item => item.Group)
            .Select(g => new { Group = g.Key, Items = g.Select(i => new { i.Code, i.Name }) });
        return Ok(new
        {
            code = 0,
            message = "success",
            data = new
            {
                Groups = groups,
                PresetCodes = PermissionCatalog.PresetRoles.Select(p => p.Code).ToList(),
                ViewerDefaults = PermissionCatalog.ViewerDefaults,
                All = PermissionCatalog.All
            }
        });
    }

    /// <summary>
    /// 获取角色详情（权限码、数据范围规则、菜单授权）
    /// </summary>
    [HttpGet("{id}")]
    public async Task<ActionResult<ApiResponse<RoleDetailDto>>> GetRole(long id)
    {
        var role = await _db.Roles.AsNoTracking().Include(r => r.DataRules).FirstOrDefaultAsync(r => r.Id == id);
        if (role == null) return Ok(ApiResponse<RoleDetailDto>.Fail("角色不存在", 404));

        var menuIds = await _db.RoleMenus.Where(rm => rm.RoleId == id).Select(rm => rm.MenuId).ToListAsync();
        var userCount = await _db.UserRoles.CountAsync(ur => ur.RoleId == id);
        return Ok(ApiResponse<RoleDetailDto>.Success(ToDetail(role, menuIds, userCount)));
    }

    /// <summary>
    /// 创建角色。不能创建含有自己没有的权限的角色。
    /// </summary>
    [HasPermission(PermissionCodes.UserManage)]
    [HttpPost]
    public async Task<ActionResult<ApiResponse<long>>> CreateRole([FromBody] RoleSaveDto dto)
    {
        var code = (dto.RoleCode ?? string.Empty).Trim().ToLowerInvariant();
        var permissions = new List<string>();
        List<(string ScopeKind, string ScopeMode, List<string> Values)> dataRules = new();
        var error = ValidateSaveDto(dto, code, permissions, ref dataRules);
        if (error != null) return Ok(ApiResponse<long>.Fail(error));

        if (await _db.Roles.AnyAsync(r => r.RoleCode == code))
            return Ok(ApiResponse<long>.Fail("角色编码已存在"));
        if (PermissionCatalog.PresetRoles.Any(p => p.Code == code))
            return Ok(ApiResponse<long>.Fail("角色编码与预置角色重复"));

        var me = await CurrentPermissionsAsync();
        if (UserAdminRules.Exceeds(me, permissions))
            return Ok(ApiResponse<long>.Fail("不能创建含有自己没有的权限的角色", 403));

        var role = new SysRole
        {
            RoleCode = code,
            RoleName = dto.RoleName!.Trim(),
            Remark = dto.Remark,
            SortOrder = dto.SortOrder,
            IsEnabled = dto.IsEnabled ?? true,
            Permissions = JsonSerializer.Serialize(permissions!),
            CreatedAt = DateTime.UtcNow
        };
        foreach (var rule in dataRules)
            role.DataRules.Add(new DataRule { ScopeKind = rule.ScopeKind, ScopeMode = rule.ScopeMode, AllowedValues = ToValuesJson(rule) });
        _db.Roles.Add(role);
        await _db.SaveChangesAsync();

        if (dto.MenuIds != null) await ReplaceMenusAsync(role.Id, dto.MenuIds);
        return Ok(ApiResponse<long>.Success(role.Id, "创建成功"));
    }

    /// <summary>
    /// 更新角色。角色编码不能改；permissions / dataRules / menuIds 传 null 表示这一项不动。
    /// 新增的权限必须是调用者自己有的；不能让系统里不再有任何能管理用户与角色的账号。
    /// </summary>
    [HasPermission(PermissionCodes.UserManage)]
    [HttpPut("{id}")]
    public async Task<ActionResult<ApiResponse<bool>>> UpdateRole(long id, [FromBody] RoleSaveDto dto)
    {
        var role = await _db.Roles.Include(r => r.DataRules).FirstOrDefaultAsync(r => r.Id == id);
        if (role == null) return Ok(ApiResponse<bool>.Fail("角色不存在", 404));

        if (!string.IsNullOrWhiteSpace(dto.RoleCode) && !string.Equals(dto.RoleCode.Trim(), role.RoleCode, StringComparison.OrdinalIgnoreCase))
            return Ok(ApiResponse<bool>.Fail("角色编码创建后不能修改"));
        if (string.IsNullOrWhiteSpace(dto.RoleName)) return Ok(ApiResponse<bool>.Fail("请填写角色名称"));

        var newPermissions = new List<string>();
        List<(string ScopeKind, string ScopeMode, List<string> Values)> newDataRules = new();
        var error = ValidateSaveDto(dto, null, newPermissions, ref newDataRules);
        if (error != null) return Ok(ApiResponse<bool>.Fail(error));
        var permissions = dto.Permissions == null ? null : newPermissions;
        var dataRules = dto.DataRules == null ? null : newDataRules;

        // 不能修改权限超出自己的角色（否则可以改掉管理员的权限，再给自己加回去）
        var caller = await CurrentPermissionsAsync();
        if (UserAdminRules.Exceeds(caller, PermissionCatalog.ParsePermissions(role.Permissions)))
            return Ok(ApiResponse<bool>.Fail("不能修改权限高于自己的角色", 403));

        if (permissions != null)
        {
            var added = UserAdminRules.NewlyAdded(PermissionCatalog.ParsePermissions(role.Permissions), permissions);
            if (UserAdminRules.Exceeds(caller, added))
                return Ok(ApiResponse<bool>.Fail("不能给角色添加自己没有的权限", 403));
        }

        // 预判：按改完之后的启用状态与权限，系统里还有没有人能管用户与角色
        var enabledAfter = dto.IsEnabled ?? role.IsEnabled;
        var permissionsAfter = permissions == null ? role.Permissions : JsonSerializer.Serialize(permissions);
        var rows = await (from ur in _db.UserRoles.AsNoTracking()
                          join r in _db.Roles.AsNoTracking() on ur.RoleId equals r.Id
                          join u in _db.SysUsers.AsNoTracking() on ur.UserId equals u.Id
                          select new UserAdminRules.UserRoleRow(u.Id, u.IsEnabled, r.Id, r.IsEnabled, r.Permissions)).ToListAsync();
        if (UserAdminRules.UserManagers(rows, overrideRole: (role.Id, enabledAfter, permissionsAfter)).Count == 0)
            return Ok(ApiResponse<bool>.Fail("不能操作：这样改完之后系统里就没有任何账号能管理用户与角色了。请先给其他账号分配相应权限。"));

        role.RoleName = dto.RoleName.Trim();
        role.Remark = dto.Remark;
        role.SortOrder = dto.SortOrder;
        role.IsEnabled = enabledAfter;
        if (permissions != null) role.Permissions = permissionsAfter;
        role.UpdatedAt = DateTime.UtcNow;

        if (dataRules != null)
        {
            _db.DataRules.RemoveRange(role.DataRules);
            foreach (var rule in dataRules)
                role.DataRules.Add(new DataRule { ScopeKind = rule.ScopeKind, ScopeMode = rule.ScopeMode, AllowedValues = ToValuesJson(rule) });
        }

        await _db.SaveChangesAsync();
        if (dto.MenuIds != null) await ReplaceMenusAsync(role.Id, dto.MenuIds);
        return Ok(ApiResponse<bool>.Success(true, "更新成功"));
    }

    /// <summary>
    /// 删除角色（预置角色不能删，只能停用；还有用户在用的角色不能删）
    /// </summary>
    [HasPermission(PermissionCodes.UserManage)]
    [HttpDelete("{id}")]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteRole(long id)
    {
        var role = await _db.Roles.Include(r => r.DataRules).FirstOrDefaultAsync(r => r.Id == id);
        if (role == null) return Ok(ApiResponse<bool>.Fail("角色不存在", 404));

        if (PermissionCatalog.PresetRoles.Any(p => p.Code == role.RoleCode))
            return Ok(ApiResponse<bool>.Fail("预置角色不能删除，不需要时可以停用"));
        if (UserAdminRules.Exceeds(await CurrentPermissionsAsync(), PermissionCatalog.ParsePermissions(role.Permissions)))
            return Ok(ApiResponse<bool>.Fail("不能删除权限高于自己的角色", 403));
        if (await _db.UserRoles.AnyAsync(ur => ur.RoleId == id))
            return Ok(ApiResponse<bool>.Fail("该角色下还有用户，请先解除分配"));

        // 角色的菜单授权要清掉，涉及到的发布范围也跟着重算（这个角色不再出现在那些发布的允许范围里）
        var roleMenuIds = await _db.RoleMenus.Where(rm => rm.RoleId == id).Select(rm => rm.MenuId).ToListAsync();
        var publishIds = await Bi.Application.Portal.PortalMenuAccess.PublishIdsOfMenusAsync(_db, roleMenuIds);

        _db.DataRules.RemoveRange(role.DataRules);
        _db.RoleMenus.RemoveRange(_db.RoleMenus.Where(rm => rm.RoleId == id));
        _db.Roles.Remove(role);
        await _db.SaveChangesAsync();

        foreach (var publishId in publishIds)
            await Bi.Application.Portal.PortalMenuAccess.SyncPublishRolesAsync(_db, publishId);
        return Ok(ApiResponse<bool>.Success(true, "删除成功"));
    }

    /// <summary>
    /// 获取角色菜单
    /// </summary>
    [HttpGet("{id}/menus")]
    public async Task<ActionResult<ApiResponse<List<long>>>> GetRoleMenus(long id)
    {
        if (!await _db.Roles.AnyAsync(r => r.Id == id))
            return Ok(ApiResponse<List<long>>.Fail("角色不存在", 404));
        var menuIds = await _db.RoleMenus.Where(rm => rm.RoleId == id).Select(rm => rm.MenuId).ToListAsync();
        return Ok(ApiResponse<List<long>>.Success(menuIds));
    }

    /// <summary>
    /// 设置角色菜单（整表替换）
    /// </summary>
    [HasPermission(PermissionCodes.UserManage)]
    [HttpPut("{id}/menus")]
    public async Task<ActionResult<ApiResponse<bool>>> SetRoleMenus(long id, [FromBody] List<long> menuIds)
    {
        if (!await _db.Roles.AnyAsync(r => r.Id == id))
            return Ok(ApiResponse<bool>.Fail("角色不存在", 404));
        await ReplaceMenusAsync(id, menuIds ?? new List<long>());
        return Ok(ApiResponse<bool>.Success(true, "设置成功"));
    }

    // ---------- 私有 ----------

    /// <summary>校验保存请求里的编码/名称/权限码/数据规则，并归一化到 permissions、dataRules</summary>
    private static string? ValidateSaveDto(RoleSaveDto dto, string? code, List<string> permissions,
        ref List<(string ScopeKind, string ScopeMode, List<string> Values)> dataRules)
    {
        if (code != null)
        {
            var codeError = UserAdminRules.ValidateRoleCode(code);
            if (codeError != null) return codeError;
        }
        if (string.IsNullOrWhiteSpace(dto.RoleName)) return "请填写角色名称";

        var permissionError = UserAdminRules.ValidatePermissions(dto.Permissions, out var normalizedPermissions);
        if (permissionError != null) return permissionError;

        var ruleInputs = dto.DataRules?
            .Select(r => new UserAdminRules.DataRuleInput(r.ScopeKind, r.ScopeMode, r.AllowedValues)).ToList();
        var ruleError = UserAdminRules.ValidateDataRules(ruleInputs, out var normalizedRules);
        if (ruleError != null) return ruleError;

        permissions.AddRange(normalizedPermissions);
        dataRules = normalizedRules;
        return null;
    }

    private async Task<List<string>> CurrentPermissionsAsync()
        => (await _permissionService.GetAsync(CurrentUser.Id(HttpContext) ?? 0, HttpContext.RequestAborted)).Permissions;

    private async Task ReplaceMenusAsync(long roleId, List<long> menuIds)
    {
        var ids = menuIds.Distinct().ToList();
        var validIds = await _db.Menus.Where(m => ids.Contains(m.Id)).Select(m => m.Id).ToListAsync();

        // 改动涉及的发布（改动前后这个角色勾过的菜单挂的发布）：替换授权后要让发布范围与菜单授权保持一致
        var oldMenuIds = await _db.RoleMenus.Where(rm => rm.RoleId == roleId).Select(rm => rm.MenuId).ToListAsync();
        var publishIds = await Bi.Application.Portal.PortalMenuAccess.PublishIdsOfMenusAsync(_db, oldMenuIds.Concat(validIds));

        _db.RoleMenus.RemoveRange(_db.RoleMenus.Where(rm => rm.RoleId == roleId));
        foreach (var menuId in validIds)
            _db.RoleMenus.Add(new SysRoleMenu { RoleId = roleId, MenuId = menuId });
        await _db.SaveChangesAsync();

        foreach (var publishId in publishIds)
            await Bi.Application.Portal.PortalMenuAccess.SyncPublishRolesAsync(_db, publishId);
    }

    private static string? ToValuesJson((string ScopeKind, string ScopeMode, List<string> Values) rule)
        => rule.ScopeMode == "values" && rule.Values.Count > 0 ? JsonSerializer.Serialize(rule.Values) : null;

    private static RoleDetailDto ToDetail(SysRole role, List<long> menuIds, int userCount) => new()
    {
        Id = role.Id,
        RoleCode = role.RoleCode,
        RoleName = role.RoleName,
        Remark = role.Remark,
        SortOrder = role.SortOrder,
        IsEnabled = role.IsEnabled,
        CreatedAt = role.CreatedAt,
        IsPreset = PermissionCatalog.PresetRoles.Any(p => p.Code == role.RoleCode),
        UserCount = userCount,
        Permissions = PermissionCatalog.ParsePermissions(role.Permissions),
        MenuIds = menuIds,
        DataRules = role.DataRules.OrderBy(r => r.Id).Select(r => new DataRuleDto
        {
            Id = r.Id, ScopeKind = r.ScopeKind, ScopeMode = r.ScopeMode,
            AllowedValues = DataPermissionService.ParseValues(r.AllowedValues)
        }).ToList()
    };
}

public class RoleListItem
{
    public long Id { get; set; }
    public string RoleCode { get; set; } = string.Empty;
    public string RoleName { get; set; } = string.Empty;
    public string? Remark { get; set; }
    public int SortOrder { get; set; }
    public bool IsEnabled { get; set; }
    public DateTime CreatedAt { get; set; }
    public bool IsPreset { get; set; }
    public int DataRuleCount { get; set; }
    public int UserCount { get; set; }
    public List<string> Permissions { get; set; } = new();

    /// <summary>库里的 permissions 列原文（只在组装列表时用，不输出）</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? RawPermissions { get; set; }
}

public class RoleDetailDto
{
    public long Id { get; set; }
    public string RoleCode { get; set; } = string.Empty;
    public string RoleName { get; set; } = string.Empty;
    public string? Remark { get; set; }
    public int SortOrder { get; set; }
    public bool IsEnabled { get; set; }
    public DateTime CreatedAt { get; set; }
    public bool IsPreset { get; set; }
    public int UserCount { get; set; }
    public List<string> Permissions { get; set; } = new();
    public List<DataRuleDto> DataRules { get; set; } = new();
    public List<long> MenuIds { get; set; } = new();
}

public class DataRuleDto
{
    public long Id { get; set; }

    /// <summary>org=按机构, dept=按科室</summary>
    public string ScopeKind { get; set; } = "org";

    /// <summary>subtree=本机构及下级, self=仅本节点, values=指定取值</summary>
    public string ScopeMode { get; set; } = "subtree";

    /// <summary>scopeMode=values 时的取值；其它模式为空</summary>
    public List<string> AllowedValues { get; set; } = new();
}

public class RoleSaveDto
{
    public string RoleCode { get; set; } = string.Empty;
    public string RoleName { get; set; } = string.Empty;
    public string? Remark { get; set; }
    public int SortOrder { get; set; }
    public bool? IsEnabled { get; set; }

    /// <summary>功能权限码（不在目录里的会被拒绝）；更新时传 null 表示不改</summary>
    public List<string>? Permissions { get; set; }

    /// <summary>数据范围规则（整表替换）；更新时传 null 表示不改</summary>
    public List<DataRuleDto>? DataRules { get; set; }

    /// <summary>菜单授权（整表替换）；传 null 表示不改</summary>
    public List<long>? MenuIds { get; set; }
}
