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
/// 组织架构管理控制器：查看对所有登录用户开放（选所属机构、配数据范围都要用），增删改需要"组织机构"权限。
/// 每个节点的"业务取值"是该机构/科室在业务数据里的编码或名称，角色的数据范围规则靠它做行级过滤。
/// </summary>
[ApiController]
[Route("api/v1/orgs")]
[Authorize]
public class OrgController : ControllerBase
{
    private const int MaxDataValues = 500;

    private readonly BiDbContext _db;

    public OrgController(BiDbContext db)
    {
        _db = db;
    }

    /// <summary>
    /// 获取组织树
    /// </summary>
    [HttpGet("tree")]
    public async Task<IActionResult> GetOrgTree()
    {
        var allOrgs = await LoadAsync();
        var tree = BuildTree(allOrgs, 0, new HashSet<long>());
        return Ok(new { code = 0, message = "success", data = tree });
    }

    /// <summary>
    /// 获取组织列表（平铺）
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetOrgList()
    {
        var list = (await LoadAsync()).Select(ToItem).ToList();
        return Ok(new { code = 0, message = "success", data = list });
    }

    /// <summary>
    /// 创建组织
    /// </summary>
    [HasPermission(PermissionCodes.OrgManage)]
    [HttpPost]
    public async Task<IActionResult> CreateOrg([FromBody] OrgCreateDto dto)
    {
        var code = (dto.OrgCode ?? string.Empty).Trim();
        var name = (dto.OrgName ?? string.Empty).Trim();
        if (code.Length is 0 or > 64) return BadRequest(new { code = 400, message = "组织编码不能为空，且不超过 64 个字符" });
        if (name.Length is 0 or > 64) return BadRequest(new { code = 400, message = "组织名称不能为空，且不超过 64 个字符" });
        if (dto.ParentId < 0) return BadRequest(new { code = 400, message = "上级组织不合法" });
        if (dto.ParentId > 0 && !await _db.Orgs.AnyAsync(o => o.Id == dto.ParentId))
            return BadRequest(new { code = 400, message = "上级组织不存在" });
        var values = NormalizeValues(dto.DataValues, out var valueError);
        if (valueError != null) return BadRequest(new { code = 400, message = valueError });
        if (await _db.Orgs.AnyAsync(o => o.OrgCode == code))
            return BadRequest(new { code = 400, message = "组织编码已存在" });

        var org = new SysOrg
        {
            OrgCode = code,
            OrgName = name,
            ParentId = dto.ParentId,
            OrgType = string.IsNullOrWhiteSpace(dto.OrgType) ? "dept" : dto.OrgType!.Trim(),
            SortOrder = dto.SortOrder,
            IsEnabled = dto.IsEnabled ?? true,
            Remark = dto.Remark,
            DataValues = values.Count > 0 ? JsonSerializer.Serialize(values) : null,
            CreatedAt = DateTime.UtcNow
        };
        _db.Orgs.Add(org);
        await _db.SaveChangesAsync();
        return Ok(new { code = 0, message = "创建成功", data = new { id = org.Id } });
    }

