using System.Globalization;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Text;
using AwAUI.UI;
using ShoneHtml.Layout;
using UiRect = AwAUI.Rect;
using UiPoint = AwAUI.Point;

namespace ShoneHtml.AwAUI;

public sealed partial class HtmlAwAUILayoutSurface
{
    private static readonly Color ControlBorder = Color.FromRgb(125, 134, 148);
    private static readonly Color ControlFill = Color.FromRgb(250, 251, 253);
    private static readonly Color ControlDisabledFill = Color.FromRgb(232, 235, 239);
    private static readonly Color ControlDisabledInk = Color.FromRgb(145, 151, 160);
    private static readonly Color ControlAccent = Color.FromRgb(37, 99, 235);

    /// <summary>Paints the live state of a form control when the embedding host has no native overlay.</summary>
    private void PaintControl(DrawingSurfacePaintContext context, HtmlDrawItem item, UiRect controlRect)
    {
        var element = item.Element;
        if (controlRect.IsEmpty || !controlRect.IsFinite || controlRect.Width > 100_000 || controlRect.Height > 100_000)
            return;

        var name = element.LocalName;
        var type = name == "input" ? (element.GetAttribute("type") ?? "text").ToLowerInvariant() : "";
        // Layout paints the value text for these controls as an ordinary item.
        if (name == "button" || name == "input" && type is "button" or "submit" or "reset" or "image")
            return;

        var disabled = IsControlDisabled(element);
        var border = disabled ? ControlDisabledInk : ControlBorder;
        var fill = disabled ? ControlDisabledFill : ControlFill;
        var ink = disabled ? ControlDisabledInk : ToUiColor(item.TextStyle.Color);
        var dc = context.DrawingContext;
        dc.Save();
        try
        {
            dc.ClipRect(controlRect);
            if (name is "input" && type is "checkbox" or "radio")
            {
                var side = Math.Max(8, Math.Min(Math.Min(controlRect.Width, controlRect.Height), 18));
                var box = new UiRect(controlRect.X, controlRect.Y + (controlRect.Height - side) / 2, side, side);
                var shape = new RoundRect(box, type == "radio" ? side / 2 : 2);
                dc.FillRoundRect(shape, fill);
                dc.StrokeRoundRect(shape, border, new Stroke(1));
                var input = element as IHtmlInputElement;
                if (input?.IsChecked == true)
                {
                    if (type == "checkbox")
                    {
                        dc.DrawLine(new(box.X + side * .2f, box.Y + side * .53f), new(box.X + side * .43f, box.Y + side * .76f), ink, new Stroke(2));
                        dc.DrawLine(new(box.X + side * .43f, box.Y + side * .76f), new(box.X + side * .83f, box.Y + side * .24f), ink, new Stroke(2));
                    }
                    else
                    {
                        var dot = new UiRect(box.X + side * .28f, box.Y + side * .28f, side * .44f, side * .44f);
                        dc.FillEllipse(dot, disabled ? ControlDisabledInk : ControlAccent);
                    }
                }
                return;
            }

            if (name is "progress" or "meter")
            {
                dc.FillRect(controlRect, fill);
                dc.StrokeRect(controlRect, border, new Stroke(1));
                var (value, maximum) = name == "progress" ? ProgressValues(element) : MeterValues(element);
                if (double.IsFinite(value) && double.IsFinite(maximum) && maximum > 0)
                {
                    var fraction = (float)Math.Clamp(value / maximum, 0, 1);
                    var inset = Math.Min(2, Math.Min(controlRect.Width, controlRect.Height) / 4);
                    var track = new UiRect(controlRect.X + inset, controlRect.Y + inset,
                        Math.Max(0, (controlRect.Width - 2 * inset) * fraction), Math.Max(0, controlRect.Height - 2 * inset));
                    if (track.Width > 0 && track.Height > 0)
                        dc.FillRect(track, disabled ? ControlDisabledInk : ControlAccent);
                }
                return;
            }

            if (type == "file")
            {
                PaintFileInput(context, item, controlRect, disabled);
                return;
            }
            if (name != "input" || type != "range")
            {
                if (disabled || item.Background is null) dc.FillRect(controlRect, fill);
                if (item.BorderWidth == 0) dc.StrokeRect(controlRect, border, new Stroke(1));
            }
            var insetX = item.BorderWidth > 0 ? 0f : 2f;
            if (name == "textarea")
            {
                PaintTextArea(context, item, controlRect, disabled);
                return;
            }
            var insetY = (controlRect.Height - (float)MeasureText("Mg", item.TextStyle, context.TextEngine).Height) / 2;

            if (name == "input" && type == "range")
            {
                var (value, min, max) = RangeValues(element);
                var fraction = max > min ? (float)Math.Clamp((value - min) / (max - min), 0, 1) : 0;
                var y = controlRect.Y + controlRect.Height / 2;
                var left = controlRect.X + insetX + 5;
                var right = controlRect.Right - insetX - 5;
                dc.DrawLine(new(left, y), new(right, y), border, new Stroke(3));
                var cx = left + Math.Max(0, right - left) * fraction;
                dc.FillEllipse(new UiRect(cx - 6, y - 6, 12, 12), disabled ? ControlDisabledInk : ControlAccent);
                return;
            }
            if (name == "input" && type == "color")
            {
                var color = ParseControlColor((element as IHtmlInputElement)?.Value ?? element.GetAttribute("value"));
                var swatch = new UiRect(controlRect.X + 3, controlRect.Y + 3,
                    Math.Max(0, controlRect.Width - 6), Math.Max(0, controlRect.Height - 6));
                dc.FillRect(swatch, disabled ? ControlDisabledInk : ToUiColor(color));
                return;
            }

            string? valueText = null;
            var placeholder = false;
            if (name == "input")
            {
                var input = element as IHtmlInputElement;
                valueText = input?.Value ?? element.GetAttribute("value") ?? "";
                if (type == "password") valueText = new string('•', Math.Min(valueText.Length, 256));
                if (type == "date")
                {
                    var zh = ChineseControlLabels(element);
                    if (valueText.Length == 0) valueText = zh ? "年/月/日" : "mm/dd/yyyy";
                    else if (DateOnly.TryParseExact(valueText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                        valueText = date.ToString(zh ? "yyyy/MM/dd" : "MM/dd/yyyy", CultureInfo.InvariantCulture);
                    var side = Math.Min(controlRect.Height, (float)item.TextStyle.FontSize) * .8f;
                    PaintCalendar(dc, new(controlRect.Right - side - 1, controlRect.Y + (controlRect.Height - side) / 2, side, side), ink);
                    dc.ClipRect(new UiRect(controlRect.X, controlRect.Y, Math.Max(0, controlRect.Width - side - 4), controlRect.Height));
                }
                if (valueText.Length == 0)
                {
                    valueText = element.GetAttribute("placeholder");
                    placeholder = valueText is { Length: > 0 };
                }
            }
            else if (name == "select")
            {
                var select = element as IHtmlSelectElement;
                if (select is not null && (element.HasAttribute("multiple") || int.TryParse(element.GetAttribute("size"), out var rows) && rows > 1))
                {
                    PaintListBox(context, item, controlRect, disabled);
                    return;
                }
                valueText = select?.Options.FirstOrDefault(option => option.IsSelected)?.TextContent.Trim() ?? "";
                if (valueText.Length == 0) valueText = element.TextContent.Trim();
            }

            if (valueText is { Length: > 0 })
            {
                if (valueText.Length > 2048) valueText = valueText[..2048];
                var style = item.TextStyle with { Color = placeholder ? HtmlColor.FromRgb(135, 142, 153) : item.TextStyle.Color };
                if (disabled) style = style with { Color = HtmlColor.FromRgb(145, 151, 160) };
                var textRect = new UiRect(controlRect.X + insetX, controlRect.Y + insetY,
                    Math.Max(0, controlRect.Width - insetX * 2 - (name == "select" ? 14 : 0)),
                    Math.Max(0, controlRect.Height - insetY * 2));
                PaintText(context, valueText, style, textRect);
            }
            if (name == "select")
            {
                var cx = controlRect.Right - 9;
                var cy = controlRect.Y + controlRect.Height / 2 - 1;
                dc.DrawLine(new(cx - 3, cy), new(cx, cy + 3), border, new Stroke(1.5f));
                dc.DrawLine(new(cx, cy + 3), new(cx + 3, cy), border, new Stroke(1.5f));
            }
        }
        finally { dc.Restore(); }
    }

    private static bool ChineseControlLabels(IElement element)
    {
        var language = element.Closest("[lang]")?.GetAttribute("lang") ?? CultureInfo.CurrentUICulture.Name;
        return language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
    }

    private static void PaintCalendar(DrawingContext dc, UiRect box, Color ink)
    {
        if (box.Width < 4) return;
        var step = box.Width / 4;
        var stroke = new Stroke(1);
        dc.StrokeRoundRect(new RoundRect(box, 1.5f), ink, stroke);
        dc.DrawLine(new(box.X, box.Y + step), new(box.Right, box.Y + step), ink, stroke);
        for (var col = 1; col <= 3; col++)
            for (var row = 2; row <= 3; row++)
                dc.FillRect(new UiRect(box.X + step * col - .5f, box.Y + step * row - .5f, 1, 1), ink);
    }

    private void PaintFileInput(DrawingSurfacePaintContext context, HtmlDrawItem item, UiRect box, bool disabled)
    {
        var dc = context.DrawingContext;
        var zh = ChineseControlLabels(item.Element);
        var caption = zh ? "选择文件" : item.Element.HasAttribute("multiple") ? "Choose Files" : "Choose File";
        var style = disabled ? item.TextStyle with { Color = HtmlColor.FromRgb(145, 151, 160) } : item.TextStyle;
        var size = MeasureText(caption, style, context.TextEngine);
        var width = (float)Math.Ceiling(size.Width) + 16;
        var button = new RoundRect(new UiRect(box.X + .5f, box.Y + .5f, width - 1, Math.Max(0, box.Height - 1)), 2);
        dc.FillRoundRect(button, disabled ? ControlDisabledFill : Color.FromRgb(239, 239, 239));
        dc.StrokeRoundRect(button, disabled ? ControlDisabledInk : Color.FromRgb(118, 118, 118), new Stroke(1));
        var y = box.Y + (box.Height - (float)size.Height) / 2;
        PaintText(context, caption, style, new(box.X + 8, y, width - 16, box.Height));
        if (width + 4 >= box.Width) return;
        // Never echo a value attribute or a path into the filename label.
        var files = (item.Element as IHtmlInputElement)?.Files;
        var status = files?.Length switch
        {
            1 => files[0].Name,
            > 1 => zh ? $"已选择 {files.Length} 个文件" : $"{files.Length} files",
            _ => zh ? "未选择文件" : "No file chosen"
        };
        PaintText(context, status[..Math.Min(2048, status.Length)], style, new(box.X + width + 4, y, box.Width - width - 4, box.Height));
    }

    private void PaintTextArea(DrawingSurfacePaintContext context, HtmlDrawItem item, UiRect box, bool disabled)
    {
        var dc = context.DrawingContext;
        var element = item.Element;
        var css = _page.GetComputedStyle(element);
        var value = (element as IHtmlTextAreaElement)?.Value ?? element.TextContent;
        var placeholder = value.Length == 0;
        if (placeholder) value = element.GetAttribute("placeholder") ?? "";
        if (value.Length > 0)
        {
            var style = item.TextStyle;
            var line = item.ControlRowHeight;
            var noWrap = string.Equals(element.GetAttribute("wrap"), "off", StringComparison.OrdinalIgnoreCase);
            var paragraph = new ParagraphStyle
            {
                WhiteSpace = noWrap ? WhiteSpace.Pre : WhiteSpace.PreWrap,
                OverflowWrap = OverflowWrap.BreakWord,
                LineHeight = LineHeight.Pixels((float)(line > 0 ? line : Math.Max(1, Math.Round(style.FontSize * 1.125)))),
                TextStyle = new TextStyle
                {
                    FontFamilies = style.FontFamily is { Length: > 0 } family ? [family] : [],
                    FontSize = Math.Clamp((float)style.FontSize, 1, TextStyle.MaxFontSize),
                    FontWeight = style.Bold ? FontWeight.Bold : FontWeight.Normal,
                    FontStyle = style.Italic ? FontStyle.Italic : FontStyle.Normal,
                    Color = disabled ? ControlDisabledInk : placeholder ? Color.FromRgb(135, 142, 153) : ToUiColor(style.Color)
                }
            };
            value = value[..Math.Min(2048, value.Length)];
            var layout = context.TextEngine.CreateLayout(value, paragraph, box.Width);
            if (layout.Height > box.Height + .5f && box.Width > HtmlScrollRegion.BarSize)
            {
                var width = box.Width - HtmlScrollRegion.BarSize;
                layout.Layout(width);
                PaintScrollBar(dc, new(box.X + width, box.Y, HtmlScrollRegion.BarSize, box.Height), true, layout.Height);
                dc.Save();
                try
                {
                    dc.ClipRect(new UiRect(box.X, box.Y, width, box.Height));
                    layout.PaintDirect(dc, new UiPoint(box.X, box.Y));
                }
                finally { dc.Restore(); }
            }
            else layout.PaintDirect(dc, new UiPoint(box.X, box.Y));
        }
        if (css.GetValueOrDefault("resize") != "none" && box.Width >= 7 && box.Height >= 7)
            for (var size = 3; size <= 6; size += 3)
                dc.DrawLine(new(box.Right - size, box.Bottom), new(box.Right, box.Bottom - size), ControlBorder, new Stroke(1));
    }

    private void PaintListBox(DrawingSurfacePaintContext context, HtmlDrawItem item, UiRect box, bool disabled)
    {
        var dc = context.DrawingContext;
        var bar = Math.Min(HtmlScrollRegion.BarSize, box.Width);
        var width = box.Width - bar;
        // Reuse intrinsic row metrics, including any taller fallback fonts in option labels.
        var rowHeight = item.ControlRowHeight > 0 ? item.ControlRowHeight : Math.Round(item.TextStyle.FontSize * 1.125) + 2;
        var count = 0;
        dc.Save();
        try
        {
            dc.ClipRect(new UiRect(box.X, box.Y, width, box.Height));
            foreach (var option in item.Element.QuerySelectorAll("option, optgroup"))
            {
                if (option.HasAttribute("hidden") || option.ParentElement is { LocalName: "optgroup" } group && group.HasAttribute("hidden")) continue;
                var y = box.Y + (float)(count++ * rowHeight);
                if (y >= box.Bottom) continue;
                var selected = option is IHtmlOptionElement { IsSelected: true };
                if (selected) dc.FillRect(new UiRect(box.X, y, width, (float)rowHeight), disabled ? ControlDisabledFill : Color.FromRgb(118, 118, 118));
                var heading = option.LocalName == "optgroup";
                var style = item.TextStyle with { Bold = heading || item.TextStyle.Bold };
                if (selected && !disabled) style = style with { Color = HtmlColor.FromRgb(255, 255, 255) };
                var label = option.GetAttribute("label");
                if (string.IsNullOrEmpty(label)) label = heading ? "" : option.TextContent.Trim();
                var indent = option.ParentElement?.LocalName == "optgroup" ? (float)style.FontSize : 0;
                PaintText(context, label[..Math.Min(2048, label.Length)], style, new(box.X + 2 + indent, y + 1, width, (float)rowHeight));
            }
        }
        finally { dc.Restore(); }
        PaintScrollBar(dc, new(box.Right - bar, box.Y, bar, box.Height), true, Math.Max(box.Height, count * rowHeight));
    }

    private static bool IsControlDisabled(IElement element)
    {
        if (element.HasAttribute("disabled")) return true;
        for (var ancestor = element.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
        {
            if (ancestor.LocalName != "fieldset" || !ancestor.HasAttribute("disabled")) continue;
            var legend = ancestor.Children.FirstOrDefault(child => child.LocalName == "legend");
            if (legend is null || !legend.Contains(element)) return true;
        }
        return false;
    }

    private static (double Value, double Max) ProgressValues(IElement element)
    {
        var max = ReadNumber(element.GetAttribute("max"), 1);
        var value = element.HasAttribute("value") ? ReadNumber(element.GetAttribute("value"), 0) : double.NaN;
        return (value, max);
    }

    private static (double Value, double Max) MeterValues(IElement element) =>
        (ReadNumber(element.GetAttribute("value"), 0), ReadNumber(element.GetAttribute("max"), 1));

    private static (double Value, double Min, double Max) RangeValues(IElement element)
    {
        var min = ReadNumber(element.GetAttribute("min"), 0);
        var max = ReadNumber(element.GetAttribute("max"), 100);
        return (ReadNumber((element as IHtmlInputElement)?.Value ?? element.GetAttribute("value"), min), min, max);
    }

    private static double ReadNumber(string? value, double fallback) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed) ? parsed : fallback;

    private static HtmlColor ParseControlColor(string? value)
    {
        if (value is { Length: 7 } && value[0] == '#' &&
            byte.TryParse(value.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
            byte.TryParse(value.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
            byte.TryParse(value.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            return HtmlColor.FromRgb(r, g, b);
        return HtmlColor.FromRgb(0, 0, 0);
    }
}
