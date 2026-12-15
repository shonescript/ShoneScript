namespace ShoneHtml.Tests;

public sealed class HtmlBrowserEnvironmentTests
{
    [Fact]
    public void SingleWindowReferencesAndLanguagePreferencesAreConsistent()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
            document.title = [self === window && top === window && parent === window && frames === window,
                frames.length, frameElement === null, opener === null, closed,
                navigator.language, Array.isArray(navigator.languages), Object.isFrozen(navigator.languages),
                navigator.languages.join(','), navigator.cookieEnabled, navigator.maxTouchPoints,
                screen.availWidth, screen.availHeight].join('|');
            </script>
            """, new() { OnScriptError = errors.Add });

        Assert.Empty(errors);
        Assert.Equal("true|0|true|true|false|zh-CN|true|true|zh-CN,zh,en|false|0|0|0", page.Title);
    }

    [Theory]
    [InlineData("<!doctype html>", "CSS1Compat")]
    [InlineData("", "BackCompat")]
    public void DocumentMetadataReflectsTheParsedDocument(string doctype, string mode)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse(doctype + """
            <script>
            document.title = [document.visibilityState, document.hidden, document.compatMode,
                document.characterSet, document.charset, document.inputEncoding, document.contentType,
                document.documentURI, document.domain === '', window.origin].join('|');
            </script>
            """, new() { OnScriptError = errors.Add });

        Assert.Empty(errors);
        Assert.Equal($"visible|false|{mode}|UTF-8|UTF-8|UTF-8|text/html|about:blank|true|null", page.Title);
    }

    [Fact]
    public void DocumentAddressTracksThePageRatherThanItsBaseAndDomainIsReadOnly()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("<base href='https://assets.example/'>", new() { EnableScripts = false });
        page.Address = new Uri("https://site.example:8443/first");
        using var host = new HtmlScriptHost(page, new() { OnScriptError = errors.Add });
        var script = page.Document.CreateElement("script");
        host.RunInlineScript(script, "document.title = document.documentURI;", 0);
        page.Address = new Uri("https://site.example:8443/second#section");
        host.RunInlineScript(script, """
            document.domain = 'example';
            document.title += '|' + [document.documentURI, document.domain, origin].join('|');
            """, 1);

        Assert.Empty(errors);
        Assert.Equal("https://site.example:8443/first|https://site.example:8443/second#section|site.example|https://site.example:8443", page.Title);
    }

    [Fact]
    public async Task ScrollUsesBothOptionsAndPreservesOmittedAxes()
    {
        var errors = new List<HtmlScriptError>();
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            EnableTrustedScripts = true,
            GetDisplayMetrics = () => new(1600, 900, 1.25),
            GetLayoutMetrics = () => new(800, 600, 2000, 2400),
            ScriptOptions = new() { OnScriptError = errors.Add }
        });
        await browser.LoadHtmlAsync("""
            <script>
            const values = [screen.availWidth, screen.availHeight, scroll === scrollTo];
            scrollTo(10, 20);
            scrollTo({top: 35});
            values.push(scrollX, scrollY);
            scrollBy({left: 2, top: -5});
            values.push(pageXOffset, pageYOffset);
            scroll({left: 50, top: 60});
            scrollBy({top: 3});
            values.push(scrollX, scrollY);
            scrollBy(-55, 4);
            document.title = values.join('|');
            </script>
            """);

        Assert.Empty(errors);
        Assert.Equal("1600|900|true|10|35|12|30|50|63", browser.Page!.Title);
        Assert.Equal(0, browser.ScrollOffsetX);
        Assert.Equal(67, browser.ScrollOffset);
    }
}
