using System.Buffers;
using System.Buffers.Text;
using System.Text.Unicode;

namespace ShoneHtml;

internal static class HtmlDataUrl
{
    internal static bool TryDecodePayload(ReadOnlySpan<char> text, int maxBytes, out byte[] bytes)
    {
        bytes = [];
        if (text.Length > 3L * maxBytes) return false;
        var buffer = new byte[(int)Math.Min(maxBytes, 3L * text.Length)];
        var written = 0;
        while (!text.IsEmpty)
        {
            var escape = text.IndexOf('%');
            var literal = escape < 0 ? text : text[..escape];
            if (Utf8.FromUtf16(literal, buffer.AsSpan(written), out _, out var count,
                replaceInvalidSequences: false) != OperationStatus.Done) return false;
            written += count;
            if (escape < 0) break;
            if (written == buffer.Length || !TryDecodeEscape(text[escape..], out buffer[written])) return false;
            written++;
            text = text[(escape + 3)..];
        }
        Array.Resize(ref buffer, written);
        bytes = buffer;
        return true;
    }

    // Both entry points accept the original URL payload (without its fragment).
    // Percent-decode before forgiving-base64, discarding only WHATWG ASCII whitespace.
    internal static bool TryDecodeBase64(ReadOnlySpan<char> text, int maxBytes, out byte[] bytes)
    {
        bytes = [];
        if (maxBytes < 0) return false;
        var capacity = Math.Min((maxBytes + 2L) / 3, (text.Length + 3L) / 4) * 4;
        if (capacity > Array.MaxLength) return false;
        var buffer = new byte[(int)capacity];
        var length = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '%')
            {
                if (!TryDecodeEscape(text[i..], out var value)) return false;
                ch = (char)value;
                i += 2;
            }
            if (ch is ' ' or '\t' or '\n' or '\f' or '\r') continue;
            if (ch > 127 || length == buffer.Length) return false;
            buffer[length++] = (byte)ch;
        }

        // Only a complete quartet may have explicit padding (never e.g. "Zg=").
        if (length > 0 && length % 4 == 0 && buffer[length - 1] == '=')
        {
            length--;
            if (buffer[length - 1] == '=') length--;
        }
        if (length % 4 == 1 || length > 0 && buffer[length - 1] == '=') return false;

        // .NET rejects non-zero unused bits; WHATWG discards them. Decode the final
        // quartet with zero sextets instead of '=' and discard the extra bytes.
        var padding = (4 - length % 4) % 4;
        buffer.AsSpan(length, padding).Fill((byte)'A');
        if (Base64.DecodeFromUtf8InPlace(buffer.AsSpan(0, length + padding), out var written) != OperationStatus.Done ||
            written - padding > maxBytes) return false;
        Array.Resize(ref buffer, written - padding);
        bytes = buffer;
        return true;
    }

    private static bool TryDecodeEscape(ReadOnlySpan<char> text, out byte value)
    {
        value = 0;
        if (text.Length < 3 || !Uri.IsHexDigit(text[1]) || !Uri.IsHexDigit(text[2])) return false;
        value = (byte)((Uri.FromHex(text[1]) << 4) | Uri.FromHex(text[2]));
        return true;
    }
}
