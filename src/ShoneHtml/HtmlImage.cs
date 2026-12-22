using System.Globalization;
using System.Xml;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed class HtmlImage
{
    internal long Revision;
    internal bool Pending => Request?.IsPending == true;
    internal string? DeferredAddress;
    internal bool Deferred;
    internal byte[]? Bytes;
    private HtmlRendererPixels? _still;
    internal HtmlPage.PendingImageRequest? Request;
    internal string? RequestAddress;
    internal HtmlPage.ImagePlayback? Playback { get; private set; }
    internal IElement? Element { get; set; }
    internal HtmlRendererPixels? Pixels => Playback?.Current ?? _still;
    internal int NaturalWidth { get; private set; }
    internal int NaturalHeight { get; private set; }
    internal string CurrentSrc = "";

    internal void Load(byte[] bytes, HtmlRendererPixels image, string source, HtmlPage.ImagePlayback? playback = null)
    {
        Playback?.Detach(this);
        Playback = playback;
        Playback?.Attach(this);
        Bytes = bytes;
        _still = playback is null ? image : null;
        (NaturalWidth, NaturalHeight) = NaturalSize(bytes, image);
        CurrentSrc = source;
    }

    // The SVG renderer may rasterize at the viewBox resolution. That is not a
    // natural CSS size: a ratio alone is contained in the default 300x150 box.
    private static (int Width, int Height) NaturalSize(byte[] bytes, HtmlRendererPixels image)
    {
        var raster = (image.Width, image.Height);
        if (HtmlRaster.GetPixelCount(bytes) != 0) return raster;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "svg" ||
                Definite(reader.GetAttribute("width")) || Definite(reader.GetAttribute("height"))) return raster;
            var viewBox = reader.GetAttribute("viewBox").AsSpan();
            Span<Range> parts = stackalloc Range[5];
            if (viewBox.SplitAny(parts, ", \t\r\n", StringSplitOptions.RemoveEmptyEntries) != 4 ||
                !double.TryParse(viewBox[parts[2]], NumberStyles.Float, CultureInfo.InvariantCulture, out var w) ||
                !double.TryParse(viewBox[parts[3]], NumberStyles.Float, CultureInfo.InvariantCulture, out var h) ||
                !double.IsFinite(w) || !double.IsFinite(h) || w <= 0 || h <= 0) return raster;
            return w / h > 2 ? (300, (int)Math.Round(300 * (h / w))) : ((int)Math.Round(150 * (w / h)), 150);
        }
        catch (XmlException) { return raster; }

        static bool Definite(string? value) => value?.Trim() is { Length: > 0 } size &&
            !size.EndsWith('%') && !size.Equals("auto", StringComparison.OrdinalIgnoreCase);
    }

    internal void Reset()
    {
        Request?.Cancel();
        Request = null;
        RequestAddress = null;
        Playback?.Detach(this);
        Playback = null;
        DeferredAddress = null;
        Deferred = false;
        Bytes = null;
        _still = null;
        NaturalWidth = NaturalHeight = 0;
        CurrentSrc = "";
    }
}

internal sealed partial class HtmlScriptHost
{
    private readonly HashSet<IHtmlImageElement> _deferredImages = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IHtmlImageElement> _loadingLazyImages = new(ReferenceEqualityComparer.Instance);
    private bool HasLazyImages => _deferredImages.Count != 0 || _loadingLazyImages.Count != 0;
    private const int DefaultImageResponseLimit = 4 * 1024 * 1024;
    private const int DefaultImagePageLimit = 16 * 1024 * 1024;
    private const int DefaultImageRequestLimit = 48;

