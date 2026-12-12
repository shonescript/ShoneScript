using AngleSharp.Dom;
using AwAUI;
using AwAUI.UI;

namespace ShoneHtml.AwAUI;

/// <summary>
/// Stable DOM-to-native-overlay registry for the shared layout surface.
/// The host owns the actual AwAUI input/select controls; this class only tracks
/// their current logical bounds and visibility so scrolling and relayout cannot
/// leave stale overlays behind.
/// </summary>
public sealed class HtmlAwAUIControlHost : IDisposable
{
    private readonly Dictionary<IElement, Rect> _bounds = new(ReferenceEqualityComparer.Instance);
    private bool _disposed;

    public event Action<IElement, Rect>? Placed;
    public event Action<IElement>? Removed;

    public IReadOnlyDictionary<IElement, Rect> Bounds => _bounds;

    public void Place(IElement element, Rect bounds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(element);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            Remove(element);
            return;
        }
        _bounds[element] = bounds;
        Placed?.Invoke(element, bounds);
    }

    public bool TryGetBounds(IElement element, out Rect bounds) => _bounds.TryGetValue(element, out bounds);

    public void Remove(IElement element)
    {
        if (_bounds.Remove(element)) Removed?.Invoke(element);
    }

    public void Clear()
    {
        foreach (var element in _bounds.Keys.ToArray()) Remove(element);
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
