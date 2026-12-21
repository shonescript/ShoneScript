using System.Globalization;
using System.Runtime.CompilerServices;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    // Shared by realms for the same document. MarkDomDirty invalidates this on structural
    // and naming changes. Cache DOM nodes, never script objects or arbitrary lookup keys.
    private static readonly ConditionalWeakTable<IDocument, NameIndex> DocumentNames = new();
    private static NameIndex Names(IDocument document) => DocumentNames.GetValue(document, static doc => new(doc));

    private sealed class NameIndex
    {
        public readonly Dictionary<string, List<IElement>> Document = new(StringComparer.Ordinal);
        public readonly Dictionary<string, List<IElement>> Window = new(StringComparer.Ordinal);
        public readonly List<IElement> Frames = [];
        public readonly Dictionary<string, IElement> NamedFrames = new(StringComparer.Ordinal);
        public readonly List<IElement> Controls = [];

        public NameIndex(IDocument document)
        {
            foreach (var element in document.Descendants().OfType<IHtmlElement>())
            {
                var name = element.GetAttribute("name");
                var id = element.Id;
                var tag = element.LocalName;
                if (tag == "iframe")
                {
                    Frames.Add(element);
                    if (!string.IsNullOrEmpty(name)) NamedFrames.TryAdd(name, element);
                }
                if (tag is "button" or "input" or "select" or "textarea" or "fieldset" or "object" or "output" || tag.Contains('-'))
                    Controls.Add(element);

                // Window accepts any HTML id. Document only accepts a narrow legacy set,
                // notably *not* a form's id by itself. Count a matching element just once.
                if (!string.IsNullOrEmpty(id))
                {
                    Add(Window, id, element);
                    if (id != name && (tag == "object" || tag == "img" && !string.IsNullOrEmpty(name))) Add(Document, id, element);
                }
                if (string.IsNullOrEmpty(name)) continue;
                if (tag is "embed" or "form" or "img" or "object" or "iframe") Add(Document, name, element);
                if (name != id && tag is "embed" or "form" or "img" or "object") Add(Window, name, element);
            }
        }

        private static void Add(Dictionary<string, List<IElement>> map, string key, IElement element)
        {
            if (!map.TryGetValue(key, out var list)) map[key] = list = [];
            list.Add(element);
        }
    }

    private void BindNamedProperties()
    {
        _window.Prototype = new WindowProperties(this) { Prototype = _window.Prototype };
        Accessor(_htmlPrototypes["form"], "length", e => JsValue.From((double)ListedControls((IHtmlFormElement)Element(e)).Count()));
        var frame = _htmlPrototypes["iframe"];
        Accessor(frame, "contentWindow", e => FrameWindow(Element(e)));
        Accessor(frame, "contentDocument", e => FrameDocument(Element(e)));
        BindFrameDocumentStream();
    }

    private sealed class WindowProperties(HtmlScriptHost host) : JsObject, ILiveScriptObject
    {
        public override string HostObjectTag => "WindowProperties";
        public override PropertyDescriptor? GetOwnProperty(string key)
        {
            if (base.GetOwnProperty(key) is { } own) return own;
            if (key.Length == 0 || Prototype?.HasProperty(key) == true) return null;
            var value = host.DocumentProperty(host._page.Document, key, window: true);
            return value.Type == JsType.Undefined ? null : PropertyDescriptor.Data(value, writable: true, configurable: true);
        }
    }

    private sealed class NamedNodeObject(HtmlScriptHost host, INode node) : NodeObject(node), ILiveScriptObject
    {
        public override PropertyDescriptor? GetOwnProperty(string key)
        {
            if (base.GetOwnProperty(key) is { } own) return own;
            if (key.Length == 0) return null;
            var value = Node is IDocument document ? host.DocumentProperty(document, key, window: false)
                : host.FormProperty((IHtmlFormElement)Node, key);
            return value.Type == JsType.Undefined ? null : PropertyDescriptor.Data(value, writable: true, enumerable: true, configurable: true);
        }

        public override IEnumerable<string> OwnPropertyKeys()
        {
            var keys = Node is IDocument document ? Names(document).Document.Keys.AsEnumerable() : host.FormKeys((IHtmlFormElement)Node);
            return keys.Concat(base.OwnPropertyKeys()).Distinct(StringComparer.Ordinal);
        }
    }

    private JsValue DocumentProperty(IDocument document, string key, bool window)
    {
        var names = Names(document);
        if (window)
        {
            if (DomCollection.IsIndex(key, out var index))
                return index < names.Frames.Count ? FrameWindow(names.Frames[(int)index]) : JsValue.Undefined;
            if (names.NamedFrames.TryGetValue(key, out var frame)) return FrameWindow(frame);
        }
        var map = window ? names.Window : names.Document;
        if (!map.TryGetValue(key, out var matches)) return JsValue.Undefined;
        if (matches.Count == 1)
            return !window && matches[0].LocalName == "iframe" ? FrameWindow(matches[0]) : Wrap(matches[0]);
        return HtmlCollection(() => (window ? Names(document).Window : Names(document).Document).GetValueOrDefault(key) ?? []);
    }

    private IEnumerable<IElement> ListedControls(IHtmlFormElement form)
    {
        var root = TreeRoot(form, false);
        var candidates = root is IDocument doc ? Names(doc).Controls : root.Descendants().OfType<IHtmlElement>().Cast<IElement>();
        foreach (var control in candidates)
        {
            if (control.LocalName is not ("button" or "input" or "select" or "textarea" or "fieldset" or "object" or "output") &&
                !IsFormAssociated(control)) continue;
            if (control.GetAttribute("type")?.Equals("image", StringComparison.OrdinalIgnoreCase) == true && control.LocalName == "input") continue;
            if (ReferenceEquals(HtmlForms.FormOwner(control), form)) yield return control;
        }
    }

    private IEnumerable<string> FormKeys(IHtmlFormElement form)
    {
        var index = 0;
        foreach (var control in ListedControls(form))
        {
            yield return (index++).ToString(CultureInfo.InvariantCulture);
            if (control.Id is { Length: > 0 } id) yield return id;
            if (control.GetAttribute("name") is { Length: > 0 } name) yield return name;
        }
    }

    private JsValue FormProperty(IHtmlFormElement form, string key)
    {
        if (DomCollection.IsIndex(key, out var index))
            return index <= int.MaxValue && ListedControls(form).ElementAtOrDefault((int)index) is { } item ? Wrap(item) : JsValue.Undefined;
        IEnumerable<IElement> Matches() => ListedControls(form).Where(c => c.Id == key || c.GetAttribute("name") == key);
        using var matches = Matches().GetEnumerator();
        if (!matches.MoveNext()) return JsValue.Undefined;
        var first = matches.Current;
        return matches.MoveNext() ? NodeList(Matches) : Wrap(first);
    }

    // Only model the inert initial blank document. Never substitute the parent document,
    // fetch a remote frame, or grant DOM access to sandboxed or navigated content.
    private readonly ConditionalWeakTable<IElement, FrameWindowObject> _frameWindows = new();
    private readonly List<WeakReference<FrameWindowObject>> _frameWindowStates = [];
    private readonly ConditionalWeakTable<IElement, IDocument> _frameDocuments = new();
    private readonly ConditionalWeakTable<IDocument, FrameStream> _frameViews = new();
    private readonly JsObject _frameDocumentPrototype = new();

    private sealed class FrameWindowObject(IElement frame) : StandaloneEventTarget
    {
        public IElement Frame { get; } = frame;
        public bool Active = true;
    }

    private sealed class FrameStream(JsObject view)
    {
        public JsObject View { get; } = view;
        public bool Closed;
    }

    private void BindFrameDocumentStream()
    {
        _frameDocumentPrototype.Prototype = _documentPrototype;
        FrameStream Stream(IDocument document) => _frameViews.TryGetValue(document, out var stream)
            ? stream : throw TypeError("Expected a blank frame document");

        void Open(IDocument document, FrameStream stream)
        {
            var root = document.CreateElement("html");
            root.AppendChild(document.CreateElement("head"));
            root.AppendChild(document.CreateElement("body"));
            AccountNode(root);
            foreach (var old in document.ChildNodes.ToArray()) document.RemoveChild(old);
            document.AppendChild(root);
            stream.Closed = false;
            MarkDomDirty(document);
        }

        Method(_frameDocumentPrototype, "open", 0, (e, _) =>
        {
            var document = Document(e);
            Open(document, Stream(document));
            return e;
        });
        foreach (var method in new[] { "write", "writeln" })
            Method(_frameDocumentPrototype, method, 0, (e, args) =>
            {
                var document = Document(e);
                var stream = Stream(document);
                if (stream.Closed) Open(document, stream);
                // WriteDocument appends fragments synchronously to this document's body.
                // Only the top-level document can schedule scripts or use the parser cursor.
                return WriteDocument(document, args, newline: method == "writeln");
            });
        Method(_frameDocumentPrototype, "close", 0, (e, _) =>
        {
            Stream(Document(e)).Closed = true;
            return JsValue.Undefined;
        });
    }

    private JsValue DefaultView(IDocument document) => document == _page.Document ? JsValue.From(_window) :
        _frameViews.TryGetValue(document, out var stream) ? JsValue.From(stream.View) : JsValue.Null;

    private JsValue FrameWindow(IElement frame)
    {
        if (TreeRoot(frame, false) != _page.Document) return JsValue.Null;
        return JsValue.From(_frameWindows.GetValue(frame, element =>
        {
            var view = new FrameWindowObject(element)
            {
                Prototype = _eventTargetPrototype,
                Active = IsLocalBlankFrame(element)
            };
            if (view.Active) _frameWindowStates.Add(new(view));
            foreach (var key in new[] { "window", "self", "frames" }) Accessor(view, key, _ => JsValue.From(view));
            foreach (var key in new[] { "top", "parent" }) Accessor(view, key, _ => JsValue.From(_window));
            Accessor(view, "name", _ => JsValue.From(element.GetAttribute("name") ?? ""));
            Accessor(view, "frameElement", _ => Wrap(element));
            Accessor(view, "document", _ => FrameDocument(element));
            view.DefineOwnProperty("onmessage", PropertyDescriptor.Data(JsValue.Null, writable: true, configurable: true));
            Method(view, "postMessage", 2, (receiver, args) =>
            {
                var child = receiver.Data as FrameWindowObject ?? throw TypeError("Expected a frame window");
                PostFrameWindowMessage(child, args);
                return JsValue.Undefined;
            });
            return view;
        }));
    }

    private static bool IsLocalBlankFrame(IElement frame)
    {
        if (frame.HasAttribute("sandbox") || frame.HasAttribute("srcdoc")) return false;
        var source = frame.GetAttribute("src")?.Trim();
        return string.IsNullOrEmpty(source) || source.Equals("about:blank", StringComparison.OrdinalIgnoreCase);
    }

    private bool IsFrameWindowActive(FrameWindowObject view) =>
        view.Active && TreeRoot(view.Frame, false) == _page.Document && IsLocalBlankFrame(view.Frame);

    private void InvalidateFrameWindows(INode? node, string? attribute)
    {
        if (attribute is not null)
        {
            if (node is IElement { LocalName: "iframe" } frame &&
                attribute.ToLowerInvariant() is "src" or "srcdoc" or "sandbox" &&
                _frameWindows.TryGetValue(frame, out var existing)) existing.Active = false;
            return;
        }
        // Detaching a frame or its ancestor invalidates its initial browsing context, even
        // if the same element is reinserted before the posted task gets its turn.
        _frameWindowStates.RemoveAll(reference =>
        {
            if (!reference.TryGetTarget(out var view) || !view.Active) return true;
            if (TreeRoot(view.Frame, false) == _page.Document) return false;
            view.Active = false;
            return true;
        });
    }

    private JsValue FrameDocument(IElement frame)
    {
        if (!IsLocalBlankFrame(frame) || FrameWindow(frame).Data is not FrameWindowObject view ||
            !IsFrameWindowActive(view)) return JsValue.Null;
        return Wrap(_frameDocuments.GetValue(frame, element =>
        {
            var document = AccountNode(element.Owner!.Implementation.CreateHtmlDocument(""));
            _frameViews.Add(document, new(view));
            GetWrapper(document).Prototype = _frameDocumentPrototype;
            return document;
        }));
    }
}