    private void BindImage()
    {
        Constructor("Image", 2, args =>
        {
            var image = (IHtmlImageElement)AccountNode(_page.Document.CreateElement("img"));
            if (args.Length > 0) SetImageDimension(image, "width", args[0]);
            if (args.Length > 1) SetImageDimension(image, "height", args[1]);
            return Wrap(image);
        }, _imagePrototype);
        Constructor("HTMLImageElement", 0, _ => throw TypeError("Illegal constructor"), _imagePrototype);
        Accessor(_imagePrototype, "src", e =>
        {
            var value = Image(e).GetAttribute("src");
            return JsValue.From(value is null ? "" : ResolveElementAddress(Image(e), value)?.AbsoluteUri ?? value);
        }, (e, v) => SetImageSource(Image(e), v.ToJsString()), configurable: true);
        Accessor(_imagePrototype, "loading", e => JsValue.From(IsLazy(Image(e)) ? "lazy" : "eager"), (e, v) =>
        {
            var image = Image(e);
            var value = v.ToJsString();
            if (Renderer is not null) CheckDomText(value, "Attribute value");
            image.SetAttribute("loading", value);
            OnImageLoadingChanged(image);
            MarkDomDirty(image, "loading");
        });
        Accessor(_imagePrototype, "currentSrc", e => JsValue.From(_page.ImageState(Image(e)).CurrentSrc));
        Accessor(_imagePrototype, "complete", e => JsValue.From(!_page.ImageState(Image(e)).Pending && !_page.IsImageDeferred(Image(e))));
        Accessor(_imagePrototype, "naturalWidth", e => JsValue.From((double)_page.ImageState(Image(e)).NaturalWidth));
        Accessor(_imagePrototype, "naturalHeight", e => JsValue.From((double)_page.ImageState(Image(e)).NaturalHeight));
        Accessor(_imagePrototype, "alt", e => JsValue.From(Image(e).GetAttribute("alt") ?? ""), (e, v) =>
        {
            var text = v.ToJsString();
            if (Renderer is not null) CheckDomText(text, "Attribute value");
            Image(e).SetAttribute("alt", text);
            MarkDomDirty(Image(e));
        });
        foreach (var dimension in new[] { "width", "height" })
            Accessor(_imagePrototype, dimension, e =>
            {
                var image = Image(e);
                var state = _page.ImageState(image);
                return JsValue.From(uint.TryParse(image.GetAttribute(dimension), NumberStyles.None, CultureInfo.InvariantCulture, out var size)
                    ? (double)size : dimension == "width" ? state.NaturalWidth : state.NaturalHeight);
            }, (e, v) => SetImageDimension(Image(e), dimension, v));
    }

    private static IHtmlImageElement Image(JsValue receiver) => Element(receiver) as IHtmlImageElement ?? throw TypeError("Expected an image element");

    private void SetImageDimension(IHtmlImageElement image, string attribute, JsValue value)
    {
        var number = Math.Truncate(value.ToNumber());
        var size = double.IsFinite(number) ? (uint)((number % 4294967296d + 4294967296d) % 4294967296d) : 0;
        image.SetAttribute(attribute, size.ToString(CultureInfo.InvariantCulture));
        MarkDomDirty(image);
    }

    private void SetImageSource(IHtmlImageElement image, string value)
    {
        if (Renderer is not null) CheckDomText(value, "Attribute value");
        image.SetAttribute("src", value);
        UpdateImageSource(image);
        MarkDomDirty(image, "src");
    }

    private void UpdateImageSource(IHtmlImageElement element)
    {
        var state = _page.ImageState(element);
        var revision = Interlocked.Increment(ref state.Revision);
        state.Reset();
        var value = element.GetAttribute("src");
        _deferredImages.Remove(element);
        _loadingLazyImages.Remove(element);
        if (value is null || element.Owner != _page.Document) return;

        var source = value.Trim();
        var address = source.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? source
            : source.Length != 0 && _page.ResolveAddress(source) is { } resolved ? resolved.AbsoluteUri : null;
        if (address is not null && Renderer is null && IsLazy(element))
        {
            DeferImage(element, state, address);
            return;
        }
        PostImageRequest(element, state, revision, address);
    }

    private void DeferImage(IHtmlImageElement element, HtmlImage state, string address)
    {
        state.DeferredAddress = address;
        state.Deferred = true;
        if (element.IsConnected()) _deferredImages.Add(element);
    }

    internal void InitializeDeferredImages()
    {
        foreach (var element in _page.Document.QuerySelectorAll("img[src]").OfType<IHtmlImageElement>())
        {
            if (Renderer is null && IsLazy(element)) UpdateImageSource(element);
            else _page.ImageState(element).Revision = 1; // Already considered by the parser's initial asset load.
        }
        if (HasLazyImages) QueueGeometryObservation();
    }

    private void OnImageLoadingChanged(IHtmlImageElement element)
    {
        if (!IsLazy(element) && _page.IsImageDeferred(element)) UpdateImageSource(element);
    }

