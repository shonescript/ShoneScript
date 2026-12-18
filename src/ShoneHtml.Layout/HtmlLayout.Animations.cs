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
    private CssTransform Local(double seconds, ref bool active)
    {
        if (animation is null || !animation.Active(seconds)) return underlying.Around(x, y);
        active = true;
        return animation.Sample(seconds).Around(x, y);
    }

    internal CssTransform Sample(double seconds, out bool active)
    {
        active = false;
        var matrix = CssTransform.Identity;
        for (var plane = this; ; plane = plane._parent)
        {
            matrix = plane.Local(seconds, ref active) * matrix;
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
        var seconds = AnimationTime.TotalSeconds;
        if (item.Fade is { } fade) item = SampleOpacity(item, fade, seconds);
        if (item.Geometry is not { Motion: { } motion } g) return item;
        var matrix = motion.Sample(seconds, out var active);
        if (!active) return item;
        NeedsAnimationFrame = true;
        if (!matrix.IsFinite) return item;
        return item with
        {
            Geometry = g with { Matrix = matrix, Motion = null },
            Bounds = HtmlDrawItem.Project(g.Box, matrix),
            ImageBounds = g.Image is { } image ? HtmlDrawItem.Project(image, matrix) : null,
            ControlBounds = g.Control is { } control ? HtmlDrawItem.Project(control, matrix) : null
        };
    }

    private HtmlDrawItem SampleOpacity(HtmlDrawItem item, CssFade fade, double seconds)
    {
        var opacity = 1d;
        for (var current = fade; current is not null; current = current.Parent)
        {
            var transition = current.Transition;
            var elapsed = current.Clock.Elapsed(seconds) - transition.Delay;
            if (elapsed >= transition.Duration) opacity *= current.To;
            else
            {
                NeedsAnimationFrame = true;
                var p = CssTransform.Animation.Ease(Math.Max(0, elapsed / transition.Duration), transition.Timing);
                opacity *= Math.Clamp(current.From + (current.To - current.From) * p, 0, 1);
            }
        }
        if (opacity == 1) return item with { Fade = null };
        var borders = item.Borders;
        if (borders is { Colors: var c }) borders = borders with { Colors = new(Fade(c.Top), Fade(c.Right), Fade(c.Bottom), Fade(c.Left)) };
        return item with
        {
            Fade = null,
            Opacity = item.Opacity * opacity,
            Background = Fade(item.Background),
            BorderColor = Scale(item.BorderColor),
            Borders = borders,
            TextStyle = item.TextStyle with { Color = Scale(item.TextStyle.Color) },
            TextDecoration = item.TextDecoration is { } d ? d with { Opacity = d.Opacity * opacity } : null
        };

        HtmlColor Scale(HtmlColor color) => color with { A = (byte)Math.Round(color.A * opacity) };
        HtmlColor? Fade(HtmlColor? color) => color is { } ink ? Scale(ink) : null;
    }
}
