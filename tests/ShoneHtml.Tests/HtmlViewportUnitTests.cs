using AngleSharp.Dom;
using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlViewportUnitTests
{
    [Fact]
    public void FullViewportBoxIgnoresParentAndTracksResize()
    {
        using var page = HtmlPage.Parse("""
            <style>#box { width:100vw; height:100vh }</style>
            <div style="width:120px;height:60px"><div id="box"></div></div>
            """);
        var layout = new HtmlLayout();
        Rect Box(int width, int height) => layout.Get(page.Document, page.Version, width,
            static (text, style) => new Size(text.Length * 8, 16), viewportHeight: height)
            .Items.First(item => item.Element.Id == "box" && item.Text is null).Bounds;

        var first = Box(800, 600);
        Assert.Equal(800, first.Width);
        Assert.Equal(600, first.Height);
        var resized = Box(320, 720);
        Assert.Equal(320, resized.Width);
        Assert.Equal(720, resized.Height);
    }

    [Fact]
    public void ViewportVariantsUseTheSingleHostViewportAndRejectMalformedUnits()
    {
        using var page = HtmlPage.Parse("""
            <div style="width:calc(50svi + 10lvb);height:100dvh;height:30vhh;left:-5vmax"></div>
            """, new() { GetLayoutMetrics = () => new(320, 720) });
        var style = page.GetComputedStyle(page.Document.QuerySelector("div")!);
        Assert.Equal("232px", style["width"]);
        Assert.Equal("720px", style["height"]);
        Assert.Equal("-36px", style["left"]);
    }

    [Fact]
    public void ComputedStyleResolvesViewportTermsBeforeLayoutButPreservesPercentagesAndVariables()
    {
        using var page = HtmlPage.Parse("""
            <div style="--size:100VH;width:100vw;height:var(--size);padding:2vmin 2vmax;
                        min-height:calc(50vh - 8px);max-width:calc(50% + 2.5vw)"></div>
            """, new() { GetLayoutMetrics = () => new(800, 600, 1600, 1800) });
        var style = page.GetComputedStyle(page.Document.QuerySelector("div")!);
        Assert.Equal("800px", style["width"]);
        Assert.Equal("600px", style["height"]);
        Assert.Equal("12px", style["padding-top"]);
        Assert.Equal("16px", style["padding-left"]);
        Assert.Equal("292px", style["min-height"]);
        Assert.Equal("calc(50% + 20px)", style["max-width"]);
        Assert.Equal("100VH", style["--size"]);
    }
}
