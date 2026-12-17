using System.Text;
using AngleSharp.Dom;

namespace ShoneHtml.Tests;

public sealed class HtmlDocumentSourceTests
{
    [Theory]
    [InlineData("\ufeff  <!-- header -->\n<!DOCTYPE HTML><title>HTML</title><p id='probe'>Markup</p>")]
    [InlineData("<title>HTML</title><p id='probe'>Markup")]
    public void RecognizesHtmlDocumentsAndFragments(string source)
    {
        using var page = HtmlPage.Parse(source);
        Assert.Equal("HTML", page.Title);
        Assert.Equal("Markup", page.Document.QuerySelector("#probe")!.TextContent);
    }

    [Fact]
    public void EvaluatesAndSerializesTheComputedNodeTree()
    {
        using var page = HtmlPage.Parse("""
            const base = 10;
            JSON.stringify = () => '{"type":"p","value":"modified"}';
            panel {
                title'概览',
                h1.heading'计算文档',
                p { base * 2 },
                button.save'保存',
            }
            """);

        Assert.Equal("计算文档", page.Document.QuerySelector("[data-type=panel] > h1#heading")!.TextContent);
        Assert.Equal("20", page.Document.QuerySelector("[data-type=panel] > p")!.TextContent);
        Assert.Equal("保存", page.Document.QuerySelector("button#save")!.TextContent);
        Assert.Contains("概览", page.Document.QuerySelector("dd")!.TextContent);
    }

    [Fact]
    public void DisplaysJsonFieldsAndEscapesComputedText()
    {
        using var page = HtmlPage.Parse("""
            { items: [1, { label: '<script>document.title="unexpected"</script>' }],
              link: { type: 'a', href: 'javascript:void(0)', text: '<b>link</b>' } }
            """);

        Assert.Equal(2, page.Document.QuerySelectorAll("ul > li").Length);
        Assert.Contains("<script>", page.Document.Body!.TextContent);
        Assert.Empty(page.Document.QuerySelectorAll("script, b, a[href]"));
        Assert.Equal("<b>link</b>", page.Document.QuerySelector("a")!.TextContent);
    }

    [Fact]
    public void RendersCompactStringValuesAsHtmlElementBodies()
    {
        using var page = HtmlPage.Parse("""
            html {
                head {
                    style { 'p::before { content: "A & B </style>"; }' },
                    script { 'if (1 < 2 && 2 > 1) document.title = "A & B </script>";' },
                },
                body {
                    h1 { '标题' },
                    p.note { '<b>说明</b> & 示例' },
                    p { value: '前', strong { '中' } },
                },
            }
            """);

        var script = page.Document.QuerySelector("head > script")!;
        var style = page.Document.QuerySelector("head > style")!;
        Assert.Equal("A & B </script>", page.Title);
        Assert.Equal("if (1 < 2 && 2 > 1) document.title = \"A & B </script>\";", script.TextContent);
        Assert.Equal("p::before { content: \"A & B </style>\"; }", style.TextContent);
        Assert.Empty(script.Attributes);
        Assert.Empty(style.Attributes);
        Assert.Equal("标题", page.Document.QuerySelector("body > h1")!.TextContent);
        Assert.Equal("<b>说明</b> & 示例", page.Document.QuerySelector("p#note")!.TextContent);
        Assert.Null(page.Document.QuerySelector("p#note > b"));
        Assert.Equal("前中", page.Document.QuerySelector("body > p:last-child")!.TextContent);
        Assert.Equal("中", page.Document.QuerySelector("body > p > strong")!.TextContent);
    }

