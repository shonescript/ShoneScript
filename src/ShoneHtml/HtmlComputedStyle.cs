// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Globalization;
using AngleSharp.Dom;

namespace ShoneHtml;

/// <summary>Serialize resolved CSSOM values, preserving cascaded declarations not modeled by layout.</summary>
internal static class HtmlComputedStyle
{
    internal static void Write(Dictionary<string, string> values, in HtmlStyle style, IElement element,
        HtmlLayoutMetrics viewport, double rootFont, HtmlUsedLayout.Box? used, HtmlUsedLayout.Grid? grid)
    {
        var font = style.Text.FontSize;
        var percentBasis = used?.PercentBasis ?? viewport.Width;
        double Resolve(CssLength length) => length.Resolve(percentBasis, font, rootFont);
        string Edge(CssLength length) => Px(Resolve(length));
        string Length(CssLength length) => ComputedLength(length, font, rootFont);

        values["display"] = style.Display switch
        {
            HtmlDisplay.Inline => "inline",
            HtmlDisplay.ListItem => "list-item",
            HtmlDisplay.InlineBlock => "inline-block",
            HtmlDisplay.Contents => "contents",
            HtmlDisplay.None => "none",
            HtmlDisplay.Flex => "flex",
            HtmlDisplay.InlineFlex => "inline-flex",
            HtmlDisplay.Grid => "grid",
            HtmlDisplay.InlineGrid => "inline-grid",
            _ => "block"
        };
        values["position"] = style.Position.ToString().ToLowerInvariant();
        values["border-collapse"] = style.BorderCollapse ? "collapse" : "separate";
        values["border-spacing"] = Edge(style.BorderSpacingX) + " " + Edge(style.BorderSpacingY);
        values["caption-side"] = style.CaptionBottom ? "bottom" : "top";
        values["float"] = style.Float.ToString().ToLowerInvariant();
        values["clear"] = style.Clear.ToString().ToLowerInvariant();
        values["visibility"] = style.Visible ? "visible" : "hidden";
        values["opacity"] = Number(style.Opacity);
        values["box-sizing"] = style.BorderBox ? "border-box" : "content-box";
        values["white-space"] = style.WhiteSpace switch
        {
            HtmlWhiteSpace.NoWrap => "nowrap",
            HtmlWhiteSpace.Pre => "pre",
            HtmlWhiteSpace.PreWrap => "pre-wrap",
            HtmlWhiteSpace.PreLine => "pre-line",
            _ => "normal"
        };
        values["overflow-x"] = style.OverflowX.ToString().ToLowerInvariant();
        values["overflow-y"] = style.OverflowY.ToString().ToLowerInvariant();
        values["overflow"] = Pair(values["overflow-x"], values["overflow-y"]);
        values["z-index"] = style.ZIndex is { } z ? Number(z) : "auto";
        values.TryAdd("resize", element.LocalName == "textarea" ? "both" : "none");
        if (style.AspectRatio is { } ratio)
        {
            // Preserve the specified numerator and denominator, not their floating point quotient.
            var parts = values.GetValueOrDefault("aspect-ratio")?.Split('/', 2, StringSplitOptions.TrimEntries);
            values["aspect-ratio"] = parts is { Length: 2 } ? parts[0] + " / " + parts[1] : Number(ratio) + " / 1";
        }
        else values["aspect-ratio"] = "auto";

        values["margin-top"] = Edge(style.Margin.Top);
        values["margin-right"] = used?.MarginRight is { } right ? Px(right) : Edge(style.Margin.Right);
        values["margin-bottom"] = Edge(style.Margin.Bottom);
        values["margin-left"] = used?.MarginLeft is { } left ? Px(left) : Edge(style.Margin.Left);
        values["padding-top"] = Edge(style.Padding.Top);
        values["padding-right"] = Edge(style.Padding.Right);
        values["padding-bottom"] = Edge(style.Padding.Bottom);
        values["padding-left"] = Edge(style.Padding.Left);
        var borders = style.BorderWidths;
        values["border-top-width"] = Edge(borders.Top);
        values["border-right-width"] = Edge(borders.Right);
        values["border-bottom-width"] = Edge(borders.Bottom);
        values["border-left-width"] = Edge(borders.Left);
        values["border-top-style"] = style.BorderStyles.Top.ToString().ToLowerInvariant();
        values["border-right-style"] = style.BorderStyles.Right.ToString().ToLowerInvariant();
        values["border-bottom-style"] = style.BorderStyles.Bottom.ToString().ToLowerInvariant();
        values["border-left-style"] = style.BorderStyles.Left.ToString().ToLowerInvariant();
        values["border-top-color"] = Color(style.BorderColors.Top ?? style.Text.Color);
        values["border-right-color"] = Color(style.BorderColors.Right ?? style.Text.Color);
        values["border-bottom-color"] = Color(style.BorderColors.Bottom ?? style.Text.Color);
        values["border-left-color"] = Color(style.BorderColors.Left ?? style.Text.Color);
        var radius = Length(style.BorderRadius ?? default);
        values.TryAdd("border-top-left-radius", radius);
        values.TryAdd("border-top-right-radius", radius);
        values.TryAdd("border-bottom-right-radius", radius);
        values.TryAdd("border-bottom-left-radius", radius);

        values["color"] = Color(style.Text.Color);
        values["background-color"] = style.Background is { } background ? Color(background) : "rgba(0, 0, 0, 0)";
        if ((style.FontFamilyList ?? style.Text.FontFamily) is { Length: > 0 } family)
            values["font-family"] = FontFamily(family);
        values["font-size"] = Px(font);
        values["font-weight"] = Number(style.FontWeight);
        values["font-style"] = style.Text.Italic ? "italic" : "normal";
        values["line-height"] = style.LineHeight is { } lineHeight ? Px(lineHeight.Resolve(font, font, rootFont)) : "normal";
        values["text-align"] = style.TextAlign;
        values["text-decoration-line"] = style.TextDecorationLine;
        values["text-decoration-style"] = style.DecorationStyle;
        values["text-decoration-color"] = Color(style.DecorationColor ?? style.Text.Color);
        values["text-transform"] = style.TextTransform;
        values["text-indent"] = Length(style.TextIndent);
        values["letter-spacing"] = Resolve(style.LetterSpacing) == 0 ? "normal" : Length(style.LetterSpacing);
        values["word-spacing"] = Length(style.WordSpacing);
        values["list-style-type"] = style.ListStyleType;
        values["list-style-position"] = style.MarkerInside ? "inside" : "outside";
        values["column-count"] = style.ColumnCount > 0 ? Number(style.ColumnCount) : "auto";
        values["vertical-align"] = style.VerticalAlign switch
        {
            HtmlVerticalAlign.TextTop => "text-top",
            HtmlVerticalAlign.TextBottom => "text-bottom",
            HtmlVerticalAlign.Length => Length(style.VerticalAlignOffset),
            _ => style.VerticalAlign.ToString().ToLowerInvariant()
        };

        // Paint bounds may include overflowing descendants or transforms. Only the original
        // border box can tell us the used size of an auto, constrained or replaced element.
        var horizontal = Resolve(style.Padding.Left) + Resolve(style.Padding.Right) + Resolve(borders.Left) + Resolve(borders.Right);
        var vertical = Resolve(style.Padding.Top) + Resolve(style.Padding.Bottom) + Resolve(borders.Top) + Resolve(borders.Bottom);
        if (used is { } box)
        {
            values["width"] = Px(Math.Max(0, box.Width - (style.BorderBox ? 0 : horizontal)));
            values["height"] = Px(Math.Max(0, box.Height - (style.BorderBox ? 0 : vertical)));
        }
        else
        {
            // Unlaid-out elements retain computed percentages and auto rather than fabricated 0px.
            if (style.Width is { } width) values["width"] = Length(width);
            if (style.Height is { } height) values["height"] = Length(height);
            values.TryAdd("width", "auto");
            values.TryAdd("height", "auto");
        }
        if (style.MinWidth is { } minWidth) values["min-width"] = Length(minWidth);
        if (style.MaxWidth is { } maxWidth) values["max-width"] = Length(maxWidth);
        if (style.MinHeight is { } minHeight) values["min-height"] = Length(minHeight);
        if (style.MaxHeight is { } maxHeight) values["max-height"] = Length(maxHeight);
        values.TryAdd("max-width", "none");
        values.TryAdd("max-height", "none");
        var borderWidth = used?.Width ?? (Resolve(style.Width ?? default) + (style.BorderBox ? 0 : horizontal));
        var borderHeight = used?.Height ?? ((style.Height ?? default).Resolve(viewport.Height, font, rootFont) + (style.BorderBox ? 0 : vertical));
        values["transform"] = CssTransform.Computed(CssTransform.Compose(style.Translate, style.Rotate, style.Scale, style.Transform),
            borderWidth, borderHeight, font, rootFont);
        values["translate"] = style.Translate ?? "none";
        values["rotate"] = style.Rotate ?? "none";
        values["scale"] = style.Scale ?? "none";
        values["transform-origin"] = CssTransform.ComputedOrigin(style.TransformOrigin, borderWidth, borderHeight, font, rootFont);
        values["offset-path"] = style.OffsetPath is { } path
            ? $"ellipse({Length(path.RadiusX)} {Length(path.RadiusY)}{(path.Center is null ? "" : " at " + path.Center)})" : "none";
        values["offset-distance"] = Length(style.OffsetDistance);
        var positioned = style.Position != HtmlPosition.Static && used is not null;
        var heightBasis = used?.HeightBasis ?? viewport.Height;
        string Inset(CssLength? offset, double basis) => offset is not { } length ? "auto"
            : positioned ? Px(length.Resolve(basis, font, rootFont)) : Length(length);
        values["left"] = Inset(style.Left, percentBasis);
        values["right"] = Inset(style.Right, percentBasis);
        values["top"] = Inset(style.Top, heightBasis);
        values["bottom"] = Inset(style.Bottom, heightBasis);

        values["flex-grow"] = Number(style.FlexGrow);
        values["flex-shrink"] = Number(style.FlexShrink);
        values["flex-direction"] = style.FlexColumn
            ? style.FlexReverse ? "column-reverse" : "column"
            : style.FlexReverse ? "row-reverse" : "row";
        values["flex-wrap"] = style.FlexWrap ? style.FlexWrapReverse ? "wrap-reverse" : "wrap" : "nowrap";
        values["order"] = Number(style.Order);
        values["flex-basis"] = style.FlexBasis is { } basis ? Length(basis) : "auto";
        values["justify-content"] = Align(values.GetValueOrDefault("justify-content"), "normal");
        values["align-items"] = Align(values.GetValueOrDefault("align-items"), "normal");
        values["align-self"] = Align(values.GetValueOrDefault("align-self"), "auto");
        var gaps = values.GetValueOrDefault("gap")?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string Gap(string key, CssLength length, int index)
        {
            var specified = values.GetValueOrDefault(key) ?? (gaps is { Length: > 0 } ? gaps[Math.Min(index, gaps.Length - 1)] : null);
            return (specified is null or "normal") && length == default ? "normal" : Length(length);
        }
        values["row-gap"] = Gap("row-gap", style.RowGap, 0);
        values["column-gap"] = Gap("column-gap", style.ColumnGap, 1);
        values["gap"] = Pair(values["row-gap"], values["column-gap"]);
        void Tracks(string property, IReadOnlyList<double>? tracks, CssTrack[]? declared)
        {
            if (tracks is { Count: > 0 }) values[property] = string.Join(' ', tracks.Select(Px));
            else if (declared is { Length: > 0 } && declared.All(t => t.Fraction == 0 && t.Length.HasValue))
                values[property] = string.Join(' ', declared.Select(t => Length(t.Length!.Value)));
            else values.TryAdd(property, "none");
        }
        Tracks("grid-template-columns", grid?.Columns, style.GridColumns);
        Tracks("grid-template-rows", grid?.Rows, style.GridRows);
        GridLines(values, "grid-column", style.GridColumn);
        GridLines(values, "grid-row", style.GridRow);
        Decorations(values, font, rootFont, style.TextShadows, style.Text.Color);
    }

