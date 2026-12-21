using System.Net.Http;

namespace ShoneHtml;

public sealed partial class HtmlPage
{
    // Owner-thread state. A null value also suppresses duplicate requests during paint
    // and prevents failed URLs being retried on every animation frame.
    private readonly Dictionary<string, HtmlRendererPixels?> _backgroundPixels = new(StringComparer.Ordinal);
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
        if (!ReserveImageRequest(Browser.Options.MaximumPageResources))
        {
            RecordResourceFailure(Uri.TryCreate(url, UriKind.Absolute, out var address) ? address : null,
                "background image", HtmlResourceFailureCategory.Budget, "Page resource count limit was exceeded.");
            return null;
        }
        _backgroundPixels.Add(url, null);
        _ = DownloadBackgroundAsync(url, Browser.Options, Context);
        return null;
    }

    private async Task DownloadBackgroundAsync(string url, HtmlBrowserOptions options, SynchronizationContext owner)
    {
        try
        {
            await ResourceTransfers.WaitAsync(Lifetime).ConfigureAwait(false);
            try
            {
                var resource = await LoadImageResourceAsync(url, options.MaximumResponseBytes, Lifetime).ConfigureAwait(false);
                if (resource is not { IsSuccess: true } || Lifetime.IsCancellationRequested) return;
                var consumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                owner.Post(_ =>
                {
                    try
                    {
                        if (Lifetime.IsCancellationRequested || _backgroundPixels[url] is not null) return;
                        if (resource.Bytes.Length > options.MaximumResponseBytes ||
                            !CountResourceBytes(resource.Bytes.Length, options.MaximumPageResourceBytes))
                        {
                            RecordResourceFailure(resource.Address, "background image", HtmlResourceFailureCategory.Budget,
                                "Page resource byte limit was exceeded.");
                            return;
                        }
                        using var image = OpenPageImage(resource, Lifetime, out var exceededPixelBudget);
                        if (image is not null)
                        {
                            _backgroundPixels[url] = image.Pixels;
                            BackgroundReady?.Invoke();
                        }
                        else
                            RecordResourceFailure(resource.Address, "background image",
                                exceededPixelBudget ? HtmlResourceFailureCategory.Budget : HtmlResourceFailureCategory.Decode,
                                exceededPixelBudget ? "Page image pixel limit was exceeded." : "Image data could not be decoded.");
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
