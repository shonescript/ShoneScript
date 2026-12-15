using AwAUI.Graphics;
using Rect = AwAUI.Rect;

namespace ShoneHtml;

public sealed partial class HtmlPage
{
    // Source pixels are immutable snapshots. Bound both decoded and resampled storage per page.
    private readonly Dictionary<HtmlRendererPixels, Bitmap> _drawingBitmaps = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Bitmap, ScaledLayer> _scaledLayers = new(ReferenceEqualityComparer.Instance);
    private int _bitmapBytes, _layerBytes;
    private sealed record ScaledLayer(Rect Destination, ImageSampling Sampling, int Width, int Height, byte[] Pixels);

    internal Bitmap? GetDrawingBitmap(HtmlRendererPixels image)
    {
        if (Browser?.Options.ScriptMode != HtmlBrowserScriptMode.TrustedInProcess) return null;
        if (_drawingBitmaps.TryGetValue(image, out var bitmap)) return bitmap;
        if (_drawingBitmaps.Count >= 64 || _bitmapBytes + image.Rgba.Length > 48 * 1024 * 1024) return null;
        bitmap = Bitmap.FromRgbaUnpremultiplied(image.Rgba, new(image.Width, image.Height));
        _drawingBitmaps.Add(image, bitmap);
        _bitmapBytes += image.Rgba.Length;
        return bitmap;
    }

    internal byte[] GetScaledLayer(Bitmap bitmap, Rect destination, ImageSampling sampling, int width, int height)
    {
        if (_scaledLayers.TryGetValue(bitmap, out var layer))
        {
            if (layer.Destination == destination && layer.Sampling == sampling && layer.Width == width && layer.Height == height)
                return layer.Pixels;
            _layerBytes -= layer.Pixels.Length;
            _scaledLayers.Remove(bitmap);
        }
        using var dc = new DrawingContext();
        dc.DrawImage(bitmap, destination, sampling);
        var pixels = HtmlCanvas.Raster(dc, width, height);
        if (_layerBytes + pixels.Length <= 16 * 1024 * 1024)
        {
            _scaledLayers.Add(bitmap, new(destination, sampling, width, height, pixels));
            _layerBytes += pixels.Length;
        }
        return pixels;
    }

    private void ClearDrawingCache()
    {
        foreach (var bitmap in _drawingBitmaps.Values) bitmap.Dispose();
        _drawingBitmaps.Clear();
        _scaledLayers.Clear();
        _bitmapBytes = _layerBytes = 0;
    }
}
