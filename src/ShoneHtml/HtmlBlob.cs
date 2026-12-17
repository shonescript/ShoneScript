using System.Globalization;
using System.Net;
using System.Text;
using ShoneJs.Runtime;
using ShoneJs.Runtime.Builtins;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private sealed class BlobObject(byte[] bytes, string mime) : JsObject
    {
        internal readonly byte[] Bytes = bytes;
        internal readonly string Mime = mime;
        public override string HostObjectTag => "Blob";
    }

    private JsObject _blobPrototype = null!;
    // Object URLs are capabilities local to the creating document. Never resolve a
    // blob URL by requesting its embedded HTTP origin or looking in another realm.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, BlobObject> _objectUrls = new(StringComparer.Ordinal);
    private long _objectUrlBytes;

    private void BindBlob()
    {
        _blobPrototype = NewObject();
        Constructor("Blob", 0, args =>
        {
            var limit = Math.Min(BrowserOptions?.MaximumResponseBytes ?? MaximumModuleBytes, MaximumModuleBytes);
            using var bytes = new MemoryStream();
            if (Arg(args, 0).Type != JsType.Undefined)
            {
                var parts = args[0].Data as JsObject ?? throw TypeError("Expected a sequence of Blob parts");
                var count = parts.Get("length").ToNumber();
                if (!double.IsInteger(count) || count < 0 || count > 65_536) throw TypeError("Invalid Blob part count");
                for (var i = 0; i < count; i++)
                {
                    Interpreter.ChargeNativeWork();
                    var part = parts.Get(i.ToString(CultureInfo.InvariantCulture));
                    var remaining = limit - (int)bytes.Length;
                    byte[] data;
                    if (part.Data is BlobObject blob) data = blob.Bytes;
                    else if (part.Data is TypedArrayBuiltins.BufferObject or TypedArrayBuiltins.ViewObject)
                        data = TypedArrayBuiltins.CopyBytes(part, remaining);
                    else
                    {
                        var text = part.ToJsString();
                        if (Encoding.UTF8.GetByteCount(text) > remaining) throw BudgetError("Blob byte limit exceeded");
                        data = Encoding.UTF8.GetBytes(text);
                    }
                    if (data.Length > remaining) throw BudgetError("Blob byte limit exceeded");
                    Interpreter.ChargeNativeWork(data.Length);
                    bytes.Write(data);
                }
            }
            var mime = Arg(args, 1).Data is JsObject options && options.Get("type") is { Type: not JsType.Undefined } type
                ? type.ToJsString() : "";
            mime = mime.Any(ch => ch is < ' ' or > '~') ? "" : mime.ToLowerInvariant();
            return JsValue.From(new BlobObject(bytes.ToArray(), mime) { Prototype = _blobPrototype });
        }, _blobPrototype);
        static BlobObject Blob(JsValue value) => value.Data as BlobObject ?? throw TypeError("Expected a Blob");
        Accessor(_blobPrototype, "type", e => JsValue.From(Blob(e).Mime));
        Accessor(_blobPrototype, "size", e => JsValue.From((double)Blob(e).Bytes.Length));
        Method(_blobPrototype, "text", 0, (e, _) => Resolved(JsValue.From(Encoding.UTF8.GetString(Blob(e).Bytes))));
    }

    private void BindUrlObjectUrls()
    {
        var url = (JsObject)_engine.GetGlobal("URL").Data!;
        Method(url, "createObjectURL", 1, (_, args) =>
        {
            var blob = Arg(args, 0).Data as BlobObject ?? throw TypeError("Expected a Blob");
            if (_objectUrls.Count >= MaximumScripts || _objectUrlBytes + blob.Bytes.Length >
                (BrowserOptions?.MaximumPageResourceBytes ?? MaximumModuleBytes)) throw BudgetError("Object URL budget exceeded");
            var origin = _page.Address is { Scheme: "https" or "http" } address ? address.GetLeftPart(UriPartial.Authority) : "null";
            var key = $"blob:{origin}/{Guid.NewGuid():D}";
            _objectUrls[key] = blob;
            _objectUrlBytes += blob.Bytes.Length;
            return JsValue.From(key);
        });
        Method(url, "revokeObjectURL", 1, (_, args) =>
        {
            if (_objectUrls.TryRemove(Arg(args, 0).ToJsString(), out var blob)) _objectUrlBytes -= blob.Bytes.Length;
            return JsValue.Undefined;
        });
    }

    private HtmlResource ReadBlobScript(Uri address)
    {
        if (!IsTrustedInProcess || !_objectUrls.TryGetValue(address.AbsoluteUri, out var blob))
            throw new HttpRequestException("Unknown or revoked script object URL.");
        return new HtmlResource(address, HttpStatusCode.OK, blob.Bytes, blob.Mime, new Dictionary<string, string>(), false);
    }
}
