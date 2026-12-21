// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using AngleSharp.Dom;

namespace ShoneHtml.Layout;

// One resolved reference box. Sparse tracks fill missing endpoints with their own
// underlying values, and override each other in list order only while contributing.
internal sealed class HtmlElementMotion
{
    private readonly CssTransform _transform;
    private readonly CssTransform.Animation? _entry;
    private readonly CssFade? _fade;
    private readonly Track[] _tracks;
    private readonly double _opacity, _blur;
    private readonly Inset? _clip;
    private readonly Rect _box;
    private readonly EllipseMotion? _path;
    private readonly double _distance;

    internal HtmlElementMotion(in HtmlStyle style, HtmlAnimationTimeline.Slot[] clocks, Rect box, double rootFont, Rect pathReference = default)
    {
        _box = box;
        var (width, height) = (box.Width, box.Height);
        var font = style.Text.FontSize;
        var underlying = CssTransform.Compose(style.Translate, style.Rotate, style.Scale, style.Transform);
        _transform = CssTransform.Resolve(style.Transform, style.Translate, style.Rotate, style.Scale,
            style.TransformOrigin, width, height, font, rootFont);
        if (style.Animation is { } entry)
            _entry = new(entry, underlying, style.TransformOrigin, width, height, font, rootFont);
        _fade = style.Fade;
        _opacity = style.LocalOpacity;
        _blur = ResolveBlur(style.Blur);
        _clip = ResolveInset(style.Clip);
        if (style.OffsetPath is { } ellipse)
        {
            _path = new(ellipse, pathReference, CssTransform.ResolveOrigin(style.TransformOrigin, width, height, font, rootFont), font, rootFont);
            _distance = ResolveDistance(style.OffsetDistance);
        }
        _tracks = new Track[clocks.Length];
        for (var i = 0; i < _tracks.Length; i++)
        {
            var spec = style.Animations![i];
            _tracks[i] = new(spec, clocks[i], spec.Transform is { } transform
                    ? new CssTransform.Animation(transform, spec.Timing, underlying, style.TransformOrigin, width, height, font, rootFont) : null,
                Complete(spec.Opacity, _opacity, static value => value),
                Complete(spec.Blur, _blur, ResolveBlur), Complete(spec.Clip, _clip, ResolveInset),
                _path is null ? null : Complete(spec.OffsetDistance, _distance, ResolveDistance));
        }

        double ResolveDistance(CssLength length) => length.Resolve(_path!.Length, font, rootFont);
        double ResolveBlur(CssLength length) => length.Resolve(0, font, rootFont);
        Inset? ResolveInset(CssInset? length) => length is { } inset ? new Inset(
            new(inset.Insets.Top.Resolve(height, font, rootFont), inset.Insets.Right.Resolve(width, font, rootFont),
                inset.Insets.Bottom.Resolve(height, font, rootFont), inset.Insets.Left.Resolve(width, font, rootFont)),
            ResolveRadii(inset.RadiusX, width), ResolveRadii(inset.RadiusY, height)) : null;
        CssSides<double> ResolveRadii(CssEdges lengths, double reference) => new(lengths.Top.Resolve(reference, font, rootFont),
            lengths.Right.Resolve(reference, font, rootFont), lengths.Bottom.Resolve(reference, font, rootFont), lengths.Left.Resolve(reference, font, rootFont));
    }

    internal static bool Moves(in HtmlStyle style) => style.Animation is not null || style.OffsetPath is not null ||
        style.Animations is { } animations && Array.Exists(animations, static a => a.Transform is not null);

    internal static bool Effects(in HtmlStyle style) => style.LocalOpacity < 1 || style.Blur != default || style.Clip is not null ||
        style.MaskImage is not null || style.Fade is not null || style.Animations is { } animations &&
        Array.Exists(animations, static a => a.Opacity is not null || a.Blur is not null || a.Clip is not null);

