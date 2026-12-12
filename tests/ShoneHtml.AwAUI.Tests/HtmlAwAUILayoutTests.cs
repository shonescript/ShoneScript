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

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    await using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    if (await reader.ReadLineAsync(_stop.Token) is null) continue;
                    while (await reader.ReadLineAsync(_stop.Token) is { Length: > 0 }) { }
                    var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {_body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(headers, _stop.Token);
                    await stream.WriteAsync(_body, _stop.Token);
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
