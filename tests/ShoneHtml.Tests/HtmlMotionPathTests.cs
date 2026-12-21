// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlMotionPathTests
{
    private static Size Measure(string text, HtmlTextStyle _) => new(text.Length * 10, 12);
    private static Point Center(Rect rect) => new(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);

    [Fact]
    public void SupportsOnlyImplementedPathsAndDistances()
    {
        Assert.True(HtmlStyles.SupportsDeclaration("offset-path", "ellipse(50% 50%)"));
        Assert.True(HtmlStyles.SupportsDeclaration("offset-path", "ellipse(5em 30px at 25% 60%)"));
        Assert.True(HtmlStyles.SupportsDeclaration("offset-distance", "-20%"));
        Assert.False(HtmlStyles.SupportsDeclaration("offset-path", "ellipse(50%)"));
        Assert.False(HtmlStyles.SupportsDeclaration("offset-path", "ellipse(-5px 50%)"));
        Assert.False(HtmlStyles.SupportsDeclaration("offset-path", "path('M0 0')"));
        Assert.False(HtmlStyles.SupportsDeclaration("offset-distance", "20deg"));
    }

    [Fact]
    public void DistanceUsesBorderBoxArcLengthAndWrapsClockwise()
    {
        using var page = HtmlPage.Parse("""
            <style>body{margin:0}div{position:relative;width:200px;height:60px;border:10px solid}
            span{position:absolute;top:0;left:20px;width:8px;height:4px;offset-path:ellipse(50% 50%);animation:lap 8s linear infinite}
            @keyframes lap{to{offset-distance:100%}}</style><div><span></span></div>
            """);
        var layout = new HtmlLayout().Get(page.Document, 0, 300, Measure);
        var frame = new HtmlScrollFrame(layout, new(0, 0, 300, 240), default, null);
        var dot = Assert.Single(layout.Items, x => x.Element.LocalName == "span");
        Check(0, 220, 40);
        Check(1, 171.66, 73.13); // 1/8 perimeter is not a 45-degree angle.
        Check(2, 110, 80);
        Check(4, 0, 40);
        Check(6, 110, 0);
        Check(8, 220, 40);

        void Check(int seconds, double x, double y)
        {
            frame.AnimationTime = TimeSpan.FromSeconds(seconds);
            var center = Center(frame.Sample(dot).Bounds);
            Assert.InRange(center.X, x - .1, x + .1);
            Assert.InRange(center.Y, y - .1, y + .1);
            Assert.True(frame.NeedsAnimationFrame);
        }
    }

    private const string Hero = """
        <style>
          body{margin:0}.prism{position:relative;width:200px;margin:50px}
          img{position:relative;display:block;width:200px;height:200px}
          .orbit{position:absolute;inset:36% -14% 32%;border:1px solid red;border-radius:50%;rotate:-23deg;clip-path:inset(-40% -8% 50%)}
          .orbit:before{content:"";position:absolute;inset:-22% -5%;border:1px solid blue;border-radius:50%}
          .orbit:after{content:"";position:absolute;width:5px;height:5px;background:white;top:-3px;left:50%}
          .prism img+.orbit{clip-path:inset(50% -8% -40%);border-bottom-color:blue}
          .prism img+.orbit:after{top:auto;bottom:-3px}
          @media (prefers-reduced-motion:no-preference){@supports (offset-path:ellipse(50% 50%)){
            .orbit:after,.prism img+.orbit:after{offset-path:ellipse(50% 50%);animation:24s linear -8s infinite orbit;inset:0 auto auto 0}
            @keyframes orbit{to{offset-distance:100%}}
          }}
        </style>
        <div class=prism><span class=orbit id=back></span><img id=logo alt=""><span class=orbit id=front></span></div>
        """;

    [Fact]
    public void ClippedPseudoBoxesShareOneRotatedOrbitAcrossTheImage()
    {
        using var page = HtmlPage.Parse(Hero);
        var layout = new HtmlLayout().Get(page.Document, 0, 320, Measure, 320, imageSize: _ => new(200, 200));
        var frame = new HtmlScrollFrame(layout, new(0, 0, 320, 320), default, null);
        var items = layout.Items.Where(i => i.Element.Id is "back" or "front" or "logo").ToArray();
        Assert.Equal(["back", "back", "back", "logo", "front", "front", "front"], items.Select(i => i.Element.Id));
        Assert.Equal([null, "before", "after"], items.Take(3).Select(i => i.Pseudo));
        Assert.Equal(new Rect(22, 122, 256, 64), items[0].LayoutBounds);
        Assert.True(items[1].IsEllipse && items[1].LayoutBounds.Width > 256);
        Assert.Equal(items[0].LayoutBounds, items[4].LayoutBounds);
        Check(0, "front");
        Check(10, "back");
        Check(24, "front");

        void Check(int seconds, string visible)
        {
            frame.AnimationTime = TimeSpan.FromSeconds(seconds);
            var center = Center(frame.Sample(items[2]).Bounds);
            Assert.Equal(center, Center(frame.Sample(items[6]).Bounds));
            foreach (var dot in items.Where(i => i.Pseudo == "after"))
            {
                var effects = frame.SampleEffects(dot.EffectGroup!);
                Assert.True(HtmlScrollFrame.InversePoint(center, effects.Matrix, out var local));
                Assert.Equal(dot.Element.Id == visible, effects.Clip!.Value.Contains(local));
                Assert.Equal(1, Math.Pow((local.X - 150) / 128, 2) + Math.Pow((local.Y - 154) / 32, 2), 5);
            }
            Assert.True(frame.NeedsAnimationFrame);
        }
    }

    [Fact]
    public void ReducedMotionKeepsBothStaticPseudoBoxesWithoutSchedulingFrames()
    {
        using var page = HtmlPage.Parse(Hero);
        var layout = new HtmlLayout().Get(page.Document, 0, 320, Measure, 320, reducedMotion: true);
        var frame = new HtmlScrollFrame(layout, new(0, 0, 320, 320), default, null);
        var dots = frame.VisibleItems().Where(i => i.Pseudo == "after").ToArray();
        Assert.Equal(2, dots.Length);
        Assert.True(dots[0].LayoutBounds.Y < dots[1].LayoutBounds.Y);
        Assert.False(frame.NeedsAnimationFrame);
    }
}
