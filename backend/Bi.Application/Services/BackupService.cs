using System.Text.Json;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Bi.Application.Services;

/// <summary>
/// 备份还原服务接口
/// </summary>
public interface IBackupService
{
    /// <summary>
    /// 导出所有配置
    /// </summary>
    Task<BackupData> ExportAsync();

    /// <summary>
    /// 导入配置
    /// </summary>
    Task<ImportResult> ImportAsync(BackupData data, bool overwrite = false);
}

/// <summary>
/// 备份数据结构
/// </summary>
public class BackupData
{
    public string Version { get; set; } = "1.0";
    public DateTime ExportedAt { get; set; } = DateTime.Now;
    public List<DatasourceBackup> Datasources { get; set; } = new();
    public List<DatasetBackup> Datasets { get; set; } = new();
    public List<ChartBackup> Charts { get; set; } = new();
    public List<PanelBackup> Panels { get; set; } = new();
    public List<MenuBackup> Menus { get; set; } = new();
    public List<KpiCategoryBackup> KpiCategories { get; set; } = new();
    public List<KpiDefinitionBackup> KpiDefinitions { get; set; } = new();

    /// <summary>门户的发布记录（2026-12 起）：不带令牌和访问密码，导入时重新生成令牌</summary>
    public List<PublishBackup> Publishes { get; set; } = new();

    /// <summary>门户菜单的角色授权（2026-12 起）：按角色编码匹配，库里没有这个角色就跳过</summary>
    public List<RoleMenuAuthBackup> RoleMenuAuths { get; set; } = new();

    /// <summary>参数中心的参数定义（2026-12 起）：按编码匹配，已存在且 overwrite 才覆盖</summary>
    public List<ParamDefBackup> Params { get; set; } = new();
}

/// <summary>
/// 导入结果
/// </summary>
public class ImportResult
{
    public bool Success { get; set; }
    public string? Message { get; set; }
    public int DatasourcesImported { get; set; }
    public int DatasetsImported { get; set; }
    public int ChartsImported { get; set; }
    public int PanelsImported { get; set; }
    public int MenusImported { get; set; }
    public int KpiCategoriesImported { get; set; }
    public int KpiDefinitionsImported { get; set; }
    public int PublishesImported { get; set; }
    public int RoleMenusImported { get; set; }
    public int ParamsImported { get; set; }

    /// <summary>导入时跳过的内容说明（对象不在、角色不在等），拼进结果消息</summary>
    public List<string> Skipped { get; } = new();
}

// 备份实体类
public class DatasourceBackup
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string ConnString { get; set; } = "";
    public string? Remark { get; set; }
    public bool IsEnabled { get; set; }
}

public class DatasetBackup
{
    public string Name { get; set; } = "";
    public string DatasourceName { get; set; } = "";
    public string SqlText { get; set; } = "";
    public string? ParamsJson { get; set; }
    public string? Remark { get; set; }
    public List<DatasetFieldBackup> Fields { get; set; } = new();

    /// <summary>SQL 参数定义（参数中心·值域级联用）</summary>
    public string? SqlParams { get; set; }

    /// <summary>允许匿名门户取值（参数中心的下拉选项用）</summary>
    public bool IsPublicOptions { get; set; }
}

/// <summary>参数中心的参数定义备份：按编码匹配（编码即引用，比编号稳）</summary>
public class ParamDefBackup
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Role { get; set; } = "custom";
    public string ControlType { get; set; } = "daterange";
    public bool Required { get; set; }
    public bool Multi { get; set; }
    public string? DefaultSource { get; set; }
    public string? DefaultValue { get; set; }

    /// <summary>值域来源配置 JSON；数据集来源的 datasetId 导入时按 OptionsDatasetName 映射成新编号，映射不上跳过</summary>
    public string? OptionsConfig { get; set; }

    /// <summary>值域数据集的名称（导出时从 datasetId 解析；导入时按名字映射成新库的编号）</summary>
    public string? OptionsDatasetName { get; set; }

    public int SortOrder { get; set; }
    public bool IsEnabled { get; set; } = true;
    public bool IsPreset { get; set; }
    public string? Remark { get; set; }
}

public class DatasetFieldBackup
{
    public string FieldName { get; set; } = "";
    public string? FieldAlias { get; set; }
    public string DataType { get; set; } = "";
    public string Role { get; set; } = "";
    public string? AggType { get; set; }
    public int SortOrder { get; set; }
}

