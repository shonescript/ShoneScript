using AngleSharp.Dom;
using AwAUI;
using AwAUI.Graphics;
using ShoneHtml.Layout;
using UiRect = AwAUI.Rect;

namespace ShoneHtml.AwAUI;

public sealed partial class HtmlAwAUILayoutSurface
{
    // Composite the visible subtree once. Masking each draw independently would leak the
    // parent's background through opaque children and multiply alpha at overlaps.
    private sealed class MaskScope(DrawingContext dc) : IDisposable
    {
        private sealed record Layer(UiRect Rect, Brush Brush, BlendMode Blend);
        private sealed record Group(IElement Owner, UiRect Bounds, List<Layer> Layers);
        private readonly Stack<Group> _groups = new();

        internal void Update(HtmlDrawItem item, UiRect rect, UiRect clip)
        {
            while (_groups.TryPeek(out var group))
            {
                if (group.Owner == item.Element ? item.Mask is null : group.Owner.Contains(item.Element)) break;
                Close();
            }
            if (item.Mask is not { Image.Length: <= 8192 } mask || _groups.Count >= 8) return;
            var layers = HtmlStyles.CssTokens(mask.Image.ToLowerInvariant(), ",");
            if (layers.Count is 0 or > 8) return;
            var paints = new List<Layer>(layers.Count);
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
                if (image is null || Gradient(image, bounds, item, mask.RootFont, true) is not { } brush) return;
                var exclude = parts.Contains("exclude") || mask.Composite is "exclude" or "xor";
                paints.Add(new(bounds, brush, exclude && i < layers.Count - 1 ? BlendMode.Xor : BlendMode.SrcOver));
            }
            dc.Save();
            dc.ClipRect(clip);
            dc.ClipRect(rect);
            dc.PushLayer(new LayerOptions(1, BlendMode.SrcOver, rect));
            _groups.Push(new(item.Element, rect, paints));
        }

        private void Close()
        {
            var group = _groups.Pop();
            if (group.Layers is [var layer] && layer.Rect.Equals(group.Bounds))
                dc.FillRect(group.Bounds, new Paint(layer.Brush, BlendMode.DstIn));
            else
            {
                dc.PushLayer(new LayerOptions(1, BlendMode.DstIn, group.Bounds));
                foreach (var paint in group.Layers) dc.FillRect(paint.Rect, new Paint(paint.Brush, paint.Blend));
                dc.PopLayer();
            }
            dc.PopLayer();
            dc.Restore();
        }

        public void Dispose()
        {
            while (_groups.Count > 0) Close();
        }
    }
}
