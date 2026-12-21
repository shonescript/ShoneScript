using AngleSharp.Dom;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Media;
using AwAUI.Platform;
using AwAUI.UI;
using ShoneHtml;
using UiDrawingSurface = AwAUI.UI.DrawingSurface;
using UiNode = AwAUI.UI.Node;
using UiRect = AwAUI.Rect;

namespace ShoneHtml.AwAUI;

/// <summary>Bridges bounded page media bytes to AwAUI.Media native players and positioned controls.</summary>
internal sealed class HtmlMediaHost : Component, IHtmlMediaHost
{
    private readonly HtmlPage _page;

    public HtmlMediaHost(HtmlPage page) => _page = page ?? throw new ArgumentNullException(nameof(page));
    // The controller's SuspendToSnapshotAsync falls back to Poster and returns only a bool.
    // Observe the controller-owned instance instead, without opening another player or URL.
    private sealed class SnapshotBackend(MediaBackend backend) : MediaBackend
    {
        public override string Name => backend.Name;
        public override MediaCapabilities Capabilities => backend.Capabilities;
        public override MediaPresentationMode PresentationMode => backend.PresentationMode;
        public MediaPlayerInstance? Player { get; private set; }

        public override async Task<MediaPlayerInstance> CreatePlayerAsync(MediaKind kind, WindowImpl? hostWindow,
            MediaCreationOptions options, IMediaPlayerEvents events, CancellationToken ct)
        {
            var player = await backend.CreatePlayerAsync(kind, hostWindow, options, events, ct).ConfigureAwait(false);
            if (!ct.IsCancellationRequested) Player = player;
            return player;
        }
    }

    private sealed class Session(HtmlMedia media, HtmlMediaHost owner) : IDisposable
    {
        public HtmlMedia Media { get; } = media;
        public MediaController Controller { get; } = new(media.Element.LocalName == "video" ? MediaKind.Video : MediaKind.Audio);
        public MemoryStream? Stream { get; private set; }
        public Rect Bounds { get; set; }
        public bool Visible { get; set; }
        public SnapshotBackend? Backend { get; private set; }
        public bool ShowPoster => Media.VideoFrame is null && Poster is { IsDisposed: false };
        private readonly CancellationTokenSource _lifetime = new();
        private bool _capturing;
        private double? _lastCaptureTime;
        public bool PlacedThisFrame { get; set; }
        public Rect Clip { get; set; }
        public VideoStretch Stretch { get; set; } = VideoStretch.Uniform;
        public string? ObjectFit { get; set; }
        public Bitmap? Poster { get; private set; }
        private byte[]? _posterBytes;
        private bool _disposed;

        public void Open()
        {
            if (_disposed || Media.Bytes is not { Length: > 0 } bytes) return;
            Stream?.Dispose();
            Stream = new MemoryStream(bytes, writable: false);
            Controller.Volume = Media.Volume;
            Controller.IsMuted = Media.Muted;
            if (Media.Element.LocalName == "video")
            {
                SetPoster();
                // Headless supplies only simulated snapshots. Android's TextureView.Bitmap can
                // return an empty view before decoding. Neither proves a decoded video frame.
                if (MediaRegistry.DefaultBackend is { } backend and not HeadlessMediaBackend &&
                    !OperatingSystem.IsAndroid() && backend.Capabilities.HasFlag(MediaCapabilities.SnapshotCapture))
                    Backend = new SnapshotBackend(backend);
            }
            Subscribe();
            Controller.Open(MediaSource.FromStream(Stream, Media.ContentType, $"shone-media-{Guid.NewGuid():N}"));
            if (Media.CurrentTime > 0 && double.IsFinite(Media.CurrentTime))
                Controller.Seek(TimeSpan.FromSeconds(Media.CurrentTime));
            if (!Media.Paused) Controller.Play();
        }

        public bool UpdatePoster()
        {
            if (_disposed || Media.Element.LocalName != "video") return false;
            return SetPoster();
        }

        private bool SetPoster()
        {
            var pixels = owner._page.ImageState(Media.Element).Pixels;
            var bytes = pixels?.Rgba;
            if (bytes is null || ReferenceEquals(bytes, _posterBytes) || pixels is null)
            {
                if (bytes is null && _posterBytes is not null)
                {
                    Poster?.Dispose();
                    Poster = null;
                    _posterBytes = null;
                    Controller.Poster = null!;
                    return true;
                }
                return false;
            }
            var next = Bitmap.FromRgbaUnpremultiplied(bytes, new PixelSize(pixels.Width, pixels.Height), PixelFormat.Rgba8888);
            Poster?.Dispose();
            Poster = next;
            _posterBytes = bytes;
            Controller.Poster = next;
            return true;
        }