public class ChartBackup
{
    public string Name { get; set; } = "";
    public string DatasetName { get; set; } = "";
    public string ChartType { get; set; } = "";
    public string ConfigJson { get; set; } = "{}";
    public string? Remark { get; set; }
    public string? Category { get; set; }
}

public class PanelBackup
{
    public string Name { get; set; } = "";
    public string PanelType { get; set; } = "";
    public string? ConfigJson { get; set; }
    public string? Remark { get; set; }
    public List<PanelItemBackup> Items { get; set; } = new();
}

public class PanelItemBackup
{
    public string? ChartName { get; set; }
    public string LayoutJson { get; set; } = "{}";
    public string? ScreenLayoutJson { get; set; }
    public string? MobileLayoutJson { get; set; }
    public string? ConfigJson { get; set; }
    public int SortOrder { get; set; }
}

/// <summary>
/// 门户菜单的备份。ExportId / ParentExportId 是备份文件内部的序号（树形结构靠它还原；
/// 菜单在不同库里编号会变，不能拿编号当关联）。旧版备份没有这些字段，按旧字段还原成目录或链接。
/// </summary>
public class MenuBackup
{
    public string Name { get; set; } = "";
    public string? ParentName { get; set; }
    public string? Icon { get; set; }
    public string? Path { get; set; }
    public int SortOrder { get; set; }
    public bool IsEnabled { get; set; }

    /// <summary>备份文件内部的序号（角色授权靠它指到菜单）</summary>
    public int ExportId { get; set; }

    /// <summary>父菜单在备份文件里的序号（0 = 顶级）</summary>
    public int ParentExportId { get; set; }

    /// <summary>菜单类型：folder / link / publish / screen（旧备份没有 = 按有无 Path 还原）</summary>
    public string? MenuType { get; set; }

    public string? LinkUrl { get; set; }

    /// <summary>挂的发布在 Publishes 列表里的序号（-1 或越界 = 没挂）</summary>
    public int PublishIndex { get; set; } = -1;

    /// <summary>门户筛选组（参数中心）：这项菜单的筛选栏显示哪些参数编码</summary>
    public List<string>? ParamCodes { get; set; }

    public string? Remark { get; set; }
}

/// <summary>
/// 门户发布记录的备份：令牌和访问密码不进备份（令牌导入时重新生成；密码不迁库，导入后按需重设）。
/// 私有发布的可见人与发布人绑定，跨库没有意义，导入时跳过。
/// </summary>
public class PublishBackup
{
    public string Title { get; set; } = "";
    public string ObjectType { get; set; } = "";
    public string ObjectName { get; set; } = "";
    public string AccessScope { get; set; } = "private";

    /// <summary>允许访问的角色编码列表（按编码匹配，比编号稳）</summary>
    public List<string> AllowedRoleCodes { get; set; } = new();

    public bool IsEnabled { get; set; } = true;
    public DateTime? ExpireAt { get; set; }
    public string? Remark { get; set; }
}

/// <summary>门户菜单的角色授权备份：角色按编码、菜单按备份序号</summary>
public class RoleMenuAuthBackup
{
    public string RoleCode { get; set; } = "";
    public int MenuExportId { get; set; }
}

public class KpiCategoryBackup
{
    public string Name { get; set; } = "";
    public string? ParentName { get; set; }
    public string? Description { get; set; }
    public int SortOrder { get; set; }
}

public class KpiDefinitionBackup
{
    public string Name { get; set; } = "";
    public string CategoryName { get; set; } = "";
    public string? Description { get; set; }
    public string? Formula { get; set; }
    public string? SqlTemplate { get; set; }
    public string? Unit { get; set; }
    public string? Tags { get; set; }
}

/// <summary>
/// 备份还原服务实现
/// </summary>
public class BackupService : IBackupService
{
    private readonly BiDbContext _db;
    private readonly ILogger<BackupService> _logger;
    private readonly ManagementDbOptions _management;

    public BackupService(BiDbContext db, ILogger<BackupService> logger, ManagementDbOptions management)
    {
        _db = db;
        _logger = logger;
        _management = management;
    }

