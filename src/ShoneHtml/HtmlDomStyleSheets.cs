using System.Globalization;
using System.Runtime.CompilerServices;
using AngleSharp.Dom;
using ShoneJs.Runtime;

namespace ShoneHtml;

public sealed partial class HtmlPage
{
    private HtmlStyles? _computedStyles;
    private bool _styleSourcesDirty = true;

    private void CollectStyleValues(IElement element, Dictionary<string, string> values, HtmlLayoutMetrics metrics)
    {
        var styles = PrepareStyles(metrics);
        try { styles.Compute(element, new HtmlStyle(HtmlTextStyle.Default), HtmlTextStyle.Default.FontSize, values); }
        finally { styles.EndLayout(); }
    }

    /// <summary>按真实祖先链计算级联样式（含 UA 默认值与继承），供 getComputedStyle 使用。</summary>
    internal HtmlStyle ComputeElementStyle(IElement element, HtmlLayoutMetrics metrics)
    {
        var styles = PrepareStyles(metrics);
        try { return styles.ComputeInherited(element, HtmlTextStyle.Default.FontSize); }
        finally { styles.EndLayout(); }
    }

    private HtmlStyles PrepareStyles(HtmlLayoutMetrics metrics)
    {
        var styles = _computedStyles ??= new HtmlStyles();
        if (_styleSourcesDirty)
        {
            styles.Update(Document, GetExternalStyle, scriptingEnabled: ScriptHost is not null);
            _styleSourcesDirty = false;
        }
        styles.BeginLayout(metrics.Width, metrics.Height, FocusedElement, null, null, viewportRange: metrics.ViewportRange,
            reducedMotion: PrefersReducedMotion);
        return styles;
    }
}

internal sealed partial class HtmlStyles
{
    // CSSOM changes are not text-node mutations. Replacing the style's source resets the sheet.
    private sealed record SheetOverride(INode? First, string Source, string Css);
    private static readonly ConditionalWeakTable<IElement, SheetOverride> Overrides = new();

    internal static string SheetText(IElement style)
    {
        var text = style.TextContent;
        if (!Overrides.TryGetValue(style, out var sheet)) return text;
        if (style.FirstChild == sheet.First && text == sheet.Source) return sheet.Css;
        Overrides.Remove(style);
        return text;
    }

    internal static void SetSheetText(IElement style, string css) =>
        Overrides.AddOrUpdate(style, new(style.FirstChild, style.TextContent, css));

    // Reuse the cascade parser's string, comment, function and nested-block boundaries.
    internal static List<string> SplitSheet(string source, bool single = false)
    {
        List<string> rules = [];
        var css = StripComments(source).AsSpan().Trim();
        while (!css.IsEmpty)
        {
            var opening = FindDelimiter(css, "{};");
            if (opening <= 0 || css[opening] == '}' || css[opening] == ';' && css[0] != '@') break;
            var length = opening + 1;
            if (css[opening] == '{')
            {
                var end = EndBlock(css[length..]);
                if (end < 0) break;
                length += end + 1;
            }
            rules.Add(css[..length].ToString());
            css = css[length..].TrimStart();
        }
        return single && (!css.IsEmpty || rules.Count != 1) ? [] : rules;
    }
}

internal sealed partial class HtmlScriptHost
{
    private readonly ConditionalWeakTable<IElement, CssSheet> _sheets = new();
    private readonly ConditionalWeakTable<HtmlPage.StyleLink, CssSheet> _linkedSheets = new();
    private readonly ConditionalWeakTable<IDocument, CssList> _sheetLists = new();
    private readonly JsObject _styleSheetListPrototype = new();
    private readonly JsObject _cssRuleListPrototype = new();
    // Layout has only the AngleSharp tree. Keep adoption on the scope rather than on a layout or script instance.
    private static readonly ConditionalWeakTable<INode, AdoptedSheetState> Adopted = new();

    private sealed class AdoptedSheetState(HtmlScriptHost host, INode root, JsArray array)
    {
        public JsArray Array { get; } = array;
        public List<CssSheet> Sheets { get; set; } = [];
        public bool Restoring;
        public Action Changed { get; } = () => host.AdoptedArrayChanged(root);
    }

    internal static IEnumerable<string> AdoptedStylesheetText(INode root) =>
        Adopted.TryGetValue(root, out var state) ? state.Sheets.Select(sheet => sheet.CssText) : [];

    private JsValue AdoptedSheets(INode root) => JsValue.From(GetAdoptedState(root).Array);

