using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using AngleSharp.Dom;
using AwAUI.Graphics;
using AwAUI.Render;
using Rect = AwAUI.Rect;
using ShoneJs.Runtime;
using ShoneJs.Runtime.Builtins;

namespace ShoneHtml;

internal sealed partial class HtmlCanvas(HtmlPage page, IElement element)
{
    internal const int MaximumDimension = 2048;
    internal const int MaximumPixels = 1_048_576;
    private const int MaximumSavedStates = 64;
    private readonly Stack<DrawState> _saved = new();
    internal DrawState State { get; set; } = new();
    internal CanvasPath Path { get; private set; } = new();
    private byte[]? _rgba;
    private HtmlRendererPixels? _published;
    private DrawingContext? _gpuRecording;
    private DisplayList? _gpuDisplayList;
    private bool _gpuDisabled;

    internal bool Opaque { get; private set; }
    internal void MakeOpaque()
    {
        Opaque = true;
        ClearBitmap();
    }

    internal int Width => GetWidth(element);
    internal int Height => GetHeight(element);
    internal int RetainedBytes => _rgba?.Length ?? 0;
    internal bool HasSoftwarePixels => _rgba is not null;
    internal static string CssColor(Color c) => c.A == 255
        ? $"#{c.R:x2}{c.G:x2}{c.B:x2}"
        : FormattableString.Invariant($"rgba({c.R}, {c.G}, {c.B}, {c.A / 255d:0.###})");
    internal double GlobalAlpha
    {
        get => State.Alpha;
        set { if (value is >= 0 and <= 1) State = State with { Alpha = value }; }
    }

    internal static bool IsCanvas(IElement element) => element.LocalName == "canvas" && element.NamespaceUri == NamespaceNames.HtmlUri;
    internal static int GetWidth(IElement element) => ParseDimension(element.GetAttribute("width"), 300);
    internal static int GetHeight(IElement element) => ParseDimension(element.GetAttribute("height"), 150);

    internal static int ParseDimension(string? value, int fallback)
    {
        var text = value.AsSpan().TrimStart(" \t\r\n\f");
        if (!text.IsEmpty && text[0] == '+') text = text[1..];
        if (text.IsEmpty || !char.IsAsciiDigit(text[0])) return fallback;
        var length = 1;
        while (length < text.Length && char.IsAsciiDigit(text[length])) length++;
        return int.TryParse(text[..length], NumberStyles.None, CultureInfo.InvariantCulture, out var dimension) ? dimension : fallback;
    }

    internal static bool CanAllocate(int width, int height) => width is > 0 and <= MaximumDimension &&
        height is > 0 and <= MaximumDimension && width * height <= MaximumPixels;

    internal void Reset()
    {
        State = new();
        Path = new();
        _saved.Clear();
        ClearBitmap();
    }

    internal void ClearBitmap()
    {
        ResetGpuRecording();
        _gpuDisabled = false;
        _rgba = null;
        if (Opaque && CanAllocate(Width, Height)) EnsurePixels(Width, Height);
        PixelsChanged();
    }

    internal void Save()
    {
        if (_saved.Count < MaximumSavedStates) _saved.Push(State);
    }

    internal void Restore()
    {
        if (_saved.TryPop(out var state)) State = state;
    }

    internal HtmlRendererPixels? GetPixels()
    {
        if (_rgba is null) MaterializeGpuDisplayList();
        return _rgba is null ? null : _published ??= new(Width, Height, (byte[])_rgba.Clone());
    }

    internal DisplayList? GetGpuDisplayList()
    {
        if (_gpuRecording is { } recording)
        {
            _gpuDisplayList = recording.Finish();
            _gpuRecording = null;
        }
        return _gpuDisplayList;
    }

    private DrawingContext GetGpuRecording()
    {
        if (_gpuRecording is null)
        {
            _gpuRecording = new DrawingContext();
            if (_gpuDisplayList is { IsEmpty: false } previous)
                _gpuRecording.DrawDisplayList(previous);
        }
        return _gpuRecording;
    }

