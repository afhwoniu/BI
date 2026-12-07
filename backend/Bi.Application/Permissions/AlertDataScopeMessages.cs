namespace Bi.Application.Permissions;

/// <summary>
/// 预警与数据范围相关的提示（引擎、规则接口、事件接口共用同一份措辞）。
/// 预警由后台按全量数据定时计算，结果不按查看者过滤，所以当前对受数据范围限制的账号整体不开放；
/// "按所属账号的数据范围计算预警"留作后续阶段。
/// </summary>
public static class AlertDataScopeMessages
{
    /// <summary>受数据范围限制的账号不能新建、保存、启用、手工执行预警规则</summary>
    public const string RuleDenied =
        "当前账号受数据范围限制，不能维护或执行预警规则：预警按全量数据定时计算，会超出该账号的数据范围。请由不受数据范围限制的账号维护。";

    /// <summary>所属账号受限的规则，引擎到期时跳过</summary>
    public const string RuleSkipped =
        "规则所属账号受数据范围限制，预警按全量数据计算，本次已跳过。请由不受数据范围限制的账号打开并保存该规则（保存后由其接手），或解除该账号的数据范围限制。";

    /// <summary>受数据范围限制的账号看不到预警事件</summary>
    public const string EventHidden =
        "当前账号受数据范围限制，暂不提供预警事件查看：预警事件是按全量数据计算出的汇总值。";
}