    private AdoptedSheetState GetAdoptedState(INode root) => Adopted.GetValue(root, scope =>
    {
        var state = new AdoptedSheetState(this, scope, NewArray());
        state.Array.Mutated += state.Changed;
        return state;
    });

    private List<CssSheet> ValidateAdoptedSheets(INode root, JsArray array)
    {
        if (array.Length > 256) throw new JsException(Error("QuotaExceededError", "Too many adopted stylesheets"));
        List<CssSheet> sheets = [];
        HashSet<CssSheet> unique = new(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < array.Length; i++)
        {
            if (array.Get(i.ToString(CultureInfo.InvariantCulture)).Data is not CssSheet sheet)
                throw TypeError("Expected a CSSStyleSheet");
            if (sheet.Owner is not null || sheet.Document != (root as IDocument ?? root.Owner))
                throw new JsException(Error("NotAllowedError", "Expected a sheet constructed in this document"));
            if (!unique.Add(sheet)) throw TypeError("A stylesheet cannot appear more than once in adoptedStyleSheets");
            sheets.Add(sheet);
        }
        return sheets;
    }

    private void SetAdoptedSheets(INode root, JsValue value)
    {
        if (value.Data is not JsArray array) throw TypeError("adoptedStyleSheets must be an array");
        var sheets = ValidateAdoptedSheets(root, array);
        var previous = Adopted.GetValue(root, scope =>
        {
            var state = new AdoptedSheetState(this, scope, NewArray());
            state.Array.Mutated += state.Changed;
            return state;
        });
        previous.Array.Mutated -= previous.Changed;
        var state = new AdoptedSheetState(this, root, array) { Sheets = sheets };
        array.Mutated += state.Changed;
        Adopted.Remove(root);
        Adopted.Add(root, state);
        MarkDomDirty(root);
    }

    private void AdoptedArrayChanged(INode root)
    {
        if (!Adopted.TryGetValue(root, out var state) || state.Restoring) return;
        try
        {
            state.Sheets = ValidateAdoptedSheets(root, state.Array);
            MarkDomDirty(root);
        }
        catch (JsException)
        {
            state.Restoring = true;
            try
            {
                state.Array.DefineOwnProperty("length", new PropertyDescriptor { Value = JsValue.From(0d) });
                foreach (var sheet in state.Sheets) state.Array.Add(JsValue.From(sheet));
            }
            finally { state.Restoring = false; }
            throw;
        }
    }

