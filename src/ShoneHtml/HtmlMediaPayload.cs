using System.Buffers.Binary;

namespace ShoneHtml;

internal static class HtmlMediaPayload
{
    // Content-Type alone is not safe: a decoder may sniff a mislabeled playlist.
    internal static bool IsStandalone(string contentType, ReadOnlySpan<byte> data) =>
        contentType.Split(';', 2)[0].Trim().ToLowerInvariant() switch
        {
            "audio/wav" or "audio/x-wav" => data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WAVE"u8),
            "audio/mpeg" => data.Length >= 4 && (data.StartsWith("ID3"u8) || (data[0] == 0xff && (data[1] & 0xe6) is 0xe2 or 0xe4 or 0xe6)),
            "audio/aac" => data.Length >= 7 && data[0] == 0xff && (data[1] & 0xf6) == 0xf0,
            "audio/flac" => data.StartsWith("fLaC"u8),
            "audio/ogg" or "video/ogg" => data.StartsWith("OggS\0"u8),
            "audio/webm" or "video/webm" => data.StartsWith(new byte[] { 0x1a, 0x45, 0xdf, 0xa3 }),
            "audio/mp4" or "video/mp4" or "video/quicktime" => SelfContainedMp4(data),
            _ => false
        };

    private static bool SelfContainedMp4(ReadOnlySpan<byte> data)
    {
        // ISO BMFF can reference external files through dref. Only self-contained
        // URL entries are accepted. Legacy QuickTime reference/compressed movies
        // are not supported. This is a container gate, not a codec validator.
        var budget = 16_384;
        var fileType = false;
        var movie = false;
        while (!data.IsEmpty)
        {
            if (!ReadBox(ref data, ref budget, out var kind, out var payload)) return false;
            if (kind.SequenceEqual("ftyp"u8)) fileType = true;
            if (kind.SequenceEqual("moov"u8))
            {
                if (movie || !InspectMovie(payload, 0, ref budget)) return false;
                movie = true;
            }
            else if (ReferenceBox(kind)) return false;
        }
        return fileType && movie;
    }

    private static bool InspectMovie(ReadOnlySpan<byte> data, int depth, ref int budget)
    {
        while (!data.IsEmpty)
        {
            if (!ReadBox(ref data, ref budget, out var kind, out var payload) || ReferenceBox(kind)) return false;
            if (kind.SequenceEqual("dref"u8))
            {
                if (payload.Length < 8 || BinaryPrimitives.ReadUInt32BigEndian(payload) != 0) return false;
                var count = BinaryPrimitives.ReadUInt32BigEndian(payload[4..]);
                var entries = payload[8..];
                for (var i = 0u; i < count; i++)
                    if (!ReadBox(ref entries, ref budget, out var entryType, out var flags) || !entryType.SequenceEqual("url "u8) ||
                        flags.Length != 4 || BinaryPrimitives.ReadUInt32BigEndian(flags) != 1) return false;
                if (!entries.IsEmpty) return false;
            }
            else if (kind.SequenceEqual("trak"u8) || kind.SequenceEqual("mdia"u8) || kind.SequenceEqual("minf"u8) || kind.SequenceEqual("dinf"u8))
            {
                if (depth >= 4 || !InspectMovie(payload, depth + 1, ref budget)) return false;
            }
        }
        return true;
    }

    private static bool ReferenceBox(ReadOnlySpan<byte> kind) => kind.SequenceEqual("rmra"u8) || kind.SequenceEqual("rmda"u8) ||
        kind.SequenceEqual("rdrf"u8) || kind.SequenceEqual("cmov"u8);

    private static bool ReadBox(ref ReadOnlySpan<byte> data, ref int budget, out ReadOnlySpan<byte> kind, out ReadOnlySpan<byte> payload)
    {
        kind = payload = default;
        if (--budget < 0 || data.Length < 8) return false;
        var header = 8;
        ulong size = BinaryPrimitives.ReadUInt32BigEndian(data);
        if (size == 1)
        {
            header = 16;
            if (data.Length < header) return false;
            size = BinaryPrimitives.ReadUInt64BigEndian(data[8..]);
        }
        else if (size == 0) size = (ulong)data.Length;
        if (size < (ulong)header || size > (ulong)data.Length) return false;
        kind = data[4..8];
        payload = data[header..(int)size];
        data = data[(int)size..];
        return true;
    }
}
