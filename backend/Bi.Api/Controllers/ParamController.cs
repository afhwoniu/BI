using Bi.Api.Auth;
using Bi.Api.Models;
using Bi.Application.Charts;
using Bi.Application.Params;
using Bi.Application.Permissions;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bi.Api.Controllers;

/// <summary>
/// 参数中心控制器：筛选参数统一定义（编码、名称、控件、默认值、值域来源）。
/// 面板/报表/门户的筛选器按编码引用它；列表任何登录用户可读（设计器挑参数、面板筛选栏都要用），
/// 增删改要"管理参数"；对照表查看要"查看参数"、保存要"设计数据集"。
/// </summary>
[ApiController]
[Route("api/v1/params")]
[Authorize]
public class ParamController : ControllerBase
{
    private static readonly string[] ValidRoles = { "time", "org", "dept", "doctor", "patient", "custom" };
    private static readonly string[] ValidControlTypes = { "input", "select", "date", "daterange" };

    private readonly BiDbContext _db;
    private readonly ParamOptionsResolver _optionsResolver;

    public ParamController(BiDbContext db, ParamOptionsResolver optionsResolver)
    {
        _db = db;
        _optionsResolver = optionsResolver;
    }

    /// <summary>参数定义列表（登录即可；设计器与筛选栏用）。停用的也返回，前端置灰</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<List<ParamDefDto>>>> GetList()
    {
        var defs = await _db.ParamDefs.AsNoTracking()
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Id)
            .ToListAsync();
        var result = new List<ParamDefDto>();
        foreach (var d in defs)
        {
            var dto = ToDto(d);
            // 引用计数只在列表页的删除提示里用：一条扫描面板/报表/菜单，代价可接受（jsonb 列取回内存判断）
            dto.Referenced = await ParamFilterRef.CountReferencesAsync(_db, d.Code) > 0;
            result.Add(dto);
        }
        return Ok(ApiResponse<List<ParamDefDto>>.Success(result));
    }

    /// <summary>新建参数定义</summary>
    [HasPermission(PermissionCodes.ParamManage)]
    [HttpPost]
    public async Task<ActionResult<ApiResponse<long>>> Create([FromBody] ParamDefSaveDto dto)
    {
        var error = await ValidateSaveAsync(dto, existingId: null);
        if (error != null) return Ok(ApiResponse<long>.Fail(error));

        var entity = new BiParamDef
        {
            Code = dto.Code.Trim(),
            Name = dto.Name.Trim(),
            Role = NormalizeRole(dto.Role),
            ControlType = dto.ControlType.Trim().ToLowerInvariant(),
            IsRequired = dto.Required,
            IsMulti = dto.Multi,
            DefaultSource = BlankToNull(dto.DefaultSource),
            DefaultValue = BlankToNull(dto.DefaultValue),
            OptionsConfig = BlankToNull(dto.OptionsConfig),
            SortOrder = dto.SortOrder,
            IsEnabled = dto.IsEnabled,
            IsPreset = false,
            Remark = BlankToNull(dto.Remark),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _db.ParamDefs.Add(entity);
        await _db.SaveChangesAsync();
        return Ok(ApiResponse<long>.Success(entity.Id));
    }

    /// <summary>修改参数定义（预置参数的编码/角色不可改；改完所有引用处自动跟着变）</summary>
    [HasPermission(PermissionCodes.ParamManage)]
    [HttpPut("{id:long}")]
    public async Task<ActionResult<ApiResponse<bool>>> Update(long id, [FromBody] ParamDefSaveDto dto)
    {
        var entity = await _db.ParamDefs.FirstOrDefaultAsync(p => p.Id == id);
        if (entity == null) return Ok(ApiResponse<bool>.Fail("参数不存在", 404));

        var error = await ValidateSaveAsync(dto, existingId: id);
        if (error != null) return Ok(ApiResponse<bool>.Fail(error));
        if (entity.IsPreset && !string.Equals(entity.Code, dto.Code.Trim(), StringComparison.Ordinal))
            return Ok(ApiResponse<bool>.Fail("预置参数的编码不可修改"));
        if (entity.IsPreset && !string.Equals(entity.Role, NormalizeRole(dto.Role), StringComparison.OrdinalIgnoreCase))
            return Ok(ApiResponse<bool>.Fail("预置参数的语义角色不可修改"));

        entity.Name = dto.Name.Trim();
        entity.Role = NormalizeRole(dto.Role);
        entity.ControlType = dto.ControlType.Trim().ToLowerInvariant();
        entity.IsRequired = dto.Required;
        entity.IsMulti = dto.Multi;
        entity.DefaultSource = BlankToNull(dto.DefaultSource);
        entity.DefaultValue = BlankToNull(dto.DefaultValue);
        entity.OptionsConfig = BlankToNull(dto.OptionsConfig);
        entity.SortOrder = dto.SortOrder;
        entity.IsEnabled = dto.IsEnabled;
        entity.Remark = BlankToNull(dto.Remark);
        entity.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(ApiResponse<bool>.Success(true));
    }

    /// <summary>删除参数定义（预置的、被面板/报表/门户引用的不能删）</summary>
    [HasPermission(PermissionCodes.ParamManage)]
    [HttpDelete("{id:long}")]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(long id)
    {
        var entity = await _db.ParamDefs.FirstOrDefaultAsync(p => p.Id == id);
        if (entity == null) return Ok(ApiResponse<bool>.Fail("参数不存在", 404));
        if (entity.IsPreset) return Ok(ApiResponse<bool>.Fail($"预置参数「{entity.Name}」不可删除（可以停用）"));

        var refs = await ParamFilterRef.CountReferencesAsync(_db, entity.Code);
        if (refs > 0)
            return Ok(ApiResponse<bool>.Fail($"参数「{entity.Name}」被 {refs} 个面板/报表/门户菜单引用，先取消引用或改为停用"));

        _db.ParamDefs.Remove(entity);
        await _db.SaveChangesAsync();
        return Ok(ApiResponse<bool>.Success(true));
    }

    /// <summary>
    /// 参数取值（下拉选项）。?code=参数编码；父参数取值用 ?f.编码=值1,值2 传（级联，如选了院区再取科室）。
    /// 登录即可（只读账号看面板也要用）；受数据范围限制的账号按数据集声明的机构/科室列过滤。
    /// </summary>
    [HttpGet("options")]
    public async Task<ActionResult<ApiResponse<List<ParamOption>>>> GetOptions([FromQuery] string? code)
    {
        var def = await _db.ParamDefs.AsNoTracking().FirstOrDefaultAsync(p => p.Code == code);
        if (def == null) return Ok(ApiResponse<List<ParamOption>>.Fail("参数不存在", 404));
        if (!def.IsEnabled) return Ok(ApiResponse<List<ParamOption>>.Fail("参数已停用"));

        try
        {
            var options = await _optionsResolver.ResolveAsync(def, CollectParentValues(), CurrentUser.Id(HttpContext),
                requirePublicOptions: false, ct: HttpContext.RequestAborted);
            return Ok(ApiResponse<List<ParamOption>>.Success(options));
        }
        catch (ParamOptionsException ex)
        {
            return Ok(ApiResponse<List<ParamOption>>.Fail(ex.Message));
        }
        catch (BusinessSqlRejectException ex)
        {
            return Ok(ApiResponse<List<ParamOption>>.Fail(ex.Message));
        }
        catch (Exception ex)
        {
            return Ok(ApiResponse<List<ParamOption>>.Fail($"取值失败: {ex.Message}"));
        }
    }

    /// <summary>
    /// 参数 × 数据集 对照表：哪些数据集接得住哪些参数。自动来源与查询时的解析顺序一致（参数映射 → 机构/科室列 → 第一个日期字段），
    /// 没配又没有自动来源的格子是红的——一眼看出哪里要补落点。
    /// </summary>
    [HasPermission(PermissionCodes.ParamView)]
    [HttpGet("field-matrix")]
    public async Task<ActionResult<ApiResponse<List<FieldMatrixRow>>>> GetFieldMatrix()
    {
        var defs = await _db.ParamDefs.AsNoTracking()
            .Where(p => p.IsEnabled).OrderBy(p => p.SortOrder).ThenBy(p => p.Id)
            .ToListAsync();
        var datasets = await _db.Datasets.AsNoTracking()
            .Include(d => d.Fields)
            .OrderBy(d => d.Id)
            .ToListAsync();

        var rows = datasets.Select(ds =>
        {
            var map = DatasetParamMap.Parse(ds.ParamSchema);
            var permissionMap = PermissionFieldMap.Parse(ds.PermissionFields);
            var calcNames = DatasetCalcFields.Parse(ds.CalcFields).Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var columns = ds.Fields.Select(f => f.FieldName).Concat(calcNames).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var defaultTimeField = ds.Fields
                .FirstOrDefault(f => string.Equals(f.Role, "date", StringComparison.OrdinalIgnoreCase))?.FieldName;

            var cells = defs.Select(def =>
            {
                var explicitField = map.FieldFor(def.Code);
                string? auto = null;
                var field = explicitField;
                if (field != null && !columns.Contains(field)) field = null; // 映射指向的列已不存在：按没配处理
                if (field == null)
                {
                    switch (def.Role)
                    {
                        case "time":
                            field = defaultTimeField;
                            auto = field != null ? "date" : null;
                            break;
                        case "org":
                            field = permissionMap.Org;
                            auto = field != null ? "org" : null;
                            break;
                        case "dept":
                            field = permissionMap.Dept;
                            auto = field != null ? "dept" : null;
                            break;
                    }
                    if (field != null && !columns.Contains(field)) { field = null; auto = null; }
                }
                else
                {
                    auto = "paramMap";
                }
                return new FieldMatrixCell { Code = def.Code, Field = field, Auto = auto };
            }).ToList();

            return new FieldMatrixRow
            {
                DatasetId = ds.Id,
                DatasetName = ds.Name,
                HasSqlParams = DatasetSqlParamDef.HasSqlParams(ds.SqlParams),
                Fields = ds.Fields
                    .OrderBy(f => f.SortOrder).ThenBy(f => f.Id)
                    .Select(f => new FieldMatrixField { Name = f.FieldName, Alias = f.FieldAlias, Role = f.Role })
                    .Concat(calcNames.Select(n => new FieldMatrixField { Name = n, Role = "calc" }))
                    .ToList(),
                Cells = cells
            };
        }).ToList();

        return Ok(ApiResponse<List<FieldMatrixRow>>.Success(rows));
    }

    /// <summary>保存某个数据集的参数映射（对照表格子里直接改）。要"设计数据集"权限；字段必须是该数据集的输出列</summary>
    [HasPermission(PermissionCodes.DatasetDesign)]
    [HttpPut("field-matrix/{datasetId:long}")]
    public async Task<ActionResult<ApiResponse<bool>>> SaveFieldMatrix(long datasetId, [FromBody] FieldMatrixSaveDto dto)
    {
        var dataset = await _db.Datasets.Include(d => d.Fields).FirstOrDefaultAsync(d => d.Id == datasetId);
        if (dataset == null) return Ok(ApiResponse<bool>.Fail("数据集不存在", 404));

        var calcNames = DatasetCalcFields.Parse(dataset.CalcFields).Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var columns = dataset.Fields.Select(f => f.FieldName).Concat(calcNames).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var enabledCodes = (await _db.ParamDefs.AsNoTracking().Where(p => p.IsEnabled).Select(p => p.Code).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in dto.Mappings)
        {
            if (!enabledCodes.Contains(cell.Code))
                return Ok(ApiResponse<bool>.Fail($"参数 \"{cell.Code}\" 不存在或已停用"));
            var field = cell.Field?.Trim();
            if (string.IsNullOrWhiteSpace(field)) continue; // 空 = 清掉
            if (!SqlIdentifier.IsValidName(field))
                return Ok(ApiResponse<bool>.Fail($"字段名 \"{field}\" 不合法"));
            if (!columns.Contains(field))
                return Ok(ApiResponse<bool>.Fail($"字段 \"{field}\" 不是数据集「{dataset.Name}」的输出列，请先同步字段或改选其他列"));
            entries[cell.Code] = field;
        }

        // 只存非空的映射（DatasetParamMap 的形状：{"roles":[{"key":"dept","field":"dept_name"}]}）
        dataset.ParamSchema = entries.Count == 0
            ? null
            : System.Text.Json.JsonSerializer.Serialize(new
            {
                roles = entries.OrderBy(kv => kv.Key).Select(kv => new { key = kv.Key, field = kv.Value })
            });
        dataset.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(ApiResponse<bool>.Success(true));
    }

    // ---------- 私有 ----------

    /// <summary>保存校验：编码、名称、角色、控件、默认值规则、值域配置。existingId 非空时编码查重要排除自己</summary>
    private async Task<string?> ValidateSaveAsync(ParamDefSaveDto dto, long? existingId)
    {
        var code = (dto.Code ?? string.Empty).Trim();
        if (!ParamOptionsConfig.IsValidParamCode(code))
            return "参数编码不合法：字母开头的字母数字下划线，最长 64 个字符";
        if (string.IsNullOrWhiteSpace(dto.Name)) return "参数名称不能为空";
        if (dto.Name.Trim().Length > 100) return "参数名称过长（最多 100 个字符）";
        if (!ValidRoles.Contains(NormalizeRole(dto.Role))) return $"语义角色 \"{dto.Role}\" 不在支持范围";
        if (!ValidControlTypes.Contains(dto.ControlType?.Trim().ToLowerInvariant() ?? ""))
            return $"控件类型 \"{dto.ControlType}\" 不在支持范围";

        var source = BlankToNull(dto.DefaultSource);
        if (source != null && !ParamDefaultValue.Sources.Contains(source, StringComparer.OrdinalIgnoreCase))
            return $"默认值规则 \"{source}\" 不在支持范围";

        // 编码查重（新名与旧名都要查，避免和参数中心的引用对不上）
        var codeTaken = await _db.ParamDefs.AsNoTracking()
            .AnyAsync(p => p.Code == code && (existingId == null || p.Id != existingId));
        if (codeTaken) return $"参数编码 \"{code}\" 已存在";

        var optionsError = ParamOptionsConfig.Validate(dto.OptionsConfig);
        if (optionsError != null) return optionsError;

        // 数据集来源：数据集必须存在
        var cfg = ParamOptionsConfig.Parse(dto.OptionsConfig);
        if (cfg is { Source: "datasetField" or "datasetColumns" })
        {
            var dsExists = await _db.Datasets.AsNoTracking().AnyAsync(d => d.Id == cfg.DatasetId);
            if (!dsExists) return "值域数据集不存在";
        }
        return null;
    }

    private static string NormalizeRole(string? role)
    {
        var value = (role ?? "custom").Trim().ToLowerInvariant();
        return ValidRoles.Contains(value) ? value : "custom";
    }

    private static string? BlankToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>把查询串里 f.开头的键收集成父参数取值（值按逗号拆）</summary>
    private Dictionary<string, List<string>> CollectParentValues()
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, values) in Request.Query)
        {
            if (!key.StartsWith("f.", StringComparison.Ordinal)) continue;
            var code = key[2..];
            if (code.Length == 0) continue;
            var vals = values
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .SelectMany(v => v.Split(','))
                .Select(v => v.Trim())
                .Where(v => v.Length > 0)
                .ToList();
            if (vals.Count > 0) result[code] = vals;
        }
        return result;
    }

    private static ParamDefDto ToDto(BiParamDef d) => new()
    {
        Id = d.Id,
        Code = d.Code,
        Name = d.Name,
        Role = d.Role,
        ControlType = d.ControlType,
        Required = d.IsRequired,
        Multi = d.IsMulti,
        DefaultSource = d.DefaultSource,
        DefaultValue = d.DefaultValue,
        Options = ParamOptionsConfig.Parse(d.OptionsConfig),
        SortOrder = d.SortOrder,
        IsEnabled = d.IsEnabled,
        IsPreset = d.IsPreset,
        Remark = d.Remark,
    };
}
