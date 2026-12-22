// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using ShoneHtml;
using Color = ShoneHtml.HtmlColor;

namespace ShoneHtml.Layout;

public readonly record struct HtmlDrawItem(Rect Bounds, IElement Element, Color? Background,
    Color BorderColor, double BorderWidth, string? Text, HtmlTextStyle TextStyle,
    Rect? ImageBounds = null, Rect? ControlBounds = null, bool Fixed = false, HtmlScrollRegion? ScrollParent = null,
    double Opacity = 1, double BorderRadius = 0)
{
    internal int PaintLayer { get; init; }
    internal bool IsEllipse { get; init; }
    internal string? Pseudo { get; init; }
    internal HtmlSticky? Sticky { get; init; }
    internal PaintGeometry? Geometry { get; init; }
    internal HtmlPaintGroup? EffectGroup { get; init; }
    internal string? ObjectFit { get; init; }
    internal double ControlRowHeight { get; init; }
    internal bool Hidden { get; init; }
    public string? MarkerType { get; init; }
    internal TextPaint? TextDecoration { get; init; }
    internal sealed record TextPaint(string Lines, string Style, Color? Ink, CssShadow[]? Shadows, double Opacity)
    {
        internal double Outset(double font)
        {
            var d = Lines == "none" ? 0 : Math.Max(4, font / 3);
            if (Shadows is not null)
                foreach (var s in Shadows)
                    d = Math.Max(d, Math.Max(Math.Abs(s.X.Value), Math.Abs(s.Y.Value)) + s.Blur.Value * 1.5 + 2);
            return d;
        }
    }
    internal BackgroundPaint? Backdrop { get; init; }
    internal sealed record BackgroundPaint(string Image, string? Size, string? Position, string? Repeat, double RootFont,
        IElement? Sheet, string? PositionX, string? PositionY);
    internal MaskPaint? Mask { get; init; }
    internal sealed record MaskPaint(string Image, string? Composite, CssSides<double> Insets, double RootFont);
    internal BorderPaint? Borders { get; init; }
    internal BoxEffects? Effects { get; init; }
    internal sealed record BoxEffects(CssOutline? Outline, CssShadow[]? Shadows, double RootFont, double Outset);

    // Paint overflow is not part of the border box, scroll extent or hit target.
    internal Rect PaintBounds
    {
        get
        {
            var d = TextDecoration?.Outset(TextStyle.FontSize) ?? Effects?.Outset ?? 0;
            if (d <= 0) return Bounds;
            var box = LayoutBounds;
            var expanded = new Rect(box.X - d, box.Y - d, box.Width + d * 2, box.Height + d * 2);
            return Geometry is { } geometry ? Project(expanded, geometry.Matrix) : expanded;
        }
    }
    internal sealed record BorderPaint(CssSides<double> Widths, CssSides<Color?> Colors, CssSides<HtmlBorderStyle> Styles);

    /// <summary>Document-space box before CSS transforms. Bounds is the visual AABB.</summary>
    public Rect LayoutBounds => Geometry?.Box ?? Bounds;

    internal sealed record PaintGeometry(CssTransform Matrix, Rect Box, Rect? Image, Rect? Control, HtmlMotion? Motion = null);

    internal bool Contains(Rect placed, Point point)
    {
        if (!placed.Contains(point)) return false;
        if (Geometry is not { Matrix: var m, Box: var box }) return true;
        var position = point.Offset(Bounds.X - placed.X, Bounds.Y - placed.Y);
        return HtmlScrollFrame.InversePoint(position, m, out var local) && box.Contains(local);
    }

    internal static Rect Project(Rect box, in CssTransform m)
    {
        if (m == CssTransform.Identity) return box;
        var dx = m.A * box.Width;
        var dy = m.B * box.Width;
        var ex = m.C * box.Height;
        var ey = m.D * box.Height;
        return new(m.A * box.X + m.C * box.Y + m.E + Math.Min(0, dx) + Math.Min(0, ex),
            m.B * box.X + m.D * box.Y + m.F + Math.Min(0, dy) + Math.Min(0, ey),
            Math.Abs(dx) + Math.Abs(ex), Math.Abs(dy) + Math.Abs(ey));
    }
}

public sealed class HtmlScrollRegion(int index, IElement element, Rect port, HtmlOverflow x, HtmlOverflow y,
    HtmlScrollRegion? parent, bool fixedPosition)
{
    internal const int BarSize = 15;
    public int Index { get; } = index;
    public IElement Element { get; } = element;
    public Rect Port { get; } = port;
    public HtmlOverflow X { get; } = x;
    public HtmlOverflow Y { get; } = y;
    public HtmlScrollRegion? Parent { get; } = parent;
    public bool Fixed { get; } = fixedPosition;
    internal bool IsGenerated { get; init; }
    internal HtmlSticky? Sticky { get; init; }
    internal bool MovesWithSticky { get; init; }
    internal bool MovesWithMotion { get; init; }
    internal HtmlMotion? Motion { get; init; }
    internal Rect LayoutPort { get; init; }
    public Rect? VerticalCull { get; } = parent?.VerticalCull ?? (y == HtmlOverflow.Visible ? null : port);
    public double MaxX { get; private set; }
    public double MaxY { get; private set; }

    public void SetExtent(double right, double bottom)
    {
        MaxX = X is HtmlOverflow.Visible or HtmlOverflow.Clip ? 0 : Math.Max(0, right - Port.Right);
        MaxY = Y is HtmlOverflow.Visible or HtmlOverflow.Clip ? 0 : Math.Max(0, bottom - Port.Bottom);
    }

    public Point Clamp(Point offset) => new(Math.Clamp(offset.X, 0, MaxX), Math.Clamp(offset.Y, 0, MaxY));
    public bool UserX => !IsGenerated && X is HtmlOverflow.Auto or HtmlOverflow.Scroll;
    public bool UserY => !IsGenerated && Y is HtmlOverflow.Auto or HtmlOverflow.Scroll;
    public bool BarX => UserX && (X == HtmlOverflow.Scroll || MaxX > 0);
    public bool BarY => UserY && (Y == HtmlOverflow.Scroll || MaxY > 0);
}

// A projection of the layout for one set of offsets. Painting, hit testing and native controls
// all share its transforms and clips. Parent indices precede child indices in paint order.
public sealed partial class HtmlScrollFrame
{
    private readonly HtmlLayoutResult _layout;
    private readonly RegionFrame[] _regions;
    private readonly Point _offset;
    private readonly Rect _viewport;
    private readonly Point[] _scrollOffsets;
    private static readonly Rect UnboundedClip = new(-1e15, -1e15, 2e15, 2e15);

    public HtmlScrollFrame(HtmlLayoutResult layout, Rect viewport, Point offset, Func<IElement, Point>? elementOffset = null)
        : this(layout, viewport, offset, elementOffset, viewport) { }

    internal HtmlScrollFrame(HtmlLayoutResult layout, Rect viewport, Point offset, Func<IElement, Point>? elementOffset, Rect stickyViewport)
    {
        _stickyViewport = stickyViewport;
        _layout = layout;
        _viewport = viewport;
        _offset = offset;
        _regions = new RegionFrame[layout.ScrollRegions.Count];
        _scrollOffsets = new Point[layout.ScrollRegions.Count];
        if (elementOffset is not null)
            foreach (var region in layout.RegionsByElement.Values) _scrollOffsets[region.Index] = region.Clamp(elementOffset(region.Element));
        _animationTime = layout.TimelineTime;
        UpdateRegions();
    }

    private void UpdateRegions()
    {
        foreach (var region in _layout.ScrollRegions)
        {
            var (translation, parentClip) = ContentSpace(region.Parent, region.Fixed);
            if (region.Sticky is { } sticky) translation = Stick(sticky, translation, region.Parent);
            var port = (region.Motion is { } motion ? HtmlDrawItem.Project(region.LayoutPort, SampleTransform(motion)) : region.Port)
                .Offset(translation.X, translation.Y);
            var inner = port with
            {
                Width = Math.Max(0, port.Width - (region.BarY ? HtmlScrollRegion.BarSize : 0)),
                Height = Math.Max(0, port.Height - (region.BarX ? HtmlScrollRegion.BarSize : 0))
            };
            var clip = Intersect(parentClip, inner, region.X != HtmlOverflow.Visible, region.Y != HtmlOverflow.Visible);
            var parentScrollClip = region.Parent is { } parent ? _regions[parent.Index].ScrollClip : UnboundedClip;
            var scrollClip = Intersect(parentScrollClip, inner, region.X != HtmlOverflow.Visible, region.Y != HtmlOverflow.Visible);
            var scroll = _scrollOffsets[region.Index];
            _regions[region.Index] = new(port, inner, parentClip, clip, scrollClip, new(translation.X - scroll.X, translation.Y - scroll.Y));
        }
    }

    public (Rect Port, Rect Clip) RegionBounds(HtmlScrollRegion region)
    {
        var state = _regions[region.Index];
        return (state.Port, state.ParentClip);
    }

    public (Rect Bounds, Rect Clip) Place(HtmlDrawItem item, Rect? bounds = null)
    {
        var (translate, clip) = ContentSpace(item.ScrollParent, item.Fixed);
        if (item.Sticky is { } sticky) translate = Stick(sticky, translate, item.ScrollParent);
        return ((bounds ?? item.Bounds).Offset(translate.X, translate.Y), clip);
    }

    public IEnumerable<HtmlDrawItem> VisibleItems()
    {
        foreach (var source in _layout.GetVisibleItems(_offset.Y, _offset.Y + _viewport.Height, _offset.Y))
        {
            var item = Sample(source);
            var reach = ObserveEffects(item.EffectGroup);
            var (bounds, clip) = Place(item, item.PaintBounds);
            if (reach > 0) clip = PaintClip(item, reach);
            if (!Intersect(bounds, clip).IsEmpty && !Intersect(Expand(bounds, reach), _viewport).IsEmpty) yield return item;
        }
    }

    public HtmlDrawItem? HitTest(Point point) => _viewport.Contains(point)
        ? _layout.HitTestFrame(point, _offset.Y, this) : null;

    public bool Contains(HtmlDrawItem item, Point point)
    {
        if (item.Hidden) return false;
        item = Sample(item);
        var (bounds, clip) = Place(item);
        return !clip.IsEmpty && clip.Contains(point) && item.Contains(bounds, point) && WithinEffectClips(item.EffectGroup, point);
    }

    public static Rect Intersect(Rect a, Rect b, bool x = true, bool y = true)
    {
        var left = x ? Math.Max(a.Left, b.Left) : a.Left;
        var top = y ? Math.Max(a.Top, b.Top) : a.Top;
        var right = x ? Math.Min(a.Right, b.Right) : a.Right;
        var bottom = y ? Math.Min(a.Bottom, b.Bottom) : a.Bottom;
        return right > left && bottom > top ? new(left, top, right - left, bottom - top) : default;
    }

    private (Point Translation, Rect Clip) ContentSpace(HtmlScrollRegion? parent, bool fixedPosition) =>
        parent is { } region ? (_regions[region.Index].Translation, _regions[region.Index].Clip) :
        (fixedPosition ? default : new(-_offset.X, -_offset.Y), _viewport);

    private readonly record struct RegionFrame(Rect Port, Rect Inner, Rect ParentClip, Rect Clip, Rect ScrollClip, Point Translation);
}

public sealed class HtmlLayoutResult
{
    private const int BatchSize = 16;
    private readonly HtmlDrawItem[] _items;
    private readonly int _flowCount;
    private readonly VerticalRange[] _ranges;
    private readonly int _leaves;

    internal HtmlLayoutResult(double width, double height, HtmlDrawItem[] items, HtmlScrollRegion[] scrollRegions,
        HtmlOverflow viewportX = HtmlOverflow.Auto, HtmlOverflow viewportY = HtmlOverflow.Auto)
    {
        Width = width;
        Height = height;
        ViewportX = viewportX;
        ViewportY = viewportY;
        _items = items;
        HasPaintGroups = Array.Exists(items, static item => item.EffectGroup is not null);
        HasMovingScrollRegions = Array.Exists(scrollRegions, static region => region.Motion is not null);
        ScrollRegions = scrollRegions;
        // Generated boxes can clip their own text, but only the principal box owns DOM scroll state.
        var byElement = new Dictionary<IElement, HtmlScrollRegion>(scrollRegions.Length, ReferenceEqualityComparer.Instance);
        foreach (var region in scrollRegions)
            if (!region.IsGenerated && region.Element is { } element) byElement.TryAdd(element, region);
        RegionsByElement = byElement;
        _flowCount = Array.FindIndex(items, static item => item.Fixed);
        if (_flowCount < 0) _flowCount = items.Length;
        var batches = (_flowCount + BatchSize - 1) / BatchSize;
        _leaves = 1;
        while (_leaves < batches)
            _leaves *= 2;
        _ranges = new VerticalRange[_leaves * 2];
        _ranges.AsSpan(_leaves).Fill(new(double.PositiveInfinity, double.NegativeInfinity));
        for (var i = 0; i < _flowCount; i++)
        {
            var index = _leaves + i / BatchSize;
            var bounds = CullBounds(items[i]);
            _ranges[index] = _ranges[index].Include(new(bounds.Top, bounds.Bottom));
        }
        for (var i = _leaves - 1; i > 0; i--)
            _ranges[i] = _ranges[i * 2].Include(_ranges[i * 2 + 1]);
    }

    public double Width { get; }
    public double Height { get; }
    public HtmlOverflow ViewportX { get; }
    public HtmlOverflow ViewportY { get; }
    public IReadOnlyList<HtmlDrawItem> Items => _items;
    internal HtmlUsedLayout UsedLayout { get; init; } = new();
    public IReadOnlyList<HtmlScrollRegion> ScrollRegions { get; }
    public IReadOnlyDictionary<IElement, HtmlScrollRegion> RegionsByElement { get; }

    internal Size ViewportSize { get; init; }
    internal bool HasPaintGroups { get; }
    internal bool HasMovingScrollRegions { get; }
    internal HtmlAnimationTimeline? Timeline { get; init; }
    internal TimeSpan TimelineTime { get; init; }

    private static Rect CullBounds(HtmlDrawItem item)
    {
        // A sticky subtree can outlive its normal-flow batch, including nested clips.
        if (item.ScrollParent is not { MovesWithSticky: true } and not { MovesWithMotion: true } && item.EffectGroup?.HasBlur != true)
        {
            if (item.ScrollParent?.VerticalCull is { } clip) return clip;
            if (item.Geometry?.Motion is null && item.Sticky is null) return item.PaintBounds;
        }
        return new(0, -double.MaxValue / 2, 1, double.MaxValue);
    }

    // Keep paint order while skipping batches outside the viewport.
    public IEnumerable<HtmlDrawItem> GetVisibleItems(double top, double bottom, double scrollOffset = 0)
    {
        if (!(top < bottom)) yield break;
        foreach (var item in GetVisibleFlowItems(top, bottom)) yield return item;
        for (var i = _flowCount; i < _items.Length; i++)
        {
            var offset = _items[i].Fixed ? scrollOffset : 0;
            var bounds = CullBounds(_items[i]);
            if (bounds.Bottom > top - offset && bounds.Top < bottom - offset) yield return _items[i];
        }
    }

    private IEnumerable<HtmlDrawItem> GetVisibleFlowItems(double top, double bottom)
    {
        if (!MayOverlap(1, top, bottom))
            yield break;
        var pending = new Stack<int>();
        pending.Push(1);
        while (pending.TryPop(out var index))
        {
            if (index < _leaves)
            {
                if (MayOverlap(index * 2 + 1, top, bottom)) pending.Push(index * 2 + 1);
                if (MayOverlap(index * 2, top, bottom)) pending.Push(index * 2);
                continue;
            }
            var start = (index - _leaves) * BatchSize;
            var end = Math.Min(start + BatchSize, _flowCount);
            for (var i = start; i < end; i++)
            {
                var item = _items[i];
                var bounds = CullBounds(item);
                if (bounds.Bottom > top && bounds.Top < bottom)
                    yield return item;
            }
        }
    }

    public IElement? HitTest(double x, double y, double scrollOffset = 0)
    {
        var frame = new HtmlScrollFrame(this, new(-double.MaxValue / 2, -double.MaxValue / 2, double.MaxValue, double.MaxValue),
            new(0, scrollOffset), null, new(0, 0, ViewportSize.Width, ViewportSize.Height));
        return frame.HitTest(new(x, y - scrollOffset))?.Element;
    }

