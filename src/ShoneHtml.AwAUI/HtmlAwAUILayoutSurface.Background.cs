using System.Globalization;
using AwAUI;
using AwAUI.Graphics;
using ShoneHtml.Layout;
using UiRect = AwAUI.Rect;
using UiPoint = AwAUI.Point;

namespace ShoneHtml.AwAUI;

public sealed partial class HtmlAwAUILayoutSurface
{
    private readonly Dictionary<string, HtmlBitmapCache> _backgrounds = new(StringComparer.Ordinal);

    private void PaintBackground(DrawingContext dc, HtmlDrawItem.BackgroundPaint background, UiRect rect)
    {
        var image = background.Image;
        if (image.StartsWith("url(", StringComparison.OrdinalIgnoreCase) && image.EndsWith(')'))
        {
            var url = image[4..^1].Trim().Trim('\'', '"');
            if (!url.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                if (url.Length is 0 or > 8192 || url[0] == '#' || _page.ResolveAddress(url) is not { } address) return;
                url = HtmlResources.WithoutFragment(address).AbsoluteUri;
                if (!_backgrounds.ContainsKey(url))
                {
                    if (_page.GetBackgroundPixels(url) is not { } pixels) return;
                    var remote = new HtmlBitmapCache();
                    remote.Update(pixels);
                    _backgrounds.Add(url, remote);
                }
            }
            else if (url.Length > 512_000) return;
            if (!_backgrounds.TryGetValue(url, out var cache))
            {
                var comma = url.IndexOf(',');
                if (_backgrounds.Count >= 32 || comma < 0 || !url[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return;
                _backgrounds[url] = cache = new();
                try
                {
                    var data = Convert.FromBase64String(url[(comma + 1)..]);
                    cache.Update(HtmlImageDecoder.Decode(data, maximumPixels: 262144));
                }
                catch (FormatException) { return; }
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
                w = Dimension(size?.FirstOrDefault(), rect.Width, bitmap.Width);
                h = Dimension(size?.ElementAtOrDefault(1), rect.Height, w * bitmap.Height / bitmap.Width);
                if (size is ["auto", not "auto"]) w = h * bitmap.Width / bitmap.Height;
            }
            if (w < .25f || h < .25f) return;
            var position = background.Position?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var x = rect.X + Dimension(position?.FirstOrDefault(), rect.Width - w, 0);
            var y = rect.Y + Dimension(position?.ElementAtOrDefault(1), rect.Height - h, position is null ? 0 : (rect.Height - h) / 2);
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
            return;
        }
        var radial = image.StartsWith("radial-gradient(", StringComparison.OrdinalIgnoreCase);
        if (!radial && !image.StartsWith("linear-gradient(", StringComparison.OrdinalIgnoreCase)) return;
        if (!image.EndsWith(')') || image.Length > 4096) return;
        var tokens = image[(image.IndexOf('(') + 1)..^1].Split(',', StringSplitOptions.TrimEntries);
        var first = HtmlStyles.TryColor(tokens[0].Split(' ')[0], out _) ? 0 : 1;
        if (tokens.Length - first < 2) return;
        var stops = new GradientStop[tokens.Length - first];
        for (var i = 0; i < stops.Length; i++)
        {
            var parts = tokens[first + i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || !HtmlStyles.TryColor(parts[0], out var color)) return;
            stops[i] = new(Dimension(parts.ElementAtOrDefault(1), 1, (float)i / (stops.Length - 1)), ToUiColor(color));
        }
        var center = new UiPoint(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
        if (radial)
        {
            var radius = MathF.Sqrt(rect.Width * rect.Width + rect.Height * rect.Height) / 2;
            dc.FillRect(rect, new RadialGradientBrush(center, radius, stops.AsSpan()));
        }
        else
        {
            var direction = tokens[0].ToLowerInvariant();
            var horizontal = direction is "to right" or "to left";
            var reverse = direction is "to left" or "to top";
            var start = new UiPoint(rect.X, rect.Y);
            var end = horizontal ? new UiPoint(rect.Right, rect.Y) : new UiPoint(rect.X, rect.Bottom);
            dc.FillRect(rect, new LinearGradientBrush(reverse ? end : start, reverse ? start : end, stops.AsSpan()));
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
