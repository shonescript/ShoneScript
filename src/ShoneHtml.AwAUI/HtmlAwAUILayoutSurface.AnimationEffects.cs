using System.Numerics;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.UI;
using ShoneHtml.Layout;
using LayoutRect = ShoneHtml.Layout.Rect;
using UiPoint = AwAUI.Point;
using UiRect = AwAUI.Rect;
using UiSize = AwAUI.Size;

namespace ShoneHtml.AwAUI;

public sealed partial class HtmlAwAUILayoutSurface
{
    private const int MaximumEffectLayers = 8;
    private const double MaximumFilterArea = 8 * 1024 * 1024;
    private const double MaximumEffectReach = 512;
    private readonly Dictionary<HtmlPaintGroup, EffectPaint> _effectPaints = new(ReferenceEqualityComparer.Instance);
    private readonly List<HtmlPaintGroup> _effectOrder = [];
    private readonly Stack<HtmlPaintGroup> _effectPath = new();
    private readonly Stack<OpenEffect> _openEffects = new();
    private readonly List<EffectFragment> _effectFragments = [];

    private struct EffectPaint
    {
        public double Opacity;
        public double InputReach;
        public Filter? Filter;
        public ClipShape? Clip;
        public GroupMask? Mask;
        public LayoutRect ScrollClip;
        public LayoutRect Input;
        public LayoutRect Output;
    }

    private readonly record struct EffectFragment(HtmlDrawItem Item, LayoutRect Bounds, LayoutRect Clip);
    private readonly record struct OpenEffect(HtmlPaintGroup Group, bool Hidden, bool Saved, int Layers,
        LayoutRect Output, GroupMask? Mask);

    private void PaintEffectGroups(DrawingSurfacePaintContext context, HtmlScrollFrame frame)
    {
        var dc = context.DrawingContext;
        var layers = 0;
        try
        {
            // Measure compositing inputs from the *sampled and placed* visible fragments, not the
            // border box of the owner. It may have overflowing children, shadows or replaced pixels.
            foreach (var item in frame.VisibleItems())
            {
                var group = item.EffectGroup;
                var (bounds, clip) = frame.Place(item);
                if (group is not null)
                {
                    EnsureEffectPaint(frame, group);
                    var paint = _effectPaints[group];
                    clip = frame.PaintClip(item, paint.InputReach);
                    var ink = HtmlScrollFrame.Intersect(frame.Place(item, item.PaintBounds).Bounds, clip);
                    if (ink.IsEmpty) continue;
                    paint.Input = Union(paint.Input, ink);
                    _effectPaints[group] = paint;
                }
                _effectFragments.Add(new(item, bounds, clip));
            }
            // Reverse preorder: a child's composited output becomes input for its parent.
            for (var i = _effectOrder.Count - 1; i >= 0; i--)
            {
                var group = _effectOrder[i];
                var paint = _effectPaints[group];
                if (paint.Input.IsEmpty || paint.Opacity <= 0) continue;
                if ((paint.Input.Width * paint.Input.Height) > MaximumFilterArea) paint.Filter = null;
                var output = paint.Filter is { } filter ? Inflate(paint.Input, FilterReach(filter)) : paint.Input;
                output = HtmlScrollFrame.Intersect(output, paint.ScrollClip);
                if (paint.Clip is { } clip) output = HtmlScrollFrame.Intersect(output, clip.Bounds);
                paint.Output = output;
                _effectPaints[group] = paint;
                if (group.Parent is not { } parent) continue;
                var parentPaint = _effectPaints[parent];
                parentPaint.Input = Union(parentPaint.Input, output);
                _effectPaints[parent] = parentPaint;
            }
            foreach (var fragment in _effectFragments)
            {
                MoveEffectStack(dc, fragment.Item.EffectGroup, ref layers);
                if (!_openEffects.TryPeek(out var open) || !open.Hidden)
                    PaintFragment(context, frame, fragment.Item, fragment.Bounds, fragment.Clip);
            }
        }
        finally
        {
            while (_openEffects.Count > 0) CloseEffect(dc, ref layers);
            _effectPath.Clear();
            _effectPaints.Clear();
            _effectOrder.Clear();
            _effectFragments.Clear();
        }
    }

