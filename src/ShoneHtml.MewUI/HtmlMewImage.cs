using Aprillz.MewUI;

namespace ShoneHtml;

internal static class HtmlMewImage
{
    internal static ImageSource CreateImageSource(HtmlRendererPixels pixels)
    {
        if (pixels.Width is <= 0 or > 4096 || pixels.Height is <= 0 or > 4096 ||
            pixels.Rgba is null || pixels.Rgba.Length != (long)pixels.Width * pixels.Height * 4 || pixels.Rgba.Length > 10 * 1024 * 1024)
            throw new InvalidDataException("Invalid image snapshot.");
        var bgra = (byte[])pixels.Rgba.Clone();
        for (var index = 0; index < bgra.Length; index += 4)
            (bgra[index], bgra[index + 2]) = (bgra[index + 2], bgra[index]);
        return ImageSource.FromBgraPixels(pixels.Width, pixels.Height, bgra, true);
    }
}
