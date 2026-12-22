using System.Collections.Concurrent;
using ShoneHtml.Layout;
using Response = ShoneHtml.Tests.BrowserHttpFixture.Response;

namespace ShoneHtml.Tests;

public sealed class HtmlDynamicStylesheetTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Response Css(string css) => Response.Text(css, "text/css; charset=utf-8");

    [Fact]
    public async Task BackgroundUrlsUseTheWinningStylesheetsFinalAddressAndKeepSpriteOffsets()
    {
        const string css = "@media screen { div { height:18px; background:url('../images/arrows.png'); background-position-y:-18px } }";
        await using var server = new BrowserHttpFixture(request => request.Target switch
        {
            "/" => Response.Text("""
                <base href='/docs/'><link rel='stylesheet' href='theme.css'>
                <style>#prev { background-position-x:-15px; background-color:white }</style>
                <div id='prev'></div><div id='own' style='background:url(own.png)'></div>
                """),
            "/docs/theme.css" => Response.Redirect("/assets/style/base.css"),
            "/assets/style/base.css" => Css(css),
            _ => new Response("text/plain", [], "404 Not Found")
        });
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess });
        await browser.NavigateAsync(server.Root).WaitAsync(Timeout);
        await browser.RunAsync(() =>
        {
            var page = browser.Page!;
            var layout = new HtmlLayout().Get(page.Document, page.Version, 320, static (_, _) => new Size(8, 16),
                externalStyleSheet: page.GetExternalStyle);
            var prev = Assert.Single(layout.Items, i => i.Element.Id == "prev").Backdrop!;
            Assert.Equal("/assets/images/arrows.png", page.ResolveBackgroundAddress(prev.Sheet, "../images/arrows.png")?.AbsolutePath);
            Assert.Equal(("-15px", "-18px"), (prev.PositionX, prev.PositionY));
            var own = Assert.Single(layout.Items, i => i.Element.Id == "own").Backdrop!;
            Assert.Equal("/docs/own.png", page.ResolveBackgroundAddress(own.Sheet, "own.png")?.AbsolutePath);
            Assert.Null(own.PositionY);
            Assert.Equal(css, page.GetStylesheets()[0].CssText);
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(2, 1024, 2, 2)]
    [InlineData(1, 1024, 2, 1)]
    [InlineData(2, 40, 2, 1)]
    [InlineData(2, 1024, 1, 1)]
    public async Task ImageCountBytesAndPixelsAreIndependent(int requests, int bytes, int pixels, int decoded)
    {
        var image = Convert.FromBase64String(HtmlRasterTests.Webp);
        await using var server = new BrowserHttpFixture(request => request.Target == "/"
            ? Response.Text("<img src='/a'><img src='/b'>") : new Response("image/webp", image));
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            MaximumPageResources = requests, MaximumPageResourceBytes = bytes, MaximumPageImagePixels = pixels
        });
        await browser.NavigateAsync(server.Root);
        var page = Assert.IsType<HtmlPage>(browser.Page);
        Assert.Equal(System.Net.HttpStatusCode.OK, page.DocumentResponseStatus);
        Assert.Equal(decoded, page.Document.QuerySelectorAll("img").Count(img => page.GetImageSnapshot(img) is not null));
        Assert.Equal(2 - decoded, page.ResourceFailures.Count);
        Assert.All(page.ResourceFailures, failure => Assert.Equal(HtmlResourceFailureCategory.Budget, failure.Category));
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public async Task LateStylesLoadInDomOrderAndDoNotBlockDomContentLoaded(JsEngineEnum engine)
    {
        var slow = Signal();
        var fast = Signal();
        var dcl = Signal();
        var fastEvent = Signal();
        var requests = new ConcurrentDictionary<string, int>();
        var errors = new ConcurrentQueue<HtmlScriptError>();
        await using var server = new BrowserHttpFixture(async (request, token) =>
        {
            requests.AddOrUpdate(request.Target, 1, (_, count) => count + 1);
            switch (request.Target)
            {
                case "/": return Response.Text("""
                    <title></title><link id=base rel=stylesheet href=/base.css>
                    <link id=slow rel=preload href=/slow.css><p id=card>News</p>
                    <script>
                      const card = document.getElementById('card');
                      const slow = document.getElementById('slow');
                      const note = value => document.title += value + ';';
                      const width = () => getComputedStyle(card).width;
                      const fragment = document.createDocumentFragment();
                      const fast = document.createElement('link');
                      fast.href = '/fast.css'; fast.rel = 'stylesheet';
                      fast.onload = event => { note('fast:' + width() + ':' + event.bubbles); console.log('fast'); };
                      slow.addEventListener('load', () => note('slow:' + width()));
                      document.addEventListener('DOMContentLoaded', () => note('dcl:' + getComputedStyle(card).display));
                      window.addEventListener('load', () => {
                        note('window:' + document.readyState + ':' + width());
                        fast.media = 'print'; note(fast.media + ':' + width());
                        fast.media = 'all'; note(width());
                        document.head.appendChild(slow); note('move:' + width());
                        slow.disabled = true; note('disabled:' + width());
                      });
                      slow.relList.add('STYLEsheet');
                      fragment.appendChild(fast); document.head.appendChild(fragment);
                    </script>
                    """);
                case "/base.css": return Css("#card { width: 10px; display: none }");
                case "/slow.css":
                    await slow.Task.WaitAsync(token);
                    return Css("#card { width: 51px; display: block }");
                case "/fast.css":
                    await fast.Task.WaitAsync(token);
                    return Css("#card { width: 92px; display: block }");
                default: throw new InvalidOperationException(request.Target);
            }
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = engine, OnDomContentLoaded = () => dcl.TrySetResult(),
                OnConsoleOutput = (_, text) => { if (text == "fast") fastEvent.TrySetResult(); }, OnScriptError = errors.Enqueue }
        });
        var navigation = browser.NavigateAsync(server.Root);
        await dcl.Task.WaitAsync(Timeout);
        Assert.False(navigation.IsCompleted);
        fast.TrySetResult();
        await fastEvent.Task.WaitAsync(Timeout);
        Assert.False(navigation.IsCompleted);
        slow.TrySetResult();
        await navigation.WaitAsync(Timeout);
        Assert.Empty(errors);
        Assert.Equal("dcl:none;fast:92px:false;slow:92px;window:complete:92px;print:51px;92px;move:51px;disabled:92px;", browser.Page!.Title);
        Assert.Equal(1, requests["/base.css"]);
        Assert.Equal(1, requests["/slow.css"]);
        Assert.Equal(1, requests["/fast.css"]);
        Assert.Equal(new[] { "/base.css", "/fast.css" }, browser.Page.GetStylesheets().Select(sheet => sheet.Href));
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public async Task ReplacesHrefSynchronouslyAndReusesInitialTransferWithoutReusingElementEvents(JsEngineEnum engine)
    {
        var requests = new ConcurrentDictionary<string, int>();
        var reused = Signal();
        var errors = new ConcurrentQueue<HtmlScriptError>();
        await using var server = new BrowserHttpFixture(async (request, token) =>
        {
            requests.AddOrUpdate(request.Target, 1, (_, count) => count + 1);
            if (request.Target == "/new.css") await reused.Task.WaitAsync(token);
            return request.Target switch
            {
                "/" => Response.Text("""
                    <title></title><style>#card { width: 5px }</style><link id=change rel=stylesheet href=/initial.css>
                    <p id=card>News</p><div id=holder></div>
                    <script>
                      const card = document.getElementById('card');
                      const link = document.getElementById('change');
                      const holder = document.getElementById('holder');
                      const width = () => getComputedStyle(card).width;
                      document.title += width() + ';';
                      link.addEventListener('load', () => document.title += 'changed:' + width() + ';');
                      link.href = '/new.css';
                      document.title += width() + ';';
                      holder.innerHTML = '<link id=second rel="stylesheet" href="/initial.css#other">';
                      const second = document.getElementById('second');
                      second.onload = () => {
                        document.title += 'reused:' + width() + ';';
                        holder.textContent = '';
                        console.log('reused');
                      };
                      window.addEventListener('load', () => document.title += 'window:' + width());
                    </script>
                    """),
                "/initial.css" => Css("#card { width: 25px }"),
                "/new.css" => Css("#card { width: 85px }"),
                _ => throw new InvalidOperationException(request.Target)
            };
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = engine, OnScriptError = errors.Enqueue,
                OnConsoleOutput = (_, text) => { if (text == "reused") reused.TrySetResult(); } }
        });
        await browser.NavigateAsync(server.Root).WaitAsync(Timeout);
        Assert.Empty(errors);
        Assert.StartsWith("25px;5px;reused:25px;", browser.Page!.Title);
        Assert.EndsWith("changed:85px;window:85px", browser.Page.Title);
        Assert.Equal(1, requests["/initial.css"]);
        Assert.Equal(1, requests["/new.css"]);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public async Task PromiseFeedReplacesSkeletonAndProducesLaidOutCards(JsEngineEnum engine)
    {
        var loaded = Signal();
        var errors = new ConcurrentQueue<HtmlScriptError>();
        await using var server = new BrowserHttpFixture(request => request.Target switch
        {
            "/" => Response.Text("""
                <style>.below_sbox { display:none }</style>
                <link id=feed-css rel=preload href=/feed.css>
                <section class=below_sbox><div id=skeleton-loader>Loading</div></section>
                <script>
                  class FeedUrl {
                    encodeURIComponent(value) { return value != null && encodeURIComponent(value) || ''; }
                  }
                  const area = document.querySelector('.below_sbox');
                  const link = document.getElementById('feed-css');
                  link.onload = () => console.log(getComputedStyle(area).display);
                  const render = (strings, markup) => {
                    if (!Array.isArray(strings.raw)) throw new TypeError('Expected raw template fragments');
                    return strings[0] + markup + strings[1];
                  };
                  Promise.resolve().then(() => fetch('/feed?key=' + new FeedUrl().encodeURIComponent('today news')))
                    .then(response => response.text()).then(markup => {
                      area.innerHTML = render`<div>${markup}</div>`;
                      link.relList.replace('preload', 'stylesheet');
                    });
                </script>
                """),
            "/feed?key=today%20news" => Response.Text("<article class=loaded id=card>Headline</article>"),
            "/feed.css" => Css(".below_sbox { display:block } .loaded { width:180px; height:24px }"),
            _ => new Response("text/plain", [], "404 Not Found")
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = engine, OnScriptError = errors.Enqueue,
                OnConsoleOutput = (_, text) => { if (text == "block") loaded.TrySetResult(); } }
        });
        await browser.NavigateAsync(server.Root).WaitAsync(Timeout);
        await loaded.Task.WaitAsync(Timeout);
        await browser.RunAsync(() =>
        {
            var page = browser.Page!;
            Assert.Null(page.Document.GetElementById("skeleton-loader"));
            var layout = new HtmlLayout().Get(page.Document, page.Version, 320, static (text, _) => new Size(text.Length * 8, 16),
                externalStyleSheet: page.GetExternalStyle);
            var card = Assert.Single(layout.Items, item => item.Element.Id == "card" && item.Text is null);
            Assert.Equal((180d, 24d), (card.Bounds.Width, card.Bounds.Height));
            return Task.CompletedTask;
        });
        Assert.Empty(errors);
    }

    [Fact]
    public async Task StaleResponsesDoNotNotifyOrBlockLoadButStillChargePageBytes()
    {
        var oldStarted = Signal();
        var old = Signal();
        var byteResult = Signal();
        await using var server = new BrowserHttpFixture(async (request, token) =>
        {
            switch (request.Target)
            {
                case "/": return Response.Text("""
                    <title></title><link id=old rel=preload href=/old.css><button id=change></button><button id=add></button>
                    <script>
                      const old = document.getElementById('old');
                      old.rel = 'stylesheet';
                      old.onload = old.onerror = () => document.title += 'stale;';
                      document.getElementById('change').onclick = () => old.remove();
                      document.getElementById('add').onclick = () => {
                        const link = document.createElement('link');
                        link.rel = 'stylesheet'; link.href = '/after.css';
                        link.onload = () => { document.title += 'unexpected;'; console.log('settled'); };
                        link.onerror = () => { document.title += 'budget;'; console.log('settled'); };
                        document.head.appendChild(link);
                      };
                      window.onload = () => document.title += 'window;';
                    </script>
                    """);
                case "/old.css":
                    oldStarted.TrySetResult();
                    await old.Task.WaitAsync(token);
                    return Css(new string(' ', 80));
                case "/after.css": return Css(new string(' ', 80));
                default: throw new InvalidOperationException(request.Target);
            }
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess, MaximumPageResourceBytes = 100,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.ShoneJs,
                OnConsoleOutput = (_, text) => { if (text == "settled") byteResult.TrySetResult(); } }
        });
        var navigation = browser.NavigateAsync(server.Root);
        await oldStarted.Task.WaitAsync(Timeout);
        Assert.False(navigation.IsCompleted);
        await Click(browser, "change");
        await navigation.WaitAsync(Timeout);
        Assert.Equal("window;", browser.Page!.Title);
        old.TrySetResult();
        // Observe actual transfer/charge completion before starting the competing request.
        using var deadline = new CancellationTokenSource(Timeout);
        var page = browser.Page!;
        Task<HtmlPage.StylesheetResult>? transfer = null;
        await browser.RunAsync(() =>
        {
            transfer = page.FetchStylesheet(server.Address("/old.css").AbsoluteUri, browser.Options);
            return Task.CompletedTask;
        });
        Assert.Null((await transfer!.WaitAsync(deadline.Token)).Failure);
        await Click(browser, "add");
        await byteResult.Task.WaitAsync(deadline.Token);
        Assert.Equal("window;budget;", page.Title);
        Assert.Equal(HtmlResourceFailureCategory.Budget, Assert.Single(page.ResourceFailures).Category);
    }

    [Fact]
    public async Task EmptyCssSucceedsButCountLimitAppliesToCacheHitsAndFailuresSettle()
    {
        var calls = new ConcurrentDictionary<string, int>();
        await using var server = new BrowserHttpFixture(request =>
        {
            calls.AddOrUpdate(request.Target, 1, (_, count) => count + 1);
            return request.Target switch
            {
                "/" => Response.Text("""
                    <title></title><script>
                      for (const path of ['missing','mime','empty','empty#copy','empty#blocked']) {
                        const link = document.createElement('link');
                        link.rel = 'stylesheet'; link.href = '/' + path;
                        link.onload = () => document.title += path + '=load;';
                        link.onerror = () => document.title += path + '=error;';
                        document.head.appendChild(link);
                      }
                      window.onload = () => document.title += 'window;';
                    </script>
                    """),
                "/missing" => new Response("text/css", [], "404 Not Found"),
                "/mime" => Response.Text("not a stylesheet", "text/plain"),
                "/empty" => Css(""),
                _ => throw new InvalidOperationException(request.Target)
            };
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess, MaximumPageResources = 4
        });
        await browser.NavigateAsync(server.Root).WaitAsync(Timeout);
        var page = browser.Page!;
        Assert.Equal(1, calls["/empty"]);
        Assert.Equal(new[] { "empty#blocked=error", "empty#copy=load", "empty=load", "mime=error", "missing=error", "window" },
            page.Title.Split(';', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));
        Assert.EndsWith("window;", page.Title);
        Assert.Equal(new[] { HtmlResourceFailureCategory.HttpStatus, HtmlResourceFailureCategory.ContentType, HtmlResourceFailureCategory.Budget },
            page.ResourceFailures.Select(failure => failure.Category).Order());
    }

    [Fact]
    public async Task LimitsConcurrentTransfersAndRejectsAnOversizedResponse()
    {
        var release = Signal();
        var firstWave = Signal();
        var started = 0;
        var active = 0;
        var overlaps = new ConcurrentQueue<int>();
        await using var server = new BrowserHttpFixture(async (request, token) =>
        {
            if (request.Target == "/") return Response.Text("""
                <title></title><script>
                  for (let i = 0; i < 7; i++) {
                    const link = document.createElement('link');
                    link.rel = 'stylesheet'; link.href = '/style' + i + '.css';
                    link.onload = () => document.title += 'L';
                    link.onerror = () => document.title += 'E';
                    document.head.appendChild(link);
                  }
                  window.onload = () => document.title += 'W';
                </script>
                """);
            overlaps.Enqueue(Interlocked.Increment(ref active));
            if (Interlocked.Increment(ref started) == 4) firstWave.TrySetResult();
            try
            {
                await release.Task.WaitAsync(token);
                return Css(request.Target == "/style6.css" ? new string(' ', 2049) : "");
            }
            finally { Interlocked.Decrement(ref active); }
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess, MaximumResponseBytes = 2048
        });
        var navigation = browser.NavigateAsync(server.Root);
        await firstWave.Task.WaitAsync(Timeout);
        Assert.False(navigation.IsCompleted);
        release.TrySetResult();
        await navigation.WaitAsync(Timeout);
        Assert.Equal(7, started);
        Assert.Equal(4, overlaps.Max());
        Assert.Equal(6, browser.Page!.Title.Count(c => c == 'L'));
        Assert.Equal(1, browser.Page.Title.Count(c => c == 'E'));
        Assert.EndsWith("W", browser.Page.Title);
        Assert.Equal(HtmlResourceFailureCategory.Budget, Assert.Single(browser.Page.ResourceFailures).Category);
    }

    [Fact]
    public async Task SaturatedTaskQueueSettlesTheLastGenerationWithoutDispatchingStaleEvents()
    {
        var reports = new ConcurrentQueue<HtmlScriptError>();
        await using var server = new BrowserHttpFixture(request => request.Target == "/" ? Response.Text("""
            <title></title><link rel=stylesheet href=/seed.css>
            <script>
              const link = document.createElement('link');
              link.href = '/seed.css'; link.rel = 'stylesheet';
              link.onload = () => document.title += 'stale;';
              link.onerror = () => document.title += 'error;';
              document.head.appendChild(link);
              for (let i = 0; i < 1024; i++) {
                link.disabled = true;
                link.disabled = false;
              }
              window.onload = () => document.title += 'window;';
            </script>
            """) : Css(".unused { display: none }"));
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess, MaximumPageResources = 1200,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.ShoneJs, OnScriptError = reports.Enqueue }
        });
        await browser.NavigateAsync(server.Root).WaitAsync(Timeout);
        Assert.Equal("error;window;", browser.Page!.Title);
        Assert.Contains(reports, report => report.Source == "task queue" &&
            report.Kind == HtmlScriptErrorKind.TaskQueueOverflow && !report.IsBudgetExceeded);
        Assert.Equal(HtmlResourceFailureCategory.Budget, Assert.Single(browser.Page.ResourceFailures).Category);
    }

    [Fact]
    public async Task NavigatingAwayCancelsPendingStyleAndNeverUpdatesReplacementDocument()
    {
        var requested = Signal();
        var respond = Signal();
        await using var server = new BrowserHttpFixture(async (request, token) =>
        {
            if (request.Target == "/") return Response.Text("""
                <title>Before</title><script>
                  const link = document.createElement('link');
                  link.href = '/late.css'; link.rel = 'stylesheet';
                  link.onload = link.onerror = () => document.title = 'stale callback';
                  document.head.appendChild(link);
                </script>
                """);
            if (request.Target == "/new") return Response.Text("<title>Replacement</title><p>Replacement</p>");
            requested.TrySetResult();
            await respond.Task.WaitAsync(token);
            return Css("p { display: none }");
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess });
        var pending = browser.NavigateAsync(server.Root);
        await requested.Task.WaitAsync(Timeout);
        var previous = browser.Page!;
        await browser.NavigateAsync(server.Address("/new")).WaitAsync(Timeout);
        respond.TrySetResult();
        await pending.WaitAsync(Timeout);
        Assert.True(previous.Lifetime.IsCancellationRequested);
        Assert.Equal("Before", previous.Title);
        Assert.Equal("Replacement", browser.Page!.Title);
        Assert.Empty(browser.Page.GetStylesheets());
    }

    private static Task Click(HtmlBrowser browser, string id) => browser.RunAsync(() =>
    {
        var page = browser.Page!;
        page.DispatchEvent(page.Document.GetElementById(id)!, "click");
        return Task.CompletedTask;
    }).WaitAsync(Timeout);
}
