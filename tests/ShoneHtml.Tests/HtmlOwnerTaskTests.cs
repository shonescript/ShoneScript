using System.Collections.Concurrent;

namespace ShoneHtml.Tests;

public sealed class HtmlOwnerTaskTests
{
    [Fact]
    public void LongTaskYieldsToDispatcherBeforeNextTaskWithoutReordering()
    {
        var dispatcher = new Dispatcher();
        List<HtmlOwnerTaskTiming> timings = [];
        using var queue = new HtmlTaskQueue(dispatcher, default, (_, work) => work(), timings.Add);
        var order = "";
        queue.Post("first", () => { Thread.Sleep(15); order += "1"; });
        queue.Post("second", () => order += "2");
        dispatcher.RunNext();
        Assert.Equal("1", order);
        Assert.True(queue.HasPendingTasks);
        dispatcher.RunNext();
        Assert.Equal("12", order);
        Assert.False(queue.HasPendingTasks);
        Assert.Equal(["first", "second"], timings.Select(t => t.Source));
        Assert.Equal(2, timings[1].QueueDepth);
        Assert.True(timings[1].QueueDelay >= timings[0].Duration);
    }

    [Fact]
    public void ExplicitPumpDoesNotDuplicateOutstandingDispatcherNotification()
    {
        var dispatcher = new Dispatcher();
        using var queue = new HtmlTaskQueue(dispatcher, default, (_, work) => work());
        var count = 0;
        queue.Post("first", () => count++);
        queue.Pump();
        queue.Post("second", () => count++);
        Assert.Equal(1, dispatcher.Count);
        dispatcher.RunNext();
        Assert.Equal(2, count);
        Assert.Equal(0, dispatcher.Count);
    }

    private sealed class Dispatcher : SynchronizationContext
    {
        private readonly Queue<Action> _callbacks = [];
        public override void Post(SendOrPostCallback callback, object? state) => _callbacks.Enqueue(() => callback(state));
        public int Count => _callbacks.Count;
        public void RunNext() => _callbacks.Dequeue()();
    }

    [Fact]
    public async Task CanvasPngIsSynchronousAndImageResponsePublishesOnOwner()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        var timings = new ConcurrentQueue<(int Thread, HtmlOwnerTaskTiming Timing)>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new()
            {
                ScriptEngine = JsEngineEnum.Jaunt,
                OnScriptError = errors.Enqueue,
                OnOwnerTaskCompleted = timing =>
                {
                    timings.Enqueue((Environment.CurrentManagedThreadId, timing));
                    if (timing.Source == "image response") done.TrySetResult();
                }
            }
        });
        await browser.LoadHtmlAsync("""
            <canvas width="768" height="768"></canvas><img><script>
              const c = document.querySelector('canvas'), ctx = c.getContext('2d');
              ctx.fillStyle = '#ff0000'; ctx.fillRect(0, 0, 768, 768);
              const img = document.querySelector('img'), snapshot = c.toDataURL();
              img.onload = () => {
                ctx.drawImage(img, 0, 0);
                document.title += ':' + img.naturalWidth + ':' + ctx.getImageData(0, 767, 1, 1).data[0];
              };
              img.src = snapshot;
              ctx.clearRect(0, 0, 768, 768);
              document.title = typeof snapshot + ':' + snapshot.startsWith('data:image/png;base64,') + ':' + img.complete;
            </script>
            """);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        browser.Context.Send(_ =>
        {
            Assert.Empty(errors);
            Assert.Empty(browser.Page!.ResourceFailures);
            Assert.Equal("string:true:false:768:255", browser.Page.Title);
            Assert.All(timings, t => Assert.Equal(Environment.CurrentManagedThreadId, t.Thread));
            Assert.Contains(timings, t => t.Timing.Source == "image request");
        }, null);
    }

    [Fact]
    public async Task ConcurrentDataImagesShareOnePixelBudget()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var responses = 0;
        using var browser = new HtmlBrowser(new()
        {
            MaximumPageImagePixels = 2,
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { OnOwnerTaskCompleted = t =>
            {
                if (t.Source == "image response" && ++responses == 4) done.TrySetResult();
            }}
        });
        await browser.LoadHtmlAsync($$"""
            <body><script>
            for (let i = 0; i < 4; i++) {
              let img = new Image(); document.body.appendChild(img);
              img.src = 'data:image/webp;base64,{{HtmlRasterTests.Webp}}';
            }
            </script>
            """);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        browser.Context.Send(_ =>
        {
            var page = browser.Page!;
            Assert.Equal(2, page.Document.QuerySelectorAll("img").Count(img => page.GetImage(img) != null));
            Assert.Equal(2, page.ResourceFailures.Count);
            Assert.All(page.ResourceFailures, f => Assert.Equal(HtmlResourceFailureCategory.Budget, f.Category));
        }, null);
    }
}
