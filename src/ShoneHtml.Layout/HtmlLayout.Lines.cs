// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneHtml.Layout;

public sealed partial class HtmlLayout
{
    private sealed partial class Builder
    {
        private sealed partial class Flow
        {
            private readonly record struct LineItem(int Index, double Baseline, HtmlVerticalAlign Align, double Height);
            private readonly record struct FloatBox(HtmlFloat Side, Rect Bounds);
            private List<LineItem>? _lineItems;
            private List<FloatBox>? _floats;
            private double _ascent, _descent, _textBaseline, _textLeading;
            private double? _lastBaseline;
            internal double BottomMargin;
            internal double? AlignWidth;
            internal double FloatBottom => _floats is { Count: > 0 } ? _floats.Max(f => f.Bounds.Bottom) : Top;
            internal double LineRight => FloatEdges(Y).Right;
            private double LineLeft => FloatEdges(Y).Left;

            // A descendant may place the first float in this formatting context.
            internal void InheritFloats(Flow parent) => _floats = parent._floats ??= [];

            private (double Left, double Right, double Next) FloatEdges(double top)
            {
                double left = 0, right = Width, next = double.PositiveInfinity;
                if (_floats is not null)
                    foreach (var (side, bounds) in _floats)
                    {
                        if (bounds.Bottom <= top || bounds.Top > top) continue;
                        if (side == HtmlFloat.Left) left = Math.Max(left, bounds.Right - X);
                        else right = Math.Min(right, bounds.Left - X);
                        next = Math.Min(next, bounds.Bottom);
                    }
                return (left, right, next);
            }

            private double ClearTop(double top, HtmlClear clear)
            {
                if (_floats is not null && clear != HtmlClear.None)
                    foreach (var (side, bounds) in _floats)
                        if (clear == HtmlClear.Both || (clear == HtmlClear.Left) == (side == HtmlFloat.Left))
                            top = Math.Max(top, bounds.Bottom);
                return top;
            }

            internal double BlockStart(double margin, HtmlClear clear)
            {
                var top = Y - BottomMargin + CollapseMargins(BottomMargin, margin);
                BottomMargin = 0;
                return ClearTop(top, clear) - Y;
            }

            internal void PlaceFloat(Plane nested, in HtmlStyle item, Edges margin, double w, double h, double dx, double dy)
            {
                var top = ClearTop(Y, item.Clear);
                var edges = FloatEdges(top);
                w += margin.Horizontal;
                while (edges.Right - edges.Left < w && double.IsFinite(edges.Next))
                {
                    top = edges.Next;
                    edges = FloatEdges(top);
                }
                // Floats don't advance Cursor, but their margin boxes still contribute to
                // shrink-to-fit width. Count both occupied sides, not the gap between them.
                MaxUsedWidth = Math.Max(MaxUsedWidth, edges.Left + w + (Width - edges.Right));
                var left = X + (item.Float == HtmlFloat.Left ? edges.Left : edges.Right - w);
                nested.X = left + margin.Left + dx;
                nested.Y = top + margin.Top + dy;
                Plane.AddNested(nested, item.ZIndex ?? 0);
                (_floats ??= []).Add(new(item.Float, new(left, top, w, h + margin.Vertical)));
            }

            private string Ellipsize(string run, double available)
            {
                var starts = System.Globalization.StringInfo.ParseCombiningCharacters(run);
                int low = 0, high = starts.Length;
                while (low + 1 < high)
                {
                    var mid = (low + high) / 2;
                    if (owner.MeasureText(run[..starts[mid]] + "…", _textStyle).Width <= available) low = mid;
                    else high = mid;
                }
                return run[..starts[low]] + "…";
            }

            private Size MeasureRun(string text, in HtmlStyle run)
            {
                var size = owner.MeasureText(text, run.Text);
                var spacing = run.LetterSpacing.Resolve(Width, run.Text.FontSize, owner._rootFont) * text.Length;
                if (text == " ") spacing += run.WordSpacing.Resolve(Width, run.Text.FontSize, owner._rootFont);
                return new(Math.Max(0, size.Width + spacing), size.Height);
            }

            // The shared measurer supplies advance and height but no font ascent. Split
            // leading equally and approximate the baseline from the em box.
            private static double TextBaseline(in HtmlStyle run, double height) => height / 2 + run.Text.FontSize * .39;

            private double BaselineShift(in HtmlStyle run) => run.VerticalAlign switch
            {
                HtmlVerticalAlign.Super => style.Text.FontSize * .36,
                HtmlVerticalAlign.Sub => -style.Text.FontSize * .22,
                HtmlVerticalAlign.Length => run.VerticalAlignOffset.Resolve(owner.LineHeight(run, run.Text.FontSize), run.Text.FontSize, owner._rootFont),
                _ => 0
            };

            private double AtomicBaseline(in Frame frame, double height)
            {
                var total = height + frame.Margin.Vertical;
                var align = frame.Style.VerticalAlign;
                if (align == HtmlVerticalAlign.Middle) return total / 2 + style.Text.FontSize * .25;
                if (align is HtmlVerticalAlign.Top or HtmlVerticalAlign.Bottom)
                    return Math.Min(TextBaseline(style, owner.LineHeight(style, style.Text.FontSize)), total);
                var baseline = total;
                if (frame.Content._lastBaseline is { } last && frame.Content.Plane.Scroll is null)
                    baseline = last + frame.Margin.Top;
                else if (frame.Element.LocalName is "input" or "button" || frame.Element.LocalName == "select" && !frame.Element.HasAttribute("multiple"))
                    baseline = frame.Margin.Top + Math.Min(height, TextBaseline(frame.Style, height));
                return baseline + BaselineShift(frame.Style);
            }

            private void IncludeBaseline(double baseline, double height)
            {
                _ascent = Math.Max(_ascent, baseline);
                _descent = Math.Max(_descent, height - baseline);
            }

            private void RecordLineItem(double baseline, HtmlVerticalAlign align = HtmlVerticalAlign.Baseline, double height = 0) =>
                (_lineItems ??= []).Add(new(Plane.Items.Count, baseline, align, height));

            private void AlignLine()
            {
                var strut = owner.LineHeight(style, style.Text.FontSize);
                IncludeBaseline(TextBaseline(style, strut), strut);
                _lineHeight = Math.Max(_lineHeight, _ascent + _descent);
                _lastBaseline = Y + _ascent;
                if (_lineItems is null) return;
                var remaining = (AlignWidth ?? LineRight) - Cursor;
                var dx = style.TextAlign switch
                {
                    "center" => remaining / 2,
                    "right" or "end" => remaining,
                    _ => 0
                };
                foreach (var part in _lineItems)
                {
                    var entry = Plane.Items[part.Index];
                    var dy = part.Align switch
                    {
                        HtmlVerticalAlign.Top => 0,
                        HtmlVerticalAlign.Bottom => _lineHeight - part.Height,
                        _ => _ascent - part.Baseline
                    };
                    if (entry.Nested is { } nested)
                    {
                        nested.X += dx;
                        nested.Y += dy;
                    }
                    else SetBounds(Plane, part.Index, entry.Item.Bounds.Offset(dx, dy));
                }
            }
        }
    }
}
