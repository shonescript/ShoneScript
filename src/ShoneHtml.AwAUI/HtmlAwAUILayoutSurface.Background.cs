using System.Globalization;
using AwAUI;
using AwAUI.Graphics;
using ShoneHtml.Layout;
using UiRect = AwAUI.Rect;

namespace ShoneHtml.AwAUI;

public sealed partial class HtmlAwAUILayoutSurface
{
    private readonly Dictionary<string, HtmlBitmapCache> _backgrounds = new(StringComparer.Ordinal);

    private void PaintBackground(DrawingContext dc, HtmlDrawItem item, HtmlDrawItem.BackgroundPaint background, UiRect rect)
    {
        if (background.Image.Length > 512_008) return;
        var layers = HtmlStyles.CssTokens(background.Image, ",");
        if (layers.Count > 16) return;
        for (var i = layers.Count - 1; i >= 0; i--)
        {
            var layer = layers[i];
            var parts = HtmlStyles.CssTokens(layer, " /\t\r\n\f");
            var bounds = parts.Contains("padding-box") ? rect.Inflate(-(float)item.BorderWidth) : rect;
            if (bounds.IsEmpty) continue;
            foreach (var token in parts)
            {
                if (token.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
                    PaintUrl(dc, token, parts.Count == 1 ? background : LayerStyle(layer, background), bounds);
                else if (token.Contains("image-set(", StringComparison.OrdinalIgnoreCase) &&
                    HtmlStyles.SelectImageSet(token, _page.DevicePixelRatio) is { } selected)
                    PaintUrl(dc, selected.Url, parts.Count == 1 ? background : LayerStyle(layer, background), bounds, selected.Density);
                else if (Gradient(token, bounds, item, background.RootFont, false) is { } brush) dc.FillRect(bounds, brush);
                else continue;
                break;
            }
        }
    }

    private static HtmlDrawItem.BackgroundPaint LayerStyle(string layer, HtmlDrawItem.BackgroundPaint background)
    {
        // `background` retains the layer text. Extract the slash-separated size and its
        // position/repeat here; explicit longhands already carried by the item take priority.
        var sections = HtmlStyles.CssTokens(layer, "/");
        var before = HtmlStyles.CssTokens(sections[0]);
        var after = sections.Count == 2 ? HtmlStyles.CssTokens(sections[1]) : [];
        var position = before.Select(x => x.ToLowerInvariant()).Where(x => x is "left" or "right" or "top" or "bottom" or "center" ||
            HtmlStyles.CssLengthToken(x, out _)).Take(2).ToArray();
        if (position.Length > 0 && position[0] is "top" or "bottom")
            position = [position.ElementAtOrDefault(1) ?? "center", position[0]];
        var size = after.Select(x => x.ToLowerInvariant()).TakeWhile(x => x is "auto" or "cover" or "contain" ||
            HtmlStyles.CssLengthToken(x, out _)).Take(2).ToArray();
        var repeat = before.Concat(after).Select(x => x.ToLowerInvariant()).FirstOrDefault(x => x is "repeat" or "repeat-x" or "repeat-y" or "no-repeat");
        return background with
        {
            Position = background.Position ?? (position.Length == 0 ? null : string.Join(' ', position)),
            Size = background.Size ?? (size.Length == 0 ? null : string.Join(' ', size)),
            Repeat = background.Repeat ?? repeat
        };
    }

    private void PaintUrl(DrawingContext dc, string image, HtmlDrawItem.BackgroundPaint background, UiRect rect, float density = 1)
    {
        if (image.StartsWith("url(", StringComparison.OrdinalIgnoreCase) && image.EndsWith(')'))
        {
            var url = image[4..^1].Trim();
            if (url.Length >= 2 && url[0] is '\'' or '"' && url[^1] == url[0]) url = url[1..^1];
            url = HtmlStyles.DecodeCssString(url);
            var embedded = url.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase);
            if (!embedded)
            {
                if (url.Length is 0 or > 8192 || url[0] == '#' || _page.ResolveBackgroundAddress(background.Sheet, url) is not { } address) return;
                url = HtmlResources.WithoutFragment(address).AbsoluteUri;
            }
            else if (url.Length > 512_000) return;
            if (!_backgrounds.TryGetValue(url, out var cache))
            {
                var comma = embedded ? url.IndexOf(',') : -1;
                if (embedded && (_backgrounds.Count >= 32 || comma < 0 || !url.AsSpan(0, comma).EndsWith(";base64", StringComparison.OrdinalIgnoreCase))) return;
                if (embedded && (_page.Browser is null || _page.IsRendererMirror))
                {
                    // Standalone snapshots have no browser resource dispatcher to request another paint.
                    _backgrounds[url] = cache = new();
                    try
                    {
                        var data = Convert.FromBase64String(url[(comma + 1)..]);
                        cache.Update(HtmlImageDecoder.Decode(data, maximumPixels: 262144));
                    }
                    catch (FormatException) { return; }
                }
                else
                {
                    if (_page.GetBackgroundPixels(url) is not { } pixels) return;
                    _backgrounds[url] = cache = new();
                    cache.Update(pixels);
                }
            }
            if (cache.Bitmap is not { } bitmap) return;
            var size = background.Size?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            float w, h;
            if (size is ["cover" or "contain"])
            {
                var sx = rect.Width / bitmap.Width;
                var sy = rect.Height / bitmap.Height;
                var scale = size[0] == "cover" ? Math.Max(sx, sy) : Math.Min(sx, sy);
                w = bitmap.Width * scale;
                h = bitmap.Height * scale;
            }
            else
            {
                w = Dimension(size?.FirstOrDefault(), rect.Width, bitmap.Width / density);
                h = Dimension(size?.ElementAtOrDefault(1), rect.Height, w * bitmap.Height / bitmap.Width);
                if (size is ["auto", not "auto"]) w = h * bitmap.Width / bitmap.Height;
            }
            if (!float.IsFinite(w) || !float.IsFinite(h) || w < .25f || h < .25f) return;
            var position = background.Position?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var x = rect.X + Dimension(background.PositionX ?? position?.FirstOrDefault(), rect.Width - w, 0);
            var y = rect.Y + Dimension(background.PositionY ?? position?.ElementAtOrDefault(1), rect.Height - h, position is null ? 0 : (rect.Height - h) / 2);
            var repeatX = background.Repeat is not ("no-repeat" or "repeat-y");
            var repeatY = background.Repeat is not ("no-repeat" or "repeat-x");
            // Snap repeated tile edges together; independently antialiased edges leave seams.
            if (repeatX) { w = Math.Max(1, MathF.Round(w)); x = MathF.Floor(x - MathF.Ceiling((x - rect.X) / w) * w); }
            if (repeatY) { h = Math.Max(1, MathF.Round(h)); y = MathF.Floor(y - MathF.Ceiling((y - rect.Y) / h) * h); }
            // Bound display-list growth for tiny tiles on very large surfaces.
            var budget = 8192;
            for (var top = y; top < rect.Bottom && budget > 0; top += h)
            {
                for (var left = x; left < rect.Right && budget > 0; left += w)
                {
                    dc.DrawImage(bitmap, new UiRect(left, top, w, h));
                    budget--;
                    if (!repeatX) break;
                }
                if (!repeatY) break;
                if (x >= rect.Right || top + h == top) break;
            }
        }
    }

    private static float Dimension(string? value, float basis, float fallback)
    {
        if (value is null) return fallback;
        if (value == "center") return basis / 2;
        if (value is "bottom" or "right") return basis;
        if (value is "left" or "top") return 0;
        var percent = value.EndsWith('%');
        var raw = percent ? value[..^1] : value.EndsWith("px", StringComparison.Ordinal) ? value[..^2] : value;
        if (!float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || !float.IsFinite(n)) return fallback;
        return Math.Clamp(percent ? basis * n / 100 : n, -1_000_000, 1_000_000);
    }
}
