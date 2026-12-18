// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneHtml.Layout;

// All fragments of one sticky box share the same constraints in unscrolled document space.
internal sealed record HtmlSticky(Rect Box, Rect Container, CssLength? Left, CssLength? Top,
    CssLength? Right, CssLength? Bottom, double Font, double RootFont, HtmlSticky? Parent);

public sealed partial class HtmlScrollFrame
{
    private readonly Rect _stickyViewport;
    private Dictionary<HtmlSticky, Point>? _stickyTranslations;

    private Point Stick(HtmlSticky sticky, Point translation, HtmlScrollRegion? parent)
    {
        var cache = _stickyTranslations ??= new(ReferenceEqualityComparer.Instance);
        if (cache.TryGetValue(sticky, out var placed)) return placed;
        // Clipping alone doesn't establish a scrolling ancestor. Use the full scrollport,
        // not its intersection with the outer viewport when it is partially off screen.
        while (parent is { X: HtmlOverflow.Visible or HtmlOverflow.Clip, Y: HtmlOverflow.Visible or HtmlOverflow.Clip })
            parent = parent.Parent;
        var port = parent is null ? _stickyViewport : _regions[parent.Index].Inner;
        Stack<HtmlSticky>? pending = null;
        while (sticky.Parent is { } outer)
        {
            if (cache.TryGetValue(outer, out placed))
            {
                translation = placed;
                break;
            }
            (pending ??= new()).Push(sticky);
            sticky = outer;
        }
        do
        {
            var box = sticky.Box;
            var container = sticky.Container;
            translation = new(
                translation.X + Shift(box.Left, box.Right, container.Left, container.Right, port.Left - translation.X, port.Width, sticky.Left, sticky.Right),
                translation.Y + Shift(box.Top, box.Bottom, container.Top, container.Bottom, port.Top - translation.Y, port.Height, sticky.Top, sticky.Bottom));
            cache.Add(sticky, translation);
        } while (pending is not null && pending.TryPop(out sticky!));
        return translation;

        double Shift(double start, double end, double min, double max, double origin, double size, CssLength? before, CssLength? after)
        {
            var lower = before?.Resolve(size, sticky.Font, sticky.RootFont);
            var upper = after?.Resolve(size, sticky.Font, sticky.RootFont);
            // A single start inset can only push forward. If both conflict, start wins.
            var delta = upper is { } b ? Math.Min(0, origin + size - b - end) : 0;
            if (lower is { } a) delta = Math.Max(delta, origin + a - start);
            return Math.Clamp(delta, Math.Min(0, min - start), Math.Max(0, max - end));
        }
    }
}

public sealed partial class HtmlLayout
{
    private sealed partial class Builder
    {
        // Parent dimensions aren't final until Leave; don't keep the layout tree in the result.
        private sealed class StickyContainer(Plane plane)
        {
            internal readonly Plane Plane = plane;
            internal Rect Bounds;
        }

        private sealed record StickyPlane(StickyContainer Container, CssLength? Left, CssLength? Top,
            CssLength? Right, CssLength? Bottom, double Font, double RootFont)
        {
            internal HtmlSticky Project(Plane plane, double x, double y, HtmlSticky? parent)
            {
                var box = plane.Items[0].Item.Bounds.Offset(x, y);
                // Flex/grid items have an intermediate plane for their assigned slot.
                for (var p = plane; p is not null && p != Container.Plane; p = p.Parent)
                {
                    x -= p.X;
                    y -= p.Y;
                }
                return new(box, Container.Bounds.Offset(x, y), Left, Top, Right, Bottom, Font, RootFont, parent);
            }
        }
    }
}