    internal static bool Blurs(in HtmlStyle style) => style.Blur != default ||
        style.Animations is { } animations && Array.Exists(animations, static a => a.Blur is not null);

    internal Sampled Sample(double seconds)
    {
        var (transform, opacity, blur, clip, needsFrame) = (_transform, _opacity, _blur, _clip, false);
        var distance = _distance;
        foreach (var track in _tracks)
        {
            if (track is { Transform: null, Opacity: null, Blur: null, Clip: null, Distance: null }) continue;
            if (!TryProgress(track.Spec, track.Clock, seconds, ref needsFrame, out var progress, out var before)) continue;
            if (track.Transform is { } motion) transform = motion.SampleProgress(progress, before);
            if (track.Opacity is { } alpha) opacity = Interpolate(alpha, progress, before, track.Spec.Timing, Mix);
            if (track.Blur is { } filter) blur = Interpolate(filter, progress, before, track.Spec.Timing, Mix);
            if (track.Clip is { } inset) clip = Interpolate(inset, progress, before, track.Spec.Timing, MixInset);
            if (track.Distance is { } along) distance = Interpolate(along, progress, before, track.Spec.Timing, Mix);
        }
        if (_entry is { } entry && entry.Active(seconds))
        {
            transform = entry.Sample(seconds);
            needsFrame = true;
        }
        if (_fade is { } fade)
        {
            var elapsed = fade.Clock.Elapsed(seconds) - fade.Transition.Delay;
            if (elapsed < fade.Transition.Duration)
            {
                opacity = Mix(fade.From, fade.To, CssTransform.Animation.Ease(Math.Max(0, elapsed / fade.Transition.Duration), fade.Transition.Timing));
                needsFrame = true;
            }
        }
        if (_path is not null) transform = _path.Sample(distance) * transform;
        return new(transform.IsFinite ? transform : _transform, Math.Clamp(opacity, 0, 1),
            Math.Clamp(blur, 0, 48), clip?.ToClip(_box), needsFrame);
    }

    private static bool TryProgress(CssKeyframeAnimation spec, HtmlAnimationTimeline.Slot clock, double seconds,
        ref bool needsFrame, out double progress, out bool before)
    {
        var time = clock.Elapsed(seconds) - spec.Delay;
        var duration = spec.Duration;
        var iterations = spec.Iterations;
        var limit = duration == 0 ? 0 : duration * iterations;
        var phase = time < 0 ? -1 : time < limit ? 0 : 1;
        needsFrame |= phase <= 0 && !spec.Paused;
        progress = 0;
        before = false;
        if (phase < 0 && spec.Fill is not (CssAnimationFill.Backwards or CssAnimationFill.Both) ||
            phase > 0 && spec.Fill is not (CssAnimationFill.Forwards or CssAnimationFill.Both)) return false;
        var count = phase switch { < 0 => 0, > 0 => iterations, _ => time / duration };
        if (!double.IsFinite(count)) count = 0;
        var iteration = Math.Floor(count);
        progress = count - iteration;
        if (phase > 0 && progress == 0 && count > 0)
        {
            iteration--;
            progress = 1;
        }
        var reverse = spec.Direction switch
        {
            CssAnimationDirection.Reverse => true,
            CssAnimationDirection.Alternate => iteration % 2 != 0,
            CssAnimationDirection.AlternateReverse => iteration % 2 == 0,
            _ => false
        };
        before = phase < 0 && !reverse || phase > 0 && reverse;
        if (reverse) progress = 1 - progress;
        return true;
    }

    private static T Interpolate<T>(CssAnimationFrame<T>[] frames, double progress, bool before,
        CssAnimationTiming timing, Func<T, T, double, T> mix)
    {
        var low = 0;
        var high = frames.Length - 1;
        while (high - low > 1)
        {
            var mid = (low + high) / 2;
            if (progress < frames[mid].At || before && progress == frames[mid].At) high = mid;
            else low = mid;
        }
        var (a, b) = (frames[low], frames[high]);
        return mix(a.Value, b.Value, (a.Timing ?? timing).Sample((progress - a.At) / (b.At - a.At), before));
    }

