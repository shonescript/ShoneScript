namespace ShoneHtml;

internal sealed record CssOutline(CssLength Width, HtmlBorderStyle Style, HtmlColor? Color, CssLength Offset);
internal readonly record struct CssShadow(CssLength X, CssLength Y, CssLength Blur, CssLength Spread, HtmlColor? Color, bool Inset);

internal sealed partial class HtmlStyles
{
    private static readonly CssOutline DefaultOutline = new(new(3), HtmlBorderStyle.None, null, default);

    private static void ApplyOutline(ref HtmlStyle style, string name, string value, CssOutline? parent)
    {
        var current = style.Outline ?? DefaultOutline;
        var reset = value is "inherit" or "initial" or "unset";
        var basis = value == "inherit" ? parent ?? DefaultOutline : DefaultOutline;
        style.Outline = name switch
        {
            "outline" when reset => basis with { Offset = current.Offset },
            "outline" when TryBorder(value, out var width, out _, out var color, out var kind) => new(width, kind, color, current.Offset),
            "outline-style" when reset => current with { Style = basis.Style },
            "outline-style" when TryBorderStyleKind(value, out var kind) => current with { Style = kind },
            "outline-width" when reset => current with { Width = basis.Width },
            "outline-width" when TryBorderWidth(value, out var width) => current with { Width = width },
            "outline-color" when reset => current with { Color = basis.Color },
            "outline-color" when value == "currentcolor" => current with { Color = null },
            "outline-color" when TryColor(value, out var color) => current with { Color = color },
            "outline-offset" when reset => current with { Offset = basis.Offset },
            "outline-offset" when TryLength(value, true, out var offset) && offset.Unit is not (CssUnit.Auto or CssUnit.Percent) => current with { Offset = offset },
            _ => style.Outline
        };
    }

    private static CssShadow[]? ParseBoxShadows(string value)
    {
        var layers = CssTokens(value, ",");
        if (layers.Count is 0 or > 32) return null;
        var shadows = new CssShadow[layers.Count];
        Span<CssLength> lengths = stackalloc CssLength[4];
        for (var i = 0; i < layers.Count; i++)
        {
            lengths.Clear();
            var count = 0;
            var inset = false;
            var hasColor = false;
            HtmlColor? color = null;
            foreach (var token in CssTokens(layers[i]))
            {
                if (!inset && token == "inset") inset = true;
                else if (count < 4 && TryLength(token, count != 2, out var length) && length.Unit is not (CssUnit.Auto or CssUnit.Percent))
                    lengths[count++] = length;
                else if (!hasColor && token == "currentcolor") hasColor = true;
                else if (!hasColor && TryColor(token, out var ink)) { color = ink; hasColor = true; }
                else return null;
            }
            if (count < 2) return null;
            shadows[i] = new(lengths[0], lengths[1], lengths[2], lengths[3], color, inset);
        }
        return shadows;
    }
}
