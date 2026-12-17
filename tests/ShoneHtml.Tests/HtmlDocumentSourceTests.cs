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
        await trusted.LoadHtmlAsync("h3 { 6 * 7 }");
        Assert.Equal("42", trusted.Page!.Document.QuerySelector("h3")!.TextContent);

        using var disabled = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.Disabled });
        await disabled.LoadHtmlAsync("h3 { 6 * 7 }");
        Assert.Null(disabled.Page!.Document.QuerySelector("h3"));
        await disabled.LoadHtmlAsync("# Markdown");
        Assert.Equal("Markdown", disabled.Page!.Document.QuerySelector("h1")!.TextContent);
    }
}
