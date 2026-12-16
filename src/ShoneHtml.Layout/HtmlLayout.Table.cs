// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using AngleSharp.Dom;

namespace ShoneHtml.Layout;

public sealed partial class HtmlLayout
{
    private sealed partial class Builder
    {
        private const int MaxTableColumns = 1000, MaxTableRows = 4096, MaxTableCells = 16384;

        private sealed class TableGrid
        {
            internal readonly List<LayoutChild> Captions = [], Groups = [], Rows = [], Cells = [];
            internal readonly List<CssLength?> Columns = [];
            internal int Count;
        }

        private Frame LayoutTable(IElement element, in HtmlStyle style, Flow content, in Frame frame)
        {
            var grid = ReadTable(element, style, content);
            var font = style.Text.FontSize;
            var collapse = style.BorderCollapse && grid.Count > 0 && grid.Rows.Count > 0;
            var gapX = collapse || grid.Count == 0 ? 0 : Nonnegative(style.BorderSpacingX.Resolve(content.Width, font, _rootFont));
            var gapY = collapse || grid.Rows.Count == 0 ? 0 : Nonnegative(style.BorderSpacingY.Resolve(content.Width, font, _rootFont));
            var lines = collapse ? TableBorders(grid, style, content.Width) : null;
            var inset = lines?.Outer ?? frame.Insets;
            var available = Math.Max(0, frame.Box.Width - inset.Horizontal - gapX * (grid.Count + 1));
            var columns = TableWidths(grid, available, gapX, lines, out var constrained);
            var width = frame.Box.Width;
            if (frame.ShrinkWidth)
            {
                var natural = columns.Sum() + gapX * (grid.Count + 1) + inset.Horizontal;
                foreach (var caption in grid.Captions)
                    natural = Math.Max(natural, EstimateWidth(caption.Element, caption.Style, width) + caption.Margin.Horizontal);
                width = Math.Min(width, inset.Horizontal + Limit(natural - inset.Horizontal, style.MinWidth, style.MaxWidth,
                    frame.Flow.Width, font, style.BorderBox, inset.Horizontal));
            }
            var tracks = Math.Max(0, width - inset.Horizontal - gapX * (grid.Count + 1));
            FitTableWidths(columns, constrained, tracks);
            var xs = TrackStarts(columns, gapX);

            // The block in normal flow is the table wrapper. Captions are outside the grid's
            // padding and borders, and a specified height is a minimum for the grid alone.
            var margin = frame.Margin;
            var extra = frame.Box.Width - width;
            var autoLeft = style.Margin.Left.Unit == CssUnit.Auto;
            var autoRight = style.Margin.Right.Unit == CssUnit.Auto;
            var shift = autoLeft ? extra / (autoRight ? 2 : 1) : 0;
            if (autoLeft) margin = margin with { Left = margin.Left + shift };
            if (autoRight) margin = margin with { Right = margin.Right + extra - shift };
            var box = frame.Box with { X = frame.Box.X + (frame.Isolated ? 0 : shift), Width = width };
            var wrapper = new Flow(this, content.Plane, box.X, box.Y, width, null, style, content.Position);
            var plane = wrapper.Plane;
            var shell = plane.Items[frame.Item];
            if (grid.Captions.Count > 0 || collapse)
                plane.Items[frame.Item] = shell with { Item = shell.Item with { Background = null, BorderWidth = 0 } };
            LayoutCaptions(grid, wrapper, bottom: false);
            var top = wrapper.Y;
            var minimum = Math.Max(content.ExplicitHeight + frame.Insets.Vertical ?? 0,
                ContentSize(style.MinHeight, frame.Flow.ExplicitHeight, font, style.BorderBox, inset.Vertical).GetValueOrDefault() + inset.Vertical);
            var rows = TableHeights(grid, content, xs, gapX, gapY, lines, Math.Max(0, minimum - inset.Vertical));
            var ys = TrackStarts(rows, gapY);
            var height = Math.Max(minimum, ys[^1] + gapY + inset.Vertical);
            if ((grid.Captions.Count > 0 || collapse) && (style.Background is not null || !collapse && style.HasBorder))
                SetBounds(plane, AddBox(plane, element, style, collapse ? 0 : frame.Border), new(box.X, top, width, height));

            var x = box.X + inset.Left + gapX;
            var y = top + inset.Top + gapY;
            var rowWidth = Math.Max(0, xs[^1] - gapX);
            foreach (var row in grid.Groups.Concat(grid.Rows))
            {
                var bounds = new Rect(x, y + ys[row.Row], rowWidth, SpanSize(ys, row.Row, row.RowSpan, gapY));
                SetBounds(plane, AddBox(plane, row.Element, row.Style, 0), bounds);
                _used.SetBox(row.Element, bounds.Width, bounds.Height, rowWidth, height);
            }
            foreach (var cell in grid.Cells)
            {
                var rendered = cell.Rendered!;
                var h = SpanSize(ys, cell.Row, cell.RowSpan, gapY);
                var slack = Math.Max(0, h - rendered.Height);
                var dy = cell.Style.VerticalAlign switch
                {
                    HtmlVerticalAlign.Middle => slack / 2, HtmlVerticalAlign.Bottom => slack, _ => 0
                };
                // Translate the descendants as a unit, keeping the stretched background at the row edge.
                rendered.Plane.X = x + xs[cell.Column];
                rendered.Plane.Y = y + ys[cell.Row] + dy;
                var cellPlane = rendered.Plane.Items[0].Nested ?? rendered.Plane;
                SetBounds(cellPlane, 0, new(0, -dy, rendered.Width, h));
                _used.SetBox(cell.Element, rendered.Width, h, rowWidth, height);
                plane.AddNested(rendered.Plane);
            }
            lines?.Paint(plane, element, style, x, y, xs, ys);
            wrapper.Y += height;
            LayoutCaptions(grid, wrapper, bottom: true);
            wrapper.MaxUsedWidth = width;
            return frame with { Content = wrapper, Box = box, Margin = margin, Insets = default, ShrinkWidth = false };
        }

