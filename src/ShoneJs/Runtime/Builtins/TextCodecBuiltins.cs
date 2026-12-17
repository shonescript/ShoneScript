// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Text;

namespace ShoneJs.Runtime.Builtins;

/// <summary>UTF-8 TextEncoder and streaming UTF-8/UTF-16 TextDecoder.</summary>
public static class TextCodecBuiltins
{
    private static readonly Encoding ReplacementUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static void Install(Action<string, JsValue> setGlobal, JsObject objectPrototype, JsObject byteArrayPrototype)
    {
        InstallEncoder(setGlobal, objectPrototype, byteArrayPrototype);
        InstallDecoder(setGlobal, objectPrototype);
    }

    private static void InstallEncoder(Action<string, JsValue> setGlobal, JsObject objectPrototype, JsObject byteArrayPrototype)
    {
        var prototype = new JsObject { Prototype = objectPrototype };
        var constructor = new JsFunction(_ => throw JsException.TypeError("TextEncoder must be constructed with new"), 0)
        {
            Prototype = objectPrototype,
            NativeConstruct = _ =>
            {
                var instance = new JsObject { Prototype = prototype };
                Define(instance, "encoding", JsValue.From("utf-8"), writable: false, configurable: false);
                return JsValue.From(instance);
            }
        };
        Define(constructor, "name", JsValue.From("TextEncoder"), writable: false, configurable: true);
        Define(constructor, "prototype", JsValue.From(prototype), writable: false, configurable: false);
        Define(prototype, "constructor", JsValue.From(constructor));
        Method(prototype, "encode", 1, (_, args) =>
        {
            var text = args.Length == 0 || args[0].Type == JsType.Undefined
                ? string.Empty
                : AbstractOperations.ToPrimitive(args[0]).ToJsString();
            var bytes = ReplacementUtf8.GetBytes(text);
            var buffer = new TypedArrayBuiltins.BufferObject(bytes.Length);
            bytes.CopyTo(buffer.Bytes, 0);
            return JsValue.From(new TypedArrayBuiltins.ViewObject(buffer, bytes.Length,
                TypedArrayBuiltins.Kind.Uint8, byteArrayPrototype));
        });
        Method(prototype, "encodeInto", 2, (_, args) =>
        {
            var text = args.Length == 0 || args[0].Type == JsType.Undefined
                ? string.Empty
                : AbstractOperations.ToPrimitive(args[0]).ToJsString();
            if (args.Length < 2 || args[1].Data is not TypedArrayBuiltins.ViewObject destination ||
                destination.ElementKind != TypedArrayBuiltins.Kind.Uint8)
                throw JsException.TypeError("Destination must be a Uint8Array");

            var charsRead = 0;
            var bytesWritten = 0;
            Span<byte> encoded = stackalloc byte[4];
            while (charsRead < text.Length)
            {
                var remaining = text.AsSpan(charsRead);
                var charsThis = char.IsHighSurrogate(remaining[0]) && remaining.Length > 1 && char.IsLowSurrogate(remaining[1]) ? 2 : 1;
                var byteCount = ReplacementUtf8.GetBytes(remaining[..charsThis], encoded);
                if (bytesWritten + byteCount > destination.Length) break;
                for (var i = 0; i < byteCount; i++) destination.Write(bytesWritten++, JsValue.From((double)encoded[i]));
                charsRead += charsThis;
            }
            var result = new JsObject { Prototype = objectPrototype };
            Define(result, "read", JsValue.From((double)charsRead), enumerable: true);
            Define(result, "written", JsValue.From((double)bytesWritten), enumerable: true);
            return JsValue.From(result);
        });
        setGlobal("TextEncoder", JsValue.From(constructor));
    }

