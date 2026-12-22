using Meziantou.Framework.Imaging;

namespace ShoneHtml;

// Only AVIF reaches this codec. Do not enable other formats (notably JPEG XL)
// just because this library can decode them.
internal static class HtmlAvifDecoder
{
    private static readonly ImageIdentifyOptions IdentifyOptions = new()
    {
        Configuration = CreateConfiguration(HtmlRaster.MaximumImagePixels)
    };

    private static ImageConfiguration CreateConfiguration(long pixels) => new()
    {
        Limits = new()
        {
            MaxWidth = HtmlRaster.MaximumImageDimension,
            MaxHeight = HtmlRaster.MaximumImageDimension,
            MaxFramePixels = pixels,
            MaxTotalPixels = pixels,
            MaxFrames = 1
        }
    };

    internal static long GetPixelCount(ReadOnlySpan<byte> bytes)
    {
        try
        {
            var info = Image.Identify(bytes, IdentifyOptions);
            return info.Format == ImageFormat.Avif && info.FrameCount is not > 1 ? (long)info.Width * info.Height : 0;
        }
        catch (ImageException) { return 0; }
    }

    internal static HtmlDecodedImage? Open(ReadOnlySpan<byte> bytes, long pixelCount, CancellationToken token, out bool exceededBudget)
    {
        exceededBudget = false;
        if (pixelCount <= 0) return null;
        try
        {
            // Enforce the already reserved canvas size again on the AV1 bitstream.
            var options = new ImageDecodeOptions { Configuration = CreateConfiguration(pixelCount) };
            using var image = Image.Load<Rgba32>(bytes, options, token);
            if ((long)image.Width * image.Height != pixelCount) return null;
            var rgba = new byte[checked((int)pixelCount * 4)];
            image.Frames[0].CopyPixelBytesTo(rgba);
            return new(new(image.Width, image.Height, rgba));
        }
        catch (ImageException error)
        {
            exceededBudget = error is ImageResourceLimitException;
            return null;
        }
    }
}
