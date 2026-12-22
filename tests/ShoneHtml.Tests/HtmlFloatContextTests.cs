// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlFloatContextTests
{
    private static HtmlLayoutResult LayoutPage(HtmlPage page) => new Layout.HtmlLayout().Get(page.Document,
        page.Version, 800, (s, style) => new Size(s.Length * style.FontSize / 2, style.FontSize), viewportHeight: 600);

    private static Rect Box(HtmlLayoutResult layout, string id) =>
        layout.Items.Single(i => i.Element.Id == id && i.Pseudo is null && i.Text is null).Bounds;

    [Fact]
    public void EmptyAfterClearsNestedFloatAndAdvancesFollowingBlock()
    {
        using var page = HtmlPage.Parse("""
            <style>#wrap::after { content:''; display:block; clear:both }</style>
            <div id='wrap'><div><div id='float' style='float:right;width:40px;height:45px;margin-bottom:5px'></div></div></div>
            <div id='next' style='height:10px'></div>
            """);
        var layout = LayoutPage(page);
        var wrap = Box(layout, "wrap");
        Assert.Equal(50, wrap.Height);
        Assert.Equal(wrap.Bottom, Box(layout, "next").Top);
        Assert.Equal(wrap.Bottom, Box(layout, "float").Bottom + 5);
    }

    [Fact]
    public void GeneratedBlockUsesOwnMarginAndHeightWithoutReplacingOwner()
    {
        using var page = HtmlPage.Parse("""
            <style>#wrap::before { content:''; display:block; width:12px; height:7px; margin:3px 0 4px }</style>
            <div id='wrap' style='width:160px'><div id='child' style='height:10px'></div></div>
            """);
        var layout = LayoutPage(page);
        var wrap = Box(layout, "wrap");
        var before = layout.Items.Single(i => i.Element.Id == "wrap" && i.Pseudo == "before");
        Assert.Equal(wrap.Top + 3, before.Bounds.Top);
        Assert.Equal(7, before.Bounds.Height);
        Assert.Equal(before.Bounds.Bottom + 4, Box(layout, "child").Top);
        var used = layout.UsedLayout.GetBox(before.Element);
        Assert.Equal(160, used?.Width);
        Assert.Equal(24, used?.Height);
    }

    [Fact]
    public void OverflowBlockIncludesWrappedFloatsAcrossOrdinaryChildren()
    {
        using var page = HtmlPage.Parse("""
            <style>
              #wrap { overflow-x:hidden; width:531px }
              .tile { float:left; width:50%; height:265.5px }
              #last { margin-bottom:80px }
            </style>
            <div id='wrap'>
              <div><div class='tile' id='first'></div><div class='tile' id='second'></div></div>
              <div><div class='tile' id='last'></div></div>
            </div>
            <div id='next' style='height:10px'></div>
            """);
        var layout = LayoutPage(page);
        var wrap = Box(layout, "wrap");
        Assert.Equal(265.5, Box(layout, "first").Width);
        Assert.Equal(Box(layout, "first").Right, Box(layout, "second").Left);
        Assert.Equal(Box(layout, "first").Bottom, Box(layout, "last").Top);
        Assert.Equal(2 * 265.5 + 80, wrap.Height);
        Assert.Equal(wrap.Bottom, Box(layout, "next").Top);
    }

    [Fact]
    public void ClippedFloatDoesNotEscapeIntoOuterHeightOrClearance()
    {
        using var page = HtmlPage.Parse("""
            <div id='wrap' style='overflow-x:hidden'>
              <div style='overflow:hidden;height:20px'><div><div style='float:left;width:40px;height:100px'></div></div></div>
              <div id='next' style='clear:both;height:10px'></div>
            </div>
            """);
        var layout = LayoutPage(page);
        var wrap = Box(layout, "wrap");
        Assert.Equal(wrap.Top + 20, Box(layout, "next").Top);
        Assert.Equal(30, wrap.Height);
    }
}
