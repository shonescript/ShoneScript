// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneHtml.Layout;

// Shared by the fragments of an animated plane. Keep the static prefix and compose
// from the innermost plane outward without walking the DOM or rerunning layout.
internal sealed class HtmlMotion(HtmlMotion? parent, CssTransform prefix, CssTransform underlying,
    CssTransform.Animation? animation, double x, double y)
{
    private readonly HtmlMotion? _parent = parent;
    private readonly CssTransform _prefix = prefix;
    internal double End { get; } = Math.Max(animation?.End ?? 0, parent?.End ?? 0);
    private CssTransform Local(double seconds) =>
        (animation is not null && seconds < animation.End ? animation.Sample(seconds) : underlying).Around(x, y);

    internal CssTransform Sample(double seconds)
    {
        var matrix = CssTransform.Identity;
        for (var plane = this; ; plane = plane._parent)
        {
            matrix = plane.Local(seconds) * matrix;
            if (plane._parent is null) return plane._prefix * matrix;
        }
    }
}

public sealed partial class HtmlScrollFrame
{
    /// <summary>Elapsed document animation time, shared by painting and hit testing.</summary>
    public TimeSpan AnimationTime { get; set; }
    internal bool NeedsAnimationFrame { get; set; }

    private HtmlDrawItem Sample(HtmlDrawItem item)
    {
        if (item.Geometry is not { Motion: { } motion } g || AnimationTime.TotalSeconds >= motion.End) return item;
        NeedsAnimationFrame = true;
        var matrix = motion.Sample(AnimationTime.TotalSeconds);
        if (!matrix.IsFinite) return item;
        return item with
        {
            Geometry = g with { Matrix = matrix, Motion = null },
            Bounds = HtmlDrawItem.Project(g.Box, matrix),
            ImageBounds = g.Image is { } image ? HtmlDrawItem.Project(image, matrix) : null,
            ControlBounds = g.Control is { } control ? HtmlDrawItem.Project(control, matrix) : null
        };
    }
}
