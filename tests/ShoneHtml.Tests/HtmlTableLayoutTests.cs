// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlTableLayoutTests
{
    private static HtmlLayoutResult LayoutTable(string markup)
    {
        using var page = HtmlPage.Parse("<!doctype html><style>body{margin:0;font-size:10px;line-height:16px}</style>" + markup);
        return new HtmlLayout().Get(page.Document, page.Version, 400, (text, _) => new(text.Length * 6, 10));
    }

    private static Rect Box(HtmlLayoutResult result, string id) =>
        result.Items.First(i => i.Element.Id == id && i.Text is null).Bounds;

    [Fact]
    public void CollapsedSpansRespectSectionsAndDoNotPaintInteriorRules()
    {
        var result = LayoutTable("""
            <table id="t" style="width:300px;border-collapse:collapse" border="1" cellspacing="12" cellpadding="3">
              <caption>Title</caption>
              <tfoot id="foot"><tr><td id="total" colspan="2">Total</td></tr></tfoot>
              <thead id="head"><tr><th id="a">A</th><th>B</th></tr></thead>
              <tbody id="body"><tr><td id="tall" rowspan="0">1</td><td id="b">2</td></tr>
                <tr><td id="c">3</td></tr></tbody>
            </table><div id="after">Done</div>
            """);
        var table = Box(result, "t");
        var tall = Box(result, "tall");
        var b = Box(result, "b");
        var c = Box(result, "c");
        Assert.Equal(300, table.Width);
        Assert.Equal(16 + 4 * (16 + 6 + 1) + 1, table.Height, 6);
        Assert.Equal(table.Bottom, Box(result, "after").Top, 6);
        Assert.Equal(Box(result, "head").Bottom, Box(result, "body").Top, 6);
        Assert.Equal(Box(result, "body").Bottom, Box(result, "foot").Top, 6);
        Assert.Equal(tall.Right, b.Left, 6);
        Assert.Equal(tall.Right, c.Left, 6);
        Assert.Equal(b.Top, tall.Top, 6);
        Assert.Equal(c.Bottom, tall.Bottom, 6);
        Assert.Equal(c.Right, Box(result, "total").Right, 6);
        Assert.Equal(tall.Left, Box(result, "total").Left, 6);
        var title = Assert.Single(result.Items, i => i.Text == "Title");
        Assert.Equal(table.Width / 2, title.Bounds.X + title.Bounds.Width / 2, 6);
        Assert.True(Assert.Single(result.Items, i => i.Text == "A").TextStyle.Bold);
        Assert.Equal("tall", result.HitTest(tall.Left + 2, b.Bottom)?.Id);
        Assert.Single(result.Items, i => i.Element.Id == "t" && i.Background is not null && i.Bounds.Contains(new(b.Left + 3, b.Bottom)));
    }

    [Fact]
    public void SeparateSpacingPaddingCaptionAndColumnHintsAffectBoxes()
    {
        var result = LayoutTable("""
            <table id="t" width="220" cellpadding="5" cellspacing="3" style="border-spacing:6px 9px;caption-side:bottom">
              <caption id="cap">Label</caption><colgroup><col style="width:72px"><col></colgroup>
              <tr><td id="a">Left</td><td id="b" style="padding:2px">Right</td></tr>
              <tr><td id="both" colspan="2">All</td></tr>
            </table>
            """);
        var a = Box(result, "a");
        var b = Box(result, "b");
        var both = Box(result, "both");
        Assert.Equal(220, Box(result, "t").Width);
        Assert.Equal(6, a.Left);
        Assert.Equal(9, a.Top);
        Assert.Equal(72, a.Width);
        Assert.Equal(a.Right + 6, b.Left, 6);
        Assert.Equal(a.Bottom + 9, both.Top, 6);
        Assert.Equal(b.Right, both.Right, 6);
        Assert.Equal(both.Bottom + 9, Box(result, "cap").Top, 6);
        Assert.Equal(a.Left + 5, Assert.Single(result.Items, i => i.Text == "Left").Bounds.Left, 6);
        Assert.Equal(b.Left + 2, Assert.Single(result.Items, i => i.Text == "Right").Bounds.Left, 6);
    }

    [Fact]
    public void ExcessiveSpansStopAtGroupBoundaryAndNestedTablesStayInTheirCell()
    {
        var result = LayoutTable("""
            <table id="outer" cellspacing="0"><tbody>
              <tr><td id="wide" rowspan="999999999999" colspan="999999999999">First</td></tr>
              <tr style="display:none"><td>Hidden</td></tr></tbody>
              <tbody><tr><td colspan="1000" id="next"><table width="80"><tr><td id="inner">Nested</td></tr></table></td></tr></tbody>
            </table>
            """);
        var outer = Box(result, "outer");
        Assert.InRange(outer.Width, 1, 399);
        Assert.Equal(Box(result, "wide").Bottom, Box(result, "next").Top, 6);
        Assert.Equal(Box(result, "wide").Left, Box(result, "next").Left, 6);
        Assert.True(Box(result, "next").Contains(new(Box(result, "inner").Left, Box(result, "inner").Top)));
        Assert.Single(result.Items, i => i.Text == "Nested");
        Assert.DoesNotContain(result.Items, i => i.Text == "Hidden");
        Assert.InRange(result.Items.Count, 1, 50);
    }
}