    internal HtmlDrawItem? HitTestFrame(Point point, double offsetY, HtmlScrollFrame frame)
    {
        for (var i = _items.Length - 1; i >= _flowCount; i--)
            if (frame.Contains(_items[i], point)) return frame.Sample(_items[i]);
        return Hit(1, point.Y + offsetY, point, frame);
    }

    private HtmlDrawItem? Hit(int index, double y, Point point, HtmlScrollFrame frame)
    {
        if (!(_ranges[index].Top <= y && y < _ranges[index].Bottom))
            return null;
        if (index < _leaves)
            return Hit(index * 2 + 1, y, point, frame) ?? Hit(index * 2, y, point, frame);
        var start = (index - _leaves) * BatchSize;
        var end = Math.Min(start + BatchSize, _flowCount);
        for (var i = end - 1; i >= start; i--)
        {
            var item = _items[i];
            if (frame.Contains(item, point)) return frame.Sample(item);
        }
        return null;
    }

    private bool MayOverlap(int index, double top, double bottom) => _ranges[index].Top < bottom && _ranges[index].Bottom > top;

    private readonly record struct VerticalRange(double Top, double Bottom)
    {
        internal VerticalRange Include(VerticalRange other) => new(Math.Min(Top, other.Top), Math.Max(Bottom, other.Bottom));
    }
}

public sealed partial class HtmlLayout
{
    private const int MeasurementLimit = 2048;
    private const int MeasurementTextLimit = 128;
    private readonly Dictionary<MeasureKey, Size> _measurements = new();
    private HtmlStyles _styles = new();
    internal Func<HtmlStyles, bool>? PrepareFonts { get; set; }
    private IDocument? _document;
    private long _version;
    private double _width, _height;
    private HtmlViewportRange _viewportRange;
    private Func<string, HtmlTextStyle, Size>? _measure;
    private Func<IElement, string?>? _externalStyleSheet;
    private Func<IElement, Size?>? _imageSize;
    private IElement? _focused, _hovered, _active;
    private bool _dark, _reducedMotion, _scriptingEnabled;
    private HtmlAnimationTimeline _timeline = new();
    private HtmlLayoutResult? _result;

    public HtmlLayoutResult Get(IDocument document, long version, double width, Func<string, HtmlTextStyle, Size> measure,
        double viewportHeight = 0, Func<IElement, string?>? externalStyleSheet = null, Func<IElement, Size?>? imageSize = null,
        IElement? focusedElement = null, IElement? hoveredElement = null, IElement? activeElement = null, bool dark = true,
        HtmlViewportRange viewportRange = default, bool reducedMotion = false, TimeSpan? animationTime = null,
        bool scriptingEnabled = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(measure);
        width = double.IsPositiveInfinity(width) ? 1_000_000 : Nonnegative(width);
        viewportHeight = Nonnegative(viewportHeight);
        if (_result is not null && ReferenceEquals(_document, document) && _version == version && _width == width &&
            _height == viewportHeight && _viewportRange == viewportRange && _measure == measure && _externalStyleSheet == externalStyleSheet && _imageSize == imageSize &&
            ReferenceEquals(_focused, focusedElement) && ReferenceEquals(_hovered, hoveredElement) && ReferenceEquals(_active, activeElement) &&
            _dark == dark && _reducedMotion == reducedMotion && _scriptingEnabled == scriptingEnabled)
            return _result;

        if (_measure != measure || !ReferenceEquals(_document, document))
            _measurements.Clear();
        if (!ReferenceEquals(_document, document)) _timeline = new();
        _timeline.Begin(animationTime);
        _measure = measure;
        _styles.BeginEntries(ReferenceEquals(_document, document) ? _result?.UsedLayout : null, animationTime);
        var refreshStyles = _result is null || !ReferenceEquals(_document, document) || _version != version ||
            _externalStyleSheet != externalStyleSheet || _scriptingEnabled != scriptingEnabled;
        _result = null;
        if (refreshStyles) _styles.Update(document, externalStyleSheet, scriptingEnabled);
        _scriptingEnabled = scriptingEnabled;
        _document = document;
        _version = version;
        _width = width;
        _height = viewportHeight;
        _viewportRange = viewportRange;
        _externalStyleSheet = externalStyleSheet;
        _imageSize = imageSize;
        (_focused, _hovered, _active) = (focusedElement, hoveredElement, activeElement);
        _dark = dark;
        _reducedMotion = reducedMotion;
        BeginStyles();
        try
        {
            if (PrepareFonts?.Invoke(_styles) == true) _measurements.Clear();
            _result = new Builder(_styles, Measure, imageSize, _timeline).Build(document, width, viewportHeight);
            return _result;
        }
        finally
        {
            _timeline.End();
            _styles.EndLayout();
        }
    }

    // A replaced SVG has no descendant layout boxes, but its vector snapshot still needs
    // the same document cascade, media queries and interaction state. Pair with EndLayout.
    internal HtmlStyles BeginStyles()
    {
        _styles.BeginLayout(_width, _height, _focused, _hovered, _active, _dark, _viewportRange, _reducedMotion, groupOpacity: true);
        return _styles;
    }

    // Explicit host invalidation can follow a direct DOM edit without a page version change.
    internal void InvalidateResult() => _result = null;

    public void Clear()
    {
        _styles = new();
        _timeline = new();
        _document = null;
        _measure = null;
        _externalStyleSheet = null;
        _imageSize = null;
        _focused = _hovered = _active = null;
        _result = null;
        _measurements.Clear();
    }

    private Size Measure(string text, HtmlTextStyle style)
    {
        var cache = text.Length <= MeasurementTextLimit;
        var key = new MeasureKey(text, style.FontFamilyList ?? style.FontFamily, style.FontSize, style.Bold, style.Italic);
        if (cache && _measurements.TryGetValue(key, out var size))
            return size;
        var measured = _measure!(text, style);
        size = new(Nonnegative(measured.Width), Nonnegative(measured.Height));
        if (cache)
        {
            if (_measurements.Count >= MeasurementLimit)
                _measurements.Clear();
            _measurements.Add(key, size);
        }
        return size;
    }

    private static double Nonnegative(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1_000_000) : 0;

    private readonly record struct MeasureKey(string Text, string? Family, double Size, bool Bold, bool Italic);

    private sealed partial class Builder(HtmlStyles styles, Func<string, HtmlTextStyle, Size> measure, Func<IElement, Size?>? imageSize, HtmlAnimationTimeline timeline)
    {
        private readonly HtmlUsedLayout _used = new();
        private double _rootFont = HtmlTextStyle.Default.FontSize;
        private PositionContext _fixed = null!;
        private int _specialDepth;
        private bool _probing;
        private bool _maxContentProbe, _minContentProbe, _flexHeightProbe;
        private readonly Dictionary<(IElement Element, double? Width, double Reference, double? Height), double> _flexHeights = new();
        private int _intrinsicDepth;
        private int _flexHeightDepth, _flexLayoutDepth;
        private IElement? _viewportOverflowSource;

        // Intrinsic and flex-height probes walk the same descendants as the final
        // layout. Width constraints change their boxes, not the DOM cascade. Store
        // only probed styles, before blockification or used-size adjustments, and
        // never carry them across builds or into the separate SVG/CSSOM cascade.
        private Dictionary<IElement, ProbeStyle>? _probeStyles;
        private sealed record ProbeStyle(HtmlStyle Style);

        private HtmlStyle ChildStyle(IElement element, in HtmlStyle parent)
        {
            // A probe may have used a different container width than the final pass.
            if (parent.Containers is not null) return styles.Compute(element, parent, _rootFont);
            if (_probeStyles is not null && _probeStyles.TryGetValue(element, out var cached)) return cached.Style;
            var style = styles.Compute(element, parent, _rootFont);
            if (_probing && (_probeStyles ??= new(ReferenceEqualityComparer.Instance)).Count < 1024)
                _probeStyles.Add(element, new(style));
            return style;
        }

        internal HtmlLayoutResult Build(IDocument document, double width, double viewportHeight)
        {
            if (document.DocumentElement is not { } root)
                return new(0, 0, [], []);

            var plane = new Plane();
            var initial = new PositionContext(plane);
            _fixed = new(new Plane());
            var defaults = new HtmlStyle(HtmlTextStyle.Default);
            // The initial containing block supplies a definite height for percentage-sized roots.
            var viewport = new Flow(this, plane, 0, 0, width, viewportHeight > 0 ? viewportHeight : null, defaults, initial);
            var rootStyle = styles.Compute(root, defaults, _rootFont);
            _viewportOverflowSource = root;
            var (viewportX, viewportY) = (rootStyle.OverflowX, rootStyle.OverflowY);
            if (root.LocalName == "html" && viewportX == HtmlOverflow.Visible && viewportY == HtmlOverflow.Visible &&
                document.Body is { LocalName: "body" } body)
            {
                var bodyStyle = styles.Compute(body, rootStyle, rootStyle.Text.FontSize);
                if (bodyStyle.Display != HtmlDisplay.None)
                {
                    (viewportX, viewportY) = (bodyStyle.OverflowX, bodyStyle.OverflowY);
                    _viewportOverflowSource = body;
                }
            }
            Walk(root, defaults, viewport, isRoot: true);
            viewport.FlushLine();
            var viewportBox = new Rect(0, 0, width, viewportHeight);
            PlacePositioned(initial, viewportBox);
            PlacePositioned(_fixed, viewportBox);
            List<HtmlDrawItem> result = [];
            List<HtmlScrollRegion> regions = [];
            // Fixed and absolutely positioned descendants share the root stacking order.
            // Keep their coordinate systems separate when computing scroll extent.
            var layers = plane.AssignPaintLayers(_fixed.Plane);
            var extent = Flatten(plane, result, regions, false);
            if (_fixed.Plane.Items.Count != 0) Flatten(_fixed.Plane, result, regions, true);
            return new(Math.Max(width, extent.X), Math.Max(viewport.Y, extent.Y), InPaintOrder(result, layers), [.. regions],
                ViewportOverflow(viewportX), ViewportOverflow(viewportY))
            { UsedLayout = _used, ViewportSize = new(width, viewportHeight), Timeline = timeline, TimelineTime = timeline.ChangeTime };

            static HtmlOverflow ViewportOverflow(HtmlOverflow overflow) => overflow switch
            {
                HtmlOverflow.Visible => HtmlOverflow.Auto,
                HtmlOverflow.Clip => HtmlOverflow.Hidden,
                _ => overflow
            };
        }

        private void Walk(IElement root, in HtmlStyle parent, Flow flow, bool isRoot = false, HtmlStyle? rootStyle = null,
            double? forceWidth = null, double? forceHeight = null)
        {
            // Keep one frame per open DOM element. Sibling runs do not grow the stack.
            var frames = new Stack<Frame>();
            if (Enter(root, parent, flow, out var rootFrame, isRoot, rootStyle, forceWidth, forceHeight)) PushFrame(rootFrame);
            while (frames.TryPop(out var frame))
            {
                if (frame.Next is not { } child)
                {
                    if (frame.Style.HasAfter) AddGenerated(frame, "after");
                    Leave(frame);
                    continue;
                }
                frames.Push(frame with { Next = frame.OnlyChild ? null : HtmlShadowDom.NextSibling(frame.Element, child) });
                if (child is IText text)
                    frame.Content.AddText(text.Data, frame.Element, frame.Style);
                else if (child is IElement element && Enter(element, frame.Style, frame.Content, out var childFrame))
                    PushFrame(childFrame);
            }

            void PushFrame(in Frame frame)
            {
                if (frame.Style.HasBefore) AddGenerated(frame, "before");
                frames.Push(frame);
            }
        }

        private void AddGenerated(in Frame frame, string pseudo)
        {
            var generated = styles.Compute(frame.Element, frame.Style, _rootFont, pseudo: pseudo);
            if (generated.Display == HtmlDisplay.None || generated.GeneratedContent is not { } value) return;
            // An empty string still generates a box. Keep its owner for hit testing,
            // but never walk the owner's children again or replace its used size.
            if (generated.Position is HtmlPosition.Absolute or HtmlPosition.Fixed)
            {
                QueuePositioned(frame.Element, generated, frame.Content);
                return;
            }
            if (generated.Display == HtmlDisplay.Block)
            {
                // Use normal block layout (including clearance) even for content: ''.
                Enter(frame.Element, frame.Style, frame.Content, out _, rootStyle: generated);
                return;
            }
            if (value.Length != 0) frame.Content.AddText(value, frame.Element, generated);
        }

        // Stable distribution preserves the existing flow/float order within each layer.
        // Paint and hit testing share this one array; geometry stays in its original plane.
        private static HtmlDrawItem[] InPaintOrder(List<HtmlDrawItem> items, int layers)
        {
            if (layers <= 1) return [.. items];
            var offsets = new int[layers + 1];
            foreach (var item in items) offsets[item.PaintLayer + 1]++;
            for (var i = 1; i < layers; i++) offsets[i] += offsets[i - 1];
            var result = new HtmlDrawItem[items.Count];
            foreach (var item in items) result[offsets[item.PaintLayer]++] = item;
            return result;
        }

