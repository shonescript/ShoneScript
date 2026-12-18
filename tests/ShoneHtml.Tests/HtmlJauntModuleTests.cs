using System.Collections.Concurrent;
using static ShoneHtml.Tests.BrowserHttpFixture;

namespace ShoneHtml.Tests;

public sealed class HtmlJauntModuleTests
{
    [Fact]
    public void JauntDispatchesLegacyPageInteractiveEventAfterWindowLoad()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <title></title><script>
              window.sj_evt = {fire(name) { if (name === 'onP1') document.title = 'interactive'; }};
            </script>
            """, new() { ScriptEngine = JsEngineEnum.Jaunt, OnScriptError = errors.Add });

        Assert.Empty(errors);
        Assert.Equal("interactive", page.Title);
    }

    [Fact]
    public async Task InlineAndExternalModulesShareLiveBindingsAcrossRedirectsAndReExports()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        var requests = new ConcurrentQueue<string>();
        await using var server = new BrowserHttpFixture(request =>
        {
            requests.Enqueue(request.Target);
            return request.Target switch
            {
                "/" => Response.Text("""
                    <title></title>
                    <script>
                      const note = value => document.title += value;
                      window.addEventListener('load', () => note('L'));
                    </script>
                    <script type=module src='/app.js'></script>
                    <script type=module>
                      import { value } from './lib/state.js';
                      note(value);
                    </script>
                    """),
                "/app.js" => Response.Redirect("/lib/main.js"),
                "/lib/main.js" => Response.Text("""
                    import { value, increment } from './exports.js';
                    note(value);
                    increment();
                    """, "application/javascript"),
                "/lib/exports.js" => Response.Text("export * from './state.js';", "text/javascript"),
                "/lib/state.js" => Response.Text("""
                    if (import.meta.url.endsWith('/lib/state.js')) note('S');
                    export let value = 1;
                    export function increment() { value++; }
                    """, "text/javascript"),
                _ => new("text/plain", [], "404 Not Found")
            };
        });
        using var browser = TrustedJaunt(errors);
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Empty(errors);
        Assert.Equal("S12L", browser.Page!.Title);
        Assert.Single(requests, path => path == "/lib/state.js");
    }

    [Fact]
    public async Task ClassicExternalScriptCanDynamicallyImportRelativeModuleGraph()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        var requests = new ConcurrentQueue<string>();
        await using var server = new BrowserHttpFixture(request =>
        {
            requests.Enqueue(request.Target);
            return request.Target switch
            {
                "/" => Response.Text("<title></title><script src='/scripts/entry.js'></script>"),
                "/scripts/entry.js" => Response.Text("document.title = 'started'; import('./chunk.js').then(module => document.title = module.message, error => document.title = 'rejected:' + error);", "text/javascript"),
                "/scripts/chunk.js" => Response.Text("export { message } from './dependency.js'; await Promise.resolve();", "application/javascript"),
                "/scripts/dependency.js" => Response.Text("export const message = 'loaded';", "text/javascript"),
                _ => new("text/plain", [], "404 Not Found")
            };
        });
        using var browser = TrustedJaunt(errors);
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        await browser.RunAsync(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while (browser.Page!.Title == "started" && !timeout.IsCancellationRequested)
            {
                browser.Page.PumpTasks();
                await Task.Delay(10);
            }
        });

        Assert.True(browser.Page!.Title == "loaded", $"title='{browser.Page.Title}', requests={string.Join(',', requests)}, errors={string.Join(" | ", errors.Select(error => error.Exception.Message))}");
        Assert.Empty(errors);
        Assert.Contains(requests, path => path == "/scripts/chunk.js");
        Assert.Contains(requests, path => path == "/scripts/dependency.js");
    }

    [Fact]
    public async Task JauntDynamicImportResolvesBareSpecifiersThroughImportMap()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        var requests = new ConcurrentQueue<string>();
        await using var server = new BrowserHttpFixture(request =>
        {
            requests.Enqueue(request.Target);
            return request.Target switch
            {
                "/" => Response.Text("<title></title><script type='importmap'>{\"imports\":{\"app/chunk\":\"./scripts/chunk.js\"}}</script><script src='/scripts/entry.js'></script>"),
                "/scripts/entry.js" => Response.Text("import('app/chunk').then(module => document.title = module.message);", "text/javascript"),
                "/scripts/chunk.js" => Response.Text("export { message } from './dependency.js';", "application/javascript"),
                "/scripts/dependency.js" => Response.Text("export const message = 'mapped';", "text/javascript"),
                _ => new("text/plain", [], "404 Not Found")
            };
        });
        using var browser = TrustedJaunt(errors);
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        await browser.RunAsync(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while (browser.Page!.Title.Length == 0 && !timeout.IsCancellationRequested)
            {
                browser.Page.PumpTasks();
                await Task.Delay(10);
            }
        });

        Assert.Empty(errors);
        Assert.Equal("mapped", browser.Page!.Title);
        Assert.Contains(requests, path => path == "/scripts/chunk.js");
        Assert.Contains(requests, path => path == "/scripts/dependency.js");
    }

    [Fact]
    public async Task FailedModulesDoNotBlockLaterScriptsOrAllowUncheckedDownloads()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        var requests = new ConcurrentQueue<string>();
        await using var server = new BrowserHttpFixture(request =>
        {
            requests.Enqueue(request.Target);
            return request.Target switch
            {
                "/" => Response.Text("""
                    <title></title>
                    <script>window.addEventListener('load', () => document.title += 'L');</script>
                    <script type=module>import 'file:///denied.js';</script>
                    <script type=module>import 'bare';</script>
                    <script type=module>import './wrong-type.js';</script>
                    <script type=module>export const broken = ;</script>
                    <script type=module>import { missing } from './empty.js';</script>
                    <script type=module>throw new Error('failed');</script>
                    <script type=module>document.title += 'X'; await new Promise(() => {});</script>
                    <script type=module>import('./unchecked.js').catch(() => document.title += 'M');</script>
                    """),
                "/wrong-type.js" => Response.Text("document.title += 'X';", "text/plain"),
                "/empty.js" => Response.Text("export {};", "text/javascript"),
                _ => new("text/plain", [], "404 Not Found")
            };
        });
        using var browser = TrustedJaunt(errors);
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(7, errors.Count);
        Assert.All(errors.Take(3), error => Assert.IsType<HttpRequestException>(error.Exception));
        Assert.DoesNotContain("/unchecked.js", requests);
        Assert.Equal("XML", browser.Page!.Title);
    }

    private static HtmlBrowser TrustedJaunt(ConcurrentQueue<HtmlScriptError> errors) => new(new()
    {
        ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
        ScriptOptions = new() { ScriptEngine = JsEngineEnum.Jaunt, OnScriptError = errors.Enqueue }
    });
}
