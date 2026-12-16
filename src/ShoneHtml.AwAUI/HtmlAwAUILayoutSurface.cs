using AngleSharp.Dom;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Platform;
using AwAUI.Text;
using AwAUI.UI;
using ShoneHtml;
using ShoneHtml.Layout;
using UiDrawingSurface = AwAUI.UI.DrawingSurface;
using UiElement = AwAUI.UI.Element;
using UiNode = AwAUI.UI.Node;
using UiRect = AwAUI.Rect;
using UiPoint = AwAUI.Point;
using UiSize = AwAUI.Size;
using LayoutRect = ShoneHtml.Layout.Rect;
using LayoutPoint = ShoneHtml.Layout.Point;
using LayoutSize = ShoneHtml.Layout.Size;

namespace ShoneHtml.AwAUI;

/// <summary>
/// Paint-only HTML surface backed by the shared <see cref="HtmlLayout"/> engine.
/// The legacy <see cref="HtmlDocumentComponent"/> remains the default projection;
/// this surface is opt-in through <see cref="HtmlBrowserView.UseLayoutSurface"/>.
/// </summary>
public sealed partial class HtmlAwAUILayoutSurface : Component
{
    private readonly HtmlPage _page;
    private readonly HtmlLayout _layout = new();
    private readonly Dictionary<IElement, HtmlBitmapCache> _images = new(ReferenceEqualityComparer.Instance);
    private HtmlLayoutResult? _result;
    private HtmlScrollFrame? _frame;
    private UiSize _frameSize;
    private TextEngine? _textEngine;
    private float _width;
    private float _height;
    private LayoutPoint _scrollOffset;
    private bool _disposed;

    public HtmlAwAUILayoutSurface(HtmlPage page)
    {
        _page = page ?? throw new ArgumentNullException(nameof(page));
        Key = page;
        HtmlCssBridge.EnsureRegistered();
        // CSSOM 读取（getComputedStyle/getBoundingClientRect）需要实测盒模型：按需排版，等价于浏览器的同步重排。
        _page.LayoutBoxesProvider = EnsureLayoutBoxes;
    }

    public HtmlPage Page => _page;
    public Ref<UiElement> SurfaceRef { get; } = new();
    public HtmlLayoutResult? LastLayout => _result;
    public int PaintVersion { get; private set; }
    public int LayoutVersion { get; private set; }

    /// <summary>Optional host for native controls represented by layout control bounds.</summary>
    public Action<IElement, UiRect>? ControlHost { get; set; }

    /// <summary>Stable registry that an embedding shell can connect to native input/select controls.</summary>
    public HtmlAwAUIControlHost? NativeControlHost { get; set; }

    /// <summary>Raised when a control overlay needs to be attached or repositioned.</summary>
    public event Action<IElement, UiRect>? ControlOverlayRequested;

    protected override UiNode Build() => new UiDrawingSurface
    {
        Key = "shone-html-layout-surface",
        Ref = SurfaceRef,
        Measure = Measure,
        Draw = Paint,
        PaintVersion = PaintVersion,
        LayoutVersion = LayoutVersion,
        ClipToBounds = true,
        OnClick = OnSurfaceClick,
    };

    protected override void OnMount() => _page.Changed += OnPageChanged;

    protected override void OnUnmount()
    {
        if (_disposed) return;
        _disposed = true;
        _page.Changed -= OnPageChanged;
        _page.LayoutBoxesProvider = null;
        foreach (var child in _children.Values) child.Dispose();
        _children.Clear();
        SurfaceRef.Current?.ClearStyleOverrides();
        NativeControlHost?.Clear();
        foreach (var bitmap in _images.Values) bitmap.Dispose();
        _images.Clear();
        _inlineSvg.Clear();
        _svgSourceChars = 0;
        _layout.Clear();
        _result = null;
        _frame = null;
    }

    /// <summary>Updates scrolling without rebuilding the component tree.</summary>
    public void SetScrollOffset(float x, float y)
    {
        _scrollOffset = new LayoutPoint(Math.Max(0, x), Math.Max(0, y));
        _frame = null;
        PaintVersion++;
        if (SurfaceRef.Current is DrawingSurfaceElement surface) surface.InvalidatePaint();
    }

    public void InvalidateLayout()
    {
        LayoutVersion++;
        PaintVersion++;
        _result = null;
        _frame = null;
        if (SurfaceRef.Current is DrawingSurfaceElement surface) surface.InvalidateLayout();
    }

    private UiSize Measure(DrawingSurfaceMeasureContext context)
    {
        var width = context.AvailableWidth;
        if (!(width > 0) || float.IsInfinity(width)) width = 1024;
        EnsureLayout(width, context.AvailableHeight, context.TextEngine);
        var height = _result is { Height: var value } && value > 0 ? (float)value : 1;
        return new UiSize(width, height);
    }

    /// <summary>供 CSSOM 按需取实测盒模型；尚未测量过（无文本引擎）时返回 null，调用方退回声明值。</summary>
    private IReadOnlyDictionary<IElement, HtmlDomRect>? EnsureLayoutBoxes()
    {
        if (_disposed || _textEngine is null || _width <= 0) return _page.LayoutBoxes;
        EnsureLayout(_width, _height, _textEngine);
        return _page.LayoutBoxes;
    }