    private void RecordGpu(Action<DrawingContext> draw)
    {
        draw(GetGpuRecording());
        page.MarkCanvasDirty();
    }

    private void RecordGpuImage(Bitmap bitmap, Rect source, Rect destination, ImageSampling sampling, DrawState state)
    {
        var dc = GetGpuRecording();
        if (state.Transform.IsIdentity && state.Clip.Length == 0)
        {
            dc.DrawImage(bitmap, source, destination, sampling, (float)state.Alpha);
        }
        else
        {
            dc.Save();
            dc.Transform(state.Transform);
            foreach (var clip in state.Clip) dc.ClipPath(clip);
            dc.DrawImage(bitmap, source, destination, sampling, (float)state.Alpha);
            dc.Restore();
        }
        page.MarkCanvasDirty();
    }

    private void ResetGpuRecording()
    {
        _gpuRecording?.Dispose();
        _gpuRecording = null;
        _gpuDisplayList = null;
    }

    private void MaterializeGpuDisplayList()
    {
        if (GetGpuDisplayList() is not { IsEmpty: false } list || !CanAllocate(Width, Height)) return;
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new AwAUI.PixelSize(Width, Height), 1);
        target.Render(list, new RenderOptions(Opaque ? ToUi(Color.FromRgb(0, 0, 0)) : AwAUI.Color.Transparent));
        _rgba = target.Bitmap.ToRgbaUnpremultiplied();
        _gpuDisabled = true;
        ResetGpuRecording();
    }

    internal void DrawGpu(DrawingContext target, Rect destination)
    {
        if (GetGpuDisplayList() is not { IsEmpty: false } list) return;
        target.Save();
        target.Transform(new Matrix3x2(destination.Width / Width, 0, 0, destination.Height / Height,
            destination.X, destination.Y));
        target.DrawDisplayList(list);
        target.Restore();
    }

    internal void DrawRect(double x, double y, double width, double height, bool clear)
    {
        var canvasWidth = Width;
        var canvasHeight = Height;
        if (!CanAllocate(canvasWidth, canvasHeight) || !double.IsFinite(x) || !double.IsFinite(y) ||
            !double.IsFinite(width) || !double.IsFinite(height) || width == 0 || height == 0) return;
        if (clear && _rgba is null && !_gpuDisabled && State.Transform.IsIdentity && State.Clip.Length == 0 &&
            x <= 0 && y <= 0 && x + width >= canvasWidth && y + height >= canvasHeight)
        {
            // Canvas clearRect ignores alpha, compositing and paint effects. Starting a new
            // transparent frame is a command-list reset, not a destination-out software pass.
            ResetGpuRecording();
            if (Opaque)
                RecordGpu(dc => dc.FillRect(new Rect(0, 0, canvasWidth, canvasHeight), ToUi(Color.FromRgb(0, 0, 0))));
            else
                page.MarkCanvasDirty();
            return;
        }
        if (!clear && _rgba is null && !_gpuDisabled && State.Transform.IsIdentity && State.Clip.Length == 0 &&
            !State.HasEffects && State.Composite == "source-over" && State.Fill is Color directFill)
        {
            if (State.Alpha <= 0 || directFill.A == 0) return;
            var directRect = new Rect((float)Math.Min(x, x + width), (float)Math.Min(y, y + height),
                (float)Math.Abs(width), (float)Math.Abs(height));
            var paint = ToUi(directFill, (float)State.Alpha);
            RecordGpu(dc => dc.FillRect(directRect, paint));
            return;
        }
        if (clear && !Opaque && _rgba is null && !_gpuDisabled && State.Transform.IsIdentity &&
            State.Clip.Length == 0 && !State.HasEffects)
        {
            PaintRectangle(x, y, width, height, clear: true, stroke: false);
            return;
        }
        // Complex paints, transforms and blend modes remain GPU-recordable. Only the
        // simple solid-color pixel loop below requires a materialized CPU backing store.
        if (!State.Transform.IsIdentity || State.Clip.Length != 0 || !clear &&
            (State.Fill is not Color || State.Composite != "source-over" || State.Alpha != 1 || State.HasEffects))
        {
            PaintRectangle(x, y, width, height, clear, false);
            return;
        }
        MaterializeGpuDisplayList();
        // Preserve unpremultiplied channel precision for the common solid, axis-aligned case.
        var fill = clear ? default : (Color)State.Fill;
        var left = Math.Clamp(Math.Min(x, x + width), 0, canvasWidth);
        var right = Math.Clamp(Math.Max(x, x + width), 0, canvasWidth);
        var top = Math.Clamp(Math.Min(y, y + height), 0, canvasHeight);
        var bottom = Math.Clamp(Math.Max(y, y + height), 0, canvasHeight);
        var alpha = fill.A / 255d * State.Alpha;
        if (left >= right || top >= bottom || (clear ? _rgba is null : alpha == 0)) return;
        var startX = (int)Math.Floor(left);
        var endX = (int)Math.Ceiling(right);
        var startY = (int)Math.Floor(top);
        var endY = (int)Math.Ceiling(bottom);
        Interpreter.ChargeNativeWork((long)(endX - startX) * (endY - startY));
        if (!EnsurePixels(canvasWidth, canvasHeight)) return;
        if (clear && !Opaque && left == 0 && right == canvasWidth && top == 0 && bottom == canvasHeight)
        {
            Array.Clear(_rgba!);
            PixelsChanged();
            return;
        }

        for (var row = startY; row < endY; row++)
        {
            var vertical = Math.Min(bottom, row + 1) - Math.Max(top, row);
            for (var column = startX; column < endX; column++)
            {
                var coverage = vertical * (Math.Min(right, column + 1) - Math.Max(left, column));
                var pixel = _rgba.AsSpan((row * canvasWidth + column) * 4, 4);
                if (clear)
                {
                    if (Opaque)
                    {
                        for (var i = 0; i < 3; i++) pixel[i] = Byte(pixel[i] * (1 - coverage));
                    }
                    else
                    {
                        pixel[3] = Byte(pixel[3] * (1 - coverage));
                        if (pixel[3] == 0) pixel.Clear();
                    }
                }
                else Blend(pixel, fill, alpha * coverage);
            }
        }
        PixelsChanged();
    }

    internal void ReadPixels(double x, double y, int width, int height, Span<byte> destination)
    {
        if (_rgba is null) MaterializeGpuDisplayList();
        if (_rgba is null) return;
        var canvasWidth = Width;
        if (!CopyRegion(x, y, width, height, out var canvasX, out var canvasY, out var imageX, out var imageY,
                out var columns, out var rows)) return;
        Interpreter.ChargeNativeWork((long)columns * rows / 4);
        for (var row = 0; row < rows; row++)
            _rgba.AsSpan(((canvasY + row) * canvasWidth + canvasX) * 4, columns * 4)
                .CopyTo(destination.Slice(((imageY + row) * width + imageX) * 4));
    }

    internal void WritePixels(double x, double y, int width, int height, ReadOnlySpan<byte> source,
        int dirtyX, int dirtyY, int dirtyWidth, int dirtyHeight)
    {
        var canvasWidth = Width;
        var canvasHeight = Height;
        if (!CanAllocate(canvasWidth, canvasHeight) || !CopyRegion(x + dirtyX, y + dirtyY, dirtyWidth, dirtyHeight,
                out var canvasX, out var canvasY, out var imageX, out var imageY, out var columns, out var rows)) return;
        Interpreter.ChargeNativeWork((long)columns * rows / 4);
        if (!EnsurePixels(canvasWidth, canvasHeight)) return;
        for (var row = 0; row < rows; row++)
        {
            var target = _rgba.AsSpan(((canvasY + row) * canvasWidth + canvasX) * 4, columns * 4);
            source.Slice(((dirtyY + imageY + row) * width + dirtyX + imageX) * 4, columns * 4).CopyTo(target);
            if (Opaque) for (int i = 3; i < target.Length; i += 4) target[i] = 255;
        }
        PixelsChanged();
    }

    private bool CopyRegion(double x, double y, int width, int height, out int canvasX, out int canvasY,
        out int imageX, out int imageY, out int columns, out int rows)
    {
        var canvasWidth = Width;
        var canvasHeight = Height;
        canvasX = (int)Math.Clamp(x, 0, canvasWidth);
        canvasY = (int)Math.Clamp(y, 0, canvasHeight);
        imageX = (int)Math.Clamp(-x, 0, width);
        imageY = (int)Math.Clamp(-y, 0, height);
        columns = Math.Min(width - imageX, canvasWidth - canvasX);
        rows = Math.Min(height - imageY, canvasHeight - canvasY);
        return columns > 0 && rows > 0;
    }

    private bool EnsurePixels(int width, int height)
    {
        if (_rgba is not null) return true;
        var length = width * height * 4;
        if (!page.ReserveCanvas(this, length)) return false;
        Interpreter.ChargeNativeWork(length / 16);
        _rgba = new byte[length];
        if (Opaque) for (int i = 3; i < length; i += 4) _rgba[i] = 255;
        return true;
    }

    private void PixelsChanged()
    {
        _published = null;
        page.MarkCanvasDirty();
    }

    private static void Blend(Span<byte> pixel, Color color, double sourceAlpha)
    {
        var destinationAlpha = pixel[3] / 255d * (1 - sourceAlpha);
        var outputAlpha = sourceAlpha + destinationAlpha;
        if (outputAlpha == 0) return;
        pixel[0] = Byte((color.R * sourceAlpha + pixel[0] * destinationAlpha) / outputAlpha);
        pixel[1] = Byte((color.G * sourceAlpha + pixel[1] * destinationAlpha) / outputAlpha);
        pixel[2] = Byte((color.B * sourceAlpha + pixel[2] * destinationAlpha) / outputAlpha);
        pixel[3] = Byte(outputAlpha * 255);
        if (pixel[3] == 0) pixel.Clear();
    }

    private static byte Byte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 255), MidpointRounding.AwayFromZero);

}

