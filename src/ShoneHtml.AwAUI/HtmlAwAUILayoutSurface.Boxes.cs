using AwAUI;
using AwAUI.Graphics;
using ShoneHtml.Layout;
using UiRect = AwAUI.Rect;
using UiPoint = AwAUI.Point;

namespace ShoneHtml.AwAUI;

public sealed partial class HtmlAwAUILayoutSurface
{
    private void PaintBox(DrawingContext dc, HtmlDrawItem item, UiRect rect)
    {
        var radius = (float)Math.Min(item.BorderRadius, Math.Min(rect.Width, rect.Height) / 2);
        if (item.Background is { A: > 0 } background)
        {
            if (radius > 0) dc.FillRoundRect(new RoundRect(rect, radius), ToUiColor(background));
            else dc.FillRect(rect, ToUiColor(background));
        }
        if (item.Backdrop is { } backdrop)
        {
            dc.Save();
            try
            {
                dc.ClipRoundRect(new RoundRect(rect, radius));
                PaintBackground(dc, backdrop, rect);
            }
            finally { dc.Restore(); }
        }
        if (item.Borders is { } borders)
        {
            var (t, r, b, l) = borders.Widths;
            var colors = borders.Colors;
            var styles = borders.Styles;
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

        void Ring(float inset, float thickness)
        {
            var d = inset + thickness / 2;
            var path = new UiRect(rect.X + d, rect.Y + d, Math.Max(0, rect.Width - 2 * d), Math.Max(0, rect.Height - 2 * d));
            var color = ToUiColor(item.BorderColor);
            var stroke = BorderStroke(kind, thickness);
            if (radius > d) dc.StrokeRoundRect(new RoundRect(path, radius - d), color, stroke);
            else dc.StrokeRect(path, color, stroke);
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

    private static void PaintImage(DrawingContext dc, Bitmap image, UiRect box, string? fit)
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