        private void Subscribe()
        {
            Controller.StateChanged += StateChanged;
            Controller.PositionChanged += PositionChanged;
            Controller.DurationChanged += DurationChanged;
            Controller.VideoSizeChanged += VideoSizeChanged;
            Controller.Completed += Completed;
            Controller.ErrorOccurred += ErrorOccurred;
        }

        private void Unsubscribe()
        {
            Controller.StateChanged -= StateChanged;
            Controller.PositionChanged -= PositionChanged;
            Controller.DurationChanged -= DurationChanged;
            Controller.VideoSizeChanged -= VideoSizeChanged;
            Controller.Completed -= Completed;
            Controller.ErrorOccurred -= ErrorOccurred;
        }

        private bool Current => !_disposed && owner.IsCurrent(this);
        private void StateChanged(MediaStateChangedEventArgs e)
        {
            if (!Current) return;
            if (e.CurrentState == MediaPlaybackState.Playing)
            {
                Media.ReportPlaying();
            }
            else if (e.CurrentState == MediaPlaybackState.Paused) Media.ReportPaused();
            else if (e.CurrentState == MediaPlaybackState.Error) Media.ReportError();
            ReportVolume();
            if (e.CurrentState is MediaPlaybackState.Ready or MediaPlaybackState.Playing or MediaPlaybackState.Paused)
                TryCaptureFrame();
            owner.Invalidate();
        }
        private void PositionChanged(MediaPositionChangedEventArgs e)
        {
            if (!Current) return;
            ReportVolume();
            Media.ReportMetadata(e.Duration.TotalSeconds, Controller.VideoSize.Width, Controller.VideoSize.Height);
            Media.ReportTime(e.Position.TotalSeconds);
            TryCaptureFrame();
        }

        private void TryCaptureFrame()
        {
            if (!Current || _capturing || Backend?.Player is not { } player ||
                Media.ContentType.StartsWith("audio/", StringComparison.Ordinal) ||
                Controller.State is not (MediaPlaybackState.Ready or MediaPlaybackState.Playing or MediaPlaybackState.Paused) ||
                owner.Root?.Host?.Dispatcher is not { } dispatcher) return;
            var time = Controller.Position.TotalSeconds;
            if (_lastCaptureTime == time) return;
            _capturing = true;
            _ = CaptureAsync(_lifetime.Token);

            async Task CaptureAsync(CancellationToken token)
            {
                Bitmap? captured = null;
                try { captured = await player.CaptureSnapshotAsync(token).ConfigureAwait(false); }
                catch (Exception error) when (error is not OutOfMemoryException) { /* Optional backend capability. */ }
                if (token.IsCancellationRequested) { captured?.Dispose(); return; }
                if (dispatcher.CheckAccess()) Complete();
                else dispatcher.Post(Complete);

                void Complete()
                {
                    _capturing = false;
                    if (captured is null || ReferenceEquals(captured, Poster)) return;
                    var first = Media.VideoFrame is null;
                    if (!Current || !ReferenceEquals(Backend?.Player, player) || !Media.ReportVideoFrame(captured, time))
                    {
                        captured.Dispose();
                        return;
                    }
                    _lastCaptureTime = time;
                    if (first) owner.Invalidate();
                }
            }
        }
        private void DurationChanged(TimeSpan duration)
        {
            if (!Current) return;
            ReportVolume();
            Media.ReportMetadata(duration.TotalSeconds, Controller.VideoSize.Width, Controller.VideoSize.Height);
        }

        private void ReportVolume()
        {
            if (Current) Media.ReportVolume(Controller.Volume, Controller.IsMuted);
        }
        private void VideoSizeChanged(MediaVideoSizeChangedEventArgs e)
        {
            if (!Current) return;
            Media.ReportMetadata(Controller.Duration.TotalSeconds, e.Size.Width, e.Size.Height);
            TryCaptureFrame();
        }
        private void Completed()
        {
            if (Current) Media.ReportEnded();
        }
        private void ErrorOccurred(MediaErrorEventArgs e)
        {
            if (Current) Media.ReportError();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Unsubscribe();
            _lifetime.Cancel();
            _lifetime.Dispose();
            Controller.Dispose();
            Stream?.Dispose();
            Stream = null;
            Poster?.Dispose();
            Poster = null;
        }
    }

