using Bi.Application.Params;
using Bi.Application.Permissions;
using Bi.Application.Sql;
using Bi.Domain.Entities;

namespace Bi.Application.Charts;

/// <summary>一次查询的准备结果（查询、预览、导出、报表导出共用）</summary>
public sealed class ChartRun
{
    public ChartSpecV2 Spec = new();
    public Dataset Ds = null!;
    public Datasource Datasource = null!;
    public List<ChartFilterSpec> External = new();
    public ChartQueryPlan Plan = new();

    /// <summary>参数解析时的说明（如"参数「院区」没有可用的字段，已忽略"）——带回前端让"没生效"看得见</summary>
    public List<string> ParamHints = new();
}

/// <summary>
/// 查询前的准备：解析定义、加行级数据权限约束、解析参数，生成查询计划。
/// 图表的查询、预览、导出和报表导出都从这里走，导出不会多查到一点数据。
/// </summary>
public sealed class ChartRunPreparer
{
    private readonly IDataPermissionService _dataPermission;
    private readonly ChartParamResolver _chartParamResolver;

    public ChartRunPreparer(IDataPermissionService dataPermission, ChartParamResolver chartParamResolver)
    {
        _dataPermission = dataPermission;
        _chartParamResolver = chartParamResolver;
    }

    /// <summary>
    /// <param name="chartType">图表类型；表格时行维度放开到 3 个</param>
    /// <param name="deniedVerb">行级权限没能生效时提示里用的动词（查询 / 导出）</param>
    /// <returns>Run 为 null 时：Pending 非空 = 必填参数没有取到值（没有查询）；否则 Error 是给用户的原因</returns>
    /// </param>
    public async Task<(ChartRun? Run, string? Error, List<string>? Pending)> PrepareAsync(
        Dataset ds, string? chartType, string? specJson, List<ChartFilterSpec>? filters,
        List<ChartParamInput>? p, long userId, CancellationToken ct, string deniedVerb)
    {
        var datasource = ds.Datasource;
        if (datasource == null) return (null, "图表或关联数据无效", null);

        // SQL 参数数据集只能当下拉值域（参数中心）；图表的查询/预览/导出/门户在这里统一拦一道
        if (DatasetSqlParamDef.HasSqlParams(ds.SqlParams)) return (null, DatasetSqlParamDef.OptionsOnlyMessage, null);

        // 禁用的数据源不能查，和 SQL 网关是同一条规则。必须放在这里：图表查询接口先读结果缓存、再走网关，
        // 只靠网关把关的话，禁用以后缓存里的结果还会被返回一段时间
        if (!datasource.IsEnabled) return (null, BusinessSqlGateway.DisabledMessage(datasource.Name), null);

        // 定义写坏了直接报错，不退化成"基础数据预览"
        if (!ChartSpecV2Parser.TryParse(string.IsNullOrWhiteSpace(specJson) ? "{}" : specJson, out var spec, out var parseError))
            return (null, parseError, null);

        var allowedFields = BuildAllowedFields(ds.Fields);
        // ★ 计算字段（阶段7）：基础 SQL 外包一层 SELECT 使表达式成为输出列，白名单同步扩展
        var calcBase = DatasetCalcFields.Prepare(ds, datasource.Type);
        var baseSql = calcBase.Sql;
        foreach (var name in calcBase.Names) allowedFields.Add(name);
        var external = filters ?? new List<ChartFilterSpec>();

        // ★ 数据权限：当前账号受数据范围限制时，约束作为强制筛选追加；落不到数据集的输出列上就拒绝（不会跳过这一条）
        var userFilters = await _dataPermission.GetUserFiltersAsync(userId, ct);
        var rowDecision = ChartRowPermission.Apply(userFilters, ds, external);
        if (rowDecision.Denied) return (null, rowDecision.Reason, null);

        // ★ 参数（阶段5 参数统一）：服务端解析成字段筛选。机构/科室传组织节点ID并核对数据范围（越出即拒绝）；
        //   必填参数缺失时返回"待选择"，不查询全量。
        //   第四个实参沿用图表接口原有的传法（传的是当前用户ID）
        var paramOutcome = await _chartParamResolver.ResolveAsync(p, ds, userFilters, userId, ct);
        if (paramOutcome.Error != null) return (null, paramOutcome.Error, null);
        external.AddRange(paramOutcome.Filters);
        if (paramOutcome.HasPending) return (null, null, paramOutcome.Pending);

        var plan = ChartQueryEngine.BuildPlan(spec, baseSql, datasource.Type, external, allowedFields,
            userId: userId, datasourceId: datasource.Id, chartType: chartType);
        if (!ChartRowPermission.IsEnforced(plan, rowDecision))
            return (null, $"行级数据权限未能生效，已拒绝{deniedVerb}。请联系管理员检查数据集的机构/科室字段设置。", null);

        return (new ChartRun { Spec = spec, Ds = ds, Datasource = datasource, External = external, Plan = plan, ParamHints = paramOutcome.Hints }, null, null);
    }

    /// <summary>构建数据集字段白名单（字段名 + 别名）</summary>
    public static HashSet<string> BuildAllowedFields(IEnumerable<DatasetField> fields)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in fields)
        {
            if (!string.IsNullOrWhiteSpace(f.FieldName)) set.Add(f.FieldName);
            if (!string.IsNullOrWhiteSpace(f.FieldAlias)) set.Add(f.FieldAlias);
        }
        return set;
    }
}
