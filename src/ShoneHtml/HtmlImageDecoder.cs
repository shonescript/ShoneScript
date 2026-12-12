using System.Buffers.Binary;
using Sdcb.SimdCodecs.Webp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace ShoneHtml;

internal static class HtmlImageDecoder
{
    internal static HtmlRendererPixels? Decode(ReadOnlySpan<byte> bytes, CancellationToken token = default)
    {
        var count = HtmlRaster.GetPixelCount(bytes);
        if (count == 0) return null;
        token.ThrowIfCancellationRequested();
        try
        {
            if (HtmlRaster.IsWebp(bytes))
            {
                if (!HtmlRaster.TryGetWebpSize(bytes, out var webpWidth, out var webpHeight)) return null;
                var webpRgba = new byte[checked((int)count * 4)];
                WebpDecoder.DecodeTo(bytes, webpRgba, cancellationToken: token);
                return new(webpWidth, webpHeight, webpRgba);
            }

            var source = HtmlRaster.IsPng(bytes) ? NormalizePngCrc(bytes) : bytes.ToArray();
            using var image = Image.Load<Rgba32>(source);
            var width = image.Width;
            var height = image.Height;
            if (width is <= 0 or > 4096 || height is <= 0 or > 4096 || (long)width * height != count)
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
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or InvalidDataException or NotSupportedException or ImageFormatException or UnknownImageFormatException)
        {
            return null;
        }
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
