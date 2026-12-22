using System.Buffers.Binary;
using Sdcb.SimdCodecs.Abstractions;
using Sdcb.SimdCodecs.Gif;
using Sdcb.SimdCodecs.Png;
using Sdcb.SimdCodecs.Webp;
using static ShoneHtml.Tests.BrowserHttpFixture;

namespace ShoneHtml.Tests;

public sealed class HtmlImageAnimationTests
{
    // Each successive frame changes only one pixel. In particular frame 2 must
    // retain frame 1's green pixel, even for a delta rectangle in the file.
    private static readonly byte[][] Frames =
    [
        [255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255],
        [255, 0, 0, 255, 0, 255, 0, 255, 255, 0, 0, 255],
        [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255]
    ];
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    private static byte[] Encode(string type, int plays = 2, int count = 3, int firstDelay = 50)
    {
        var frames = Enumerable.Range(0, count).Select(i => new GifAnimationFrame(Frames[i % 3],
            TimeSpan.FromMilliseconds(i == 0 ? firstDelay : 50 + (i % 3) * 30))).ToArray();
        switch (type)
        {
            case "gif":
                return GifEncoder.EncodeAnimation(frames, 3, 1, 4, new() { LoopCount = plays });
            case "apng":
                var png = new PngAnimationEncoder(3, 1, new() { LoopCount = plays });
                foreach (var frame in frames) png.AddFrame(frame.Pixels.Span, PixelFormat.Rgba32, frame.Duration);
                return png.Encode();
            case "webp":
                var webp = new WebpAnimationEncoder(3, 1, new() { LoopCount = plays, Mode = WebpAnimationMode.Lossless });
                foreach (var frame in frames) webp.AddFrame(frame.Pixels.Span, PixelFormat.Rgba32, frame.Duration);
                return webp.Encode();
            default: throw new ArgumentOutOfRangeException(nameof(type));
        }
    }

    [Theory]
    [InlineData("gif")]
    [InlineData("apng")]
    [InlineData("webp")]
    public void CompositesSequentialFramesAndStopsAfterTwoPlays(string type)
    {
        var bytes = Encode(type);
        Assert.Equal(Frames[0], HtmlImageDecoder.Decode(bytes)!.Rgba);
        using var decoded = HtmlImageDecoder.Open(bytes, default, null, 3, out var exceeded);
        Assert.False(exceeded);
        Assert.NotNull(decoded);
        using var animation = Assert.IsType<HtmlImageAnimation>(decoded.TakeAnimation());
        for (var i = 0; i < 6; i++)
        {
            var pixels = i == 0 ? decoded.Pixels : animation.Next(default);
            Assert.NotNull(pixels);
            Assert.Equal(Frames[i % 3], pixels.Rgba);
            Assert.Equal(TimeSpan.FromMilliseconds(50 + i % 3 * 30), animation.Duration);
        }
        Assert.Null(animation.Next(default));
        Assert.Equal(Frames[0], decoded.Pixels.Rgba);
    }

    [Fact]
    public void GifWithoutLoopExtensionPlaysOnceAndZeroDelayIsClamped()
    {
        var bytes = Encode("gif", plays: 1, firstDelay: 0);
        Assert.Equal(-1, bytes.AsSpan().IndexOf("NETSCAPE2.0"u8));
        using var decoded = HtmlImageDecoder.Open(bytes, default, null, 3, out _);
        using var animation = decoded!.TakeAnimation()!;
        Assert.Equal(TimeSpan.FromMilliseconds(100), animation.Duration);
        Assert.Equal(Frames[1], animation.Next(default)!.Rgba);
        Assert.Equal(Frames[2], animation.Next(default)!.Rgba);
        Assert.Null(animation.Next(default));
    }

    [Fact]
    public void GifZeroLoopCountMeansInfiniteButMissingExtensionMeansOnce()
    {
        using var decoded = HtmlImageDecoder.Open(Encode("gif", plays: 0), default, null, 3, out _);
        using var animation = decoded!.TakeAnimation()!;
        for (var i = 1; i <= 8; i++)
            Assert.Equal(Frames[i % 3], animation.Next(default)!.Rgba);

        using var finite = HtmlImageDecoder.Open(Encode("gif", plays: 1), default, null, 3, out _);
        using var once = finite!.TakeAnimation()!;
        Assert.Equal(Frames[1], once.Next(default)!.Rgba);
        Assert.Equal(Frames[2], once.Next(default)!.Rgba);
        Assert.Null(once.Next(default));
    }

