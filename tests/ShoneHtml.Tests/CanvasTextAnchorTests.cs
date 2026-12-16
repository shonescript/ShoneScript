using AngleSharp.Dom;

namespace ShoneHtml.Tests;

public sealed class CanvasTextAnchorTests
{
    [Fact]
    public void MixedFontSizesUseAlphabeticBaselinesAndMeasureWithTheCurrentFont()
    {
        using var page = Render("""
            const label = 'Canvas 16px 文本';
            c.font = '16px sans-serif'; c.fillText(label, 8, 24);
            const first = c.measureText(label);
            c.font = '20px sans-serif'; c.fillText('20px 蓝色', 8, 50);
            c.font = '14px sans-serif'; c.fillText('14px 红色', 8, 72);
            const current = c.measureText(label);
            if (!(current.width < first.width && current.actualBoundingBoxAscent > 0)) throw new Error('font metrics');
            canvas.setAttribute('width14', Math.round(current.width));
            c.font = '14px Arial';
            canvas.setAttribute('arial', Math.round(c.measureText(label).width));
            c.fillStyle = 'red'; c.fillRect(8 + Math.round(current.width), 8, 1, 68);
            c.font = '10px sans-serif'; c.fillText('w=' + Math.round(current.width), 12 + current.width, 16);
            """);
        var canvas = page.Document.GetElementById("c")!;
        var image = Assert.IsType<HtmlRendererPixels>(page.GetCanvasSnapshot(canvas));
        int width = int.Parse(canvas.GetAttribute("width14")!);
        if (OperatingSystem.IsWindows()) Assert.Equal(canvas.GetAttribute("arial"), canvas.GetAttribute("width14"));
        Assert.True(HasInk(image, 8, 12, 60, 23));
        Assert.True(HasInk(image, 8, 35, 60, 49));
        Assert.True(HasInk(image, 8, 60, 60, 71));
        Assert.True(HasInk(image, 12 + width, 6, 48, 15));
        Assert.False(HasInk(image, 8, 77, 60, 80));
    }

    [Fact]
    public void RightAlignmentMovesInkAndBoundingBoxByTheSameAdvance()
    {
        using var page = Render("""
            c.font = '20px sans-serif';
            const left = c.measureText('ABC');
            c.textAlign = 'right';
            const right = c.measureText('ABC');
            if (Math.abs(right.actualBoundingBoxLeft - left.actualBoundingBoxLeft - left.width) > 0.01)
                throw new Error('alignment');
            c.strokeText('ABC', 100, 40, 30);
            """);
        var image = Assert.IsType<HtmlRendererPixels>(page.GetCanvasSnapshot(page.Document.GetElementById("c")!));
        Assert.True(HasInk(image, 70, 20, 30, 40));
        Assert.False(HasInk(image, 103, 0, 60, 80));
    }

    private static HtmlPage Render(string script)
    {
        var errors = new List<HtmlScriptError>();
        var page = HtmlPage.Parse($$"""
            <canvas id="c" width="320" height="80"></canvas>
            <script>
              const canvas = document.getElementById('c');
              const c = canvas.getContext('2d');
              {{script}}
            </script>
            """, new() { OnScriptError = errors.Add });
        Assert.Empty(errors);
        return page;
    }

    private static bool HasInk(HtmlRendererPixels image, int x, int top, int width, int bottom)
    {
        for (int y = top; y < bottom; y++)
            for (int i = x; i < x + width; i++)
                if (image.Rgba[4 * (y * image.Width + i) + 3] != 0) return true;
        return false;
    }
}
