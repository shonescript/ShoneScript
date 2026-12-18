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
            styles.Update(Document, GetExternalStyle);
            _styleSourcesDirty = false;
        }
        styles.BeginLayout(metrics.Width, metrics.Height, FocusedElement, null, null, viewportRange: metrics.ViewportRange);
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
        Accessor(_htmlPrototypes["style"], "sheet", e =>
        {
            var style = Element(e);
            if (TreeRoot(style, true) is not IDocument) return JsValue.Null;
            return JsValue.From(_sheets.GetValue(style, s => new CssSheet(this, prototype, s)));
        });
        static CssSheet Sheet(JsValue e) => e.Data as CssSheet ?? throw TypeError("Expected a CSSStyleSheet");
        Accessor(prototype, "ownerNode", e => Wrap(Sheet(e).Owner));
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
        private sealed class RuleEntry(string text)
        {
            public string Text { get; } = text;
            public JsObject? Wrapper { get; set; }
        }

        private List<RuleEntry> _rules = [];
        public IElement? Owner { get; }
        public CssRuleList List { get; }
        public IDocument Document => _host._page.Document;
        public string CssText => _source ?? "";
        public override string HostObjectTag => "CSSStyleSheet";

        public CssSheet(HtmlScriptHost host, JsObject prototype, IElement? owner)
        {
            _host = host;
            Owner = owner;
            Prototype = prototype;
            List = new(this) { Prototype = host._engine.Prototype("Object") };
            host.Accessor(List, "length", _ => JsValue.From((double)Rules.Count));
            host.Method(List, "item", 1, (_, a) => Item(DomUnsignedLong(Arg(a, 0))));
        }

        private List<RuleEntry> Rules
        {
            get
            {
                if (Owner is not null && HtmlStyles.SheetText(Owner) is var text && text != _source)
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
            _host.Accessor(rule, "cssText", _ => JsValue.From(text));
            if (!text.StartsWith('@')) _host.Accessor(rule, "selectorText", _ => JsValue.From(text[..text.IndexOf('{')].Trim()));
            return JsValue.From(rule);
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
            _source = css;
            _rules = next;
            if (Owner is null) _host._page.MarkDirty();
            else
            {
                HtmlStyles.SetSheetText(Owner, css);
                _host.MarkDomDirty(Owner);
            }
        }

        public void Change(uint index, string? rule)
        {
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

    private sealed class CssRuleList(CssSheet sheet) : JsObject, ILiveScriptObject
    {
        public override string HostObjectTag => "CSSRuleList";
        public override PropertyDescriptor? GetOwnProperty(string key)
        {
            if (!uint.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || key.Length > 1 && key[0] == '0')
                return base.GetOwnProperty(key);
            var rule = sheet.Item(index);
            return rule.Type == JsType.Null ? null : PropertyDescriptor.Data(rule, enumerable: true, configurable: true);
        }
    }
}