    public async Task<BackupData> ExportAsync()
    {
        var data = new BackupData { ExportedAt = DateTime.Now };

        // 导出数据源
        var datasources = await _db.Datasources.ToListAsync();
        data.Datasources = datasources.Select(d => new DatasourceBackup
        {
            Name = d.Name,
            Type = d.Type,
            ConnString = d.ConnString,
            Remark = d.Remark,
            IsEnabled = d.IsEnabled
        }).ToList();

        // 导出数据集
        var datasets = await _db.Datasets.Include(d => d.Datasource).Include(d => d.Fields).ToListAsync();
        data.Datasets = datasets.Select(d => new DatasetBackup
        {
            Name = d.Name,
            DatasourceName = d.Datasource?.Name ?? "",
            SqlText = d.SqlText,
            ParamsJson = d.ParamSchema,
            SqlParams = d.SqlParams,
            IsPublicOptions = d.IsPublicOptions,
            Remark = d.Remark,
            Fields = d.Fields.Select(f => new DatasetFieldBackup
            {
                FieldName = f.FieldName,
                FieldAlias = f.FieldAlias,
                DataType = f.DataType,
                Role = f.Role,
                AggType = f.AggType,
                SortOrder = f.SortOrder
            }).ToList()
        }).ToList();

        // 导出参数定义（参数中心）；数据集来源的值域把 datasetId 解析成数据集名，导入时按名字映射回来
        var datasetNameById = datasets.ToDictionary(d => d.Id, d => d.Name);
        data.Params = (await _db.ParamDefs.OrderBy(p => p.SortOrder).ToListAsync()).Select(p =>
        {
            var cfg = Bi.Application.Params.ParamOptionsConfig.Parse(p.OptionsConfig);
            return new ParamDefBackup
            {
                Code = p.Code,
                Name = p.Name,
                Role = p.Role,
                ControlType = p.ControlType,
                Required = p.IsRequired,
                Multi = p.IsMulti,
                DefaultSource = p.DefaultSource,
                DefaultValue = p.DefaultValue,
                OptionsConfig = p.OptionsConfig,
                OptionsDatasetName = cfg?.DatasetId is > 0 ? datasetNameById.GetValueOrDefault(cfg.DatasetId.Value) : null,
                SortOrder = p.SortOrder,
                IsEnabled = p.IsEnabled,
                IsPreset = p.IsPreset,
                Remark = p.Remark
            };
        }).ToList();

        // 导出图表
        var charts = await _db.Charts.Include(c => c.Dataset).ToListAsync();
        data.Charts = charts.Select(c => new ChartBackup
        {
            Name = c.Name,
            DatasetName = c.Dataset?.Name ?? "",
            ChartType = c.ChartType,
            ConfigJson = c.ConfigJson,
            Remark = c.Remark,
            Category = c.Category
        }).ToList();

        // 导出面板
        var panels = await _db.Panels.Include(p => p.Items).ThenInclude(i => i.Chart).ToListAsync();
        data.Panels = panels.Select(p => new PanelBackup
        {
            Name = p.Name,
            PanelType = p.PanelType,
            ConfigJson = p.ConfigJson,
            Remark = p.Remark,
            Items = p.Items.Select(i => new PanelItemBackup
            {
                ChartName = i.Chart?.Name,
                LayoutJson = i.LayoutJson,
                ScreenLayoutJson = i.ScreenLayoutJson,
                MobileLayoutJson = i.MobileLayoutJson,
                ConfigJson = i.ConfigJson,
                SortOrder = i.SortOrder
            }).ToList()
        }).ToList();

        // 导出门户相关：发布 → 菜单（树形用文件内序号还原）→ 角色授权（角色按编码）
        var publishes = await _db.Publishes.ToListAsync();
        var menus = await _db.Menus.ToListAsync();
        var roleMenuRows = await _db.RoleMenus.ToListAsync();
        var roleCodes = await _db.Roles.ToDictionaryAsync(r => r.Id, r => r.RoleCode ?? "");
        var publishIndex = publishes.Select((p, i) => (p, i)).ToDictionary(x => x.p.Id, x => x.i);
        // 发布指向的对象按名称进备份（导入时按名称找回来；对象本身不在这次导入范围，找不到就跳过并说明）
        var panelNames = await _db.Panels.ToDictionaryAsync(p => p.Id, p => p.Name);
        var reportNames = await _db.Reports.ToDictionaryAsync(r => r.Id, r => r.Name);
        var chartNames = await _db.Charts.ToDictionaryAsync(c => c.Id, c => c.Name);
        string ObjectName(BiPublish p) => p.ObjectType switch
        {
            "panel" => panelNames.GetValueOrDefault(p.ObjectId),
            "report" => reportNames.GetValueOrDefault(p.ObjectId),
            "chart" => chartNames.GetValueOrDefault(p.ObjectId),
            _ => null
        } ?? $"#{p.ObjectId}";

        data.Publishes = publishes.Select(p => new PublishBackup
        {
            Title = p.Title,
            ObjectType = p.ObjectType,
            ObjectName = ObjectName(p),
            AccessScope = p.AccessScope ?? "private",
            AllowedRoleCodes = ParseAllowedRoles(p.AllowedRoles)
                .Select(id => roleCodes.GetValueOrDefault(id))
                .Where(code => !string.IsNullOrEmpty(code))
                .Select(code => code!)
                .Distinct().ToList(),
            IsEnabled = p.IsEnabled,
            ExpireAt = p.ExpireAt,
            Remark = p.Remark
        }).ToList();

        var menuDict = menus.ToDictionary(m => m.Id, m => m);
        data.Menus = menus.Select((m, i) => new MenuBackup
        {
            Name = m.Name,
            ParentName = m.ParentId > 0 && menuDict.ContainsKey(m.ParentId) ? menuDict[m.ParentId].Name : null,
            Icon = m.Icon,
            Path = m.LinkUrl,
            SortOrder = m.SortOrder,
            IsEnabled = m.IsVisible,
            ExportId = i,
            ParentExportId = m.ParentId > 0 ? menus.FindIndex(x => x.Id == m.ParentId) : -1,
            MenuType = m.MenuType,
            LinkUrl = m.LinkUrl,
            PublishIndex = m.PublishId != null && publishIndex.ContainsKey(m.PublishId.Value) ? publishIndex[m.PublishId.Value] : -1,
            ParamCodes = string.IsNullOrWhiteSpace(m.ParamCodes)
                ? null
                : System.Text.Json.JsonSerializer.Deserialize<List<string>>(m.ParamCodes),
            Remark = m.Remark
        }).ToList();

        data.RoleMenuAuths = roleMenuRows
            .Where(rm => menuDict.ContainsKey(rm.MenuId))
            .Select(rm => new RoleMenuAuthBackup
            {
                RoleCode = roleCodes.GetValueOrDefault(rm.RoleId) ?? "",
                MenuExportId = menus.FindIndex(m => m.Id == rm.MenuId)
            })
            .Where(x => !string.IsNullOrEmpty(x.RoleCode) && x.MenuExportId >= 0)
            .ToList();

        // 导出指标分类
        var categories = await _db.KpiCategories.Include(c => c.Parent).ToListAsync();
        data.KpiCategories = categories.Select(c => new KpiCategoryBackup
        {
            Name = c.Name,
            ParentName = c.Parent?.Name,
            Description = c.Description,
            SortOrder = c.SortOrder
        }).ToList();

        // 导出指标定义
        var kpis = await _db.KpiDefinitions.Include(k => k.Category).ToListAsync();
        data.KpiDefinitions = kpis.Select(k => new KpiDefinitionBackup
        {
            Name = k.Name,
            CategoryName = k.Category?.Name ?? "",
            Description = k.Definition,
            Formula = k.Formula,
            SqlTemplate = k.SqlTemplate,
            Unit = k.Unit,
            Tags = null // KpiDefinition没有Tags字段
        }).ToList();

        _logger.LogInformation("导出完成: {Datasources}数据源, {Datasets}数据集, {Charts}图表, {Panels}面板",
            data.Datasources.Count, data.Datasets.Count, data.Charts.Count, data.Panels.Count);

        return data;
    }

