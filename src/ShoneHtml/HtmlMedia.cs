using AngleSharp.Dom;
using AwAUI.Graphics;

namespace ShoneHtml;

// The adapter receives a bounded, already fetched resource. Never open CurrentSrc in a player.
internal interface IHtmlMediaHost
{
    bool CanPlayType(string mime);
    void Command(HtmlMedia media, HtmlMediaCommand command);
}

internal enum HtmlMediaCommand { Open, Play, Pause, Seek, Volume, Close }

internal sealed class HtmlMedia(HtmlPage page, IElement element)
{
    private CancellationTokenSource? _request;
    private CancellationTokenSource? _posterRequest;
    private string? _poster;
    private string[] _sources = [];
    private int _sourceIndex;
    private bool _selected;
    private bool _mutedDirty;
    private bool _playing;
    private bool _metadata;
    private bool _failed;
    private bool _seeking;
    private int _generation;
    private readonly List<Action<string?>> _pendingPlay = [];
    private Bitmap? _videoFrame;
    private double _frameTime;
    private bool _framePresented;
    private long _presentedFrames;
    private int _nextFrameCallback;
    private readonly Dictionary<int, Action<int, int, double, long>> _frameCallbacks = [];

    internal IElement Element { get; } = element;
    internal string CurrentSrc { get; private set; } = "";
    internal byte[]? Bytes { get; private set; }
    internal string ContentType { get; private set; } = "";
    internal bool Paused { get; private set; } = true;
    internal bool Ended { get; private set; }
    internal bool Muted { get; private set; } = element.HasAttribute("muted");
    internal double Volume { get; private set; } = 1;
    internal double Duration { get; private set; } = double.NaN;
    internal double CurrentTime { get; private set; }
    internal int VideoWidth { get; private set; }
    internal int VideoHeight { get; private set; }
    internal bool Connected { get; private set; }
    internal bool PosterRequestAttempted { get; private set; }
    internal Bitmap? VideoFrame => _videoFrame is { IsDisposed: false } ? _videoFrame : null;
    internal int ReadyState => VideoFrame is not null ? 2 : _metadata ? 1 : 0;

    // Ownership transfers only on success. The player must supply decoded pixels, never a
    // poster, playback position, native handle or size notification in lieu of the frame.
    internal bool ReportVideoFrame(Bitmap frame, double mediaTime)
    {
        if (_failed || Bytes is null || Element.LocalName != "video" || page.Lifetime.IsCancellationRequested ||
            frame.IsDisposed || frame.Width <= 0 || frame.Height <= 0 || (long)frame.Width * frame.Height > HtmlRaster.MaximumImagePixels ||
            !double.IsFinite(mediaTime) || mediaTime < 0) return false;
        if (ReferenceEquals(frame, _videoFrame)) return true;
        var first = VideoFrame is null;
        _videoFrame?.Dispose();
        _videoFrame = frame;
        _frameTime = mediaTime;
        _framePresented = false;
        if (first)
        {
            if (VideoWidth == 0) ReportMetadata(Duration, frame.Width, frame.Height);
            Notify("loadeddata");
        }
        page.MarkCanvasDirty(); // Pixel-only update; no relayout on each subsequent frame.
        page.PublishChanges();
        return true;
    }

    internal int RequestVideoFrameCallback(Action<int, int, double, long> callback)
    {
        if (_frameCallbacks.Count >= 64) return 0;
        _frameCallbacks.Add(++_nextFrameCallback, callback);
        return _nextFrameCallback;
    }

    internal void CancelVideoFrameCallback(int id) => _frameCallbacks.Remove(id);

    internal void VideoFramePainted()
    {
        if (_framePresented || VideoFrame is not { } frame) return;
        _framePresented = true;
        var count = ++_presentedFrames;
        if (_frameCallbacks.Count == 0 || page.ScriptHost is not { } host) return;
        var (width, height, time, generation) = (frame.Width, frame.Height, _frameTime, _generation);
        foreach (var id in _frameCallbacks.Keys.ToArray())
            host.QueueMediaTask(() =>
            {
                if (_generation == generation && _frameCallbacks.Remove(id, out var callback))
                    callback(width, height, time, count);
            });
    }

    private void ClearVideoFrame()
    {
        if (_videoFrame is null) return;
        _videoFrame.Dispose();
        _videoFrame = null;
        _presentedFrames = 0;
        page.MarkCanvasDirty();
    }

    internal bool CanPlayType(string type) => page.MediaHost is { } host &&
        HtmlPage.IsMediaType(type) && host.CanPlayType(type.Trim());

