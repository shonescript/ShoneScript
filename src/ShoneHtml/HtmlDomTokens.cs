using AngleSharp.Dom;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private JsObject _tokenListPrototype = null!;

    private sealed class DomTokens(IElement element, string attribute) : JsObject, ILiveScriptObject
    {
        public IElement Element => element;
        public string Attribute => attribute;
        public override string HostObjectTag => "DOMTokenList";
        public string Value => element.GetAttribute(attribute) ?? "";
        public StringComparer Comparer => attribute == "rel" ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        public List<string> Items => Value.Split([' ', '\t', '\f', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Distinct(Comparer).ToList();
        public override PropertyDescriptor? GetOwnProperty(string key) =>
            int.TryParse(key, out var index) && index >= 0 && key == index.ToString() && Items.ElementAtOrDefault(index) is { } item
                ? PropertyDescriptor.Data(JsValue.From(item), enumerable: true, configurable: true) : base.GetOwnProperty(key);
        public override IEnumerable<string> OwnPropertyKeys() => Items.Select((_, index) => index.ToString()).Concat(base.OwnPropertyKeys());
    }

    private void BindDomTokens()
    {
        var proto = _tokenListPrototype = new JsObject { Prototype = _engine.Prototype("Object") };
        Constructor("DOMTokenList", 0, _ => throw TypeError("Illegal constructor"), proto);
        static DomTokens List(JsValue e) => e.Data as DomTokens ?? throw TypeError("Expected a DOMTokenList");
        void Write(DomTokens list, string value) => SetReflectedString(list.Element, list.Attribute, value);
        Accessor(proto, "length", e => JsValue.From((double)List(e).Items.Count));
        Accessor(proto, "value", e => JsValue.From(List(e).Value), (e, v) => Write(List(e), v.ToJsString()));
        Method(proto, "toString", 0, (e, _) => JsValue.From(List(e).Value));
        Method(proto, "item", 1, (e, a) => NullableString(List(e).Items.ElementAtOrDefault((int)DomUnsignedLong(Arg(a, 0)))));
        Method(proto, "supports", 1, (e, a) => List(e).Attribute == "rel"
            ? JsValue.From(Arg(a, 0).ToJsString() is "preload" or "modulepreload" or "stylesheet" or "icon" or "manifest")
            : throw TypeError("This attribute has no supported tokens"));
        Method(proto, "contains", 1, (e, a) => JsValue.From(List(e).Items.Contains(Arg(a, 0).ToJsString(), List(e).Comparer)));
        foreach (var operation in new[] { "add", "remove", "toggle", "replace" })
            Method(proto, operation, operation == "replace" ? 2 : operation == "toggle" ? 1 : 0, (e, a) =>
            {
                var list = List(e);
                var items = list.Items;
                int Index(string token) => items.FindIndex(item => list.Comparer.Equals(item, token));
                var result = JsValue.Undefined;
                if (operation is "toggle" or "replace")
                {
                    var token = Token(Arg(a, 0));
                    var index = Index(token);
                    if (operation == "replace")
                    {
                        var next = Token(Arg(a, 1));
                        if (index < 0) return JsValue.From(false);
                        var duplicate = Index(next);
                        if (duplicate < 0 || duplicate == index) items[index] = next;
                        else items.RemoveAt(index);
                        result = JsValue.From(true);
                    }
                    else
                    {
                        var present = a.Length > 1 ? a[1].ToBoolean() : index < 0;
                        if (present == (index >= 0)) return JsValue.From(present);
                        if (present) items.Add(token); else items.RemoveAt(index);
                        result = JsValue.From(present);
                    }
                }
                else
                {
                    foreach (var token in a.Select(Token))
                    {
                        var index = Index(token);
                        if (operation == "add" && index < 0) items.Add(token);
                        if (operation == "remove" && index >= 0) items.RemoveAt(index);
                    }
                }
                if (items.Count != 0 || list.Element.HasAttribute(list.Attribute)) Write(list, string.Join(' ', items));
                return result;
            });
    }
}
