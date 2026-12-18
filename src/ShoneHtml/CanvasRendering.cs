using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render;
using ShoneJs.Runtime;
using Rect = AwAUI.Rect;
using UiColor = AwAUI.Color;

namespace ShoneHtml;

internal sealed class CanvasGradient(float[] args) : JsObject
{
    internal readonly List<GradientStop> Stops = [];
    internal Paint Paint()
    {
        if (Stops.Count == 0) return UiColor.Transparent;
        if (Stops.Count == 1) return Stops[0].Color;
        var a = args;
        return a.Length switch
        {
            4 => new LinearGradientBrush(new(a[0], a[1]), new(a[2], a[3]), Stops),
            6 => new RadialGradientBrush(new(a[3], a[4]), a[5], new(a[0], a[1]), a[2], Stops),
            _ => new ConicGradientBrush(new(a[1], a[2]), a[0], Stops)
        };
    }
}

internal sealed class CanvasPattern(HtmlRendererPixels image, string repeat) : JsObject
{
    internal Matrix3x2 Transform = Matrix3x2.Identity;
    internal void Apply(byte[] rgba, int width, Matrix3x2 ctm)
    {
        if (!Matrix3x2.Invert(Transform * ctm, out var inv)) { Array.Clear(rgba); return; }
        for (var i = 0; i < rgba.Length; i += 4)
        {
            var pixel = rgba.AsSpan(i, 4);
            if (pixel[3] == 0) continue;
            var p = Vector2.Transform(new Vector2(i / 4 % width + 0.5f, i / 4 / width + 0.5f), inv);
            var x = (int)MathF.Floor(p.X);
            var y = (int)MathF.Floor(p.Y);
            if (repeat is "repeat" or "repeat-x") x = (x % image.Width + image.Width) % image.Width;
            if (repeat is "repeat" or "repeat-y") y = (y % image.Height + image.Height) % image.Height;
            if ((uint)x >= image.Width || (uint)y >= image.Height) { pixel.Clear(); continue; }
            var coverage = pixel[3];
            image.Rgba.AsSpan((y * image.Width + x) * 4, 4).CopyTo(pixel);
            pixel[3] = (byte)((pixel[3] * coverage + 127) / 255);
        }
    }
}

internal sealed partial class HtmlCanvas
{
    internal sealed record DrawState
    {
        internal object Fill = Color.FromRgb(0, 0, 0), StrokeStyle = Color.FromRgb(0, 0, 0);
        internal double Alpha = 1;
        internal Matrix3x2 Transform = Matrix3x2.Identity;
        internal VectorPath[] Clip = [];
        internal string Composite = "source-over", Cap = "butt", Join = "miter";
        internal float LineWidth = 1, Miter = 10, DashOffset;
        internal float[] Dash = [];
        internal Color Shadow;
        internal float ShadowX, ShadowY, Blur;
        internal string FilterText = "none";
        internal FilterOperation[] Filters = [];
        internal bool HasShadow => Shadow.A > 0 && (ShadowX != 0 || ShadowY != 0 || Blur != 0);
        internal bool HasEffects => Filters.Length > 0 || HasShadow;
        internal bool Smooth = true;
        internal string Quality = "low", Font = "10px sans-serif", Align = "start", Baseline = "alphabetic", Direction = "inherit";
        internal string Kerning = "auto", LetterSpacing = "0px", WordSpacing = "0px";
        internal Stroke Pen => new(LineWidth, Cap switch { "round" => StrokeCap.Round, "square" => StrokeCap.Square, _ => StrokeCap.Butt },
            Join switch { "round" => StrokeJoin.Round, "bevel" => StrokeJoin.Bevel, _ => StrokeJoin.Miter }, Miter, Dash, DashOffset);
    }

    internal static bool ValidMode(string value) => value is "source-over" or "source-in" or "source-out" or "source-atop"
        or "destination-over" or "destination-in" or "destination-out" or "destination-atop" or "lighter" or "copy" or "xor" || Modes.ContainsKey(value);
    private static readonly Dictionary<string, BlendMode> Modes = new()
    {
        ["multiply"] = BlendMode.Multiply, ["screen"] = BlendMode.Screen,
        ["overlay"] = BlendMode.Overlay, ["darken"] = BlendMode.Darken, ["lighten"] = BlendMode.Lighten,
        ["color-dodge"] = BlendMode.ColorDodge, ["color-burn"] = BlendMode.ColorBurn, ["hard-light"] = BlendMode.HardLight,
        ["soft-light"] = BlendMode.SoftLight, ["difference"] = BlendMode.Difference, ["exclusion"] = BlendMode.Exclusion,
        ["hue"] = BlendMode.Hue, ["saturation"] = BlendMode.Saturation, ["color"] = BlendMode.Color, ["luminosity"] = BlendMode.Luminosity
    };

