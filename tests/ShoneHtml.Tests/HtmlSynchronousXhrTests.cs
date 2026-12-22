using System.Collections.Concurrent;
using static ShoneHtml.Tests.BrowserHttpFixture;

namespace ShoneHtml.Tests;

public sealed class HtmlSynchronousXhrTests
{
    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.ShoneJs)]
    public async Task ChainedPostsCompleteAndDispatchLoadBeforeSendReturns(JsEngineEnum engine)
    {
        var requests = new ConcurrentQueue<Request>();
        await using var server = new BrowserHttpFixture(async (request, token) =>
        {
            if (request.Target == "/") return Response.Text("""
                <script>
                  var trace = [];
                  function post(url, body, success) {
                    var x = new XMLHttpRequest();
                    x.onreadystatechange = function () { trace.push(x.readyState); };
                    x.onloadstart = x.onprogress = x.onerror = function () { trace.push('unexpected'); };
                    x.onload = function () { success(JSON.parse(x.responseText)); };
                    x.onloadend = function () { trace.push('end'); };
                    x.open('post', url + '#fragment', false);
                    x.setRequestHeader('X-Requested-With', 'XMLHttpRequest');
                    x.setRequestHeader('Content-Type', 'application/x-www-form-urlencoded');
                    x.setRequestHeader('Cookie', 'forbidden=1');
                    x.send(body);
                    trace.push(x.status, x.statusText, x.responseURL === location.origin + url,
                      x.getResponseHeader('X-Result'), x.getResponseHeader('set-cookie') === null);
                  }
                  post('/cities', null, function (city) {
                    post('/calendar', 'city=' + city.id, function (result) { trace.push(result.day); });
                  });
                  document.title = trace.join('|');
                </script>
                """);
            requests.Enqueue(request);
            await Task.Delay(20, token); // The owner context cannot run any posted continuation during send().
            return Response.Text(request.Target == "/cities" ? "{\"id\":46}" : "{\"day\":22}", "application/json") with
            {
                Headers = "X-Result: ok\r\nSet-Cookie: hidden=1\r\n"
            };
        });
        var errors = new List<HtmlScriptError>();
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = engine, OnScriptError = errors.Add }
        });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Empty(errors);
        Assert.Equal("1|4|1|4|22|end|200|OK|true|ok|true|end|200|OK|true|ok|true", browser.Page!.Title);
        Assert.Equal(["/cities", "/calendar"], requests.Select(r => r.Target));
        Assert.All(requests, r =>
        {
            Assert.Equal("POST", r.Method);
            Assert.Equal("XMLHttpRequest", r.Headers["X-Requested-With"]);
            Assert.False(r.Headers.ContainsKey("Cookie"));
        });
        Assert.Equal("city=46", requests.Last().Body);
        Assert.Equal("application/x-www-form-urlencoded", requests.Last().Headers["Content-Type"]);
    }

    [Fact]
    public async Task ReopeningDuringLoadRestoresAsyncEventsAndSharesOnlyExplicitCookies()
    {
        await using var server = new BrowserHttpFixture(r => r.Target switch
        {
            "/sync" => Response.Text("sync") with { Headers = "Set-Cookie: theme=dark; Path=/; HttpOnly\r\n" },
            "/async" => Response.Text(r.Headers.GetValueOrDefault("Cookie") ?? "missing"),
            _ => Response.Text("""
                <script>
                  var x = new XMLHttpRequest(), log = [];
                  x.open('GET', '/sync', false);
                  x.withCredentials = true;
                  x.onload = function () {
                    log.push(x.responseText);
                    x.open('GET', '/async');
                    x.onreadystatechange = function () { log.push(x.readyState); };
                    x.onloadstart = function () { log.push('start'); };
                    x.onload = function () { log.push(x.responseText); };
                    x.onloadend = function () { console.log(log.join('|')); };
                    x.send();
                  };
                  x.send();
                  log.push('returned', x.readyState);
                </script>
                """)
        });
        var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new()
            {
                OnConsoleOutput = (_, message) => result.TrySetResult(message),
                OnScriptError = e => result.TrySetException(e.Exception)
            }
        });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal("sync|start|returned|1|2|3|4|theme=dark", await result.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task IsolatedRendererRejectsSyncOpenWithoutInvokingTheBroker()
    {
        var origin = new Uri("https://renderer.test/");
        var document = new HtmlResource(origin, System.Net.HttpStatusCode.OK, """
            <script>
              try { new XMLHttpRequest().open('GET', '/same-origin', false); }
              catch (e) { document.title = e.name; }
            </script>
            """u8.ToArray(), "text/html", new Dictionary<string, string>(), false);
        var renderer = new HtmlRendererDocument(new() { ScriptMode = HtmlBrowserScriptMode.Isolated }, origin, false,
            (_, _) => throw new InvalidOperationException("Unexpected renderer request"), _ => { }, () => { });
        using var page = await HtmlPage.LoadRendererDocumentAsync(renderer, new SynchronizationContext(), document, default);
        await page.LoadScriptsAsync(renderer.Options.ScriptOptions).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("SecurityError", page.Title);
    }

    [Fact]
    public async Task CrossOriginOpenAndRedirectAreBlockedEvenWithTrustedCrossOriginOptIn()
    {
        var hits = 0;
        await using var other = new BrowserHttpFixture(_ => { Interlocked.Increment(ref hits); return Response.Text("cross"); });
        await using var server = new BrowserHttpFixture(r => r.Target switch
        {
            "/away" => Response.Redirect(other.Root.AbsoluteUri),
            "/local" => Response.Redirect("/missing"),
            "/missing" => Response.Text("missing") with { Status = "404 Not Found" },
            _ => Response.Text($$"""
                <script>
                  var x = new XMLHttpRequest(), log = [];
                  x.onerror = function () { log.push('unexpected'); };
                  x.onload = function () { log.push('load'); };
                  try { x.open('GET', '{{other.Root}}', false); x.send(); } catch (e) { log.push(e.name); }
                  x.open('GET', '/away', false);
                  try { x.send(); } catch (e) { log.push(e.name, x.readyState, x.status, x.responseText); }
                  x.open('GET', '/local', false);
                  x.send();
                  document.title = log.concat([x.status, x.responseText, x.responseURL]).join('|');
                </script>
                """)
        });
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            AllowTrustedCrossOriginRequests = true
        });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(0, hits);
        Assert.Equal($"SecurityError|NetworkError|4|0||load|404|missing|{server.Root}missing", browser.Page!.Title);
    }

    [Fact]
    public async Task SyncRequestsConsumeBothPageByteAndRequestBudgets()
    {
        var hits = 0;
        await using var server = new BrowserHttpFixture(r =>
        {
            if (r.Target == "/") return Response.Text("""
                <script>
                  var x = new XMLHttpRequest(), log = [];
                  for (var i = 0; i < 3; i++) {
                    x.open('GET', '/data', false);
                    try { x.send(); log.push(x.responseText); } catch (e) { log.push(e.name); }
                  }
                  document.title = log.join('|');
                </script>
                """);
            Interlocked.Increment(ref hits);
            return Response.Text("data");
        });
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            MaximumPageResourceBytes = 7, MaximumPageResources = 2
        });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal("data|NetworkError|NetworkError", browser.Page!.Title);
        Assert.Equal(2, hits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncWaitHonorsTheEarlierHttpOrScriptDeadline(bool scriptFirst)
    {
        await using var server = new BrowserHttpFixture(async (request, token) =>
        {
            if (request.Target == "/slow") await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Response.Text("""
                <title>waiting</title><script>
                  var x = new XMLHttpRequest();
                  x.open('GET', '/slow', false);
                  try { x.send(); } catch (e) { document.title = e.name + '|' + x.status; }
                </script>
                """);
        });
        var errors = new List<HtmlScriptError>();
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            RequestTimeout = TimeSpan.FromSeconds(scriptFirst ? 10 : 0.5),
            ScriptOptions = new()
            {
                ScriptEngine = JsEngineEnum.ClearScriptV8,
                ScriptTimeout = TimeSpan.FromSeconds(scriptFirst ? 0.5 : 10), OnScriptError = errors.Add
            }
        });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(5));
        if (scriptFirst) Assert.True(Assert.Single(errors).IsBudgetExceeded);
        else
        {
            Assert.Empty(errors);
            Assert.Equal("NetworkError|0", browser.Page!.Title);
        }
    }
}