        private Point Flatten(Plane plane, List<HtmlDrawItem> result, List<HtmlScrollRegion> regions, bool fixedPosition)
        {
            Dictionary<InlinePaint, HtmlPaintGroup>? inlineGroups = null;
            var pending = new Stack<PaintFrame>();
            pending.Push(Open(plane, 0, 0, null, CssTransform.Identity, fixedPosition));
            Point extent = default;
            while (pending.TryPop(out var current))
            {
                if (current.Next == current.Items.Count)
                {
                    if (current.Region is { } region)
                    {
                        var intrinsic = HtmlDrawItem.Project(new(current.X, current.Y, current.Scroll.IntrinsicRight,
                            current.Scroll.IntrinsicBottom), current.Transform);
                        region.SetExtent(Math.Max(current.Right, intrinsic.Right), Math.Max(current.Bottom, intrinsic.Bottom));
                        var box = HtmlDrawItem.Project(current.Items[0].Item.Bounds.Offset(current.X, current.Y), current.Transform);
                        current.Right = region.X == HtmlOverflow.Visible ? Math.Max(box.Right, current.Right) : box.Right;
                        current.Bottom = region.Y == HtmlOverflow.Visible ? Math.Max(box.Bottom, current.Bottom) : box.Bottom;
                    }
                    if (pending.TryPop(out var parent))
                    {
                        if (!current.DetachedPosition) parent.Include(current.Right, current.Bottom);
                        pending.Push(parent);
                    }
                    else extent = new(current.Right, current.Bottom);
                    continue;
                }

                var entry = current.Items[current.Next++];
                var clip = current.Region ?? current.Parent;
                var inlineSticky = current.Region is null ? current.Sticky : null;
                var effectGroup = current.EffectGroup;
                if (entry.Inline is { } inline)
                {
                    inlineGroups ??= new(ReferenceEqualityComparer.Instance);
                    if (entry.OwnInline)
                    {
                        if (inline.Parent is { } ancestor && inlineGroups.TryGetValue(ancestor, out var outerGroup)) effectGroup = outerGroup;
                        var motion = MakeMotion(inline.Element, inline.Style, entry.Item.Bounds);
                        inlineGroups[inline] = effectGroup = new(effectGroup, inline.Element, motion, new(current.X, current.Y),
                            current.Transform, current.Motion, clip, inlineSticky, current.Fixed, HtmlElementMotion.Blurs(inline.Style));
                    }
                    else if (inlineGroups.TryGetValue(inline, out var inlineGroup)) effectGroup = inlineGroup;
                }
                if (entry.Nested is { } nested)
                {
                    PaintFrame child;
                    if (nested.ViewportFixed)
                    {
                        for (var group = effectGroup; group is not null && !group.HasViewportFixedDescendants; group = group.Parent)
                            group.HasViewportFixedDescendants = true;
                        child = Open(nested, 0, 0, null, CssTransform.Identity, true, effectGroup: effectGroup);
                    }
                    else child = Open(nested, current.X, current.Y, clip, current.Transform, current.Fixed, current.Motion, inlineSticky, effectGroup);
                    // Transforms can extend overflow but never shrink the original layout box.
                    if (!child.DetachedPosition && nested.Transform != CssTransform.Identity && nested.Items.Count != 0)
                    {
                        var original = HtmlDrawItem.Project(nested.Items[0].Item.Bounds.Offset(child.X, child.Y), current.Transform);
                        current.Include(original.Right, original.Bottom);
                    }
                    pending.Push(current);
                    if (nested.ContentLayer < 0) child.BackgroundLayer = child.ContentLayer = current.ContentLayer;
                    pending.Push(child);
                    continue;
                }
                var bounds = entry.Item.Bounds;
                var layout = bounds.Offset(current.X, current.Y);
                var moved = HtmlDrawItem.Project(layout, current.Transform);
                var ownScrollBox = current.Next == 1 && current.Region is not null;
                if (!entry.SuppressPaint && bounds.Width > 0 && bounds.Height > 0)
                {
                    var image = entry.Item.ImageBounds?.Offset(current.X, current.Y);
                    var control = entry.Item.ControlBounds?.Offset(current.X, current.Y);
                    var item = entry.Item with
                    {
                        Bounds = moved, Fixed = current.Fixed, PaintLayer = current.Next == 1 ? current.BackgroundLayer : current.ContentLayer,
                        ScrollParent = ownScrollBox ? current.Parent : clip,
                        Sticky = ownScrollBox || current.Region is null ? current.Sticky : null,
                        Geometry = current.Transform == CssTransform.Identity && current.Motion is null ? null : new(current.Transform, layout, image, control, current.Motion),
                        ImageBounds = image is { } img ? HtmlDrawItem.Project(img, current.Transform) : null,
                        ControlBounds = control is { } ctrl ? HtmlDrawItem.Project(ctrl, current.Transform) : null,
                        EffectGroup = effectGroup
                    };
                    if ((entry.OwnInline || current.Next == 1) && item.Mask is not null && effectGroup is { } group && ReferenceEquals(item.Element, group.Owner))
                        group.MaskItem = item;
                    result.Add(item);
                }
                current.Include(ownScrollBox ? current.Region!.Port.Right : moved.Right,
                    ownScrollBox ? current.Region!.Port.Bottom : moved.Bottom);
                pending.Push(current);
            }
            return extent;

            PaintFrame Open(Plane nested, double parentX, double parentY, HtmlScrollRegion? parent, CssTransform transform,
                bool isFixed, HtmlMotion? motion = null, HtmlSticky? sticky = null, HtmlPaintGroup? effectGroup = null)
            {
                var x = parentX + nested.X;
                var y = parentY + nested.Y;
                if (nested.Moves || motion is not null && nested.Transform != CssTransform.Identity)
                    motion = new(motion, transform, nested.Transform, nested.Moves ? nested.Animation : null, x, y);
                // Translate the local plane's pivot into document space before composing ancestors.
                if (nested.Transform != CssTransform.Identity)
                {
                    var combined = transform * nested.Transform.Around(x, y);
                    if (combined.IsFinite) transform = combined;
                }
                if (nested.Sticky is { } constraints) sticky = constraints.Project(nested, x, y, sticky);
                if (nested.Effects && nested.Animation is { } animation && nested.Items.Count > 0 && nested.Items[0].Item.Element is { } owner)
                    effectGroup = new(effectGroup, owner, animation, new(x, y), transform, motion, parent, sticky, isFixed,
                        nested.MayBlur);
                HtmlScrollRegion? region = null;
                if (nested.Scroll is { } scroll)
                {
                    var item = nested.Items[0].Item;
                    var box = item.Bounds.Offset(x, y);
                    var border = item.BorderWidth;
                    var port = new Rect(box.X + border, box.Y + border,
                        Math.Max(0, box.Width - 2 * border), Math.Max(0, box.Height - 2 * border));
                    region = new(regions.Count, item.Element, HtmlDrawItem.Project(port, transform), scroll.X, scroll.Y, parent, isFixed)
                    {
                        IsGenerated = item.Pseudo is not null,
                        Sticky = sticky, MovesWithSticky = sticky is not null || parent?.MovesWithSticky == true,
                        Motion = motion, LayoutPort = port, MovesWithMotion = motion is not null || parent?.MovesWithMotion == true
                    };
                    regions.Add(region);
                }
                return new(nested.PaintItems, x, y, parent, region, nested.Scroll ?? default, transform, motion, sticky,
                    effectGroup, isFixed, nested.ViewportFixed, nested.BackgroundLayer, nested.ContentLayer);
            }
        }

        private bool Enter(IElement element, in HtmlStyle parent, Flow flow, out Frame frame, bool isRoot = false,
            HtmlStyle? rootStyle = null, double? forceWidth = null, double? forceHeight = null)
        {
            frame = default;
            var style = rootStyle ?? ChildStyle(element, parent);
            ResolveCharacterSizes(ref style);
            if (isRoot)
                _rootFont = style.Text.FontSize;
            if (style.Display == HtmlDisplay.None) return false;
            if (!_probing && style.Display != HtmlDisplay.Contents && style.Animations is { } specs) timeline.Bind(element, specs, style.Pseudo);
            if (style.Position is HtmlPosition.Absolute or HtmlPosition.Fixed && rootStyle is null)
            {
                QueuePositioned(element, style, flow);
                return false;
            }
            if (element.LocalName == "br")
            {
                flow.BreakLine(style);
                return false;
            }
            if (style.Display == HtmlDisplay.Contents)
            {
                frame = new(element, HtmlShadowDom.FirstChild(element), style, flow, flow, -1, default, default, default, default);
                return true;
            }

            var closed = IsClosedDisclosure(element);
            var first = style.Pseudo is not null ? null : closed ? HtmlPage.FirstSummary(element) : HtmlShadowDom.FirstChild(element);
            var font = style.Text.FontSize;
            var margin = Resolve(style.Margin, flow.Width, font);
            var padding = Resolve(style.Padding, flow.Width, font);
            var borders = Resolve(style.BorderWidths, flow.Width, font);
            var border = borders.Top;
            // A fieldset's first legend straddles the top border instead of following it.
            var legend = element.LocalName == "fieldset" && element.FirstElementChild?.LocalName == "legend";
            var insets = new Edges(padding.Top + (legend ? 0 : borders.Top), padding.Right + borders.Right, padding.Bottom + borders.Bottom, padding.Left + borders.Left);
            var floating = rootStyle is null && !isRoot && style.Float != HtmlFloat.None;
            if (floating && style.Display is HtmlDisplay.Inline or HtmlDisplay.InlineBlock) style.Display = HtmlDisplay.Block;
            var replacement = style.Pseudo is null ? GetReplacement(element, style, flow.Width, flow.ExplicitHeight) : null;
            if (style.Display == HtmlDisplay.Inline && replacement is null && style.Position == HtmlPosition.Static)
            {
                SpanBox? span = null;
                if (style.Background is not null || style.BackgroundImage is not null || style.MaskImage is not null || style.BoxShadows is not null ||
                    style.Outline is { Style: not HtmlBorderStyle.None } || border > 0 || insets != default || margin.Left != 0 || margin.Right != 0 ||
                    HtmlElementMotion.Effects(style))
                {
                    flow.PlacePendingSpace(insets.Left, CanWrap(style.WhiteSpace));
                    flow.Spacer(margin.Left);
                    span = flow.OpenSpan(element, style, border, insets);
                    flow.Spacer(insets.Left);
                }
                frame = new(element, first, style, flow, flow, -1, default, margin, insets, span, OnlyChild: closed);
                return true;
            }

            var isAtomic = style.Display is HtmlDisplay.Inline or HtmlDisplay.InlineBlock or HtmlDisplay.InlineFlex or HtmlDisplay.InlineGrid;
            var scrolls = HasOverflowBox(element, style);
            var composedTransform = CssTransform.Compose(style.Translate, style.Rotate, style.Scale, style.Transform);
            var transforms = HtmlElementMotion.Moves(style) || composedTransform is not null && CssTransform.IsValid(composedTransform);
            var containsFixed = transforms || HtmlElementMotion.Blurs(style);
            var isolated = floating || containsFixed || HtmlElementMotion.Effects(style) || isAtomic || style.Position != HtmlPosition.Static || scrolls;
            if (!isAtomic && !floating)
            {
                flow.FlushLine();
                margin = margin with { Top = flow.BlockStart(margin.Top, style.Clear) };
            }
            var contentPlane = isolated ? new Plane { StackingContext = containsFixed } : flow.Plane;
            var available = Math.Max(0, flow.Width - margin.Horizontal);
            var preferred = ContentSize(style.Width, flow.Width, font, style.BorderBox, insets.Horizontal);
            var explicitHeight = ContentSize(style.Height, flow.ExplicitHeight, font, style.BorderBox, insets.Vertical);
            var preferredHeight = explicitHeight;
            if (replacement is { } replaced)
            {
                if (!style.WidthAuto && replaced.AttributeWidth is { } attrWidth)
                    preferred ??= Nonnegative(attrWidth - (style.BorderBox ? insets.Horizontal : 0));
                if (!style.HeightAuto && replaced.AttributeHeight is { } attrHeight)
                    preferredHeight ??= Nonnegative(attrHeight - (style.BorderBox ? insets.Vertical : 0));
                var ratio = style.AspectRatio ?? replaced.AspectRatio;
                var widthFromIntrinsic = preferred is null;
                var heightFromIntrinsic = preferredHeight is null;
                preferred ??= ratio is { } r && preferredHeight is { } h ? h * r : replaced.Intrinsic?.Width ?? 0;
                preferredHeight ??= ratio is { } aspect ? preferred.Value / aspect : replaced.Intrinsic?.Height ?? 0;
                var limitedWidth = Limit(preferred.Value, style.MinWidth, style.MaxWidth, flow.Width, font, style.BorderBox, insets.Horizontal);
                var limitedHeight = Limit(preferredHeight.Value, style.MinHeight, style.MaxHeight, flow.ExplicitHeight, font, style.BorderBox, insets.Vertical);
                if (ratio is { } imageRatio)
                {
                    if (heightFromIntrinsic && forceWidth is { } layoutWidth)
                        limitedHeight = Limit((layoutWidth - insets.Horizontal) / imageRatio, style.MinHeight, style.MaxHeight, flow.ExplicitHeight, font, style.BorderBox, insets.Vertical);
                    else if (heightFromIntrinsic && limitedWidth != preferred.Value)
                        limitedHeight = Limit(limitedWidth / imageRatio, style.MinHeight, style.MaxHeight, flow.ExplicitHeight, font, style.BorderBox, insets.Vertical);
                    else if (widthFromIntrinsic && limitedHeight != preferredHeight.Value)
                        limitedWidth = Limit(limitedHeight * imageRatio, style.MinWidth, style.MaxWidth, flow.Width, font, style.BorderBox, insets.Horizontal);
                }
                preferred = limitedWidth;
                preferredHeight = limitedHeight;
            }
            if (!_probing && forceWidth is null && preferred is null && style.WidthFitContent)
            {
                var child = new LayoutChild(element, null, style, margin);
                if (style.Position is HtmlPosition.Absolute or HtmlPosition.Fixed)
                    available = Math.Max(0, flow.Width - margin.Horizontal - (ResolvePosition(style.Left ?? style.Right, flow.Width, font) ?? 0));
                var max = IntrinsicItemWidth(child, flow.Width);
                var min = max > available ? IntrinsicItemWidth(child, flow.Width, minimum: true) : 0;
                preferred = Math.Max(0, Math.Max(min, Math.Min(available, max)) - insets.Horizontal);
            }
            // An auto-width child (including a clearfix) fills its containing block. Probe
            // the intrinsic width first so that child cannot force a shrink-to-fit box to fill the line.
            if (!_probing && forceWidth is null && preferred is null && (floating || style.Display == HtmlDisplay.InlineBlock) &&
                element.FirstElementChild is not null)
                preferred = Math.Max(0, ProbeShrinkWidth(element, style, flow.Width, flow.ExplicitHeight) - insets.Horizontal);
            var outerWidth = forceWidth is { } forced ? Math.Max(insets.Horizontal, forced) : insets.Horizontal +
                Limit(preferred ?? Math.Max(0, available - insets.Horizontal), style.MinWidth, style.MaxWidth, flow.Width, font, style.BorderBox, insets.Horizontal);
            if (!isAtomic && !floating && rootStyle is null && available > outerWidth)
            {
                var autoLeft = style.Margin.Left.Unit == CssUnit.Auto;
                var autoRight = style.Margin.Right.Unit == CssUnit.Auto;
                var slack = (available - outerWidth) / (autoLeft && autoRight ? 2 : 1);
                margin = margin with { Left = autoLeft ? slack : margin.Left, Right = autoRight ? slack : margin.Right };
            }
            if (replacement is null && style.AspectRatio is > 0 and var aspectRatio)
                preferredHeight ??= Nonnegative(style.BorderBox ? outerWidth / aspectRatio - insets.Vertical : (outerWidth - insets.Horizontal) / aspectRatio);
            explicitHeight = forceHeight is { } forcedHeight ? Math.Max(0, forcedHeight - insets.Vertical) : preferredHeight;
            // Clamp a definite height before laying out descendants. Its used content height
            // is their percentage basis, even when min/max-height changed the original value.
            if (explicitHeight is { } definiteHeight)
                explicitHeight = Limit(definiteHeight, style.MinHeight, style.MaxHeight, flow.ExplicitHeight, font, style.BorderBox, insets.Vertical);
            var x = isolated ? 0 : flow.X + margin.Left;
            var y = isolated ? 0 : flow.Y + margin.Top;
            var position = flow.Position;
            if (style.Position != HtmlPosition.Static || containsFixed)
            {
                position = new(contentPlane);
                position.Fixed = containsFixed ? position : flow.Position.Fixed;
            }
            var item = AddBox(contentPlane, element, style, border, insets);
            if (style.HasBorder)
            {
                var box = contentPlane.Items[item];
                contentPlane.Items[item] = box with { Item = box.Item with
                {
                    Borders = new(new(borders.Top, borders.Right, borders.Bottom, borders.Left), style.BorderColors, style.BorderStyles)
                }};
            }
            var contentWidth = outerWidth - insets.Horizontal;
            if (scrolls && replacement is null && style.OverflowY is HtmlOverflow.Scroll or HtmlOverflow.Auto)
            {
                // Measure a wrapping text block at full width first: auto must not create its own overflow.
                var gutter = style.OverflowY == HtmlOverflow.Scroll;
                if (!gutter && explicitHeight is { } limit && first is IText { NextSibling: null } text && CanWrap(style.WhiteSpace))
                {
                    var probe = new Flow(this, new Plane(), 0, 0, contentWidth, limit, style, position);
                    probe.AddText(text.Data, element, style);
                    probe.FlushLine();
                    gutter = probe.Y > limit;
                }
                if (gutter) contentWidth = Math.Max(0, contentWidth - HtmlScrollRegion.BarSize);
            }
            if (style.IsQueryContainer && style.Containers is { } container)
                style.Containers = container with { Width = contentWidth };
            var columns = replacement is null && style.Display is HtmlDisplay.Block or HtmlDisplay.InlineBlock && element.LocalName != "table"
                ? Columns.Create(style, contentWidth, _rootFont) : null;
            var content = new Flow(this, contentPlane, x + insets.Left, y + insets.Top,
                columns?.Width ?? contentWidth, explicitHeight, style, position)
            {
                Columns = columns,
                MinHeight = ContentSize(style.MinHeight, flow.ExplicitHeight, font, style.BorderBox, insets.Vertical) ?? 0
            };
            if (!isolated && columns is null && !IsContainer(style.Display)) content.InheritFloats(flow);
            if (style.Display == HtmlDisplay.ListItem) content.PlaceMarker(element);
            frame = new(element, first, style, flow, content, item, new(x, y, outerWidth, 0), margin, insets, null,
                isolated, isAtomic, border, forceWidth is null && preferred is null, OnlyChild: closed, Floating: floating,
                WrapBefore: isAtomic && CanWrap(parent.WhiteSpace));
            if (style.Pseudo is not null)
            {
                if (style.GeneratedContent is { Length: > 0 } text) content.AddText(text, element, style);
                Leave(frame);
                return false;
            }
            if (replacement is { } substitute)
            {
                // Hidden replaced elements participate in layout but have no paint or hit target.
                if (!style.Visible || substitute.Hidden)
                {
                    Leave(frame);
                    // Flatten still needs the shell's owner and bounds for overflow and transforms.
                    contentPlane.Items[item] = contentPlane.Items[item] with { SuppressPaint = true };
                    return false;
                }
                var surface = new Rect(content.X, content.Top, content.Width, explicitHeight ?? 0);
                var paint = contentPlane.Items[item];
                contentPlane.Items[item] = paint with { Item = paint.Item with
                {
                    ImageBounds = (substitute.Poster || (!substitute.Control && substitute.Alt is null && substitute.Intrinsic is not null)) ? surface : null,
                    ControlBounds = substitute.Control ? surface : null,
                    ControlRowHeight = substitute.ControlRowHeight,
                    ObjectFit = style.ObjectFit
                } };
                if (!substitute.Control && substitute.Alt is not null && element.GetAttribute("alt") != "")
                {
                    var side = Math.Min(16, Math.Min(surface.Width, surface.Height));
                    var icon = new Rect(surface.X, surface.Y, side, side);
                    contentPlane.Items.Add(new(new HtmlDrawItem(icon, element, null, default, 0, null, style.Text) { MarkerType = "broken-image" }));
                }
                if (substitute.Alt is { Length: > 0 } alt && surface.Width > 0 && surface.Height > 0)
                {
                    var measured = MeasureText(alt, style.Text);
                    var iconWidth = substitute.Control ? 0 : Math.Min(surface.Width, 16);
                    var textBox = new Rect(surface.X + iconWidth, surface.Y, Math.Min(surface.Width - iconWidth, measured.Width), Math.Min(surface.Height, measured.Height));
                    contentPlane.Items.Add(new(new(textBox, element, null, default, 0, alt, style.Text)));
                }
                Leave(frame);
                return false;
            }
            // Width probes walk ordinary block wrappers. A nested flex/grid still contributes
            // its tracks or main-axis sum, not the widest child of an ordinary block. Reuse
            // the intrinsic cache instead of recursively running full layout during the probe.
            if (_probing && (!_flexHeightProbe || _intrinsicDepth != 0) && IsContainer(style.Display))
            {
                if (frame.ShrinkWidth)
                {
                    var intrinsic = _specialDepth + _intrinsicDepth < 9
                        ? IntrinsicItemWidth(new(element, null, style, margin), flow.Width, _minContentProbe)
                        : EstimateWidth(element, style, flow.Width);
                    content.MaxUsedWidth = Math.Max(0, intrinsic - insets.Horizontal);
                }
                Leave(frame);
                return false;
            }
            var table = element.LocalName == "table" && style.Display == HtmlDisplay.Block && _specialDepth < 12;
            if ((table || IsContainer(style.Display)) && _specialDepth < 96 && (!_probing || _flexHeightProbe && _intrinsicDepth == 0))
            {
                _specialDepth++;
                try
                {
                    if (table) frame = LayoutTable(element, style, content, frame);
                    else if (style.Display is HtmlDisplay.Flex or HtmlDisplay.InlineFlex) LayoutFlex(element, style, content);
                    else LayoutGrid(element, style, content);
                }
                finally { _specialDepth--; }
                Leave(frame);
                return false;
            }
            return true;
        }

