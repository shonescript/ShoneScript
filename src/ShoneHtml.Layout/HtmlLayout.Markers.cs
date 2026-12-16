// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text;
using AngleSharp.Dom;

namespace ShoneHtml.Layout;

public sealed partial class HtmlLayout
{
    private sealed partial class Builder
    {
        // Compute each sibling sequence once, including value resets and reversed lists.
        private readonly Dictionary<IElement, long> _ordinals = new(ReferenceEqualityComparer.Instance);

        private long Ordinal(IElement element)
        {
            if (_ordinals.TryGetValue(element, out var cached)) return cached;
            if (element.ParentElement is not { } parent) return 1;
            var reversed = parent.LocalName == "ol" && parent.HasAttribute("reversed");
            var step = reversed ? -1 : 1;
            var tag = element.LocalName;
            long next = int.TryParse(parent.GetAttribute("start"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var start)
                ? start : reversed ? parent.Children.Count(child => child.LocalName == tag) : 1;
            foreach (var child in parent.Children)
            {
                if (child.LocalName != tag) continue;
                if (tag == "li" && int.TryParse(child.GetAttribute("value"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                    next = value;
                _ordinals[child] = next;
                next += step;
            }
            return _ordinals.GetValueOrDefault(element, 1);
        }

        private static string Counter(long number, string type)
        {
            if (number > 0 && type is "upper-alpha" or "lower-alpha" or "upper-latin" or "lower-latin")
            {
                var first = type.StartsWith("upper", StringComparison.Ordinal) ? 'A' : 'a';
                Span<char> digits = stackalloc char[16];
                var index = digits.Length;
                while (number > 0)
                {
                    number--;
                    digits[--index] = (char)(first + number % 26);
                    number /= 26;
                }
                return new string(digits[index..]);
            }
            if (number is > 0 and < 4000 && type is "upper-roman" or "lower-roman")
            {
                var result = new StringBuilder();
                foreach (var (value, label) in RomanDigits)
                    while (number >= value)
                    {
                        result.Append(label);
                        number -= value;
                    }
                return type == "lower-roman" ? result.ToString().ToLowerInvariant() : result.ToString();
            }
            return number.ToString(type == "decimal-leading-zero" ? "D2" : "D", CultureInfo.InvariantCulture);
        }

        private static readonly (int, string)[] RomanDigits =
        [
            (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"),
            (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I")
        ];

        private sealed partial class Flow
        {
            internal void PlaceMarker(IElement element)
            {
                var type = style.ListStyleType;
                if (type == "none") return;
                var em = style.Text.FontSize;
                var disclosure = type is "disclosure-open" or "disclosure-closed";
                var bullet = type is "disc" or "circle" or "square";
                var label = disclosure || bullet ? null : Counter(owner.Ordinal(element), type) + ".";
                var side = em * (disclosure ? .7 : .33);
                var size = label is null ? new Size(side, side) : owner.MeasureText(label, style.Text);
                var line = owner.LineHeight(style, Math.Max(em, size.Height));
                var baseline = TextBaseline(style, line);
                var gap = label is null && !disclosure ? .65 * em : .3 * em;
                if (style.MarkerInside) BeginLine();
                var left = style.MarkerInside ? X + Cursor : X - gap - size.Width;
                var bounds = new Rect(left, Y + (line - size.Height) / 2, size.Width, size.Height);
                if (style.Visible)
                {
                    RecordLineItem(baseline);
                    Plane.Items.Add(new(new HtmlDrawItem(bounds, element, null, default, 0, label, style.Text) { MarkerType = type }));
                }
                if (style.MarkerInside)
                {
                    IncludeBaseline(baseline, line);
                    Advance(size.Width + gap, line);
                }
                else if (element.FirstChild is null)
                    Advance(0, line);
            }
        }
    }
}
