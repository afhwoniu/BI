using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Bi.Application.Reports;

/// <summary>
/// 报表富文本（文本元素、抬头页脚里的文字）的白名单清洗。
/// <para>
/// 做法是"解析后重新拼装"：输出里的每个标签、属性、文字都来自解析结果并重新转义，
/// 输入中没有一段内容能原样穿过。浏览器解析不了的残缺标签按浏览器的规矩丢弃；
/// script、style、svg、math 这类元素连同内容一起丢掉，避免同一段文字在两种解析方式下产生歧义。
/// </para>
/// <para>前端渲染前还会再过一遍 DOMPurify，这里是第一道。</para>
/// </summary>
public static class RichTextSanitizer
{
    /// <summary>超过这个长度的不清洗，直接截断</summary>
    public const int MaxLength = 200_000;

    private static readonly HashSet<string> AllowedTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "span", "br", "hr", "b", "strong", "i", "em", "u", "s", "del", "sub", "sup",
        "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "blockquote", "pre", "code",
        "a", "table", "thead", "tbody", "tfoot", "tr", "td", "th", "img"
    };

    private static readonly HashSet<string> VoidTags = new(StringComparer.OrdinalIgnoreCase) { "br", "hr", "img" };

    /// <summary>连同内容一起丢弃的元素：外来内容（解析规则不同，容易被"变异"绕过）、模板</summary>
    private static readonly HashSet<string> DropContentTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "iframe", "object", "applet", "frameset", "template", "svg", "math"
    };

    /// <summary>
    /// 同样连同内容丢弃，但内容是"原始文本"：浏览器把这里面的东西一律当文字，遇到第一个同名结束标签就结束，
    /// 嵌套的同名开始标签不算数（&lt;script&gt;var a = '&lt;script&gt;'&lt;/script&gt;正文：正文是可见的）
    /// </summary>
    private static readonly HashSet<string> RawTextTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "textarea", "title", "xmp", "iframe", "noembed", "noframes", "noscript", "plaintext"
    };

    /// <summary>各标签允许的属性；"*" 对所有标签生效。不给 class / id / name：它们能覆盖页面样式、能冒名页面全局变量</summary>
    private static readonly Dictionary<string, string[]> TagAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["*"] = new[] { "style", "title" },
        ["a"] = new[] { "href" },
        ["img"] = new[] { "src", "alt", "width", "height" },
        ["td"] = new[] { "colspan", "rowspan" },
        ["th"] = new[] { "colspan", "rowspan" }
    };

    /// <summary>只留文字外观相关的样式：定位、层级、尺寸这些能盖住界面或撑破版面</summary>
    private static readonly HashSet<string> CssProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "color", "background-color", "font-size", "font-weight", "font-style", "font-family",
        "text-align", "text-decoration", "text-decoration-line", "line-height", "white-space"
    };

    private static readonly Regex SchemePattern = new("^[A-Za-z][A-Za-z0-9+.\\-]*:", RegexOptions.Compiled);
    private static readonly Regex CssValuePattern = new("^[A-Za-z0-9 \\t,#.%\"\\-]+$", RegexOptions.Compiled);
    private static readonly Regex NumberPattern = new("^\\d{1,4}$", RegexOptions.Compiled);

    private enum TokenKind { Text, StartTag, EndTag }

    private sealed class Token
    {
        public TokenKind Kind;
        public string Text = "";
        public string Name = "";
        public List<(string Name, string Value)>? Attributes;
    }

    public static string Sanitize(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;
        if (html.Length > MaxLength) html = html[..MaxLength];

        var tokens = new List<Token>();
        Tokenize(html, tokens);

        var sb = new StringBuilder(html.Length + 32);
        // 没闭合的标签按打开的相反顺序补上：输出始终是规范嵌套的，浏览器再解析时不会和这里的理解不一致
        var open = new Stack<string>();
        var dropping = string.Empty;
        var dropDepth = 0;
        var dropRaw = false;

        foreach (var token in tokens)
        {
            if (dropping.Length > 0)
            {
                if (token.Name.Equals(dropping, StringComparison.OrdinalIgnoreCase))
                {
                    // 原始文本元素里的同名开始标签只是文字，不计层数
                    if (token.Kind == TokenKind.StartTag)
                    {
                        if (!dropRaw) dropDepth++;
                    }
                    else if (--dropDepth == 0) dropping = string.Empty;
                }
                continue;
            }

            if (token.Kind == TokenKind.Text)
            {
                sb.Append(WebUtility.HtmlEncode(WebUtility.HtmlDecode(token.Text).Replace("\0", "")));
                continue;
            }

            // 连同内容一起丢弃的元素要在"不在白名单"之前判断
            if (token.Kind == TokenKind.StartTag && (DropContentTags.Contains(token.Name) || RawTextTags.Contains(token.Name)))
            {
                dropping = token.Name;
                dropDepth = 1;
                dropRaw = RawTextTags.Contains(token.Name);
                continue;
            }

            if (!AllowedTags.Contains(token.Name)) continue;

            if (token.Kind == TokenKind.EndTag)
            {
                if (!VoidTags.Contains(token.Name) && open.Contains(token.Name))
                {
                    string popped;
                    do { popped = open.Pop(); sb.Append("</").Append(popped).Append('>'); } while (!popped.Equals(token.Name, StringComparison.OrdinalIgnoreCase));
                }
                continue;
            }

            // 开始、结束标签统一用小写
            var tag = token.Name.ToLowerInvariant();
            sb.Append('<').Append(tag);
            AppendAttributes(sb, token);
            sb.Append('>');
            // 非空元素上的 "/" 浏览器是忽略的（<div/> 照样打开），这里也不把它当自闭合
            if (!VoidTags.Contains(token.Name)) open.Push(tag);
        }

        while (open.Count > 0) sb.Append("</").Append(open.Pop()).Append('>');
        return sb.ToString();
    }

    /// <summary>按 HTML 的分词规则把输入切成 文字 / 开始标签 / 结束标签</summary>
    private static void Tokenize(string s, List<Token> tokens)
    {
        int i = 0, n = s.Length;
        while (i < n)
        {
            int lt = s.IndexOf('<', i);
            if (lt < 0) { tokens.Add(Text(s[i..])); break; }
            if (lt > i) tokens.Add(Text(s[i..lt]));

            if (s.AsSpan(lt).StartsWith("<!--", StringComparison.Ordinal))
            {
                int end = s.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                i = end < 0 ? n : end + 3;
            }
            else if (lt + 1 >= n)
            {
                tokens.Add(Text("<"));    // 结尾孤立的 "<" 是文字
                break;
            }
            else
            {
                char next = s[lt + 1];
                if (next == '!' || next == '?')
                {
                    // 文档类型、CDATA、各种"伪注释"：到下一个 ">" 为止
                    int end = s.IndexOf('>', lt + 2);
                    i = end < 0 ? n : end + 1;
                }
                else if (next == '/')
                {
                    int j = lt + 2, nameStart = j;
                    while (j < n && IsNameChar(s[j])) j++;
                    int k = j;
                    while (k < n && IsSpace(s[k])) k++;
                    if (j > nameStart && k < n && s[k] == '>')
                    {
                        tokens.Add(new Token { Kind = TokenKind.EndTag, Name = s[nameStart..j] });
                        i = k + 1;
                    }
                    else
                    {
                        // 写坏的内层标签，同样按浏览器当作伪注释
                        int end = s.IndexOf('>', j);
                        i = end < 0 ? n : end + 1;
                    }
                }
                else if (IsAsciiLetter(next))
                {
                    i = ReadStartTag(s, lt, tokens);
                }
                else
                {
                    // "<" 后面不是标签名的起始字符：是文字（如 a < b）
                    tokens.Add(Text("<"));
                    i = lt + 1;
                }
            }
        }
    }

    /// <summary>读取一个开始标签；读到输入结尾还没遇到 "&gt;" 的残缺标签按浏览器的规矩丢弃</summary>
    private static int ReadStartTag(string s, int lt, List<Token> tokens)
    {
        int n = s.Length;
        int j = lt + 1;
        while (j < n && IsTagNameChar(s[j])) j++;
        var name = s[(lt + 1)..j];
        var attrs = new List<(string Name, string Value)>();
        var closed = false;

        while (j < n && !closed)
        {
            while (j < n && IsSpace(s[j])) j++;
            if (j >= n) break;
            if (s[j] == '>')
            {
                closed = true;
                j++;
                break;
            }
            if (s[j] == '/')
            {
                // "/&gt;" 是自闭合写法；单独的 "/" 按浏览器的规则只是属性之间的分隔
                if (j + 1 < n && s[j + 1] == '>') { closed = true; j += 2; break; }
                j++;
                continue;
            }

            int a0 = j;
            while (j < n && !IsSpace(s[j]) && s[j] != '=' && s[j] != '>' && s[j] != '/') j++;
            var attrName = s[a0..j];
            while (j < n && IsSpace(s[j])) j++;

            var value = string.Empty;
            if (j < n && s[j] == '=')
            {
                j++;
                while (j < n && IsSpace(s[j])) j++;
                if (j < n && (s[j] == '"' || s[j] == '\''))
                {
                    char quote = s[j];
                    int v0 = ++j;
                    while (j < n && s[j] != quote) j++;
                    value = s[v0..j];
                    if (j < n) j++;
                }
                else
                {
                    int v0 = j;
                    while (j < n && !IsSpace(s[j]) && s[j] != '>') j++;
                    value = s[v0..j];
                }
            }
            attrs.Add((attrName, value));
        }

        // 引号没闭合或直接读到结尾：浏览器不输出这个标签
        if (closed) tokens.Add(new Token { Kind = TokenKind.StartTag, Name = name, Attributes = attrs });
        return closed ? j : n;
    }

    private static void AppendAttributes(StringBuilder sb, Token token)
    {
        if (token.Attributes == null) return;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        TagAttributes.TryGetValue(token.Name, out var own);
        var shared = TagAttributes["*"];

        foreach (var (rawName, rawValue) in token.Attributes)
        {
            var name = rawName.ToLowerInvariant();
            // 同名属性重复出现时浏览器只认第一个
            if (seen.Contains(name)) continue;
            seen.Add(name);
            if (!shared.Contains(name) && (own == null || Array.IndexOf(own, name) < 0)) continue;

            var value = WebUtility.HtmlDecode(rawValue).Replace("\0", "");
            string? safe = name switch
            {
                "style" => FilterCss(value),
                "href" => SafeUrl(value),
                "src" => SafeUrl(value),
                "colspan" or "rowspan" or "width" or "height" => NumberPattern.IsMatch(value.Trim()) ? value.Trim() : null,
                _ => value.Trim().Length > 0 ? TrimTo(value.Trim(), 300) : null
            };
            if (string.IsNullOrEmpty(safe)) continue;
            sb.Append(' ').Append(name).Append("=\"").Append(WebUtility.HtmlEncode(safe)).Append('"');
        }
    }

    /// <summary>
    /// 允许 http / https / mailto 和站内相对地址。浏览器会去掉地址里的制表符、换行和首尾空白
    /// （"java\tscript:" 在它眼里就是 "javascript:"），所以先同样归一化再判断协议
    /// </summary>
    public static string? SafeUrl(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (ch is '\t' or '\n' or '\r') continue;
            // 引号、反引号、尖括号、空白：浏览器会把它们编码进地址或当作分隔，不同解析器处理不一，直接不要
            if (ch < 0x21 || ch == 0x7F || ch is '"' or '\'' or '`' or '<' or '>') return null;
            sb.Append(ch);
        }
        var url = sb.ToString().Trim();
        if (url.Length == 0 || url.Length > 4000) return null;

        var match = SchemePattern.Match(url);
        if (match.Success)
        {
            var scheme = match.Value[..^1].ToLowerInvariant();
            if (scheme != "http" && scheme != "https" && scheme != "mailto") return null;
        }
        return url;
    }

    /// <summary>样式只保留白名单里的属性，值里不许出现括号（挡住 url()、expression()）和转义符</summary>
    public static string FilterCss(string style)
    {
        var kept = new List<string>();
        var count = 0;
        foreach (var part in style.Split(';'))
        {
            if (count >= 20) break;
            int colon = part.IndexOf(':');
            if (colon <= 0) continue;
            var prop = part[..colon].Trim().ToLowerInvariant();
            var value = part[(colon + 1)..].Trim();
            if (!CssProperties.Contains(prop)) continue;
            if (value.Length == 0 || value.Length > 120 || !CssValuePattern.IsMatch(value)) continue;
            kept.Add($"{prop}: {value}");
            count++;
        }
        return string.Join("; ", kept);
    }

    private static Token Text(string text) => new() { Kind = TokenKind.Text, Text = text };

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    private static bool IsAsciiLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    private static bool IsNameChar(char c) => IsAsciiLetter(c) || char.IsAsciiDigit(c);

    private static bool IsTagNameChar(char c) => IsNameChar(c) || c is '-' or '_' or ':' or '.';

    private static string TrimTo(string text, int max) => text.Length <= max ? text : text[..max];
}
