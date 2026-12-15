using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ShoneHtml.AwAUI.Tests;

public sealed class HtmlV8ModuleTests
{
    [Fact]
    public async Task ExternalScriptsAndInlineModulesShareTheV8ContextAndDependencyCache()
    {
        var errors = new List<HtmlScriptError>();
        using var browser = TrustedV8(errors);
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var navigation = browser.NavigateAsync(new Uri($"http://{server.LocalEndpoint}/"));
        await Respond("/", "text/html", """
            <title></title>
            <script src='/classic.js'></script>
            <script type=module src='/lib/main.js'></script>
            <script type=module>
              import { value } from './lib/dep.js';
              note(value);
            </script>
            """);
        await Respond("/classic.js", "text/javascript", """
            const note = x => document.title += x;
            if (typeof Error.captureStackTrace === 'function') note('C');
            window.addEventListener('load', () => note('L'));
            """);
        await Respond("/lib/main.js", "application/javascript", """
            import { value } from './dep.js';
            await new Promise(resolve => setTimeout(resolve, 1));
            note(value + 'M');
            """);
        await Respond("/lib/dep.js", "text/javascript", """
            if (import.meta.url.endsWith('/lib/dep.js')) note('D');
            export const value = 'V';
            """);
        server.Stop();
        await navigation.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Empty(errors);
        Assert.Equal("CDVMVL", browser.Page!.Title);

        async Task Respond(string path, string type, string body)
        {
            using var client = await server.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(8));
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            Assert.StartsWith($"GET {path} ", await reader.ReadLineAsync());
            while (await reader.ReadLineAsync() is { Length: > 0 }) { }
            var response = $"HTTP/1.1 200 OK\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response));
        }
    }

    [Fact]
    public async Task ModuleErrorsDoNotStallLaterScriptsOrLoad()
    {
        var errors = new List<HtmlScriptError>();
        using var browser = TrustedV8(errors);
        await browser.LoadHtmlAsync("""
            <title></title>
            <script>window.addEventListener('load', () => document.title += 'L');</script>
            <script type=module>import 'file:///denied.js';</script>
            <script type=module>import 'bare';</script>
            <script type=module>export const broken = ;</script>
            <script type=module>await Promise.reject('failed');</script>
            <script type=module>document.title += 'M';</script>
            """).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(4, errors.Count);
        Assert.All(errors.Take(2), error => Assert.IsType<HttpRequestException>(error.Exception));
        Assert.Equal("ML", browser.Page!.Title);
    }

    private static HtmlBrowser TrustedV8(List<HtmlScriptError> errors) => new(new()
    {
        ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
        ScriptOptions = new() { ScriptEngine = JsEngineEnum.ClearScriptV8, OnScriptError = errors.Add }
    });
}
