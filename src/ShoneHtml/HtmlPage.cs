using System.Globalization;
using System.Net;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;

namespace ShoneHtml;

/// <summary>Settings for application-supplied HTML and JavaScript.</summary>
public sealed class HtmlPageOptions
{
    public JsEngineEnum ScriptEngine { get; init; } = JsEngineEnum.Jaunt;
    public bool EnableScripts { get; init; } = true;
    /// <summary>ShoneJs only. V8 does not count loop iterations.</summary>
    public int MaximumLoopIterations { get; init; } = 5_000_000;
    /// <summary>Interpreter work budget for ShoneJs and for Jaunt classic scripts and callbacks. V8 does not count steps.</summary>
    public int MaximumExecutionSteps { get; init; } = 30_000_000;
    /// <summary>Wall-clock limit for one in-process script, callback or job checkpoint, including nested calls.</summary>
    public TimeSpan ScriptTimeout { get; init; } = TimeSpan.FromSeconds(6);
    /// <summary>Cumulative in-process script time during initial loading, excluding network waits and idle time.</summary>
    public TimeSpan PageScriptTimeout { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>Maximum active page timers. Cleared and completed one-shot timers release their slots. Bounded to prevent untrusted pages exhausting host resources.</summary>
    public int MaximumTimers { get; init; } = 1_024;
    /// <summary>Use time zero/now for unknown measure start/end marks. By default only trusted
    /// HTTP(S) pages use this fallback; set false to require standard SyntaxError behavior.</summary>
    public bool? AllowMissingPerformanceMarks { get; init; }
    public Action<HtmlScriptError>? OnScriptError { get; init; }
    /// <summary>Optional owner-thread diagnostics for queued tasks, including their microtask checkpoint and change publication.</summary>
    public Action<HtmlOwnerTaskTiming>? OnOwnerTaskCompleted { get; init; }
    /// <summary>Attaches bounded ShoneJs depth information to in-process guard exceptions.</summary>
    public bool CaptureShoneJsDepthDiagnostics { get; init; }
    /// <summary>Receives the level (log, info, warn, error) and message from in-process page scripts.</summary>
    public Action<string, string>? OnConsoleOutput { get; init; }
    /// <summary>Called just before DOMContentLoaded is dispatched in the in-process document.</summary>
    public Action? OnDomContentLoaded { get; init; }

    internal void ValidateLimits()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(MaximumLoopIterations);
        ArgumentOutOfRangeException.ThrowIfNegative(MaximumExecutionSteps);
        if (ScriptTimeout.TotalMilliseconds is < 1 or > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(ScriptTimeout));
        if (PageScriptTimeout.TotalMilliseconds is < 1 or > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(PageScriptTimeout));
        if (MaximumTimers is < 1 or > 65_536) throw new ArgumentOutOfRangeException(nameof(MaximumTimers));
    }

    /// <summary>Optional host layout snapshot used by the minimal geometry APIs.</summary>
    public Func<HtmlLayoutMetrics>? GetLayoutMetrics { get; init; }
    /// <summary>Optional host rectangle lookup. Returning <see langword="null"/> uses the safe fallback geometry.</summary>
    public Func<IElement, HtmlDomRect?>? GetBoundingClientRect { get; init; }
    /// <summary>Optional host computed-style lookup. Values are CSS property names and serialized values.</summary>
    public Func<IElement, IReadOnlyDictionary<string, string>?>? GetComputedStyle { get; init; }
    /// <summary>Optional host frame scheduler. The callback receives one frame callback to invoke.</summary>
    public Action<Action>? ScheduleFrame { get; init; }
    /// <summary>Monotonic document time, shared by script and layout. Advance before invoking the scheduled frame.</summary>
    public Func<TimeSpan>? FrameClock { get; init; }
    /// <summary>Initial reduced-motion preference for CSS and scripts.</summary>
    public bool PrefersReducedMotion { get; init; }
}

/// <summary>Optional CSS viewport limits with retractable host UI shown/hidden. Omitted axes use the current viewport.</summary>
public readonly record struct HtmlViewportRange(double? SmallWidth = null, double? SmallHeight = null,
    double? LargeWidth = null, double? LargeHeight = null);

/// <summary>Viewport and document scroll metrics supplied by an embedding host.</summary>
public readonly record struct HtmlLayoutMetrics(double Width, double Height, double ContentWidth = 0, double ContentHeight = 0,
    double ScrollX = 0, double ScrollY = 0)
{
    public HtmlViewportRange ViewportRange { get; init; }
    public double EffectiveContentWidth => ContentWidth > 0 ? ContentWidth : Math.Max(0, Width);
    public double EffectiveContentHeight => ContentHeight > 0 ? ContentHeight : Math.Max(0, Height);
}

/// <summary>A DOM rectangle in CSS pixels.</summary>
public readonly record struct HtmlDomRect(double X, double Y, double Width, double Height)
{
    public double Top => Y;
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double Left => X;
}

/// <summary>Queue depth at submission (including this task), wait time and execution time on the page owner.</summary>
public readonly record struct HtmlOwnerTaskTiming(string Source, int QueueDepth, TimeSpan QueueDelay, TimeSpan Duration);

/// <summary>A failure in an inline script, event listener, or Promise job.</summary>
public sealed record HtmlScriptError(string Source, Exception Exception)
{
    public bool IsBudgetExceeded { get; init; }
    public HtmlScriptErrorKind Kind { get; init; }
    /// <summary>Bounded, engine-reported script frames, when available.</summary>
    public string? ScriptStack { get; init; }
    /// <summary>Coarse receiver description for a failed postMessage property call; not a host object identity.</summary>
    public string? PostMessageReceiverCategory { get; init; }
}

/// <summary>Classifies script failures without changing the exception delivered to the page.</summary>
public enum HtmlScriptErrorKind
{
    Other,
    PromiseCheckpoint,
    WindowMessageListener,
    MessagePortListener,
    /// <summary>A load listener tried to insert a node into itself, not a failed resource load.</summary>
    SiteScriptSelfInsertion,
    /// <summary>A pending page task was rejected, independently of the JS execution budget.</summary>
    TaskQueueOverflow
}

/// <summary>The category of a failed page resource request or decode.</summary>
public enum HtmlResourceFailureCategory
{
    Network,
    HttpStatus,
    ContentType,
    Decode,
    Budget,
    InvalidAddress,
    MissingReference
}

/// <summary>Structured diagnostic for one unavailable page resource address and kind.</summary>
public sealed record HtmlResourceFailure(Uri? Address, string Kind, HtmlResourceFailureCategory Category, string Message);

/// <summary>A parsed page and its JavaScript state. Access live pages on their owning thread.</summary>
public sealed partial class HtmlPage : IDisposable
{
    private readonly CancellationTokenSource _lifetime;
    private readonly Dictionary<IElement, string> _styles = new(ReferenceEqualityComparer.Instance);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<IElement, HtmlImage> _images = new();
    internal SemaphoreSlim ResourceTransfers { get; } = new(4, 4);
    internal SemaphoreSlim ImageTransfers { get; }
    private int _pendingImageRequests;

    /// <summary>Queued or in-flight image element requests, through owner-thread delivery. Excludes deferred images.</summary>
    public int PendingImageRequests => Volatile.Read(ref _pendingImageRequests);

    // Queued callbacks are discarded on page cancellation. Source changes can also race
    // the download's finally, so each request owns exactly one decrement.
    internal sealed class PendingImageRequest : IDisposable
    {
        private HtmlPage? _page;
        private readonly CancellationTokenSource _cancellation = new();
        private readonly CancellationTokenRegistration _registration;
        internal CancellationToken Token { get; }
        internal bool IsPending => Volatile.Read(ref _page) is not null;

        internal PendingImageRequest(HtmlPage page)
        {
            _page = page;
            Token = _cancellation.Token;
            Interlocked.Increment(ref page._pendingImageRequests);
            _registration = page.Lifetime.UnsafeRegister(static state => ((PendingImageRequest)state!).Cancel(), this);
        }

        internal void Cancel() => Complete(cancel: true);
        public void Dispose() => Complete(cancel: false);

        private void Complete(bool cancel)
        {
            if (Interlocked.Exchange(ref _page, null) is not { } page) return;
            _registration.Unregister();
            try { if (cancel) _cancellation.Cancel(); }
            finally
            {
                _cancellation.Dispose();
                Interlocked.Decrement(ref page._pendingImageRequests);
            }
        }
    }