    [Fact]
    public async Task LoadsCompactHtmlDocumentNodesFromBrowserSource()
    {
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess });
        await browser.LoadHtmlAsync("""
            html {
                head {
                    style.'p { color: navy; }',
                    script.'document.title = "示例";',
                },
                body {
                    h1.'标题',
                    p'A < B & C',
                    p.'A < B & C',
                },
            }
            """);

        var page = Assert.IsType<HtmlPage>(browser.Page);
        Assert.Equal("示例", page.Title);
        Assert.Equal("p { color: navy; }", page.Document.QuerySelector("head > style")!.TextContent);
        Assert.Equal("标题", page.Document.QuerySelector("body > h1")!.TextContent);
        var paragraph = Assert.Single(page.Document.QuerySelectorAll("body > p"));
        Assert.Equal("A < B & C", paragraph.TextContent);
        Assert.Equal("A < B & C", page.Document.QuerySelector("body > dl > dd")!.TextContent);
        Assert.Equal("rgb(0, 0, 128)", page.GetComputedStyle(paragraph)["color"]);
    }

    [Fact]
    public void UsesStringifyHooksBeforeRendering()
    {
        using var page = HtmlPage.Parse("""
            ({ toJSON() { return [{ type: 'h2', value: 6 * 7 }]; } })
            """);
        Assert.Equal("42", page.Document.QuerySelector("li > h2")!.TextContent);
    }

    [Theory]
    [InlineData("# Markdown\n\n**bold**", "h1", "Markdown")]
    [InlineData("<https://example.org>", "a", "https://example.org")]
    [InlineData("throw 'render as text';", "p", "throw 'render as text';")]
    [InlineData("const x = {}; x.circular = x; x;", "p", "const x = {}; x.circular = x; x;")]
    [InlineData("2 + 3", "p", "2 + 3")]
    public void FallsBackToMarkdownWhenNoObjectCanBeRendered(string source, string selector, string text)
    {
        using var page = HtmlPage.Parse(source);
        Assert.Equal(text, page.Document.QuerySelector(selector)!.TextContent);
    }

    [Fact]
    public void KeepsRawHtmlInMarkdownAsText()
    {
        using var page = HtmlPage.Parse("# Markdown\n\n<script>document.title = 'unexpected';</script>");
        Assert.Empty(page.Document.QuerySelectorAll("script"));
        Assert.Contains("<script>", page.Document.Body!.TextContent);
    }

    [Fact]
    public void RespectsScriptPolicyAndExecutionBudget()
    {
        using var disabled = HtmlPage.Parse("h1 { 6 * 7 }", new() { EnableScripts = false });
        Assert.Null(disabled.Document.QuerySelector("h1"));
        using var limited = HtmlPage.Parse("while (true) {} h1 { 42 }", new() { MaximumLoopIterations = 4 });
        Assert.Null(limited.Document.QuerySelector("h1"));
        Assert.Contains("while (true)", limited.Document.Body!.TextContent);
    }

    [Theory]
    [InlineData(".html", "<h2>中文🙂</h2>", false)]
    [InlineData(".js", "({ type: 'h2', value: '中文🙂' })", true)]
    [InlineData(".md", "## 中文🙂", true)]
    [InlineData(".tmp", "h2 { 30 + 12 }", false, "42")]
    public async Task DetectsLocalUtf8FilesByContent(string extension, string source, bool bom, string expected = "中文🙂")
    {
        var path = Path.Combine(Path.GetTempPath(), $"shone-html-{Guid.NewGuid():N}{extension}");
        try
        {
            await File.WriteAllTextAsync(path, source, new UTF8Encoding(bom, true));
            using var page = await HtmlPage.LoadFileAsync(path);
            var heading = page.Document.QuerySelector("h2");
            Assert.NotNull(heading);
            Assert.Equal(expected, heading.TextContent);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task RejectsUtf16LocalFiles()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "<h2>中文</h2>", Encoding.Unicode);
            await Assert.ThrowsAsync<DecoderFallbackException>(() => HtmlPage.LoadFileAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ApplicationSuppliedBrowserSourceRespectsBrowserPolicy()
    {
        using var trusted = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess });
        const string source = "body { h3 { 6 * 7 }, script { 'document.title = \"computed\";' } }";
        await trusted.LoadHtmlAsync(source);
        Assert.Equal("42", trusted.Page!.Document.QuerySelector("h3")!.TextContent);
        Assert.Equal("computed", trusted.Page.Title);

        using var disabled = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.Disabled });
        await disabled.LoadHtmlAsync(source);
        Assert.Null(disabled.Page!.Document.QuerySelector("h3"));
        Assert.Null(disabled.Page.Document.QuerySelector("script"));
        await disabled.LoadHtmlAsync("# Markdown");
        Assert.Equal("Markdown", disabled.Page!.Document.QuerySelector("h1")!.TextContent);
    }
}
