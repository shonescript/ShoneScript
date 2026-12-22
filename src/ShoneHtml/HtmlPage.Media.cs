using System.Runtime.CompilerServices;
using AngleSharp.Dom;

namespace ShoneHtml;

/// <summary>Current HTML video elements in this document, including elements outside the viewport.
/// A decoded poster and a backend-supplied video frame are independent, not mutually exclusive.</summary>
public readonly record struct HtmlVideoDiagnostics(int DomVideos, int PostersDecoded, int VideoFramesReady);

/// <summary>Current video elements classified by parser and initial-script-load snapshots.
/// The script-load count is current membership from the post-load snapshot, or null if no such snapshot was taken.</summary>
public readonly record struct HtmlVideoProvenanceDiagnostics(
    int CurrentInitialParserVideos,
    int CurrentNonInitialVideos,
    int CurrentVideosWithPosterRequestAttempt,
    int CurrentVideosWithDecodedPoster,
    int CurrentVideosWithRealFrame,
    int? CurrentInitialScriptLoadVideos,
    int CurrentVideosWithPosterAttribute);

public sealed partial class HtmlPage
{
    private readonly ConditionalWeakTable<IElement, object> _initialParserVideos = new();
    private readonly ConditionalWeakTable<IElement, object> _initialScriptLoadVideos = new();
    private static readonly object VideoSnapshotMember = new();
    private bool _initialScriptLoadVideosCaptured;

    /// <summary>Reads video state without selecting sources, starting playback or allocating players.</summary>
    public HtmlVideoDiagnostics GetVideoDiagnostics()
    {
        int videos = 0, posters = 0, frames = 0;
        foreach (var element in Document.QuerySelectorAll("video"))
        {
            if (element.NamespaceUri != "http://www.w3.org/1999/xhtml") continue;
            videos++;
            if (GetPixels(element) is { Width: > 0, Height: > 0 }) posters++;
            if (_media.TryGetValue(element, out var media) && media.VideoFrame is not null) frames++;
        }
        return new(videos, posters, frames);
    }

    /// <summary>Reports current-DOM video provenance and observed poster/frame state.
    /// Initial-parser and post-initial-script-load membership are captured weakly; all current counts
    /// exclude removed elements.</summary>
    public HtmlVideoProvenanceDiagnostics GetVideoProvenanceDiagnostics()
    {
        int initial = 0, nonInitial = 0, requests = 0, posters = 0, frames = 0, scriptLoad = 0, posterAttributes = 0;
        foreach (var element in Document.QuerySelectorAll("video"))
        {
            if (element.NamespaceUri != "http://www.w3.org/1999/xhtml") continue;
            if (_initialParserVideos.TryGetValue(element, out _)) initial++;
            else nonInitial++;
            if (_initialScriptLoadVideos.TryGetValue(element, out _)) scriptLoad++;
            if (element.HasAttribute("poster")) posterAttributes++;
            if (_media.TryGetValue(element, out var media))
            {
                if (media.PosterRequestAttempted) requests++;
                if (media.VideoFrame is not null) frames++;
            }
            if (GetPixels(element) is { Width: > 0, Height: > 0 }) posters++;
        }
        return new(initial, nonInitial, requests, posters, frames,
            _initialScriptLoadVideosCaptured ? scriptLoad : null, posterAttributes);
    }

    internal void CaptureInitialScriptLoadVideos()
    {
        if (_initialScriptLoadVideosCaptured) return;
        _initialScriptLoadVideosCaptured = true;
        CaptureVideoSnapshot(_initialScriptLoadVideos);
    }

    private void CaptureVideoSnapshot(ConditionalWeakTable<IElement, object> snapshot)
    {
        foreach (var element in Document.QuerySelectorAll("video"))
            if (element.NamespaceUri == "http://www.w3.org/1999/xhtml") snapshot.Add(element, VideoSnapshotMember);
    }

    private readonly ConditionalWeakTable<IElement, HtmlMedia> _media = new();
    private readonly HashSet<string> _mediaPolicies = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _mediaDownloads = new(2);
    private bool _mediaDirty;
    private bool _syncingMedia;
    private bool _mediaPolicyOverflow;
    internal IHtmlMediaHost? MediaHost { get; private set; }

