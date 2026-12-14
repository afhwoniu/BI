using Bi.Application.Charts;
using Bi.Application.Permissions;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Bi.Application.Params;

/// <summary>取值失败（数据集拒绝、行级权限拒绝等），Controller 捕获后转成给用户的提示</summary>
public class ParamOptionsException(string message) : Exception(message);

/// <summary>
/// 参数下拉选项的解析（参数中心）。四种来源见 <see cref="ParamOptionsConfig"/>：
/// 固定列表 / 组织机构树 / 数据集字段去重值 / 数据集两列（可级联，父参数取值经 SQL 参数化绑定进值域数据集）。
/// 结果缓存 60 秒（按参数、父取值、账号范围、是否匿名区分），避免每次点下拉都查业务库。
/// </summary>
public sealed class ParamOptionsResolver(
    Bi.Infrastructure.Data.BiDbContext db,
    IBusinessSqlGateway sqlGateway,
    IDataPermissionService dataPermission,
    IMemoryCache cache)
{
    private const int CacheSeconds = 60;
    private const int MaxOptions = 500;

    /// <summary>
    /// 取一个参数的选项。
    /// </summary>
    /// <param name="def">参数定义</param>
    /// <param name="parentValues">父参数取值（编码 → 取值列表；级联用）</param>
    /// <param name="userId">当前账号（匿名 = null；受数据范围限制的账号按数据集声明的机构/科室列过滤）</param>
    /// <param name="requirePublicOptions">匿名访问：数据集来源必须声明了"允许公开取值"</param>
    public async Task<List<ParamOption>> ResolveAsync(
        BiParamDef def, IReadOnlyDictionary<string, List<string>>? parentValues, long? userId, bool requirePublicOptions,
        CancellationToken ct = default)
    {
        var cfg = ParamOptionsConfig.Parse(def.OptionsConfig) ?? new ParamOptionsConfig { Source = "static" };

        // 缓存键：参数 + 父取值 + 账号范围（受限制的账号各自一份）+ 匿名标记
        var parentKey = parentValues == null || parentValues.Count == 0
            ? ""
            : string.Join(";", parentValues.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={string.Join(",", kv.Value)}"));
        var scopeKey = userId.HasValue
            ? await DataScopeCacheKey(userId.Value, ct)
            : "anon";
        var cacheKey = $"param-options:{def.Id}:{cfg.Source}:{parentKey}:{scopeKey}:{requirePublicOptions}";
        if (cache.TryGetValue(cacheKey, out List<ParamOption>? cached) && cached != null) return cached;

        var options = cfg.Source switch
        {
            "orgTree" => await OrgTreeOptionsAsync(cfg, def.Role, parentValues, ct),
            "datasetField" or "datasetColumns" => await DatasetOptionsAsync(cfg, parentValues, userId, requirePublicOptions, ct),
            _ => cfg.Options.Select(o => new ParamOption(o.Value, string.IsNullOrWhiteSpace(o.Label) ? o.Value : o.Label)).ToList(),
        };

        cache.Set(cacheKey, options, TimeSpan.FromSeconds(CacheSeconds));
        return options;
    }

    /// <summary>
    /// 组织机构树来源：只返回启用节点。
    /// 机构角色（院区）只列顶级节点；科室角色配置了级联父参数时列所选节点（含下级）的直接子节点，
    /// 没配置级联时列全部科室类型的节点——否则院区下拉里混着科室、选了科室节点翻译成业务取值就对不上。
    /// </summary>
    private async Task<List<ParamOption>> OrgTreeOptionsAsync(
        ParamOptionsConfig cfg, string role, IReadOnlyDictionary<string, List<string>>? parentValues, CancellationToken ct)
    {
        var query = db.Orgs.AsNoTracking().Where(o => o.IsEnabled);
        if (role is "org" or "dept")
        {
            // 院区：顶级节点；科室：科室类型的节点（级联过滤在下面做）
            query = role == "org"
                ? query.Where(o => o.ParentId == 0)
                : query.Where(o => o.OrgType == "dept");
        }
        var orgs = await query
            .OrderBy(o => o.SortOrder).ThenBy(o => o.Id)
            .Select(o => new { o.Id, o.OrgName, o.ParentId })
            .ToListAsync(ct);

        // 级联：父参数（院区）选了节点 → 只列这些节点下的直接子节点
        List<long>? parentIds = null;
        if (!string.IsNullOrWhiteSpace(cfg.ParentParam)
            && parentValues != null && parentValues.TryGetValue(cfg.ParentParam, out var parents) && parents.Count > 0)
        {
            parentIds = parents
                .Select(p => long.TryParse(p, out var id) && id > 0 ? id : 0)
                .Where(id => id > 0)
                .ToList();
            if (parentIds.Count == 0) return new List<ParamOption>();
        }

        IEnumerable<(long Id, string Name, long ParentId)> source = orgs
            .Select(o => (o.Id, o.OrgName, o.ParentId));
        if (parentIds != null) source = source.Where(o => parentIds.Contains(o.ParentId));
        var nodes = source.ToList();

        // 两个医院都有"呼吸内科"：不选院区时下拉里出现两个同名选项，分不清是哪家的——重名的带上上级名称
        var duplicated = nodes.GroupBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var parentNames = new Dictionary<long, string>();
        if (duplicated.Count > 0)
        {
            var parentIdsToName = nodes.Where(o => duplicated.Contains(o.Name)).Select(o => o.ParentId).Distinct().ToList();
            parentNames = await db.Orgs.AsNoTracking()
                .Where(o => parentIdsToName.Contains(o.Id))
                .ToDictionaryAsync(o => o.Id, o => o.OrgName, ct);
        }
        return nodes
            .Select(o => new ParamOption(o.Id.ToString(),
                duplicated.Contains(o.Name) && parentNames.TryGetValue(o.ParentId, out var parentName)
                    ? $"{parentName}·{o.Name}"
                    : o.Name))
            .ToList();
    }

    /// <summary>数据集来源：去重值 / 两列取值。经 SQL 网关执行（校验/限行/审计）；受数据范围限制的账号先按声明的机构/科室列过滤</summary>
    private async Task<List<ParamOption>> DatasetOptionsAsync(
        ParamOptionsConfig cfg, IReadOnlyDictionary<string, List<string>>? parentValues, long? userId,
        bool requirePublicOptions, CancellationToken ct)
    {
        var dataset = await db.Datasets.AsNoTracking()
            .Include(d => d.Datasource)
            .FirstOrDefaultAsync(d => d.Id == cfg.DatasetId, ct);
        if (dataset?.Datasource == null)
            throw new ParamOptionsException("值域数据集不存在");
        if (!dataset.Datasource.IsEnabled)
            throw new ParamOptionsException($"值域数据集的数据源已停用：{dataset.Datasource.Name}");
        if (requirePublicOptions && !dataset.IsPublicOptions)
            throw new ParamOptionsException("该参数的值域数据集未开放匿名取值");

        var parameters = new List<BusinessSqlParam>();

        // 行级数据范围：受限制的登录账号按数据集声明的机构/科室列过滤（与数据集取值接口同一套）
        if (userId.HasValue)
        {
            var userFilters = await dataPermission.GetUserFiltersAsync(userId.Value, ct);
            if (userFilters.Count > 0)
            {
                try
                {
                    dataset.SqlText = RowPermissionResolver.WrapDatasetSql(
                        dataset.SqlText, dataset.PermissionFields, userFilters, dataset.Datasource.Type, parameters);
                }
                catch (RowPermissionDeniedException ex)
                {
                    // 数据集没有声明机构/科室列、又配了行级限制：这个账号不该看到任何取值
                    throw new ParamOptionsException(ex.Message);
                }
            }
        }

        // 级联：父参数取值绑定到值域数据集声明的 SQL 参数（默认值兜底、没有绑 NULL）。
        // org/dept 角色的父参数传的是组织节点ID，SQL 里要的是业务取值——先翻译（节点含下级的业务取值并集，没配业务取值回退节点名称）
        var translatedParents = await TranslateParentValuesAsync(parentValues, ct);
        var bound = DatasetSqlParamDef.Bind(dataset.SqlParams, translatedParents);
        if (bound != null) parameters.AddRange(bound);

        var valueField = cfg.ValueField!.Trim();
        var labelField = string.IsNullOrWhiteSpace(cfg.LabelField) ? valueField : cfg.LabelField!.Trim();
        // 按显示名排序（输出别名，四种方言都支持）；前 500 由限行保证
        var sql = $"SELECT DISTINCT {valueField} AS param_value, {labelField} AS param_label " +
                  $"FROM ({dataset.SqlText.Trim().TrimEnd(';')}) AS t " +
                  $"WHERE {valueField} IS NOT NULL ORDER BY param_label";
        sql = BusinessSqlLimiter.Apply(sql, dataset.Datasource.Type, MaxOptions, BusinessRowLimitMode.Append);

        BusinessQueryResult result;
        try
        {
            result = await sqlGateway.ExecuteAsync(new BusinessQueryRequest
            {
                Sql = sql,
                Parameters = parameters.Count > 0 ? parameters : null,
                MaxRows = MaxOptions,
                DatasourceType = dataset.Datasource.Type,
                ConnString = dataset.Datasource.ConnString,
                DatasourceId = dataset.Datasource.Id,
                Purpose = "ParamOptions",
                UserId = userId
            });
        }
        catch (BusinessSqlRejectException ex)
        {
            throw new ParamOptionsException(ex.Message);
        }

        return result.Rows
            .Select(r =>
            {
                var values = r.Values.ToList();
                var value = Convert.ToString(values.FirstOrDefault())?.Trim() ?? "";
                var label = values.Count > 1 ? Convert.ToString(values[1])?.Trim() : null;
                return new ParamOption(value, string.IsNullOrWhiteSpace(label) ? value : label!);
            })
            .Where(o => o.Value.Length > 0)
            .GroupBy(o => o.Value, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Take(MaxOptions)
            .ToList();
    }

    /// <summary>账号的数据范围键：受限账号按规则内容区分（规则变了键也变，不会拿错缓存），不受限制的统一 "open"</summary>
    private async Task<string> DataScopeCacheKey(long userId, CancellationToken ct)
    {
        var filters = await dataPermission.GetUserFiltersAsync(userId, ct);
        if (filters.Count == 0) return "open";
        var text = string.Join(";", filters.OrderBy(f => f.ScopeKind)
            .Select(f => $"{f.ScopeKind}:{(f.DenyAll ? "deny" : string.Join(",", f.AllowedValues.OrderBy(x => x)))}"));
        // 规则文本可能很长：哈希一下当键
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes)[..24];
    }

    /// <summary>
    /// 级联父取值的翻译：org/dept 角色的父参数（院区/科室）在筛选栏里选的是组织节点ID，
    /// 值域 SQL 里要的是业务取值——把节点ID（含下级）翻译成业务取值的并集；
    /// 节点没配业务取值时回退节点名称（测试/演示数据常见）；非数字取值原样保留（点击联动传类目值的场景）。
    /// </summary>
    private async Task<Dictionary<string, List<string>>> TranslateParentValuesAsync(
        IReadOnlyDictionary<string, List<string>>? parentValues, CancellationToken ct)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (parentValues == null || parentValues.Count == 0) return result;

        // 哪些父参数是 org/dept 角色
        var codes = parentValues.Keys.ToList();
        var parentDefs = await db.ParamDefs.AsNoTracking()
            .Where(d => codes.Contains(d.Code))
            .ToDictionaryAsync(d => d.Code, d => d, ct);

        List<DataPermissionService.OrgInput>? orgs = null;
        foreach (var (code, values) in parentValues)
        {
            var role = parentDefs.TryGetValue(code, out var def) ? def.Role : null;
            var nodeIds = values
                .Where(v => long.TryParse(v, out var id) && id > 0)
                .Select(v => long.Parse(v))
                .ToList();
            var directValues = values.Where(v => !long.TryParse(v, out _)).ToList();

            if (role is not ("org" or "dept") || nodeIds.Count == 0)
            {
                if (directValues.Count > 0) result[code] = directValues;
                continue;
            }

            orgs ??= await db.Orgs.AsNoTracking()
                .Select(o => new DataPermissionService.OrgInput(o.Id, o.ParentId, o.DataValues))
                .ToListAsync(ct);

            var (translated, _, noValues) = ChartParamCore.TranslateOrgValues(nodeIds, orgs);
            if (translated.Count == 0)
            {
                // 选中节点（含下级）都没配业务取值：回退节点名称（测试/演示数据常见）
                translated = await db.Orgs.AsNoTracking()
                    .Where(o => noValues.Contains(o.Id))
                    .Select(o => o.OrgName)
                    .ToListAsync(ct);
            }
            var merged = translated.Concat(directValues).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (merged.Count > 0) result[code] = merged;
        }
        return result;
    }
}
