using System.Text;
using Bi.Application.Sql;

namespace Bi.Application.Permissions;

/// <summary>行过滤改写结果</summary>
public sealed class RowFilterSqlRewrite
{
    public required string Sql { get; init; }

    public required List<BusinessSqlParam> Parameters { get; init; }

    /// <summary>被加上行过滤条件的基表个数</summary>
    public int FilteredTables { get; init; }

    /// <summary>不含所需机构/科室字段、被置为空结果的基表个数</summary>
    public int DeniedTables { get; init; }
}

/// <summary>
/// AI 路径的行级约束：把 SQL 里对基表的引用（FROM / JOIN / 逗号关联，含子查询与 CTE 之内）改写成
/// <c>(SELECT * FROM 表 WHERE 机构列 IN (...) AND 科室列 IN (...)) AS 原别名</c>。
///
/// 约束对象是"AI 生成、用户可间接影响"的 SQL，所以原则是宁可报错也不放过：
///  - 只认得出来的写法才放行：字符串里出现反斜杠引号、MySQL 可执行注释、PG 美元引号这类会让"我看到的 SQL"
///    和"数据库看到的 SQL"不一致的写法，直接拒绝；
///  - 每个 FROM/JOIN 后面都必须落到一个能判断的表引用上，判断不了就拒绝（不会静默跳过）；
///  - 不含所需机构/科室字段、又没有登记为豁免的表，一律改写成空结果（而不是原样放行）；
///  - 受限账号的查询只允许使用常见函数白名单，避免借助读表函数绕开行过滤。
/// 即使 CTE / 表函数识别错了，也只会多包一层或报错（包装里仍按原作用域解析表名），不会少过滤。
/// </summary>
public static class RowFilterSqlRewriter
{
    /// <summary>包装里基表的别名（避开常见业务别名）</summary>
    public const string BaseAlias = "__bi_rp";

    private const string SqlParameterPrefix = "__rp_";

    public static async Task<RowFilterSqlRewrite> RewriteAsync(
        string sql, PermissionFieldMap map, IReadOnlyList<DataPermissionFilter> userFilters, string dbType,
        Func<string, Task<IReadOnlyDictionary<string, string>?>> getColumns, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(userFilters);
        ArgumentNullException.ThrowIfNull(getColumns);
        if (string.IsNullOrWhiteSpace(sql)) throw new RowPermissionDeniedException("SQL 为空");
        if (userFilters.Count == 0) throw new ArgumentException("调用方应先判断账号是否受数据范围限制", nameof(userFilters));

        var dialect = BusinessDbConnectionFactory.NormalizeType(dbType);
        // 生成的参数名统一带这个前缀：原 SQL 里已经出现同样的写法时无法区分，直接拒绝
        if (sql.Contains(SqlParameterPrefix, StringComparison.Ordinal))
            throw new RowPermissionDeniedException("SQL 里含有与行级过滤参数相同的写法（__rp_），无法安全判断数据范围，已拒绝执行。请换个问法。");
        var tokens = Tokenize(sql, dialect, out var ambiguousReason);
        if (ambiguousReason != null) throw new RowPermissionDeniedException(ambiguousReason);

        return await new Scanner(sql, tokens, dialect, map, userFilters, getColumns).RunAsync(ct);
    }

    // --------------------------- 词法 ---------------------------

    private enum TokKind { Blank, Comment, Word, Quoted, Str, Num, Other }

    private readonly struct Tok(TokKind kind, string text, int start)
    {
        public TokKind Kind { get; } = kind;
        public string Text { get; } = text;
        public int Start { get; } = start;
        public int End { get; } = start + text.Length;
    }

    private static bool IsSpaceOrControl(char c) => char.IsWhiteSpace(c) || char.IsControl(c);

    private static bool IsNewLine(char c) => c == '\n' || c == '\r' || c == '\u0085' || c == '\u2028' || c == '\u2029';

