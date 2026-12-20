using static ShoneHtml.Tests.BrowserHttpFixture;

namespace ShoneHtml.Tests;

public sealed class HtmlWebCompatibilityTests
{
    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public async Task ProjectedCallbacksSeeLiveRequestErrorsAndChannelMessages(JsEngineEnum engine)
    {
        await using var server = new BrowserHttpFixture(_ => Response.Text("""
            <script>
              var desc = Object.getOwnPropertyDescriptor(HTMLElement.prototype, 'onclick');
              var el = document.createElement('button');
              var listener = function() {};
              desc.set.call(el, listener);
              var a = new BroadcastChannel('updates'), b = new BroadcastChannel('updates');
              var obj = {n: 1}, result = [desc.get.call(el) === listener];
              a.onmessage = function() { throw Error('unexpected echo'); };
              b.onmessage = e => { result.push(e.data.n); b.close(); };
              a.postMessage(obj); obj.n = 2;
              var request = indexedDB.open('db');
              request.onerror = e => { document.title = result.concat(e.target.readyState, e.target.error.name).join('|'); };
            </script>
            """));
        List<HtmlScriptError> errors = [];
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = engine, OnScriptError = errors.Add }
        });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(10));
        await browser.RunAsync(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (browser.Page!.Title.Length == 0 && errors.Count == 0) await Task.Delay(10, timeout.Token);
        });
        Assert.Empty(errors);
        Assert.Equal("true|1|done|UnknownError", browser.Page!.Title);
    }

    [Fact]
    public async Task WebPageCanCatchStackProbeAndContinueInSameJauntRealm()
    {
        await using var server = new BrowserHttpFixture(_ => Response.Text("""
            <script>
              function recurse() { return recurse(); }
              try { recurse(); } catch (e) { document.title = e instanceof RangeError ? 'caught' : 'wrong'; }
            </script>
            <script>document.title += '|continued';</script>
            """));
        List<HtmlScriptError> errors = [];
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.Jaunt, OnScriptError = errors.Add }
        });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(errors);
        Assert.Equal("caught|continued", browser.Page!.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void RmsLoaderOwnsInlineBlocksAndInitializesAfterDependencies(JsEngineEnum engine)
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <script>window.rms = {js: function () {
                window.Feedback = {init: function () { document.title += 'loaded'; }};
                var code = document.getElementById('init').textContent;
                (0,eval)(code);
            }};</script>
            <script type="text/rms" id="init">Feedback.init();</script>
            <script>rms.js();</script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("loaded", page.Title);
    }

    [Theory]
    [InlineData(null, "0|15|true|0|true")]
    [InlineData(true, "0|15|true|0|true")]
    [InlineData(false, "SyntaxError")]
    public async Task TrustedWebTimingFallbackCanBeDisabled(bool? allowMissing, string expected)
    {
        await using var server = new BrowserHttpFixture(_ => Response.Text("""
            <script>
              try {
                performance.mark('finish', {startTime: 15});
                var a = performance.measure('a', 'missing', 'finish');
                var b = performance.measure('b', {start: 0, end: 'missing'});
                var invalid = false;
                try { performance.measure('invalid', {start: -1}); } catch (e) { invalid = e instanceof TypeError; }
                document.title = [a.startTime, a.duration, b.duration >= 0,
                    performance.getEntriesByName('missing').length, invalid].join('|');
              } catch (e) { document.title = e.name; }
            </script>
            """));
        List<HtmlScriptError> errors = [];
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { AllowMissingPerformanceMarks = allowMissing, OnScriptError = errors.Add }
        });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(errors);
        Assert.Equal(expected, browser.Page!.Title);
    }
}
