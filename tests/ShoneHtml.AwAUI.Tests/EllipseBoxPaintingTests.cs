using View = ShoneHtml.AwAUI.Tests.InlineSvgTests.View;

namespace ShoneHtml.AwAUI.Tests;

public sealed class EllipseBoxPaintingTests
{
    [Fact]
    public void FiftyPercentRadiusPaintsAnEllipseWithEllipseShadowAndBottomBorderColor()
    {
        using var view = new View("""
            <div id='oval' style='position:absolute;left:20px;top:20px;width:120px;height:40px;border-radius:50%;
              background:#00a0ff;border:6px solid red;border-bottom-color:blue;box-shadow:0 0 0 4px #00aa00'></div>
            """);

        // The painted outline is elliptical, not a pill with 20px corner radii.
        Assert.Contains(view.Surface.LastLayout!.Items, item => item.Element.Id == "oval");
        Assert.Equal("00AA00FF", view.Pixel(20, 40));
        Assert.Equal("FFFFFFFF", view.Pixel(40, 20));
        Assert.Equal("00AA00FF", view.Pixel(80, 17));
        Assert.Equal("FFFFFFFF", view.Pixel(22, 22));
        Assert.Equal("00A0FFFF", view.Pixel(80, 40));
        var pixels = Enumerable.Range(20, 40).SelectMany(y => Enumerable.Range(20, 120).Select(x => view.Pixel(x, y))).ToArray();
        Assert.Contains("FF0000FF", pixels);
        Assert.Contains("0000FFFF", pixels);
        Assert.Equal("FFFFFFFF", view.Pixel(80, 74));
    }

    [Fact]
    public void InnerOrbitBottomBorderDoesNotFillTheClippedInterior()
    {
        using var view = new View("""
            <div id='inner' style='position:absolute;left:20px;top:20px;width:120px;height:40px;border-radius:50%;
              border:1px solid rgba(120,180,255,.25);border-bottom-color:#78b4ff;clip-path:inset(50% -8% -40%)'></div>
            """);

        // The lower arc may be anti-aliased at its exact edge, but the
        // interior must remain transparent rather than becoming a filled wedge.
        Assert.Equal("FFFFFFFF", view.Pixel(80, 50));
    }

    [Fact]
    public void ClipPathStillClipsAnEllipseBackground()
    {
        using var view = new View("""
            <div style='position:absolute;left:20px;top:20px;width:120px;height:40px;border-radius:50%;
              background:red;clip-path:inset(0 20px 0 20px)'></div>
            """);

        Assert.Equal("FFFFFFFF", view.Pixel(25, 40));
        Assert.Equal("FF0000FF", view.Pixel(80, 40));
        Assert.StartsWith("FF", view.Pixel(80, 20));
    }
}
