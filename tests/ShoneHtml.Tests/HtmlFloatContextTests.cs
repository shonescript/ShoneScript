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
    public void TableClearfixReservesTheHeightOfFloatedSortButtons()
    {
        using var page = HtmlPage.Parse("""
            <style>
              .clearfix:before, .clearfix:after { display:table; content:''; line-height:0 }
              .clearfix:after { clear:both }
              a { float:left; height:30px; margin-right:12px }
            </style>
            <div id='sort' class='clearfix'><a>目录排序</a><a>点击量</a></div>
            <div id='head' style='height:32px'>标题</div>
            """);
        var layout = LayoutPage(page);
        var sort = Box(layout, "sort");
        Assert.Equal(30, sort.Height);
        Assert.Equal(sort.Bottom, Box(layout, "head").Top);
    }

    [Fact]
    public void CenteredInlineBlockMeasuresFloatedPagesIncludingMargins()
    {
        using var page = HtmlPage.Parse("""
            <style>
              #bar { text-align:center; width:400px }
              #pages { display:inline-block }
              #pages div { float:left; margin:0 3px }
              a { position:relative; padding:0 12px; line-height:28px }
            </style>
            <div id='bar'><div id='pages'><div id='first'><a>首页</a></div><div id='last'><a>下一页</a></div></div></div>
            """);
        var layout = LayoutPage(page);
        var pages = Box(layout, "pages");
        var first = Box(layout, "first");
        var last = Box(layout, "last");
        Assert.Equal(first.Width + last.Width + 12, pages.Width);
        Assert.Equal(first.Top, last.Top);
        Assert.Equal(first.Right + 6, last.Left);
        Assert.Equal(Box(layout, "bar").Left + (400 - pages.Width) / 2, pages.Left);
        Assert.Contains(layout.Items, i => i.Text == "下一页");
    }

    [Fact]
    public void TwoFloatedArrowGroupsWithClearfixFitBesideCenteredMonth()
    {
        using var page = HtmlPage.Parse("""
            <style>
              #bar { width:250px }
              .arrows:before, .arrows:after { display:table; content:''; clear:both }
              span { display:inline-block; width:15px; height:18px; margin:21px 3px 0 }
              #month { padding:0 40px; text-align:center; line-height:60px }
            </style>
            <div id='bar'>
              <div class='arrows' id='left' style='float:left'><span></span><span id='prev'></span></div>
              <div class='arrows' id='right' style='float:right'><span id='next'></span><span></span></div>
              <div id='month'>2026-12</div>
            </div>
            """);
        var layout = LayoutPage(page);
        var bar = Box(layout, "bar");
        var left = Box(layout, "left");
        var right = Box(layout, "right");
        Assert.Equal(42, left.Width);
        Assert.Equal(left.Top, right.Top);
        Assert.Equal(bar.Right, right.Right);
        var month = Assert.Single(layout.Items, i => i.Text == "2026-12").Bounds;
        Assert.Equal(bar.Left + (bar.Width - month.Width) / 2, month.Left);
        foreach (var id in new[] { "prev", "next" })
        {
            var button = Box(layout, id);
            Assert.Equal(id, layout.HitTest(button.Left + 1, button.Top + 1)?.Id);
        }
    }

    [Fact]
    public void RightFloatedGroupIncludesNestedLeftFloatsWithoutUsingTheWholeLine()
    {
        using var page = HtmlPage.Parse("""
            <div id='bar' style='width:400px;height:36px'>
              <div id='group' style='float:right'>
                <div style='float:left'><a id='link' style='float:left;width:80px;height:36px'></a></div>
                <div id='login' style='float:left;width:70px;height:36px'></div>
              </div>
            </div>
            """);
        var layout = LayoutPage(page);
        var group = Box(layout, "group");
        Assert.Equal(150, group.Width);
        Assert.Equal(Box(layout, "bar").Right, group.Right);
        Assert.Equal(Box(layout, "link").Right, Box(layout, "login").Left);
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
