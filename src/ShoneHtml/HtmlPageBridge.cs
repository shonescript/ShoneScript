using AngleSharp.Dom;
using AngleSharp.Html.Dom;

namespace ShoneHtml;

/// <summary>A stylesheet in document order, with the original CSS text and source kind.</summary>
public sealed record HtmlStylesheetSnapshot(string? Href, string CssText, bool IsInline, string? Media);

/// <summary>Budgeted public snapshots and dispatcher-safe interaction helpers for UI adapters.</summary>
public sealed partial class HtmlPage
{
    public IReadOnlyList<HtmlStylesheetSnapshot> GetStylesheets()
    {
        var result = new List<HtmlStylesheetSnapshot>();
        foreach (var node in Document.QuerySelectorAll("style,link[rel~='stylesheet']"))
        {
            if (node.LocalName == "style")
            {
                result.Add(new(null, HtmlStyles.SheetText(node), true, node.GetAttribute("media")));
                continue;
            }
            if (node.HasAttribute("disabled")) continue;
            result.Add(new(node.GetAttribute("href"), GetExternalStyle(node) ?? "", false, node.GetAttribute("media")));
        }
        foreach (var css in HtmlScriptHost.AdoptedStylesheetText(Document)) result.Add(new(null, css, true, null));
        return result;
    }

    public HtmlRendererPixels? GetImageSnapshot(IElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var pixels = element.LocalName == "img" ? GetPixels(element) : null;
        return pixels is null ? null : pixels with { Rgba = (byte[])pixels.Rgba.Clone() };
    }

    public HtmlRendererPixels? GetCanvasSnapshot(IElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var pixels = GetCanvasPixels(element);
        return pixels is null ? null : pixels with { Rgba = (byte[])pixels.Rgba.Clone() };
    }

    /// <summary>Dispatches a trusted click through the page's normal DOM/default-action path.</summary>
    public void ClickElement(IElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        Click(element);
    }

    /// <summary>Moves page focus through the page's normal focus/blur event path.</summary>
    public void FocusElement(IElement? element) => SetFocusedElement(element);

    /// <summary>Updates a supported form control and dispatches input/change once.</summary>
    public void SetElementValue(IElement element, string value)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(value);
        switch (element)
        {
            case IHtmlInputElement input:
                input.Value = value;
                break;
            case IHtmlTextAreaElement area:
                area.Value = value;
                break;
            default:
                throw new ArgumentException("The element is not a supported text control.", nameof(element));
        }
        FormControlChanged(element);
    }

    /// <summary>Selects an option by index and dispatches change.</summary>
    public void SelectElement(IElement element, int index)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (element is not IHtmlSelectElement select)
            throw new ArgumentException("The element is not a supported select control.", nameof(element));
        var options = select.Options.ToArray();
        if (index < -1 || index >= options.Length)
            throw new ArgumentException("The option index is invalid.", nameof(index));
        for (var i = 0; i < options.Length; i++)
            options[i].IsSelected = i == index;
        FormControlChanged(element);
    }
}
