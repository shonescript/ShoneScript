// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using AngleSharp.Html.Parser;

namespace ShoneHtml.Tests;

public sealed class HtmlAnimationCascadeTests
{
    [Fact]
    public void ShorthandAndLonghandsCascadeIndependentlyAndUseTheNameListLength()
    {
        var style = Compute("""
            <style>
              @keyframes reveal { to { opacity: 1 } }
              @keyframes rise { to { transform: none } }
              @keyframes focus { to { filter: none } }
              #target { animation: reveal 3s ease-in .5s both, rise .4s steps(2, jump-none); }
              #target { animation-name: reveal, none, rise, focus; animation-duration: 100ms, 200ms !important;
                        animation-delay: -50ms; animation-play-state: paused; }
              div { animation-timing-function: linear(0, .8 60%, 1) !important; }
            </style>
            <div id=target style='animation-duration: 9s; animation-direction: reverse, alternate-reverse; animation-iteration-count: 2, 1, 3, 4, 5'></div>
            """);

        Assert.Collection(style.Animations!,
            a => AssertItem(a, "reveal", 0, .1, 2, CssAnimationDirection.Reverse, CssAnimationFill.Both),
            a => AssertItem(a, "rise", 2, .1, 3, CssAnimationDirection.Reverse, CssAnimationFill.Both),
            a => AssertItem(a, "focus", 3, .2, 4, CssAnimationDirection.AlternateReverse, CssAnimationFill.None));

        static void AssertItem(CssKeyframeAnimation animation, string name, int index, double duration, double iterations,
            CssAnimationDirection direction, CssAnimationFill fill)
        {
            Assert.Equal((name, index, duration, -.05, iterations, direction, fill, true),
                (animation.Name, animation.Index, animation.Duration, animation.Delay, animation.Iterations, animation.Direction, animation.Fill, animation.Paused));
            Assert.Equal(.8, animation.Timing.Sample(.6), 8);
        }
    }

    [Fact]
    public void NoneShorthandResetsEveryNonImportantComponentAndInvalidDeclarationsAreAtomic()
    {
        const string sheet = """
            <style>
            @keyframes fade { from { opacity: .2 } }
            #target { animation: fade .6s .5s linear alternate-reverse 3 backwards paused; animation-duration: 2s !important }
            </style>
            """;
        Assert.Null(Compute(sheet + "<div id=target style='animation: none !important; animation-name: fade'></div>").Animations);
        var reset = Assert.Single(Compute(sheet + "<div id=target style='animation: none; animation-name: fade'></div>").Animations!);
        Assert.Equal((2d, 0d, 1d, CssAnimationDirection.Normal, CssAnimationFill.None, false),
            (reset.Duration, reset.Delay, reset.Iterations, reset.Direction, reset.Fill, reset.Paused));
        Assert.Equal(CssAnimationTiming.Ease, reset.Timing);

        var unchanged = Assert.Single(Compute(sheet + "<div id=target style='animation: fade 10s,; animation-delay: 1s, invalid'></div>").Animations!);
        Assert.Equal(.5, unchanged.Delay);
        Assert.Equal(CssAnimationDirection.AlternateReverse, unchanged.Direction);
        Assert.Null(Compute(sheet + "<div id=target style='--broken: 2s nonsense(); animation: var(--broken)'></div>").Animations);
    }

    [Fact]
    public void TimeMathSupportsDimensionalAndScalarSubexpressionsFromUiArc()
    {
        var style = Compute("""
            <style>
              @keyframes a { to { opacity: 1 } }
              @keyframes "b,b" { to { opacity: 1 } }
              @keyframes c { to { opacity: 1 } }
              #target { --i: 9; --item: 2; --reveal-delay: calc(min(var(--i, 0), 4) * 35ms);
                animation: a min(.6s, 220ms) var(--reveal-delay, 0s) backwards,
                  "b,b" calc(200ms + 3 * 200ms - (0.1s / 2)) calc(90ms + var(--item) * 40ms),
                  c calc(0s - 10ms) calc(30ms - var(--i) * 35ms);
              }
            </style><div id=target></div>
            """);
        Assert.Collection(style.Animations!,
            a => AssertTimes(a, "a", .22, .14), b => AssertTimes(b, "b,b", .75, .17), c => AssertTimes(c, "c", 0, -.285));

        static void AssertTimes(CssKeyframeAnimation animation, string name, double duration, double delay)
        {
            Assert.Equal(name, animation.Name);
            Assert.Equal(duration, animation.Duration, 8);
            Assert.Equal(delay, animation.Delay, 8);
        }
    }