    private static CssAnimationFrame<T>[]? Complete<S, T>(CssAnimationFrame<S>[]? sparse, T underlying, Func<S, T> resolve)
    {
        if (sparse is not { Length: > 0 }) return null;
        var addFirst = sparse[0].At > 0 ? 1 : 0;
        var addLast = sparse[^1].At < 1 ? 1 : 0;
        var frames = new CssAnimationFrame<T>[sparse.Length + addFirst + addLast];
        if (addFirst != 0) frames[0] = new(0, underlying, null);
        if (addLast != 0) frames[^1] = new(1, underlying, null);
        for (var i = 0; i < sparse.Length; i++)
            frames[i + addFirst] = new(sparse[i].At, resolve(sparse[i].Value), sparse[i].Timing);
        return frames;
    }

    private static double Mix(double a, double b, double p) => a + (b - a) * p;

    private static Inset? MixInset(Inset? a, Inset? b, double p) => a is { } x && b is { } y
        ? new Inset(MixSides(x.Insets, y.Insets, p), MixSides(x.RadiusX, y.RadiusX, p), MixSides(x.RadiusY, y.RadiusY, p))
        : p < .5 ? a : b;

    private static CssSides<double> MixSides(CssSides<double> a, CssSides<double> b, double p) =>
        new(Mix(a.Top, b.Top, p), Mix(a.Right, b.Right, p), Mix(a.Bottom, b.Bottom, p), Mix(a.Left, b.Left, p));

    private readonly record struct Track(CssKeyframeAnimation Spec, HtmlAnimationTimeline.Slot Clock, CssTransform.Animation? Transform,
        CssAnimationFrame<double>[]? Opacity, CssAnimationFrame<double>[]? Blur, CssAnimationFrame<Inset?>[]? Clip,
        CssAnimationFrame<double>[]? Distance);
    internal readonly record struct Sampled(CssTransform Transform, double Opacity, double Blur, HtmlInsetClip? Clip, bool NeedsFrame);

    // offset-distance measures arc length, not angle. Tabulate one quadrant once
    // per layout; reflect it to traverse the closed path clockwise from the right.
    private sealed class EllipseMotion
    {
        private const int Steps = 128;
        private const double Step = Math.PI / (2 * Steps);
        private readonly double[] _arc = new double[Steps + 1];
        private readonly double _rx, _ry, _cx, _cy, _ax, _ay;
        internal double Length => 4 * _arc[^1];

        internal EllipseMotion(CssEllipse ellipse, Rect reference, (double X, double Y) anchor, double font, double rootFont)
        {
            (_ax, _ay) = anchor;
            var center = CssTransform.ResolveOrigin(ellipse.Center, reference.Width, reference.Height, font, rootFont);
            (_cx, _cy) = (reference.X + center.X, reference.Y + center.Y);
            _rx = Math.Max(0, ellipse.RadiusX.Resolve(reference.Width, font, rootFont));
            _ry = Math.Max(0, ellipse.RadiusY.Resolve(reference.Height, font, rootFont));
            for (var i = 1; i <= Steps; i++)
            {
                var (sin, cos) = Math.SinCos((i - .5) * Step);
                _arc[i] = _arc[i - 1] + Step * double.Hypot(_rx * sin, _ry * cos);
            }
        }

