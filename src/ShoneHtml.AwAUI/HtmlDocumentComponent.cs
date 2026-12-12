using System.Runtime.CompilerServices;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AwAUI.Css;
using AwAUI.Css.Cascade;
using AwAUI.UI;
using UiImage = AwAUI.UI.Image;
using UiInput = AwAUI.UI.Input;
using UiButton = AwAUI.UI.Button;
using UiTextArea = global::AwAUI.UI.TextArea;
using UiNode = AwAUI.UI.Node;

namespace ShoneHtml.AwAUI;

/// <summary>Projects a live <see cref="HtmlPage"/> into AwAUI intrinsic nodes.</summary>
public sealed class HtmlDocumentComponent : Component
{
    private readonly HtmlPage _page;
    private readonly ConditionalWeakTable<IElement, object> _elementKeys = new();
    private CascadeStyleSheet? _pageStyleSheet;
    private string? _pageCssText;
    private long _structureFingerprint;
    private bool _disposed;

    public HtmlDocumentComponent(HtmlPage page)
    {
        _page = page ?? throw new ArgumentNullException(nameof(page));
        Key = page;
        HtmlCssBridge.EnsureRegistered();
    }

    public HtmlPage Page => _page;
    public int BuildCount { get; private set; }
    public bool IsAnimating { get; internal set; }

    protected override string? GlobalStyleSheet => BrowserStyles.Css;

    protected override UiNode Build()
    {
        BuildCount++;
        _structureFingerprint = ComputeStructureFingerprint();
        var root = _page.Document.DocumentElement;
        return root is null ? new Div { Class = "shone-html-empty" } : ProjectElement(root);
    }

    protected override void OnMount()
    {
        _page.Changed += OnPageChanged;
        UpdatePageStyleSheet();
    }

    protected override void OnUnmount()
    {
        if (_disposed) return;
        _disposed = true;
        _page.Changed -= OnPageChanged;
        if (Root?.Pipeline is RenderPipeline pipeline && _pageStyleSheet is { } sheet)
            pipeline.RemoveStyleSheet(sheet);
        _pageStyleSheet = null;
        _pageCssText = null;
    }

    private void OnPageChanged()
    {
        if (_disposed) return;
        UpdatePageStyleSheet();
        if (IsAnimating) return;
        if (ComputeStructureFingerprint() != _structureFingerprint) Invalidate();
    }

    private void UpdatePageStyleSheet()
    {
        if (Root?.Pipeline is not RenderPipeline pipeline) return;
        var css = HtmlCssBridge.BuildPageCssText(_page);
        if (string.Equals(css, _pageCssText, StringComparison.Ordinal)) return;

        var replacement = StyleSheet.Parse(css, "shone-html.css");
        if (_pageStyleSheet is { } existing)
            _pageStyleSheet = pipeline.ReplaceStyleSheet(existing, replacement);
        else
            _pageStyleSheet = pipeline.AddStyleSheet(replacement, CascadeOrigin.Author);
        _pageCssText = css;
    }

    private long ComputeStructureFingerprint()
    {
        var hash = new HashCode();
        hash.Add(_page.Title, StringComparer.Ordinal);
        foreach (var node in _page.Document.All)
        {
            hash.Add(node.LocalName, StringComparer.Ordinal);
            hash.Add(node.TextContent, StringComparer.Ordinal);
            foreach (var attribute in node.Attributes)
            {
                hash.Add(attribute.Name, StringComparer.Ordinal);
                hash.Add(attribute.Value, StringComparer.Ordinal);
            }
        }
        return hash.ToHashCode();
    }

    private UiNode ProjectNode(INode node) => node switch
    {
        // Bare HTML text must remain an anonymous text node. AwAUI.UI.Text is a
        // block-level text element, so wrapping every DOM text node in it splits
        // inline runs and makes menu labels appear on their own layout rows.
        IText text => new TextNode(text.Data),
        IElement element when IsNonRenderedElement(element) => new Fragment(),
        IElement element => ProjectElement(element),
        _ => new Fragment()
    };

    private static bool IsNonRenderedElement(IElement element) => element.LocalName is
        "base" or "head" or "link" or "meta" or "script" or "style" or "template" or "title";

    private UiNode ProjectElement(IElement element)
    {
        var tag = element.LocalName.ToLowerInvariant();
        if (tag == "canvas") return new HtmlCanvasComponent(_page, element);
        ElementNode result = tag switch
        {
            "img" => new UiImage
            {
                Alt = element.GetAttribute("alt"),
                Width = ParseFloat(element.GetAttribute("width")),
                Height = ParseFloat(element.GetAttribute("height"))
            },
            "input" => new UiInput
            {
                Value = element is IHtmlInputElement input ? input.Value : null,
                InputType = element.GetAttribute("type"),
                Placeholder = element.GetAttribute("placeholder")
            },
            "textarea" => new UiTextArea { Value = element.TextContent },
            "button" => new UiButton(),
            "span" or "a" or "b" or "i" or "em" or "strong" or "label" => new Span(),
            _ => new Div()
        };

        result.Key = _elementKeys.GetValue(element, static _ => new object());
        var id = element.GetAttribute("id");
        result.Id = string.IsNullOrEmpty(id) ? null : id;
        result.Class = BuildClass(element);
        result.Style = element.GetAttribute("style");
        foreach (var attribute in element.Attributes)
        {
            if (attribute.Name is "id" or "class" or "style") continue;
            result.Attributes![attribute.Name] = attribute.Value;
        }
        if (element.GetAttribute("aria-label") is { } aria)
            result.AriaLabel = aria;
        if (int.TryParse(element.GetAttribute("tabindex"), out var tabIndex))
            result.TabIndex = tabIndex;

        if (result is UiInput inputNode)
        {
            inputNode.OnInput = _ =>
            {
                if (inputNode.Value is { } value) _page.SetElementValue(element, value);
            };
            inputNode.OnChange = _ =>
            {
                if (inputNode.Value is { } value) _page.SetElementValue(element, value);
            };
        }
        if (tag is "a" or "button" || result is UiInput)
            result.OnClick = _ => _page.ClickElement(element);

        foreach (var child in element.ChildNodes)
            result.Children.Add(ProjectNode(child));
        return result;
    }

    private static string BuildClass(IElement element)
    {
        var original = element.GetAttribute("class");
        var tag = "shone-html-tag-" + element.LocalName.ToLowerInvariant();
        return string.IsNullOrWhiteSpace(original) ? tag : tag + " " + original;
    }

    private static float? ParseFloat(string? value) => float.TryParse(value, System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var parsed) && parsed > 0 ? parsed : null;
}