    [Fact]
    public void SparseTracksMergeOffsetsAfterVariableResolutionAndIgnoreKeyframeImportance()
    {
        const string sheet = """
            <style>
              @keyframes reveal {
                0%, 20% { transform: translateX(var(--travel, 10px)); filter: blur(var(--radius, 2px)); }
                20% { opacity: 25%; transform: invalid(); animation-timing-function: steps(2, start) }
                20% { opacity: .35; filter: none !important }
                50% { clip-path: inset(0 var(--side, 8%) 10% round 1px 2px 3px 4px / 10% 20%); }
                to { filter: none; clip-path: none; opacity: .8 !important }
              }
              #target { animation: reveal .6s both; transform: translateX(30px); opacity: .75; filter: blur(1px) }
            </style>
            """;
        var style = Compute(sheet + "<div id=target style='--travel: 12px; --radius: 3px; --side: 7%'></div>");
        var animation = Assert.Single(style.Animations!);
        Assert.Equal(.75, style.LocalOpacity);
        Assert.Equal(1, style.Blur.Value);
        Assert.Equal("translateX(30px)", style.Transform);
        Assert.Equal(new[] { 0d, .2 }, animation.Transform!.Select(x => x.At));
        Assert.All(animation.Transform!, x => Assert.Equal("translateX(12px)", x.Value));
        Assert.Equal((.2, .35), (Assert.Single(animation.Opacity!).At, animation.Opacity![0].Value));
        Assert.Equal(.5, animation.Opacity![0].Timing!.Value.Sample(.25));
        Assert.Equal(new[] { 0d, .2, 1d }, animation.Blur!.Select(x => x.At));
        Assert.Equal(new[] { 3d, 3d, 0d }, animation.Blur!.Select(x => x.Value.Value));
        Assert.Equal(new[] { .5, 1d }, animation.Clip!.Select(x => x.At));
        Assert.Null(animation.Clip![1].Value);
        var clip = animation.Clip![0].Value!.Value;
        Assert.Equal(new CssLength(7, CssUnit.Percent), clip.Insets.Right);
        Assert.Equal(new CssLength(3), clip.RadiusX.Bottom);
        Assert.Equal(new CssLength(20, CssUnit.Percent), clip.RadiusY.Left);
        Assert.Equal("translateX(10px)", Assert.Single(Compute(sheet + "<div id=target></div>").Animations!).Transform![0].Value);
    }

    [Fact]
    public void ImportantUnderlyingPropertiesSuppressOnlyTheirTrackInEachAnimation()
    {
        var style = Compute("""
            <style>
              @keyframes a { to { opacity: .8; transform: rotate(45deg); filter: blur(2px); clip-path: inset(0) } }
              @keyframes b { to { opacity: .2; transform: rotate(90deg) } }
              #target { animation: a 1s both, b 1s 2s linear; transform: none !important; filter: none !important;
                        opacity: nonsense !important; clip-path: nonsense !important; }
            </style><div id=target></div>
            """);
        Assert.Collection(style.Animations!, a =>
        {
            Assert.Null(a.Transform);
            Assert.Null(a.Blur);
            Assert.Equal(.8, Assert.Single(a.Opacity!).Value);
            Assert.NotNull(a.Clip);
        }, b =>
        {
            Assert.Null(b.Transform);
            Assert.Equal(.2, Assert.Single(b.Opacity!).Value);
            Assert.Null(b.Clip);
        });
    }

    [Fact]
    public void FullySuppressedAnimationRetainsItsTimelineIdentity()
    {
        var style = Compute("""
            <style>@keyframes a { to { opacity: .8 } }</style>
            <div id=target style='animation: a 1s both; opacity: 1 !important'></div>
            """);
        var animation = Assert.Single(style.Animations!);
        Assert.Equal("a", animation.Name);
        Assert.Null(animation.Opacity);
    }

    [Theory]
    [InlineData("linear", .25, false, .25)]
    [InlineData("cubic-bezier(.42,0,.58,1)", .5, false, .5)]
    [InlineData("steps(4, jump-start)", .5, false, .75)]
    [InlineData("steps(4, jump-start)", .5, true, .5)]
    [InlineData("steps(3, jump-none)", .5, false, .5)]
    [InlineData("steps(3, jump-both)", 0, false, .25)]
    [InlineData("step-end", 1, false, 1)]
    [InlineData("step-end", 1, true, 0)]
    [InlineData("linear(0, 0, 1 50%, 2 50%, 4 75% 90%, 5)", .5, false, 2)]
    [InlineData("linear(0, 0, 1 50%, 2 50%, 4 75% 90%, 5)", .85, false, 4)]
    [InlineData("linear(0, .1, .9, 1)", .5, false, .5)]
    public void TimingFunctionsSampleAtCssStops(string value, double progress, bool before, double expected)
    {
        Assert.True(CssAnimationTiming.TryParse(value, out var timing));
        Assert.Equal(expected, timing.Sample(progress, before), 6);
    }

    [Theory]
    [InlineData("steps(1, jump-none)")]
    [InlineData("steps(2.5)")]
    [InlineData("cubic-bezier(0,0,2,1)")]
    [InlineData("linear(1)")]
    [InlineData("linear(1,, 2)")]
    public void InvalidTimingFunctionsDoNotParse(string value) => Assert.False(CssAnimationTiming.TryParse(value, out _));

    private static HtmlStyle Compute(string source)
    {
        using var document = new HtmlParser().ParseDocument(source);
        var styles = new HtmlStyles();
        styles.Update(document, null);
        styles.BeginLayout(840, 640, null, null, null);
        try
        {
            var target = document.GetElementById("target")!;
            return styles.Compute(target, styles.ComputeInherited(target.ParentElement!, 16), 16);
        }
        finally { styles.EndLayout(); }
    }
}