        private void Leave(in Frame frame)
        {
            var flow = frame.Flow;
            if (frame.Item < 0)
            {
                if (frame.Span is { } span)
                {
                    flow.Spacer(frame.Insets.Right);
                    flow.CloseSpan(span);
                    flow.Spacer(frame.Margin.Right);
                }
                return;
            }

            var content = frame.Content;
            if ((frame.IsAtomic || frame.Floating) && frame.ShrinkWidth)
                content.AlignWidth = Math.Min(content.Width, Limit(content.MaxUsedWidth, frame.Style.MinWidth, frame.Style.MaxWidth,
                    flow.Width, frame.Style.Text.FontSize, frame.Style.BorderBox, frame.Insets.Horizontal));
            content.FlushLine();
            content.Columns?.Balance(content, frame.Item + 1);
            var style = frame.Style;
            var font = style.Text.FontSize;
            // A final child's margin can escape an auto-height block, but not a BFC or a padded edge.
            var trailing = !frame.IsAtomic && !frame.Floating && frame.Insets.Bottom == 0 && content.ExplicitHeight is null &&
                style.MinHeight is null && !IsContainer(style.Display) && !HasOverflowBox(frame.Element, style) &&
                frame.Element.LocalName is not ("body" or "html" or "table") ? content.BottomMargin : 0;
            var naturalHeight = content.Y - content.Top - trailing;
            if (frame.IsAtomic || frame.Floating || HasOverflowBox(frame.Element, style))
                naturalHeight = Math.Max(naturalHeight, content.FloatBottom - content.Top);
            var outerHeight = Limit(content.ExplicitHeight ?? Math.Max(0, naturalHeight), style.MinHeight, style.MaxHeight,
                flow.ExplicitHeight, font, style.BorderBox, frame.Insets.Vertical) + frame.Insets.Vertical;
            var width = (frame.IsAtomic || frame.Floating || _probing) && frame.ShrinkWidth
                ? Math.Min(_maxContentProbe || _minContentProbe || _probing && !CanWrap(style.WhiteSpace) ? double.PositiveInfinity : frame.Box.Width,
                    Limit(content.MaxUsedWidth, style.MinWidth, style.MaxWidth, flow.Width, font, style.BorderBox,
                        frame.Insets.Horizontal) + frame.Insets.Horizontal) : frame.Box.Width;
            SetBounds(content.Plane, frame.Item, new(frame.Box.X, frame.Box.Y, width, outerHeight));
            if (style.BorderRadius is { } radius)
            {
                var box = content.Plane.Items[frame.Item];
                var resolved = radius.Resolve(Math.Min(width, outerHeight), font, _rootFont);
                content.Plane.Items[frame.Item] = box with { Item = box.Item with { BorderRadius = Math.Max(0, resolved) } };
            }
            if (!_probing && style.Pseudo is null) _used.SetBox(frame.Element, width, outerHeight, flow.Width, flow.ExplicitHeight, frame.Margin.Left, frame.Margin.Right,
                content.MaxUsedWidth + Resolve(style.Padding, flow.Width, font).Horizontal);
            if (frame.Isolated)
            {
                var plane = content.Plane;
                plane.Moves = HtmlElementMotion.Moves(style);
                plane.Effects = HtmlElementMotion.Effects(style);
                plane.Positioned = style.Position != HtmlPosition.Static;
                plane.StackingContext |= plane.Effects || style.Position is HtmlPosition.Sticky or HtmlPosition.Fixed ||
                    plane.Positioned && style.ZIndex is not null;
                plane.Floating = frame.Floating;
                plane.AtomicInline = frame.IsAtomic;
                plane.MayBlur = HtmlElementMotion.Blurs(style);
                // Out-of-flow motion paths need the final insets and containing border box.
                if ((plane.Moves || plane.Effects) && (style.OffsetPath is null || style.Position is not (HtmlPosition.Absolute or HtmlPosition.Fixed)))
                    plane.Animation = MakeMotion(frame.Element, style, new(frame.Box.X, frame.Box.Y, width, outerHeight),
                        new(-frame.Margin.Left, flow.Top - flow.Y - frame.Margin.Top, flow.Width, flow.ExplicitHeight ?? outerHeight));
            }
            if (frame.Isolated && CssTransform.Compose(style.Translate, style.Rotate, style.Scale, style.Transform) is not null)
                content.Plane.Transform = CssTransform.Resolve(style.Transform, style.Translate, style.Rotate, style.Scale,
                    style.TransformOrigin, width, outerHeight, font, _rootFont);
            // Empty generated boxes (e.g. clearfix) establish a formatting context but have nothing to clip.
            if (HasOverflowBox(frame.Element, style) && (style.Pseudo is null || style.GeneratedContent is { Length: > 0 }))
            {
                // An overflow plane owns the shell and all flow descendants, but not viewport-fixed descendants.
                content.Plane.Scroll = new(style.OverflowX, style.OverflowY,
                    content.X + content.MaxUsedWidth + frame.Insets.Right - frame.Border,
                    content.Y + frame.Insets.Bottom - frame.Border);
            }
            if (content.StickyBounds is { } container)
            {
                var scroll = content.Plane.Scroll is not null && frame.Isolated;
                container.Bounds = new(content.X, content.Top,
                    Math.Max(width - frame.Insets.Horizontal, scroll ? content.MaxUsedWidth : 0),
                    Math.Max(outerHeight - frame.Insets.Vertical, scroll ? naturalHeight : 0));
            }
            if (style.Position == HtmlPosition.Sticky && (style.Top ?? style.Bottom ?? style.Left ?? style.Right) is not null)
            {
                var owner = flow.ItemOwner ?? flow;
                content.Plane.Sticky = new(owner.StickyBounds ??= new(owner.Plane), style.Left, style.Top, style.Right, style.Bottom, font, _rootFont);
            }
            if (!ReferenceEquals(content.Position, flow.Position))
                PlacePositioned(content.Position, new(frame.Box.X + frame.Border, frame.Box.Y + frame.Border,
                    Math.Max(0, width - frame.Border * 2), Math.Max(0, outerHeight - frame.Border * 2)),
                    new Rect(frame.Box.X, frame.Box.Y, width, outerHeight));
            var dx = style.Position == HtmlPosition.Relative ? ResolveRelative(style.Left, style.Right, flow.Width, font) : 0;
            var dy = style.Position == HtmlPosition.Relative ? ResolveRelative(style.Top, style.Bottom, flow.ExplicitHeight, font) : 0;
            if (frame.Floating)
            {
                flow.PlaceFloat(content.Plane, style, frame.Margin, width, outerHeight, dx, dy);
            }
            else if (frame.IsAtomic)
            {
                var totalWidth = width + frame.Margin.Horizontal;
                // The parent controls breaks between atomic inlines. The box's own
                // white-space only governs its contents (e.g. a single-line menu label).
                var wrap = !_maxContentProbe && frame.WrapBefore;
                flow.PlacePendingSpace(totalWidth, wrap);
                if (wrap && flow.HasLineContent && !flow.FitsLine(totalWidth))
                    flow.FlushLine();
                flow.PlaceAtomic(frame, totalWidth, outerHeight, dx, dy, style.Position == HtmlPosition.Static ? 0 : style.ZIndex ?? 0);
            }
            else
            {
                if (frame.Isolated)
                {
                    content.Plane.X = flow.X + frame.Margin.Left + dx;
                    content.Plane.Y = flow.Y + frame.Margin.Top + dy;
                    flow.Plane.AddNested(content.Plane, style.ZIndex ?? 0);
                }
                flow.BottomMargin = CollapseMargins(frame.Margin.Bottom, trailing);
                flow.Y = (frame.Isolated ? flow.Y + frame.Margin.Top : frame.Box.Y) + outerHeight + flow.BottomMargin;
                flow.Columns?.Break(flow.Plane.Items.Count, flow.Y);
                // Unwrapped probe text must not inflate a definite-width child's intrinsic contribution.
                var definite = (_maxContentProbe || _minContentProbe) && style.Width is { Unit: not (CssUnit.Percent or CssUnit.MinPercentPixels) };
                flow.MaxUsedWidth = Math.Max(flow.MaxUsedWidth, Math.Max(width + frame.Margin.Horizontal,
                    (definite || content.Plane.Scroll is { X: not HtmlOverflow.Visible } ? 0 : content.MaxUsedWidth) +
                    frame.Insets.Horizontal + frame.Margin.Left));
            }
        }

        private bool HasOverflowBox(IElement element, in HtmlStyle style) => !ReferenceEquals(element, _viewportOverflowSource) &&
            (style.OverflowX != HtmlOverflow.Visible || style.OverflowY != HtmlOverflow.Visible);

        private static bool IsContainer(HtmlDisplay display) => display is HtmlDisplay.Flex or HtmlDisplay.InlineFlex or HtmlDisplay.Grid or HtmlDisplay.InlineGrid;

        private void ResolveCharacterSizes(ref HtmlStyle style)
        {
            var text = style.Text;
            double? advance = null;
            style.Width = Resolve(style.Width);
            style.Height = Resolve(style.Height);
            style.MinWidth = Resolve(style.MinWidth);
            style.MaxWidth = Resolve(style.MaxWidth);
            style.MinHeight = Resolve(style.MinHeight);
            style.MaxHeight = Resolve(style.MaxHeight);
            style.FlexBasis = Resolve(style.FlexBasis);

            CssLength? Resolve(CssLength? size)
            {
                if (size is not { Unit: CssUnit.Ch } length) return size;
                advance ??= MeasureText("0", text).Width is > 0 and var width ? width : text.FontSize / 2;
                return new(length.Value * advance.Value);
            }
        }

        private double? ContentSize(CssLength? specified, double? reference, double font, bool borderBox, double insets)
        {
            if (specified is not { } length || length.Unit == CssUnit.Percent && reference is null) return null;
            return Nonnegative(length.Resolve(reference ?? 0, font, _rootFont) - (borderBox ? insets : 0));
        }

        private double Limit(double size, CssLength? min, CssLength? max, double? reference, double font, bool borderBox, double insets) =>
            Math.Max(ContentSize(min, reference, font, borderBox, insets) ?? 0,
                Math.Min(Nonnegative(size), ContentSize(max, reference, font, borderBox, insets) ?? double.PositiveInfinity));

        private double ResolveRelative(CssLength? start, CssLength? end, double? reference, double font) =>
            ResolvePosition(start, reference, font) ?? -(ResolvePosition(end, reference, font) ?? 0);

        private double? ResolvePosition(CssLength? offset, double? reference, double font) =>
            offset is { } length && (length.Unit != CssUnit.Percent || reference is not null)
                ? length.Resolve(reference ?? 0, font, _rootFont) : null;

        private void QueuePositioned(IElement element, in HtmlStyle style, Flow flow)
        {
            if (_probing) return;
            var target = style.Position == HtmlPosition.Fixed ? flow.Position.Fixed ?? _fixed : flow.Position;
            (target.Pending ??= []).Add(new(element, style, flow.Plane, flow.X + flow.Cursor, flow.Y, flow.Plane.Items.Count));
        }