    internal void TrackInsertedImages(IParentNode root)
    {
        IEnumerable<IElement> candidates = root is IHtmlImageElement image ? [image] : root.QuerySelectorAll("img[src]");
        foreach (var candidate in candidates.OfType<IHtmlImageElement>())
        {
            if (!candidate.HasAttribute("src") || candidate.Owner != _page.Document || !candidate.IsConnected()) continue;
            var state = _page.ImageState(candidate);
            if (state.Deferred && IsLazy(candidate))
                _deferredImages.Add(candidate);
            else if (state.Revision == 0 || state.Deferred)
                UpdateImageSource(candidate);
        }
        if (HasLazyImages) QueueGeometryObservation();
    }

    private void CheckDeferredImages(HtmlLayoutMetrics metrics)
    {
        foreach (var element in _loadingLazyImages.ToArray())
            CancelDetachedLazyImage(element, _page.ImageState(element));
        foreach (var element in _deferredImages.ToArray())
        {
            if (element.Owner != _page.Document || !element.IsConnected())
            {
                _deferredImages.Remove(element);
                continue;
            }
            if (IsLazy(element) && !IsNearViewport(element, metrics)) continue;
            var state = _page.ImageState(element);
            var address = state.DeferredAddress;
            state.DeferredAddress = null;
            state.Deferred = false;
            _deferredImages.Remove(element);
            PostImageRequest(element, state, state.Revision, address, fromViewport: true);
        }
    }

    private bool CancelDetachedLazyImage(IHtmlImageElement element, HtmlImage state)
    {
        if (element.IsConnected() && element.Owner == _page.Document || !_loadingLazyImages.Remove(element)) return false;
        Interlocked.Increment(ref state.Revision);
        var address = state.RequestAddress;
        state.Reset();
        // Retain the source only on the weakly held element state so reinsertion can retry.
        if (address is not null && element.Owner == _page.Document) DeferImage(element, state, address);
        return true;
    }

    private static bool IsLazy(IHtmlImageElement element) =>
        string.Equals(element.GetAttribute("loading")?.Trim(), "lazy", StringComparison.OrdinalIgnoreCase);

    private bool IsNearViewport(IElement element, HtmlLayoutMetrics metrics)
    {
        if (metrics.Width <= 0 || metrics.Height <= 0) return false;
        if (_page.GetLazyImageRect(element, metrics) is not { } rect) return false;
        const double threshold = 300;
        var left = Math.Max(rect.Left, -threshold);
        var top = Math.Max(rect.Top, -threshold);
        var right = Math.Min(rect.Right, metrics.Width + threshold);
        var bottom = Math.Min(rect.Bottom, metrics.Height + threshold);
        for (var parent = element.ParentElement; parent is not null; parent = parent.ParentElement)
        {
            if (_page.ScrollPort?.Invoke(parent) is not { } port) continue;
            left = Math.Max(left, port.Left - threshold);
            top = Math.Max(top, port.Top - threshold);
            right = Math.Min(right, port.Right + threshold);
            bottom = Math.Min(bottom, port.Bottom + threshold);
        }
        return left <= right && top <= bottom;
    }

    // Keep cleanup outside Run: the script budget guard can skip the callback entirely.
    private void PostImageTask(string source, Action action, Action completed)
    {
        var posted = false;
        try
        {
            posted = PostLoadingTask(source, () =>
            {
                try { Run(source, action); }
                finally { completed(); }
            });
        }
        finally { if (!posted) completed(); }
    }

    private void PostImageRequest(IHtmlImageElement element, HtmlImage state, long revision, string? address, bool fromViewport = false)
    {
        var pending = state.Request = new HtmlPage.PendingImageRequest(_page);
        var downloading = false;
        PostImageTask("image request", () =>
        {
            // A source assigned again during the same script turn supersedes this request before it starts.
            if (state.Revision != revision) return;
            // Sample loading again in the queued task: scripts may set loading after src in the same turn.
            if (address is not null && Renderer is null && IsLazy(element))
            {
                if (!fromViewport || !element.IsConnected())
                {
                    DeferImage(element, state, address);
                    if (element.IsConnected()) QueueGeometryObservation();
                    return;
                }
                _loadingLazyImages.Add(element);
            }
            if (address is null)
            {
                _page.RecordResourceFailure(null, "image", HtmlResourceFailureCategory.InvalidAddress,
                    "Image address is invalid or unsupported.");
                FinishImage(element, state, revision, address, null);
            }
            else if (!_page.ReserveImageRequest(BrowserOptions?.MaximumPageResources ?? DefaultImageRequestLimit))
            {
                _page.RecordResourceFailure(Uri.TryCreate(address, UriKind.Absolute, out var failedAddress) ? failedAddress : null,
                    "image", HtmlResourceFailureCategory.Budget, "Page resource count limit was exceeded.");
                FinishImage(element, state, revision, address, null);
            }
            else
            {
                _ = DownloadImageAsync(element, state, revision, address, pending);
                downloading = true;
            }
        }, () => { if (!downloading) pending.Dispose(); });
    }

