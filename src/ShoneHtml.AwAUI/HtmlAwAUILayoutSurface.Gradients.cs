using System.Numerics;
using AwAUI;
using AwAUI.Graphics;
using ShoneHtml.Layout;
using UiPoint = AwAUI.Point;
using UiRect = AwAUI.Rect;

namespace ShoneHtml.AwAUI;

public sealed partial class HtmlAwAUILayoutSurface
{
    // CSS lengths in a stop list are relative to the actual gradient line, not the box width.
    private static Brush? Gradient(string image, UiRect rect, HtmlDrawItem item, double rootFont, bool mask)
    {
        if (image.Length > 4096 || !image.EndsWith(')') || image.IndexOf('(') is not > 0) return null;
        var name = image[..image.IndexOf('(')].ToLowerInvariant();
        var repeat = name.StartsWith("repeating-", StringComparison.Ordinal);
        if (repeat) name = name[10..];
        if (name is not ("linear-gradient" or "radial-gradient" or "conic-gradient")) return null;
        var args = HtmlStyles.CssTokens(image[(image.IndexOf('(') + 1)..^1], ",");
        if (args.Count is 0 or > 128) return null;
        var head = HtmlStyles.CssTokens(args[0].ToLowerInvariant());
        if (head.Count == 0) return null;
        var first = head[0] == "currentcolor" || HtmlStyles.TryColor(head[0], out _) ? 0 : 1;
        if (first == 0) head.Clear();
        var conic = name == "conic-gradient";
        var x = rect.Width / 2;
        var y = rect.Height / 2;
        float dx = 0, dy = 1, angle = 0, rx = 0, ry = 0, length;
        float Length(string token, float basis) => HtmlStyles.TryLength(token, true, out var size)
            ? (float)size.Resolve(basis, item.TextStyle.FontSize, rootFont) : float.NaN;

        if (name == "linear-gradient")
        {
            if (head is ["to", _, ..])
            {
                dx = head.Contains("right") ? 1 : head.Contains("left") ? -1 : 0;
                dy = head.Contains("bottom") ? 1 : head.Contains("top") ? -1 : 0;
                if (dx != 0 && dy != 0)
                {
                    var diagonal = float.Hypot(rect.Width, rect.Height);
                    dx *= rect.Height / diagonal;
                    dy *= rect.Width / diagonal;
                }
            }
            else if (head.Count > 0)
            {
                if (!CssTransform.Angle(head[0], out var turns)) return null;
                dx = (float)double.SinPi(turns);
                dy = -(float)double.CosPi(turns);
            }
            length = Math.Abs(dx) * rect.Width + Math.Abs(dy) * rect.Height;
        }
        else
        {
            if (head.IndexOf("at") is >= 0 and var at)
            {
                var horizontal = head.ElementAtOrDefault(at + 1);
                var vertical = head.ElementAtOrDefault(at + 2);
                if (horizontal is "top" or "bottom" || vertical is "left" or "right") (horizontal, vertical) = (vertical, horizontal);
                x = Dimension(horizontal, rect.Width, x);
                y = Dimension(vertical, rect.Height, y);
                head.RemoveRange(at, head.Count - at);
            }
            if (conic)
            {
                if (head.Count > 0)
                {
                    if (head is not ["from", var token] || !CssTransform.Angle(token, out var turns)) return null;
                    angle = (float)(turns % 2 * Math.PI);
                }
                length = 1;
            }
            else
            {
                var circle = head.Remove("circle");
                head.Remove("ellipse");
                if (head.Count == 0 || head is ["closest-side" or "closest-corner" or "farthest-side" or "farthest-corner"])
                {
                    var near = head is ["closest-side" or "closest-corner"];
                    var corner = head is not ["closest-side" or "farthest-side"];
                    float Side(float a, float b) => near ? Math.Min(Math.Abs(a), Math.Abs(b)) : Math.Max(Math.Abs(a), Math.Abs(b));
                    rx = Side(x, rect.Width - x);
                    ry = Side(y, rect.Height - y);
                    if (circle) rx = ry = corner ? float.Hypot(rx, ry) : Side(rx, ry);
                    else if (corner) { rx *= MathF.Sqrt(2); ry *= MathF.Sqrt(2); }
                }
                else
                {
                    rx = Length(head[0], rect.Width);
                    ry = head.Count == 1 ? rx : Length(head[1], rect.Height);
                }
                if (!(ry > 0) || !float.IsFinite(ry)) return null;
                length = rx;
            }
        }
        if (!(length > 0) || !float.IsFinite(length)) return null;
        var stops = new List<GradientStop>(args.Count);
        for (var i = first; i < args.Count; i++)
        {
            var parts = HtmlStyles.CssTokens(args[i]);
            if (parts.Count is 0 or > 3) return null;
            var current = parts[0].Equals("currentcolor", StringComparison.OrdinalIgnoreCase);
            var color = item.TextStyle.Color;
            if (!current && !HtmlStyles.TryColor(parts[0], out color)) return null;
            if (!mask && !current && item.Opacity < 1) color = color with { A = (byte)Math.Round(color.A * item.Opacity) };
            var ink = ToUiColor(color);
            if (parts.Count == 1) stops.Add(new(stops.Count == 0 ? 0 : i == args.Count - 1 ? 1 : float.NaN, ink));
            for (var p = 1; p < parts.Count; p++)
            {
                var offset = conic && CssTransform.Angle(parts[p], out var turns) ? (float)(turns / 2) : Length(parts[p], length) / length;
                if (!float.IsFinite(offset)) return null;
                stops.Add(new(offset, ink));
            }
        }
        if (stops.Count < 2) return null;
        // Fix descending stops, then distribute omitted positions between their explicit neighbors.
        var previous = 0;
        for (var i = 1; i < stops.Count; i++)
        {
            if (float.IsNaN(stops[i].Offset)) continue;
            var start = stops[previous].Offset;
            var end = Math.Max(start, stops[i].Offset);
            for (var j = previous + 1; j <= i; j++)
                stops[j] = new(float.Lerp(start, end, (float)(j - previous) / (i - previous)), stops[j].Color);
            previous = i;
        }
        var from = stops[0].Offset;
        var to = stops[^1].Offset;
        if (repeat)
        {
            if (to <= from) return new SolidColorBrush(stops[^1].Color);
            for (var i = 0; i < stops.Count; i++) stops[i] = new((stops[i].Offset - from) / (to - from), stops[i].Color);
        }
        else { from = 0; to = 1; }
        var spread = repeat ? SpreadMode.Repeat : SpreadMode.Pad;
        var center = new UiPoint(rect.X + x, rect.Y + y);
        if (conic) return new ConicGradientBrush(center, angle - MathF.PI / 2, stops, spread, from, to);
        if (rx > 0)
        {
            var scale = Matrix3x2.CreateScale(1, ry / rx, new Vector2(center.X, center.Y));
            return new RadialGradientBrush(center, rx * to, center, rx * from, stops, spread, scale);
        }
        UiPoint Along(float t) => new(center.X + (t - .5f) * length * dx, center.Y + (t - .5f) * length * dy);
        return new LinearGradientBrush(Along(from), Along(to), stops, spread);
    }
}