    /// <summary>
    /// 分词。空白与注释也保留成词元，输出时原样抄回。
    /// 这里对字符串/注释边界的理解必须与数据库一致（否则可能把真正的 FROM 划进字符串里），
    /// 凡是两种理解会产生不同边界的写法都返回原因（调用方拒绝执行）。
    /// </summary>
    private static List<Tok> Tokenize(string sql, string dialect, out string? ambiguous)
    {
        ambiguous = null;
        var mySql = dialect == "mysql";
        var tokens = new List<Tok>(sql.Length / 4 + 16);
        var i = 0;
        var n = sql.Length;

        while (i < n)
        {
            var start = i;
            var c = sql[i];

            if (char.IsWhiteSpace(c))
            {
                while (i < n && char.IsWhiteSpace(sql[i])) i++;
                tokens.Add(new Tok(TokKind.Blank, sql[start..i], start));
                continue;
            }

            // -- 行注释：MySQL/Doris 要求第二个横线后是空白或控制字符，否则是两个负号
            if (c == '-' && i + 1 < n && sql[i + 1] == '-' && (!mySql || i + 2 >= n || IsSpaceOrControl(sql[i + 2])))
            {
                i += 2;
                while (i < n && !IsNewLine(sql[i])) i++;
                tokens.Add(new Tok(TokKind.Comment, sql[start..i], start));
                continue;
            }

            // MySQL/Doris 的 # 行注释
            if (c == '#' && mySql)
            {
                i++;
                while (i < n && !IsNewLine(sql[i])) i++;
                tokens.Add(new Tok(TokKind.Comment, sql[start..i], start));
                continue;
            }

            // 块注释（不按嵌套处理：数据库允许嵌套时它看到的注释只会比我看到的长或相等）
            if (c == '/' && i + 1 < n && sql[i + 1] == '*')
            {
                if (mySql && i + 2 < n && sql[i + 2] == '!')
                    ambiguous ??= "SQL 里含有 MySQL 可执行注释（/*! */），无法安全判断数据范围";
                i += 2;
                while (i + 1 < n && !(sql[i] == '*' && sql[i + 1] == '/')) i++;
                i = Math.Min(i + 2, n);
                tokens.Add(new Tok(TokKind.Comment, sql[start..i], start));
                continue;
            }

            // 字符串：'...'；MySQL 未开启 ANSI_QUOTES 时 "..." 也是字符串
            if (c == '\'' || (c == '"' && mySql))
            {
                var quote = c;
                i++;
                while (i < n)
                {
                    var d = sql[i];
                    if (d == '\\' && i + 1 < n)
                    {
                        // 反斜杠是否转义引号取决于模式/方言，两种理解会把后面的代码划进或不划进字符串
                        if (sql[i + 1] == '\'' || sql[i + 1] == '"')
                            ambiguous ??= "SQL 的字符串里含有反斜杠加引号，无法安全判断数据范围";
                        i += 2;
                        continue;
                    }
                    if (d == quote)
                    {
                        if (i + 1 < n && sql[i + 1] == quote)
                        {
                            i += 2;
                            continue;
                        }
                        i++;
                        break;
                    }
                    i++;
                }
                tokens.Add(new Tok(TokKind.Str, sql[start..i], start));
                continue;
            }

            // 带引号的标识符：PG/SQL Server "x"、MySQL `x`（内部引号成对出现表示转义）
            if ((c == '"' && !mySql) || (c == '`' && mySql))
            {
                i++;
                while (i < n)
                {
                    if (sql[i] == c)
                    {
                        if (i + 1 < n && sql[i + 1] == c)
                        {
                            i += 2;
                            continue;
                        }
                        i++;
                        break;
                    }
                    i++;
                }
                tokens.Add(new Tok(TokKind.Quoted, sql[start..i], start));
                continue;
            }

            // SQL Server 的 [x]（]] 表示转义）。其它方言里方括号是普通字符（如 PG 的数组下标），不能整体跳过
            if (c == '[' && dialect == "sqlserver")
            {
                i++;
                while (i < n && sql[i] != ']') i++;
                if (i < n) i++;
                tokens.Add(new Tok(TokKind.Quoted, sql[start..i], start));
                continue;
            }

            // PG 美元引号 $$...$$ / $tag$...$tag$：内容里的引号不配对，无法可靠分词
            if (c == '$' && dialect == "postgres")
            {
                var j = i + 1;
                while (j < n && (char.IsAsciiLetterOrDigit(sql[j]) || sql[j] == '_')) j++;
                if (j < n && sql[j] == '$')
                    ambiguous ??= "SQL 里含有美元引号字符串（$...$），无法安全判断数据范围";
                i++;
                tokens.Add(new Tok(TokKind.Other, "$", start));
                continue;
            }

            if (char.IsAsciiDigit(c))
            {
                i++;
                while (i < n && (char.IsAsciiLetterOrDigit(sql[i]) || sql[i] == '_' || sql[i] == '.')) i++;
                tokens.Add(new Tok(TokKind.Num, sql[start..i], start));
                continue;
            }

            if (char.IsAsciiLetter(c) || c == '_' || c >= 0x80)
            {
                i++;
                while (i < n && (char.IsAsciiLetterOrDigit(sql[i]) || sql[i] == '_' || sql[i] == '$' || sql[i] >= 0x80)) i++;
                tokens.Add(new Tok(TokKind.Word, sql[start..i], start));
                continue;
            }

            i++;
            tokens.Add(new Tok(TokKind.Other, sql.Substring(start, 1), start));
        }

        return tokens;
    }

    /// <summary>去掉引号并还原转义</summary>
    private static string Inner(string token)
    {
        if (token.Length >= 2)
        {
            var quote = token[0];
            if (quote == '[' && token[^1] == ']') return token[1..^1].Replace("]]", "]");
            if ((quote == '"' || quote == '`') && token[^1] == quote) return token[1..^1].Replace($"{quote}{quote}", $"{quote}");
        }
        return token;
    }

    /// <summary>只按 ASCII 折叠大小写（数据库的关键字只认 ASCII）</summary>
    private static string Upper(string word)
    {
        var chars = word.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
            if (chars[i] is >= 'a' and <= 'z') chars[i] = (char)(chars[i] - 32);
        return new string(chars);
    }

    // --------------------------- 关键字表 ---------------------------

    /// <summary>后面直接跟左括号但不是函数调用的关键字（语法的一部分）</summary>
    private static readonly HashSet<string> SyntaxParenKeywords = new(StringComparer.Ordinal)
    {
        "ALL", "AND", "ANY", "APPLY", "ARRAY", "AS", "BETWEEN", "BINARY", "BY", "CASE", "CROSS", "DISTINCT",
        "ELSE", "EXCEPT", "EXISTS", "FETCH", "FILTER", "FORCE", "FOR", "FROM", "FULL", "GROUP", "HAVING", "IGNORE",
        "IN", "INNER", "INTERSECT", "IS", "JOIN", "LATERAL", "LEFT", "LIKE", "LIMIT", "NATURAL", "NOT", "OFFSET",
        "ON", "OR", "ORDER", "OUTER", "OVER", "PARTITION", "RIGHT", "ROW", "SELECT", "SOME", "TABLE", "THEN", "TOP",
        "INDEX", "KEY", "UNION", "USING", "VALUES", "WHEN", "WHERE", "WITH", "WITHIN", "XOR",
    };

