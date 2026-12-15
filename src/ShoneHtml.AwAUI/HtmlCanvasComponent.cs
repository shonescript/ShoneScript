using AngleSharp.Dom;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.UI;
using UiElement = AwAUI.UI.Element;
using UiNode = AwAUI.UI.Node;

namespace ShoneHtml.AwAUI;

// Internal snapshots are immutable and shared until the next draw. Never retain a stale
// bitmap after a resize/reset or upload the same pixels again on an unrelated page change.
internal sealed class HtmlBitmapCache : IDisposable
{
    private HtmlRendererPixels? _source;
    internal Bitmap? Bitmap { get; private set; }

    internal bool Update(HtmlRendererPixels? source)
    {
        if (ReferenceEquals(_source, source)) return false;
        var next = source == null ? null : Bitmap.FromRgbaUnpremultiplied(source.Rgba, new PixelSize(source.Width, source.Height));
        Bitmap?.Dispose();
        Bitmap = next;
        _source = source;
        return true;
    }

    public void Dispose() => Update(null);
}

/// <summary>Canvas projection backed by the core RGBA snapshot and AwAUI's paint-only invalidation path.</summary>
public sealed class HtmlCanvasComponent : Component
{
    private readonly HtmlPage _page;
    private readonly IElement _canvas;
    private readonly HtmlBitmapCache _cache = new();
    private (int Width, int Height) _size;

    public HtmlCanvasComponent(HtmlPage page, IElement canvas)
    {
        _page = page ?? throw new ArgumentNullException(nameof(page));
        _canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
        Key = canvas;
    }

    public Ref<UiElement> SurfaceRef { get; } = new();
    public int PaintInvalidationCount { get; private set; }

    protected override UiNode Build()
    {
        _size = (HtmlCanvas.GetWidth(_canvas), HtmlCanvas.GetHeight(_canvas));
        _cache.Update(_page.GetCanvasPixels(_canvas));
        return new DrawingSurface
        {
            Key = "shone-html-canvas",
            Ref = SurfaceRef,
            Width = _size.Width,
            Height = _size.Height,
            PaintVersion = PaintInvalidationCount,
            Draw = Paint
        };
    }

    protected override void OnMount() => _page.Changed += OnPageChanged;

    protected override void OnUnmount()
    {
        _page.Changed -= OnPageChanged;
        SurfaceRef.Current?.ClearStyleOverrides();
        _cache.Dispose();
    }

    private void Paint(DrawingSurfacePaintContext context)
    {
        if (_cache.Bitmap is { IsDisposed: false } bitmap)
            context.DrawingContext.DrawImage(bitmap, new Rect(0, 0, context.ContentBox.Width, context.ContentBox.Height));
    }

    private void OnPageChanged()
    {
        if (_size != (HtmlCanvas.GetWidth(_canvas), HtmlCanvas.GetHeight(_canvas)))
        {
            Invalidate();
            return;
        }
        if (!_cache.Update(_page.GetCanvasPixels(_canvas))) return;
        PaintInvalidationCount++;
        if (SurfaceRef.Current is DrawingSurfaceElement surface) surface.InvalidatePaint();
    }
}
