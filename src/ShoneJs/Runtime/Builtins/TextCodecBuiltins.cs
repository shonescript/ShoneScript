// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Text;

namespace ShoneJs.Runtime.Builtins;

/// <summary>UTF-8 TextEncoder and streaming UTF-8/UTF-16 TextDecoder.</summary>
public static class TextCodecBuiltins
{
    private static readonly Encoding ReplacementUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Realm-specific BufferSource access. The codec and its streaming state stay shared.</summary>
    public interface IProjection
    {
        void RegisterConstructor(JsFunction function, Func<JsValue[], JsValue> create);
        JsValue CreateUint8Array(byte[] bytes);
        byte[]? ReadBuffer(JsValue source, int maximumLength);
        int Uint8Length(JsValue destination);
        void WriteUint8(JsValue destination, ReadOnlySpan<byte> bytes);
    }

    public static void Install(Action<string, JsValue> setGlobal, JsObject objectPrototype, JsObject byteArrayPrototype,
        JsObject? bufferPrototype = null, IProjection? projection = null)
    {
        void Publish(string name, JsFunction constructor)
        {
            projection?.RegisterConstructor(constructor, constructor.NativeConstruct!);
            setGlobal(name, JsValue.From(constructor));
        }
        InstallEncoder(Publish, objectPrototype, byteArrayPrototype, bufferPrototype, projection);
        InstallDecoder(Publish, objectPrototype, projection);
    }

    private sealed class EncoderObject : JsObject;

    private static void InstallEncoder(Action<string, JsFunction> publish, JsObject objectPrototype, JsObject byteArrayPrototype,
        JsObject? bufferPrototype, IProjection? projection)
    {
        var prototype = new JsObject { Prototype = objectPrototype };
        var constructor = new JsFunction(_ => throw JsException.TypeError("TextEncoder must be constructed with new"), 0)
        {
            Prototype = objectPrototype,
            NativeConstruct = _ =>
            {
                var instance = new EncoderObject { Prototype = prototype };
                Define(instance, "encoding", JsValue.From("utf-8"), writable: false, configurable: false);
                return JsValue.From(instance);
            }
        };
        Define(constructor, "name", JsValue.From("TextEncoder"), writable: false, configurable: true);
        Define(constructor, "prototype", JsValue.From(prototype), writable: false, configurable: false);
        Define(prototype, "constructor", JsValue.From(constructor));
        Method(prototype, "encode", 0, (self, args) =>
        {
            if (self.Data is not EncoderObject) throw JsException.TypeError("Incompatible TextEncoder receiver");
            var text = args.Length == 0 || args[0].Type == JsType.Undefined
                ? string.Empty
                : AbstractOperations.ToPrimitive(args[0]).ToJsString();
            if (projection is not null) return projection.CreateUint8Array(ReplacementUtf8.GetBytes(text));
            var buffer = new TypedArrayBuiltins.BufferObject(ReplacementUtf8.GetByteCount(text)) { Prototype = bufferPrototype };
            ReplacementUtf8.GetBytes(text, buffer.Bytes);
            return JsValue.From(new TypedArrayBuiltins.ViewObject(buffer, buffer.ByteLength,
                TypedArrayBuiltins.Kind.Uint8, byteArrayPrototype));
        });
        Method(prototype, "encodeInto", 2, (self, args) =>
        {
            if (self.Data is not EncoderObject) throw JsException.TypeError("Incompatible TextEncoder receiver");
            if (args.Length < 2) throw JsException.TypeError("Expected source and destination");
            var text = AbstractOperations.ToPrimitive(args[0]).ToJsString();
            Span<byte> destination;
            if (projection is not null)
            {
                var length = projection.Uint8Length(args[1]);
                destination = new byte[Math.Min(length, ReplacementUtf8.GetByteCount(text))];
            }
            else if (args[1].Data is TypedArrayBuiltins.ViewObject { ElementKind: TypedArrayBuiltins.Kind.Uint8 } view)
                destination = view.Buffer.Bytes.AsSpan(view.ByteOffset, view.Length);
            else throw JsException.TypeError("Destination must be a Uint8Array");

            // Stop before a partial scalar, including a replacement for an unpaired surrogate.
            System.Text.Unicode.Utf8.FromUtf16(text, destination, out var charsRead, out var bytesWritten);
            projection?.WriteUint8(args[1], destination[..bytesWritten]);
            var result = new JsObject { Prototype = objectPrototype };
            Define(result, "read", JsValue.From((double)charsRead), enumerable: true);
            Define(result, "written", JsValue.From((double)bytesWritten), enumerable: true);
            return JsValue.From(result);
        });
        publish("TextEncoder", constructor);
    }

    private static void InstallDecoder(Action<string, JsFunction> publish, JsObject objectPrototype, IProjection? projection)
    {
        var prototype = new JsObject { Prototype = objectPrototype };
        var constructor = new JsFunction(_ => throw JsException.TypeError("TextDecoder must be constructed with new"), 0)
        {
            Prototype = objectPrototype,
            NativeConstruct = args =>
            {
                var label = args.Length == 0 || args[0].Type == JsType.Undefined ? "utf-8" : AbstractOperations.ToPrimitive(args[0]).ToJsString();
                var fatal = Option(args, "fatal");
                var ignoreBom = Option(args, "ignoreBOM");
                Encoding encoding = label.Trim().ToLowerInvariant() switch
                {
                    "utf-8" or "utf8" or "unicode-1-1-utf-8" or "unicode11utf8" or "unicode20utf8" or "x-unicode20utf8" => new UTF8Encoding(false, fatal),
                    "utf-16" or "utf-16le" or "unicode" or "ucs-2" => new UnicodeEncoding(false, false, fatal),
                    "utf-16be" or "unicodefffe" => new UnicodeEncoding(true, false, fatal),
                    // WHATWG Encoding aliases ASCII and ISO-8859-1 labels to Windows-1252.
                    "ascii" or "us-ascii" or "iso-8859-1" or "latin1" or "latin-1" =>
                        CodePagesEncodingProvider.Instance.GetEncoding(1252,
                            EncoderFallback.ExceptionFallback,
                            fatal ? DecoderFallback.ExceptionFallback : DecoderFallback.ReplacementFallback)!,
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
                : projection?.ReadBuffer(args[0], 64 * 1024 * 1024) ?? ReadBytes(args[0]);
            var stream = Option(args, "stream");
            return JsValue.From(decoder.Decode(source, stream));
        });
        publish("TextDecoder", constructor);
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