    /// <summary>这些关键字出现在表名之后时不是别名</summary>
    private static readonly HashSet<string> NonAliasKeywords = new(StringComparer.Ordinal)
    {
        "AND", "ANTI", "ASOF", "CROSS", "ELSE", "END", "EXCEPT", "FETCH", "FOR", "FORCE", "FULL", "GROUP", "HAVING",
        "IGNORE", "IN", "INNER", "INTERSECT", "INTO", "IS", "JOIN", "LATERAL", "LEFT", "LIKE", "LIMIT", "NATURAL",
        "NOT", "OFFSET", "ON", "ONLY", "OPTION", "OR", "ORDER", "OUTER", "OVER", "PARTITION", "PIVOT", "QUALIFY",
        "RETURNING", "RIGHT", "SELECT", "SEMI", "SET", "STRAIGHT_JOIN", "TABLESAMPLE", "THEN", "UNION", "UNPIVOT",
        "USE", "USING", "VALUES", "WHEN", "WHERE", "WINDOW", "WITH", "XOR",
    };

    /// <summary>结束 FROM 子句的关键字：之后的逗号不再表示"下一张表"（ON/USING 不算，MySQL 允许 JOIN ... ON 条件, 表）</summary>
    private static readonly HashSet<string> FromListEnders = new(StringComparer.Ordinal)
    {
        "EXCEPT", "FETCH", "FOR", "GROUP", "HAVING", "INTERSECT", "LIMIT", "OFFSET", "OPTION", "ORDER", "QUALIFY",
        "SELECT", "UNION", "WHERE", "WINDOW",
    };

    /// <summary>SQL Server 旧式表提示（不带 WITH）：表名后面直接跟左括号时，括号里是这些词才按提示处理</summary>
    private static readonly HashSet<string> SqlServerTableHints = new(StringComparer.Ordinal)
    {
        "FORCESEEK", "HOLDLOCK", "KEEPDEFAULTS", "KEEPIDENTITY", "NOLOCK", "NOWAIT", "READCOMMITTED",
        "READPAST", "READUNCOMMITTED", "REPEATABLEREAD", "ROWLOCK", "SERIALIZABLE", "TABLOCK", "TABLOCKX",
        "UPDLOCK", "XLOCK",
    };