    private IEnumerable<string> SelectSources()
    {
        if (Element.GetAttribute("src") is { } src)
        {
            if (page.MediaAddress(src) is { } direct) yield return direct;
            yield break;
        }
        foreach (var child in Element.Children)
        {
            if (child is not { NamespaceUri: "http://www.w3.org/1999/xhtml", LocalName: "source" } || child.GetAttribute("src") is not { } candidate) continue;
            if (child.GetAttribute("type")?.Trim() is { Length: > 0 } type && !CanPlayType(type)) continue;
            if (page.MediaAddress(candidate) is { } address) yield return address;
        }
    }

    internal void Sync(bool reload = false)
    {
        if (page.Lifetime.IsCancellationRequested || Element.Owner != page.Document) return;
        Connected = Element.IsConnected();
        if (!_mutedDirty) SetVolume(Volume, Element.HasAttribute("muted"));
        if (Connected && Element.LocalName == "video")
        {
            var poster = page.MediaAddress(Element.GetAttribute("poster"), poster: true);
            if (_poster != poster)
            {
                Cancel(ref _posterRequest);
                _poster = poster;
                PosterRequestAttempted = false;
                var image = page.ImageState(Element);
                image.Reset();
                if (poster is not null)
                {
                    _posterRequest = CancellationTokenSource.CreateLinkedTokenSource(page.Lifetime);
                    PosterRequestAttempted = page.RequestMedia(poster, poster: true, _posterRequest.Token, resource =>
                    {
                        if (resource is null || page.DecodePageImage(resource, page.Lifetime) is not { } pixels) return;
                        image.Load(resource.Bytes, pixels, poster);
                        page.MarkDirty();
                        page.PublishChanges();
                    });
                }
            }
        }
        if (page.MediaHost is null) return;
        var sources = SelectSources().Distinct(StringComparer.Ordinal).Take(48).ToArray();
        if (!reload && _selected && sources.AsSpan().SequenceEqual(_sources)) return;
        var initialTime = _request is null && !reload ? CurrentTime : 0;
        ResetPlayback();
        CurrentTime = initialTime;
        _sources = sources;
        _selected = true;
        if (sources.Length == 0)
        {
            if (Element.HasAttribute("src") || Element.Children.Any(child => child.LocalName == "source")) ReportError();
            return;
        }
        Notify("loadstart");
        OpenNext();
        if (Element.HasAttribute("autoplay") && Connected && !_failed) Play();
    }

    private void OpenNext()
    {
        Cancel(ref _request);
        CurrentSrc = _sources[_sourceIndex++];
        _request = CancellationTokenSource.CreateLinkedTokenSource(page.Lifetime);
        var token = _request.Token;
        page.RequestMedia(CurrentSrc, poster: false, token, resource =>
        {
            if (resource?.ContentType is not { } type || !CanPlayType(type)) { ReportError(); return; }
            Bytes = resource.Bytes;
            ContentType = type.Split(';', 2)[0].Trim().ToLowerInvariant();
            Send(HtmlMediaCommand.Open);
            if (!token.IsCancellationRequested && !Paused && !_failed) Send(HtmlMediaCommand.Play);
        });
    }

    private void Notify(string name)
    {
        var generation = _generation;
        page.ScriptHost?.QueueMediaTask(() =>
        {
            if (_generation == generation) page.DispatchEvent(Element, name, bubbles: false);
        });
    }

    private void Send(HtmlMediaCommand command)
    {
        if (Bytes is not null) page.MediaHost?.Command(this, command);
    }

    internal void Play(Action<string?>? completed = null)
    {
        Sync();
        if (page.MediaHost is null || _failed || CurrentSrc.Length == 0 || page.Lifetime.IsCancellationRequested)
        {
            completed?.Invoke("NotSupportedError");
            return;
        }
        if (_playing) { completed?.Invoke(null); return; }
        if (completed is not null)
        {
            if (_pendingPlay.Count >= 64) { completed("AbortError"); return; }
            _pendingPlay.Add(completed);
        }
        if (!Paused) return;
        if (Ended) Seek(0);
        Paused = false;
        Notify("play");
        Send(HtmlMediaCommand.Play);
    }

    private void FinishPlay(string? error)
    {
        if (_pendingPlay.Count == 0) return;
        var pending = _pendingPlay.ToArray();
        _pendingPlay.Clear();
        if (page.Lifetime.IsCancellationRequested) return;
        page.ScriptHost?.QueueMediaTask(() =>
        {
            foreach (var complete in pending) complete(error);
        });
    }

