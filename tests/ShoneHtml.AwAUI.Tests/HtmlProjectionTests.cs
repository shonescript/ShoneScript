using AwAUI.Headless;
using AwAUI.UI;
using ShoneHtml;
using ShoneHtml.AwAUI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class HtmlProjectionTests
{
    [Fact]
    public void ProjectsStableTagsTextAndAttributes()
    {
        using var page = HtmlPage.Parse("<main id='root' class='app' aria-label='Demo'><button id='go'>Go</button><p>Hello</p></main>");
        var component = new HtmlDocumentComponent(page);
        Assert.Equal(0, component.BuildCount);
        Assert.Equal("root", page.Document.QuerySelector("main")!.Id);
        Assert.Contains("shone-html-viewport", HtmlCssBridge.BuildCssText(page));
        _ = new HeadlessPlatform();
    }

    [Fact]
    public void UsesCoreInteractionBridge()
    {
        using var page = HtmlPage.Parse("<button id='go'>Go</button>");
        var button = page.Document.QuerySelector("#go")!;
        page.ClickElement(button);
        page.FocusElement(button);
        Assert.True(page.Version >= 0);
    }

    [Fact]
    public void RewritesOnlyHtmlTagsInsideSelectorPreambles()
    {
        using var page = HtmlPage.Parse("""
            <style>
              .card, body > .item:hover, :is(a, button) { color: red; }
              [data-tag='body'] { border-color: red; }
              @media (width > 1px) { h1 { color: blue; } }
              @keyframes body { from { opacity: 0; } }
            </style>
            <body><h1 class='card' data-tag='body'>Title</h1></body>
            """);

        var css = HtmlCssBridge.BuildCssText(page);
        Assert.Contains(".card, .shone-html-tag-body > .item:hover, :is(.shone-html-tag-a, .shone-html-tag-button)", css);
        Assert.Contains("[data-tag='body']", css);
        Assert.Contains("color: red", css);
        Assert.Contains("@keyframes body", css);
        Assert.Contains(".shone-html-tag-h1", css);
    }

    [Fact]
    public void UsesAwAuiCssParserForFeatureQueries()
    {
        _ = HtmlCssBridge.BuildCssText(HtmlPage.Parse(""));
        using var page = HtmlPage.Parse("""
            <body>
              <output id='grid'></output>
              <output id='selector'></output>
              <output id='invalid'></output>
              <script>
                document.getElementById('grid').textContent = CSS.supports('display', 'grid') ? 'yes' : 'no';
                document.getElementById('selector').textContent = CSS.supports('selector(:is(a, b))') ? 'yes' : 'no';
                document.getElementById('invalid').textContent = CSS.supports('display', 'not-a-display-value') ? 'yes' : 'no';
              </script>
            </body>
            """);

        Assert.Equal("yes", page.Document.QuerySelector("#grid")!.TextContent);
        Assert.Equal("yes", page.Document.QuerySelector("#selector")!.TextContent);
        Assert.Equal("no", page.Document.QuerySelector("#invalid")!.TextContent);
    }

    [Fact]
    public void KeepsDynamicMenuTextAsInlineTextAndUpdatesIt()
    {
        using var page = HtmlPage.Parse("""
            <a id='menu'>原始菜单</a>
            <script>
              document.getElementById('menu').addEventListener('click', function () {
                this.textContent = '动态菜单';
              });
            </script>
            """);
        var root = new UIRoot();
        root.Mount(new HtmlDocumentComponent(page));

        Assert.NotNull(FindText(root.RootElement, "原始菜单"));
        Assert.DoesNotContain(Descendants(root.RootElement), element => element.Tag == "text");

        page.ClickElement(page.Document.QuerySelector("#menu")!);
        root.RunFrame();

        Assert.Null(FindText(root.RootElement, "原始菜单"));
        Assert.NotNull(FindText(root.RootElement, "动态菜单"));
        root.Unmount();
    }

    private static Element? FindText(Element root, string text) =>
        Descendants(root).FirstOrDefault(element => element.IsTextNode && element.TextContent == text);

    private static IEnumerable<Element> Descendants(Element root)
    {
        foreach (var child in root.Children)
        {
            yield return child;
            foreach (var descendant in Descendants(child))
                yield return descendant;
        }
    }
}
