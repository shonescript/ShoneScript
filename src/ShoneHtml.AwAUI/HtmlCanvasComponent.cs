using AngleSharp.Dom;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.UI;
using UiDrawingSurface = AwAUI.UI.DrawingSurface;
using UiElement = AwAUI.UI.Element;
using UiNode = AwAUI.UI.Node;

namespace ShoneHtml.AwAUI;

/// <summary>Canvas projection backed by the core RGBA snapshot and AwAUI's paint-only invalidation path.</summary>
public sealed class HtmlCanvasComponent : Component
{
    private readonly HtmlPage _page;
    private readonly IElement _canvas;
    private Bitmap? _bitmap;
    private bool _disposed;

    public HtmlCanvasComponent(HtmlPage page, IElement canvas)
    {
        _page = page ?? throw new ArgumentNullException(nameof(page));
        _canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
    }

    public Ref<UiElement> SurfaceRef { get; } = new();
    public int PaintInvalidationCount { get; private set; }

    protected override UiNode Build()
    {
        var width = ParseDimension(_canvas.GetAttribute("width"), 300);
        var height = ParseDimension(_canvas.GetAttribute("height"), 150);
        ReplaceBitmap(_page.GetCanvasSnapshot(_canvas), width, height);
        return new UiDrawingSurface
        {
            Key = "shone-html-canvas",
            Ref = SurfaceRef,
            Width = width,
            Height = height,
            PaintVersion = PaintInvalidationCount,
            Draw = Paint
        };
    }

    protected override void OnMount() => _page.Changed += OnPageChanged;

    protected override void OnUnmount()
    {
        if (_disposed) return;
        _disposed = true;
        _page.Changed -= OnPageChanged;
        SurfaceRef.Current?.ClearStyleOverrides();
        _bitmap?.Dispose();
        _bitmap = null;
    }

    private void Paint(DrawingSurfacePaintContext context)
    {
        if (_bitmap is { IsDisposed: false } bitmap)
            context.DrawingContext.DrawImage(bitmap, new Rect(0, 0, context.ContentBox.Width, context.ContentBox.Height));
    }

    private void OnPageChanged()
    {
        if (_disposed) return;
        PaintInvalidationCount++;
        var snapshot = _page.GetCanvasSnapshot(_canvas);
        if (snapshot is not null)
        {
            var next = Bitmap.FromRgbaUnpremultiplied(snapshot.Rgba, new PixelSize(snapshot.Width, snapshot.Height));
            _bitmap?.Dispose();
            _bitmap = next;
        }
        if (SurfaceRef.Current is DrawingSurfaceElement surface)
            surface.InvalidatePaint();
    }

    private void ReplaceBitmap(HtmlRendererPixels? snapshot, float width, float height)
    {
        if (snapshot is null) return;
        if (_bitmap is not null && _bitmap.Width == snapshot.Width && _bitmap.Height == snapshot.Height)
        {
            using var next = Bitmap.FromRgbaUnpremultiplied(snapshot.Rgba, new PixelSize(snapshot.Width, snapshot.Height));
            next.CopyTo(_bitmap);
            return;
        }
        _bitmap?.Dispose();
        _bitmap = Bitmap.FromRgbaUnpremultiplied(snapshot.Rgba, new PixelSize(snapshot.Width, snapshot.Height));
    }

    private static float ParseDimension(string? value, int fallback)
    {
        var text = value.AsSpan().TrimStart(" \t\r\n\f");
        if (!text.IsEmpty && text[0] == '+') text = text[1..];
        var length = 0;
        while (length < text.Length && char.IsAsciiDigit(text[length])) length++;
        return length > 0 && int.TryParse(text[..length], out var result) && result > 0 ? result : fallback;
    }
}