    private int _pageResourceCount;
    private long _pageResourceBytes;
    private IReadOnlyList<HtmlResourceFailure> _resourceFailures = Array.Empty<HtmlResourceFailure>();
    private long _pageImagePixels;
    private const int DefaultMaximumPageImagePixels = 24_000_000;
    private int MaximumPageImagePixels => Browser?.Options.MaximumPageImagePixels ?? DefaultMaximumPageImagePixels;
    private Dictionary<IElement, HtmlRendererPixels>? _pixels;
    private Dictionary<IElement, int>? _rendererIds;
    private Dictionary<int, IElement>? _rendererElements;
    private Dictionary<IElement, int>? _previousRendererIds;
    private HtmlRendererSession? _renderer;
    private readonly HtmlPublicNetwork.Scope? _publicScope;
    private readonly HtmlPageOptions? _pageOptions;
    private IHtmlScriptHost? _scripts;
    private bool _dirty;
    private bool _disposed;
    private bool _executingDefault;
    private readonly Dictionary<IElement, string> _editingValues = new(ReferenceEqualityComparer.Instance);

    private HtmlPage(IDocument document, HtmlBrowser? browser = null, Uri? address = null,
        HtmlPublicNetwork.Scope? publicScope = null, HtmlRendererDocument? rendererContext = null,
        SynchronizationContext? context = null, CancellationToken rendererLifetime = default,
        HtmlPageOptions? pageOptions = null)
    {
        _lifetime = rendererLifetime.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(rendererLifetime) : new();
        Document = document;
        Browser = browser;
        // Only trusted dynamic <img> transfers get a separate pool. Renderer, public
        // transport, stylesheets and backgrounds retain their shared four-slot limit.
        ImageTransfers = browser?.Options.ScriptMode == HtmlBrowserScriptMode.TrustedInProcess
            ? new SemaphoreSlim(8, 8) : ResourceTransfers;
        Address = address;
        Lifetime = _lifetime.Token;
        Context = context ?? browser?.Context ?? SynchronizationContext.Current;
        _publicScope = publicScope;
        _pageOptions = pageOptions;
        _prefersReducedMotion = pageOptions?.PrefersReducedMotion ?? false;
        RendererContext = rendererContext;
    }

    public string Title => Document.Title ?? "";
    private bool _prefersReducedMotion;

    /// <summary>The host's reduced-motion preference, used by CSS and matchMedia queries.</summary>
    public bool PrefersReducedMotion
    {
        get => Browser?.PrefersReducedMotion ?? _prefersReducedMotion;
        set
        {
            if (Browser is { } browser)
            {
                browser.PrefersReducedMotion = value;
                return;
            }
            if (_prefersReducedMotion == value) return;
            _prefersReducedMotion = value;
            MotionPreferenceChanged();
        }
    }

    internal void MotionPreferenceChanged()
    {
        ScriptHost?.QueueMediaChanges();
        MarkDirty();
        PublishChanges();
    }

    /// <summary>The page requested an unavailable WebGL context. The host can offer a system browser fallback.</summary>
    public bool WebGlRequested { get; internal set; }
    public Uri? Address { get; internal set; }
    /// <summary>The live AngleSharp document. Read it only from the page owner thread.</summary>
    public IDocument Document { get; private set; }
    public Uri? BaseAddress => Document.QuerySelector("base[href]")?.GetAttribute("href") is { } href &&
        Uri.TryCreate(Address, href, out var resolved) && HtmlResources.IsHttpAddress(resolved) ? resolved : Address;

    public Uri? ResolveAddress(string reference) => Uri.TryCreate(BaseAddress, reference.Trim(), out var result) &&
        HtmlResources.IsHttpAddress(result) ? result : null;

    internal static bool IsCurrentWindowTarget(string target) => target.Length == 0 ||
        target.Equals("_self", StringComparison.OrdinalIgnoreCase) || target.Equals("_parent", StringComparison.OrdinalIgnoreCase) ||
        target.Equals("_top", StringComparison.OrdinalIgnoreCase);

    internal HtmlRendererDocument? RendererContext { get; }
    internal bool IsRendererMirror => _rendererIds is not null;
    internal HtmlBrowser? Browser { get; }
    internal SynchronizationContext? Context { get; }
    internal CancellationToken Lifetime { get; }

    internal double DevicePixelRatio
    {
        get
        {
            var scale = Browser?.Options.GetDisplayMetrics?.Invoke().DevicePixelRatio ?? 1;
            return double.IsFinite(scale) && scale > 0 ? scale : 1;
        }
    }

    internal HtmlLayoutMetrics? SurfaceMetrics { get; private set; }
    internal Func<IElement, HtmlDomRect?>? ScrollPort { get; set; }
    internal Func<IElement, HtmlLayoutMetrics?>? NestedMetrics { get; set; }
    internal Action<IElement, double, double>? ScrollNested { get; set; }
    internal Func<IElement, HtmlDomRect, HtmlDomRect>? PlaceBox { get; set; }
    internal Func<IElement, HtmlDomRect?>? OffsetBox { get; set; }
    internal Action<double, double>? ScrollSurface { get; set; }
    internal Func<double, double, IReadOnlyList<IElement>?>? HitTestElements { get; set; }

    internal void ReportSurfaceMetrics(HtmlLayoutMetrics? metrics)
    {
        if (SurfaceMetrics == metrics) return;
        var scrolled = SurfaceMetrics is { } previous && metrics is { } current &&
            (previous.ScrollX != current.ScrollX || previous.ScrollY != current.ScrollY);
        SurfaceMetrics = metrics;
        if (scrolled) ScriptHost?.QueueViewportScroll();
        ScriptHost?.QueueMediaChanges();
        ScriptHost?.QueueGeometryObservation();
    }

    /// <summary>Returns the current host viewport/layout snapshot.</summary>
    public HtmlLayoutMetrics GetLayoutMetrics()
    {
        var metrics = Browser?.Options.GetLayoutMetrics?.Invoke() ?? _pageOptions?.GetLayoutMetrics?.Invoke();
        if (metrics is not { } value)
        {
            var display = Browser?.Options.GetDisplayMetrics?.Invoke() ?? new HtmlDisplayMetrics(0, 0, 1);
            value = new(Math.Max(0, display.Width), Math.Max(0, display.Height));
        }
        if (SurfaceMetrics is { } surface)
            value = surface with { Width = value.Width > 0 ? value.Width : surface.Width, Height = value.Height > 0 ? value.Height : surface.Height,
                ViewportRange = value.ViewportRange };
        var width = FiniteNonNegative(value.Width);
        var height = FiniteNonNegative(value.Height);
        var contentWidth = FiniteNonNegative(value.ContentWidth);
        var contentHeight = FiniteNonNegative(value.ContentHeight);
        var scrollX = FiniteNonNegative(SurfaceMetrics?.ScrollX ?? Browser?.ScrollOffsetX ?? value.ScrollX);
        var scrollY = FiniteNonNegative(SurfaceMetrics?.ScrollY ?? Browser?.ScrollOffset ?? value.ScrollY);
        return new(width, height, contentWidth, contentHeight, scrollX, scrollY) { ViewportRange = value.ViewportRange };
    }

    /// <summary>Returns elements painted at a viewport point, front to back.</summary>
    public IReadOnlyList<IElement> ElementsFromPoint(double x, double y)
    {
        var viewport = GetLayoutMetrics();
        if (!double.IsFinite(x) || !double.IsFinite(y) || x < 0 || y < 0 ||
            viewport.Width > 0 && x >= viewport.Width || viewport.Height > 0 && y >= viewport.Height) return Array.Empty<IElement>();
        var hits = new List<IElement>();
        var painted = HitTestElements?.Invoke(x, y);
        foreach (var element in painted ?? Document.All.Reverse())
        {
            ShoneJs.Runtime.Interpreter.ChargeNativeWork();
            if (painted is null)
            {
                var rect = GetBoundingClientRect(element);
                if (rect.Width <= 0 || rect.Height <= 0 || x < rect.Left || x >= rect.Right || y < rect.Top || y >= rect.Bottom) continue;
            }
            if (IsPointHitEligible(element)) hits.Add(element);
        }
        if (viewport.Width > 0 && viewport.Height > 0 && Document.DocumentElement is { } root &&
            !hits.Contains(root) && IsPointHitEligible(root)) hits.Add(root);
        return hits;
    }

