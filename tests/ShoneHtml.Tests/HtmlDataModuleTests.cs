using System.Collections.Concurrent;
using System.Net;
using System.Text;
using static ShoneHtml.Tests.BrowserHttpFixture;

namespace ShoneHtml.Tests;

public sealed class HtmlDataModuleTests
{
    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public async Task InsertedDataModuleUsesStrictLocalScopeAndDelaysWindowLoad(JsEngineEnum engine)
    {
        const string script = "var test_module_scope = true; window.callback(typeof window.test_module_scope === 'undefined' && (function(){return this;})() === undefined); export {};";
        var errors = new List<HtmlScriptError>();
        using var browser = Trusted(errors, engine, resources: 1, bytes: Encoding.UTF8.GetByteCount(script));
        await browser.LoadHtmlAsync($$"""
            <title></title><body><script>
              window.callback = passed => document.title += passed ? 'M' : 'X';
              window.addEventListener('load', () => document.title += 'L');
              var s = document.createElement('script');
              s.type = 'module';
              s.src = "data:text/javascript;charset=utf-8,{{script}}";
              s.onload = () => document.title += '+';
              s.onerror = () => document.title += '-';
              document.body.appendChild(s);
              document.title += 'A';
            </script></body>
            """).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(errors);
        Assert.Equal("AM+L", browser.Page!.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public async Task DataModuleIdentityIsPerUrlNotPerElementOrDecodedSource(JsEngineEnum engine)
    {
        const string text = "export const url = import.meta.url; if (url.startsWith('data:')) document.title += '猫';";
        var url = "data:application/javascript;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=');
        var errors = new List<HtmlScriptError>();
        using var browser = Trusted(errors, engine);
        await browser.LoadHtmlAsync($$"""
            <title></title><script>
              document.addEventListener('DOMContentLoaded', () => document.title += 'D');
              window.addEventListener('load', () => document.title += 'L');
              document.getElementById('repeat').addEventListener('load', () => document.title += '+');
            </script>
            <script type=module src="{{url}}#a"></script>
            <script type=module id=repeat src="{{url}}#a"></script>
            <script type=module src="{{url}}#b"></script>
            <script type=module src="data:text/javascript,export default 1;document.title+='B';"></script>
            <script>document.title += 'A';</script>
            """).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(errors);
        Assert.Equal("A猫+猫BDL", browser.Page!.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public async Task DataModuleResolvesAbsoluteImportsButNotRelativeToDocument(JsEngineEnum engine)
    {
        var requests = new ConcurrentQueue<string>();
        await using var server = new BrowserHttpFixture(request =>
        {
            requests.Enqueue(request.Target);
            return request.Target switch
            {
                "/" => Response.Text($$"""
                    <title></title><script>
                      window.addEventListener('load', () => document.title += 'L');
                      document.getElementById('bad').addEventListener('error', () => document.title += 'E');
                    </script>
                    <script type=module id=bad src="data:text/javascript,import './relative.js'; document.title+='secret';"></script>
                    <script type=module src="data:text/javascript,import {value} from 'http://{{request.Headers["Host"]}}/dep.js'; document.title+=value;"></script>
                    <script type=module>import {value} from './dep.js'; document.title+=value;</script>
                    """),
                "/dep.js" => Response.Text("document.title += 'D'; export const value = 'M';", "text/javascript"),
                _ => new("text/plain", [], "404 Not Found")
            };
        });
        var errors = new List<HtmlScriptError>();
        using var browser = Trusted(errors, engine);
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(10));
        var error = Assert.Single(errors);
        Assert.IsType<HttpRequestException>(error.Exception);
        Assert.DoesNotContain("secret", error.Source + error.Exception + error.ScriptStack);
        Assert.Equal("EDMML", browser.Page!.Title);
        Assert.DoesNotContain("/relative.js", requests);
        Assert.Single(requests, path => path == "/dep.js");
    }

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public async Task FailedDataModulesDispatchErrorsOnceAndContinueToLoad(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var browser = Trusted(errors, engine);
        await browser.LoadHtmlAsync("""
            <title></title><script>
              for (const s of document.querySelectorAll('script[type=module]')) {
                s.addEventListener('error', () => document.title += 'E');
                s.addEventListener('load', () => document.title += '+');
              }
              window.addEventListener('load', () => document.title += 'L');
            </script>
            <script type=module src="data:text/javascript,export const broken = ;"></script>
            <script type=module src="data:text/javascript,throw new Error('failed');"></script>
            <script type=module src="data:text/javascript,document.title+='M';"></script>
            """).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, errors.Count);
        Assert.Equal("EEM+L", browser.Page!.Title);
    }

    [Fact]
    public async Task LongDataModuleSupportsTopLevelAwaitAndRejectsOverBudgetPayload()
    {
        var errors = new List<HtmlScriptError>();
        using var browser = Trusted(errors, JsEngineEnum.Jaunt, bytes: 80_000);
        await browser.LoadHtmlAsync($$"""
            <title></title><script>
              document.getElementById('ok').addEventListener('load', () => document.title += '+');
              document.getElementById('bad').addEventListener('error', () => document.title += 'E');
              window.addEventListener('load', () => document.title += 'L');
            </script>
            <script id=ok type=module src="data:text/javascript,await Promise.resolve(); document.title+='A';//{{new string('x', 70_000)}}"></script>
            <script id=bad type=module src="data:text/javascript,document.title+='B';//{{new string('x', 10_000)}}"></script>
            """).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("Page resource byte limit", Assert.Single(errors).Exception.Message);
        Assert.Equal("A+EL", browser.Page!.Title);
    }

    [Fact]
    public async Task IsolatedRendererRejectsDataModuleAndCompletesLocally()
    {
        var errors = new List<HtmlScriptError>();
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.Isolated });
        var origin = new Uri("https://renderer.test/");
        var renderer = new HtmlRendererDocument(browser.Options, origin, false,
            (_, _) => throw new InvalidOperationException("Unexpected network request."), _ => { }, () => { });
        var document = new HtmlResource(origin, HttpStatusCode.OK,
            "<title></title><script type=module src=\"data:text/javascript,document.title='bad'\"></script><script>window.addEventListener('load', () => document.title+='ok')</script>"u8.ToArray(),
            "text/html", new Dictionary<string, string>(), false);
        await browser.RunAsync(async () =>
        {
            using var page = await HtmlPage.LoadRendererDocumentAsync(renderer, browser.Context, document, default);
            await page.LoadScriptsAsync(new() { OnScriptError = errors.Add });
            Assert.Equal("ok", page.Title);
        }).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsType<HttpRequestException>(Assert.Single(errors).Exception);
    }

    private static HtmlBrowser Trusted(List<HtmlScriptError> errors, JsEngineEnum engine, int resources = 16, int bytes = 4 * 1024 * 1024) => new(new()
    {
        ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
        MaximumPageResources = resources,
        MaximumPageResourceBytes = bytes,
        ScriptOptions = new() { ScriptEngine = engine, OnScriptError = errors.Add }
    });
}