    /// <summary>
    /// 受限账号的查询里允许出现的函数（含类型名、窗口函数、JSON 函数与常见的集合返回函数）。
    /// 不在表里的一律拒绝：读表类函数（如 PG 的 table_to_xml / query_to_xml）会绕开行过滤。
    /// 遇到正常的函数被拦，把函数名加到这里即可。
    /// </summary>
    private static readonly HashSet<string> AllowedFunctions = new(StringComparer.Ordinal)
    {
        // 类型转换 / 类型名
        "BIGINT", "BINARY_DOUBLE", "BIT", "BOOLEAN", "CAST", "CHAR", "CHARACTER", "CONVERT", "DATE", "DATETIME",
        "DATETIMEV2", "DATETIMEV3", "DATEV2", "DEC", "DECIMAL", "DECIMALV2", "DECIMALV3", "DOUBLE", "FLOAT", "HUGEINT",
        "INT", "INT2", "INT4", "INT8", "INTEGER", "JSON", "JSONB", "LARGEINT", "NCHAR", "NUMERIC", "NVARCHAR", "REAL",
        "SMALLINT", "STRING", "TEXT", "TIME", "TIMESTAMP", "TINYINT", "TRY_CAST", "TRY_CONVERT", "VARBINARY", "VARCHAR",
        // 空值 / 条件
        "CASEWHEN", "CHOOSE", "COALESCE", "IF", "IFNULL", "IIF", "ISNOTNULL", "ISNULL", "NONNULL", "NULLIF", "NVL", "NVL2",
        // 数学
        "ABS", "ACOS", "ASIN", "ATAN", "ATAN2", "ATN2", "BIT_AND", "BIT_OR", "BIT_XOR", "CBRT", "CEIL", "CEILING",
        "CONV", "COS", "COT", "DEGREES", "DIV", "EXP", "FLOOR", "GREATEST", "LEAST", "LN", "LOG", "LOG10", "LOG2",
        "MOD", "PI", "POW", "POWER", "RADIANS", "RAND", "RANDOM", "ROUND", "SIGN", "SIN", "SQRT", "SQUARE", "TAN", "TRUNC",
        // 日期时间
        "ADD_MONTHS", "ADDDATE", "ADDTIME", "AGE", "CONVERT_TZ", "CURRENT_DATE", "CURRENT_TIME", "CURRENT_TIMESTAMP",
        "CURDATE", "CURTIME", "DATEADD", "DATEDIFF", "DATEDIFF_BIG", "DATEFROMPARTS", "DATE_ADD", "DATE_DIFF",
        "DATE_FORMAT", "DATE_PART", "DATE_SUB", "DATE_TRUNC", "DATENAME", "DATEPART", "DATETIMEFROMPARTS", "DAY",
        "DAYNAME", "DAYOFMONTH", "DAYOFWEEK", "DAYOFYEAR", "DAYS_ADD", "DAYS_SUB", "EOMONTH", "EXTRACT", "FROM_DAYS",
        "FROM_UNIXTIME", "GETDATE", "GET_FORMAT", "GETUTCDATE", "HOURS_ADD", "HOUR", "LAST_DAY", "LOCALTIME",
        "LOCALTIMESTAMP", "MAKEDATE", "MAKETIME", "MICROSECOND", "MINUTES_ADD", "MINUTE", "MINUTES_SUB", "MONTH",
        "MONTHNAME", "MONTHS_ADD", "MONTHS_BETWEEN", "MONTHS_SUB", "NOW", "PERIOD_ADD", "PERIOD_DIFF", "QUARTER",
        "SEC_TO_TIME", "SECONDS_ADD", "SECOND", "STR_TO_DATE", "SUBDATE", "SUBTIME", "SYSDATE", "SYSDATETIME",
        "SYSUTCDATETIME", "TIME_DIFF", "TIME_FORMAT", "TIME_TO_SEC", "TIMEDIFF", "TIMESTAMPADD", "TIMESTAMPDIFF",
        "TO_CHAR", "TO_DATE", "TO_DATETIME", "TO_DAYS", "TO_NUMBER", "TO_SECONDS", "TO_TIMESTAMP", "UNIX_TIMESTAMP",
        "UTC_DATE", "UTC_TIME", "UTC_TIMESTAMP", "WEEK", "WEEKDAY", "WEEKOFYEAR", "YEAR", "YEARS_ADD", "YEARWEEK",
        "YEARS_SUB",
        // 字符串
        "ASCII", "BIN", "BIT_LENGTH", "BTRIM", "CHARINDEX", "CHAR_LENGTH", "CHARACTER_LENGTH", "CHR", "CONCAT",
        "CONCAT_WS", "ELT", "ENDS_WITH", "FIELD", "FIND_IN_SET", "FORMAT", "FORMAT_NUMBER", "FROM_BASE64", "HEX",
        "INITCAP", "INSERT", "INSTR", "LCASE", "LEFT", "LENGTH", "LEN", "LOCATE", "LOWER", "LPAD", "LTRIM", "MID",
        "MONEY_FORMAT", "NCHAR", "OCT", "OCTET_LENGTH", "ORD", "OVERLAY", "PAD", "PATINDEX", "POSITION", "QUOTE",
        "REGEXP_EXTRACT", "REGEXP_INSTR", "REGEXP_LIKE", "REGEXP_REPLACE", "REGEXP_SUBSTR", "REPEAT", "REPLACE",
        "REPLICATE", "REVERSE", "RIGHT", "RPAD", "RTRIM", "SOUNDEX", "SPACE", "SPLIT", "SPLIT_PART", "STARTS_WITH",
        "STR", "STRCMP", "STRLEFT", "STRPOS", "STRRIGHT", "STUFF", "STRING_ESCAPE", "SUBSTR", "SUBSTRING",
        "SUBSTRING_INDEX", "TO_BASE64", "TRANSLATE", "TRIM", "UCASE", "UNHEX", "UNICODE", "UPPER",
        // 聚合 / 窗口
        "ANY_VALUE", "APPROX_COUNT_DISTINCT", "ARRAY_AGG", "AVG", "COLLECT_LIST", "COLLECT_SET", "COUNT", "COUNT_BIG",
        "CUME_DIST", "DENSE_RANK", "FIRST_VALUE", "GROUPING", "GROUPING_ID", "GROUP_CONCAT", "LAG", "LAST_VALUE",
        "LEAD", "MAX", "MEDIAN", "MIN", "NTH_VALUE", "NTILE", "PERCENTILE", "PERCENTILE_APPROX", "PERCENTILE_CONT",
        "PERCENTILE_DISC", "PERCENT_RANK", "RANK", "ROW_NUMBER", "STDDEV", "STDDEV_POP", "STDDEV_SAMP", "STRING_AGG",
        "SUM", "VAR_POP", "VAR_SAMP", "VARIANCE",
        // 哈希 / 校验
        "CRC32", "HASH", "HASHBYTES", "MD5", "SHA", "SHA1", "SHA2",
        // JSON
        "GET_JSON_DOUBLE", "GET_JSON_INT", "GET_JSON_STRING", "ISJSON", "JSONB_AGG", "JSONB_ARRAY_ELEMENTS",
        "JSONB_ARRAY_ELEMENTS_TEXT", "JSONB_BUILD_ARRAY", "JSONB_BUILD_OBJECT", "JSONB_EACH", "JSONB_EACH_TEXT",
        "JSONB_EXTRACT", "JSONB_EXTRACT_ISNULL", "JSONB_EXTRACT_STRING", "JSONB_INSERT", "JSONB_KEYS", "JSONB_LENGTH",
        "JSONB_OBJECT_AGG", "JSONB_OBJECT_KEYS", "JSONB_SET", "JSONB_TYPE", "JSONB_TYPEOF", "JSON_AGG", "JSON_ARRAY",
        "JSON_ARRAYAGG", "JSON_ARRAY_ELEMENTS", "JSON_ARRAY_ELEMENTS_TEXT", "JSON_BUILD_ARRAY", "JSON_BUILD_OBJECT",
        "JSON_CONTAINS", "JSON_CONTAINS_PATH", "JSON_EACH", "JSON_EACH_TEXT", "JSON_EXISTS", "JSON_EXTRACT",
        "JSON_EXTRACT_ISNULL", "JSON_EXTRACT_PATH", "JSON_EXTRACT_PATH_TEXT", "JSON_EXTRACT_STRING", "JSON_KEYS",
        "JSON_LENGTH", "JSON_MODIFY", "JSON_OBJECT", "JSON_OBJECTAGG", "JSON_OBJECT_AGG", "JSON_OBJECT_KEYS",
        "JSON_OVERLAPS", "JSON_PARSE", "JSON_QUERY", "JSON_QUOTE", "JSON_STRING", "JSON_TYPE", "JSON_UNQUOTE",
        "JSON_VALUE", "OPENJSON", "ROW_TO_JSON", "STRING_SPLIT", "TO_JSON", "TO_JSONB",
        // 数组（FROM 位置的集合返回函数只保留由参数展开的几种）
        "ARRAY_APPEND", "ARRAY_CAT", "ARRAY_CONCAT", "ARRAY_CONTAINS", "ARRAY_DISTINCT", "ARRAY_JOIN", "ARRAY_LENGTH",
        "ARRAY_MAX", "ARRAY_MIN", "ARRAY_POSITION", "ARRAY_REMOVE", "ARRAY_SIZE", "ARRAY_SLICE", "ARRAY_SORT",
        "ARRAY_SUM", "ARRAY_TO_STRING", "ARRAY_UNIQUE", "CARDINALITY", "ELEMENT_AT", "GENERATE_SERIES",
        "GENERATE_SUBSCRIPTS", "REGEXP_MATCHES", "REGEXP_SPLIT_TO_ARRAY", "REGEXP_SPLIT_TO_TABLE", "SIZE",
        "STRING_TO_ARRAY", "STRING_TO_TABLE", "STRUCT", "UNNEST",
        // 位图 / 近似（Doris）
        "BITMAP_AND", "BITMAP_BUILD", "BITMAP_COUNT", "BITMAP_FROM_STRING", "BITMAP_HAS_ANY", "BITMAP_OR",
        "BITMAP_TO_STRING", "BITMAP_UNION", "BITMAP_UNION_COUNT", "HLL_CARDINALITY", "HLL_HASH", "HLL_UNION_AGG",
        "NDV", "TOPN",
    };