        internal CssTransform Sample(double distance)
        {
            if (Length <= 0 || !double.IsFinite(distance)) return new(1, 0, 0, 1, _cx - _ax, _cy - _ay);
            var d = distance % Length;
            if (d < 0) d += Length;
            var quarter = _arc[^1];
            var quadrant = Math.Min(3, (int)(d / quarter));
            d -= quadrant * quarter;
            if ((quadrant & 1) != 0) d = quarter - d;
            var index = Array.BinarySearch(_arc, d);
            if (index < 0) index = ~index;
            index = Math.Clamp(index, 1, Steps);
            var fraction = (d - _arc[index - 1]) / (_arc[index] - _arc[index - 1]);
            var (sin, cos) = Math.SinCos((index - 1 + fraction) * Step);
            if (quadrant is 1 or 2) cos = -cos;
            if (quadrant >= 2) sin = -sin;
            // Default offset-rotate:auto follows the tangent. The default anchor
            // is the transform origin of the moving box, not its top-left corner.
            var (s, c) = Math.SinCos(Math.Atan2(_ry * cos, -_rx * sin));
            return new(c, s, -s, c, _cx + _rx * cos - c * _ax + s * _ay, _cy + _ry * sin - s * _ax - c * _ay);
        }
    }

    private readonly record struct Inset(CssSides<double> Insets, CssSides<double> RadiusX, CssSides<double> RadiusY)
    {
        internal HtmlInsetClip ToClip(Rect box)
        {
            var (left, right) = Fit(Insets.Left, Insets.Right, box.Width);
            var (top, bottom) = Fit(Insets.Top, Insets.Bottom, box.Height);
            var bounds = new Rect(box.X + left, box.Y + top, Math.Max(0, box.Width - left - right), Math.Max(0, box.Height - top - bottom));
            var rx = Clamp(RadiusX);
            var ry = Clamp(RadiusY);
            var ratio = Math.Min(Math.Min(Ratio(bounds.Width, rx.Top + rx.Right), Ratio(bounds.Width, rx.Left + rx.Bottom)),
                Math.Min(Ratio(bounds.Height, ry.Top + ry.Left), Ratio(bounds.Height, ry.Right + ry.Bottom)));
            return new(bounds, Scale(rx, ratio), Scale(ry, ratio));

            static (double, double) Fit(double a, double b, double size) => a + b > size && a + b > 0
                ? (a * size / (a + b), b * size / (a + b)) : (a, b);
            static double Ratio(double length, double total) => total <= length ? 1 : length / total;
            static CssSides<double> Clamp(CssSides<double> s) => new(Math.Max(0, s.Top), Math.Max(0, s.Right), Math.Max(0, s.Bottom), Math.Max(0, s.Left));
            static CssSides<double> Scale(CssSides<double> s, double k) => new(s.Top * k, s.Right * k, s.Bottom * k, s.Left * k);
        }
    }
}

// The static prefix only appears on the outermost motion. Static transforms below a
// moving ancestor also carry a plane so they compose in document order.
internal sealed class HtmlMotion(HtmlMotion? parent, CssTransform prefix, CssTransform underlying,
    HtmlElementMotion? animation, double x, double y)
{
    internal HtmlMotion? Parent { get; } = parent;
    internal CssTransform Prefix { get; } = prefix;
    internal CssTransform Local(HtmlScrollFrame frame, ref bool needsFrame)
    {
        if (animation is not { } motion) return underlying.Around(x, y);
        var sampled = frame.SampleMotion(motion);
        needsFrame |= sampled.NeedsFrame;
        return sampled.Transform.Around(x, y);
    }
}

internal sealed class HtmlPaintGroup(HtmlPaintGroup? parent, IElement owner, HtmlElementMotion motion, Point origin,
    CssTransform matrix, HtmlMotion? transform, HtmlScrollRegion? scrollParent, HtmlSticky? sticky, bool fixedPosition, bool mayBlur)
{
    internal HtmlPaintGroup? Parent { get; } = parent;
    internal int Depth { get; } = 1 + (parent?.Depth ?? 0);
    internal IElement Owner { get; } = owner;
    internal HtmlDrawItem? MaskItem { get; set; }
    internal HtmlElementMotion Motion { get; } = motion;
    internal Point Origin { get; } = origin;
    internal CssTransform Matrix { get; } = matrix;
    internal HtmlMotion? Transform { get; } = transform;
    internal HtmlScrollRegion? ScrollParent { get; } = scrollParent;
    internal HtmlSticky? Sticky { get; } = sticky;
    internal bool Fixed { get; } = fixedPosition;
    internal bool HasBlur { get; } = mayBlur || parent?.HasBlur == true;
    internal bool HasViewportFixedDescendants { get; set; }
}

