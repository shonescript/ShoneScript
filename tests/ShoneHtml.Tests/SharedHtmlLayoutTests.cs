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
    public void DeepColumnFlexIntrinsicProbesStopBeforeTheCallStackIsExhausted()
    {
        var html = new System.Text.StringBuilder("<style>body{margin:0}.probe{display:flex;flex-direction:column}</style>");
        for (var i = 0; i < 320; i++) html.Append("<div class='probe'>");
        html.Append("<input type=text>");
        for (var i = 0; i < 320; i++) html.Append("</div>");

        using var page = HtmlPage.Parse(html.ToString());
        var result = new Layout.HtmlLayout().Get(page.Document, page.Version, 320, Measure, viewportHeight: 480);

        Assert.NotNull(result);
        Assert.True(result.Height >= 0);
    }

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
    public void PreLineCollapsesSpacesButPreservesNewlinesAndWraps()
    {
        using var page = HtmlPage.Parse("""
            <style>body{margin:0} #copy{white-space:pre-line;width:56px;font-size:16px;line-height:16px}</style>
            <div id="copy">  A&#9;  B  &#13;&#10; &#10;  CC  DD  EE  </div>
            """);
        var result = new Layout.HtmlLayout().Get(page.Document, page.Version, 80, Measure);
        var copy = page.Document.GetElementById("copy")!;
        var lines = result.Items.Where(item => item.Element == copy && item.Text is not null).ToArray();

        Assert.Equal("pre-line", page.GetComputedStyle(copy)["white-space"]);
        Assert.Equal(new[] { "A B", "CC DD", "EE" }, lines.Select(line => line.Text));
        Assert.Equal(new[] { 0d, 32d, 48d }, lines.Select(line => line.Bounds.Top));
    }

    [Fact]
    public void HiddenBoxesAndTextDoNotInterceptHitsButVisibleDescendantsDo()
    {
        using var page = HtmlPage.Parse("""
            <style>
              body{margin:0}
              .overlay{position:absolute;left:0;top:0;width:20px;height:20px;font-size:16px;line-height:16px}
              #front,#hidden-flow{visibility:hidden}
              #shown{visibility:visible;position:absolute;left:10px;top:10px;width:10px;height:10px}
              #hidden-flow,#after{height:20px}
            </style>
            <div id="back" class="overlay"></div><div id="front" class="overlay"><span id="copy">X</span><div id="shown"></div></div>
            <div id="hidden-flow"></div><div id="after"></div>
            """);
        var result = new Layout.HtmlLayout().Get(page.Document, page.Version, 80, Measure);
        var hiddenText = Assert.Single(result.Items, item => item.Element.Id == "copy" && item.Text == "X");

        Assert.Equal(new LayoutRect(0, 0, 20, 20), Box(result, "front"));
        Assert.Equal(20, Box(result, "after").Top);
        Assert.Equal("back", result.HitTest(1, 19)?.Id); // Hidden box, below its text.
        Assert.Equal("back", result.HitTest(hiddenText.Bounds.Left + 1, hiddenText.Bounds.Top + 1)?.Id);
        Assert.Equal("shown", result.HitTest(11, 11)?.Id);
    }

    [Fact]
    public void EmptyClearfixBoxesDoNotRegisterScrollRegionsForTheirOwner()
    {
        using var page = HtmlPage.Parse("""
            <style>
              .clearfix::before,.clearfix::after { content:''; display:block; clear:both; overflow:hidden }
              #port { overflow:hidden; height:20px }
            </style>
            <div id="port" class="clearfix"><div class="clearfix" style="height:60px"></div></div>
            """);
        var result = new Layout.HtmlLayout().Get(page.Document, page.Version, 100, Measure);
        var region = Assert.Single(result.ScrollRegions);
        Assert.Same(region, result.RegionsByElement[page.Document.GetElementById("port")!]);
        Assert.Equal(40, region.MaxY);
    }

    [Fact]
    public void GeneratedTextKeepsItsClipWithoutSharingTheOwnerScrollOffset()
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0 }
              #port { overflow:hidden; height:20px }
              #port::after { content:'clipped'; display:block; height:8px; overflow:hidden; line-height:24px }
            </style>
            <div id="port"><div style="height:20px"></div></div>
            """);
        var result = new Layout.HtmlLayout().Get(page.Document, page.Version, 100, Measure);
        var owner = Assert.Single(result.RegionsByElement).Value;
        Assert.Equal(20, owner.Port.Height);
        Assert.Equal(8, owner.MaxY);
        var text = Assert.Single(result.Items, item => item.Text == "clipped");
        var calls = 0;
        var frame = new Layout.HtmlScrollFrame(result, new LayoutRect(0, 0, 100, 50), default,
            _ => { calls++; return new LayoutPoint(0, 8); });
        Assert.Equal(1, calls);
        var (bounds, clip) = frame.Place(text);
        Assert.Equal(8, clip.Height);
        Assert.Equal(text.Bounds.Top - 8, bounds.Top);
    }

    [Fact]
    public void HiddenOverflowImageRetainsItsBoxAcrossVisibilityChangesWithoutBeingHit()
    {
        using var page = HtmlPage.Parse("""
            <style>body{margin:0} img{display:block;overflow:hidden;width:40px;height:20px}</style>
            <img id="img" style="visibility:hidden"><div id="after" style="height:5px"></div>
            """);
        var layout = new Layout.HtmlLayout();
        var image = page.Document.GetElementById("img")!;
        var version = page.Version;
        foreach (var visible in new[] { false, true, false })
        {
            image.SetAttribute("style", visible ? "visibility:visible" : "visibility:hidden");
            var result = layout.Get(page.Document, ++version, 100, Measure);
            Assert.Same(image, Assert.Single(result.ScrollRegions).Element);
            Assert.Equal(new LayoutRect(0, 0, 40, 20), result.RegionsByElement[image].Port);
            Assert.Equal(20, Box(result, "after").Top);
            Assert.Equal(visible, result.HitTest(2, 2) == image);
            Assert.Equal(visible, result.Items.Any(item => item.Element == image));
        }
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

    [Theory]
    [InlineData(640, 32)]
    [InlineData(1400, 380)]
    public void HeaderKeepsContentSizedNavigationCenteredAndSideItemsAligned(int viewport, int inset)
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0; font-size:16px; font-family:sans-serif; line-height:20px }
              header { display:grid; width:min(100% - 64px,640px); min-height:76px; margin-inline:auto;
                       grid-template-columns:minmax(max-content,1fr) auto minmax(max-content,1fr); gap:16px; align-items:center }
              #brand { width:56px; height:26px; justify-self:start }
              #nav { display:flex; gap:8px }
              #nav a { display:inline-flex; padding:2px 6px; white-space:nowrap }
              #actions { display:contents }
              #end { width:80px; height:44px; justify-self:end }
            </style>
            <header id="header"><div id="brand">Logo</div><nav id="nav"><a id="docs">Docs</a><a id="guides">Guides</a></nav>
              <div id="actions"><div id="end">Menu</div></div>
            </header>
            """);

        var result = new Layout.HtmlLayout().Get(page.Document, page.Version, viewport, Measure, viewportHeight: 900);
        var header = Box(result, "header");
        var nav = Box(result, "nav");
        Assert.Equal(inset, header.X);
        Assert.Equal(viewport - inset * 2, header.Width);
        Assert.Equal(new LayoutRect(viewport / 2d - 56, 26, 112, 24), nav);
        Assert.Equal(nav.Left + 44 + 8, Box(result, "guides").Left);
        Assert.Equal(new LayoutRect(inset, 25, 56, 26), Box(result, "brand"));
        Assert.Equal(new LayoutRect(header.Right - 80, 16, 80, 44), Box(result, "end"));
    }

    [Fact]
    public void FooterCreatesContentSizedImplicitColumnsBesideFlexibleIntro()
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0; font-size:16px }
              footer { display:grid; width:min(calc(100% - 64px),640px); grid-template-columns:minmax(0,1fr) auto;
                       gap:32px; margin-inline:auto; align-items:start }
              nav { display:grid; grid-auto-flow:column; grid-auto-columns:minmax(64px,max-content); column-gap:12px }
              #intro { max-width:20ch }
            </style>
            <footer><div id="intro">Intro</div><nav id="nav"><div id="first">One</div><div id="middle">Longlonglong</div><div id="last">Last</div></nav></footer>
            """);

        var result = new Layout.HtmlLayout().Get(page.Document, page.Version, 640,
            static (text, style) => text == "0" ? new(9, style.FontSize) : Measure(text, style), viewportHeight: 900);
        Assert.Equal(180, Box(result, "intro").Width);
        Assert.Equal(248, Box(result, "nav").Width);
        var first = Box(result, "first");
        var middle = Box(result, "middle");
        var last = Box(result, "last");
        Assert.Equal(360, first.Left);
        Assert.Equal(first.Right + 12, middle.Left);
        Assert.Equal(96, middle.Width);
        Assert.Equal(middle.Right + 12, last.Left);
        Assert.Equal(608, last.Right);
        Assert.Equal(first.Top, middle.Top);
        Assert.Equal(first.Top, last.Top);
    }

    [Theory]
    [InlineData("row", 40, 1060)]
    [InlineData("row-reverse", 1080, 970)]
    public void FlexMainAxisAutoMarginConsumesFreeSpaceBeforeJustifyContent(string direction, double brandX, double actionsX)
    {
        using var page = HtmlPage.Parse($$"""
            <style>
              :root { --pad:clamp(18px, 3.6vw, 40px) }
              body { margin:0 }
              header { display:flex; flex-direction:{{direction}}; padding:0 var(--pad); gap:10px; justify-content:center }
              #brand { width:80px; height:30px }
              #actions { width:100px; height:30px; margin-left:auto }
            </style>
            <header><div id="brand"></div><div id="actions"></div></header>
            """);
        var result = new Layout.HtmlLayout().Get(page.Document, page.Version, 1200, Measure, viewportHeight: 800);
        Assert.Equal(brandX, Box(result, "brand").X);
        Assert.Equal(actionsX, Box(result, "actions").X);
    }

    [Fact]
    public void ResponsiveImageAutoHeightOverridesTheHtmlHeightHint()
    {
        using var page = HtmlPage.Parse("""
            <!doctype html><body style="margin:0">
              <div style="width:200px">
                <img id="scaled" width="600" height="600" style="display:block;width:100%;height:auto">
                <img id="hint" width="80" height="60" style="display:block">
              </div>
            </body>
            """);
        var result = new Layout.HtmlLayout().Get(page.Document, page.Version, 400, Measure,
            imageSize: _ => new Layout.Size(600, 600));
        Assert.Equal(new LayoutRect(0, 0, 200, 200), Box(result, "scaled"));
        Assert.Equal(new LayoutRect(0, 200, 80, 60), Box(result, "hint"));
    }

    [Fact]
    public void FitContentFlexBoxWrapsItsContentsInsideAnAutoWidthBlock()
    {
        using var page = HtmlPage.Parse("""
            <body style="margin:0"><div id="badge" style="display:flex;width:fit-content;padding:0 5px;gap:10px">
              <div style="width:40px;height:20px"></div><div style="width:70px;height:20px"></div>
            </div>
            """);
        var result = new Layout.HtmlLayout().Get(page.Document, page.Version, 400, Measure);
        Assert.Equal(new LayoutRect(0, 0, 130, 20), Box(result, "badge"));
    }

    [Fact]
    public void FlexColumnCentersShrinkWrappedItemWithAutomaticCrossMargins()
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0; font-size:16px; line-height:20px }
              #column { display:flex; flex-direction:column; min-height:120px; justify-content:center }
              #label { margin-inline:auto }
              #row { display:flex; align-items:center; min-height:40px }
            </style>
            <section id="column"><div id="label">Word</div><div id="row"><span id="word">More</span></div></section>
            """);
        var result = new Layout.HtmlLayout().Get(page.Document, page.Version, 100, Measure, viewportHeight: 900);
        Assert.Equal(new LayoutRect(34, 30, 32, 20), Box(result, "label"));
        Assert.Equal(new LayoutRect(0, 50, 100, 40), Box(result, "row"));
        Assert.Equal(60, Box(result, "word").Y);
    }

    [Fact]
    public void FractionalTextAtIntrinsicFlexWidthDoesNotSplitItsLastWord()
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0 }
              #banner { display:flex; justify-content:center }
              #link { display:inline-flex; align-items:center; gap:5px; letter-spacing:-.12px }
              #icon { width:14px; height:14px }
            </style>
            <div id="banner"><a id="link">Get access<div id="icon"></div></a></div>
            """);
        var result = new Layout.HtmlLayout().Get(page.Document, page.Version, 120,
            static (text, style) => new(text switch { "Get" => 7, " " => 3, "access" => 10, _ => text.Length * 2 }, style.FontSize));
        Assert.Equal("Get access", Assert.Single(result.Items, item => item.Element.Id == "link" && item.Text is not null).Text);
    }

    [Fact]
    public void TextMeasurementCacheDistinguishesListsWithTheSameFirstFont()
    {
        using var page = HtmlPage.Parse("""
            <div id="narrow" style="font-family:missing,narrow">Word</div>
            <div id="wide" style="font-family:missing,wide">Word</div>
            """);
        var result = new Layout.HtmlLayout().Get(page.Document, page.Version, 640, (text, style) =>
            new(text.Length * (style.FontFamilyList?.EndsWith("wide", StringComparison.Ordinal) == true ? 12 : 8), 16));
        Assert.Equal(32, Assert.Single(result.Items, item => item.Element.Id == "narrow" && item.Text == "Word").Bounds.Width);
        Assert.Equal(48, Assert.Single(result.Items, item => item.Element.Id == "wide" && item.Text == "Word").Bounds.Width);
    }

    private static LayoutRect Box(Layout.HtmlLayoutResult result, string id) =>
        Assert.Single(result.Items, item => item.Element.Id == id && item.Text is null).Bounds;

    private static LayoutSize Measure(string text, HtmlTextStyle style) =>
        new(new StringInfo(text).LengthInTextElements * style.FontSize / 2, style.FontSize);
}
