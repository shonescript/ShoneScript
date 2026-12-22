using AwAUI;
using AwAUI.Graphics;
using ShoneHtml.Layout;
using UiRect = AwAUI.Rect;
using UiPoint = AwAUI.Point;

namespace ShoneHtml.AwAUI;

public sealed partial class HtmlAwAUILayoutSurface
{
    private void PaintScrollBars(DrawingContext dc, HtmlScrollRegion region, UiRect box)
    {
        var offset = region.Clamp(NestedOffset(region.Element));
        var w = region.BarY ? Math.Min(HtmlScrollRegion.BarSize, box.Width) : 0;
        var h = region.BarX ? Math.Min(HtmlScrollRegion.BarSize, box.Height) : 0;
        if (w > 0) PaintScrollBar(dc, new(box.Right - w, box.Y, w, box.Height - h), true, box.Height - h + region.MaxY, offset.Y);
        if (h > 0) PaintScrollBar(dc, new(box.X, box.Bottom - h, box.Width - w, h), false, box.Width - w + region.MaxX, offset.X);
        if (w > 0 && h > 0) dc.FillRect(new UiRect(box.Right - w, box.Bottom - h, w, h), Color.FromRgb(250, 250, 250));
    }

    private static void PaintScrollBar(DrawingContext dc, UiRect track, bool vertical, double extent, double offset = 0)
    {
        if (track.IsEmpty) return;
        var length = vertical ? track.Height : track.Width;
        var width = vertical ? track.Width : track.Height;
        var button = Math.Min(width, length / 3);
        var ink = Color.FromRgb(139, 139, 139);
        dc.FillRect(track, Color.FromRgb(250, 250, 250));
        Arrow(button / 2, -1);
        Arrow(length - button / 2, 1);
        if (extent <= length) return;
        var range = length - 2 * button;
        var thumb = Math.Min(range, Math.Max(width, range * (float)(length / extent)));
        var start = button + (range - thumb) * (float)Math.Clamp(offset / (extent - length), 0, 1);
        var rect = vertical
            ? new UiRect(track.X + width * .2f, track.Y + start, width * .6f, thumb)
            : new UiRect(track.X + start, track.Y + width * .2f, thumb, width * .6f);
        dc.FillRoundRect(new RoundRect(rect, Math.Min(rect.Width, rect.Height) / 2), ink);

        UiPoint At(float across, float along) => vertical ? new(track.X + across, track.Y + along) : new(track.X + along, track.Y + across);
        void Arrow(float center, int direction)
        {
            var half = button * .28f;
            var a = At(width / 2, center + direction * half * .65f);
            var b = At(width / 2 - half, center - direction * half * .65f);
            var c = At(width / 2 + half, center - direction * half * .65f);
            dc.FillPath(new PathBuilder().MoveTo(a.X, a.Y).LineTo(b.X, b.Y).LineTo(c.X, c.Y).Close().ToPath(), ink);
        }
    }
}
