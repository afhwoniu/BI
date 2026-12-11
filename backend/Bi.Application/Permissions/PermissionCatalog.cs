namespace Bi.Application.Permissions;

/// <summary>
/// 功能权限码：控制器上的 [HasPermission(...)] 与前端菜单都引用这里的常量，避免散落的字符串。
/// </summary>
public static class PermissionCodes
{
    public const string DatasourceView = "datasource.view";
    public const string DatasourceManage = "datasource.manage";
    public const string DatasetView = "dataset.view";
    public const string DatasetDesign = "dataset.design";
    public const string ChartView = "chart.view";
    public const string ChartDesign = "chart.design";
    public const string PanelView = "panel.view";
    public const string PanelDesign = "panel.design";
    public const string ReportView = "report.view";
    public const string ReportDesign = "report.design";
    public const string AiUse = "ai.use";
    public const string KpiView = "kpi.view";
    public const string KpiManage = "kpi.manage";
    public const string AlertView = "alert.view";
    public const string AlertManage = "alert.manage";
    public const string KnowledgeView = "knowledge.view";
    public const string KnowledgeManage = "knowledge.manage";
    public const string PortalView = "portal.view";
    public const string PublishView = "publish.view";
    public const string PublishManage = "publish.manage";
    public const string UserManage = "user.manage";
    public const string OrgManage = "org.manage";
    public const string MenuManage = "menu.manage";
    public const string SystemManage = "system.manage";
    // 参数中心（参数统一定义；查看进页面，管理增删改；取值接口只要登录，不然只读账号看面板时下拉会是空的）
    public const string ParamView = "param.view";
    public const string ParamManage = "param.manage";
}

/// <summary>
/// 功能权限码目录。
/// 判定规则："*" 表示全部；同一模块的 *.manage / *.design 隐含 *.view。
/// </summary>
public static class PermissionCatalog
{
    public const string All = "*";

    /// <summary>一个权限码的定义（供角色权限矩阵界面使用）</summary>
    public sealed record Definition(string Code, string Name, string Group);

    public static readonly IReadOnlyList<Definition> Items = new List<Definition>
    {
        new(PermissionCodes.DatasourceView, "查看数据源", "数据"),
        new(PermissionCodes.DatasourceManage, "管理数据源（含连接串）", "数据"),
        new(PermissionCodes.DatasetView, "查看数据集", "数据"),
        new(PermissionCodes.DatasetDesign, "设计数据集（可看原始明细）", "数据"),
        new(PermissionCodes.ChartView, "查看图表", "数据"),
        new(PermissionCodes.ChartDesign, "设计图表", "数据"),
        new(PermissionCodes.PanelView, "查看面板", "数据"),
        new(PermissionCodes.PanelDesign, "设计面板", "数据"),
        new(PermissionCodes.ReportView, "查看报表", "数据"),
        new(PermissionCodes.ReportDesign, "设计报表", "数据"),
        new(PermissionCodes.AiUse, "智能分析", "分析"),
        new(PermissionCodes.KpiView, "查看指标", "分析"),
        new(PermissionCodes.KpiManage, "管理指标", "分析"),
        new(PermissionCodes.AlertView, "查看预警", "分析"),
        new(PermissionCodes.AlertManage, "管理预警", "分析"),
        new(PermissionCodes.KnowledgeView, "查看知识库", "分析"),
        new(PermissionCodes.KnowledgeManage, "管理知识库", "分析"),
        new(PermissionCodes.PortalView, "访问门户", "系统"),
        new(PermissionCodes.PublishView, "查看发布", "系统"),
        new(PermissionCodes.PublishManage, "管理发布", "系统"),
        new(PermissionCodes.UserManage, "用户与角色", "系统"),
        new(PermissionCodes.OrgManage, "组织机构", "系统"),
        new(PermissionCodes.MenuManage, "菜单管理", "系统"),
        new(PermissionCodes.SystemManage, "系统配置与运维", "系统"),
        new(PermissionCodes.ParamView, "查看参数", "数据"),
        new(PermissionCodes.ParamManage, "管理参数", "数据"),
    };