    // --------------------------- 扫描 ---------------------------

    private enum ParenKind { Subquery, FunctionArgs }

    private enum CtePhase { Header, InBody, AfterBody, ExpectName, Done }

    private sealed class CteScope(int depth, string firstName)
    {
        public int Depth { get; } = depth;

        public List<string> Names { get; } = new() { firstName };

        public CtePhase Phase { get; set; } = CtePhase.Header;

        /// <summary>定义头里是否已经出现 AS（用来区分列清单的括号和定义体的括号）</summary>
        public bool SawAs { get; set; }
    }

    private sealed class Scanner
    {
        private readonly string _sql;
        private readonly List<Tok> _tokens;
        private readonly string _dialect;
        private readonly PermissionFieldMap _map;
        private readonly IReadOnlyList<DataPermissionFilter> _filters;
        private readonly Func<string, Task<IReadOnlyDictionary<string, string>?>> _getColumns;

        private readonly Stack<ParenKind> _parens = new();
        private readonly List<CteScope> _ctes = new();
        private readonly HashSet<int> _cteHeaderNames = new();
        /// <summary>各嵌套层级当前是否处在 FROM 子句里（决定逗号是不是"下一张表"）</summary>
        private readonly Dictionary<int, bool> _fromState = new();
        private readonly Dictionary<string, Task<IReadOnlyDictionary<string, string>?>> _columnCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<BusinessSqlParam> _parameters = new();
        private readonly StringBuilder _output = new();

        private int _depth;
        private bool _expectTable;
        private bool _pendingFrom;
        private int _copyFrom;
        private int _filteredTables;
        private int _deniedTables;

        public Scanner(string sql, List<Tok> tokens, string dialect, PermissionFieldMap map,
            IReadOnlyList<DataPermissionFilter> filters, Func<string, Task<IReadOnlyDictionary<string, string>?>> getColumns)
        {
            _sql = sql;
            _tokens = tokens;
            _dialect = dialect;
            _map = map;
            _filters = filters;
            _getColumns = getColumns;
        }

        public async Task<RowFilterSqlRewrite> RunAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var i = 0;
            while (i < _tokens.Count)
            {
                var t = _tokens[i];
                switch (t.Kind)
                {
                    case TokKind.Blank:
                    case TokKind.Comment:
                        i++;
                        continue;

                    case TokKind.Str:
                    case TokKind.Num:
                        if (_expectTable) throw DeniedUnparsed();
                        i++;
                        continue;

                    case TokKind.Word:
                        {
                            AdvanceCtePhase(i);

                            // 表名位置
                            if (_expectTable)
                            {
                                i = await ParseTableReferenceAsync(i, ct);
                                continue;
                            }

                            // WITH 列表里逗号后面的 CTE 名
                            if (TryRegisterCteName(i)) { i++; continue; }

                            var up = Upper(t.Text);
                            if (up == "WITH" && TryBeginCte(i)) { i++; continue; }

                            var inFunctionArgs = _parens.Count > 0 && _parens.Peek() == ParenKind.FunctionArgs;
                            if (!inFunctionArgs && IsFromKeyword(i, up))
                            {
                                _expectTable = true;
                                _pendingFrom = true;
                                i++;
                                continue;
                            }

                            if (!inFunctionArgs && FromListEnders.Contains(up))
                            {
                                if (_pendingFrom) throw DeniedUnparsed();
                                _fromState.Remove(_depth);
                                i++;
                                continue;
                            }

                            if (_ctes.Count > 0 && _ctes[^1].Depth == _depth && _ctes[^1].Phase == CtePhase.Header && up == "AS")
                                _ctes[^1].SawAs = true;

                            CheckFunction(i, up);
                            i++;
                            continue;
                        }

                    case TokKind.Quoted:
                        {
                            AdvanceCtePhase(i);
                            if (_expectTable)
                            {
                                i = await ParseTableReferenceAsync(i, ct);
                                continue;
                            }
                            if (TryRegisterCteName(i)) { i++; continue; }
                            CheckFunction(i, Upper(Inner(t.Text)));
                            i++;
                            continue;
                        }

                    default:
                        {
                            AdvanceCtePhase(i);
                            switch (t.Text)
                            {
                                case "(":
                                    i = OpenParen(i);
                                    continue;
                                case ")":
                                    i = CloseParen(i);
                                    continue;
                                case ",":
                                    if (IsInFromClause(_depth))
                                    {
                                        _expectTable = true;
                                        _pendingFrom = true;
                                    }
                                    i++;
                                    continue;
                                case ";":
                                    if (_pendingFrom) throw DeniedUnparsed();
                                    i++;
                                    continue;
                                default:
                                    if (_expectTable && t.Text != ".") throw DeniedUnparsed();
                                    i++;
                                    continue;
                            }
                        }
                }
            }

