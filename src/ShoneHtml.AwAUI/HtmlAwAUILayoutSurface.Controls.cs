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

            if (name != "input" || type != "range")
            {
                if (disabled || item.Background is null) dc.FillRect(controlRect, fill);
                if (item.BorderWidth == 0) dc.StrokeRect(controlRect, border, new Stroke(1));
            }
            var insetX = item.BorderWidth > 0 ? 0f : 2f;
            var insetY = name == "textarea" ? 0f : (controlRect.Height - (float)MeasureText("Mg", item.TextStyle, context.TextEngine).Height) / 2;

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
                if (valueText.Length == 0)
                {
                    valueText = element.GetAttribute("placeholder");
                    placeholder = valueText is { Length: > 0 };
                }
            }
            else if (name == "textarea")
                valueText = (element as IHtmlTextAreaElement)?.Value ?? element.TextContent;
            else if (name == "select")
            {
                var select = element as IHtmlSelectElement;
                if (select is not null && (element.HasAttribute("multiple") || int.TryParse(element.GetAttribute("size"), out var rows) && rows > 1))
                {
                    var rowHeight = Math.Max(1, (float)item.TextStyle.FontSize * 1.5f);
                    var top = controlRect.Y;
                    foreach (var option in select.Options)
                    {
                        if (top >= controlRect.Bottom) break;
                        var row = new UiRect(controlRect.X, top, controlRect.Width, rowHeight);
                        if (option.IsSelected) dc.FillRect(row, disabled ? ControlDisabledFill : Color.FromRgb(206, 206, 206));
                        var label = option.TextContent.Trim();
                        PaintText(context, label[..Math.Min(2048, label.Length)], item.TextStyle, row);
                        top += rowHeight;
                    }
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
