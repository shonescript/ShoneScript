// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Text;

namespace ShoneJs.Runtime.Builtins;

internal static class UriBuiltins
{
    private const string Reserved = ";/?:@&=+$,#";
    private const string Hex = "0123456789ABCDEF";

    internal static void Install(Action<string, JsValue> setGlobal, JsObject functionPrototype)
    {
        Add("encodeURI", text => Encode(text, preserveReserved: true));
        Add("encodeURIComponent", text => Encode(text, preserveReserved: false));
        Add("decodeURI", text => Decode(text, preserveReserved: true));
        Add("decodeURIComponent", text => Decode(text, preserveReserved: false));
        Add("escape", Escape);
        Add("unescape", Unescape);

        void Add(string name, Func<string, string> convert)
        {
            var function = new JsFunction(args =>
            {
                var input = args.Length == 0 ? JsValue.Undefined : args[0];
                return JsValue.From(convert(AbstractOperations.ToPrimitive(input, preferString: true).ToJsString()));
            }, 1) { Prototype = functionPrototype };
            function.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(name), configurable: true));
            setGlobal(name, JsValue.From(function));
        }
    }

    private static JsException Malformed() => new(JsValue.From(new JsError("URIError", "URI malformed")));

    private static void AppendByte(StringBuilder result, int value) =>
        result.Append('%').Append(Hex[value >> 4]).Append(Hex[value & 15]);

    private static string Encode(string text, bool preserveReserved)
    {
        var result = new StringBuilder(text.Length);
        Span<byte> bytes = stackalloc byte[4];
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsAsciiLetterOrDigit(c) || "-_.!~*'()".Contains(c) || preserveReserved && Reserved.Contains(c))
            {
                result.Append(c);
                continue;
            }
            if (!Rune.TryGetRuneAt(text, i, out var scalar)) throw Malformed();
            i += scalar.Utf16SequenceLength - 1;
            var count = scalar.EncodeToUtf8(bytes);
            foreach (var b in bytes[..count]) AppendByte(result, b);
        }
        return result.ToString();
    }

    private static string Decode(string text, bool preserveReserved)
    {
        var result = new StringBuilder(text.Length);
        Span<byte> bytes = stackalloc byte[4];
        Span<char> chars = stackalloc char[2];
        for (var i = 0; i < text.Length;)
        {
            if (text[i] != '%')
            {
                result.Append(text[i++]);
                continue;
            }
            var start = i;
            var count = 0;
            while (true)
            {
                if (i >= text.Length || text[i] != '%' || !TryHex(text.AsSpan(i + 1), 2, out var value)) throw Malformed();
                bytes[count++] = (byte)value;
                i += 3;
                var status = Rune.DecodeFromUtf8(bytes[..count], out var scalar, out _);
                if (status == OperationStatus.NeedMoreData) continue;
                if (status != OperationStatus.Done) throw Malformed();
                // decodeURI must preserve even the case of the original escape.
                if (preserveReserved && scalar.IsAscii && Reserved.Contains((char)scalar.Value)) result.Append(text, start, 3);
                else result.Append(chars[..scalar.EncodeToUtf16(chars)]);
                break;
            }
        }
        return result.ToString();
    }

    // Annex B escape/unescape operate on UTF-16 code units, not Unicode scalars.
    private static string Escape(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsAsciiLetterOrDigit(c) || "@*_+-./".Contains(c)) result.Append(c);
            else if (c <= 255) AppendByte(result, c);
            else result.Append("%u").Append(Hex[c >> 12]).Append(Hex[c >> 8 & 15]).Append(Hex[c >> 4 & 15]).Append(Hex[c & 15]);
        }
        return result.ToString();
    }

    private static string Unescape(string text)
    {
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '%' && i + 1 < text.Length)
            {
                var unicode = text[i + 1] == 'u';
                if (TryHex(text.AsSpan(i + (unicode ? 2 : 1)), unicode ? 4 : 2, out var value))
                {
                    result.Append((char)value);
                    i += unicode ? 5 : 2;
                    continue;
                }
            }
            result.Append(text[i]);
        }
        return result.ToString();
    }

    private static bool TryHex(ReadOnlySpan<char> text, int count, out int value)
    {
        value = 0;
        if (text.Length < count) return false;
        foreach (var c in text[..count])
        {
            if (!char.IsAsciiHexDigit(c)) return false;
            value = value * 16 + (char.IsAsciiDigit(c) ? c - '0' : (c | 32) - 'a' + 10);
        }
        return true;
    }
}
