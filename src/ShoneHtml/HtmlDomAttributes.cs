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

    private void BindAttributes()
    {
        _attrPrototype = new JsObject { Prototype = _nodePrototype };
        _namedNodeMapPrototype.Prototype = _engine.Prototype("Object");
        Constructor("Attr", 0, _ => throw TypeError("Illegal constructor"), _attrPrototype);
        Constructor("NamedNodeMap", 0, _ => throw TypeError("Illegal constructor"), _namedNodeMapPrototype);

        Accessor(_attrPrototype, "name", e => JsValue.From(AttrNode(e).Name));
        Accessor(_attrPrototype, "localName", e => JsValue.From(AttrNode(e).LocalName));
        Accessor(_attrPrototype, "prefix", e => NullableString(AttrNode(e).Prefix));
        Accessor(_attrPrototype, "namespaceURI", e => NullableString(AttrNode(e).NamespaceUri));
        Accessor(_attrPrototype, "specified", _ => JsValue.From(true));
        Accessor(_attrPrototype, "ownerElement", e => Wrap(AttrNode(e).OwnerElement));
        Accessor(_attrPrototype, "value", e =>
        {
            var attr = AttrNode(e);
            return JsValue.From(attr.OwnerElement?.GetAttribute(attr.Name) ?? attr.Value);
        }, (e, v) =>
        {
            var attr = AttrNode(e);
            var value = v.Type == JsType.Null ? "" : v.ToJsString();
            if (Renderer is not null) CheckDomText(value, "Attribute value");
            attr.Value = value;
            if (attr.OwnerElement is not { } owner) return;
            SetAttributeFromNode(owner, attr.Name, value, attr.NamespaceUri);
        });

        Accessor(_namedNodeMapPrototype, "length", e => JsValue.From((double)Map(e).Snapshot().Length));
        Method(_namedNodeMapPrototype, "item", 1, (e, a) =>
        {
            var index = DomUnsignedLong(Arg(a, 0));
            return Map(e).Item(index) is { } attr ? Wrap(attr) : JsValue.Null;
        });
        Method(_namedNodeMapPrototype, "getNamedItem", 1, (e, a) => Wrap(Map(e).Find(Arg(a, 0).ToJsString())));
        Method(_namedNodeMapPrototype, "getNamedItemNS", 2, (e, a) =>
        {
            var ns = a.Length > 0 && a[0].Type is not (JsType.Null or JsType.Undefined) ? a[0].ToJsString() : null;
            return Wrap(Map(e).Find(Arg(a, 1).ToJsString(), ns, namespaceAware: true));
        });
        Method(_namedNodeMapPrototype, "setNamedItem", 2, (e, a) => Map(e).Set(Arg(a, 0), namespaceCheck: false));
        Method(_namedNodeMapPrototype, "setNamedItemNS", 2, (e, a) => Map(e).Set(Arg(a, 0), namespaceCheck: true));
        Method(_namedNodeMapPrototype, "removeNamedItem", 1, (e, a) => Map(e).Remove(Arg(a, 0).ToJsString(), null, namespaceAware: false));
        Method(_namedNodeMapPrototype, "removeNamedItemNS", 2, (e, a) =>
        {
            var ns = a.Length > 0 && a[0].Type is not (JsType.Null or JsType.Undefined) ? a[0].ToJsString() : null;
            return Map(e).Remove(Arg(a, 1).ToJsString(), ns, namespaceAware: true);
        });

        Accessor(_elementPrototype, "attributes", e => JsValue.From(
            _attributeLists.GetValue(Element(e), element => new NamedNodeMap(this, element) { Prototype = _namedNodeMapPrototype })));
        Method(_elementPrototype, "getAttributeNode", 1, (e, a) =>
        {
            var element = Element(e);
            var name = Arg(a, 0).ToJsString();
            return Wrap(element.Attributes.FirstOrDefault(attr => attr.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
        });
        Method(_elementPrototype, "getAttributeNodeNS", 2, (e, a) => Wrap(FindAttributeNS(Element(e), a)));
        Method(_elementPrototype, "hasAttributeNS", 2, (e, a) => JsValue.From(FindAttributeNS(Element(e), a) is not null));
        Method(_elementPrototype, "getAttributeNS", 2, (e, a) =>
        {
            var element = Element(e);
            var attr = FindAttributeNS(element, a);
            return NullableString(attr is { NamespaceUri: null, LocalName: "style" } ? AuthorStyle(element) : attr?.Value);
        });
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
            if (FindAttributeNS(element, a) is { } attr && element.RemoveAttribute(attr.NamespaceUri, attr.LocalName))
            {
                if (attr.NamespaceUri is null) OnPlainAttributeChanged(element, attr.Name, removed: true);
                MarkDomDirty(element, attr.Name);
            }
            return JsValue.Undefined;
        });
        Method(_elementPrototype, "setAttributeNode", 2, (e, a) => SetAttributeNode(Element(e), Arg(a, 0)));
        Method(_elementPrototype, "setAttributeNodeNS", 2, (e, a) => SetAttributeNode(Element(e), Arg(a, 0)));
        Method(_elementPrototype, "removeAttributeNode", 1, (e, a) =>
        {
            var element = Element(e);
            var value = Arg(a, 0);
            var attr = value.Data is NodeObject { Node: IAttr node } ? node : throw TypeError("Expected an Attr");
            var existing = element.Attributes.FirstOrDefault(item => item.Name.Equals(attr.Name, StringComparison.OrdinalIgnoreCase))
                ?? throw new JsException(Error("NotFoundError", "Attribute is not owned by this element"));
            element.RemoveAttribute(existing.Name);
            MarkDomDirty(element, existing.Name);
            return value;
        });
    }

    private static string? AttributeNamespace(JsValue value) => NamespaceUri(value) is { Length: > 0 } ns ? ns : null;

    private static IAttr? FindAttributeNS(IElement element, JsValue[] args)
    {
        var ns = AttributeNamespace(Arg(args, 0));
        var local = Arg(args, 1).ToJsString();
        return element.Attributes.FirstOrDefault(attr => attr.LocalName == local && attr.NamespaceUri == ns);
    }

    private static IAttr AttrNode(JsValue receiver) =>
        (receiver.Data as NodeObject)?.Node as IAttr ?? throw TypeError("Expected an Attr");

    private static NamedNodeMap Map(JsValue receiver) =>
        receiver.Data as NamedNodeMap ?? throw TypeError("Expected a NamedNodeMap");

    private static IAttr[] Attributes(IElement element) => [.. element.Attributes];

    private JsValue SetAttributeNode(IElement element, JsValue value)
    {
        var attr = AttrNode(value);
        var existing = Attributes(element).FirstOrDefault(item => item.Name.Equals(attr.Name, StringComparison.OrdinalIgnoreCase) &&
            (attr.NamespaceUri is null ? item.NamespaceUri is null : item.NamespaceUri == attr.NamespaceUri));
        SetAttributeFromNode(element, attr.Name, attr.Value, attr.NamespaceUri);
        return existing is null ? JsValue.Null : Wrap(existing);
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
        public IAttr[] Snapshot() => Attributes(element);

        public IAttr? Item(uint index)
        {
            var attributes = Snapshot();
            return index < (uint)attributes.Length ? attributes[(int)index] : null;
        }

        public IAttr? Find(string name, string? namespaceUri = null, bool namespaceAware = false)
        {
            foreach (var attr in Snapshot())
            {
                if (namespaceAware
                    ? attr.LocalName == name && attr.NamespaceUri == namespaceUri
                    : attr.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return attr;
            }
            return null;
        }

        public JsValue Set(JsValue value, bool namespaceCheck)
        {
            var attr = AttrNode(value);
            var existing = namespaceCheck ? Find(attr.LocalName, attr.NamespaceUri, namespaceAware: true) : Find(attr.Name);
            host.SetAttributeFromNode(element, attr.Name, attr.Value, attr.NamespaceUri);
            return existing is null ? JsValue.Null : host.Wrap(existing);
        }

        public JsValue Remove(string name, string? namespaceUri, bool namespaceAware)
        {
            var existing = Find(name, namespaceUri, namespaceAware) ?? throw new JsException(Error("NotFoundError", "Attribute not found"));
            element.RemoveAttribute(existing.Name);
            host.MarkDomDirty(element, existing.Name);
            return host.Wrap(existing);
        }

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
