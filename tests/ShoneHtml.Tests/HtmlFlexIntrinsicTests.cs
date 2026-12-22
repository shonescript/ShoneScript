// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlFlexIntrinsicTests
{
    [Fact]
    public void HeaderMeasuresNestedFlexRowsThroughBlockAndInlineBlockWrappers()
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0; line-height:20px }
              #hdr { display:flex; justify-content:space-between }
              #idCont, #id_h, #id_rh_w, .b_clickarea { display:flex; align-items:center }
              #idCont { position:relative; height:46px }
              #id_h { gap:10px }
              #id_l { width:40px; height:20px }
              #id_rh_w { padding:0 6px }
              #rh_rwm { display:inline-block; position:relative }
              .b_clickarea { padding:0 4px; gap:6px }
              .points-container { display:inline-block; padding:0 4px; text-align:right }
              #medal, #id_sc { width:20px; height:20px }
              #popup { position:absolute; width:500px; height:10px }
            </style>
            <header id="hdr"><div>Search</div><div id="identity_wrapper"><div id="id_container">
              <div id="idCont"><div id="id_h"><a id="id_l"></a>
                <a id="id_rh_w"><div id="rh_rwm"><div class="b_clickarea">
                  <span class="points-container" id="points">Rewards</span><span id="medal"></span>
                  <div id="popup"></div>
                </div></div></a><div id="id_sc"></div>
              </div></div>
            </div></div></header>
            """);
        var result = Layout(page, 640);
        // 40 + 10 + (12 + 8 + (56 + 8) + 6 + 20) + 10 + 20.
        Assert.Equal(190, Box(result, "identity_wrapper").Width);
        Assert.Equal(640, Box(result, "id_sc").Right);
        // Start of the wrapper + first item + gap + left padding on the two wrappers.
        Assert.Equal(new Rect(450 + 40 + 10 + 6 + 4, 13, 64, 20), Box(result, "points"));
        Assert.Equal("Rewards", Assert.Single(result.Items, i => i.Element.Id == "points" && i.Text is not null).Text);
        Assert.Equal(500, Box(result, "popup").Width);
    }

    [Fact]
    public void NestedGridMeasuresTracksAndGapsInsideAnAutoWidthFlexItem()
    {
        using var page = HtmlPage.Parse("""
            <body style="display:flex;margin:0"><div id="item">
              <div style="display:grid;grid-template-columns:30px auto;gap:6px;padding:0 4px">
                <span>A</span><span>Words</span>
              </div>
            </div></body>
            """);
        Assert.Equal(84, Box(Layout(page, 400), "item").Width);
    }

    [Theory]
    [InlineData("", 64)]
    [InlineData("min-width:auto", 64)]
    [InlineData("min-width:0", 40)]
    [InlineData("overflow:hidden", 40)]
    [InlineData("overflow:auto", 40)]
    [InlineData("max-width:40px", 48)]
    [InlineData("width:60px", 40)]
    [InlineData("flex:1", 64)]
    public void ShrinkRespectsLongestWordAndExplicitSizing(string css, double width)
    {
        using var page = HtmlPage.Parse($$"""
            <body style="display:flex;margin:0;line-height:20px">
              <span id="label" style="padding:0 4px;{{css}}">My Rewards</span>
            </body>
            """);
        var result = Layout(page, 40);
        Assert.Equal(width, Box(result, "label").Width);
        if (width == 64) Assert.Equal(40, Box(result, "label").Height);
    }

    [Fact]
    public void ShrinkRedistributesSpaceWhenTextAndReplacedItemsReachTheirMinima()
    {
        using var page = HtmlPage.Parse("""
            <body style="display:flex;margin:0">
              <img id="image"><div id="label">Rewards</div><div id="rest" style="width:100px"></div>
            </body>
            """);
        var result = Layout(page, 160);
        Assert.Equal(80, Box(result, "image").Width);
        Assert.Equal(56, Box(result, "label").Width);
        Assert.Equal(24, Box(result, "rest").Width, 6);
    }

    [Theory]
    [InlineData("", 40)]
    [InlineData("min-height:0", 20)]
    [InlineData("overflow:scroll", 20)]
    public void ColumnRespectsAutomaticMinimumHeight(string css, double height)
    {
        using var page = HtmlPage.Parse($$"""
            <body style="display:flex;flex-direction:column;height:20px;margin:0;line-height:20px">
              <div id="label" style="{{css}}">First<br>Second</div>
            </body>
            """);
        Assert.Equal(height, Box(Layout(page, 200), "label").Height);
    }

    [Theory]
    [InlineData(200, 100, 100)]
    [InlineData(80, 24, 56)]
    public void EqualGrowthSharesOnlyFreezeAtTheAutomaticMinimum(double available, double left, double right)
    {
        using var page = HtmlPage.Parse("""
            <style>body{display:flex;margin:0} span{flex:1}</style>
            <span id="left">A</span><span id="right">Rewards</span>
            """);
        var result = Layout(page, available);
        Assert.Equal(left, Box(result, "left").Width);
        Assert.Equal(right, Box(result, "right").Width);
    }

    [Fact]
    public void AlternatingBlocksAndFlexRowsBoundIntrinsicDescent()
    {
        var html = new System.Text.StringBuilder("<style>section{display:flex}</style>");
        for (var i = 0; i < 320; i++) html.Append("<section><div>");
        html.Append("Rewards");
        for (var i = 0; i < 320; i++) html.Append("</div></section>");
        html.Append("<div id='after'>After</div>");
        using var page = HtmlPage.Parse(html.ToString());
        Assert.True(double.IsFinite(Box(Layout(page, 40), "after").Top));
    }

    private static HtmlLayoutResult Layout(HtmlPage page, double width) =>
        new HtmlLayout().Get(page.Document, page.Version, width, static (text, _) => new(text.Length * 8, 16),
            imageSize: static _ => new Size(80, 20));

    private static Rect Box(HtmlLayoutResult result, string id) =>
        Assert.Single(result.Items, item => item.Element.Id == id && item.Text is null).Bounds;
}
