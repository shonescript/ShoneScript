// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using AngleSharp.Dom;

namespace ShoneHtml;

/// <summary>One completed layout pass. CSSOM used sizes precede transforms, clipping and paint fragmentation.</summary>
internal sealed class HtmlUsedLayout
{
    internal readonly record struct Box(double Width, double Height, double PercentBasis, double? HeightBasis,
        double? MarginLeft, double? MarginRight, double ScrollWidth = 0);
    internal readonly record struct Grid(IReadOnlyList<double> Columns, IReadOnlyList<double> Rows);

    private readonly Dictionary<IElement, Box> _boxes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IElement, Grid> _grids = new(ReferenceEqualityComparer.Instance);

    internal void SetBox(IElement element, double width, double height, double percentBasis,
        double? heightBasis = null, double? marginLeft = null, double? marginRight = null, double scrollWidth = 0) =>
        _boxes[element] = new(width, height, percentBasis, heightBasis, marginLeft, marginRight, scrollWidth);

    internal void SetHorizontalMargins(IElement element, double left, double right)
    {
        if (_boxes.TryGetValue(element, out var box))
            _boxes[element] = box with { MarginLeft = left, MarginRight = right };
    }

    internal void SetGrid(IElement element, IReadOnlyList<double> columns, IReadOnlyList<double> rows) =>
        _grids[element] = new(columns, rows);

    internal Box? GetBox(IElement element) => _boxes.TryGetValue(element, out var box) ? box : null;
    internal Grid? GetGrid(IElement element) => _grids.TryGetValue(element, out var grid) ? grid : null;
}
