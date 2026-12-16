using AngleSharp.Dom;
using AwAUI.UI;
using ShoneHtml.Layout;
using LayoutPoint = ShoneHtml.Layout.Point;

namespace ShoneHtml.AwAUI;

public sealed partial class HtmlAwAUILayoutSurface
{
    private readonly Dictionary<IElement, HtmlDrawItem> _boxItems = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IElement, LayoutPoint> _nestedOffsets = new(ReferenceEqualityComparer.Instance);

    private LayoutPoint _viewportScroll;

    // The outer AwAUI viewport already translates its children. Only DOM geometry
    // needs this offset; applying it again in the paint frame would scroll twice.
    internal void UpdateViewportScroll(ScrollController? controller)
    {
        if (controller == null || _disposed) return;
        _viewportScroll = new(controller.OffsetX, controller.OffsetY);
        ReportViewport();
    }

    private void ReportViewport()
    {
        if (_result is null) return;
        _page.ReportSurfaceMetrics(new(_width, _height, _result.Width, _result.Height, _scrollOffset.X + _viewportScroll.X, _scrollOffset.Y + _viewportScroll.Y));
    }

    private LayoutPoint NestedOffset(IElement element) => _nestedOffsets.GetValueOrDefault(element);

    private HtmlDomRect PlaceBox(IElement element, HtmlDomRect box)
    {
        if (!_boxItems.TryGetValue(element, out var item)) return box;
        var offset = item.Fixed ? default : new LayoutPoint(_scrollOffset.X + _viewportScroll.X, _scrollOffset.Y + _viewportScroll.Y);
        for (var parent = item.ScrollParent; parent != null; parent = parent.Parent)
        {
            var scroll = parent.Clamp(NestedOffset(parent.Element));
            offset = new(offset.X + scroll.X, offset.Y + scroll.Y);
        }
        return box with { X = box.X - offset.X, Y = box.Y - offset.Y };
    }

    private HtmlDomRect? ScrollPort(IElement element)
    {
        if (_result == null || !_result.RegionsByElement.TryGetValue(element, out var region)) return null;
        var port = region.Port;
        return PlaceBox(element, new(port.X, port.Y, port.Width, port.Height));
    }

    private HtmlLayoutMetrics? NestedMetrics(IElement element)
    {
        if (_result == null || !_result.RegionsByElement.TryGetValue(element, out var region)) return null;
        var offset = region.Clamp(NestedOffset(element));
        var port = region.Port;
        return new(port.Width, port.Height, port.Width + region.MaxX, port.Height + region.MaxY, offset.X, offset.Y);
    }

    private void ScrollNested(IElement element, double x, double y)
    {
        if (_result == null || !_result.RegionsByElement.TryGetValue(element, out var region)) return;
        var next = region.Clamp(new(x, y));
        if (next == NestedOffset(element)) return;
        _nestedOffsets[element] = next;
        _frame = null;
        _page.ScriptHost?.QueueGeometryObservation();
        if (SurfaceRef.Current is DrawingSurfaceElement surface) surface.InvalidatePaint();
    }
}