    public async Task<ImportResult> ImportAsync(BackupData data, bool overwrite = false)
    {
        var result = new ImportResult { Success = true };
        // 指向 BI 管理库自己的数据源不导入，最后在结果里说明
        var rejectedDatasources = new List<string>();

        try
        {
            // 导入数据源
            foreach (var ds in data.Datasources)
            {
                var existing = await _db.Datasources.FirstOrDefaultAsync(d => d.Name == ds.Name);
                if (existing != null && !overwrite) continue;

                // 业务数据源不能是 BI 管理库自己：备份里带着也不收（覆盖导入时保留库里原有的那条，不改动）
                if (ManagementDbGuard.RejectReason(ds.Type, ds.ConnString, _management.ConnString) != null)
                {
                    rejectedDatasources.Add(ds.Name);
                    continue;
                }

                if (existing != null)
                {
                    existing.Type = ds.Type;
                    existing.ConnString = ds.ConnString;
                    existing.Remark = ds.Remark;
                    existing.IsEnabled = ds.IsEnabled;
                }
                else
                {
                    _db.Datasources.Add(new Datasource
                    {
                        Name = ds.Name,
                        Type = ds.Type,
                        ConnString = ds.ConnString,
                        Remark = ds.Remark,
                        IsEnabled = ds.IsEnabled
                    });
                }
                result.DatasourcesImported++;
            }
            await _db.SaveChangesAsync();

            // 导入数据集（需要先有数据源）
            var datasetIdByName = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var ds in data.Datasets)
            {
                var datasource = await _db.Datasources.FirstOrDefaultAsync(d => d.Name == ds.DatasourceName);
                if (datasource == null) continue;

                var existing = await _db.Datasets.Include(d => d.Fields).FirstOrDefaultAsync(d => d.Name == ds.Name);
                if (existing != null && !overwrite) { datasetIdByName[ds.Name] = existing.Id; continue; }

                if (existing != null)
                {
                    existing.DatasourceId = datasource.Id;
                    existing.SqlText = ds.SqlText;
                    existing.ParamSchema = ds.ParamsJson;
                    existing.SqlParams = string.IsNullOrWhiteSpace(ds.SqlParams) ? null : ds.SqlParams;
                    existing.IsPublicOptions = ds.IsPublicOptions;
                    existing.Remark = ds.Remark;
                    datasetIdByName[ds.Name] = existing.Id;
                    _db.DatasetFields.RemoveRange(existing.Fields);
                    foreach (var f in ds.Fields)
                    {
                        existing.Fields.Add(new DatasetField
                        {
                            DatasetId = existing.Id,
                            FieldName = f.FieldName,
                            FieldAlias = f.FieldAlias,
                            DataType = f.DataType,
                            Role = f.Role,
                            AggType = f.AggType,
                            SortOrder = f.SortOrder
                        });
                    }
                }
                else
                {
                    var dataset = new Dataset
                    {
                        Name = ds.Name,
                        DatasourceId = datasource.Id,
                        SqlText = ds.SqlText,
                        ParamSchema = ds.ParamsJson,
                        SqlParams = string.IsNullOrWhiteSpace(ds.SqlParams) ? null : ds.SqlParams,
                        IsPublicOptions = ds.IsPublicOptions,
                        Remark = ds.Remark
                    };
                    _db.Datasets.Add(dataset);
                    await _db.SaveChangesAsync();
                    datasetIdByName[ds.Name] = dataset.Id;

                    foreach (var f in ds.Fields)
                    {
                        _db.DatasetFields.Add(new DatasetField
                        {
                            DatasetId = dataset.Id,
                            FieldName = f.FieldName,
                            FieldAlias = f.FieldAlias,
                            DataType = f.DataType,
                            Role = f.Role,
                            AggType = f.AggType,
                            SortOrder = f.SortOrder
                        });
                    }
                }
                result.DatasetsImported++;
            }
            await _db.SaveChangesAsync();

            // ---------- 参数中心的参数定义（2026-12 起备份里才有；按编码匹配，数据集来源按名字映射新编号） ----------
            await ImportParamsAsync(data, overwrite, result, datasetIdByName);

            // ---------- 门户：发布记录、菜单、角色授权（2026-12 起备份里才有；旧备份没有这几段就跳过） ----------
            var publishIdByIndex = await ImportPublishesAsync(data, overwrite, result);
            await ImportMenusAsync(data, overwrite, result, publishIdByIndex);

            result.Message = rejectedDatasources.Count == 0
                ? "导入成功"
                : $"导入成功；有 {rejectedDatasources.Count} 个数据源指向 BI 管理库自己，没有导入（{string.Join("、", rejectedDatasources)}）——管理库不能当业务数据源用";
            if (result.Skipped.Count > 0)
                result.Message += "。" + string.Join("。", result.Skipped.Take(6)) + (result.Skipped.Count > 6 ? $"（还有 {result.Skipped.Count - 6} 条）" : "");
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = $"导入失败: {ex.Message}";
            _logger.LogError(ex, "导入配置失败");
        }

