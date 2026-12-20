using System.Numerics;
using AwAUI;
using AwAUI.Graphics;
using ShoneHtml.Layout;
using UiRect = AwAUI.Rect;

namespace ShoneHtml.AwAUI;

public sealed partial class HtmlAwAUILayoutSurface
{
    private sealed record MaskLayer(UiRect Rect, Brush Brush, BlendMode Blend);
    private sealed record GroupMask(ClipShape Border, List<MaskLayer> Layers);

    private static GroupMask? CreateGroupMask(HtmlScrollFrame frame, HtmlDrawItem source)
    {
        if (source.Mask is not { Image.Length: <= 8192 } mask) return null;
        var item = frame.Sample(source);
        var placed = frame.Place(item).Bounds;
        if (placed.IsEmpty) return null;
        var box = item.LayoutBounds;
        var transform = item.Geometry is { Matrix: var matrix }
            ? LocalTransform(matrix, box, placed.X - item.Bounds.X, placed.Y - item.Bounds.Y)
            : Matrix3x2.CreateTranslation((float)placed.X, (float)placed.Y);
        var rect = new UiRect(0, 0, (float)box.Width, (float)box.Height);
        var layers = HtmlStyles.CssTokens(mask.Image.ToLowerInvariant(), ",");
        if (layers.Count is 0 or > 8) return null;
        var paints = new List<MaskLayer>(layers.Count);
        for (var i = layers.Count - 1; i >= 0; i--)
        {
            var parts = HtmlStyles.CssTokens(layers[i]);
            var bounds = rect;
            if (parts.Contains("content-box"))
            {
                var (t, r, b, l) = mask.Insets;
                bounds = new(rect.X + (float)l, rect.Y + (float)t, rect.Width - (float)(l + r), rect.Height - (float)(t + b));
            }
            else if (parts.Contains("padding-box")) bounds = bounds.Inflate(-(float)item.BorderWidth);
            if (bounds.IsEmpty) continue;
            var image = parts.Find(p => p.Contains("-gradient("));
            if (image is null || Gradient(image, bounds, item, mask.RootFont, true) is not { } brush) return null;
            var exclude = parts.Contains("exclude") || mask.Composite is "exclude" or "xor";
            paints.Add(new(bounds, brush, exclude && i < layers.Count - 1 ? BlendMode.Xor : BlendMode.SrcOver));
        }
        return new(new(new RoundRect(rect, 0), transform), paints);
    }

    private static void PaintGroupMask(DrawingContext dc, GroupMask mask, UiRect output)
    {
        var useLayer = mask.Layers is not [var single] || !single.Rect.Equals(mask.Border.Shape.Rect);
        if (useLayer) dc.PushLayer(new LayerOptions(1, BlendMode.DstIn, output));
        dc.Save();
        try
        {
            dc.Transform(mask.Border.Transform);
            foreach (var paint in mask.Layers)
                dc.FillRect(paint.Rect, new Paint(paint.Brush, useLayer ? paint.Blend : BlendMode.DstIn));
        }
        finally
        {
            dc.Restore();
            if (useLayer) dc.PopLayer();
        }
    }
}
