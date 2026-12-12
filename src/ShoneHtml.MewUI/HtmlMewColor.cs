using Aprillz.MewUI;

namespace ShoneHtml;

internal static class HtmlMewColor
{
    internal static Color ToMew(this HtmlColor color) => Color.FromArgb(color.A, color.R, color.G, color.B);
    internal static Color? ToMew(this HtmlColor? color) => color is { } value ? value.ToMew() : null;
}
