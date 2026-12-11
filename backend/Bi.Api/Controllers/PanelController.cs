using Bi.Api.Models;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Bi.Api.Auth;
using Bi.Application.Params;
using Bi.Application.Permissions;

namespace Bi.Api.Controllers;

/// <summary>
/// 分析面板管理控制器
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
[Authorize]
[HasPermission(PermissionCodes.PanelView)]
public class PanelController : ControllerBase
{
    private readonly BiDbContext _db;

    public PanelController(BiDbContext db)
    {
        _db = db;
    }

    /// <summary>
    /// 获取面板列表
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<List<PanelDto>>>> GetList([FromQuery] string? panelType = null)
    {
        var query = _db.Panels.Include(p => p.Items).AsQueryable();
        if (!string.IsNullOrEmpty(panelType))
            query = query.Where(p => p.PanelType == panelType);

        var list = await query
            .OrderByDescending(p => p.CreatedAt)
            .Select(p => new PanelDto
            {
                Id = p.Id,
                Name = p.Name,
                PanelType = p.PanelType,
                ConfigJson = p.ConfigJson,
                Remark = p.Remark,
                ItemCount = p.Items.Count,
                CreatedAt = p.CreatedAt,
                UpdatedAt = p.UpdatedAt
            })
            .ToListAsync();
        return Ok(ApiResponse<List<PanelDto>>.Success(list));
    }

    /// <summary>
    /// 获取面板详情（含子项和图表信息）
    /// </summary>
    [HttpGet("{id}")]
    public async Task<ActionResult<ApiResponse<PanelDetailDto>>> GetById(long id)
    {
        var panel = await _db.Panels
            .Include(p => p.Items)
                .ThenInclude(i => i.Chart)
            .FirstOrDefaultAsync(p => p.Id == id);

        if (panel == null)
            return Ok(ApiResponse<PanelDetailDto>.Fail("面板不存在", 404));

        return Ok(ApiResponse<PanelDetailDto>.Success(new PanelDetailDto
        {
            Id = panel.Id,
            Name = panel.Name,
            PanelType = panel.PanelType,
            // 引用式参数（参数中心）：filterRoles 里的 {"param":"dept"} 在读取时补全成完整定义，
            // 设计器/预览/门户拿到的都是展开后的样子
            ConfigJson = await ParamFilterRef.ExpandAsync(_db, panel.ConfigJson),
            Remark = panel.Remark,
            Items = panel.Items.OrderBy(i => i.SortOrder).Select(i => new PanelItemDto
            {
                Id = i.Id,
                ChartId = i.ChartId,
                ChartName = i.Chart?.Name,
                ChartType = i.Chart?.ChartType,
                LayoutJson = i.LayoutJson,
                ScreenLayoutJson = i.ScreenLayoutJson,
                MobileLayoutJson = i.MobileLayoutJson,
                ConfigJson = i.ConfigJson,
                SortOrder = i.SortOrder
            }).ToList()
        }));
    }

