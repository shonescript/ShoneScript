using View = ShoneHtml.AwAUI.Tests.InlineSvgTests.View;

namespace ShoneHtml.AwAUI.Tests;

public sealed class ColumnRenderingTests
{
    [Theory]
    [InlineData("column-count:3")]
    [InlineData("columns:60px 3")]
    [InlineData("column-width:60px")]
    public void TextFlowsDownBeforeMovingAcrossWithoutExpandingTheFollowingBlock(string columns)
    {
        using var view = new View($"""
            <div id='cols' style='width:220px;{columns};column-gap:20px;font-size:10px;line-height:20px'>一二三四五六七八九十一二三四五六七八九十一二三四五六七八九十</div>
            <div id='after' style='height:10px;background:blue'></div>
            """);
        var items = view.Surface.LastLayout!.Items;
        var lines = items.Where(i => i.Element.Id == "cols" && i.Text != null).ToArray();
        Assert.Equal(5, lines.Length);
        Assert.Equal("一二三四五六七八九十一二三四五六七八九十一二三四五六七八九十", string.Concat(lines.Select(i => i.Text)));
        Assert.Equal(new double[] { 0, 0, 80, 80, 160 }, lines.Select(i => i.Bounds.X));
        Assert.Equal(lines[0].Bounds.Y, lines[2].Bounds.Y);
        Assert.Equal(20, lines[1].Bounds.Y - lines[0].Bounds.Y);
        Assert.Equal(40, Assert.Single(items, i => i.Element.Id == "after").Bounds.Y);
        Assert.Equal("FFFFFFFF", view.Pixel(70, 10));
        Assert.NotEqual("FFFFFFFF", view.Pixel(165, 10));
    }
}
