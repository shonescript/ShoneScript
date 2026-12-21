using AwAUI;
using AwAUI.Graphics;
using ShoneHtml.Layout;
using UiRect = AwAUI.Rect;
using UiPoint = AwAUI.Point;
using UiSize = AwAUI.Size;

namespace ShoneHtml.AwAUI;

public sealed partial class HtmlAwAUILayoutSurface
{
    private void PaintBox(DrawingContext dc, HtmlDrawItem item, UiRect rect)
    {
        var radius = (float)Math.Min(item.BorderRadius, Math.Min(rect.Width, rect.Height) / 2);
        RoundRect Ellipse(UiRect bounds) => new(bounds, new UiSize(bounds.Width / 2, bounds.Height / 2),
            new UiSize(bounds.Width / 2, bounds.Height / 2), new UiSize(bounds.Width / 2, bounds.Height / 2),
            new UiSize(bounds.Width / 2, bounds.Height / 2));
        var shape = item.IsEllipse ? Ellipse(rect) : new RoundRect(rect, radius);
        if (item.Effects?.Shadows is not null) Shadows(false);
        if (item.Background is { A: > 0 } background)
        {
            if (item.IsEllipse) dc.FillEllipse(rect, ToUiColor(background));
            else if (radius > 0) dc.FillRoundRect(shape, ToUiColor(background));
            else dc.FillRect(rect, ToUiColor(background));
        }
        if (item.Backdrop is { } backdrop)
        {
            dc.Save();
            try
            {
                dc.ClipRoundRect(shape);
                PaintBackground(dc, item, backdrop, rect);
            }
            finally { dc.Restore(); }
        }
        if (item.Effects?.Shadows is not null) Shadows(true);
        if (item.Effects?.Outline is { } outline && Px(outline.Width) is > 0 and var line)
        {
            var distance = Px(outline.Offset) + line / 2;
            var path = rect.Inflate(distance);
            var stroke = BorderStroke(outline.Style, line);
            if (!path.IsEmpty)
            {
                if (item.IsEllipse)
                {
                    dc.StrokeRoundRect(Ellipse(path), Ink(outline.Color), stroke);
                }
                else if (radius > 0) dc.StrokeRoundRect(new RoundRect(path, Math.Max(0, radius + distance)), Ink(outline.Color), stroke);
                else dc.StrokeRect(path, Ink(outline.Color), stroke);
            }
        }
        if (item.Borders is { } borders)
        {
            var (t, r, b, l) = borders.Widths;
            var colors = borders.Colors;
            var styles = borders.Styles;
            if (item.IsEllipse && colors != new CssSides<HtmlColor?>(colors.Top) &&
                styles == new CssSides<HtmlBorderStyle>(HtmlBorderStyle.Solid))
            {
                EllipseSides(t, r, b, l, colors, styles);
                return;
            }
            if (t != r || t != b || t != l || colors != new CssSides<HtmlColor?>(colors.Top) || styles != new CssSides<HtmlBorderStyle>(styles.Top))
            {
                Side(rect.X, rect.Y, rect.Width, t, true, colors.Top, styles.Top);
                Side(rect.X, rect.Bottom - (float)b, rect.Width, b, true, colors.Bottom, styles.Bottom);
                Side(rect.X, rect.Y, rect.Height, l, false, colors.Left, styles.Left);
                Side(rect.Right - (float)r, rect.Y, rect.Height, r, false, colors.Right, styles.Right);
                return;
            }
        }
        if (item.BorderWidth <= 0 || item.BorderColor.A == 0) return;
        var width = (float)item.BorderWidth;
        var kind = item.Borders?.Styles.Top ?? HtmlBorderStyle.Solid;
        if (kind == HtmlBorderStyle.Double && width >= 3)
        {
            var stripe = MathF.Round(width / 3);
            Ring(0, stripe);
            Ring(width - stripe, stripe);
        }
        else Ring(0, width);

        float Px(CssLength length) => (float)length.Resolve(0, item.TextStyle.FontSize, item.Effects!.RootFont);
        Color Ink(HtmlColor? color) => ToUiColor(color is { } c ? c with { A = (byte)Math.Round(c.A * item.Opacity) } : item.TextStyle.Color);
        void Shadows(bool inset)
        {
            var shadows = item.Effects!.Shadows!;
            for (var i = shadows.Length - 1; i >= 0; i--)
            {
                var s = shadows[i];
                if (s.Inset != inset) continue;
                dc.DrawBoxShadow(shape, new BoxShadow(Px(s.X), Px(s.Y), Math.Max(0, Px(s.Blur)), Px(s.Spread), Ink(s.Color), inset));
            }
        }

        void Ring(float inset, float thickness)
        {
            var d = inset + thickness / 2;
            var path = new UiRect(rect.X + d, rect.Y + d, Math.Max(0, rect.Width - 2 * d), Math.Max(0, rect.Height - 2 * d));
            var color = ToUiColor(item.BorderColor);
            var stroke = BorderStroke(kind, thickness);
            if (item.IsEllipse) dc.StrokeRoundRect(Ellipse(path), color, stroke);
            else if (radius > d) dc.StrokeRoundRect(new RoundRect(path, radius - d), color, stroke);
            else dc.StrokeRect(path, color, stroke);
        }

        void EllipseSides(double top, double right, double bottom, double left, CssSides<HtmlColor?> colors, CssSides<HtmlBorderStyle> styles)
        {
            var width = (float)Math.Max(top, Math.Max(right, Math.Max(bottom, left)));
            if (width <= 0) return;
            var inner = new UiRect(rect.X + width / 2, rect.Y + width / 2,
                Math.Max(0, rect.Width - width), Math.Max(0, rect.Height - width));
            var oval = Ellipse(inner);
            var borderWidth = (float)Math.Max(top, Math.Max(right, Math.Max(bottom, left)));
            dc.StrokeRoundRect(oval, ToUiColor(colors.Top ?? item.TextStyle.Color), BorderStroke(styles.Top, borderWidth));
            if (bottom > 0 && colors.Bottom != colors.Top)
            {
                var outerRx = rect.Width / 2;
                var outerRy = rect.Height / 2;
                var inset = (float)bottom;
                var innerRect = new UiRect(rect.X + inset, rect.Y + inset, rect.Width - 2 * inset, rect.Height - 2 * inset);
                var innerRx = innerRect.Width / 2;
                var innerRy = innerRect.Height / 2;
                const float k = .55228475f;
                var cx = rect.X + outerRx;
                var cy = rect.Y + outerRy;
                var outerBottom = new UiPoint(cx, rect.Bottom);
                var innerCy = innerRect.Y + innerRy;
                var bottomRing = new PathBuilder()
                    .MoveTo(rect.X, cy)
                    .CubicTo(new UiPoint(rect.X, cy + outerRy * k), new UiPoint(cx - outerRx * k, rect.Bottom), outerBottom)
                    .CubicTo(new UiPoint(cx + outerRx * k, rect.Bottom), new UiPoint(rect.Right, cy + outerRy * k), new UiPoint(rect.Right, cy))
                    .LineTo(innerRect.Right, innerCy)
                    .CubicTo(new UiPoint(cx + innerRx * k, innerCy + innerRy * k), new UiPoint(cx + innerRx * k, innerRect.Bottom), new UiPoint(cx, innerRect.Bottom))
                    .CubicTo(new UiPoint(cx - innerRx * k, innerRect.Bottom), new UiPoint(innerRect.X, innerCy + innerRy * k), new UiPoint(innerRect.X, innerCy))
                    .Close().ToPath();
                dc.FillPath(bottomRing, ToUiColor(colors.Bottom ?? item.TextStyle.Color));
            }
        }

        void Side(float x, float y, float length, double thickness, bool horizontal, HtmlColor? color, HtmlBorderStyle style)
        {
            if (thickness <= 0) return;
            var w = (float)thickness;
            var start = new UiPoint(x + (horizontal ? 0 : w / 2), y + (horizontal ? w / 2 : 0));
            var end = new UiPoint(start.X + (horizontal ? length : 0), start.Y + (horizontal ? 0 : length));
            dc.DrawLine(start, end, ToUiColor(color ?? item.TextStyle.Color), BorderStroke(style, w));
        }
    }

    private static Stroke BorderStroke(HtmlBorderStyle style, float width) => style switch
    {
        HtmlBorderStyle.Dashed => new(width, dashes: [3 * width, 2 * width]),
        HtmlBorderStyle.Dotted => new(width, dashes: [width, width]),
        _ => new(width)
    };

    internal static void PaintImage(DrawingContext dc, Bitmap image, UiRect box, string? fit)
    {
        if (fit is "contain" or "cover" or "none" or "scale-down")
        {
            var x = box.Width / image.Width;
            var y = box.Height / image.Height;
            var scale = fit switch
            {
                "cover" => Math.Max(x, y), "none" => 1f,
                "scale-down" => Math.Min(1, Math.Min(x, y)), _ => Math.Min(x, y)
            };
            dc.ClipRect(box);
            var w = image.Width * scale;
            var h = image.Height * scale;
            box = new UiRect(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
        }
        dc.DrawImage(image, box);
    }
}