    private void EnsureEffectPaint(HtmlScrollFrame frame, HtmlPaintGroup group)
    {
        for (HtmlPaintGroup? current = group; current is not null && !_effectPaints.ContainsKey(current); current = current.Parent)
            _effectPath.Push(current);
        while (_effectPath.TryPop(out var current))
        {
            var effects = frame.SampleEffects(current);
            var (matrix, translation) = (effects.Matrix, effects.Translation);
            var filter = effects.Blur > 0 ? new Filter(FilterOperation.Blur(
                (float)Math.Min(64, effects.Blur * double.Hypot(matrix.A, matrix.C)),
                (float)Math.Min(64, effects.Blur * double.Hypot(matrix.B, matrix.D)))) : null;
            var parentReach = current.Parent is { } parent ? _effectPaints[parent].InputReach : 0;
            var paint = new EffectPaint
            {
                Opacity = effects.Opacity,
                Filter = filter,
                InputReach = Math.Min(MaximumEffectReach, parentReach + (filter is null ? 0 : FilterReach(filter))),
                ScrollClip = effects.ScrollClip,
                Mask = current.MaskItem is { } source ? CreateGroupMask(frame, source) : null
            };
            if (effects.Clip is { } clip)
            {
                var (rx, ry) = (clip.RadiusX, clip.RadiusY);
                var box = clip.Bounds;
                paint.Clip = new(new RoundRect(new UiRect(0, 0, (float)box.Width, (float)box.Height),
                    new UiSize((float)rx.Top, (float)ry.Top), new UiSize((float)rx.Right, (float)ry.Right),
                    new UiSize((float)rx.Bottom, (float)ry.Bottom), new UiSize((float)rx.Left, (float)ry.Left)),
                    LocalTransform(matrix, box, translation.X, translation.Y));
            }
            _effectPaints.Add(current, paint);
            _effectOrder.Add(current);
        }
    }

    private void MoveEffectStack(DrawingContext dc, HtmlPaintGroup? target, ref int layers)
    {
        while (_openEffects.TryPeek(out var old) && old.Group.Depth > (target?.Depth ?? 0))
            CloseEffect(dc, ref layers);
        while (target is not null && target.Depth > _openEffects.Count)
        {
            _effectPath.Push(target);
            target = target.Parent;
        }
        while (target is not null && _openEffects.TryPeek(out var current) && !ReferenceEquals(current.Group, target))
        {
            CloseEffect(dc, ref layers);
            _effectPath.Push(target);
            target = target.Parent;
        }
        while (_effectPath.TryPop(out var group))
        {
            var paint = _effectPaints[group];
            if (paint.Output.IsEmpty || _openEffects.TryPeek(out var parent) && parent.Hidden)
            {
                _openEffects.Push(new(group, true, false, 0, default, null));
                continue;
            }
            var mask = layers < MaximumEffectLayers ? paint.Mask : null;
            var filter = layers + (mask is null ? 0 : 1) < MaximumEffectLayers ? paint.Filter : null;
            var isolate = mask is not null || layers < MaximumEffectLayers && (paint.Opacity < 1 || filter is not null);
            var save = paint.Clip is not null || isolate;
            if (save) dc.Save();
            // A filtered layer draws without its incoming clip, then composites into it. Apply
            // clip-path outside that layer, and apply the gradient mask to its filtered result.
            if (isolate) dc.ClipRect(ToUiRect(paint.ScrollClip));
            if (paint.Clip is { } clip) clip.Apply(dc);
            var used = 0;
            if (mask is not null)
            {
                mask.Border.Apply(dc);
                dc.PushLayer(new LayerOptions((float)paint.Opacity, BlendMode.SrcOver, ToUiRect(paint.Output)));
                used++;
                if (filter is not null)
                {
                    dc.PushLayer(new LayerOptions(1, BlendMode.SrcOver, ToUiRect(paint.Input), filter));
                    used++;
                }
            }
            else if (isolate)
            {
                dc.PushLayer(new LayerOptions((float)paint.Opacity, BlendMode.SrcOver, ToUiRect(paint.Input), filter));
                used++;
            }
            layers += used;
            _openEffects.Push(new(group, false, save, used, paint.Output, mask));
        }
    }

