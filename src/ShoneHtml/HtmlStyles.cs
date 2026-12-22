// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;

namespace ShoneHtml;

public readonly record struct HtmlTextStyle(string? FontFamily, double FontSize, bool Bold, bool Italic, Color Color)
{
    /// <summary>The ordered CSS font-family fallback list.</summary>
    public string? FontFamilyList { get; init; }
    /// <summary>Resolved letter spacing in CSS pixels for painting.</summary>
    public double LetterSpacing { get; init; }
    /// <summary>Resolved word spacing in CSS pixels for painting.</summary>
    public double WordSpacing { get; init; }

    // ShoneHtml uses a dark canvas unless a document supplies its own CSS colors.
    public static readonly HtmlTextStyle Default = new(null, 16, false, false, Color.FromRgb(232, 232, 232));
}

internal enum HtmlDisplay { Inline, Block, InlineBlock, Contents, None, Flex, InlineFlex, Grid, InlineGrid, ListItem }
internal enum HtmlBorderStyle { None, Solid, Dashed, Dotted, Double, Groove, Ridge, Inset, Outset }
internal enum HtmlPosition { Static, Relative, Absolute, Fixed, Sticky }
internal enum HtmlFloat { None, Left, Right }
internal enum HtmlClear { None, Left, Right, Both }
internal enum HtmlVerticalAlign { Baseline, Middle, Top, Bottom, TextTop, TextBottom, Sub, Super, Length }
public enum HtmlOverflow { Visible, Hidden, Clip, Auto, Scroll }
internal enum HtmlAlign { Normal, Start, Center, End, Stretch, SpaceBetween, SpaceAround, SpaceEvenly }
internal enum CssTrackBreadth { Auto, MinContent, MaxContent, Length, Fraction }
internal readonly record struct CssTrack(CssLength? Length, double Fraction = 0, CssLength? Minimum = null,
    CssTrackBreadth MinKind = CssTrackBreadth.Auto, CssTrackBreadth MaxKind = CssTrackBreadth.Auto);
internal enum HtmlWhiteSpace { Normal, NoWrap, Pre, PreWrap, PreLine }
internal enum CssUnit { Pixels, Em, Rem, Percent, Auto, MinPercentPixels, Ch }

internal readonly record struct CssLength(double Value, CssUnit Unit = CssUnit.Pixels, float PixelOffset = 0, float EmOffset = 0, float RemOffset = 0, double MaxPixels = 0)
{
    internal double Resolve(double width, double font, double rootFont) => Unit == CssUnit.MinPercentPixels
        ? Math.Min(MaxPixels, PixelOffset + EmOffset * font + RemOffset * rootFont + Value * width / 100)
        : Math.Clamp(PixelOffset + EmOffset * font + RemOffset * rootFont + (Unit switch
    {
        CssUnit.Em => Value * font,
        CssUnit.Rem => Value * rootFont,
        // CSS fallback when a font's zero-glyph advance is unavailable.
        CssUnit.Ch => Value * font * .5,
        CssUnit.Percent => Value * width / 100,
        CssUnit.Auto => 0,
        _ => Value
    }), -1_000_000, 1_000_000);
}

internal readonly record struct CssEdges(CssLength Top, CssLength Right, CssLength Bottom, CssLength Left)
{
    internal CssEdges(CssLength all) : this(all, all, all, all) { }
}

internal readonly record struct CssSides<T>(T Top, T Right, T Bottom, T Left)
{
    internal CssSides(T all) : this(all, all, all, all) { }
    internal CssSides<T> Set(ReadOnlySpan<char> side, T value) => side switch
    {
        "top" => this with { Top = value }, "right" => this with { Right = value },
        "bottom" => this with { Bottom = value }, "left" => this with { Left = value }, _ => new(value)
    };
}

internal record struct HtmlStyle(HtmlTextStyle Text)
{
    internal HtmlDisplay Display;
    internal bool IsQueryContainer;
    internal string[]? ContainerNames;
    internal CssQueryContainer? Containers;
    internal HtmlWhiteSpace WhiteSpace;
    internal CssEdges Margin;
    internal CssEdges Padding;
    internal CssLength? Width;
    internal CssLength? Height;
    // An explicit auto overrides the HTML width/height presentational hint.
    internal bool WidthAuto, HeightAuto, WidthFitContent;
    internal CssLength? MinWidth;
    internal CssLength? MaxWidth;
    internal CssLength? MinHeight;
    internal CssLength? MaxHeight;
    internal CssLength? Top, Right, Bottom, Left;
    internal HtmlPosition Position;
    internal HtmlFloat Float;
    internal HtmlClear Clear;
    internal double? AspectRatio;
    internal string? Transform, TransformOrigin;
    internal string? Translate, Rotate, Scale;
    internal CssAnimation? Animation;
    internal CssKeyframeAnimation[]? Animations;
    internal HtmlStyles.AnimationLists? AnimationValues;
    internal CssAnimationProperty ImportantAnimationProperties;
    internal CssEllipse? OffsetPath;
    internal CssLength OffsetDistance;
    internal CssLength Blur;
    internal CssInset? Clip;
    internal CssFade? Fade;
    internal string ObjectFit = "fill";
    internal string? BackgroundImage, BackgroundSize, BackgroundPosition, BackgroundRepeat;
    internal IElement? BackgroundSheet;
    internal string? BackgroundPositionX, BackgroundPositionY;
    internal bool BackgroundClipsToText;
    internal string? MaskImage, MaskComposite;
    internal bool Ellipsis;
    internal HtmlVerticalAlign VerticalAlign;
    internal CssLength VerticalAlignOffset;
    internal string TextAlign = "start", TextDecorationLine = "none", TextTransform = "none", ListStyleType = "disc";
    internal bool MarkerInside, HasBefore, HasAfter;
    internal string? GeneratedContent, Pseudo;
    internal CssLength TextIndent, LetterSpacing, WordSpacing;
    internal int ColumnCount;
    internal CssLength? ColumnWidth;
    internal bool ColumnFillAuto;
    internal int FontWeight = Text.Bold ? 700 : 400;
    internal string? FontFamilyList = Text.FontFamily;
    internal IReadOnlyDictionary<string, string>? Variables;
    internal HtmlOverflow OverflowX, OverflowY;
    internal int? ZIndex;
    // A normal column gap is 1em in multicol, but resolves to zero in flex and grid.
    internal CssLength RowGap, ColumnGap = new(0, CssUnit.Auto);
    internal CssLength? FlexBasis;
    internal double FlexGrow;
    internal double FlexShrink = 1;
    internal bool FlexColumn, FlexReverse, FlexWrap, FlexWrapReverse;
    internal int Order;
    internal HtmlAlign JustifyContent, AlignItems, AlignSelf, JustifyItems, JustifySelf;
    internal CssTrack[]? GridColumns, GridRows, GridAutoColumns, GridAutoRows;
    internal bool GridFlowColumn;
    internal int GridColumn, GridRow, GridColumnSpan = 1, GridRowSpan = 1;
    internal CssLength? LineHeight;
    internal bool BorderBox, BorderCollapse, CaptionBottom;
    internal CssLength BorderSpacingX, BorderSpacingY;
    internal Color? Background;
    internal CssSides<Color?> BorderColors;
    internal CssSides<HtmlBorderStyle> BorderStyles;
    internal CssEdges SpecifiedBorderWidths = new(new CssLength(3));
    internal readonly CssEdges BorderWidths => new(
        BorderStyles.Top == HtmlBorderStyle.None ? default : SpecifiedBorderWidths.Top,
        BorderStyles.Right == HtmlBorderStyle.None ? default : SpecifiedBorderWidths.Right,
        BorderStyles.Bottom == HtmlBorderStyle.None ? default : SpecifiedBorderWidths.Bottom,
        BorderStyles.Left == HtmlBorderStyle.None ? default : SpecifiedBorderWidths.Left);
    internal readonly bool HasBorder => BorderStyles != default;
    internal readonly HtmlBorderStyle BorderStyle => BorderStyles.Top != HtmlBorderStyle.None ? BorderStyles.Top :
        BorderStyles.Right != HtmlBorderStyle.None ? BorderStyles.Right : BorderStyles.Bottom != HtmlBorderStyle.None ? BorderStyles.Bottom : BorderStyles.Left;
    internal readonly CssLength BorderWidth => BorderStyles.Top != HtmlBorderStyle.None ? BorderWidths.Top :
        BorderStyles.Right != HtmlBorderStyle.None ? BorderWidths.Right : BorderStyles.Bottom != HtmlBorderStyle.None ? BorderWidths.Bottom : BorderWidths.Left;
    internal readonly Color? BorderColor => BorderStyles.Top != HtmlBorderStyle.None ? BorderColors.Top :
        BorderStyles.Right != HtmlBorderStyle.None ? BorderColors.Right : BorderStyles.Bottom != HtmlBorderStyle.None ? BorderColors.Bottom : BorderColors.Left;
    internal CssLength? BorderRadius;
    internal CssOutline? Outline;
    internal CssShadow[]? BoxShadows, TextShadows;
    internal string DecorationStyle = "solid";
    internal Color? DecorationColor;
    internal double Opacity = 1, LocalOpacity = 1;
    internal bool Visible = true;
    internal bool UnitlessLineHeight;
    internal Color? UnpaintedTextColor;
}

internal sealed partial class HtmlStyles
{
    private static readonly Regex Comments = new("/\\*[^*]*\\*+(?:[^/*][^*]*\\*+)*/|\"(?:\\\\.|[^\"\\\\])*\"|'(?:\\\\.|[^'\\\\])*'", RegexOptions.NonBacktracking | RegexOptions.Singleline);
    private readonly Dictionary<string, List<Rule>> _rules = new(StringComparer.Ordinal);
    private readonly List<Rule> _matching = [];
    private readonly List<Rule> _matchingHost = [];
    private readonly Dictionary<Rule, Dictionary<(IElement Element, int Part, IElement? Host), bool>> _matches = new(ReferenceEqualityComparer.Instance);
    private int _prefixCount;
    private readonly Dictionary<IElement, ulong> _ancestorKeys = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IElement, InheritedStyle> _inherited = new(ReferenceEqualityComparer.Instance);
    private sealed record InheritedStyle(HtmlStyle Style, double RootFont);
    private double _initialRootFont;
    private readonly Dictionary<(string, NestingSelectors?), Rule?[]> _selectorListCache = new();
    private readonly Dictionary<(string, NestingSelectors?), (char Relation, Rule? Rule)[]> _relativeSelectorListCache = new();
    private readonly Dictionary<(NestingSelectors, IElement, IElement?), bool> _nestingMatches = new();
    private readonly Stack<(IElement Element, int Part, bool Expanded)> _selectorStack = new();
    private bool _matchingHas;
    private readonly record struct SheetSource(string Text, string Media, IElement? Link = null);
    private List<SheetSource> _sources = [];
    private ParsedSheet[] _sheets = [];

    // Keep parsed syntax per sheet, not per DOM version. A changed inline sheet
    // must not make us reparse all the downloaded CSS in the same scope.
    private sealed class ParsedSheet(int index)
    {
        public readonly int Index = index;
        public int Order;
        public int RemainingNestedRules = 65_536;
        public readonly List<Rule> Rules = [];
        public readonly List<(string Name, string[] Media, KeyframeRule[] Frames)> Keyframes = [];
        public readonly List<HtmlFontRule> FontFaces = [];
    }

    private Dictionary<IShadowRoot, HtmlStyles> _shadowStyles = new(ReferenceEqualityComparer.Instance);
    private double _width;
    private double _height;
    private HtmlViewportRange _viewportRange;
    private HtmlUsedLayout? _queryBoxes;
    private IElement? _focused;
    private IElement? _hovered;
    private IElement? _active;
    private bool _dark, _reducedMotion, _groupOpacity, _scriptingEnabled;

    internal void BeginLayout(double width, double height, IElement? focused, IElement? hovered, IElement? active, bool dark = true,
        HtmlViewportRange viewportRange = default, bool reducedMotion = false, bool groupOpacity = false, HtmlUsedLayout? queryBoxes = null)
    {
        if (!ReferenceEquals(queryBoxes, _queryBoxes)) _inherited.Clear();
        _queryBoxes = queryBoxes;
        if (_width != width || _height != height || _viewportRange != viewportRange || _dark != dark ||
            _reducedMotion != reducedMotion || _groupOpacity != groupOpacity || !ReferenceEquals(_focused, focused) ||
            !ReferenceEquals(_hovered, hovered) || !ReferenceEquals(_active, active))
            InvalidateCascade();
        _viewportRange = viewportRange;
        _width = width;
        _height = height;
        _focused = focused;
        _hovered = hovered;
        _active = active;
        _dark = dark;
        _reducedMotion = reducedMotion;
        _groupOpacity = groupOpacity;
    }

    internal void EndLayout()
    {
        foreach (var scoped in _shadowStyles.Values) scoped.EndLayout();
        _matching.Clear();
        _matchingHost.Clear();
        _selectorStack.Clear();
        _priorBoxes = null;
        _previousEntries = null;
        // Keep pathological selector tables local to their pass.
        if (_prefixCount > 65_536 || _ancestorKeys.Count > 8192) InvalidateCascade();
    }

    // A layout, its SVG snapshots and repeated script reads can all visit the same
    // ancestry. Invalidate on a new DOM snapshot, not at every end of a read.
    internal void InvalidateCascade()
    {
        _matches.Clear();
        _nestingMatches.Clear();
        _prefixCount = 0;
        _ancestorKeys.Clear();
        _inherited.Clear();
        _mediaMatches.Clear();
        foreach (var scoped in _shadowStyles.Values) scoped.InvalidateCascade();
    }

    internal void Update(IDocument document, Func<IElement, string?>? externalStyleSheet, bool scriptingEnabled = false)
    {
        _scriptingEnabled = scriptingEnabled;
        var previousScopes = _shadowStyles;
        if (previousScopes.Count > 0) _shadowStyles = new(ReferenceEqualityComparer.Instance);
        InvalidateCascade();
        // Equal sheet sequences share a rule index. Match caches key on actual DOM nodes,
        // so one constructed sheet adopted by many roots need not be parsed per component.
        var indexes = new Dictionary<List<SheetSource>, HtmlStyles>(new SourceComparer());
        var pending = new Stack<INode>();
        pending.Push(document);
        while (pending.TryPop(out var scope))
        {
            List<SheetSource> sources = [];
            for (var node = scope.FirstChild; node is not null; node = NextNode(node, scope))
            {
                if (node is not IElement element) continue;
                if (HtmlShadowDom.GetRoot(element) is { } shadow) pending.Push(shadow);
                var text = element.LocalName switch
                {
                    "style" => SheetText(element),
                    "link" when HtmlPage.IsStylesheetLink(element) => externalStyleSheet?.Invoke(element),
                    _ => null
                };
                if (text is not null) sources.Add(new(text, element.GetAttribute("media") ?? "", element.LocalName == "link" ? element : null));
            }
            foreach (var css in HtmlScriptHost.AdoptedStylesheetText(scope)) sources.Add(new(css, ""));
            if (scope is IShadowRoot root)
            {
                if (!indexes.TryGetValue(sources, out var scoped))
                {
                    // A previous index can be shared by several roots. Reuse it only
                    // for identical sources, never mutate it for a diverging root.
                    if (previousScopes.TryGetValue(root, out var previous) && sources.SequenceEqual(previous._sources))
                    {
                        scoped = previous;
                        scoped.InvalidateCascade();
                    }
                    else
                    {
                        scoped = new HtmlStyles();
                        scoped.UpdateRules(sources);
                    }
                    scoped._scriptingEnabled = _scriptingEnabled;
                    indexes.Add(sources, scoped);
                }
                _shadowStyles.Add(root, scoped);
            }
            else UpdateRules(sources);
        }
    }

    private sealed class SourceComparer : IEqualityComparer<List<SheetSource>>
    {
        public bool Equals(List<SheetSource>? x, List<SheetSource>? y) =>
            ReferenceEquals(x, y) || x is not null && y is not null && x.SequenceEqual(y);
        public int GetHashCode(List<SheetSource> sources)
        {
            var hash = new HashCode();
            foreach (var source in sources) hash.Add(source);
            return hash.ToHashCode();
        }
    }

