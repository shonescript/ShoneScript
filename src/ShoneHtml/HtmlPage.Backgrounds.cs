using System.Net.Http;

namespace ShoneHtml;

public sealed partial class HtmlPage
{
    // Owner-thread state. A null value also suppresses duplicate requests during paint
    // and prevents failed URLs being retried on every animation frame.
    private readonly Dictionary<string, HtmlRendererPixels?> _backgroundPixels = new(StringComparer.Ordinal);
    private int _embeddedBackgrounds;
    internal event Action? BackgroundReady;

    internal void RememberImage(string reference, HtmlRendererPixels pixels)
    {
        if (reference.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return;
        var key = HtmlResources.WithoutFragment(new Uri(reference)).AbsoluteUri;
        var waiting = _backgroundPixels.TryGetValue(key, out var previous) && previous is null;
        _backgroundPixels[key] = pixels;
        if (waiting) BackgroundReady?.Invoke();
    }

    internal HtmlRendererPixels? GetBackgroundPixels(string url)
    {
        if (_disposed || Lifetime.IsCancellationRequested || IsRendererMirror || Browser is null || Context is null) return null;
        if (_backgroundPixels.TryGetValue(url, out var pixels)) return pixels;
        var embedded = url.StartsWith("data:", StringComparison.OrdinalIgnoreCase);
        if (embedded && _embeddedBackgrounds >= 32) return null;
        if (!ReserveImageRequest(Browser.Options.MaximumPageResources))
        {
            RecordResourceFailure(!embedded && Uri.TryCreate(url, UriKind.Absolute, out var address) ? address : null,
                "background image", HtmlResourceFailureCategory.Budget, "Page resource count limit was exceeded.");
            return null;
        }
        if (embedded) _embeddedBackgrounds++;
        _backgroundPixels.Add(url, null);
        _ = DownloadBackgroundAsync(url, Browser.Options, Context, embedded);
        return null;
    }

    private async Task DownloadBackgroundAsync(string url, HtmlBrowserOptions options, SynchronizationContext owner, bool embedded)
    {
        try
        {
            var referrer = ReferrerFor();
            await ResourceTransfers.WaitAsync(Lifetime).ConfigureAwait(false);
            try
            {
                var resource = await LoadImageResourceAsync(url, options.MaximumResponseBytes, Lifetime, referrer).ConfigureAwait(false);
                if (resource is not { IsSuccess: true } || Lifetime.IsCancellationRequested) return;
                var byteLimit = resource.Bytes.Length > options.MaximumResponseBytes ||
                    !CountResourceBytes(resource.Bytes.Length, options.MaximumPageResourceBytes);
                var decoded = byteLimit ? default : await OpenPageImageAsync(resource, Lifetime,
                    embedded ? 262144 : HtmlRaster.MaximumImagePixels).ConfigureAwait(false);
                using var image = decoded.Image;
                var consumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                owner.Post(_ =>
                {
                    try
                    {
                        if (Lifetime.IsCancellationRequested || _backgroundPixels[url] is not null) return;
                        if (byteLimit)
                        {
                            RecordResourceFailure(resource.Address, "background image", HtmlResourceFailureCategory.Budget,
                                "Page resource byte limit was exceeded.");
                            return;
                        }
                        if (image is not null)
                        {
                            _backgroundPixels[url] = image.Pixels;
                            BackgroundReady?.Invoke();
                        }
                        else
                            RecordResourceFailure(resource.Address, "background image",
                                decoded.ExceededPixelBudget ? HtmlResourceFailureCategory.Budget : HtmlResourceFailureCategory.Decode,
                                decoded.ExceededPixelBudget ? "Page image pixel limit was exceeded." : "Image data could not be decoded.");
                    }
                    catch (OperationCanceledException) when (Lifetime.IsCancellationRequested) { }
                    finally { consumed.TrySetResult(); }
                }, null);
                await consumed.Task.WaitAsync(Lifetime).ConfigureAwait(false);
            }
            finally { ResourceTransfers.Release(); }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or OperationCanceledException ||
            error is ObjectDisposedException && Lifetime.IsCancellationRequested)
        {
            if (!Lifetime.IsCancellationRequested && error is HtmlPublicNetworkLimitException or
                HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded })
                owner.Post(_ => RecordResourceFailure(Uri.TryCreate(url, UriKind.Absolute, out var address) ? address : null,
                    "background image", HtmlResourceFailureCategory.Budget, "Page resource budget was exceeded."), null);
        }
    }
}