public sealed partial class HtmlPage
{
    private const int MaximumCanvasBytes = 8 * 1024 * 1024;
    private const int MaximumCanvasSurfaces = 128;
    private readonly ConditionalWeakTable<IElement, HtmlCanvas> _canvases = new();
    private readonly List<WeakReference<HtmlCanvas>> _canvasSurfaces = [];

    internal HtmlCanvas GetCanvas(IElement element) => _canvases.GetValue(element, e => new(this, e));
    internal HtmlRendererPixels? GetCanvasPixels(IElement element, int maximumBytes = int.MaxValue) =>
        _canvases.TryGetValue(element, out var canvas) && (long)canvas.Width * canvas.Height * 4 <= maximumBytes
            ? canvas.GetPixels() : null;
    internal bool DrawCanvasGpu(IElement element, DrawingContext target, Rect destination)
    {
        if (!_canvases.TryGetValue(element, out var canvas) || canvas.GetGpuDisplayList() is not { IsEmpty: false }) return false;
        canvas.DrawGpu(target, destination);
        return true;
    }
    internal void ResetCanvas(IElement element)
    {
        if (_canvases.TryGetValue(element, out var canvas)) canvas.Reset();
    }

    internal bool ReserveCanvas(HtmlCanvas canvas, int bytes)
    {
        var used = 0;
        for (var i = _canvasSurfaces.Count - 1; i >= 0; i--)
        {
            if (_canvasSurfaces[i].TryGetTarget(out var other) && other.RetainedBytes != 0)
                used += other.RetainedBytes;
            else
                _canvasSurfaces.RemoveAt(i);
        }
        // Layered scenes may use several full-size surfaces. Retain the smaller worker budget.
        var budget = Browser?.Options.ScriptMode == HtmlBrowserScriptMode.TrustedInProcess ? 2 * MaximumCanvasBytes : MaximumCanvasBytes;
        if (bytes > budget - used || _canvasSurfaces.Count >= MaximumCanvasSurfaces) return false;
        _canvasSurfaces.Add(new(canvas));
        return true;
    }
}

