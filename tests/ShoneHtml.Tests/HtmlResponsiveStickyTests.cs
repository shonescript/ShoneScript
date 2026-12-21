// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlResponsiveStickyTests
{
    private static Size Measure(string text, HtmlTextStyle style) => new(text.Length * 8, 16);
    private static HtmlDrawItem Box(HtmlLayoutResult layout, string id) =>
        layout.Items.First(i => i.Element.Id == id && i.Text is null);

    [Fact]
    public void LiveViewportAndHostLimitsRecomputeStylesAndCachedLayoutIndependently()
    {
        var range = new HtmlViewportRange(300, 500, 400, 800);
        var height = 600;
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0; --gutter: 5svi }
              #panel { width:calc(100LVW - 2 * var(--gutter)); height:calc(100dvb - 10svh) }
              #bar { width:10dvmin; height:clamp(40px, 10lvmax, 85px); top:-1vh }
              @media (min-height:90lvh) { #bar { width:max(20px, 10dvmax); height:min(5dvh, 42px) } }
            </style>
            <div id="panel"><div id="bar"></div></div>
            """, new() { GetLayoutMetrics = () => new(360, height) { ViewportRange = range } });
        var layout = new HtmlLayout();
        HtmlLayoutResult Render() => layout.Get(page.Document, page.Version, 360, Measure, height, viewportRange: range);
        var first = Render();
        Assert.Same(first, Render());
        Assert.Equal(new Rect(0, 0, 370, 550), Box(first, "panel").Bounds);
        Assert.Equal(new Rect(0, 0, 36, 80), Box(first, "bar").Bounds);
        Assert.Equal("-8px", page.GetComputedStyle(page.Document.GetElementById("bar")!)["top"]);
        range = range with { SmallHeight = 400 };
        Assert.Equal(560, Box(Render(), "panel").Bounds.Height);
        height = 760;
        Assert.Equal(720, Box(Render(), "panel").Bounds.Height);
        Assert.Equal(new Rect(0, 0, 76, 38), Box(Render(), "bar").Bounds);
        Assert.Equal("720px", page.GetComputedStyle(page.Document.GetElementById("panel")!)["height"]);
    }

    [Fact]
    public void NavigationKeepsItsSlotPinsDescendantsAndLeavesWithItsContainer()
    {
        using var page = HtmlPage.Parse("""
            <style>body{margin:0}nav{position:sticky;top:5dvh;height:30px;display:flex}</style>
            <section id="group"><div style="height:60px"></div><nav id="nav"><div id="link" style="width:40px;height:20px">go</div></nav>
            <div id="content" style="height:400px"></div></section><div style="height:500px"></div>
            """);
        var layout = new HtmlLayout().Get(page.Document, page.Version, 320, Measure, 200);
        var nav = Box(layout, "nav");
        HtmlScrollFrame Scroll(int y) => new(layout, new(0, 0, 320, 200), new(0, y));
        Assert.False(nav.Fixed);
        Assert.Equal(60, nav.Bounds.Top);
        Assert.Equal(90, Box(layout, "content").Bounds.Top);
        Assert.Equal(40, Scroll(20).Place(nav).Bounds.Top);
        var pinned = Scroll(300);
        Assert.Equal(10, pinned.Place(nav).Bounds.Top);
        Assert.Equal(10, pinned.Place(Box(layout, "link")).Bounds.Top);
        Assert.Contains(nav, pinned.VisibleItems());
        Assert.Equal("link", pinned.HitTest(new(5, 15))?.Element.Id);
        Assert.Equal("nav", layout.HitTest(80, 315, 300)?.Id);
        Assert.Equal(-10, Scroll(470).Place(nav).Bounds.Top);
        Assert.DoesNotContain(nav, Scroll(500).VisibleItems());
        Assert.Equal(60, Scroll(0).Place(nav).Bounds.Top);
    }

    [Fact]
    public void StickyBackdropPaintsAboveNormalFlowButBelowLaterPositionedContent()
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0 }
              #sky { position:sticky;top:0;height:200px;margin-bottom:-200px;background:blue;overflow:clip }
              #flow, #hero { height:80px }
              #hero { position:relative;background:white;margin-top:-80px }
            </style>
            <div id="sky"></div><div id="flow"></div><div id="hero">AwAUI</div>
            """);
        var layout = new HtmlLayout().Get(page.Document, page.Version, 320, Measure, 200);
        var items = layout.Items.ToList();
        Assert.True(items.IndexOf(Box(layout, "flow")) < items.IndexOf(Box(layout, "sky")));
        Assert.True(items.IndexOf(Box(layout, "sky")) < items.IndexOf(Box(layout, "hero")));
        Assert.Equal("hero", layout.HitTest(10, 20)?.Id);
    }

    [Fact]
    public void NearestScrollPortMovesWithPageAndStickyClipMovesOnlyOnce()
    {
        using var page = HtmlPage.Parse("""
            <style>body{margin:0}#port{height:100px;overflow:auto}nav{position:sticky;top:10%;height:30px;overflow:hidden}</style>
            <div style="height:80px"></div><div id="port"><div style="height:50px"></div>
              <nav id="nav"><div id="link" style="height:60px"></div></nav><div style="height:400px"></div>
            </div><div style="height:400px"></div>
            """);
        var layout = new HtmlLayout().Get(page.Document, page.Version, 300, Measure, 200);
        var frame = new HtmlScrollFrame(layout, new(0, 0, 300, 200), new(0, 50),
            element => element.Id == "port" ? new(0, 250) : default);
        Assert.Equal(40, frame.Place(Box(layout, "nav")).Bounds.Top);
        var (bounds, clip) = frame.Place(Box(layout, "link"));
        Assert.Equal(40, bounds.Top);
        Assert.Equal(40, clip.Top);
        Assert.Equal(70, clip.Bottom);
        Assert.Equal("link", frame.HitTest(new(10, 55))?.Element.Id);
        Assert.NotEqual("link", frame.HitTest(new(10, 75))?.Element.Id);
    }

    [Fact]
    public void StickyFlexItemUsesContainerNotItsTemporarySlotForHitTesting()
    {
        using var page = HtmlPage.Parse("""
            <style>body{margin:0;display:flex;flex-direction:column}nav{position:sticky;top:0;height:32px;overflow:hidden}</style>
            <div style="height:40px"></div><nav id="nav"><div id="link" style="height:50px"></div></nav>
            <div style="height:600px"></div>
            """);
        var layout = new HtmlLayout().Get(page.Document, page.Version, 300, Measure, 200);
        Assert.Equal(40, Box(layout, "nav").Bounds.Top);
        Assert.Equal("link", layout.HitTest(10, 205, 200)?.Id);
        Assert.NotEqual("link", layout.HitTest(10, 235, 200)?.Id);
    }

    [Fact]
    public void BottomAndLeftStickIndependentlyAndAutoInsetsStayInFlow()
    {
        using var page = HtmlPage.Parse("""
            <style>body{margin:0;width:800px}nav{position:sticky;height:30px;width:60px}</style>
            <div style="height:400px"></div><nav id="bar" style="bottom:10px;left:5%"></nav><nav id="auto"></nav>
            """);
        var layout = new HtmlLayout().Get(page.Document, page.Version, 300, Measure, 200);
        var frame = new HtmlScrollFrame(layout, new(0, 0, 300, 200), new(200, 100));
        Assert.Equal(new Rect(15, 160, 60, 30), frame.Place(Box(layout, "bar")).Bounds);
        Assert.Equal(new Rect(-200, 330, 60, 30), frame.Place(Box(layout, "auto")).Bounds);
    }
}
