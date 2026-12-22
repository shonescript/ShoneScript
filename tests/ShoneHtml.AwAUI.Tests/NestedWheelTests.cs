using AwAUI;
using AwAUI.Platform;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class NestedWheelTests
{
    [Fact]
    public void WheelOverTheScrollBarSharesScrollTopWithScriptOnAViewportSizedPort()
    {
        using var view = new View("""
            <div id=g-main style='height:844px;overflow:auto'><div id=content style='height:1457px'></div></div>
            <script>
                var port = document.getElementById('g-main');
                port.onclick = function () {
                    if (port.scrollTop === 0) port.scrollTop = 80;
                    document.title = String(port.scrollTop);
                };
            </script>
            """, height: 844);
        var page = view.Browser.Page;
        var port = page.Document.GetElementById("g-main")!;
        Assert.Equal(613, view.Browser.LayoutSurface!.LastLayout!.RegionsByElement[port].MaxY);
        page.ClickElement(port);
        Assert.Equal("80", page.Title);
        view.Render();
        view.Wheel(312, 800, -100);
        view.Render();
        Assert.Equal(-180, view.Box("content").Y);
        page.ClickElement(port);
        Assert.Equal("180", page.Title);
    }

    [Fact]
    public void ElementScrollMethodsShareNestedOffsetsAndPreserveOmittedAxes()
    {
        using var view = new View("""
            <div id=port style='width:100px;height:60px;overflow:hidden'>
                <div id=content style='width:200px;height:160px'></div>
            </div>
            <script>
                const port = document.getElementById('port');
                port.onclick = function () {
                    port.scroll(10, 20);
                    port.scrollTo({left: 40});
                    port.scrollBy({top: 5});
                    port.scrollBy(-10, 0);
                    document.title = [port.scrollLeft, port.scrollTop, scrollX, scrollY].join(',');
                };
            </script>
            """);
        var page = view.Browser.Page;
        page.ClickElement(page.Document.GetElementById("port")!);
        view.Render();
        Assert.Equal("30,25,0,0", page.Title);
        Assert.Equal(-30, view.Box("content").X);
        Assert.Equal(-25, view.Box("content").Y);
    }

    [Fact]
    public void WheelUsesScrolledViewportCoordinatesAndChainsOnlyAtTheBoundary()
    {
        using var view = new View("""
            <div style='height:120px'></div>
            <div id=port style='width:100px;height:60px;overflow:auto'>
                <div id=content style='height:160px'></div>
            </div>
            <div style='height:400px'></div>
            """);
        view.Browser.SetFlipTransform(110, 24);
        var scroll = Assert.IsType<ScrollController>(view.Browser.ViewportRef.Current?.ScrollController);
        scroll.JumpTo(0, 100);
        view.Render();
        Assert.Equal(20, view.Box("content").Y);

        // The port is at (110, 44) in the window, (0, 20) in the viewport and (0, 120) in the document.
        view.Wheel(125, 54, -30);
        view.Wheel(125, 54, -20);
        view.Render();
        Assert.Equal(-30, view.Box("content").Y);
        Assert.Equal(100, scroll.OffsetY);

        view.Wheel(125, 54, -100);
        view.Render();
        Assert.Equal(-80, view.Box("content").Y);
        Assert.Equal(100, scroll.OffsetY);
        view.Wheel(125, 54, -10);
        view.Render();
        Assert.Equal(110, scroll.OffsetY);
        view.Wheel(125, 54, 15);
        view.Render();
        Assert.Equal(-75, view.Box("content").Y);
        Assert.Equal(110, scroll.OffsetY);
    }

    [Fact]
    public void WheelSkipsHiddenOverflowAndDoesNotScrollBehindAnOverlay()
    {
        using var view = new View("""
            <div id=port style='width:160px;height:100px;overflow:auto'>
                <div id=hidden style='height:200px;overflow:hidden'><div id=content style='height:400px'></div></div>
            </div>
            <div style='position:fixed;top:0;left:0;width:50px;height:50px;z-index:1'></div>
            """);
        view.Wheel(10, 10, -20);
        view.Wheel(200, 10, -20);
        view.Render();
        Assert.Equal(0, view.Box("content").Y);
        view.Wheel(80, 10, -20);
        view.Render();
        Assert.Equal(-20, view.Box("hidden").Y);
        Assert.Equal(-20, view.Box("content").Y);
    }

    [Fact]
    public void WheelSelectsTheInnermostRegionThatCanMoveInTheRequestedDirection()
    {
        using var view = new View("""
            <div style='width:220px;height:140px;overflow:auto'>
                <div id=inner style='width:140px;height:80px;overflow:auto'>
                    <div id=content style='width:300px;height:180px'></div>
                </div>
                <div style='height:300px'></div>
            </div>
            """);
        view.Wheel(20, 20, -30, KeyModifiers.Shift);
        view.Wheel(20, 20, -200, mode: WheelDeltaMode.Page);
        view.Render();
        Assert.Equal(-30, view.Box("content").X);
        Assert.Equal(-70, view.Box("content").Y);
        view.Wheel(20, 20, -120);
        view.Render();
        Assert.Equal(-100, view.Box("content").Y);
        Assert.Equal(0, view.Box("inner").Y);
        view.Wheel(20, 20, -15);
        view.Render();
        Assert.Equal(-15, view.Box("inner").Y);
        Assert.Equal(-115, view.Box("content").Y);
    }

    private sealed class View : IDisposable
    {
        private readonly UIRoot _root;
        private readonly HtmlPage _page;
        public HtmlBrowserView Browser { get; }

        public View(string html, int height = 200)
        {
            _page = HtmlPage.Parse("<style>body{margin:0}</style>" + html);
            Browser = new HtmlBrowserView(_page) { UseLayoutSurface = true };
            var pipeline = new RenderPipeline(new TestTextEngine()) { SmoothScrolling = false };
            pipeline.SetViewport(new Size(320, height), 1);
            _root = new UIRoot { Pipeline = pipeline };
            _root.Mount(Browser);
            Render();
        }

        public HtmlDomRect Box(string id) => _page.GetBoundingClientRect(_page.Document.GetElementById(id)!);
        public void Render() => _root.RunFrame();
        public void Wheel(float x, float y, float delta, KeyModifiers modifiers = default, WheelDeltaMode mode = WheelDeltaMode.Line) =>
            _root.Input.DispatchPointer(RawPointerEvent.CreateWheel(new Point(x, y), 0, delta, mode,
                false, default, default, default, modifiers, default));

        public void Dispose()
        {
            _root.Unmount();
            _page.Dispose();
        }
    }
}