        private void LayoutCaptions(TableGrid grid, Flow wrapper, bool bottom)
        {
            foreach (var caption in grid.Captions)
            {
                if (caption.Style.CaptionBottom != bottom) continue;
                var rendered = RenderItem(caption, wrapper, Math.Max(0, wrapper.Width - caption.Margin.Horizontal), null);
                rendered.Plane.X = wrapper.X;
                rendered.Plane.Y = wrapper.Y;
                wrapper.Plane.AddNested(rendered.Plane);
                wrapper.Y += rendered.Height + caption.Margin.Vertical;
            }
        }

        private TableGrid ReadTable(IElement table, HtmlStyle style, Flow content)
        {
            var grid = new TableGrid();
            var budget = MaxTableCells * 2;
            // Visit only direct structural children: nested tables belong to the cell's own flow.
            IEnumerable<LayoutChild> Parts(IElement parent, HtmlStyle inherited)
            {
                for (var node = parent.FirstElementChild; node is not null && budget-- > 0; node = node.NextElementSibling)
                {
                    var part = styles.Compute(node, inherited, _rootFont);
                    if (part.Display == HtmlDisplay.None) continue;
                    if (part.Position is HtmlPosition.Absolute or HtmlPosition.Fixed)
                    {
                        QueuePositioned(node, part, content);
                        continue;
                    }
                    part.Display = HtmlDisplay.Block;
                    yield return new(node, null, part, default);
                }
            }

            var parts = Parts(table, style).OrderBy(p => p.Element.LocalName switch { "thead" => -1, "tfoot" => 1, _ => 0 });
            foreach (var part in parts)
            {
                switch (part.Element.LocalName)
                {
                    case "caption":
                        part.Margin = Resolve(part.Style.Margin, content.Width, part.Style.Text.FontSize);
                        grid.Captions.Add(part);
                        break;
                    case "colgroup":
                        var start = grid.Columns.Count;
                        foreach (var col in Parts(part.Element, part.Style))
                            if (col.Element.LocalName == "col") AddColumns(col, part.Style.Width);
                        if (grid.Columns.Count == start) AddColumns(part, null);
                        break;
                    case "col": AddColumns(part, null); break;
                    case "tr": AddRow(part); break;
                    case "thead" or "tbody" or "tfoot":
                        part.Row = grid.Rows.Count;
                        foreach (var row in Parts(part.Element, part.Style))
                            if (row.Element.LocalName == "tr") AddRow(row);
                        part.RowSpan = grid.Rows.Count - part.Row;
                        if (part.RowSpan > 0) grid.Groups.Add(part);
                        break;
                }
            }
            grid.Count = grid.Columns.Count;
            // A column stores the first unoccupied row. Never materialize rowspan × colspan slots.
            var until = new int[MaxTableColumns];
            var spanBudget = 65536;
            var groupEnd = 0;
            foreach (var row in grid.Rows)
            {
                if (row.Row == groupEnd)
                {
                    groupEnd++;
                    while (groupEnd < grid.Rows.Count && ReferenceEquals(grid.Rows[groupEnd].Element.ParentElement, row.Element.ParentElement))
                        groupEnd++;
                }
                var column = 0;
                foreach (var cell in Parts(row.Element, row.Style))
                {
                    if (grid.Cells.Count >= MaxTableCells || spanBudget <= 0) return grid;
                    if (cell.Element.LocalName is not ("td" or "th")) continue;
                    var span = TableSpan(cell.Element, "colspan", MaxTableColumns);
                    var free = 0;
                    while (column < MaxTableColumns && free < span)
                    {
                        free = until[column] <= row.Row ? free + 1 : 0;
                        column++;
                    }
                    if (free == 0) break;
                    cell.Column = column - free;
                    cell.ColumnSpan = free;
                    cell.Row = row.Row;
                    cell.RowSpan = TableSpan(cell.Element, "rowspan", groupEnd - row.Row);
                    spanBudget -= free + cell.RowSpan;
                    Array.Fill(until, cell.Row + cell.RowSpan, cell.Column, free);
                    grid.Cells.Add(cell);
                    grid.Count = Math.Max(grid.Count, column);
                }
            }
            return grid;

            void AddRow(LayoutChild row)
            {
                if (grid.Rows.Count >= MaxTableRows) return;
                row.Row = grid.Rows.Count;
                grid.Rows.Add(row);
            }

            void AddColumns(LayoutChild col, CssLength? fallback)
            {
                var count = TableSpan(col.Element, "span", MaxTableColumns - grid.Columns.Count);
                for (var i = 0; i < count; i++) grid.Columns.Add(col.Style.Width ?? fallback);
            }
        }

