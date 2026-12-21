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
        foreach (var node in Document.QuerySelectorAll("style,link"))
        {
            if (node.LocalName == "style")
            {
                result.Add(new(null, HtmlStyles.SheetText(node), true, node.GetAttribute("media")));
                continue;
            }
            if (!IsStylesheetLink(node)) continue;
            result.Add(new(node.GetAttribute("href"), GetExternalStyle(node) ?? "", false, node.GetAttribute("media")));
        }
        foreach (var css in HtmlScriptHost.AdoptedStylesheetText(Document)) result.Add(new(null, css, true, null));
        return result;
    }

    /// <summary>Whether an image has decoded pixels, without copying a snapshot.</summary>
    public bool HasDecodedImage(IElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.LocalName == "img" && GetPixels(element) is not null;
    }

    public HtmlRendererPixels? GetImageSnapshot(IElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var pixels = element.LocalName == "img" ? GetPixels(element) : null;
        return pixels is null ? null : pixels with { Rgba = (byte[])pixels.Rgba.Clone() };
    }

    public HtmlRendererPixels? GetCanvasSnapshot(IElement element) => GetCanvasSnapshot(element, int.MaxValue);

    /// <summary>Copies canvas pixels only if the snapshot fits the caller's byte budget.</summary>
    public HtmlRendererPixels? GetCanvasSnapshot(IElement element, int maximumBytes)
    {
        ArgumentNullException.ThrowIfNull(element);
        var pixels = GetCanvasPixels(element, maximumBytes);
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

    /// <summary>Updates a text control during editing and dispatches one input event.</summary>
    public void SetElementValue(IElement element, string value)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(value);
        if (!IsTextControl(element)) throw new ArgumentException("Expected a text control.", nameof(element));
        if (!CanInteract(element) || element.HasAttribute("readonly")) return;
        var previous = ControlValue(element);
        if (previous == value) return;
        if (IsRendererMirror) { SendRendererInput(element, HtmlRendererInputKind.Text, value); return; }
        if (element is IHtmlInputElement input) input.Value = value;
        else ((IHtmlTextAreaElement)element).Value = value;
        if (previous == ControlValue(element)) return;
        _editingValues.TryAdd(element, previous);
        DispatchEvent(element, "input");
        MarkDirty();
        PublishChanges();
    }

    private bool CanInteract(IElement element) => !_disposed && element.Owner == Document && element.IsConnected() && !HtmlForms.IsDisabled(element);

    /// <summary>Commits a pending user edit once, on Enter or blur.</summary>
    public void CommitElementValue(IElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (element is not (IHtmlInputElement or IHtmlTextAreaElement))
            throw new ArgumentException("The element is not a supported text control.", nameof(element));
        if (IsRendererMirror) { SendRendererInput(element, HtmlRendererInputKind.Change); return; }
        if (_editingValues.Remove(element, out var previous) && CanInteract(element) && previous != ControlValue(element))
            DispatchEvent(element, "change");
    }

    /// <summary>Dispatches a keyboard event and applies the focused control's Enter default action.</summary>
    public bool DispatchKeyboardEvent(string type, string key, bool shiftKey = false, bool ctrlKey = false, bool altKey = false, bool metaKey = false, bool isComposing = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(key);
        var target = FocusedElement;
        if (target is null || !CanInteract(target)) return true;
        var allowed = ScriptHost?.DispatchKeyboardEvent(target, type, key, shiftKey, ctrlKey, altKey, metaKey, isComposing) ?? true;
        if (!allowed || isComposing || type != "keydown" || key != "Enter" || target != FocusedElement ||
            target is not IHtmlInputElement || !IsTextControl(target) || !CanInteract(target)) return allowed;
        CommitElementValue(target);
        if (CanInteract(target) && HtmlForms.FormOwner(target) is { } form)
        {
            if (HtmlForms.DefaultSubmitter(form) is { } button) _ = ActivateAsync(button);
            else if (HtmlForms.Controls(form).Count(c => c is IHtmlInputElement && IsTextControl(c)) == 1)
                _ = SubmitFormAsync(form);
        }
        return true;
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
        if (!CanInteract(element) || index >= 0 && HtmlForms.IsDisabled(options[index])) return;
        if (IsRendererMirror) { SendRendererInput(element, HtmlRendererInputKind.Select, index: index); return; }
        if (options.Select((option, i) => option.IsSelected == (i == index)).All(same => same)) return;
        for (var i = 0; i < options.Length; i++)
            options[i].IsSelected = i == index;
        FormControlChanged(element);
    }
}