        private void PlacePositioned(PositionContext context, Rect box, Rect? borderBox = null)
        {
            if (_specialDepth >= 96 || context.Pending is not { } pending) return;
            _specialDepth++;
            try
            {
                // Fixed descendants discovered while laying out a fixed ancestor also belong here.
                for (var i = 0; i < pending.Count; i++)
                {
                    var item = pending[i];
                    var style = item.Style;
                    var font = style.Text.FontSize;
                    var left = ResolvePosition(style.Left, box.Width, font);
                    var right = ResolvePosition(style.Right, box.Width, font);
                    var top = ResolvePosition(style.Top, box.Height, font);
                    var bottom = ResolvePosition(style.Bottom, box.Height, font);
                    var margin = Resolve(style.Margin, box.Width, font);
                    var display = style.Display switch
                    {
                        HtmlDisplay.InlineFlex => HtmlDisplay.Flex, HtmlDisplay.InlineGrid => HtmlDisplay.Grid,
                        HtmlDisplay.Inline or HtmlDisplay.InlineBlock => HtmlDisplay.Block, _ => style.Display
                    };
                    double? width = null;
                    if (style.Width is null)
                    {
                        if (left is { } x1 && right is { } x2)
                        {
                            var insets = Insets(style, box.Width, vertical: false);
                            width = insets + Limit(box.Width - x1 - x2 - margin.Horizontal - insets,
                                style.MinWidth, style.MaxWidth, box.Width, font, style.BorderBox, insets);
                        }
                        else if (style.Pseudo is not null)
                            width = Insets(style, box.Width, vertical: false) + (style.GeneratedContent is { Length: > 0 } text
                                ? MeasureText(text, style.Text).Width : 0);
                        else if (display == HtmlDisplay.Block && item.Element.FirstElementChild is not null)
                            // Shrink-to-fit needs in-flow box contributions, not the descendants' flattened text.
                            style.WidthFitContent = true;
                        else
                            width = EstimateWidth(item.Element, style, box.Width);
                    }
                    double? height = style.Height is null && top is { } y1 && bottom is { } y2
                        ? Math.Max(0, box.Height - y1 - y2 - margin.Vertical) : null;
                    var parent = new Flow(this, new Plane(), box.X, box.Y, box.Width, box.Height, style, context);
                    var rendered = RenderItem(new(item.Element, null, style with { Display = display }, margin), parent, width, height);
                    var autoX = 0d;
                    var autoY = 0d;
                    if (left is { } insetLeft && right is { } insetRight)
                    {
                        var (start, end) = PositionedAutoMargins(style.Margin.Left, style.Margin.Right,
                            box.Width - insetLeft - insetRight - rendered.Width - margin.Horizontal, vertical: false);
                        autoX = start;
                        if (style.Pseudo is null) _used.SetHorizontalMargins(item.Element, margin.Left + start, margin.Right + end);
                    }
                    if (top is { } insetTop && bottom is { } insetBottom)
                        (autoY, _) = PositionedAutoMargins(style.Margin.Top, style.Margin.Bottom,
                            box.Height - insetTop - insetBottom - rendered.Height - margin.Vertical, vertical: true);
                    // Auto insets use the hypothetical flow position. Isolated ancestors
                    // (including bottom-aligned panels) only get their offsets after layout.
                    var (staticX, staticY) = (item.StaticX, item.StaticY);
                    var stackLevel = style.ZIndex ?? 0;
                    var viewportFixed = ReferenceEquals(context, _fixed);
                    var paintPlane = context.Plane;
                    var (paintX, paintY) = (0d, 0d);
                    var hasStaticAnchor = false;
                    for (var plane = item.Source; plane != null && plane != context.Plane; plane = plane.Parent)
                    {
                        // Effects and z-indexed flex/grid items can own paint without owning the
                        // containing block. Rebase absolute offsets but keep viewport coordinates
                        // for fixed descendants inside the stacking context.
                        if ((style.Position == HtmlPosition.Absolute || viewportFixed) && ReferenceEquals(paintPlane, context.Plane) && plane.StackingContext)
                            paintPlane = plane;
                        if (!viewportFixed && !ReferenceEquals(paintPlane, context.Plane))
                        {
                            paintX += plane.X;
                            paintY += plane.Y;
                        }
                        if (!hasStaticAnchor)
                        {
                            staticX += plane.X;
                            staticY += plane.Y;
                        }
                        if (viewportFixed)
                        {
                            hasStaticAnchor |= plane.ViewportFixed;
                            if (ReferenceEquals(paintPlane, context.Plane) && plane.StackLevel != 0) stackLevel = plane.StackLevel;
                        }
                    }
                    rendered.Plane.ViewportFixed = viewportFixed && !ReferenceEquals(paintPlane, context.Plane);
                    rendered.BoxPlane.StackLevel = stackLevel;
                    rendered.Plane.X = (left is { } l ? box.X + l : right is { } r
                        ? box.Right - r - rendered.Width - margin.Horizontal : staticX) + autoX - paintX;
                    rendered.Plane.Y = (top is { } t ? box.Y + t : bottom is { } b
                        ? box.Bottom - b - rendered.Height - margin.Vertical : staticY) + autoY - paintY;
                    if (style.OffsetPath is not null)
                    {
                        var local = rendered.BoxPlane;
                        var reference = (borderBox ?? box).Offset(-rendered.Plane.X - paintX - local.X, -rendered.Plane.Y - paintY - local.Y);
                        local.Animation = MakeMotion(item.Element, style, new(0, 0, rendered.Width, rendered.Height), reference);
                    }
                    // Preserve document order with relative siblings even though absolute
                    // boxes are measured after all in-flow children.
                    paintPlane.AddNested(rendered.Plane, stackLevel, order: paintPlane == item.Source ? item.Order : null);
                }
            }
            finally { _specialDepth--; }
        }

        private static (double Start, double End) PositionedAutoMargins(CssLength start, CssLength end, double free, bool vertical)
        {
            if (start.Unit != CssUnit.Auto) return (0, end.Unit == CssUnit.Auto ? free : 0);
            if (end.Unit != CssUnit.Auto) return (free, 0);
            // In the inline axis of an LTR document, an over-wide box overflows toward the end.
            return free < 0 && !vertical ? (0, free) : (free / 2, free / 2);
        }

        private int _replacementDepth;

        private Replacement? GetReplacement(IElement element, in HtmlStyle style, double width = 0, double? height = null)
        {
            // Intrinsic-size probes can re-enter layout through nested grid/flex
            // measurements. A malformed or adversarial document must not be able to
            // turn that bounded probe into a process-wide StackOverflowException.
            if (_replacementDepth >= 96) return null;
            _replacementDepth++;
            try { return GetReplacementCore(element, style, width, height); }
            finally { _replacementDepth--; }
        }

        private Replacement? GetReplacementCore(IElement element, in HtmlStyle style, double width = 0, double? height = null)
        {
            if (element.LocalName == "svg")
            {
                // The SVG viewport is a single replaced box. Its descendants belong to the SVG renderer.
                var viewBox = SvgViewBox(element.GetAttribute("viewBox") ?? element.GetAttribute("viewbox"));
                var w = SvgDimension(element.GetAttribute("width"), width, style.Text.FontSize);
                var h = SvgDimension(element.GetAttribute("height"), height, style.Text.FontSize);
                // A viewBox supplies a ratio, not an absolute CSS pixel size.
                var viewport = viewBox is { } box && width > 0
                    ? new Size(width, width * box.Height / box.Width) : viewBox ?? new Size(300, 150);
                return new(viewport, w, h, null, false, HasRatio: viewBox.HasValue);
            }
            if (HtmlCanvas.IsCanvas(element))
                return new(new Size(HtmlCanvas.GetWidth(element), HtmlCanvas.GetHeight(element)), null, null, null, false);
            if (element.LocalName == "iframe")
                return new(new Size(300, 150), ImageDimension(element.GetAttribute("width")),
                    ImageDimension(element.GetAttribute("height")), null, false);
            if (element.LocalName == "video")
            {
                var elementWidth = ImageDimension(element.GetAttribute("width"));
                var elementHeight = ImageDimension(element.GetAttribute("height"));
                var media = imageSize?.Invoke(element);
                var hasMetadata = media is { Width: > 0, Height: > 0 } && double.IsFinite(media.Value.Width) && double.IsFinite(media.Value.Height);
                var intrinsic = hasMetadata ? new Size(Nonnegative(media!.Value.Width), Nonnegative(media.Value.Height)) : new Size(300, 150);
                var poster = !string.IsNullOrWhiteSpace(element.GetAttribute("poster"));
                return new(intrinsic, elementWidth, elementHeight, null, true, HasRatio: hasMetadata)
                { Poster = poster, IsVideo = true };
            }
            if (element.LocalName == "audio")
            {
                if (!element.HasAttribute("controls"))
                    return new(default, null, null, null, false) { Hidden = true };
                return Control(300, 54);
            }
            if (element.LocalName == "img")
            {
                var w = ImageDimension(element.GetAttribute("width"));
                var h = ImageDimension(element.GetAttribute("height"));
                if (imageSize?.Invoke(element) is { Width: > 0, Height: > 0 } size && double.IsFinite(size.Width) && double.IsFinite(size.Height))
                    return new(new(Nonnegative(size.Width), Nonnegative(size.Height)), w, h, null, false);
                var alt = element.GetAttribute("alt");
                const int brokenIcon = 16;
                if (alt is not { Length: > 0 })
                    return new(alt is null ? new Size(brokenIcon, brokenIcon) : default(Size), w, h, "", false);

                // In standards mode fallback text is inline content, not a scaled bitmap.
                var measured = MeasureText(alt, style.Text);
                var fallback = new Size(brokenIcon + measured.Width, Math.Max(brokenIcon, LineHeight(style, measured.Height)));
                var quirks = element.Owner?.Doctype is null;
                return new(fallback, quirks ? w : null, quirks ? h : null, alt, false);
            }
            var font = style.Text.FontSize;
            switch (element.LocalName)
            {
                case "progress": return Control(10 * font, font);
                case "meter": return Control(5 * font, font);
                case "textarea":
                    var columns = PositiveAttribute(element, "cols", 20);
                    var rows = PositiveAttribute(element, "rows", 2);
                    var advance = style.Text.FontFamily == "monospace" ? font * .6 : MeasureText("0", style.Text).Width;
                    var rowHeight = ControlLineHeight(style);
                    return Control(Math.Ceiling(columns * advance) + ScrollbarWidth, rows * rowHeight) with { ControlRowHeight = rowHeight };
                case "select": return MeasureSelect(element, style);
                case "input": return MeasureInput(element, style);
                default: return null;
            }
        }

        private const int ScrollbarWidth = HtmlScrollRegion.BarSize;

        private static Replacement Control(double width, double height, string? label = null) =>
            new(new Size(Nonnegative(width), Nonnegative(height)), null, null, label, true);

        private static int PositiveAttribute(IElement element, string name, int fallback) =>
            int.TryParse(element.GetAttribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) && count > 0
                ? count : fallback;

        private double ControlLineHeight(in HtmlStyle style) => style.LineHeight is null
            ? Math.Round(style.Text.FontSize * 1.125) : LineHeight(style, style.Text.FontSize);

        private Replacement? MeasureInput(IElement element, in HtmlStyle style)
        {
            var type = element.GetAttribute("type")?.ToLowerInvariant();
            switch (type)
            {
                case "hidden": return null;
                case "checkbox": case "radio": return Control(13, 13);
                case "range": return Control(129, 16);
                case "color": return Control(44, 21);
                case "date":
                    // Reserve ten date cells, segment spacing and a calendar indicator, even when empty.
                    return Control(Math.Ceiling(MeasureText("0", style.Text).Width * 10 + style.Text.FontSize * 2.2),
                        ControlLineHeight(style) + 1);
                case "file":
                    var buttonLine = Math.Max(ControlLineHeight(style), Math.Ceiling(MeasureText("Mg", style.Text).Height));
                    return Control(Math.Ceiling(MeasureText("0", style.Text).Width * 34), buttonLine + 6);
                case "button": case "submit": case "reset": case "image":
                    var label = type == "image" ? element.GetAttribute("alt") : element.GetAttribute("value");
                    label ??= type switch { "submit" or "image" => "Submit", "reset" => "Reset", _ => "" };
                    var size = MeasureText(label, style.Text);
                    var button = Control(size.Width, Math.Max(ControlLineHeight(style), Math.Ceiling(size.Height)), label);
                    return type == "image" ? button with { AttributeWidth = ImageDimension(element.GetAttribute("width")),
                        AttributeHeight = ImageDimension(element.GetAttribute("height")) } : button;
            }

            // Text fields reserve whole average character cells and space for a wide
            // final glyph. The live value/placeholder does not change the width.
            var count = PositiveAttribute(element, "size", 20);
            var cell = Math.Ceiling(MeasureText("0", style.Text).Width);
            var extra = Math.Round(MeasureText("M", style.Text).Width);
            return Control(count * cell + extra, ControlLineHeight(style));
        }

        private Replacement MeasureSelect(IElement element, in HtmlStyle style)
        {
            var multiple = element.HasAttribute("multiple");
            var rows = PositiveAttribute(element, "size", multiple ? 4 : 1);
            var list = multiple || rows > 1;
            var width = 0d;
            var line = ControlLineHeight(style);
            var rowHeight = line;
            foreach (var option in element.QuerySelectorAll("option, optgroup"))
            {
                var group = option.LocalName == "optgroup";
                if (group && !list || option.HasAttribute("hidden") ||
                    option.ParentElement is { LocalName: "optgroup" } parent && parent.HasAttribute("hidden")) continue;
                var label = option.GetAttribute("label");
                if (string.IsNullOrEmpty(label)) label = group ? "" : option.TextContent.Trim();
                var measured = MeasureText(label, style.Text with { Bold = group || style.Text.Bold });
                var indent = list && option.ParentElement?.LocalName == "optgroup" ? style.Text.FontSize : 0;
                width = Math.Max(width, Math.Ceiling(measured.Width + indent));
                rowHeight = Math.Max(rowHeight, Math.Round(measured.Height));
            }
            // Listboxes reserve a scrollbar; closed menus reserve the disclosure arrow.
            return list ? Control(width + 4 + ScrollbarWidth, rows * (rowHeight + 2)) with { ControlRowHeight = rowHeight + 2 }
                : Control(width + 22, line + 2);
        }

        private double? SvgDimension(string? value, double? reference, double font)
        {
            var text = value.AsSpan().Trim();
            var unit = CssUnit.Pixels;
            if (text.EndsWith("rem", StringComparison.OrdinalIgnoreCase)) { unit = CssUnit.Rem; text = text[..^3]; }
            else if (text.EndsWith("em", StringComparison.OrdinalIgnoreCase)) { unit = CssUnit.Em; text = text[..^2]; }
            else if (text.EndsWith("px", StringComparison.OrdinalIgnoreCase)) text = text[..^2];
            else if (text.EndsWith("%")) { unit = CssUnit.Percent; text = text[..^1]; }
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
                double.IsFinite(number) && number >= 0 ? ContentSize(new CssLength(number, unit), reference, font, false, 0) : null;
        }

        private static Size? SvgViewBox(string? value)
        {
            Span<Range> parts = stackalloc Range[5];
            var text = value.AsSpan();
            if (text.SplitAny(parts, ", \t\r\n", StringSplitOptions.RemoveEmptyEntries) != 4) return null;
            Span<double> numbers = stackalloc double[4];
            for (var i = 0; i < numbers.Length; i++)
                if (!double.TryParse(text[parts[i]], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]) ||
                    !double.IsFinite(numbers[i])) return null;
            return numbers[2] > 0 && numbers[3] > 0 ? new Size(Nonnegative(numbers[2]), Nonnegative(numbers[3])) : null;
        }

