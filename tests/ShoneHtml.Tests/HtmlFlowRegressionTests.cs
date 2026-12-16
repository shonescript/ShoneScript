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