    private static void GridLines(Dictionary<string, string> values, string axis, int start)
    {
        var lines = values.GetValueOrDefault(axis)?.Split('/', 2, StringSplitOptions.TrimEntries);
        values.TryAdd(axis + "-start", lines?[0] ?? (start > 0 ? Number(start) : "auto"));
        values.TryAdd(axis + "-end", lines is { Length: 2 } ? lines[1] : "auto");
    }

    private static string Align(string? declaration, string initial) => declaration?.ToLowerInvariant() switch
    {
        "flex-start" => "flow-start",
        "flex-end" => "flow-end",
        null or "initial" or "unset" => initial,
        var keyword => keyword
    };

    private static string ComputedLength(CssLength length, double font, double rootFont)
    {
        if (length.Unit == CssUnit.Auto) return "auto";
        var pixels = length.Resolve(0, font, rootFont);
        if (length.Unit != CssUnit.Percent) return Px(pixels);
        var percent = Number(length.Value) + "%";
        return pixels == 0 ? percent : $"calc({percent} {(pixels < 0 ? '-' : '+')} {Px(Math.Abs(pixels))})";
    }

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Px(double value) => Number(value) + "px";
    private static string Pair(string first, string second) => first == second ? first : first + " " + second;

    private static string Color(Color value)
    {
        if (value.A == 255) return $"rgb({value.R}, {value.G}, {value.B})";
        // CSSOM uses the shortest decimal that round-trips to the stored alpha byte.
        var alpha = value.A / 255d;
        var rounded = Math.Round(alpha, 2);
        if (Math.Round(rounded * 255) == value.A) alpha = rounded;
        return $"rgba({value.R}, {value.G}, {value.B}, {Number(alpha)})";
    }