    private void CloseEffect(DrawingContext dc, ref int layers)
    {
        var open = _openEffects.Pop();
        if (open.Mask is { } mask)
        {
            if (open.Layers == 2) dc.PopLayer();
            PaintGroupMask(dc, mask, ToUiRect(open.Output));
            dc.PopLayer();
        }
        else if (open.Layers != 0) dc.PopLayer();
        if (open.Saved) dc.Restore();
        layers -= open.Layers;
    }

    private static Matrix3x2 LocalTransform(in CssTransform matrix, LayoutRect box, double tx, double ty) => new(
        (float)matrix.A, (float)matrix.B, (float)matrix.C, (float)matrix.D,
        (float)(matrix.A * box.X + matrix.C * box.Y + matrix.E + tx),
        (float)(matrix.B * box.X + matrix.D * box.Y + matrix.F + ty));

    private static double FilterReach(Filter filter)
    {
        filter.GetOutset(out var l, out var t, out var r, out var b);
        return Math.Max(Math.Max(l, r), Math.Max(t, b)) + 1; // Raster rounding.
    }

    private static LayoutRect Inflate(LayoutRect rect, double d) =>
        new(rect.X - d, rect.Y - d, rect.Width + 2 * d, rect.Height + 2 * d);

    private static LayoutRect Union(LayoutRect a, LayoutRect b)
    {
        if (a.IsEmpty) return b;
        if (b.IsEmpty) return a;
        var (x, y) = (Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top));
        return new(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y);
    }

    private readonly record struct ClipShape(RoundRect Shape, Matrix3x2 Transform)
    {
        public LayoutRect Bounds
        {
            get
            {
                var determinant = Transform.GetDeterminant();
                if (Shape.Rect.IsEmpty || determinant == 0 || !float.IsFinite(determinant)) return default;
                var bounds = Shape.Rect.TransformBounds(Transform);
                return bounds.IsFinite ? new(bounds.X, bounds.Y, bounds.Width, bounds.Height) : default;
            }
        }

        public void Apply(DrawingContext dc)
        {
            if (Transform.M11 == 1 && Transform.M22 == 1 && Transform.M12 == 0 && Transform.M21 == 0)
            {
                var moved = Shape.Offset(Transform.M31, Transform.M32);
                if (moved.IsRect) dc.ClipRect(moved.Rect);
                else dc.ClipRoundRect(moved);
                return;
            }
            // Record the projected shape in viewport space so subsequent descendants keep
            // their own matrices and do not inherit a second copy of this transform.
            var path = VectorPath.FromRoundRect(Shape);
            var projected = new PathBuilder();
            var p = 0;
            foreach (var verb in path.Verbs)
                switch (verb)
                {
                    case PathVerb.Move: projected.MoveTo(Project(path.Points[p++])); break;
                    case PathVerb.Line: projected.LineTo(Project(path.Points[p++])); break;
                    case PathVerb.Cubic: projected.CubicTo(Project(path.Points[p++]), Project(path.Points[p++]), Project(path.Points[p++])); break;
                    case PathVerb.Close: projected.Close(); break;
                }
            dc.ClipPath(projected.ToPath());
        }

        private UiPoint Project(UiPoint p)
        {
            var q = Vector2.Transform(new(p.X, p.Y), Transform);
            return new(q.X, q.Y);
        }
    }
}
