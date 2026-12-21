namespace ShoneHtml.Tests;

public sealed class HtmlAnimationsTests
{
    private static readonly JsEngineEnum[] Engines = [JsEngineEnum.ShoneJs, JsEngineEnum.ClearScriptV8, JsEngineEnum.Jaunt];

    private static HtmlPage Parse(JsEngineEnum engine, string html, List<HtmlScriptError> errors)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try { return HtmlPage.Parse(html, new() { ScriptEngine = engine, OnScriptError = errors.Add }); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    [Theory]
    [MemberData(nameof(EngineData))]
    public void ElementAnimateInterpolatesTracksAndComposesWithAuthorStyle(JsEngineEnum engine)
    {
        List<HtmlScriptError> errors = [];
        using var page = Parse(engine, """
            <div id=box style="opacity: 0.25; color: rgb(0, 0, 0)"></div>
            <script>
            const box = document.getElementById('box');
            const parts = [];
            const anim = box.animate([
              { opacity: 0, transform: 'translateY(20px)' },
              { opacity: 1, transform: 'translateY(0px)' }
            ], { duration: 1000, fill: 'both', easing: 'linear' });
            parts.push(anim instanceof Animation);
            parts.push(anim.effect instanceof KeyframeEffect);
            parts.push(anim.timeline === document.timeline);
            parts.push(typeof document.timeline.currentTime === 'number' && document.timeline.currentTime >= 0);
            parts.push(box.getAnimations().length, box.getAnimations()[0] === anim);
            parts.push(anim.playState);
            parts.push(anim.effect.target === box);
            anim.currentTime = 500;
            parts.push(box.style.opacity, box.style.transform, getComputedStyle(box).opacity, getComputedStyle(box).transform);
            box.style.backgroundColor = 'rgb(1, 2, 3)';
            box.setAttribute('style', box.getAttribute('style') + ' border-top-width: 2px;');
            parts.push(box.style.opacity, getComputedStyle(box).opacity, box.style.backgroundColor, box.style.borderTopWidth);
            anim.currentTime = 1000;
            parts.push(getComputedStyle(box).opacity, getComputedStyle(box).transform, anim.effect.getComputedTiming().duration);
            parts.push(box.getAttribute('style'));
            anim.cancel();
            parts.push(anim.playState, box.getAnimations().length, box.style.opacity, getComputedStyle(box).opacity, getComputedStyle(box).transform, box.style.backgroundColor, box.style.borderTopWidth);
            document.title = parts.join('|');
            </script>
            """, errors);
        Assert.Empty(errors);
        Assert.Equal(
            "true|true|true|true|1|true|running|true|0.25||0.5|matrix(1, 0, 0, 1, 0, 10)|" +
            "0.25|0.5|rgb(1, 2, 3)|2px|1|matrix(1, 0, 0, 1, 0, 0)|1000|" +
            "opacity: 0.25; color: rgb(0, 0, 0); background-color: rgb(1, 2, 3); border-top-width: 2px;|" +
            "idle|0|0.25|0.25|none|rgb(1, 2, 3)|2px",
            page.Title);
    }

    [Theory]
    [MemberData(nameof(EngineData))]
    public void AnimateFinishAndCancelNotifyHandlersAndPromises(JsEngineEnum engine)
    {
        List<HtmlScriptError> errors = [];
        using var page = Parse(engine, """
            <div id=box style="opacity: 0.25"></div>
            <script>
            const box = document.getElementById('box');
            let onfinish = false, finishListener = false, finishedPromise = false;
            const anim = box.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 500, fill: 'forwards' });
            const reportFinish = () => {
              if (!onfinish || !finishListener || !finishedPromise) return;
              box.dataset.finish = [onfinish, finishListener, finishedPromise, anim.playState, getComputedStyle(box).opacity].join(',');
            };
            anim.onfinish = () => { onfinish = true; reportFinish(); };
            anim.addEventListener('finish', () => { finishListener = true; reportFinish(); });
            anim.finished.then(value => { finishedPromise = value === anim; reportFinish(); });
            anim.finish();
            const anim2 = box.animate([{ opacity: 0.4 }, { opacity: 0.6 }], { duration: 500, fill: 'forwards' });
            anim2.currentTime = 250;
            box.dataset.beforeCancel = getComputedStyle(box).opacity;
            let cancelProperty = false, cancelListener = false, rejection = '';
            const report = () => {
              if (!cancelProperty || !cancelListener || !rejection) return;
              box.dataset.cancel = [cancelProperty, cancelListener, rejection, anim2.playState, getComputedStyle(box).opacity, box.getAnimations().length].join(',');
            };
            anim2.oncancel = () => { cancelProperty = true; report(); };
            anim2.addEventListener('cancel', () => { cancelListener = true; report(); });
            anim2.finished.catch(error => { rejection = error.name; report(); });
            anim2.cancel();
            box.dataset.author = box.style.opacity;
            </script>
            """, errors);
        Assert.Empty(errors);
        page.PumpTasks();
        Assert.Empty(errors);
        var box = page.Document.GetElementById("box")!;
        Assert.Equal("true,true,true,finished,1", box.GetAttribute("data-finish"));
        Assert.Equal("0.5", box.GetAttribute("data-before-cancel"));
        Assert.Equal("true,true,AbortError,idle,1,1", box.GetAttribute("data-cancel"));
        Assert.Equal("0.25", box.GetAttribute("data-author"));
        // The finished first animation keeps its forward fill; the cancelled second one is gone.
        Assert.Equal("opacity: 1;", box.GetAttribute("style"));
    }

    [Theory]
    [MemberData(nameof(EngineData))]
    public void AnimateAdvancesWithDocumentClockAndFinishes(JsEngineEnum engine)
    {
        List<HtmlScriptError> errors = [];
        using var page = Parse(engine, """
            <title>pending</title>
            <div id=box></div>
            <script>
            const box = document.getElementById('box');
            const anim = box.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 80, fill: 'both' });
            box.dataset.initial = getComputedStyle(box).opacity;
            anim.finished.then(() => { document.title = 'done:' + getComputedStyle(box).opacity; });
            </script>
            """, errors);
        Assert.Empty(errors);
        Assert.Equal("pending", page.Title);
        var box = page.Document.GetElementById("box")!;
        Assert.Equal("0", box.GetAttribute("data-initial"));
        for (var i = 0; i < 120 && page.Title == "pending"; i++)
        {
            Thread.Sleep(15);
            page.PumpTasks();
        }
        Assert.Empty(errors);
        Assert.Equal("done:1", page.Title);
    }

    [Theory]
    [MemberData(nameof(EngineData))]
    public void CurrentTimeBoundariesExposeComputedTimingAndPreserveImportantAuthorStyle(JsEngineEnum engine)
    {
        List<HtmlScriptError> errors = [];
        using var page = Parse(engine, """
            <div id=box style="opacity: 0 !important; color: red"></div>
            <script>
            const box = document.getElementById('box');
            const anim = box.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 100, fill: 'both' });
            anim.pause();
            anim.currentTime = 50;
            const computed = anim.effect.getComputedTiming();
            const mid = [anim.playState, Math.round(computed.localTime),
              Math.round(computed.progress * 100) / 100, anim.effect.getKeyframes().length,
              getComputedStyle(box).opacity].join(',');
            anim.currentTime = 100;
            document.title = [mid, anim.playState, anim.currentTime,
              anim.effect.getComputedTiming().localTime, box.getAttribute('style'),
              getComputedStyle(box).opacity].join('|');
            </script>
            """, errors);
        Assert.Empty(errors);
        Assert.Equal("paused,50,0.5,2,0|finished|100|100|opacity: 0 !important; color: red|0", page.Title);
    }

    [Theory]
    [MemberData(nameof(EngineData))]
    public void InfiniteAlternateAnimationAndKeyframeEffectConstructor(JsEngineEnum engine)
    {
        List<HtmlScriptError> errors = [];
        using var page = Parse(engine, """
            <div id=box></div>
            <script>
            const box = document.getElementById('box');
            const effect = new KeyframeEffect(box, [
              { opacity: 0, easing: 'linear' },
              { opacity: 1, easing: 'linear' }
            ], { duration: 100, iterations: Infinity, direction: 'alternate', fill: 'both' });
            const anim = new Animation(effect, document.timeline);
            const parts = [anim.playState, anim.effect === effect, effect.target === box];
            anim.play();
            anim.currentTime = 150;
            parts.push(anim.playState, getComputedStyle(box).opacity, effect.getComputedTiming().iterations === Infinity);
            anim.currentTime = 200;
            parts.push(getComputedStyle(box).opacity);
            anim.pause();
            anim.currentTime = 50;
            parts.push(anim.playState, getComputedStyle(box).opacity);
            anim.updatePlaybackRate(2);
            parts.push(anim.playbackRate);
            anim.cancel();
            const finite = box.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 100 });
            finite.currentTime = 25;
            finite.reverse();
            const reversed = finite.currentTime;
            parts.push(finite.playbackRate, finite.playState, Math.abs(reversed - 75) < 1 ? 'near75' : String(reversed));
            finite.cancel();
            document.title = parts.join('|');
            </script>
            """, errors);
        Assert.Empty(errors);
        Assert.Equal("idle|true|true|running|0.5|true|0|paused|0.5|2|-1|running|near75", page.Title);
    }

    [Theory]
    [MemberData(nameof(EngineData))]
    public void DocumentReportsCssAndWaapiAtTheSameFrameBoundary(JsEngineEnum engine)
    {
        var clock = new TestFrameClock();
        using var page = clock.Parse("""
            <style>@keyframes shift { to { transform:translateX(10px) } }
            #box { animation:shift 100ms linear }</style><div id=box></div>
            <script>
              const box = document.getElementById('box');
              const css = document.getAnimations()[0];
              const anim = box.animate([{opacity:0},{opacity:1}], 100);
              anim.onfinish = () => box.dataset.finished = 'yes';
              anim.finished.then(() => box.dataset.resolved = 'yes');
              requestAnimationFrame(t => {
                const all = document.getAnimations();
                document.title = [all.length, all.includes(css), all.includes(anim),
                  css.animationName, css.playState, css.effect.target === box,
                  css.currentTime, anim.currentTime, getComputedStyle(box).opacity].join('|');
                requestAnimationFrame(() => document.title += ':' + document.getAnimations().length);
              });
            </script>
            """, engine);
        clock.Tick(page, 50);
        Assert.Equal("2|true|true|shift|running|true|50|50|0.5", page.Title);
        Assert.Equal(1, page.RunningWaapiAnimationCount);
        Assert.Equal(1, page.RunningCssAnimationCount);
        clock.Tick(page, 100);
        Assert.EndsWith(":0", page.Title);
        Assert.Equal(0, page.RunningCssAnimationCount);
        Assert.Equal(0, page.RunningWaapiAnimationCount);
        Assert.Empty(clock.Frames);
        var box = page.Document.GetElementById("box")!;
        Assert.Equal("yes", box.GetAttribute("data-finished"));
        Assert.Equal("yes", box.GetAttribute("data-resolved"));
    }

    [Fact]
    public void PausedWaapiResumesAfterSchedulerStopsThenCancels()
    {
        var clock = new TestFrameClock();
        using var page = clock.Parse("""
            <div id=box></div><script>
            const box = document.getElementById('box');
            const anim = box.animate([{opacity:0},{opacity:1}], 100);
            anim.oncancel = () => document.title += 'cancel';
            anim.pause();
            box.onclick = () => anim.play();
            box.ondblclick = () => { anim.cancel(); anim.cancel(); };
            </script>
            """);
        clock.Tick(page, 20);
        Assert.Empty(clock.Frames);
        Assert.Equal(0, page.RunningWaapiAnimationCount);
        var box = page.Document.GetElementById("box")!;
        page.Click(box);
        clock.Tick(page, 70);
        Assert.Equal("opacity: 0.5;", box.GetAttribute("style"));
        page.DispatchEvent(box, "dblclick");
        // A second cancel before the queued cancel task is pumped must not enqueue another event.
        page.DispatchEvent(box, "dblclick");
        clock.Tick(page, 90);
        Assert.Equal("cancel", page.Title);
        Assert.Equal(0, page.RunningWaapiAnimationCount);
        Assert.Empty(clock.Frames);
    }

    public static TheoryData<JsEngineEnum> EngineData() => new(Engines);
}
