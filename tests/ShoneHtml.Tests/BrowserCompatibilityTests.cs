using static ShoneHtml.Tests.BrowserHttpFixture;

namespace ShoneHtml.Tests;

public sealed class BrowserCompatibilityTests
{
    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void SvgGeometryAndStyleSheetMutationsHaveObservableResults(JsEngineEnum engine)
    {
        using var page = HtmlPage.Parse("""
            <style id=s></style><div id=target></div>
            <svg id=icon><path id=p d="M1 2 L4 6 H7"/><circle cx="11" cy="4" r="2"/></svg>
            <script>
              var path = document.getElementById('p');
              var box = document.getElementById('icon').getBBox();
              var sheet = document.getElementById('s').sheet;
              var t = document.getElementById('target');
              sheet.insertRule('#target { width: 41px; }', 0);
              var width = getComputedStyle(t).width;
              sheet.deleteRule(0);
              document.title = [path.getTotalLength(), box.x, box.y, box.width, box.height,
                  width, getComputedStyle(t).width !== width, sheet.cssRules.length].join('|');
            </script>
            """, new() { ScriptEngine = engine });
        Assert.Equal("8|1|2|12|4|41px|true|0", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void ErrorEventPreservesPayloadAndDispatchSemantics(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <body><script>
            var blank = new ErrorEvent('error');
            var defaults = blank.message === '' && blank.filename === '' && blank.lineno === 0 &&
                blank.colno === 0 && blank.error === null && !blank.cancelable && !blank.bubbles;
            var cause = new Error('failure');
            var evt = new ErrorEvent('error', { message: 'failed', filename: 'app.js', lineno: '12',
                colno: 3.7, error: cause, bubbles: true, cancelable: true });
            var result = [];
            document.addEventListener('error', function(e) {
                result.push(e === evt, e instanceof ErrorEvent, e instanceof Event, e.error === cause,
                    e.message, e.filename, e.lineno, e.colno, e.target === document.body);
                e.preventDefault();
            });
            var dispatched = document.body.dispatchEvent(evt);
            document.title = [defaults, result.join('|'), dispatched, evt.defaultPrevented].join('|');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("true|true|true|true|true|failed|app.js|12|3|true|false|true", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void WebGlProbesWarnOncePerPageWithoutScriptErrors(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
            var warnings = [];
            console.warn = function(message) { warnings.push(message); };
            var canvas = document.createElement('canvas');
            var other = document.createElement('canvas');
            var unknown = canvas.getContext('unknown') === null && warnings.length === 0;
            var gl = canvas.getContext('webgl') === null && warnings.length === 1;
            var gl2 = other.getContext('webgl2') === null;
            var legacy = canvas.getContext('experimental-webgl') === null;
            document.title = [unknown, gl, gl2, legacy, !!canvas.getContext('2d'), warnings.join('|')].join('|');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.True(page.WebGlRequested);
        Assert.Equal("true|true|true|true|true|轻量引擎不支持 WebGL，请切换系统内核", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void ThrowingConsoleHookCannotBreakWebGlFallback(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
            var canvas = document.createElement('canvas');
            var count = 0;
            console.warn = function() {
                count++;
                canvas.getContext('webgl');
                throw new Error('console unavailable');
            };
            var gl = canvas.getContext('experimental-webgl');
            document.title = [gl === null, count, !!canvas.getContext('2d')].join('|');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.True(page.WebGlRequested);
        Assert.Equal("true|1|true", page.Title);
    }

    [Fact]
    public void ShoneStepBudgetIsSeparateFromLoopBudget()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("<script>var a=1; a+=1; a+=2; a+=3;</script>",
            new() { MaximumExecutionSteps = 3, OnScriptError = errors.Add });
        Assert.Contains(errors, error => error.Exception.Message.Contains("Execution step limit exceeded"));
    }

    [Fact]
    public void ShoneCallErrorNamesTheTargetAndPosition()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("<script>var client = {api:{}};\nclient.api.read();</script>",
            new() { OnScriptError = errors.Add });
        var error = Assert.Single(errors);
        Assert.Contains("client.api.read is not callable", error.Exception.Message);
        Assert.Contains("2:1", error.Exception.Message);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void DetachedValidationAndWebGlFallback(JsEngineEnum engine)
    {
        using var page = HtmlPage.Parse("""
            <body><script>
            var f = document.createElement('form'), i = document.createElement('input');
            i.required = true;
            f.appendChild(i);
            var events = 0;
            i.addEventListener('invalid', function() { events++; });
            var before = f.checkValidity();
            i.disabled = true;
            var disabled = f.checkValidity();
            i.disabled = false;
            i.value = 'valid';
            var canvas = document.createElement('canvas');
            document.title = [before, disabled, f.checkValidity(), events, canvas.getContext('webgl2') === null, !!canvas.getContext('2d')].join('|');
            </script>
            """, new() { ScriptEngine = engine });
        Assert.Equal("false|true|true|1|true|true", page.Title);
        Assert.True(page.WebGlRequested);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public async Task CredentialedXhrRequiresExplicitCorsAndIsolatesCookies(JsEngineEnum engine)
    {
        await using var target = new BrowserHttpFixture(r => Response.Text("cross") with
        {
            Headers = $"Access-Control-Allow-Origin: {(r.Target == "/allowed" ? r.Headers["Origin"] : "*")}\r\nAccess-Control-Allow-Credentials: true\r\n"
        });
        await using var server = new BrowserHttpFixture(r => r.Target switch
        {
            "/set" => Response.Text("set") with { Headers = "Set-Cookie: theme=dark; Path=/; HttpOnly\r\n" },
            "/echo" => Response.Text(r.Headers.GetValueOrDefault("Cookie") ?? "empty"),
            _ => Response.Text($$"""
                <title>pending</title><script>
                var results = [], urls = ['/set', '/echo', '/echo', '{{target.Root}}allowed', '{{target.Root}}denied'];
                function next() {
                  var n = results.length;
                  if (n === urls.length) { document.title = results.join('|'); return; }
                  var x = new XMLHttpRequest();
                  x.open('GET', urls[n]);
                  x.withCredentials = n !== 2;
                  x.onload = function() { results.push(x.getResponseHeader('set-cookie') || x.responseText); next(); };
                  x.onerror = function() { results.push('error'); next(); };
                  x.send();
                }
                next();
                </script>
                """)
        });
        var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            AllowTrustedCrossOriginRequests = true,
            ScriptOptions = new() { ScriptEngine = engine, OnScriptError = e => result.TrySetException(e.Exception) }
        });
        await browser.NavigateAsync(server.Root);
        browser.Context.Post(_ =>
        {
            void CheckTitle()
            {
                if (browser.Page?.Title is { Length: > 0 } title && title != "pending") result.TrySetResult(title);
            }
            browser.Page!.Changed += CheckTitle;
            CheckTitle();
        }, null);
        Assert.Equal("set|theme=dark|empty|cross|error", await result.Task.WaitAsync(TimeSpan.FromSeconds(8)));
    }
}