    private bool IsPointHitEligible(IElement element)
    {
        if (element.Owner != Document || !element.IsConnected()) return false;
        for (var current = element; current is not null; current = current.ParentElement)
        {
            if (current.HasAttribute("hidden")) return false;
            var style = GetScriptStyle(current);
            if (style.GetValueOrDefault("display") == "none" || style.GetValueOrDefault("visibility") is "hidden" or "collapse" ||
                style.GetValueOrDefault("pointer-events") == "none") return false;
        }
        return true;
    }

    internal double ClientBorder(IElement element, bool horizontal) => element.Owner != Document || !element.IsConnected() ? 0 :
        Math.Round(CssPixels(GetScriptStyle(element), horizontal ? "border-left-width" : "border-top-width"));

    internal IElement? OffsetParent(IElement element)
    {
        if (element.Owner != Document || !element.IsConnected() || element == Document.Body || element == Document.DocumentElement) return null;
        var style = GetScriptStyle(element);
        if (UsedLayout is not null && LayoutBoxes?.ContainsKey(element) != true) return null;
        if (style.GetValueOrDefault("display") == "none" || style.GetValueOrDefault("position") == "fixed") return null;
        var isStatic = style.GetValueOrDefault("position") is null or "static";
        for (var parent = element.ParentElement; parent is not null; parent = parent.ParentElement)
        {
            var ancestor = GetScriptStyle(parent);
            if (ancestor.GetValueOrDefault("display") == "none") return null;
            if (ancestor.GetValueOrDefault("display") == "contents") continue;
            if (parent == Document.Body || ancestor.GetValueOrDefault("position") is "relative" or "absolute" or "fixed" or "sticky" ||
                ancestor.GetValueOrDefault("transform") is not (null or "none" or "") ||
                isStatic && parent.LocalName is "table" or "td" or "th") return parent;
        }
        return null;
    }

    internal double ElementOffset(IElement element, bool horizontal)
    {
        if (element.Owner != Document || !element.IsConnected() || element == Document.Body || element == Document.DocumentElement) return 0;
        // offsetLeft/Top use layout coordinates, before transforms or scroller placement.
        var boxes = CurrentLayoutBoxes();
        if (UsedLayout is not null && boxes?.ContainsKey(element) != true) return 0;
        var parent = OffsetParent(element);
        double Coordinate(IElement node)
        {
            var rect = OffsetBox?.Invoke(node) ?? (boxes is not null && boxes.TryGetValue(node, out var box) ? box : GetBoundingClientRect(node));
            return horizontal ? rect.X : rect.Y;
        }
        var offset = Coordinate(element);
        if (parent is not null && parent != Document.Body) offset -= Coordinate(parent) + ClientBorder(parent, horizontal);
        return Math.Round(offset);
    }

    /// <summary>Returns a host rectangle, or conservative CSS-pixel fallback geometry.</summary>
    public HtmlDomRect GetBoundingClientRect(IElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var host = Browser?.Options.GetBoundingClientRect?.Invoke(element) ?? _pageOptions?.GetBoundingClientRect?.Invoke(element);
        if (host is { } rect && IsFinite(rect)) return rect;
        var metrics = _geometrySample?.Metrics ?? GetLayoutMetrics();
        if (CurrentLayoutBoxes() is { } boxes)
        {
            if (boxes.TryGetValue(element, out var layoutBox))
                return PlaceBox?.Invoke(element, layoutBox) ?? new(layoutBox.X - metrics.ScrollX, layoutBox.Y - metrics.ScrollY, layoutBox.Width, layoutBox.Height);
            // A complete layout with no generated box (e.g. display:none, including
            // descendants) must not fall through to declared CSS width/height.
            if (UsedLayout is not null) return default;
        }
        if (element.LocalName is "html" or "body")
            return new(0, -metrics.ScrollY, metrics.Width, metrics.EffectiveContentHeight);
        var style = GetComputedStyle(element);
        var x = CssPixels(style, "left") - metrics.ScrollX;
        var y = CssPixels(style, "top") - metrics.ScrollY;
        var width = CssPixels(style, "width");
        var height = CssPixels(style, "height");
        return new(x, y, width, height);
    }

    // Popper-style positioning repeatedly reads the same ancestors for offsetParent,
    // borders and CSS properties. Share values only within one completed layout snapshot.
    private readonly Dictionary<IElement, IReadOnlyDictionary<string, string>> _scriptStyles = new(ReferenceEqualityComparer.Instance);
    private int _scriptStyleProperties;
    private long _scriptStyleRevision = -1;
    private HtmlLayoutMetrics _scriptStyleMetrics;

    internal IReadOnlyDictionary<string, string> GetScriptStyle(IElement element)
    {
        if (Browser?.Options.GetComputedStyle is not null || _pageOptions?.GetComputedStyle is not null || UsedLayout is null)
            return GetComputedStyle(element);
        var metrics = GetLayoutMetrics();
        var reuseSnapshot = _scriptStyleRevision == StyleRevision && _scriptStyleMetrics == metrics;
        if (!reuseSnapshot)
        {
            _scriptStyles.Clear();
            _scriptStyleProperties = 0;
            _scriptStyleRevision = StyleRevision;
            _scriptStyleMetrics = metrics;
        }
        if (_scriptStyles.TryGetValue(element, out var style)) return style;
        style = ComputeStyleValues(element, reuseSnapshot);
        // Inherited custom-property lists can dwarf the standard property set.
        if (_scriptStyleRevision == StyleRevision && _scriptStyles.Count < 128 && style.Count <= 32_768 - _scriptStyleProperties)
        {
            _scriptStyles[element] = style;
            _scriptStyleProperties += style.Count;
        }
        return style;
    }

    /// <summary>Returns host computed style values or cascaded declarations without a layout host.</summary>
    public IReadOnlyDictionary<string, string> GetComputedStyle(IElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var host = Browser?.Options.GetComputedStyle?.Invoke(element) ?? _pageOptions?.GetComputedStyle?.Invoke(element);
        if (host is not null) return new Dictionary<string, string>(host, StringComparer.OrdinalIgnoreCase);
        return ComputeStyleValues(element, reuseSnapshot: false);
    }

    private IReadOnlyDictionary<string, string> ComputeStyleValues(IElement element, bool reuseSnapshot)
    {
        var boxes = CurrentLayoutBoxes(); // May synchronously publish a new UsedLayout.
        var metrics = _geometrySample?.Metrics ?? GetLayoutMetrics();
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var styles = PrepareStyles(metrics, reuseSnapshot);
        try
        {
            var computed = styles.ComputeInherited(element, HtmlTextStyle.Default.FontSize, values, out var rootFont);
            var used = UsedLayout?.GetBox(element);
            // Older hosts only supply bounding rectangles. Never substitute the transformed paint
            // union for a missing box in a full snapshot (e.g. a non-replaced inline element).
            if (UsedLayout is null && boxes is not null && boxes.TryGetValue(element, out var box))
                used = new(box.Width, box.Height, metrics.Width, metrics.Height, null, null);
            HtmlComputedStyle.Write(values, computed, element, metrics, rootFont, used, UsedLayout?.GetGrid(element));
            return values;
        }
        finally { styles.EndLayout(); }
    }

