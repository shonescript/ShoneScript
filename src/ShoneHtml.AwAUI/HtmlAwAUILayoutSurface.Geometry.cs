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
    private bool _movingBoxRead;
    internal Func<ScrollController?>? ViewportController { get; init; }
    private LayoutPoint PageOffset => _scrollOffset + _viewportScroll;

    internal void UpdateViewportScroll()
    {
        if (_disposed || !ReadViewportScroll()) return;
        ReportViewport();
        if (SurfaceRef.Current is DrawingSurfaceElement surface) surface.InvalidatePaint();
    }

    private void ScrollPage(double x, double y)
    {
        if (ViewportController?.Invoke() is { ViewportSize: { Width: > 0, Height: > 0 } } controller)
        {
            // DOM scrolling and user scrolling use the same scrollbar and reference box.
            _scrollOffset = default;
            _frame = null;
            controller.JumpTo(x, y);
            UpdateViewportScroll();
        }
        else SetScrollOffset((float)x, (float)y);
    }

    private bool ReadViewportScroll()
    {
        var controller = ViewportController?.Invoke();
        var offset = controller is null ? default : new LayoutPoint(controller.OffsetX, controller.OffsetY);
        if (offset == _viewportScroll) return false;
        _viewportScroll = offset;
        _frame = null;
        return true;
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
        _movingBoxRead |= item.Geometry?.Motion is not null || item.ScrollParent is { MovesWithMotion: true };
        if (_frame is { } frame)
        {
            var placed = frame.Place(item).Bounds;
            return box with { X = box.X + placed.X - item.Bounds.X, Y = box.Y + placed.Y - item.Bounds.Y };
        }
        var offset = item.Fixed ? default : PageOffset;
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
