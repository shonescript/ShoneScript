using System.Numerics;
using AngleSharp.Dom;
using AwAUI.Platform;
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

    private void OnSurfaceWheel(WheelEvent e)
    {
        if (_disposed || e.DefaultPrevented || (e.DeltaX == 0 && e.DeltaY == 0) ||
            SurfaceRef.Current is not DrawingSurfaceElement surface || Root?.Pipeline is not RenderPipeline pipeline) return;
        if (_result is null) EnsureLayoutBoxes();
        if (_result is not { ScrollRegions.Count: > 0 } layout) return;

        // Undo host transforms and the canvas origin. PaintDocument compensates for AwAUI's
        // native scrolling; the HTML frame already includes that offset in its placements.
        if (!Matrix3x2.Invert(pipeline.GetElementTransform(surface), out var inverse)) return;
        var position = Vector2.Transform(new Vector2(e.Position.X, e.Position.Y), inverse);
        var bounds = surface.BoundingRect;
        var content = surface.LastContentBox;
        var point = new LayoutPoint(position.X - bounds.X - content.X, position.Y - bounds.Y - content.Y) - _viewportScroll;

        // Several wheel events may arrive before repaint. Hit-test using the latest offsets.
        var frame = _frame ?? new HtmlScrollFrame(layout, new(0, 0, _frameSize.Width, _frameSize.Height), PageOffset, NestedOffset)
        {
            AnimationTime = _paintedFrame?.AnimationTime ?? DocumentAnimationTime()
        };
        if (frame.HitTest(point) is not { } hit) return;
        var region = layout.RegionsByElement.GetValueOrDefault(hit.Element) ?? hit.ScrollParent;
        for (; region is not null; region = region.Parent)
        {
            var current = region.Clamp(NestedOffset(region.Element));
            double dx = region.UserX ? e.DeltaX : 0;
            double dy = region.UserY ? e.DeltaY : 0;
            if (e.DeltaMode == WheelDeltaMode.Page)
            {
                var window = Root.ViewportSize;
                dx = PageDelta(dx, window.Width, region.Port.Width);
                dy = PageDelta(dy, window.Height, region.Port.Height);
            }
            var next = region.Clamp(current.Offset(dx, dy));
            if (next == current) continue;
            SetNestedOffset(region.Element, next);
            e.PreventDefault();
            e.StopPropagation();
            return;
        }

        // AwAUI already normalizes lines and Shift. Match ScrollManager.PageSize for page units.
        static double PageDelta(double pixels, double window, double port) =>
            window > 0 ? pixels / window * Math.Max(40, port * .875) : 0;
    }

    private void ScrollNested(IElement element, double x, double y)
    {
        if (_result == null || !_result.RegionsByElement.TryGetValue(element, out var region)) return;
        var next = region.Clamp(new(x, y));
        if (next != NestedOffset(element)) SetNestedOffset(element, next);
    }

    private void SetNestedOffset(IElement element, LayoutPoint next)
    {
        _nestedOffsets[element] = next;
        _frame = null;
        _page.ScriptHost?.QueueGeometryObservation();
        if (SurfaceRef.Current is DrawingSurfaceElement surface) surface.InvalidatePaint();
    }
}
