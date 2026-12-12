using System.Runtime.CompilerServices;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AwAUI.UI;
using UiText = AwAUI.UI.Text;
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
    private long _structureFingerprint;
    private bool _disposed;

    public HtmlDocumentComponent(HtmlPage page)
    {
        _page = page ?? throw new ArgumentNullException(nameof(page));
        Key = page;
    }

    public HtmlPage Page => _page;
    public int BuildCount { get; private set; }
    public bool IsAnimating { get; internal set; }

    protected override string? GlobalStyleSheet => HtmlCssBridge.BuildCssText(_page);

    protected override UiNode Build()
    {
        BuildCount++;
        _structureFingerprint = ComputeStructureFingerprint();
        var root = _page.Document.DocumentElement;
        return root is null ? new Div { Class = "shone-html-empty" } : ProjectElement(root);
    }

    protected override void OnMount() => _page.Changed += OnPageChanged;

    protected override void OnUnmount()
    {
        if (_disposed) return;
        _disposed = true;
        _page.Changed -= OnPageChanged;
    }

    private void OnPageChanged()
    {
        if (_disposed || IsAnimating) return;
        if (ComputeStructureFingerprint() != _structureFingerprint) Invalidate();
    }

    private long ComputeStructureFingerprint()
    {
        var hash = new HashCode();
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
        IText text => new UiText(text.Data),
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

        result.Key = RuntimeHelpers.GetHashCode(element);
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
