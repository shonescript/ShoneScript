using System.Net;
using System.Net.Sockets;
using System.Text;
using AwAUI.UI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class BrowserEngineSwitchTests
{
    // Probe the active realm. Jaunt also implements captureStackTrace, but lacks V8's stackTraceLimit.
    private const string Probe = """
        <p id="result">initial</p>
        <script>
          var result = document.getElementById('result');
          result.textContent += typeof Error.captureStackTrace !== 'function' ? ':shone' :
            typeof Error.stackTraceLimit === 'number' ? ':v8' : ':jaunt';
        </script>
        """;

    [Fact]
    public async Task BrowserViewReplaysOriginalHtmlAndPreservesForwardHistoryAndScroll()
    {
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess });
        await browser.LoadHtmlAsync(Probe);
        var view = new HtmlBrowserView(browser);
        await browser.LoadHtmlAsync("<title>next</title>" + Probe);
        await browser.GoBackAsync();
        browser.UpdateScroll(7, 42);
        var original = view.Page;
        Assert.Equal("initial:shone", Result(original));

        await view.SwitchScriptEngineAsync(JsEngineEnum.ClearScriptV8);
        Assert.True(original.Lifetime.IsCancellationRequested);
        Assert.NotSame(original, view.Page);
        Assert.Same(browser.Page, view.Page);
        Assert.Equal("initial:v8", Result(view.Page));
        Assert.Equal(7, browser.ScrollOffsetX);
        Assert.Equal(42, browser.ScrollOffset);
        Assert.False(browser.CanGoBack);
        Assert.True(browser.CanGoForward);
        Assert.Equal(2, browser.HistoryLength);

        var replay = view.Page;
        await view.SwitchScriptEngineAsync(JsEngineEnum.ClearScriptV8);
        Assert.Same(replay, view.Page);
        await browser.GoForwardAsync();
        Assert.Equal("next", view.Page.Title);
        Assert.Equal("initial:v8", Result(view.Page));
        await view.SwitchScriptEngineAsync(JsEngineEnum.Jaunt);
        Assert.Equal(JsEngineEnum.Jaunt, view.ScriptEngine);
        Assert.Equal("initial:jaunt", Result(view.Page));
        await browser.SwitchScriptEngineAsync(JsEngineEnum.ShoneJs);
        Assert.Equal(JsEngineEnum.ShoneJs, view.ScriptEngine);
        Assert.Equal("initial:shone", Result(view.Page));
        await browser.RefreshAsync();
        Assert.Equal("initial:shone", Result(view.Page));
    }

    [Fact]
    public async Task SwitchingReusesPostResponseWithoutResubmitting()
    {
        using var browser = new HtmlBrowser(new()
        {
            EnableTrustedScripts = true,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.ClearScriptV8 }
        });
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = new Uri($"http://{listener.LocalEndpoint}/submit");
        var submission = browser.SubmitAsync(new(address, HttpMethod.Post, []));
        using (var client = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5)))
        {
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            Assert.StartsWith("POST /submit ", await reader.ReadLineAsync());
            while (await reader.ReadLineAsync() is { Length: > 0 }) { }
            var response = $"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {Probe.Length}\r\nConnection: close\r\n\r\n{Probe}";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response));
        }
        listener.Stop();
        await submission;
        var post = Assert.IsType<HtmlPage>(browser.Page);
        var initial = Result(post);
        await browser.SwitchScriptEngineAsync(JsEngineEnum.ShoneJs);
        Assert.NotSame(post, browser.Page);
        Assert.Equal("initial:shone", Result(browser.Page!));
        Assert.Equal(address, browser.Address);
        Assert.Equal(1, browser.HistoryLength);
        Assert.Equal("initial:v8", initial);
    }

    [Theory]
    [InlineData(HtmlBrowserScriptMode.Auto)]
    [InlineData(HtmlBrowserScriptMode.Disabled)]
    [InlineData(HtmlBrowserScriptMode.Isolated)]
    [InlineData(HtmlBrowserScriptMode.TrustedInProcess)]
    public async Task SwitchingCannotEnableDisabledOrUntrustedScripts(HtmlBrowserScriptMode mode)
    {
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = mode,
            ScriptOptions = new() { EnableScripts = mode != HtmlBrowserScriptMode.TrustedInProcess }
        });
        await browser.LoadHtmlAsync(Probe);
        var view = new HtmlBrowserView(browser);
        var page = view.Page;
        await Assert.ThrowsAsync<NotSupportedException>(() => view.SwitchScriptEngineAsync(JsEngineEnum.ClearScriptV8));
        await Assert.ThrowsAsync<NotSupportedException>(() => view.SwitchScriptEngineAsync(JsEngineEnum.Jaunt));
        Assert.Equal(JsEngineEnum.ShoneJs, browser.ScriptEngine);
        Assert.Same(page, view.Page);
        Assert.Equal("initial", Result(page));
        Assert.False(page.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void InlineReplayDisposesItsPreviousHostAndSurvivesRemount()
    {
        var root = new UIRoot();
        var view = new HtmlBrowserView(Probe);
        root.Mount(view);
        var original = view.Page;
        try
        {
            view.SwitchScriptEngine(JsEngineEnum.ClearScriptV8);
            Assert.True(original.Lifetime.IsCancellationRequested);
        }
        finally { root.Unmount(); }
        var previous = view.Page;
        Assert.True(previous.Lifetime.IsCancellationRequested);
        root.Mount(view);
        try
        {
            Assert.NotSame(previous, view.Page);
            view.SwitchScriptEngine(JsEngineEnum.ShoneJs);
            Assert.Equal(JsEngineEnum.ShoneJs, view.ScriptEngine);
            Assert.Equal("initial:shone", Result(view.Page));
        }
        finally { root.Unmount(); }
    }

    [Fact]
    public void ExternallyOwnedPageIsNeverReplayedOrStopped()
    {
        using var page = HtmlPage.Parse(Probe);
        var view = new HtmlBrowserView(page);
        view.SwitchScriptEngine(JsEngineEnum.ClearScriptV8);
        Assert.Null(view.ScriptEngine);
        Assert.Same(page, view.Page);
        Assert.False(page.Lifetime.IsCancellationRequested);
        Assert.Equal("initial:shone", Result(page));
    }

    private static string Result(HtmlPage page) => page.Document.GetElementById("result")!.TextContent;
}
