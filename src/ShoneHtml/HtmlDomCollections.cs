using System.Globalization;
using System.Runtime.CompilerServices;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private readonly JsObject _nodeListPrototype = new();
    private readonly JsObject _collectionPrototype = new();
    private readonly ConditionalWeakTable<INode, Dictionary<string, JsValue>> _liveCollections = new();

    private JsValue NodeList(Func<IEnumerable<INode>> nodes) => JsValue.From(new DomCollection(this, nodes, named: false));
    private JsValue HtmlCollection(Func<IEnumerable<INode>> nodes) => JsValue.From(new DomCollection(this, nodes, named: true));

    // Only cache [SameObject] attributes, never arbitrary query strings from page scripts.
    private JsValue LiveCollection(INode owner, string name, Func<IEnumerable<INode>> nodes)
    {
        var properties = _liveCollections.GetOrCreateValue(owner);
        if (!properties.TryGetValue(name, out var value))
            properties[name] = value = name == "childNodes" ? NodeList(nodes) : HtmlCollection(nodes);
        return value;
    }

    private void BindDomCollections()
    {
        static DomCollection Collection(JsValue e) => e.Data as DomCollection ?? throw TypeError("Expected a DOM collection");
        foreach (var (name, prototype) in new[] { ("NodeList", _nodeListPrototype), ("HTMLCollection", _collectionPrototype) })
        {
            prototype.Prototype = _engine.Prototype("Object");
            Constructor(name, 0, _ => throw TypeError("Illegal constructor"), prototype);
            Accessor(prototype, "length", e => JsValue.From((double)Collection(e).Nodes().Count()));
            Method(prototype, "item", 1, (e, a) => Wrap(Collection(e).Item(DomUnsignedLong(Arg(a, 0)))));
            Method(prototype, "forEach", 1, (e, a) =>
            {
                if (Arg(a, 0).Data is not JsFunction callback) throw TypeError("Expected a callback");
                int i = 0;
                foreach (var node in Collection(e).Nodes().ToArray())
                    _engine.Invoke(callback, Arg(a, 1), [Wrap(node), JsValue.From((double)i++), e]);
                return JsValue.Undefined;
            });
        }
        Method(_collectionPrototype, "namedItem", 1, (e, a) => Wrap(Collection(e).NamedItem(Arg(a, 0).ToJsString())));

        Accessor(_nodePrototype, "childNodes", e => LiveCollection(Node(e), "childNodes", () => Node(e).ChildNodes));
        static IParentNode Parent(JsValue e) => Node(e) as IParentNode ?? throw TypeError("Expected a parent node");
        foreach (var prototype in new[] { _documentPrototype, _elementPrototype, _fragmentPrototype })
        {
            Accessor(prototype, "children", e => LiveCollection(Node(e), "children", () => Parent(e).Children));
            Accessor(prototype, "childElementCount", e => JsValue.From((double)Parent(e).Children.Length));
            Accessor(prototype, "firstElementChild", e => Wrap(Parent(e).FirstElementChild));
            Accessor(prototype, "lastElementChild", e => Wrap(Parent(e).LastElementChild));
        }

        foreach (var prototype in new[] { _documentPrototype, _elementPrototype })
        {
            INode Root(JsValue e) => prototype == _documentPrototype ? Document(e) : Element(e);
            Method(prototype, "getElementsByClassName", 1, (e, a) =>
            {
                var root = Root(e);
                if (a.Length == 0) throw TypeError("Expected a class name");
                var tokens = a[0].ToJsString().Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length == 0) return HtmlCollection(() => []);
                var classes = string.Join(' ', tokens.Distinct(StringComparer.Ordinal));
                var matches = root is IDocument doc ? doc.GetElementsByClassName(classes) : ((IElement)root).GetElementsByClassName(classes);
                return HtmlCollection(() => matches);
            });
            Method(prototype, "getElementsByTagName", 1, (e, a) =>
            {
                var root = Root(e);
                if (a.Length == 0) throw TypeError("Expected a tag name");
                var tag = a[0].ToJsString();
                if (root is DetachedXmlDocument || root.Owner is DetachedXmlDocument)
                    return HtmlCollection(() => root.Descendants().OfType<IElement>().Where(element => tag == "*" || DomNodeName(element) == tag));
                var matches = root is IDocument doc ? doc.GetElementsByTagName(tag) : ((IElement)root).GetElementsByTagName(tag);
                return HtmlCollection(() => matches);
            });
            Method(prototype, "getElementsByTagNameNS", 2, (e, a) =>
            {
                var root = Root(e);
                if (a.Length < 2) throw TypeError("Expected a namespace and a local name");
                var ns = a[0].Type is JsType.Null or JsType.Undefined ? "" : a[0].ToJsString();
                var local = a[1].ToJsString();
                return HtmlCollection(() => root.Descendants().OfType<IElement>().Where(element =>
                    (ns == "*" || ns == (element.NamespaceUri ?? "")) && (local == "*" || local == element.LocalName)));
            });
        }
        Method(_documentPrototype, "getElementsByName", 1, (e, a) =>
        {
            var doc = Document(e);
            if (a.Length == 0) throw TypeError("Expected a name");
            var name = a[0].ToJsString();
            return NodeList(() => doc.GetElementsByName(name));
        });
        Accessor(_documentPrototype, "forms", e => LiveCollection(Document(e), "forms", () => Document(e).Forms));
        Accessor(_documentPrototype, "images", e => LiveCollection(Document(e), "images", () => Document(e).Images));
        Accessor(_documentPrototype, "scripts", e => LiveCollection(Document(e), "scripts", () => Document(e).Scripts));
        Accessor(_documentPrototype, "links", e => LiveCollection(Document(e), "links", () => Document(e).Links));
        Accessor(_documentPrototype, "anchors", e => LiveCollection(Document(e), "anchors", () => Document(e).Anchors));
        foreach (var name in new[] { "embeds", "plugins" })
            Accessor(_documentPrototype, name, e => LiveCollection(Document(e), "embeds", () => Document(e).GetElementsByTagName("embed")));
    }

    private sealed class DomCollection : JsObject, ILiveScriptObject
    {
        private readonly HtmlScriptHost _host;
        private readonly bool _named;
        public Func<IEnumerable<INode>> Nodes { get; }
        public override string HostObjectTag => _named ? "HTMLCollection" : "NodeList";

        public DomCollection(HtmlScriptHost host, Func<IEnumerable<INode>> nodes, bool named)
        {
            _host = host;
            _named = named;
            Nodes = nodes;
            Prototype = named ? host._collectionPrototype : host._nodeListPrototype;
        }

        public INode? Item(uint index) => index > int.MaxValue ? null : Nodes().ElementAtOrDefault((int)index);
        public IElement? NamedItem(string name) => name.Length == 0 ? null : Nodes().OfType<IElement>().FirstOrDefault(element =>
            element.Id == name || element is IHtmlElement && element.GetAttribute("name") == name);

        internal static bool IsIndex(string key, out uint index) =>
            uint.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out index) && index != uint.MaxValue &&
            (key.Length == 1 || key[0] != '0');

        public override PropertyDescriptor? GetOwnProperty(string key)
        {
            if (IsIndex(key, out var index))
                return Item(index) is { } node ? PropertyDescriptor.Data(_host.Wrap(node), enumerable: true, configurable: true) : null;
            if (base.GetOwnProperty(key) is { } own) return own;
            if (_named && Prototype?.HasProperty(key) != true && NamedItem(key) is { } element)
                return PropertyDescriptor.Data(_host.Wrap(element), configurable: true);
            return null;
        }

        public override bool Set(string key, JsValue value, JsValue receiver) =>
            !IsIndex(key, out _) && base.Set(key, value, receiver);

        public override bool Delete(string key) =>
            IsIndex(key, out var index) ? Item(index) is null : base.Delete(key);

        public override IEnumerable<string> OwnPropertyKeys()
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var i = 0;
            foreach (var node in Nodes())
            {
                yield return (i++).ToString(CultureInfo.InvariantCulture);
                if (!_named || node is not IElement element) continue;
                if (element.Id is { Length: > 0 } id) names.Add(id);
                if (element is IHtmlElement && element.GetAttribute("name") is { Length: > 0 } name) names.Add(name);
            }
            foreach (var key in names)
                if (!IsIndex(key, out _) && Prototype?.HasProperty(key) != true && base.GetOwnProperty(key) is null) yield return key;
            foreach (var key in base.OwnPropertyKeys()) yield return key;
        }
    }
}
