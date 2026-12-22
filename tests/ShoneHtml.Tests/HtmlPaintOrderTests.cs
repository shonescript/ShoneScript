// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlPaintOrderTests
{
    private static Size Measure(string text, HtmlTextStyle style) => new(text.Length * 9, 18);

    [Fact]
    public void RelativeLinksInsideStaticFlexItemsPaintAboveOverlappingSiblingHeader()
    {
        // The header is taller than its wrapper. The channel bar is the wrapper's sibling,
        // not a child of the header, and each link is inside a separate flex item.
        using var page = HtmlPage.Parse("""
            <style>
              body, ul { margin:0; padding:0; list-style:none }
              .top-header-wrap { height:90px }
              .top-header { display:flex; position:relative; height:142px; box-sizing:border-box;
                            padding:0 40px 52px; background-image:url(header.png) }
              .nav-list { display:flex; align-items:center; height:52px }
              .nav-item { margin-right:34px }
              .nav-link { display:inline-block; position:relative; line-height:20px; color:white }
            </style>
            <div class="top-header-wrap"><div id="header" class="top-header"></div></div>
            <div class="channel-header"><ul class="nav-list">
              <li class="nav-item"><a class="nav-link" href="#news">要闻</a></li>
              <li class="nav-item"><a class="nav-link" href="#tech">科技</a></li>
            </ul></div>
            """);
        var layout = new HtmlLayout().Get(page.Document, page.Version, 320, Measure, 200);
        var items = layout.GetVisibleItems(0, 200).ToList();
        var header = Assert.Single(items, item => item.Element.Id == "header");
        var links = items.Where(item => item.Text is not null).ToArray();
        Assert.Equal(["要闻", "科技"], links.Select(item => item.Text));
        foreach (var link in links)
        {
            var point = new Point(link.Bounds.Left + 1, link.Bounds.Top + 1);
            Assert.True(header.Bounds.Contains(point));
            Assert.True(items.IndexOf(header) < items.IndexOf(link));
            Assert.Same(link.Element, layout.HitTest(point.X, point.Y));
        }
        // Neither the transparent bar nor a flex item's ordinary box is promoted.
        Assert.Equal("header", layout.HitTest(300, 100)?.Id);
    }

    [Theory]
    [InlineData("", "link")]
    [InlineData("position:relative", "link")]
    [InlineData("position:relative;z-index:0", "cover")]
    [InlineData("opacity:.8", "cover")]
    [InlineData("transform:translateX(1px)", "cover")]
    [InlineData("position:sticky;top:0", "cover")]
    public void DescendantStackLevelEscapesOnlyNonStackingPlanes(string wrapper, string expected)
    {
        using var page = HtmlPage.Parse($$"""
            <style>
              body { margin:0 }
              #cover { position:relative; z-index:1; height:50px; margin-bottom:-50px; background:blue }
              #wrapper { display:inline-block; width:80px; height:40px; {{wrapper}} }
              #link { display:block; position:relative; z-index:2; width:80px; height:40px }
            </style>
            <div id="cover"></div><div id="wrapper"><a id="link">News</a></div>
            """);
        var layout = new HtmlLayout().Get(page.Document, page.Version, 320, Measure, 200);
        Assert.Equal(expected, layout.Items.Last(item => item.Element.Id is "cover" or "link").Element.Id);
        Assert.Equal(expected, layout.HitTest(5, 10)?.Id);
    }

    [Fact]
    public void DeferredAbsoluteAndNestedRelativeBoxesShareTreeOrder()
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0 }
              #first, #last { position:absolute; top:0; left:0; height:40px; width:100px }
              #last { width:20px }
              #middle { position:relative; display:block; height:40px; width:100px }
            </style>
            <div id="first"></div><div style="display:inline-block"><a id="middle"></a></div><div id="last"></div>
            """);
        var layout = new HtmlLayout().Get(page.Document, page.Version, 320, Measure, 200);
        Assert.Equal("last", layout.HitTest(10, 10)?.Id);
        Assert.Equal("middle", layout.HitTest(30, 10)?.Id);
    }

    [Fact]
    public void NegativeDescendantPaintsBetweenContextBackgroundAndOrdinaryBoxes()
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0 }
              #scope { position:relative; z-index:0; background:blue }
              #slot { overflow:hidden; background:white }
              #under { position:relative; z-index:-1; height:40px; background:red }
            </style>
            <div id="scope"><div id="slot"><div id="under"></div></div></div>
            """);
        var layout = new HtmlLayout().Get(page.Document, page.Version, 320, Measure, 200);
        Assert.Equal(["scope", "under", "slot"], layout.Items.Select(item => item.Element.Id).Where(id => !string.IsNullOrEmpty(id)));
        Assert.Equal("slot", layout.HitTest(10, 10)?.Id);
    }

    [Theory]
    [InlineData("auto", "relative", "link")]
    [InlineData("0", "relative", "cover")]
    [InlineData("auto", "absolute", "link")]
    [InlineData("0", "absolute", "cover")]
    public void ExplicitZeroOnStaticFlexItemContainsPositionedDescendants(string zIndex, string position, string expected)
    {
        using var page = HtmlPage.Parse($$"""
            <style>
              body { margin:0 }
              #cover { position:absolute; left:0; top:0; width:100px; height:40px; z-index:1 }
              nav { display:flex }
              #slot { z-index:{{zIndex}} }
              #link { position:{{position}}; left:0; top:0; display:block; z-index:2; width:100px; height:40px }
            </style>
            <div id="cover"></div><nav><div id="slot"><a id="link">News</a></div></nav>
            """);
        var layout = new HtmlLayout().Get(page.Document, page.Version, 320, Measure, 200);
        Assert.Equal(expected, layout.HitTest(10, 10)?.Id);
    }

    [Fact]
    public void PositionedContentKeepsItsScrollClipAndStaysAboveLaterOrdinaryText()
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0 }
              #header { position:relative; height:60px; margin-bottom:-60px; background:blue }
              #port { overflow:hidden; width:40px; height:20px; margin-bottom:-20px }
              #link { position:relative; display:block; width:80px; height:30px }
            </style>
            <div id="header"></div><div id="port"><a id="link">News</a></div><span>Ordinary text</span>
            """);
        var layout = new HtmlLayout().Get(page.Document, page.Version, 320, Measure, 200);
        var frame = new HtmlScrollFrame(layout, new(0, 0, 320, 200), new(0, 0));
        Assert.Equal("link", frame.HitTest(new(5, 10))?.Element.Id);
        Assert.Equal("header", frame.HitTest(new(45, 10))?.Element.Id);
    }
}
