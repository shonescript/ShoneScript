using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlPositionedLayoutTests
{
    [Fact]
    public void FixedPanelUsesItsConstrainedHeightAndCenteredWidthForDescendants()
    {
        using var page = HtmlPage.Parse("""
            <style>
            body { margin: 0; }
            #panel { position: fixed; top: 20%; left: 0; right: 0; width: 160px;
                     height: 100%; max-height: 40px; margin: auto; }
            #form { position: relative; display: inline-flex; width: 100%; height: 100%; }
            #popover { position: absolute; top: 100%; left: 0; width: 100%; height: 23px; }
            </style>
            <div id="panel"><div id="form"></div><div id="popover"></div></div>
            """);
        var layout = LayoutPage(page);

        Assert.Equal(new Rect(120, 60, 160, 40), Box(layout, "panel"));
        Assert.Equal(new Rect(120, 60, 160, 40), Box(layout, "form"));
        Assert.Equal(new Rect(120, 100, 160, 23), Box(layout, "popover"));
    }

    [Fact]
    public void PositionedAutoMarginsDistributeFreeSpaceOnlyWhenBothInsetsAreDefinite()
    {
        using var page = HtmlPage.Parse("""
            <style>
            body { margin: 0; }
            #host { position: relative; width: 200px; height: 100px; }
            #centered { position: absolute; inset: 0 10px; width: 60px; height: 20px; margin: auto; }
            #trailing { position: absolute; inset: 5px 10px 5px 20px; width: 50px; height: 10px;
                        margin: auto 5px 4px auto; }
            #one-inset { position: absolute; right: 10px; bottom: 7px; width: 80px; height: 10px; margin: auto; }
            #overflow { position: absolute; inset: 0; width: 230px; height: 120px; margin: auto; }
            #max-size { position: absolute; inset: 0; max-width: 100px; max-height: 40px; margin: auto; }
            </style>
            <div id="host"><div id="centered"></div><div id="trailing"></div><div id="one-inset"></div>
              <div id="overflow"></div><div id="max-size"></div></div>
            """);
        var layout = LayoutPage(page);

        Assert.Equal(new Rect(70, 40, 60, 20), Box(layout, "centered"));
        Assert.Equal(new Rect(135, 81, 50, 10), Box(layout, "trailing"));
        Assert.Equal(new Rect(110, 83, 80, 10), Box(layout, "one-inset"));
        Assert.Equal(new Rect(0, -10, 230, 120), Box(layout, "overflow"));
        Assert.Equal(new Rect(50, 30, 100, 40), Box(layout, "max-size"));
    }

    [Fact]
    public void AnchoredRelativeSelectorAppliesLogicalMarginOnlyToMatchingFeed()
    {
        using var page = HtmlPage.Parse("""
            <style>
            body { margin: 0; }
            .feed { position: relative; top: 8px; height: 20px; }
            .feed:has(> .view > .wrapper .module.primary, > .view > .wrapper .module.secondary) {
                margin-block-start: 26px;
            }
            </style>
            <div id="nonmatch" class="feed"><div><div class="view"><div class="wrapper">
              <div class="module primary"></div></div></div></div></div>
            <div id="match" class="feed"><div class="view"><div class="wrapper"><div>
              <div class="module secondary"></div></div></div></div></div>
            """);
        var layout = LayoutPage(page);

        Assert.Equal(8, Box(layout, "nonmatch").Top);
        Assert.Equal(54, Box(layout, "match").Top);
    }

    [Fact]
    public void RepeatedLayoutsReuseTextButReevaluateFunctionalSelectors()
    {
        using var page = HtmlPage.Parse("""
            <style>
              .card { width: 80px; }
              .card:is(.shown, .other):where(.shown):not(.hidden):has(> .entry, + .selected) { width: 125px; }
            </style>
            <div id='panel' class='card shown'><span id='entry' class='entry'>abc</span></div><div id='next'></div>
            """);
        var layout = new HtmlLayout();
        var measured = 0;
        Size Measure(string text, HtmlTextStyle style)
        {
            measured++;
            return new Size(text.Length * style.FontSize / 2, style.FontSize);
        }
        double Width(int revision) => Box(layout.Get(page.Document, revision, 400, Measure, 300), "panel").Width;
        Assert.Equal(125, Width(1));
        var initial = measured;
        Assert.True(initial > 0);
        page.Document.GetElementById("entry")!.RemoveAttribute("class");
        Assert.Equal(80, Width(2));
        page.Document.GetElementById("next")!.SetAttribute("class", "selected");
        Assert.Equal(125, Width(3));
        Assert.Equal(initial, measured);
        var panel = page.Document.GetElementById("panel")!;
        panel.SetAttribute("class", "card shown hidden");
        panel.SetAttribute("style", "font-size: 30px");
        Assert.Equal(80, Width(4));
        Assert.True(measured > initial);
    }

    private static HtmlLayoutResult LayoutPage(HtmlPage page) => new HtmlLayout().Get(page.Document, page.Version,
        400, static (text, style) => new Size(text.Length * style.FontSize / 2, style.FontSize), viewportHeight: 300);

    private static Rect Box(HtmlLayoutResult layout, string id) => Assert.Single(layout.Items,
        item => item.Element.Id == id && item.Text is null).Bounds;
}