internal sealed partial class HtmlScriptHost
{
    private const int MaximumImageDataBytes = 32 * 1024 * 1024;
    private const int MaximumImageDataBuffers = 4096;
    private readonly ConditionalWeakTable<IElement, JsObject> _canvasContexts = new();
    private readonly List<(WeakReference<TypedArrayBuiltins.BufferObject> Buffer, int Bytes)> _canvasImageDataBuffers = [];
    private int _canvasImageDataBytes;
    private JsObject _canvasContextPrototype = null!;
    private JsObject _imageDataPrototype = null!;
    private JsObject _canvasArrayPrototype = null!;
    private JsObject _canvasBufferPrototype = null!;

    private void BindCanvas()
    {
        _canvasArrayPrototype = _engine.Prototype("Uint8ClampedArray");
        _canvasBufferPrototype = _engine.Prototype("ArrayBuffer");
        _canvasContextPrototype = NewObject();
        _imageDataPrototype = NewObject();
        Accessor(_canvasPrototype, "width", e => JsValue.From((double)HtmlCanvas.GetWidth(CanvasElement(e))),
            (e, v) => SetCanvasDimension(CanvasElement(e), "width", v));
        Accessor(_canvasPrototype, "height", e => JsValue.From((double)HtmlCanvas.GetHeight(CanvasElement(e))),
            (e, v) => SetCanvasDimension(CanvasElement(e), "height", v));
        Method(_canvasPrototype, "getContext", 1, (e, a) =>
        {
            var element = CanvasElement(e);
            var kind = Arg(a, 0).ToJsString();
            if (!_page.WebGlRequested && kind is "webgl" or "webgl2" or "experimental-webgl")
            {
                _page.WebGlRequested = true;
                _page.MarkDirty();
                WarnConsole("轻量引擎不支持 WebGL，请切换系统内核");
            }
            if (kind != "2d") return JsValue.Null;
            if (_canvasContexts.TryGetValue(element, out var existing)) return JsValue.From(existing);
            var options = Arg(a, 1).Data as JsObject;
            var readFrequently = options?.Get("willReadFrequently").ToBoolean() ?? false;
            var canvas = _page.GetCanvas(element);
            if (options?.Get("alpha").Data is false) canvas.MakeOpaque();
            return JsValue.From(_canvasContexts.GetValue(element, key => new CanvasContext(canvas, key, readFrequently)
            {
                Prototype = _canvasContextPrototype
            }));
        });
        Accessor(_canvasContextPrototype, "canvas", e => Wrap(Context2D(e).Element));
        BindCanvasDrawing();
        Accessor(_canvasContextPrototype, "globalAlpha", e => JsValue.From(Context2D(e).Canvas.GlobalAlpha),
            (e, v) => Context2D(e).Canvas.GlobalAlpha = v.ToNumber());
        Method(_canvasContextPrototype, "save", 0, (e, _) => { Context2D(e).Canvas.Save(); return JsValue.Undefined; });
        Method(_canvasContextPrototype, "restore", 0, (e, _) => { Context2D(e).Canvas.Restore(); return JsValue.Undefined; });
        Method(_canvasContextPrototype, "fillRect", 4, (e, a) => DrawRect(e, a, clear: false));
        Method(_canvasContextPrototype, "clearRect", 4, (e, a) => DrawRect(e, a, clear: true));
        Method(_canvasContextPrototype, "reset", 0, (e, _) =>
        {
            var context = Context2D(e);
            context.Canvas.Reset();
            return JsValue.Undefined;
        });
        Method(_canvasContextPrototype, "getContextAttributes", 0, (e, _) =>
        {
            var context = Context2D(e);
            var attributes = NewObject();
            attributes.Set("alpha", JsValue.From(!context.Canvas.Opaque));
            attributes.Set("colorSpace", JsValue.From("srgb"));
            attributes.Set("colorType", JsValue.From("unorm8"));
            attributes.Set("desynchronized", JsValue.From(false));
            attributes.Set("willReadFrequently", JsValue.From(context.ReadFrequently));
            return JsValue.From(attributes);
        });
        Method(_canvasContextPrototype, "createImageData", 2, (e, a) =>
        {
            Context2D(e);
            return JsValue.From(Arg(a, 0).Data is CanvasImageData template
                ? NewCanvasImageData(template.Width, template.Height)
                : NewCanvasImageData(PixelInteger(a, 0), PixelInteger(a, 1)));
        });
        Method(_canvasContextPrototype, "getImageData", 4, (e, a) =>
        {
            var canvas = Context2D(e).Canvas;
            var x = PixelInteger(a, 0);
            var y = PixelInteger(a, 1);
            var width = PixelInteger(a, 2);
            var height = PixelInteger(a, 3);
            var data = NewCanvasImageData(width, height);
            canvas.ReadPixels(Math.Min(x, x + width), Math.Min(y, y + height), data.Width, data.Height, data.Bytes);
            return JsValue.From(data);
        });
        Method(_canvasContextPrototype, "putImageData", 3, (e, a) =>
        {
            var canvas = Context2D(e).Canvas;
            if (Arg(a, 0).Data is not CanvasImageData image) throw TypeError("Expected ImageData");
            var x = PixelInteger(a, 1);
            var y = PixelInteger(a, 2);
            var (left, top, right, bottom) = (0, 0, image.Width, image.Height);
            if (a.Length != 3)
            {
                if (a.Length < 7) throw TypeError("putImageData requires three or seven arguments");
                var dx = PixelInteger(a, 3);
                var dy = PixelInteger(a, 4);
                var dw = PixelInteger(a, 5);
                var dh = PixelInteger(a, 6);
                left = (int)Math.Clamp(Math.Min(dx, dx + dw), 0, image.Width);
                top = (int)Math.Clamp(Math.Min(dy, dy + dh), 0, image.Height);
                right = (int)Math.Clamp(Math.Max(dx, dx + dw), 0, image.Width);
                bottom = (int)Math.Clamp(Math.Max(dy, dy + dh), 0, image.Height);
            }
            _projected?.ReadPixels(image.Get("data"), image.Bytes);
            canvas.WritePixels(x, y, image.Width, image.Height, image.Bytes, left, top, right - left, bottom - top);
            return JsValue.Undefined;
        });
    }