    private void BindStyleSheets()
    {
        var prototype = NewObject();
        Constructor("CSSStyleSheet", 0, _ => JsValue.From(new CssSheet(this, prototype, null)), prototype);
        foreach (var (name, listPrototype) in new[] { ("StyleSheetList", _styleSheetListPrototype), ("CSSRuleList", _cssRuleListPrototype) })
        {
            listPrototype.Prototype = _engine.Prototype("Object");
            Constructor(name, 0, _ => throw TypeError("Illegal constructor"), listPrototype);
            static CssList List(JsValue e) => e.Data as CssList ?? throw TypeError("Expected a CSS list");
            Accessor(listPrototype, "length", e => JsValue.From((double)List(e).Count));
            Method(listPrototype, "item", 1, (e, a) => List(e).Item(DomUnsignedLong(Arg(a, 0))));
        }

        bool HasSheet(IElement owner) => owner.LocalName switch
        {
            "style" => owner.GetAttribute("type") is not { Length: > 0 } type || type.Equals("text/css", StringComparison.OrdinalIgnoreCase),
            "link" => HtmlPage.IsStylesheetLink(owner) && _page.GetExternalStyle(owner) is not null,
            _ => false
        };
        JsValue OwnedSheet(IElement owner) => _page.CurrentStyleLink(owner) is { } link
            ? JsValue.From(_linkedSheets.GetValue(link, generation => new CssSheet(this, prototype, owner, generation)))
            : JsValue.From(_sheets.GetValue(owner, s => new CssSheet(this, prototype, s)));
        foreach (var tag in new[] { "style", "link" })
            Accessor(_htmlPrototypes[tag], "sheet", e =>
            {
                var owner = Element(e);
                return HasSheet(owner) && TreeRoot(owner, true) is IDocument ? OwnedSheet(owner) : JsValue.Null;
            });
        Accessor(_documentPrototype, "styleSheets", e => JsValue.From(_sheetLists.GetValue(Document(e), document =>
        {
            // Walk the light tree on access, not when the collection is first requested.
            IEnumerable<IElement> Owners() => document.Descendants().OfType<IElement>().Where(HasSheet);
            return new CssList("StyleSheetList", () => Owners().Count(), index =>
                index <= int.MaxValue && Owners().ElementAtOrDefault((int)index) is { } owner ? OwnedSheet(owner) : JsValue.Null)
                { Prototype = _styleSheetListPrototype };
        })));
        static CssSheet Sheet(JsValue e) => e.Data as CssSheet ?? throw TypeError("Expected a CSSStyleSheet");
        Accessor(prototype, "ownerNode", e => Wrap(Sheet(e).Owner));
        Accessor(prototype, "href", e => NullableString(Sheet(e).Link?.Key));
        Accessor(prototype, "type", _ => JsValue.From("text/css"));
        Accessor(prototype, "cssRules", e => JsValue.From(Sheet(e).List));
        Accessor(prototype, "rules", e => JsValue.From(Sheet(e).List));
        Method(prototype, "insertRule", 1, (e, a) =>
        {
            if (a.Length == 0) throw TypeError("Expected a CSS rule");
            var rule = a[0].ToJsString();
            CheckDomText(rule, "CSS rule");
            var index = DomUnsignedLong(Arg(a, 1));
            Sheet(e).Change(index, rule);
            return JsValue.From((double)index);
        });
        Method(prototype, "deleteRule", 1, (e, a) =>
        {
            if (a.Length == 0) throw TypeError("Expected a rule index");
            Sheet(e).Change(DomUnsignedLong(a[0]), null);
            return JsValue.Undefined;
        });
        Method(prototype, "replaceSync", 1, (e, a) =>
        {
            if (a.Length == 0) throw TypeError("Expected stylesheet text");
            Sheet(e).Replace(a[0].ToJsString());
            return JsValue.Undefined;
        });
        Method(prototype, "replace", 1, (e, a) =>
        {
            var promise = _engine.CreatePromise(out var resolve, out var reject);
            try
            {
                if (a.Length == 0) throw TypeError("Expected stylesheet text");
                var sheet = Sheet(e);
                sheet.Replace(a[0].ToJsString());
                resolve(JsValue.From(sheet));
            }
            catch (JsException ex) { reject(ex.Value); }
            return promise;
        });
        Accessor(_documentPrototype, "adoptedStyleSheets", e => AdoptedSheets(Document(e)),
            (e, value) => SetAdoptedSheets(Document(e), value));
        Accessor(_shadowRootPrototype, "adoptedStyleSheets", e => AdoptedSheets(Node(e)),
            (e, value) => SetAdoptedSheets(Node(e), value));
    }

    private sealed class CssSheet : JsObject
    {
        private readonly HtmlScriptHost _host;
        private string? _source;
        internal sealed class RuleEntry(string text)
        {
            public string Text { get; set; } = text;
            public JsObject? Wrapper { get; set; }
        }

        private List<RuleEntry> _rules = [];
        public IElement? Owner { get; }
        public HtmlPage.StyleLink? Link { get; }
        private readonly CssList _list;
        public CssList List { get { CheckOrigin(); return _list; } }
        public IDocument Document => _host._page.Document;
        public string CssText => _source ?? "";
        public override string HostObjectTag => "CSSStyleSheet";

        public CssSheet(HtmlScriptHost host, JsObject prototype, IElement? owner, HtmlPage.StyleLink? link = null)
        {
            _host = host;
            Owner = owner;
            Link = link;
            Prototype = prototype;
            _list = new("CSSRuleList", () => Rules.Count, Item) { Prototype = host._cssRuleListPrototype };
        }

        private void CheckOrigin()
        {
            if (Link is not null && !_host._page.CanReadStyleRules(Link))
                throw new JsException(Error("SecurityError", "Cannot access cross-origin stylesheet rules"));
        }

        private List<RuleEntry> Rules
        {
            get
            {
                if (Owner is null) return _rules;
                var text = Link is null ? HtmlStyles.SheetText(Owner) :
                    _host._page.CurrentStyleLink(Owner) == Link ? _host._page.GetExternalStyle(Owner) : null;
                if (text is not null && text != _source)
                {
                    Interpreter.ChargeNativeWork(text.Length);
                    _rules = HtmlStyles.SplitSheet(text).Select(rule => new RuleEntry(rule)).ToList();
                    _source = text;
                }
                return _rules;
            }
        }

