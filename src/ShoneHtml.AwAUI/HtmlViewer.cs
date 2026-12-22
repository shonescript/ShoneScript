using AwAUI;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI;

namespace ShoneHtml.AwAUI;

/// <summary>Displays trusted HTML in a lightweight viewport. Scripts run in process, using Jaunt by default.</summary>
public class HtmlViewer : Component
{
    private readonly AwAUIContext _browserContext = new();
    private readonly string? _startUrl;
    private SynchronizationContext? _previousSynchronizationContext;
    private Timer? _framePump;
    private IReducedMotionPreference? _reducedMotionPreference;

    public HtmlViewer() : this(null) { }

    public HtmlViewer(string? startUrl, JsEngineEnum engine = JsEngineEnum.Jaunt)
        : this(engine, allowTrustedCrossOriginRequests: false, handleWindowOpen: false)
    {
        _startUrl = startUrl;
    }

    protected HtmlViewer(JsEngineEnum engine, bool allowTrustedCrossOriginRequests, bool handleWindowOpen)
    {
        Browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            AllowTrustedCrossOriginRequests = allowTrustedCrossOriginRequests,
            ScriptOptions = new HtmlPageOptions { ScriptEngine = engine },
            OpenWindow = handleWindowOpen ? QueueOpenWindow : null,
            GetLayoutMetrics = GetViewportMetrics
        }, _browserContext);
        View = new HtmlBrowserView(Browser)
        {
            UseLayoutSurface = true,
            EnableSameOriginFrames = true
        };
    }

    /// <summary>Use after mounting to navigate or load application-supplied HTML.</summary>
    public HtmlBrowser Browser { get; }
    public HtmlBrowserView View { get; }
    public HtmlPage Page => View.Page;

    protected override Node Build() => View;

    private HtmlLayoutMetrics GetViewportMetrics() =>
        View.ViewportRef.Current?.GetBoundingClientRect() is { Width: > 0, Height: > 0 } bounds
            ? new(bounds.Width, bounds.Height) : default;

    // Let the current DOM event finish before a host creates another window.
    private void QueueOpenWindow(HtmlWindowOpenRequest request) => _browserContext.Post(_ =>
    {
        if (IsMounted) OnOpenWindow(request);
    }, null);

    protected virtual void OnOpenWindow(HtmlWindowOpenRequest request) { }

    protected Task NavigateLightweightAsync(string address) =>
        address == "about:blank" ? Browser.LoadHtmlAsync("") : Browser.NavigateAsync(address);

    protected override void OnMount()
    {
        // Disposal also uses this context, even when the viewport starts inactive.
        _browserContext.Attach();
        // Publish the preference before navigation can run any inline matchMedia queries.
        _reducedMotionPreference = Root?.Host?.Window.GetFeature<IReducedMotionPreference>();
        if (_reducedMotionPreference is { } preference)
        {
            preference.PrefersReducedMotionChanged += OnReducedMotionChanged;
            Browser.PrefersReducedMotion = preference.PrefersReducedMotion;
        }
        else if (Root?.Pipeline is RenderPipeline pipeline)
            Browser.PrefersReducedMotion = pipeline.StyleEngine.Environment.Media.PrefersReducedMotion;
        OnViewerReady();
    }

    protected virtual void OnViewerReady()
    {
        ActivateViewer();
        if (!string.IsNullOrWhiteSpace(_startUrl)) _ = NavigateLightweightAsync(_startUrl.Trim());
    }

    private void OnReducedMotionChanged(bool value) => _browserContext.Post(_ =>
    {
        if (IsMounted) Browser.PrefersReducedMotion = value;
    }, null);

    protected void ActivateViewer()
    {
        if (_framePump is not null) return;
        _previousSynchronizationContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_browserContext);
        _framePump = new Timer(_ =>
        {
            try
            {
                _browserContext.Post(_ =>
                {
                    if (_framePump is not null) Page.PumpTasks();
                }, null);
            }
            catch (ObjectDisposedException) { }
        }, null, 16, 16);
    }

    protected void DeactivateViewer()
    {
        if (_framePump is null) return;
        _framePump.Dispose();
        _framePump = null;
        if (ReferenceEquals(SynchronizationContext.Current, _browserContext))
            SynchronizationContext.SetSynchronizationContext(_previousSynchronizationContext);
    }

    protected override void OnUnmount()
    {
        if (_reducedMotionPreference is { } preference)
            preference.PrefersReducedMotionChanged -= OnReducedMotionChanged;
        _reducedMotionPreference = null;
        DeactivateViewer();
        Browser.Dispose();
    }

    private sealed class AwAUIContext : SynchronizationContext
    {
        private IDispatcher? _dispatcher;

        internal void Attach() => _dispatcher = Reactive.CurrentThreadDispatcher ??
            throw new InvalidOperationException("AwAUI UI dispatcher is not available.");

        public override void Post(SendOrPostCallback callback, object? state)
        {
            var dispatcher = _dispatcher ?? throw new InvalidOperationException("AwAUI UI dispatcher is not attached.");
            dispatcher.Post(() => Invoke(callback, state));
        }

        public override void Send(SendOrPostCallback callback, object? state)
        {
            var dispatcher = _dispatcher ?? throw new InvalidOperationException("AwAUI UI dispatcher is not attached.");
            if (dispatcher.CheckAccess())
            {
                Invoke(callback, state);
                return;
            }

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            dispatcher.Post(() =>
            {
                try
                {
                    Invoke(callback, state);
                    completion.SetResult();
                }
                catch (Exception error)
                {
                    completion.SetException(error);
                }
            });
            completion.Task.GetAwaiter().GetResult();
        }

        private void Invoke(SendOrPostCallback callback, object? state)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try { callback(state); }
            finally { SetSynchronizationContext(previous); }
        }
    }
}
