using AngleSharp.Dom;

namespace ShoneHtml.Tests;

public sealed class CanvasDrawingTests
{
    private static HtmlRendererPixels Run(string script)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse($$"""
            <canvas id="surface" width="64" height="32"></canvas>
            <script>
              const canvas = document.getElementById('surface');
              const ctx = canvas.getContext('2d');
              function check(ok, label) { if (!ok) throw new Error(label); }
              {{script}}
            </script>
            """, new() { OnScriptError = errors.Add });
        Assert.Empty(errors);
        return Assert.IsType<HtmlRendererPixels>(page.GetCanvasSnapshot(page.Document.GetElementById("surface")!));
    }

    private static byte[] Pixel(HtmlRendererPixels image, int x, int y) => image.Rgba.AsSpan(4 * (y * image.Width + x), 4).ToArray();

    [Fact]
    public void CanvasTextFallsBackWhenNamedFontIsUnavailable()
    {
        var image = Run("""
            ctx.font = '36pt Opificio';
            const metrics = ctx.measureText('60');
            check(metrics.width > 0 && metrics.actualBoundingBoxAscent > 0, 'canvas glyph outlines');
            ctx.fillStyle = 'rgba(239,93,26,0.5)';
            ctx.fillText('60', 8, 30);
            """);

        Assert.Contains(Enumerable.Range(0, image.Width * image.Height), index =>
            image.Rgba[4 * index + 3] > 0);
    }

    [Fact]
    public void FullCanvasClearResetsGpuFrameAndIgnoresPersistentCompositeState()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <canvas id="surface" width="64" height="32"></canvas>
            <script>
              const canvas = document.getElementById('surface');
              const ctx = canvas.getContext('2d');
              for (let i = 0; i < 20; i++) {
                ctx.fillStyle = 'red';
                ctx.fillRect(i, 0, 1, 1);
              }
              ctx.globalAlpha = 0.42;
              ctx.globalCompositeOperation = 'source-atop';
              ctx.clearRect(0, 0, 64, 32);
              ctx.fillStyle = 'blue';
              ctx.fillRect(2, 2, 4, 4);
              ctx.globalCompositeOperation = 'source-over';
              ctx.fillStyle = 'lime';
              ctx.fillRect(10, 10, 4, 4);
            </script>
            """, new() { OnScriptError = errors.Add });

        Assert.Empty(errors);
        var element = page.Document.GetElementById("surface")!;
        var canvas = page.GetCanvas(element);
        Assert.False(canvas.HasSoftwarePixels);
        Assert.NotNull(canvas.GetGpuDisplayList());
        Assert.False(canvas.HasSoftwarePixels);

        var image = Assert.IsType<HtmlRendererPixels>(page.GetCanvasSnapshot(element));
        Assert.Equal(new byte[4], Pixel(image, 0, 0));
        Assert.Equal(new byte[4], Pixel(image, 3, 3)); // source-atop on the cleared transparent frame
        Assert.Equal(new byte[] { 0, 255, 0, 107 }, Pixel(image, 11, 11));
    }

    [Fact]
    public async Task CachedWideSourceAtopImageDoesNotMaterializeTheCanvas()
    {
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new HtmlPageOptions { EnableScripts = false }
        });
        await browser.LoadHtmlAsync("<canvas id='surface' width='320' height='80'></canvas>");
        HtmlRendererPixels? snapshot = null;
        await browser.RunAsync(() =>
        {
            var page = browser.Page!;
            var element = page.Document.GetElementById("surface")!;
            var canvas = page.GetCanvas(element);
            canvas.State = canvas.State with { Fill = new HtmlColor(255, 255, 0, 0) };
            canvas.DrawRect(0, 0, 320, 80, clear: false);

            var spritePixels = new byte[2 * 2 * 4];
            for (var i = 0; i < spritePixels.Length; i += 4)
            {
                spritePixels[i + 2] = 255;
                spritePixels[i + 3] = 128;
            }
            var sprite = new HtmlRendererPixels(2, 2, spritePixels);
            Assert.NotNull(page.GetDrawingBitmap(sprite));
            canvas.State = canvas.State with { Alpha = 0.5, Composite = "source-atop" };
            canvas.DrawImage(sprite, new AwAUI.Rect(0, 0, 2, 2), new AwAUI.Rect(8, 8, 300, 60));

            Assert.False(canvas.HasSoftwarePixels);
            Assert.NotNull(canvas.GetGpuDisplayList());
            Assert.False(canvas.HasSoftwarePixels);
            snapshot = page.GetCanvasSnapshot(element);
            return Task.CompletedTask;
        });

        var image = Assert.IsType<HtmlRendererPixels>(snapshot);
        Assert.Equal(new byte[] { 191, 0, 64, 255 }, Pixel(image, 120, 40));
    }

    [Fact]
    public void PathCoordinatesAreCapturedAtConstructionAndClipIsSaved()
    {
        var image = Run("""
            ctx.save(); ctx.translate(8, 2); ctx.scale(2, 1);
            ctx.beginPath(); ctx.rect(0,0,8,16); ctx.restore();
            check(ctx.isPointInPath(10,6) && !ctx.isPointInPath(25,6), 'hit test');
            ctx.save(); ctx.clip(); ctx.beginPath();
            ctx.fillStyle = 'red'; ctx.fillRect(0,0,64,32); ctx.restore();
            ctx.fillStyle = 'blue'; ctx.fillRect(30,0,4,4);
            """);
        Assert.Equal(new byte[] { 255,0,0,255 }, Pixel(image,10,6));
        Assert.Equal(new byte[4], Pixel(image,25,6));
        Assert.Equal(new byte[] { 0,0,255,255 }, Pixel(image,31,2));
    }

    [Fact]
    public void PathsAndGradientsAreRealObjectsWithEvenOddFill()
    {
        var image = Run("""
            const p = new Path2D('M0 0 H60 V30 H0 Z');
            p.arc(30,15,8,0,Math.PI*2);
            const g = ctx.createLinearGradient(0,0,60,0);
            g.addColorStop(1,'blue'); g.addColorStop(0,'red');
            ctx.fillStyle = g;
            check(ctx.fillStyle === g && p instanceof Path2D, 'identity');
            ctx.fill(p,'evenodd');
            ctx.save(); ctx.setLineDash([1,2,3]);
            check(ctx.getLineDash().join(',') === '1,2,3,1,2,3','dash');
            ctx.restore(); check(ctx.getLineDash().length === 0,'restore');
            """);
        Assert.True(Pixel(image,3,5)[0] > 220);
        Assert.True(Pixel(image,55,5)[2] > 220);
        Assert.Equal(new byte[4], Pixel(image,30,15));
    }

    [Fact]
    public void CurvesAndStrokesHitAndRender()
    {
        var image = Run("""
            ctx.lineWidth = 4; ctx.strokeStyle = '#00ff00';
            ctx.beginPath(); ctx.moveTo(2,5); ctx.lineTo(20,5); ctx.arcTo(30,5,30,15,6);
            ctx.quadraticCurveTo(27,25,40,25); ctx.bezierCurveTo(44,23,56,16,58,4);
            check(ctx.isPointInStroke(10,5) && !ctx.isPointInStroke(10,12), 'stroke');
            ctx.stroke(); ctx.beginPath(); ctx.ellipse(12,21,6,4,0,0,Math.PI*2); ctx.fill();
            ctx.beginPath(); ctx.roundRect(32,2,12,10,[2,3]); ctx.fill();
            """);
        Assert.Equal(new byte[] { 0,255,0,255 }, Pixel(image,10,5));
        Assert.Equal(255, Pixel(image,12,21)[3]);
        Assert.Equal(255, Pixel(image,38,7)[3]);
    }

    [Fact]
    public void CanvasImagesPatternsAndPngExportUseTheDrawnPixels()
    {
        var image = Run("""
            const tile = new OffscreenCanvas(2,1);
            const t = tile.getContext('2d'); t.fillStyle = 'red'; t.fillRect(0,0,1,1);
            t.fillStyle = 'blue'; t.fillRect(1,0,1,1);
            ctx.fillStyle = ctx.createPattern(tile,'repeat'); ctx.fillRect(0,0,8,8);
            ctx.imageSmoothingEnabled = false;
            ctx.drawImage(tile,1,0,1,1,10,0,10,10);
            ctx.drawImage(canvas,10,0,10,10,20,0,10,10);
            const data = canvas.toDataURL(); check(data.indexOf('data:image/png;base64,iVBOR') === 0,'png');
            check(canvas.toDataURL('image/jpeg', 0.8).indexOf('data:image/jpeg;base64,') === 0, 'jpeg');
            check(canvas.toDataURL('image/webp', 0.8).indexOf('data:image/webp;base64,') === 0, 'webp');
            """);
        Assert.Equal(new byte[] { 255,0,0,255 }, Pixel(image,4,3));
        Assert.Equal(new byte[] { 0,0,255,255 }, Pixel(image,5,3));
        Assert.Equal(new byte[] { 0,0,255,255 }, Pixel(image,25,5));
    }

    [Fact]
    public void CompositingHonorsTransparentSourceAndClip()
    {
        var image = Run("""
            ctx.fillStyle = 'red'; ctx.fillRect(0,0,64,32);
            ctx.beginPath(); ctx.rect(0,0,30,32); ctx.clip();
            ctx.globalCompositeOperation = 'destination-in'; ctx.fillRect(0,0,10,32);
            ctx.globalCompositeOperation = 'source-atop'; ctx.fillStyle = 'blue'; ctx.fillRect(0,0,30,32);
            """);
        Assert.Equal(new byte[] { 0,0,255,255 }, Pixel(image,3,6));
        Assert.Equal(new byte[4], Pixel(image,14,6));
        Assert.Equal(new byte[] { 255,0,0,255 }, Pixel(image,40,6));
    }

    [Fact]
    public void EffectsAndRadialGradientsAreRenderedAndRestored()
    {
        var image = Run("""
            ctx.save(); ctx.shadowOffsetX = 12; ctx.shadowColor = 'blue';
            ctx.fillStyle = 'hsl(0 100% 50%)'; ctx.fillRect(1,1,6,6); ctx.restore();
            ctx.save(); ctx.filter = 'invert(100%)'; ctx.fillRect(21,1,6,6); ctx.restore();
            const radial = ctx.createRadialGradient(40,12,0,40,12,10);
            radial.addColorStop(0,'red'); radial.addColorStop(1,'blue');
            ctx.fillStyle = radial; ctx.fillRect(30,2,20,20);
            """);
        Assert.Equal(new byte[] { 255,0,0,255 }, Pixel(image,3,3));
        Assert.Equal(new byte[] { 0,0,255,255 }, Pixel(image,15,3));
        Assert.Equal(new byte[] { 255,255,255,255 }, Pixel(image,23,3));
        Assert.True(Pixel(image,40,12)[0] > 200);
        Assert.True(Pixel(image,49,12)[2] > 200);
    }

    [Fact]
    public void TextHasMetricsAndVisibleGlyphs()
    {
        var image = Run("""
            ctx.font = 'bold 18px sans-serif'; ctx.textAlign = 'center';
            const metrics = ctx.measureText('Hi');
            check(metrics.width > 5 && metrics.actualBoundingBoxAscent > 0, 'text metrics');
            ctx.fillText('Hi',16,24); ctx.strokeText('Hi',48,24,20);
            """);
        Assert.Contains(image.Rgba, b => b != 0);
    }
}