    /// <summary>最近一次布局的元素盒模型（边界盒，含滚动前坐标），由布局面回写。</summary>
    internal IReadOnlyDictionary<IElement, HtmlDomRect>? LayoutBoxes
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            UsedLayout = null;
            StyleRevision++;
            if (value != null) ScriptHost?.QueueGeometryObservation();
        }
    }

    internal HtmlUsedLayout? UsedLayout
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            StyleRevision++;
            if (value != null) ScriptHost?.QueueGeometryObservation();
        }
    }

    /// <summary>由布局面提供：按需完成一次排版并返回最新盒模型，模拟浏览器的同步重排。</summary>
    internal Func<IReadOnlyDictionary<IElement, HtmlDomRect>?>? LayoutBoxesProvider { get; set; }

    private IReadOnlyDictionary<IElement, HtmlDomRect>? CurrentLayoutBoxes() =>
        _geometrySample is { } sample ? sample.LayoutBoxes : ReadLayoutBoxes();

    private IReadOnlyDictionary<IElement, HtmlDomRect>? ReadLayoutBoxes()
    {
        if (LayoutBoxesProvider is { } provider)
        {
            try { return provider() ?? LayoutBoxes; }
            catch { return LayoutBoxes; }
        }
        return LayoutBoxes;
    }

    internal bool HasHostRects => Browser?.Options.GetBoundingClientRect is not null || _pageOptions?.GetBoundingClientRect is not null;

    internal HtmlDomRect? GetLazyImageRect(IElement element, HtmlLayoutMetrics metrics)
    {
        var host = Browser?.Options.GetBoundingClientRect?.Invoke(element) ?? _pageOptions?.GetBoundingClientRect?.Invoke(element);
        if (host is { } rect && IsFinite(rect)) return rect;
        if (CurrentLayoutBoxes()?.TryGetValue(element, out var box) != true) return null;
        return PlaceBox?.Invoke(element, box) ?? new(box.X - metrics.ScrollX, box.Y - metrics.ScrollY, box.Width, box.Height);
    }

    internal Action<Action>? FrameScheduler => Browser?.Options.ScheduleFrame ?? _pageOptions?.ScheduleFrame;
    internal Func<TimeSpan>? FrameClock => Browser?.Options.FrameClock ?? _pageOptions?.FrameClock;
    /// <summary>Outstanding requestAnimationFrame callbacks (excluding internal animation sampling).</summary>
    public int PendingAnimationFrameCount => ScriptHost?.PendingAnimationFrameCount ?? 0;
    /// <summary>Number of requestAnimationFrame callbacks invoked by the current script host.</summary>
    public long AnimationFrameCallbackCount => ScriptHost?.AnimationFrameCallbackCount ?? 0;
    /// <summary>Running script animations, excluding paused, finished and cancelled animations.</summary>
    public int RunningWaapiAnimationCount => ScriptHost?.RunningWaapiAnimationCount ?? 0;

    private static double CssPixels(IReadOnlyDictionary<string, string> values, string name) =>
        values.TryGetValue(name, out var text) && double.TryParse(text.TrimEnd().TrimEnd('p', 'x'), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? Math.Max(0, value) : 0;
    private static double FiniteNonNegative(double value) => double.IsFinite(value) ? Math.Max(0, value) : 0;
    private static bool IsFinite(HtmlDomRect rect) => double.IsFinite(rect.X) && double.IsFinite(rect.Y) &&
        double.IsFinite(rect.Width) && double.IsFinite(rect.Height) && rect.Width >= 0 && rect.Height >= 0;
    /// <summary>Failures discovered while loading the document's stylesheet and initial image resources. Read on the page owner thread, like <see cref="Document"/>.</summary>
    public IReadOnlyList<HtmlResourceFailure> ResourceFailures => _resourceFailures;
    /// <summary>Status of the document response, independent of later script and resource diagnostics.</summary>
    public HttpStatusCode? DocumentResponseStatus { get; private init; }
    internal string ResourceStatus { get; private set; } = "";
    internal IElement? FocusedElement { get; private set; }
    internal HtmlScriptHost? ScriptHost => _scripts as HtmlScriptHost;
    /// <summary>Monotonically increasing version published after a DOM or resource change.</summary>
    public long Version { get; private set; }
    /// <summary>Raised on the page owner dispatcher after <see cref="Version"/> changes.</summary>
    public event Action? Changed;
    internal string? GetExternalStyle(IElement link) => _styles.GetValueOrDefault(link);
    internal byte[]? GetImage(IElement image) => _images.TryGetValue(image, out var state) ? state.Bytes : null;
    /// <summary>Whether an image source is currently deferred because its loading mode is lazy and it has not entered the load threshold.</summary>
    public bool IsImageDeferred(IElement image) => _images.TryGetValue(image, out var state) && state.Deferred;
    internal HtmlImage ImageState(IElement image)
    {
        var state = _images.GetOrCreateValue(image);
        state.Element = image;
        return state;
    }
    internal HtmlRendererPixels? GetPixels(IElement image) => _pixels?.GetValueOrDefault(image) ??
        (_images.TryGetValue(image, out var state) ? state.Pixels : null);
    internal int GetRendererId(IElement element)
    {
        if (_rendererIds?.TryGetValue(element, out var id) == true) return id;
        return _previousRendererIds?.GetValueOrDefault(element) ?? 0;
    }

    internal IElement? FindRendererElement(int id) => _rendererElements?.GetValueOrDefault(id);

    /// <summary>Parses HTML, a ShoneJs document, or Markdown. Enabled scripts require trusted input.</summary>
    public static HtmlPage Parse(string html, HtmlPageOptions? options = null) => ParseSource(html, options, default);

    /// <summary>Reads a local UTF-8 HTML, ShoneJs, or Markdown document using the same format detection as <see cref="Parse"/>.</summary>
    public static async Task<HtmlPage> LoadFileAsync(string path, HtmlPageOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string source;
        using (var reader = new StreamReader(path, new UTF8Encoding(true, true), detectEncodingFromByteOrderMarks: false,
            new FileStreamOptions { Access = FileAccess.Read, Share = FileShare.Read, Options = FileOptions.Asynchronous | FileOptions.SequentialScan }))
            source = await reader.ReadToEndAsync(cancellationToken);
        return ParseSource(source, options, cancellationToken);
    }

    private static HtmlPage ParseSource(string html, HtmlPageOptions? options, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(html);
        options ??= new HtmlPageOptions();
        if (!Enum.IsDefined(options.ScriptEngine)) throw new ArgumentOutOfRangeException(nameof(options.ScriptEngine));
        options.ValidateLimits();
        var markup = HtmlDocumentSource.ToMarkup(html, options, options.EnableScripts, token);
        var document = ParseMarkup(markup.Html, markup.RawText);
        token.ThrowIfCancellationRequested();
        HtmlShadowDom.ApplyDeclarativeRoots(document);
        var page = new HtmlPage(document, pageOptions: options);
        page.InitializeMedia(null);
        if (!options.EnableScripts) return page;
        try
        {
            var scripts = HtmlScriptHost.DiscoverScripts(document, inlineOnly: true);
            if (scripts.Length != 0)
            {
                page._scripts = new HtmlScriptHost(page, options);
                page._scripts.RunInlineScripts(scripts);
            }
            page.PublishChanges();
        }
        catch
        {
            page.Dispose();
            throw;
        }
        return page;
    }

    internal static Task<HtmlPage> LoadDocumentAsync(HtmlBrowser browser, HtmlResource resource, CancellationToken token,
        HtmlPublicNetwork.Scope? publicScope = null, bool detectSourceFormat = false, bool allowEvaluation = false) =>
        LoadDocumentCoreAsync(browser.Options, resource, token, browser, publicScope,
            detectSourceFormat: detectSourceFormat, allowEvaluation: allowEvaluation);

    internal static Task<HtmlPage> LoadRendererDocumentAsync(HtmlRendererDocument renderer, SynchronizationContext context,
        HtmlResource resource, CancellationToken token) => LoadDocumentCoreAsync(renderer.Options, resource, token, renderer: renderer, context: context);

    private static async Task<HtmlPage> LoadDocumentCoreAsync(HtmlBrowserOptions options, HtmlResource resource, CancellationToken token,
        HtmlBrowser? browser = null, HtmlPublicNetwork.Scope? publicScope = null, HtmlRendererDocument? renderer = null,
        SynchronizationContext? context = null, bool detectSourceFormat = false, bool allowEvaluation = false)
    {
        var mediaType = resource.ContentType?.Split(';', 2)[0].Trim().ToLowerInvariant();
        var imageResponse = mediaType?.StartsWith("image/", StringComparison.Ordinal) == true;
        using var directImage = imageResponse && publicScope is null && resource.IsSuccess &&
            resource.Bytes.Length <= Math.Min(options.MaximumResponseBytes, options.MaximumPageResourceBytes)
            ? await Task.Run(() => HtmlImageDecoder.Open(resource.Bytes, token, resource.ContentType, options.MaximumPageImagePixels, out _), token) : null;
        var document = await Task.Run(() =>
        {
            var parser = new HtmlParser();
            if (imageResponse)
                return parser.ParseDocument(directImage is not null
                    ? "<!doctype html><title>Image</title><img alt='Image unavailable' style='display:block;max-width:100%;height:auto'>"
                    : "<!doctype html><title>Image unavailable</title><p>Unsupported or invalid image.</p>");
            var html = mediaType is null or "text/html" or "application/xhtml+xml";
            var text = resource.DecodeText(html);
            if (detectSourceFormat)
            {
                var markup = HtmlDocumentSource.ToMarkup(text, options.ScriptOptions, allowEvaluation, token);
                return ParseMarkup(markup.Html, markup.RawText);
            }
            return html ? ParseMarkup(text) : parser.ParseDocument("<!doctype html><pre>" + WebUtility.HtmlEncode(text) + "</pre>");
        }, token);
        token.ThrowIfCancellationRequested();
        HtmlShadowDom.ApplyDeclarativeRoots(document, token);
        ValidateTree(document, options, token);
        var page = new HtmlPage(document, browser, resource.Address, publicScope, renderer, context,
            renderer is null ? default : token, options.ScriptOptions) { DocumentResponseStatus = resource.Status };
        try
        {
            page.InitializeReferrerPolicy(resource);
            if (directImage is not null)
            {
                page._pageResourceCount = 1;
                page._pageResourceBytes = resource.Bytes.Length;
                page._pageImagePixels = (long)directImage.Pixels.Width * directImage.Pixels.Height;
                page.ImageState(document.QuerySelector("img")!).Load(resource.Bytes, directImage.Pixels, resource.Address.AbsoluteUri,
                    page.StartImagePlayback(directImage));
            }
            else if (imageResponse)
                page.ResourceStatus = "Unsupported or invalid image.";
            else if (resource.IsSuccess)
                await page.LoadAssetsAsync(options, token, allowEvaluation);
            page.InitializeMedia(resource.Headers.GetValueOrDefault("Content-Security-Policy"));
            return page;
        }
        catch
        {
            page.Dispose();
            throw;
        }
    }

    private static IDocument ParseMarkup(string html, IReadOnlyList<string>? rawText = null)
    {
        // AngleSharp normally treats unknown elements as markup. Only switch to raw text
        // after the parser has recognized a real HTML start tag, never in comments or strings.
        var source = new AngleSharp.Text.TextSource(html);
        List<IElement>? rawElements = rawText is null ? null : new(rawText.Count);
        var parser = new HtmlParser(new HtmlParserOptions { OnCreated = ReadElementText });
        var document = parser.ParseDocument(source);
        if (rawText is not null && rawElements is not null)
        {
            // Attributes are available after parsing, including on elements in detached subtrees.
            foreach (var element in rawElements)
            {
                if (!int.TryParse(element.GetAttribute(HtmlDocumentSource.RawTextAttribute), NumberStyles.None,
                        CultureInfo.InvariantCulture, out var index) || index >= rawText.Count) continue;
                element.RemoveAttribute(HtmlDocumentSource.RawTextAttribute);
                element.TextContent = rawText[index];
            }
        }
        return document;

        void ReadElementText(IElement element, AngleSharp.Text.TextPosition position)
        {
            if (position.Index < 0 || element.NamespaceUri != "http://www.w3.org/1999/xhtml") return;
            if (element.LocalName is "script" or "style") rawElements?.Add(element);
            if (!HtmlScriptHost.IsLanguageTag(element.LocalName)) return;
            var start = source.Index;
            var closing = "</" + element.LocalName;
            var end = start;
            while ((end = html.IndexOf(closing, end, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                int next = end + closing.Length;
                if (next < html.Length && html[next] is '>' or '/' or ' ' or '\t' or '\n' or '\r' or '\f') break;
                end = next;
            }
            if (end < 0) end = html.Length;
            element.TextContent = html[start..end];
            source.Index = end;
        }
    }

    private static void ValidateTree(IDocument document, HtmlBrowserOptions options, CancellationToken token)
    {
        var nodes = new Stack<(INode Node, int Depth)>();
        nodes.Push((document, 0));
        var count = 0;
        while (nodes.TryPop(out var item))
        {
            token.ThrowIfCancellationRequested();
            if (++count > options.MaximumDocumentNodes || item.Depth > options.MaximumDocumentDepth ||
                nodes.Count + item.Node.ChildNodes.Length > options.MaximumDocumentNodes)
                throw new InvalidDataException("Document exceeds the configured DOM size or depth limit.");
            foreach (var child in item.Node.ChildNodes)
                nodes.Push((child, item.Depth + 1));
            if (item.Node is IElement element && HtmlShadowDom.GetRoot(element) is { } shadow)
                nodes.Push((shadow, item.Depth + 1));
            if (item.Node is IHtmlTemplateElement template)
                foreach (var child in template.Content.ChildNodes) nodes.Push((child, item.Depth + 1));
        }
    }

    private async Task LoadAssetsAsync(HtmlBrowserOptions options, CancellationToken token, bool deferLazyImages)
    {
        var diagnostics = new List<HtmlResourceFailure>();
        // Without an in-process layout/script host (including an isolated worker, which does not receive
        // geometry updates), keep lazy declarations in the eager initial load.
        // Elements without src/href do not declare a resource. Explicit empty references are diagnosed below.
        var assets = Document.QuerySelectorAll("link[href], img[src]").Where(element => element.LocalName == "img"
            ? !deferLazyImages || !string.Equals(element.GetAttribute("loading")?.Trim(), "lazy", StringComparison.OrdinalIgnoreCase)
            : IsStylesheetLink(element));
        var baseAddress = BaseAddress;
        var candidates = assets.Take(options.MaximumPageResources).Select(IdentifyAsset).ToArray();
        _pageResourceCount = candidates.Length;
        foreach (var asset in candidates)
            if (asset.Key.Kind == HtmlPublicRequestKind.Style)
                _styleLinks.Add(asset.Element, new StyleLink(asset.Address?.AbsoluteUri ?? asset.Element.GetAttribute("href")!.Trim()));
        var groups = candidates.GroupBy(asset => asset.Key).ToArray();
        var seen = groups.Select(group => group.Key).ToHashSet();
        var remainingBudgetDetails = Math.Max(1, options.MaximumPageResources);
        foreach (var element in assets.Skip(options.MaximumPageResources))
        {
            token.ThrowIfCancellationRequested();
            var asset = IdentifyAsset(element);
            if (!seen.Add(asset.Key)) continue;
            if (remainingBudgetDetails-- == 0)
            {
                diagnostics.Add(new(null, "page", HtmlResourceFailureCategory.Budget,
                    "Additional resources were skipped because the page resource count limit was exceeded."));
                break;
            }
            diagnostics.Add(new(asset.Address, asset.KindName, HtmlResourceFailureCategory.Budget,
                "Page resource count limit was exceeded."));
        }

        (IElement Element, Uri? Address, string KindName, (string? Reference, HtmlPublicRequestKind Kind) Key) IdentifyAsset(IElement element)
        {
            token.ThrowIfCancellationRequested();
            var kind = element.LocalName == "img" ? HtmlPublicRequestKind.Image : HtmlPublicRequestKind.Style;
            var name = kind == HtmlPublicRequestKind.Image ? "image" : "stylesheet";
            var raw = element.GetAttribute(kind == HtmlPublicRequestKind.Image ? "src" : "href")!.Trim();
            if (raw.Length == 0) return (element, null, name, ("", kind));
            if (kind == HtmlPublicRequestKind.Image && raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                return (element, null, name, (raw, kind));
            if (!Uri.TryCreate(baseAddress, raw, out var resolved) || !HtmlResources.IsHttpAddress(resolved))
                return (element, null, name, (null, kind));
            var address = HtmlResources.WithoutFragment(resolved);
            return (element, address, name, (address.AbsoluteUri, kind));
        }

        foreach (var item in groups.Where(group => string.IsNullOrEmpty(group.Key.Reference)))
        {
            var missing = item.Key.Reference is "";
            diagnostics.Add(new(null, item.First().KindName,
                missing ? HtmlResourceFailureCategory.MissingReference : HtmlResourceFailureCategory.InvalidAddress,
                missing ? "Resource reference is empty." : "Resource address is invalid or unsupported."));
        }

        foreach (var group in groups.Where(group => !string.IsNullOrEmpty(group.Key.Reference)).Chunk(4))
        {
            var requests = await Task.WhenAll(group.Select(async assetsAtAddress =>
            {
                var (reference, kind) = assetsAtAddress.Key;
                try
                {
                    token.ThrowIfCancellationRequested();
                    var referrer = ReferrerFor(assetsAtAddress.First().Element);
                    if (kind == HtmlPublicRequestKind.Image)
                        return (Resource: await LoadImageResourceAsync(reference, options.MaximumResponseBytes, token, referrer), Error: (Exception?)null);
                    return await DownloadStylesheetAsync(reference!, token, referrer);
                }
                catch (Exception exception) when (exception is HttpRequestException or IOException)
                {
                    token.ThrowIfCancellationRequested();
                    return (Resource: (HtmlResource?)null, Error: exception);
                }
            }));
            for (var index = 0; index < group.Length; index++)
            {
                var item = group[index];
                var sample = item.First();
                var (result, error) = requests[index];
                if (item.Key.Kind == HtmlPublicRequestKind.Style)
                {
                    var sheet = ReadStylesheet(item.Key.Reference!, result, error, options);
                    if (sheet.Failure is { } failure) diagnostics.Add(failure);
                    else
                    {
                        _styleDownloads.Add(item.Key.Reference!, Task.FromResult(sheet));
                        foreach (var asset in item) _styles[asset.Element] = sheet.Css!;
                    }
                    continue;
                }
                if (result is null)
                {
                    diagnostics.Add(DescribeAssetLoadFailure(sample.Address, sample.KindName, item.Key.Reference!, error));
                    continue;
                }
                if (!result.IsSuccess)
                {
                    diagnostics.Add(new(sample.Address, sample.KindName, HtmlResourceFailureCategory.HttpStatus,
                        $"HTTP {(int)result.Status} {result.Status}."));
                    continue;
                }
                if (result.Bytes.Length > options.MaximumResponseBytes || !CountResourceBytes(result.Bytes.Length, options.MaximumPageResourceBytes))
                {
                    diagnostics.Add(new(sample.Address, sample.KindName, HtmlResourceFailureCategory.Budget,
                        "Page resource byte limit was exceeded."));
                    continue;
                }

                if (!CanOpenPageImage(result))
                {
                    var mediaType = result.ContentType?.Split(';', 2)[0].Trim();
                    diagnostics.Add(new(sample.Address, sample.KindName, HtmlResourceFailureCategory.ContentType,
                        $"Expected image content type, received '{mediaType ?? "none"}'."));
                    continue;
                }
                var decoded = await OpenPageImageAsync(result, token);
                using var image = decoded.Image;
                if (image is not null)
                {
                    RememberImage(sample.Key.Reference!, image.Pixels);
                    var playback = StartImagePlayback(image);
                    foreach (var asset in item)
                        ImageState(asset.Element).Load(result.Bytes, image.Pixels, sample.Key.Reference!, playback);
                }
                else if (decoded.ExceededPixelBudget)
                    diagnostics.Add(new(sample.Address, sample.KindName, HtmlResourceFailureCategory.Budget,
                        "Page image pixel limit was exceeded."));
                else
                    diagnostics.Add(new(sample.Address, sample.KindName, HtmlResourceFailureCategory.Decode,
                        "Image data could not be decoded."));
            }
        }
        token.ThrowIfCancellationRequested();
        if (diagnostics.Count == 0) return;
        _resourceFailures = diagnostics.AsReadOnly();
        var categories = diagnostics.GroupBy(failure => failure.Category).Select(group => $"{group.Key}: {group.Count()}");
        ResourceStatus = $"{diagnostics.Count} page resource(s) unavailable ({string.Join(", ", categories)}).";
    }

    internal HtmlResourceFailure DescribeAssetLoadFailure(Uri? address, string kind, string reference, Exception? error)
    {
        if (error is not null)
        {
            // The trusted transport currently exposes response/redirect budgets as plain HttpRequestException messages.
            var budget = error is HtmlPublicNetworkLimitException or
                HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded } or
                HttpRequestException { Message: "Response body exceeds the configured limit." or "Too many redirects." };
            var message = error.InnerException is { } inner ? $"{error.Message} ({inner.GetBaseException().Message})" : error.Message;
            return new(address, kind, budget ? HtmlResourceFailureCategory.Budget : HtmlResourceFailureCategory.Network, message);
        }
        if (reference.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return new(null, kind, HtmlResourceFailureCategory.Decode, "Embedded image data could not be read.");
        if (RendererContext is not null && reference.Length > 8192)
            return new(address, kind, HtmlResourceFailureCategory.Budget, "Renderer resource address length limit was exceeded.");
        return new(address, kind, HtmlResourceFailureCategory.Network, "Resource request failed.");
    }

    internal bool ReserveImageRequest(int limit)
    {
        if (_pageResourceCount >= limit) return false;
        _pageResourceCount++;
        return true;
    }

    internal void RecordResourceFailure(Uri? address, string kind, HtmlResourceFailureCategory category, string message)
    {
        if (_liveResourceFailures is null)
        {
            _liveResourceFailures = new List<HtmlResourceFailure>(_resourceFailures);
            _resourceFailures = _liveResourceFailures.AsReadOnly();
        }
        if (_liveResourceFailures.Count >= Math.Max(1, Browser?.Options.MaximumPageResources ?? 48) * 2L + 1) return;
        _liveResourceFailures.Add(new(address, kind, category, message));
    }

    private readonly object _resourceByteGate = new();

    internal bool CountResourceBytes(int bytes, int limit)
    {
        // Style transfers are charged when received even if their last consumer was removed.
        lock (_resourceByteGate)
        {
            if (_pageResourceBytes + bytes > limit) return false;
            _pageResourceBytes += bytes;
            return true;
        }
    }

    internal HtmlRendererPixels? DecodePageImage(HtmlResource resource, CancellationToken token)
    {
        using var image = OpenPageImage(resource, token, out _);
        return image?.Pixels;
    }

    private bool CanOpenPageImage(HtmlResource resource)
    {
        if (!resource.IsSuccess) return false;
        if (resource.ContentType.AsSpan().TrimStart().StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return true;
        // Only trusted subresources may recover from a wrong MIME type. A raster signature
        // permits a bounded decode attempt, never SVG parsing or acceptance by extension.
        return _publicScope is null && RendererContext is null && !IsRendererMirror &&
            (resource.ContentType is null || HtmlRaster.HasSignature(resource.Bytes));
    }

    // Decoders and animation playback share one page budget. Never hold a lock during codec work.
    private bool ReserveImagePixels(long pixels, out long remaining)
    {
        lock (_resourceByteGate)
        {
            remaining = MaximumPageImagePixels - _pageImagePixels;
            if (remaining <= 0 || pixels > remaining) return false;
            _pageImagePixels += pixels;
            return true;
        }
    }

    internal Task<(HtmlDecodedImage? Image, bool ExceededPixelBudget)> OpenPageImageAsync(HtmlResource resource, CancellationToken token,
        int maximumPixels = HtmlRaster.MaximumImagePixels) =>
        Task.Run(() =>
        {
            var image = OpenPageImage(resource, token, out var exceeded, maximumPixels);
            return (image, exceeded);
        }, token);

    private HtmlDecodedImage? OpenPageImage(HtmlResource resource, CancellationToken token, out bool exceededPixelBudget,
        int maximumPixels = HtmlRaster.MaximumImagePixels)
    {
        exceededPixelBudget = false;
        if (!CanOpenPageImage(resource)) return null;
        // Charge raster sizes before decoding, even if the rest of the file is invalid.
        var rasterPixels = HtmlRaster.GetPixelCount(resource.Bytes);
        if (rasterPixels > maximumPixels || !ReserveImagePixels(rasterPixels, out var remaining))
        {
            exceededPixelBudget = true;
            return null;
        }
        var image = HtmlImageDecoder.Open(resource.Bytes, token, resource.ContentType, Math.Min(remaining, maximumPixels), out exceededPixelBudget);
        // SVG dimensions are only known after parsing; another decoder may have reserved pixels meanwhile.
        if (rasterPixels == 0 && image is not null && !ReserveImagePixels((long)image.Pixels.Width * image.Pixels.Height, out _))
        {
            image.Dispose();
            exceededPixelBudget = true;
            return null;
        }
        return image;
    }

    internal async Task<HtmlResource?> LoadImageResourceAsync(string? reference, int limit, CancellationToken token, HtmlReferrer referrer)
    {
        token.ThrowIfCancellationRequested();
        if (reference is null) return null;
        if (reference.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return await Task.Run(() => DecodeEmbeddedImage(reference, limit), token).ConfigureAwait(false);
        if (_publicScope is { } scope)
            return await scope.LoadAsync(new Uri(reference), token, HtmlPublicRequestKind.Image).ConfigureAwait(false);
        if (RendererContext is { } renderer)
            return reference.Length <= 8192
                ? await renderer.LoadAsync(new(HtmlPublicRequestKind.Image, reference, "GET", null, null), token).ConfigureAwait(false)
                : null;
        return Browser is { } browser
            ? await browser.Resources.LoadAsync(new Uri(reference), token, referrer: referrer).ConfigureAwait(false)
            : null;
    }

    internal static bool IsImageType(string media) => media is "image/png" or "image/apng" or "image/jpeg" or
        "image/gif" or "image/bmp" or "image/webp" or "image/avif" or "image/svg+xml";

    private static HtmlResource? DecodeEmbeddedImage(string reference, int limit, bool playback = false)
    {
        var comma = reference.IndexOf(',');
        if (comma <= 5) return null;
        var metadata = reference.AsSpan(5, comma - 5);
        var parameterStart = metadata.IndexOf(';');
        var media = (parameterStart < 0 ? metadata : metadata[..parameterStart]).Trim().ToString().ToLowerInvariant();
        if (playback ? !IsMediaType(media) : !IsImageType(media)) return null;

        var payload = reference.AsSpan(comma + 1);
        var fragment = payload.IndexOf('#');
        if (fragment >= 0) payload = payload[..fragment];
        var decoded = metadata.EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
            ? HtmlDataUrl.TryDecodeBase64(payload, limit, out var bytes)
            : HtmlDataUrl.TryDecodePayload(payload, limit, out bytes);
        return decoded ? new HtmlResource(new Uri("about:blank"), HttpStatusCode.OK, bytes, media, new Dictionary<string, string>(), false) : null;
    }

    internal async Task LoadScriptsAsync(HtmlPageOptions options)
    {
        var host = new HtmlScriptHost(this, new HtmlPageOptions
        {
            ScriptEngine = Browser?.ScriptEngine ?? options.ScriptEngine,
            MaximumLoopIterations = options.MaximumLoopIterations,
            MaximumExecutionSteps = options.MaximumExecutionSteps,
            ScriptTimeout = options.ScriptTimeout,
            PageScriptTimeout = options.PageScriptTimeout,
            MaximumTimers = options.MaximumTimers,
            AllowMissingPerformanceMarks = options.AllowMissingPerformanceMarks,
            OnDomContentLoaded = options.OnDomContentLoaded,
            OnConsoleOutput = options.OnConsoleOutput,
            OnOwnerTaskCompleted = options.OnOwnerTaskCompleted,
            CaptureShoneJsDepthDiagnostics = options.CaptureShoneJsDepthDiagnostics,
            OnScriptError = error =>
            {
                Browser?.ReportScriptError(this, error);
                options.OnScriptError?.Invoke(error);
            }
        });
        _scripts = host;
        await host.StartLoading();
    }

    /// <summary>Pumps queued timers, promise jobs, and host callbacks on the page owner thread.</summary>
    public void PumpTasks() => _scripts?.PumpTasks();

    /// <summary>Whether immediately runnable page tasks or task-queue recovery work are waiting. Timers that have not fired are not included.</summary>
    public bool HasPendingTasks => ScriptHost?.HasPendingTasks == true;

    /// <summary>Pumps one stable host frame/task turn. Hosts may call this after presenting a frame.</summary>
    public void PumpFrame() => _scripts?.PumpFrame();

    internal void NotifyHistory(Uri previous, bool traversing)
    {
        if (_renderer is { } renderer && Address is { } address)
            renderer.Send(new(HtmlRendererInputKind.Address, Text: address.AbsoluteUri, Index: traversing ? 1 : 0));
        else _scripts?.NotifyHistory(previous, traversing);
    }

    internal static HtmlPage CreateRendererMirror(HtmlBrowser browser, Uri address) =>
        new(new HtmlParser().ParseDocument(""), browser, address);

    internal void AttachRenderer(HtmlRendererSession renderer) => _renderer = renderer;

    internal void ApplyRendererSnapshot(HtmlRendererSnapshot snapshot, int focusedId)
    {
        var mirror = HtmlRendererProjection.Materialize(snapshot);
        Document = mirror.Document;
        _previousRendererIds = _rendererIds;
        _rendererIds = mirror.Ids;
        _rendererElements = mirror.Ids.ToDictionary(pair => pair.Value, pair => pair.Key);
        _pixels = mirror.Images;
        FocusedElement = FindRendererElement(focusedId);
        _styles.Clear();
        foreach (var (element, css) in mirror.Styles) _styles.Add(element, css);
        _images.Clear();
        MarkDirty();
        try { PublishChanges(); }
        finally { _previousRendererIds = null; }
    }

    internal void SendRendererInput(IElement? node, HtmlRendererInputKind kind, string? text = null, int index = -1)
    {
        if (_renderer is not { } renderer || _rendererIds is not { } ids) return;
        if (node is null) renderer.Send(new(kind, Text: text, Index: index));
        else if (ids.TryGetValue(node, out var id)) renderer.Send(new(kind, id, text, index));
    }

    internal bool DispatchEvent(IElement node, string type, bool bubbles = true, bool cancelable = false, bool trustedUserActivation = false) =>
        _scripts?.DispatchEvent(node, type, bubbles, cancelable, trustedUserActivation) ?? true;

    private IElement? _hoverTarget;

    internal void SetHoverTarget(IElement? target, double x, double y)
    {
        if (_disposed || ReferenceEquals(_hoverTarget, target) || _scripts is not { } scripts) return;
        var previous = _hoverTarget;
        _hoverTarget = target;
        // Snapshot both paths before listeners can detach or move descendants.
        var exited = Path(previous);
        var entered = Path(target);
        var from = exited.Count - 1;
        var to = entered.Count - 1;
        while (from >= 0 && to >= 0 && ReferenceEquals(exited[from], entered[to])) { from--; to--; }
        if (previous is not null) scripts.DispatchMouseBoundary(previous, "mouseout", target, x, y);
        for (var i = 0; i <= from; i++) scripts.DispatchMouseBoundary(exited[i], "mouseleave", target, x, y);
        if (target is not null) scripts.DispatchMouseBoundary(target, "mouseover", previous, x, y);
        for (var i = to; i >= 0; i--) scripts.DispatchMouseBoundary(entered[i], "mouseenter", previous, x, y);

        static List<IElement> Path(IElement? element)
        {
            List<IElement> result = [];
            for (; element is not null; element = element.ParentElement) result.Add(element);
            return result;
        }
    }

    internal void SetFocusedElement(IElement? element)
    {
        if (_disposed || element is not null && !CanInteract(element)) return;
        if (IsRendererMirror) { SendRendererInput(element, HtmlRendererInputKind.Focus); return; }
        if (ReferenceEquals(FocusedElement, element))
            return;
        var previous = FocusedElement;
        FocusedElement = element;
        if (previous is not null)
        {
            if (_editingValues.ContainsKey(previous)) CommitElementValue(previous);
            if (FocusedElement != element) return;
            DispatchEvent(previous, "blur", bubbles: false);
            DispatchEvent(previous, "focusout");
        }
        if (element is not null)
        {
            DispatchEvent(element, "focus", bubbles: false);
            DispatchEvent(element, "focusin");
        }
        MarkDirty();
        PublishChanges();
    }

    internal void Click(IElement target) => _ = Browser is { } browser
        ? browser.RunAsync(() => ActivateCore(target, trustedUserActivation: false))
        : ActivateCore(target, trustedUserActivation: false);

    internal Task ActivateAsync(IElement target) => Browser is { } browser
        ? browser.RunAsync(() => ActivateCore(target, trustedUserActivation: true))
        : ActivateCore(target, trustedUserActivation: true);

    private Task ActivateCore(IElement target, bool trustedUserActivation)
    {
        if (_disposed || target.Owner != Document || !target.IsConnected())
            return Task.CompletedTask;
        if (IsRendererMirror)
        {
            SendRendererInput(target, HtmlRendererInputKind.Click);
            return Task.CompletedTask;
        }
        IElement? control = target;
        while (control is not null && !IsDisclosureSummary(control) &&
            !control.Matches("a[href], button, input, label, select, textarea"))
            control = control.ParentElement;
        if (control is { LocalName: "button" or "input" } && HtmlForms.IsDisabled(control))
            return Task.CompletedTask;

        IHtmlInputElement? checkable = null;
        IHtmlInputElement? previousRadio = null;
        var wasChecked = false;
        if (control is IHtmlInputElement input && input.Type.ToLowerInvariant() is "checkbox" or "radio")
        {
            checkable = input;
            wasChecked = input.IsChecked;
            if (input.Type.Equals("radio", StringComparison.OrdinalIgnoreCase))
            {
                previousRadio = HtmlForms.RadioGroup(input).OfType<IHtmlInputElement>()
                    .FirstOrDefault(other => other != input && other.IsChecked);
                if (previousRadio is not null)
                    previousRadio.IsChecked = false;
                input.IsChecked = true;
            }
            else
                input.IsChecked = !wasChecked;
        }

        if (!DispatchEvent(target, "click", cancelable: true, trustedUserActivation: trustedUserActivation))
        {
            if (checkable is not null)
                checkable.IsChecked = wasChecked;
            if (previousRadio is not null)
                previousRadio.IsChecked = true;
            if (checkable is not null)
            {
                MarkDirty();
                PublishChanges();
            }
            return Task.CompletedTask;
        }
        if (checkable is not null)
        {
            if (checkable.IsChecked != wasChecked)
                FormControlChanged(checkable);
            return Task.CompletedTask;
        }
        if (control is not null && IsDisclosureSummary(control) && control.ParentElement is { } details && Document.Contains(details))
        {
            if (details.HasAttribute("open")) details.RemoveAttribute("open");
            else details.SetAttribute("open", "");
            MarkDirty();
            PublishChanges();
            return Task.CompletedTask;
        }
        if (control?.LocalName == "label" && !_executingDefault)
        {
            var associated = control.GetAttribute("for") is { } id ? Document.GetElementById(id) :
                control.QuerySelector("input:not([type=hidden]), button, select, textarea");
            if (associated?.LocalName is "button" or "input" or "select" or "textarea" && !HtmlForms.IsDisabled(associated))
            {
                SetFocusedElement(associated);
                _executingDefault = true;
                try { return ActivateCore(associated, trustedUserActivation); }
                finally { _executingDefault = false; }
            }
        }
        if (control is not null && HtmlForms.FormOwner(control) is { } form)
        {
            if (HtmlForms.IsSubmitter(control))
                return SubmitFormAsync(form, control);
            if (control.GetAttribute("type")?.ToLowerInvariant() == "reset" && control.LocalName is "button" or "input")
                ResetForm(form);
        }
        if (control?.LocalName == "a" && ResolveAddress(control.GetAttribute("href")!) is { } address)
        {
            if (RendererContext is { } renderer) renderer.Navigate(new(address.AbsoluteUri, "GET"));
            else if (Browser is { } browser)
            {
                var windowTarget = control.GetAttribute("target") ?? Document.QuerySelector("base[target]")?.GetAttribute("target") ?? "";
                if (!IsCurrentWindowTarget(windowTarget) && browser.Options.OpenWindow is { } openWindow)
                {
                    if (trustedUserActivation) openWindow(new(address, windowTarget, ""));
                }
                else return browser.NavigateAsync(address);
            }
        }
        return Task.CompletedTask;
    }

    internal static IElement? FirstSummary(IElement element)
    {
        if (element is IHtmlDetailsElement)
            foreach (var child in element.Children)
                if (child.LocalName == "summary" && child.NamespaceUri == NamespaceNames.HtmlUri)
                    return child;
        return null;
    }

    internal static bool IsDisclosureSummary(IElement element) => element.LocalName == "summary" &&
        element.ParentElement is { } parent && ReferenceEquals(FirstSummary(parent), element);

    internal static bool IsTextControl(IElement element) => element is IHtmlTextAreaElement || element is IHtmlInputElement input &&
        input.Type.ToLowerInvariant() is "text" or "search" or "password" or "email" or "url" or "tel" or "number";

    private static string ControlValue(IElement element) => element switch
    {
        IHtmlInputElement input => input.Value,
        IHtmlTextAreaElement area => area.Value,
        _ => ""
    };

    internal void FormControlChanged(IElement control)
    {
        DispatchEvent(control, "input");
        DispatchEvent(control, "change");
        MarkDirty();
        PublishChanges();
    }

    internal Task SubmitFormAsync(IElement form, IElement? submitter = null, bool dispatch = true)
    {
        if (IsRendererMirror)
        {
            SendRendererInput(form, HtmlRendererInputKind.Submit);
            return Task.CompletedTask;
        }
        if (dispatch && !form.HasAttribute("novalidate") && submitter?.HasAttribute("formnovalidate") != true &&
            _scripts?.ValidateForm(form, report: true) == false)
            return Task.CompletedTask;
        if (dispatch && !DispatchEvent(form, "submit", cancelable: true) || Browser is null && RendererContext is null ||
            HtmlForms.CreateRequest(this, form, submitter) is not { } request)
            return Task.CompletedTask;
        if (RendererContext is { } renderer)
        {
            renderer.Navigate(new(request.Address.AbsoluteUri, request.Method.Method, request.Body, request.EncodedQuery));
            return Task.CompletedTask;
        }
        return Browser!.SubmitAsync(request);
    }

    internal void ResetForm(IElement form)
    {
        if (form is IHtmlFormElement htmlForm && DispatchEvent(form, "reset", cancelable: true))
        {
            foreach (var control in HtmlForms.Controls(form)) _editingValues.Remove(control);
            htmlForm.Reset();
            ScriptHost?.ResetCustomControls(form);
            MarkDirty();
            PublishChanges();
        }
    }

    // A JS callback can mutate and read styles multiple times before Version is published.
    internal long StyleRevision { get; private set; }
    // Unlike live CSSOM objects, the layout host must not invalidate itself when publishing a pass.
    internal long LayoutRevision { get; private set; }
    internal bool LastPublishedChangeWasCanvasOnly { get; private set; }
    private bool _canvasOnlyDirty;

    internal void MarkDetachedStyleDirty() => StyleRevision++;

    internal void MarkDirty()
    {
        _canvasOnlyDirty = false;
        _scriptStyles.Clear();
        LayoutRevision++;
        LayoutBoxes = null;
        UsedLayout = null;
        StyleRevision++;
        _dirty = true;
        _styleSourcesDirty = true;
    }

    // Canvas pixels do not change DOM structure, styles, or geometry. Publish a page
    // change so hosts repaint, while keeping the expensive style and layout caches valid.
    internal void MarkCanvasDirty()
    {
        if (!_dirty) _canvasOnlyDirty = true;
        _dirty = true;
    }

    internal void PublishChanges()
    {
        if (!_dirty || _disposed)
            return;
        if (FocusedElement is { } focused && !CanInteract(focused))
        {
            _editingValues.Remove(focused);
            FocusedElement = null;
        }
        if (!_canvasOnlyDirty && _mediaDirty) SyncMedia();
        if (!_canvasOnlyDirty) DetachRemovedImageConsumers();
        _dirty = false;
        LastPublishedChangeWasCanvasOnly = _canvasOnlyDirty;
        _canvasOnlyDirty = false;
        Version++;
        Changed?.Invoke();
        LastPublishedChangeWasCanvasOnly = false;
    }

    // Cancellation can come from another thread while the owner is inside JavaScript.
    // Engine disposal and document cleanup must still run on the owner.
    internal void CancelLifetime()
    {
        try { _lifetime.Cancel(); }
        catch (ObjectDisposedException) when (Lifetime.IsCancellationRequested) { }
    }

    internal void Stop()
    {
        CancelLifetime();
        _renderer?.Dispose();
        _renderer = null;
        StopMedia();
        _scripts?.Dispose();
        _scripts = null;
        ClearDrawingCache();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
        _lifetime.Dispose();
    }
}
