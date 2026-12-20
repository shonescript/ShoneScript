using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlTransformAnimationTests
{
    private static Size Measure(string text, HtmlTextStyle _) => new(text.Length * 10, 12);
    private static HtmlDrawItem Sample(HtmlScrollFrame frame, double seconds, string id = "target")
    {
        frame.AnimationTime = TimeSpan.FromSeconds(seconds);
        return Assert.Single(frame.VisibleItems(), item => item.Element.Id == id && item.Text is null);
    }

    private static HtmlPaintEffects Effects(HtmlScrollFrame frame, HtmlDrawItem item) =>
        frame.SampleEffects(Assert.IsType<HtmlPaintGroup>(item.EffectGroup));

    private static HtmlScrollFrame Frame(HtmlLayoutResult result, Func<AngleSharp.Dom.IElement, Point>? nested = null) =>
        new(result, new(0, 0, 300, 240), default, nested);

    [Fact]
    public void IndividualTransformsComposeInCssOrderForStaticGeometry()
    {
        using var page = HtmlPage.Parse("""
            <style>body{margin:0}#target{position:absolute;left:0;top:0;width:40px;height:20px;translate:50% 0;transform:translateX(5px)}</style>
            <div id=target></div>
            """);
        var frame = Frame(new HtmlLayout().Get(page.Document, 0, 300, Measure));
        var item = Sample(frame, 0);
        Assert.Equal(25, item.Bounds.X, 8);
        Assert.Equal(40, item.Bounds.Width, 8);
    }

    [Fact]
    public void IndividualTranslateAndScaleKeyframesAnimateTogether()
    {
        using var page = HtmlPage.Parse("""
            <style>
                body{margin:0}
                #target{position:absolute;left:0;top:0;width:40px;height:20px;transform-origin:0 0;animation:drift 1s linear both}
                @keyframes drift{from{translate:10px 0;scale:1}to{translate:30px 0;scale:2}}
            </style><div id=target></div>
            """);
        var layout = new HtmlLayout();
        var start = Sample(Frame(layout.Get(page.Document, 0, 300, Measure)), 0);
        var middle = Sample(Frame(layout.Get(page.Document, 0, 300, Measure)), .5);
        Assert.Equal(10, start.Bounds.X, 8);
        Assert.Equal(40, start.Bounds.Width, 8);
        Assert.Equal(20, middle.Bounds.X, 8);
        Assert.Equal(60, middle.Bounds.Width, 8);
    }

    [Fact]
    public void UiArcTracksShareGeometryAndPaintClockWithoutRelayout()
    {
        using var page = HtmlPage.Parse("""
            <style>
                body { margin:0 }
                #target { width:80px; height:30px; --i:2; --offset:30px;
                    animation:word 1s linear calc(min(var(--i, 0), 4) * 100ms) both }
                @keyframes word {
                    from { transform:translateY(var(--offset)); opacity:0; filter:blur(8px) }
                    50% { filter:blur(2px) }
                    to { transform:none; opacity:1; filter:none }
                }
            </style><div id=target><span>word</span></div>
            """);
        var layout = new HtmlLayout();
        var result = layout.Get(page.Document, 0, 300, Measure);
        var frame = Frame(result);
        var start = Sample(frame, 0);
        Assert.Equal(30, start.Bounds.Y);
        Assert.Equal((0, 8), (Effects(frame, start).Opacity, Effects(frame, start).Blur));
        Assert.True(frame.NeedsAnimationFrame);
        var mid = Sample(frame, .7);
        Assert.Equal(15, mid.Bounds.Y, 8);
        Assert.Equal(.5, Effects(frame, mid).Opacity, 8);
        Assert.Equal(2, Effects(frame, mid).Blur, 8);
        Assert.Same(mid.EffectGroup, Assert.Single(frame.VisibleItems(), item => item.Text == "word").EffectGroup);
        Assert.Equal(mid.LayoutBounds, start.LayoutBounds);
        var end = Sample(frame, 2);
        Assert.Equal(start.LayoutBounds, end.Bounds);
        Assert.Equal((1, 0), (Effects(frame, end).Opacity, Effects(frame, end).Blur));
        Assert.False(frame.NeedsAnimationFrame);
        Assert.Same(result, layout.Get(page.Document, 0, 300, Measure, animationTime: TimeSpan.FromSeconds(4)));
    }

    [Fact]
    public void PausingResumingAndRemovingAnAnimationUsesItsOwnClock()
    {
        using var page = HtmlPage.Parse("""
            <style>
                body { margin:0 }
                div { width:30px; height:20px }
                .run { animation:move 2s .5s linear both }
                .hold { animation-play-state:paused }
                @keyframes move { from { transform:translateX(20px) } to { transform:translateX(100px) } }
            </style><div id=target class=run></div>
            """);
        var layout = new HtmlLayout();
        var target = page.Document.GetElementById("target")!;
        HtmlScrollFrame At(long version, double time, int width = 300) => Frame(layout.Get(page.Document, version, width, Measure,
            animationTime: TimeSpan.FromSeconds(time)));
        var frame = At(0, 10);
        Assert.Equal(20, Sample(frame, 10.1).Bounds.X);
        Assert.True(frame.NeedsAnimationFrame);
        target.ClassName = "run hold";
        frame = At(1, 11);
        Assert.Equal(40, Sample(frame, 30).Bounds.X);
        Assert.False(frame.NeedsAnimationFrame);
        Assert.Equal(40, Sample(At(1, 31, 299), 31).Bounds.X);
        target.ClassName = "run";
        frame = At(2, 32);
        Assert.Equal(80, Sample(frame, 33).Bounds.X);
        Assert.True(frame.NeedsAnimationFrame);
        Assert.Equal(100, Sample(frame, 34).Bounds.X);
        Assert.False(frame.NeedsAnimationFrame);
        target.ClassName = "";
        Assert.Equal(0, Sample(At(3, 35), 35).Bounds.X);
        target.ClassName = "run";
        Assert.Equal(20, Sample(At(4, 36), 36).Bounds.X);
    }

    [Fact]
    public void RepeatedNamesMatchFromTheEndAndKeepDistinctClocks()
    {
        using var page = HtmlPage.Parse("""
            <style>
                div { width:20px; height:20px; animation:appear 4s both linear }
                .duplicate { animation-name:appear,appear }
                .later { animation-delay:0s,4s; animation-fill-mode:both,none }
                @keyframes appear { from { opacity:0 } }
            </style><div id=target></div>
            """);
        var layout = new HtmlLayout();
        var target = page.Document.GetElementById("target")!;
        double At(long version, double time)
        {
            var frame = Frame(layout.Get(page.Document, version, 300, Measure, animationTime: TimeSpan.FromSeconds(time)));
            return Effects(frame, Sample(frame, time)).Opacity;
        }
        Assert.Equal(0, At(0, 0));
        target.ClassName = "duplicate";
        Assert.Equal(.25, At(1, 1));
        target.ClassName = "duplicate later";
        Assert.Equal(.25, At(2, 2));
        target.ClassName = "";
        Assert.Equal(.75, At(3, 3));
    }

    [Fact]
    public void AlternateReverseUsesFractionalFinalIterationAndNegativeDelay()
    {
        using var page = HtmlPage.Parse("""
            <style>
                body { margin:0 }
                div { width:20px; height:20px; animation:slide 2s -.5s 1.5 alternate-reverse both linear }
                @keyframes slide { to { transform:translateX(80px) } }
            </style><div id=target></div>
            """);
        var frame = Frame(new HtmlLayout().Get(page.Document, 0, 300, Measure));
        Assert.Equal(60, Sample(frame, 0).Bounds.X);
        Assert.Equal(0, Sample(frame, 1.5).Bounds.X);
        Assert.Equal(40, Sample(frame, 2.5).Bounds.X);
        Assert.False(frame.NeedsAnimationFrame);
    }

    [Fact]
    public void PaintOnlyInlineEffectsKeepWrappingAndPaintAbsoluteChildrenInTheirGroup()
    {
        using var page = HtmlPage.Parse("""
            <style>
                body { position:relative; margin:0 }
                .shell { width:75px }
                .absolute { position:absolute; width:20px; height:20px; top:5px; left:100px }
                .fx { animation:appear 2s both linear }
                @keyframes appear { from { opacity:0 } }
            </style><div class=shell id=target><span id=inline>one two three</span><div class=absolute id=absolute></div></div>
            """);
        var layout = new HtmlLayout();
        var normal = layout.Get(page.Document, 0, 300, Measure);
        page.Document.GetElementById("target")!.ClassName = "shell fx";
        page.Document.GetElementById("inline")!.ClassName = "fx";
        var motion = layout.Get(page.Document, 1, 300, Measure);
        Assert.Equal(normal.Items.Where(item => item.Text is not null).Select(item => item.LayoutBounds),
            motion.Items.Where(item => item.Text is not null).Select(item => item.LayoutBounds));
        var frame = Frame(motion);
        var positioned = Sample(frame, 1, "absolute");
        Assert.Equal(new Rect(100, 5, 20, 20), positioned.LayoutBounds);
        Assert.Equal("target", positioned.EffectGroup?.Owner.Id);
        var text = Assert.Single(frame.VisibleItems(), item => item.Text == "one two");
        Assert.Equal("inline", text.EffectGroup?.Owner.Id);
        Assert.Equal("target", text.EffectGroup?.Parent?.Owner.Id);
        Assert.Equal(.5, Effects(frame, text).Opacity);
    }

    [Fact]
    public void ViewportFixedDescendantKeepsItsPaintGroupButNotItsScrollCoordinates()
    {
        using var page = HtmlPage.Parse("""
            <style>
                body { margin:0 }
                #port { margin-top:100px; width:95px; height:30px; overflow:hidden }
                #target { width:95px; height:100px; animation:appear 2s both linear }
                #fixed { position:fixed; top:8px; left:100px; width:30px; height:25px; z-index:20 }
                #cover { position:fixed; top:8px; left:115px; width:30px; height:25px; z-index:10 }
                @keyframes appear { from { opacity:0 } }
            </style><div id=port><div id=target><div id=fixed></div></div></div><div id=cover></div>
            """);
        var result = new HtmlLayout().Get(page.Document, 0, 300, Measure);
        var frame = new HtmlScrollFrame(result, new(0, 0, 300, 240), new(0, 80), _ => new(0, 40));
        var target = Sample(frame, 1, "fixed");
        Assert.True(target.Fixed);
        Assert.Null(target.ScrollParent);
        Assert.Equal(new Rect(100, 8, 30, 25), frame.Place(target).Bounds);
        Assert.Equal("target", target.EffectGroup?.Owner.Id);
        Assert.Equal(.5, Effects(frame, target).Opacity);
        Assert.Equal("fixed", frame.HitTest(new Point(105, 12))?.Element.Id);
        Assert.Equal("cover", frame.HitTest(new Point(120, 12))?.Element.Id);
    }

    [Fact]
    public void LaterAnimationsOnlyOverrideTracksWhenTheyContributeAndImportantSuppressesOneProperty()
    {
        using var page = HtmlPage.Parse("""
            <style>
                body { margin:0 }
                div { width:30px; height:20px; opacity:.3!important;
                    animation:first 2s linear both, second 500ms linear 1s; }
                @keyframes first { to { opacity:.9; filter:blur(12px); transform:translateX(80px) } }
                @keyframes second { from { filter:blur(20px) } to { filter:blur(10px) } }
            </style><div id=target></div>
            """);
        var frame = Frame(new HtmlLayout().Get(page.Document, 0, 300, Measure));
        var target = Sample(frame, .5);
        Assert.Equal((20, .3, 3), (target.Bounds.X, Effects(frame, target).Opacity, Effects(frame, target).Blur));
        target = Sample(frame, 1.25);
        Assert.Equal((50, .3, 15), (target.Bounds.X, Effects(frame, target).Opacity, Effects(frame, target).Blur));
        target = Sample(frame, 1.5);
        Assert.Equal((60, .3, 9), (target.Bounds.X, Effects(frame, target).Opacity, Effects(frame, target).Blur));
    }

    [Fact]
    public void RoundedClipFollowsSampledTransformAndNestedScroll()
    {
        using var page = HtmlPage.Parse("""
            <style>
                body { margin:0 }
                #port { overflow:hidden; width:140px; height:60px }
                #target { margin-top:60px; width:80px; height:40px;
                    animation:slide 2s linear both }
                @keyframes slide {
                    from { transform:translateX(0px); clip-path:inset(0 round 20px) }
                    to { transform:translateX(80px); clip-path:inset(0 50% 0 0 round 20px) }
                }
            </style><div id=port><div id=target></div></div>
            """);
        var frame = Frame(new HtmlLayout().Get(page.Document, 0, 300, Measure), _ => new(0, 55));
        var target = Sample(frame, 1);
        Assert.Equal(new Rect(40, 60, 80, 40), target.Bounds);
        var effects = Effects(frame, target);
        Assert.Equal(60, effects.Clip!.Value.Bounds.Width);
        Assert.Equal(new Point(0, -40), effects.Translation);
        Assert.Equal("target", frame.HitTest(new Point(65, 30))?.Element.Id);
        Assert.NotEqual("target", frame.HitTest(new Point(41, 21))?.Element.Id);
        Assert.NotEqual("target", frame.HitTest(new Point(101, 40))?.Element.Id);
    }

    [Fact]
    public void HostReducedMotionAgreesWithInitialMatchMediaCssomAndLayoutCache()
    {
        using var page = HtmlPage.Parse("""
            <style>
                body { margin:0 }
                div { width:40px; height:20px; animation:slide 2s linear both }
                @media (prefers-reduced-motion: reduce) { div { animation:fade 2s linear both; background:red } }
                @keyframes slide { to { transform:translateX(80px) } }
                @keyframes fade { from { opacity:0 } }
            </style><div id=target></div>
            <script>
                document.title = [matchMedia('(prefers-reduced-motion: reduce)').matches,
                    matchMedia('(prefers-reduced-motion: no-preference)').matches,
                    matchMedia('screen and (prefers-reduced-motion)').matches,
                    matchMedia('(prefers-reduced-motion: reduce) and (min-width: 500px)').matches].join(',');
            </script>
            """, new HtmlPageOptions { PrefersReducedMotion = true, GetLayoutMetrics = () => new(300, 240) });
        Assert.Equal("true,false,true,false", page.Title);
        var node = page.Document.GetElementById("target")!;
        Assert.Equal("red", page.GetComputedStyle(node)["background"]);
        var layout = new HtmlLayout();
        var result = layout.Get(page.Document, 0, 300, Measure, reducedMotion: page.PrefersReducedMotion);
        var frame = Frame(result);
        var target = Sample(frame, 1);
        Assert.Equal(0, target.Bounds.X);
        Assert.Equal(.5, Effects(frame, target).Opacity);
        page.PrefersReducedMotion = false;
        Assert.NotEqual("red", page.GetComputedStyle(node).GetValueOrDefault("background"));
        var normal = layout.Get(page.Document, 0, 300, Measure, reducedMotion: page.PrefersReducedMotion,
            animationTime: TimeSpan.FromSeconds(1));
        Assert.NotSame(result, normal);
        Assert.Equal(40, Sample(Frame(normal), 2).Bounds.X);
    }

    [Fact]
    public void VendorPrefixedTransformStyleAliasFeedsComputedTransform()
    {
        using var page = HtmlPage.Parse("""
            <style>#from-sheet { -webkit-transform: rotate(45deg); }</style>
            <div id="from-script" style="width:13px;height:128px"></div>
            <div id="from-sheet" style="width:13px;height:128px"></div>
            <script>
              const needle = document.getElementById('from-script');
              needle.style.WebkitTransform = 'translate(0px, 50px) rotate(45deg) translate(0px, -50px)';
              needle.style.WebkitTransformOrigin = '50px 50px';
            </script>
            """);

        var scriptTransform = page.GetComputedStyle(page.Document.GetElementById("from-script")!)["transform"];
        var sheetTransform = page.GetComputedStyle(page.Document.GetElementById("from-sheet")!)["transform"];
        Assert.StartsWith("matrix(", scriptTransform);
        Assert.StartsWith("matrix(", sheetTransform);
        Assert.DoesNotContain("-webkit-transform", page.Document.GetElementById("from-script")!.GetAttribute("style"));
    }

    [Theory]
    [InlineData(500, 320)]
    [InlineData(240, 240)]
    public void PercentageImageUsesCappedFlexItemAndAnimatesWithoutRelayout(double viewport, double size)
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0; display:flex; justify-content:center; align-items:center }
              div { position:relative; width:min(100%,320px); aspect-ratio:1; overflow:hidden }
              img { position:absolute; width:78%; left:50%; top:50%; transform:translate(-50%,-50%);
                    animation: drift 4s ease-in-out infinite }
              @keyframes drift {
                0%, 100% { transform:translate(-50%,-50%) rotate(-2deg) }
                50% { transform:translate(-40%,-50%) rotate(2deg) }
              }
            </style><div><img src='a'></div>
            """);
        var result = new HtmlLayout().Get(page.Document, page.Version, viewport, (_, _) => default,
            viewportHeight: 500, imageSize: _ => new Size(800, 400));
        var frame = new HtmlScrollFrame(result, new Rect(0, 0, viewport, 500), default);
        var region = Assert.Single(result.ScrollRegions);
        Assert.Equal(size, region.Port.Width);
        Assert.Equal(size, region.Port.Height);
        HtmlDrawItem Image() => Assert.Single(frame.VisibleItems(), x => x.Element.LocalName == "img");
        var start = Image();
        Assert.Equal(size * .78, start.LayoutBounds.Width, 6);
        Assert.Equal(size * .39, start.LayoutBounds.Height, 6);
        Assert.True(start.Bounds.Width > start.LayoutBounds.Width);
        frame.AnimationTime = TimeSpan.FromSeconds(2);
        var middle = Image();
        Assert.Equal(start.LayoutBounds, middle.LayoutBounds);
        Assert.Equal(size * .078, middle.Bounds.X - start.Bounds.X, 6);
        Assert.Equal(middle.Bounds, middle.ImageBounds);
        frame.AnimationTime = TimeSpan.FromSeconds(4);
        Assert.Equal(start.Bounds, Image().Bounds);
    }

    [Fact]
    public void PrefixedTransformDeclarationsAndCssomStyleAliasesUseStandardTransform()
    {
        using var page = HtmlPage.Parse("""
            <style>#from-sheet { -webkit-transform: rotate(45deg); }</style>
            <div id="from-script" style="width:13px;height:128px"></div>
            <div id="from-sheet" style="width:13px;height:128px"></div>
            <script>
              const needle = document.getElementById('from-script');
              needle.style.WebkitTransform = 'translate(0px, 50px) rotate(45deg) translate(0px, -50px)';
              needle.style.WebkitTransformOrigin = '50px 50px';
            </script>
            """);

        var scriptElement = page.Document.GetElementById("from-script")!;
        var sheetElement = page.Document.GetElementById("from-sheet")!;
        Assert.StartsWith("matrix(", page.GetComputedStyle(scriptElement)["transform"]);
        Assert.StartsWith("matrix(", page.GetComputedStyle(sheetElement)["transform"]);
        Assert.DoesNotContain("-webkit-transform", scriptElement.GetAttribute("style"));
    }

    [Fact]
    public void MirroredMotionReplacesBaseTransformAndMovesHitTargetUntilEnd()
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0 }
              div { width:40px; height:20px; transform:translateX(12px); animation: slide 2000ms linear }
              @keyframes slide {
                from { transform:translate(0,0) scaleX(1) }
                to { transform:translate(100px,0) scaleX(-1) }
              }
            </style><div id='target'></div>
            """);
        var result = new HtmlLayout().Get(page.Document, page.Version, 300, (_, _) => default);
        var frame = new HtmlScrollFrame(result, new Rect(0, 0, 300, 200), default);
        Rect Target() => Assert.Single(frame.VisibleItems(), x => x.Element.Id == "target").Bounds;
        Assert.Equal(0, Target().X);
        frame.AnimationTime = TimeSpan.FromSeconds(1.5);
        Assert.Equal(new Rect(85, 0, 20, 20), Target());
        Assert.Equal("target", frame.HitTest(new Point(86, 2))?.Element.Id);
        frame.AnimationTime = TimeSpan.FromSeconds(2);
        Assert.Equal(12, Target().X);
    }
}
