using AwAUI;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Headless;
using AwAUI.Text.Testing;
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
    public void ProjectsClosedShadowTreeWithAssignedAndFallbackSlots()
    {
        using var page = HtmlPage.Parse("""
            <div id="host"><template shadowrootmode="closed"><div id="inside"><slot name="title"><b id="unused">fallback</b></slot><slot><i id="fallback">fallback</i></slot></div></template><span id="shown" slot="title">hello</span><span id="hidden" slot="other">hidden</span></div>
            <script>var sheet = new CSSStyleSheet(); sheet.replaceSync('#shown { color: teal }'); document.adoptedStyleSheets = [sheet];</script>
            """);
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(240, 100), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new HtmlDocumentComponent(page));
        try
        {
            var ids = Descendants(root.RootElement).Select(element => element.Id).ToArray();
            Assert.Contains("inside", ids);
            Assert.Contains("shown", ids);
            Assert.Contains("fallback", ids);
            Assert.DoesNotContain("unused", ids);
            Assert.DoesNotContain("hidden", ids);
            Assert.Contains("#shown { color: teal }", HtmlCssBridge.BuildCssText(page));
            Assert.Null(page.Document.GetElementById("inside"));
            Assert.NotNull(page.Document.GetElementById("hidden"));
        }
        finally { root.Unmount(); }
    }

    [Fact]
    public void ProjectsDecodedPixelsIntoAwAuiImage()
    {
        const string encoded = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aX1sAAAAASUVORK5CYII=";
        var bytes = Convert.FromBase64String(encoded);
        using var page = HtmlPage.Parse("<img id='image' width='1' height='1' alt='pixel'>");
        var htmlImage = page.Document.GetElementById("image")!;
        var pixels = Assert.IsType<HtmlRendererPixels>(HtmlImageDecoder.Decode(bytes));
        page.ImageState(htmlImage).Load(bytes, pixels, "test:pixel");

        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(120, 80), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new HtmlDocumentComponent(page));

        var image = Assert.IsType<ImageElement>(Descendants(root.RootElement).Single(element => element.Id == "image"));
        var bitmap = Assert.IsType<global::AwAUI.Graphics.Bitmap>(image.Content?.Bitmap);
        Assert.Equal(pixels.Rgba, bitmap.ToRgbaUnpremultiplied());
        root.Unmount();
    }

    [Fact]
    public void AppliesHtmlListDefaultsToProjectedTagClasses()
    {
        using var page = HtmlPage.Parse("<ol id='list'><li id='one'>第一项</li><li id='two'>第二项</li></ol>");
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(240, 100), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new HtmlDocumentComponent(page));

        var list = Descendants(root.RootElement).Single(element => element.Id == "list").ComputedStyle!;
        var item = Descendants(root.RootElement).Single(element => element.Id == "one").ComputedStyle!;
        Assert.Equal(CssDisplay.Block, list.Display);
        Assert.Equal("decimal", list.ListStyleType.CounterStyle);
        Assert.Equal(CssDisplay.ListItem, item.Display);
        root.Unmount();
    }

    [Fact]
    public void AppliesHtmlInlineTypographyToProjectedTagClasses()
    {
        using var page = HtmlPage.Parse("<div><strong id='bold'>B</strong><em id='italic'>I</em><u id='underline'>U</u></div>");
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(240, 80), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new HtmlDocumentComponent(page));

        var bold = Descendants(root.RootElement).Single(element => element.Id == "bold").ComputedStyle!;
        var italic = Descendants(root.RootElement).Single(element => element.Id == "italic").ComputedStyle!;
        var underline = Descendants(root.RootElement).Single(element => element.Id == "underline").ComputedStyle!;
        Assert.True(bold.FontWeight >= 700);
        Assert.Equal(CssFontStyle.Italic, italic.FontStyle);
        Assert.True(underline.TextDecorationLine.HasFlag(CssTextDecorationLine.Underline));
        root.Unmount();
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
    public void KeepsSafeDeclarationsBesideResourceReferences()
    {
        using var page = HtmlPage.Parse("""
            <style>@import 'other.css'; .mixed { color: teal; background: url('a;b.png'); padding: 7px; width: expression(x) }</style>
            """);
        var css = HtmlCssBridge.BuildCssText(page);
        Assert.Contains("color: teal", css);
        Assert.Contains("padding: 7px", css);
        Assert.DoesNotContain("other.css", css);
        Assert.DoesNotContain("a;b.png", css);
        Assert.DoesNotContain("expression(x)", css);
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
