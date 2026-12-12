using AwAUI.Css;

namespace ShoneHtml.AwAUI;

internal static class BrowserStyles
{
    internal const string HtmlTypographyCss = """
        .shone-html-tag-b, .shone-html-tag-strong { font-weight: bolder; }
        .shone-html-tag-i, .shone-html-tag-em { font-style: italic; }
        .shone-html-tag-u, .shone-html-tag-ins { text-decoration-line: underline; }
        """;

    internal static readonly StyleSheet HtmlTypography = StyleSheet.Parse(HtmlTypographyCss, "shone-html-defaults.css");

    internal const string Css = """
        .shone-html-viewport { display: block; width: 100%; height: 100%; overflow: auto; background: var(--shone-html-canvas, #ffffff); color: var(--shone-html-foreground, #111827); }
        .shone-html-document { display: block; min-height: 100%; box-sizing: border-box; }
        .shone-html-empty { display: block; min-height: 1px; }
        .shone-html-viewport :focus { outline: 2px solid currentColor; outline-offset: 1px; }
        .shone-html-viewport button, .shone-html-viewport input, .shone-html-viewport textarea, .shone-html-viewport select { font: inherit; }
        .shone-html-viewport img, .shone-html-viewport canvas { max-width: 100%; }
        """;
}
