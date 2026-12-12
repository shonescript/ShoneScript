using System.Globalization;
using AngleSharp.Dom;
using Layout = ShoneHtml.Layout;
using LayoutPoint = ShoneHtml.Layout.Point;
using LayoutRect = ShoneHtml.Layout.Rect;
using LayoutSize = ShoneHtml.Layout.Size;

namespace ShoneHtml.Tests;

public sealed class SharedHtmlLayoutTests
{
    [Fact]
    public void SharedLayoutWrapsTextAndCachesByVersionAndViewport()
    {
        using var page = HtmlPage.Parse("<style>body{margin:0}</style><div id='copy'>中文与 English wrapping</div>");
        var layout = new Layout.HtmlLayout();
        var first = layout.Get(page.Document, page.Version, 48, Measure, viewportHeight: 80);
        var second = layout.Get(page.Document, page.Version, 48, Measure, viewportHeight: 80);

        Assert.Same(first, second);
        var runs = first.Items.Where(item => item.Element.Id == "copy" && item.Text is not null).ToArray();
        Assert.True(runs.Length > 1);
        Assert.Equal("中文与Englishwrapping", string.Concat(runs.Select(item => item.Text)));
        Assert.True(first.Height > 16);
    }

    [Fact]
    public void SharedLayoutUsesNestedScrollFrameForPaintAndHitTest()
    {
        using var page = HtmlPage.Parse("<style>body{margin:0}</style><div id='scroll' style='width:60px;height:30px;overflow:auto'><button id='target' style='margin-top:40px'>Go</button></div>");
        var layout = new Layout.HtmlLayout();
        var result = layout.Get(page.Document, page.Version, 80, Measure, viewportHeight: 40);
        var region = Assert.Single(result.ScrollRegions);
        var target = Assert.Single(result.Items, item => item.Element.Id == "target" && item.Text == "Go");
        var frame = new Layout.HtmlScrollFrame(result, new LayoutRect(0, 0, 80, 40), new LayoutPoint(0, 0), _ => new LayoutPoint(0, 20));

        Assert.Contains(target, frame.VisibleItems());
        var placed = frame.Place(target).Bounds;
        Assert.Equal(target, frame.HitTest(new LayoutPoint(placed.Left + 1, placed.Top + 1)));

        Assert.Equal(0, region.MaxX);
    }

    private static LayoutSize Measure(string text, HtmlTextStyle style) =>
        new(new StringInfo(text).LengthInTextElements * style.FontSize / 2, style.FontSize);
}