            if (_pendingFrom) throw DeniedUnparsed();
            _output.Append(_sql, _copyFrom, _sql.Length - _copyFrom);
            return new RowFilterSqlRewrite
            {
                Sql = _output.ToString(),
                Parameters = _parameters,
                FilteredTables = _filteredTables,
                DeniedTables = _deniedTables
            };
        }

        // ---- 工具 ----

        private bool IsInFromClause(int depth) => _fromState.TryGetValue(depth, out var value) && value;

        private int Next(int i)
        {
            for (var j = i; j < _tokens.Count; j++)
                if (_tokens[j].Kind != TokKind.Blank && _tokens[j].Kind != TokKind.Comment) return j;
            return -1;
        }

        private int Prev(int i)
        {
            for (var j = i - 1; j >= 0; j--)
                if (_tokens[j].Kind != TokKind.Blank && _tokens[j].Kind != TokKind.Comment) return j;
            return -1;
        }

        private bool IsPunct(int i, string text) => i >= 0 && i < _tokens.Count && _tokens[i].Kind == TokKind.Other && _tokens[i].Text == text;

        private bool IsName(int i) => i >= 0 && i < _tokens.Count && (_tokens[i].Kind == TokKind.Word || _tokens[i].Kind == TokKind.Quoted);

        private string WordAt(int i) => Upper(_tokens[i].Text);

        /// <summary>左括号（下标 open）对应的右括号下标</summary>
        private int MatchClose(int open)
        {
            var level = 0;
            for (var j = open; j < _tokens.Count; j++)
            {
                if (_tokens[j].Kind != TokKind.Other) continue;
                if (_tokens[j].Text == "(") level++;
                else if (_tokens[j].Text == ")" && --level == 0) return j;
            }
            return -1;
        }

        private static RowPermissionDeniedException DeniedUnparsed() => new(
            "AI 生成的 SQL 含有无法识别的表引用写法，当前账号受数据范围限制，出于数据安全已拒绝执行。请换个更简单的问法。");

        // ---- 关键字 ----

        /// <summary>FROM / JOIN / STRAIGHT_JOIN 引出一个表引用。a IS [NOT] DISTINCT FROM b 里的 FROM 不算。</summary>
        private bool IsFromKeyword(int i, string up)
        {
            if (up == "JOIN") return true;
            if (up == "STRAIGHT_JOIN") return IsInFromClause(_depth);
            if (up != "FROM") return false;

            var p1 = Prev(i);
            if (p1 < 0 || _tokens[p1].Kind != TokKind.Word || WordAt(p1) != "DISTINCT") return true;
            var p2 = Prev(p1);
            if (p2 < 0 || _tokens[p2].Kind != TokKind.Word) return true;
            var w2 = WordAt(p2);
            var isDistinctFrom = w2 == "IS" || (w2 == "NOT" && Prev(p2) >= 0 && _tokens[Prev(p2)].Kind == TokKind.Word && WordAt(Prev(p2)) == "IS");
            return !isDistinctFrom;
        }

        // ---- 括号 ----

        private int OpenParen(int i)
        {
            var next = Next(i + 1);
            var startsQuery = false;
            var startsTable = false;
            if (next >= 0 && _tokens[next].Kind == TokKind.Word)
            {
                var w = WordAt(next);
                startsQuery = w is "SELECT" or "WITH" or "VALUES";
                startsTable = w == "TABLE";   // PG: (TABLE t) 等价于 (SELECT * FROM t)
            }
            var prev = Prev(i);

            // 以 SELECT/WITH/VALUES 开头的一定是子查询；否则紧跟着一个名字就按函数调用处理（其中的 FROM 属于参数，如 EXTRACT(YEAR FROM d)）。
            // 函数参数里不可能直接出现子查询（必须再套一层括号），所以这种层级里的 FROM 可以忽略。
            // 表名位置的左括号是派生表或括号内的关联 (a JOIN b ON ...)，绝不是函数调用
            var kind = _expectTable || startsQuery || startsTable || !IsName(prev) ? ParenKind.Subquery : ParenKind.FunctionArgs;
            _parens.Push(kind);
            _depth++;

            if (_expectTable && startsQuery)
            {
                // 派生表：它本身就是 FROM 列表里的一项
                _expectTable = false;
                _pendingFrom = false;
                _fromState[_depth - 1] = true;
            }
            // 否则是括号内的关联 (a JOIN b ON ...) 或 (TABLE t)：括号里的第一项仍在表名位置

            // CTE 定义体开始（列清单的括号出现在 AS 之前，不算）
            if (_ctes.Count > 0 && _ctes[^1].Depth == _depth - 1 && _ctes[^1].Phase == CtePhase.Header && _ctes[^1].SawAs)
                _ctes[^1].Phase = CtePhase.InBody;

            return i + 1;
        }

        private int CloseParen(int i)
        {
            if (_expectTable) throw DeniedUnparsed();
            _depth--;
            if (_parens.Count > 0) _parens.Pop();
            _fromState.Remove(_depth + 1);

            // 跳出 CTE 的作用域
            while (_ctes.Count > 0 && _ctes[^1].Depth > _depth) _ctes.RemoveAt(_ctes.Count - 1);
            if (_ctes.Count > 0 && _ctes[^1].Depth == _depth && _ctes[^1].Phase == CtePhase.InBody)
                _ctes[^1].Phase = CtePhase.AfterBody;
            return i + 1;
        }

        // ---- CTE ----

