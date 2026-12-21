using System.Globalization;
using System.Runtime.CompilerServices;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private readonly JsObject _namedNodeMapPrototype = new();
    private JsObject _attrPrototype = null!;
    private readonly ConditionalWeakTable<IElement, NamedNodeMap> _attributeLists = new();
    // AngleSharp only supplies Attr.Owner while the attribute is attached.
    private readonly ConditionalWeakTable<IAttr, IDocument> _attributeDocuments = new();

    private void BindAttributes()
    {
        _attrPrototype = new JsObject { Prototype = _nodePrototype };
        _namedNodeMapPrototype.Prototype = _engine.Prototype("Object");
        Constructor("Attr", 0, _ => throw TypeError("Illegal constructor"), _attrPrototype);
        Constructor("NamedNodeMap", 0, _ => throw TypeError("Illegal constructor"), _namedNodeMapPrototype);

        Method(_documentPrototype, "createAttribute", 1, (e, a) => CreateAttribute(Document(e), a, namespaceAware: false));
        Method(_documentPrototype, "createAttributeNS", 2, (e, a) => CreateAttribute(Document(e), a, namespaceAware: true));

        Accessor(_attrPrototype, "name", e => JsValue.From(AttrNode(e).Name));
        Accessor(_attrPrototype, "localName", e => JsValue.From(AttrNode(e).LocalName));
        Accessor(_attrPrototype, "prefix", e => NullableString(AttrNode(e).Prefix));
        Accessor(_attrPrototype, "namespaceURI", e => NullableString(AttrNode(e).NamespaceUri));
        Accessor(_attrPrototype, "specified", _ => JsValue.From(true));
        Accessor(_attrPrototype, "ownerElement", e => Wrap(AttrNode(e).OwnerElement));
        Accessor(_attrPrototype, "ownerDocument", e =>
        {
            var attr = AttrNode(e);
            return Wrap(attr.Owner ?? (_attributeDocuments.TryGetValue(attr, out var document) ? document : null));
        });
        // All three setters must mutate this exact Attr, even when qualified names collide.
        foreach (var property in new[] { "value", "nodeValue", "textContent" })
            Accessor(_attrPrototype, property, e => JsValue.From(AttributeValue(AttrNode(e))), (e, v) =>
            {
                var attr = AttrNode(e);
                var value = property != "value" && v.Type == JsType.Null ? "" : v.ToJsString();
                CheckDomText(value, "Attribute value");
                attr.Value = value;
                if (attr.OwnerElement is { } owner) AttributeNodeChanged(owner, attr);
            });

        Accessor(_namedNodeMapPrototype, "length", e => JsValue.From((double)Map(e).Snapshot().Length));
        Method(_namedNodeMapPrototype, "item", 1, (e, a) =>
        {
            var index = DomUnsignedLong(Arg(a, 0));
            return Map(e).Item(index) is { } attr ? Wrap(attr) : JsValue.Null;
        });
        Method(_namedNodeMapPrototype, "getNamedItem", 1, (e, a) => Wrap(Map(e).Find(Arg(a, 0).ToJsString())));
        Method(_namedNodeMapPrototype, "getNamedItemNS", 2, (e, a) => Wrap(FindAttributeNS(Map(e).Owner, a)));
        Method(_namedNodeMapPrototype, "setNamedItem", 1, (e, a) => SetAttributeNode(Map(e).Owner, Arg(a, 0)));
        Method(_namedNodeMapPrototype, "setNamedItemNS", 1, (e, a) => SetAttributeNode(Map(e).Owner, Arg(a, 0)));
        Method(_namedNodeMapPrototype, "removeNamedItem", 1, (e, a) =>
        {
            var map = Map(e);
            return RemoveAttributeNode(map.Owner, map.Find(Arg(a, 0).ToJsString()));
        });
        Method(_namedNodeMapPrototype, "removeNamedItemNS", 2, (e, a) =>
        {
            var element = Map(e).Owner;
            return RemoveAttributeNode(element, FindAttributeNS(element, a));
        });

        Accessor(_elementPrototype, "attributes", e => JsValue.From(
            _attributeLists.GetValue(Element(e), element => new NamedNodeMap(this, element) { Prototype = _namedNodeMapPrototype })));
        Method(_elementPrototype, "getAttributeNode", 1, (e, a) => Wrap(FindAttribute(Element(e), Arg(a, 0).ToJsString())));
        Method(_elementPrototype, "getAttributeNodeNS", 2, (e, a) => Wrap(FindAttributeNS(Element(e), a)));
        Method(_elementPrototype, "hasAttributeNS", 2, (e, a) => JsValue.From(FindAttributeNS(Element(e), a) is not null));
        Method(_elementPrototype, "getAttributeNS", 2, (e, a) =>
            FindAttributeNS(Element(e), a) is { } attr ? JsValue.From(AttributeValue(attr)) : JsValue.Null);
        Method(_elementPrototype, "setAttributeNS", 3, (e, a) =>
        {
            var element = Element(e);
            var ns = AttributeNamespace(Arg(a, 0));
            var name = Arg(a, 1).ToJsString();
            var value = Arg(a, 2).ToJsString();
            if (ns is not null) CheckDomText(ns, "Namespace URI");
            CheckDomText(name, "Attribute name");
            CheckDomText(value, "Attribute value");
            try { SetAttributeFromNode(element, name, value, ns); }
            catch (DomException error) { throw DomCreationError(error); }
            return JsValue.Undefined;
        });
        Method(_elementPrototype, "removeAttributeNS", 2, (e, a) =>
        {
            var element = Element(e);
            if (FindAttributeNS(element, a) is { } attr) RemoveAttributeNode(element, attr);
            return JsValue.Undefined;
        });
        Method(_elementPrototype, "setAttributeNode", 1, (e, a) => SetAttributeNode(Element(e), Arg(a, 0)));
        Method(_elementPrototype, "setAttributeNodeNS", 1, (e, a) => SetAttributeNode(Element(e), Arg(a, 0)));
        Method(_elementPrototype, "removeAttributeNode", 1, (e, a) => RemoveAttributeNode(Element(e), AttrNode(Arg(a, 0))));
    }

    private JsValue CreateAttribute(IDocument document, JsValue[] args, bool namespaceAware)
    {
        var index = namespaceAware ? 1 : 0;
        if (args.Length <= index) throw TypeError("Expected an attribute name");
        var ns = namespaceAware ? AttributeNamespace(args[0]) : null;
        var name = args[index].ToJsString();
        if (ns is not null) CheckDomText(ns, "Namespace URI");
        CheckDomText(name, "Attribute name");
        if (!namespaceAware && document is IHtmlDocument) name = HtmlAttributeName(name);
        try
        {
            var attr = namespaceAware ? document.CreateAttribute(ns, name) : document.CreateAttribute(name);
            _attributeDocuments.Add(attr, document);
            return Wrap(AccountNode(attr));
        }
        catch (DomException error) { throw new JsException(NewDomException(error.Name + "Error", error.Message)); }
    }

    private static string HtmlAttributeName(string name) => name.AsSpan().IndexOfAnyInRange('A', 'Z') < 0 ? name :
        string.Create(name.Length, name, static (result, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                result[i] = char.IsAsciiLetterUpper(source[i]) ? char.ToLowerInvariant(source[i]) : source[i];
        });

    private static IAttr? FindAttribute(IElement element, string name) =>
        element.Attributes.GetNamedItem(element is IHtmlElement { Owner: IHtmlDocument } ? HtmlAttributeName(name) : name);

    private static string? AttributeNamespace(JsValue value) => NamespaceUri(value) is { Length: > 0 } ns ? ns : null;

    private static IAttr? FindAttributeNS(IElement element, JsValue[] args) =>
        FindAttributeNS(element, AttributeNamespace(Arg(args, 0)), Arg(args, 1).ToJsString());

    private static IAttr? FindAttributeNS(IElement element, string? ns, string local) =>
        element.Attributes.FirstOrDefault(attr => attr.LocalName == local && attr.NamespaceUri == ns);

    private static IAttr AttrNode(JsValue receiver) =>
        (receiver.Data as NodeObject)?.Node as IAttr ?? throw TypeError("Expected an Attr");

    private static NamedNodeMap Map(JsValue receiver) =>
        receiver.Data as NamedNodeMap ?? throw TypeError("Expected a NamedNodeMap");

    private static IAttr[] Attributes(IElement element) => [.. element.Attributes];

    private string AttributeValue(IAttr attr) => attr is { NamespaceUri: null, LocalName: "style", OwnerElement: { } owner }
        ? AuthorStyle(owner) : attr.Value;

    private JsValue SetAttributeNode(IElement element, JsValue value)
    {
        var attr = AttrNode(value);
        if (attr.OwnerElement == element) return value;
        if (attr.OwnerElement is not null)
            throw new JsException(NewDomException("InUseAttributeError", "Attribute already belongs to another element"));
        // AngleSharp's direct replacement leaves the old Attr owned and impossible to reuse.
        var replaced = FindAttributeNS(element, attr.NamespaceUri, attr.LocalName);
        if (replaced is not null) element.RemoveAttribute(replaced.NamespaceUri, replaced.LocalName);
        element.Attributes.SetNamedItemWithNamespaceUri(attr);
        if (replaced is not null && element.Owner is { } document) _attributeDocuments.AddOrUpdate(replaced, document);
        AttributeNodeChanged(element, attr);
        return Wrap(replaced);
    }

    private JsValue RemoveAttributeNode(IElement element, IAttr? attr)
    {
        if (attr is null || attr.OwnerElement != element)
            throw new JsException(NewDomException("NotFoundError", "Attribute is not owned by this element"));
        element.RemoveAttribute(attr.NamespaceUri, attr.LocalName);
        AttributeNodeChanged(element, attr, removed: true);
        return Wrap(attr);
    }

    private void AttributeNodeChanged(IElement element, IAttr attr, bool removed = false)
    {
        if (element.Owner is { } document) _attributeDocuments.AddOrUpdate(attr, document);
        if (attr.NamespaceUri is null)
        {
            if (!removed && attr.Name == "style") OnAuthorStyleSet(element, attr.Value);
            OnPlainAttributeChanged(element, attr.Name, removed);
        }
        MarkDomDirty(element, attr.Name);
    }

    private void SetAttributeFromNode(IElement element, string name, string value, string? namespaceUri = null)
    {
        if (namespaceUri is null or "")
        {
            if (name.Equals("style", StringComparison.OrdinalIgnoreCase))
            {
                SetStyle(element, value);
                return;
            }
            element.SetAttribute(name, value);
            OnPlainAttributeChanged(element, name);
        }
        else element.SetAttribute(namespaceUri, name, value);
        MarkDomDirty(element, name);
    }

    private void OnPlainAttributeChanged(IElement element, string name, bool removed = false)
    {
        if (removed && name.Equals("style", StringComparison.OrdinalIgnoreCase)) OnAuthorStyleSet(element, "");
        ResetCanvasDimension(element, name);
        if (element is IHtmlImageElement image)
        {
            if (name.Equals("src", StringComparison.OrdinalIgnoreCase)) UpdateImageSource(image);
            else if (name.Equals("loading", StringComparison.OrdinalIgnoreCase)) OnImageLoadingChanged(image);
        }
    }

    private sealed class NamedNodeMap(HtmlScriptHost host, IElement element) : JsObject, ILiveScriptObject
    {
        public override string HostObjectTag => "NamedNodeMap";
        public IElement Owner => element;
        public IAttr[] Snapshot() => Attributes(element);

        public IAttr? Item(uint index)
        {
            var attributes = Snapshot();
            return index < (uint)attributes.Length ? attributes[(int)index] : null;
        }

        public IAttr? Find(string name) => FindAttribute(element, name);

        private static bool IsIndex(string key, out uint index) =>
            uint.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out index) && index != uint.MaxValue &&
            (key.Length == 1 || key[0] != '0');

        public override PropertyDescriptor? GetOwnProperty(string key)
        {
            if (IsIndex(key, out var index))
                return Item(index) is { } attr ? PropertyDescriptor.Data(host.Wrap(attr), enumerable: true, configurable: true) : null;
            if (base.GetOwnProperty(key) is { } own) return own;
            if (Prototype?.HasProperty(key) != true && Find(key) is { } named)
                return PropertyDescriptor.Data(host.Wrap(named), enumerable: true, configurable: true);
            return null;
        }

        public override IEnumerable<string> OwnPropertyKeys()
        {
            var attributes = Snapshot();
            for (var i = 0; i < attributes.Length; i++) yield return i.ToString(CultureInfo.InvariantCulture);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var attr in attributes)
                if (seen.Add(attr.Name)) yield return attr.Name;
            foreach (var key in base.OwnPropertyKeys()) yield return key;
        }
    }
}
