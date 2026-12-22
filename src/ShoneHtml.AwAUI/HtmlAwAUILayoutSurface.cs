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
    private const int MaximumTextLayoutEntries = 4096;
    private const int MaximumTextMeasureEntries = 8192;
    private readonly Dictionary<PaintTextKey, TextLayout> _paintTextLayouts = [];
    private readonly Queue<PaintTextKey> _paintTextOrder = [];
    private readonly Dictionary<MeasureTextKey, LayoutSize> _textMeasures = [];
    private readonly Queue<MeasureTextKey> _textMeasureOrder = [];
    private HtmlLayoutResult? _result;
    private long _layoutRevision;
    private HtmlScrollFrame? _frame;
    private HtmlScrollFrame? _paintedFrame;
    private UiSize _frameSize;
    private TextEngine? _textEngine;
    private HtmlFontRule[] _fontFaces = [];
    private int _fontRevision;
    private Func<string, HtmlTextStyle, LayoutSize>? _measureText;
    private float _width;
    private float _height;
    private HtmlViewportRange _viewportRange;
    private LayoutPoint _scrollOffset;
    private bool _disposed;
    private bool _reducedMotion;
    private IDisposable? _animationTimer;

    private readonly record struct PaintTextKey(string Text, HtmlTextStyle Style, HtmlDrawItem.TextPaint? Decoration);
    private readonly record struct MeasureTextKey(string Text, HtmlTextStyle Style);
    private IDocument? _animationDocument;
    private TimeSpan? _animationStart;

    public HtmlAwAUILayoutSurface(HtmlPage page)
    {
        _page = page ?? throw new ArgumentNullException(nameof(page));
        Key = page;
        HtmlCssBridge.EnsureRegistered();
        _layout.PrepareFonts = styles =>
        {
            var rules = styles.ActiveFontFaces();
            if (_fontRevision == _page.FontRevision && rules.AsSpan().SequenceEqual(_fontFaces)) return false;
            _fontRevision = _page.FontRevision;
            _fontFaces = rules;
            ClearTextCaches();
            return true;
        };
        // CSSOM 读取（getComputedStyle/getBoundingClientRect）需要实测盒模型：按需排版，等价于浏览器的同步重排。
        _page.LayoutBoxesProvider = EnsureLayoutBoxes;
        _page.PlaceBox = PlaceBox;
        _page.OffsetBox = element =>
        {
            if (!_boxItems.TryGetValue(element, out var item)) return null;
            var box = item.LayoutBounds;
            return new HtmlDomRect(box.X, box.Y, box.Width, box.Height);
        };
        _page.HitTestElements = ElementsFromPoint;
        _page.ScrollPort = ScrollPort;
        _page.NestedMetrics = NestedMetrics;
        _page.ScrollNested = ScrollNested;
        _page.ScrollSurface = ScrollPage;
        NativeControlHost = new HtmlAwAUIControlHost { Page = page };
        MediaOverlayHost = new HtmlMediaHost(page);
    }

    internal void UseMeasurementContext(HtmlAwAUILayoutSurface previous)
    {
        _textEngine = previous._textEngine;
        _width = previous._width;
        _height = previous._height;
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

    internal HtmlMediaHost MediaOverlayHost { get; }

    /// <summary>Returns the current clipped viewport bounds of a visible native media overlay.</summary>
    public bool TryGetMediaOverlayBounds(IElement element, out UiRect bounds) => MediaOverlayHost.TryGetOverlayBounds(element, out bounds);

    /// <summary>Raised when a control overlay needs to be attached or repositioned.</summary>
    public event Action<IElement, UiRect>? ControlOverlayRequested;

    protected override UiNode Build() => new Div
    {
        Key = "shone-html-layout-root",
        Class = "shone-html-layout-root",
        Style = "position:relative; width:100%; height:100%;",
        Children = new NodeList
        {
            new UiDrawingSurface
            {
                Key = "shone-html-layout-surface",
                Ref = SurfaceRef,
                Measure = Measure,
                Draw = Paint,
                PaintVersion = PaintVersion,
                LayoutVersion = LayoutVersion,
                ClipToBounds = true,
                OnClick = OnSurfaceClick,
                OnWheel = OnSurfaceWheel,
                OnPointerMove = OnSurfacePointerMove,
                OnPointerLeave = _ => _page.SetHoverTarget(null, 0, 0),
            },
            (UiNode?)NativeControlHost ?? new Fragment(),
            MediaOverlayHost
        }
    };

    protected override void OnMount()
    {
        _page.Changed += OnPageChanged;
        _page.BackgroundReady += OnBackgroundReady;
    }

    private void OnBackgroundReady()
    {
        if (_disposed) return;
        PaintVersion++;
        if (SurfaceRef.Current is DrawingSurfaceElement surface) surface.InvalidatePaint();
    }

    protected override void OnUnmount()
    {
        if (_disposed) return;
        _disposed = true;
        _animationTimer?.Dispose();
        _page.Changed -= OnPageChanged;
        _page.BackgroundReady -= OnBackgroundReady;
        if (_page.LayoutBoxesProvider == EnsureLayoutBoxes)
        {
            _page.LayoutBoxesProvider = null;
            _page.PlaceBox = null;
            _page.OffsetBox = null;
            _page.HitTestElements = null;
            _page.ScrollPort = null;
            _page.NestedMetrics = null;
            _page.ScrollNested = null;
            _page.ScrollSurface = null;
            _page.ReportSurfaceMetrics(null);
        }
        _boxItems.Clear();
        _nestedOffsets.Clear();
        foreach (var child in _children.Values) child.Dispose();
        _children.Clear();
        SurfaceRef.Current?.ClearStyleOverrides();
        NativeControlHost?.Clear();
        foreach (var bitmap in _images.Values) bitmap.Dispose();
        _images.Clear();
        ResetVideoMetrics();
        foreach (var background in _backgrounds.Values) background.Dispose();
        _backgrounds.Clear();
        _inlineSvg.Clear();
        _svgSourceChars = 0;
        ResetSvgMetrics();
        ClearTextCaches();
        _paintedFrame = null;
        _animationDocument = null;
        _animationStart = null;
        _layout.Clear();
        _result = null;
        _frame = null;
    }

    /// <summary>Updates scrolling without rebuilding the component tree.</summary>
    public void SetScrollOffset(float x, float y)
    {
        if (_disposed || !float.IsFinite(x) || !float.IsFinite(y)) return;
        _scrollOffset = new LayoutPoint(Math.Max(0, x), Math.Max(0, y));
        ReportViewport();
        _frame = null;
        PaintVersion++;
        if (SurfaceRef.Current is DrawingSurfaceElement surface) surface.InvalidatePaint();
    }

    public void InvalidateLayout()
    {
        _layout.InvalidateResult();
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
        ResetSvgMetrics();
        ResetVideoMetrics();
        if (ReadViewportScroll()) ReportViewport();
        var viewportSize = ViewportController?.Invoke()?.ViewportSize ?? Root?.ViewportSize ?? default;
        if (viewportSize.Width > 0) width = Math.Min(width, viewportSize.Width);
        // The surface's content box is document-sized, but fixed/sticky positioning,
        // clipping and the animation scheduler must only see the scrollport.
        if (viewportSize.Height > 0) height = Math.Min(height, viewportSize.Height);
        EnsureLayout(width, height, context.TextEngine);
        if (_result is null) return;
        // Content-box notifications run after paint. Keep this frame alive for hit-testing until
        // the next actual viewport change, including the first frame and a resized SVG viewport.
        if (_frame is null || _frameSize.Width != width || _frameSize.Height != height)
        {
            _frameSize = new UiSize(width, height);
            _frame = new HtmlScrollFrame(_result, new LayoutRect(0, 0, width, height), PageOffset, NestedOffset);
        }

        var frame = _frame;
        frame.NeedsAnimationFrame = false;
        var previousTime = frame.AnimationTime;
        frame.AnimationTime = DocumentAnimationTime(start: true);
        // Animated transforms can move a sampled box without publishing a layout.
        if (_movingBoxRead && frame.AnimationTime != previousTime)
        {
            _movingBoxRead = false;
            _page.ScriptHost?.QueueGeometryObservation();
        }
        var dc = context.DrawingContext;
        dc.Save();
        try
        {
            // AwAUI already translates the canvas on scrolling. Convert the CSS-pixel
            // viewport produced by HtmlScrollFrame back to the canvas's local space.
            if (_viewportScroll != default) dc.Translate((float)_viewportScroll.X, (float)_viewportScroll.Y);
            if (_result.HasPaintGroups)
                PaintEffectGroups(context, frame);
            else
            {
                foreach (var item in frame.VisibleItems())
                {
                    var placed = frame.Place(item);
                    PaintFragment(context, frame, item, placed.Bounds, placed.Clip);
                }
            }
        }
        finally { dc.Restore(); }
        _paintedFrame = frame;
        NativeControlHost?.EndFrame();
        MediaOverlayHost.EndFrame();
        if (frame.NeedsAnimationFrame)
            _animationTimer ??= Root?.Clock?.Schedule(TimeSpan.FromMilliseconds(16), OnAnimationFrame);
        else if (_animationTimer is not null)
        {
            _animationTimer.Dispose();
            _animationTimer = null;
        }
    }

    private TimeSpan DocumentAnimationTime(bool start = false)
    {
        if (!ReferenceEquals(_animationDocument, _page.Document))
        {
            // document.open() and renderer replacement can reuse this surface, but starting-style
            // transitions (and motion in general) need a fresh document clock.
            _animationDocument = _page.Document;
            _animationStart = null;
            _paintedFrame = null;
        }
        if (_page.FrameClock is { } frameClock) return frameClock();
        // Layout can run speculatively during navigation (including synchronous CSSOM
        // queries), well before the document gets its first frame. Do not spend the
        // entrance animation's duration while nothing can be presented.
        if ((!start && _animationStart is null) || Root?.Clock is not { } clock) return TimeSpan.Zero;
        var now = clock.Now;
        return now - (_animationStart ??= now);
    }

    private void PaintFragment(DrawingSurfacePaintContext context, HtmlScrollFrame frame, HtmlDrawItem item, LayoutRect bounds, LayoutRect clip)
    {
        if (item.Hidden) return;
        var rect = ToUiRect(bounds);
        var clipRect = ToUiRect(clip);
        if (rect.IsEmpty || clipRect.IsEmpty || !rect.IsFinite || !clipRect.IsFinite) return;
        context.DrawingContext.Save();
        try
        {
            context.DrawingContext.ClipRect(clipRect);
            var imageRect = item.ImageBounds is { } imageBounds ? ToUiRect(frame.Place(item, imageBounds).Bounds) : default;
            if (item.Geometry is { Matrix: var matrix, Box: var box } geometry)
            {
                if (matrix.Determinant == 0) return;
                // Keep the scroll clip in viewport coordinates. Subtract large document offsets
                // in doubles before converting the fragment-local transform to floats.
                var x = bounds.X - Math.Min(0, matrix.A * box.Width) - Math.Min(0, matrix.C * box.Height);
                var y = bounds.Y - Math.Min(0, matrix.B * box.Width) - Math.Min(0, matrix.D * box.Height);
                context.DrawingContext.Transform(new System.Numerics.Matrix3x2((float)matrix.A, (float)matrix.B,
                    (float)matrix.C, (float)matrix.D, (float)x, (float)y));
                rect = new UiRect(0, 0, (float)box.Width, (float)box.Height);
                if (geometry.Image is { } source) imageRect = ToUiRect(source.Offset(-box.X, -box.Y));
            }
            if (item.MarkerType is not null && item.Text is null)
            {
                PaintMarker(context.DrawingContext, item, rect);
                return;
            }
            PaintBox(context.DrawingContext, item, rect);
            if (item.Text is null && item.Pseudo is null && _result is { } result &&
                result.RegionsByElement.TryGetValue(item.Element, out var region) && (region.BarX || region.BarY))
                PaintScrollBars(context.DrawingContext, region, rect.Inflate(-(float)item.BorderWidth));

            if (item.Element.LocalName == "iframe" && item.ImageBounds is not null)
                PaintChild(context, item.Element, imageRect);
            else if (item.Element.LocalName == "svg" && item.ImageBounds is not null)
                PaintInlineSvg(context.DrawingContext, frame, item, imageRect);
            else if (item.Element.LocalName == "video" && item.ControlBounds is { } videoBounds)
            {
                // A video without a poster has control bounds but no image bounds.
                var videoRect = item.Geometry is { Control: { } control, Box: var layout }
                    ? ToUiRect(control.Offset(-layout.X, -layout.Y)) : ToUiRect(frame.Place(item, videoBounds).Bounds);
                PaintVideo(context.DrawingContext, item.Element, videoRect, item.ObjectFit);
            }
            else if (item.ImageBounds is not null)
                PaintReplacedImage(context.DrawingContext, item.Element, imageRect, item.ObjectFit);
            else if (item.Element.LocalName == "canvas")
                PaintReplacedImage(context.DrawingContext, item.Element, rect, "fill");

            if (item.Text is { Length: > 0 } text)
                PaintText(context, text, item.TextStyle, rect, item.TextDecoration);

            if (item.ControlBounds is { } controlBounds)
            {
                var controlRect = ToUiRect(frame.Place(item, controlBounds).Bounds);
                if (item.Element.LocalName is "audio" or "video")
                {
                    var overlayX = (float)_viewportScroll.X;
                    var overlayY = (float)_viewportScroll.Y;
                    MediaOverlayHost.Place(item.Element, controlRect.Offset(overlayX, overlayY), ToUiRect(clip).Offset(overlayX, overlayY), item.ObjectFit);
                    return;
                }
                var overlayRect = controlRect.Offset((float)_viewportScroll.X, (float)_viewportScroll.Y);
                ControlHost?.Invoke(item.Element, overlayRect);
                NativeControlHost?.Place(item.Element, overlayRect);
                ControlOverlayRequested?.Invoke(item.Element, overlayRect);
                // Keep a visible, deterministic fallback when no native host is attached.
                if (ControlHost is null && ControlOverlayRequested is null && NativeControlHost?.Editing(item.Element) != true)
                {
                    if (item.Geometry is { Control: { } sourceControl, Box: var layoutBox })
                        controlRect = ToUiRect(sourceControl.Offset(-layoutBox.X, -layoutBox.Y));
                    PaintControl(context, item, controlRect);
                }
            }
        }
        finally
        {
            context.DrawingContext.Restore();
        }
    }

    private void OnAnimationFrame()
    {
        _animationTimer = null;
        if (!_disposed && SurfaceRef.Current is DrawingSurfaceElement surface) surface.InvalidatePaint();
    }

    private static void PaintMarker(DrawingContext dc, HtmlDrawItem item, UiRect rect)
    {
        var ink = ToUiColor(item.TextStyle.Color);
        switch (item.MarkerType)
        {
            case "broken-image":
                var w = rect.Width;
                dc.StrokeRect(new UiRect(rect.X + .5f, rect.Y + .5f, w - 1, w - 1), Color.FromRgb(154, 164, 174), new Stroke(1));
                dc.FillEllipse(new UiRect(rect.X + w * .18f, rect.Y + w * .18f, w * .22f, w * .22f), Color.FromRgb(129, 188, 236));
                dc.FillPath(new PathBuilder().MoveTo(rect.X + w * .1f, rect.Bottom - w * .1f)
                    .LineTo(rect.X + w * .6f, rect.Y + w * .38f).LineTo(rect.Right - w * .1f, rect.Y + w * .65f)
                    .LineTo(rect.Right - w * .1f, rect.Bottom - w * .1f).Close().ToPath(), Color.FromRgb(74, 152, 81));
                break;
            case "disc": dc.FillEllipse(rect, ink); break;
            case "circle": dc.StrokeRoundRect(new RoundRect(rect, rect.Width / 2), ink, new Stroke(1)); break;
            case "square": dc.FillRect(rect, ink); break;
            case "disclosure-open":
            case "disclosure-closed":
                var path = new PathBuilder().MoveTo(rect.X, rect.Y);
                if (item.MarkerType == "disclosure-open")
                    path.LineTo(rect.Right, rect.Y).LineTo(rect.X + rect.Width / 2, rect.Bottom);
                else
                    path.LineTo(rect.Right, rect.Y + rect.Height / 2).LineTo(rect.X, rect.Bottom);
                dc.FillPath(path.Close().ToPath(), ink);
                break;
        }
    }

    private void PaintText(DrawingSurfacePaintContext context, string text, HtmlTextStyle htmlStyle, UiRect bounds, HtmlDrawItem.TextPaint? decoration = null)
    {
        var key = new PaintTextKey(text, htmlStyle, decoration);
        if (_paintTextLayouts.TryGetValue(key, out var cached))
        {
            cached.PaintDirect(context.DrawingContext, new UiPoint(bounds.X, bounds.Y));
            return;
        }
        var lines = TextDecorationLine.None;
        TextShadow[]? shadows = null;
        Color Ink(HtmlColor color) => ToUiColor(color with { A = (byte)Math.Round(color.A * decoration!.Opacity) });
        if (decoration is { } effects)
        {
            if (effects.Lines.Contains("underline")) lines |= TextDecorationLine.Underline;
            if (effects.Lines.Contains("overline")) lines |= TextDecorationLine.Overline;
            if (effects.Lines.Contains("line-through")) lines |= TextDecorationLine.LineThrough;
            if (effects.Shadows is { } layers)
                shadows = Array.ConvertAll(layers, s => new TextShadow((float)s.X.Value, (float)s.Y.Value, (float)s.Blur.Value,
                    s.Color is { } color ? Ink(color) : ToUiColor(htmlStyle.Color)));
        }
        var families = ResolveFontFamilies(htmlStyle);
        var engine = _page.SelectFont(_fontFaces, ref text, htmlStyle.Bold, htmlStyle.Italic, ref families, context.TextEngine);
        var style = new TextStyle
        {
                FontFamilies = families,
                FontSize = Math.Clamp((float)htmlStyle.FontSize, 1, TextStyle.MaxFontSize),
                FontWeight = htmlStyle.Bold ? FontWeight.Bold : FontWeight.Normal,
                FontStyle = htmlStyle.Italic ? FontStyle.Italic : FontStyle.Normal,
                Color = ToUiColor(htmlStyle.Color),
                LetterSpacing = (float)htmlStyle.LetterSpacing,
                WordSpacing = (float)htmlStyle.WordSpacing,
                Decoration = lines,
                // Leave room for both wave crests and CJK descenders below the baseline.
                UnderlineOffset = decoration?.Style == "wavy" ? Math.Max(3f, (float)htmlStyle.FontSize * .28f) : float.NaN,
                DecorationThickness = decoration?.Style == "wavy" ? Math.Max(1.4f, (float)htmlStyle.FontSize / 10) : float.NaN,
                DecorationColor = decoration?.Ink is { } ink ? Ink(ink) : null,
                DecorationStyle = decoration?.Style switch
                {
                    "wavy" => TextDecorationStyle.Wavy,
                    "dotted" => TextDecorationStyle.Dotted,
                    "dashed" => TextDecorationStyle.Dashed,
                    "double" => TextDecorationStyle.Double,
                    _ => TextDecorationStyle.Solid
                },
            Shadows = shadows
        };
        var layout = engine.CreateLayout(text, new ParagraphStyle { TextStyle = style });
        CacheTextLayout(key, layout);
        // Keep the whole run shaped: an isolated layout for a space has zero
        // paragraph width, and splitting graphemes also loses shaping context.
        layout.PaintDirect(context.DrawingContext, new UiPoint(bounds.X, bounds.Y));
    }

    private void EnsureLayout(float width, float height, TextEngine textEngine)
    {
        var reducedMotion = _page.PrefersReducedMotion;
        var viewport = _page.GetLayoutMetrics();
        var viewportHeight = viewport.Height > 0 ? (float)viewport.Height : Math.Max(0, height);
        if (_layoutRevision == _page.LayoutRevision && _reducedMotion == reducedMotion && _viewportRange == viewport.ViewportRange &&
            ReferenceEquals(_textEngine, textEngine) && Math.Abs(_width - width) < 0.01f &&
            Math.Abs(_height - viewportHeight) < 0.01f && _result is not null)
            return;

        // A new surface can inherit the engine before it has its own measurement delegate.
        // HtmlLayout also uses delegate equality to invalidate its inner measurement cache.
        if (_measureText is null || !ReferenceEquals(_textEngine, textEngine))
        {
            ClearTextCaches();
            _textEngine = textEngine;
            _measureText = CreateMeasureDelegate(textEngine);
        }
        _width = Math.Max(1, width);
        _height = viewportHeight;
        _viewportRange = viewport.ViewportRange;
        _layoutRevision = _page.LayoutRevision;
        _reducedMotion = reducedMotion;
        _result = _layout.Get(_page.Document, _layoutRevision, _width,
            _measureText, _height,
            externalStyleSheet: _page.GetExternalStyle,
            imageSize: element => GetImageSize(element),
            focusedElement: _page.FocusedElement,
            dark: true, viewportRange: _viewportRange, reducedMotion: reducedMotion, animationTime: DocumentAnimationTime(),
            scriptingEnabled: _page.ScriptHost is not null);
        if (_result.Timeline is { } timeline) _page.PublishCssTimeline(timeline);
        // Resizing can change media-query paint without changing LayoutVersion or icon dimensions.
        _svgLayoutVersion++;
        _frame = null;
        PublishLayoutBoxes(_result);
        TrimImageCache();
    }

    /// <summary>把最近一次布局的元素盒模型回写给页面，供 getBoundingClientRect / getComputedStyle 使用实测值。</summary>
    private void PublishLayoutBoxes(HtmlLayoutResult result)
    {
        _boxItems.Clear();
        foreach (var stale in _nestedOffsets.Keys.Where(e => !result.RegionsByElement.ContainsKey(e)).ToArray()) _nestedOffsets.Remove(stale);
        var boxes = new Dictionary<IElement, HtmlDomRect>(ReferenceEqualityComparer.Instance);
        foreach (var item in result.Items)
        {
            // A block's own border box, not its overflowing glyphs, defines its DOMRect.
            if (item.MarkerType is not null || item.Text is not null && result.UsedLayout.GetBox(item.Element) is not null) continue;
            _boxItems.TryAdd(item.Element, item);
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
        _page.UsedLayout = result.UsedLayout;
        ReportViewport();
    }

    private Func<string, HtmlTextStyle, LayoutSize> CreateMeasureDelegate(TextEngine engine) =>
        (text, style) => MeasureText(text, style, engine);

    private LayoutSize MeasureText(string text, HtmlTextStyle htmlStyle, TextEngine engine)
    {
        var key = new MeasureTextKey(text, htmlStyle);
        if (_textMeasures.TryGetValue(key, out var cached)) return cached;
        var families = ResolveFontFamilies(htmlStyle);
        engine = _page.SelectFont(_fontFaces, ref text, htmlStyle.Bold, htmlStyle.Italic, ref families, engine);
        var style = new TextStyle
        {
            FontFamilies = families,
            FontSize = Math.Clamp((float)htmlStyle.FontSize, 1, TextStyle.MaxFontSize),
            FontWeight = htmlStyle.Bold ? FontWeight.Bold : FontWeight.Normal,
            FontStyle = htmlStyle.Italic ? FontStyle.Italic : FontStyle.Normal,
            Color = ToUiColor(htmlStyle.Color),
        };
        var paragraph = new ParagraphStyle { TextStyle = style };
        var layout = engine.CreateLayout(text, paragraph);
        // Paragraph width excludes trailing whitespace. Measure a space between glyphs
        // so collapsed spaces also advance the cursor between separate inline boxes.
        if (layout.Width == 0 && text.Length > 0 && text.AsSpan().IndexOfAnyExcept(' ') < 0)
        {
            var advance = engine.CreateLayout("x x", paragraph).Width - engine.CreateLayout("xx", paragraph).Width;
            cached = new LayoutSize(Math.Max(0, advance) * text.Length, layout.Height);
        }
        else cached = new LayoutSize(layout.Width, layout.Height);
        CacheTextMeasure(key, cached);
        return cached;
    }

    private static string[] ResolveFontFamilies(HtmlTextStyle style)
    {
        var source = style.FontFamilyList ?? style.FontFamily;
        if (string.IsNullOrWhiteSpace(source)) return Array.Empty<string>();

        List<string> families = [];
        var start = 0;
        var quote = (char)0;
        for (var index = 0; index <= source.Length; index++)
        {
            var current = index < source.Length ? source[index] : ',';
            if (quote != 0)
            {
                if (current == quote && (index == 0 || source[index - 1] != (char)92)) quote = (char)0;
                continue;
            }
            if (current is (char)39 or (char)34) { quote = current; continue; }
            if (current != ',') continue;
            var family = source[start..index].Trim().Trim((char)34, (char)39);
            if (family.Length > 0) families.Add(family);
            start = index + 1;
        }
        return families.Count == 0 ? Array.Empty<string>() : [.. families];
    }

    private void CacheTextLayout(PaintTextKey key, TextLayout layout)
    {
        if (_paintTextLayouts.Count >= MaximumTextLayoutEntries)
        {
            var expired = _paintTextOrder.Dequeue();
            _paintTextLayouts.Remove(expired);
        }
        _paintTextLayouts.Add(key, layout);
        _paintTextOrder.Enqueue(key);
    }

    private void CacheTextMeasure(MeasureTextKey key, LayoutSize size)
    {
        if (_textMeasures.Count >= MaximumTextMeasureEntries)
        {
            var expired = _textMeasureOrder.Dequeue();
            _textMeasures.Remove(expired);
        }
        _textMeasures.Add(key, size);
        _textMeasureOrder.Enqueue(key);
    }

    private void ClearTextCaches()
    {
        _paintTextLayouts.Clear();
        _paintTextOrder.Clear();
        _textMeasures.Clear();
        _textMeasureOrder.Clear();
    }

    private LayoutSize? GetImageSize(IElement element)
    {
        if (element.LocalName == "video" && _page.MediaState(element) is { VideoWidth: > 0, VideoHeight: > 0 } media)
            return new LayoutSize(media.VideoWidth, media.VideoHeight);
        if (_page.ImageState(element) is { NaturalWidth: > 0, NaturalHeight: > 0 } image)
            return new LayoutSize(image.NaturalWidth, image.NaturalHeight);
        var pixels = _page.GetPixels(element);
        return pixels is null ? null : new LayoutSize(pixels.Width, pixels.Height);
    }

    private void PaintReplacedImage(DrawingContext dc, IElement element, UiRect box, string? fit)
    {
        if (element.LocalName == "canvas" && _page.DrawCanvasGpu(element, dc, box))
        {
            if (_images.Remove(element, out var previous)) previous.Dispose();
            return;
        }
        var pixels = element.LocalName == "canvas" ? _page.GetCanvasPixels(element) : _page.GetPixels(element);
        if (fit is null or "fill" && pixels?.Svg is { } svg)
        {
            // CSS fill sizes the viewport; the SVG maps its viewBox using preserveAspectRatio.
            if (_images.Remove(element, out var previous)) previous.Dispose();
            svg.Draw(dc, box);
            return;
        }
        if (!_images.TryGetValue(element, out var cache)) _images[element] = cache = new();
        cache.Update(pixels);
        if (cache.Bitmap is { } image) PaintImage(dc, image, box, fit);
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
        return _frame.HitTest(new LayoutPoint(x, y) - _viewportScroll)?.Element;
    }

    private IReadOnlyList<IElement>? ElementsFromPoint(double x, double y)
    {
        EnsureLayoutBoxes();
        if (_result is null || _width <= 0 || _height <= 0) return null;
        var frame = _frame ?? new HtmlScrollFrame(_result, new LayoutRect(0, 0, _width, _height), PageOffset, NestedOffset)
        {
            AnimationTime = _paintedFrame?.AnimationTime ?? DocumentAnimationTime()
        };
        var point = new LayoutPoint(x, y);
        var hits = new List<IElement>();
        var seen = new HashSet<IElement>(ReferenceEqualityComparer.Instance);
        for (var i = _result.Items.Count - 1; i >= 0; i--)
        {
            var item = _result.Items[i];
            if (frame.Contains(item, point) && seen.Add(item.Element)) hits.Add(item.Element);
        }
        return hits;
    }

    /// <summary>Dispatches a trusted click through the page's DOM default-action path.</summary>
    public Task ClickAt(float x, float y)
    {
        // Native blur may dirty layout between pointer down and click. Resolve against
        // the frame the user saw, then reject nodes removed by the blur listener.
        var point = new LayoutPoint(x, y) - _viewportScroll;
        var element = (_frame ?? _paintedFrame)?.HitTest(point)?.Element;
        if (element != null && !element.IsConnected()) return Task.CompletedTask;
        if (element is not null && _children.TryGetValue(element, out var child) && child.Surface is { } surface)
            return surface.ClickAt((float)point.X - child.Bounds.X, (float)point.Y - child.Bounds.Y);
        var control = element?.Closest("input,textarea,select,button,a[href]");
        if (control != null && HtmlForms.IsDisabled(control)) return Task.CompletedTask;
        var bounds = control == null ? null : GetElementRect(control);
        _page.FocusElement(control);
        if (control is AngleSharp.Html.Dom.IHtmlSelectElement select && bounds is { } rect)
        {
            var options = select.Options.ToArray();
            var rows = int.TryParse(select.GetAttribute("size"), out var count) && count > 1 ? count : select.IsMultiple ? 4 : 1;
            if (rows > 1 && rect.Height > 0)
            {
                var index = (int)((y - rect.Y) * rows / rect.Height);
                if ((uint)index < options.Length) SelectOption(options[index]);
            }
            else if (options.Length > 0)
            {
                var current = Array.FindIndex(options, option => option.IsSelected);
                for (var i = 1; i <= options.Length; i++)
                {
                    var next = options[(current + i) % options.Length];
                    if (HtmlForms.IsDisabled(next) || next.HasAttribute("hidden")) continue;
                    SelectOption(next);
                    break;
                }
            }
        }
        return element == null ? Task.CompletedTask : _page.ActivateAsync(element);
    }

    /// <summary>Selects an option through the native select overlay.</summary>
    public void SelectOption(AngleSharp.Html.Dom.IHtmlOptionElement option)
    {
        ArgumentNullException.ThrowIfNull(option);
        if (option.ParentElement?.Closest("select") is not AngleSharp.Html.Dom.IHtmlSelectElement select) return;
        if (HtmlForms.IsDisabled(select) || HtmlForms.IsDisabled(option)) return;
        if (!select.IsMultiple) _page.SelectElement(select, Array.IndexOf(select.Options.ToArray(), option));
        else
        {
            option.IsSelected = !option.IsSelected;
            _page.FormControlChanged(select);
        }
    }

    /// <summary>Returns the placed rectangle for a DOM element in the current frame.</summary>
    public UiRect? GetElementRect(IElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (_result is null) return null;
        foreach (var item in _result.Items.Reverse())
            if (ReferenceEquals(item.Element, element))
                return ToUiRect(_frame is null ? item.Bounds : _frame.Place(_frame.Sample(item)).Bounds.Offset(_viewportScroll.X, _viewportScroll.Y));
        return null;
    }

    private void OnPageChanged()
    {
        if (_disposed) return;
        if (_result is not null && _page.LastPublishedChangeWasCanvasOnly)
        {
            // Canvas-only mutations publish pixels without changing layout. Repaint the
            // retained drawing surface and keep the current layout/frame for the next tick.
            PaintVersion++;
            if (SurfaceRef.Current is DrawingSurfaceElement paintSurface) paintSurface.InvalidatePaint();
            return;
        }
        NativeControlHost?.Sync();
        foreach (var (element, child) in _children.ToArray())
        {
            if (FrameAddress(element) == child.Address)
            {
                child.UpdateMotionPreference(_page.PrefersReducedMotion);
                continue;
            }
            _children.Remove(element);
            child.Dispose();
        }
        PaintVersion++;
        LayoutVersion++;
        // A synchronous geometry read can already have flushed the last edit in
        // this turn. Keep that result so the render does not republish its boxes.
        if (_layoutRevision != _page.LayoutRevision) _result = null;
        _frame = null;
        if (SurfaceRef.Current is DrawingSurfaceElement surface) surface.InvalidateLayout();
    }

    /// <summary>Moves the mouse to a surface-local CSS-pixel point, dispatching DOM boundary events.</summary>
    public void HoverAt(float x, float y)
    {
        // An enter listener may have dirtied layout since the previous move. As for
        // clicks, use the last painted frame rather than dropping the matching leave.
        if ((_frame ?? _paintedFrame) is not { } frame) return;
        var point = new LayoutPoint(x, y) - _viewportScroll;
        var target = frame.HitTest(point)?.Element;
        if (target is not null && (target.Owner != _page.Document || !target.IsConnected())) target = null;
        _page.SetHoverTarget(target, point.X, point.Y);
    }

    private void OnSurfacePointerMove(PointerEvent e)
    {
        if (SurfaceRef.Current is not DrawingSurfaceElement surface) return;
        var bounds = surface.GetBoundingClientRect();
        var contentBox = surface.LastContentBox;
        HoverAt(e.Position.X - bounds.X - contentBox.X, e.Position.Y - bounds.Y - contentBox.Y);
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