    /// <summary>
    /// 新增面板
    /// </summary>
    [HasPermission(PermissionCodes.PanelDesign)]
    [HttpPost]
    public async Task<ActionResult<ApiResponse<long>>> Create([FromBody] PanelCreateDto dto)
    {
        var entity = new Panel
        {
            Name = dto.Name,
            PanelType = dto.PanelType,
            // 引用式参数：带 isGlobal 标记的筛选器还原成纯引用，定义只在参数中心存一份
            ConfigJson = ParamFilterRef.Compress(dto.ConfigJson),
            Remark = dto.Remark,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _db.Panels.Add(entity);
        await _db.SaveChangesAsync();
        return Ok(ApiResponse<long>.Success(entity.Id));
    }

    /// <summary>
    /// 更新面板（含子项）
    /// </summary>
    [HasPermission(PermissionCodes.PanelDesign)]
    [HttpPut("{id}")]
    public async Task<ActionResult<ApiResponse<bool>>> Update(long id, [FromBody] PanelUpdateDto dto)
    {
        var entity = await _db.Panels.Include(p => p.Items).FirstOrDefaultAsync(p => p.Id == id);
        if (entity == null)
            return Ok(ApiResponse<bool>.Fail("面板不存在", 404));

        entity.Name = dto.Name;
        entity.PanelType = dto.PanelType;
        // 引用式参数：带 isGlobal 标记的筛选器还原成纯引用
        entity.ConfigJson = ParamFilterRef.Compress(dto.ConfigJson);
        entity.Remark = dto.Remark;
        entity.UpdatedAt = DateTime.UtcNow;

        // 更新子项：先删后加
        if (dto.Items != null)
        {
            _db.PanelItems.RemoveRange(entity.Items);
            var items = dto.Items.Select((item, i) => new PanelItem
            {
                PanelId = entity.Id,
                ChartId = item.ChartId,
                LayoutJson = string.IsNullOrWhiteSpace(item.LayoutJson) ? "{}" : item.LayoutJson,
                // jsonb 列不接受空字符串：空白一律存 null（表示按电脑布局自动派生）
                ScreenLayoutJson = string.IsNullOrWhiteSpace(item.ScreenLayoutJson) ? null : item.ScreenLayoutJson,
                MobileLayoutJson = string.IsNullOrWhiteSpace(item.MobileLayoutJson) ? null : item.MobileLayoutJson,
                ConfigJson = string.IsNullOrWhiteSpace(item.ConfigJson) ? null : item.ConfigJson,
                SortOrder = item.SortOrder > 0 ? item.SortOrder : i,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            }).ToList();
            _db.PanelItems.AddRange(items);
        }

        await _db.SaveChangesAsync();
        return Ok(ApiResponse<bool>.Success(true));
    }

    /// <summary>
    /// 复制面板：名称、类型、配置、备注和全部卡片（三端布局、筛选绑定、排序）都带过去。
    /// 原图已经被删除的卡片不带过去（保存接口不校验图表是否存在，但外键会拒绝）。
    /// 发布记录、门户菜单按编号指向旧面板，新面板是新编号，不会被它们指到。
    /// </summary>
    [HasPermission(PermissionCodes.PanelDesign)]
    [HttpPost("{id}/copy")]
    public async Task<ActionResult<ApiResponse<PanelCopyResultDto>>> Copy(long id, [FromBody] PanelCopyDto? dto)
    {
        var source = await _db.Panels.Include(p => p.Items).FirstOrDefaultAsync(p => p.Id == id);
        if (source == null)
            return Ok(ApiResponse<PanelCopyResultDto>.Fail("面板不存在", 404));

        string name;
        if (string.IsNullOrWhiteSpace(dto?.Name))
        {
            name = await NextCopyNameAsync(source.Name);
        }
        else
        {
            name = dto.Name!.Trim();
            if (name.Length > MaxNameLength)
                return Ok(ApiResponse<PanelCopyResultDto>.Fail($"面板名称不能超过 {MaxNameLength} 个字符"));
        }

        // 只带走图还在的卡片
        var chartIds = source.Items.Where(i => i.ChartId.HasValue).Select(i => i.ChartId!.Value).Distinct().ToList();
        var existingChartIds = (await _db.Charts.AsNoTracking()
            .Where(c => chartIds.Contains(c.Id))
            .Select(c => c.Id)
            .ToListAsync())
            .ToHashSet();

        var now = DateTime.UtcNow;
        var copy = new Panel
        {
            Name = name,
            PanelType = source.PanelType,
            ConfigJson = source.ConfigJson,
            Remark = source.Remark,
            CreatedAt = now,
            UpdatedAt = now
        };
        var skipped = 0;
        foreach (var item in source.Items.OrderBy(i => i.SortOrder))
        {
            if (item.ChartId is null || !existingChartIds.Contains(item.ChartId.Value))
            {
                skipped++;
                continue;
            }
            copy.Items.Add(new PanelItem
            {
                ChartId = item.ChartId,
                LayoutJson = item.LayoutJson,
                ScreenLayoutJson = item.ScreenLayoutJson,
                MobileLayoutJson = item.MobileLayoutJson,
                ConfigJson = item.ConfigJson,
                SortOrder = item.SortOrder,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        _db.Panels.Add(copy);
        await _db.SaveChangesAsync();

        return Ok(ApiResponse<PanelCopyResultDto>.Success(new PanelCopyResultDto
        {
            Id = copy.Id,
            Name = copy.Name,
            ItemCount = copy.Items.Count,
            SkippedItems = skipped
        }));
    }

    /// <summary>面板名称列的最大长度（见 BiDbContext 里 bi_panel.name 的定义）</summary>
    private const int MaxNameLength = 100;

    /// <summary>给「 副本」和序号留出的位置：「 副本 999」一共 8 个字符</summary>
    private const int CopySuffixReserve = 8;

    /// <summary>
    /// 副本的默认名称：「原名 副本」；已经有同名的就依次用「原名 副本 2」「原名 副本 3」……
    /// 原名太长时先截短原名（给后缀留位置），保证不超过列宽、序号也不会被截掉。
    /// </summary>
    private async Task<string> NextCopyNameAsync(string sourceName)
    {
        var stem = sourceName.Trim();
        if (stem.Length > MaxNameLength - CopySuffixReserve)
            stem = stem[..(MaxNameLength - CopySuffixReserve)];
        var baseName = $"{stem} 副本";

        var taken = (await _db.Panels.AsNoTracking()
            .Where(p => p.Name.StartsWith(baseName))
            .Select(p => p.Name)
            .ToListAsync())
            .ToHashSet(StringComparer.Ordinal);

        if (!taken.Contains(baseName)) return baseName;
        for (var n = 2; n < 1000; n++)
        {
            var candidate = $"{baseName} {n}";
            if (!taken.Contains(candidate)) return candidate;
        }
        // 同一个面板复制了近千次：用一段随机串保证不重名（实际走不到这里）
        return $"{baseName} {Guid.NewGuid():N}"[..MaxNameLength];
    }

    /// <summary>
    /// 删除面板
    /// </summary>
    [HasPermission(PermissionCodes.PanelDesign)]
    [HttpDelete("{id}")]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(long id)
    {
        var entity = await _db.Panels.Include(p => p.Items).FirstOrDefaultAsync(p => p.Id == id);
        if (entity == null)
            return Ok(ApiResponse<bool>.Fail("面板不存在", 404));

        _db.PanelItems.RemoveRange(entity.Items);
        _db.Panels.Remove(entity);
        await _db.SaveChangesAsync();
        return Ok(ApiResponse<bool>.Success(true));
    }
}

