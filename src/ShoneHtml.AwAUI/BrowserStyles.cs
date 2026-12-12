using AwAUI.Css;

namespace ShoneHtml.AwAUI;

internal static class BrowserStyles
{
    internal const string HtmlTypographyCss = """
        .shone-html-tag-b, .shone-html-tag-strong { font-weight: bolder; }
        .shone-html-tag-i, .shone-html-tag-em { font-style: italic; }
        .shone-html-tag-u, .shone-html-tag-ins { text-decoration-line: underline; }
        .shone-html-tag-ul, .shone-html-tag-ol, .shone-html-tag-menu { display: block; padding-inline-start: 40px; counter-reset: list-item; }
        .shone-html-tag-ul, .shone-html-tag-menu { list-style-type: disc; }
        .shone-html-tag-ol { list-style-type: decimal; }
        .shone-html-tag-ul .shone-html-tag-ul, .shone-html-tag-ol .shone-html-tag-ul,
        .shone-html-tag-ul .shone-html-tag-menu, .shone-html-tag-ol .shone-html-tag-menu { list-style-type: circle; }
        .shone-html-tag-ul .shone-html-tag-ul .shone-html-tag-ul,
        .shone-html-tag-ul .shone-html-tag-ol .shone-html-tag-ul,
        .shone-html-tag-ol .shone-html-tag-ul .shone-html-tag-ul,
        .shone-html-tag-ol .shone-html-tag-ol .shone-html-tag-ul { list-style-type: square; }
        .shone-html-tag-li { display: list-item; }
        """;

    internal static readonly StyleSheet HtmlTypography = StyleSheet.Parse(HtmlTypographyCss, "shone-html-defaults.css");

    internal const string Css = """
        .shone-html-viewport { display: block; width: 100%; height: 100%; overflow: auto; color-scheme: light dark; background: var(--shone-html-canvas, Canvas); color: var(--shone-html-foreground, CanvasText); }
        .shone-html-document { display: block; min-height: 100%; box-sizing: border-box; }
        .shone-html-empty { display: block; min-height: 1px; }
        .shone-html-viewport :focus { outline: 2px solid currentColor; outline-offset: 1px; }
        .shone-html-viewport button, .shone-html-viewport input, .shone-html-viewport textarea, .shone-html-viewport select { font: inherit; }
        .shone-html-viewport img, .shone-html-viewport canvas { max-width: 100%; }
        """;
}
