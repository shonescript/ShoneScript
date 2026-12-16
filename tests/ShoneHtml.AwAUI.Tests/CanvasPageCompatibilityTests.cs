using AwAUI;
using AwAUI.Headless;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class CanvasPageCompatibilityTests
{
    [Fact]
    public async Task FullHeightCanvasAndFixedDropdownUseTheRenderedViewport()
    {
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            GetLayoutMetrics = () => new(640, 480),
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.ClearScriptV8 }
        });
        await browser.LoadHtmlAsync("""
            <!doctype html><style>
              html,body { margin:0; height:100% }
              canvas { position:fixed; top:0; left:0; width:100%; height:100% }
              #panel { position:absolute; bottom:20px; left:32px; width:100px; height:180px; z-index:10; background:white }
              #menu { position:fixed; width:80px; height:20px; overflow:hidden; margin-left:4px }
              #menu div, #heading { height:20px }
            </style>
            <body onload="document.body.setAttribute('data-loaded','yes')">
            <canvas></canvas>
            <div id="panel">
              <div id="heading">Count</div>
              <div id="menu">
                <div onclick="this.parentElement.style.height='auto'"><span id="count">10</span></div>
                <div onclick="document.getElementById('count').textContent='25';this.parentElement.style.height='20px'">25</div>
              </div>
            </div>
            """);
        browser.Context.Send(_ =>
        {
            var page = browser.Page!;
            var surface = new HtmlAwAUILayoutSurface(page);
            var pipeline = new RenderPipeline(new TestTextEngine());
            pipeline.SetViewport(new Size(640, 480), 1);
            var root = new UIRoot { Pipeline = pipeline };
            root.Mount(surface);
            try
            {
                root.RunFrame();
                var body = page.Document.Body!;
                Assert.Equal("yes", body.GetAttribute("data-loaded"));
                Assert.Equal(480, page.GetBoundingClientRect(body).Height);
                var menu = page.Document.GetElementById("menu")!;
                Assert.Equal(new Rect(36, 300, 80, 20), surface.GetElementRect(menu));
                Assert.Equal("panel", surface.HitTest(41, 325)?.Id);
                surface.ClickAt(41, 305).GetAwaiter().GetResult();
                root.RunFrame();
                Assert.Equal("25", surface.HitTest(41, 325)?.TextContent);
                surface.ClickAt(41, 325).GetAwaiter().GetResult();
                root.RunFrame();
                Assert.Equal("25", page.Document.GetElementById("count")!.TextContent);
                Assert.Equal("panel", surface.HitTest(41, 325)?.Id);
            }
            finally { root.Unmount(); }
        }, null);
    }

    [Fact]
    public async Task BodyLoadAndInlineClickCanUpdateTheSameCanvas()
    {
        List<HtmlScriptError> errors = [];
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.ClearScriptV8, OnScriptError = errors.Add }
        });
        await browser.LoadHtmlAsync("""
            <!doctype html><body onload="performance.paint('red')">
            <canvas width="2" height="1"></canvas><button onclick="performance.paint('blue')">draw</button>
            <script>
              var c = document.querySelector('canvas'), b = document.querySelector('button');
              if (!(c.compareDocumentPosition(b) & 4) || !('onsubmit' in window) ||
                  b.getClientRects().length !== 1 || document.createElement('div').getClientRects().length)
                throw new Error('DOM feature probe failed');
              var performance = { paint(color) {
                const ctx = c.getContext('2d');
                ctx.clearRect(0,0,2,1);
                ctx.fillStyle = color;
                ctx.fillRect(0,0,1,1);
              }};
            </script>
            """);
        browser.Context.Send(_ =>
        {
            Assert.Empty(errors);
            var page = browser.Page!;
            var canvas = page.Document.QuerySelector("canvas")!;
            Assert.Equal(new byte[] { 255,0,0,255,0,0,0,0 }, page.GetCanvasSnapshot(canvas)?.Rgba);
            page.ClickElement(page.Document.QuerySelector("button")!);
            Assert.Empty(errors);
            Assert.Equal(new byte[] { 0,0,255,255,0,0,0,0 }, page.GetCanvasSnapshot(canvas)?.Rgba);
        }, null);
    }
}
