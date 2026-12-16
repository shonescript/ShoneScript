using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using UiInput = AwAUI.UI.Input;
using UiNode = AwAUI.UI.Node;

namespace ShoneHtml.AwAUI;

/// <summary>Tracks visible controls and mounts a keyed native editor only while editing.</summary>
public sealed class HtmlAwAUIControlHost : Component, IDisposable
{
    private readonly Dictionary<IElement, Rect> _bounds = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IElement> _visible = new(ReferenceEqualityComparer.Instance);
    private readonly Ref<global::AwAUI.UI.Element> _editor = new();
    private IElement? _active;
    private bool _disposed;
    internal HtmlPage? Page { get; init; }
    public event Action<IElement, Rect>? Placed;
    public event Action<IElement>? Removed;
    public IReadOnlyDictionary<IElement, Rect> Bounds => _bounds;

    public void Place(IElement element, Rect bounds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(element);
        if (!bounds.IsFinite || bounds.IsEmpty) { Remove(element); return; }
        _visible.Add(element);
        if (_bounds.TryGetValue(element, out var previous) && previous == bounds) return;
        _bounds[element] = bounds;
        Placed?.Invoke(element, bounds);
        if (element == _active) Invalidate();
    }

    public bool TryGetBounds(IElement element, out Rect bounds) => _bounds.TryGetValue(element, out bounds);
    public void Remove(IElement element)
    {
        if (!_bounds.Remove(element)) return;
        Removed?.Invoke(element);
        if (_active == element) { _active = null; Invalidate(); }
    }

    public void Clear()
    {
        _visible.Clear();
        foreach (var element in _bounds.Keys.ToArray()) Remove(element);
    }

    internal void EndFrame()
    {
        foreach (var stale in _bounds.Keys.Where(e => !_visible.Contains(e)).ToArray()) Remove(stale);
        _visible.Clear();
        if (Page?.FocusedElement is { } target && target != _active) Sync();
    }

    internal void Sync()
    {
        if (Page == null || _disposed) return;
        var next = Page.FocusedElement;
        if (next == null || !_bounds.ContainsKey(next) || !HtmlPage.IsTextControl(next)) next = null;
        if (next == null && _active == null) return;
        _active = next;
        Invalidate();
    }

    internal bool Editing(IElement element) => element == _active && _editor.Current is InputElement;

    protected override UiNode Build()
    {
        if (_active is not { } element || Page is not { } page || !_bounds.TryGetValue(element, out var box)) return new Fragment();
        UiInput editor = element is IHtmlTextAreaElement ? new TextArea() : new UiInput { InputType = ((IHtmlInputElement)element).Type };
        editor.Key = element;
        editor.Ref = _editor;
        editor.Value = element is IHtmlInputElement input ? input.Value : ((IHtmlTextAreaElement)element).Value;
        editor.Placeholder = element.GetAttribute("placeholder");
        editor.ReadOnly = element.HasAttribute("readonly");
        editor.Style = FormattableString.Invariant($"position:absolute;left:{box.X}px;top:{box.Y}px;width:{box.Width}px;height:{box.Height}px;min-width:0;min-height:0;box-sizing:border-box;padding:1px 2px;background:white;color:black;");
        editor.OnInput = e => page.SetElementValue(element, e.Value ?? "");
        editor.OnClick = e => _ = page.ActivateAsync(element);
        editor.OnFocus = _ => page.FocusElement(element);
        editor.OnBlur = _ => { if (_active == element && page.FocusedElement == element) page.FocusElement(null); };
        editor.OnKeyDownCapture = e => Key(e, "keydown");
        editor.OnKeyUpCapture = e => Key(e, "keyup");
        Root?.RequestAfterLayout(() =>
        {
            if (_active == element && page.FocusedElement == element && _editor.Current is { IsFocused: false } mounted) mounted.Focus();
        });
        return editor;

        void Key(KeyEvent e, string type)
        {
            var m = e.Modifiers;
            if (!page.DispatchKeyboardEvent(type, e.Key, m.HasFlag(KeyModifiers.Shift), m.HasFlag(KeyModifiers.Control),
                m.HasFlag(KeyModifiers.Alt), m.HasFlag(KeyModifiers.Meta), _editor.Current is InputElement { IsComposing: true })) e.PreventDefault();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Clear();
        Placed = null;
        Removed = null;
    }
}