    private static void InstallDecoder(Action<string, JsValue> setGlobal, JsObject objectPrototype)
    {
        var prototype = new JsObject { Prototype = objectPrototype };
        var constructor = new JsFunction(_ => throw JsException.TypeError("TextDecoder must be constructed with new"), 2)
        {
            Prototype = objectPrototype,
            NativeConstruct = args =>
            {
                var label = args.Length == 0 || args[0].Type == JsType.Undefined ? "utf-8" : AbstractOperations.ToPrimitive(args[0]).ToJsString();
                var fatal = Option(args, "fatal");
                var ignoreBom = Option(args, "ignoreBOM");
                Encoding encoding = label.Trim().ToLowerInvariant() switch
                {
                    "utf-8" or "utf8" or "unicode-1-1-utf-8" => new UTF8Encoding(false, fatal),
                    "utf-16" or "utf-16le" or "unicode" or "ucs-2" => new UnicodeEncoding(false, false, fatal),
                    "utf-16be" or "unicodefffe" => new UnicodeEncoding(true, false, fatal),
                    _ => throw JsException.RangeError($"The encoding label '{label}' is not supported")
                };
                var instance = new DecoderObject(prototype, encoding, ignoreBom);
                var canonical = encoding.CodePage == 1200 ? "utf-16le" : encoding.WebName;
                Define(instance, "encoding", JsValue.From(canonical), writable: false, configurable: false);
                Define(instance, "fatal", JsValue.From(fatal), writable: false, configurable: false);
                Define(instance, "ignoreBOM", JsValue.From(ignoreBom), writable: false, configurable: false);
                return JsValue.From(instance);
            }
        };
        Define(constructor, "name", JsValue.From("TextDecoder"), writable: false, configurable: true);
        Define(constructor, "prototype", JsValue.From(prototype), writable: false, configurable: false);
        Define(prototype, "constructor", JsValue.From(constructor));
        Method(prototype, "decode", 1, (self, args) =>
        {
            var decoder = self.Data as DecoderObject ?? throw JsException.TypeError("TextDecoder method called on incompatible receiver");
            var source = args.Length == 0 || args[0].Type == JsType.Undefined
                ? Array.Empty<byte>()
                : ReadBytes(args[0]);
            var stream = Option(args, "stream");
            return JsValue.From(decoder.Decode(source, stream));
        });
        setGlobal("TextDecoder", JsValue.From(constructor));
    }

    private sealed class DecoderObject : JsObject
    {
        private readonly Decoder _decoder;
        private readonly bool _ignoreBom;
        private bool _bomHandled;
        private readonly Encoding _encoding;

        internal DecoderObject(JsObject prototype, Encoding encoding, bool ignoreBom)
        {
            Prototype = prototype;
            _ignoreBom = ignoreBom;
            _encoding = encoding;
            _decoder = _encoding.GetDecoder();
        }

        internal string Decode(byte[] bytes, bool stream)
        {
            try
            {
                Interpreter.ChargeNativeWork(bytes.Length);
                var chars = new char[_encoding.GetMaxCharCount(bytes.Length + 4)];
                var count = _decoder.GetChars(bytes, 0, bytes.Length, chars, 0, flush: !stream);
                var output = new string(chars, 0, count);
                if (!stream) _decoder.Reset();
                if (!_bomHandled && (output.Length != 0 || !stream))
                {
                    _bomHandled = true;
                    if (!_ignoreBom && output.StartsWith('\uFEFF')) output = output[1..];
                }
                if (!stream) _bomHandled = false;
                return output;
            }
            catch (DecoderFallbackException)
            {
                _decoder.Reset();
                _bomHandled = false;
                throw JsException.TypeError($"The encoded data was not valid {_encoding.WebName.ToUpperInvariant()}");
            }
        }
    }

    private static byte[] ReadBytes(JsValue value)
    {
        if (value.Data is TypedArrayBuiltins.BufferObject buffer)
            return (byte[])buffer.Bytes.Clone();
        if (value.Data is TypedArrayBuiltins.ViewObject view)
            return view.Buffer.Bytes.AsSpan(view.ByteOffset, view.Length * view.BytesPerElement).ToArray();
        if (value.Data is TypedArrayBuiltins.DataViewObject data)
            return data.Buffer.Bytes.AsSpan(data.ByteOffset, data.ByteLength).ToArray();
        throw JsException.TypeError("The input must be an ArrayBuffer or byte view");
    }

    private static bool Option(JsValue[] args, string name) => args.Length > 1 && args[1].Data is JsObject options && options.Get(name).ToBoolean();
    private static void Method(JsObject target, string name, int arity, Func<JsValue, JsValue[], JsValue> call) => Define(target, name, JsValue.From(new JsFunction(call, arity)));
    private static void Define(JsObject target, string name, JsValue value, bool writable = true, bool enumerable = false, bool configurable = true) =>
        target.DefineOwnProperty(name, PropertyDescriptor.Data(value, writable, enumerable, configurable));
}
