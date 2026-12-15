using AwAUI.UI;

namespace ShoneHtml.AwAUI;

/// <summary>AwAUI browser viewport that owns the page projection and paint-only viewport overrides.</summary>
public sealed class HtmlBrowserView : Component
{
    private HtmlPage? _page;
    private HtmlPage? _ownedPage;
    private HtmlDocumentComponent? _document;
    private HtmlAwAUILayoutSurface? _layoutSurface;
    private bool _useLayoutSurface;
    private bool _disposed;
    private readonly string? _inlineHtml;
    private readonly Action<HtmlScriptError>? _report;

    /// <summary>Creates an owned, trusted inline page using the shared drawing surface.</summary>
    public HtmlBrowserView(string html, JsEngineEnum engine = JsEngineEnum.ShoneJs, Action<HtmlScriptError>? onScriptError = null)
    {
        HtmlCssBridge.EnsureRegistered();
        _inlineHtml = html ?? throw new ArgumentNullException(nameof(html));
        _report = onScriptError;
        _useLayoutSurface = true;
        SwitchScriptEngine(engine);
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

    public JsEngineEnum? ScriptEngine { get; private set; }
    public HtmlBrowser? Browser { get; }
    public HtmlPage Page => _page!;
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
            if (!_disposed) Invalidate();
        }
    }

    /// <summary>Replays the original HTML in a new context. Does not take ownership of externally supplied pages.</summary>
    public void SwitchScriptEngine(JsEngineEnum engine)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_inlineHtml is null) throw new InvalidOperationException("Only inline views can switch engines.");
        if (ScriptEngine == engine) return;
        var next = HtmlPage.Parse(_inlineHtml, new() { ScriptEngine = engine, OnScriptError = _report });
        var previous = _ownedPage;
        _page = _ownedPage = next;
        ScriptEngine = engine;
        _layoutSurface = null;
        _document = null;
        previous?.Dispose();
        if (previous is not null) Invalidate();
    }

    protected override Node Build()
    {
        if (Browser is { Page: { } current } && !ReferenceEquals(current, _page))
        {
            _page = current;
            _ownedPage?.Dispose();
            _ownedPage = null;
        }
        if (UseLayoutSurface)
        {
            if (_layoutSurface is null || !ReferenceEquals(_layoutSurface.Page, _page))
                _layoutSurface = new HtmlAwAUILayoutSurface(_page!);
            _document = null;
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
                        Children = [_layoutSurface]
                    }
                }
            };
        }

        if (_document is null || !ReferenceEquals(_document.Page, _page))
            _document = new HtmlDocumentComponent(_page!);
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
        _ownedPage?.Dispose();
        _ownedPage = null;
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

    private void OnBrowserChanged()
    {
        if (!_disposed) Invalidate();
    }
}