    private void SetCanvasDimension(IElement element, string name, JsValue value)
    {
        const double modulus = 4_294_967_296d;
        var number = value.ToNumber();
        var unsigned = double.IsFinite(number) ? (Math.Truncate(number) % modulus + modulus) % modulus : 0;
        element.SetAttribute(name, unsigned.ToString(CultureInfo.InvariantCulture));
        ResetCanvasDimension(element, name);
        _page.MarkDirty();
    }

    private void ResetCanvasDimension(IElement element, string attribute)
    {
        if (HtmlCanvas.IsCanvas(element) && (attribute.Equals("width", StringComparison.OrdinalIgnoreCase) ||
            attribute.Equals("height", StringComparison.OrdinalIgnoreCase))) _page.ResetCanvas(element);
    }

    private static IElement CanvasElement(JsValue receiver) => Element(receiver) is { } element && HtmlCanvas.IsCanvas(element)
        ? element : throw TypeError("Expected a canvas element");
    private static CanvasContext Context2D(JsValue value) => value.Data as CanvasContext ?? throw TypeError("Expected a canvas 2D context");

    private static JsValue DrawRect(JsValue receiver, JsValue[] args, bool clear)
    {
        Context2D(receiver).Canvas.DrawRect(Arg(args, 0).ToNumber(), Arg(args, 1).ToNumber(),
            Arg(args, 2).ToNumber(), Arg(args, 3).ToNumber(), clear);
        return JsValue.Undefined;
    }