internal readonly record struct HtmlPaintEffects(double Opacity, double Blur, HtmlInsetClip? Clip,
    CssTransform Matrix, Point Translation, Rect ScrollClip);

// The sides hold corner data in clockwise order (TL, TR, BR, BL).
internal readonly record struct HtmlInsetClip(Rect Bounds, CssSides<double> RadiusX, CssSides<double> RadiusY)
{
    internal bool Contains(Point p)
    {
        if (!Bounds.Contains(p)) return false;
        var (l, t, r, b) = (Bounds.Left, Bounds.Top, Bounds.Right, Bounds.Bottom);
        return Corner(l + RadiusX.Top, t + RadiusY.Top, RadiusX.Top, RadiusY.Top, p.X < l + RadiusX.Top && p.Y < t + RadiusY.Top) &&
            Corner(r - RadiusX.Right, t + RadiusY.Right, RadiusX.Right, RadiusY.Right, p.X > r - RadiusX.Right && p.Y < t + RadiusY.Right) &&
            Corner(r - RadiusX.Bottom, b - RadiusY.Bottom, RadiusX.Bottom, RadiusY.Bottom, p.X > r - RadiusX.Bottom && p.Y > b - RadiusY.Bottom) &&
            Corner(l + RadiusX.Left, b - RadiusY.Left, RadiusX.Left, RadiusY.Left, p.X < l + RadiusX.Left && p.Y > b - RadiusY.Left);

        bool Corner(double x, double y, double rx, double ry, bool test)
        {
            if (!test || rx <= 0 || ry <= 0) return true;
            var dx = (p.X - x) / rx;
            var dy = (p.Y - y) / ry;
            return dx * dx + dy * dy <= 1;
        }
    }
}

public sealed partial class HtmlScrollFrame
{
    private const double MaxPaintReach = 512;
    private TimeSpan _animationTime;
    private readonly Dictionary<HtmlElementMotion, HtmlElementMotion.Sampled> _sampledLocal = new();
    private readonly Dictionary<HtmlMotion, (CssTransform Matrix, bool NeedsFrame)> _sampledTransforms = new();
    private readonly Dictionary<HtmlPaintGroup, HtmlPaintEffects> _sampledEffects = new();
    private readonly Stack<HtmlMotion> _pendingMotion = new();

    /// <summary>Elapsed document animation time, shared by painting and hit testing.</summary>
    public TimeSpan AnimationTime
    {
        get => _animationTime;
        set
        {
            _layout.Timeline?.Observe(value.TotalSeconds);
            if (_animationTime == value) return;
            _animationTime = value;
            _sampledLocal.Clear();
            _sampledTransforms.Clear();
            _sampledEffects.Clear();
            NeedsAnimationFrame = false;
            if (_layout.HasMovingScrollRegions) UpdateRegions();
        }
    }

    internal bool NeedsAnimationFrame { get; set; }

    internal HtmlElementMotion.Sampled SampleMotion(HtmlElementMotion motion)
    {
        if (!_sampledLocal.TryGetValue(motion, out var sampled))
            _sampledLocal.Add(motion, sampled = motion.Sample(AnimationTime.TotalSeconds));
        NeedsAnimationFrame |= sampled.NeedsFrame;
        return sampled;
    }

