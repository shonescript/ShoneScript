using System.Diagnostics;
using AngleSharp.Dom;
using AwAUI;
using AwAUI.Platform;
using AwAUI.Text.Testing;
using AwAUI.UI;
using ShoneHtml.AwAUI;

namespace ShoneHtml.SiteCompare;

// Runs on the document owner thread. The UI timeline is deterministic; timers, I/O and
// the settle deadline deliberately keep running on wall time.
internal sealed class MeasurementFrames
{
    private readonly ManualUIClock _clock = new();
    private readonly Queue<Action> _callbacks = new();
    private readonly Dictionary<IElement, HtmlRendererPixels> _previous = new();
    private int _frames;
    private int _changedFrames;
    private int _comparedFrames;
    private int _quietFrames;
    private HtmlPage? _document;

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
        root.RunFrame();
        var elapsed = Stopwatch.StartNew();
        long version = -1;
        do
        {
            var page = view.Page;
            if (!ReferenceEquals(page, _document))
            {
                _document = page;
                _previous.Clear();
                _changedFrames = _comparedFrames = _quietFrames = 0;
                version = -1;
            }
            var count = _callbacks.Count;
            _clock.Advance(TimeSpan.FromMilliseconds(16));
            for (var i = 0; i < count; i++) _callbacks.Dequeue()();
            page.PumpFrame();
            root.RunFrame();
            _frames++;
            SampleCanvas(page);
            _quietFrames = page.Version == version && !page.HasPendingTasks && view.Browser?.IsLoading != true
                ? _quietFrames + 1 : 0;
            version = page.Version;
            // Give late CSR mutations another couple of turns, but never wait for an
            // infinite animation or a polling script to stop.
            if (_frames >= 3 && elapsed.ElapsedMilliseconds >= milliseconds &&
                (_quietFrames >= 2 || elapsed.ElapsedMilliseconds >= milliseconds + 250)) break;
            await Task.Delay(16);
        } while (true);
    }

    // Compare actual RGBA, not canvas count, command count or the number of nontransparent
    // pixels. Sample adjacent pairs in bounded bursts to avoid cloning large bitmaps at 60 Hz.
    private void SampleCanvas(HtmlPage page)
    {
        if (_frames > 4 && (_frames > 241 || _frames % 40 > 1)) return;
        var current = new Dictionary<IElement, HtmlRendererPixels>();
        var remaining = 16 * 1024 * 1024;
        var compared = false;
        var changed = false;
        foreach (var canvas in page.Document.QuerySelectorAll("canvas").Take(16))
        {
            var pixels = page.GetCanvasSnapshot(canvas);
            if (pixels is null || pixels.Rgba.Length > remaining) continue;
            remaining -= pixels.Rgba.Length;
            current.Add(canvas, pixels);
            if (!_previous.TryGetValue(canvas, out var old) || old.Width != pixels.Width || old.Height != pixels.Height) continue;
            compared = true;
            changed |= !old.Rgba.AsSpan().SequenceEqual(pixels.Rgba);
        }
        if (compared) _comparedFrames++;
        if (changed) _changedFrames++;
        _previous.Clear();
        if (_frames < 4 || _frames % 40 == 0)
            foreach (var entry in current) _previous.Add(entry.Key, entry.Value);
    }

    public void Record(HtmlBrowserView view, SiteMetrics result)
    {
        var page = view.Page;
        var surface = view.LayoutSurface;
        result.FramesAdvanced = _frames;
        result.FrameTimeMs = Now().TotalMilliseconds;
        result.QuietFrames = _quietFrames;
        result.RafCallbacks = page.AnimationFrameCallbackCount;
        result.PendingRaf = page.PendingAnimationFrameCount;
        result.CssAnimations = page.RunningCssAnimationCount;
        result.WaapiAnimations = page.RunningWaapiAnimationCount;
        result.CanvasFramesCompared = _comparedFrames;
        result.CanvasFramesChanged = _changedFrames;
        result.SvgInlineVisible = surface?.LastInlineSvgVisible ?? 0;
        result.SvgInlinePainted = surface?.LastInlineSvgPainted ?? 0;
        result.SvgInlineAnimated = surface?.LastInlineSvgAnimated ?? 0;
        result.SvgUnresolvedUses = surface?.LastInlineSvgUnresolvedUses ?? 0;
        var video = page.GetVideoDiagnostics();
        result.VideoCount = video.DomVideos;
        result.PostersDecoded = video.PostersDecoded;
        result.PostersPainted = surface?.LastVideoPostersPainted ?? 0;
        result.VideoFramesReady = video.VideoFramesReady;
        result.VideoFramesPainted = surface?.LastVideoFramesPainted ?? 0;
    }
}
