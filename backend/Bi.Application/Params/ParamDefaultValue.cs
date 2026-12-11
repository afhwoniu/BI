namespace Bi.Application.Params;

/// <summary>
/// 参数默认值规则（纯函数，前后端各一份、同一组测试向量核对）。
/// 服务端在查询时计算：所以"本月"每天都是当月，匿名访客也能用；
/// "当前用户组织/科室"两类需要登录账号，由 ChartParamCore 单独处理（要查账号所属组织）。
/// 区间约定：含开始日、含结束日；落到 SQL 时由参数解析统一转成「&gt;= 开始 且 &lt; 结束日次日」。
/// </summary>
public static class ParamDefaultValue
{
    /// <summary>全部规则码（含旧值 currentMonth 的兼容）。前端下拉与后端校验都用它</summary>
    public static readonly IReadOnlyList<string> Sources = new[]
    {
        "fixed", "today", "yesterday", "thisWeek", "last7Days", "last30Days",
        "thisMonth", "currentMonth", "lastMonth", "thisQuarter", "thisYear", "lastYear",
        "currentUserOrg", "currentUserDept",
    };

    /// <summary>带"当前用户"语义、需要登录账号的规则（ChartParamCore 里单独解析）</summary>
    public static bool NeedsUserOrg(string? source)
        => source is "currentUserOrg" or "currentUserDept";

    /// <summary>规则是否产出日期区间（只能用于时间角色的参数）</summary>
    public static bool ProducesDateRange(string? source) => source switch
    {
        "fixed" => true,   // fixed 可能是日期也可能是别的值，按调用方角色判断
        "today" or "yesterday" or "thisWeek" or "last7Days" or "last30Days"
        or "thisMonth" or "currentMonth" or "lastMonth" or "thisQuarter" or "thisYear" or "lastYear" => true,
        _ => false,
    };

    /// <summary>
    /// 解析默认值。返回的 Values：时间角色是 [开始, 结束]（yyyy-MM-dd）；其他角色是取值列表（fixed 拆逗号）。
    /// Error 非空 = 规则用错了地方（例如把"本月"配给了科室参数），调用方要拒绝。
    /// </summary>
    public static (List<string> Values, string? Error) Resolve(string? source, string? fixedValue, string role, DateTime today)
    {
        switch ((source ?? string.Empty).Trim())
        {
            case "":
            case "currentUserOrg":
            case "currentUserDept":
                // 空 / 当前用户两类不在这里处理（前者没有默认值，后者在 ChartParamCore 里按账号解析）
                return (new List<string>(), null);

            case "fixed":
            {
                // 原样返回（多值拆逗号）；时间角色的区间语义由 ChartParamCore 的 time 分支解析
                var values = (fixedValue ?? string.Empty).Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                return (values, null);
            }

            // ---------- 以下都产出日期区间，只能配在时间角色的参数上；配错角色时返回错误且不带值 ----------
            case "today": return RangeRule(source, role, today, t => (t, t));
            case "yesterday": return RangeRule(source, role, today, t => (t.AddDays(-1), t.AddDays(-1)));
            case "thisWeek":
            {
                // 本周一（ISO 周，周一为一周开始）
                var dow = (int)today.DayOfWeek; // 周日=0
                var monday = today.AddDays(dow == 0 ? -6 : 1 - dow);
                return RangeRule(source, role, today, t => (monday, t));
            }
            case "last7Days": return RangeRule(source, role, today, t => (t.AddDays(-6), t));
            case "last30Days": return RangeRule(source, role, today, t => (t.AddDays(-29), t));
            case "thisMonth":
            case "currentMonth": // 旧默认值来源的兼容写法
                return RangeRule(source, role, today, t => (new DateTime(t.Year, t.Month, 1), t));
            case "lastMonth":
            {
                var first = new DateTime(today.Year, today.Month, 1).AddMonths(-1);
                var last = new DateTime(today.Year, today.Month, 1).AddDays(-1);
                return RangeRule(source, role, today, _ => (first, last));
            }
            case "thisQuarter":
            {
                var quarterStartMonth = (today.Month - 1) / 3 * 3 + 1;
                return RangeRule(source, role, today, t => (new DateTime(t.Year, quarterStartMonth, 1), t));
            }
            case "thisYear": return RangeRule(source, role, today, t => (new DateTime(t.Year, 1, 1), t));
            case "lastYear": return RangeRule(source, role, today, _ => (new DateTime(today.Year - 1, 1, 1), new DateTime(today.Year - 1, 12, 31)));

            default:
                return (new List<string>(), $"未知的默认值规则 \"{source}\"");
        }
    }

    /// <summary>日期区间规则的统一出口：角色对（time）才返回区间，配错角色返回错误且不带值</summary>
    private static (List<string> Values, string? Error) RangeRule(
        string? source, string role, DateTime today, Func<DateTime, (DateTime Start, DateTime End)> range)
    {
        if (!string.Equals(role, "time", StringComparison.OrdinalIgnoreCase))
            return (new List<string>(), $"参数的默认值规则是\"{ChineseName(source ?? "")}\"，只能用于时间角色的参数");
        var (start, end) = range(today);
        return (new List<string> { start.ToString("yyyy-MM-dd"), end.ToString("yyyy-MM-dd") }, null);
    }

    /// <summary>规则码的中文名（提示信息用）</summary>
    public static string ChineseName(string source) => source switch
    {
        "fixed" => "固定值",
        "today" => "今日",
        "yesterday" => "昨日",
        "thisWeek" => "本周",
        "last7Days" => "近 7 天",
        "last30Days" => "近 30 天",
        "thisMonth" or "currentMonth" => "本月",
        "lastMonth" => "上月",
        "thisQuarter" => "本季度",
        "thisYear" => "今年",
        "lastYear" => "去年",
        "currentUserOrg" => "当前用户机构",
        "currentUserDept" => "当前用户科室",
        _ => source,
    };
}
