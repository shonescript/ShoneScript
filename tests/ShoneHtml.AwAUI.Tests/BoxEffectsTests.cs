using View = ShoneHtml.AwAUI.Tests.InlineSvgTests.View;

namespace ShoneHtml.AwAUI.Tests;

public sealed class BoxEffectsTests
{
    [Fact]
    public void ShadowAndDashedOutlinePaintOutsideTheBoxWithoutExpandingLayoutOrHitTarget()
    {
        using var view = new View("""
            <style>.box{display:inline-block;width:60px;height:40px;margin:12px;background:white}
            #shadow{box-shadow:4px 4px 8px rgba(0,0,0,.4)} #outline{outline:3px dashed red;outline-offset:2px}</style>
            <span class=box id=shadow></span><span class=box id=outline></span>
            """);
        var layout = view.Surface.LastLayout!;
        var shadow = Assert.Single(layout.Items, i => i.Element.Id == "shadow");
        var outline = Assert.Single(layout.Items, i => i.Element.Id == "outline");
        Assert.Equal(60, shadow.Bounds.Width);
        Assert.Equal(84, outline.Bounds.X - shadow.Bounds.X);
        var y = (int)shadow.Bounds.Top + 20;
        var edge = (int)shadow.Bounds.Right;
        Assert.NotEqual("FFFFFFFF", view.Pixel(edge + 2, y));
        Assert.Equal("FFFFFFFF", view.Pixel(edge - 2, y));
        Assert.NotSame(shadow.Element, view.Surface.HitTest(edge + 2, y));
        var top = (int)outline.Bounds.Top;
        var row = Enumerable.Range((int)outline.Bounds.Left, 60).Select(x => view.Pixel(x, top - 4)).ToArray();
        Assert.Contains("FF0000FF", row);
        Assert.Contains("FFFFFFFF", row);
        Assert.Equal("FFFFFFFF", view.Pixel((int)outline.Bounds.Left + 20, top - 1));
    }

    [Theory]
    [InlineData("hidden", 140, false, false)]
    [InlineData("auto", 40, false, false)]
    [InlineData("auto", 140, true, true)]
    [InlineData("scroll", 40, true, false)]
    public void VerticalScrollBarIsClippedAndAutoDependsOnOverflow(string mode, int height, bool track, bool thumb)
    {
        using var view = new View($"""
            <div style='height:70px;width:100px;overflow-y:{mode};background:yellow'>
              <div style='height:{height}px;background:yellow'></div>
            </div>
            """);
        Assert.Equal(track, view.Pixel(92, 7) == "8B8B8BFF");
        Assert.Equal(thumb, view.Pixel(92, 23) == "8B8B8BFF");
        Assert.Equal("FFFF00FF", view.Pixel(80, 10));
        Assert.Equal("FFFFFFFF", view.Pixel(92, 73));
    }

    [Fact]
    public void GeneratedBoxDoesNotPaintItsOwnersScrollBar()
    {
        using var view = new View("""
            <style>
              #port { width:100px; height:70px; overflow-y:scroll }
              #port::before { content:''; display:block; width:60px; height:60px; background:yellow; overflow:hidden }
            </style>
            <div id=port></div>
            """);
        Assert.Equal("8B8B8BFF", view.Pixel(92, 7));
        Assert.Equal("FFFF00FF", view.Pixel(52, 7));
    }

    [Fact]
    public void HiddenScrollBoxDoesNotPaintItsScrollbarButVisibleChildrenStillPaint()
    {
        using var view = new View("""
            <div style='visibility:hidden;height:70px;width:100px;overflow-y:scroll'>
              <div style='visibility:visible;height:140px;background:yellow'></div>
            </div>
            """);
        Assert.Equal("FFFFFFFF", view.Pixel(92, 7));
        Assert.Equal("FFFF00FF", view.Pixel(40, 10));
    }
}
