using System.Text.RegularExpressions;

namespace Bi.Application.Sql;

/// <summary>可视化表关联（阶段8）的配置与 SQL 生成。生成的 SQL 存回数据集 sql_text——之后就是普通 SQL 数据集。</summary>

/// <summary>关联里的一个表（首表为主表）</summary>
public sealed record JoinTableRef(string Table);

/// <summary>一条关联：joinType = inner / left</summary>
public sealed record JoinRelation
{
    public string JoinType { get; init; } = "left";
    public string LeftTable { get; init; } = string.Empty;
    public string LeftColumn { get; init; } = string.Empty;
    public string RightTable { get; init; } = string.Empty;
    public string RightColumn { get; init; } = string.Empty;
}

/// <summary>输出列（勾选哪些表的哪些列进结果）</summary>
public sealed record JoinOutputColumn
{
    public string Table { get; init; } = string.Empty;
    public string Column { get; init; } = string.Empty;

    /// <summary>输出别名；空 = 用列名（重名时构建器自动加后缀并给警告）</summary>
    public string? Alias { get; init; }
}

/// <summary>关联定义</summary>
public sealed record JoinDefinition
{
    public List<JoinTableRef> Tables { get; init; } = new();
    public List<JoinRelation> Relations { get; init; } = new();
    public List<JoinOutputColumn> Outputs { get; init; } = new();
}

public sealed record JoinBuildResult
{
    public string Sql { get; init; } = string.Empty;

    /// <summary>输出列名（含重名自动改名后的最终结果）</summary>
    public List<string> Columns { get; init; } = new();

    /// <summary>构建提示（重名改名、同名关联推荐等）</summary>
    public List<string> Warnings { get; init; } = new();
}