    /// <summary>
    /// 更新组织（编码不能改；传 dataValues 才改业务取值，传 null 表示不动）
    /// </summary>
    [HasPermission(PermissionCodes.OrgManage)]
    [HttpPut("{id}")]
    public async Task<IActionResult> UpdateOrg(long id, [FromBody] OrgCreateDto dto)
    {
        var org = await _db.Orgs.FindAsync(id);
        if (org == null) return NotFound(new { code = 404, message = "组织不存在" });

        var name = (dto.OrgName ?? string.Empty).Trim();
        if (name.Length is 0 or > 64) return BadRequest(new { code = 400, message = "组织名称不能为空，且不超过 64 个字符" });
        if (dto.ParentId == id) return BadRequest(new { code = 400, message = "上级组织不能是自己" });
        if (dto.ParentId != org.ParentId)
        {
            // 换上级时不能形成环：沿着新上级往上走，不能走回自己
            if (dto.ParentId > 0 && !await _db.Orgs.AnyAsync(o => o.Id == dto.ParentId))
                return BadRequest(new { code = 400, message = "上级组织不存在" });
            var parents = await _db.Orgs.AsNoTracking().Select(o => new { o.Id, o.ParentId }).ToListAsync();
            var byId = parents.ToDictionary(p => p.Id, p => p.ParentId);
            var cursor = dto.ParentId;
            var guard = 0;
            while (cursor > 0 && guard++ <= parents.Count)
            {
                if (cursor == id) return BadRequest(new { code = 400, message = "不能把组织移到它自己的下级下面" });
                if (!byId.TryGetValue(cursor, out var parent)) break;
                cursor = parent;
            }
        }
        var values = NormalizeValues(dto.DataValues, out var valueError);
        if (valueError != null) return BadRequest(new { code = 400, message = valueError });

        org.OrgName = name;
        org.ParentId = dto.ParentId;
        org.OrgType = string.IsNullOrWhiteSpace(dto.OrgType) ? org.OrgType : dto.OrgType!.Trim();
        org.SortOrder = dto.SortOrder;
        org.IsEnabled = dto.IsEnabled ?? org.IsEnabled;
        org.Remark = dto.Remark;
        if (dto.DataValues != null) org.DataValues = values.Count > 0 ? JsonSerializer.Serialize(values) : null;
        org.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { code = 0, message = "更新成功" });
    }

    /// <summary>
    /// 删除组织
    /// </summary>
    [HasPermission(PermissionCodes.OrgManage)]
    [HttpDelete("{id}")]
    public async Task<IActionResult> DeleteOrg(long id)
    {
        var org = await _db.Orgs.FindAsync(id);
        if (org == null) return NotFound(new { code = 404, message = "组织不存在" });

        if (await _db.Orgs.AnyAsync(o => o.ParentId == id))
            return BadRequest(new { code = 400, message = "请先删除子组织" });
        if (await _db.SysUsers.AnyAsync(u => u.OrgId == id))
            return BadRequest(new { code = 400, message = "该组织下还有用户" });

        _db.Orgs.Remove(org);
        await _db.SaveChangesAsync();
        return Ok(new { code = 0, message = "删除成功" });
    }

    // ---------- 私有 ----------

    private Task<List<SysOrg>> LoadAsync() => _db.Orgs.AsNoTracking().OrderBy(o => o.SortOrder).ThenBy(o => o.Id).ToListAsync();

    private static object ToItem(SysOrg o) => new
    {
        o.Id, o.OrgCode, o.OrgName, o.ParentId, o.OrgType, o.SortOrder, o.IsEnabled, o.Remark,
        DataValues = DataPermissionService.ParseValues(o.DataValues)
    };

    private List<object> BuildTree(List<SysOrg> orgs, long parentId, HashSet<long> path)
    {
        var result = new List<object>();
        foreach (var org in orgs.Where(o => o.ParentId == parentId))
        {
            if (!path.Add(org.Id)) continue;   // 数据里如果有环，避免无限递归
            var children = BuildTree(orgs, org.Id, path);
            path.Remove(org.Id);
            result.Add(new
            {
                org.Id, org.OrgCode, org.OrgName, org.ParentId, org.OrgType, org.SortOrder, org.IsEnabled, org.Remark,
                DataValues = DataPermissionService.ParseValues(org.DataValues),
                Children = children
            });
        }
        return result;
    }

    /// <summary>业务取值：去空白、去空、去重（不区分大小写）</summary>
    private static List<string> NormalizeValues(List<string>? values, out string? error)
    {
        error = null;
        var result = new List<string>();
        if (values == null) return result;
        foreach (var raw in values)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var value = raw.Trim();
            if (value.Length > 200)
            {
                error = "业务取值单个不能超过 200 个字符";
                return new List<string>();
            }
            if (!result.Contains(value, StringComparer.OrdinalIgnoreCase)) result.Add(value);
        }
        if (result.Count > MaxDataValues)
        {
            error = $"业务取值不能超过 {MaxDataValues} 个";
            return new List<string>();
        }
        return result;
    }
}

public class OrgCreateDto
{
    public string OrgCode { get; set; } = string.Empty;
    public string OrgName { get; set; } = string.Empty;
    public long ParentId { get; set; }

    /// <summary>company / dept / group</summary>
    public string? OrgType { get; set; }
    public int SortOrder { get; set; }
    public bool? IsEnabled { get; set; }
    public string? Remark { get; set; }

    /// <summary>该机构/科室在业务数据里的取值（编码或名称）；传 null 表示不改</summary>
    public List<string>? DataValues { get; set; }
}
