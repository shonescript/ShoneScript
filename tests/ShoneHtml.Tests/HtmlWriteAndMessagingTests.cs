using AngleSharp.Dom;
using static ShoneHtml.Tests.BrowserHttpFixture;

namespace ShoneHtml.Tests;

public sealed class HtmlWriteAndMessagingTests
{
    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void WindowAliasesShareTheSameMessageHandler(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
            self.onmessage = function() { document.title += 'm'; };
            document.title = [self === window, globalThis === self, globalThis.onmessage === window.onmessage].join(':');
            window.dispatchEvent(new Event('message'));
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("true:true:truem", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public Task SchedulerChannelActivatesOnAssignmentAndDeliversOnPageQueue(JsEngineEnum engine) => Task.Run(() =>
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <main id="root"></main><script>
            var channel = new MessageChannel();
            channel.port1.onmessage = function(e) {
                if (this === channel.port1 && e.target === this && e.type === 'message') {
                    document.getElementById('root').textContent += e.data;
                    channel.port1.postMessage('reply');
                }
            };
            channel.port2.addEventListener('message', function(e) { document.title += e.data; channel.port2.close(); });
            channel.port2.start();
            channel.port2.postMessage('a');
            channel.port2.postMessage('b');
            document.title = 'scheduled';
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("scheduled", page.Title);
        Assert.Equal("", page.Document.GetElementById("root")!.TextContent);
        page.PumpTasks();
        Assert.Empty(errors);
        Assert.Equal("ab", page.Document.GetElementById("root")!.TextContent);
        Assert.Equal("scheduledreply", page.Title);
    });

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public Task WindowMessagesCheckTargetOriginAndSnapshotData(JsEngineEnum engine) => Task.Run(() =>
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
            var data = { value: 'before' };
            self.onmessage = function(e) { if (e.source === window) document.title += e.origin + ':' + e.data.value; };
            window.postMessage(data, 'https://other.invalid');
            globalThis.postMessage(data, '*');
            data.value = 'after';
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("", page.Title);
        page.PumpTasks();
        Assert.Empty(errors);
        Assert.Equal("null:before", page.Title);
    });

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public Task FiniteFiberStyleTraversalCompletesInMessagePortListener(JsEngineEnum engine) => Task.Run(() =>
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
            const channel = new MessageChannel();
            const root = { child: null, sibling: null, tag: 0, flags: 1 };
            let tail = root;
            for (let i = 0; i < 70; i++) {
                tail.child = { child: null, sibling: { child: null, sibling: null, tag: 5, flags: 0 }, tag: i % 2, flags: 1 };
                tail = tail.child;
            }
            let count = 0;
            function visitChildren(node, state) {
                if (node.flags & 1) for (node = node.child; node !== null;)
                    visit(node, state), node = node.sibling;
            }
            function visit(node, state) {
                var saved = state;
                switch (node.tag) {
                    case 1: visitChildren(node, state), count++; break;
                    case 5: count++; break;
                    default: visitChildren(node, state), count++;
                    case 6:
                        // Scope preparation also inspects the unexecuted arms of the switch.
                        if (saved) for (let i = 0; i < 1; i++) { if (i) { if (i > 1) { var unused; } } }
                }
            }
            channel.port1.onmessage = function runCommit() {
                visit(root, null);
                document.title = String(count);
            };
            channel.port2.postMessage(null);
            </script>
            """, new() { ScriptEngine = engine, CaptureShoneJsDepthDiagnostics = true, OnScriptError = errors.Add });
        page.PumpTasks();
        Assert.True(errors.Count == 0, string.Join("; ", errors.Select(error => error.Exception.Message)));
        Assert.Equal("141", page.Title);
    });

    [Fact]
    public Task DepthFailuresIdentifyWindowAndPortListenersAndDoNotPoisonLaterMessages() => Task.Run(() =>
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <title>start;</title><script>
            function descend() { return descend(); }
            const channel = new MessageChannel();
            window.addEventListener('message', function windowListener(e) {
                if (e.data === 'fail') { document.title += 'window;'; descend(); }
                Promise.resolve().then(() => { document.title += 'next window;'; });
            });
            channel.port1.onmessage = function portListener(e) {
                if (e.data === 'fail') { document.title += 'port;'; descend(); }
                Promise.resolve().then(() => { document.title += 'next port;'; });
                Promise.resolve().then(() => { document.title += 'FIFO;'; });
            };
            window.postMessage('fail', '*');
            channel.port2.postMessage('fail');
            window.postMessage('next', '*');
            channel.port2.postMessage('next');
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs, CaptureShoneJsDepthDiagnostics = true, OnScriptError = errors.Add });
        page.PumpTasks();
        Assert.Equal("start;window;port;next window;next port;FIFO;", page.Title);
        Assert.Collection(errors,
            error => Assert.Equal(HtmlScriptErrorKind.WindowMessageListener, error.Kind),
            error => Assert.Equal(HtmlScriptErrorKind.MessagePortListener, error.Kind));
        Assert.All(errors, error =>
        {
            Assert.True(error.IsBudgetExceeded);
            Assert.Null(Assert.IsType<ShoneJs.JsDepthDiagnostic>(ShoneJs.JsDepthDiagnostic.FromException(error.Exception)).Job);
        });
    });

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void WritesInsertAtTheParserCursorAndExecuteNestedClassicScripts(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <div id="root"><script id="outer">
            document.write('<b>', 'one', '</b>');
            document.write('<script id="inner">document.title = document.currentScript.id;document.write("<i>two</i>");<\/script>');
            document.writeln('<u>', 3, '</u>');
            document.title += ':' + document.currentScript.id;
            </script><span>end</span></div>
            <script>document.title += ':' + document.querySelector('u').textContent;</script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("inner:outer:3", page.Title);
        var root = page.Document.GetElementById("root")!;
        Assert.Equal("script,b,script,i,u,span", string.Join(',', root.Children.Select(child => child.LocalName)));
        Assert.Equal("\n", root.QuerySelector("u")!.NextSibling!.TextContent);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public async Task WrittenExternalScriptBlocksFollowingScriptsAndPreservesDeferOrder(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        await using var server = new BrowserHttpFixture(request => request.Target switch
        {
            "/" => Response.Text("""
                <script>
                document.title = 'a';
                document.write('<script src="/b.js"><\/script>');
                document.write('<script>document.title += "d";<\/script><script defer src="/f.js"><\/script>');
                </script><script>document.title += 'e';</script><script defer src="/g.js"></script>
                """),
            "/b.js" => Response.Text("""document.title += 'b'; document.write('<script>document.title += "c";</script>');""", "text/javascript"),
            "/f.js" => Response.Text("document.title += 'f';", "text/javascript"),
            _ => Response.Text("document.title += 'g';", "text/javascript")
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = engine, OnScriptError = errors.Add }
        });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(errors);
        Assert.Equal("abcdefg", browser.Page!.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs, 0)]
    [InlineData(JsEngineEnum.ClearScriptV8, 0)]
    [InlineData(JsEngineEnum.ShoneJs, 1)]
    [InlineData(JsEngineEnum.ClearScriptV8, 1)]
    public async Task WrittenScriptsObserveResourceBudgetsAndResumeAfterFailure(JsEngineEnum engine, int requests)
    {
        var errors = new List<HtmlScriptError>();
        var downloaded = 0;
        await using var server = new BrowserHttpFixture(request =>
        {
            if (request.Target == "/") return Response.Text("""
                <script>document.write('<script src="/blocked.js"><\/script>');</script>
                <script>document.title += 'end';</script>
                """);
            Interlocked.Increment(ref downloaded);
            return Response.Text("document.title = 'blocked';", "text/javascript");
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = engine, OnScriptError = errors.Add },
            MaximumPageResources = requests,
            MaximumPageResourceBytes = 8
        });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(requests, downloaded);
        Assert.Contains("limit", Assert.Single(errors).Exception.Message);
        Assert.Equal("end", browser.Page!.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void HeadWritesPrecedeBodyContentInOrderAndIgnoreInertScripts(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <head><script>document.write('<b>A</b>');</script>
            <script>document.write('<b>B</b>');document.write('<script type="application/json">invalid script<\/script>');</script></head>
            <body><b>C</b></body>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("ABC", string.Concat(page.Document.Body!.QuerySelectorAll("b").Select(b => b.TextContent)));
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void WrittenScriptsShareTheDocumentScriptCount(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
            var count = 0, markup = '';
            for (var i = 0; i < 256; i++) markup += '<script>count++;<\/script>';
            document.write(markup);
            </script>
            <script>document.title = String(count);</script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Contains("script limit", Assert.Single(errors).Exception.Message);
        Assert.Equal("254", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void RecursiveWritesAreBoundedWithoutSkippingLaterScripts(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>function again() { document.write('<script>again();<\/script>'); } again();</script>
            <script>document.title = 'end';</script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Contains("limit", Assert.Single(errors).Exception.Message);
        Assert.Equal("end", page.Title);
    }
}
