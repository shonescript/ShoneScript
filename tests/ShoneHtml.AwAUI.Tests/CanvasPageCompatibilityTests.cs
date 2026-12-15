namespace ShoneHtml.AwAUI.Tests;

public sealed class CanvasPageCompatibilityTests
{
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