    private async Task DownloadImageAsync(IHtmlImageElement element, HtmlImage state, long revision, string address,
        HtmlPage.PendingImageRequest pending)
    {
        using var requestLifetime = pending;
        state.RequestAddress = address;
        var lifetime = requestLifetime.Token;
        var limit = BrowserOptions?.MaximumResponseBytes ?? DefaultImageResponseLimit;
        var referrer = _page.ReferrerFor(element);
        try
        {
            await _page.ImageTransfers.WaitAsync(lifetime).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref state.Revision) != revision) return;
                var request = address.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                    ? address : HtmlResources.WithoutFragment(new Uri(address)).AbsoluteUri;
                HtmlResource? resource;
                Exception? failure = null;
                try
                {
                    resource = await _page.LoadImageResourceAsync(request, limit, lifetime, referrer).ConfigureAwait(false);
                }
                catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException ||
                    error is OperationCanceledException && !lifetime.IsCancellationRequested)
                {
                    failure = error;
                    resource = null;
                }
                if (Volatile.Read(ref state.Revision) != revision) return;

                var byteLimit = resource is { IsSuccess: true } && (resource.Bytes.Length > limit ||
                    !_page.CountResourceBytes(resource.Bytes.Length, BrowserOptions?.MaximumPageResourceBytes ?? DefaultImagePageLimit));
                var decoded = !byteLimit && resource is { IsSuccess: true }
                    ? await _page.OpenPageImageAsync(resource, lifetime).ConfigureAwait(false) : default;
                using var image = decoded.Image;
                lifetime.ThrowIfCancellationRequested();
                // Keep the slot until the owner consumes the response so queued buffers stay bounded too.
                var consumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                PostImageTask("image response", () =>
                {
                    if (state.Revision != revision) return;
                    if (resource is null)
                    {
                        var uri = request.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? null : new Uri(request);
                        var detail = _page.DescribeAssetLoadFailure(uri, "image", request, failure);
                        _page.RecordResourceFailure(detail.Address, detail.Kind, detail.Category, detail.Message);
                    }
                    else if (!resource.IsSuccess)
                        _page.RecordResourceFailure(resource.Address, "image", HtmlResourceFailureCategory.HttpStatus,
                            $"HTTP {(int)resource.Status} {resource.Status}.");
                    else if (byteLimit)
                        _page.RecordResourceFailure(resource.Address, "image", HtmlResourceFailureCategory.Budget,
                            "Page resource byte limit was exceeded.");
                    else if (image is null)
                        _page.RecordResourceFailure(resource.Address, "image",
                            decoded.ExceededPixelBudget ? HtmlResourceFailureCategory.Budget : HtmlResourceFailureCategory.Decode,
                            decoded.ExceededPixelBudget ? "Page image pixel limit was exceeded." : "Image data could not be decoded.");
                    FinishImage(element, state, revision, address, resource, image);
                }, () =>
                {
                    pending.Dispose();
                    consumed.TrySetResult();
                });
                await consumed.Task.WaitAsync(lifetime).ConfigureAwait(false);
            }
            finally { _page.ImageTransfers.Release(); }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private void FinishImage(IHtmlImageElement element, HtmlImage state, long revision, string? address, HtmlResource? resource,
        HtmlDecodedImage? image = null)
    {
        if (state.Revision != revision || _page.Lifetime.IsCancellationRequested || CancelDetachedLazyImage(element, state)) return;
        _loadingLazyImages.Remove(element);
        state.Request = null;
        state.RequestAddress = null;
        if (image is not null && resource is not null && address is not null)
        {
            state.Load(resource.Bytes, image.Pixels, address, _page.StartImagePlayback(image));
            _page.RememberImage(address, image.Pixels);
        }
        _page.MarkDirty();
        DispatchImageEvent(element, state.Bytes is not null);
    }
}