        private static int TableSpan(IElement element, string attribute, int limit)
        {
            var text = element.GetAttribute(attribute).AsSpan().TrimStart();
            if (text.StartsWith('+')) text = text[1..];
            if (text.IsEmpty || !char.IsAsciiDigit(text[0])) return Math.Min(1, limit);
            var span = 0;
            foreach (var c in text)
            {
                if (!char.IsAsciiDigit(c)) break;
                span = span * 10 + c - '0';
                if (span >= limit) return limit;
            }
            return span == 0 && attribute == "rowspan" ? limit : Math.Max(1, span);
        }

        private double[] TableWidths(TableGrid grid, double available, double gap, CollapsedLines? lines, out bool[] constrained)
        {
            var widths = new double[grid.Count];
            constrained = new bool[grid.Count];
            for (var i = 0; i < grid.Columns.Count; i++)
            {
                if (grid.Columns[i] is not { } width) continue;
                widths[i] = Nonnegative(width.Resolve(available, _rootFont, _rootFont));
                constrained[i] = true;
            }
            foreach (var cell in grid.Cells.OrderBy(c => c.ColumnSpan))
            {
                var style = cell.Style;
                var inset = Resolve(style.Padding, available, style.Text.FontSize).Horizontal +
                    (lines?.Insets(cell).Horizontal ?? Resolve(style.BorderWidths, available, style.Text.FontSize).Horizontal);
                var requested = ContentSize(style.Width, available, style.Text.FontSize, style.BorderBox, inset);
                var natural = requested ?? TableCellWidth(cell, available);
                var width = inset + Limit(natural, style.MinWidth, style.MaxWidth, available, style.Text.FontSize, style.BorderBox, inset);
                if (requested is not null && cell.ColumnSpan == 1) constrained[cell.Column] = true;
                GrowTracks(widths, cell.Column, cell.ColumnSpan, gap, width);
            }
            return widths;
        }