    internal static UiColor ToUi(Color c) => UiColor.FromRgba(c.R, c.G, c.B, c.A);
    private static UiColor ToUi(Color c, float alpha) => new(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f * alpha);
    private static Paint Brush(object style) => style switch
    {
        Color c => ToUi(c), CanvasGradient g => g.Paint(), _ => UiColor.White
    };

    internal void PaintRectangle(double x, double y, double w, double h, bool clear, bool stroke)
    {
        if (stroke && (w == 0 || h == 0) && (w != 0 || h != 0))
        {
            PaintPath(new PathBuilder().MoveTo((float)x, (float)y).LineTo((float)(x + w), (float)(y + h)).ToPath(), true);
            return;
        }
        if (w == 0 || h == 0) return;
        var rect = new Rect((float)Math.Min(x, x + w), (float)Math.Min(y, y + h), (float)Math.Abs(w), (float)Math.Abs(h));
        PaintPath(VectorPath.FromRect(rect), stroke, clear);
    }

    internal VectorPath? LocalPath(CanvasPath? path, FillRule rule)
    {
        if (path != null) return path.Snapshot().WithFillRule(rule);
        return Matrix3x2.Invert(State.Transform, out var inv) ? CanvasPath.Map(Path.Snapshot(), inv).WithFillRule(rule) : null;
    }

    internal void PaintPath(VectorPath path, bool stroke, bool clear = false)
    {
        var style = clear ? UiWhite : stroke ? State.StrokeStyle : State.Fill;
        Render(dc =>
        {
            if (stroke) dc.StrokePath(path, Brush(style), State.Pen);
            else dc.FillPath(path, Brush(style));
        }, style as CanvasPattern, clear);
    }
    private static readonly Color UiWhite = Color.FromRgb(255, 255, 255);

    internal bool Hit(VectorPath path, float x, float y, bool stroke)
    {
        // Sample a small area centered on the query in device space, independent of clip and paint.
        using var dc = new DrawingContext();
        dc.Transform(State.Transform * Matrix3x2.CreateTranslation(-x, -y) * Matrix3x2.CreateScale(8) * Matrix3x2.CreateTranslation(.5f, .5f));
        if (stroke) dc.StrokePath(path, UiColor.White, State.Pen);
        else dc.FillPath(path, UiColor.White);
        return Raster(dc, 1, 1)[3] != 0;
    }