    private readonly Dictionary<IElement, Session> _sessions = new(ReferenceEqualityComparer.Instance);
    private bool _attached;
    private bool _disposed;

    protected override void OnMount() => AttachIfAvailable();

    // A navigated document can call play() before its first visual tree is
    // mounted. The controller queues commands until the audio/video node mounts.
    internal void AttachIfAvailable()
    {
        _disposed = false;
        if (_attached || MediaRegistry.DefaultBackend is null) return;
        _page.AttachMediaHost(this);
        _attached = ReferenceEquals(_page.MediaHost, this);
    }

    protected override void OnUnmount() => Release();

    internal void Release()
    {
        if (_disposed) return;
        _disposed = true;
        if (_attached) _page.DetachMediaHost(this);
        _attached = false;
        foreach (var session in _sessions.Values) session.Dispose();
        _sessions.Clear();
    }

    public bool CanPlayType(string mime)
    {
        var type = mime.Split(';', 2)[0].Trim().ToLowerInvariant();
        if (MediaRegistry.DefaultBackend is not { } backend) return false;
        var capability = type.StartsWith("video/", StringComparison.Ordinal) ? MediaCapabilities.Video :
            type.StartsWith("audio/", StringComparison.Ordinal) ? MediaCapabilities.Audio : MediaCapabilities.None;
        if (capability == MediaCapabilities.None || !backend.Capabilities.HasFlag(capability)) return false;
        // Return true only for container families the Windows/native backends expose in 0.2.25.
        var codecs = mime.Contains(';') ? mime[(mime.IndexOf(';') + 1)..].Trim() : "";
        if (codecs.Length > 0 && (!codecs.StartsWith("codecs=\"", StringComparison.OrdinalIgnoreCase) || !codecs.EndsWith('"'))) return false;
        var codecList = codecs.Length == 0 ? Array.Empty<string>() : codecs[8..^1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (type is "audio/mpeg" or "audio/wav" or "audio/x-wav") return codecList.Length == 0;
        if (type == "audio/aac") return codecList.Length == 0;
        if (type == "audio/mp4") return codecList.Length == 0 || codecList.All(c => c.StartsWith("mp4a.40.", StringComparison.OrdinalIgnoreCase));
        if (type == "video/mp4") return codecList.Length == 0 || codecList.All(c => c.StartsWith("avc1.", StringComparison.OrdinalIgnoreCase) || c.StartsWith("mp4a.40.", StringComparison.OrdinalIgnoreCase));
        if (type == "video/quicktime") return codecList.Length == 0 || codecList.All(c => c.StartsWith("avc1.", StringComparison.OrdinalIgnoreCase));
        return false;
    }

    public void Command(HtmlMedia media, HtmlMediaCommand command)
    {
        if (_disposed) return;
        switch (command)
        {
            case HtmlMediaCommand.Open:
                Close(media.Element);
                if (media.Bytes is not { Length: > 0 } || MediaRegistry.DefaultBackend is null) return;
                if (_sessions.Count >= 8)
                {
                    media.ReportError();
                    return;
                }
                var session = new Session(media, this);
                _sessions.Add(media.Element, session);
                session.Open();
                Invalidate();
                break;
            case HtmlMediaCommand.Play:
                if (Find(media) is { } play) play.Controller.Play();
                break;
            case HtmlMediaCommand.Pause:
                if (Find(media) is { } pause) pause.Controller.Pause();
                break;
            case HtmlMediaCommand.Seek:
                if (Find(media) is { } seek && double.IsFinite(media.CurrentTime))
                    seek.Controller.Seek(TimeSpan.FromSeconds(Math.Max(0, media.CurrentTime)));
                break;
            case HtmlMediaCommand.Volume:
                if (Find(media) is { } volume)
                {
                    volume.Controller.Volume = media.Volume;
                    volume.Controller.IsMuted = media.Muted;
                }
                break;
            case HtmlMediaCommand.Close:
                Close(media.Element);
                break;
        }
    }

    /// <summary>Positions an active media control in the current scrolled surface viewport.</summary>
    internal void Place(IElement element, Rect bounds, Rect clip, string? objectFit)
    {
        if (_disposed || !_sessions.TryGetValue(element, out var session)) return;
        if (session.UpdatePoster()) Invalidate();
        if (!bounds.IsFinite || bounds.IsEmpty)
        {
            if (session.Visible)
            {
                session.Visible = false;
                Invalidate();
            }
            return;
        }
        session.PlacedThisFrame = true;
        var stretch = objectFit switch
        {
            "cover" => VideoStretch.UniformToFill,
            "fill" => VideoStretch.Fill,
            "none" => VideoStretch.None,
            "scale-down" => session.Media.VideoWidth > bounds.Width || session.Media.VideoHeight > bounds.Height
                ? VideoStretch.Uniform : VideoStretch.None,
            _ => VideoStretch.Uniform
        };
        if (session.Bounds == bounds && session.Clip == clip && session.Stretch == stretch && session.ObjectFit == objectFit && session.Visible) return;
        session.Bounds = bounds;
        session.Clip = clip;
        session.Stretch = stretch;
        session.ObjectFit = objectFit;
        session.Visible = true;
        Invalidate();
    }

    internal void EndFrame()
    {
        foreach (var session in _sessions.Values)
        {
            if (!session.PlacedThisFrame && session.Visible)
            {
                session.Visible = false;
                Invalidate();
            }
            session.PlacedThisFrame = false;
        }
    }

    internal bool TryGetOverlayBounds(IElement element, out Rect bounds)
    {
        if (_sessions.TryGetValue(element, out var session) && session.Visible)
        {
            bounds = session.Bounds;
            return true;
        }
        bounds = default;
        return false;
    }

    private Session? Find(HtmlMedia media) => _sessions.TryGetValue(media.Element, out var session) && ReferenceEquals(session.Media, media) ? session : null;
    private bool IsCurrent(Session session) => _sessions.TryGetValue(session.Media.Element, out var current) && ReferenceEquals(current, session);

    private void Close(IElement element)
    {
        if (!_sessions.Remove(element, out var session)) return;
        session.Dispose();
        Invalidate();
    }

    protected override UiNode Build()
    {
        var children = new NodeList();
        foreach (var session in _sessions.Values)
        {
            var box = session.Bounds;
            var style = session.Visible
                ? FormattableString.Invariant($"position:absolute;left:{box.X}px;top:{box.Y}px;width:{box.Width}px;height:{box.Height}px;min-width:0;min-height:0;pointer-events:auto;clip-path:inset({Math.Max(0, session.Clip.Y - box.Y)}px {Math.Max(0, box.Right - session.Clip.Right)}px {Math.Max(0, box.Bottom - session.Clip.Bottom)}px {Math.Max(0, session.Clip.X - box.X)}px);")
                : "display:none;";
            if (session.Media.Element.LocalName == "video")
            {
                children.Add(new Video
                {
                    Key = session.Media.Element,
                    Controller = session.Controller,
                    ShowControls = session.Media.Element.HasAttribute("controls"),
                    Backend = session.Backend,
                    SuppressNativeView = !session.Visible || session.ShowPoster ||
                        session.Media.VideoFrame is null && session.Media.Paused,
                    Stretch = session.Stretch,
                    Poster = session.Poster,
                    Style = style,
                });
                if (session.Visible && session.ShowPoster)
                {
                    var posterHeight = Math.Max(0, box.Height - (session.Media.Element.HasAttribute("controls") ? 42.4f : 0));
                    children.Add(new UiDrawingSurface
                    {
                        Key = (session.Media.Element, "poster"),
                        Style = FormattableString.Invariant($"position:absolute;left:{box.X}px;top:{box.Y}px;width:{box.Width}px;height:{posterHeight}px;pointer-events:none;z-index:2;clip-path:inset({Math.Max(0, session.Clip.Y - box.Y)}px {Math.Max(0, box.Right - session.Clip.Right)}px {Math.Max(0, box.Y + posterHeight - session.Clip.Bottom)}px {Math.Max(0, session.Clip.X - box.X)}px);"),
                        Draw = context =>
                        {
                            if (session.Visible && session.ShowPoster && session.Poster is { } current)
                                HtmlAwAUILayoutSurface.PaintImage(context.DrawingContext, current,
                                    new UiRect(0, 0, context.ContentBox.Width, context.ContentBox.Height), session.ObjectFit);
                        },
                    });
                }
            }
            else
            {
                children.Add(new Audio
                {
                    Key = session.Media.Element,
                    Controller = session.Controller,
                    ShowControls = session.Media.Element.HasAttribute("controls"),
                    Title = session.Media.Element.GetAttribute("title") ?? "",
                    Style = style,
                });
            }
        }
        return new Div
        {
            Key = "shone-html-media-overlay",
            Style = "position:absolute;left:0;top:0;width:100%;height:100%;overflow:hidden;pointer-events:none;",
            Children = children,
        };
    }
}
