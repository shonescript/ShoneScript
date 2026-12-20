using AwAUI.UI;

namespace ShoneHtml.AwAUI;

/// <summary>AwAUI browser viewport that owns the page projection and paint-only viewport overrides.</summary>
public sealed class HtmlBrowserView : Component
{
    private HtmlPage _page;
    private HtmlPage? _ownedPage;
    private HtmlDocumentComponent? _document;
    private HtmlAwAUILayoutSurface? _layoutSurface;
    private bool _useLayoutSurface;
    private bool _disposed;
    private readonly string? _inlineHtml;
    private JsEngineEnum? _inlineEngine;
    private readonly Action<HtmlScriptError>? _report;

    /// <summary>Creates an owned, trusted inline page using the shared drawing surface.</summary>
    public HtmlBrowserView(string html, JsEngineEnum engine = JsEngineEnum.Jaunt, Action<HtmlScriptError>? onScriptError = null)
    {
        _inlineHtml = html ?? throw new ArgumentNullException(nameof(html));
        _report = onScriptError;
        _useLayoutSurface = true;
        _inlineEngine = engine;
        _page = _ownedPage = ParseInline(engine);
        HtmlCssBridge.EnsureRegistered();
    }

    public HtmlBrowserView(HtmlPage page)
    {
        _page = page ?? throw new ArgumentNullException(nameof(page));
        HtmlCssBridge.EnsureRegistered();
    }

    public HtmlBrowserView(HtmlBrowser browser) : this(browser, null)
    {
    }

    public HtmlBrowserView(HtmlBrowser browser, HtmlPage? startPage)
    {
        Browser = browser ?? throw new ArgumentNullException(nameof(browser));
        _page = browser.Page ?? startPage ?? (_ownedPage = HtmlPage.Parse(""));
        HtmlCssBridge.EnsureRegistered();
    }

    public JsEngineEnum? ScriptEngine => Browser?.ScriptEngine ?? _inlineEngine;
    public HtmlBrowser? Browser { get; }
    /// <summary>Allow one level of same-origin frames in the trusted layout surface.</summary>
    public bool EnableSameOriginFrames { get; init; }
    public HtmlPage Page => Browser?.Page ?? _page;
    public Ref<Element> ViewportRef { get; } = new();
    public HtmlDocumentComponent? DocumentComponent => _document;
    public HtmlAwAUILayoutSurface? LayoutSurface => _layoutSurface;

    /// <summary>Opt-in feature flag for the shared layout + DrawingSurface path.</summary>
    public bool UseLayoutSurface
    {
        get => _useLayoutSurface;
        set
        {
            if (_useLayoutSurface == value) return;
            _useLayoutSurface = value;
            if (_disposed) return;
            if (value) _layoutSurface?.MediaOverlayHost.AttachIfAvailable();
            else _layoutSurface?.MediaOverlayHost.Release();
            Invalidate();
        }
    }

    /// <summary>Replays inline HTML immediately or starts a browser replay. Use <see cref="SwitchScriptEngineAsync"/> to await it.</summary>
    public void SwitchScriptEngine(JsEngineEnum engine) => _ = SwitchScriptEngineAsync(engine);

    /// <summary>Replays owned HTML or delegates to the bound browser. Externally supplied pages are left untouched.</summary>
    public Task SwitchScriptEngineAsync(JsEngineEnum engine)
    {
        if (_disposed) return Task.CompletedTask;
        if (Browser is not null) return Browser.SwitchScriptEngineAsync(engine);
        if (_inlineHtml is null || _inlineEngine == engine) return Task.CompletedTask;

        var previous = _ownedPage;
        _page = _ownedPage = ParseInline(engine);
        _inlineEngine = engine;
        previous?.Dispose();
        Invalidate();
        return Task.CompletedTask;
    }

    private HtmlPage ParseInline(JsEngineEnum engine) =>
        HtmlPage.Parse(_inlineHtml!, new() { ScriptEngine = engine, OnScriptError = _report });

    protected override Node Build()
    {
        if (Browser is { Page: { } current } && !ReferenceEquals(current, _page))
        {
            _page = current;
            _ownedPage?.Dispose();
            _ownedPage = null;
        }
        // A component instance can be remounted after switching back from the native WebView.
        if (_ownedPage is { Lifetime.IsCancellationRequested: true })
            _page = _ownedPage = _inlineEngine is { } engine ? ParseInline(engine) : HtmlPage.Parse("");
        if (UseLayoutSurface)
        {
            if (_layoutSurface is null || !ReferenceEquals(_layoutSurface.Page, _page))
                _layoutSurface = NewSurface(_page);
            _document = null;
            return new Div
            {
                Key = "shone-html-viewport",
                Class = "shone-html-viewport",
                Style = "flex:1; width:100%; height:100%; min-width:0; min-height:0; overflow:auto;",
                Ref = ViewportRef,
                OnScroll = _ => _layoutSurface?.UpdateViewportScroll(),
                Children = new NodeList
                {
                    new Div
                    {
                        Key = "shone-html-document",
                        Class = "shone-html-document",
                        Children = [_layoutSurface]
                    }
                }
            };
        }

        if (_document is null || !ReferenceEquals(_document.Page, _page))
            _document = new HtmlDocumentComponent(_page);
        _layoutSurface = null;
        return new Div
        {
            Key = "shone-html-viewport",
            Class = "shone-html-viewport",
            Ref = ViewportRef,
            Children = new NodeList
            {
                new Div
                {
                    Key = "shone-html-document",
                    Class = "shone-html-document",
                    Children = [_document]
                }
            }
        };
    }