        return result;
    }

    // ---------- 门户的导入（发布 / 菜单 / 角色授权） ----------

    /// <summary>
    /// 导入参数定义：按编码匹配。已存在且不覆盖时跳过；值域是数据集来源时，
    /// datasetId 按 OptionsDatasetName（导出时记录的数据集名）映射成新库的编号，映射不上就说明跳过原因。
    /// </summary>
    private async Task ImportParamsAsync(
        BackupData data, bool overwrite, ImportResult result, Dictionary<string, long> datasetIdByName)
    {
        if (data.Params.Count == 0) return;
        foreach (var pb in data.Params)
        {
            var optionsConfig = pb.OptionsConfig;
            var cfg = Bi.Application.Params.ParamOptionsConfig.Parse(optionsConfig);
            if (cfg is { Source: "datasetField" or "datasetColumns", DatasetId: > 0 })
            {
                // 优先按备份里记录的数据集名映射；没有名字（极老的备份）且编号对不上时提示重配
                if (!string.IsNullOrEmpty(pb.OptionsDatasetName)
                    && datasetIdByName.TryGetValue(pb.OptionsDatasetName, out var newId)
                    && newId != cfg.DatasetId)
                {
                    cfg = cfg with { DatasetId = newId };
                    optionsConfig = cfg.Serialize();
                }
                else if (string.IsNullOrEmpty(pb.OptionsDatasetName)
                    || !datasetIdByName.ContainsKey(pb.OptionsDatasetName))
                {
                    result.Skipped.Add($"参数「{pb.Name}」的值域数据集「{pb.OptionsDatasetName ?? $"#{cfg.DatasetId}"}」不在库里，导入后请到参数中心重新选择数据集");
                }
            }

            var existing = await _db.ParamDefs.FirstOrDefaultAsync(p => p.Code == pb.Code);
            if (existing != null)
            {
                if (!overwrite) continue;
                existing.Name = pb.Name;
                existing.Role = pb.Role;
                existing.ControlType = pb.ControlType;
                existing.IsRequired = pb.Required;
                existing.IsMulti = pb.Multi;
                existing.DefaultSource = pb.DefaultSource;
                existing.DefaultValue = pb.DefaultValue;
                existing.OptionsConfig = optionsConfig;
                existing.SortOrder = pb.SortOrder;
                existing.IsEnabled = pb.IsEnabled;
                existing.Remark = pb.Remark;
                existing.UpdatedAt = DateTime.UtcNow;
                result.ParamsImported++;
                continue;
            }

            _db.ParamDefs.Add(new Bi.Domain.Entities.BiParamDef
            {
                Code = pb.Code,
                Name = pb.Name,
                Role = string.IsNullOrWhiteSpace(pb.Role) ? "custom" : pb.Role,
                ControlType = string.IsNullOrWhiteSpace(pb.ControlType) ? "daterange" : pb.ControlType,
                IsRequired = pb.Required,
                IsMulti = pb.Multi,
                DefaultSource = pb.DefaultSource,
                DefaultValue = pb.DefaultValue,
                OptionsConfig = optionsConfig,
                SortOrder = pb.SortOrder,
                IsEnabled = pb.IsEnabled,
                IsPreset = pb.IsPreset,
                Remark = pb.Remark,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
            result.ParamsImported++;
        }
        await _db.SaveChangesAsync();
    }

    /// <summary>
    /// 导入发布记录。对象按 名称+类型 在库里找（面板/报表/图表本身不在这次导入范围，找不到就跳过并说明）；
    /// 令牌重新生成、访问密码不迁库；私有发布跳过（可见人与发布人绑定，跨库没有意义）。
    /// 返回 备份序号 → 发布编号，给菜单挂接用。
    /// </summary>
    private async Task<Dictionary<int, long>> ImportPublishesAsync(BackupData data, bool overwrite, ImportResult result)
    {
        var map = new Dictionary<int, long>();
        for (var i = 0; i < data.Publishes.Count; i++)
        {
            var pb = data.Publishes[i];
            var objectType = string.IsNullOrWhiteSpace(pb.ObjectType) ? "panel" : pb.ObjectType.Trim();
            if ((pb.AccessScope ?? "private") == "private")
            {
                result.Skipped.Add($"私有发布「{pb.Title}」没有导入（可见人与发布人绑定，换个库没有意义）");
                continue;
            }
            if (objectType != "panel" && objectType != "report" && objectType != "chart")
            {
                result.Skipped.Add($"发布「{pb.Title}」的对象类型「{objectType}」未知，没有导入");
                continue;
            }

            var objectId = objectType switch
            {
                "panel" => await _db.Panels.Where(x => x.Name == pb.ObjectName).Select(x => (long?)x.Id).FirstOrDefaultAsync(),
                "report" => await _db.Reports.Where(x => x.Name == pb.ObjectName).Select(x => (long?)x.Id).FirstOrDefaultAsync(),
                "chart" => await _db.Charts.Where(x => x.Name == pb.ObjectName).Select(x => (long?)x.Id).FirstOrDefaultAsync(),
                _ => null
            };
            if (objectId == null)
            {
                result.Skipped.Add($"发布「{pb.Title}」指向的{objectType switch { "panel" => "面板", "report" => "报表", _ => "图表" }}「{pb.ObjectName}」不在库里，没有导入");
                continue;
            }

            var roleIds = await ResolveRoleIdsAsync(pb.AllowedRoleCodes);
            var missingRoles = pb.AllowedRoleCodes.Distinct().Count() - roleIds.Count;
            if (missingRoles > 0)
                result.Skipped.Add($"发布「{pb.Title}」有 {missingRoles} 个角色在库里不存在，允许范围里没算它们");

            var existing = await _db.Publishes.FirstOrDefaultAsync(p => p.Title == pb.Title && p.ObjectType == objectType);
            var allowedRoles = pb.AccessScope == "role" && roleIds.Count > 0 ? JsonSerializer.Serialize(roleIds.OrderBy(x => x)) : null;
            if (existing != null)
            {
                // 已有同名同类型的发布：不覆盖时只记住编号给菜单挂接；覆盖时更新范围和角色
                if (overwrite)
                {
                    existing.AccessScope = pb.AccessScope;
                    existing.AllowedRoles = allowedRoles;
                    existing.IsEnabled = pb.IsEnabled;
                    existing.ExpireAt = pb.ExpireAt;
                    existing.UpdatedAt = DateTime.UtcNow;
                    result.PublishesImported++;
                }
                map[i] = existing.Id;
                continue;
            }

            var publish = new BiPublish
            {
                Title = pb.Title,
                ObjectType = objectType,
                ObjectId = objectId.Value,
                AccessScope = pb.AccessScope,
                AccessToken = Guid.NewGuid().ToString("N")[..16],
                IsEnabled = pb.IsEnabled,
                ExpireAt = pb.ExpireAt,
                PublishedBy = 0,   // 备份不迁发布人：导入的发布在「发布管理」里按备注识别
                AllowedRoles = allowedRoles,
                Remark = string.IsNullOrWhiteSpace(pb.Remark) ? "备份导入" : pb.Remark,
                CreatedAt = DateTime.UtcNow
            };
            _db.Publishes.Add(publish);
            await _db.SaveChangesAsync();
            map[i] = publish.Id;
            result.PublishesImported++;
        }
        return map;
    }

    /// <summary>
    /// 导入菜单（含挂接发布）和角色授权。
    /// 新版备份用文件内序号还原树形；旧版备份没有这些字段，按 有无 Path 还原成链接或目录、按上级名称挂父级。
    /// 已有判断：名称 + 上级名称 都相同才算同一条（不同目录下允许同名菜单）。
    /// </summary>
    private async Task ImportMenusAsync(BackupData data, bool overwrite, ImportResult result, Dictionary<int, long> publishIdByIndex)
    {
        if (data.Menus.Count == 0) return;
        var newFormat = data.Menus.Any(m => !string.IsNullOrEmpty(m.MenuType) || m.ExportId != 0 || m.ParentExportId != 0);

        var allMenus = await _db.Menus.ToListAsync();
        var nameById = allMenus.ToDictionary(m => m.Id, m => m.Name);
        string ParentNameOf(Bi.Domain.Entities.SysMenu m)
            => m.ParentId > 0 && nameById.ContainsKey(m.ParentId) ? nameById[m.ParentId] : "";

        // 备份序号 → 库里菜单编号（新建的存新编号，已有的存原编号），后面挂父级、挂发布、角色授权都用它
        var menuIdByExport = new Dictionary<int, long>();
        foreach (var mb in data.Menus)
        {
            var menuType = newFormat && !string.IsNullOrEmpty(mb.MenuType) ? mb.MenuType
                : !string.IsNullOrEmpty(mb.Path ?? mb.LinkUrl) ? "link" : "folder";
            var parentName = mb.ParentName ?? "";
            var existing = allMenus.FirstOrDefault(m => m.Name == mb.Name && ParentNameOf(m) == parentName);
            if (existing != null)
            {
                if (overwrite)
                {
                    existing.Icon = mb.Icon;
                    existing.LinkUrl = mb.LinkUrl ?? mb.Path;
                    existing.SortOrder = mb.SortOrder;
                    existing.IsVisible = mb.IsEnabled;
                    existing.ParamCodes = mb.ParamCodes is { Count: > 0 }
                        ? JsonSerializer.Serialize(mb.ParamCodes)
                        : null;
                    existing.Remark = mb.Remark;
                    if (newFormat) existing.MenuType = menuType;
                    existing.UpdatedAt = DateTime.UtcNow;
                    result.MenusImported++;
                }
                menuIdByExport[mb.ExportId] = existing.Id;
                continue;
            }

            var menu = new Bi.Domain.Entities.SysMenu
            {
                Name = mb.Name,
                ParentId = 0,   // 先都挂顶级，全部建完再按文件内的父序号挂接
                MenuType = menuType,
                Icon = mb.Icon,
                LinkUrl = mb.LinkUrl ?? mb.Path,
                SortOrder = mb.SortOrder,
                IsVisible = mb.IsEnabled,
                ParamCodes = mb.ParamCodes is { Count: > 0 }
                    ? JsonSerializer.Serialize(mb.ParamCodes)
                    : null,
                Remark = mb.Remark,
                CreatedAt = DateTime.UtcNow
            };
            _db.Menus.Add(menu);
            await _db.SaveChangesAsync();
            allMenus.Add(menu);
            nameById[menu.Id] = menu.Name;
            menuIdByExport[mb.ExportId] = menu.Id;
            result.MenusImported++;
        }

        // 挂父级：按文件内的父序号；旧备份按上级名称找。成环或找不到就留顶级并说明
        foreach (var mb in data.Menus)
        {
            if (!menuIdByExport.TryGetValue(mb.ExportId, out var menuId)) continue;
            long parentId = 0;
            if (newFormat)
            {
                if (mb.ParentExportId >= 0 && menuIdByExport.TryGetValue(mb.ParentExportId, out var pid) && pid != menuId)
                    parentId = pid;
            }
            else if (!string.IsNullOrEmpty(mb.ParentName))
            {
                parentId = allMenus.FirstOrDefault(m => m.Name == mb.ParentName && m.Id != menuId)?.Id ?? 0;
            }
            if (parentId > 0)
            {
                if (await Bi.Application.Portal.PortalMenuAccess.WouldMakeCycleAsync(_db, menuId, parentId))
                {
                    result.Skipped.Add($"菜单「{mb.Name}」的上级会构成循环，留在顶级");
                    continue;
                }
                var menu = await _db.Menus.FirstAsync(m => m.Id == menuId);
                menu.ParentId = parentId;
            }
        }
        await _db.SaveChangesAsync();

        // 挂发布：备份序号 → 导入/已有发布
        foreach (var mb in data.Menus)
        {
            if (mb.PublishIndex < 0 || !menuIdByExport.TryGetValue(mb.ExportId, out var menuId)) continue;
            if (!publishIdByIndex.TryGetValue(mb.PublishIndex, out var publishId))
            {
                result.Skipped.Add($"菜单「{mb.Name}」挂的发布没有导入成功，菜单先留着但不显示内容");
                continue;
            }
            var menu = await _db.Menus.FirstAsync(m => m.Id == menuId);
            menu.PublishId = publishId;
            if (menu.MenuType == "folder" || menu.MenuType == "link") menu.MenuType = "publish";
        }
        await _db.SaveChangesAsync();

        // 角色授权：角色按编码、菜单按文件内序号；库里没有的角色跳过
        foreach (var auth in data.RoleMenuAuths)
        {
            var role = string.IsNullOrEmpty(auth.RoleCode) ? null : await _db.Roles.FirstOrDefaultAsync(r => r.RoleCode == auth.RoleCode);
            if (role == null || !menuIdByExport.TryGetValue(auth.MenuExportId, out var menuId))
            {
                result.Skipped.Add($"角色「{auth.RoleCode}」的门户菜单授权没有还原（角色或菜单不在）");
                continue;
            }
            if (await _db.RoleMenus.AnyAsync(rm => rm.RoleId == role.Id && rm.MenuId == menuId)) continue;
            _db.RoleMenus.Add(new Bi.Domain.Entities.SysRoleMenu { RoleId = role.Id, MenuId = menuId });
            result.RoleMenusImported++;
        }
        await _db.SaveChangesAsync();
    }

    /// <summary>角色编码 → 角色编号（备份里的授权按编码存，比编号稳）</summary>
    private async Task<List<long>> ResolveRoleIdsAsync(IEnumerable<string> roleCodes)
    {
        var codes = roleCodes.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().ToList();
        if (codes.Count == 0) return new List<long>();
        return await _db.Roles.AsNoTracking()
            .Where(r => codes.Contains(r.RoleCode))
            .Select(r => r.Id).ToListAsync();
    }

    /// <summary>解析 allowed_roles（角色编号数组的 JSON）；解析失败按空处理</summary>
    private static List<long> ParseAllowedRoles(string? allowedRolesJson)
    {
        if (string.IsNullOrWhiteSpace(allowedRolesJson)) return new List<long>();
        try
        {
            return JsonSerializer.Deserialize<List<long>>(allowedRolesJson) ?? new List<long>();
        }
        catch
        {
            return new List<long>();
        }
    }
}

