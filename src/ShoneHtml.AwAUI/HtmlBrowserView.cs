using AwAUI.UI;

namespace ShoneHtml.AwAUI;

/// <summary>AwAUI browser viewport that owns the page projection and paint-only viewport overrides.</summary>
public sealed class HtmlBrowserView : Component
{
    private HtmlPage? _page;
    private HtmlPage? _ownedPlaceholder;
    private HtmlDocumentComponent? _document;
    private bool _disposed;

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
        _page = browser.Page ?? startPage ?? (_ownedPlaceholder = HtmlPage.Parse(""));
        HtmlCssBridge.EnsureRegistered();
    }

    public HtmlBrowser? Browser { get; }
    public HtmlPage Page => _page!;
    public Ref<Element> ViewportRef { get; } = new();
    public HtmlDocumentComponent? DocumentComponent => _document;

    protected override Node Build()
    {
        if (Browser is { Page: { } current } && !ReferenceEquals(current, _page))
        {
            _page = current;
            _ownedPlaceholder?.Dispose();
            _ownedPlaceholder = null;
        }
        if (_document is null || !ReferenceEquals(_document.Page, _page))
            _document = new HtmlDocumentComponent(_page!);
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
        _ownedPlaceholder?.Dispose();
        _ownedPlaceholder = null;
        _document = null;
    }

    /// <summary>Updates scrolling without changing component state or rebuilding the virtual tree.</summary>
    public void SetScrollOffset(float x, float y)
    {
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

    private void OnBrowserChanged()
    {
        if (!_disposed) Invalidate();
    }
}
