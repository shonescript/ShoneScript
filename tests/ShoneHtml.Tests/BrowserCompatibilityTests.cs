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
