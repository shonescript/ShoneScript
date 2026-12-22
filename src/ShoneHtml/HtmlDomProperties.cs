using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AwAUI.Css.Introspection;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private readonly ConditionalWeakTable<IElement, ElementProperties> _properties = new();
    private readonly ConditionalWeakTable<IElement, ScrollPosition> _elementScroll = new();
    private string _readyState = "loading";

    // Node's parent is EventTarget, not Object. Plain records must not advertise listener APIs.
    private JsObject NewObject() => new() { Prototype = _engine.Prototype("Object") };
    private StandaloneEventTarget NewEventTarget() => new() { Prototype = _eventTargetPrototype };
    private JsArray NewArray() => new() { Prototype = _engine.Prototype("Array") };

    private static bool EqualNodes(INode left, INode right)
    {
        // Compare descendants in tree order without recursing on the CLR stack.
        var root = left;
        while (true)
        {
            Interpreter.ChargeNativeWork(1);
            if (left.NodeType != right.NodeType || left.NodeValue != right.NodeValue) return false;
            if (left is IElement a && right is IElement b)
            {
                if (a.NamespaceUri != b.NamespaceUri || a.LocalName != b.LocalName || a.Prefix != b.Prefix ||
                    a.Attributes.Length != b.Attributes.Length) return false;
                foreach (var attr in a.Attributes)
                {
                    Interpreter.ChargeNativeWork(1);
                    if (b.GetAttribute(attr.NamespaceUri, attr.LocalName) != attr.Value) return false;
                }
            }
            else if (left is IAttr x && right is IAttr y)
            {
                if (x.NamespaceUri != y.NamespaceUri || x.LocalName != y.LocalName || x.Value != y.Value) return false;
            }
            else if (left is IDocumentType d && right is IDocumentType e)
            {
                if (d.Name != e.Name || d.PublicIdentifier != e.PublicIdentifier || d.SystemIdentifier != e.SystemIdentifier) return false;
            }
            else if (left.NodeName != right.NodeName) return false;

            if (left.FirstChild is { } child)
            {
                if (right.FirstChild is not { } other) return false;
                left = child;
                right = other;
                continue;
            }
            if (right.FirstChild is not null) return false;
            while (left != root && left.NextSibling is null)
            {
                if (right.NextSibling is not null) return false;
                left = left.Parent!;
                right = right.Parent!;
            }
            if (left == root) return true;
            if (right.NextSibling is not { } next) return false;
            left = left.NextSibling!;
            right = next;
        }
    }

    // AngleSharp uppercases XHTML tag names even when their owner is an XML document.
    private static string DomNodeName(INode node) => node is IHtmlElement { Owner: DetachedXmlDocument } element
        ? element.Prefix is { } prefix ? $"{prefix}:{element.LocalName}" : element.LocalName
        : node.NodeName;

    private void BindDomProperties()
    {
        Accessor(_nodePrototype, "nodeType", e => JsValue.From((double)Node(e).NodeType));
        Accessor(_nodePrototype, "nodeName", e => JsValue.From(DomNodeName(Node(e))));
        Accessor(_nodePrototype, "nodeValue", e => NullableString(Node(e).NodeValue), (e, v) =>
        {
            var node = Node(e);
            var value = v.Type == JsType.Null ? "" : v.ToJsString();
            if (node is IAttr { OwnerElement: { } owner } attr)
                SetAttributeFromNode(owner, attr.Name, value, attr.NamespaceUri);
            else
            {
                node.NodeValue = value;
                MarkDomDirty(node);
            }
        });
        Accessor(_nodePrototype, "ownerDocument", e => Node(e) is IDocument ? JsValue.Null : Wrap(Node(e).Owner));
        Method(_nodePrototype, "hasChildNodes", 0, (e, _) => JsValue.From(Node(e).FirstChild is not null));
        Method(_nodePrototype, "compareDocumentPosition", 1, (e, a) =>
            JsValue.From((double)Node(e).CompareDocumentPosition(Node(Arg(a, 0)))));
        Method(_nodePrototype, "isSameNode", 1, (e, a) => JsValue.From(ReferenceEquals(Node(e), (Arg(a, 0).Data as NodeObject)?.Node)));
        Method(_nodePrototype, "isEqualNode", 1, (e, a) =>
        {
            var node = Node(e);
            if (a.Length == 0) throw TypeError("Expected a node or null");
            if (AbstractOperations.IsNullish(a[0])) return JsValue.From(false);
            var other = Node(a[0]);
            return JsValue.From(ReferenceEquals(node, other) || EqualNodes(node, other));
        });
        Method(_nodePrototype, "getRootNode", 0, (e, a) => Wrap(TreeRoot(Node(e),
            Arg(a, 0).Data is JsObject options && options.Get("composed").ToBoolean())));
        Accessor(_nodePrototype, "firstChild", e => Wrap(Node(e).FirstChild));
        Accessor(_nodePrototype, "lastChild", e => Wrap(Node(e).LastChild));
        Accessor(_nodePrototype, "nextSibling", e => Wrap(Node(e).NextSibling));
        Accessor(_nodePrototype, "previousSibling", e => Wrap(Node(e).PreviousSibling));
        BindDomCollections();
        Accessor(_nodePrototype, "isConnected", e => JsValue.From(TreeRoot(Node(e), true) is IDocument));
        Method(_nodePrototype, "contains", 1, (e, a) =>
        {
            if (Arg(a, 0).Type == JsType.Null) return JsValue.From(false);
            var ancestor = Node(e);
            for (INode? node = Node(Arg(a, 0)); node is not null; node = node.Parent)
                if (ReferenceEquals(node, ancestor)) return JsValue.From(true);
            return JsValue.From(false);
        });
        Method(_nodePrototype, "insertBefore", 2, (e, a) =>
        {
            var child = Node(Arg(a, 0));
            CheckInsert(Node(e), child);
            var previous = child.Parent;
            var changes = CustomCandidates(child);
            Node(e).InsertBefore(child, Arg(a, 1).Type is JsType.Null or JsType.Undefined ? null : Node(Arg(a, 1)));
            ReactToTreeChange(changes);
            MarkDomDirty(previous);
            MarkDomDirty(Node(e));
            return Wrap(child);
        });
        Method(_nodePrototype, "replaceChild", 2, (e, a) =>
        {
            var old = Node(Arg(a, 1));
            var child = Node(Arg(a, 0));
            CheckInsert(Node(e), child);
            var previous = child.Parent;
            var changes = CustomCandidates(old, child);
            Node(e).ReplaceChild(child, old);
            ReactToTreeChange(changes);
            MarkDomDirty(previous);
            MarkDomDirty(Node(e));
            return Wrap(old);
        });
        Method(_nodePrototype, "cloneNode", 1, (e, a) => Wrap(AccountNode(Node(e).Clone(Arg(a, 0).ToBoolean()))));
        Accessor(_elementPrototype, "localName", e => JsValue.From(Element(e).LocalName));
        Accessor(_elementPrototype, "namespaceURI", e => NullableString(Element(e).NamespaceUri));
        Accessor(_elementPrototype, "prefix", e => NullableString(Element(e).Prefix));
        Accessor(_elementPrototype, "nextElementSibling", e => Wrap(Element(e).NextElementSibling));
        Accessor(_elementPrototype, "previousElementSibling", e => Wrap(Element(e).PreviousElementSibling));
        Accessor(_elementPrototype, "innerHTML", e => JsValue.From(Element(e).InnerHtml), (e, v) =>
        {
            var previous = CustomChildren(Element(e));
            SetInnerHtml(Element(e), v.Type == JsType.Null ? "" : v.ToJsString());
            ReactToReplacement(Element(e), previous);
            MarkDomDirty(Element(e));
        }, configurable: true);
        Accessor(_elementPrototype, "outerHTML", e => JsValue.From(Element(e).OuterHtml),
            (e, v) => SetOuterHtml(Element(e), v.Type == JsType.Null ? "" : v.ToJsString()));
        Accessor(_elementPrototype, "hidden", e => JsValue.From(Element(e).HasAttribute("hidden")),
            (e, v) => SetBooleanAttribute(Element(e), "hidden", v));
        Accessor(_elementPrototype, "open", e => Element(e) is IHtmlDetailsElement details
            ? JsValue.From(details.HasAttribute("open")) : JsValue.Undefined, (e, v) =>
        {
            if (Element(e) is IHtmlDetailsElement details) SetBooleanAttribute(details, "open", v);
        });
        Accessor(_elementPrototype, "classList", e => JsValue.From(Properties(Element(e)).Classes));
        Accessor(_htmlElementPrototype, "dataset", e => JsValue.From(Properties(Element(e)).Dataset));
        Accessor(_elementPrototype, "style", e => JsValue.From(Properties(Element(e)).Style), (e, v) => SetStyle(Element(e), v.ToJsString()));
        Method(_elementPrototype, "matches", 1, (e, a) => JsValue.From(Element(e).Matches(Arg(a, 0).ToJsString())));
        Method(_elementPrototype, "getBoundingClientRect", 0, (e, _) => JsValue.From(RectObject(ElementRect(Element(e)))));
        Method(_elementPrototype, "getClientRects", 0, (e, _) =>
        {
            var element = Element(e);
            var rects = NewArray();
            if (_page.Document.Contains(element) && !element.HasAttribute("hidden") &&
                _page.GetScriptStyle(element).GetValueOrDefault("display") != "none")
                rects.Add(JsValue.From(RectObject(ElementRect(element))));
            Method(rects, "item", 1, (_, args) => Arg(args, 0).ToNumber() == 0 && rects.Length > 0
                ? rects.Get("0") : JsValue.Null);
            return JsValue.From(rects);
        });
        Method(_elementPrototype, "closest", 1, (e, a) => Wrap(Element(e).Closest(Arg(a, 0).ToJsString())));
        Method(_elementPrototype, "hasAttribute", 1, (e, a) =>
        {
            var element = Element(e);
            var name = Arg(a, 0).ToJsString();
            return JsValue.From(element.Owner is DetachedXmlDocument ? FindAttribute(element, name) is not null : element.HasAttribute(name));
        });
        Method(_elementPrototype, "hasAttributes", 0, (e, _) => JsValue.From(Element(e).Attributes.Length != 0));
        Method(_elementPrototype, "getAttributeNames", 0, (e, _) =>
        {
            var names = NewArray();
            foreach (var attribute in Element(e).Attributes) names.Add(JsValue.From(attribute.Name));
            return JsValue.From(names);
        });
        Accessor(_elementPrototype, "clientLeft", e => JsValue.From(_page.ClientBorder(Element(e), horizontal: true)));
        Accessor(_elementPrototype, "clientTop", e => JsValue.From(_page.ClientBorder(Element(e), horizontal: false)));
        Accessor(_htmlElementPrototype, "offsetParent", e => Wrap(_page.OffsetParent(Element(e))));
        Accessor(_htmlElementPrototype, "offsetLeft", e => JsValue.From(_page.ElementOffset(Element(e), horizontal: true)));
        Accessor(_htmlElementPrototype, "offsetTop", e => JsValue.From(_page.ElementOffset(Element(e), horizontal: false)));
        Accessor(_htmlElementPrototype, "offsetWidth", e => JsValue.From(Math.Round(ElementRect(Element(e)).Width)));
        Accessor(_htmlElementPrototype, "offsetHeight", e => JsValue.From(Math.Round(ElementRect(Element(e)).Height)));
        Method(_elementPrototype, "querySelectorAll", 1, (e, a) =>
        {
            var matches = Element(e).QuerySelectorAll(Arg(a, 0).ToJsString()).ToArray();
            return NodeList(() => matches);
        });
        Method(_elementPrototype, "focus", 0, (e, _) =>
        {
            var element = Element(e);
            if (element.Owner == _page.Document) _page.SetFocusedElement(element);
            return JsValue.Undefined;
        });
        Method(_elementPrototype, "blur", 0, (e, _) =>
        {
            if (ReferenceEquals(Element(e), _page.FocusedElement)) _page.SetFocusedElement(null);
            return JsValue.Undefined;
        });
        Accessor(_documentPrototype, "head", e => Wrap(Document(e).Head));
        Accessor(_documentPrototype, "doctype", e => Wrap(Document(e).Doctype));
        Accessor(_documentPrototype, "cookie", _ => JsValue.From(_page.Browser is { } browser && _page.Address is { } address
            ? browser.Resources.GetScriptCookieHeader(address) : ""), (_, value) =>
        {
            if (_page.Browser is { } browser && _page.Address is { } address)
                browser.Resources.SetCookie(address, value.ToJsString());
        });
        Accessor(_documentPrototype, "referrer", e => JsValue.From(Document(e).Referrer ?? ""));
        Method(_documentPrototype, "hasFocus", 0, (e, _) => JsValue.From(Document(e) == _page.Document && _page.FocusedElement is not null));
        Method(_documentPrototype, "createComment", 1, (e, a) =>
        {
            var text = Arg(a, 0).ToJsString();
            CheckDomText(text, "Comment");
            return Wrap(AccountNode(Document(e).CreateComment(text)));
        });
        Accessor(_documentPrototype, "defaultView", e => DefaultView(Document(e)));
        Accessor(_documentPrototype, "activeElement", e => Wrap(Document(e) == _page.Document ? _page.FocusedElement ?? _page.Document.Body : Document(e).Body));
        Accessor(_documentPrototype, "scrollingElement", e => Wrap(Document(e).DocumentElement ?? Document(e).Body));
        BindScrollProperties(_documentPrototype, e => Document(e) == _page.Document ? _page.GetLayoutMetrics() : default,
            (e, x, y) => { if (Document(e) == _page.Document) SetPageScroll(x, y); });
        Accessor(_documentPrototype, "readyState", e => JsValue.From(Document(e) == _page.Document ? _readyState : "complete"));
        Accessor(_documentPrototype, "URL", e => JsValue.From(DocumentUrl(Document(e))));
        Accessor(_nodePrototype, "baseURI", e =>
        {
            var document = Node(e) as IDocument ?? Node(e).Owner!;
            return JsValue.From(DocumentBaseAddress(document)?.AbsoluteUri ?? DocumentUrl(document));
        });
        Method(_documentPrototype, "querySelectorAll", 1, (e, a) =>
        {
            var matches = Document(e).QuerySelectorAll(Arg(a, 0).ToJsString()).ToArray();
            return NodeList(() => matches);
        });
        Method(_documentPrototype, "elementFromPoint", 2, (e, a) => Document(e) == _page.Document
            ? Wrap(_page.ElementsFromPoint(Arg(a, 0).ToNumber(), Arg(a, 1).ToNumber()).FirstOrDefault()) : JsValue.Null);
        Method(_documentPrototype, "elementsFromPoint", 2, (e, a) =>
        {
            var elements = Document(e) == _page.Document
                ? _page.ElementsFromPoint(Arg(a, 0).ToNumber(), Arg(a, 1).ToNumber()) : Array.Empty<IElement>();
            var result = NewArray();
            foreach (var element in elements) result.Add(Wrap(element));
            return JsValue.From(result);
        });
        Method(_documentPrototype, "createDocumentFragment", 0, (e, _) => Wrap(AccountNode(Document(e).CreateDocumentFragment())));
        Method(_documentPrototype, "createElementNS", 2, (e, a) => WrapCreatedElement(AccountNode(CreateNamespacedElement(Document(e), NamespaceUri(Arg(a, 0)), Arg(a, 1).ToJsString()))));
        BindFormProperties();
        BindImage();
        BindScrollProperties(_elementPrototype, e => ScrollElementMetrics(Element(e)), (e, x, y) => SetElementScroll(Element(e), x, y));
        Method(_elementPrototype, "scrollTo", 0, (e, args) => Scroll(args, relative: false, Element(e)));
        _elementPrototype.DefineOwnProperty("scroll", _elementPrototype.GetOwnProperty("scrollTo")!);
        Method(_elementPrototype, "scrollBy", 0, (e, args) => Scroll(args, relative: true, Element(e)));
    }

    private HtmlDomRect ElementRect(IElement element) => element.Owner == _page.Document ? _page.GetBoundingClientRect(element) : default;

    internal sealed class RectSnapshot(HtmlDomRect rect) : JsObject
    {
        internal HtmlDomRect Rect { get; } = rect;
    }

    private JsObject RectObject(HtmlDomRect rect)
    {
        var result = new RectSnapshot(rect) { Prototype = _engine.Prototype("Object") };
        foreach (var (name, value) in new[] { ("x", rect.X), ("y", rect.Y), ("top", rect.Top), ("right", rect.Right),
            ("bottom", rect.Bottom), ("left", rect.Left), ("width", rect.Width), ("height", rect.Height) })
            Accessor(result, name, _ => JsValue.From(value));
        Method(result, "toJSON", 0, (_, _) => JsValue.From(RectObject(rect)));
        return result;
    }

    private void BindScrollProperties(JsObject target, Func<JsValue, HtmlLayoutMetrics> metrics, Action<JsValue, double, double> set)
    {
        Accessor(target, "scrollLeft", e => JsValue.From(metrics(e).ScrollX), (e, value) =>
        {
            var current = metrics(e); set(e, value.ToNumber(), current.ScrollY);
        }, configurable: true);
        Accessor(target, "scrollTop", e => JsValue.From(metrics(e).ScrollY), (e, value) =>
        {
            var current = metrics(e); set(e, current.ScrollX, value.ToNumber());
        }, configurable: true);
        Accessor(target, "scrollWidth", e => JsValue.From(metrics(e).EffectiveContentWidth));
        Accessor(target, "scrollHeight", e => JsValue.From(metrics(e).EffectiveContentHeight));
        Accessor(target, "clientWidth", e => JsValue.From(metrics(e).Width));
        Accessor(target, "clientHeight", e => JsValue.From(metrics(e).Height));
    }

    private HtmlLayoutMetrics ScrollElementMetrics(IElement element)
    {
        if (element.Owner != _page.Document) return default;
        var metrics = _page.GetLayoutMetrics();
        if (element.LocalName is "html" or "body")
        {
            if (_page.Browser is not null || _page.ScrollSurface is not null) return metrics;
            var position = _elementScroll.GetOrCreateValue(element);
            return metrics with { ScrollX = position.X, ScrollY = position.Y };
        }
        var rect = _page.GetBoundingClientRect(element);
        if (_page.NestedMetrics?.Invoke(element) is { } nested) return nested;
        var scrollWidth = Math.Max(rect.Width, _page.UsedLayout?.GetBox(element)?.ScrollWidth ?? 0);
        var offset = _elementScroll.GetOrCreateValue(element);
        return metrics with { Width = rect.Width, Height = rect.Height, ContentWidth = scrollWidth, ContentHeight = rect.Height, ScrollX = offset.X, ScrollY = offset.Y };
    }

    private void SetPageScroll(double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)) return;
        if (_page.ScrollSurface is { } scroll) scroll(x, y);
        else _page.Browser?.UpdateScroll(Math.Max(0, x), Math.Max(0, y));
        QueueGeometryObservation();
    }

    private void SetElementScroll(IElement element, double x, double y)
    {
        if (element.Owner != _page.Document || !double.IsFinite(x) || !double.IsFinite(y)) return;
        if (element.LocalName is "html" or "body") SetPageScroll(x, y);
        else _page.ScrollNested?.Invoke(element, x, y);
        var position = _elementScroll.GetOrCreateValue(element);
        position.X = Math.Max(0, x);
        position.Y = Math.Max(0, y);
    }

    private void BindFormProperties()
    {
        foreach (var name in new[] { "name", "placeholder", "htmlFor" }) AttributeProperty(name, name == "htmlFor" ? "for" : name);
        foreach (var name in new[] { "disabled", "required", "multiple", "readOnly" })
        {
            var attribute = name.ToLowerInvariant();
            Accessor(_elementPrototype, name, e => JsValue.From(Element(e).HasAttribute(attribute)), (e, v) => SetBooleanAttribute(Element(e), attribute, v));
        }
        Accessor(_elementPrototype, "type", e => Element(e) switch
        {
            IHtmlInputElement input => JsValue.From(input.Type),
            IHtmlButtonElement button => JsValue.From(button.Type),
            _ => JsValue.From(Element(e).GetAttribute("type") ?? "")
        }, (e, v) => { Element(e).SetAttribute("type", v.ToJsString()); MarkDomDirty(Element(e)); });
        Accessor(_elementPrototype, "value", e => NullableString(Element(e) switch
        {
            IHtmlInputElement input => input.Value,
            IHtmlSelectElement select => select.Value ?? "",
            IHtmlTextAreaElement textarea => textarea.Value,
            IHtmlButtonElement button => button.Value,
            IHtmlOptionElement option => option.Value,
            var element => element.GetAttribute("value") ?? ""
        }), (e, v) =>
        {
            var value = v.Type == JsType.Null ? "" : v.ToJsString();
            switch (Element(e))
            {
                case IHtmlInputElement input: input.Value = value; break;
                case IHtmlSelectElement select: select.Value = value; break;
                case IHtmlTextAreaElement textarea: textarea.Value = value; break;
                case IHtmlButtonElement button: button.Value = value; break;
                case IHtmlOptionElement option: option.Value = value; break;
                case var element: element.SetAttribute("value", value); break;
            }
            MarkDomDirty(Element(e));
        });
        Accessor(_elementPrototype, "checked", e => JsValue.From(Element(e) is IHtmlInputElement { IsChecked: true }), (e, v) =>
        {
            if (Element(e) is IHtmlInputElement input) { input.IsChecked = v.ToBoolean(); MarkDomDirty(input); }
        });
        Accessor(_elementPrototype, "selected", e => JsValue.From(Element(e) is IHtmlOptionElement { IsSelected: true }), (e, v) =>
        {
            if (Element(e) is IHtmlOptionElement option) { option.IsSelected = v.ToBoolean(); MarkDomDirty(option); }
        });
        Accessor(_elementPrototype, "selectedIndex", e => Element(e) is IHtmlSelectElement select ? JsValue.From((double)select.SelectedIndex) : JsValue.Undefined, (e, v) =>
        {
            if (Element(e) is IHtmlSelectElement select)
            {
                var selected = (int)v.ToNumber();
                for (var i = 0; i < select.Options.Length; i++) select.Options[i].IsSelected = i == selected;
                MarkDomDirty(select);
            }
        });
        Accessor(_elementPrototype, "options", e => Element(e) is IHtmlSelectElement select ? LiveCollection(select, "options", () => select.Options) : JsValue.Undefined);
        Accessor(_elementPrototype, "elements", e => Element(e) is IHtmlFormElement form ? LiveCollection(form, "elements", () => ListedControls(form)) : JsValue.Undefined);
        Method(_elementPrototype, "submit", 0, (e, args) => { if (Element(e) is IHtmlFormElement form && form.Owner == _page.Document) _ = _page.SubmitFormAsync(form, dispatch: false); return JsValue.Undefined; });
        Method(_elementPrototype, "requestSubmit", 0, (e, a) => { if (Element(e) is IHtmlFormElement form && form.Owner == _page.Document) _ = _page.SubmitFormAsync(form, Arg(a, 0).Data is NodeObject target ? target.Node as IElement : null); return JsValue.Undefined; });
        Method(_elementPrototype, "reset", 0, (e, _) =>
        {
            if (Element(e) is IHtmlFormElement form)
            {
                if (form.Owner == _page.Document) _page.ResetForm(form);
                else if (DispatchEvent(form, "reset")) form.Reset();
            }
            return JsValue.Undefined;
        });
    }

    private void SetBooleanAttribute(IElement element, string attribute, JsValue value)
    {
        if (value.ToBoolean()) element.SetAttribute(attribute, ""); else element.RemoveAttribute(attribute);
        MarkDomDirty(element, attribute);
    }

    private ElementProperties Properties(IElement element) => _properties.GetValue(element, e =>
    {
        var classes = new DomTokens(e, "class") { Prototype = _tokenListPrototype };
        var dataset = new DatasetObject(this, e) { Prototype = _engine.Prototype("Object") };
        var style = new InlineStyleObject(this, e) { Prototype = _engine.Prototype("Object") };
        Accessor(style, "cssText", _ => JsValue.From(AuthorStyle(e)), (_, v) => SetStyle(e, v.ToJsString()));
        Accessor(style, "length", _ => JsValue.From((double)style.Declarations().Count));
        Method(style, "item", 1, (_, a) =>
        {
            var index = (int)Arg(a, 0).ToNumber();
            var names = style.Declarations();
            return index >= 0 && index < names.Count ? JsValue.From(names[index]) : JsValue.From("");
        });
        Method(style, "getPropertyValue", 1, (_, a) => JsValue.From(style.GetValue(Arg(a, 0).ToJsString())));
        Method(style, "getPropertyPriority", 1, (_, a) => JsValue.From(style.GetPriority(Arg(a, 0).ToJsString())));
        Method(style, "setProperty", 2, (_, a) => { style.SetValue(Arg(a, 0).ToJsString(), Arg(a, 1).ToJsString(), a.Length > 2 ? a[2].ToJsString() : ""); return JsValue.Undefined; });
        Method(style, "removeProperty", 1, (_, a) =>
        {
            var name = Arg(a, 0).ToJsString();
            var previous = style.GetValue(name);
            style.SetValue(name, "", "");
            return JsValue.From(previous);
        });
        return new ElementProperties(classes, dataset, style);
    });

    private static string Token(JsValue value)
    {
        var token = value.ToJsString();
        return token.Length == 0 || token.IndexOfAny([' ', '\t', '\f', '\r', '\n']) >= 0 ? throw TypeError("Invalid class token") : token;
    }

    private void SetStyle(IElement element, string value)
    {
        if (!_waapiStyleWriting && _waapiElements.ContainsKey(element))
        {
            OnAuthorStyleSet(element, value);
            return;
        }
        if (element.GetAttribute("style") == value) return;
        element.SetAttribute("style", value);
        MarkDomDirty(element, "style");
    }

    private sealed record ElementProperties(JsObject Classes, JsObject Dataset, JsObject Style);
    private sealed class ScrollPosition { public double X; public double Y; }

    private sealed class DatasetObject(HtmlScriptHost host, IElement element) : JsObject, ILiveScriptObject
    {
        public override PropertyDescriptor? GetOwnProperty(string key) => base.GetOwnProperty(key) ??
            (element.GetAttribute(DataName(key)) is { } value ? PropertyDescriptor.Data(JsValue.From(value), writable: true, configurable: true, enumerable: true) : null);

        public override IEnumerable<string> OwnPropertyKeys() => base.OwnPropertyKeys().Concat(element.Attributes
            .Where(a => a.Name.StartsWith("data-", StringComparison.Ordinal)).Select(a => Camel(a.Name[5..]))).Distinct(StringComparer.Ordinal);

        public override bool Set(string key, JsValue value, JsValue receiver)
        {
            if (Enumerable.Range(0, key.Length - Math.Min(1, key.Length)).Any(i => key[i] == '-' && key[i + 1] is >= 'a' and <= 'z'))
                throw TypeError("Invalid dataset name");
            element.SetAttribute(DataName(key), value.ToJsString());
            host.MarkDomDirty(element);
            return true;
        }

        public override bool Delete(string key)
        {
            element.RemoveAttribute(DataName(key));
            host.MarkDomDirty(element);
            return true;
        }

        private static string DataName(string key) => "data-" + Keb(key);
    }

    private sealed class InlineStyleObject(HtmlScriptHost host, IElement element) : JsObject, ILiveScriptObject
    {
        // ShoneJs and both live-object proxies use HasProperty for `in`. CSS names are
        // shared capabilities, not own properties or declarations on every element.
        private static readonly FrozenDictionary<string, string> PropertyNames = BuildPropertyNames();

        private static FrozenDictionary<string, string> BuildPropertyNames()
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal) { ["cssFloat"] = "float" };
            foreach (var property in CssPropertyRegistry.All) Add(property.Name);
            // Additional HTML layout properties and common browser aliases absent from the registry.
            foreach (var name in new[]
            {
                "float", "clear", "columns", "column-count", "column-width", "column-fill", "offset-path", "offset-distance",
                "clip", "zoom", "writing-mode", "text-size-adjust", "-webkit-text-size-adjust", "-webkit-mask", "-webkit-mask-composite",
                "-webkit-filter", "-webkit-transition", "-webkit-animation", "-moz-user-select", "-ms-user-select",
                "-moz-transform", "-ms-transform", "-o-transform", "-webkit-transform-origin", "-moz-transform-origin",
                "-ms-transform-origin", "-o-transform-origin"
            }) Add(name);
            return names.ToFrozenDictionary(StringComparer.Ordinal);

            void Add(string name)
            {
                names[name] = names[Camel(name)] = name;
                if (name[0] == '-') names[Camel(name[1..])] = name; // WebkitTransform / webkitTransform, msTransform
            }
        }

        private static string CssName(string key) => PropertyNames.GetValueOrDefault(key) ?? Keb(key);

        public override bool HasProperty(string key) => PropertyNames.ContainsKey(key) || base.HasProperty(key);

        public override JsValue Get(string key, JsValue receiver) => base.HasProperty(key) ? base.Get(key, receiver) : JsValue.From(GetValue(CssName(key)));

        public override bool Set(string key, JsValue value, JsValue receiver)
        {
            if (base.HasProperty(key)) return base.Set(key, value, receiver);
            SetValue(CssName(key), value.Type == JsType.Null ? "" : value.ToJsString(), "");
            return true;
        }

        public string GetValue(string name) => Read().TryGetValue(Normalize(name), out var value) ? value.Value : "";
        public string GetPriority(string name) => Read().TryGetValue(Normalize(name), out var value) && value.Important ? "important" : "";
        public List<string> Declarations() => [.. Read().Keys];

        public void SetValue(string name, string value, string priority)
        {
            name = Normalize(name.Trim());
            if (name.Length == 0 || priority.Length != 0 && !priority.Equals("important", StringComparison.OrdinalIgnoreCase)) return;
            var values = Read();
            if (value.Length == 0)
            {
                if (!values.Remove(name)) return;
            }
            else
            {
                var normalizedValue = value.Trim();
                if (normalizedValue.Length == 0) return;
                var next = (normalizedValue, priority.Length != 0);
                if (values.TryGetValue(name, out var current) && current == next) return;
                values[name] = next;
            }
            host.SetStyle(element, string.Join(' ', values.Select(pair => $"{pair.Key}: {pair.Value.Value}{(pair.Value.Important ? " !important" : "")};")));
        }

        private static string Normalize(string name) => HtmlStyles.NormalizePropertyName(name);

        private Dictionary<string, (string Value, bool Important)> Read()
        {
            var values = new Dictionary<string, (string, bool)>(StringComparer.Ordinal);
            var css = host.AuthorStyle(element);
            var start = 0;
            var nesting = 0;
            char quote = '\0';
            for (var i = 0; i <= css.Length; i++)
            {
                var ch = i < css.Length ? css[i] : ';';
                if (i < css.Length && ch == '\\') { i++; continue; }
                if (quote != '\0') { if (ch == quote) quote = '\0'; continue; }
                if (ch is '\'' or '"') { quote = ch; continue; }
                if (ch == '(') nesting++;
                if (ch == ')' && nesting > 0) nesting--;
                if (ch != ';' || nesting != 0) continue;
                var declaration = css.AsSpan(start, i - start);
                start = i + 1;
                var colon = declaration.IndexOf(':');
                if (colon <= 0) continue;
                var value = declaration[(colon + 1)..].Trim();
                var important = value.EndsWith("!important", StringComparison.OrdinalIgnoreCase);
                if (important) value = value[..^10].TrimEnd();
                values[Normalize(declaration[..colon].Trim().ToString())] = (value.ToString(), important);
            }
            return values;
        }
    }

    private static string Keb(string key) => string.Concat(key.Select(c => c is >= 'A' and <= 'Z' ? "-" + char.ToLowerInvariant(c) : c.ToString()));
    private static string Camel(string key)
    {
        var result = new System.Text.StringBuilder();
        for (var i = 0; i < key.Length; i++)
            result.Append(key[i] == '-' && i + 1 < key.Length && key[i + 1] is >= 'a' and <= 'z' ? char.ToUpperInvariant(key[++i]) : key[i]);
        return result.ToString();
    }
}
