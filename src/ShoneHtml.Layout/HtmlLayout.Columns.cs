// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneHtml.Layout;

public sealed partial class HtmlLayout
{
    private sealed partial class Builder
    {
        private sealed partial class Flow
        {
            internal Columns? Columns { get; init; }
            internal void ShiftLastBaseline(double dy) => _lastBaseline += dy;
        }

        // Lay out at one column's width, then move whole lines (or direct child blocks)
        // together. The original item order remains the logical reading and paint order.
        private sealed class Columns(int count, double width, double gap, bool autoFill)
        {
            internal double Width => width;
            private readonly List<(int End, double Bottom)> _breaks = [];

            internal static Columns? Create(in HtmlStyle style, double available, double rootFont)
            {
                if (available <= 0 || style.ColumnCount <= 1 && style.ColumnWidth is null) return null;
                var font = style.Text.FontSize;
                var gap = style.ColumnGap.Unit == CssUnit.Auto ? font : Math.Max(0, style.ColumnGap.Resolve(available, font, rootFont));
                var count = style.ColumnCount;
                if (style.ColumnWidth is { } preferred)
                {
                    var minimum = Math.Max(1, preferred.Resolve(available, font, rootFont));
                    var fit = (int)Math.Clamp(Math.Floor((available + gap) / (minimum + gap)), 1, 128);
                    count = count > 0 ? Math.Min(fit, count) : fit;
                }
                return count < 2 ? null : new(count, Math.Max(1, (available + gap) / count - gap), gap, style.ColumnFillAuto);
            }

            internal void Break(int end, double bottom) => _breaks.Add((end, bottom));

            internal void Balance(Flow flow, int first)
            {
                if (_breaks.Count == 0) return;
                // Find the shortest height fitting the requested count even with mixed line heights.
                var high = flow.Y - flow.Top;
                var low = high / count;
                if (autoFill && flow.ExplicitHeight is { } height) high = height;
                else
                {
                    for (var pass = 0; pass < 24 && high - low > .001; pass++)
                    {
                        var trial = (low + high) / 2;
                        var top = flow.Top;
                        var previous = top;
                        var used = 1;
                        foreach (var (_, bottom) in _breaks)
                        {
                            if (bottom - previous > trial) { used = count + 1; break; }
                            if (bottom - top > trial) { top = previous; used++; }
                            previous = bottom;
                        }
                        if (used <= count) high = trial;
                        else low = trial;
                    }
                    if (flow.ExplicitHeight is { } limit) high = Math.Min(high, limit);
                }
                var origin = flow.Top;
                var last = origin;
                var column = 0;
                var tallest = 0d;
                foreach (var (end, bottom) in _breaks)
                {
                    if (last > origin && bottom - origin > high + .001) { column++; origin = last; }
                    var dx = column * (width + gap);
                    var dy = flow.Top - origin;
                    tallest = Math.Max(tallest, bottom - origin);
                    for (; first < end; first++)
                    {
                        var entry = flow.Plane.Items[first];
                        if (entry.Nested is { } nested) { nested.X += dx; nested.Y += dy; }
                        else
                        {
                            var item = entry.Item;
                            flow.Plane.Items[first] = entry with { Item = item with
                            {
                                Bounds = item.Bounds.Offset(dx, dy), ImageBounds = item.ImageBounds?.Offset(dx, dy),
                                ControlBounds = item.ControlBounds?.Offset(dx, dy)
                            }};
                        }
                    }
                    last = bottom;
                }
                flow.ShiftLastBaseline(flow.Top - origin);
                flow.MaxUsedWidth = column * (width + gap) + flow.MaxUsedWidth;
                flow.Y = flow.Top + tallest;
            }
        }
    }
}
