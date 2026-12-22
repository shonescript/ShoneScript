using AwAUI;
using AwAUI.Css;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.UI;
using AwAUI.Text.Testing;
using ShoneHtml;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ShoneHtml.AwAUI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class HtmlAwAUILayoutTests
{
    [Fact]
    public void RenderReusesSynchronousLayoutButExplicitInvalidationRefreshesDirectEdits()
    {
        using var page = HtmlPage.Parse("""
            <style>main .child {width:20px;height:10px} main.wide .child {width:90px}</style>
            <main id=parent><div class=child id=child></div></main>
            <script>
              var child = document.getElementById('child');
              child.addEventListener('grow', () => {
                child.parentElement.className = 'wide';
                child.getBoundingClientRect();
              });
            </script>
            """, new() { ScriptEngine = JsEngineEnum.Jaunt });
        var surface = new HtmlAwAUILayoutSurface(page);
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(320, 240), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(surface);
        try
        {
            root.RunFrame();
            var child = page.Document.GetElementById("child")!;
            Assert.Equal(20, page.GetBoundingClientRect(child).Width);
            page.DispatchEvent(child, "grow");
            var boxes = page.LayoutBoxes;
            Assert.Equal(90, boxes![child].Width);
            root.RunFrame();
            Assert.Same(boxes, page.LayoutBoxes);
            page.Document.GetElementById("parent")!.ClassName = "";
            surface.InvalidateLayout();
            root.RunFrame();
            Assert.Equal(20, page.GetBoundingClientRect(child).Width);
        }
        finally { root.Unmount(); }
    }

    [Fact]
    public void SurfaceMountsSharedLayoutAndExposesPaintFrameHitTesting()
    {
        using var page = HtmlPage.Parse("<style>body{margin:0} .card{width:120px;height:40px;background:#123456}</style><div id='card' class='card'>Hello</div>");
        var surface = new HtmlAwAUILayoutSurface(page);
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(240, 120), 1);
        var root = new UIRoot { Pipeline = pipeline };

        root.Mount(surface);
        root.RunFrame();

        Assert.NotNull(surface.LastLayout);
        Assert.Contains(surface.LastLayout!.Items, item => item.Text == "Hello");
        Assert.NotNull(surface.GetElementRect(page.Document.GetElementById("card")!));
        root.Unmount();
    }

    [Fact]
    public void GeneratedContentDecodesCssEscapesAndNowrapReportsOverflow()
    {
        using var page = HtmlPage.Parse("""
            <style>
              #bar { width:100px; white-space:nowrap }
              span { display:inline-block; width:80px }
              i:before { content:"\e61a" }
              i:after { content:"\01F600\41 B\0 " }
            </style>
            <div id="bar"><span><i></i></span><span>More</span></div>
            <script>
              var bar = document.getElementById('bar');
              bar.addEventListener('mouseenter', function() { bar.setAttribute('width', bar.scrollWidth); });
            </script>
            """);
        var surface = new HtmlAwAUILayoutSurface(page);
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(360, 140), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(surface);
        try
        {
            root.RunFrame();
            var bar = page.Document.GetElementById("bar")!;
            var icon = string.Concat(surface.LastLayout!.Items.Where(item => item.Element.LocalName == "i").Select(item => item.Text));
            Assert.Equal("\uE61A😀AB\uFFFD", icon);
            var rect = Assert.IsType<Rect>(surface.GetElementRect(bar));
            surface.HoverAt(rect.X + 4, rect.Y + 4);
            Assert.Equal("160", bar.GetAttribute("width"));
        }
        finally { root.Unmount(); }
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void InlineBlockMenuShrinksAroundBlockLinksAndTracksMouseBoundaries(JsEngineEnum engine)
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0; font-size:12px }
              .item { display:inline-block; position:relative }
              a { display:block; padding:0 10px; line-height:28px }
              #popup { display:none; position:absolute; top:28px; left:0; white-space:nowrap; z-index:10 }
              #popup.open { display:block }
            </style>
            <div class="item" id="menu"><a id="label">One</a><div id="popup"><a id="child">Longer entry</a></div></div><div class="item" id="next"><a>Two</a></div>
            <script>
              var menu = document.getElementById('menu'), popup = document.getElementById('popup');
              var entered = 0;
              menu.addEventListener('mouseenter', function() { popup.className = 'open'; menu.setAttribute('count', ++entered); });
              menu.addEventListener('mouseleave', function() { popup.className = ''; });
              menu.addEventListener('mouseout', function(e) { if (e.relatedTarget) menu.setAttribute('to', e.relatedTarget.id); });
            </script>
            """, new() { ScriptEngine = engine });
        var surface = new HtmlAwAUILayoutSurface(page);
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(360, 140), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(surface);
        try
        {
            root.RunFrame();
            var menu = page.Document.GetElementById("menu")!;
            var popup = page.Document.GetElementById("popup")!;
            Rect Box(string id) => Assert.IsType<Rect>(surface.GetElementRect(page.Document.GetElementById(id)!));
            var first = Box("menu");
            var second = Box("next");
            Assert.Equal(first.Y, second.Y);
            Assert.Equal(first.X + first.Width, second.X);
            Assert.Equal(Box("label").Width + 20, first.Width);
            Assert.Null(surface.GetElementRect(popup));
            surface.HoverAt(first.X + 3, first.Y + 5);
            root.RunFrame();
            var child = Box("child");
            Assert.True(Box("popup").Width > first.Width);
            Assert.Equal(first, Box("menu"));
            Assert.Equal(second, Box("next"));
            surface.HoverAt(child.X + 2, child.Y + 2);
            root.RunFrame();
            Assert.Equal("child", menu.GetAttribute("to"));
            Assert.Equal("1", menu.GetAttribute("count"));
            Assert.NotNull(surface.GetElementRect(popup));
            surface.HoverAt(second.X + 3, second.Y + 5);
            root.RunFrame();
            Assert.Null(surface.GetElementRect(popup));
            // No intervening paint: opening the popup invalidates the current frame.
            surface.HoverAt(first.X + 3, first.Y + 5);
            surface.HoverAt(second.X + 3, second.Y + 5);
            root.RunFrame();
            Assert.Equal("2", menu.GetAttribute("count"));
            Assert.Null(surface.GetElementRect(popup));
        }
        finally { root.Unmount(); }
    }

    [Fact]
    public async Task SynthesizedPrimaryPointerClickActivatesBrowserAnchorAfterScroll()
    {
        await using var server = new StaticHtmlServer("<a id='link' href='#here' style='display:block;width:80px;height:28px;margin-top:80px'>Go</a><div id='here'>Target</div>");
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { EnableScripts = false },
        });
        await browser.NavigateAsync(server.Address);
        var page = Assert.IsType<HtmlPage>(browser.Page);
        var surface = new HtmlAwAUILayoutSurface(page);
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(240, 120), 1);
        var root = new UIRoot { Pipeline = pipeline };

        root.Mount(surface);
        root.RunFrame();
        surface.SetScrollOffset(0, 50);
        root.RunFrame();

        var link = page.Document.GetElementById("link")!;
        var rect = Assert.IsType<Rect>(surface.GetElementRect(link));
        var surfaceElement = Assert.IsType<DrawingSurfaceElement>(surface.SurfaceRef.Current);
        var bounds = surfaceElement.GetBoundingClientRect();
        var contentBox = surfaceElement.LastContentBox;
        Assert.Same(link, surface.HitTest((float)(rect.X + rect.Width / 2), (float)(rect.Y + rect.Height / 2)));
        var clickPosition = new Point(
            bounds.X + contentBox.X + (float)(rect.X + rect.Width / 2),
            bounds.Y + contentBox.Y + (float)(rect.Y + rect.Height / 2));
        var navigated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnBrowserChanged()
        {
            if (browser.Address?.Fragment == "#here") navigated.TrySetResult();
        }
        browser.Changed += OnBrowserChanged;
        try
        {
            root.Input.Click(surfaceElement, clickPosition);

            await navigated.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Same(page, browser.Page);
            Assert.Equal("#here", browser.Address!.Fragment);
        }
        finally
        {
            browser.Changed -= OnBrowserChanged;
            root.Unmount();
        }
    }

    [Theory]
    [InlineData("cover", true, false)]
    [InlineData("contain", false, false)]
    [InlineData("cover", true, true)]
    [InlineData("contain", false, true)]
    [InlineData("contain", false, false, true)]
    [InlineData("contain", false, false, false, "-moz-image-set")]
    [InlineData("cover", true, true, false, "-webkit-image-set")]
    [InlineData("contain", false, true, false, "image-set")]
    public async Task DynamicCssLoadsOneRelativeBackgroundAndRepaints(string sizing, bool fillsCorner, bool shorthand,
        bool embedded = false, string? imageSet = null)
    {
        var url = embedded ? "data:image/png;base64," + Convert.ToBase64String(
            Sdcb.SimdCodecs.Png.PngWriter.Encode([255, 0, 0, 255, 255, 0, 0, 255], 2, 1)) : "/wall.svg";
        var source = imageSet switch
        {
            null => $"url(\"{url}\")",
            "image-set" => $"image-set(\"/unused.svg\" 2x, \"{url}\" 1x)",
            _ => $"{imageSet}(url(/unused.svg) 2x, url(\"{url}\") 1x)"
        };
        var image = shorthand ? $"background:{source} center/{sizing} no-repeat" : $"background-image:{source}";
        var longhands = shorthand ? "" : $"background-size:{sizing};background-position:center;background-repeat:no-repeat";
        await using var server = new StaticHtmlServer($$"""
            <style>body{margin:0;background:white} .tile{width:80px;height:80px;{{longhands}}}</style>
            <div class='tile'></div><div class='tile'></div>
            <script>
              var sheet = document.createElement('style');
              sheet.textContent = '.tile { {{image}} !important }';
              document.head.appendChild(sheet);
            </script>
            """);
        using var browser = new HtmlBrowser(new HtmlBrowserOptions { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess });
        await browser.NavigateAsync(server.Address);
        var page = Assert.IsType<HtmlPage>(browser.Page);
        var surface = new HtmlAwAUILayoutSurface(page);
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(100, 160), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(surface);
        try
        {
            for (var i = 0; i < 100; i++)
            {
                root.RunFrame();
                if ((embedded || server.ImageRequests > 0) && Pixel(40, 40) == "FF0000FF") break;
                await Task.Delay(20);
            }
            Assert.Equal(embedded ? 0 : 1, server.ImageRequests);
            Assert.Equal("FF0000FF", Pixel(40, 40));
            Assert.Equal("FF0000FF", Pixel(40, 120));
            Assert.Equal(fillsCorner ? "FF0000FF" : "FFFFFFFF", Pixel(5, 5));
        }
        finally { root.Unmount(); }

        string Pixel(int x, int y)
        {
            using var backend = new global::AwAUI.Render.SoftwareRenderBackend { RasterThreads = 1 };
            using var target = (global::AwAUI.Render.BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(100, 160), 1);
            target.Render(pipeline.Frame, new(Color.Transparent));
            return Convert.ToHexString(target.Bitmap.ToRgbaUnpremultiplied(), (y * 100 + x) * 4, 4);
        }
    }

    private sealed class StaticHtmlServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly byte[] _body;
        private readonly Task _acceptLoop;

        public StaticHtmlServer(string html)
        {
            _body = Encoding.UTF8.GetBytes(html);
            _listener.Start();
            Address = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/");
            _acceptLoop = AcceptLoopAsync();
        }

        public Uri Address { get; }
        public int ImageRequests;

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    await using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    if (await reader.ReadLineAsync(_stop.Token) is not { } request) continue;
                    while (await reader.ReadLineAsync(_stop.Token) is { Length: > 0 }) { }
                    var image = request.StartsWith("GET /wall.svg ", StringComparison.Ordinal);
                    if (image) Interlocked.Increment(ref ImageRequests);
                    var body = image ? Encoding.ASCII.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' width='40' height='20'><rect width='40' height='20' fill='red'/></svg>") : _body;
                    var mime = image ? "image/svg+xml" : "text/html; charset=utf-8";
                    var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {mime}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(headers, _stop.Token);
                    await stream.WriteAsync(body, _stop.Token);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (ObjectDisposedException) when (_stop.IsCancellationRequested) { }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            await _acceptLoop;
            _stop.Dispose();
        }
    }

    [Fact]
    public void PaintOnlyScrollInvalidatesSurfaceWithoutReplacingLayoutComponent()
    {
        using var page = HtmlPage.Parse("<div style='height:500px'>content</div>");
        var surface = new HtmlAwAUILayoutSurface(page);
        var root = new UIRoot();
        root.Mount(surface);
        var before = surface.PaintVersion;
        surface.SetScrollOffset(0, 40);
        Assert.True(surface.PaintVersion > before);
        root.Unmount();
    }
}
