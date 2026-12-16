using System.Text;
using System.Text.RegularExpressions;
using AwAUI.Css;

namespace ShoneHtml.AwAUI;

/// <summary>Bridges page CSS and AwAUI's CSS parser without changing the page DOM.</summary>
public static class HtmlCssBridge
{
    private const int MaximumCssCharacters = 128 * 1024;
    private static readonly Regex Unsafe = new(@"@import\b|url\s*\(|expression\s*\(",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // HtmlDocumentComponent uses a stable AwAUI element type for each HTML node and
    // keeps the original tag in this class. These names are the candidates that can
    // safely be rewritten in a selector prelude.
    private static readonly HashSet<string> HtmlTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "html", "head", "body", "main", "section", "article", "aside", "nav", "header", "footer",
        "div", "span", "p", "blockquote", "pre", "h1", "h2", "h3", "h4", "h5", "h6", "hgroup", "hr", "br", "wbr",
        "b", "strong", "i", "em", "cite", "var", "small", "code", "kbd", "samp", "u", "s", "del", "ins",
        "sup", "sub", "mark", "q", "abbr", "dfn", "bdi", "bdo", "ruby", "rp", "rt", "time", "data",
        "ul", "ol", "li", "menu", "dl", "dt", "dd", "figure", "figcaption", "address", "details", "summary",
        "table", "thead", "tbody", "tfoot", "tr", "caption", "col", "colgroup", "td", "th",
        "a", "img", "canvas", "picture", "form", "fieldset", "legend", "label", "button", "input", "textarea",
        "select", "option", "optgroup", "datalist", "output", "progress", "meter", "search"
    };

    static HtmlCssBridge() => HtmlCssSupport.Register(SupportsAwAuiCss);

    /// <summary>Forces registration of the AwAUI CSS capability provider before page scripts run.</summary>
    internal static void EnsureRegistered() => _ = typeof(HtmlCssBridge);

    public static StyleSheet BuildStyleSheet(HtmlPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return StyleSheet.Parse(BuildCssText(page), "shone-html.css");
    }

    public static string BuildCssText(HtmlPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return BrowserStyles.Css + "\n" + BrowserStyles.HtmlTypographyCss + "\n" + BuildPageCssText(page);
    }

    /// <summary>Builds only the page-owned rules so a mounted document can replace them at runtime.</summary>
    internal static string BuildPageCssText(HtmlPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var builder = new StringBuilder();
        var tags = CollectTags(page);
        foreach (var sheet in page.GetStylesheets())
        {
            if (sheet.CssText.Length is 0 or > MaximumCssCharacters) continue;
            var css = RewriteSelectors(sheet.CssText, tags);
            if (Unsafe.IsMatch(css)) continue; // Unhandled resource-bearing prelude or malformed CSS.
            if (builder.Length + css.Length > MaximumCssCharacters) break;
            builder.Append('\n').Append(css);
        }
        return builder.ToString();
    }

    private static HashSet<string> CollectTags(HtmlPage page)
    {
        var tags = new HashSet<string>(HtmlTags, StringComparer.OrdinalIgnoreCase);
        foreach (var element in page.Document.All)
            tags.Add(element.LocalName);
        return tags;
    }

    /// <summary>
    /// Rewrites only selector preludes. A regular expression over the whole stylesheet
    /// also sees class names, pseudo names and declaration properties; scanning CSS
    /// blocks first keeps those parts byte-for-byte intact.
    /// </summary>
    private static string RewriteSelectors(string css, ISet<string> tags)
    {
        List<(int Start, int Length, string Replacement)>? replacements = null;
        var segmentStart = 0;
        var parentheses = 0;
        var brackets = 0;
        var quote = '\0';

        // Strip a resource-bearing declaration or @import, not its safe siblings.
        // Scan only real delimiters, never semicolons inside strings, comments or url().
        void FilterSegment(int end)
        {
            if (Unsafe.IsMatch(css.AsSpan(segmentStart, end - segmentStart)))
                (replacements ??= []).Add((segmentStart, end - segmentStart, ""));
        }

        for (var i = 0; i < css.Length; i++)
        {
            var c = css[i];
            if (quote != '\0')
            {
                if (c == '\\') i++;
                else if (c == quote) quote = '\0';
                continue;
            }
            if (c is '\'' or '"')
            {
                quote = c;
                continue;
            }
            if (c == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                var endComment = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = endComment < 0 ? css.Length : endComment + 1;
                continue;
            }
            switch (c)
            {
                case '(':
                    parentheses++;
                    break;
                case ')' when parentheses > 0:
                    parentheses--;
                    break;
                case '[':
                    brackets++;
                    break;
                case ']' when brackets > 0:
                    brackets--;
                    break;
                case ';' when parentheses == 0 && brackets == 0:
                    FilterSegment(i + 1);
                    segmentStart = i + 1;
                    break;
                case '{' when parentheses == 0 && brackets == 0:
                {
                    var start = segmentStart;
                    var end = i;
                    while (start < end && char.IsWhiteSpace(css[start])) start++;
                    while (end > start && char.IsWhiteSpace(css[end - 1])) end--;
                    if (start < end && css[start] != '@')
                    {
                        var selector = css.Substring(start, end - start);
                        var rewritten = RewriteSelector(selector, tags);
                        if (!string.Equals(selector, rewritten, StringComparison.Ordinal))
                            (replacements ??= []).Add((start, end - start, rewritten));
                    }
                    segmentStart = i + 1;
                    break;
                }
                case '}' when parentheses == 0 && brackets == 0:
                    FilterSegment(i);
                    segmentStart = i + 1;
                    break;
            }
        }

        if (replacements is null) return css;
        var result = new StringBuilder(css);
        for (var i = replacements.Count - 1; i >= 0; i--)
        {
            var replacement = replacements[i];
            result.Remove(replacement.Start, replacement.Length);
            result.Insert(replacement.Start, replacement.Replacement);
        }
        return result.ToString();
    }

