using AngleSharp.Dom;
using AwAUI.UI;
using UiRect = AwAUI.Rect;

namespace ShoneHtml.AwAUI;

public sealed partial class HtmlAwAUILayoutSurface
{
    // One level only. A child gets a separate JS realm, not access to its parent's objects.
    private readonly Dictionary<IElement, ChildFrame> _children = new(ReferenceEqualityComparer.Instance);
    internal bool EnableSameOriginFrames { get; init; }

    private Uri? FrameAddress(IElement element)
    {
        if (!EnableSameOriginFrames || _page.Browser?.Options is not
            { ScriptMode: HtmlBrowserScriptMode.TrustedInProcess, ScriptOptions.EnableScripts: true } ||
            !_page.Document.Contains(element) || element.HasAttribute("sandbox") || element.HasAttribute("srcdoc") ||
            _page.Address is not { } origin || element.GetAttribute("src") is not { Length: > 0 } src ||
            _page.ResolveAddress(src) is not { } address || !HtmlResources.SameOrigin(origin, address)) return null;
        return address;
    }

    private void PaintChild(DrawingSurfacePaintContext context, IElement element, UiRect bounds)
    {
        if (bounds.IsEmpty || FrameAddress(element) is not { } address) return;
        if (!_children.TryGetValue(element, out var child))
        {
            if (_children.Count >= 4) return;
            child = new ChildFrame(this, address, bounds);
            _children.Add(element, child);
            child.Start();
        }
        child.Bounds = bounds;
        if (child.Surface is not { } surface) return;
        context.DrawingContext.ClipRect(bounds);
        context.DrawingContext.Translate(bounds.X, bounds.Y);
        surface.PaintDocument(context, bounds.Width, bounds.Height);
    }

    private sealed class ChildFrame : IDisposable
    {
        private readonly HtmlAwAUILayoutSurface _owner;
        private readonly HtmlBrowser _browser;
        public Uri Address { get; }
        public UiRect Bounds { get; set; }
        public HtmlAwAUILayoutSurface? Surface { get; private set; }

        public ChildFrame(HtmlAwAUILayoutSurface owner, Uri address, UiRect bounds)
        {
            _owner = owner;
            Address = address;
            Bounds = bounds;
            var parent = owner.Page.Browser!;
            _browser = new HtmlBrowser(new HtmlBrowserOptions
            {
                ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
                UserAgent = parent.Options.UserAgent,
                MaximumResponseBytes = parent.Options.MaximumResponseBytes,
                MaximumPageResourceBytes = parent.Options.MaximumPageResourceBytes,
                MaximumPageResources = parent.Options.MaximumPageResources,
                MaximumPageImagePixels = parent.Options.MaximumPageImagePixels,
                MaximumDocumentNodes = parent.Options.MaximumDocumentNodes,
                MaximumDocumentDepth = parent.Options.MaximumDocumentDepth,
                MaximumHistoryEntries = parent.Options.MaximumHistoryEntries,
                RequestTimeout = parent.Options.RequestTimeout,
                ScriptOptions = new HtmlPageOptions
                {
                    ScriptEngine = parent.ScriptEngine,
                    PrefersReducedMotion = owner.Page.PrefersReducedMotion,
                    MaximumLoopIterations = parent.Options.ScriptOptions.MaximumLoopIterations,
                    MaximumExecutionSteps = parent.Options.ScriptOptions.MaximumExecutionSteps,
                    ScriptTimeout = parent.Options.ScriptOptions.ScriptTimeout,
                    PageScriptTimeout = parent.Options.ScriptOptions.PageScriptTimeout,
                    MaximumTimers = parent.Options.ScriptOptions.MaximumTimers,
                    AllowMissingPerformanceMarks = parent.Options.ScriptOptions.AllowMissingPerformanceMarks,
                    CaptureShoneJsDepthDiagnostics = parent.Options.ScriptOptions.CaptureShoneJsDepthDiagnostics,
                    OnOwnerTaskCompleted = parent.Options.ScriptOptions.OnOwnerTaskCompleted,
                    OnConsoleOutput = parent.Options.ScriptOptions.OnConsoleOutput,
                    OnScriptError = parent.Options.ScriptOptions.OnScriptError
                },
                GetLayoutMetrics = () => new(Bounds.Width, Bounds.Height),
                GetDisplayMetrics = parent.Options.GetDisplayMetrics,
                MaximumRedirects = 0
            }, parent.Context);
            _browser.Changed += OnNavigation;
        }

        public void Start() => _ = _browser.NavigateAsync(Address.AbsoluteUri);

        public void UpdateMotionPreference(bool value) => _browser.PrefersReducedMotion = value;

        private void OnNavigation()
        {
            if (_browser.Page is not { } page || ReferenceEquals(Surface?.Page, page)) return;
            Detach();
            Surface = new HtmlAwAUILayoutSurface(page);
            page.Changed += Repaint;
            Repaint();
        }

        private void Repaint()
        {
            Surface?.InvalidateLayout();
            if (_owner.SurfaceRef.Current is DrawingSurfaceElement surface) surface.InvalidatePaint();
        }

        private void Detach()
        {
            if (Surface is null) return;
            Surface.Page.Changed -= Repaint;
            Surface.OnUnmount();
            Surface = null;
        }

        public void Dispose()
        {
            _browser.Changed -= OnNavigation;
            Detach();
            _browser.Dispose();
        }
    }
}