    private void Paint(DrawingSurfacePaintContext context) =>
        PaintDocument(context, context.ContentBox.Width, context.ContentBox.Height);

    private void PaintDocument(DrawingSurfacePaintContext context, float width, float height)
    {
        EnsureLayout(width, height, context.TextEngine);
        if (_result is null) return;
        // Content-box notifications run after paint. Keep this frame alive for hit-testing until
        // the next actual viewport change, including the first frame and a resized SVG viewport.
        if (_frame is null || _frameSize.Width != width || _frameSize.Height != height)
        {
            _frameSize = new UiSize(width, height);
            _frame = new HtmlScrollFrame(_result, new LayoutRect(0, 0, width, height), _scrollOffset);
        }

        foreach (var item in _frame.VisibleItems())
        {
            var placed = _frame.Place(item);
            var rect = ToUiRect(placed.Bounds);
            if (rect.IsEmpty || placed.Clip.IsEmpty) continue;
            context.DrawingContext.Save();
            try
            {
                context.DrawingContext.ClipRect(ToUiRect(placed.Clip));
                if (item.Background is { } background && background.A > 0)
                    context.DrawingContext.FillRect(rect, ToUiColor(background));
                if (item.BorderWidth > 0 && item.BorderColor.A > 0)
                    context.DrawingContext.StrokeRect(rect, ToUiColor(item.BorderColor),
                        new Stroke((float)item.BorderWidth));

                if (item.Element.LocalName == "iframe" && item.ImageBounds is { } frameBounds)
                    PaintChild(context, item.Element, ToUiRect(_frame.Place(item, frameBounds).Bounds));
                else if (item.Element.LocalName == "svg" && item.ImageBounds is { } svgBounds)
                    PaintInlineSvg(context.DrawingContext, item, ToUiRect(_frame.Place(item, svgBounds).Bounds));
                else if (item.ImageBounds is { } imageBounds && TryGetBitmap(item.Element) is { } image)
                    context.DrawingContext.DrawImage(image, ToUiRect(_frame.Place(item, imageBounds).Bounds));
                else if (item.Element.LocalName == "canvas" && TryGetBitmap(item.Element) is { } canvas)
                    context.DrawingContext.DrawImage(canvas, rect);

                if (item.Text is { Length: > 0 } text)
                    PaintText(context, text, item.TextStyle, rect);

                if (item.ControlBounds is { } controlBounds)
                {
                    var controlRect = ToUiRect(_frame.Place(item, controlBounds).Bounds);
                    ControlHost?.Invoke(item.Element, controlRect);
                    NativeControlHost?.Place(item.Element, controlRect);
                    ControlOverlayRequested?.Invoke(item.Element, controlRect);
                    // Keep a visible, deterministic fallback when no native host is attached.
                    if (ControlHost is null && ControlOverlayRequested is null)
                        context.DrawingContext.StrokeRect(controlRect, ToUiColor(item.BorderColor.A > 0
                            ? item.BorderColor : HtmlColor.FromRgb(130, 130, 130)), new Stroke(1));
                }
            }
            finally
            {
                context.DrawingContext.Restore();
            }
        }
    }

    private void PaintText(DrawingSurfacePaintContext context, string text, HtmlTextStyle htmlStyle, UiRect bounds)
    {
        var style = new TextStyle
        {
            FontFamilies = htmlStyle.FontFamily is { Length: > 0 } family ? new[] { family } : Array.Empty<string>(),
            FontSize = Math.Clamp((float)htmlStyle.FontSize, 1, TextStyle.MaxFontSize),
            FontWeight = htmlStyle.Bold ? FontWeight.Bold : FontWeight.Normal,
            FontStyle = htmlStyle.Italic ? FontStyle.Italic : FontStyle.Normal,
            Color = ToUiColor(htmlStyle.Color),
        };
        var paragraph = new ParagraphStyle { TextStyle = style };
        var layout = context.TextEngine.CreateLayout(text, paragraph);
        layout.PaintDirect(context.DrawingContext, new UiPoint(bounds.X, bounds.Y));
    }

    private void EnsureLayout(float width, float height, TextEngine textEngine)
    {
        if (_textEngine is not null && ReferenceEquals(_textEngine, textEngine) &&
            Math.Abs(_width - width) < 0.01f && Math.Abs(_height - (_page.GetLayoutMetrics().Height is > 0 and var h ? h : height)) < 0.01f && _result is not null)
            return;

        _textEngine = textEngine;
        _width = Math.Max(1, width);
        var viewport = _page.GetLayoutMetrics();
        _height = viewport.Height > 0 ? (float)viewport.Height : Math.Max(0, height);
        _result = _layout.Get(_page.Document, _page.Version, _width,
            (text, style) => MeasureText(text, style, textEngine), _height,
            externalStyleSheet: _page.GetExternalStyle,
            imageSize: element => GetImageSize(element),
            focusedElement: _page.FocusedElement,
            dark: true);
        _frame = null;
        PublishLayoutBoxes(_result);
        TrimImageCache();
    }

