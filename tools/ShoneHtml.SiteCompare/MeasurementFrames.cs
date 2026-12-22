using System.Diagnostics;
using AngleSharp.Dom;
using AwAUI;
using AwAUI.Platform;
using AwAUI.Text.Testing;
using AwAUI.UI;
using ShoneHtml.AwAUI;

namespace ShoneHtml.SiteCompare;

// Wall-time policy independent of the virtual clock. Polling JS gets only a short
// catch-up; a real image backlog can extend it, never past the fixed hard deadline.
internal sealed class SettleWindow(int minimumMs)
{
    internal const int MaximumExtensionMs = 8_000;
    private long? _imagesDrainedAt = 0;

    internal bool ShouldFinish(long elapsedMs, bool visualReady, int quietFrames, int pendingImages)
    {
        if (elapsedMs < minimumMs) return false;
        if (elapsedMs >= minimumMs + MaximumExtensionMs) return true;
        if (pendingImages > 0)
        {
            _imagesDrainedAt = null;
            return false;
        }
        // Start the grace period when the owner has actually consumed the last
        // response: one expensive render may itself take longer than 250 ms.
        _imagesDrainedAt ??= elapsedMs;
        return visualReady && quietFrames >= 2 ||
            elapsedMs >= minimumMs + 1_000 && elapsedMs >= _imagesDrainedAt.Value + 250;
    }
}

// Runs on the document owner thread. Only the visual timeline can advance ahead
// of wall time. Timers, I/O and the settle deadline continue on their own clocks.
internal sealed class MeasurementFrames
{
    private readonly ManualUIClock _clock = new();
    private readonly Queue<Action> _callbacks = new();
    private readonly Dictionary<IElement, HtmlRendererPixels> _previous = new();
    private const double MinimumVirtualFrameTimeMs = 1024;
    private const double MaximumVirtualFrameTimeMs = 4000;
    private const int CanvasBytesPerSample = 4 * 1024 * 1024;
    private const int CanvasBytesPerRun = 32 * 1024 * 1024;
    private int _canvasBytesRemaining = CanvasBytesPerRun;
    private int _frames;
    private int _changedFrames;
    private int _comparedFrames;
    private int _comparableCanvasSamples;
    private long _changedCanvasPixels;
    private int _quietFrames;
    private double _wallSettleMs;
    private double _renderTotalMs, _renderMaxMs, _ownerTaskMaxMs, _observerTotalMs, _rafTotalMs;
    private int _longOwnerTasks, _observerTasks;
    private string? _ownerTaskMaxSource;
    private HtmlPage? _document;

    // Owner tasks can also run on the dispatcher between frames. Measure them separately
    // from RunFrame, without changing the visual clock or the settle criteria.
    public void RecordTask(HtmlOwnerTaskTiming timing)
    {
        var ms = timing.Duration.TotalMilliseconds;
        if (ms >= 50) _longOwnerTasks++;
        if (ms > _ownerTaskMaxMs)
        {
            _ownerTaskMaxMs = ms;
            // External script labels contain a URL in parentheses. Do not record query strings.
            var source = timing.Source;
            var start = source.IndexOf(" (", StringComparison.Ordinal);
            if (start >= 0 && source.EndsWith(')')) source = source[(start + 2)..^1];
            _ownerTaskMaxSource = Uri.TryCreate(source, UriKind.Absolute, out var uri)
                ? uri.Scheme is "http" or "https" ? Path.GetFileName(uri.AbsolutePath) : uri.Scheme
                : source;
        }
        if (timing.Source == "layout observers")
        {
            _observerTasks++;
            _observerTotalMs += ms;
        }
        else if (timing.Source == "requestAnimationFrame") _rafTotalMs += ms;
    }

    private void Render(UIRoot root)
    {
        var start = Stopwatch.GetTimestamp();
        root.RunFrame();
        var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        _renderTotalMs += ms;
        _renderMaxMs = Math.Max(_renderMaxMs, ms);
    }