    private CssTransform SampleTransform(HtmlMotion motion)
    {
        var sampled = (Matrix: CssTransform.Identity, NeedsFrame: false);
        for (var current = motion; ; current = current.Parent)
        {
            if (_sampledTransforms.TryGetValue(current, out sampled)) break;
            _pendingMotion.Push(current);
            if (current.Parent is not null) continue;
            sampled.Matrix = current.Prefix;
            break;
        }
        while (_pendingMotion.TryPop(out var next))
        {
            var composed = sampled.Matrix * next.Local(this, ref sampled.NeedsFrame);
            if (composed.IsFinite) sampled.Matrix = composed;
            _sampledTransforms.Add(next, sampled);
        }
        NeedsAnimationFrame |= sampled.NeedsFrame;
        return sampled.Matrix;
    }

    internal HtmlPaintEffects SampleEffects(HtmlPaintGroup group)
    {
        var local = SampleMotion(group.Motion);
        if (_sampledEffects.TryGetValue(group, out var effects)) return effects;
        var (translate, _) = ContentSpace(group.ScrollParent, group.Fixed);
        if (group.Sticky is { } sticky) translate = Stick(sticky, translate, group.ScrollParent);
        var matrix = group.Transform is { } motion ? SampleTransform(motion) : group.Matrix;
        _sampledEffects.Add(group, effects = new(local.Opacity, local.Blur,
            local.Clip is { } clip ? clip with { Bounds = clip.Bounds.Offset(group.Origin) } : null,
            matrix, translate, PaintClip(group.HasViewportFixedDescendants ? null : group.ScrollParent, MaxPaintReach)));
        return effects;
    }

    internal HtmlDrawItem Sample(HtmlDrawItem item)
    {
        if (item.Geometry is not { Motion: { } motion } g) return item;
        var matrix = SampleTransform(motion);
        return item with
        {
            Geometry = g with { Matrix = matrix, Motion = null },
            Bounds = HtmlDrawItem.Project(g.Box, matrix),
            ImageBounds = g.Image is { } image ? HtmlDrawItem.Project(image, matrix) : null,
            ControlBounds = g.Control is { } control ? HtmlDrawItem.Project(control, matrix) : null
        };
    }

    private double ObserveEffects(HtmlPaintGroup? group)
    {
        var reach = 0d;
        for (; group is not null; group = group.Parent)
        {
            var effects = SampleEffects(group);
            if (effects.Blur <= 0) continue;
            var m = effects.Matrix;
            var scale = Math.Max(Math.Abs(m.A) + Math.Abs(m.C), Math.Abs(m.B) + Math.Abs(m.D));
            reach += Math.Min(192, effects.Blur * 3 * scale) + 2; // Include filter/raster rounding.
        }
        return Math.Min(MaxPaintReach, reach);
    }

    private bool WithinEffectClips(HtmlPaintGroup? group, Point point)
    {
        for (; group is not null; group = group.Parent)
        {
            var effects = SampleEffects(group);
            if (effects.Clip is { } clip && (!InversePoint(point - effects.Translation, effects.Matrix, out var local) || !clip.Contains(local)))
                return false;
        }
        return true;
    }

    internal static bool InversePoint(Point point, CssTransform m, out Point local)
    {
        local = default;
        var det = m.Determinant;
        if (det == 0 || !double.IsFinite(det)) return false;
        var (x, y) = (point.X - m.E, point.Y - m.F);
        local = new((m.D * x - m.C * y) / det, (m.A * y - m.B * x) / det);
        return true;
    }

    internal Rect PaintClip(HtmlDrawItem item, double viewportOutset) => PaintClip(item.ScrollParent, viewportOutset);

    private Rect PaintClip(HtmlScrollRegion? parent, double viewportOutset)
    {
        if (viewportOutset <= 0) return parent is null ? _viewport : _regions[parent.Index].Clip;
        var viewport = Expand(_viewport, Math.Min(viewportOutset, MaxPaintReach));
        return parent is null ? viewport : Intersect(viewport, _regions[parent.Index].ScrollClip);
    }

    private static Rect Expand(Rect r, double d) => new(r.X - d, r.Y - d, r.Width + d * 2, r.Height + d * 2);
}