public static class JoinSqlBuilder
{
    /// <summary>
    /// 生成关联 SQL。表名/列名经真实元数据校验（columnsOf 返回某表的列集合），并按方言加引号——
    /// 生成的 SQL 只读（纯 SELECT/JOIN），随后照常经统一网关校验执行。
    /// </summary>
    /// <param name="columnsOf">表名 → 列名集合（调用方从 SchemaService 取好；表不存在时给空集合）</param>
    public static JoinBuildResult Build(JoinDefinition def, Func<string, IReadOnlyCollection<string>> columnsOf, string dbType)
    {
        var warnings = new List<string>();
        var dialect = BusinessDbConnectionFactory.NormalizeType(dbType);
        var quoted = dialect switch
        {
            "mysql" => "`{0}`",
            "sqlserver" => "[{0}]",
            _ => "\"{0}\""
        };
        string Q(string identifier) => string.Format(quoted, identifier);

        var tables = (def.Tables ?? new List<JoinTableRef>()).Select(t => (t.Table ?? string.Empty).Trim()).ToList();
        if (tables.Count == 0) return Fail("请选择主表");
        if (tables.Count > 5) return Fail("最多关联 5 张表");
        foreach (var t in tables)
        {
            if (!SqlIdentifier.IsValidName(t)) return Fail($"表名 \"{t}\" 不合法");
            if (columnsOf(t).Count == 0) return Fail($"表 \"{t}\" 不存在或没有列，请刷新表清单");
        }

        // 别名 t0..tN（首表为主表）
        var aliasOf = tables.Select((t, i) => (t, alias: $"t{i}")).ToDictionary(x => x.t, x => x.alias, StringComparer.OrdinalIgnoreCase);

        // 关联：类型白名单；两侧表必须在关联清单里、列必须存在；从主表出发逐级关联（每条关联的一侧必须已出现）
        var relations = def.Relations ?? new List<JoinRelation>();
        if (tables.Count > 1 && relations.Count == 0) return Fail("请配置表之间的关联");
        var joined = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { tables[0] };
        var joinClauses = new List<string>();
        foreach (var r in relations)
        {
            var joinType = (r.JoinType ?? "left").Trim().ToLowerInvariant();
            if (joinType is not ("inner" or "left")) return Fail($"关联类型 \"{r.JoinType}\" 不支持（只支持 inner / left）");
            var lt = (r.LeftTable ?? string.Empty).Trim();
            var rt = (r.RightTable ?? string.Empty).Trim();
            var lc = (r.LeftColumn ?? string.Empty).Trim();
            var rc = (r.RightColumn ?? string.Empty).Trim();
            if (!tables.Contains(lt, StringComparer.OrdinalIgnoreCase)) return Fail($"关联的左侧表 \"{lt}\" 不在关联清单里");
            if (!tables.Contains(rt, StringComparer.OrdinalIgnoreCase)) return Fail($"关联的右侧表 \"{rt}\" 不在关联清单里");
            if (!SqlIdentifier.IsValidName(lc)) return Fail($"关联列 \"{lc}\" 不合法");
            if (!SqlIdentifier.IsValidName(rc)) return Fail($"关联列 \"{rc}\" 不合法");
            if (!columnsOf(lt).Contains(lc, StringComparer.OrdinalIgnoreCase)) return Fail($"表 \"{lt}\" 没有列 \"{lc}\"");
            if (!columnsOf(rt).Contains(rc, StringComparer.OrdinalIgnoreCase)) return Fail($"表 \"{rt}\" 没有列 \"{rc}\"");
            // 一侧已出现在关联链上、另一侧是新表（SQL 的 ON 只能引用前面已 JOIN 的表）
            var known = joined.Contains(lt, StringComparer.OrdinalIgnoreCase) ? lt
                      : joined.Contains(rt, StringComparer.OrdinalIgnoreCase) ? rt : null;
            if (known == null) return Fail($"关联 \"{lt} ↔ {rt}\" 的两侧都还没被关联过，请按从主表出发的顺序添加关联");
            var fresh = string.Equals(known, lt, StringComparison.OrdinalIgnoreCase) ? rt : lt;
            if (joined.Contains(fresh, StringComparer.OrdinalIgnoreCase)) return Fail($"表 \"{fresh}\" 被重复关联");
            joined.Add(fresh);
            var keyword = joinType == "inner" ? "INNER JOIN" : "LEFT JOIN";
            joinClauses.Add($"{keyword} {Q(rt)} {aliasOf[rt]} ON {aliasOf[lt]}.{Q(lc)} = {aliasOf[rt]}.{Q(rc)}");
        }

        // 输出列：勾选校验 + 重名自动改名
        var outputs = def.Outputs ?? new List<JoinOutputColumn>();
        if (outputs.Count == 0) return Fail("请勾选输出列");
        var selectParts = new List<string>();
        var finalNames = new List<string>();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in outputs)
        {
            var t = (o.Table ?? string.Empty).Trim();
            var c = (o.Column ?? string.Empty).Trim();
            var alias = (o.Alias ?? string.Empty).Trim();
            if (!tables.Contains(t, StringComparer.OrdinalIgnoreCase)) return Fail($"输出列的表 \"{t}\" 不在关联清单里");
            if (!SqlIdentifier.IsValidName(c)) return Fail($"输出列 \"{c}\" 不合法");
            if (!columnsOf(t).Contains(c, StringComparer.OrdinalIgnoreCase)) return Fail($"表 \"{t}\" 没有列 \"{c}\"");
            var name = alias;
            if (name.Length > 0)
            {
                if (!SqlIdentifier.IsValidName(name)) return Fail($"输出别名 \"{name}\" 不合法");
            }
            else
            {
                name = c;
            }
            // 重名自动改名：列名_2、_3……（同名关联键最常见的冲突），并给提示
            var final = name;
            var suffix = 2;
            while (!usedNames.Add(final))
            {
                final = $"{name}_{suffix++}";
            }
            if (!string.Equals(final, name, StringComparison.OrdinalIgnoreCase))
                warnings.Add($"输出列重名：\"{t}.{c}\" 已自动改名为 \"{final}\"");
            selectParts.Add($"{aliasOf[t]}.{Q(c)} AS {Q(final)}");
            finalNames.Add(final);
        }

        var sql = $"SELECT {string.Join(", ", selectParts)} FROM {Q(tables[0])} {aliasOf[tables[0]]}"
                  + (joinClauses.Count > 0 ? " " + string.Join(" ", joinClauses) : string.Empty);
        return new JoinBuildResult { Sql = sql, Columns = finalNames, Warnings = warnings };
    }

    /// <summary>从两表的列清单推荐关联字段（同名列，忽略大小写；排除通用审计列）</summary>
    public static List<(string LeftColumn, string RightColumn)> RecommendRelations(
        IReadOnlyCollection<string> leftColumns, IReadOnlyCollection<string> rightColumns)
    {
        var generic = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "id", "created_at", "updated_at", "isdeleted", "is_deleted", "createdby", "created_by", "remark", "sortorder", "sort_order" };
        var result = new List<(string, string)>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var lc in leftColumns)
        {
            if (generic.Contains(lc)) continue;
            var rc = rightColumns.FirstOrDefault(c => c.Equals(lc, StringComparison.OrdinalIgnoreCase) && !generic.Contains(c));
            if (rc != null && used.Add(lc)) result.Add((lc, rc));
        }
        return result;
    }

    private static JoinBuildResult Fail(string message)
        => new JoinBuildResult { Sql = string.Empty, Columns = new List<string>(), Warnings = new List<string> { message } };
}