    internal HtmlMedia MediaState(IElement element) => _media.GetValue(element, e => new HtmlMedia(this, e));

    // An isolated renderer's projection is not authority to issue browser-side requests.
    internal void AttachMediaHost(IHtmlMediaHost host)
    {
        if (Lifetime.IsCancellationRequested || IsRendererMirror || RendererContext is not null || MediaHost == host) return;
        if (MediaHost is { } previous) DetachMediaHost(previous);
        MediaHost = host;
        SyncMedia();
    }

    internal void DetachMediaHost(IHtmlMediaHost host)
    {
        if (MediaHost != host) return;
        foreach (var (_, media) in _media) media.ResetPlayback();
        MediaHost = null;
    }

    private void StopMedia()
    {
        foreach (var (_, media) in _media) media.Disconnect();
        MediaHost = null;
        _media.Clear();
    }

    private void InitializeMedia(string? policy)
    {
        CaptureVideoSnapshot(_initialParserVideos);
        if (policy is not null) AddMediaPolicy(policy);
        SyncMedia();
    }

    internal void MediaDomChanged(INode? node, string? attribute)
    {
        if (attribute is not null && node is not IElement { LocalName: "video" or "audio" or "source" or "base" or "meta" }) return;
        _mediaDirty = true;
        if (node is IElement { LocalName: "source" }) node = node.ParentElement;
        if (node is IElement { LocalName: "video" or "audio" } element && _media.TryGetValue(element, out var media))
            media.Sync();
    }

    private void SyncMedia()
    {
        if (_syncingMedia || Lifetime.IsCancellationRequested || IsRendererMirror || RendererContext is not null) return;
        _mediaDirty = false;
        _syncingMedia = true;
        try
        {
            RefreshMediaPolicies();
            foreach (var (element, media) in _media)
                if (media.Connected && (!element.IsConnected() || element.Owner != Document)) media.Disconnect();
            foreach (var element in Document.QuerySelectorAll("video,audio"))
                if (element.NamespaceUri == "http://www.w3.org/1999/xhtml") MediaState(element).Sync();
        }
        finally { _syncingMedia = false; }
    }

    private void RefreshMediaPolicies()
    {
        if (_mediaPolicyOverflow) return;
        foreach (var meta in Document.QuerySelectorAll("meta[http-equiv]"))
            if (string.Equals(meta.GetAttribute("http-equiv")?.Trim(), "content-security-policy", StringComparison.OrdinalIgnoreCase) &&
                meta.GetAttribute("content") is { } content) AddMediaPolicy(content);
    }

    private void AddMediaPolicy(string policy)
    {
        if (_mediaPolicyOverflow) return;
        if (policy.Length > 8192 || _mediaPolicies.Count >= 32 && !_mediaPolicies.Contains(policy)) _mediaPolicyOverflow = true;
        else _mediaPolicies.Add(policy);
    }

    internal string? MediaAddress(string? raw, bool poster = false)
    {
        if (string.IsNullOrWhiteSpace(raw) || IsRendererMirror || RendererContext is not null) return null;
        if (_mediaDirty) RefreshMediaPolicies();
        if (_mediaPolicyOverflow) return null;
        var source = raw.Trim();
        if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return AllowsMedia(_mediaPolicies, Address, null, poster) ? source : null;
        if (source.Length > 8192 || ResolveAddress(source) is not { } url || !AllowsMedia(_mediaPolicies, Address, url, poster)) return null;
        return url.AbsoluteUri;
    }

    // Conservative subset: unknown source expressions do not authorize a load. Every
    // response policy and every meta policy must permit both the URL and redirects.
    private static bool AllowsMedia(IEnumerable<string> policies, Uri? origin, Uri? url, bool poster) =>
        AllowsSource(policies, origin, url, poster ? "img-src" : "media-src");

