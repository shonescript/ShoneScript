using AwAUI;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class HtmlPopupInteractionTests
{
    [Theory]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    public async Task PositionedPopupExposesLayoutOffsetsAndDelegatedSvgClickClosesIt(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            GetLayoutMetrics = () => new(640, 480),
            ScriptOptions = new() { ScriptEngine = engine, OnScriptError = errors.Add }
        });
        await browser.LoadHtmlAsync("""
            <!doctype html><style>
              body { margin: 0 }
              #root { position: absolute; left: 30px; top: 20px; border: 2px solid black; width: 500px; height: 300px }
              #popup { position: absolute; left: 10px; top: 5px; transform: translate(80px, 40px) }
              #close { width: 100px; height: 30px; background: white }
            </style>
            <div id="root"><div id="popup"><div id="close"><svg width="20" height="20"><rect width="20" height="20"/></svg></div></div></div>
            <script>
              const panel = document.getElementById('popup');
              const box = document.getElementById('root');
              const attached = performance.now();
              document.getElementById('close').addEventListener('click', event => {
                if (event.target === event.currentTarget || !(event.timeStamp >= attached && event.timeStamp <= performance.now()))
                  throw new Error('incorrect delegated click timestamp');
                document.title = [panel.offsetParent === box, panel.offsetLeft, panel.offsetTop, box.clientLeft, box.clientTop,
                  window.visualViewport.offsetLeft, window.visualViewport.offsetTop, panel.getBoundingClientRect().left].join('|');
                panel.style.display = 'none';
              });
            </script>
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
                var svg = page.Document.QuerySelector("svg")!;
                var rect = page.GetBoundingClientRect(svg);
                var x = (float)(rect.X + rect.Width / 2);
                var y = (float)(rect.Y + rect.Height / 2);
                Assert.Same(svg, surface.HitTest(x, y));
                surface.ClickAt(x, y).GetAwaiter().GetResult();
                root.RunFrame();
                Assert.Empty(errors);
                Assert.Equal("true|10|5|2|2|0|0|122", page.Title);
                Assert.Equal(0, page.GetBoundingClientRect(svg).Width);
            }
            finally { root.Unmount(); }
        }, null);
    }
}
