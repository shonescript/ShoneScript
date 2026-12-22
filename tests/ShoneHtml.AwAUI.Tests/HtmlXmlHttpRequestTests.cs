using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ShoneHtml.AwAUI.Tests;

public sealed class HtmlXmlHttpRequestTests
{
    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public async Task TextPostExposesFilteredHeadersAndLoadsHttpErrors(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var browser = Trusted(engine, errors);
        using var server = Listen();
        var navigate = browser.NavigateAsync(new Uri($"http://{server.LocalEndpoint}/"));
        await Reply(server, "GET /", """
            <title></title><script type=module>
              const x = new XMLHttpRequest();
              if (x instanceof EventTarget && x instanceof XMLHttpRequest && x.readyState === XMLHttpRequest.UNSENT &&
                  x.getResponseHeader('x-answer') === null && x.getAllResponseHeaders() === '') document.title = 'I';
              x.onreadystatechange = function(e) {
                if (e.target === x && e.currentTarget === this) document.title += this.readyState;
                if (this.readyState === x.HEADERS_RECEIVED && this.status === 404 && this.responseText === '' &&
                    this.getResponseHeader('X-ANSWER') === '42') document.title += 'H';
              };
              x.onloadstart = () => document.title += 'S';
              x.addEventListener('progress', () => document.title += 'P');
              x.onload = () => {
                const headers = x.getAllResponseHeaders();
                if (x.statusText === 'Not Found' && x.response === 'reply' && x.responseText === 'reply' &&
                    x.responseURL === new URL('/echo', location.href).href && x.getResponseHeader('set-cookie') === null &&
                    headers.indexOf('x-answer: 42\r\n') >= 0 && headers.indexOf('set-cookie') < 0) document.title += 'L';
              };
              x.open('post', '/echo#fragment', true);
              x.responseType = 'text';
              x.setRequestHeader('X-Tag', 'one'); x.setRequestHeader('x-tag', 'two');
              x.setRequestHeader('Cookie', 'hidden');
              await new Promise(resolve => {
                x.onloadend = () => resolve();
                x.send('hello');
                try { x.send(); } catch (e) { document.title += 'D'; }
              });
              document.title += 'E';
            </script>
            """);
        var headers = await Reply(server, "POST /echo", "reply", "404 Not Found", "X-Answer: 42\r\nSet-Cookie: id=private\r\n", "hello");
        await navigate.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Empty(errors);
        Assert.Equal("I1SD2H3P4LE", browser.Page!.Title);
        Assert.Equal("one, two", headers["X-Tag"]);
        Assert.DoesNotContain("Cookie", headers.Keys);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public async Task AbortAndReuseDoNotLeakResponsesOrBypassCors(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var browser = Trusted(engine, errors);
        using var server = Listen();
        using var other = Listen();
        var navigate = browser.NavigateAsync(new Uri($"http://{server.LocalEndpoint}/"));
        await Reply(server, "GET /", $$"""
            <title></title><script type=module>
              const x = new XMLHttpRequest(), foreign = 'http://{{other.LocalEndpoint}}/';
              x.open('GET', '/', false);
              if (x.readyState === XMLHttpRequest.OPENED) document.title += 'S';
              try { x.open('GET', foreign, false); } catch (e) { if (e.name === 'SecurityError') document.title += 'C'; }
              try { x.open('TRACE', '/'); } catch (e) { document.title += 'T'; }
              try { x.open('GET', 'file:///blocked'); } catch (e) { document.title += 'F'; }
              x.onabort = () => document.title += 'A' + x.readyState;
              x.onload = () => document.title += 'L';
              x.onerror = () => {
                if (x.readyState === 4 && x.status === 0 && !x.responseText && !x.responseURL &&
                    !x.getAllResponseHeaders()) document.title += 'X';
              };
              x.open('GET', '/cancel');
              x.onreadystatechange = () => { if (x.readyState === 2) x.abort(); };
              await new Promise(resolve => { x.onloadend = () => resolve(); x.send(); });
              document.title += x.readyState;
              x.onreadystatechange = null;
              x.open('GET', foreign + 'preflight'); x.setRequestHeader('X-Blocked','1');
              await new Promise(resolve => { x.onloadend = () => resolve(); x.send(); document.title += 'P'; });
              x.open('GET', foreign + 'denied');
              await new Promise(resolve => { x.onloadend = () => resolve(); x.send(); });
              x.open('GET', foreign + 'allowed');
              await new Promise(resolve => { x.onloadend = () => resolve(); x.send('ignored'); });
              if (x.getResponseHeader('x-visible') === 'yes' && x.getResponseHeader('x-private') === null &&
                  x.getAllResponseHeaders().indexOf('private') < 0) document.title += x.responseText;
            </script>
            """);
        await Reply(server, "GET /cancel", "canceled");
        await Reply(other, "OPTIONS /preflight", "", "204 No Content");
        await Reply(other, "GET /denied", "secret");
        var headers = await Reply(other, "GET /allowed", "ok", extra: "Access-Control-Allow-Origin: *\r\nAccess-Control-Expose-Headers: X-Visible\r\nX-Visible: yes\r\nX-Private: no\r\n");
        await navigate.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Empty(errors);
        Assert.Equal("SCTFA40PXXLok", browser.Page!.Title);
        Assert.Equal($"http://{server.LocalEndpoint}", headers["Origin"]);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public async Task TrustedOptInAllowsCrossOriginFetchAndXhrButRespectsExplicitModes(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var browser = Trusted(engine, errors, allowCrossOrigin: true);
        using var server = Listen();
        using var other = Listen();
        var foreign = $"http://{other.LocalEndpoint}";
        var navigate = browser.NavigateAsync(new Uri($"http://{server.LocalEndpoint}/"));
        await Reply(server, "GET /", $$"""
            <title></title><script type=module>
              const foreign = '{{foreign}}';
              try { await fetch(foreign + '/blocked', {mode:'same-origin'}); } catch (e) { document.title += 'S'; }
              const response = await fetch('/redirect', { headers: { Authorization: 'private' } });
              if (response.redirected && response.type === 'cors' && response.headers.get('x-value') === '42' &&
                  !response.headers.has('set-cookie')) document.title += await response.text();
              const x = new XMLHttpRequest();
              x.open('POST', foreign + '/json');
              x.setRequestHeader('Content-Type', 'application/json');
              x.setRequestHeader('X-Test', 'yes');
              x.onload = () => document.title += x.responseText;
              await new Promise(resolve => { x.onloadend = () => resolve(); x.send('{}'); });
              const opaque = await fetch(foreign + '/opaque', {mode:'no-cors'});
              if (opaque.type === 'opaque' && opaque.status === 0) document.title += 'O';
            </script>
            """);
        await Reply(server, "GET /redirect", "", "302 Found", $"Location: {foreign}/data\r\n");
        var redirected = await Reply(other, "GET /data", "F", extra: "X-Value: 42\r\nSet-Cookie: test=private\r\n");
        var posted = await Reply(other, "POST /json", "X", body: "{}");
        await Reply(other, "GET /opaque", "hidden");
        await navigate.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Empty(errors);
        Assert.Equal("SFXO", browser.Page!.Title);
        Assert.False(redirected.ContainsKey("Authorization"));
        Assert.Equal("yes", posted["X-Test"]);
        Assert.Equal($"http://{server.LocalEndpoint}", posted["Origin"]);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public Task StandalonePageCannotSendAndAbortDiscardsQueuedFailure(JsEngineEnum engine) => Task.Run(() =>
    {
        // Pump the page on its owner thread without xUnit's synchronization context.
        var errors = new List<HtmlScriptError>();
        using var server = Listen();
        using var page = HtmlPage.Parse($$"""
            <title></title><script>
              const x = new XMLHttpRequest(), url = 'http://{{server.LocalEndpoint}}/';
              x.onabort = () => document.title += 'A';
              x.onerror = () => document.title += 'X';
              x.onloadend = () => document.title += 'E';
              x.open('GET', url); x.send(); x.abort(); x.abort();
              document.title += x.readyState;
              x.open('GET', url); x.send();
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Equal("AE0", page.Title);
        page.PumpFrame();
        Assert.Empty(errors);
        Assert.Equal("AE0XE", page.Title);
        Assert.False(server.Pending());
    });

    private static HtmlBrowser Trusted(JsEngineEnum engine, List<HtmlScriptError> errors, bool allowCrossOrigin = false) => new(new()
    {
        ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
        AllowTrustedCrossOriginRequests = allowCrossOrigin,
        ScriptOptions = new() { ScriptEngine = engine, OnScriptError = errors.Add }
    });

    private static TcpListener Listen()
    {
        var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        return server;
    }

    private static async Task<Dictionary<string, string>> Reply(TcpListener server, string request, string text,
        string status = "200 OK", string extra = "", string body = "")
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var client = await server.AcceptTcpClientAsync(timeout.Token);
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        Assert.StartsWith(request + " ", await reader.ReadLineAsync(timeout.Token));
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 } line)
        {
            var colon = line.IndexOf(':');
            headers[line[..colon]] = line[(colon + 1)..].Trim();
        }
        var chars = new char[int.Parse(headers.GetValueOrDefault("Content-Length", "0"))];
        if (chars.Length != 0) await reader.ReadBlockAsync(chars, timeout.Token);
        Assert.Equal(body, new string(chars));
        var response = $"HTTP/1.1 {status}\r\nContent-Type: text/html\r\nContent-Length: {text.Length}\r\nConnection: close\r\n{extra}\r\n{text}";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), timeout.Token);
        return headers;
    }
}
