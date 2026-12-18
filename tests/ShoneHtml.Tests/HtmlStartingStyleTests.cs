// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlStartingStyleTests
{
    private static HtmlScrollFrame Frame(HtmlPage page, HtmlLayout layout, long version = 0) =>
        new(layout.Get(page.Document, version, 320, (_, _) => new Size(20, 10)), new Rect(0, 0, 320, 240), default);

    private static HtmlDrawItem Box(HtmlScrollFrame frame, double seconds, string id = "target")
    {
        frame.AnimationTime = TimeSpan.FromSeconds(seconds);
        return Assert.Single(frame.VisibleItems(), item => item.Element.Id == id && item.Text is null);
    }

    [Fact]
    public void StartingRuleInterpolatesPaintAndHitTargetButNotLayoutOrComputedStyle()
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0 }
              #target { width:40px; height:20px; background:red; transform:translateX(10px);
                        transition:transform 2s linear, opacity 1s linear 500ms }
              @starting-style { #target { opacity:0; transform:translateX(225%); width:100px } }
            </style><div id="target"><div id="child" style="background:blue; opacity:.5">hi</div></div>
            """);
        var target = page.Document.GetElementById("target")!;
        Assert.Equal("1", page.GetComputedStyle(target)["opacity"]);
        var frame = Frame(page, new());
        var first = Box(frame, 0);
        Assert.Equal(90, first.Bounds.X);
        Assert.Equal(40, first.LayoutBounds.Width);
        Assert.Equal(0, first.Background!.Value.A);
        Assert.Equal(0, Box(frame, .5).Opacity);
        Assert.Equal(50, Box(frame, 1).Bounds.X);
        Assert.Equal(.5, Box(frame, 1).Opacity);
        Assert.Equal(.25, Box(frame, 1, "child").Opacity);
        Assert.Equal(64, Assert.Single(frame.VisibleItems(), i => i.Text == "hi").TextStyle.Color.A);
        Assert.Equal("child", frame.HitTest(new Point(55, 5))?.Element.Id);
        Assert.Equal(10, Box(frame, 2).Bounds.X);
        Assert.Equal(1, Box(frame, 3).Opacity);
        Assert.Equal("1", page.GetComputedStyle(target)["opacity"]);
    }

    [Fact]
    public void TailwindNestedUtilitiesRespectVariablesMediaAndFollowingDeclarations()
    {
        using var page = HtmlPage.Parse("""
            <style>
              @layer utilities {
                .transition { transition-property:color, opacity, transform; transition-duration:var(--duration, 2s);
                              transition-timing-function:cubic-bezier(0, 0, 1, 1) }
                .starting\:opacity-0 { @starting-style { opacity:0 } }
                .starting\:slide { transform:translateY(0); @starting-style { & { transform:translateY(var(--distance)) } } height:20px }
                @media (min-width: 500px) { @starting-style { .starting\:opacity-0 { opacity:.7 } } }
              }
            </style><div id="target" class="transition starting:opacity-0 starting:slide" style="--duration:1s; --distance:30px"></div>
            """);
        var frame = Frame(page, new());
        var start = Box(frame, 0);
        Assert.Equal(0, start.Opacity);
        Assert.Equal(30, start.Bounds.Y - start.LayoutBounds.Y);
        Assert.Equal(.5, Box(frame, .5).Opacity, 4);
        Assert.Equal(start.LayoutBounds, Box(frame, 1).Bounds);
    }

    [Fact]
    public void NestedIndividualTransformsComposeAndNegativeDelaySkipsAhead()
    {
        using var page = HtmlPage.Parse("""
            <style>
              div { width:80px; height:20px; transform-origin:0 0; transition:all 2s linear -1s }
              .starting\:translate-y-4 { @starting-style { --tw-y:calc(4px * 4); translate:0 var(--tw-y) } }
              .starting\:scale-50 { @starting-style { scale:50% 50% } }
            </style><div id="target" class="starting:translate-y-4 starting:scale-50"></div>
            """);
        var frame = Frame(page, new());
        var first = Box(frame, 0);
        Assert.Equal(60, first.Bounds.Width);
        Assert.Equal(8, first.Bounds.Y - first.LayoutBounds.Y);
        Assert.Equal(first.LayoutBounds, Box(frame, 1).Bounds);
    }

    [Theory]
    [InlineData("@starting-style { #target { opacity:0 } } #target { opacity:.75; transition:1s }")]
    [InlineData("#target { transition:opacity 1s; opacity:.75!important; @starting-style { opacity:0 } }")]
    [InlineData("#target { opacity:.75; @starting-style { opacity:0; transition:1s } }")]
    [InlineData("#target { opacity:.75; transition:transform 1s; @starting-style { opacity:0 } }")]
    [InlineData("#target { opacity:.75; transition:opacity 0s; @starting-style { opacity:0 } }")]
    public void InapplicableStartsNeverLeakIntoNormalStyle(string css)
    {
        using var page = HtmlPage.Parse($"<style>{css}</style><div id='target' style='height:10px'></div>");
        var frame = Frame(page, new());
        Assert.Equal(.75, Box(frame, 0).Opacity);
        Assert.Equal(.75, Box(frame, .5).Opacity);
    }

    [Fact]
    public void OnlyNewlyRenderedBoxesEnterAndRelayoutPreservesProgress()
    {
        using var page = HtmlPage.Parse("""
            <style>div { height:20px; transition:opacity 1s linear } .enter { @starting-style { opacity:0 } }</style>
            <div id="target" class="enter"></div><div id="existing"></div>
            """);
        var layout = new HtmlLayout();
        var frame = Frame(page, layout);
        Assert.Equal(0, Box(frame, 0).Opacity);
        Assert.Equal(.25, Box(Frame(page, layout, 1), .25).Opacity);
        page.Document.GetElementById("existing")!.ClassName = "enter";
        var target = page.Document.GetElementById("target")!;
        target.SetAttribute("style", "display:none");
        frame = Frame(page, layout, 2);
        Assert.Equal(1, Box(frame, .5, "existing").Opacity);
        target.RemoveAttribute("style");
        frame = Frame(page, layout, 3);
        Assert.Equal(0, Box(frame, 8).Opacity);
        Assert.Equal(.5, Box(frame, 8.5).Opacity);
        Assert.Equal(1, Box(Frame(page, layout, 4), 10).Opacity);
        Assert.Equal(1, Box(Frame(page, layout, 5), 0).Opacity);
    }
}
