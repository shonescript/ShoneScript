using System.Text;
using System.Text.RegularExpressions;
using AwAUI.Css;

namespace ShoneHtml.AwAUI;

/// <summary>Converts the core page stylesheet snapshots into the limited AwAUI CSS surface.</summary>
public static class HtmlCssBridge
{
    private const int MaximumCssCharacters = 128 * 1024;
    private static readonly Regex Unsafe = new(@"@import|url\s*\(|expression\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex TagSelector = new(@"(?<![-\w])(?<tag>[a-zA-Z][a-zA-Z0-9-]*)(?=\s*(?:[.#\[:>,]|\{|$))", RegexOptions.CultureInvariant);

    public static StyleSheet BuildStyleSheet(HtmlPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return StyleSheet.Parse(BuildCssText(page), "shone-html.css");
    }

    public static string BuildCssText(HtmlPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var builder = new StringBuilder(BrowserStyles.Css);
        foreach (var sheet in page.GetStylesheets())
        {
            if (sheet.CssText.Length == 0 || Unsafe.IsMatch(sheet.CssText)) continue;
            var css = TagSelector.Replace(sheet.CssText, match => ".shone-html-tag-" + match.Groups["tag"].Value.ToLowerInvariant());
            if (builder.Length + css.Length > MaximumCssCharacters) break;
            builder.Append('\n').Append(css);
        }
        return builder.ToString();
    }
}