        /// <summary>WITH 后面的名字是不是 CTE 定义：名字 [(列清单)] AS [NOT] [MATERIALIZED] (</summary>
        private bool TryReadCteHeader(int nameIdx)
        {
            var k = Next(nameIdx + 1);
            if (IsPunct(k, "("))
            {
                var close = MatchClose(k);
                if (close < 0) return false;
                k = Next(close + 1);
            }

            var sawAs = false;
            for (var guard = 0; guard < 4 && k >= 0 && _tokens[k].Kind == TokKind.Word; guard++)
            {
                var w = WordAt(k);
                if (w == "AS") sawAs = true;
                else if (w != "NOT" && w != "MATERIALIZED") break;
                k = Next(k + 1);
            }
            return sawAs && IsPunct(k, "(");
        }

        /// <summary>遇到 WITH：确认后面是 CTE 定义才登记作用域（WITH ROLLUP / WITH (NOLOCK) / WITH ORDINALITY 等不算）</summary>
        private bool TryBeginCte(int i)
        {
            var j = Next(i + 1);
            if (j >= 0 && _tokens[j].Kind == TokKind.Word && WordAt(j) == "RECURSIVE") j = Next(j + 1);
            if (!IsName(j) || !TryReadCteHeader(j)) return false;

            _ctes.Add(new CteScope(_depth, Inner(_tokens[j].Text)));
            _cteHeaderNames.Add(j);
            return true;
        }

        /// <summary>CTE 列表里逗号后面的名字</summary>
        private bool TryRegisterCteName(int i)
        {
            if (_ctes.Count == 0) return false;
            var top = _ctes[^1];
            if (top.Depth != _depth || top.Phase != CtePhase.ExpectName) return false;

            if (TryReadCteHeader(i))
            {
                top.Names.Add(Inner(_tokens[i].Text));
                top.Phase = CtePhase.Header;
                top.SawAs = false;
                _cteHeaderNames.Add(i);
            }
            else
            {
                top.Phase = CtePhase.Done;
            }
            return true;
        }

        /// <summary>CTE 定义体结束后：跟逗号说明后面还有一个 CTE，否则 CTE 列表结束</summary>
        private void AdvanceCtePhase(int i)
        {
            if (_ctes.Count == 0) return;
            var top = _ctes[^1];
            if (top.Depth != _depth || top.Phase != CtePhase.AfterBody) return;
            top.Phase = IsPunct(i, ",") ? CtePhase.ExpectName : CtePhase.Done;
        }

        private bool IsCteName(string bare) => _ctes.Any(s => s.Names.Contains(bare, StringComparer.Ordinal));

        // ---- 函数白名单 ----

        private void CheckFunction(int i, string upperName)
        {
            if (_cteHeaderNames.Contains(i)) return;
            var prev = Prev(i);
            // x AS name(...) / ) name(...)：别名带列清单，不是函数
            if (prev >= 0 && (IsPunct(prev, ")") || (_tokens[prev].Kind == TokKind.Word && WordAt(prev) == "AS")))
                return;
            if (!IsPunct(Next(i + 1), "(")) return;
            if (_tokens[i].Kind == TokKind.Word && SyntaxParenKeywords.Contains(upperName)) return;

            if (!AllowedFunctions.Contains(upperName))
            {
                throw new RowPermissionDeniedException(
                    $"当前账号受数据范围限制，查询里不能使用函数「{Inner(_tokens[i].Text)}」。请换一种不依赖该函数的问法。");
            }
        }

        // ---- 表引用 ----

