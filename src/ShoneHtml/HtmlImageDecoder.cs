using System.Buffers.Binary;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Svg;
using Sdcb.SimdCodecs.Webp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using RasterImage = SixLabors.ImageSharp.Image;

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
        var count = HtmlRaster.GetPixelCount(bytes);
        if (count > maximumPixels || maximumPixels <= 0) return null;
        token.ThrowIfCancellationRequested();
        try
        {
            if (count == 0)
            {
                return string.Equals(contentType?.Split(';', 2)[0].Trim(), "image/svg+xml", StringComparison.OrdinalIgnoreCase)
                    ? DecodeSvg(bytes, token, maximumPixels) : null;
            }

            if (HtmlRaster.IsWebp(bytes))
            {
                if (!HtmlRaster.TryGetWebpSize(bytes, out var webpWidth, out var webpHeight)) return null;
                var webpRgba = new byte[checked((int)count * 4)];
                WebpDecoder.DecodeTo(bytes, webpRgba, cancellationToken: token);
                return new(webpWidth, webpHeight, webpRgba);
            }

            var source = HtmlRaster.IsPng(bytes) ? NormalizePngCrc(bytes) : bytes.ToArray();
            using var image = RasterImage.Load<Rgba32>(source);
            var width = image.Width;
            var height = image.Height;
            var maxDimension = HtmlRaster.IsPng(bytes) ? HtmlRaster.MaximumPngDimension : HtmlRaster.MaximumImageDimension;
            if (width <= 0 || width > maxDimension || height <= 0 || height > maxDimension ||
                (long)width * height != count)
                return null;
            token.ThrowIfCancellationRequested();
            var pixels = new Rgba32[checked(width * height)];
            image.CopyPixelDataTo(pixels);
            var rgba = new byte[pixels.Length * 4];
            for (var index = 0; index < pixels.Length; index++)
            {
                var pixel = pixels[index];
                var offset = index * 4;
                rgba[offset] = pixel.R;
                rgba[offset + 1] = pixel.G;
                rgba[offset + 2] = pixel.B;
                rgba[offset + 3] = pixel.A;
            }
            return new(width, height, rgba);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or InvalidDataException or
            NotSupportedException or ImageFormatException or UnknownImageFormatException or SvgParseException)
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
