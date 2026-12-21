// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using AngleSharp.Dom;

namespace ShoneHtml;

public sealed partial class HtmlPage
{
    private HtmlAnimationTimeline? _cssTimeline;
    private IDocument? _cssDocument;
    private long _cssRevision = -1;
    private bool _hasLayoutTimeline;

    /// <summary>Running keyframe animations, including positive delays but not paused or forward-filled effects.</summary>
    public int RunningCssAnimationCount
    {
        get
        {
            var timeline = GetCssTimeline();
            var now = CssTime(timeline);
            return timeline.Slots.Count(slot => slot.State(now) == "running");
        }
    }

    internal double CssTime(HtmlAnimationTimeline timeline) => FrameClock is not null || !_hasLayoutTimeline
        ? (ScriptHost?.SchedulingTime / 1000 ?? FrameClock?.Invoke().TotalSeconds ?? 0)
        : timeline.LastSample;

    internal void PublishCssTimeline(HtmlAnimationTimeline timeline)
    {
        _cssDocument = Document;
        _cssTimeline = timeline;
        _cssRevision = LayoutRevision;
        _hasLayoutTimeline = true;
    }

    internal HtmlAnimationTimeline GetCssTimeline()
    {
        if (!ReferenceEquals(Document, _cssDocument) || _cssRevision != LayoutRevision)
            CurrentLayoutBoxes();
        if (!ReferenceEquals(Document, _cssDocument))
        {
            _cssDocument = Document;
            _cssTimeline = null;
            _hasLayoutTimeline = false;
        }
        if (_cssTimeline is not null && (_hasLayoutTimeline || _cssRevision == LayoutRevision)) return _cssTimeline;

        // A document can be queried by script before it is mounted in any layout host.
        var timeline = _cssTimeline ??= new();
        timeline.Begin(_cssRevision < 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(CssTime(timeline)));
        var styles = PrepareStyles(GetLayoutMetrics());
        try
        {
            var stack = new Stack<(IElement Element, HtmlStyle Parent)>();
            var rootFont = HtmlTextStyle.Default.FontSize;
            if (Document.DocumentElement is { } root) stack.Push((root, new(HtmlTextStyle.Default)));
            while (stack.TryPop(out var item))
            {
                var style = styles.Compute(item.Element, item.Parent, rootFont);
                if (style.Display == HtmlDisplay.None) continue;
                if (item.Element == Document.DocumentElement) rootFont = style.Text.FontSize;
                if (style.Display != HtmlDisplay.Contents && style.Animations is { } specs) timeline.Bind(item.Element, specs);
                if (style.HasBefore) BindGenerated("before");
                if (style.HasAfter) BindGenerated("after");
                void BindGenerated(string pseudo)
                {
                    var generated = styles.Compute(item.Element, style, rootFont, pseudo: pseudo);
                    if (generated.Display != HtmlDisplay.None && generated.GeneratedContent is not null && generated.Animations is { } animations)
                        timeline.Bind(item.Element, animations, pseudo);
                }
                for (var child = item.Element.LastElementChild; child is not null; child = child.PreviousElementSibling)
                    stack.Push((child, style));
            }
            _cssRevision = LayoutRevision;
            return timeline;
        }
        finally
        {
            styles.EndLayout();
            timeline.End();
        }
    }
}

// Shared by the layout document and script observation. Repeated names have distinct clocks.
internal sealed class HtmlAnimationTimeline
{
    // A generated box shares its DOM owner, not its animation list or clocks.
    private Dictionary<(IElement Element, string? Pseudo), Slot[]> _previous = new();
    private Dictionary<(IElement Element, string? Pseudo), Slot[]> _current = new();
    private double _changeTime;
    internal double LastSample { get; private set; }
    internal IEnumerable<Slot> Slots => _previous.Values.SelectMany(static slots => slots);
    internal TimeSpan ChangeTime => TimeSpan.FromSeconds(_changeTime);
    internal void Begin(TimeSpan? time) => _changeTime = time?.TotalSeconds ?? LastSample;
    internal void Observe(double time) => LastSample = Math.Max(LastSample, time);

    internal void End()
    {
        (_current, _previous) = (_previous, _current);
        _current.Clear();
    }

    internal Slot[] Bind(IElement element, CssKeyframeAnimation[] specs, string? pseudo = null)
    {
        var key = (element, pseudo);
        if (_current.TryGetValue(key, out var bound)) return bound;
        var next = new Slot[specs.Length];
        if (_previous.TryGetValue(key, out var old))
        {
            // CSS matches names from the end of both lists, preserving time through reorders.
            var byName = new Dictionary<string, Stack<Slot>>(StringComparer.Ordinal);
            foreach (var slot in old)
            {
                if (!byName.TryGetValue(slot.Spec.Name, out var list)) byName.Add(slot.Spec.Name, list = new());
                list.Push(slot);
            }
            for (var i = specs.Length - 1; i >= 0; i--)
            {
                var spec = specs[i];
                next[i] = byName.TryGetValue(spec.Name, out var list) && list.TryPop(out var previous)
                    ? previous.Update(spec, _changeTime) : new(element, spec, _changeTime);
            }
        }
        else
        {
            for (var i = 0; i < specs.Length; i++) next[i] = new(element, specs[i], _changeTime);
        }
        return _current[key] = next;
    }

    internal sealed class Slot(IElement element, CssKeyframeAnimation initial, double start)
    {
        internal IElement Element { get; } = element;
        internal CssKeyframeAnimation Spec { get; private set; } = initial;
        internal double Start { get; private set; } = start;
        private double? _pausedAt = initial.Paused ? start : null;
        internal double Elapsed(double now) => Math.Max(0, (_pausedAt ?? now) - Start);
        internal double End => Spec.Delay + (Spec.Duration == 0 ? 0 : Spec.Duration * Spec.Iterations);
        internal string State(double now) => Spec.Paused ? "paused" : Elapsed(now) >= End ? "finished" : "running";

        internal Slot Update(CssKeyframeAnimation spec, double now)
        {
            if (spec.Paused) _pausedAt ??= now;
            else if (_pausedAt is { } since)
            {
                Start += Math.Max(0, now - since);
                _pausedAt = null;
            }
            Spec = spec;
            return this;
        }
    }
}