    private static double PixelInteger(JsValue[] args, int index)
    {
        var number = Arg(args, index).ToNumber();
        return double.IsFinite(number) && number is >= int.MinValue and <= int.MaxValue
            ? Math.Truncate(number) : throw TypeError("Expected a finite pixel coordinate in the signed 32-bit range");
    }

    private CanvasImageData NewCanvasImageData(double width, double height)
    {
        if (width == 0 || height == 0)
            throw new JsException(JsValue.From(new JsError("IndexSizeError", "ImageData dimensions must be nonzero")));
        width = Math.Abs(width);
        height = Math.Abs(height);
        if (width > HtmlCanvas.MaximumDimension || height > HtmlCanvas.MaximumDimension ||
            !HtmlCanvas.CanAllocate((int)width, (int)height))
            throw new JsException(JsValue.From(new JsError("RangeError", "ImageData exceeds the canvas size limit")));
        var length = (int)width * (int)height * 4;
        if (ImageDataBudgetExceeded(length))
        {
            Interpreter.ChargeNativeWork(_canvasImageDataBuffers.Count);
            _canvasImageDataBuffers.RemoveAll(entry =>
            {
                if (entry.Buffer.TryGetTarget(out _)) return false;
                _canvasImageDataBytes -= entry.Bytes;
                return true;
            });
            if (ImageDataBudgetExceeded(length))
                throw new JsException(JsValue.From(new JsError("RangeError", "Page ImageData allocation limit exceeded")));
        }
        var view = TypedArrayBuiltins.CreateClampedBytes(length, _canvasArrayPrototype, _canvasBufferPrototype);
        _canvasImageDataBuffers.Add((new(view.Buffer), length));
        _canvasImageDataBytes += length;
        return new CanvasImageData((int)width, (int)height, view) { Prototype = _imageDataPrototype };
    }