        private async Task<int> ParseTableReferenceAsync(int i, CancellationToken ct)
        {
            var first = _tokens[i];
            if (first.Kind == TokKind.Word)
            {
                var up = Upper(first.Text);
                if (up == "LATERAL" || up == "ONLY" || up == "TABLE") return i + 1;   // 仍在表名位置
            }

            // 名字的各部分：db.schema.table
            var partsEnd = i + 1;
            while (partsEnd + 1 < _tokens.Count && IsPunct(partsEnd, ".") && IsName(partsEnd + 1)) partsEnd += 2;
            var last = _tokens[partsEnd - 1];
            var bare = Inner(last.Text);
            var quoted = last.Kind == TokKind.Quoted;
            var qualified = partsEnd > i + 1;

            // 名字后面直接跟左括号：表函数 / 集合返回函数
            if (IsPunct(partsEnd, "("))
            {
                var inside = Next(partsEnd + 1);
                var hintInside = _dialect == "sqlserver" && inside >= 0 && _tokens[inside].Kind == TokKind.Word
                                 && SqlServerTableHints.Contains(WordAt(inside));
                if (!hintInside)
                {
                    // 不是基表，保持原样；受限账号下它必须过函数白名单
                    if (_dialect == "sqlserver" && !AllowedFunctions.Contains(Upper(bare)))
                    {
                        // SQL Server 里只认几个内置函数；用户自定义的表值函数可能读任意表，无法按行过滤
                        throw new RowPermissionDeniedException(
                            $"当前账号受数据范围限制，不能在 FROM 里使用表值函数「{bare}」。请换一种不依赖它的问法。");
                    }
                    _expectTable = false;
                    _pendingFrom = false;
                    _fromState[_depth] = true;
                    CheckFunction(partsEnd - 1, Upper(bare));
                    return partsEnd;
                }
            }

            // CTE / DUAL 不是基表
            if (!qualified && (IsCteName(bare)
                               || (!quoted && string.Equals(bare, "DUAL", StringComparison.OrdinalIgnoreCase))))
            {
                _expectTable = false;
                _pendingFrom = false;
                _fromState[_depth] = true;
                return partsEnd;
            }

            // 别名：AS x / x；都没有时用裸表名，保证原 SQL 里"表名.列"的写法仍然有效
            var k = Next(partsEnd);
            var refEnd = partsEnd;
            var aliasText = last.Text;

            // SQL Server 的表提示可以写在别名之前（t WITH (NOLOCK) AS x / t (NOLOCK) AS x）：先跳过提示再找别名，输出时提示放到别名后面
            string? hintText = null;
            if (_dialect == "sqlserver" && k >= 0)
            {
                var hintParen = -1;
                var hintHead = k;
                if (_tokens[k].Kind == TokKind.Word && WordAt(k) == "WITH")
                {
                    var withParen = Next(k + 1);
                    if (IsPunct(withParen, "(")) hintParen = withParen;
                }
                else if (IsPunct(k, "("))
                {
                    var insideHint = Next(k + 1);
                    if (insideHint >= 0 && _tokens[insideHint].Kind == TokKind.Word && SqlServerTableHints.Contains(WordAt(insideHint)))
                        hintParen = k;
                }
                if (hintParen >= 0)
                {
                    var hintClose = MatchClose(hintParen);
                    if (hintClose > 0)
                    {
                        hintText = _sql.Substring(_tokens[hintHead].Start, _tokens[hintClose].End - _tokens[hintHead].Start);
                        k = Next(hintClose + 1);
                        refEnd = hintClose + 1;
                    }
                }
            }

            if (k >= 0 && _tokens[k].Kind == TokKind.Word && WordAt(k) == "AS")
            {
                var a = Next(k + 1);
                if (IsName(a))
                {
                    aliasText = _tokens[a].Text;
                    refEnd = a + 1;
                }
            }
            else if (k >= 0 && (_tokens[k].Kind == TokKind.Quoted
                               || (_tokens[k].Kind == TokKind.Word && !NonAliasKeywords.Contains(WordAt(k)))))
            {
                aliasText = _tokens[k].Text;
                refEnd = k + 1;
            }

            var suffix = string.IsNullOrEmpty(hintText) ? string.Empty : " " + hintText;
            _expectTable = false;
            _pendingFrom = false;
            _fromState[_depth] = true;

            // 豁免表：不带前缀引用且名字对得上才豁免
            var exempt = !qualified && _map.ExemptTables.Any(e => quoted
                ? string.Equals(e, bare, StringComparison.Ordinal)
                : string.Equals(e, bare, StringComparison.OrdinalIgnoreCase));
            if (exempt) return refEnd;

            var columns = await GetColumnsAsync(bare, ct);
            if (columns == null)
            {
                throw new RowPermissionDeniedException(
                    $"无法确认表「{bare}」的字段结构（读取表结构失败），当前账号受数据范围限制，出于数据安全已拒绝执行。");
            }

            // 受限制的每个维度都必须能落到这张表上；缺任何一列都不能只过滤其余几列
            //（整数列不接受非数字的取值：MySQL 会把非数字字符串当成 0 去比较）
            var enforceable = _filters.All(filter =>
                _map.ColumnFor(filter.ScopeKind ?? "org") is { } column
                && columns.TryGetValue(column, out var columnType)
                && (!DataPermissionService.IsIntegerType(columnType) || DataPermissionService.IsAllInteger(filter.AllowedValues)));

            string replacement;
            if (!enforceable)
            {
                replacement = $"(SELECT * FROM {NameText(i, last)} AS {BaseAlias} WHERE 1 = 0) AS {aliasText}{suffix}";
                _deniedTables++;
            }
            else
            {
                // 每张表用自己的一组参数：不同表里同一个字段的类型可能不同（有的存编码、有的存名称）
                var tableNo = _filteredTables + _deniedTables;
                var conditions = _filters.Select(filter => BuildCondition(filter, tableNo, columns)).ToList();
                replacement = $"(SELECT * FROM {NameText(i, last)} AS {BaseAlias} WHERE {string.Join(" AND ", conditions)}) AS {aliasText}{suffix}";
                _filteredTables++;
            }

            _output.Append(_sql, _copyFrom, first.Start - _copyFrom);
            _output.Append(replacement);
            _copyFrom = _tokens[refEnd - 1].End;
            return refEnd;
        }

        private string NameText(int startIdx, Tok last) => _sql.Substring(_tokens[startIdx].Start, last.End - _tokens[startIdx].Start);

        private async Task<IReadOnlyDictionary<string, string>?> GetColumnsAsync(string tableName, CancellationToken ct)
        {
            if (!_columnCache.TryGetValue(tableName, out var task))
            {
                task = LookupAsync(tableName);
                _columnCache[tableName] = task;
            }
            return await task.WaitAsync(ct);

            async Task<IReadOnlyDictionary<string, string>?> LookupAsync(string name)
            {
                try
                {
                    return await _getColumns(name);
                }
                catch
                {
                    return null;
                }
            }
        }

        /// <summary>"列 IN (参数)"。PG 的非整数列转成文本再比较（整数列传的是数字参数，直接比较）</summary>
        private string BuildCondition(DataPermissionFilter filter, int tableNo, IReadOnlyDictionary<string, string> columns)
        {
            var kind = filter.ScopeKind == "dept" ? "dept" : "org";
            var column = _map.ColumnFor(kind)!;
            if (!SqlIdentifier.IsValidName(column))
                throw new RowPermissionDeniedException($"数据源声明的{(kind == "dept" ? "科室" : "机构")}字段名不合法，无法过滤。请管理员修正数据源的\"数据权限\"设置。");

            var integerColumn = DataPermissionService.IsIntegerType(columns[column]);
            var prefix = $"{SqlParameterPrefix}{tableNo}_{kind}_";
            for (var index = 0; index < filter.AllowedValues.Count; index++)
                _parameters.Add(new BusinessSqlParam(prefix + index, DataPermissionService.ToParameterValue(filter.AllowedValues[index], integerColumn)));

            var columnRef = $"{BaseAlias}.{column}";
            var left = _dialect == "postgres" && !integerColumn ? $"CAST({columnRef} AS TEXT)" : columnRef;
            return $"{left} IN ({string.Join(", ", Enumerable.Range(0, filter.AllowedValues.Count).Select(idx => "@" + prefix + idx))})";
        }
    }
}