        public JsValue Item(uint index)
        {
            var rules = Rules;
            if (index >= rules.Count) return JsValue.Null;
            // An insertion shifts indices, not the identity of the other CSSRule objects.
            var entry = rules[(int)index];
            if (entry.Wrapper is { } existing) return JsValue.From(existing);
            var text = entry.Text;
            var rule = entry.Wrapper = _host.NewObject();
            _host.Accessor(rule, "cssText", _ => JsValue.From(entry.Text), (_, value) =>
            {
                var next = value.ToJsString();
                if (HtmlStyles.SplitSheet(next, single: true) is not [var parsed])
                    throw new JsException(Error("SyntaxError", "Expected one CSS rule"));
                entry.Text = parsed;
                CommitCurrent(entry);
            });
            if (!text.StartsWith('@'))
            {
                _host.Accessor(rule, "selectorText", _ => JsValue.From(Selector(entry.Text)),
                    (_, value) => SetSelector(entry, value.ToJsString()));
                var style = new CssRuleStyle(_host, this, entry) { Prototype = _host._engine.Prototype("Object") };
                _host.Accessor(rule, "style", _ => JsValue.From(style));
            }
            return JsValue.From(rule);
        }

        private static string Selector(string text)
        {
            var open = text.IndexOf('{');
            return open < 0 ? "" : text[..open].Trim();
        }

        private void SetSelector(RuleEntry entry, string selector)
        {
            var text = entry.Text;
            var open = text.IndexOf('{');
            if (open < 0) throw new JsException(Error("InvalidStateError", "Rule has no style block"));
            entry.Text = selector.Trim() + text[open..];
            CommitCurrent(entry);
        }

        public string RuleBody(RuleEntry entry)
        {
            var text = entry.Text;
            var open = text.IndexOf('{');
            var close = text.LastIndexOf('}');
            return open < 0 || close <= open ? "" : text[(open + 1)..close];
        }

        public void SetRuleBody(RuleEntry entry, string declarations)
        {
            var selector = Selector(entry.Text);
            entry.Text = declarations.Length == 0 ? selector + "{}" : $"{selector} {{ {declarations} }}";
            CommitCurrent(entry);
        }

        private void CommitCurrent(RuleEntry entry)
        {
            var rules = Rules;
            if (!rules.Contains(entry)) return;
            Commit([.. rules]);
        }

        public void Replace(string css)
        {
            if (Owner is not null) throw new JsException(Error("NotAllowedError", "Only constructed sheets can be replaced"));
            _host.CheckDomText(css, "Stylesheet", checkUtf8: true);
            Interpreter.ChargeNativeWork(css.Length + (long)CssText.Length);
            var rules = HtmlStyles.SplitSheet(css).Where(rule => !IsImport(rule)).Select(rule => new RuleEntry(rule)).ToList();
            Commit(rules);
        }

        private static bool IsImport(string rule) => rule.StartsWith("@import", StringComparison.OrdinalIgnoreCase) &&
            (rule.Length == 7 || !char.IsAsciiLetterOrDigit(rule[7]) && rule[7] is not ('-' or '_'));

        private void Commit(List<RuleEntry> next)
        {
            var css = string.Join('\n', next.Select(entry => entry.Text));
            _host.CheckDomText(css, "Stylesheet", checkUtf8: true);
            if (Link is not null && _host.Renderer is not null && !HtmlRendererProjection.FitsDynamicStylesheet(_host._page, Owner!, css))
                throw new JsException(Error("QuotaExceededError", "Stylesheet projection limit exceeded"));
            _source = css;
            _rules = next;
            if (Owner is null) _host._page.MarkDirty();
            else if (Link is not null) _host._page.SetStyleRules(Owner, Link, css);
            else
            {
                HtmlStyles.SetSheetText(Owner, css);
                _host.MarkDomDirty(Owner);
            }
        }

        public void Change(uint index, string? rule)
        {
            CheckOrigin();
            var rules = Rules;
            if (index > rules.Count || rule is null && index == rules.Count)
                throw new JsException(Error("IndexSizeError", "CSS rule index out of range"));
            Interpreter.ChargeNativeWork((_source?.Length ?? 0) + (long)(rule?.Length ?? 0));
            var next = new List<RuleEntry>(rules);
            if (rule is null) next.RemoveAt((int)index);
            else if (HtmlStyles.SplitSheet(rule, single: true) is [var parsed])
            {
                if (Owner is null && IsImport(parsed)) throw new JsException(Error("SyntaxError", "Cannot import into a constructed sheet"));
                next.Insert((int)index, new RuleEntry(parsed));
            }
            else throw new JsException(Error("SyntaxError", "Expected one CSS rule"));
            Commit(next);
        }
    }

    private sealed class CssList(string tag, Func<int> count, Func<uint, JsValue> item) : JsObject, ILiveScriptObject
    {
        public override string HostObjectTag => tag;
        public int Count => count();
        public JsValue Item(uint index) => item(index);

