using System.Runtime.CompilerServices;
using System.Text;
using AngleSharp.Dom;

namespace ShoneHtml;

public sealed partial class HtmlPage
{
    private static readonly char[] RelSeparators = [' ', '\t', '\r', '\n', '\f'];
    private readonly Dictionary<string, Task<StylesheetResult>> _styleDownloads = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<IElement, StyleLink> _styleLinks = new();
    private List<HtmlResourceFailure>? _liveResourceFailures;

    internal static bool IsHtmlLink(IElement element) =>
        element.LocalName == "link" && element.NamespaceUri == NamespaceNames.HtmlUri;

    internal static bool IsStylesheetLink(IElement element)
    {
        if (!IsHtmlLink(element) || element.HasAttribute("disabled") || element.GetAttribute("rel") is not { } rel) return false;
        var tokens = rel.Split(RelSeparators, StringSplitOptions.RemoveEmptyEntries);
        return tokens.Contains("stylesheet", StringComparer.OrdinalIgnoreCase) && !tokens.Contains("alternate", StringComparer.OrdinalIgnoreCase);
    }

    // Object identity is the generation token; entries for detached elements need not be retained.
    internal sealed class StyleLink(string key)
    {
        internal string Key { get; } = key;
        internal int QueueRejected;
    }

    internal readonly record struct StylesheetResult(string? Css, HtmlResourceFailure? Failure, bool OriginClean = false, Uri? ResponseAddress = null);

    internal Uri? ResolveBackgroundAddress(IElement? sheet, string reference)
    {
        if (sheet is null) return ResolveAddress(reference);
        // A relative url() uses the final stylesheet URL, not the document or a later <base>.
        var source = CurrentStyleLink(sheet) is { } link && _styleDownloads.TryGetValue(link.Key, out var download) && download.IsCompletedSuccessfully
            ? download.Result.ResponseAddress : ResolveAddress(sheet.GetAttribute("href") ?? "");
        return Uri.TryCreate(source, reference, out var address) && HtmlResources.IsHttpAddress(address) ? address : null;
    }

    internal bool CanReadStyleRules(StyleLink link) => _styleDownloads.TryGetValue(link.Key, out var download) &&
        download.IsCompletedSuccessfully && download.Result.OriginClean;

    internal void SetStyleRules(IElement owner, StyleLink link, string css)
    {
        // A retained CSSStyleSheet must not update the replacement after an href change.
        if (CurrentStyleLink(owner) != link) return;
        _styles[owner] = css;
        MarkDirty();
    }

    internal StyleLink? CurrentStyleLink(IElement link) => _styleLinks.TryGetValue(link, out var state) ? state : null;

    internal void SetStyleLink(IElement link, StyleLink? state)
    {
        _styleLinks.Remove(link);
        if (state is not null) _styleLinks.Add(link, state);
        if (_styles.Remove(link)) MarkDirty();
    }

    internal Task<StylesheetResult> FetchStylesheet(string reference, HtmlBrowserOptions options, IElement? link = null)
    {
        // A transport, including an in-flight one, is reusable only within this page.
        // Callers reserve a resource slot even on hit; only accepted transports are cached,
        // so the entries and charged bodies are bounded by the shared page limits.
        if (!_styleDownloads.TryGetValue(reference, out var download) ||
            download.IsCompletedSuccessfully && download.Result.Failure is not null)
            _styleDownloads[reference] = download = FetchAsync();
        return download;

        async Task<StylesheetResult> FetchAsync()
        {
            var (resource, error) = await DownloadStylesheetAsync(reference, Lifetime, ReferrerFor(link)).ConfigureAwait(false);
            return ReadStylesheet(reference, resource, error, options);
        }
    }

    private async Task<(HtmlResource? Resource, Exception? Error)> DownloadStylesheetAsync(string reference, CancellationToken token, HtmlReferrer referrer)
    {
        await ResourceTransfers.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var address = new Uri(reference);
            if (RendererContext is { } renderer)
                return (reference.Length <= 8192
                    ? await renderer.LoadAsync(new(HtmlPublicRequestKind.Style, reference, "GET", null, null), token).ConfigureAwait(false)
                    : null, null);
            if (_publicScope is { } scope)
                return (await scope.LoadAsync(address, token, HtmlPublicRequestKind.Style).ConfigureAwait(false), null);
            return (await Browser!.Resources.LoadAsync(address, token, referrer: referrer).ConfigureAwait(false), null);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or ObjectDisposedException)
        {
            token.ThrowIfCancellationRequested();
            return (null, error);
        }
        finally { ResourceTransfers.Release(); }
    }

    private StylesheetResult ReadStylesheet(string reference, HtmlResource? resource, Exception? error, HtmlBrowserOptions options)
    {
        var address = new Uri(reference);
        if (resource is null) return new(null, DescribeAssetLoadFailure(address, "stylesheet", reference, error));
        if (resource.Bytes.Length > options.MaximumResponseBytes || !CountResourceBytes(resource.Bytes.Length, options.MaximumPageResourceBytes))
            return Failure(HtmlResourceFailureCategory.Budget, "Page resource byte limit was exceeded.");
        if (!resource.IsSuccess)
            return Failure(HtmlResourceFailureCategory.HttpStatus, $"HTTP {(int)resource.Status} {resource.Status}.");
        var mediaType = resource.ContentType?.Split(';', 2)[0].Trim();
        if (!(mediaType is null && _publicScope is null && RendererContext is null) &&
            !string.Equals(mediaType, "text/css", StringComparison.OrdinalIgnoreCase))
            return Failure(HtmlResourceFailureCategory.ContentType, $"Expected text/css content type, received '{mediaType ?? "none"}'.");
        // A cross-origin sheet can participate in the cascade without exposing its rules to scripts.
        var originClean = Address is { } origin && HtmlResources.SameOrigin(origin, address) &&
            HtmlResources.SameOrigin(origin, resource.Address);
        try { return new(resource.DecodeText(), null, originClean, resource.Address); }
        catch (DecoderFallbackException) { return Failure(HtmlResourceFailureCategory.Decode, "Stylesheet text could not be decoded."); }

        StylesheetResult Failure(HtmlResourceFailureCategory category, string message) => new(null, new(address, "stylesheet", category, message));
    }

    internal bool CommitStylesheet(IElement link, StylesheetResult result, int limit)
    {
        var failure = result.Failure;
        if (result.Css is { } css)
        {
            if (RendererContext is null || HtmlRendererProjection.FitsDynamicStylesheet(this, link, css))
            {
                _styles[link] = css;
                MarkDirty();
                return true;
            }
            failure = new(new Uri(CurrentStyleLink(link)!.Key), "stylesheet", HtmlResourceFailureCategory.Budget,
                "Renderer stylesheet projection limit was exceeded.");
        }
        if (failure is not null)
        {
            if (_liveResourceFailures is null)
            {
                _liveResourceFailures = new List<HtmlResourceFailure>(_resourceFailures);
                _resourceFailures = _liveResourceFailures.AsReadOnly();
            }
            if (_liveResourceFailures.Count < Math.Max(1, limit) * 2L + 1) _liveResourceFailures.Add(failure);
        }
        return false;
    }
}
