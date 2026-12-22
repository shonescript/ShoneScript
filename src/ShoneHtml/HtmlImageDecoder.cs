using System.Buffers.Binary;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Svg;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;
using CodecPixelFormat = Sdcb.SimdCodecs.Abstractions.PixelFormat;

namespace ShoneHtml;

internal static class HtmlImageDecoder
{
    private static readonly SvgParseOptions SvgOptions = new()
    {
        MaxDepth = 96,
        MaxElements = 20_000,
        MaxRenderNodes = 20_000,
        MaxPathSegments = 200_000,
        MaxFlattenedPoints = 500_000
    };

    internal static HtmlRendererPixels? Decode(ReadOnlySpan<byte> bytes, CancellationToken token = default,
        string? contentType = null, long maximumPixels = HtmlRaster.MaximumImagePixels)
    {
        using var decoded = Open(bytes, token, contentType, maximumPixels, out _);
        return decoded?.Pixels;
    }

    internal static HtmlDecodedImage? Open(ReadOnlySpan<byte> bytes, CancellationToken token, string? contentType,
        long maximumPixels, out bool exceededBudget)
    {
        exceededBudget = false;
        token.ThrowIfCancellationRequested();
        var pixelCount = HtmlRaster.GetPixelCount(bytes);
        if (maximumPixels <= 0 || pixelCount > maximumPixels)
        {
            exceededBudget = true;
            return null;
        }
        try
        {
            var format = ImageCodecs.DetectFormat(bytes);
            if (format == ImageFormat.Avif)
                return HtmlAvifDecoder.Open(bytes, pixelCount, token, out exceededBudget);
            if (format == ImageFormat.Unknown)
                return string.Equals(contentType?.Split(';', 2)[0].Trim(), "image/svg+xml", StringComparison.OrdinalIgnoreCase)
                    && DecodeSvg(bytes, token, maximumPixels) is { } svg ? new(svg) : null;

            var source = format == ImageFormat.Png ? NormalizePngCrc(bytes) : bytes.ToArray();
            if (!ImageCodecs.TryReadInfo(source, out var info)) return null;
            var width = info.Width;
            var height = info.Height;
            var maxDimension = format == ImageFormat.Png ? HtmlRaster.MaximumPngDimension : HtmlRaster.MaximumImageDimension;
            var decodedPixelCount = (long)width * height;
            if (width <= 0 || width > maxDimension || height <= 0 || height > maxDimension ||
                decodedPixelCount > HtmlRaster.MaximumImagePixels || decodedPixelCount > maximumPixels ||
                pixelCount != 0 && pixelCount != decodedPixelCount)
                return null;

            if (info.FrameCount > 1 || format == ImageFormat.Webp && source.Length >= 21 &&
                source.AsSpan(12, 4).SequenceEqual("VP8X"u8) && (source[20] & 2) != 0)
            {
                // Other multi-frame containers are pages/icons, not timed images.
                if (format is not (ImageFormat.Gif or ImageFormat.Png or ImageFormat.Webp)) return null;
                return HtmlImageAnimation.Open(source, info, token, out exceededBudget);
            }

            using var decoded = ImageCodecs.Decode(source, CodecPixelFormat.Rgba32, cancellationToken: token);
            return new(new(decoded.Width, decoded.Height, decoded.Pixels.ToArray()));
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or InvalidDataException or
            NotSupportedException or OverflowException or SvgParseException)
        {
            return null;
        }
    }

    private static HtmlRendererPixels? DecodeSvg(ReadOnlySpan<byte> bytes, CancellationToken token, long maximumPixels)
    {
        // Static image parsing uses no external image resolver or text renderer.
        var svg = SvgDocument.Parse(bytes, SvgOptions);
        var size = svg.IntrinsicSize;
        if (svg.IsEmpty || !(size.Width > 0 && size.Width <= HtmlRaster.MaximumImageDimension &&
            size.Height > 0 && size.Height <= HtmlRaster.MaximumImageDimension)) return null;
        var width = (int)MathF.Ceiling(size.Width);
        var height = (int)MathF.Ceiling(size.Height);
        if ((long)width * height > Math.Min(maximumPixels, HtmlRaster.MaximumImagePixels)) return null;

        token.ThrowIfCancellationRequested();
        var displayList = svg.ToDisplayList(new Rect(0, 0, width, height));
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(width, height), scale: 1);
        target.Render(displayList, new RenderOptions(AwAUI.Color.Transparent));
        token.ThrowIfCancellationRequested();
        return new(width, height, target.Bitmap.ToRgbaUnpremultiplied()) { Svg = svg.HasViewBox ? svg : null };
    }

    private static byte[] NormalizePngCrc(ReadOnlySpan<byte> source)
    {
        var bytes = source.ToArray();
        for (var offset = 8; offset + 12 <= bytes.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(offset));
            if (length < 0 || offset > bytes.Length - 12 - length) break;
            var typeOffset = offset + 4;
            var dataOffset = offset + 8;
            var crcOffset = dataOffset + length;
            var crc = 0xffffffffu;
            for (var i = typeOffset; i < crcOffset; i++)
            {
                crc ^= bytes[i];
                for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ (0xedb88320u & (uint)-(int)(crc & 1));
            }
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(crcOffset), ~crc);
            offset = crcOffset + 4;
            if (bytes.AsSpan(typeOffset, 4).SequenceEqual("IEND"u8)) break;
        }
        return bytes;
    }
}
