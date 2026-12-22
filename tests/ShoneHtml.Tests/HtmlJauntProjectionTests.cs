using System.Collections.Concurrent;

namespace ShoneHtml.Tests;

public sealed class HtmlJauntProjectionTests
{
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
