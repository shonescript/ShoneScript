using static ShoneHtml.Tests.BrowserHttpFixture;

namespace ShoneHtml.Tests;

public sealed class HtmlLightweightTests
{
    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public Task GeometryChangesAreQueuedFilteredAndDisconnected(JsEngineEnum engine) => Task.Run(() =>
    {
        double y = 110, width = 20;
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <div id=t></div><button id=end></button><script>
            var t = document.getElementById('t');
            var io = new IntersectionObserver(function(records, observer) {
                var e = records[0];
                if (e.target === t && observer === io) t.setAttribute('seen', (t.getAttribute('seen') || '') + (e.isIntersecting ? e.intersectionRatio : '-') + ';');
            }, {threshold:[0,0.5,1]});
            var ro = new ResizeObserver(function(records) {
                t.setAttribute('size', (t.getAttribute('size') || '') + records[0].contentRect.width + ';');
            });
            io.observe(t); ro.observe(t);
            document.getElementById('end').addEventListener('click',function(){io.disconnect(); ro.unobserve(t);});
            </script>
            """, new() { ScriptEngine = engine, GetLayoutMetrics = () => new(100,100), GetBoundingClientRect = _ => new(0,y,width,20), OnScriptError = errors.Add });
        var target = page.Document.GetElementById("t")!;
        page.PumpFrame();
        Assert.Empty(errors);
        Assert.Equal("-;", target.GetAttribute("seen"));
        foreach (var top in new[] { 95, 94, 90, 80, 101 }) { y = top; page.PumpFrame(); }
        width = 30;
        page.PumpFrame();
        page.ClickElement(page.Document.GetElementById("end")!);
        width = 35; y = 0;
        page.PumpFrame();
        Assert.Empty(errors);
        Assert.Equal("-;0.25;0.5;1;-;", target.GetAttribute("seen"));
        Assert.Equal("20;30;", target.GetAttribute("size"));
    });

    [Fact]
    public async Task TrustedV8ImportsModuleGraphAndExecutesInsertedScriptsOnce()
    {
        await using var server = new BrowserHttpFixture(req => req.Target switch
        {
            "/module.js" => Response.Text("export {message} from './dependency.js'", "text/javascript"),
            "/dependency.js" => Response.Text("export const message='imported'", "text/javascript"),
            "/extra.js" => Response.Text("document.body.setAttribute('count', (document.body.getAttribute('count')||'')+'x')", "text/javascript"),
            _ => Response.Text("""
                <body><script type=text/rms>
                const s=document.createElement('script'); s.src='/extra.js';
                document.body.appendChild(s); document.head.appendChild(s);
                import('./module.js').then(m=>document.title=m.message).catch(e=>document.title=String(e));
                </script>
                """)
        });
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.ClearScriptV8 } });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("x", browser.Page!.Document.Body!.GetAttribute("count"));
        Assert.Equal("imported", browser.Page.Title);
    }

    [Fact]
    public async Task TrustedShoneImportsGraphsRelativeToScriptAndRejectsInvalidResources()
    {
        await using var server = new BrowserHttpFixture(req => req.Target switch
        {
            "/scripts/entry.js" => Response.Text("globalThis.loadChunk = () => import('./chunk.js');", "text/javascript"),
            "/scripts/chunk.js" => Response.Text("globalThis.runs++; export {message} from './dep.js';", "text/javascript"),
            "/scripts/dep.js" => Response.Text("export const message = 'imported'", "text/javascript"),
            "/bad.js" => Response.Text("not javascript", "text/plain"),
            _ => Response.Text("""
                <body><script src="/scripts/entry.js"></script>
                <script type="module">
                    globalThis.runs = 0;
                    const a = await loadChunk();
                    const b = await import('./scripts/chunk.js');
                    try { await import('./bad.js'); }
                    catch (e) { document.title = [a.message, a === b, runs, e instanceof TypeError].join(':'); }
                </script>
                """)
        });
        List<HtmlScriptError> errors = [];
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.ShoneJs, OnScriptError = errors.Add } });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(errors);
        Assert.Equal("imported:true:1:true", browser.Page!.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public async Task TrustedBlobModuleUrlsResolveAsLocalModuleResources(JsEngineEnum engine)
    {
        await using var server = new BrowserHttpFixture(_ => Response.Text("""
            <body><script>
            (async () => {
                const dependency = new Blob(["export const value = 42"], {type:'text/javascript'});
                const dependencyUrl = URL.createObjectURL(dependency);
                const entry = new Blob([`import {value} from '${dependencyUrl}'; export const answer = value + 1;`], {type:'text/javascript'});
                const entryUrl = URL.createObjectURL(entry);
                try { const module = await import(entryUrl); document.title = String(module.answer); }
                catch (error) { document.title = error.message; }
            })();
            </script>
            """));
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = engine }
        });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(10));
        await browser.RunAsync(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (browser.Page!.Title.Length == 0 && !timeout.IsCancellationRequested)
            {
                browser.Page.PumpTasks();
                await Task.Delay(10);
            }
            Assert.Equal("43", browser.Page.Title);
        });
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void DomCollectionsAreIterableAndLegacyEventIsScoped(JsEngineEnum engine)
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <body><div id="x" class="a b"></div><script>
            const x = document.getElementById('x');
            const y = document.createElement('div');
            x.insertAdjacentElement('afterend', y);
            let during;
            x.addEventListener('click', e => { during = window.event === e; });
            x.dispatchEvent(new Event('click'));
            document.title = [[...x.classList].join(''), [...document.querySelectorAll('div')][1] === y,
                [...document.body.children][0] === x, during, window.event === undefined, navigator.javaEnabled()].join(':');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("ab:true:true:true:true:false", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public async Task TrustedBlobObjectUrlsCanLoadAndAreRevokedPerDocument(JsEngineEnum engine)
    {
        await using var server = new BrowserHttpFixture(_ => Response.Text("""
            <body><script>
            const blob = new Blob(["globalThis.blobRuns = (globalThis.blobRuns || 0) + 1"], {type:'text/javascript'});
            const url = URL.createObjectURL(blob);
            const script = document.createElement('script');
            script.src = url;
            script.onload = () => {
                URL.revokeObjectURL(url);
                const second = document.createElement('script');
                second.src = url;
                second.onerror = () => document.title = [blob.type, blob.size, blobRuns].join(':');
                document.body.appendChild(second);
            };
            document.body.appendChild(script);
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
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (browser.Page!.Title.Length == 0 && !timeout.IsCancellationRequested)
            {
                browser.Page.PumpTasks();
                await Task.Delay(10);
            }
            Assert.Equal("text/javascript:52:1", browser.Page.Title);
            Assert.Single(errors);
            Assert.Contains("Unknown or revoked script object URL", errors[0].Exception.Message);
        });
    }

    [Fact]
    public async Task RmsUsesClassicScriptOrderAndLoadErrorEvents()
    {
        await using var server = new BrowserHttpFixture(req => req.Target switch
        {
            "/ok" => Response.Text("document.title += 'B'", "text/javascript"),
            "/bad" => new Response("text/javascript", [], "404 Not Found"),
            _ => Response.Text("""
                <title></title><script type=' Text/RMS '>document.title = 'A';
                document.getElementById('ok').onload = function(){document.title += 'L'};
                document.getElementById('bad').onerror = function(){document.title += 'E'};</script>
                <script id=ok type=text/rms src=/ok></script><script type=text/rms>document.title += 'C'</script>
                <script id=bad type=text/rms src=/bad></script><script type=text/rms nomodule>document.title += 'X'</script>
                <script type=application/json>document.title += 'Y'</script>
                """)
        });
        List<HtmlScriptError> errors = [];
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess, ScriptOptions = new() { ScriptEngine = JsEngineEnum.ShoneJs, OnScriptError = errors.Add } });
        await browser.NavigateAsync(server.Root);
        Assert.Equal("ABLCE", browser.Page!.Title);
        Assert.Contains("404", Assert.Single(errors).Exception.Message);
    }

    [Fact]
    public void OnlyUncancelledNonCompositionEnterCommitsAndActivatesDefaultButton()
    {
        using var page = HtmlPage.Parse("""
            <form><input id=q type=search required><button id=go>Go</button></form>
            <script>
            var q = document.getElementById('q');
            q.onkeydown = function(e){if(e.shiftKey)e.preventDefault()};
            q.onchange = function(){document.title += 'C'};
            document.getElementById('go').onclick = function(){document.title += 'B'};
            document.querySelector('form').onsubmit = function(e){document.title += 'S';e.preventDefault()};
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs });
        var q = page.Document.GetElementById("q")!;
        page.FocusElement(q);
        page.SetElementValue(q, "hello");
        Assert.False(page.DispatchKeyboardEvent("keydown", "Enter", shiftKey: true));
        page.DispatchKeyboardEvent("keydown", "Enter", isComposing: true);
        Assert.Empty(page.Title);
        page.DispatchKeyboardEvent("keydown", "Enter");
        page.FocusElement(null);
        Assert.Equal("CBS", page.Title);
    }
}