        private double TableCellWidth(LayoutChild cell, double available)
        {
            // Honor explicit widths and intrinsic sizes of embedded content, even for cells
            // without text. The actual layout pass below still handles wrapping and alignment.
            var natural = MeasureText(cell.Element.TextContent.Trim(), cell.Style.Text).Width;
            var inline = 0d;
            for (var child = cell.Element.FirstElementChild; child is not null; child = child.NextElementSibling)
            {
                var style = styles.Compute(child, cell.Style, _rootFont);
                if (style.Display == HtmlDisplay.None || style.Position is HtmlPosition.Absolute or HtmlPosition.Fixed) continue;
                var inset = Insets(style, available, false);
                var width = ContentSize(style.Width, available, style.Text.FontSize, style.BorderBox, inset);
                if (width is null && GetReplacement(child, style, available) is { } replaced)
                    width = replaced.AttributeWidth ?? replaced.Intrinsic?.Width;
                if (width is null) continue;
                var size = width.Value + inset + Resolve(style.Margin, available, style.Text.FontSize).Horizontal;
                if (style.Display is HtmlDisplay.Inline or HtmlDisplay.InlineBlock) inline += size;
                else natural = Math.Max(natural, size);
            }
            return Math.Max(natural, inline);
        }

        private static void FitTableWidths(double[] widths, bool[] constrained, double total)
        {
            var fixedSize = 0d;
            var flexible = 0d;
            var count = 0;
            for (var i = 0; i < widths.Length; i++)
                if (constrained[i]) fixedSize += widths[i];
                else { flexible += widths[i]; count++; }
            var scaleAll = count == 0 || fixedSize >= total;
            var space = scaleAll ? total : total - fixedSize;
            var sum = scaleAll ? flexible + fixedSize : flexible;
            for (var i = 0; i < widths.Length; i++)
                if (scaleAll || !constrained[i])
                    widths[i] = sum == 0 ? space / (scaleAll ? widths.Length : count) : widths[i] * space / sum;
        }

        private double[] TableHeights(TableGrid grid, Flow content, double[] xs, double gapX, double gapY,
            CollapsedLines? lines, double minimum)
        {
            var heights = new double[grid.Rows.Count];
            foreach (var row in grid.Rows)
                heights[row.Row] = ContentSize(row.Style.Height, content.ExplicitHeight, row.Style.Text.FontSize, false, 0) ?? 0;
            foreach (var cell in grid.Cells)
            {
                var width = SpanSize(xs, cell.Column, cell.ColumnSpan, gapX);
                var style = cell.Style with { Height = null, MinHeight = null, MaxHeight = null, Margin = default };
                if (lines is not null)
                {
                    var border = lines.Insets(cell);
                    var p = Resolve(style.Padding, content.Width, style.Text.FontSize);
                    style.BorderStyles = default;
                    style.Padding = new(new(p.Top + border.Top), new(p.Right + border.Right), new(p.Bottom + border.Bottom), new(p.Left + border.Left));
                }
                cell.Rendered = RenderItem(new(cell.Element, null, style, default), content, width, null);
                var inset = Insets(style, content.Width, true);
                var requested = ContentSize(cell.Style.Height, content.ExplicitHeight, style.Text.FontSize, style.BorderBox, inset) ?? 0;
                cell.Main = Math.Max(cell.Rendered.Height, inset + Limit(requested, cell.Style.MinHeight, null,
                    content.ExplicitHeight, style.Text.FontSize, style.BorderBox, inset));
            }
            foreach (var cell in grid.Cells.OrderBy(c => c.RowSpan))
                GrowTracks(heights, cell.Row, cell.RowSpan, gapY, cell.Main);
            GrowTracks(heights, 0, heights.Length, gapY, minimum - gapY * 2);
            return heights;
        }