        private static double? ImageDimension(string? value) =>
            int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pixels) && pixels >= 0 ? Nonnegative(pixels) : null;

        private sealed class LayoutChild(IElement element, string? text, HtmlStyle style, Edges margin)
        {
            internal readonly IElement Element = element;
            internal readonly string? Text = text;
            internal readonly HtmlStyle Style = style;
            internal Edges Margin = margin;
            internal double Main;
            internal double AutomaticMinimum;
            internal double FlexBase;
            internal double Weight;
            internal int Row, Column, RowSpan = 1, ColumnSpan = 1;
            internal Rendered? Rendered;
        }

        private sealed class Rendered(Plane plane, Plane boxPlane, double width, double height)
        {
            internal readonly Plane Plane = plane;
            internal Plane BoxPlane => boxPlane;
            internal double Width = width;
            internal double Height = height;

            internal void StretchHeight(double height)
            {
                if (boxPlane.Items.Count == 0) return;
                var item = boxPlane.Items[0].Item;
                var bounds = item.Bounds;
                if (item.Text is not null) return;
                var control = item.ControlBounds;
                boxPlane.Items[0] = boxPlane.Items[0] with { Item = item with
                {
                    Bounds = new(bounds.X, bounds.Y, bounds.Width, height),
                    ControlBounds = control is { } c ? new(c.X, c.Y, c.Width, Math.Max(0, c.Height + height - Height)) : null
                } };
                Height = height;
            }
        }

        private static bool IsClosedDisclosure(IElement element) =>
            element is IHtmlDetailsElement && !element.HasAttribute("open");

        private List<LayoutChild> Children(IElement element, in HtmlStyle style, Flow content)
        {
            List<LayoutChild> children = [];
            Collect(element, style, 0);
            return children.OrderBy(static child => child.Style.Order).ToList();

            void Collect(IElement owner, in HtmlStyle parent, int depth)
            {
                if (depth >= 128) return;
                var closed = IsClosedDisclosure(owner);
                for (var node = closed ? HtmlPage.FirstSummary(owner) : HtmlShadowDom.FirstChild(owner); node is not null; node = closed ? null : HtmlShadowDom.NextSibling(owner, node))
                {
                    if (node is IText text && !string.IsNullOrWhiteSpace(text.Data))
                        children.Add(new(owner, text.Data, new HtmlStyle(parent.Text)
                        {
                            WhiteSpace = parent.WhiteSpace, LineHeight = parent.LineHeight, LetterSpacing = parent.LetterSpacing,
                            WordSpacing = parent.WordSpacing, TextTransform = parent.TextTransform, Visible = parent.Visible
                        }, default));
                    else if (node is IElement child)
                    {
                        var item = ChildStyle(child, parent);
                        if (item.Display == HtmlDisplay.None) continue;
                        if (item.Display == HtmlDisplay.Contents) { Collect(child, item, depth + 1); continue; }
                        ResolveCharacterSizes(ref item);
                        if (item.Position is HtmlPosition.Absolute or HtmlPosition.Fixed)
                        {
                            QueuePositioned(child, item, content);
                            continue;
                        }
                        item.Display = item.Display switch
                        {
                            HtmlDisplay.InlineFlex => HtmlDisplay.Flex, HtmlDisplay.InlineGrid => HtmlDisplay.Grid,
                            HtmlDisplay.Inline or HtmlDisplay.InlineBlock => HtmlDisplay.Block, _ => item.Display
                        };
                        children.Add(new(child, null, item, Resolve(item.Margin, content.Width, item.Text.FontSize)));
                    }
                }
            }
        }

        private Rendered RenderItem(LayoutChild child, Flow content, double? width, double? height, double? referenceWidth = null)
        {
            var plane = new Plane();
            var local = new Flow(this, plane, 0, 0, referenceWidth ?? content.Width, content.ExplicitHeight, child.Style, content.Position)
                { ItemOwner = content };
            if (child.Text is { } text)
            {
                local = new Flow(this, plane, 0, 0, width ?? content.Width, null, child.Style, content.Position);
                local.AddText(text, child.Element, child.Style);
                local.FlushLine();
                return new(plane, plane, width ?? local.MaxUsedWidth, height ?? local.Y);
            }
            Walk(child.Element, child.Style, local, rootStyle: child.Style, forceWidth: width, forceHeight: height);
            var boxPlane = plane.Items.Count > 0 && plane.Items[0].Nested is { } nested ? nested : plane;
            if (child.Style.Position == HtmlPosition.Static && child.Style.ZIndex is { } level && content.IsFlexOrGrid)
            {
                boxPlane.StackingContext = true;
                boxPlane.StackLevel = level;
            }
            var bounds = boxPlane.Items.Count > 0 ? boxPlane.Items[0].Item.Bounds : default;
            return new(plane, boxPlane, bounds.Width, bounds.Height);
        }

        private double Insets(in HtmlStyle style, double reference, bool vertical)
        {
            var font = style.Text.FontSize;
            var padding = Resolve(style.Padding, reference, font);
            var border = Resolve(style.BorderWidths, reference, font);
            return vertical ? padding.Vertical + border.Vertical : padding.Horizontal + border.Horizontal;
        }

        // Reuse the layout walker for padding, replaced content, text metrics and
        // out-of-flow exclusions. Probes never queue positioned children or publish boxes.
        private double ProbeShrinkWidth(IElement element, in HtmlStyle style, double width, double? height)
        {
            var parent = new Flow(this, new Plane(), 0, 0, width, height, style, _fixed);
            _probing = true;
            try { return RenderItem(new(element, null, style, default), parent, null, null).Width; }
            finally { _probing = false; }
        }

        private double EstimateWidth(IElement element, in HtmlStyle style, double reference)
        {
            var padding = Insets(style, reference, false);
            var natural = GetReplacement(element, style, reference);
            if (element.LocalName == "svg" && natural is { AttributeWidth: null, AspectRatio: { } ratio } svg &&
                (ContentSize(style.Height, null, style.Text.FontSize, style.BorderBox, Insets(style, reference, true)) ?? svg.AttributeHeight) is { } h)
                natural = svg with { AttributeWidth = h * ratio };
            var size = natural?.AttributeWidth ?? natural?.Intrinsic?.Width ??
                MeasureText(IsClosedDisclosure(element) ? HtmlPage.FirstSummary(element)?.TextContent ?? "" : element.TextContent, style.Text).Width;
            return padding + Limit(Math.Min(reference, size), style.MinWidth, style.MaxWidth, reference, style.Text.FontSize, style.BorderBox, padding);
        }

        private void LayoutFlex(IElement element, in HtmlStyle style, Flow content)
        {
            // RenderItem performs a second layout pass for automatic column
            // heights. Bound both the probe and the actual nested flex descent.
            if (_flexLayoutDepth >= 8) return;
            _flexLayoutDepth++;
            try { LayoutFlexCore(element, style, content); }
            finally { _flexLayoutDepth--; }
        }

        private void LayoutFlexCore(IElement element, in HtmlStyle style, Flow content)
        {
            var children = Children(element, style, content);
            if (children.Count == 0) return;
            var column = style.FlexColumn;
            var mainSize = column ? content.ExplicitHeight : content.Width;
            var crossSize = column ? content.Width : content.ExplicitHeight;
            var mainGap = (column ? style.RowGap : style.ColumnGap).Resolve(content.Width, style.Text.FontSize, _rootFont);
            var crossGap = (column ? style.ColumnGap : style.RowGap).Resolve(content.Width, style.Text.FontSize, _rootFont);
            var lines = new List<List<LayoutChild>> { new() };
            var lineUsed = 0d;
            foreach (var child in children)
            {
                var item = child.Style;
                var inset = Insets(item, content.Width, column);
                var basis = ContentSize(item.FlexBasis, mainSize, item.Text.FontSize, item.BorderBox, inset) ??
                    ContentSize(column ? item.Height : item.Width, mainSize, item.Text.FontSize, item.BorderBox, inset);
                if (basis is null && column)
                {
                    var width = FlexCrossWidth(child, content, style.AlignItems);
                    basis = Math.Max(0, FlexHeight(child, content, width) - inset);
                }
                var intrinsic = basis ?? Math.Max(0, IntrinsicItemWidth(child, content.Width) - inset);
                child.Main = inset + Limit(intrinsic, column ? item.MinHeight : item.MinWidth, column ? item.MaxHeight : item.MaxWidth,
                    mainSize, item.Text.FontSize, item.BorderBox, inset);
                // An explicit flex-basis (including flex:1's zero basis) can start below
                // the automatic minimum even on a line with positive free space.
                if (item.FlexBasis is not null && mainSize is not null)
                {
                    child.FlexBase = child.Main;
                    child.AutomaticMinimum = FlexMinimum(child, content, column, style.AlignItems);
                    child.Main = Math.Max(child.FlexBase, child.AutomaticMinimum);
                }
                var outer = child.Main + MainMargin(child, column);
                var line = lines[^1];
                if (style.FlexWrap && mainSize is { } available && line.Count > 0 && lineUsed + mainGap + outer > available)
                {
                    lines.Add(line = []);
                    lineUsed = 0;
                }
                lineUsed += outer + (line.Count > 0 ? mainGap : 0);
                line.Add(child);
            }

            var cross = 0d;
            var longest = 0d;
            foreach (var line in lines)
            {
                var totalGap = mainGap * (line.Count - 1);
                var occupied = line.Sum(child => child.Main + MainMargin(child, column)) + totalGap;
                if (mainSize is { } available) FlexSizes(line, available - occupied, column, content, style.AlignItems);
                occupied = line.Sum(child => child.Main + MainMargin(child, column)) + totalGap;
                var actualMain = mainSize ?? Math.Max(occupied, content.MinHeight);
                var free = actualMain - occupied;
                var autoMargins = line.Sum(child => (AutoMainMargin(child, true) ? 1 : 0) + (AutoMainMargin(child, false) ? 1 : 0));
                var autoShare = autoMargins > 0 && free > 0 ? free / autoMargins : 0;
                var (lead, extraGap) = Justification(style.JustifyContent, autoShare > 0 ? 0 : free, line.Count);
                var lineCross = 0d;
                // A single-line row with a definite cross size already knows the
                // stretch target. Pass it into layout so percentage descendants see
                // the used height, not the pre-stretch height.
                var definiteRowCross = !column && !style.FlexWrap ? crossSize : null;
                foreach (var child in line)
                {
                    var desiredWidth = column ? FlexCrossWidth(child, content, style.AlignItems) : child.Main;
                    double? desiredHeight = column ? child.Main : null;
                    if (definiteRowCross is { } rowCross && CanStretchRow(child, style.AlignItems))
                        desiredHeight = FlexStretchHeight(child, content, rowCross);
                    child.Rendered = RenderItem(child, content, desiredWidth, desiredHeight);
                    var rendered = child.Rendered;
                    lineCross = Math.Max(lineCross, column ? rendered.Width + child.Margin.Horizontal : rendered.Height + child.Margin.Vertical);
                }
                if (lines.Count == 1) lineCross = crossSize ?? Math.Max(lineCross, content.MinHeight);
                var main = lead;
                foreach (var child in line)
                {
                    var rendered = child.Rendered!;
                    var margin = child.Margin;
                    var align = Alignment(child.Style.AlignSelf, style.AlignItems);
                    if (!column && definiteRowCross is null && CanStretchRow(child, style.AlignItems))
                        rendered.StretchHeight(FlexStretchHeight(child, content, lineCross));
                    var outerMain = child.Main + MainMargin(child, column);
                    var outerCross = column ? rendered.Width + margin.Horizontal : rendered.Height + margin.Vertical;
                    var spare = lineCross - outerCross;
                    var autoStart = (column ? child.Style.Margin.Left : child.Style.Margin.Top).Unit == CssUnit.Auto;
                    var autoEnd = (column ? child.Style.Margin.Right : child.Style.Margin.Bottom).Unit == CssUnit.Auto;
                    var across = cross + (autoStart || autoEnd
                        ? autoStart ? Math.Max(0, spare) / (autoEnd ? 2 : 1) : 0
                        : AlignmentOffset(align, spare));
                    if (style.FlexWrapReverse && crossSize is { } area) across = area - across - outerCross;
                    if (AutoMainMargin(child, !style.FlexReverse)) main += autoShare;
                    var along = style.FlexReverse ? actualMain - main - outerMain : main;
                    rendered.Plane.X = content.X + (column ? across : along);
                    rendered.Plane.Y = content.Top + (column ? along : across);
                    main += outerMain + mainGap + extraGap;
                    if (AutoMainMargin(child, style.FlexReverse)) main += autoShare;
                }
                longest = Math.Max(longest, occupied);
                cross += lineCross + crossGap;
            }
            // Preserve source/order-modified order in paint even when geometric order is reversed.
            foreach (var child in children) content.Plane.AddNested(child.Rendered!.Plane);
            content.Y += column ? longest : Math.Max(0, cross - crossGap);
            content.MaxUsedWidth = column ? Math.Max(0, cross - crossGap) : longest;

            bool AutoMainMargin(LayoutChild child, bool start) =>
                (column ? start ? child.Style.Margin.Top : child.Style.Margin.Bottom
                        : start ? child.Style.Margin.Left : child.Style.Margin.Right).Unit == CssUnit.Auto;
        }

        private static double MainMargin(LayoutChild item, bool column) => column ? item.Margin.Vertical : item.Margin.Horizontal;

        private bool CanStretchRow(LayoutChild child, HtmlAlign items) => child.Text is null && child.Style.Height is null &&
            child.Style.Margin.Top.Unit != CssUnit.Auto && child.Style.Margin.Bottom.Unit != CssUnit.Auto &&
            Alignment(child.Style.AlignSelf, items) == HtmlAlign.Stretch && GetReplacement(child.Element, child.Style) is null;

        private double FlexStretchHeight(LayoutChild child, Flow content, double lineCross)
        {
            var inset = Insets(child.Style, content.Width, true);
            return inset + Limit(lineCross - child.Margin.Vertical - inset, child.Style.MinHeight, child.Style.MaxHeight,
                content.ExplicitHeight, child.Style.Text.FontSize, child.Style.BorderBox, inset);
        }

        private double? FlexCrossWidth(LayoutChild child, Flow content, HtmlAlign items)
        {
            var style = child.Style;
            if (style.Width is not null) return null;
            var available = Math.Max(0, content.Width - child.Margin.Horizontal);
            if (child.Text is not null) return Math.Min(available, IntrinsicItemWidth(child, available));
            var replacement = GetReplacement(child.Element, style);
            if (replacement is not null) return null;
            if (style.Margin.Left.Unit == CssUnit.Auto || style.Margin.Right.Unit == CssUnit.Auto ||
                Alignment(style.AlignSelf, items) != HtmlAlign.Stretch)
                return Math.Min(available, IntrinsicItemWidth(child, available));
            var padding = Insets(style, content.Width, false);
            return padding + Limit(available - padding, style.MinWidth, style.MaxWidth, content.Width, style.Text.FontSize, style.BorderBox, padding);
        }

        private double FlexHeight(LayoutChild child, Flow content, double? width)
        {
            // A column flex item's automatic main size is measured by rendering a
            // probe. Stop nested probes before an unusually deep/recursive document
            // can consume the CLR stack; normal layout continues with a conservative
            // intrinsic fallback at this boundary.
            if (_specialDepth >= 96 || _flexHeightDepth >= 48)
                return FallbackFlexHeight(child, content);
            var key = (child.Element, width, content.Width, content.ExplicitHeight);
            if (child.Text is null && _flexHeights.TryGetValue(key, out var height)) return height;
            var saved = (_probing, _flexHeightProbe);
            (_probing, _flexHeightProbe) = (true, true);
            _flexHeightDepth++;
            try
            {
                height = RenderItem(child, content, width, null).Height;
                if (child.Text is null && _flexHeights.Count < 4096) _flexHeights[key] = height;
                return height;
            }
            finally
            {
                _flexHeightDepth--;
                (_probing, _flexHeightProbe) = saved;
            }
        }

        private double FallbackFlexHeight(LayoutChild child, Flow content)
        {
            var inset = Insets(child.Style, content.Width, vertical: true);
            if (GetReplacement(child.Element, child.Style) is { Intrinsic: { Height: > 0 } intrinsic })
                return inset + intrinsic.Height;
            return inset + ControlLineHeight(child.Style);
        }

        private double FlexMinimum(LayoutChild child, Flow content, bool column, HtmlAlign alignItems)
        {
            var item = child.Style;
            if (column)
                return item.Height is null && item.MinHeight is null && item.OverflowY == HtmlOverflow.Visible
                    ? FlexHeight(child, content, FlexCrossWidth(child, content, alignItems)) : 0;
            return item.Width is null && item.MinWidth is null && item.OverflowX == HtmlOverflow.Visible
                ? IntrinsicItemWidth(child, content.Width, minimum: true) : 0;
        }

        private void FlexSizes(List<LayoutChild> line, double remaining, bool column, Flow content, HtmlAlign alignItems)
        {
            var grow = remaining > 0;
            foreach (var child in line)
            {
                // Wrap at the hypothetical minimum, but distribute positive space from
                // the basis so equal flex:1 siblings still get equal shares when they fit.
                if (grow && child.Style.FlexGrow > 0 && child.AutomaticMinimum > child.FlexBase)
                {
                    remaining += child.Main - child.FlexBase;
                    child.Main = child.FlexBase;
                }
                child.Weight = grow ? child.Style.FlexGrow : child.Style.FlexShrink * child.Main;
                // With an intrinsic basis only a shrinking line needs a second (min-content) probe.
                if (remaining < 0 && child.Weight > 0 && child.Style.FlexBasis is null)
                    child.AutomaticMinimum = FlexMinimum(child, content, column, alignItems);
            }
            for (var pass = 0; pass < 16 && Math.Abs(remaining) > 0.001; pass++)
            {
                var total = line.Sum(static child => child.Weight);
                if (total <= 0) break;
                var divisor = grow ? Math.Max(1, total) : total;
                var exceeded = false;
                var consumed = 0d;
                foreach (var child in line)
                {
                    if (child.Weight <= 0) continue;
                    var item = child.Style;
                    var inset = Insets(item, content.Width, column);
                    var delta = remaining * child.Weight / divisor;
                    var proposed = child.Main + delta;
                    var actual = inset + Limit(proposed - inset, column ? item.MinHeight : item.MinWidth,
                        column ? item.MaxHeight : item.MaxWidth, column ? content.ExplicitHeight : content.Width, item.Text.FontSize, item.BorderBox, inset);
                    actual = Math.Max(actual, child.AutomaticMinimum);
                    exceeded |= Math.Abs(actual - proposed) > 0.001;
                    if (Math.Abs(actual - proposed) > 0.001) child.Weight = 0;
                    consumed += actual - child.Main;
                    child.Main = actual;
                }
                if (!exceeded || Math.Abs(consumed) <= 0.001 && line.All(static child => child.Weight == 0)) break;
                remaining -= consumed;
            }
        }

        private static HtmlAlign Alignment(HtmlAlign self, HtmlAlign parent) => self != HtmlAlign.Normal ? self :
            parent != HtmlAlign.Normal ? parent : HtmlAlign.Stretch;

        private static double AlignmentOffset(HtmlAlign align, double space) => align switch
        {
            HtmlAlign.Center => space / 2, HtmlAlign.End => space, _ => 0
        };

        private static (double Lead, double Gap) Justification(HtmlAlign align, double space, int count) => align switch
        {
            HtmlAlign.SpaceBetween when space > 0 && count > 1 => (0, space / (count - 1)),
            HtmlAlign.SpaceAround when space > 0 => (space / (2 * count), space / count),
            HtmlAlign.SpaceEvenly when space > 0 => (space / (count + 1), space / (count + 1)),
            _ => (AlignmentOffset(align, space), 0)
        };

        private void LayoutGrid(IElement element, in HtmlStyle style, Flow content)
        {
            var children = Children(element, style, content);
            var (colCount, rowCount) = ArrangeGrid(children, style);
            var colGap = style.ColumnGap.Resolve(content.Width, style.Text.FontSize, _rootFont);
            var rowGap = style.RowGap.Resolve(content.Width, style.Text.FontSize, _rootFont);
            var columns = GridColumnSizes(children, style, content.Width, content.Width, colGap, colCount);
            var rowTracks = new CssTrack[rowCount];
            for (var r = 0; r < rowCount; r++) rowTracks[r] = GridTrack(style.GridRows, style.GridAutoRows, r);
            var rows = ResolveTracks(rowTracks, rowCount, content.ExplicitHeight, rowGap, style.Text.FontSize, stretchAuto: false);
            var columnStarts = TrackStarts(columns, colGap);
            foreach (var child in children)
            {
                var item = child.Style;
                var available = SpanSize(columnStarts, child.Column, child.ColumnSpan, colGap);
                child.Margin = Resolve(item.Margin, available, item.Text.FontSize);
                var inset = Insets(item, available, false);
                var width = item.Width is null && GetReplacement(child.Element, item) is null
                    ? Limit(available - child.Margin.Horizontal - inset, item.MinWidth, item.MaxWidth, available, item.Text.FontSize, item.BorderBox, inset) + inset
                    : (double?)null;
                if (width is { } stretched && Alignment(item.JustifySelf, style.JustifyItems) != HtmlAlign.Stretch)
                    width = Math.Min(stretched, IntrinsicItemWidth(child, available));
                child.Rendered = RenderItem(child, content, width, null, available);
                var height = child.Rendered.Height + child.Margin.Vertical;
                var occupied = rowGap * (child.RowSpan - 1);
                var autoRows = 0;
                for (var r = child.Row; r < child.Row + child.RowSpan; r++)
                {
                    occupied += rows[r];
                    if (IsAutoRow(r, rowTracks, content.ExplicitHeight)) autoRows++;
                }
                if (height > occupied && autoRows != 0)
                    for (var r = child.Row; r < child.Row + child.RowSpan; r++)
                        if (IsAutoRow(r, rowTracks, content.ExplicitHeight)) rows[r] += (height - occupied) / autoRows;
            }
            var slack = Math.Max(content.MinHeight, content.ExplicitHeight ?? 0) - rows.Sum() - rowGap * (rowCount - 1);
            if (slack > 0 && rowTracks.Count(track => track.MaxKind == CssTrackBreadth.Auto) is > 0 and var autoCount)
                for (var r = 0; r < rowCount; r++)
                    if (rowTracks[r].MaxKind == CssTrackBreadth.Auto) rows[r] += slack / autoCount;
            if (!_probing) _used.SetGrid(element, columns, rows);
            var rowStarts = TrackStarts(rows, rowGap);
            foreach (var child in children)
            {
                var item = child.Style;
                var rendered = child.Rendered!;
                var availableHeight = SpanSize(rowStarts, child.Row, child.RowSpan, rowGap);
                var align = Alignment(item.AlignSelf, style.AlignItems);
                if (align == HtmlAlign.Stretch && item.Height is null && GetReplacement(child.Element, item) is null && child.Text is null)
                {
                    var inset = Insets(item, SpanSize(columnStarts, child.Column, child.ColumnSpan, colGap), true);
                    var target = inset + Limit(availableHeight - child.Margin.Vertical - inset, item.MinHeight, item.MaxHeight,
                        content.ExplicitHeight, item.Text.FontSize, item.BorderBox, inset);
                    rendered.StretchHeight(target);
                }
                var availableWidth = SpanSize(columnStarts, child.Column, child.ColumnSpan, colGap);
                var justify = Alignment(item.JustifySelf, style.JustifyItems);
                rendered.Plane.X = content.X + columnStarts[child.Column] + AlignmentOffset(justify, availableWidth - rendered.Width - child.Margin.Horizontal);
                rendered.Plane.Y = content.Top + rowStarts[child.Row] + AlignmentOffset(align, availableHeight - rendered.Height - child.Margin.Vertical);
                content.Plane.AddNested(rendered.Plane);
            }
            content.Y += rows.Length == 0 ? 0 : rowStarts[^1] - rowGap;
            content.MaxUsedWidth = columnStarts[^1] - colGap;
        }

        private static void PlaceGridChildren(List<LayoutChild> children, int columns, bool columnFlow)
        {
            var occupied = new HashSet<(int Row, int Column)>();
            foreach (var child in children)
            {
                child.Row = (columnFlow ? child.Style.GridColumn : child.Style.GridRow) - 1;
                child.Column = (columnFlow ? child.Style.GridRow : child.Style.GridColumn) - 1;
                child.RowSpan = columnFlow ? child.Style.GridColumnSpan : child.Style.GridRowSpan;
                child.ColumnSpan = columnFlow ? child.Style.GridRowSpan : child.Style.GridColumnSpan;
                if (child.Row >= 0 && child.Column >= 0) Reserve(child);
            }
            var autoRow = 0;
            var autoColumn = 0;
            foreach (var child in children)
            {
                if (child.Row >= 0 && child.Column >= 0) continue;
                var row = child.Row >= 0 ? child.Row : child.Column >= 0 ? 0 : autoRow;
                var column = child.Column >= 0 ? child.Column : child.Row >= 0 ? 0 : autoColumn;
                while (column + child.ColumnSpan > columns || Intersects(child, row, column))
                {
                    if (child.Column >= 0) row++;
                    else if (column + child.ColumnSpan >= columns)
                    {
                        row++;
                        column = 0;
                    }
                    else column++;
                }
                if (child.Row < 0 && child.Column < 0)
                {
                    autoRow = row;
                    autoColumn = column + child.ColumnSpan;
                }
                child.Row = row;
                child.Column = column;
                Reserve(child);
            }

            bool Intersects(LayoutChild child, int row, int col)
            {
                for (var r = row; r < row + child.RowSpan; r++)
                    for (var c = col; c < col + child.ColumnSpan; c++)
                        if (occupied.Contains((r, c))) return true;
                return false;
            }

            void Reserve(LayoutChild child)
            {
                for (var r = child.Row; r < child.Row + child.RowSpan; r++)
                    for (var c = child.Column; c < child.Column + child.ColumnSpan; c++)
                        occupied.Add((r, c));
            }
        }

        private double[] ResolveTracks(CssTrack[]? configured, int count, double? available, double gap, double font, bool stretchAuto)
        {
            var sizes = new double[count];
            var remaining = (available ?? 0) - gap * Math.Max(0, count - 1);
            var weight = 0d;
            var auto = 0;
            for (var i = 0; i < count; i++)
            {
                var track = configured is not null && i < configured.Length ? configured[i] : default;
                sizes[i] = Math.Max(ContentSize(track.Length, available, font, false, 0) ?? 0,
                    ContentSize(track.Minimum, available, font, false, 0) ?? 0);
                remaining -= sizes[i];
                weight += track.Fraction;
                if (track.Length is null && track.Fraction == 0) auto++;
            }
            if (remaining > 0 && (weight > 0 || stretchAuto && auto > 0))
            {
                var assigned = 0d;
                var fraction = 0d;
                for (var i = 0; i < count; i++)
                {
                    var track = configured is not null && i < configured.Length ? configured[i] : default;
                    if (weight > 0)
                    {
                        // Snap cumulative fr boundaries to CSS layout units; preserve the remainder.
                        fraction += track.Fraction;
                        var end = Math.Floor(remaining * fraction / Math.Max(1, weight) * 64) / 64;
                        sizes[i] += end - assigned;
                        assigned = end;
                    }
                    else if (track.Length is null) sizes[i] += remaining / auto;
                }
            }
            return sizes;
        }

        private static bool IsAutoRow(int row, CssTrack[]? tracks, double? height) => tracks is null || row >= tracks.Length ||
            (height is null && (tracks[row].Length is null || tracks[row].Length?.Unit == CssUnit.Percent)) ||
            (tracks[row].Length is null && tracks[row].Fraction == 0);

        private static double[] TrackStarts(double[] sizes, double gap)
        {
            var starts = new double[sizes.Length + 1];
            for (var i = 0; i < sizes.Length; i++) starts[i + 1] = starts[i] + sizes[i] + gap;
            return starts;
        }

        private static double SpanSize(double[] starts, int start, int count, double gap) => starts[start + count] - starts[start] - gap;

        private Edges Resolve(CssEdges edges, double width, double font) => new(edges.Top.Resolve(width, font, _rootFont),
            edges.Right.Resolve(width, font, _rootFont), edges.Bottom.Resolve(width, font, _rootFont), edges.Left.Resolve(width, font, _rootFont));

        private HtmlElementMotion MakeMotion(IElement element, in HtmlStyle style, Rect box, Rect pathReference = default) =>
            new(style, !_probing && style.Animations is { } specs ? timeline.Bind(element, specs, style.Pseudo) : [], box, _rootFont, pathReference);

        private HtmlDrawItem.BoxEffects? Effects(in HtmlStyle style)
        {
            var outline = style.Outline is { Style: not HtmlBorderStyle.None } ? style.Outline : null;
            if (outline is null && style.BoxShadows is null) return null;
            var font = style.Text.FontSize;
            double Px(CssLength length) => length.Resolve(0, font, _rootFont);
            var outset = outline is null ? 0 : Px(outline.Width) + Px(outline.Offset);
            if (style.BoxShadows is { } shadows)
                foreach (var shadow in shadows)
                    if (!shadow.Inset)
                        outset = Math.Max(outset, Math.Max(Math.Abs(Px(shadow.X)), Math.Abs(Px(shadow.Y))) +
                            1.5 * Px(shadow.Blur) + Math.Max(0, Px(shadow.Spread)) + 2);
            return new(outline, style.BoxShadows, _rootFont, outset);
        }

        private int AddBox(Plane plane, IElement element, in HtmlStyle style, double border, Edges insets = default)
        {
            var index = plane.Items.Count;
            plane.Items.Add(new(new(default, element, style.Background, style.BorderColor ?? style.Text.Color, border, null, style.Text,
                BorderRadius: style.BorderRadius is { Unit: CssUnit.Pixels } radius ? Math.Max(0, radius.Value) : 0)
            {
                Hidden = !style.Visible,
                Pseudo = style.Pseudo,
                IsEllipse = style.BorderRadius is { Unit: CssUnit.Percent, Value: >= 50, PixelOffset: 0, EmOffset: 0, RemOffset: 0 },
                Effects = Effects(style),
                Mask = style.MaskImage is { } mask ? new(mask, style.MaskComposite,
                    new(insets.Top, insets.Right, insets.Bottom, insets.Left), _rootFont) : null,
                Backdrop = style.BackgroundImage is { } image ? new(image, style.BackgroundSize, style.BackgroundPosition,
                    style.BackgroundRepeat, _rootFont, style.BackgroundSheet, style.BackgroundPositionX, style.BackgroundPositionY) : null
            }));
            return index;
        }

        private static void SetBounds(Plane plane, int index, Rect bounds)
        {
            var entry = plane.Items[index];
            plane.Items[index] = entry with { Item = entry.Item with { Bounds = bounds } };
        }

        private readonly record struct PaintEntry(HtmlDrawItem Item, Plane? Nested = null,
            InlinePaint? Inline = null, bool OwnInline = false, bool InlineBox = false, bool SuppressPaint = false);
        private sealed record InlinePaint(IElement Element, HtmlStyle Style, InlinePaint? Parent);
        private readonly record struct ScrollPlane(HtmlOverflow X, HtmlOverflow Y, double IntrinsicRight, double IntrinsicBottom);
        private record struct PaintFrame(IReadOnlyList<PaintEntry> Items, double X, double Y, HtmlScrollRegion? Parent,
            HtmlScrollRegion? Region, ScrollPlane Scroll, CssTransform Transform, HtmlMotion? Motion, HtmlSticky? Sticky,
            HtmlPaintGroup? EffectGroup, bool Fixed, bool DetachedPosition, int BackgroundLayer, int ContentLayer)
        {
            internal int Next;
            internal double Right = double.NegativeInfinity;
            internal double Bottom = double.NegativeInfinity;

            internal void Include(double right, double bottom)
            {
                Right = Math.Max(Right, right);
                Bottom = Math.Max(Bottom, bottom);
            }
        }
        private readonly record struct Edges(double Top, double Right, double Bottom, double Left)
        {
            internal double Horizontal => Left + Right;
            internal double Vertical => Top + Bottom;
        }

        private readonly record struct Frame(IElement Element, INode? Next, HtmlStyle Style, Flow Flow, Flow Content,
            int Item, Rect Box, Edges Margin, Edges Insets, SpanBox? Span, bool Isolated = false, bool IsAtomic = false,
            double Border = 0, bool ShrinkWidth = false, bool OnlyChild = false, bool Floating = false, bool WrapBefore = false);

        private sealed class Plane
        {
            internal readonly List<PaintEntry> Items = [];
            internal Plane? Parent;
            internal int StackLevel;
            internal double X;
            internal double Y;
            internal ScrollPlane? Scroll;
            internal StickyPlane? Sticky;
            internal bool Positioned, Floating, AtomicInline, StackingContext;
            internal int BackgroundLayer = -1, ContentLayer = -1;
            internal CssTransform Transform = CssTransform.Identity;
            internal HtmlElementMotion? Animation;
            internal bool Moves, Effects, MayBlur, ViewportFixed;
            private bool _hasFloats, _deferred;
            private int _order;
            internal IReadOnlyList<PaintEntry> PaintItems => !_hasFloats ? Items : Items[0].Nested is null
                ? Items.Take(1).Concat(Items.Skip(1).OrderBy(PaintOrder)).ToArray()
                : Items.OrderBy(PaintOrder).ToArray();

            private static int PaintOrder(PaintEntry entry)
            {
                // Within the flow layer, floats sit above block backgrounds but below inline content.
                if (entry.Nested is { Floating: true }) return 1;
                return entry.InlineBox || entry.Item.Text is not null || entry.Nested is { AtomicInline: true } ? 2 : 0;
            }

            // Layout planes are coordinate systems, not necessarily stacking contexts. In particular,
            // a static flex item must not trap a positioned link below an earlier positioned sibling.
            // Collect in tree order before local float sorting. A z-index:auto relative/absolute box
            // paints as a unit with its flow content, but its positioned descendants still participate
            // in the enclosing context. Explicit zero, transforms, effects and sticky/fixed are atomic.
            internal int AssignPaintLayers(Plane viewportFixed)
            {
                var pending = new Stack<Plane>();
                var scan = new Stack<Plane>();
                var participants = new List<Plane>();
                var next = 0;
                pending.Push(this);
                while (pending.TryPop(out var context))
                {
                    if (context.BackgroundLayer >= 0)
                    {
                        // Resume normal flow after negative stacking levels.
                        context.ContentLayer = next++;
                        continue;
                    }
                    context.BackgroundLayer = context.ContentLayer = next++;
                    if (context == this) viewportFixed.PushChildren(scan);
                    else if (!context.StackingContext) continue;
                    context.PushChildren(scan);
                    participants.Clear();
                    var needsSort = false;
                    while (scan.TryPop(out var child))
                    {
                        if (child.Positioned || child.StackingContext)
                        {
                            needsSort |= participants.Count > 0 && participants[^1].StackLevel > child.StackLevel;
                            child._order = participants.Count;
                            participants.Add(child);
                        }
                        if (!child.StackingContext) child.PushChildren(scan);
                    }
                    if (needsSort) participants.Sort(static (a, b) => (a.StackLevel, a._order).CompareTo((b.StackLevel, b._order)));
                    var i = participants.Count;
                    while (i > 0 && participants[i - 1].StackLevel >= 0) pending.Push(participants[--i]);
                    if (i > 0) pending.Push(context);
                    while (i > 0) pending.Push(participants[--i]);
                }
                viewportFixed.BackgroundLayer = viewportFixed.ContentLayer = ContentLayer;
                return next;
            }

            private void PushChildren(Stack<Plane> scan)
            {
                // Inline paint groups are already atomic. Deferred absolute boxes record their
                // original slot because they were measured after their in-flow siblings.
                if (_deferred)
                {
                    foreach (var child in Items.Where(e => e.Inline is null && e.Nested is not null)
                        .Select(e => e.Nested!).OrderBy(p => p._order).Reverse()) scan.Push(child);
                    return;
                }
                for (var i = Items.Count - 1; i >= 0; i--)
                    if (Items[i] is { Inline: null, Nested: { } child }) scan.Push(child);
            }

            internal void AddNested(Plane nested, int zIndex = 0, InlinePaint? inline = null, int? order = null)
            {
                nested.Parent = this;
                nested._order = order is { } index ? index * 2 : Items.Count * 2 + 1;
                if (nested.Positioned || nested.ViewportFixed) nested.StackLevel = zIndex;
                _deferred |= order.HasValue;
                Items.Add(new(default, nested, inline));
                _hasFloats |= nested.Floating;
            }
        }

        private sealed class PositionContext(Plane plane)
        {
            internal readonly Plane Plane = plane;
            internal PositionContext? Fixed;
            internal List<Positioned>? Pending;
        }

        private readonly record struct Positioned(IElement Element, HtmlStyle Style, Plane Source, double StaticX, double StaticY, int Order);
        private readonly record struct Replacement(Size? Intrinsic, double? AttributeWidth, double? AttributeHeight, string? Alt, bool Control, bool HasRatio = true)
        {
            internal double ControlRowHeight { get; init; }
            internal bool Hidden { get; init; }
            internal bool Poster { get; init; }
            internal bool IsVideo { get; init; }
            internal double? AspectRatio => HasRatio && Alt is null && (!Control || IsVideo) && Intrinsic is { Width: > 0, Height: > 0 } size
                ? size.Width / size.Height : null;
        }

        private sealed class SpanBox(IElement element, HtmlStyle style, double border, Edges insets)
        {
            internal readonly IElement Element = element;
            internal readonly HtmlStyle Style = style;
            internal readonly double Border = border;
            internal readonly Edges Insets = insets;
            internal int Index = -1;
            internal double Start;
            internal double OuterTop;
            internal double OuterBottom;
            internal InlinePaint? Inline;
        }

        private static bool CanWrap(HtmlWhiteSpace whiteSpace) => whiteSpace is HtmlWhiteSpace.Normal or HtmlWhiteSpace.PreWrap or HtmlWhiteSpace.PreLine;

        private static double CollapseMargins(double a, double b) => Math.Max(0, Math.Max(a, b)) + Math.Min(0, Math.Min(a, b));

        private sealed partial class Flow(Builder owner, Plane plane, double x, double y, double width, double? explicitHeight, HtmlStyle style,
            PositionContext position)
        {
            private List<SpanBox>? _spans;
            private InlinePaint? _inline;
            private (IElement Element, HtmlStyle Style)? _space;
            private readonly StringBuilder _text = new();
            private IElement? _textElement;
            private HtmlTextStyle _textStyle;
            private bool _textHidden;
            private HtmlDrawItem.TextPaint? _decoration;
            private double _textStart;
            private double _textEnd;
            private double _textHeight;
            private double _lineHeight;
            private bool _needSpanContinuations;

            internal double X { get; } = x;
            internal double Top { get; } = y;
            public double Width { get; } = width;
            internal double? ExplicitHeight { get; } = explicitHeight;
            internal double MinHeight;
            internal Plane Plane { get; } = plane;
            internal Flow? ItemOwner;
            internal bool IsFlexOrGrid => IsContainer(style.Display);
            internal StickyContainer? StickyBounds;
            internal PositionContext Position { get; } = position;
            internal double Y = y;
            internal double Cursor;
            internal double MaxUsedWidth;
            internal bool HasLineContent { get; private set; }

            internal void AddText(string text, IElement element, in HtmlStyle textStyle)
            {
                text = textStyle.TextTransform switch
                {
                    "uppercase" => text.ToUpperInvariant(),
                    "lowercase" => text.ToLowerInvariant(),
                    "capitalize" => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text),
                    _ => text
                };
                var preserveSpaces = textStyle.WhiteSpace is HtmlWhiteSpace.Pre or HtmlWhiteSpace.PreWrap;
                var preserveBreaks = preserveSpaces || textStyle.WhiteSpace == HtmlWhiteSpace.PreLine;
                var wrap = !owner._maxContentProbe && CanWrap(textStyle.WhiteSpace);
                var offset = 0;
                while (offset < text.Length)
                {
                    var current = text[offset];
                    if (IsSpace(current))
                    {
                        offset++;
                        if (preserveBreaks && current is '\r' or '\n')
                        {
                            if (current == '\r' && offset < text.Length && text[offset] == '\n') offset++;
                            BreakLine(textStyle);
                        }
                        else if (preserveSpaces)
                            AddToken(current == '\t' ? "    " : " ", element, textStyle, wrap);
                        else
                            _space ??= (element, textStyle);
                        continue;
                    }

                    var start = offset;
                    // East Asian text can wrap between graphemes even when it has no spaces.
                    if (wrap && IsEastAsian(text.AsSpan(offset)))
                        offset += StringInfo.GetNextTextElementLength(text.AsSpan(offset));
                    else
                    {
                        do { offset++; }
                        while (offset < text.Length && !IsSpace(text[offset]) && (!wrap || !IsEastAsian(text.AsSpan(offset))));
                    }
                    AddToken(text.AsSpan(start, offset - start), element, textStyle, wrap);
                }
            }

            private void AddToken(ReadOnlySpan<char> token, IElement element, in HtmlStyle tokenStyle, bool wrap)
            {
                if (!wrap || token.Length <= 512 || owner._minContentProbe)
                {
                    var value = token.ToString();
                    var size = MeasureRun(value, tokenStyle);
                    PlacePendingSpace(size.Width, wrap);
                    if (wrap && HasLineContent && !FitsLine(size.Width))
                        FlushLine();
                    if (!wrap || FitsLine(size.Width) || token.Length == 1 || owner._minContentProbe)
                    {
                        AddTextPart(value, size, element, tokenStyle);
                        return;
                    }
                }
                else
                {
                    // Long unbroken text is measured in bounded probes as it flows across lines.
                    _space = null;
                    if (HasLineContent)
                        FlushLine();
                }
                AddWrappedToken(token, element, tokenStyle);
            }

            private void AddWrappedToken(ReadOnlySpan<char> token, IElement element, in HtmlStyle tokenStyle)
            {
                while (!token.IsEmpty)
                {
                    var length = StringInfo.GetNextTextElementLength(token);
                    var best = token[..length].ToString();
                    var bestSize = MeasureRun(best, tokenStyle);
                    // Grow the prefix exponentially, then search the grapheme boundaries of the final probe.
                    if (FitsLine(bestSize.Width) && length < token.Length)
                    {
                        var ends = new List<int> { length };
                        var fitted = 0;
                        while (ends[^1] < token.Length)
                        {
                            var goal = ends.Count <= int.MaxValue / 2 ? ends.Count * 2 : int.MaxValue;
                            while (ends.Count < goal && ends[^1] < token.Length)
                            {
                                var last = ends[^1];
                                ends.Add(last + StringInfo.GetNextTextElementLength(token[last..]));
                            }
                            var probe = token[..ends[^1]].ToString();
                            var probeSize = MeasureRun(probe, tokenStyle);
                            if (FitsLine(probeSize.Width))
                            {
                                fitted = ends.Count - 1;
                                best = probe;
                                bestSize = probeSize;
                                continue;
                            }
                            var low = fitted + 1;
                            var high = ends.Count - 2;
                            while (low <= high)
                            {
                                var mid = low + (high - low) / 2;
                                probe = token[..ends[mid]].ToString();
                                probeSize = MeasureRun(probe, tokenStyle);
                                if (FitsLine(probeSize.Width))
                                {
                                    best = probe;
                                    bestSize = probeSize;
                                    low = mid + 1;
                                }
                                else
                                    high = mid - 1;
                            }
                            break;
                        }
                    }
                    AddTextPart(best, bestSize, element, tokenStyle);
                    token = token[best.Length..];
                    if (!token.IsEmpty)
                        FlushLine();
                }
            }

            // Intrinsic widths may be assembled and subtracted in a different
            // order from line advances. Ignore only floating-point residue.
            internal bool FitsLine(double width) => Cursor + width <= LineRight + 1e-7;

            internal void PlacePendingSpace(double nextWidth, bool wrap = true)
            {
                if (_space is not { } space)
                    return;
                _space = null;
                if (!HasLineContent)
                    return;
                var size = MeasureRun(" ", space.Style);
                if (wrap && !FitsLine(size.Width + nextWidth))
                    FlushLine();
                else
                    AddTextPart(" ", size, space.Element, space.Style);
            }

            private void AddTextPart(string text, Size size, IElement element, in HtmlStyle tokenStyle)
            {
                BeginLine();
                var hidden = !tokenStyle.Visible;
                if (!ReferenceEquals(_textElement, element) || _textStyle != tokenStyle.Text || _textHidden != hidden || _textEnd != Cursor)
                {
                    FlushText();
                    _textElement = element;
                    _textStyle = tokenStyle.Text;
                    _textHidden = hidden;
                    _decoration = hidden || tokenStyle.TextDecorationLine == "none" && tokenStyle.TextShadows is null
                        ? null : new(tokenStyle.TextDecorationLine, tokenStyle.DecorationStyle, tokenStyle.DecorationColor,
                            tokenStyle.TextShadows, 1);
                    _textStart = Cursor;
                    _textHeight = 0;
                }
                _text.Append(text);
                _textEnd = Cursor + size.Width;
                _textHeight = Math.Max(_textHeight, size.Height > 0 ? size.Height : tokenStyle.Text.FontSize);
                var lineHeight = owner.LineHeight(tokenStyle, _textHeight);
                _textBaseline = TextBaseline(tokenStyle, lineHeight) + BaselineShift(tokenStyle);
                _textLeading = (lineHeight - _textHeight) / 2;
                IncludeBaseline(_textBaseline, lineHeight);
                Advance(size.Width, lineHeight);
            }

            internal void FlushText()
            {
                if (_textElement is not { } element)
                    return;
                var bounds = new Rect(X + _textStart, Y + SpanTop + _textLeading, Math.Max(0, _textEnd - _textStart), _textHeight);
                RecordLineItem(_textBaseline);
                var run = _text.ToString();
                if (style.Ellipsis && style.OverflowX != HtmlOverflow.Visible && _textEnd > LineRight)
                    run = Ellipsize(run, LineRight - _textStart);
                Plane.Items.Add(new(new HtmlDrawItem(bounds, element, null, default, 0, run, _textStyle)
                    { Hidden = _textHidden, TextDecoration = _decoration }, Inline: _inline));
                _textElement = null;
                _text.Clear();
            }

            private double SpanTop { get; set; }
            private double SpanBottom { get; set; }

            internal void PlaceAtomic(in Frame frame, double width, double height, double dx, double dy, int zIndex)
            {
                BeginLine();
                FlushText();
                var nested = frame.Content.Plane;
                var margin = frame.Margin;
                nested.X = X + Cursor + margin.Left + dx;
                nested.Y = Y + margin.Top + SpanTop + dy;
                var baseline = AtomicBaseline(frame, height);
                RecordLineItem(baseline, frame.Style.VerticalAlign, height + margin.Vertical);
                IncludeBaseline(baseline, height + margin.Vertical);
                Plane.AddNested(nested, zIndex, _inline);
                Advance(width, height + margin.Vertical);
            }

            private void Advance(double width, double height)
            {
                BottomMargin = 0;
                Cursor += width;
                MaxUsedWidth = Math.Max(MaxUsedWidth, Cursor);
                _lineHeight = Math.Max(_lineHeight, height + SpanTop + SpanBottom);
                HasLineContent = true;
            }

            internal void Spacer(double width)
            {
                if (width == 0)
                    return;
                FlushText();
                BeginLine();
                Advance(width, owner.LineHeight(style, style.Text.FontSize));
            }

            internal SpanBox OpenSpan(IElement element, in HtmlStyle inlineStyle, double border, Edges insets)
            {
                FlushText();
                BeginLine();
                var span = new SpanBox(element, inlineStyle, border, insets);
                (_spans ??= []).Add(span);
                SpanTop += insets.Top;
                SpanBottom += insets.Bottom;
                StartSpan(span, SpanTop - insets.Top, SpanBottom - insets.Bottom);
                return span;
            }

            internal void CloseSpan(SpanBox span)
            {
                FlushText();
                if (span.Index >= 0)
                {
                    if (Cursor > span.Start)
                        _lineHeight = Math.Max(_lineHeight, owner.LineHeight(span.Style, span.Style.Text.FontSize) + SpanTop + SpanBottom);
                    FinishSpan(span, _lineHeight);
                }
                if (span.Inline is { } inline && ReferenceEquals(_inline, inline)) _inline = inline.Parent;
                _spans!.RemoveAt(_spans.Count - 1);
                SpanTop -= span.Insets.Top;
                SpanBottom -= span.Insets.Bottom;
            }

            private void BeginLine()
            {
                if (!HasLineContent && Cursor == 0)
                    Cursor = LineLeft + (Y == Top ? style.TextIndent.Resolve(Width, style.Text.FontSize, owner._rootFont) : 0);
                if (!_needSpanContinuations)
                    return;
                _needSpanContinuations = false;
                var top = 0d;
                var bottom = 0d;
                foreach (var span in _spans!)
                {
                    StartSpan(span, top, bottom);
                    top += span.Insets.Top;
                    bottom += span.Insets.Bottom;
                }
            }

            private void StartSpan(SpanBox span, double outerTop, double outerBottom)
            {
                RecordLineItem(TextBaseline(span.Style, owner.LineHeight(span.Style, span.Style.Text.FontSize)));
                span.Index = owner.AddBox(Plane, span.Element, span.Style, span.Border, span.Insets);
                var ownInline = HtmlElementMotion.Effects(span.Style);
                if (ownInline) _inline = span.Inline = new(span.Element, span.Style with { Animation = null }, _inline);
                Plane.Items[span.Index] = Plane.Items[span.Index] with { Inline = _inline, OwnInline = ownInline, InlineBox = true };
                span.Start = Cursor;
                span.OuterTop = outerTop;
                span.OuterBottom = outerBottom;
            }

            private void FinishSpan(SpanBox span, double height)
            {
                SetBounds(Plane, span.Index, new(X + span.Start, Y + span.OuterTop, Math.Max(0, Cursor - span.Start),
                    Math.Max(0, height - span.OuterTop - span.OuterBottom)));
                span.Index = -1;
            }

            internal void BreakLine(in HtmlStyle breakStyle)
            {
                BeginLine();
                _lineHeight = Math.Max(_lineHeight, owner.LineHeight(breakStyle, breakStyle.Text.FontSize) + SpanTop + SpanBottom);
                FlushLine();
            }

            internal void FlushLine()
            {
                FlushText();
                if (_spans is { Count: > 0 } && !_needSpanContinuations)
                {
                    foreach (var span in _spans)
                        FinishSpan(span, _lineHeight);
                    _inline = null;
                    _needSpanContinuations = true;
                }
                if (_lineHeight > 0)
                {
                    AlignLine();
                    Y += _lineHeight;
                    Columns?.Break(Plane.Items.Count, Y);
                    BottomMargin = 0;
                }
                Cursor = 0;
                _lineItems?.Clear();
                _ascent = _descent = 0;
                _lineHeight = 0;
                _space = null;
                HasLineContent = false;
            }

            private static bool IsSpace(char value) => value is ' ' or '\t' or '\r' or '\n' or '\f';

            private static bool IsEastAsian(ReadOnlySpan<char> text)
            {
                if (text[0] is >= '\u2e80' and <= '\u9fff' or >= '\uac00' and <= '\ud7af' or >= '\uf900' and <= '\ufaff' or >= '\uff01' and <= '\uff60')
                    return true;
                return text.Length > 1 && char.IsHighSurrogate(text[0]) && char.IsLowSurrogate(text[1]) && char.ConvertToUtf32(text[0], text[1]) is >= 0x20000 and <= 0x323AF;
            }
        }

        private Size MeasureText(string text, HtmlTextStyle style) => measure(text, style);

        private double LineHeight(in HtmlStyle style, double measured) => style.LineHeight is { } specified
            ? specified.Resolve(style.Text.FontSize, style.Text.FontSize, _rootFont)
            : Math.Max(style.Text.FontSize * 1.2, measured);
    }
}
