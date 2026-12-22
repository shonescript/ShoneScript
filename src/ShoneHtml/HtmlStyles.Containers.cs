// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneHtml;

// Carried down the composed style tree, not the DOM selector tree. Layout replaces
// the provisional size with its content width before it computes any descendants.
internal sealed record CssQueryContainer(string[]? Names, double Width, double Font, CssQueryContainer? Outer);

internal sealed partial class HtmlStyles
{
    private sealed record ContainerQuery(string? Name, string Comparison, CssLength Boundary, ContainerQuery? Outer)
    {
        internal static ContainerQuery? Parse(ReadOnlySpan<char> text, ContainerQuery? outer)
        {
            var open = text.IndexOf('(');
            if (open < 0 || text.Length > 4096) return null;
            var name = text[..open].TrimEnd();
            var condition = text[open..].ToString().ToLowerInvariant().AsSpan();
            var container = name.IsEmpty ? null : name.ToString();
            // An unsupported feature must not turn the entire group unconditional.
            for (var count = 0; count < 16 && condition.StartsWith("("); count++)
            {
                condition = condition[1..];
                var end = FindDelimiter(condition, ")");
                if (end < 0) return null;
                var feature = condition[..end].Trim();
                var split = feature.IndexOfAny(":<>=");
                if (split < 0) return null;
                var key = feature[..split].TrimEnd();
                var op = feature[split];
                var equal = op is '<' or '>' && feature[(split + 1)..].StartsWith("=");
                var value = feature[(split + (equal ? 2 : 1))..].TrimStart();
                string? comparison = null;
                if (op == ':') comparison = key switch
                {
                    "min-width" or "min-inline-size" => ">=",
                    "max-width" or "max-inline-size" => "<=",
                    "width" or "inline-size" => "=",
                    _ => null
                };
                else if (key is "width" or "inline-size") comparison = feature.Slice(split, equal ? 2 : 1).ToString();
                else if (value is "width" or "inline-size")
                {
                    value = key;
                    comparison = op switch { '<' => equal ? ">=" : ">", '>' => equal ? "<=" : "<", _ => "=" };
                }
                if (comparison is null || !TryLength(value, true, out var length) || length.Unit is CssUnit.Percent or CssUnit.MinPercentPixels)
                    return null;
                outer = new(container, comparison, length, outer);
                condition = condition[(end + 1)..].TrimStart();
                if (condition.IsEmpty) return outer;
                if (!ReadWord(ref condition, "and")) return null;
            }
            return null;
        }

        internal bool Matches(CssQueryContainer? containers, double rootFont)
        {
            for (var query = this; query is not null; query = query.Outer)
            {
                var box = containers;
                if (query.Name is { } name)
                    while (box is not null && box.Names?.Contains(name) != true) box = box.Outer;
                if (box is null) return false;
                var limit = query.Boundary.Resolve(0, box.Font, rootFont);
                var matches = query.Comparison switch
                {
                    "<=" => box.Width <= limit, ">=" => box.Width >= limit,
                    "<" => box.Width < limit, ">" => box.Width > limit,
                    _ => box.Width == limit
                };
                if (!matches) return false;
            }
            return true;
        }
    }

    private static void ApplyContainer(ref HtmlStyle style, string property, string value, in HtmlStyle parent)
    {
        var inherit = value.Equals("inherit", StringComparison.OrdinalIgnoreCase);
        var reset = value.Equals("unset", StringComparison.OrdinalIgnoreCase) || value.Equals("initial", StringComparison.OrdinalIgnoreCase);
        var slash = property == "container" ? value.IndexOf('/') : -1;
        if (property != "container-name")
        {
            var type = slash >= 0 ? value[(slash + 1)..].Trim() : property == "container" ? "normal" : value;
            if (inherit) style.IsQueryContainer = parent.IsQueryContainer;
            else if (reset || type.Equals("normal", StringComparison.OrdinalIgnoreCase)) style.IsQueryContainer = false;
            else if (type.Equals("inline-size", StringComparison.OrdinalIgnoreCase) || type.Equals("size", StringComparison.OrdinalIgnoreCase))
                style.IsQueryContainer = true;
            else return;
        }
        if (property == "container-type") return;
        var name = slash >= 0 ? value[..slash].Trim() : value;
        style.ContainerNames = inherit ? parent.ContainerNames : reset || name.Equals("none", StringComparison.OrdinalIgnoreCase)
            ? null : name.Split(HtmlSpace, StringSplitOptions.RemoveEmptyEntries);
    }

    private double QueryWidth(in HtmlStyle style, double rootFont, HtmlUsedLayout.Box? box)
    {
        var basis = box?.PercentBasis ?? style.Containers?.Width ?? _width;
        var font = style.Text.FontSize;
        var width = box?.Width ?? style.Width?.Resolve(basis, font, rootFont) ?? basis;
        if (box is null && !style.BorderBox && style.Width is not null) return width;
        var border = style.BorderWidths;
        return Math.Max(0, width - border.Left.Resolve(basis, font, rootFont) - border.Right.Resolve(basis, font, rootFont)
            - style.Padding.Left.Resolve(basis, font, rootFont) - style.Padding.Right.Resolve(basis, font, rootFont));
    }
}
