using System.Runtime.CompilerServices;
using AngleSharp.Dom;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private readonly JsObject _shadowRootPrototype = new();
    private readonly JsObject _internalsPrototype = new();
    private readonly Dictionary<string, CustomDefinition> _definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (JsValue Promise, Action<JsValue> Resolve)> _waiting = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<IElement, CustomState> _customElements = new();
    private readonly ConditionalWeakTable<IElement, ElementInternalsState> _internals = new();
    private (NodeObject Wrapper, JsFunction Constructor)? _constructing;
    private int _reactionDepth;

    private sealed record CustomDefinition(JsFunction Constructor, JsObject Prototype, HashSet<string> Observed, bool FormAssociated);
    private sealed class CustomState(CustomDefinition definition)
    {
        public CustomDefinition Definition => definition;
        public bool Ready, Connected, Disabled;
        public IElement? Form;
        public readonly Dictionary<string, string?> Values = new(StringComparer.Ordinal);
    }

    private sealed class ElementInternalsState(IElement host, bool formAssociated) : JsObject
    {
        public IElement Host { get; } = host;
        public bool FormAssociated => formAssociated;
        public string? FormValue, FormState;
        public string ValidationMessage = "";
        public HashSet<string> Flags = new(StringComparer.Ordinal);
        public JsObject? Validity;
        public bool WillValidate => !HtmlForms.IsDisabled(Host) && !Host.HasAttribute("readonly") && Host.Closest("datalist") is null;
        public override string HostObjectTag => "ElementInternals";
    }

    private static INode? ComposedParent(INode node) => node is IShadowRoot root ? root.Host : node.Parent;
    private static INode TreeRoot(INode node, bool composed)
    {
        while ((composed ? ComposedParent(node) : node.Parent) is { } parent) node = parent;
        return node;
    }

    private void BindWebComponents()
    {
        _internalsPrototype.Prototype = _engine.Prototype("Object");
        Constructor("ElementInternals", 0, _ => throw TypeError("Illegal constructor"), _internalsPrototype);
        BindElementInternals(_internalsPrototype);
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
        Accessor(_elementPrototype, "shadowRoot", e => Wrap(HtmlShadowDom.GetRoot(Element(e)) is { Mode: ShadowRootMode.Open } root ? root : null));
        Method(_htmlElementPrototype, "attachInternals", 0, (e, args) =>
        {
            var element = Element(e);
            if (!_customElements.TryGetValue(element, out var custom) || _internals.TryGetValue(element, out _))
                throw new JsException(Error("NotSupportedError", "Internals require a defined custom element without attached internals"));
            var state = new ElementInternalsState(element, custom.Definition.FormAssociated) { Prototype = _internalsPrototype };
            _internals.Add(element, state);
            return JsValue.From(state);
        });
        Method(_elementPrototype, "attachShadow", 1, (e, a) =>
        {
            var host = Element(e);
            var mode = (Arg(a, 0).Data as JsObject)?.Get("mode").ToJsString() switch
            {
                "open" => ShadowRootMode.Open, "closed" => ShadowRootMode.Closed,
                _ => throw TypeError("Expected an open or closed shadow root")
            };
            if (HtmlShadowDom.GetRoot(host) is { } existing)
            {
                if (existing.Mode != mode || !HtmlShadowDom.Claim(existing))
                    throw new JsException(Error("NotSupportedError", "The host already has a shadow root"));
                var previous = CustomChildren(existing);
                while (existing.FirstChild is { } child) existing.RemoveChild(child);
                MarkDomDirty(existing);
                ReactToTreeChange(previous);
                return Wrap(existing);
            }
            if (host.NamespaceUri != "http://www.w3.org/1999/xhtml" ||
                !CustomName(host.LocalName) && host.LocalName is not ("article" or "aside" or "blockquote" or "body" or "div" or "footer" or
                "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "header" or "main" or "nav" or "p" or "section" or "span"))
                throw new JsException(Error("NotSupportedError", "Cannot attach a shadow root to this element"));
            CheckShadowAttachment(host);
            var root = AccountNode(host.AttachShadow(mode));
            HtmlShadowDom.Register(host, root);
            MarkDomDirty(host);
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
            var formAssociated = ReadScriptProperty(ctor, "formAssociated").ToBoolean();
            if (_definitions.ContainsKey(name) || _definitions.Values.Any(d => d.Constructor == ctor))
                throw new JsException(Error("NotSupportedError", "Duplicate custom element definition"));
            _definitions.Add(name, new CustomDefinition(ctor, prototype, observed, formAssociated));
            InvokeCustomTreeReactions(CustomCandidates(_page.Document));
            if (_waiting.Remove(name, out var waiter)) waiter.Resolve(JsValue.From(ctor));
            return JsValue.Undefined;
        });
        Method(registry, "get", 1, (_, a) => _definitions.TryGetValue(Arg(a, 0).ToJsString(), out var definition)
            ? JsValue.From(definition.Constructor) : JsValue.Undefined);
        Method(registry, "upgrade", 1, (_, a) => { InvokeCustomTreeReactions(CustomCandidates(Node(Arg(a, 0)))); return JsValue.Undefined; });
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

    private sealed class CustomStateSet : JsObject
    {
        public HashSet<string> Names { get; } = new(StringComparer.Ordinal);
        public override string HostObjectTag => "CustomStateSet";
    }

    private static readonly ConditionalWeakTable<IElement, CustomStateSet> StateSets = new();
    internal static bool HasCustomState(IElement element, string name) =>
        StateSets.TryGetValue(element, out var states) && states.Names.Contains(name);

    private void BindElementInternals(JsObject prototype)
    {
        static ElementInternalsState Target(JsValue value) => value.Data as ElementInternalsState ?? throw TypeError("Expected ElementInternals");
        static ElementInternalsState State(JsValue value) => Target(value) is { FormAssociated: true } state ? state :
            throw new JsException(Error("NotSupportedError", "This custom element is not form-associated"));
        var statesPrototype = NewObject();
        Constructor("CustomStateSet", 0, _ => throw TypeError("Illegal constructor"), statesPrototype);
        static CustomStateSet Set(JsValue value) => value.Data as CustomStateSet ?? throw TypeError("Expected a CustomStateSet");
        Accessor(prototype, "states", e => JsValue.From(StateSets.GetValue(Target(e).Host,
            _ => new CustomStateSet { Prototype = statesPrototype })));
        Accessor(statesPrototype, "size", e => JsValue.From((double)Set(e).Names.Count));
        Method(statesPrototype, "has", 1, (e, a) => JsValue.From(Set(e).Names.Contains(Arg(a, 0).ToJsString())));
        Method(statesPrototype, "add", 1, (e, a) =>
        {
            var states = Set(e);
            var name = Arg(a, 0).ToJsString();
            CheckDomText(name, "Custom state", checkUtf8: true);
            if (states.Names.Add(name)) _page.MarkDirty();
            return e;
        });
        Method(statesPrototype, "delete", 1, (e, a) =>
        {
            var removed = Set(e).Names.Remove(Arg(a, 0).ToJsString());
            if (removed) _page.MarkDirty();
            return JsValue.From(removed);
        });
        Method(statesPrototype, "clear", 0, (e, _) =>
        {
            var states = Set(e).Names;
            if (states.Count > 0) { states.Clear(); _page.MarkDirty(); }
            return JsValue.Undefined;
        });
        Accessor(prototype, "shadowRoot", e => Wrap(HtmlShadowDom.GetRoot(Target(e).Host)));
        Accessor(prototype, "form", e => Wrap(HtmlForms.FormOwner(State(e).Host)));
        Accessor(prototype, "labels", e =>
        {
            var host = State(e).Host;
            return NodeList(() => (TreeRoot(host, false) as IParentNode)?.QuerySelectorAll("label")
                .Where(label => label.GetAttribute("for") is { } id ? id == host.Id : label.Contains(host)).ToArray() ?? []);
        });
        Accessor(prototype, "willValidate", e => JsValue.From(State(e).WillValidate));
        Accessor(prototype, "validationMessage", e => JsValue.From(State(e) is { WillValidate: true } state ? state.ValidationMessage : ""));
        string[] flagNames = ["badInput", "customError", "patternMismatch", "rangeOverflow", "rangeUnderflow", "stepMismatch", "tooLong", "tooShort", "typeMismatch", "valueMissing"];
        Accessor(prototype, "validity", e =>
        {
            var state = State(e);
            if (state.Validity is { } existing) return JsValue.From(existing);
            var validity = state.Validity = NewObject();
            foreach (var name in flagNames) Accessor(validity, name, _ => JsValue.From(state.Flags.Contains(name)));
            Accessor(validity, "valid", _ => JsValue.From(state.Flags.Count == 0));
            return JsValue.From(validity);
        });
        Method(prototype, "setFormValue", 1, (e, a) =>
        {
            var state = State(e);
            if (a.Length == 0) throw TypeError("Expected a form value");
            var value = a[0].Type is JsType.Null or JsType.Undefined ? null : a[0].ToJsString();
            var restore = Arg(a, 1).Type switch { JsType.Null => null, JsType.Undefined => value, _ => a[1].ToJsString() };
            if (value is not null) CheckDomText(value, "Form value", checkUtf8: true);
            if (restore is not null) CheckDomText(restore, "Form state", checkUtf8: true);
            (state.FormValue, state.FormState) = (value, restore);
            return JsValue.Undefined;
        });
        Method(prototype, "setValidity", 1, (e, a) =>
        {
            var state = State(e);
            var flags = Arg(a, 0).Data as JsObject;
            var next = flagNames.Where(name => flags?.Get(name).ToBoolean() == true).ToHashSet(StringComparer.Ordinal);
            var message = next.Count == 0 || Arg(a, 1).Type == JsType.Undefined ? "" : a[1].ToJsString();
            if (next.Count > 0 && message.Length == 0) throw TypeError("Invalid controls require a message");
            if (Arg(a, 2).Type is not (JsType.Null or JsType.Undefined))
            {
                var anchor = Element(a[2]);
                INode? parent = ComposedParent(anchor);
                while (parent is not null && parent != state.Host) parent = ComposedParent(parent);
                if (parent is null) throw new JsException(Error("NotFoundError", "Anchor is not a descendant of this element"));
            }
            CheckDomText(message, "Validation message", checkUtf8: true);
            (state.Flags, state.ValidationMessage) = (next, message);
            _page.MarkDirty();
            return JsValue.Undefined;
        });
        foreach (var method in new[] { "checkValidity", "reportValidity" })
            Method(prototype, method, 0, (e, _) => JsValue.From(ValidateControl(State(e).Host, method == "reportValidity")));
    }

    internal bool IsFormAssociated(IElement element) => _customElements.TryGetValue(element, out var state) && state.Definition.FormAssociated;
    internal string? CustomFormValue(IElement element) => _internals.TryGetValue(element, out var state) ? state.FormValue : null;

    internal void ResetCustomControls(IElement form)
    {
        foreach (var control in HtmlForms.Controls(form, this).Where(IsFormAssociated).ToArray())
            InvokeReaction(control, "formResetCallback", []);
    }

    private static bool CustomName(string name) => name.Contains('-') && char.IsAsciiLetterLower(name[0]) &&
        name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_' or '.' or >= '\u00b7') &&
        name is not ("annotation-xml" or "color-profile" or "font-face" or "font-face-src" or "font-face-uri" or
            "font-face-format" or "font-face-name" or "missing-glyph");

    private JsValue ReadScriptProperty(JsObject obj, string key) => _projected?.GetHandler(obj, key) ?? obj.Get(key);

    private JsValue ConstructProjectedHtmlElement(JsValue[] args) =>
        _projected is not null && Arg(args, 0).Data is JsFunction ctor ? ConstructHtmlElement(ctor) : throw TypeError("Illegal constructor");

    private JsValue ConstructHtmlElement(JsFunction ctor)
    {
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
        if (element.LocalName == "script" && IsTrustedInProcess && _page.Browser is not null)
            TrackCreatedScript(element);
        if (_definitions.ContainsKey(element.LocalName)) InvokeCustomTreeReactions(CustomCandidates(element));
        return Wrap(element);
    }

    // Snapshot the affected custom elements and links before a fragment is emptied
    // or user callbacks edit the tree. Unrelated attribute edits never walk branches.
    private bool TracksTreeChanges => _definitions.Count != 0 || BrowserOptions is not null;
    private List<IElement>? CustomChildren(INode node) => TracksTreeChanges ? CustomCandidates(node.ChildNodes.ToArray()) : null;
    private List<IElement>? CustomCandidates(params INode[] roots)
    {
        if (!TracksTreeChanges) return null;
        var stack = new Stack<INode>(roots.Reverse());
        List<IElement>? result = null;
        while (stack.TryPop(out var node))
        {
            for (var child = node.LastChild; child is not null; child = child.PreviousSibling) stack.Push(child);
            if (node is not IElement element) continue;
            if (HtmlShadowDom.GetRoot(element) is { } shadow) stack.Push(shadow);
            if (BrowserOptions is not null && HtmlPage.IsHtmlLink(element) ||
                _definitions.ContainsKey(element.LocalName) && element.NamespaceUri == NamespaceNames.HtmlUri && element.Owner == _page.Document)
                (result ??= []).Add(element);
        }
        return result;
    }

    private void ReactToReplacement(INode root, List<IElement>? previous)
    {
        var inserted = CustomChildren(root);
        UpdateTreeStyleLinks(previous);
        UpdateTreeStyleLinks(inserted);
        InvokeCustomTreeReactions(previous);
        InvokeCustomTreeReactions(inserted);
    }

    private void ReactToTreeChange(List<IElement>? elements)
    {
        UpdateTreeStyleLinks(elements);
        InvokeCustomTreeReactions(elements);
    }

    private void UpdateTreeStyleLinks(List<IElement>? elements)
    {
        if (elements is null) return;
        foreach (var element in elements)
            if (HtmlPage.IsHtmlLink(element))
            {
                _page.MarkDirty(); // A loaded sheet can move without changing its URL or generation.
                UpdateStyleLink(element);
            }
    }

    private void InvokeCustomTreeReactions(List<IElement>? elements)
    {
        if (_definitions.Count == 0 || elements is null) return;
        if (_reactionDepth >= 64) throw BudgetError("Custom element reaction limit exceeded");
        _reactionDepth++;
        try
        {
            foreach (var element in elements)
            {
                if (!_definitions.TryGetValue(element.LocalName, out var definition) || element.Owner != _page.Document) continue;
                if (!_customElements.TryGetValue(element, out var state))
                {
                    state = new CustomState(definition);
                    _customElements.Add(element, state);
                    var wrapper = GetWrapper(element);
                    wrapper.Prototype = definition.Prototype;
                    // super() adopts the existing node instead of allocating a second DOM object.
                    // Keep the isolated renderer's existing prototype-only upgrade behavior.
                    if (Renderer is null)
                    {
                        var previous = _constructing;
                        _constructing = (wrapper, definition.Constructor);
                        try
                        {
                            if (_projected is { } runtime)
                                runtime.UpgradeElement(wrapper, definition.Constructor, definition.Prototype);
                            else if (_engine is HtmlShoneScriptRuntime shone &&
                                !ReferenceEquals(shone.Engine.Construct(definition.Constructor, [], shone.ExecutionToken).Data, wrapper))
                                throw TypeError("Custom element constructor must return the element being upgraded");
                        }
                        catch (JsException error) { _report?.Invoke(new HtmlScriptError("custom element constructor", error)); continue; }
                        finally { _constructing = previous; }
                    }
                    state.Ready = true;
                    NotifyAttributes(element);
                }
                var connected = TreeRoot(element, true) is IDocument;
                if (!state.Ready) continue;
                NotifyFormAssociation(element, state);
                if (connected == state.Connected) continue;
                state.Connected = connected;
                InvokeReaction(element, connected ? "connectedCallback" : "disconnectedCallback", []);
            }
        }
        finally { _reactionDepth--; }
    }

    private void NotifyFormAssociation(IElement element, CustomState state)
    {
        if (!state.Definition.FormAssociated) return;
        var form = HtmlForms.FormOwner(element);
        if (form != state.Form)
        {
            state.Form = form;
            InvokeReaction(element, "formAssociatedCallback", [Wrap(form)]);
        }
        var disabled = HtmlForms.IsDisabled(element);
        if (disabled == state.Disabled) return;
        state.Disabled = disabled;
        InvokeReaction(element, "formDisabledCallback", [JsValue.From(disabled)]);
    }

    private void NotifyAttributes(IElement element)
    {
        if (!_customElements.TryGetValue(element, out var state) || !state.Ready) return;
        NotifyFormAssociation(element, state);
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
