using System.Buffers.Binary;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;

namespace ShoneHtml;

internal static class HtmlRaster
{
    internal const int MaximumImageDimension = 4096;
    // PNG sprite sheets can exceed 4096 on one axis. Keep the same decoded pixel budget.
    internal const int MaximumPngDimension = 8192;
    internal const int MaximumImagePixels = 8_000_000;

    private static ReadOnlySpan<byte> PngHeader => [137, 80, 78, 71, 13, 10, 26, 10];

    internal static bool IsPng(ReadOnlySpan<byte> bytes) => bytes.StartsWith(PngHeader);

    internal static bool HasSignature(ReadOnlySpan<byte> bytes) =>
        ImageCodecs.CanDecode(bytes) || ImageCodecs.DetectFormat(bytes) == ImageFormat.Avif;

    internal static long GetPixelCount(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> pngHeader = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82];
        if (bytes.Length >= 24 && bytes.StartsWith(pngHeader))
        {
            var pngWidth = BinaryPrimitives.ReadInt32BigEndian(bytes[16..]);
            var pngHeight = BinaryPrimitives.ReadInt32BigEndian(bytes[20..]);
            return pngWidth is > 0 and <= MaximumPngDimension && pngHeight is > 0 and <= MaximumPngDimension &&
                pngWidth * pngHeight <= MaximumImagePixels ? pngWidth * pngHeight : 0;
        }
        if (bytes.Length >= 13 && (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8)))
            return CountPixels(BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]), BinaryPrimitives.ReadUInt16LittleEndian(bytes[8..]));
        if (ImageCodecs.TryReadInfo(bytes, out var info))
        {
            var width = info.Width;
            var height = info.Height;
            if (info.Format == ImageFormat.Png && width is > 0 and <= MaximumPngDimension &&
                height is > 0 and <= MaximumPngDimension && (long)width * height <= MaximumImagePixels)
                return (long)width * height;
            return CountPixels(width, height);
        }
        if (ImageCodecs.DetectFormat(bytes) == ImageFormat.Avif)
            return HtmlAvifDecoder.GetPixelCount(bytes);
        if (bytes.Length >= 26 && bytes.StartsWith("BM"u8) && BinaryPrimitives.ReadInt32LittleEndian(bytes[14..]) >= 40)
            return CountPixels(BinaryPrimitives.ReadInt32LittleEndian(bytes[18..]), Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(bytes[22..])));
        if (bytes.Length < 4 || bytes[0] != 0xff || bytes[1] != 0xd8)
            return 0;

        for (var offset = 2; offset + 4 <= bytes.Length;)
        {
            if (bytes[offset++] != 0xff)
                return 0;
            while (offset < bytes.Length && bytes[offset] == 0xff)
                offset++;
            if (offset + 3 > bytes.Length)
                return 0;
            var marker = bytes[offset++];
            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[offset..]);
            if (length < 2 || length > bytes.Length - offset || marker is 0xda or 0xd9)
                return 0;
            if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc))
                return length < 8 ? 0 : CountPixels(BinaryPrimitives.ReadUInt16BigEndian(bytes[(offset + 5)..]),
                    BinaryPrimitives.ReadUInt16BigEndian(bytes[(offset + 3)..]));
            offset += length;
        }
        return 0;
    }

    private static long CountPixels(long width, long height) =>
        width is > 0 and <= MaximumImageDimension && height is > 0 and <= MaximumImageDimension &&
        width * height <= MaximumImagePixels ? width * height : 0;
}
