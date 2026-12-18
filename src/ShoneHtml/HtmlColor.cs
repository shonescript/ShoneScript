global using Color = ShoneHtml.HtmlColor;
using AwAUI.Css.Values;

namespace ShoneHtml;

/// <summary>An immutable platform-neutral RGBA color snapshot.</summary>
public readonly record struct HtmlColor(byte A, byte R, byte G, byte B)
{
    public static HtmlColor FromRgb(byte r, byte g, byte b) => new(255, r, g, b);
    public static HtmlColor FromArgb(byte a, byte r, byte g, byte b) => new(a, r, g, b);
    public bool IsTransparent => A == 0;

    // Keep the entire expression in CSS color space (including nested mixes and
    // premultiplied alpha) until the final conversion to the renderer's RGBA8.
    internal static bool TryCssColor(ReadOnlySpan<char> value, HtmlColor? current, out HtmlColor color)
    {
        color = default;
        if (value.Length is 0 or > 4096) return false;
        // CSS tokenization recovers unclosed functions at EOF. Feature queries
        // and the lightweight declaration parser must not accept truncated input.
        var depth = 0;
        foreach (var ch in value)
        {
            if (ch == '(' && ++depth > 32) return false;
            if (ch == ')' && --depth < 0) return false;
        }
        if (depth != 0 || !CssColorParser.TryParse(value.ToString(), out var parsed)) return false;
        var srgb = parsed.Value;
        if (parsed.DependsOnCurrentColor)
        {
            if (current is not { } ink) return false;
            srgb = parsed.Resolve(AwAUI.Color.FromRgba(ink.R, ink.G, ink.B, ink.A));
        }
        static byte Channel(float value) => (byte)MathF.Round(Math.Clamp(value, 0, 1) * 255);
        color = FromArgb(Channel(srgb.A), Channel(srgb.R), Channel(srgb.G), Channel(srgb.B));
        return true;
    }
}
