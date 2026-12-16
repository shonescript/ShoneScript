using System.Runtime.CompilerServices;
using AngleSharp.Dom;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private readonly JsObject _shadowRootPrototype = new();
    private readonly ConditionalWeakTable<IElement, IShadowRoot> _shadowRoots = new();
    private readonly Dictionary<string, CustomDefinition> _definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (JsValue Promise, Action<JsValue> Resolve)> _waiting = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<IElement, CustomState> _customElements = new();
    private (NodeObject Wrapper, JsFunction Constructor)? _constructing;
    private int _reactionDepth;

    private sealed record CustomDefinition(JsFunction Constructor, JsObject Prototype, HashSet<string> Observed);
    private sealed class CustomState(CustomDefinition definition)
    {
        public CustomDefinition Definition => definition;
        public bool Ready, Connected;
        public readonly Dictionary<string, string?> Values = new(StringComparer.Ordinal);
    }

    private static INode? ComposedParent(INode node) => node is IShadowRoot root ? root.Host : node.Parent;
    private static INode TreeRoot(INode node, bool composed)
    {
        while ((composed ? ComposedParent(node) : node.Parent) is { } parent) node = parent;
        return node;
    }

    private void BindWebComponents()
    {
        _shadowRootPrototype.Prototype = _fragmentPrototype;
        Constructor("ShadowRoot", 0, _ => throw TypeError("Illegal constructor"), _shadowRootPrototype);
        static IShadowRoot Shadow(JsValue e) => Node(e) as IShadowRoot ?? throw TypeError("Expected a ShadowRoot");
        Accessor(_shadowRootPrototype, "host", e => Wrap(Shadow(e).Host));
        Accessor(_shadowRootPrototype, "mode", e => JsValue.From(Shadow(e).Mode == ShadowRootMode.Open ? "open" : "closed"));
        Accessor(_shadowRootPrototype, "innerHTML", e => JsValue.From(Shadow(e).InnerHtml), (e, v) =>
        {
            var root = Shadow(e);
            var html = v.Type == JsType.Null ? "" : v.ToJsString();
            CheckDomText(html, "Markup");
            var staging = (IElement)root.Host.Clone(false);
            staging.InnerHtml = html;
            CheckInsert(root, staging, includeRoot: false);
            AccountNode(staging, includeRoot: false);
            var previous = CustomChildren(root);
            while (root.FirstChild is { } child) root.RemoveChild(child);
            while (staging.FirstChild is { } next) root.AppendChild(next);
            ReactToReplacement(root, previous);
            MarkDomDirty(root);
        });
        Accessor(_elementPrototype, "shadowRoot", e => Wrap(_shadowRoots.TryGetValue(Element(e), out var root) &&
            root.Mode == ShadowRootMode.Open ? root : null));
        Method(_elementPrototype, "attachShadow", 1, (e, a) =>
        {
            var host = Element(e);
            var mode = (Arg(a, 0).Data as JsObject)?.Get("mode").ToJsString() switch
            {
                "open" => ShadowRootMode.Open, "closed" => ShadowRootMode.Closed,
                _ => throw TypeError("Expected an open or closed shadow root")
            };
            if (_shadowRoots.TryGetValue(host, out _) || host.NamespaceUri != "http://www.w3.org/1999/xhtml" ||
                !CustomName(host.LocalName) && host.LocalName is not ("article" or "aside" or "blockquote" or "body" or "div" or "footer" or
                "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "header" or "main" or "nav" or "p" or "section" or "span"))
                throw new JsException(Error("NotSupportedError", "Cannot attach a shadow root to this element"));
            var root = AccountNode(host.AttachShadow(mode));
            _shadowRoots.Add(host, root);
            return Wrap(root);
        });

        var registry = new JsObject { Prototype = _engine.Prototype("Object") };
        Constructor("CustomElementRegistry", 0, _ => throw TypeError("Illegal constructor"), registry);
        _engine.SetGlobal("customElements", JsValue.From(new JsObject { Prototype = registry }));
        Method(registry, "define", 2, (_, a) =>
        {
            var name = Arg(a, 0).ToJsString();
            if (!CustomName(name)) throw new JsException(Error("SyntaxError", "Invalid custom element name"));
            if (Arg(a, 1).Data is not JsFunction ctor || ReadScriptProperty(ctor, "prototype").Data is not JsObject prototype)
                throw TypeError("Expected a custom element constructor");
            if ((Arg(a, 2).Data as JsObject)?.Get("extends").Data is string)
                throw new JsException(Error("NotSupportedError", "Customized built-ins are not supported"));
            var observed = new HashSet<string>(StringComparer.Ordinal);
            if (ReadScriptProperty(ctor, "observedAttributes").Data is JsArray attributes)
                for (int i = 0; i < attributes.Length; i++) observed.Add(attributes.Get(i.ToString()).ToJsString());
            if (_definitions.ContainsKey(name) || _definitions.Values.Any(d => d.Constructor == ctor))
                throw new JsException(Error("NotSupportedError", "Duplicate custom element definition"));
            _definitions.Add(name, new CustomDefinition(ctor, prototype, observed));
            ReactToTreeChange(CustomCandidates(_page.Document));
            if (_waiting.Remove(name, out var waiter)) waiter.Resolve(JsValue.From(ctor));
            return JsValue.Undefined;
        });
        Method(registry, "get", 1, (_, a) => _definitions.TryGetValue(Arg(a, 0).ToJsString(), out var definition)
            ? JsValue.From(definition.Constructor) : JsValue.Undefined);
        Method(registry, "upgrade", 1, (_, a) => { ReactToTreeChange(CustomCandidates(Node(Arg(a, 0)))); return JsValue.Undefined; });
        Method(registry, "whenDefined", 1, (_, a) =>
        {
            var name = Arg(a, 0).ToJsString();
            if (_waiting.TryGetValue(name, out var waiter)) return waiter.Promise;
            var promise = _engine.CreatePromise(out var resolve, out var reject);
            if (!CustomName(name)) reject(Error("SyntaxError", "Invalid custom element name"));
            else if (_definitions.TryGetValue(name, out var definition)) resolve(JsValue.From(definition.Constructor));
            else _waiting.Add(name, (promise, resolve));
            return promise;
        });
    }

    private static bool CustomName(string name) => name.Contains('-') && char.IsAsciiLetterLower(name[0]) &&
        name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_' or '.' or >= '\u00b7') &&
        name is not ("annotation-xml" or "color-profile" or "font-face" or "font-face-src" or "font-face-uri" or
            "font-face-format" or "font-face-name" or "missing-glyph");

    private JsValue ReadScriptProperty(JsObject obj, string key) => _projected?.GetHandler(obj, key) ?? obj.Get(key);

    private JsValue ConstructHtmlElement(JsValue[] args)
    {
        if (_projected is null || Arg(args, 0).Data is not JsFunction ctor) throw TypeError("Illegal constructor");
        if (_constructing is { } target && target.Constructor == ctor)
        {
            _constructing = null;
            return JsValue.From(target.Wrapper);
        }
        // A direct `new RegisteredClass()` reaches the same HTML constructor via super().
        foreach (var (name, definition) in _definitions)
        {
            if (definition.Constructor != ctor) continue;
            var element = AccountNode(_page.Document.CreateElement(name));
            _customElements.Add(element, new CustomState(definition) { Ready = true });
            GetWrapper(element).Prototype = definition.Prototype;
            return Wrap(element);
        }
        throw TypeError("Illegal constructor");
    }

    private JsValue WrapCreatedElement(IElement element)
    {
        if (_definitions.ContainsKey(element.LocalName)) ReactToTreeChange(CustomCandidates(element));
        return Wrap(element);
    }

    // Snapshot the affected branches before a fragment is emptied or user callbacks edit the tree.
    private List<IElement>? CustomChildren(INode node) => _definitions.Count == 0 ? null : CustomCandidates(node.ChildNodes.ToArray());
    private List<IElement>? CustomCandidates(params INode[] roots)
    {
        if (_definitions.Count == 0) return null;
        var stack = new Stack<INode>(roots.Reverse());
        var result = new List<IElement>();
        while (stack.TryPop(out var node))
        {
            for (var child = node.LastChild; child is not null; child = child.PreviousSibling) stack.Push(child);
            if (node is not IElement element) continue;
            if (_shadowRoots.TryGetValue(element, out var shadow)) stack.Push(shadow);
            if (_definitions.ContainsKey(element.LocalName) && element.NamespaceUri == "http://www.w3.org/1999/xhtml" && element.Owner == _page.Document)
                result.Add(element);
        }
        return result;
    }

    private void ReactToReplacement(INode root, List<IElement>? previous)
    {
        ReactToTreeChange(previous);
        ReactToTreeChange(CustomChildren(root));
    }

    private void ReactToTreeChange(List<IElement>? elements)
    {
        if (elements is null || elements.Count == 0) return;
        if (_reactionDepth >= 64) throw BudgetError("Custom element reaction limit exceeded");
        _reactionDepth++;
        try
        {
            foreach (var element in elements)
            {
                if (!_customElements.TryGetValue(element, out var state))
                {
                    var definition = _definitions[element.LocalName];
                    state = new CustomState(definition);
                    _customElements.Add(element, state);
                    var wrapper = GetWrapper(element);
                    wrapper.Prototype = definition.Prototype;
                    // ShoneJs cannot construct a native subclass; upgrade the real node in place
                    // so its prototype, methods and lifecycle still work without copying expandos.
                    if (_projected is { } runtime)
                    {
                        var previous = _constructing;
                        _constructing = (wrapper, definition.Constructor);
                        try { runtime.UpgradeElement(wrapper, definition.Constructor, definition.Prototype); }
                        catch (JsException error) { _report?.Invoke(new HtmlScriptError("custom element constructor", error)); continue; }
                        finally { _constructing = previous; }
                    }
                    state.Ready = true;
                    NotifyAttributes(element);
                }
                var connected = TreeRoot(element, true) is IDocument;
                if (!state.Ready || connected == state.Connected) continue;
                state.Connected = connected;
                InvokeReaction(element, connected ? "connectedCallback" : "disconnectedCallback", []);
            }
        }
        finally { _reactionDepth--; }
    }

    private void NotifyAttributes(IElement element)
    {
        if (!_customElements.TryGetValue(element, out var state) || !state.Ready) return;
        foreach (var name in state.Definition.Observed)
        {
            var value = element.GetAttribute(name);
            var old = state.Values.GetValueOrDefault(name);
            if (old == value) continue;
            state.Values[name] = value;
            InvokeReaction(element, "attributeChangedCallback", [JsValue.From(name), NullableString(old), NullableString(value), JsValue.Null]);
        }
    }

    private void InvokeReaction(IElement element, string name, JsValue[] args)
    {
        if (_reactionDepth >= 64) throw BudgetError("Custom element reaction limit exceeded");
        _reactionDepth++;
        try
        {
            var wrapper = GetWrapper(element);
            if (ReadScriptProperty(wrapper, name).Data is JsFunction callback)
                _engine.Invoke(callback, JsValue.From(wrapper), args);
        }
        catch (JsException error) { _report?.Invoke(new HtmlScriptError(name, error)); }
        finally { _reactionDepth--; }
    }
}