    /// <summary>把最近一次布局的元素盒模型回写给页面，供 getBoundingClientRect / getComputedStyle 使用实测值。</summary>
    private void PublishLayoutBoxes(HtmlLayoutResult result)
    {
        var boxes = new Dictionary<IElement, HtmlDomRect>(ReferenceEqualityComparer.Instance);
        foreach (var item in result.Items)
        {
            var bounds = item.Bounds;
            if (boxes.TryGetValue(item.Element, out var existing))
            {
                var left = Math.Min(existing.X, bounds.X);
                var top = Math.Min(existing.Y, bounds.Y);
                var right = Math.Max(existing.X + existing.Width, bounds.X + bounds.Width);
                var bottom = Math.Max(existing.Y + existing.Height, bounds.Y + bounds.Height);
                boxes[item.Element] = new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
            }
            else boxes[item.Element] = new(bounds.X, bounds.Y, Math.Max(0, bounds.Width), Math.Max(0, bounds.Height));
        }
        _page.LayoutBoxes = boxes;
    }

    private static LayoutSize MeasureText(string text, HtmlTextStyle htmlStyle, TextEngine engine)
    {
        var style = new TextStyle
        {
            FontFamilies = htmlStyle.FontFamily is { Length: > 0 } family ? new[] { family } : Array.Empty<string>(),
            FontSize = Math.Clamp((float)htmlStyle.FontSize, 1, TextStyle.MaxFontSize),
            FontWeight = htmlStyle.Bold ? FontWeight.Bold : FontWeight.Normal,
            FontStyle = htmlStyle.Italic ? FontStyle.Italic : FontStyle.Normal,
            Color = ToUiColor(htmlStyle.Color),
        };
        var layout = engine.CreateLayout(text, new ParagraphStyle { TextStyle = style });
        return new LayoutSize(layout.Width, layout.Height);
    }

    private LayoutSize? GetImageSize(IElement element)
    {
        var pixels = _page.GetPixels(element);
        return pixels is null ? null : new LayoutSize(pixels.Width, pixels.Height);
    }

    private Bitmap? TryGetBitmap(IElement element)
    {
        var pixels = element.LocalName == "canvas" ? _page.GetCanvasPixels(element) : _page.GetPixels(element);
        if (!_images.TryGetValue(element, out var cache)) _images[element] = cache = new();
        cache.Update(pixels);
        return cache.Bitmap;
    }

    private void TrimImageCache()
    {
        foreach (var element in _inlineSvg.Keys.Where(element => !_page.Document.Contains(element)).ToArray())
            RemoveSvg(element);
        foreach (var element in _images.Keys.Where(element => !_page.Document.Contains(element)).ToArray())
        {
            _images[element].Dispose();
            _images.Remove(element);
        }
    }

    /// <summary>Returns the DOM element painted at a surface-local CSS-pixel point.</summary>
    public IElement? HitTest(float x, float y)
    {
        if (_result is null || _frame is null) return null;
        return _frame.HitTest(new LayoutPoint(x, y))?.Element;
    }

    /// <summary>Dispatches a trusted click through the page's DOM default-action path.</summary>
    public Task ClickAt(float x, float y)
    {
        var element = HitTest(x, y);
        if (element is not null && _children.TryGetValue(element, out var child) && child.Surface is { } surface)
            return surface.ClickAt(x - child.Bounds.X, y - child.Bounds.Y);
        return element is null ? Task.CompletedTask : _page.ActivateAsync(element);
    }

    /// <summary>Returns the placed rectangle for a DOM element in the current frame.</summary>
    public UiRect? GetElementRect(IElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (_result is null) return null;
        foreach (var item in _result.Items.Reverse())
            if (ReferenceEquals(item.Element, element))
                return ToUiRect((_frame is null ? item.Bounds : _frame.Place(item).Bounds));
        return null;
    }

    private void OnPageChanged()
    {
        if (_disposed) return;
        foreach (var (element, child) in _children.ToArray())
        {
            if (FrameAddress(element) == child.Address) continue;
            _children.Remove(element);
            child.Dispose();
        }
        PaintVersion++;
        LayoutVersion++;
        _result = null;
        _frame = null;
        if (SurfaceRef.Current is DrawingSurfaceElement surface) surface.InvalidateLayout();
    }

    private void OnSurfaceClick(PointerEvent e)
    {
        if (e.Button != PointerButtons.Left || SurfaceRef.Current is not DrawingSurfaceElement surface) return;

        var bounds = surface.GetBoundingClientRect();
        var contentBox = surface.LastContentBox;
        _ = ClickAt(e.Position.X - bounds.X - contentBox.X, e.Position.Y - bounds.Y - contentBox.Y);
    }

    private static UiRect ToUiRect(LayoutRect rect) => new((float)rect.X, (float)rect.Y,
        Math.Max(0, (float)rect.Width), Math.Max(0, (float)rect.Height));

    private static Color ToUiColor(HtmlColor color) => Color.FromRgba(color.R, color.G, color.B, color.A);
}