    private bool ImageDataBudgetExceeded(int length) => length > MaximumImageDataBytes - _canvasImageDataBytes ||
        _canvasImageDataBuffers.Count >= MaximumImageDataBuffers;

    private sealed class CanvasContext(HtmlCanvas canvas, IElement element, bool readFrequently) : JsObject
    {
        internal HtmlCanvas Canvas { get; } = canvas;
        internal IElement Element { get; } = element;
        internal bool ReadFrequently { get; } = readFrequently;
    }

    private sealed class CanvasImageData : JsObject
    {
        private readonly TypedArrayBuiltins.ViewObject _data;
        internal int Width { get; }
        internal int Height { get; }
        internal Span<byte> Bytes => _data.GetClampedBytes();

        internal CanvasImageData(int width, int height, TypedArrayBuiltins.ViewObject data)
        {
            Width = width;
            Height = height;
            _data = data;
            DefineOwnProperty("width", PropertyDescriptor.Data(JsValue.From((double)Width), enumerable: true));
            DefineOwnProperty("height", PropertyDescriptor.Data(JsValue.From((double)Height), enumerable: true));
            DefineOwnProperty("data", PropertyDescriptor.Data(JsValue.From(data), enumerable: true));
            DefineOwnProperty("colorSpace", PropertyDescriptor.Data(JsValue.From("srgb"), enumerable: true));
        }
    }
}