    [Fact]
    public void InfiniteAnimationHonorsDecodeCancellationAndPixelBudget()
    {
        var bytes = Encode("apng", plays: 0);
        Assert.Null(HtmlImageDecoder.Decode(bytes, maximumPixels: 2));
        using var decoded = HtmlImageDecoder.Open(bytes, default, null, 3, out _);
        using var animation = decoded!.TakeAnimation()!;
        for (var i = 1; i < 14; i++) Assert.Equal(Frames[i % 3], animation.Next(default)!.Rgba);
        var canceled = new CancellationToken(canceled: true);
        Assert.Throws<OperationCanceledException>(() => animation.Next(canceled));
        Assert.Throws<OperationCanceledException>(() => HtmlImageDecoder.Decode(bytes, canceled));
    }

    [Fact]
    public async Task PageReportsExcessiveFrameAndCycleBudgetsBeforePlayback()
    {
        var many = Encode("gif", count: HtmlImageAnimation.MaximumFrames + 1);
        var large = Encode("gif", count: 10);
        // Valid tiny GIF subrectangles on a large logical screen.
        BinaryPrimitives.WriteUInt16LittleEndian(large.AsSpan(6), 3000);
        BinaryPrimitives.WriteUInt16LittleEndian(large.AsSpan(8), 2500);
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.Disabled });
        await browser.LoadHtmlAsync($"<img src='data:image/gif;base64,{Convert.ToBase64String(many)}'>" +
            $"<img src='data:image/gif;base64,{Convert.ToBase64String(large)}'>");
        var page = browser.Page!;
        Assert.Equal(2, page.ResourceFailures.Count);
        Assert.All(page.ResourceFailures, failure => Assert.Equal(HtmlResourceFailureCategory.Budget, failure.Category));
        Assert.All(page.Document.QuerySelectorAll("img"), element => Assert.Null(page.GetImageSnapshot(element)));
    }

    [Fact]
    public async Task DuplicateImagesShareClockAndOnlyInvalidatePaint()
    {
        var source = "data:image/apng;base64," + Convert.ToBase64String(Encode("apng"));
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.Disabled, MaximumPageResources = 2 });
        await browser.RunAsync(async () =>
        {
            await browser.LoadHtmlAsync($"<img src='{source}'><img src='{source}'>");
            var page = browser.Page!;
            Assert.Empty(page.ResourceFailures);
            var images = page.Document.QuerySelectorAll("img");
            var playback = Assert.IsType<HtmlPage.ImagePlayback>(page.ImageState(images[0]).Playback);
            Assert.Same(playback, page.ImageState(images[1]).Playback);
            var first = page.GetImageSnapshot(images[0])!;
            var version = page.Version;
            var changed = 0;
            var paints = new List<(SynchronizationContext?, HtmlRendererPixels?)>();
            page.Changed += () => changed++;
            page.BackgroundReady += () => paints.Add((SynchronizationContext.Current, page.GetImageSnapshot(images[1])));
            await playback.Completion.WaitAsync(Timeout);
            Assert.Equal(0, changed);
            Assert.Equal(version, page.Version);
            Assert.Equal(5, paints.Count);
            Assert.Equal(0, page.ActiveImagePlaybackCount);
            for (var i = 0; i < paints.Count; i++)
            {
                Assert.Same(browser.Context, paints[i].Item1);
                Assert.Equal(Frames[(i + 1) % 3], paints[i].Item2!.Rgba);
            }
            Assert.Equal(Frames[0], first.Rgba);
            Assert.Equal(Frames[2], page.GetImageSnapshot(images[0])!.Rgba);
        });
    }

    [Fact]
    public async Task ScriptSourceSwapCancelsInfinitePlaybackAndPreservesCanvasSnapshot()
    {
        var source = "data:image/gif;base64," + Convert.ToBase64String(Encode("gif", plays: 0));
        using var browser = new HtmlBrowser(new() { EnableTrustedScripts = true });
        await browser.LoadHtmlAsync($$"""
            <img id=img><canvas width=3 height=1></canvas><button>replace</button>
            <script>
              const img = document.getElementById('img');
              img.onload = () => {
                if (img.naturalWidth === 3) document.querySelector('canvas').getContext('2d').drawImage(img, 0, 0);
                document.title += img.naturalWidth;
              };
              document.querySelector('button').onclick = () => { img.src = 'data:image/webp;base64,{{HtmlRasterTests.Webp}}'; };
              img.src = '{{source}}';
            </script>
            """);
        var page = browser.Page!;
        var painted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var replaced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        page.BackgroundReady += () => painted.TrySetResult();
        page.Changed += () => { if (page.Title == "31") replaced.TrySetResult(); };
        await painted.Task.WaitAsync(Timeout);
        var image = page.ImageState(page.Document.GetElementById("img")!);
        var playback = Assert.IsType<HtmlPage.ImagePlayback>(image.Playback);
        await page.ActivateAsync(page.Document.QuerySelector("button")!);
        await replaced.Task.WaitAsync(Timeout);
        await playback.Completion.WaitAsync(Timeout);
        Assert.Null(image.Playback);
        Assert.Equal(1, image.NaturalWidth);
        Assert.Equal(Convert.FromBase64String(HtmlRasterTests.Webp), image.Bytes);
        Assert.Equal(Frames[0], page.GetCanvasSnapshot(page.Document.QuerySelector("canvas")!)!.Rgba);
        Assert.Equal(0, page.ActiveImagePlaybackCount);
    }

    [Fact]
    public async Task RemovingTheLastImageConsumerStopsItsPlayback()
    {
        var source = "data:image/gif;base64," + Convert.ToBase64String(Encode("gif", plays: 0));
        using var browser = new HtmlBrowser(new() { EnableTrustedScripts = true });
        await browser.LoadHtmlAsync($$"""
            <button id=remove>remove</button><img id=image>
            <script>
              const image = document.getElementById('image');
              image.src = '{{source}}';
              document.getElementById('remove').onclick = () => image.remove();
            </script>
            """);
        var page = browser.Page!;
        var imageElement = page.Document.GetElementById("image")!;
        var painted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        page.BackgroundReady += () => painted.TrySetResult();
        await painted.Task.WaitAsync(Timeout);
        var state = page.ImageState(imageElement);
        var playback = Assert.IsType<HtmlPage.ImagePlayback>(state.Playback);
        Assert.Equal(1, page.ActiveImagePlaybackCount);
        await page.ActivateAsync(page.Document.GetElementById("remove")!);
        await playback.Completion.WaitAsync(Timeout);
        Assert.Null(imageElement.Parent);
        Assert.Equal(0, page.ActiveImagePlaybackCount);
    }

    [Fact]
    public async Task ActivePlaybackLimitRetainsStillsAndCancelledSlotIsReleased()
    {
        var sources = Enumerable.Range(0, HtmlPage.MaximumActiveImagePlaybacks + 1)
            .Select(index => "data:image/apng;base64," + Convert.ToBase64String(Encode("apng", plays: 0, firstDelay: 5000 + index)))
            .ToArray();
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.Disabled,
            MaximumPageResources = sources.Length });
        await browser.LoadHtmlAsync(string.Join("", sources.Select(source => $"<img src='{source}'>")));
        var page = browser.Page!;
        Assert.Equal(HtmlPage.MaximumActiveImagePlaybacks, page.ActiveImagePlaybackCount);
        Assert.All(page.Document.QuerySelectorAll("img"), element => Assert.NotNull(page.GetImageSnapshot(element)));
        var first = page.Document.QuerySelectorAll("img")[0];
        var playback = Assert.IsType<HtmlPage.ImagePlayback>(page.ImageState(first).Playback);
        await browser.RunAsync(() =>
        {
            first.Remove();
            page.MarkDirty();
            page.PublishChanges();
            return Task.CompletedTask;
        });
        await playback.Completion.WaitAsync(Timeout);
        Assert.Equal(HtmlPage.MaximumActiveImagePlaybacks - 1, page.ActiveImagePlaybackCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PendingImageRequestsSpanQueueTransferAndOwnerDelivery(bool validImage)
    {
        var clock = new TestFrameClock();
        var payload = validImage ? HtmlRasterTests.Webp : "AAAA";
        using var page = clock.Parse($"""
            <img id=target><script>
              const target = document.getElementById('target');
              target.src = 'data:image/webp;base64,AAAA';
              target.src = 'data:image/webp;base64,{payload}';
              const lazy = new Image();
              lazy.loading = 'lazy';
              lazy.src = 'data:image/webp;base64,{payload}';
            </script>
            """);
        var image = page.Document.GetElementById("target")!;
        Assert.Empty(clock.Errors);
        Assert.Equal(1, page.PendingImageRequests); // superseded and deferred sources do not count
        Assert.Same(page.ResourceTransfers, page.ImageTransfers);
        var slots = page.ImageTransfers.CurrentCount;
        for (var i = 0; i < slots; i++) Assert.True(page.ImageTransfers.Wait(0));
        page.PumpFrame();
        Assert.False(page.HasPendingTasks);
        Assert.Equal(1, page.PendingImageRequests); // waiting for a transfer slot
        page.ImageTransfers.Release(slots);
        Assert.True(SpinWait.SpinUntil(() => page.HasPendingTasks, Timeout));
        Assert.False(page.HasDecodedImage(image));
        Assert.Equal(1, page.PendingImageRequests); // response posted but not applied
        page.PumpFrame();
        Assert.Equal(0, page.PendingImageRequests);
        Assert.Equal(validImage, page.HasDecodedImage(image));
        Assert.Equal(validImage ? 0 : 1, page.ResourceFailures.Count);
    }

    [Fact]
    public void PendingImageRequestsClearOnLateDeferralAndThrowingErrorHandler()
    {
        var clock = new TestFrameClock();
        using var page = clock.Parse("""
            <script>
              const lazy = new Image();
              lazy.src = 'data:image/webp;base64,AAAA';
              lazy.loading = 'lazy';
              const broken = new Image();
              broken.onerror = () => { throw new Error('image error handler'); };
              broken.src = 'unsupported:broken';
            </script>
            """);
        Assert.Equal(2, page.PendingImageRequests);
        page.PumpFrame();
        Assert.Equal(0, page.PendingImageRequests);
        Assert.Equal(HtmlResourceFailureCategory.InvalidAddress, Assert.Single(page.ResourceFailures).Category);
        Assert.Equal("error", Assert.Single(clock.Errors).Source);
    }

    [Fact]
    public void PendingImageRequestsCancelWhenReplacedOrPageStopsBeforeDispatch()
    {
        var clock = new TestFrameClock();
        using var page = clock.Parse("""
            <img id=target><script>
              document.getElementById('target').src = 'data:image/webp;base64,AAAA';
            </script>
            """);
        var slots = page.ImageTransfers.CurrentCount;
        for (var i = 0; i < slots; i++) Assert.True(page.ImageTransfers.Wait(0));
        page.PumpFrame();
        Assert.Equal(1, page.PendingImageRequests);
        var script = page.Document.CreateElement("script");
        var host = page.ScriptHost!;
        host.RunInlineScript(script, "document.getElementById('target').removeAttribute('src');", 1);
        Assert.Equal(0, page.PendingImageRequests);
        page.ImageTransfers.Release(slots);
        host.RunInlineScript(script, "document.getElementById('target').src = 'data:image/webp;base64,AAAA';", 2);
        Assert.Equal(1, page.PendingImageRequests);
        page.Stop();
        Assert.Equal(0, page.PendingImageRequests);
        Assert.Empty(clock.Errors);
    }

    [Fact]
    public async Task LazyImageWaitsForViewportWhileEagerImageLoadsImmediately()
    {
        var eagerRequests = 0;
        var lazyRequests = 0;
        var farRectRequests = 0;
        var pixel = Convert.FromBase64String(HtmlRasterTests.Webp);
        await using var server = new BrowserHttpFixture(request => request.Target switch
        {
            "/" => Response.Text("<img id='near' src='/eager' loading='eager'><img id='far' src='/lazy' loading='lazy'>"),
            "/eager" => CountEager(),
            "/lazy" => CountLazy(),
            _ => new Response("text/plain", [])
        });

        Response CountEager() { Interlocked.Increment(ref eagerRequests); return new Response("image/webp", pixel); }
        Response CountLazy() { Interlocked.Increment(ref lazyRequests); return new Response("image/webp", pixel); }
        var scrollY = 0d;
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            MaximumPageResources = 4,
            GetLayoutMetrics = () => new(100, 100, ScrollY: scrollY),
            GetBoundingClientRect = element =>
            {
                if (element.Id == "near") return new(0, 10, 10, 10);
                Interlocked.Increment(ref farRectRequests);
                return new(0, 500 - scrollY, 10, 10);
            }
        });
        await browser.NavigateAsync(server.Root);
        Assert.Equal(1, Volatile.Read(ref eagerRequests));
        Assert.Equal(0, Volatile.Read(ref lazyRequests));
        var page = browser.Page!;
        Assert.Equal(8, page.ImageTransfers.CurrentCount);
        Assert.Equal(4, page.ResourceTransfers.CurrentCount);
        Assert.Equal(0, page.PendingImageRequests);
        await browser.RunAsync(() =>
        {
            page.PumpFrame();
            return Task.CompletedTask;
        });
        var checksAfterLoad = Volatile.Read(ref farRectRequests);
        await browser.RunAsync(() =>
        {
            for (var i = 0; i < 20; i++) page.PumpFrame();
            return Task.CompletedTask;
        });
        Assert.Equal(checksAfterLoad, Volatile.Read(ref farRectRequests));
        await browser.RunAsync(() =>
        {
            scrollY = 450;
            page.ReportSurfaceMetrics(new(100, 100, ScrollY: 450));
            page.PumpTasks();
            return Task.CompletedTask;
        });
        await WaitUntil(() => Volatile.Read(ref lazyRequests) == 1);
        Assert.Equal(1, Volatile.Read(ref lazyRequests));
    }

    [Fact]
    public async Task InnerHtmlLoadsDynamicEagerAndDefaultImagesExactlyOnce()
    {
        var eagerRequests = 0;
        var defaultRequests = 0;
        var pixel = Convert.FromBase64String(HtmlRasterTests.Webp);
        await using var server = new BrowserHttpFixture(request => request.Target switch
        {
            "/" => Response.Text("<div id='target'></div><script>document.getElementById('target').innerHTML = \"<img src='/default'><img loading='eager' src='/eager'>\";</script>"),
            "/default" => CountDefault(),
            "/eager" => CountEager(),
            _ => new Response("text/plain", [])
        });
        Response CountDefault() { Interlocked.Increment(ref defaultRequests); return new Response("image/webp", pixel); }
        Response CountEager() { Interlocked.Increment(ref eagerRequests); return new Response("image/webp", pixel); }
        using var browser = new HtmlBrowser(new() { EnableTrustedScripts = true, MaximumPageResources = 4 });
        await browser.NavigateAsync(server.Root);
        await WaitUntil(() => Volatile.Read(ref defaultRequests) == 1 && Volatile.Read(ref eagerRequests) == 1);
        Assert.Equal(1, Volatile.Read(ref defaultRequests));
        Assert.Equal(1, Volatile.Read(ref eagerRequests));
    }

    [Fact]
    public async Task DynamicLazySourceSwapAndRemovalDoNotConsumeRequestSlots()
    {
        var requested = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var pixel = Convert.FromBase64String(HtmlRasterTests.Webp);
        var html = """
            <button id=promote>promote</button>
            <script>
              const image = new Image();
              image.id = 'far';
              image.loading = 'LaZy';
              image.src = '/stale';
              document.body.appendChild(image);
              image.setAttribute('src', '/final');
              const discarded = new Image();
              discarded.loading = 'lazy';
              discarded.src = '/discarded';
              document.body.appendChild(discarded);
              discarded.remove();
              document.getElementById('promote').onclick = () => { image.loading = 'eager'; };
              document.title = String(image.complete);
            </script>
            """;
        await using var server = new BrowserHttpFixture(request =>
        {
            if (request.Target == "/") return Response.Text(html);
            requested.Enqueue(request.Target);
            return new Response("image/webp", pixel);
        });
        using var browser = new HtmlBrowser(new()
        {
            EnableTrustedScripts = true,
            MaximumPageResources = 1,
            GetLayoutMetrics = () => new(100, 100),
            GetBoundingClientRect = _ => new(0, 1000, 10, 10)
        });
        await browser.NavigateAsync(server.Root);
        var page = browser.Page!;
        Assert.Equal("false", page.Title);
        Assert.Empty(requested);
        var image = page.Document.GetElementById("far")!;
        Assert.True(page.IsImageDeferred(image));
        await page.ActivateAsync(page.Document.GetElementById("promote")!);
        await WaitUntil(() => !requested.IsEmpty);
        Assert.Equal("/final", Assert.Single(requested));
        Assert.False(page.IsImageDeferred(image));
    }

    [Fact]
    public async Task JauntObserverInsertionPromotesOnlyConnectedNearImagesWithoutAnExtraPump()
    {
        var requested = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var pixel = Convert.FromBase64String(HtmlRasterTests.Webp);
        await using var server = new BrowserHttpFixture(request =>
        {
            if (request.Target == "/") return Response.Text("""
                <div id=grid></div>
                <script>
                  const grid = document.getElementById('grid');
                  new IntersectionObserver((entries, observer) => {
                    if (!entries[0].isIntersecting) return;
                    observer.disconnect();
                    for (const id of ['near', 'far']) {
                      const img = new Image(160, 100);
                      img.id = id;
                      img.loading = 'lazy';
                      img.src = '/stale';
                      grid.appendChild(img);
                      img.src = '/' + id;
                    }
                  }).observe(grid);
                </script>
                """);
            requested.Enqueue(request.Target);
            return new Response("image/webp", pixel);
        });
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.Jaunt },
            MaximumPageResources = 1,
            GetLayoutMetrics = () => new(1280, 900),
            GetBoundingClientRect = e => new(0, e.Id == "far" ? 1323 : 40, 160, 100)
        });
        await browser.NavigateAsync(server.Root);
        var page = browser.Page!;
        var decoded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await browser.RunAsync(() =>
        {
            void Check()
            {
                if (page.Document.GetElementById("near") is { } near && page.HasDecodedImage(near)) decoded.TrySetResult();
            }
            page.Changed += Check;
            Check();
            return Task.CompletedTask;
        });
        await decoded.Task.WaitAsync(Timeout);
        Assert.Equal("/near", Assert.Single(requested));
        Assert.True(page.IsImageDeferred(page.Document.GetElementById("far")!));
        Assert.Empty(page.ResourceFailures);
    }

    [Fact]
    public async Task LazyDataImageDecodesOnlyAfterLayoutProvidesItsBox()
    {
        using var browser = new HtmlBrowser(new()
        {
            EnableTrustedScripts = true,
            GetLayoutMetrics = () => new(100, 100)
        });
        await browser.LoadHtmlAsync($"<img loading='lazy' src='data:image/webp;base64,{HtmlRasterTests.Webp}'>");
        var page = browser.Page!;
        var image = Assert.Single(page.Document.QuerySelectorAll("img"));
        Assert.Null(page.GetImageSnapshot(image));
        Assert.True(page.IsImageDeferred(image));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await browser.RunAsync(() =>
        {
            page.Changed += () => { if (page.GetImageSnapshot(image) is not null) ready.TrySetResult(); };
            page.LayoutBoxes = new Dictionary<AngleSharp.Dom.IElement, HtmlDomRect> { [image] = new(0, 0, 0, 0) };
            return Task.CompletedTask;
        });
        await ready.Task.WaitAsync(Timeout);
        Assert.False(page.IsImageDeferred(image));
        Assert.Equal(1, page.GetImageSnapshot(image)!.Width);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Image request did not arrive.");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task DirectImageNavigationDoesNotRefetchAndPageDisposalStopsPlayback()
    {
        var requests = 0;
        var bytes = Encode("webp", plays: 0);
        await using var server = new BrowserHttpFixture(_ =>
        {
            Interlocked.Increment(ref requests);
            return new Response("image/webp", bytes);
        });
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess, ScriptOptions = new() { EnableScripts = false } });
        await browser.NavigateAsync(server.Root);
        var page = browser.Page!;
        var state = page.ImageState(Assert.Single(page.Document.QuerySelectorAll("img")));
        var playback = Assert.IsType<HtmlPage.ImagePlayback>(state.Playback);
        var painted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        page.BackgroundReady += () => painted.TrySetResult();
        await painted.Task.WaitAsync(Timeout);
        await browser.RunAsync(() => { page.Dispose(); return Task.CompletedTask; });
        var final = state.Pixels;
        await playback.Completion.WaitAsync(Timeout);
        Assert.Same(final, state.Pixels);
        Assert.Equal(1, requests);
    }
}
