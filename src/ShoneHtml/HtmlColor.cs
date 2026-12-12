global using Color = ShoneHtml.HtmlColor;

namespace ShoneHtml;

/// <summary>An immutable platform-neutral RGBA color snapshot.</summary>
public readonly record struct HtmlColor(byte A, byte R, byte G, byte B)
{
    public static HtmlColor FromRgb(byte r, byte g, byte b) => new(255, r, g, b);
    public static HtmlColor FromArgb(byte a, byte r, byte g, byte b) => new(a, r, g, b);
    public bool IsTransparent => A == 0;
}
