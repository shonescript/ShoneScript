using System.Diagnostics;
using System.Globalization;
using AngleSharp.Dom;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private readonly HashSet<GeometryObserver> _geometryObservers = [];
    private readonly long _geometryOrigin = Stopwatch.GetTimestamp();
    private bool _geometryQueued;
    private bool _lazyCheckPending;
    private long _sampledLayoutRevision = -1;
    private HtmlLayoutMetrics _sampledMetrics;

    private sealed class GeometryObserver(JsFunction callback, bool resize) : JsObject
    {
        public readonly JsFunction Callback = callback;
        public readonly bool Resize = resize;
        public IElement? Root;
        public double[] Thresholds = [0];
        public (double Value, bool Percent)[] Margins = new (double, bool)[4];
        public readonly Dictionary<IElement, Observation> Targets = new(ReferenceEqualityComparer.Instance);
        public readonly List<JsValue> Records = [];
        public override string HostObjectTag => Resize ? "ResizeObserver" : "IntersectionObserver";
    }

    private sealed class Observation(bool border)
    {
        public readonly bool Border = border;
        public (double Width, double Height)? Size;
        public (bool Visible, int Threshold)? Intersection;
    }

    private static void EntryField(JsObject obj, string name, JsValue value) =>
        obj.DefineOwnProperty(name, PropertyDescriptor.Data(value, enumerable: true, configurable: true));

    private readonly JsObject _intersectionEntry = new(), _resizeEntry = new();

    private void BindGeometryObservers()
    {
        foreach (var resize in new[] { false, true })
        {
            var name = resize ? "ResizeObserver" : "IntersectionObserver";
            var entry = resize ? _resizeEntry : _intersectionEntry;
            entry.Prototype = _engine.Prototype("Object");
            if (!resize)
            {
                Accessor(entry, "isIntersecting", e => e.Data is IntersectionEntry item ? JsValue.From(item.Visible) : throw TypeError("Invalid entry"));
                Accessor(entry, "isVisible", e => e.Data is IntersectionEntry item ? JsValue.From(item.Visible) : throw TypeError("Invalid entry"));
            }
            Constructor(name + "Entry", 0, _ => throw TypeError("Illegal constructor"), entry);
            var prototype = NewObject();
            Constructor(name, 1, args =>
            {
                var callback = Arg(args, 0).Data as JsFunction ?? throw TypeError("Expected an observer callback");
                var observer = new GeometryObserver(callback, resize) { Prototype = prototype };
                if (!resize) ConfigureIntersection(observer, Arg(args, 1).Data as JsObject);
                return JsValue.From(observer);
            }, prototype);
            GeometryObserver Receiver(JsValue value) => value.Data is GeometryObserver observer && observer.Resize == resize
                ? observer : throw TypeError("Invalid observer receiver");
            Method(prototype, "observe", 1, (self, args) =>
            {
                var observer = Receiver(self);
                var target = Element(Arg(args, 0));
                var box = resize ? (Arg(args, 1).Data as JsObject)?.Get("box").ToJsString() : null;
                var border = box == "border-box";
                if (!observer.Targets.TryGetValue(target, out var existing) || existing.Border != border)
                    observer.Targets[target] = new(border);
                _geometryObservers.Add(observer);
                QueueGeometryObservation();
                return JsValue.Undefined;
            });
            Method(prototype, "unobserve", 1, (self, args) =>
            {
                var observer = Receiver(self);
                observer.Targets.Remove(Element(Arg(args, 0)));
                if (observer.Targets.Count == 0) _geometryObservers.Remove(observer);
                return JsValue.Undefined;
            });
            Method(prototype, "disconnect", 0, (self, _) =>
            {
                var observer = Receiver(self);
                observer.Targets.Clear();
                observer.Records.Clear();
                _geometryObservers.Remove(observer);
                return JsValue.Undefined;
            });
            Method(prototype, "takeRecords", 0, (self, _) => TakeGeometryRecords(Receiver(self)));
        }
    }

    private void ConfigureIntersection(GeometryObserver observer, JsObject? options)
    {
        var root = options?.Get("root") ?? JsValue.Undefined;
        if (root.Type is not (JsType.Null or JsType.Undefined) && Node(root) is not IDocument) observer.Root = Element(root);
        EntryField(observer, "root", root.Type == JsType.Undefined ? JsValue.Null : root);
        var threshold = options?.Get("threshold") ?? JsValue.Undefined;
        if (threshold.Data is JsObject array)
        {
            var length = array.Get("length").ToNumber();
            if (!(length >= 0 && length <= 4096)) throw TypeError("Invalid threshold list");
            if (length > 0) observer.Thresholds = Enumerable.Range(0, (int)length)
                .Select(i => array.Get(i.ToString(CultureInfo.InvariantCulture)).ToNumber()).Order().ToArray();
        }
        else if (threshold.Type != JsType.Undefined) observer.Thresholds = [threshold.ToNumber()];
        var values = NewArray();
        foreach (var value in observer.Thresholds)
        {
            if (!(value >= 0 && value <= 1)) throw new JsException(Error("RangeError", "Threshold outside [0,1]"));
            values.Add(JsValue.From(value));
        }
        EntryField(observer, "thresholds", JsValue.From(values));
        var margin = options?.Get("rootMargin") ?? JsValue.Undefined;
        var parts = (margin.Type == JsType.Undefined ? "0px" : margin.ToJsString()).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 4) throw new JsException(Error("SyntaxError", "Invalid rootMargin"));
        string[] sides = [parts[0], parts.ElementAtOrDefault(1) ?? parts[0], parts.ElementAtOrDefault(2) ?? parts[0],
            parts.ElementAtOrDefault(3) ?? parts.ElementAtOrDefault(1) ?? parts[0]];
        for (var i = 0; i < 4; i++)
        {
            var side = sides[i];
            var percent = side.EndsWith('%');
            if (!percent && !side.EndsWith("px", StringComparison.OrdinalIgnoreCase) ||
                !double.TryParse(side[..^(percent ? 1 : 2)], NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
                throw new JsException(Error("SyntaxError", "Expected px or % margin"));
            observer.Margins[i] = (number, percent);
        }
        EntryField(observer, "rootMargin", JsValue.From(string.Join(' ', sides)));
    }

    private JsValue TakeGeometryRecords(GeometryObserver observer)
    {
        var records = NewArray();
        foreach (var record in observer.Records) records.Add(record);
        observer.Records.Clear();
        return JsValue.From(records);
    }

    private void PollGeometryChanges()
    {
        if (_geometryQueued || (!HasLazyImages && _geometryObservers.Count == 0) || _page.Lifetime.IsCancellationRequested) return;
        // Host metrics can change without a DOM write. Custom rectangles also have no
        // revision, so keep polling live observers without rescanning every lazy image.
        var changed = _sampledLayoutRevision != _page.LayoutRevision || _sampledMetrics != _page.GetLayoutMetrics();
        if (changed || (_geometryObservers.Count != 0 && _page.HasHostRects)) ScheduleGeometryObservation(changed);
    }

    internal void QueueGeometryObservation()
    {
        _dedicatedJs?.QueueGeometryObservation();
        ScheduleGeometryObservation(checkLazy: true);
    }

    private void ScheduleGeometryObservation(bool checkLazy)
    {
        if (_page.Lifetime.IsCancellationRequested) return;
        _lazyCheckPending |= checkLazy && HasLazyImages;
        if (_geometryQueued || (_geometryObservers.Count == 0 && !_lazyCheckPending)) return;
        _geometryQueued = true;
        if (!PostTask("layout observers", () =>
        {
            GeometryObserver[] pending;
            try
            {
                var metrics = _page.GetLayoutMetrics();
                if (_lazyCheckPending) CheckDeferredImages(metrics);
                pending = _geometryObservers.ToArray();
                foreach (var observer in pending)
                {
                    var root = observer.Root is { } element ? ElementRect(element) : new HtmlDomRect(0, 0, metrics.Width, metrics.Height);
                    double Margin(int index) => observer.Margins[index] is (var n, true) ? n * root.Width / 100 : observer.Margins[index].Value;
                    var bounds = new HtmlDomRect(root.X - Margin(3), root.Y - Margin(0), root.Width + Margin(1) + Margin(3), root.Height + Margin(0) + Margin(2));
                    foreach (var (target, state) in observer.Targets)
                    {
                        var rect = target.IsConnected() ? ElementRect(target) : default;
                        var entry = observer.Resize ? ResizeRecord(target, state, rect) : IntersectionRecord(observer, target, state, rect, bounds);
                        if (entry != null) observer.Records.Add(JsValue.From(entry));
                    }
                }
                _sampledLayoutRevision = _page.LayoutRevision;
                _sampledMetrics = metrics;
            }
            finally
            {
                _geometryQueued = false;
                _lazyCheckPending = false;
            }

            // Coalesce layout publications during sampling, not DOM edits during delivery.
            // An observer can insert a lazy image after the current promotion pass.
            foreach (var observer in pending)
            {
                if (observer.Records.Count == 0) continue;
                var self = JsValue.From(observer);
                var entries = TakeGeometryRecords(observer);
                Run(observer.HostObjectTag, () => _engine.Invoke(observer.Callback, self, [entries, self]));
            }
        })) _geometryQueued = false;
    }

    private sealed class IntersectionEntry(bool visible) : JsObject
    {
        public readonly bool Visible = visible;
    }

    private JsObject? IntersectionRecord(GeometryObserver observer, IElement target, Observation state, HtmlDomRect rect, HtmlDomRect root)
    {
        var left = Math.Max(rect.Left, root.Left);
        var top = Math.Max(rect.Top, root.Top);
        var right = Math.Min(rect.Right, root.Right);
        var bottom = Math.Min(rect.Bottom, root.Bottom);
        for (var parent = target.ParentElement; parent != null && parent != observer.Root; parent = parent.ParentElement)
        {
            if (_page.ScrollPort?.Invoke(parent) is not { } port) continue;
            left = Math.Max(left, port.Left);
            top = Math.Max(top, port.Top);
            right = Math.Min(right, port.Right);
            bottom = Math.Min(bottom, port.Bottom);
        }
        var visible = right > left && bottom > top && (observer.Root == null || observer.Root.Contains(target));
        var intersection = visible ? new HtmlDomRect(left, top, right - left, bottom - top) : default;
        var ratio = visible ? Math.Clamp(intersection.Width * intersection.Height / (rect.Width * rect.Height), 0, 1) : 0;
        var current = (visible, Array.FindIndex(observer.Thresholds, t => t > ratio));
        if (state.Intersection == current) return null;
        state.Intersection = current;
        var entry = new IntersectionEntry(visible) { Prototype = _intersectionEntry };
        EntryField(entry, "target", Wrap(target));
        EntryField(entry, "time", JsValue.From(Stopwatch.GetElapsedTime(_geometryOrigin).TotalMilliseconds));
        EntryField(entry, "boundingClientRect", JsValue.From(RectObject(rect)));
        EntryField(entry, "rootBounds", JsValue.From(RectObject(root)));
        EntryField(entry, "intersectionRect", JsValue.From(RectObject(intersection)));
        EntryField(entry, "intersectionRatio", JsValue.From(ratio));
        return entry;
    }

    private JsObject? ResizeRecord(IElement target, Observation state, HtmlDomRect rect)
    {
        var used = _page.UsedLayout?.GetBox(target);
        var width = used?.Width ?? rect.Width;
        var height = used?.Height ?? rect.Height;
        var size = state.Border ? (rect.Width, rect.Height) : (width, height);
        if (size == state.Size) return null;
        state.Size = size;
        var entry = new JsObject { Prototype = _resizeEntry };
        EntryField(entry, "target", Wrap(target));
        EntryField(entry, "contentRect", JsValue.From(RectObject(new(0, 0, width, height))));
        EntryField(entry, "contentBoxSize", Sizes(width, height));
        EntryField(entry, "borderBoxSize", Sizes(rect.Width, rect.Height));
        return entry;

        JsValue Sizes(double w, double h)
        {
            var box = NewObject();
            EntryField(box, "inlineSize", JsValue.From(w));
            EntryField(box, "blockSize", JsValue.From(h));
            var boxes = NewArray();
            boxes.Add(JsValue.From(box));
            return JsValue.From(boxes);
        }
    }
}