        private static void GrowTracks(double[] tracks, int start, int count, double gap, double minimum)
        {
            var deficit = minimum - gap * (count - 1);
            for (var i = start; i < start + count; i++) deficit -= tracks[i];
            if (deficit <= 0) return;
            for (var i = start; i < start + count; i++) tracks[i] += deficit / count;
        }

        private CollapsedLines TableBorders(TableGrid grid, in HtmlStyle style, double width)
        {
            var lines = new CollapsedLines(grid.Count, grid.Rows.Count);
            foreach (var cell in grid.Cells)
                lines.Add(cell.Style, Resolve(cell.Style.BorderWidths, width, cell.Style.Text.FontSize),
                    cell.Column, cell.Row, cell.ColumnSpan, cell.RowSpan);
            lines.Add(style, Resolve(style.BorderWidths, width, style.Text.FontSize), 0, 0, grid.Count, grid.Rows.Count);
            return lines;
        }

        // A shared edge is painted once. Splitting only at track boundaries allows a spanning
        // cell to meet several neighbors without drawing a rule through its interior.
        private sealed class CollapsedLines(int columns, int rows)
        {
            private readonly Dictionary<(bool Vertical, int Line, int Slot), (double Width, HtmlColor Color)> _edges = [];
            internal Edges Outer => Insets(0, 0, columns, rows);
            internal Edges Insets(LayoutChild cell) => Insets(cell.Column, cell.Row, cell.ColumnSpan, cell.RowSpan);

            internal void Add(in HtmlStyle style, Edges widths, int x, int y, int w, int h)
            {
                var colors = style.BorderColors;
                Rule(false, y, x, w, widths.Top, colors.Top ?? style.Text.Color);
                Rule(false, y + h, x, w, widths.Bottom, colors.Bottom ?? style.Text.Color);
                Rule(true, x, y, h, widths.Left, colors.Left ?? style.Text.Color);
                Rule(true, x + w, y, h, widths.Right, colors.Right ?? style.Text.Color);
            }

            private void Rule(bool vertical, int line, int start, int count, double width, HtmlColor color)
            {
                if (width <= 0) return;
                for (var i = start; i < start + count; i++)
                {
                    var key = (vertical, line, i);
                    if (_edges.GetValueOrDefault(key).Width < width) _edges[key] = (width, color);
                }
            }

            private Edges Insets(int x, int y, int w, int h) => new(
                Half(false, y, x, w), Half(true, x + w, y, h), Half(false, y + h, x, w), Half(true, x, y, h));

            private double Half(bool vertical, int line, int start, int count)
            {
                var max = 0d;
                for (var i = start; i < start + count; i++) max = Math.Max(max, _edges.GetValueOrDefault((vertical, line, i)).Width);
                return max / 2;
            }

            internal void Paint(Plane plane, IElement table, in HtmlStyle style, double x, double y, double[] xs, double[] ys)
            {
                foreach (var ((vertical, line, slot), (width, color)) in _edges)
                {
                    var rect = vertical ? new Rect(x + xs[line] - width / 2, y + ys[slot], width, ys[slot + 1] - ys[slot])
                        : new Rect(x + xs[slot], y + ys[line] - width / 2, xs[slot + 1] - xs[slot], width);
                    plane.Items.Add(new(new(rect, table, color, default, 0, null, style.Text, Opacity: style.Opacity)));
                }
            }
        }
    }
}
