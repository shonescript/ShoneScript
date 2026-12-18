using System.IO.Compression;
using System.Text;
using ShoneJs.Runtime;
using ShoneJs.Runtime.Builtins;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private void BindCompressionStreams()
    {
        Constructor("TextDecoderStream", 0, args => CreateDecoderStream(Arg(args, 0)), _engine.Prototype("Object"));
        Constructor("CompressionStream", 1, args => CreateCompressionStream(Arg(args, 0).ToJsString(), decompress: false), _engine.Prototype("Object"));
        Constructor("DecompressionStream", 1, args => CreateCompressionStream(Arg(args, 0).ToJsString(), decompress: true), _engine.Prototype("Object"));
    }

    private JsValue CreateDecoderStream(JsValue options)
    {
        var fatal = options.Data is JsObject settings && settings.Get("fatal").ToBoolean();
        var encoding = Encoding.UTF8;
        if (options.Data is JsObject o && o.Get("label").Type == JsType.String)
        {
            var label = o.Get("label").ToJsString().ToLowerInvariant();
            if (label is not ("utf-8" or "utf8" or "unicode-1-1-utf-8")) throw TypeError("Only UTF-8 TextDecoderStream is supported");
        }
        var decoder = encoding.GetDecoder();
        var transformer = NewObject();
        transformer.DefineOwnProperty("transform", PropertyDescriptor.Data(JsValue.From(new JsFunction((_, a) =>
        {
            var bytes = ReadChunkBytes(Arg(a, 0));
            var chars = new char[encoding.GetMaxCharCount(bytes.Length)];
            try
            {
                var count = decoder.GetChars(bytes, chars, flush: false);
                if (count != 0) ((TransformControllerObject)Arg(a, 1).Data!).Enqueue(JsValue.From(new string(chars, 0, count)));
            }
            catch (DecoderFallbackException) when (!fatal) { ((TransformControllerObject)Arg(a, 1).Data!).Enqueue(JsValue.From("\uFFFD")); }
            return JsValue.Undefined;
        }, 2))));
        transformer.DefineOwnProperty("flush", PropertyDescriptor.Data(JsValue.From(new JsFunction((_, a) =>
        {
            var chars = new char[4];
            try
            {
                var count = decoder.GetChars([], chars, flush: true);
                if (count != 0) ((TransformControllerObject)Arg(a, 0).Data!).Enqueue(JsValue.From(new string(chars, 0, count)));
            }
            catch (DecoderFallbackException) when (!fatal) { ((TransformControllerObject)Arg(a, 0).Data!).Enqueue(JsValue.From("\uFFFD")); }
            return JsValue.Undefined;
        }, 1))));
        return JsValue.From(NewTransform(JsValue.From(transformer)));
    }

    private JsValue CreateCompressionStream(string format, bool decompress)
    {
        if (format is not ("gzip" or "deflate")) throw TypeError("Compression format must be gzip or deflate");
        var chunks = new List<byte[]>();
        var total = 0;
        var transformer = NewObject();
        transformer.DefineOwnProperty("transform", PropertyDescriptor.Data(JsValue.From(new JsFunction((_, a) =>
        {
            var bytes = ReadChunkBytes(Arg(a, 0));
            if (bytes.Length > MaximumStreamBytes - total) throw BudgetError("CompressionStream input limit exceeded");
            total += bytes.Length;
            chunks.Add(bytes);
            return JsValue.Undefined;
        }, 2))));
        transformer.DefineOwnProperty("flush", PropertyDescriptor.Data(JsValue.From(new JsFunction((_, a) =>
        {
            var input = new byte[total];
            var offset = 0;
            foreach (var chunk in chunks) { chunk.CopyTo(input, offset); offset += chunk.Length; }
            byte[] output;
            if (decompress)
            {
                using var source = new MemoryStream(input, writable: false);
                using Stream inflater = format == "gzip" ? new GZipStream(source, CompressionMode.Decompress) : new ZLibStream(source, CompressionMode.Decompress);
                using var target = new MemoryStream();
                var buffer = new byte[8192];
                int read;
                while ((read = inflater.Read(buffer)) != 0)
                {
                    if (target.Length + read > MaximumStreamBytes) throw BudgetError("Decompressed stream limit exceeded");
                    target.Write(buffer, 0, read);
                }
                output = target.ToArray();
            }
            else
            {
                using var target = new MemoryStream();
                using (Stream compressor = format == "gzip" ? new GZipStream(target, CompressionLevel.Optimal, leaveOpen: true) : new ZLibStream(target, CompressionLevel.Optimal, leaveOpen: true)) compressor.Write(input);
                output = target.ToArray();
                if (output.Length > MaximumStreamBytes) throw BudgetError("Compressed stream limit exceeded");
            }
            if (output.Length != 0) ((TransformControllerObject)Arg(a, 0).Data!).Enqueue(CreateUint8Array(output));
            return JsValue.Undefined;
        }, 1))));
        return JsValue.From(NewTransform(JsValue.From(transformer)));
    }

    private byte[] ReadChunkBytes(JsValue value)
    {
        try { return _projected?.ReadBuffer(value, MaximumStreamBytes) ?? TypedArrayBuiltins.CopyBytes(value, MaximumStreamBytes); }
        catch (JsException error) when (error.Value.Data is JsError jsError && jsError.Name == "RangeError")
        {
            throw TypeError("Stream chunk limit exceeded");
        }
        catch (JsException error) when (error.Value.Data is JsError jsError && jsError.Name == "TypeError")
        {
            throw TypeError("Stream chunk must be a Uint8Array or ArrayBuffer");
        }
    }

    private JsValue CreateUint8Array(byte[] bytes)
    {
        if (_projected is not null) return _projected.CreateUint8Array(bytes);
        var ctor = _engine.GetGlobal("Uint8Array").Data as JsFunction ?? throw TypeError("Uint8Array is unavailable");
        var bufferPrototype = (_engine.GetGlobal("ArrayBuffer").Data as JsFunction)?.Get("prototype").Data as JsObject;
        var view = TypedArrayBuiltins.CreateBytes(bytes, ctor.Get("prototype").Data as JsObject ?? _engine.Prototype("Uint8Array"), bufferPrototype ?? _engine.Prototype("ArrayBuffer"));
        return JsValue.From(view);
    }
}