    private static string RewriteSelector(string selector, ISet<string> tags)
    {
        StringBuilder? result = null;
        var copied = 0;
        var brackets = 0;
        var quote = '\0';

        for (var i = 0; i < selector.Length;)
        {
            var c = selector[i];
            if (quote != '\0')
            {
                if (c == '\\') i += Math.Min(2, selector.Length - i);
                else
                {
                    i++;
                    if (c == quote) quote = '\0';
                }
                continue;
            }
            if (c is '\'' or '"')
            {
                quote = c;
                i++;
                continue;
            }
            if (c == '/' && i + 1 < selector.Length && selector[i + 1] == '*')
            {
                var endComment = selector.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = endComment < 0 ? selector.Length : endComment + 2;
                continue;
            }
            if (c == '[')
            {
                brackets++;
                i++;
                continue;
            }
            if (c == ']')
            {
                if (brackets > 0) brackets--;
                i++;
                continue;
            }
            if (brackets != 0 || !IsIdentifierStart(c))
            {
                i++;
                continue;
            }

            var tokenStart = i++;
            while (i < selector.Length && IsIdentifierPart(selector[i])) i++;
            var token = selector.Substring(tokenStart, i - tokenStart);
            if (!tags.Contains(token) || !IsTypeSelector(selector, tokenStart, i)) continue;

            result ??= new StringBuilder(selector.Length + 24);
            result.Append(selector.AsSpan(copied, tokenStart - copied));
            result.Append(".shone-html-tag-");
            result.Append(token.ToLowerInvariant());
            copied = i;
        }

        if (result is null) return selector;
        result.Append(selector.AsSpan(copied));
        return result.ToString();
    }

    private static bool IsTypeSelector(string selector, int start, int end)
    {
        var separated = start > 0 && char.IsWhiteSpace(selector[start - 1]);
        var previous = PreviousSignificant(selector, start);
        if (previous is '.' or '#' or ':' or '@' or '|') return false;
        if (end < selector.Length && selector[end] == '|') return false;
        return start == 0 || separated || previous is ',' or '>' or '+' or '~' or '&' or '(';
    }

    private static char PreviousSignificant(string text, int start)
    {
        for (var i = start - 1; i >= 0; i--)
            if (!char.IsWhiteSpace(text[i])) return text[i];
        return '\0';
    }

    private static bool IsIdentifierStart(char c) =>
        c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    private static bool IsIdentifierPart(char c) =>
        IsIdentifierStart(c) || c is >= '0' and <= '9' or '-' or '_';

    private static bool? SupportsAwAuiCss(string subject, string? value)
    {
        if (subject.Length is > 4096 or 0 || value is { Length: > 4096 }) return false;
        var text = subject.Trim();
        if (text.Length == 0) return false;
        var condition = value is null
            ? LooksLikeDeclarationCondition(text) ? "(" + text + ")" : text
            : "(" + subject.Trim() + ":" + value.Trim() + ")";
        if (condition.IndexOfAny(['\0', '\r', '\n']) >= 0) return false;

        var sheet = StyleSheet.Parse("@supports " + condition + " {}", "shone-html-css-supports");
        if (sheet.Rules.OfType<CssSupportsRule>().FirstOrDefault()?.Matches == true) return true;
        return value is null
            ? SupportsSelectorSyntax(text)
            : SupportsForwardCompatibleDeclaration(text, value);
    }

    private static bool SupportsSelectorSyntax(string condition)
    {
        if (!condition.StartsWith("selector(", StringComparison.OrdinalIgnoreCase) || !condition.EndsWith(')')) return false;
        var selector = condition[9..^1].Trim();
        return selector.Length > 0 && selector.IndexOfAny(['\0', '\r', '\n']) < 0;
    }

    private static bool SupportsForwardCompatibleDeclaration(string property, string value)
    {
        var name = property.Trim().ToLowerInvariant();
        var keyword = value.Trim().ToLowerInvariant();
        if (keyword.Length == 0) return false;
        if (name == "display") return keyword == "ruby";
        return name is "grid-template-rows" or "container-type" or "overflow" or "content-visibility" or "contain-intrinsic-size" or
            "anchor-name" or "position-anchor" or "position-area" or "top" or "margin-trim" or "text-box-trim" or "zoom" or
            "writing-mode" or "text-orientation" or "view-transition-name" or "reading-flow" or "shape-outside" or
            "offset-path" or "animation-timeline" or "animation-range" or "word-break" or "text-decoration-skip-ink" or
            "text-emphasis" or "-webkit-text-stroke" or "font-synthesis" or "font-size-adjust" or "font-palette" or
            "initial-letter" or "paint-order" or "color-interpolation-filters";
    }

    private static bool LooksLikeDeclarationCondition(string text)
    {
        var colon = text.IndexOf(':');
        return colon > 0 && text[0] != '(' && !text.StartsWith("selector(", StringComparison.OrdinalIgnoreCase);
    }
}
