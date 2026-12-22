using System.Net;
using System.Text;

namespace ShoneHtml.Tests;

public sealed class HtmlDataScriptTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("\r\n\t \f", "")]
    [InlineData("Zg", "f")]
    [InlineData("Zh==", "f")]
    [InlineData("Z%67%3D%3d", "f")]
    [InlineData("Z\tm\n9\r=", "fo")]
    [InlineData("Z m%0C8", "fo")]
    [InlineData("Zm9v", "foo")]
    public void ForgivingBase64HonorsDecodedLength(string payload, string expected)
    {
        Assert.True(HtmlDataUrl.TryDecodeBase64(payload, expected.Length, out var bytes));
        Assert.Equal(Encoding.ASCII.GetBytes(expected), bytes);
        Assert.False(HtmlDataUrl.TryDecodeBase64(payload, expected.Length - 1, out bytes));
        Assert.Empty(bytes);
    }

    [Theory]
    [InlineData("A")]
    [InlineData("Zg=")]
    [InlineData("Zg===")]
    [InlineData("A===")]
    [InlineData("AA=A")]
    [InlineData("Z=g=")]
    [InlineData("Zg==Zg==")]
    [InlineData("Zg==%00")]
    [InlineData("Zg%")]
    [InlineData("%0xZg")]
    [InlineData("Zg\v")]
    [InlineData("Z\u00A0g")]
    [InlineData("-w_")]
    [InlineData("AA%FF=")]
    public void ForgivingBase64RejectsMalformedInput(string payload)
    {
        Assert.False(HtmlDataUrl.TryDecodeBase64(payload, 32, out var bytes));
        Assert.Empty(bytes);
    }

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public async Task ParserAndDeferredDataScriptsRunInTheDocumentRealmBeforeLoad(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var browser = Trusted(errors, engine);
        await browser.LoadHtmlAsync("""
            <title></title><script>
              window.module = 'M';
              document.addEventListener('DOMContentLoaded', () => document.title += 'D');
              window.addEventListener('load', () => document.title += 'L');
              document.getElementById('shim').addEventListener('load', () => document.title += window._module);
            </script>
            <script defer id="shim" src="data:text/javascript;charset=utf-8,window._module%3Dwindow.module%3Bwindow.module%3Dundefined%3Bwindow.exports%3Dundefined%3B"></script>
            <script id="A" src="data:text/javascript,%EF%BB%BFdocument.title+=document.currentScript.id+'你%E5%A5%BD%23';#ignored"></script>
            <script>if (window.module === 'M') document.title += 'B';</script>
            """).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(errors);
        Assert.Equal("A你好#BMDL", browser.Page!.Title);
    }

    [Fact]
    public async Task DynamicBase64ScriptRunsAsynchronouslyAndChargesExactlyOnce()
    {
        const string script = "document.title+='猫';";
        var bytes = Encoding.UTF8.GetBytes(script);
        var encoded = Convert.ToBase64String(bytes).TrimEnd('=');
        var errors = new List<HtmlScriptError>();
        using var browser = Trusted(errors, resourceCount: 1, pageBytes: bytes.Length);
        await browser.LoadHtmlAsync($$"""
            <title></title><body><script>
              window.addEventListener('load', () => document.title += 'L');
              var s = document.createElement('script');
              s.src = 'DATA:application/javascript;CHARSET=UTF-8;BASE64,%{{(int)encoded[0]:X2}}%0A{{encoded[1..]}}';
              s.onload = () => document.title += '+';
              document.body.appendChild(s);
              document.title += 'A';
            </script></body>
            """).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(errors);
        Assert.Equal("A猫+L", browser.Page!.Title);
    }

    [Fact]
    public async Task InvalidAndModuleDataScriptsFailWithoutEchoingPayloadOrBlockingTheParser()
    {
        var errors = new List<HtmlScriptError>();
        using var browser = Trusted(errors);
        await browser.LoadHtmlAsync("""
            <title></title><script>
              document.getElementById('bad').addEventListener('error', () => document.title += 'E');
              window.addEventListener('load', () => document.title += 'L');
            </script>
            <script id="bad" src="data:text/plain,document.title='secret'"></script>
            <script src="data:,document.title='secret'"></script>
            <script src="data:text/javascript;charset=utf-16,document.title='secret'"></script>
            <script src="data:text/javascript;base64,secret!"></script>
            <script src="data:text/javascript,document.title='secret%XY'"></script>
            <script src="data:text/javascript,document.title='secret%FF'"></script>
            <script type="module" src="data:text/javascript,document.title='secret'"></script>
            <script>document.title += 'B';</script>
            """).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("EBL", browser.Page!.Title);
        Assert.Equal(7, errors.Count);
        Assert.All(errors, error =>
        {
            Assert.IsType<HttpRequestException>(error.Exception);
            Assert.DoesNotContain("secret", error.Source + error.Exception + error.ScriptStack);
        });
    }

    [Theory]
    [InlineData(1, 1024)]
    [InlineData(2, 27)]
    public async Task ParserDataScriptsCountAgainstPageBudgets(int count, int bytes)
    {
        var errors = new List<HtmlScriptError>();
        using var browser = Trusted(errors, resourceCount: count, pageBytes: bytes);
        await browser.LoadHtmlAsync("""
            <title></title>
            <script src="data:text/javascript,document.title+='A';"></script>
            <script src="data:text/javascript,document.title+='B';"></script>
            <script>document.title += 'C';</script>
            """);
        Assert.Equal("AC", browser.Page!.Title);
        Assert.Contains("Page resource", Assert.Single(errors).Exception.Message);
    }

    [Theory]
    [InlineData("x", 70_000, 100_000, "OK")]
    [InlineData("猫", 512, 1024, "error")]
    [InlineData("x", 2_097_152, 3_000_000, "error")]
    public async Task LongDataUrlsBypassSystemUriButNotResponseAndUrlLimits(string fill, int length, int limit, string expected)
    {
        var errors = new List<HtmlScriptError>();
        using var browser = Trusted(errors, responseBytes: limit);
        await browser.LoadHtmlAsync($$"""
            <title></title><body><script>
              var s = document.createElement('script');
              s.src = "data:text/javascript,document.title='OK';//" + '{{fill}}'.repeat({{length}});
              s.onerror = () => document.title = 'error';
              document.body.appendChild(s);
            </script></body>
            """).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(expected, browser.Page!.Title);
        Assert.Equal(expected == "OK" ? 0 : 1, errors.Count);
    }

    [Fact]
    public async Task IsolatedRendererRejectsEvenClassicDataScriptsLocally()
    {
        var errors = new List<HtmlScriptError>();
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.Isolated });
        var origin = new Uri("https://renderer.test/");
        var renderer = new HtmlRendererDocument(browser.Options, origin, false,
            (_, _) => throw new InvalidOperationException("Unexpected network request."), _ => { }, () => { });
        var document = new HtmlResource(origin, HttpStatusCode.OK,
            "<title></title><script src=\"data:text/javascript,document.title='bad'\"></script><script>document.title+='ok'</script>"u8.ToArray(),
            "text/html", new Dictionary<string, string>(), false);
        await browser.RunAsync(async () =>
        {
            using var page = await HtmlPage.LoadRendererDocumentAsync(renderer, browser.Context, document, default);
            await page.LoadScriptsAsync(new() { OnScriptError = errors.Add });
            Assert.Equal("ok", page.Title);
        }).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsType<HttpRequestException>(Assert.Single(errors).Exception);
    }

    private static HtmlBrowser Trusted(List<HtmlScriptError> errors, JsEngineEnum engine = JsEngineEnum.Jaunt,
        int resourceCount = 16, int pageBytes = 4 * 1024 * 1024, int responseBytes = 4 * 1024 * 1024) => new(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            MaximumPageResources = resourceCount,
            MaximumPageResourceBytes = pageBytes,
            MaximumResponseBytes = responseBytes,
            ScriptOptions = new() { ScriptEngine = engine, OnScriptError = errors.Add }
        });
}