    public UIRoot CreateRoot(int width, int height)
    {
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(width, height), 1);
        return new UIRoot { Pipeline = pipeline, Clock = _clock };
    }

    public TimeSpan Now() => _clock.Now;

    public void Schedule(Action callback)
    {
        // Cancelled requests may have released their JS timer slot before the next tick.
        if (_callbacks.Count >= 65_536) throw new InvalidOperationException("Frame queue limit exceeded.");
        _callbacks.Enqueue(callback);
    }

    public async Task SettleAsync(UIRoot root, HtmlBrowserView view, int milliseconds)
    {
        // Publish viewport geometry and establish CSS/SMIL time zero before the first rAF.
        var window = new SettleWindow(milliseconds);
        var elapsed = Stopwatch.StartNew();
        Render(root);
        long version = -1;
        var lastTickMs = 0d;
        do
        {
            var page = view.Page;
            if (!ReferenceEquals(page, _document))
            {
                _document = page;
                _previous.Clear();
                _changedFrames = _comparedFrames = _comparableCanvasSamples = _quietFrames = 0;
                _changedCanvasPixels = 0;
                version = -1;
            }
            // Slow layouts can miss many ideal 16 ms ticks. Advance visual time
            // without replaying every missed callback, and never change JS timer time.
            var wallMs = elapsed.Elapsed.TotalMilliseconds;
            var remaining = MaximumVirtualFrameTimeMs - _clock.Now.TotalMilliseconds;
            if (remaining > 0)
            {
                var step = Math.Clamp(wallMs - lastTickMs, 16, MinimumVirtualFrameTimeMs);
                var count = _callbacks.Count;
                _clock.Advance(TimeSpan.FromMilliseconds(Math.Min(step, remaining)));
                for (var i = 0; i < count; i++) _callbacks.Dequeue()();
                _frames++;
            }
            lastTickMs = wallMs;
            page.PumpFrame();
            Render(root);
            if (remaining > 0) SampleCanvas(page);
            var current = view.Page;
            var pendingImages = current.PendingImageRequests;
            _quietFrames = ReferenceEquals(page, current) && page.Version == version && pendingImages == 0 &&
                !page.HasPendingTasks && view.Browser?.IsLoading != true ? _quietFrames + 1 : 0;
            version = page.Version;
            var virtualTarget = _clock.Now.TotalMilliseconds >= MinimumVirtualFrameTimeMs;
            if (window.ShouldFinish(elapsed.ElapsedMilliseconds, _frames >= 3 && virtualTarget, _quietFrames, pendingImages)) break;
            // After the requested wall settle, give the visual timeline a short,
            // bounded catch-up without inserting another wall delay on every tick.
            if (elapsed.ElapsedMilliseconds < milliseconds || virtualTarget) await Task.Delay(16);
            else await Task.Yield();
        } while (true);
        _wallSettleMs = elapsed.Elapsed.TotalMilliseconds;
    }

    // Compare actual RGBA, not canvas count, command count or the number of nontransparent
    // pixels. Sample adjacent pairs in bounded bursts to avoid cloning large bitmaps at 60 Hz.
    private void SampleCanvas(HtmlPage page)
    {
        if ((_frames > 12 && _frames % 8 > 1) || _canvasBytesRemaining < 4) return;
        var current = new Dictionary<IElement, HtmlRendererPixels>();
        var remaining = Math.Min(CanvasBytesPerSample, _canvasBytesRemaining);
        var compared = false;
        var changed = false;
        foreach (var canvas in page.Document.QuerySelectorAll("canvas").Take(16))
        {
            var pixels = page.GetCanvasSnapshot(canvas, remaining);
            if (pixels is null) continue;
            remaining -= pixels.Rgba.Length;
            _canvasBytesRemaining -= pixels.Rgba.Length;
            current.Add(canvas, pixels);
            if (!_previous.TryGetValue(canvas, out var old) || old.Width != pixels.Width || old.Height != pixels.Height) continue;
            compared = true;
            _comparableCanvasSamples++;
            var oldPixels = old.Rgba.AsSpan();
            var newPixels = pixels.Rgba.AsSpan();
            var changedPixels = 0;
            for (var index = 0; index + 3 < oldPixels.Length; index += 4)
                if (!oldPixels.Slice(index, 4).SequenceEqual(newPixels.Slice(index, 4))) changedPixels++;
            _changedCanvasPixels += changedPixels;
            changed |= changedPixels > 0;
        }
        if (compared) _comparedFrames++;
        if (changed) _changedFrames++;
        _previous.Clear();
        if (_frames < 12 || _frames % 8 == 0)
            foreach (var entry in current) _previous.Add(entry.Key, entry.Value);
    }

    public void Record(HtmlBrowserView view, SiteMetrics result)
    {
        var page = view.Page;
        var surface = view.LayoutSurface;
        result.MediaDomMeasured = true;
        result.VisualMetricsMeasured = surface?.LastLayout is not null;
        result.FramesAdvanced = _frames;
        result.RenderTotalMs = _renderTotalMs;
        result.RenderMaxMs = _renderMaxMs;
        result.LongOwnerTasks = _longOwnerTasks;
        result.OwnerTaskMaxMs = _ownerTaskMaxMs;
        result.OwnerTaskMaxSource = _ownerTaskMaxSource;
        result.ObserverTasks = _observerTasks;
        result.ObserverTotalMs = _observerTotalMs;
        result.RafTotalMs = _rafTotalMs;
        result.FrameTimeMs = Now().TotalMilliseconds;
        result.MinimumVirtualFrameTimeReached = result.FrameTimeMs >= MinimumVirtualFrameTimeMs;
        result.SettleMs = _wallSettleMs;
        result.QuietFrames = _quietFrames;
        result.RafCallbacks = page.AnimationFrameCallbackCount;
        result.PendingRaf = page.PendingAnimationFrameCount;
        result.CssAnimations = page.RunningCssAnimationCount;
        result.WaapiAnimations = page.RunningWaapiAnimationCount;
        result.CanvasFramesCompared = _comparedFrames;
        result.CanvasFramesChanged = _changedFrames;
        result.CanvasCandidates = page.Document.QuerySelectorAll("canvas").Length;
        result.CanvasComparableSamples = _comparableCanvasSamples;
        result.CanvasChangedPixels = _changedCanvasPixels;
        result.SvgInlineVisible = surface?.LastInlineSvgVisible ?? 0;
        result.SvgInlinePainted = surface?.LastInlineSvgPainted ?? 0;
        result.SvgInlineAnimated = surface?.LastInlineSvgAnimated ?? 0;
        result.SvgUnresolvedUses = surface?.LastInlineSvgUnresolvedUses ?? 0;
        var video = page.GetVideoProvenanceDiagnostics();
        result.VideoCount = video.CurrentInitialParserVideos + video.CurrentNonInitialVideos;
        result.InitialParserVideos = video.CurrentInitialParserVideos;
        result.NonInitialVideos = video.CurrentNonInitialVideos;
        result.VideosPresentAtInitialScriptLoad = video.CurrentInitialScriptLoadVideos;
        result.PostersWithAttribute = video.CurrentVideosWithPosterAttribute;
        result.PosterRequestAttempts = video.CurrentVideosWithPosterRequestAttempt;
        result.PostersDecoded = video.CurrentVideosWithDecodedPoster;
        result.PostersPainted = surface?.LastVideoPostersPainted ?? 0;
        result.VideoFramesReady = video.CurrentVideosWithRealFrame;
        result.VideoFramesPainted = surface?.LastVideoFramesPainted ?? 0;
        // CreateRoot mounts a paint-only UIRoot, without the native media host and
        // dispatcher required for AwAUI snapshot capture from a decoded stream.
        result.VideoPlaybackMeasurement = "not measured (no native decoder)";
    }
}
