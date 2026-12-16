using AngleSharp.Dom;
using ShoneJs.Runtime;
using ShoneJs.Runtime.Builtins;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using Rect = AwAUI.Rect;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private sealed class CanvasBitmap(HtmlRendererPixels pixels) : JsObject
    {
        internal HtmlRendererPixels? Pixels = pixels;
    }

    private sealed class CanvasBlob(byte[] bytes, string mime) : JsObject
    {
        internal readonly byte[] Bytes = bytes;
        internal readonly string Mime = mime;
    }

    private HtmlRendererPixels? CanvasSource(JsValue source)
    {
        if (source.Data is CanvasBitmap bitmap) return bitmap.Pixels ?? throw new JsException(Error("InvalidStateError", "Closed ImageBitmap"));
        if (source.Data is CanvasImageData data)
        {
            _projected?.ReadPixels(data.Get("data"), data.Bytes);
            Interpreter.ChargeNativeWork(data.Bytes.Length / 4);
            return new(data.Width, data.Height, data.Bytes.ToArray());
        }
        if (source.Data is CanvasBlob blob) return HtmlImageDecoder.Decode(blob.Bytes, contentType: blob.Mime, maximumPixels: HtmlCanvas.MaximumPixels);
        var element = Element(source);
        if (element.LocalName == "img")
        {
            var state = _page.ImageState(element);
            if (state.Pixels == null) return null;
            if (!state.CurrentSrc.StartsWith("data:", StringComparison.OrdinalIgnoreCase) &&
                (_page.Address is not { } origin || !Uri.TryCreate(state.CurrentSrc, UriKind.Absolute, out var url) || !HtmlResources.SameOrigin(origin, url)))
                throw new JsException(Error("SecurityError", "Cross-origin image cannot be read by this canvas"));
            return state.Pixels;
        }
        var canvas = _page.GetCanvas(CanvasElement(source));
        var (w,h) = (canvas.Width,canvas.Height);
        if (!HtmlCanvas.CanAllocate(w,h)) return null;
        return canvas.GetPixels() ?? new(w,h,new byte[w*h*4]);
    }

    private JsValue DrawCanvasImage(JsValue receiver, JsValue[] args)
    {
        var canvas = Surface(receiver);
        if (args.Length != 3 && args.Length != 5 && args.Length < 9) throw TypeError("drawImage requires 3, 5 or 9 arguments");
        var image = CanvasSource(Arg(args,0));
        if (image == null || Numbers(args, Math.Min(args.Length,9)-1, 1) is not { } n) return JsValue.Undefined;
        static Rect Box(float x, float y, float w, float h) => new(Math.Min(x,x+w), Math.Min(y,y+h), Math.Abs(w), Math.Abs(h));
        var src = n.Length == 8 ? Box(n[0],n[1],n[2],n[3]) : new Rect(0,0,image.Width,image.Height);
        var dst = n.Length == 2 ? Box(n[0],n[1],image.Width,image.Height) : Box(n[^4],n[^3],n[^2],n[^1]);
        float x = Math.Max(0,src.X), y = Math.Max(0,src.Y);
        float w = Math.Min(image.Width,src.X + src.Width) - x, h = Math.Min(image.Height,src.Y + src.Height) - y;
        if (w <= 0 || h <= 0 || dst.Width <= 0 || dst.Height <= 0) return JsValue.Undefined;
        float kx = dst.Width / src.Width, ky = dst.Height / src.Height;
        canvas.DrawImage(image, new Rect(x,y,w,h), new Rect(dst.X + (x-src.X)*kx, dst.Y + (y-src.Y)*ky, w*kx, h*ky));
        return JsValue.Undefined;
    }

    private CanvasBlob? EncodeCanvas(JsValue receiver, JsValue type, JsValue quality)
    {
        var pixels = CanvasSource(receiver);
        if (pixels == null) return null;
        Interpreter.ChargeNativeWork((long)pixels.Width * pixels.Height);
        var mime = type.ToJsString().ToLowerInvariant();
        var q = quality.ToNumber();
        int percent = q is >= 0 and <= 1 ? Math.Max(1,(int)Math.Round(q*100)) : 92;
        IImageEncoder encoder;
        switch (mime)
        {
            case "image/jpeg": encoder = new JpegEncoder { Quality = percent }; break;
            case "image/webp": encoder = new WebpEncoder { Quality = percent }; break;
            default: mime = "image/png"; encoder = new PngEncoder(); break;
        }
        using var buffer = new MemoryStream();
        using var image = SixLabors.ImageSharp.Image.LoadPixelData<Rgba32>(pixels.Rgba, pixels.Width, pixels.Height);
        image.Save(buffer,encoder);
        var result = new CanvasBlob(buffer.ToArray(),mime) { Prototype = (_window.Get("Blob").Data as JsObject)?.Get("prototype").Data as JsObject };
        result.Set("type", JsValue.From(mime));
        result.Set("size", JsValue.From((double)buffer.Length));
        return result;
    }

    private JsValue CanvasPromise(Func<JsValue> create)
    {
        var promise = _engine.CreatePromise(out var resolve, out var reject);
        try { resolve(create()); } catch (JsException ex) { reject(ex.Value); }
        return promise;
    }

    private void BindCanvasImages()
    {
        var ctx = _canvasContextPrototype;
        Method(ctx,"drawImage",3,DrawCanvasImage);
        var pattern = NewObject();
        Constructor("CanvasPattern",0,_ => throw TypeError("Illegal constructor"),pattern);
        Method(pattern,"setTransform",0,(e,a) =>
        {
            if (e.Data is not CanvasPattern p) throw TypeError("Expected CanvasPattern");
            p.Transform = ReadMatrix(Arg(a,0));
            return JsValue.Undefined;
        });
        Method(ctx,"createPattern",2,(e,a) =>
        {
            Context2D(e);
            var source = CanvasSource(Arg(a,0));
            var repeat = Arg(a,1).ToJsString();
            if (repeat is "" or "undefined" or "null") repeat = "repeat";
            if (repeat is not ("repeat" or "repeat-x" or "repeat-y" or "no-repeat")) throw new JsException(Error("SyntaxError","Invalid repetition"));
            return source == null ? JsValue.Null : JsValue.From(new CanvasPattern(source,repeat) { Prototype = pattern });
        });
        Constructor("ImageData",2,a =>
        {
            if (Arg(a,0).Data is not JsObject bytes) return JsValue.From(NewCanvasImageData(PixelInteger(a,0),PixelInteger(a,1)));
            var w = PixelInteger(a,1);
            var length = bytes.Get("length").ToNumber();
            if (w <= 0 || !(length > 0) || length % (4*w) != 0) throw new JsException(Error("IndexSizeError","Invalid pixel buffer"));
            var h = length / (4*w);
            if (Arg(a,2).Type == JsType.Number && PixelInteger(a,2) != h) throw new JsException(Error("IndexSizeError","Height mismatch"));
            if (bytes is TypedArrayBuiltins.ViewObject view && HtmlCanvas.CanAllocate((int)w,(int)h))
            {
                if (view.ElementKind != TypedArrayBuiltins.Kind.Uint8Clamped) throw TypeError("Expected Uint8ClampedArray");
                return JsValue.From(new CanvasImageData((int)w,(int)h,view) { Prototype = _imageDataPrototype });
            }
            var data = NewCanvasImageData(w,h);
            if (_projected?.BindClampedPixels(bytes, (TypedArrayBuiltins.ViewObject)data.Get("data").Data!) != true)
                throw TypeError("Expected Uint8ClampedArray");
            return JsValue.From(data);
        },_imageDataPrototype);
        var bitmap = NewObject();
        Constructor("ImageBitmap",0,_ => throw TypeError("Illegal constructor"),bitmap);
        Accessor(bitmap,"width",e => JsValue.From((double)((e.Data as CanvasBitmap)?.Pixels?.Width ?? 0)));
        Accessor(bitmap,"height",e => JsValue.From((double)((e.Data as CanvasBitmap)?.Pixels?.Height ?? 0)));
        Method(bitmap,"close",0,(e,_) => { if (e.Data is CanvasBitmap b) b.Pixels = null; return JsValue.Undefined; });
        JsValue Snapshot(JsValue value) => JsValue.From(new CanvasBitmap(CanvasSource(value) ?? throw new JsException(Error("InvalidStateError","Empty image"))) { Prototype = bitmap });
        Global("createImageBitmap",1,(_,a) => CanvasPromise(() => Snapshot(Arg(a,0))));
        Method(_canvasPrototype,"toDataURL",0,(e,a) =>
        {
            var blob = EncodeCanvas(e,Arg(a,0),Arg(a,1));
            return JsValue.From(blob == null ? "data:," : $"data:{blob.Mime};base64,{Convert.ToBase64String(blob.Bytes)}");
        });
        Method(_canvasPrototype,"toBlob",1,(e,a) =>
        {
            if (Arg(a,0).Data is not JsFunction fn) throw TypeError("Expected callback");
            var blob = EncodeCanvas(e,Arg(a,1),Arg(a,2));
            PostTask("canvas.toBlob", () => _engine.Invoke(fn,JsValue.Undefined,[blob == null ? JsValue.Null : JsValue.From(blob)]));
            return JsValue.Undefined;
        });
        var offscreen = NewObject();
        offscreen.Prototype = _canvasPrototype;
        Constructor("OffscreenCanvas",2,a =>
        {
            var node = (IElement)AccountNode(_page.Document.CreateElement("canvas"));
            SetCanvasDimension(node,"width",Arg(a,0)); SetCanvasDimension(node,"height",Arg(a,1));
            var wrapper = GetWrapper(node); wrapper.Prototype = offscreen;
            return JsValue.From(wrapper);
        },offscreen);
        Method(offscreen,"transferToImageBitmap",0,(e,_) =>
        {
            var snapshot = Snapshot(e);
            _page.GetCanvas(CanvasElement(e)).ClearBitmap();
            return snapshot;
        });
        Method(offscreen,"convertToBlob",0,(e,a) => CanvasPromise(() =>
        {
            var options = Arg(a,0).Data as JsObject;
            var blob = EncodeCanvas(e,options?.Get("type") ?? JsValue.Undefined,options?.Get("quality") ?? JsValue.Undefined);
            return blob == null ? throw new JsException(Error("IndexSizeError","Empty canvas")) : JsValue.From(blob);
        }));
    }
}