    protected override void OnMount()
    {
        _disposed = false;
        if (Browser is not { } browser) return;
        browser.Changed += OnBrowserChanged;
        if (browser.Page is { } current && !ReferenceEquals(current, _page)) Invalidate();
    }

    protected override void OnUnmount()
    {
        if (_disposed) return;
        _disposed = true;
        if (Browser is not null) Browser.Changed -= OnBrowserChanged;
        ViewportRef.Current?.ClearStyleOverrides();
        _layoutSurface?.MediaOverlayHost.Release();
        _ownedPage?.Dispose();
        _document = null;
        _layoutSurface = null;
    }

    /// <summary>Updates scrolling without changing component state or rebuilding the virtual tree.</summary>
    public void SetScrollOffset(float x, float y)
    {
        if (UseLayoutSurface && _layoutSurface is { } surface)
        {
            surface.SetScrollOffset(x, y);
            return;
        }
        if (ViewportRef.Current is not { } element) return;
        element.SetStyleOverrides([
            new("--shone-html-scroll-x", $"{x.ToString(System.Globalization.CultureInfo.InvariantCulture)}px"),
            new("--shone-html-scroll-y", $"{y.ToString(System.Globalization.CultureInfo.InvariantCulture)}px")
        ]);
    }

    /// <summary>Applies a FLIP transform to the viewport element; callers clear it after the transition settles.</summary>
    public void SetFlipTransform(float x, float y, float opacity = 1)
    {
        if (ViewportRef.Current is not { } element) return;
        element.SetStyleOverrides([
            new("transform", $"translate({x.ToString(System.Globalization.CultureInfo.InvariantCulture)}px, {y.ToString(System.Globalization.CultureInfo.InvariantCulture)}px)"),
            new("opacity", opacity.ToString(System.Globalization.CultureInfo.InvariantCulture))
        ]);
    }

    public void ClearAnimationOverrides() => ViewportRef.Current?.ClearStyleOverrides();

    public AngleSharp.Dom.IElement? HitTest(float x, float y) => _layoutSurface?.HitTest(x, y);

    public Task ClickAt(float x, float y) => _layoutSurface?.ClickAt(x, y) ?? Task.CompletedTask;

    /// <summary>Sets the focused element through the page's native input interaction path.</summary>
    public void FocusElement(AngleSharp.Dom.IElement? element) => Page.FocusElement(element);

    /// <summary>Applies a native input or textarea edit and dispatches its input event.</summary>
    public void SetElementValue(AngleSharp.Dom.IElement element, string value)
    {
        Page.FocusElement(element);
        Page.SetElementValue(element, value);
    }

    /// <summary>Commits an edited input or textarea and dispatches change once.</summary>
    public void CommitElementValue(AngleSharp.Dom.IElement element) => Page.CommitElementValue(element);

    /// <summary>Dispatches keyboard input to the focused page element.</summary>
    public bool DispatchKeyboardEvent(string type, string key, bool shiftKey = false, bool ctrlKey = false,
        bool altKey = false, bool metaKey = false, bool isComposing = false) =>
        Page.DispatchKeyboardEvent(type, key, shiftKey, ctrlKey, altKey, metaKey, isComposing);

    private HtmlAwAUILayoutSurface NewSurface(HtmlPage page) => new(page)
    {
        EnableSameOriginFrames = EnableSameOriginFrames,
        ViewportController = () => ViewportRef.Current?.ScrollController
    };

    private void OnBrowserChanged()
    {
        if (_disposed) return;
        // Navigation publishes the new page before running its inline scripts. Install
        // the lazy layout provider and media bridge before scripts run, not on first paint.
        if (UseLayoutSurface && Browser?.Page is { } page && !ReferenceEquals(_layoutSurface?.Page, page))
        {
            var previous = _layoutSurface;
            _layoutSurface = NewSurface(page);
            if (previous is not null) _layoutSurface.UseMeasurementContext(previous);
            _layoutSurface.MediaOverlayHost.AttachIfAvailable();
        }
        Invalidate();
    }
}