    private void UpdateRules(List<SheetSource> sources)
    {
        if (sources.SequenceEqual(_sources))
            return;

        var sheets = new ParsedSheet[sources.Count];
        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            if (i < _sources.Count && source == _sources[i]) sheets[i] = _sheets[i];
            else
            {
                sheets[i] = new(i);
                ReadRules(StripComments(source.Text), sheets[i], new(string.IsNullOrWhiteSpace(source.Media) ? [] : [source.Media]), source.Link, 0);
            }
        }
        _sources = sources;
        _sheets = sheets;
        _rules.Clear();
        _keyframes.Clear();
        _selectorListCache.Clear();
        _relativeSelectorListCache.Clear();
        foreach (var sheet in sheets)
        {
            foreach (var rule in sheet.Rules)
            {
                if (!_rules.TryGetValue(rule.Key, out var list)) _rules.Add(rule.Key, list = []);
                list.Add(rule);
            }
            foreach (var (name, media, frames) in sheet.Keyframes)
            {
                if (!_keyframes.TryGetValue(name, out var list)) _keyframes.Add(name, list = []);
                list.Add((media, frames));
            }
        }
    }

    private static INode? NextNode(INode node, INode root, bool descend = true)
    {
        if (descend && node.FirstChild is { } child)
            return child;
        for (INode? cursor = node; cursor is not null && !ReferenceEquals(cursor, root); cursor = cursor.Parent)
        {
            if (cursor.NextSibling is { } sibling)
                return sibling;
        }
        return null;
    }

    internal HtmlStyle Compute(IElement element, in HtmlStyle parent, double rootFont, Dictionary<string, string>? values = null, bool forPaint = true, string? pseudo = null)
    {
        HtmlStyles? attached = null;
        if (_shadowStyles.Count != 0)
        {
            if (HtmlShadowDom.GetRoot(element) is { } owned) _shadowStyles.TryGetValue(owned, out attached);
            if (attached is not null) BeginScopedLayout(attached);
            if (HtmlShadowDom.Scope(element) is { } root && _shadowStyles.TryGetValue(root, out var scoped))
            {
                // Match in the node's own tree, but inherit through the composed parent.
                BeginScopedLayout(scoped);
                return scoped.ComputeInScope(element, parent, rootFont, values, forPaint, pseudo, root.Host, attached);
            }
        }
        return ComputeInScope(element, parent, rootFont, values, forPaint, pseudo, null, attached);

        void BeginScopedLayout(HtmlStyles scoped) => scoped.BeginLayout(_width, _height, _focused, _hovered,
            _active, _dark, _viewportRange, _reducedMotion, _groupOpacity, _queryBoxes);
    }

    private HtmlStyle ComputeInScope(IElement element, in HtmlStyle parent, double rootFont, Dictionary<string, string>? values,
        bool forPaint, string? pseudo, IElement? scopeHost, HtmlStyles? attached)
    {
        var parentStyle = parent;
        if (parentStyle.UnpaintedTextColor is { } inheritedColor)
            parentStyle.Text = parentStyle.Text with { Color = inheritedColor };
        var style = DefaultStyle(element, parentStyle, _dark, pseudo is not null);
        // The HTML user-agent stylesheet hides <noscript> when scripting is enabled.
        // Treat this as the initial style so author CSS can still explicitly override it.
        if (_scriptingEnabled && pseudo is null && element.LocalName == "noscript") style.Display = HtmlDisplay.None;
        _matching.Clear();
        _matchingHost.Clear();
        if (_rules.Count > 0)
        {
            AddMatches(this, "*", scopeHost, _matching);
            AddMatches(this, element.LocalName, scopeHost, _matching);
            if (element.Id is { Length: > 0 } id)
                AddMatches(this, "#" + id, scopeHost, _matching);
            foreach (var className in element.ClassList)
                AddMatches(this, "." + className, scopeHost, _matching);
            _matching.Sort(Rule.Compare);
        }
        if (attached is not null)
        {
            AddMatches(attached, ":host", element, _matchingHost);
            _matchingHost.Sort(Rule.Compare);
        }

        var inlineText = pseudo is null ? element.GetAttribute("style") : null;
        Declaration[] inline = string.IsNullOrEmpty(inlineText) ? [] : ReadDeclarations(StripComments(inlineText).AsSpan());
        Dictionary<string, string>? localVariables = null;
        ApplyRules(false, CascadePhase.Variables);
        ApplyRules(true, CascadePhase.Variables);
        if (localVariables is not null) style.Variables = ResolveVariables(localVariables, parentStyle.Variables);
        if (values is not null && style.Variables is not null)
            foreach (var pair in style.Variables) values[pair.Key] = pair.Value;
        // Resolve color after var(), but before any currentColor-dependent paint
        // (including nested color-mix), regardless of source order or importance.
        ApplyRules(false, CascadePhase.Color);
        ApplyRules(true, CascadePhase.Color);
        ApplyRules(false, CascadePhase.Other);
        ApplyRules(true, CascadePhase.Other);
        style.Pseudo = pseudo;
        if (forPaint) style.Animations = ReadAnimations(style, attached);
        // Only unitless numbers are inherited as multipliers. Relative lengths compute
        // against the final font size here, irrespective of declaration order.
        var font = style.Text.FontSize;
        if (!style.UnitlessLineHeight && style.LineHeight is { } height)
            style.LineHeight = new(height.Resolve(font, font, rootFont));
        // Inherit computed shadow lengths, not em units relative to the child's font.
        if (style.TextShadows is { } shadows && !ReferenceEquals(shadows, parentStyle.TextShadows))
            for (var i = 0; i < shadows.Length; i++)
            {
                var shadow = shadows[i];
                shadows[i] = shadow with { X = ResolveFontUnits(shadow.X), Y = ResolveFontUnits(shadow.Y), Blur = ResolveFontUnits(shadow.Blur) };
            }
        style.LetterSpacing = ResolveFontUnits(style.LetterSpacing);
        style.WordSpacing = ResolveFontUnits(style.WordSpacing);
        style.TextIndent = ResolveFontUnits(style.TextIndent);
        style.BorderSpacingX = ResolveFontUnits(style.BorderSpacingX);
        style.BorderSpacingY = ResolveFontUnits(style.BorderSpacingY);
        style.Text = style.Text with
        {
            FontFamilyList = style.FontFamilyList,
            LetterSpacing = style.LetterSpacing.Resolve(0, font, rootFont),
            WordSpacing = style.WordSpacing.Resolve(0, font, rootFont)
        };
        CssLength ResolveFontUnits(CssLength length) => length.Unit is CssUnit.Em or CssUnit.Rem ? new(length.Resolve(0, font, rootFont)) : length;
        if (forPaint)
        {
            style.Fade = _groupOpacity ? null : parentStyle.Fade;
            if (pseudo is null && style.Display != HtmlDisplay.None &&
                (_matching.Exists(static r => r.Starting) || _matchingHost.Exists(static r => r.Starting)))
                ApplyEntry(element, ref style, parentStyle, rootFont, inline);
        }
        _matching.Clear();
        _matchingHost.Clear();
        var (overflowX, overflowY) = (style.OverflowX, style.OverflowY);
        style.OverflowX = ComputeOverflow(overflowX, overflowY);
        style.OverflowY = ComputeOverflow(overflowY, overflowX);
        if (element.LocalName is "head" or "script" or "style" or "template" or "link" ||
            element.NamespaceUri == "http://www.w3.org/1999/xhtml" && HtmlScriptHost.IsLanguageTag(element.LocalName) ||
            element is IHtmlInputElement { Type: "hidden" }) style.Display = HtmlDisplay.None;
        style.Containers = parentStyle.Containers;
        if (style.IsQueryContainer && style.Display is not (HtmlDisplay.None or HtmlDisplay.Contents))
            style.Containers = new(style.ContainerNames, QueryWidth(style, rootFont, _queryBoxes?.GetBox(element)), font, style.Containers);
        if (!forPaint) return style;
        if (!_groupOpacity) style.Opacity *= parentStyle.Opacity;
        var paintOpacity = _groupOpacity ? 1 : style.Opacity;
        if (!style.Visible || paintOpacity < 1) style.UnpaintedTextColor = style.Text.Color;
        if (paintOpacity < 1)
        {
            style.Background = style.Background is { } background ? background with { A = ScaleAlpha(background.A, paintOpacity) } : null;
            style.Text = style.Text with { Color = style.Text.Color with { A = ScaleAlpha(style.Text.Color.A, paintOpacity) } };
        }
        if (style.BackgroundClipsToText)
        {
            // Until the layout backend can use glyph ink as the background clip,
            // retain the authored foreground rather than paint the image over the box.
            style.Background = null;
            style.BackgroundImage = null;
        }
        if (!style.Visible)
        {
            style.BoxShadows = null;
            style.Outline = null;
            style.Background = null;
            style.BackgroundImage = null;
            style.Text = style.Text with { Color = style.Text.Color with { A = 0 } };
        }
        if (style.HasBorder && (!style.Visible || paintOpacity < 1))
        {
            var colors = style.BorderColors;
            style.BorderColors = new(Fade(colors.Top), Fade(colors.Right), Fade(colors.Bottom), Fade(colors.Left));
        }
        return style;

        Color? Fade(Color? color) => color is { } c ? c with { A = ScaleAlpha(c.A, style.Visible ? paintOpacity : 0) } : null;
        static byte ScaleAlpha(byte alpha, double opacity) => (byte)Math.Clamp(Math.Round(alpha * opacity), 0, 255);

        void AddMatches(HtmlStyles index, string key, IElement? host, List<Rule> matching)
        {
            if (!index._rules.TryGetValue(key, out var rules))
                return;
            foreach (var rule in rules)
            {
                if (pseudo is not null && rule.Pseudo != pseudo) continue;
                if (rule.Starting && (!forPaint || pseudo is not null || rule.Pseudo is not null)) continue;
                if (!MatchesAllMedia(rule.Media) || !index.Matches(rule, element, host)) continue;
                // For ::before/::after the originating element can itself be the
                // container. Check its query when computing the pseudo, not before.
                if (rule.Pseudo == pseudo && rule.Container is { } query && !query.Matches(parentStyle.Containers, rootFont)) continue;
                if (rule.Pseudo == pseudo) matching.Add(rule);
                else if (pseudo is null && rule.Pseudo == "before") style.HasBefore = true;
                else if (pseudo is null && rule.Pseudo == "after") style.HasAfter = true;
            }
        }

        void ApplyRules(bool important, CascadePhase phase)
        {
            // Encapsulation gives the outer tree priority for normal declarations,
            // and the inner tree priority for important declarations.
            if (!important) ApplyMatched(_matchingHost);
            ApplyMatched(_matching);
            foreach (var declaration in inline)
                if (declaration.Important == important && declaration.Phase == phase)
                    ApplyDeclaration(declaration);
            if (important) ApplyMatched(_matchingHost);

            void ApplyMatched(List<Rule> rules)
            {
                foreach (var rule in rules)
                {
                    if (rule.Starting) continue;
                    foreach (var declaration in rule.Declarations)
                        if (declaration.Important == important && declaration.Phase == phase)
                            ApplyDeclaration(declaration, rule.Link);
                }
            }
        }

        void ApplyDeclaration(Declaration declaration, IElement? link = null)
        {
            if (declaration.IsVariable)
            {
                (localVariables ??= new(StringComparer.Ordinal))[declaration.Name] = declaration.Value;
                return;
            }
            var fromVariable = declaration.Value.Contains("var(", StringComparison.OrdinalIgnoreCase);
            if (fromVariable)
            {
                var expanded = ExpandVariables(declaration.Value, name => style.Variables?.GetValueOrDefault(name));
                declaration = declaration with { Value = expanded?.Trim() ?? "unset" };
            }
            var resolved = ResolveViewportUnits(declaration.Name, declaration.Value, _width, _height, _viewportRange, parentStyle.Containers?.Width);
            if (IsAnimationDeclaration(declaration.Name))
            {
                if ((style.AnimationValues ??= new()).Read(declaration.Name, resolved, parentStyle.AnimationValues, fromVariable) && values is not null)
                    values[declaration.Name] = resolved;
                return;
            }
            if (values is not null) values[declaration.Name] = resolved;
            Apply(ref style, declaration with { Value = resolved }, parentStyle, rootFont);
            // Carry the winning image's base through the cascade without rewriting author CSS.
            if (declaration.Name is "background" or "background-image")
                style.BackgroundSheet = resolved.Equals("inherit", StringComparison.OrdinalIgnoreCase) ? parentStyle.BackgroundSheet : link;
        }
    }

    /// <summary>
    /// 按真实祖先链计算元素的级联样式（含 UA 默认值与继承），供 CSSOM 使用。
    /// 与布局调用 <see cref="Compute"/> 的路径一致，但不依赖布局结果，脚本在排版前调用也成立。
    /// </summary>
    internal HtmlStyle ComputeInherited(IElement element, double rootFont) => ComputeInherited(element, rootFont, null, out _);

    internal HtmlStyle ComputeInherited(IElement element, double rootFont, Dictionary<string, string>? values, out double actualRootFont)
    {
        if (_initialRootFont != rootFont)
        {
            _inherited.Clear();
            _initialRootFont = rootFont;
        }
        // Only cache the unpainted ancestor cascade. The requested element still
        // emits its own declarations (including custom properties) into values.
        List<IElement> ancestors = [];
        var parent = HtmlShadowDom.StyleParent(element);
        var isRoot = parent is null;
        var style = new HtmlStyle(HtmlTextStyle.Default);
        while (parent is not null)
        {
            if (_inherited.TryGetValue(parent, out var cached))
            {
                style = cached.Style;
                rootFont = cached.RootFont;
                break;
            }
            ancestors.Add(parent);
            parent = HtmlShadowDom.StyleParent(parent);
        }
        for (var i = ancestors.Count - 1; i >= 0; i--)
        {
            style = Compute(ancestors[i], style, rootFont, forPaint: false);
            if (parent is null && i == ancestors.Count - 1) rootFont = style.Text.FontSize;
            if (_inherited.Count < 256) _inherited.Add(ancestors[i], new(style, rootFont));
        }
        var result = Compute(element, style, rootFont, values, forPaint: false);
        actualRootFont = isRoot ? result.Text.FontSize : rootFont;
        return result;
    }

    private bool Matches(Rule rule, IElement element, IElement? scopeHost = null)
    {
        var target = rule.Parts.Length - 1;
        if (!rule.Parts[target].Matches(element, this, scopeHost)) return false;
        if (target == 0) return true;
        var relation = rule.Combinators[target - 1];
        var first = Previous(element, relation, scopeHost);
        if (first is null) return false;
        // Reject impossible descendant chains before allocating a per-rule prefix
        // table. Collisions only cost a normal selector check, never a false match.
        if (rule.AncestorKeys != 0 && (AncestorKeys(first) & rule.AncestorKeys) != rule.AncestorKeys) return false;
        if (target == 1 && relation is '>' or '+') return rule.Parts[0].Matches(first, this, scopeHost);
        if (!_matches.TryGetValue(rule, out var cached)) _matches.Add(rule, cached = new());

        // Cache prefix searches (including sibling/ancestor scans) so failed chains do not
        // backtrack exponentially and deeply nested documents do not recurse on the CLR stack.
        var start = (first, target - 1, scopeHost);
        if (cached.TryGetValue(start, out var known)) return known;
        var before = cached.Count;
        var stackDepth = _selectorStack.Count;
        _selectorStack.Push((first, target - 1, false));
        while (_selectorStack.Count > stackDepth)
        {
            var (candidate, part, expanded) = _selectorStack.Pop();
            var key = (candidate, part, scopeHost);
            if (cached.ContainsKey(key)) continue;
            var lookup = rule.Combinators[part];
            var next = lookup is ' ' or '~' ? Previous(candidate, lookup, scopeHost) : null;
            var matches = rule.Parts[part].Matches(candidate, this, scopeHost);
            if (matches && part == 0)
            {
                cached[key] = true;
                continue;
            }
            var left = matches ? Previous(candidate, rule.Combinators[part - 1], scopeHost) : null;
            if (expanded)
                cached[key] = (left is not null && cached[(left, part - 1, scopeHost)]) || (next is not null && cached[(next, part, scopeHost)]);
            else
            {
                _selectorStack.Push((candidate, part, true));
                if (next is not null) _selectorStack.Push((next, part, false));
                if (left is not null) _selectorStack.Push((left, part - 1, false));
            }
        }
        _prefixCount += cached.Count - before;
        return cached[start];
    }

    private static ulong TokenBit(string token) => 1UL << token.GetHashCode(StringComparison.Ordinal);

    private ulong AncestorKeys(IElement element)
    {
        if (_ancestorKeys.TryGetValue(element, out var keys)) return keys;
        // Include only actual parents: selectors cannot cross a shadow boundary.
        // Walk iteratively even if the first queried element is very deep.
        for (var node = element; node is not null; node = node.ParentElement)
        {
            if (_ancestorKeys.TryGetValue(node, out var prefix))
            {
                keys |= prefix;
                break;
            }
            if (node.Id is { Length: > 0 } id) keys |= TokenBit(id);
            foreach (var name in node.ClassList) keys |= TokenBit(name);
        }
        return _ancestorKeys[element] = keys;
    }

    private static IElement? Previous(IElement element, char relation, IElement? scopeHost) => ReferenceEquals(element, scopeHost)
        ? null : relation is ' ' or '>' ? element.ParentElement ?? (element.Parent is IShadowRoot ? scopeHost : null)
        : element.PreviousElementSibling;

    private bool MatchesNesting(IElement element, NestingSelectors parents, IElement? scopeHost)
    {
        // Evaluate a shared parent once per candidate, including repeated && and & + &.
        var key = (parents, element, scopeHost);
        if (_nestingMatches.TryGetValue(key, out var matches)) return matches;
        _prefixCount++;
        foreach (var rule in parents.Rules)
            if (rule.Pseudo is null && Matches(rule, element, scopeHost)) return _nestingMatches[key] = true;
        return _nestingMatches[key] = false;
    }

    private bool MatchesSelectorList(IElement element, string pseudo, IElement? scopeHost, NestingSelectors? parents)
    {
        foreach (var rule in ParsedSelectorList(pseudo, parents))
            if (rule is not null && Matches(rule, element, scopeHost)) return true;
        return false;
    }

    // Keep syntax (including invalid alternatives) with the stylesheet, never DOM match results.
    // Use the existing pseudo string so a cache hit doesn't allocate a substring per element.
    private Rule?[] ParsedSelectorList(string pseudo, NestingSelectors? parents)
    {
        if (_selectorListCache.TryGetValue((pseudo, parents), out var cached)) return cached;
        var parsed = SplitSelectorList(pseudo[(pseudo.IndexOf('(') + 1)..^1])
            .Select(selector => Rule.TryParse(selector, [], [], 0, out var rule, parents: parents) ? rule : null)
            .ToArray();
        // Bound stylesheet-controlled cache growth; parsing remains correct after the cap.
        if (_selectorListCache.Count < 4096) _selectorListCache[(pseudo, parents)] = parsed;
        return parsed;
    }

    private (char Relation, Rule? Rule)[] ParsedRelativeSelectorList(string pseudo, NestingSelectors? parents)
    {
        if (_relativeSelectorListCache.TryGetValue((pseudo, parents), out var cached)) return cached;
        var parsed = SplitSelectorList(pseudo[4..^1]).Select(selector =>
        {
            var valid = TryRelativeSelector(selector, out var relation, out var rule, parents);
            return (relation, valid ? rule : null);
        }).ToArray();
        if (_relativeSelectorListCache.Count < 4096) _relativeSelectorListCache[(pseudo, parents)] = parsed;
        return parsed;
    }

    private bool MatchesHasSelector(IElement element, string pseudo, IElement? scopeHost, NestingSelectors? parents)
    {
        if (_matchingHas) return false; // :has() cannot be nested.
        _matchingHas = true;
        try
        {
            foreach (var (relation, rule) in ParsedRelativeSelectorList(pseudo, parents))
            {
                if (rule is null) continue;
                // Each step starts at the previous compound, with the anchor itself as
                // the initial input. A leading '>' constrains the first, not the last, match.
                HashSet<IElement> current = new(ReferenceEqualityComparer.Instance) { element };
                HashSet<IElement> next = new(ReferenceEqualityComparer.Instance);
                for (var part = 0; part < rule.Parts.Length && current.Count != 0; part++)
                {
                    var compound = rule.Parts[part];
                    var last = part == rule.Parts.Length - 1;
                    var combinator = part == 0 ? relation : rule.Combinators[part - 1];
                    // Descendant and general-sibling searches from multiple matches can
                    // overlap. Walk their union once rather than rescanning every subtree.
                    HashSet<IElement>? visited = current.Count > 1 && combinator is ' ' or '~' ? new(ReferenceEqualityComparer.Instance) : null;
                    foreach (var start in current)
                        foreach (var candidate in Related(start, combinator, visited))
                            if (compound.Matches(candidate, this, scopeHost))
                            {
                                if (last) return true;
                                next.Add(candidate);
                            }
                    (current, next) = (next, current);
                    next.Clear();
                }
            }
            return false;
        }
        finally { _matchingHas = false; }

        static IEnumerable<IElement> Related(IElement anchor, char relation, HashSet<IElement>? visited)
        {
            switch (relation)
            {
                case '>':
                    foreach (var child in anchor.Children) yield return child;
                    break;
                case '+':
                    if (anchor.NextElementSibling is { } sibling) yield return sibling;
                    break;
                case '~':
                    for (var next = anchor.NextElementSibling; next is not null && visited?.Add(next) != false; next = next.NextElementSibling)
                        yield return next;
                    break;
                default:
                    var node = anchor.FirstChild;
                    while (node is not null)
                    {
                        var fresh = true;
                        if (node is IElement child && (fresh = visited?.Add(child) != false)) yield return child;
                        node = NextNode(node, anchor, descend: fresh);
                    }
                    break;
            }
        }
    }

    private static bool TryRelativeSelector(string selector, out char relation, out Rule rule, NestingSelectors? parents = null)
    {
        relation = selector[0] is '>' or '+' or '~' ? selector[0] : ' ';
        var relative = relation == ' ' ? selector.AsSpan() : selector.AsSpan(1);
        return Rule.TryParse(relative, [], [], 0, out rule, parents: parents) && rule.Pseudo is null &&
               !rule.Parts.Any(static part => part.Pseudos.Any(static p => p.StartsWith("has(", StringComparison.Ordinal)));
    }

    private static IEnumerable<string> SplitSelectorList(string text)
    {
        var start = 0;
        var depth = 0;
        var quote = (char)0;
        for (var index = 0; index <= text.Length; index++)
        {
            var current = index < text.Length ? text[index] : ',';
            if (quote != 0)
            {
                if (current == quote && (index == 0 || text[index - 1] != (char)92)) quote = (char)0;
                continue;
            }
            if (current is (char)39 or (char)34) { quote = current; continue; }
            if (current == '(') depth++;
            else if (current == ')') depth = Math.Max(0, depth - 1);
            else if (current == ',' && depth == 0)
            {
                var part = text[start..index].Trim();
                if (part.Length > 0) yield return part;
                start = index + 1;
            }
        }
    }

    private static readonly char[] HtmlSpace = [' ', '\t', '\r', '\n', '\f'];

    private bool MatchesPseudo(IElement element, string pseudo, IElement? scopeHost, NestingSelectors? parents) => pseudo switch
    {
        "&" => parents is not null && MatchesNesting(element, parents, scopeHost),
        "checked" => element is IHtmlInputElement input && IsCheckable(input) && input.IsChecked ||
            element is IHtmlOptionElement { IsSelected: true },
        "disabled" => IsControl(element) && IsDisabled(element),
        "enabled" => IsControl(element) && !IsDisabled(element),
        "required" => CanRequire(element) && element.HasAttribute("required"),
        "optional" => CanRequire(element) && !element.HasAttribute("required"),
        "focus" or "focus-visible" => ReferenceEquals(_focused, element),
        "focus-within" => Contains(element, _focused),
        "popover-open" => element.HasAttribute("popover") && element.HasAttribute("open"),
        "hover" => Contains(element, _hovered),
        "active" => Contains(element, _active),
        "link" or "any-link" => element.LocalName is "a" or "area" && element.HasAttribute("href"),
        "root" => element.Parent is IDocument,
        _ when pseudo.StartsWith("state(", StringComparison.Ordinal) => HtmlScriptHost.HasCustomState(element, pseudo[6..^1]),
        _ when pseudo.StartsWith("is(", StringComparison.Ordinal) || pseudo.StartsWith("where(", StringComparison.Ordinal)
            => MatchesSelectorList(element, pseudo, scopeHost, parents),
        _ when pseudo.StartsWith("not(", StringComparison.Ordinal)
            => !MatchesSelectorList(element, pseudo, scopeHost, parents),
        _ when pseudo.StartsWith("has(", StringComparison.Ordinal)
            => MatchesHasSelector(element, pseudo, scopeHost, parents),
        "first-child" => element.PreviousElementSibling is null,
        "last-child" => element.NextElementSibling is null,
        "only-child" => element.PreviousElementSibling is null && element.NextElementSibling is null,
        _ => false
    };

    private static bool IsControl(IElement element) => element.LocalName is "button" or "fieldset" or "input" or "optgroup" or "option" or "select" or "textarea";
    private static bool IsCheckable(IHtmlInputElement input) => input.Type is "checkbox" or "radio";
    private static bool CanRequire(IElement element) => element.LocalName is "select" or "textarea" ||
        element is IHtmlInputElement input && input.Type is not ("hidden" or "range" or "color" or "button" or "submit" or "reset" or "image");

    private static bool IsDisabled(IElement element)
    {
        if (element.HasAttribute("disabled")) return true;
        if (element.LocalName == "option") return element.ParentElement is { LocalName: "optgroup" } group && group.HasAttribute("disabled");
        if (element.LocalName == "optgroup") return false;
        for (var parent = element.ParentElement; parent is not null; parent = parent.ParentElement)
        {
            if (parent.LocalName != "fieldset" || !parent.HasAttribute("disabled")) continue;
            var legend = parent.Children.FirstOrDefault(static child => child.LocalName == "legend");
            if (legend is null || !Contains(legend, element)) return true;
        }
        return false;
    }

    private static bool Contains(IElement element, IElement? descendant)
    {
        for (var cursor = descendant; cursor is not null; cursor = cursor.ParentElement)
            if (ReferenceEquals(cursor, element)) return true;
        return false;
    }

    private static HtmlStyle DefaultStyle(IElement element, in HtmlStyle parent, bool dark, bool generated)
    {
        var style = new HtmlStyle(parent.Text)
        {
            Variables = parent.Variables,
            BorderCollapse = parent.BorderCollapse,
            BorderSpacingX = parent.BorderSpacingX,
            BorderSpacingY = parent.BorderSpacingY,
            CaptionBottom = parent.CaptionBottom,
            FontFamilyList = parent.FontFamilyList,
            FontWeight = parent.FontWeight,
            TextAlign = parent.TextAlign,
            TextShadows = parent.TextShadows,
            TextTransform = parent.TextTransform,
            TextIndent = parent.TextIndent,
            LetterSpacing = parent.LetterSpacing,
            WordSpacing = parent.WordSpacing,
            ListStyleType = parent.ListStyleType,
            MarkerInside = parent.MarkerInside,
            WhiteSpace = parent.WhiteSpace,
            LineHeight = parent.LineHeight,
            UnitlessLineHeight = parent.UnitlessLineHeight,
            Visible = parent.Visible
        };
        if (generated) return style;
        if (element.LocalName == "html")
        {
            style.Background = dark ? Color.FromRgb(30, 30, 30) : Color.FromRgb(255, 255, 255);
            style.Text = style.Text with { Color = dark ? Color.FromRgb(232, 232, 232) : Color.FromRgb(0, 0, 0) };
        }
        switch (element.LocalName)
        {
            case "html": case "main": case "section": case "article": case "aside": case "nav": case "header":
            case "footer": case "div": case "form": case "dt":
            case "dd": case "figcaption": case "address": case "details":
            case "table": case "thead": case "tbody": case "tfoot": case "tr": case "caption":
                style.Display = HtmlDisplay.Block;
                if (element.LocalName == "dd") style.Margin = default(CssEdges) with { Left = new(40) };
                if (element.LocalName == "address") style.Text = style.Text with { Italic = true };
                if (element.LocalName == "caption") style.TextAlign = "center";
                if (element.LocalName == "table")
                {
                    style.BorderBox = true;
                    style.BorderCollapse = false;
                    style.BorderSpacingX = style.BorderSpacingY = AttributeLength(element, "cellspacing") ?? new(2);
                }
                if (element.LocalName is "tr" or "thead" or "tbody" or "tfoot")
                    style.VerticalAlign = element.LocalName == "tr" ? parent.VerticalAlign : HtmlVerticalAlign.Middle;
                break;
            case "th":
                style.FontWeight = 700;
                style.Text = style.Text with { Bold = true };
                style.TextAlign = "center";
                break;
            case "summary":
                style.Display = HtmlDisplay.Block;
                if (HtmlPage.IsDisclosureSummary(element))
                {
                    style.Display = HtmlDisplay.ListItem;
                    style.MarkerInside = true;
                    style.ListStyleType = element.ParentElement!.HasAttribute("open") ? "disclosure-open" : "disclosure-closed";
                }
                break;
            case "li":
                style.Display = HtmlDisplay.ListItem;
                style.ListStyleType = MarkerType(element.GetAttribute("type"), style.ListStyleType);
                break;
            case "ul": case "ol": case "menu": case "dl":
                style.Display = HtmlDisplay.Block;
                var depth = 0;
                for (var ancestor = element.ParentElement; ancestor is not null && depth < 2; ancestor = ancestor.ParentElement)
                    if (ancestor.LocalName is "ul" or "ol" or "menu" or "dl") depth++;
                if (depth == 0) style.Margin = new(new(1, CssUnit.Em), default, new(1, CssUnit.Em), default);
                if (element.LocalName != "dl")
                {
                    style.Padding = new(default, default, default, new(40));
                    var defaultMarker = element.LocalName == "ol" ? "decimal" : depth switch { 0 => "disc", 1 => "circle", _ => "square" };
                    style.ListStyleType = MarkerType(element.GetAttribute("type"), defaultMarker);
                }
                break;
            case "body":
                style.Display = HtmlDisplay.Block;
                style.Margin = new(new CssLength(8));
                break;
            case "p": case "blockquote": case "pre": case "figure":
                style.Display = HtmlDisplay.Block;
                var vertical = new CssLength(1, CssUnit.Em);
                var horizontal = element.LocalName is "blockquote" or "figure" ? new CssLength(40) : default;
                style.Margin = new(vertical, horizontal, vertical, horizontal);
                if (element.LocalName == "pre")
                {
                    style.FontFamilyList = "monospace";
                    style.Text = style.Text with { FontFamily = "monospace" };
                    style.WhiteSpace = HtmlWhiteSpace.Pre;
                }
                break;
            case "h1": case "h2": case "h3": case "h4": case "h5": case "h6":
                style.Display = HtmlDisplay.Block;
                var (scale, margin) = element.LocalName switch
                {
                    "h1" => (2, .67), "h2" => (1.5, .83), "h3" => (1.17, 1),
                    "h4" => (1, 1.33), "h5" => (.83, 1.67), _ => (.67, 2.33)
                };
                style.FontWeight = 700;
                style.Text = style.Text with { Bold = true, FontSize = Math.Clamp(parent.Text.FontSize * scale, 1, 512) };
                var headingMargin = new CssLength(margin, CssUnit.Em);
                style.Margin = new(headingMargin, default, headingMargin, default);
                break;
            case "b": case "strong":
                style.FontWeight = RelativeWeight(parent.FontWeight, true);
                style.Text = style.Text with { Bold = style.FontWeight >= 600 };
                break;
            case "i": case "em": case "cite": case "var":
                style.Text = style.Text with { Italic = true };
                break;
            case "small": case "sub": case "sup":
                style.Text = style.Text with { FontSize = Math.Max(1, parent.Text.FontSize / 1.2) };
                if (element.LocalName == "sub") style.VerticalAlign = HtmlVerticalAlign.Sub;
                if (element.LocalName == "sup") style.VerticalAlign = HtmlVerticalAlign.Super;
                break;
            case "abbr" when element.HasAttribute("title"):
            case "u": case "ins": style.TextDecorationLine = "underline"; break;
            case "s": case "strike": case "del": style.TextDecorationLine = "line-through"; break;
            case "mark":
                style.Text = style.Text with { Color = Color.FromRgb(0, 0, 0) };
                style.Background = Color.FromRgb(255, 255, 0);
                break;
            case "code": case "kbd": case "samp":
                style.FontFamilyList = "monospace";
                style.Text = style.Text with { FontFamily = "monospace" };
                break;
            case "a" when element.HasAttribute("href"):
                style.TextDecorationLine = "underline";
                style.Text = style.Text with { Color = dark ? Color.FromRgb(104, 179, 255) : Color.FromRgb(0, 0, 238) };
                break;
            case "input" when string.Equals(element.GetAttribute("type"), "hidden", StringComparison.OrdinalIgnoreCase):
                style.Display = HtmlDisplay.None;
                break;
            case "datalist": case "template": case "source": case "track":
                style.Display = HtmlDisplay.None;
                break;
            case "slot":
                style.Display = HtmlDisplay.Contents;
                break;
            case "img": case "meter": case "progress":
                style.Display = HtmlDisplay.InlineBlock;
                if (element.LocalName == "progress")
                {
                    style.VerticalAlign = HtmlVerticalAlign.Length;
                    style.VerticalAlignOffset = new(-.2, CssUnit.Em);
                }
                break;
            case "legend":
                style.Display = HtmlDisplay.Block;
                style.Padding = new(default, new(2), default, new(2));
                break;
            case "fieldset":
                style.Display = HtmlDisplay.Block;
                style.Margin = new(default, new(2), default, new(2));
                style.Padding = new(new(.35, CssUnit.Em), new(.75, CssUnit.Em), new(.625, CssUnit.Em), new(.75, CssUnit.Em));
                SetBorder(ref style, default, new(2), HtmlBorderStyle.Groove, Color.FromRgb(192, 192, 192));
                break;
            case "input": case "select": case "textarea": case "button":
                SetControlDefaults(ref style, element);
                break;
            case "hr":
                style.Display = HtmlDisplay.Block;
                SetBorder(ref style, default, new(1), HtmlBorderStyle.Inset, Color.FromRgb(128, 128, 128));
                var halfEm = new CssLength(.5, CssUnit.Em);
                style.Margin = new(halfEm, default, halfEm, default);
                break;
        }
        if (element.LocalName is "table" or "td" or "th" or "tr" or "col" or "colgroup" or "thead" or "tbody" or "tfoot")
        {
            style.Width = AttributeLength(element, "width", true);
            style.Height = AttributeLength(element, "height", true);
            if (element.LocalName is "table" or "td" or "th")
            {
                var table = element;
                while (table is not null && table.LocalName != "table") table = table.ParentElement;
                if (element != table)
                {
                    style.Padding = new(AttributeLength(table, "cellpadding") ?? new CssLength(1));
                    style.VerticalAlign = element.ParentElement?.LocalName == "tr" ? parent.VerticalAlign : HtmlVerticalAlign.Middle;
                }
                if (table?.HasAttribute("border") == true && (AttributeLength(table, "border") ?? new CssLength(1)) is { Value: > 0 } border)
                    SetBorder(ref style, default, table == element ? border : new(1), table == element ? HtmlBorderStyle.Outset : HtmlBorderStyle.Inset, Color.FromRgb(128, 128, 128));
            }
            if (element.GetAttribute("valign")?.ToLowerInvariant() is { } align && align is "top" or "middle" or "bottom" or "baseline")
                style.VerticalAlign = ParseVerticalAlign(align) ?? style.VerticalAlign;
            if (element.GetAttribute("align")?.ToLowerInvariant() is { } textAlign && textAlign is "left" or "right" or "center" or "justify")
                style.TextAlign = textAlign;
        }
        if (element.HasAttribute("hidden"))
            style.Display = HtmlDisplay.None;
        return style;
    }

    private static string MarkerType(string? type, string fallback) => type switch
    {
        "1" => "decimal", "i" => "lower-roman", "I" => "upper-roman", "a" => "lower-alpha", "A" => "upper-alpha",
        _ => type?.ToLowerInvariant() switch { "disc" => "disc", "circle" => "circle", "square" => "square", _ => fallback }
    };

    private static CssLength? AttributeLength(IElement? element, string name, bool allowPercent = false)
    {
        var value = (element?.GetAttribute(name)).AsSpan().Trim();
        if (allowPercent && value.EndsWith("%") && TryLength(value, false, out var percent)) return percent;
        return TryNumber(value, out var n) && n >= 0 ? new(Math.Min(n, 1_000_000)) : null;
    }

    private static void SetControlDefaults(ref HtmlStyle style, IElement element)
    {
        var type = element is IHtmlInputElement input ? input.Type : element.LocalName;
        style.Display = HtmlDisplay.InlineBlock;
        style.FontFamilyList = type == "textarea" ? "monospace" : "Arial";
        style.FontWeight = 400;
        style.Text = new(style.FontFamilyList, 40d / 3, false, false,
            IsDisabled(element) ? Color.FromRgb(109, 109, 109) : Color.FromRgb(0, 0, 0));
        style.LineHeight = null;
        style.UnitlessLineHeight = false;
        style.WhiteSpace = type == "textarea" ? HtmlWhiteSpace.PreWrap : HtmlWhiteSpace.Normal;
        style.LetterSpacing = style.WordSpacing = style.TextIndent = default;
        style.TextTransform = "none";
        style.TextAlign = "start";
        style.BorderBox = type is "checkbox" or "radio" or "select" or "button" or "submit" or "reset" or "color" or "search";
        var border = Color.FromRgb(118, 118, 118);
        switch (type)
        {
            case "radio": style.Margin = new(new(3), new(3), default, new(5)); break;
            case "checkbox": style.Margin = new(new(3), new(3), new(3), new(4)); break;
            case "range": style.Margin = new(new CssLength(2)); break;
            case "image": case "file": break;
            case "button": case "submit": case "reset": case "color":
                style.TextAlign = "center";
                style.Padding = type == "color" ? new(new CssLength(1)) : new(new(1), new(6), new(1), new(6));
                style.Background = Color.FromRgb(239, 239, 239);
                SetBorder(ref style, default, new(2), HtmlBorderStyle.Outset, border);
                break;
            case "select": case "textarea":
                if (type == "textarea") style.Padding = new(new CssLength(2));
                SetBorder(ref style, default, new(1), HtmlBorderStyle.Solid, border);
                break;
            default:
                style.Padding = new(new(1), new(2), new(1), new(2));
                SetBorder(ref style, default, new(2), HtmlBorderStyle.Inset, border);
                break;
        }
    }

    private static void ReadRules(ReadOnlySpan<char> css, ParsedSheet sheet, RuleConditions conditions, IElement? link, int depth)
    {
        if (depth > 32) return;
        var media = conditions.Media;
        while (!(css = css.TrimStart()).IsEmpty)
        {
            var isAtRule = css[0] == '@';
            var opening = FindDelimiter(css, isAtRule ? "{;" : "{");
            if (opening < 0)
                break;
            if (css[opening] == ';')
            {
                css = css[(opening + 1)..];
                continue;
            }
            var selectors = css[..opening];
            css = css[(opening + 1)..];
            var closing = EndBlock(css);
            if (closing < 0)
                break;
            if (!isAtRule)
                ReadStyleRule(selectors, css[..closing], sheet, conditions, link, depth);
            else if (selectors.StartsWith("@keyframes", StringComparison.OrdinalIgnoreCase) && selectors.Length > 10 && char.IsWhiteSpace(selectors[10]))
                ReadKeyframes(sheet, selectors[10..].Trim().ToString(), css[..closing], media);
            else if (!conditions.Starting && selectors.TrimEnd().Equals("@font-face", StringComparison.OrdinalIgnoreCase))
                ReadFontFace(sheet, css[..closing], media, link);
            else if (conditions.TryGroup(selectors, out var nested))
                ReadRules(css[..closing], sheet, nested, link, depth + 1);
            css = css[(closing + 1)..];
        }
    }

    private readonly Dictionary<string, bool> _mediaMatches = new(StringComparer.Ordinal);

    internal static bool MatchHostMedia(string media, HtmlLayoutMetrics metrics, bool reducedMotion)
    {
        var styles = new HtmlStyles();
        styles.BeginLayout(metrics.Width, metrics.Height, null, null, null, viewportRange: metrics.ViewportRange,
            reducedMotion: reducedMotion);
        return styles.MatchesMedia(StripComments(media));
    }

    private bool MatchesAllMedia(string[] queries)
    {
        foreach (var query in queries)
            if (!MatchesMedia(query)) return false;
        return true;
    }

    private bool MatchesMedia(string media)
    {
        if (_mediaMatches.TryGetValue(media, out var match)) return match;
        foreach (var query in media.ToLowerInvariant().Split(','))
            if (MatchesMediaQuery(query.AsSpan().Trim())) return _mediaMatches[media] = true;
        return _mediaMatches[media] = false;
    }

    private bool MatchesMediaQuery(ReadOnlySpan<char> query)
    {
        var negate = ReadWord(ref query, "not");
        if (!negate) ReadWord(ref query, "only");
        var result = true;
        if (query.IsEmpty) return false;
        if (query[0] != '(')
        {
            var space = query.IndexOfAny(" \t\r\n\f");
            var type = space < 0 ? query : query[..space];
            result = type is "screen" or "all";
            if (space < 0) return result != negate;
            query = query[space..].TrimStart();
            if (!ReadWord(ref query, "and")) return false;
        }
        while (!query.IsEmpty)
        {
            if (query[0] != '(') return false;
            var end = query.IndexOf(')');
            if (end < 0) return false;
            result &= MatchesMediaFeature(query[1..end].Trim());
            query = query[(end + 1)..].TrimStart();
            if (query.IsEmpty) return result != negate;
            if (!ReadWord(ref query, "and") || query.IsEmpty) return false;
        }
        return false;
    }

    private bool MatchesMediaFeature(ReadOnlySpan<char> feature)
    {
        var separator = feature.IndexOf(':');
        if (separator < 0) return feature switch
        {
            "width" => _width > 0, "height" => _height > 0, "prefers-reduced-motion" => _reducedMotion,
            "hover" or "any-hover" or "pointer" or "any-pointer" => true, _ => false
        };
        var name = feature[..separator].TrimEnd();
        var value = feature[(separator + 1)..].Trim();
        if (name is "orientation")
            return value is "portrait" ? _height >= _width : value is "landscape" && _width > _height;
        if (name is "hover" or "any-hover") return value is "hover";
        if (name is "pointer" or "any-pointer") return value is "fine";
        if (name is "prefers-color-scheme") return value is "light";
        if (name is "display-mode") return value is "browser";
        if (name is "color-gamut") return value is "srgb";
        if (name is "prefers-reduced-motion") return value is "reduce" ? _reducedMotion : value is "no-preference" && !_reducedMotion;
        if (value.Contains('v')) value = ResolveViewportUnits("width", value.ToString(), _width, _height, _viewportRange);
        if (!TryLength(value, false, out var length) || length.Unit == CssUnit.Percent) return false;
        var boundary = length.Resolve(0, HtmlTextStyle.Default.FontSize, HtmlTextStyle.Default.FontSize);
        return name switch
        {
            "min-width" => _width >= boundary, "max-width" => _width <= boundary, "width" => _width == boundary,
            "min-height" => _height >= boundary, "max-height" => _height <= boundary, "height" => _height == boundary,
            _ => false
        };
    }

    private static bool ReadWord(ref ReadOnlySpan<char> text, string word)
    {
        if (!text.StartsWith(word, StringComparison.Ordinal) || (text.Length > word.Length && !char.IsWhiteSpace(text[word.Length])))
            return false;
        text = text[word.Length..].TrimStart();
        return true;
    }

    private static string StripComments(string css) => !css.Contains("/*", StringComparison.Ordinal) ? css :
        Comments.Replace(css, static match => match.Value[0] == '/' ? "" : match.Value);

    internal static string DecodeCssString(string text)
    {
        if (!text.Contains('\\')) return text;
        var result = new System.Text.StringBuilder(text.Length);
        for (var i = 0; i < text.Length;)
        {
            var c = text[i++];
            if (c != '\\') { result.Append(c); continue; }
            if (i == text.Length) break;
            var start = i;
            while (i < text.Length && i - start < 6 && char.IsAsciiHexDigit(text[i])) i++;
            if (i > start)
            {
                var scalar = int.Parse(text.AsSpan(start, i - start), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
                result.Append(scalar != 0 && System.Text.Rune.IsValid(scalar) ? char.ConvertFromUtf32(scalar) : "\uFFFD");
                // A hex escape consumes one optional CSS whitespace terminator.
                if (i >= text.Length || text[i] is not (' ' or '\t' or '\r' or '\n' or '\f')) continue;
            }
            else if (text[i] is not ('\r' or '\n' or '\f')) result.Append(text[i]);
            if (text[i++] == '\r' && i < text.Length && text[i] == '\n') i++;
        }
        return result.ToString();
    }

    private static int EndBlock(ReadOnlySpan<char> css)
    {
        var level = 1;
        var offset = 0;
        while (offset < css.Length)
        {
            var delimiter = FindDelimiter(css[offset..], "{}");
            if (delimiter < 0)
                return -1;
            offset += delimiter;
            if (css[offset] == '{')
                level++;
            else if (--level == 0)
                return offset;
            offset++;
        }
        return -1;
    }

    private static int FindDelimiter(ReadOnlySpan<char> css, string delimiters)
    {
        var parentheses = 0;
        var quote = '\0';
        for (var i = 0; i < css.Length; i++)
        {
            var character = css[i];
            if (character == '\\')
            {
                i++;
                continue;
            }
            if (quote != '\0')
            {
                if (character == quote)
                    quote = '\0';
                continue;
            }
            if (character is '\'' or '"')
                quote = character;
            else if (character is '(' or '[')
                parentheses++;
            else if (character is ')' or ']')
            {
                if (parentheses == 0 && delimiters.Contains(character)) return i;
                parentheses = Math.Max(0, parentheses - 1);
            }
            else if (parentheses == 0 && delimiters.Contains(character))
                return i;
        }
        return -1;
    }

    // Deliberately omit fallback mappings (e.g. flow-root to block) and properties ignored by layout.
    internal static bool SupportsDeclaration(string property, string value)
    {
        if (property.Length > 128 || value.Length > 4096) return false;
        var name = property.Trim().ToLowerInvariant();
        value = ResolveViewportUnits(name, value, 100, 100);
        var keyword = StripComments(value).Trim().ToLowerInvariant();
        if (keyword.Length == 0) return false;
        return name switch
        {
            "display" => ParseDisplay(keyword) is not null,
            "container-type" => keyword is "inline-size" or "size" or "normal",
            "box-sizing" => keyword is "border-box" or "content-box",
            "aspect-ratio" => keyword == "auto" || TryAspectRatio(keyword, out _),
            "float" => keyword is "none" or "left" or "right" or "inline-start" or "inline-end",
            "clear" => keyword is "none" or "left" or "right" or "inline-start" or "inline-end" or "both",
            "vertical-align" => ParseVerticalAlign(keyword) is not null || TryLength(keyword, true, out _),
            "transform" => keyword == "none" || CssTransform.IsValid(value),
            "translate" => CssTransform.IsValidIndividual("translate", keyword),
            "rotate" => CssTransform.IsValidIndividual("rotate", keyword),
            "scale" => CssTransform.IsValidIndividual("scale", keyword),
            "transform-origin" => CssTransform.IsValidOrigin(value),
            "position" => keyword is "static" or "relative" or "absolute" or "fixed" or "sticky",
            "overflow" => TryOverflow(keyword, out _, out _),
            "overflow-x" or "overflow-y" => ParseOverflow(keyword) is not null || keyword is "inherit" or "initial" or "unset",
            "inset" => TryInsets(keyword, out _),
            "top" or "right" or "bottom" or "left" => TryOffset(keyword, out _),
            "width" or "height" => keyword == "auto" || TryLength(keyword, false, out _),
            "min-width" or "min-height" or "max-width" or "max-height" => TryLength(keyword, false, out _),
            "color" or "background" or "background-color" or "border-color" or "border-top-color" or "border-right-color" or
                "border-bottom-color" or "border-left-color" or "outline-color" or "text-decoration-color" => HtmlCssSupport.SupportsColor(name, keyword),
            "border" or "border-top" or "border-right" or "border-bottom" or "border-left" or "outline" =>
                TryBorder(keyword, HtmlTextStyle.Default.Color, out _, out _, out _, out _),
            "opacity" => TryOpacity(keyword, out _),
            "filter" => TryAnimationBlur(keyword, out _),
            "clip-path" => TryAnimationClip(keyword, out _),
            "offset-path" => TryOffsetPath(keyword, out _),
            "offset-distance" => TryLength(keyword, true, out _),
            _ when IsAnimationDeclaration(name) => new AnimationLists().Read(name, value.Trim(), null, false),
            "visibility" => keyword is "visible" or "hidden" or "collapse" or "inherit" or "initial" or "unset",
            "border-radius" => TryLength(keyword, false, out _),
            "columns" or "column-count" or "column-width" => TryColumns(name, keyword, out _, out _),
            "column-fill" => keyword is "balance" or "auto",
            "gap" or "row-gap" or "column-gap" => TryGaps(name, keyword, out _, out _),
            "margin-block-start" or "margin-block-end" or "margin-inline-start" or "margin-inline-end" => TryEdge(keyword, true, out _),
            "padding-block-start" or "padding-block-end" or "padding-inline-start" or "padding-inline-end" => TryEdge(keyword, false, out _),
            "grid-template-columns" or "grid-template-rows" => TryTracks(keyword, out _),
            "grid-auto-columns" or "grid-auto-rows" => keyword == "initial" || TryTracks(keyword, out var implicitTracks, false) && implicitTracks is not null,
            "grid-auto-flow" => keyword is "row" or "column" or "initial",
            "justify-items" or "justify-self" => TryAlign(keyword, out var alignment) && alignment <= HtmlAlign.Stretch,
            "place-items" or "place-self" => TryPlaceAlignment(keyword, out _, out _),
            _ => false
        };
    }

    internal static bool SupportsCondition(string condition)
    {
        if (condition.Length > 4096) return false;
        var text = StripComments(condition).AsSpan().Trim();
        if (text.StartsWith("selector(", StringComparison.OrdinalIgnoreCase) && text[^1] == ')')
        {
            var selector = text[9..^1];
            if (selector.Trim() is "&") return true;
            if (selector.Contains('\\') || !Rule.TryParse(selector, [], [], 0, out var rule)) return false;
            return rule.Parts.All(part => ValidName(part.Tag) && part.Ids.All(ValidName) && part.Classes.All(ValidName) &&
                part.Attributes.All(attribute => ValidName(attribute.Name) && attribute.Flag != 's') &&
                part.Pseudos.All(pseudo => pseudo is "checked" or "disabled" or "enabled" or "required" or "optional" or
                    "focus" or "focus-within" or "popover-open" or "hover" or "active" or "link" or "any-link" or "root" or
                    "first-child" or "last-child" or "only-child" || pseudo.StartsWith("is(") || pseudo.StartsWith("where(") || pseudo.StartsWith("not(") ||
                    pseudo.StartsWith("has(", StringComparison.Ordinal) && SupportsRelativeSelectors(pseudo[4..^1])));
        }
        if (text.Length < 3) return false;
        // CSS.supports accepts a bare declaration as well as a parenthesized condition.
        var body = text[0] == '(' && text[^1] == ')' ? text[1..^1] : text;
        var colon = body.IndexOf(':');
        return colon > 0 && SupportsDeclaration(body[..colon].ToString(), body[(colon + 1)..].ToString());

        static bool ValidName(string? name) => name is null || (!char.IsAsciiDigit(name[0]) &&
            (name[0] != '-' || name.Length > 1 && !char.IsAsciiDigit(name[1])));
    }

    private static HtmlDisplay? ParseDisplay(string value) => value switch
    {
        "none" => HtmlDisplay.None, "block" => HtmlDisplay.Block, "inline" => HtmlDisplay.Inline, "contents" => HtmlDisplay.Contents, "list-item" => HtmlDisplay.ListItem,
        "inline-block" => HtmlDisplay.InlineBlock, "flex" => HtmlDisplay.Flex, "inline-flex" => HtmlDisplay.InlineFlex,
        "grid" => HtmlDisplay.Grid, "inline-grid" => HtmlDisplay.InlineGrid, _ => null
    };

    private static HtmlOverflow? ParseOverflow(string keyword) => keyword switch
    {
        "visible" => HtmlOverflow.Visible, "hidden" => HtmlOverflow.Hidden, "clip" => HtmlOverflow.Clip,
        "auto" or "overlay" => HtmlOverflow.Auto, "scroll" => HtmlOverflow.Scroll, _ => null
    };

    private static bool TryOverflow(string keyword, out HtmlOverflow x, out HtmlOverflow y)
    {
        x = y = HtmlOverflow.Visible;
        if (keyword is "inherit" or "initial" or "unset") return true;
        var parts = keyword.Split(HtmlSpace, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 2 || ParseOverflow(parts[0]) is not { } first ||
            ParseOverflow(parts[^1]) is not { } last) return false;
        (x, y) = (first, last);
        return true;
    }

    private static HtmlOverflow ComputeOverflow(HtmlOverflow axis, HtmlOverflow other) =>
        other is HtmlOverflow.Visible or HtmlOverflow.Clip ? axis : axis switch
        {
            HtmlOverflow.Visible => HtmlOverflow.Auto,
            HtmlOverflow.Clip => HtmlOverflow.Hidden,
            _ => axis
        };

    private static bool SupportsRelativeSelectors(string selectors)
    {
        var found = false;
        foreach (var selector in SplitSelectorList(selectors))
        {
            if (!TryRelativeSelector(selector, out _, out _)) return false;
            found = true;
        }
        return found;
    }

    private static bool TryColumns(string name, string value, out int count, out CssLength? width)
    {
        count = 0;
        width = null;
        if (value is "initial" or "unset" or "inherit") return true;
        var parts = CssTokens(value);
        if (parts.Count is < 1 or > 2 || parts.Count == 2 && name != "columns") return false;
        foreach (var part in parts)
        {
            if (part == "auto") continue;
            if (name != "column-width" && count == 0 &&
                int.TryParse(part, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && n > 0)
                count = Math.Min(128, n);
            else if (name != "column-count" && width is null && TryLength(part, false, out var length) && length.Unit != CssUnit.Percent)
                width = length;
            else return false;
        }
        return true;
    }

    private static bool TryGaps(string name, string value, out CssLength first, out CssLength second)
    {
        first = second = default;
        var parts = CssTokens(value);
        if (parts.Count is < 1 or > 2 || parts.Count == 2 && name != "gap" || !TryGap(parts[0], out first)) return false;
        second = first;
        return parts.Count == 1 || TryGap(parts[1], out second);
    }

    internal static string NormalizePropertyName(string name)
    {
        name = name.StartsWith("--", StringComparison.Ordinal) ? name : name.ToLowerInvariant();
        return name is "-webkit-transform" or "-moz-transform" or "-ms-transform" or "-o-transform" ? "transform" :
            name is "-webkit-transform-origin" or "-moz-transform-origin" or "-ms-transform-origin" or "-o-transform-origin"
                ? "transform-origin" : name;
    }

    private static Declaration[] ReadDeclarations(ReadOnlySpan<char> css)
    {
        List<Declaration> declarations = [];
        while (!css.IsEmpty)
        {
            var end = FindDelimiter(css, ";");
            var declaration = end < 0 ? css : css[..end];
            css = end < 0 ? [] : css[(end + 1)..];
            var colon = declaration.IndexOf(':');
            if (colon <= 0)
                continue;
            var name = declaration[..colon].Trim().ToString();
            name = NormalizePropertyName(name);
            var value = declaration[(colon + 1)..].Trim();
            var bang = FindDelimiter(value, "!");
            var important = bang >= 0 && value[(bang + 1)..].Trim().Equals("important", StringComparison.OrdinalIgnoreCase);
            if (important)
                value = value[..bang].TrimEnd();
            if (!value.IsEmpty || name.StartsWith("--", StringComparison.Ordinal))
                declarations.Add(new(name, value.ToString(), important));
        }
        return [.. declarations];
    }

    // Custom properties inherit their computed token streams, not expressions to be
    // re-evaluated in the descendant. Resolve forward references once per element.
    private static Dictionary<string, string> ResolveVariables(Dictionary<string, string> local, IReadOnlyDictionary<string, string>? parent)
    {
        Dictionary<string, string> result = parent is null ? new(StringComparer.Ordinal) : new(parent, StringComparer.Ordinal);
        var stack = new List<string>();
        var cyclic = new HashSet<string>(StringComparer.Ordinal);
        var remaining = 1_048_576;
        foreach (var name in local.Keys.ToArray()) Resolve(name);
        return result;

        string? Resolve(string name)
        {
            if (!local.TryGetValue(name, out var raw)) return result.GetValueOrDefault(name);
            var cycle = stack.IndexOf(name);
            if (cycle >= 0)
            {
                for (var i = cycle; i < stack.Count; i++) cyclic.Add(stack[i]);
                return null;
            }
            if (stack.Count >= 32 || remaining <= 0) return null;
            stack.Add(name);
            var value = raw.ToLowerInvariant() switch
            {
                "initial" => null,
                "inherit" or "unset" or "revert" => parent?.GetValueOrDefault(name),
                _ => ExpandVariables(raw, Resolve)
            };
            stack.RemoveAt(stack.Count - 1);
            local.Remove(name);
            if (value is null || cyclic.Contains(name) || (remaining -= value.Length) < 0)
            {
                result.Remove(name);
                return null;
            }
            return result[name] = value;
        }
    }

    private static string? ExpandVariables(string input, Func<string, string?> lookup, int depth = 0)
    {
        if (depth > 32 || input.Length > 65_536) return null;
        if (!input.Contains("var(", StringComparison.OrdinalIgnoreCase)) return input;
        var text = input.AsSpan();
        var result = new System.Text.StringBuilder();
        var quote = '\0';
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '\\') { i++; continue; }
            if (quote != '\0') { if (quote == ch) quote = '\0'; continue; }
            if (ch is '\'' or '"') { quote = ch; continue; }
            if (!text[i..].StartsWith("var(", StringComparison.OrdinalIgnoreCase) ||
                i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] is '-' or '_')) continue;
            result.Append(text[start..i]);
            var args = text[(i + 4)..];
            var close = FindDelimiter(args, ")");
            if (close < 0) return null;
            args = args[..close];
            var comma = FindDelimiter(args, ",");
            var key = (comma < 0 ? args : args[..comma]).Trim();
            if (key.Length <= 2 || !key.StartsWith("--")) return null;
            var replacement = lookup(key.ToString());
            if (replacement is null && comma >= 0) replacement = ExpandVariables(args[(comma + 1)..].Trim().ToString(), lookup, depth + 1);
            if (replacement is null || result.Length + replacement.Length > 65_536) return null;
            result.Append(replacement);
            i += close + 4;
            start = i + 1;
        }
        return result.Append(text[start..]).ToString().Trim();
    }

    private static int RelativeWeight(int weight, bool bolder) => bolder
        ? weight switch { < 350 => 400, < 550 => 700, _ => Math.Max(900, weight) }
        : weight switch { < 550 => Math.Min(100, weight), < 750 => 400, _ => 700 };

    private static bool TryFontSize(string value, double parentFont, double rootFont, out double size)
    {
        if (TryLength(value, false, out var length, parentFont, rootFont))
        {
            size = Math.Clamp(length.Resolve(parentFont, parentFont, rootFont), 1, 512);
            return true;
        }
        size = value.ToLowerInvariant() switch
        {
            "xx-small" => 9, "x-small" => 10, "small" => 13, "medium" => 16,
            "large" => 18, "x-large" => 24, "xx-large" => 32, "xxx-large" => 48,
            "smaller" => parentFont / 1.2, "larger" => parentFont * 1.2, _ => -1
        };
        if (size < 0) return false;
        size = Math.Clamp(size, 1, 512);
        return true;
    }

    private static void ApplyFont(ref HtmlStyle style, Declaration declaration, in HtmlStyle parent, double rootFont)
    {
        var keyword = declaration.Value.ToLowerInvariant();
        if (keyword is "inherit" or "initial" or "unset")
        {
            foreach (var name in new[] { "font-style", "font-weight", "font-size", "line-height", "font-family" })
                Apply(ref style, declaration with { Name = name }, parent, rootFont);
            return;
        }

        // Parse the whole shorthand before committing any of its longhands.
        // A slash inside a size function or quoted family is not a line-height separator.
        var rest = declaration.Value.AsSpan().Trim();
        string? posture = null, weight = null;
        var lineHeight = "normal";
        while (!rest.IsEmpty)
        {
            var end = FindDelimiter(rest, " /\t\r\n\f");
            if (end <= 0) return; // A font family must follow the size.
            var token = rest[..end].ToString();
            rest = rest[end..].TrimStart();
            var lower = token.ToLowerInvariant();
            if (TryFontSize(token, parent.Text.FontSize, rootFont, out var size))
            {
                if (!rest.IsEmpty && rest[0] == '/')
                {
                    rest = rest[1..].TrimStart();
                    end = FindDelimiter(rest, " \t\r\n\f");
                    if (end <= 0) return;
                    lineHeight = rest[..end].ToString();
                    rest = rest[end..].TrimStart();
                    if (!lineHeight.Equals("normal", StringComparison.OrdinalIgnoreCase) &&
                        !TryLength(lineHeight, false, out _) && !(TryNumber(lineHeight, out var multiplier) && multiplier >= 0)) return;
                }
                if (rest.IsEmpty || FindDelimiter(rest, "/") >= 0) return;
                Apply(ref style, new("font-style", posture ?? "normal", declaration.Important), parent, rootFont);
                Apply(ref style, new("font-weight", weight ?? "normal", declaration.Important), parent, rootFont);
                style.Text = style.Text with { FontSize = size };
                Apply(ref style, new("line-height", lineHeight, declaration.Important), parent, rootFont);
                Apply(ref style, new("font-family", rest.ToString(), declaration.Important), parent, rootFont);
                return;
            }
            if (lower == "normal") continue;
            if (posture is null && lower is "italic" or "oblique") posture = lower;
            else if (weight is null && (lower is "bold" or "bolder" or "lighter" || TryNumber(token, out var numeric) && numeric is >= 1 and <= 1000)) weight = lower;
            else return;
        }
    }

    private static void Apply(ref HtmlStyle style, Declaration declaration, in HtmlStyle parent, double rootFont)
    {
        var value = declaration.Value;
        var keyword = value.ToLowerInvariant();
        var inherit = keyword == "inherit";
        var initial = keyword == "initial";
        switch (declaration.Name)
        {
            case "container" or "container-type" or "container-name":
                ApplyContainer(ref style, declaration.Name, value, parent);
                break;
            case "display":
                style.Display = ParseDisplay(keyword) ?? (keyword switch
                {
                    // Table wrappers participate in block flow, including empty clearfix pseudo-elements.
                    "flow-root" or "table" => HtmlDisplay.Block, "initial" or "unset" => HtmlDisplay.Inline,
                    "inherit" => parent.Display, _ => style.Display
                });
                break;
            case "white-space":
                style.WhiteSpace = keyword switch
                {
                    "normal" or "initial" => HtmlWhiteSpace.Normal, "nowrap" => HtmlWhiteSpace.NoWrap,
                    "pre" => HtmlWhiteSpace.Pre, "pre-wrap" or "break-spaces" => HtmlWhiteSpace.PreWrap,
                    "pre-line" => HtmlWhiteSpace.PreLine, "inherit" or "unset" => parent.WhiteSpace, _ => style.WhiteSpace
                };
                break;
            case "color":
                if (TryColor(value, out var color, parent.Text.Color) || inherit || initial || keyword is "currentcolor" or "unset")
                    style.Text = style.Text with { Color = initial ? HtmlTextStyle.Default.Color : inherit || keyword is "currentcolor" or "unset" ? parent.Text.Color : color };
                break;
            case "font":
                ApplyFont(ref style, declaration, parent, rootFont);
                break;
            case "font-family":
                if (inherit || initial || keyword == "unset")
                {
                    style.FontFamilyList = initial ? null : parent.FontFamilyList;
                    style.Text = style.Text with
                    {
                        FontFamily = initial ? null : parent.Text.FontFamily,
                        FontFamilyList = initial ? null : parent.Text.FontFamilyList
                    };
                }
                else
                {
                    var separator = FindDelimiter(value, ",");
                    var family = (separator < 0 ? value : value[..separator]).Trim().Trim('"', '\'');
                    if (family.Length > 0)
                    {
                        style.FontFamilyList = value;
                        style.Text = style.Text with { FontFamily = family, FontFamilyList = value };
                    }
                }
                break;
            case "font-size":
                if (inherit || initial || keyword == "unset")
                    style.Text = style.Text with { FontSize = initial ? HtmlTextStyle.Default.FontSize : parent.Text.FontSize };
                else if (TryFontSize(value, parent.Text.FontSize, rootFont, out var size))
                    style.Text = style.Text with { FontSize = size };
                break;
            case "font-weight":
                style.FontWeight = keyword switch
                {
                    "inherit" or "unset" => parent.FontWeight, "normal" or "initial" => 400, "bold" => 700,
                    "bolder" or "lighter" => RelativeWeight(parent.FontWeight, keyword == "bolder"),
                    _ when TryNumber(value, out var weight) && weight is >= 1 and <= 1000 => (int)Math.Round(weight),
                    _ => style.FontWeight
                };
                style.Text = style.Text with { Bold = style.FontWeight >= 600 };
                break;
            case "font-style":
                if (inherit || keyword == "unset")
                    style.Text = style.Text with { Italic = parent.Text.Italic };
                else if (keyword is "italic" or "oblique" or "normal" or "initial")
                    style.Text = style.Text with { Italic = keyword is "italic" or "oblique" };
                break;
            case "line-height":
                if (inherit || keyword == "unset") (style.LineHeight, style.UnitlessLineHeight) = (parent.LineHeight, parent.UnitlessLineHeight);
                else if (initial || keyword == "normal") (style.LineHeight, style.UnitlessLineHeight) = (null, false);
                else if (TryLength(value, false, out var lineHeight)) (style.LineHeight, style.UnitlessLineHeight) = (lineHeight, false);
                else if (TryNumber(value, out var multiplier) && multiplier >= 0)
                    (style.LineHeight, style.UnitlessLineHeight) = (new CssLength(multiplier, CssUnit.Em), true);
                break;
            case "mask": case "-webkit-mask":
                style.MaskComposite = inherit ? parent.MaskComposite : null;
                goto case "mask-image";
            case "-webkit-mask-image": case "mask-image":
                style.MaskImage = inherit ? parent.MaskImage : keyword.Contains("-gradient(") ? value : null;
                break;
            case "mask-composite": case "-webkit-mask-composite":
                style.MaskComposite = inherit ? parent.MaskComposite : keyword;
                break;
            case "background-image":
                style.BackgroundImage = inherit ? parent.BackgroundImage : keyword is "none" or "initial" or "unset" ? null : value;
                break;
            case "background-size": style.BackgroundSize = inherit ? parent.BackgroundSize : keyword; break;
            case "background-position-x": style.BackgroundPositionX = inherit ? parent.BackgroundPositionX : keyword; break;
            case "background-position-y": style.BackgroundPositionY = inherit ? parent.BackgroundPositionY : keyword; break;
            case "background-position":
                style.BackgroundPosition = inherit ? parent.BackgroundPosition : keyword;
                style.BackgroundPositionX = inherit ? parent.BackgroundPositionX : null;
                style.BackgroundPositionY = inherit ? parent.BackgroundPositionY : null;
                break;
            case "background-repeat": style.BackgroundRepeat = inherit ? parent.BackgroundRepeat : keyword; break;
            case "background-clip": case "-webkit-background-clip":
                style.BackgroundClipsToText = inherit ? parent.BackgroundClipsToText : keyword == "text";
                break;
            case "background": case "background-color":
                if (declaration.Name == "background")
                {
                    style.BackgroundImage = inherit ? parent.BackgroundImage : keyword.Contains("url(") || keyword.Contains("-gradient(") || keyword.Contains("image-set(") ? value : null;
                    style.BackgroundSize = inherit ? parent.BackgroundSize : null;
                    style.BackgroundPosition = inherit ? parent.BackgroundPosition : null;
                    style.BackgroundPositionX = inherit ? parent.BackgroundPositionX : null;
                    style.BackgroundPositionY = inherit ? parent.BackgroundPositionY : null;
                    style.BackgroundRepeat = inherit ? parent.BackgroundRepeat : null;
                    style.BackgroundClipsToText = inherit && parent.BackgroundClipsToText;
                    if (!inherit && style.BackgroundImage is not null)
                    {
                        // The final layer can carry a solid fallback below all the images.
                        style.Background = null;
                        foreach (var token in CssTokens(CssTokens(value, ",")[^1]))
                            if (TryColor(token, out var underlay, style.Text.Color)) style.Background = underlay;
                        break;
                    }
                }
                if (inherit) style.Background = parent.Background;
                else if (keyword is "none" or "initial" or "unset") style.Background = null;
                else if (TryColor(value, out var background, style.Text.Color)) style.Background = background;
                break;
            case "opacity":
                if (!TryOpacity(value, out var opacity) && !inherit && !initial && keyword != "unset") break;
                style.Opacity = style.LocalOpacity = inherit ? parent.LocalOpacity : initial || keyword == "unset" ? 1 : opacity;
                if (declaration.Important) style.ImportantAnimationProperties |= CssAnimationProperty.Opacity;
                break;
            case "filter":
                if (!TryAnimationBlur(value, out var blur) && !inherit && !initial && keyword != "unset") break;
                style.Blur = inherit ? parent.Blur : blur;
                if (declaration.Important) style.ImportantAnimationProperties |= CssAnimationProperty.Blur;
                break;
            case "offset-path":
                if (inherit) style.OffsetPath = parent.OffsetPath;
                else if (initial || keyword == "unset") style.OffsetPath = null;
                else if (TryOffsetPath(keyword, out var path)) style.OffsetPath = path;
                break;
            case "offset-distance":
                if (inherit) style.OffsetDistance = parent.OffsetDistance;
                else if (initial || keyword == "unset") style.OffsetDistance = default;
                else if (TryLength(keyword, true, out var distance)) style.OffsetDistance = distance;
                else break;
                if (declaration.Important) style.ImportantAnimationProperties |= CssAnimationProperty.OffsetDistance;
                break;
            case "clip-path":
                if (!TryAnimationClip(value, out var clip) && !inherit && !initial && keyword != "unset") break;
                style.Clip = inherit ? parent.Clip : clip;
                if (declaration.Important) style.ImportantAnimationProperties |= CssAnimationProperty.Clip;
                break;
            case "visibility":
                style.Visible = keyword switch
                {
                    "hidden" or "collapse" => false,
                    "inherit" or "unset" => parent.Visible,
                    "initial" or "visible" => true,
                    _ => style.Visible
                };
                break;
            case "box-shadow":
                if (inherit) style.BoxShadows = parent.BoxShadows;
                else if (keyword is "initial" or "unset" or "none") style.BoxShadows = null;
                else if (ParseShadows(keyword, style.Text.Color, text: false) is { } shadows) style.BoxShadows = shadows;
                break;
            case "outline": case "outline-width": case "outline-color": case "outline-style": case "outline-offset":
                ApplyOutline(ref style, declaration.Name, keyword, parent.Outline);
                break;
            case "border-radius":
                if (keyword is "initial" or "unset") style.BorderRadius = null;
                else if (TryLength(value, false, out var radius)) style.BorderRadius = radius;
                break;
            case "border": case "border-top": case "border-right": case "border-bottom": case "border-left":
                var side = declaration.Name.Length == 6 ? default : declaration.Name.AsSpan(7);
                if (keyword is "initial" or "unset") SetBorder(ref style, side, new(3), HtmlBorderStyle.None, null);
                else if (TryBorder(value, style.Text.Color, out var borderWidth, out _, out var borderColor, out var borderKind))
                    SetBorder(ref style, side, borderWidth, borderKind, borderColor);
                break;
            case "border-width": case "border-style": case "border-color":
            case "border-top-width": case "border-right-width": case "border-bottom-width": case "border-left-width":
            case "border-top-style": case "border-right-style": case "border-bottom-style": case "border-left-style":
            case "border-top-color": case "border-right-color": case "border-bottom-color": case "border-left-color":
                ApplyBorderLonghand(ref style, declaration.Name.AsSpan(7), keyword);
                break;
            case "border-collapse":
                if (keyword is "collapse" or "separate" or "initial") style.BorderCollapse = keyword == "collapse";
                else if (inherit || keyword == "unset") style.BorderCollapse = parent.BorderCollapse;
                break;
            case "caption-side":
                if (keyword is "bottom" or "top" or "initial") style.CaptionBottom = keyword == "bottom";
                else if (inherit || keyword == "unset") style.CaptionBottom = parent.CaptionBottom;
                break;
            case "border-spacing":
                var spacing = keyword.Split(HtmlSpace, StringSplitOptions.RemoveEmptyEntries);
                if (spacing.Length is 1 or 2 && TryLength(spacing[0], false, out var sx) && sx.Unit != CssUnit.Percent &&
                    TryLength(spacing[^1], false, out var sy) && sy.Unit != CssUnit.Percent)
                    (style.BorderSpacingX, style.BorderSpacingY) = (sx, sy);
                else if (inherit || keyword == "unset") (style.BorderSpacingX, style.BorderSpacingY) = (parent.BorderSpacingX, parent.BorderSpacingY);
                else if (initial) style.BorderSpacingX = style.BorderSpacingY = default;
                break;
            case "box-sizing":
                if (keyword is "border-box" or "content-box" or "initial" or "unset") style.BorderBox = keyword == "border-box";
                else if (inherit) style.BorderBox = parent.BorderBox;
                break;
            case "aspect-ratio":
                if (inherit) style.AspectRatio = parent.AspectRatio;
                else if (keyword is "initial" or "unset" or "auto") style.AspectRatio = null;
                else if (TryAspectRatio(keyword, out var ratio)) style.AspectRatio = ratio;
                break;
            case "float":
                style.Float = keyword switch
                {
                    "left" or "inline-start" => HtmlFloat.Left, "right" or "inline-end" => HtmlFloat.Right,
                    "none" or "initial" or "unset" => HtmlFloat.None, "inherit" => parent.Float, _ => style.Float
                };
                break;
            case "clear":
                style.Clear = keyword switch
                {
                    "left" or "inline-start" => HtmlClear.Left, "right" or "inline-end" => HtmlClear.Right, "both" => HtmlClear.Both,
                    "none" or "initial" or "unset" => HtmlClear.None, "inherit" => parent.Clear, _ => style.Clear
                };
                break;
            case "vertical-align":
                if (inherit) (style.VerticalAlign, style.VerticalAlignOffset) = (parent.VerticalAlign, parent.VerticalAlignOffset);
                else if (ParseVerticalAlign(keyword) is { } align) (style.VerticalAlign, style.VerticalAlignOffset) = (align, default);
                else if (TryLength(value, true, out var shift)) (style.VerticalAlign, style.VerticalAlignOffset) = (HtmlVerticalAlign.Length, shift);
                break;
            case "transform":
                if (inherit) style.Transform = parent.Transform;
                else if (keyword is "none" or "initial" or "unset") style.Transform = null;
                else if (CssTransform.IsValid(value)) style.Transform = value;
                else break;
                if (declaration.Important) style.ImportantAnimationProperties |= CssAnimationProperty.Transform;
                break;
            case "translate": case "rotate": case "scale":
                var individual = declaration.Name;
                var individualValue = keyword is "none" or "initial" or "unset" ? null : value.Trim();
                if (inherit) individualValue = individual switch { "translate" => parent.Translate, "rotate" => parent.Rotate, _ => parent.Scale };
                if (!CssTransform.IsValidIndividual(individual, individualValue ?? "none")) break;
                if (individual == "translate") style.Translate = individualValue;
                else if (individual == "rotate") style.Rotate = individualValue;
                else style.Scale = individualValue;
                if (declaration.Important)
                    style.ImportantAnimationProperties |= individual switch
                    {
                        "translate" => CssAnimationProperty.Translate,
                        "rotate" => CssAnimationProperty.Rotate,
                        _ => CssAnimationProperty.Scale
                    };
                break;
            case "transform-origin":
                if (inherit) style.TransformOrigin = parent.TransformOrigin;
                else if (keyword is "initial" or "unset") style.TransformOrigin = null;
                else if (CssTransform.IsValidOrigin(value)) style.TransformOrigin = value;
                break;
            case "text-align":
                if (keyword is "left" or "right" or "start" or "end" or "center" or "justify") style.TextAlign = keyword;
                else if (inherit || keyword == "unset") style.TextAlign = parent.TextAlign;
                else if (initial) style.TextAlign = "start";
                break;
            case "text-indent":
                if (TryLength(value, true, out var indent)) style.TextIndent = indent;
                else if (initial || inherit || keyword == "unset") style.TextIndent = initial ? default : parent.TextIndent;
                break;
            case "letter-spacing": case "word-spacing":
                var letter = declaration.Name == "letter-spacing";
                if (keyword is "normal" or "initial") value = "0";
                if (inherit || keyword == "unset")
                {
                    if (letter) style.LetterSpacing = parent.LetterSpacing;
                    else style.WordSpacing = parent.WordSpacing;
                }
                else if (TryLength(value, true, out var distance) && distance.Unit != CssUnit.Percent)
                {
                    if (letter) style.LetterSpacing = distance;
                    else style.WordSpacing = distance;
                }
                style.Text = style.Text with
                {
                    LetterSpacing = style.LetterSpacing.Resolve(0, style.Text.FontSize, rootFont),
                    WordSpacing = style.WordSpacing.Resolve(0, style.Text.FontSize, rootFont)
                };
                break;
            case "object-fit":
                if (keyword is "fill" or "contain" or "cover" or "none" or "scale-down") style.ObjectFit = keyword;
                else if (inherit) style.ObjectFit = parent.ObjectFit;
                else if (initial || keyword == "unset") style.ObjectFit = "fill";
                break;
            case "text-overflow":
                style.Ellipsis = inherit ? parent.Ellipsis : keyword == "ellipsis";
                break;
            case "content":
                style.GeneratedContent = value.Length >= 2 && value[0] is '\'' or '"' && value[^1] == value[0]
                    ? DecodeCssString(value[1..^1]) : null;
                break;
            case "text-transform":
                if (keyword is "uppercase" or "lowercase" or "capitalize" or "none") style.TextTransform = keyword;
                else if (inherit || keyword == "unset") style.TextTransform = parent.TextTransform;
                else if (initial) style.TextTransform = "none";
                break;
            case "text-shadow":
                if (inherit || keyword == "unset") style.TextShadows = parent.TextShadows;
                else if (keyword is "initial" or "none") style.TextShadows = null;
                else if (ParseShadows(keyword, style.Text.Color, text: true) is { } textShadows) style.TextShadows = textShadows;
                break;
            case "text-decoration-line": case "text-decoration": case "text-decoration-style": case "text-decoration-color":
                ApplyTextDecoration(ref style, declaration.Name, keyword, parent);
                break;
            case "list-style-type": case "list-style-position": case "list-style":
                if (declaration.Name != "list-style-type")
                {
                    if (inherit || keyword == "unset") style.MarkerInside = parent.MarkerInside;
                    else if (keyword is "inside" or "outside" or "initial" || declaration.Name == "list-style")
                        style.MarkerInside = keyword.Split(HtmlSpace).Contains("inside");
                }
                if (declaration.Name == "list-style-position") break;
                if (inherit || keyword == "unset") style.ListStyleType = parent.ListStyleType;
                else if (initial) style.ListStyleType = "disc";
                else
                {
                    if (declaration.Name == "list-style") style.ListStyleType = "disc";
                    foreach (var item in keyword.Split(HtmlSpace, StringSplitOptions.RemoveEmptyEntries))
                        if (item is not ("outside" or "inside") && !item.Contains('(')) style.ListStyleType = item;
                }
                break;
            case "columns": case "column-count": case "column-width":
                if (TryColumns(declaration.Name, keyword, out var count, out var columnWidth))
                {
                    if (declaration.Name != "column-width") style.ColumnCount = inherit ? parent.ColumnCount : count;
                    if (declaration.Name != "column-count") style.ColumnWidth = inherit ? parent.ColumnWidth : columnWidth;
                }
                break;
            case "column-fill":
                if (inherit) style.ColumnFillAuto = parent.ColumnFillAuto;
                else if (keyword is "auto" or "balance" or "initial" or "unset") style.ColumnFillAuto = keyword == "auto";
                break;
            case "width":
                if (keyword is "auto" or "initial" or "unset" or "fit-content")
                    (style.Width, style.WidthAuto, style.WidthFitContent) = (null, true, keyword == "fit-content");
                else if (inherit) (style.Width, style.WidthAuto, style.WidthFitContent) = (parent.Width, parent.Width is null, parent.WidthFitContent);
                else if (TryLength(value, false, out var widthValue)) (style.Width, style.WidthAuto, style.WidthFitContent) = (widthValue, false, false);
                break;
            case "height":
                if (keyword is "auto" or "initial" or "unset") (style.Height, style.HeightAuto) = (null, true);
                else if (inherit) (style.Height, style.HeightAuto) = (parent.Height, parent.Height is null);
                else if (TryLength(value, false, out var heightValue)) (style.Height, style.HeightAuto) = (heightValue, false);
                break;
            case "min-width": case "max-width": case "min-height": case "max-height":
                if (keyword is "none" or "auto" or "initial" or "unset" || TryLength(value, false, out _))
                {
                    CssLength? limit = TryLength(value, false, out var parsed) ? parsed : null;
                    switch (declaration.Name)
                    {
                        case "min-width": style.MinWidth = limit; break;
                        case "max-width": style.MaxWidth = limit; break;
                        case "min-height": style.MinHeight = limit; break;
                        case "max-height": style.MaxHeight = limit; break;
                    }
                }
                break;
            case "overflow":
                if (TryOverflow(keyword, out var overflowX, out var overflowY))
                    (style.OverflowX, style.OverflowY) = inherit ? (parent.OverflowX, parent.OverflowY) : (overflowX, overflowY);
                break;
            case "overflow-x":
                style.OverflowX = inherit ? parent.OverflowX : initial || keyword == "unset" ? HtmlOverflow.Visible :
                    ParseOverflow(keyword) ?? style.OverflowX;
                break;
            case "overflow-y":
                style.OverflowY = inherit ? parent.OverflowY : initial || keyword == "unset" ? HtmlOverflow.Visible :
                    ParseOverflow(keyword) ?? style.OverflowY;
                break;
            case "position":
                style.Position = keyword switch
                {
                    "static" or "initial" or "unset" => HtmlPosition.Static, "relative" => HtmlPosition.Relative,
                    "absolute" => HtmlPosition.Absolute, "fixed" => HtmlPosition.Fixed, "sticky" => HtmlPosition.Sticky, "inherit" => parent.Position,
                    _ => style.Position
                };
                break;
            case "z-index":
                if (keyword is "auto" or "initial" or "unset") style.ZIndex = null;
                else if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var zIndex)) style.ZIndex = zIndex;
                break;
            case "inset":
                if (TryInsets(keyword, out var offsets))
                    (style.Top, style.Right, style.Bottom, style.Left) = offsets;
                break;
            case "top": case "right": case "bottom": case "left":
                if (TryOffset(keyword, out var offset))
                    switch (declaration.Name)
                    {
                        case "top": style.Top = offset; break;
                        case "right": style.Right = offset; break;
                        case "bottom": style.Bottom = offset; break;
                        case "left": style.Left = offset; break;
                    }
                break;
            case "gap": case "row-gap": case "column-gap":
                if (TryGaps(declaration.Name, keyword, out var rowGap, out var columnGap))
                {
                    if (declaration.Name != "column-gap") style.RowGap = rowGap;
                    if (declaration.Name != "row-gap") style.ColumnGap = columnGap;
                }
                break;
            case "flex-flow":
                foreach (var token in keyword.Split(HtmlSpace, StringSplitOptions.RemoveEmptyEntries))
                    if (!ApplyDirection(ref style, token)) ApplyWrap(ref style, token);
                break;
            case "flex-direction": ApplyDirection(ref style, keyword); break;
            case "flex-wrap": ApplyWrap(ref style, keyword); break;
            case "flex-grow":
                if (TryNumber(value, out var grow) && grow >= 0) style.FlexGrow = Math.Min(grow, 1_000_000);
                break;
            case "flex-shrink":
                if (TryNumber(value, out var shrink) && shrink >= 0) style.FlexShrink = Math.Min(shrink, 1_000_000);
                break;
            case "flex-basis":
                if (TryBasis(keyword, out var basis)) style.FlexBasis = basis;
                break;
            case "flex": ApplyFlex(ref style, keyword); break;
            case "order":
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var itemOrder)) style.Order = itemOrder;
                break;
            case "justify-content":
                if (TryAlign(keyword, out var justify)) style.JustifyContent = justify;
                break;
            case "align-items":
                if (TryAlign(keyword, out var alignItems)) style.AlignItems = alignItems;
                break;
            case "align-self":
                if (TryAlign(keyword, out var alignSelf)) style.AlignSelf = alignSelf;
                break;
            case "justify-items": case "justify-self":
                if (TryAlign(keyword, out var inlineAlign) && inlineAlign <= HtmlAlign.Stretch)
                {
                    if (declaration.Name == "justify-items") style.JustifyItems = inlineAlign;
                    else style.JustifySelf = inlineAlign;
                }
                break;
            case "place-items": case "place-self":
                if (TryPlaceAlignment(keyword, out var blockAlignment, out var inlineAlignment))
                {
                    if (declaration.Name == "place-items") (style.AlignItems, style.JustifyItems) = (blockAlignment, inlineAlignment);
                    else (style.AlignSelf, style.JustifySelf) = (blockAlignment, inlineAlignment);
                }
                break;
            case "grid-template-columns": case "grid-template-rows":
                if (TryTracks(keyword, out var tracks))
                {
                    if (declaration.Name == "grid-template-columns") style.GridColumns = tracks;
                    else style.GridRows = tracks;
                }
                break;
            case "grid-auto-columns": case "grid-auto-rows":
                if (TryTracks(keyword, out var implicitTracks, false) && (implicitTracks is not null || keyword == "initial"))
                {
                    if (declaration.Name == "grid-auto-columns") style.GridAutoColumns = implicitTracks;
                    else style.GridAutoRows = implicitTracks;
                }
                break;
            case "grid-auto-flow":
                if (keyword is "column" or "row" or "initial") style.GridFlowColumn = keyword == "column";
                break;
            case "grid-column":
                if (TryPlacement(keyword, out var column, out var columnSpan)) (style.GridColumn, style.GridColumnSpan) = (column, columnSpan);
                break;
            case "grid-row":
                if (TryPlacement(keyword, out var row, out var rowSpan)) (style.GridRow, style.GridRowSpan) = (row, rowSpan);
                break;
            case "margin": case "padding":
                var isMargin = declaration.Name == "margin";
                if (inherit || keyword == "unset")
                {
                    if (isMargin) style.Margin = inherit ? parent.Margin : default;
                    else style.Padding = inherit ? parent.Padding : default;
                }
                else if (TryEdges(value, isMargin, out var edges))
                {
                    if (isMargin) style.Margin = edges;
                    else style.Padding = edges;
                }
                break;
            case "margin-inline": case "margin-block": case "padding-inline": case "padding-block":
                var marginPair = declaration.Name.StartsWith("margin", StringComparison.Ordinal);
                var blockPair = declaration.Name.EndsWith("block", StringComparison.Ordinal);
                var delimiter = FindDelimiter(keyword, " \t\r\n\f");
                if (TryEdge(delimiter < 0 ? keyword : keyword[..delimiter], marginPair, out var firstEdge) &&
                    TryEdge(delimiter < 0 ? keyword : keyword[(delimiter + 1)..].TrimStart(), marginPair, out var secondEdge))
                {
                    var pair = marginPair ? style.Margin : style.Padding;
                    pair = blockPair ? pair with { Top = firstEdge, Bottom = secondEdge } : pair with { Left = firstEdge, Right = secondEdge };
                    if (marginPair) style.Margin = pair;
                    else style.Padding = pair;
                }
                break;
            case "margin-top": case "margin-right": case "margin-bottom": case "margin-left":
            case "margin-block-start": case "margin-block-end": case "margin-inline-start": case "margin-inline-end":
                if (TryEdge(value, true, out var margin))
                    style.Margin = SetEdge(style.Margin, declaration.Name.AsSpan(7), margin);
                break;
            case "padding-top": case "padding-right": case "padding-bottom": case "padding-left":
            case "padding-block-start": case "padding-block-end": case "padding-inline-start": case "padding-inline-end":
                if (TryEdge(value, false, out var padding))
                    style.Padding = SetEdge(style.Padding, declaration.Name.AsSpan(8), padding);
                break;
        }
    }

    private static HtmlVerticalAlign? ParseVerticalAlign(string value) => value switch
    {
        "baseline" or "initial" or "unset" => HtmlVerticalAlign.Baseline,
        "middle" => HtmlVerticalAlign.Middle, "top" => HtmlVerticalAlign.Top, "bottom" => HtmlVerticalAlign.Bottom,
        "text-top" => HtmlVerticalAlign.TextTop, "text-bottom" => HtmlVerticalAlign.TextBottom,
        "sub" => HtmlVerticalAlign.Sub, "super" => HtmlVerticalAlign.Super, _ => null
    };

    private static bool TryAspectRatio(ReadOnlySpan<char> value, out double ratio)
    {
        ratio = 0;
        if (value.StartsWith("auto ")) value = value[5..].TrimStart();
        else if (value.EndsWith(" auto")) value = value[..^5].TrimEnd();
        var slash = value.IndexOf('/');
        var denominator = 1d;
        if (slash >= 0 && (!TryNumber(value[(slash + 1)..], out denominator) || denominator <= 0)) return false;
        if (!TryNumber(slash < 0 ? value : value[..slash], out var numerator) || numerator <= 0) return false;
        ratio = numerator / denominator;
        return double.IsFinite(ratio) && ratio > 0;
    }

    private static void SetBorder(ref HtmlStyle style, ReadOnlySpan<char> side, CssLength width, HtmlBorderStyle kind, Color? color)
    {
        style.SpecifiedBorderWidths = side.IsEmpty ? new(width) : SetEdge(style.SpecifiedBorderWidths, side, width);
        style.BorderStyles = style.BorderStyles.Set(side, kind);
        style.BorderColors = style.BorderColors.Set(side, color);
    }

    private static void ApplyBorderLonghand(ref HtmlStyle style, ReadOnlySpan<char> property, string value)
    {
        var dash = property.IndexOf('-');
        var side = dash < 0 ? default : property[..dash];
        var name = property[(dash + 1)..];
        var rest = value.AsSpan();
        Span<Range> tokens = stackalloc Range[4];
        var count = 0;
        while (!rest.IsEmpty)
        {
            if (count == 4 || count != 0 && !side.IsEmpty) return;
            var end = FindDelimiter(rest, " \t\n\r\f");
            var start = value.Length - rest.Length;
            tokens[count++] = start..(end < 0 ? value.Length : start + end);
            rest = end < 0 ? [] : rest[end..].TrimStart();
        }
        if (count == 0) return;
        if (name is "color" && count == 1)
        {
            if (value is "initial" or "unset" or "currentcolor") style.BorderColors = style.BorderColors.Set(side, null);
            else if (TryColor(value, out var ink, style.Text.Color)) style.BorderColors = style.BorderColors.Set(side, ink);
            return;
        }
        var widths = style.SpecifiedBorderWidths;
        var styles = style.BorderStyles;
        var colors = style.BorderColors;
        for (var i = 0; i < (side.IsEmpty ? 4 : 1); i++)
        {
            var target = side.IsEmpty ? i switch { 0 => "top", 1 => "right", 2 => "bottom", _ => "left" } : side;
            var token = value[tokens[i < count ? i : i == 3 && count > 1 ? 1 : 0]];
            var reset = token is "initial" or "unset";
            if (name is "width" && TryBorderWidth(reset ? "medium" : token, out var width)) widths = SetEdge(widths, target, width);
            else if (name is "style" && TryBorderStyleKind(reset ? "none" : token, out var kind)) styles = styles.Set(target, kind);
            else if (name is "color" && (reset || token == "currentcolor")) colors = colors.Set(target, null);
            else if (name is "color" && TryColor(token, out var color, style.Text.Color)) colors = colors.Set(target, color);
            else return;
        }
        (style.SpecifiedBorderWidths, style.BorderStyles, style.BorderColors) = (widths, styles, colors);
    }

    private static bool TryGap(string value, out CssLength length)
    {
        if (value != "normal") return TryLength(value, false, out length);
        length = new(0, CssUnit.Auto);
        return true;
    }

    private static bool TryOffset(string value, out CssLength? offset)
    {
        offset = null;
        if (value is "auto" or "initial" or "unset") return true;
        if (!TryLength(value, true, out var length)) return false;
        offset = length;
        return true;
    }

    private static bool TryInsets(string value, out (CssLength?, CssLength?, CssLength?, CssLength?) offsets)
    {
        offsets = default;
        var parts = value.Split(HtmlSpace, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 4) return false;
        Span<CssLength?> values = stackalloc CssLength?[4];
        for (var i = 0; i < parts.Length; i++)
            if (!TryOffset(parts[i], out values[i])) return false;
        offsets = (values[0], parts.Length > 1 ? values[1] : values[0], parts.Length > 2 ? values[2] : values[0],
            parts.Length > 3 ? values[3] : parts.Length > 1 ? values[1] : values[0]);
        return true;
    }

    private static bool ApplyDirection(ref HtmlStyle style, string value)
    {
        if (value is not ("row" or "row-reverse" or "column" or "column-reverse")) return false;
        style.FlexColumn = value.StartsWith("column", StringComparison.Ordinal);
        style.FlexReverse = value.EndsWith("-reverse", StringComparison.Ordinal);
        return true;
    }

    private static bool ApplyWrap(ref HtmlStyle style, string value)
    {
        if (value is not ("nowrap" or "wrap" or "wrap-reverse")) return false;
        style.FlexWrap = value != "nowrap";
        style.FlexWrapReverse = value == "wrap-reverse";
        return true;
    }

    private static bool TryBasis(string value, out CssLength? basis)
    {
        basis = null;
        if (value is "auto" or "content") return true;
        if (!TryLength(value, false, out var length)) return false;
        basis = length;
        return true;
    }

    private static void ApplyFlex(ref HtmlStyle style, string value)
    {
        if (value is "none" or "auto" or "initial")
        {
            (style.FlexGrow, style.FlexShrink, style.FlexBasis) = (value == "auto" ? 1 : 0, value == "none" ? 0 : 1, null);
            return;
        }
        var parts = value.Split(HtmlSpace, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 3) return;
        double grow = 1, shrink = 1;
        CssLength? basis = new(0, CssUnit.Percent);
        var i = 0;
        if (TryNumber(parts[0], out var first) && first >= 0)
        {
            grow = Math.Min(first, 1_000_000);
            i++;
            if (i < parts.Length && TryNumber(parts[i], out var second) && second >= 0)
            {
                shrink = Math.Min(second, 1_000_000);
                i++;
            }
        }
        if (i < parts.Length && (i != parts.Length - 1 || !TryBasis(parts[i], out basis))) return;
        (style.FlexGrow, style.FlexShrink, style.FlexBasis) = (grow, shrink, basis);
    }

    private static bool TryAlign(string value, out HtmlAlign align)
    {
        align = value switch
        {
            "center" => HtmlAlign.Center, "start" or "flex-start" or "left" => HtmlAlign.Start,
            "end" or "flex-end" or "right" => HtmlAlign.End, "stretch" => HtmlAlign.Stretch,
            "space-between" => HtmlAlign.SpaceBetween, "space-around" => HtmlAlign.SpaceAround,
            "space-evenly" => HtmlAlign.SpaceEvenly, _ => HtmlAlign.Normal
        };
        return align != HtmlAlign.Normal || value is "normal" or "auto" or "initial";
    }

    private static bool TryPlaceAlignment(string value, out HtmlAlign block, out HtmlAlign inline)
    {
        block = inline = HtmlAlign.Normal;
        var parts = value.Split(HtmlSpace, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length is 1 or 2 && TryAlign(parts[0], out block) && block <= HtmlAlign.Stretch &&
            TryAlign(parts[^1], out inline) && inline <= HtmlAlign.Stretch;
    }

    private static bool TryTracks(ReadOnlySpan<char> value, out CssTrack[]? tracks, bool allowRepeat = true)
    {
        tracks = null;
        if (value is "none" or "initial") return true;
        List<CssTrack> list = [];
        while (!(value = value.TrimStart()).IsEmpty)
        {
            var end = FindDelimiter(value, " \t\r\n\f");
            var token = end < 0 ? value : value[..end];
            value = end < 0 ? [] : value[(end + 1)..];
            if (allowRepeat && token.StartsWith("repeat(", StringComparison.Ordinal) && token.EndsWith(")"))
            {
                var args = token[7..^1];
                var comma = FindDelimiter(args, ",");
                if (comma < 0 || !int.TryParse(args[..comma].Trim(), out var count) || count is < 1 or > 128 ||
                    !TryTracks(args[(comma + 1)..], out var repeated, false) || repeated is null ||
                    repeated.Length * count + list.Count > 128) return false;
                for (var i = 0; i < count; i++) list.AddRange(repeated);
            }
            else if (TryTrack(token, out var track)) list.Add(track);
            else return false;
            if (list.Count > 128) return false;
        }
        if (list.Count == 0) return false;
        tracks = [.. list];
        return true;
    }

    private static bool TryTrack(ReadOnlySpan<char> token, out CssTrack track)
    {
        track = default;
        if (IntrinsicBreadth(token) is { } intrinsic) { track = new(null, MinKind: intrinsic, MaxKind: intrinsic); return true; }
        if (TryLength(token, false, out var length)) { track = new(length, MaxKind: CssTrackBreadth.Length); return true; }
        if (token.EndsWith("fr") && TryNumber(token[..^2], out var fraction) && fraction >= 0)
        {
            track = new(null, Math.Min(fraction, 1_000_000), MaxKind: CssTrackBreadth.Fraction);
            return true;
        }
        if (!token.StartsWith("minmax(", StringComparison.Ordinal) || !token.EndsWith(")")) return false;
        var args = token[7..^1];
        var comma = FindDelimiter(args, ",");
        if (comma < 0) return false;
        var min = args[..comma].Trim();
        var max = args[(comma + 1)..].Trim();
        CssLength? minimum = TryLength(min, false, out var parsedMin) ? parsedMin : null;
        var minKind = minimum is not null ? CssTrackBreadth.Length : IntrinsicBreadth(min);
        if (minKind is null) return false;
        if (TryLength(max, false, out var maximum)) { track = new(maximum, 0, minimum, minKind.Value, CssTrackBreadth.Length); return true; }
        if (max.EndsWith("fr") && TryNumber(max[..^2], out fraction) && fraction >= 0)
        {
            track = new(null, Math.Min(fraction, 1_000_000), minimum, minKind.Value, CssTrackBreadth.Fraction);
            return true;
        }
        if (IntrinsicBreadth(max) is not { } maxKind) return false;
        track = new(null, 0, minimum, minKind.Value, maxKind);
        return true;

        static CssTrackBreadth? IntrinsicBreadth(ReadOnlySpan<char> value) => value switch
        {
            "auto" => CssTrackBreadth.Auto, "min-content" => CssTrackBreadth.MinContent,
            "max-content" => CssTrackBreadth.MaxContent, _ => null
        };
    }

    private static bool TryPlacement(string value, out int start, out int span)
    {
        start = 0;
        span = 1;
        var parts = value.Split('/', 2, StringSplitOptions.TrimEntries);
        if (parts[0].StartsWith("span ", StringComparison.Ordinal))
            return parts.Length == 1 && int.TryParse(parts[0].AsSpan(5), out span) && span is >= 1 and <= 128;
        if (parts[0] != "auto" && (!int.TryParse(parts[0], out start) || start is < 1 or > 128)) return false;
        if (parts.Length == 1 || parts[1] == "auto") return true;
        if (parts[1].StartsWith("span ", StringComparison.Ordinal))
            return int.TryParse(parts[1].AsSpan(5), out span) && span is >= 1 and <= 128;
        if (start == 0 || !int.TryParse(parts[1], out var end) || end <= start || end > 129) return false;
        span = end - start;
        return true;
    }

    private static CssEdges SetEdge(CssEdges edges, ReadOnlySpan<char> side, CssLength length) => side switch
    {
        "top" or "block-start" => edges with { Top = length },
        "right" or "inline-end" => edges with { Right = length },
        "bottom" or "block-end" => edges with { Bottom = length },
        _ => edges with { Left = length }
    };

    private static bool TryEdges(string value, bool negative, out CssEdges edges)
    {
        edges = default;
        var parts = CssTokens(value);
        if (parts.Count is < 1 or > 4)
            return false;
        Span<CssLength> lengths = stackalloc CssLength[4];
        for (var i = 0; i < parts.Count; i++)
            if (!TryEdge(parts[i], negative, out lengths[i]))
                return false;
        edges = new(lengths[0], parts.Count > 1 ? lengths[1] : lengths[0],
            parts.Count > 2 ? lengths[2] : lengths[0], parts.Count > 3 ? lengths[3] : parts.Count > 1 ? lengths[1] : lengths[0]);
        return true;
    }

    private static bool TryEdge(ReadOnlySpan<char> value, bool negative, out CssLength length)
    {
        if (negative && value.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            length = new(0, CssUnit.Auto);
            return true;
        }
        length = default;
        return value.Equals("initial", StringComparison.OrdinalIgnoreCase) || TryLength(value, negative, out length);
    }

    // Resolve dimension tokens after var() expansion, not when caching the stylesheet.
    // Percentages and font-relative terms in calc() still use their usual layout bases.
    private static string ResolveViewportUnits(string name, string value, double width, double height,
        HtmlViewportRange limits = default, double? containerWidth = null)
    {
        if (!value.AsSpan().ContainsAny('v', 'V') && !value.Contains("cq", StringComparison.OrdinalIgnoreCase) || name is not (
            "width" or "height" or "min-width" or "max-width" or "min-height" or "max-height" or
            "inset" or "top" or "right" or "bottom" or "left" or "transform" or "transform-origin" or "filter" or "clip-path" or
            "offset-path" or "offset-distance" or
            "margin" or "margin-top" or "margin-right" or "margin-bottom" or "margin-left" or "margin-block" or "margin-inline" or
            "margin-block-start" or "margin-block-end" or "margin-inline-start" or "margin-inline-end" or
            "padding" or "padding-top" or "padding-right" or "padding-bottom" or "padding-left" or "padding-block" or "padding-inline" or
            "padding-block-start" or "padding-block-end" or "padding-inline-start" or "padding-inline-end" or
            "font" or "font-size" or "line-height" or "letter-spacing" or "word-spacing" or "text-indent" or "vertical-align" or
            "columns" or "column-width" or "gap" or "row-gap" or "column-gap" or "flex" or "flex-basis" or
            "grid-template-rows" or "grid-template-columns" or "box-shadow" or "text-shadow" or "outline" or "outline-offset" or "outline-width") &&
            !name.StartsWith("border", StringComparison.Ordinal)) return value;

        System.Text.StringBuilder? result = null;
        var start = 0;
        foreach (var range in value.AsSpan().SplitAny(" \r\n\t\f,()*/"))
        {
            var token = value.AsSpan(range);
            var container = token.EndsWith("cqw", StringComparison.OrdinalIgnoreCase) || token.EndsWith("cqi", StringComparison.OrdinalIgnoreCase);
            var unit = container ? token.Length - 3 : token.LastIndexOfAny('v', 'V');
            if (unit <= 0) continue;
            var number = token[..unit];
            var prefix = char.ToLowerInvariant(number[^1]);
            if (!container && prefix is 's' or 'l' or 'd') number = number[..^1];
            if (!TryNumber(number, out var magnitude)) continue;
            // Unprefixed units use the large viewport. Dynamic units always follow the live dimensions.
            var w = Axis(width, limits.SmallWidth, limits.LargeWidth, prefix);
            var h = Axis(height, limits.SmallHeight, limits.LargeHeight, prefix);
            var suffix = token[unit..];
            var basis = container ? containerWidth ?? Axis(width, limits.SmallWidth, limits.LargeWidth, 's') :
                suffix.Equals("vw", StringComparison.OrdinalIgnoreCase) || suffix.Equals("vi", StringComparison.OrdinalIgnoreCase) ? w :
                suffix.Equals("vh", StringComparison.OrdinalIgnoreCase) || suffix.Equals("vb", StringComparison.OrdinalIgnoreCase) ? h :
                suffix.Equals("vmin", StringComparison.OrdinalIgnoreCase) ? Math.Min(w, h) :
                suffix.Equals("vmax", StringComparison.OrdinalIgnoreCase) ? Math.Max(w, h) : -1;
            if (basis < 0) continue;
            result ??= new(value.Length);
            result.Append(value, start, range.Start.Value - start)
                .Append((magnitude * basis / 100).ToString(CultureInfo.InvariantCulture)).Append("px");
            start = range.End.Value;
        }
        return result?.Append(value.AsSpan(start)).ToString() ?? value;

        static double Axis(double current, double? small, double? large, char prefix) => prefix switch
        {
            'd' => current,
            's' => small is >= 0 and < double.PositiveInfinity ? small.Value : current,
            _ => large is >= 0 and < double.PositiveInfinity ? large.Value : current
        };
    }

    internal static bool TryLength(ReadOnlySpan<char> value, bool negative, out CssLength length,
        double? fontMathBasis = null, double rootFont = 16)
    {
        length = default;
        if (value.IsEmpty)
            return false;
        // Keep the percentage relative to the eventual containing block, not the viewport.
        var min = value.StartsWith("min(", StringComparison.OrdinalIgnoreCase);
        var clamp = value.StartsWith("clamp(", StringComparison.OrdinalIgnoreCase);
        if ((min || clamp || value.StartsWith("max(", StringComparison.OrdinalIgnoreCase)) && value[^1] == ')')
        {
            var args = value[(clamp ? 6 : 4)..^1];
            var comma = FindDelimiter(args, ",");
            if (comma < 0 || !TryMathLength(args[..comma].Trim(), out var a)) return false;
            args = args[(comma + 1)..];
            var second = clamp ? FindDelimiter(args, ",") : args.Length;
            if (second < 0 || !TryMathLength(args[..second].Trim(), out var b)) return false;
            a = ResolveFontMath(a);
            b = ResolveFontMath(b);
            if (min && b.Unit == CssUnit.Percent) (a, b) = (b, a);
            if (min && a.Unit == CssUnit.Percent && b.Unit == CssUnit.Pixels)
                length = a with { Unit = CssUnit.MinPercentPixels, MaxPixels = b.Value };
            else if (a.Unit != CssUnit.Pixels || b.Unit != CssUnit.Pixels) return false;
            else if (!clamp) length = new(min ? Math.Min(a.Value, b.Value) : Math.Max(a.Value, b.Value));
            else if (TryMathLength(args[(second + 1)..].Trim(), out var c) && ResolveFontMath(c) is { Unit: CssUnit.Pixels } max)
                length = new(Math.Max(a.Value, Math.Min(b.Value, max.Value)));
            else return false;
            return true;

            // A font-size comparison can resolve its em/rem/percentage terms now;
            // dimensions must retain percentages for the eventual containing block.
            CssLength ResolveFontMath(CssLength term) => fontMathBasis is { } font ? new(term.Resolve(font, font, rootFont)) : term;
        }
        if (value.StartsWith("calc(", StringComparison.OrdinalIgnoreCase) && value[^1] == ')')
            return TryMathLength(value[5..^1].Trim(), out length);
        var unit = CssUnit.Pixels;
        var scale = 1d;
        var number = value;
        if (value.EndsWith("rem", StringComparison.OrdinalIgnoreCase)) { unit = CssUnit.Rem; number = value[..^3]; }
        else if (value.EndsWith("em", StringComparison.OrdinalIgnoreCase)) { unit = CssUnit.Em; number = value[..^2]; }
        else if (value.EndsWith("ch", StringComparison.OrdinalIgnoreCase)) { unit = CssUnit.Ch; number = value[..^2]; }
        else if (value.EndsWith("px", StringComparison.OrdinalIgnoreCase)) number = value[..^2];
        else if (value.EndsWith("pt", StringComparison.OrdinalIgnoreCase)) { number = value[..^2]; scale = 4d / 3; }
        else if (value.EndsWith("pc", StringComparison.OrdinalIgnoreCase)) { number = value[..^2]; scale = 16; }
        else if (value.EndsWith("in", StringComparison.OrdinalIgnoreCase)) { number = value[..^2]; scale = 96; }
        else if (value.EndsWith("cm", StringComparison.OrdinalIgnoreCase)) { number = value[..^2]; scale = 96 / 2.54; }
        else if (value.EndsWith("mm", StringComparison.OrdinalIgnoreCase)) { number = value[..^2]; scale = 96 / 25.4; }
        else if (value[^1] == '%') { unit = CssUnit.Percent; number = value[..^1]; }
        if (!TryNumber(number, out var magnitude) || (!negative && magnitude < 0) || (number.Length == value.Length && magnitude != 0))
            return false;
        length = new(Math.Clamp(magnitude, -1_000_000, 1_000_000) * scale, unit);
        return true;
    }

    private static bool TryMathLength(ReadOnlySpan<char> expression, out CssLength length)
    {
        length = default;
        if (expression.Length > 4096 || !TryCalc(ref expression, 0, 0, out var sum) || !expression.IsEmpty || sum.Scalar && sum.Px != 0)
            return false;
        length = sum.Percent != 0 ? new(sum.Percent, CssUnit.Percent, (float)sum.Px, (float)sum.Em, (float)sum.Rem) :
            sum.Em != 0 ? new(sum.Em, CssUnit.Em, (float)sum.Px, 0, (float)sum.Rem) :
            sum.Rem != 0 ? new(sum.Rem, CssUnit.Rem, (float)sum.Px) : new(sum.Px);
        return true;
    }

    // Keep percentages unresolved until layout; a pure number can scale a length,
    // but cannot be added to it. The depth and size limits bound nested expressions.
    private readonly record struct CalcTerm(double Px, double Em = 0, double Rem = 0, double Percent = 0, bool Scalar = false)
    {
        internal CalcTerm Scale(double scale) => new(Px * scale, Em * scale, Rem * scale, Percent * scale, Scalar);
        internal bool InRange => Math.Abs(Px) <= 1e12 && Math.Abs(Em) <= 1e12 && Math.Abs(Rem) <= 1e12 && Math.Abs(Percent) <= 1e12;
    }

    private static bool TryCalc(ref ReadOnlySpan<char> text, int depth, int precedence, out CalcTerm sum)
    {
        sum = default;
        if (depth > 24 || text.IsEmpty) return false;
        if (text[0] == '(' || text.StartsWith("calc(", StringComparison.OrdinalIgnoreCase))
        {
            text = text[(text[0] == '(' ? 1 : 5)..].TrimStart();
            if (!TryCalc(ref text, depth + 1, 0, out sum) || text.IsEmpty || text[0] != ')') return false;
            text = text[1..].TrimStart();
        }
        else
        {
            var end = text.IndexOfAny(" \r\n\t\f*/()");
            var token = end < 0 ? text : text[..end];
            text = end < 0 ? [] : text[end..].TrimStart();
            if (TryNumber(token, out var number)) sum = new(number, Scalar: true);
            else if (TryLength(token, true, out var length) && length.Unit != CssUnit.Ch) sum = length.Unit switch
            {
                CssUnit.Em => new(0, Em: length.Value), CssUnit.Rem => new(0, Rem: length.Value),
                CssUnit.Percent => new(0, Percent: length.Value), _ => new(length.Value)
            };
            else return false;
        }
        while (!text.IsEmpty && sum.InRange)
        {
            var op = text[0];
            var priority = op switch { '+' or '-' => 1, '*' or '/' => 2, _ => 0 };
            if (priority <= precedence) break;
            if (priority == 1 && (text.Length < 2 || !char.IsWhiteSpace(text[1]))) return false;
            text = text[1..].TrimStart();
            if (!TryCalc(ref text, depth + 1, priority, out var term)) return false;
            if (priority == 1)
            {
                if (sum.Scalar != term.Scalar) return false;
                if (op == '-') term = term.Scale(-1);
                sum = new(sum.Px + term.Px, sum.Em + term.Em, sum.Rem + term.Rem, sum.Percent + term.Percent, sum.Scalar);
            }
            else
            {
                if (op == '/' && (!term.Scalar || term.Px == 0) || !sum.Scalar && !term.Scalar) return false;
                sum = term.Scalar ? sum.Scale(op == '/' ? 1 / term.Px : term.Px) : term.Scale(sum.Px);
            }
        }
        return sum.InRange;
    }

    internal static bool TryNumber(ReadOnlySpan<char> value, out double number) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);

    private static bool TryBorderWidth(ReadOnlySpan<char> value, out CssLength width)
    {
        if (value.Equals("thin", StringComparison.OrdinalIgnoreCase)) { width = new(1); return true; }
        if (value.Equals("medium", StringComparison.OrdinalIgnoreCase)) { width = new(3); return true; }
        if (value.Equals("thick", StringComparison.OrdinalIgnoreCase)) { width = new(5); return true; }
        return TryLength(value, false, out width) && width.Unit != CssUnit.Percent;
    }

    private static bool TryBorderStyle(string value, out bool visible)
    {
        visible = value is "solid" or "dotted" or "dashed" or "double" or "groove" or "ridge" or "inset" or "outset";
        return visible || value is "none" or "hidden";
    }

    private static bool TryBorderStyleKind(string value, out HtmlBorderStyle kind)
    {
        kind = value switch
        {
            "solid" => HtmlBorderStyle.Solid,
            "dotted" => HtmlBorderStyle.Dotted,
            "dashed" => HtmlBorderStyle.Dashed,
            "double" => HtmlBorderStyle.Double,
            "groove" => HtmlBorderStyle.Groove,
            "ridge" => HtmlBorderStyle.Ridge,
            "inset" => HtmlBorderStyle.Inset,
            "outset" => HtmlBorderStyle.Outset,
            _ => HtmlBorderStyle.None
        };
        return kind != HtmlBorderStyle.None || value is "none" or "hidden";
    }

    private static bool TryBorder(string value, Color current, out CssLength width, out bool visible, out Color? color, out HtmlBorderStyle kind)
    {
        width = new(3);
        visible = false;
        color = null;
        kind = HtmlBorderStyle.None;
        var hasWidth = false;
        var hasStyle = false;
        var hasColor = false;
        var remaining = value.AsSpan().Trim();
        while (!remaining.IsEmpty)
        {
            var end = FindDelimiter(remaining, " \t\r\n\f");
            var token = end < 0 ? remaining : remaining[..end];
            remaining = end < 0 ? [] : remaining[(end + 1)..].TrimStart();
            if (!hasWidth && TryBorderWidth(token, out var parsedWidth)) { width = parsedWidth; hasWidth = true; }
            else if (!hasStyle && TryBorderStyle(token.ToString().ToLowerInvariant(), out var parsedStyle))
            {
                visible = parsedStyle;
                hasStyle = true;
                TryBorderStyleKind(token.ToString().ToLowerInvariant(), out kind);
            }
            else if (!hasColor && token.Equals("currentcolor", StringComparison.OrdinalIgnoreCase)) hasColor = true;
            else if (!hasColor && TryColor(token, out var parsedColor, current)) { color = parsedColor; hasColor = true; }
            else return false;
        }
        return hasStyle || hasWidth || hasColor;
    }

    internal static bool TryColor(ReadOnlySpan<char> value, out Color color, Color? current = null)
    {
        value = value.Trim();
        color = default;
        if (value.IsEmpty)
            return false;
        if (value[0] == '#')
        {
            var hex = value[1..];
            if (hex.Length is not (3 or 4 or 6 or 8) || !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var packed))
                return false;
            if (hex.Length is 3 or 4)
            {
                if (hex.Length == 3) packed = (packed << 4) | 15;
                color = Color.FromArgb((byte)((packed & 15) * 17), (byte)(((packed >> 12) & 15) * 17),
                    (byte)(((packed >> 8) & 15) * 17), (byte)(((packed >> 4) & 15) * 17));
            }
            else
            {
                if (hex.Length == 6) packed = (packed << 8) | 255;
                color = Color.FromArgb((byte)packed, (byte)(packed >> 24), (byte)(packed >> 16), (byte)(packed >> 8));
            }
            return true;
        }
        if (value.Equals("transparent", StringComparison.OrdinalIgnoreCase))
            return true;
        return Color.TryCssColor(value, current, out color);
    }

    private static int EndAttribute(ReadOnlySpan<char> text)
    {
        var quote = '\0';
        for (var index = 0; index < text.Length; index++)
        {
            var ch = text[index];
            if (ch == '\\') { index++; continue; }
            if (quote == '\0')
            {
                if (ch == ']') return index;
                if (ch is '\'' or '"') quote = ch;
            }
            else if (ch == quote) quote = '\0';
        }
        return -1;
    }

    private readonly record struct AttributeTest(string Name, string Operator, string Value, char Flag)
    {
        internal static bool TryParse(ReadOnlySpan<char> text, out AttributeTest test)
        {
            test = default;
            var name = Compound.ReadName(ref text);
            if (name is null) return false;
            text = text.TrimStart();
            if (text.IsEmpty) { test = new(name, "", "", '\0'); return true; }
            var offset = text[0] == '=' ? 1 : text.Length > 1 && text[1] == '=' && text[0] is '~' or '|' or '^' or '$' or '*' ? 2 : 0;
            if (offset == 0) return false;
            var op = text[..offset].ToString();
            text = text[offset..].TrimStart();
            if (text.IsEmpty) return false;
            string? value;
            if (text[0] is '\'' or '"')
            {
                var quote = text[0];
                var end = 1;
                while (end < text.Length && text[end] != quote)
                    end += text[end] == '\\' ? 2 : 1;
                if (end >= text.Length) return false;
                value = text[1..end].ToString();
                text = text[(end + 1)..];
            }
            else value = Compound.ReadName(ref text);
            if (value is null) return false;
            text = text.Trim();
            var flag = text.IsEmpty ? '\0' : text.Length == 1 ? char.ToLowerInvariant(text[0]) : '?';
            if (flag is not ('\0' or 's' or 'i')) return false;
            test = new(name, op, value, flag);
            return true;
        }

        internal bool Matches(IElement element)
        {
            if (element.GetAttribute(Name) is not { } actual) return false;
            var comparison = Flag == 'i' || (Flag == '\0' && Name.Equals("type", StringComparison.OrdinalIgnoreCase) &&
                element.LocalName is "input" or "button") ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return Operator switch
            {
                "" => true, "=" => actual.Equals(Value, comparison),
                "^=" => Value.Length > 0 && actual.StartsWith(Value, comparison),
                "$=" => Value.Length > 0 && actual.EndsWith(Value, comparison),
                "*=" => Value.Length > 0 && actual.Contains(Value, comparison),
                "|=" => actual.Equals(Value, comparison) || actual.StartsWith(Value + "-", comparison),
                "~=" => actual.Split(HtmlSpace, StringSplitOptions.RemoveEmptyEntries).Contains(Value,
                    comparison == StringComparison.Ordinal ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase),
                _ => false
            };
        }
    }

    private enum CascadePhase { Variables, Color, Other }

    private readonly record struct Declaration(string Name, string Value, bool Important)
    {
        internal CascadePhase Phase { get; } = Name.Length > 2 && Name.StartsWith("--", StringComparison.Ordinal)
            ? CascadePhase.Variables : Name == "color" ? CascadePhase.Color : CascadePhase.Other;
        internal bool IsVariable => Phase == CascadePhase.Variables;
    }

    private sealed record Rule(Compound[] Parts, char[] Combinators, int IdCount, int ClassCount, int TagCount,
        int Order, Declaration[] Declarations, string[] Media, string? Pseudo, bool Starting = false)
    {
        internal IElement? Link { get; set; }
        internal ContainerQuery? Container { get; set; }
        internal int SheetIndex { get; set; }
        internal string Key { get; } = Parts[^1].Key;
        internal ulong AncestorKeys { get; } = RequiredKeys(Parts, Combinators);

        private static ulong RequiredKeys(Compound[] parts, char[] combinators)
        {
            ulong keys = 0;
            // Restrict the filter to the uninterrupted parent/ancestor suffix.
            // :host(...) and functional selectors are verified by the full matcher.
            for (var i = combinators.Length - 1; i >= 0 && combinators[i] is ' ' or '>'; i--)
            {
                if (parts[i].IsHost) break;
                foreach (var id in parts[i].Ids) keys |= TokenBit(id);
                foreach (var name in parts[i].Classes) keys |= TokenBit(name);
            }
            return keys;
        }

        internal static int Compare(Rule x, Rule y)
        {
            var compare = x.IdCount.CompareTo(y.IdCount);
            if (compare == 0) compare = x.ClassCount.CompareTo(y.ClassCount);
            if (compare == 0) compare = x.TagCount.CompareTo(y.TagCount);
            if (compare == 0) compare = x.SheetIndex.CompareTo(y.SheetIndex);
            return compare == 0 ? x.Order.CompareTo(y.Order) : compare;
        }

        internal static bool TryParse(ReadOnlySpan<char> selector, Declaration[] declarations, string[] media, int order,
            out Rule rule, bool starting = false, NestingSelectors? parents = null)
        {
            rule = null!;
            List<Compound> parts = [];
            List<char> combinators = [];
            var ids = 0;
            var classes = 0;
            var tags = 0;
            var nesting = 0;
            selector = selector.Trim();
            string? pseudo = selector.EndsWith(":before", StringComparison.OrdinalIgnoreCase) ? "before" :
                selector.EndsWith(":after", StringComparison.OrdinalIgnoreCase) ? "after" : null;
            if (pseudo is not null)
            {
                selector = selector[..^(pseudo.Length + 1)];
                if (selector.EndsWith(":")) selector = selector[..^1];
                if (selector.IsEmpty) selector = "*";
                tags++;
            }
            while (!selector.IsEmpty)
            {
                var offset = FindDelimiter(selector, " \t\r\n\f>+~");
                var current = offset < 0 ? selector : selector[..offset];
                selector = offset < 0 ? [] : selector[offset..].TrimStart();
                if (!Compound.TryParse(current, out var compound, parents: parents)) return false;
                parts.Add(compound);
                if (parents is not null)
                    foreach (var test in compound.Pseudos)
                        if (test == "&") nesting++;
                ids += compound.Ids.Length;
                classes += compound.Classes.Length + compound.Attributes.Length + compound.Pseudos.Length + (compound.IsHost ? 1 : 0);
                if (compound.Tag is not null) tags++;
                if (compound.HostTest is { } hostTest)
                {
                    ids += hostTest.Ids.Length;
                    classes += hostTest.Classes.Length + hostTest.Attributes.Length + hostTest.Pseudos.Length;
                    if (hostTest.Tag is not null) tags++;
                }
                if (selector.IsEmpty) break;
                var relation = selector[0];
                if (relation is '>' or '+' or '~') selector = selector[1..].TrimStart();
                else relation = ' ';
                if (selector.IsEmpty) return false;
                combinators.Add(relation);
            }
            if (parts.Count == 0) return false;
            if (nesting > 0 && parents?.MostSpecific is { } max)
            {
                // Each & has the specificity of the strongest parent alternative.
                ids = Add(ids, max.IdCount);
                classes = Add(classes - nesting, max.ClassCount);
                tags = Add(tags, max.TagCount);
                int Add(int count, int extra) => (int)Math.Min(int.MaxValue, count + (long)nesting * extra);
            }
            rule = new([.. parts], [.. combinators], ids, classes, tags, order, declarations, media, pseudo, starting);
            return true;
        }
    }

    private sealed record Compound(string? Tag, string[] Ids, string[] Classes, AttributeTest[] Attributes, string[] Pseudos,
        bool IsHost, Compound? HostTest, NestingSelectors? Parents)
    {
        // Keep common &:hover / &::before rules out of the universal bucket.
        private string? ParentKey => Parents?.Rules is [var only] && Pseudos.Contains("&") ? only.Key : null;
        internal string Key => IsHost ? ":host" : Ids.Length > 0 ? "#" + Ids[0] : Classes.Length > 0 ? "." + Classes[0] : Tag ?? ParentKey ?? "*";

        internal bool Matches(IElement element, HtmlStyles styles, IElement? scopeHost)
        {
            // The scoping host is featureless in its shadow tree, except through :host.
            if ((IsHost || ParentKey == ":host") != ReferenceEquals(element, scopeHost) || HostTest is { } test && !test.Matches(element, styles, null))
                return false;
            if (Tag is not null && !Tag.Equals(element.LocalName, StringComparison.OrdinalIgnoreCase))
                return false;
            foreach (var id in Ids)
                if (!id.Equals(element.Id, StringComparison.Ordinal))
                    return false;
            foreach (var className in Classes)
                if (!element.ClassList.Contains(className)) return false;
            foreach (var attribute in Attributes)
                if (!attribute.Matches(element)) return false;
            foreach (var pseudo in Pseudos)
                if (!styles.MatchesPseudo(element, pseudo, scopeHost, Parents)) return false;
            return true;
        }

        internal static bool TryParse(ReadOnlySpan<char> text, out Compound compound, bool allowHost = true, NestingSelectors? parents = null)
        {
            compound = null!;
            List<string>? ids = null;
            List<string>? classes = null;
            List<AttributeTest>? attributes = null;
            List<string>? pseudos = null;
            string? tag = null;
            var isHost = false;
            Compound? hostTest = null;
            if (text.IsEmpty) return false;
            if (text[0] == '*') text = text[1..];
            else if (text[0] is not ('#' or '.' or '[' or ':' or '&'))
            {
                tag = ReadName(ref text)?.ToLowerInvariant();
                if (tag is null) return false;
            }
            while (!text.IsEmpty)
            {
                var prefix = text[0];
                text = text[1..];
                if (prefix == '[')
                {
                    var end = EndAttribute(text);
                    if (end < 0 || !AttributeTest.TryParse(text[..end].Trim(), out var attribute)) return false;
                    (attributes ??= []).Add(attribute);
                    text = text[(end + 1)..];
                    continue;
                }
                if (prefix == '&' && parents is not null)
                {
                    (pseudos ??= []).Add("&");
                    continue;
                }
                if (prefix is not ('#' or '.' or ':')) return false;
                var name = ReadName(ref text);
                if (name is null) return false;
                if (prefix == '#') (ids ??= []).Add(name);
                else if (prefix == '.') (classes ??= []).Add(name);
                else if (name.Equals("host", StringComparison.OrdinalIgnoreCase))
                {
                    if (!allowHost || isHost) return false;
                    isHost = true;
                    if (text.StartsWith("("))
                    {
                        if (!ReadParenthesized(ref text, out var arg) || !TryParse(arg.AsSpan().Trim(), out hostTest, allowHost: false))
                            return false;
                    }
                }
                else if (text.StartsWith("(") && name.Equals("state", StringComparison.OrdinalIgnoreCase))
                {
                    if (!ReadParenthesized(ref text, out var state)) return false;
                    (pseudos ??= []).Add($"state({state})");
                }
                else if (text.StartsWith("(") && name is "is" or "where" or "not" or "has")
                {
                    if (!ReadParenthesized(ref text, out var selectors)) return false;
                    (pseudos ??= []).Add(name.ToLowerInvariant() + "(" + selectors + ")");
                }
                else (pseudos ??= []).Add(name.ToLowerInvariant());
            }
            compound = new(tag, ids?.ToArray() ?? [], classes?.ToArray() ?? [], attributes?.ToArray() ?? [], pseudos?.ToArray() ?? [], isHost, hostTest, parents);
            return true;
        }

        private static bool ReadParenthesized(ref ReadOnlySpan<char> text, out string value)
        {
            value = "";
            if (text.IsEmpty || text[0] != '(') return false;
            var depth = 0;
            var quote = (char)0;
            for (var index = 0; index < text.Length; index++)
            {
                var current = text[index];
                if (quote != 0)
                {
                    if (current == quote && (index == 0 || text[index - 1] != (char)92)) quote = (char)0;
                    continue;
                }
                if (current is (char)39 or (char)34) { quote = current; continue; }
                if (current == '(') depth++;
                else if (current == ')' && --depth == 0)
                {
                    value = text[1..index].ToString();
                    text = text[(index + 1)..];
                    return true;
                }
            }
            return false;
        }

        internal static string? ReadName(ref ReadOnlySpan<char> text)
        {
            var length = 0;
            while (length < text.Length)
            {
                var c = text[length];
                if (char.IsAsciiLetterOrDigit(c) || c is '_' or '-' || c >= 128) length++;
                else if (c == '\\' && length + 1 < text.Length && text[length + 1] is not ('\n' or '\r' or '\f')) length += 2;
                else break;
            }
            if (length == 0) return null;
            var name = DecodeCssString(text[..length].ToString());
            text = text[length..];
            return name;
        }
    }
}