    private static string FontFamily(string list)
    {
        static string Name(string token)
        {
            if (token.Length >= 2 && token[0] is '\'' or '"' && token[^1] == token[0]) token = token[1..^1];
            return token.Any(c => char.IsWhiteSpace(c) || c is ',' or '"' or '\'')
                ? "\"" + token.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"" : token;
        }
        return string.Join(", ", HtmlStyles.CssTokens(list, ",").Select(Name));
    }

    private static void Decorations(Dictionary<string, string> values, double font, double rootFont, CssShadow[]? textShadows, Color textColor)
    {
        var current = values["color"];
        string Length(CssLength length) => ComputedLength(length, font, rootFont);
        values["background-position"] = values.TryGetValue("background-position", out var position)
            ? string.Join(", ", HtmlStyles.CssTokens(position, ",").Select(Position)) : "0% 0%";
        string Position(string layer)
        {
            var parts = HtmlStyles.CssTokens(layer.ToLowerInvariant());
            if (parts.Count is not (1 or 2)) return layer;
            var x = parts[0];
            var y = parts.Count == 1 ? "center" : parts[1];
            if (x is "top" or "bottom" || y is "left" or "right") (x, y) = (y, x);
            return Offset(x) + " " + Offset(y);
        }
        string Offset(string part) => part switch
        {
            "left" or "top" => "0%",
            "center" => "50%",
            "right" or "bottom" => "100%",
            _ => HtmlStyles.CssLengthToken(part, out var length) ? Length(length) : part
        };

        var outlineStyle = "none";
        var outlineWidth = new CssLength(3);
        var outlineColor = current;
        if (values.TryGetValue("outline", out var outline))
            foreach (var token in HtmlStyles.CssTokens(outline.ToLowerInvariant()))
            {
                if (HtmlStyles.OutlineWidth(token, out var width)) outlineWidth = width;
                else if (HtmlStyles.TryColor(token, out var color, textColor)) outlineColor = Color(color);
                else if (token is not "currentcolor") outlineStyle = token;
            }
        if (values.TryGetValue("outline-style", out var kind)) outlineStyle = kind.ToLowerInvariant();
        if (values.TryGetValue("outline-width", out var size) && HtmlStyles.OutlineWidth(size, out var parsed)) outlineWidth = parsed;
        if (values.TryGetValue("outline-color", out var ink)) outlineColor = HtmlStyles.TryColor(ink, out var color, textColor) ? Color(color) : current;
        values["outline-style"] = outlineStyle;
        values["outline-width"] = outlineStyle is "none" or "hidden" ? "0px" : Length(outlineWidth);
        values["outline-color"] = outlineColor;
        values["outline"] = $"{outlineColor} {outlineStyle} {values["outline-width"]}";
        WriteShadows("box-shadow", 4);
        values["text-shadow"] = textShadows is not null
            ? string.Join(", ", textShadows.Select(s => $"{(s.Color is { } ink ? Color(ink) : current)} {Length(s.X)} {Length(s.Y)} {Length(s.Blur)}"))
            : "none";
        void WriteShadows(string key, int count)
        {
            if (!values.TryGetValue(key, out var shadows)) { values[key] = "none"; return; }
            if (shadows == "none") return;
            var result = new List<string>();
            foreach (var layer in HtmlStyles.CssTokens(shadows, ","))
            {
                var ink = current;
                var lengths = new List<string>(count);
                var inset = false;
                foreach (var token in HtmlStyles.CssTokens(layer))
                {
                    if (token.Equals("inset", StringComparison.OrdinalIgnoreCase)) inset = true;
                    else if (HtmlStyles.CssLengthToken(token, out var length)) lengths.Add(Length(length));
                    else if (HtmlStyles.TryColor(token, out var color, textColor)) ink = Color(color);
                    else if (!token.Equals("currentcolor", StringComparison.OrdinalIgnoreCase)) return;
                }
                if (lengths.Count < 2 || lengths.Count > count) return;
                while (lengths.Count < count) lengths.Add("0px");
                result.Add(ink + " " + string.Join(' ', lengths) + (inset ? " inset" : ""));
            }
            values[key] = string.Join(", ", result);
        }
    }
}

// Share the cascade parser's handling of CSS functions, quoted strings and units.
internal sealed partial class HtmlStyles
{
    internal static bool CssLengthToken(string token, out CssLength length) => TryLength(token, true, out length);
    internal static bool OutlineWidth(string token, out CssLength length) => TryBorderWidth(token, out length);

    internal static List<string> CssTokens(string css, string separators = " \t\r\n\f")
    {
        var rest = css.AsSpan().Trim();
        List<string> result = [];
        while (!rest.IsEmpty)
        {
            var end = FindDelimiter(rest, separators);
            if (end < 0) { result.Add(rest.ToString()); break; }
            if (end > 0) result.Add(rest[..end].TrimEnd().ToString());
            rest = rest[(end + 1)..].TrimStart();
        }
        return result;
    }
}