    /// <summary>
    /// 没有任何角色的用户默认拥有的权限（只读）。
    /// 存量账号在分配角色之前按这个集合放行，避免升级后直接无法使用。
    /// </summary>
    public static readonly IReadOnlyList<string> ViewerDefaults = new[]
    {
        PermissionCodes.ChartView, PermissionCodes.PanelView, PermissionCodes.ReportView,
        PermissionCodes.KpiView, PermissionCodes.AlertView, PermissionCodes.KnowledgeView,
        PermissionCodes.PortalView, PermissionCodes.AiUse,
    };

    /// <summary>预置角色：编码 → (名称, 权限码)。已存在的角色不会被覆盖。</summary>
    public static readonly IReadOnlyList<(string Code, string Name, IReadOnlyList<string> Permissions)> PresetRoles = new List<(string, string, IReadOnlyList<string>)>
    {
        ("admin", "系统管理员", new[] { All }),
        ("designer", "数据设计者", new[]
        {
            PermissionCodes.ChartDesign, PermissionCodes.DatasetDesign, PermissionCodes.PanelDesign, PermissionCodes.ReportDesign,
            PermissionCodes.DatasourceManage, PermissionCodes.KpiManage, PermissionCodes.KnowledgeManage,
            PermissionCodes.AiUse, PermissionCodes.AlertManage, PermissionCodes.PublishManage,
        }),
        ("viewer", "数据查看者", ViewerDefaults),
    };

    /// <summary>
    /// 跨模块的蕴含关系（被蕴含的权限码 → 蕴含它的权限码）。
    /// 有些设计/管理动作离开另一个模块的查看权限就做不成：设计数据集要能选数据源，设计图表/面板/报表要能选数据集，
    /// 设计面板/报表、配置预警规则要能选图表。不写进规则的话，管理员很容易配出"能进页面却处处 403"的角色。
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> CrossModuleImplications =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            [PermissionCodes.DatasourceView] = new[] { PermissionCodes.DatasetDesign, PermissionCodes.AlertManage },
            [PermissionCodes.DatasetView] = new[] { PermissionCodes.ChartDesign, PermissionCodes.PanelDesign, PermissionCodes.ReportDesign },
            [PermissionCodes.ChartView] = new[] { PermissionCodes.PanelDesign, PermissionCodes.ReportDesign, PermissionCodes.AlertManage },
        };

    /// <summary>
    /// 满足某个权限码所需要的全部权限码：它本身、同模块的 *.manage / *.design（当它是 *.view 时）、以及跨模块蕴含它的权限码。
    /// 角色权限矩阵用它判断哪些勾选项已被别的权限包含。
    /// </summary>
    public static IReadOnlyList<string> ImpliedBy(string required)
    {
        required = (required ?? string.Empty).Trim();
        var result = new List<string> { required };
        var dot = required.LastIndexOf('.');
        var isView = dot > 0 && string.Equals(required[(dot + 1)..], "view", StringComparison.OrdinalIgnoreCase);
        if (isView)
        {
            result.Add(required[..dot] + ".manage");
            result.Add(required[..dot] + ".design");
        }
        if (CrossModuleImplications.TryGetValue(required, out var cross)) result.AddRange(cross);
        return result;
    }

    /// <summary>判断已授予的权限码集合是否满足某个要求</summary>
    public static bool Satisfies(IEnumerable<string> granted, string required)
    {
        if (string.IsNullOrWhiteSpace(required)) return true;
        var impliedBy = ImpliedBy(required);

        foreach (var item in granted)
        {
            if (string.IsNullOrWhiteSpace(item)) continue;
            var code = item.Trim();
            if (code == All) return true;
            foreach (var candidate in impliedBy)
            {
                if (string.Equals(code, candidate, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }

    /// <summary>权限码统一小写去空白；不在目录里也不是 "*" 的返回 false</summary>
    public static bool TryNormalize(string? code, out string normalized)
    {
        normalized = (code ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized == All) return true;
        foreach (var item in Items)
        {
            if (string.Equals(item.Code, normalized, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>解析角色 permissions 列（JSON 字符串数组）；格式不对时返回空集合而不是抛异常</summary>
    public static List<string> ParsePermissions(string? json)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            var items = System.Text.Json.JsonSerializer.Deserialize<List<string>>(json);
            if (items == null) return result;
            foreach (var item in items)
            {
                if (TryNormalize(item, out var code) && !result.Contains(code, StringComparer.OrdinalIgnoreCase))
                    result.Add(code);
            }
        }
        catch
        {
            // 历史数据格式不对：按没有权限处理，记录在调用方
        }
        return result;
    }
}
