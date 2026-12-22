using System.Collections.Concurrent;

namespace ShoneHtml.Tests;

public sealed class HtmlJauntProjectionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClassicScriptCacheRechecksContentAndDoesNotCarryRealmState(bool asyncScript)
    {
        var count = 0;
        var padding = new string(' ', asyncScript ? 65536 : 4096);
        await using var server = new BrowserHttpFixture(request =>
        {
            if (request.Target != "/bundle.js") return BrowserHttpFixture.Response.Text(
                asyncScript ? "<script async src='/bundle.js'></script>" : "<script src='/bundle.js'></script>");
            var version = Interlocked.Increment(ref count) <= 2 ? "first" : "other";
            return BrowserHttpFixture.Response.Text(padding +
                $"globalThis.visits = (globalThis.visits || 0) + 1; document.title = '{version}' + visits;", "text/javascript");
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.Jaunt }
        });
        foreach (var expected in new[] { "first1", "first1", "other1" })
        {
            await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal(expected, browser.Page!.Title);
        }
        Assert.Equal(3, count);
    }

    [Fact]
    public async Task DynamicallyInsertedLargeChunkExecutesInItsDownloadTurnEvenOnCacheMiss()
    {
        var turns = new ConcurrentQueue<HtmlOwnerTaskTiming>();
        var padding = new string(' ', 65536);
        await using var server = new BrowserHttpFixture(request => request.Target == "/chunk.js"
            ? BrowserHttpFixture.Response.Text(padding + "document.title += document.currentScript.id;", "text/javascript")
            : BrowserHttpFixture.Response.Text("""
                <script>
                    const chunk = document.createElement('script');
                    chunk.id = 'chunk';
                    chunk.src = '/chunk.js';
                    chunk.onload = () => document.title += ':loaded';
                    document.head.appendChild(chunk);
                    window.addEventListener('load', () => document.title += ':done');
                </script>
                """));
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.Jaunt, OnOwnerTaskCompleted = turns.Enqueue }
        });
        for (var visit = 0; visit < 2; visit++)
        {
            turns.Clear();
            await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
            browser.Context.Send(_ =>
            {
                Assert.Equal("chunk:loaded:done", browser.Page!.Title);
                Assert.Single(turns, t => t.Source.EndsWith("/chunk.js)", StringComparison.Ordinal));
            }, null);
        }
    }

    [Fact]
    public async Task LargeAsyncClassicsReportCompileErrorsAndCompleteLoadOnTheOwner()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        var padding = new string(' ', 65536);
        await using var server = new BrowserHttpFixture(request => request.Target switch
        {
            "/bad.js" => BrowserHttpFixture.Response.Text(padding + "function (", "text/javascript"),
            "/good.js" => BrowserHttpFixture.Response.Text(padding + "document.title += document.currentScript.id;", "text/javascript"),
            _ => BrowserHttpFixture.Response.Text("""
                <title>start:</title>
                <script>window.addEventListener('load', () => document.title += ':done')</script>
                <script async src='/bad.js'></script><script id='good' async src='/good.js'></script>
                """)
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.Jaunt, OnScriptError = errors.Enqueue }
        });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal("start:good:done", browser.Page!.Title);
        Assert.Contains("bad.js", Assert.Single(errors).Source);
    }

    [Fact]
    public void RectanglesAreIndependentReadOnlySnapshotsWithOwnAccessors()
    {
        using var page = HtmlPage.Parse("""
            <div id=target style="width:30px;height:40px;left:5px;top:8px"></div>
            <script>
              const t = document.getElementById('target'), r = t.getBoundingClientRect();
              const d = Object.getOwnPropertyDescriptor(r, 'width');
              r.extra = 1;
              t.style.width = '45px';
              const updated = t.getBoundingClientRect(), copy = r.toJSON();
              document.title = [r.x,r.y,r.left,r.top,r.right,r.bottom,r.width,r.height,
                updated.width,copy.width,copy !== r,updated.extra === undefined,
                typeof d.get,d.set === undefined,d.configurable,d.enumerable].join('|');
            </script>
            """, new() { ScriptEngine = JsEngineEnum.Jaunt });
        Assert.Equal("5|8|5|8|35|48|30|40|45|30|true|true|function|true|false|false", page.Title);
    }

    [Fact]
    public void BrowserDatesUseTheLocalZoneWithoutChangingUtcTime()
    {
        var utc = new DateTime(2026, 12, 22, 3, 0, 0, DateTimeKind.Utc);
        using var page = HtmlPage.Parse("""
            <script>
              const date = new Date('2026-12-22T03:00:00Z');
              document.title = [date.getTimezoneOffset(), date.getHours(), date.getUTCHours()].join('|');
            </script>
            """, new() { ScriptEngine = JsEngineEnum.Jaunt });
        Assert.Equal($"{-TimeZoneInfo.Local.GetUtcOffset(utc).TotalMinutes}|{utc.ToLocalTime().Hour}|3", page.Title);
    }

    [Fact]
    public void TitleElementTextCanPopulateThePageHeading()
    {
        using var page = HtmlPage.Parse("""
            <title>办税指南</title><h1 id='heading'></h1><script>
              const title = document.getElementsByTagName('title')[0];
              document.getElementById('heading').textContent = title.text;
              title.text = '新标题';
            </script>
            """, new() { ScriptEngine = JsEngineEnum.Jaunt });
        Assert.Equal("办税指南", page.Document.GetElementById("heading")!.TextContent);
        Assert.Equal("新标题", page.Title);
    }

    [Fact]
    public void CryptoTypedArrayWritesUseJauntScriptRecordBridge()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <title>pending</title><script>
              const bytes = new Uint8Array(8);
              let error = '';
              try { crypto.getRandomValues(bytes); } catch (e) { error = e.name + ':' + e.message; }
              let valid = bytes.length === 8;
              for (let i = 0; i < bytes.length; i++) valid = valid && bytes[i] >= 0 && bytes[i] <= 255;
              document.title = error ? 'error:' + error : (valid ? 'ok' : 'invalid');
            </script>
            """, new() { ScriptEngine = JsEngineEnum.Jaunt, OnScriptError = errors.Add });

        Assert.Empty(errors);
        Assert.Equal("ok", page.Title);
    }

    [Fact]
    public async Task JauntHostObjectHandlersAndExpandosSurviveGarbageCollection()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new BrowserHttpFixture(async (request, token) =>
        {
            if (request.Target == "/slow")
            {
                started.TrySetResult();
                await release.Task.WaitAsync(token);
                return BrowserHttpFixture.Response.Text("feed");
            }
            return BrowserHttpFixture.Response.Text("""
                <title>pending</title><script>
                  (function () {
                    const body = document.body;
                    body.__probe = 'kept';
                    const xhr = new XMLHttpRequest();
                    xhr.open('GET', '/slow');
                    xhr.onreadystatechange = function () {
                      if (xhr.readyState === 4)
                        document.title = document.body.__probe + '|' + (document.body === body) + '|' + xhr.status + '|' + xhr.responseText;
                    };
                    xhr.send();
                  })();
                </script>
                """);
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.Jaunt, OnScriptError = errors.Enqueue }
        });

        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(8));
        await browser.RunAsync(async () =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            release.TrySetResult();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (browser.Page!.Title == "pending" && !timeout.IsCancellationRequested)
            {
                browser.Page.PumpTasks();
                await Task.Delay(10);
            }
        });

        Assert.Empty(errors);
        Assert.Equal("kept|true|200|feed", browser.Page!.Title);
    }
}
