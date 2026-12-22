using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlFlowRegressionTests
{
    private static HtmlLayoutResult LayoutPage(HtmlPage page) => new Layout.HtmlLayout().Get(page.Document,
        page.Version, 400, (s, style) => new Size(s.Length * style.FontSize / 2, style.FontSize), viewportHeight: 300);

    private static Rect Box(HtmlLayoutResult result, string id) =>
        result.Items.First(i => i.Element.Id == id && i.Text is null).Bounds;

    [Theory]
    [InlineData(12, 20, 20)]
    [InlineData(12, -4, 8)]
    [InlineData(-6, -4, -6)]
    public void AdjoiningBlockMarginsCollapseAcrossWhitespace(int bottom, int top, int gap)
    {
        using var page = HtmlPage.Parse($"<div id='a' style='height:30px;margin-bottom:{bottom}px'></div> \n <div id='b' style='height:30px;margin-top:{top}px'></div>");
        var result = LayoutPage(page);
        Assert.Equal(gap, Box(result, "b").Top - Box(result, "a").Bottom, 5);
    }

    [Fact]
    public void AtomicBoxesShareBaselineWithCollapsedSeparatorAndUseBorderAspect()
    {
        using var page = HtmlPage.Parse("""
            <style>body{font-size:16px}span{display:inline-block;box-sizing:border-box;width:80px;border:2px solid}</style>
            <span id='a' style='aspect-ratio:2/1'></span>   <span id='b' style='height:20px'></span>
            """);
        var result = LayoutPage(page);
        var a = Box(result, "a");
        var b = Box(result, "b");
        Assert.Equal(40, a.Height);
        Assert.Equal(a.Bottom, b.Bottom);
        Assert.Equal(8, b.Left - a.Right);
    }

    [Fact]
    public void PopupWrapsBetweenNoWrapItemsButEllipsizesInsideEachItem()
    {
        using var page = HtmlPage.Parse("""
            <style>
              #menu { position:absolute; width:310px; padding:10px; font-size:14px }
              a { display:inline-block; width:90px; margin-right:10px; line-height:30px;
                  white-space:nowrap; overflow:hidden; text-overflow:ellipsis }
            </style>
            <div id='menu'><a id='first'>One</a><a>Two</a><a id='third'>Three</a><a id='fourth'>Long menu item label</a></div>
            """);
        var layout = LayoutPage(page);
        var first = Box(layout, "first");
        var fourth = Box(layout, "fourth");
        Assert.Equal(first.Top, Box(layout, "third").Top);
        Assert.Equal(first.Left, fourth.Left);
        Assert.True(fourth.Top >= first.Bottom);
        Assert.True(fourth.Bottom <= Box(layout, "menu").Bottom);
        Assert.EndsWith("…", Assert.Single(layout.Items, i => i.Element.Id == "fourth" && i.Text is not null).Text);
        Assert.Equal("fourth", layout.HitTest(fourth.Left + 1, fourth.Top + 1)?.Id);
    }

    [Fact]
    public void NoWrapInlineParentKeepsAtomicChildrenTogetherEvenWhenTheirTextCanWrap()
    {
        using var page = HtmlPage.Parse("""
            <style>div { width:120px } a { display:inline-block; width:80px; white-space:normal }</style>
            <div><span style='white-space:nowrap'><a id='one'>One</a> <a id='two'>Two</a></span></div>
            """);
        var layout = LayoutPage(page);
        var one = Box(layout, "one");
        var two = Box(layout, "two");
        Assert.Equal(one.Top, two.Top);
        Assert.True(two.Left > one.Right);
    }

    [Fact]
    public void FloatConstrainsLineRatherThanBlockAndClearUsesMarginBox()
    {
        using var page = HtmlPage.Parse("""
            <div id='float' style='float:left;width:60px;height:80px;margin:0 10px 5px 0'></div>
            <div id='copy'>text</div><div id='clear' style='clear:both'>below</div>
            """);
        var layout = LayoutPage(page);
        var image = Box(layout, "float");
        var text = layout.Items.Single(x => x.Text == "text");
        Assert.Equal(image.Left, Box(layout, "copy").Left);
        Assert.Equal(image.Right + 10, text.Bounds.Left);
        Assert.Equal(image.Bottom + 5, Box(layout, "clear").Top);
    }
}