    private static bool AllowsSource(IEnumerable<string> policies, Uri? origin, Uri? url, string directiveName)
    {
        foreach (var header in policies)
        foreach (var policy in header.Split(','))
        {
            string[]? fallback = null, specific = null;
            foreach (var directive in policy.Split(';'))
            {
                var parts = directive.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;
                if (parts[0].Equals("default-src", StringComparison.OrdinalIgnoreCase)) fallback ??= parts;
                if (parts[0].Equals(directiveName, StringComparison.OrdinalIgnoreCase)) specific ??= parts;
            }
            if ((specific ?? fallback) is { } sources && !sources.Skip(1).Any(Matches)) return false;
        }
        return true;

        bool Matches(string token)
        {
            if (url is null) return token.Equals("data:", StringComparison.OrdinalIgnoreCase);
            if (token.Equals("'self'", StringComparison.OrdinalIgnoreCase)) return origin is not null && HtmlResources.SameOrigin(origin, url);
            return token == "*" || token.Equals(url.Scheme + ":", StringComparison.OrdinalIgnoreCase) ||
                token.Equals(url.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);
        }
    }

    internal bool RequestMedia(string source, bool poster, CancellationToken token, Action<HtmlResource?> finish)
    {
        var options = Browser?.Options;
        var responseLimit = options?.MaximumResponseBytes ?? 4 * 1024 * 1024;
        var pageLimit = options?.MaximumPageResourceBytes ?? 16 * 1024 * 1024;
        if (!ReserveImageRequest(options?.MaximumPageResources ?? 48))
        {
            finish(null);
            return false;
        }
        if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            Consume(DecodeEmbeddedImage(source, responseLimit, playback: !poster));
        else if (Browser is not null && Context is not null)
            _ = DownloadAsync(HtmlResources.WithoutFragment(new Uri(source)), _mediaPolicies.ToArray(), Address);
        else
        {
            finish(null);
            return false;
        }
        return true;

        void Consume(HtmlResource? result)
        {
            if (token.IsCancellationRequested) return;
            if (_mediaDirty) RefreshMediaPolicies();
            var address = source.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? null : result?.Address;
            finish(result is { IsSuccess: true, Bytes.Length: > 0 } && result.Bytes.Length <= responseLimit &&
                CountResourceBytes(result.Bytes.Length, pageLimit) && !_mediaPolicyOverflow && AllowsMedia(_mediaPolicies, Address, address, poster) &&
                (poster || IsMediaType(result.ContentType) && HtmlMediaPayload.IsStandalone(result.ContentType!, result.Bytes)) ? result : null);
        }

        async Task DownloadAsync(Uri url, string[] policies, Uri? origin)
        {
            var referrer = ReferrerFor();
            bool Redirect(Uri _, Uri next) => AllowsMedia(policies, origin, next, poster);
            try
            {
                await _mediaDownloads.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    HtmlResource? resource;
                    try
                    {
                        resource = _publicScope is { } scope
                            ? await scope.LoadAsync(url, token, poster ? HtmlPublicRequestKind.Image : HtmlPublicRequestKind.Media,
                                allowRedirect: Redirect).ConfigureAwait(false)
                            : await Browser!.Resources.LoadAsync(url, token, allowRedirect: Redirect, referrer: referrer).ConfigureAwait(false);
                    }
                    catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
                    {
                        resource = null;
                    }
                    token.ThrowIfCancellationRequested();
                    var consumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    Context!.Post(_ =>
                    {
                        try { Consume(resource); }
                        finally { consumed.TrySetResult(); }
                    }, null);
                    await consumed.Task.WaitAsync(token).ConfigureAwait(false);
                }
                finally { _mediaDownloads.Release(); }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (ObjectDisposedException) when (token.IsCancellationRequested) { }
        }
    }

    // Exclude playlists and manifests: the platform must not perform nested requests.
    internal static bool IsMediaType(string? type) => type?.Split(';', 2)[0].Trim().ToLowerInvariant() is
        "audio/mpeg" or "audio/wav" or "audio/x-wav" or "audio/mp4" or "audio/aac" or "audio/flac" or "audio/ogg" or
        "audio/webm" or "video/mp4" or "video/webm" or "video/ogg" or "video/quicktime";
}
