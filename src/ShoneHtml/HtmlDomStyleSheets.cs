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
        styles.BeginLayout(metrics.Width, metrics.Height, FocusedElement, null, null);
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

    private void BindStyleSheets()
    {
        var prototype = NewObject();
        Constructor("CSSStyleSheet", 0, _ => JsValue.From(new CssSheet(this, prototype, null)), prototype);
        Accessor(_htmlPrototypes["style"], "sheet", e =>
        {
            var style = Element(e);
            if (style.Owner?.Contains(style) != true) return JsValue.Null;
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

        public void Change(uint index, string? rule)
        {
            var rules = Rules;
            if (index > rules.Count || rule is null && index == rules.Count)
                throw new JsException(Error("IndexSizeError", "CSS rule index out of range"));
            Interpreter.ChargeNativeWork((_source?.Length ?? 0) + (long)(rule?.Length ?? 0));
            var next = new List<RuleEntry>(rules);
            if (rule is null) next.RemoveAt((int)index);
            else if (HtmlStyles.SplitSheet(rule, single: true) is [var parsed]) next.Insert((int)index, new RuleEntry(parsed));
            else throw new JsException(Error("SyntaxError", "Expected one CSS rule"));
            var css = string.Join('\n', next.Select(entry => entry.Text));
            _host.CheckDomText(css, "Stylesheet", checkUtf8: true);
            _source = css;
            _rules = next;
            if (Owner is null) return;
            HtmlStyles.SetSheetText(Owner, css);
            _host.MarkDomDirty(Owner);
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
