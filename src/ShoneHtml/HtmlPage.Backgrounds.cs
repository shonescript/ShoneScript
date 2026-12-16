using System.Net.Http;

namespace ShoneHtml;

public sealed partial class HtmlPage
{
    // Owner-thread state. A null value also suppresses duplicate requests during paint
    // and prevents failed URLs being retried on every animation frame.
    private readonly Dictionary<string, HtmlRendererPixels?> _backgroundPixels = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _backgroundDownloads = new(4);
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
        if (!ReserveImageRequest(Browser.Options.MaximumPageResources)) return null;
        _backgroundPixels.Add(url, null);
        _ = DownloadBackgroundAsync(url, Browser.Options, Context);
        return null;
    }

    private async Task DownloadBackgroundAsync(string url, HtmlBrowserOptions options, SynchronizationContext owner)
    {
        try
        {
            await _backgroundDownloads.WaitAsync(Lifetime).ConfigureAwait(false);
            try
            {
                var resource = await LoadImageResourceAsync(url, options.MaximumResponseBytes, Lifetime).ConfigureAwait(false);
                if (resource is not { IsSuccess: true } || resource.Bytes.Length > options.MaximumResponseBytes || Lifetime.IsCancellationRequested) return;
                var consumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                owner.Post(_ =>
                {
                    try
                    {
                        if (Lifetime.IsCancellationRequested || _backgroundPixels[url] is not null ||
                            !CountResourceBytes(resource.Bytes.Length, options.MaximumPageResourceBytes)) return;
                        if (DecodePageImage(resource, Lifetime) is { } pixels)
                        {
                            _backgroundPixels[url] = pixels;
                            BackgroundReady?.Invoke();
                        }
                    }
                    catch (OperationCanceledException) when (Lifetime.IsCancellationRequested) { }
                    finally { consumed.TrySetResult(); }
                }, null);
                await consumed.Task.WaitAsync(Lifetime).ConfigureAwait(false);
            }
            finally { _backgroundDownloads.Release(); }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or OperationCanceledException ||
            error is ObjectDisposedException && Lifetime.IsCancellationRequested) { }
    }
}