    internal void ReportPlaying()
    {
        if (_playing || _failed || Bytes is null) return;
        if (Paused) Notify("play");
        Paused = Ended = false;
        _playing = true;
        Notify("playing");
        FinishPlay(null);
    }

    internal void Pause()
    {
        if (Paused) return;
        ReportPaused();
        Send(HtmlMediaCommand.Pause);
    }

    internal void ReportPaused()
    {
        if (Paused) return;
        Paused = true;
        _playing = false;
        FinishPlay("AbortError");
        Notify("pause");
    }

    internal void ReportEnded()
    {
        if (Ended || _failed || Bytes is null) return;
        if (Element.HasAttribute("loop"))
        {
            Seek(0);
            Send(HtmlMediaCommand.Play);
            return;
        }
        if (double.IsFinite(Duration)) ReportTime(Duration);
        ReportPaused();
        Ended = true;
        Notify("ended");
    }

    internal void ReportError()
    {
        if (_failed) return;
        Send(HtmlMediaCommand.Close);
        ClearVideoFrame();
        Bytes = null;
        ContentType = "";
        if (!_metadata && _sourceIndex < _sources.Length)
        {
            OpenNext();
            return;
        }
        _failed = Paused = true;
        _playing = false;
        FinishPlay("NotSupportedError");
        Notify("error");
        page.PublishChanges();
    }

    internal void ReportMetadata(double duration, int width = 0, int height = 0)
    {
        if (_failed) return;
        if (duration >= 0 && Duration != duration)
        {
            Duration = duration;
            Notify("durationchange");
        }
        if (!_metadata)
        {
            _metadata = true;
            Notify("loadedmetadata");
        }
        if (Element.LocalName != "video" || width <= 0 || height <= 0 || (VideoWidth, VideoHeight) == (width, height)) return;
        (VideoWidth, VideoHeight) = (width, height);
        page.MarkDirty();
        page.PublishChanges();
    }

    internal void Seek(double seconds)
    {
        CurrentTime = Math.Clamp(seconds, 0, double.IsFinite(Duration) ? Duration : TimeSpan.MaxValue.TotalSeconds - 1);
        Ended = false;
        if (Bytes is null) return;
        _seeking = true;
        Notify("seeking");
        Send(HtmlMediaCommand.Seek);
    }

    internal void ReportTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || (CurrentTime == seconds && !_seeking)) return;
        CurrentTime = seconds;
        Notify("timeupdate");
        if (_seeking) { _seeking = false; Notify("seeked"); }
    }

    internal void SetMuted(bool muted)
    {
        _mutedDirty = true;
        SetVolume(Volume, muted);
    }

    internal void SetVolume(double volume, bool muted)
    {
        if (UpdateVolume(volume, muted)) Send(HtmlMediaCommand.Volume);
    }

    internal void ReportVolume(double volume, bool muted)
    {
        var changedMute = Muted != muted;
        if (UpdateVolume(volume, muted) && changedMute) _mutedDirty = true;
    }

    private bool _volumeChangeQueued;

    private bool UpdateVolume(double volume, bool muted)
    {
        if (!double.IsFinite(volume) || volume is < 0 or > 1 || (Volume == volume && Muted == muted)) return false;
        (Volume, Muted) = (volume, muted);
        // Volume belongs to the element, not the current source. Publish its latest
        // value once, leaving room for further changes made by the listener itself.
        if (!_volumeChangeQueued && page.ScriptHost is { } host)
        {
            _volumeChangeQueued = true;
            if (!host.QueueMediaTask(() =>
            {
                _volumeChangeQueued = false;
                page.DispatchEvent(Element, "volumechange", bubbles: false);
            })) _volumeChangeQueued = false;
        }
        return true;
    }

    private static void Cancel(ref CancellationTokenSource? request)
    {
        request?.Cancel();
        request?.Dispose();
        request = null;
    }

    internal void ResetPlayback()
    {
        Cancel(ref _request);
        Send(HtmlMediaCommand.Close);
        _generation++;
        ClearVideoFrame();
        FinishPlay("AbortError");
        Bytes = null;
        ContentType = CurrentSrc = "";
        _sources = [];
        _sourceIndex = 0;
        Paused = true;
        Ended = _selected = _metadata = _playing = _failed = _seeking = false;
        Duration = double.NaN;
        CurrentTime = 0;
        if (VideoWidth != 0) page.MarkDirty();
        VideoWidth = VideoHeight = 0;
    }

    internal void Disconnect()
    {
        Connected = false;
        _frameCallbacks.Clear();
        Cancel(ref _posterRequest);
        if (_poster is not null) page.ImageState(Element).Reset();
        _poster = null;
        ResetPlayback();
    }
}
