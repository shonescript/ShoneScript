namespace ShoneHtml.Tests;

public sealed class HtmlSchedulingTests
{
    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void OneFrameSnapshotsTimeAndCallbacksAndHonorsCancellation(JsEngineEnum engine)
    {
        var clock = new TestFrameClock();
        using var page = clock.Parse("""
            <script>
              const log = [];
              requestAnimationFrame(t => {
                log.push(t, document.timeline.currentTime);
                cancelAnimationFrame(cancelled);
                requestAnimationFrame(next => document.title += ':' + next);
              });
              const cancelled = requestAnimationFrame(() => log.push('bad'));
              requestAnimationFrame(t => {
                log.push(t, document.timeline.currentTime);
                document.title = log.join(',');
              });
            </script>
            """, engine);
        Assert.Equal(3, page.PendingAnimationFrameCount);
        clock.Tick(page, 16);
        Assert.Equal("16,16,16,16", page.Title);
        Assert.Equal(2, page.AnimationFrameCallbackCount);
        Assert.Equal(1, page.PendingAnimationFrameCount);
        page.PumpTasks();
        Assert.Equal("16,16,16,16", page.Title);
        clock.Tick(page, 32);
        Assert.Equal("16,16,16,16:32", page.Title);
        Assert.Equal(3, page.AnimationFrameCallbackCount);
        Assert.Equal(0, page.PendingAnimationFrameCount);
        Assert.Empty(clock.Frames);
    }

    [Fact]
    public void PerformanceClockAdvancesInsideCallbackWhileFrameTimestampStaysStable()
    {
        var clock = new TestFrameClock();
        using var page = clock.Parse("""
            <script>
              requestAnimationFrame(t => {
                const before = performance.now();
                for (let i = 0; i < 1000; i++) {}
                const after = performance.now();
                document.title = [t, document.timeline.currentTime, after > before].join('|');
              });
            </script>
            """);
        clock.Tick(page, 17);
        Assert.Equal("17|17|true", page.Title);
    }

    [Fact]
    public void FailureDoesNotDiscardTheRestOfTheFrame()
    {
        var clock = new TestFrameClock();
        using var page = clock.Parse("""
            <script>
              requestAnimationFrame(() => { throw new Error('frame'); });
              requestAnimationFrame(t => document.title = String(t));
            </script>
            """);
        clock.Now = TimeSpan.FromMilliseconds(17);
        clock.Frames.Dequeue()();
        clock.Now = TimeSpan.FromMilliseconds(22);
        page.PumpFrame();
        Assert.Single(clock.Errors);
        Assert.Equal("17", page.Title);
    }
}

internal sealed class TestFrameClock
{
    public Queue<Action> Frames { get; } = new();
    public List<HtmlScriptError> Errors { get; } = [];
    public TimeSpan Now { get; set; }

    public HtmlPage Parse(string html, JsEngineEnum engine = JsEngineEnum.ShoneJs)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            return HtmlPage.Parse(html, new()
            {
                FrameClock = () => Now, ScheduleFrame = Frames.Enqueue,
                ScriptEngine = engine, OnScriptError = Errors.Add
            });
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    public void Tick(HtmlPage page, int milliseconds)
    {
        Assert.Empty(Errors);
        Assert.Single(Frames);
        Now = TimeSpan.FromMilliseconds(milliseconds);
        Frames.Dequeue()();
        page.PumpFrame();
        Assert.Empty(Errors);
    }
}
