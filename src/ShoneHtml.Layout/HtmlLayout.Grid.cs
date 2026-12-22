// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneHtml.Layout;

public sealed partial class HtmlLayout
{
    private sealed partial class Builder
    {
        private readonly Dictionary<(AngleSharp.Dom.IElement Element, double Reference, bool Minimum), double> _intrinsicWidths = new();

        private double IntrinsicItemWidth(LayoutChild child, double reference, bool minimum = false)
        {
            if (child.Text is not null) return ProbeIntrinsicWidth(child, reference, minimum);
            var key = (child.Element, reference, minimum);
            if (_intrinsicWidths.TryGetValue(key, out var width)) return width;
            width = ProbeIntrinsicWidth(child, reference, minimum);
            if (_intrinsicWidths.Count < 4096) _intrinsicWidths[key] = width;
            return width;
        }

        // Resolve a child's intrinsic contribution without emitting render boxes or
        // positioned descendants. Containers need their own axis and gap rules.
        private double ProbeIntrinsicWidth(LayoutChild child, double reference, bool minimum)
        {
            var style = child.Style;
            var inset = Insets(style, reference, false);
            if (ContentSize(style.Width, reference, style.Text.FontSize, style.BorderBox, inset) is { } fixedWidth)
                return inset + Limit(fixedWidth, style.MinWidth, style.MaxWidth, reference, style.Text.FontSize, style.BorderBox, inset);
            if (_intrinsicDepth >= 48 || !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
                return EstimateWidth(child.Element, style, reference);

            var saved = (_probing, _maxContentProbe, _minContentProbe);
            _intrinsicDepth++;
            (_probing, _maxContentProbe, _minContentProbe) = (true, !minimum, minimum);
            try
            {
                if (IsContainer(style.Display) && child.Text is null && GetReplacement(child.Element, style, reference) is null)
                {
                    var innerWidth = Math.Max(0, reference - inset);
                    var inner = new Flow(this, new Plane(), 0, 0, innerWidth, null, style, _fixed);
                    var items = Children(child.Element, style, inner);
                    var gap = style.ColumnGap.Resolve(innerWidth, style.Text.FontSize, _rootFont);
                    double width;
                    if (style.Display is HtmlDisplay.Grid or HtmlDisplay.InlineGrid)
                    {
                        var (columns, _) = ArrangeGrid(items, style);
                        width = GridColumnSizes(items, style, innerWidth, null, gap, columns, minimum).Sum() + gap * (columns - 1);
                    }
                    else if (style.FlexColumn || minimum && style.FlexWrap)
                        width = items.Count == 0 ? 0 : items.Max(item => IntrinsicItemWidth(item, innerWidth, minimum) + item.Margin.Horizontal);
                    else
                        width = items.Sum(item => IntrinsicItemWidth(item, innerWidth, minimum) + item.Margin.Horizontal) + gap * Math.Max(0, items.Count - 1);
                    return inset + Limit(width, style.MinWidth, style.MaxWidth, reference, style.Text.FontSize, style.BorderBox, inset);
                }

                var available = minimum ? 0 : reference;
                var parent = new Flow(this, new Plane(), 0, 0, available, null, style, _fixed);
                return RenderItem(child, parent, null, null).Width;
            }
            finally
            {
                _intrinsicDepth--;
                (_probing, _maxContentProbe, _minContentProbe) = saved;
            }
        }

        private static (int Columns, int Rows) ArrangeGrid(List<LayoutChild> children, in HtmlStyle style)
        {
            // Auto-flow is the same search on transposed coordinates for column flow.
            var columnFlow = style.GridFlowColumn;
            var wrap = (columnFlow ? style.GridRows : style.GridColumns)?.Length ?? 1;
            foreach (var child in children)
                wrap = Math.Max(wrap, columnFlow ? Math.Max(1, child.Style.GridRow) - 1 + child.Style.GridRowSpan
                    : Math.Max(1, child.Style.GridColumn) - 1 + child.Style.GridColumnSpan);
            PlaceGridChildren(children, wrap, columnFlow);
            var columns = Math.Max(1, style.GridColumns?.Length ?? 0);
            var rows = style.GridRows?.Length ?? 0;
            foreach (var child in children)
            {
                if (columnFlow)
                {
                    (child.Row, child.Column) = (child.Column, child.Row);
                    (child.RowSpan, child.ColumnSpan) = (child.ColumnSpan, child.RowSpan);
                }
                columns = Math.Max(columns, child.Column + child.ColumnSpan);
                rows = Math.Max(rows, child.Row + child.RowSpan);
            }
            return (columns, rows);
        }

        private static CssTrack GridTrack(CssTrack[]? explicitTracks, CssTrack[]? implicitTracks, int index)
        {
            var count = explicitTracks?.Length ?? 0;
            return index < count ? explicitTracks![index] : implicitTracks is null ? default : implicitTracks[(index - count) % implicitTracks.Length];
        }

        private double[] GridColumnSizes(List<LayoutChild> children, in HtmlStyle style, double reference, double? available, double gap, int count, bool minimum = false)
        {
            var tracks = new CssTrack[count];
            var sizes = new double[count];
            var limits = new double[count];
            var fonts = style.Text.FontSize;
            for (var i = 0; i < count; i++)
            {
                var track = tracks[i] = GridTrack(style.GridColumns, style.GridAutoColumns, i);
                sizes[i] = Math.Max(ContentSize(track.Length, available, fonts, false, 0) ?? 0,
                    ContentSize(track.Minimum, available, fonts, false, 0) ?? 0);
            }
            // A single auto column fills a definite grid without needing intrinsic
            // probes for every item (including long one-column lists).
            if (count == 1 && available is { } single && tracks[0].MinKind == CssTrackBreadth.Auto && tracks[0].MaxKind == CssTrackBreadth.Auto)
            {
                sizes[0] = Math.Max(sizes[0], single);
                return sizes;
            }
            foreach (var child in children)
            {
                var i = child.Column;
                if (child.ColumnSpan == 1)
                {
                    var track = tracks[i];
                    if (track.MinKind is CssTrackBreadth.MaxContent or CssTrackBreadth.MinContent)
                        sizes[i] = Math.Max(sizes[i], Contribution(child, track.MinKind == CssTrackBreadth.MinContent));
                    if (track.MaxKind is CssTrackBreadth.Auto or CssTrackBreadth.MaxContent or CssTrackBreadth.MinContent ||
                        available is null && track.MaxKind == CssTrackBreadth.Fraction)
                        limits[i] = Math.Max(limits[i], Contribution(child, minimum || track.MaxKind == CssTrackBreadth.MinContent));
                }
                else if (available is null)
                {
                    // Supply the unmet width to intrinsic tracks crossed by a span.
                    var share = Contribution(child, minimum) - gap * (child.ColumnSpan - 1);
                    var eligible = 0;
                    for (var j = i; j < i + child.ColumnSpan; j++)
                    {
                        share -= Math.Max(sizes[j], limits[j]);
                        if (tracks[j].MaxKind != CssTrackBreadth.Length) eligible++;
                    }
                    if (share > 0 && eligible > 0)
                        for (var j = i; j < i + child.ColumnSpan; j++)
                            if (tracks[j].MaxKind != CssTrackBreadth.Length)
                                limits[j] = Math.Max(sizes[j], limits[j]) + share / eligible;
                }
            }
            var remaining = available is { } width ? width - gap * (count - 1) - sizes.Sum() : double.PositiveInfinity;
            var growth = 0d;
            for (var i = 0; i < count; i++) growth += Math.Max(0, limits[i] - sizes[i]);
            if (remaining > 0 && growth > 0)
            {
                var scale = Math.Min(1, remaining / growth);
                for (var i = 0; i < count; i++) sizes[i] += Math.Max(0, limits[i] - sizes[i]) * scale;
                remaining -= growth * scale;
            }
            if (available is not null && remaining > 0)
            {
                var weight = tracks.Sum(track => track.Fraction);
                if (weight > 0)
                {
                    // A flex track with a larger base size is frozen; the remaining
                    // tracks divide the rest in proportion to their fractions.
                    var free = remaining;
                    for (var i = 0; i < count; i++) if (tracks[i].Fraction > 0) free += sizes[i];
                    var frozen = new bool[count];
                    for (var changed = true; changed;)
                    {
                        changed = false;
                        var unit = free / Math.Max(1, weight);
                        for (var i = 0; i < count; i++)
                        {
                            var fraction = tracks[i].Fraction;
                            if (fraction == 0 || frozen[i] || sizes[i] <= fraction * unit) continue;
                            frozen[i] = changed = true;
                            free -= sizes[i];
                            weight -= fraction;
                        }
                    }
                    var cumulative = 0d;
                    var previous = 0d;
                    for (var i = 0; i < count; i++)
                    {
                        if (frozen[i] || tracks[i].Fraction == 0) continue;
                        cumulative += tracks[i].Fraction;
                        var end = Math.Floor(free * cumulative / Math.Max(1, weight) * 64) / 64;
                        sizes[i] = Math.Max(sizes[i], end - previous);
                        previous = end;
                    }
                }
                else
                {
                    var auto = tracks.Count(track => track.MaxKind == CssTrackBreadth.Auto);
                    if (auto != 0)
                        for (var i = 0; i < count; i++) if (tracks[i].MaxKind == CssTrackBreadth.Auto) sizes[i] += remaining / auto;
                }
            }
            return sizes;

            double Contribution(LayoutChild child, bool min) => IntrinsicItemWidth(child, reference, min) + child.Margin.Horizontal;
        }
    }
}