        public override PropertyDescriptor? GetOwnProperty(string key)
        {
            if (!DomCollection.IsIndex(key, out var index)) return base.GetOwnProperty(key);
            var value = Item(index);
            return value.Type == JsType.Null ? null : PropertyDescriptor.Data(value, enumerable: true, configurable: true);
        }

        public override IEnumerable<string> OwnPropertyKeys()
        {
            var length = Count;
            for (var i = 0; i < length; i++) yield return i.ToString(CultureInfo.InvariantCulture);
            foreach (var key in base.OwnPropertyKeys()) yield return key;
        }
    }

    // CSSStyleRule.style: declarations backed by the rule's style block so custom-property
    // writers used by component libraries (adopted sheets, :root blocks) update the cascade.
    private sealed class CssRuleStyle : JsObject, ILiveScriptObject
    {
        private readonly HtmlScriptHost _host;
        private readonly CssSheet _sheet;
        private readonly CssSheet.RuleEntry _entry;

        public CssRuleStyle(HtmlScriptHost host, CssSheet sheet, CssSheet.RuleEntry entry)
        {
            _host = host;
            _sheet = sheet;
            _entry = entry;
            _host.Accessor(this, "cssText", _ => JsValue.From(Format(Read())), (_, value) =>
                _sheet.SetRuleBody(_entry, value.ToJsString()));
            _host.Accessor(this, "length", _ => JsValue.From((double)Read().Count));
            _host.Method(this, "item", 1, (_, a) =>
            {
                var index = (int)Arg(a, 0).ToNumber();
                var names = Read().Keys.ToList();
                return index >= 0 && index < names.Count ? JsValue.From(names[index]) : JsValue.From("");
            });
            _host.Method(this, "getPropertyValue", 1, (_, a) => JsValue.From(GetValue(Arg(a, 0).ToJsString())));
            _host.Method(this, "getPropertyPriority", 1, (_, a) => JsValue.From(GetPriority(Arg(a, 0).ToJsString())));
            _host.Method(this, "setProperty", 2, (_, a) =>
            {
                SetValue(Arg(a, 0).ToJsString(), Arg(a, 1).ToJsString(), a.Length > 2 ? a[2].ToJsString() : "");
                return JsValue.Undefined;
            });
            _host.Method(this, "removeProperty", 1, (_, a) =>
            {
                var name = Arg(a, 0).ToJsString();
                var previous = GetValue(name);
                SetValue(name, "", "");
                return JsValue.From(previous);
            });
        }

        public override JsValue Get(string key, JsValue receiver) =>
            HasProperty(key) ? base.Get(key, receiver) : JsValue.From(GetValue(Keb(key)));

        public override bool Set(string key, JsValue value, JsValue receiver)
        {
            if (HasProperty(key)) return base.Set(key, value, receiver);
            SetValue(Keb(key), value.Type == JsType.Null ? "" : value.ToJsString(), "");
            return true;
        }

        private string GetValue(string name) => Read().TryGetValue(Normalize(name), out var value) ? value.Value : "";
        private string GetPriority(string name) => Read().TryGetValue(Normalize(name), out var value) && value.Important ? "important" : "";

        private void SetValue(string name, string value, string priority)
        {
            name = Normalize(name.Trim());
            if (name.Length == 0 || priority.Length != 0 && !priority.Equals("important", StringComparison.OrdinalIgnoreCase)) return;
            var values = Read();
            if (value.Length == 0) values.Remove(name);
            else
            {
                var normalizedValue = value.Trim();
                if (normalizedValue.Length == 0) return;
                values[name] = (normalizedValue, priority.Length != 0);
            }
            _sheet.SetRuleBody(_entry, Format(values));
        }

        private static string Format(Dictionary<string, (string Value, bool Important)> values) =>
            string.Join(' ', values.Select(pair => $"{pair.Key}: {pair.Value.Value}{(pair.Value.Important ? " !important" : "")};"));

        private static string Normalize(string name) => HtmlStyles.NormalizePropertyName(name);

        private static string Keb(string key) => key switch
        {
            "cssFloat" => "float",
            "cssText" => "css-text",
            _ => string.Concat(key.Select(c => c is >= 'A' and <= 'Z' ? "-" + char.ToLowerInvariant(c) : c.ToString()))
        };

        private Dictionary<string, (string Value, bool Important)> Read()
        {
            var values = new Dictionary<string, (string, bool)>(StringComparer.Ordinal);
            var css = _sheet.RuleBody(_entry);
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
}