    internal static byte[] Raster(DrawingContext dc, int width, int height)
    {
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new AwAUI.PixelSize(width, height), 1);
        target.Render(dc.Finish(), new RenderOptions(UiColor.Transparent));
        return target.Bitmap.ToRgbaUnpremultiplied();
    }

    internal void DrawImage(HtmlRendererPixels image, Rect source, Rect destination)
    {
        Interpreter.ChargeNativeWork(image.Rgba.Length / 16);
        var cached = page.GetDrawingBitmap(image);
        using var temporary = cached is null ? Bitmap.FromRgbaUnpremultiplied(image.Rgba, new(image.Width, image.Height)) : null;
        var bitmap = cached ?? temporary!;
        var sampling = State.Smooth ? ImageSampling.Linear : ImageSampling.Nearest;
        if (cached is not null && _rgba is null && !_gpuDisabled &&
            State.Composite == "source-over" && !State.HasEffects)
        {
            if (State.Alpha <= 0) return;
            RecordGpuImage(bitmap, source, destination, sampling, State);
            return;
        }
        if (cached is not null && _rgba is null && !_gpuDisabled && TryGpuBlend(State.Composite, out _))
        {
            Render(dc => dc.DrawImage(bitmap, source, destination, sampling));
            return;
        }
        if (cached is not null && State.Transform.IsIdentity && State.Clip.Length == 0 && !State.HasEffects &&
            State.Composite is "source-over" or "lighter" or "source-atop" && CanAllocate(Width, Height) &&
            source == new Rect(0, 0, image.Width, image.Height) && destination.Width >= 128)
        {
            // Repeated immutable layers: resample once. Only the source is reusable;
            // alpha and Porter-Duff compositing must still run on every draw.
            int width = Width, height = Height;
            Interpreter.ChargeNativeWork((long)width * height);
            if (!EnsurePixels(width, height)) return;
            var pixels = page.GetScaledLayer(bitmap, destination, sampling, width, height);
            Composite(pixels, null, State.Composite, State.Alpha, width, width, 0, 0);
            PixelsChanged();
            return;
        }
        MaterializeGpuDisplayList();
        Render(dc => dc.DrawImage(bitmap, source, destination, sampling), allowGpu: false);
    }

    private void Render(Action<DrawingContext> draw, CanvasPattern? pattern = null, bool clear = false, bool allowGpu = true)
    {
        var (w, h) = (Width, Height);
        var state = State;
        if (!CanAllocate(w, h) || !Matrix3x2.Invert(state.Transform, out _)) return;
        var op = clear ? "destination-out" : state.Composite;
        if (allowGpu && _rgba is null && !_gpuDisabled && pattern is null && TryGpuBlend(op, out var gpuBlend))
        {
            RecordGpu(dc =>
            {
                dc.Save();
                dc.Transform(state.Transform);
                foreach (var clip in state.Clip) dc.ClipPath(clip);
                var needsLayer = gpuBlend != BlendMode.SrcOver || state.Alpha < 1 || state.HasEffects;
                if (needsLayer)
                {
                    Filter? filter = null;
                    if (!clear && state.HasEffects)
                    {
                        var effects = new List<FilterOperation>(state.Filters);
                        if (state.HasShadow) effects.Add(FilterOperation.DropShadow(state.ShadowX, state.ShadowY,
                            state.Blur / 2, ToUi(state.Shadow)));
                        filter = new Filter(effects);
                    }
                    dc.PushLayer(new LayerOptions(clear ? 1 : (float)state.Alpha, gpuBlend,
                        new Rect(0, 0, w, h), filter));
                }
                draw(dc);
                if (needsLayer) dc.PopLayer();
                dc.Restore();
            });
            return;
        }
        MaterializeGpuDisplayList();
        // A small mark on a large canvas should only allocate and composite its own bounds.
        if (pattern == null && state.Clip.Length == 0 && (clear || !state.HasEffects) && op is "source-over" or "destination-out")
        {
            using var recording = new DrawingContext();
            recording.Transform(state.Transform);
            draw(recording);
            var list = recording.Finish();
            var bounds = list.Bounds;
            var x = (int)Math.Clamp(MathF.Floor(bounds.X) - 1, 0, w);
            var y = (int)Math.Clamp(MathF.Floor(bounds.Y) - 1, 0, h);
            var columns = (int)Math.Clamp(MathF.Ceiling(bounds.X + bounds.Width) + 1, 0, w) - x;
            var rows = (int)Math.Clamp(MathF.Ceiling(bounds.Y + bounds.Height) + 1, 0, h) - y;
            if (columns <= 0 || rows <= 0 || x < 0 || y < 0) return;
            Interpreter.ChargeNativeWork((long)columns * rows);
            if (!EnsurePixels(w,h)) return;
            using var region = new DrawingContext();
            region.Translate(-x, -y);
            region.DrawDisplayList(list);
            var pixels = Raster(region, columns, rows);
            Composite(pixels, null, op, clear ? 1 : state.Alpha, w, columns, x, y);
            PixelsChanged();
            return;
        }
        Interpreter.ChargeNativeWork((long)w * h * (1 + state.Filters.Length + state.Clip.Length));
        if (!EnsurePixels(w, h)) return;
        using var dc = new DrawingContext();
        var blend = Modes.TryGetValue(op, out var mode);
        var area = new Rect(0, 0, w, h);
        using var background = blend ? Bitmap.FromRgbaUnpremultiplied(_rgba!, new(w, h)) : null;
        if (background != null) dc.DrawImage(background, area);
        Filter? filter = null;
        if (!clear && state.HasEffects)
        {
            var effects = new List<FilterOperation>(state.Filters);
            if (state.HasShadow) effects.Add(FilterOperation.DropShadow(state.ShadowX, state.ShadowY, state.Blur / 2, ToUi(state.Shadow)));
            filter = new Filter(effects);
        }
        if (blend || filter != null) dc.PushLayer(new LayerOptions(blend ? (float)state.Alpha : 1, mode, null, filter));
        using var mask = pattern is null ? null : new DrawingContext();
        var target = mask ?? dc;
        target.Transform(state.Transform);
        draw(target);
        using var tile = mask is null ? null : PatternBitmap(mask, pattern!, state.Transform, w, h);
        if (tile != null) dc.DrawImage(tile, area);
        if (blend || filter != null) dc.PopLayer();
        var source = Raster(dc, w, h);
        byte[]? coverage = null;
        if (state.Clip.Length > 0)
        {
            using var clips = new DrawingContext();
            foreach (var clip in state.Clip) clips.ClipPath(clip);
            clips.FillRect(area, UiColor.White);
            coverage = Raster(clips, w, h);
        }
        Composite(source, coverage, blend ? "copy" : op, clear || blend ? 1 : state.Alpha, w, w, 0, 0);
        PixelsChanged();
    }

    // Porter-Duff operates over the entire clipped canvas, including transparent source pixels.
    // AwAUI 0.2.4 lacks several of these operators, so combine its rasterized layers here.
    private static bool TryGpuBlend(string operation, out BlendMode blend)
    {
        blend = operation switch
        {
            "source-over" => BlendMode.SrcOver, "copy" => BlendMode.Src,
            "source-atop" => BlendMode.SrcAtop,
            "destination-in" => BlendMode.DstIn, "destination-out" => BlendMode.DstOut,
            "lighter" => BlendMode.Plus,
            _ when Modes.TryGetValue(operation, out var mode) => mode,
            _ => BlendMode.SrcOver
        };
        return operation is "source-over" or "copy" or "source-atop" or "destination-in" or "destination-out" or "lighter" ||
            Modes.ContainsKey(operation);
    }

    private void Composite(byte[] source, byte[]? clip, string op, double alpha, int stride, int columns, int x, int y)
    {
        var dst = _rgba!;
        if (op == "source-over" && alpha == 1 && clip is null)
        {
            int destination = (y * stride + x) * 4;
            for (int index = 0, col = 0; index < source.Length; index += 4, destination += 4, col++)
            {
                if (col == columns)
                {
                    destination += (stride - columns) * 4;
                    col = 0;
                }

                var sourceAlpha = source[index + 3];
                if (sourceAlpha == 0) continue;
                if (sourceAlpha == 255)
                {
                    dst[destination] = source[index];
                    dst[destination + 1] = source[index + 1];
                    dst[destination + 2] = source[index + 2];
                    dst[destination + 3] = 255;
                    continue;
                }

                var sourceOpacity = sourceAlpha / 255d;
                var destinationOpacity = dst[destination + 3] / 255d;
                var outputOpacity = sourceOpacity + destinationOpacity * (1 - sourceOpacity);
                dst[destination + 3] = Byte(outputOpacity * 255);
                for (int channel = 0; channel < 3; channel++)
                    dst[destination + channel] = Byte((source[index + channel] * sourceOpacity +
                        dst[destination + channel] * destinationOpacity * (1 - sourceOpacity)) / outputOpacity);
            }
            return;
        }

        int i = (y * stride + x) * 4;
        for (int index = 0, col = 0; index < source.Length; index += 4, i += 4, col++)
        {
            if (col == columns) { i += (stride - columns) * 4; col = 0; }
            if (source[index + 3] == 0 && op is "source-over" or "source-atop" or "lighter") continue;
            var coverage = clip == null ? 1 : clip[index + 3] / 255d;
            if (coverage == 0) continue;
            var s = source[index + 3] * alpha / 255;
            var d = dst[i + 3] / 255d;
            var (fs, fd) = op switch
            {
                "source-in" => (d, 0d), "source-out" => (1 - d, 0d), "source-atop" => (d, 1 - s),
                "destination-over" => (1 - d, 1d), "destination-in" => (0d, s), "destination-out" => (0d, 1 - s),
                "destination-atop" => (1 - d, s), "copy" => (1d, 0d), "xor" => (1 - d, 1 - s),
                "lighter" => (1d, 1d), _ => (1d, 1 - s)
            };
            if (fs * s == 0 && fd == 1) continue;
            var a = fs * s * coverage;
            var b = d * (fd * coverage + 1 - coverage);
            var output = Opaque ? 1 : Math.Min(1, a + b);
            dst[i + 3] = Byte(output * 255);
            for (int j = 0; j < 3; j++)
                dst[i + j] = dst[i + 3] == 0 ? (byte)0 : Byte((source[index + j] * a + dst[i + j] * b) / output);
        }
    }

    private static Bitmap PatternBitmap(DrawingContext dc, CanvasPattern pattern, Matrix3x2 matrix, int width, int height)
    {
        var pixels = Raster(dc, width, height);
        pattern.Apply(pixels, width, matrix);
        return Bitmap.FromRgbaUnpremultiplied(pixels, new(width, height));
    }
}
