// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using AngleSharp.Dom;

namespace ShoneHtml;

internal sealed class CssEntryClock(double? start)
{
    private double _end;
    internal bool Finished { get; private set; }
    internal void Include(CssTransition transition) => _end = Math.Max(_end, transition.Delay + transition.Duration);

    internal double Elapsed(double seconds)
    {
        var elapsed = seconds - (start ??= seconds);
        if (elapsed >= _end) Finished = true;
        return elapsed;
    }
}

internal readonly record struct CssTransition(double Duration, double Delay, string Timing);
internal sealed record CssFade(CssFade? Parent, CssEntryClock Clock, CssTransition Transition, double From, double To);

internal sealed partial class HtmlStyles
{
    // Keep declaration runs on either side of nested blocks in their original source order.
    private void ReadStyleBlock(ReadOnlySpan<char> selectors, ReadOnlySpan<char> body, ref int order, string[] media, IElement? link, int depth, bool starting)
    {
        if (depth > 32) return;
        var offset = 0;
        if (!body.Contains('{')) offset = body.Length;
        while (offset < body.Length)
        {
            var next = FindDelimiter(body[offset..], ";{");
            if (next < 0) break;
            var open = offset + next;
            if (body[open] == ';')
            {
                offset = open + 1;
                continue;
            }
            AddRules(selectors, body[..offset], ref order, media, link, starting);
            var header = body[offset..open].Trim();
            body = body[(open + 1)..];
            var end = EndBlock(body);
            if (end < 0) return;
            if (header.Equals("@starting-style", StringComparison.OrdinalIgnoreCase))
                ReadStyleBlock(selectors, body[..end], ref order, media, link, depth + 1, true);
            else if (header is "&")
                ReadStyleBlock(selectors, body[..end], ref order, media, link, depth + 1, starting);
            else if (header.StartsWith("@media", StringComparison.OrdinalIgnoreCase) && header.Length > 6 &&
                     (char.IsWhiteSpace(header[6]) || header[6] == '('))
                ReadStyleBlock(selectors, body[..end], ref order, [.. media, header[6..].Trim().ToString()], link, depth + 1, starting);
            body = body[(end + 1)..];
            offset = 0;
        }
        AddRules(selectors, body, ref order, media, link, starting);
    }

    private void AddRules(ReadOnlySpan<char> selectors, ReadOnlySpan<char> body, ref int order, string[] media, IElement? link, bool starting)
    {
        var declarations = ReadDeclarations(body);
        if (declarations.Length == 0) return;
        while (!selectors.IsEmpty)
        {
            var comma = FindDelimiter(selectors, ",");
            var text = comma < 0 ? selectors : selectors[..comma];
            selectors = comma < 0 ? [] : selectors[(comma + 1)..];
            if (!Rule.TryParse(text, declarations, media, order, out var rule, starting)) continue;
            if (!_rules.TryGetValue(rule.Key, out var list)) _rules.Add(rule.Key, list = []);
            rule.Link = link;
            list.Add(rule);
        }
        order++;
    }

    private HtmlUsedLayout? _priorBoxes;
    private Dictionary<IElement, CssEntryClock>? _previousEntries, _entries;
    private double? _entryStart;

    internal void BeginEntries(HtmlUsedLayout? priorBoxes, TimeSpan? changeTime)
    {
        _priorBoxes = priorBoxes;
        _entryStart = changeTime?.TotalSeconds;
        _previousEntries = priorBoxes is null ? null : _entries;
        _entries = null;
    }

    private void ApplyEntry(IElement element, ref HtmlStyle style, HtmlStyle parent, double rootFont, Declaration[] inline)
    {
        // Only an element without a before-change box can start a new transition. Preserve
        // the original clock when a resize or an unrelated DOM change rebuilds the layout.
        var clock = _entries?.GetValueOrDefault(element) ?? _previousEntries?.GetValueOrDefault(element);
        if (clock is { Finished: true } || clock is null && _priorBoxes?.GetBox(element) is not null) return;
        clock ??= new(_entryStart ?? (_priorBoxes is null ? 0d : null));

        var start = new HtmlStyle(parent.Text);
        var transitions = new TransitionList();
        Dictionary<string, string>? vars = null;
        foreach (var (d, _) in Cascade())
            if (d.IsVariable) (vars ??= new(StringComparer.Ordinal))[d.Name] = d.Value;
        var variables = vars is null ? parent.Variables : ResolveVariables(vars, parent.Variables);
        var finalVariables = style.Variables;
        string? translate = null, rotate = null, scale = null;
        foreach (var (d, starting) in Cascade())
        {
            var transition = !starting && d.Name.StartsWith("transition", StringComparison.Ordinal);
            if (!transition && d.Name is not ("opacity" or "transform" or "translate" or "rotate" or "scale")) continue;
            var value = d.Value;
            if (value.Contains("var(", StringComparison.OrdinalIgnoreCase))
                value = ExpandVariables(value, name => (transition ? finalVariables : variables)?.GetValueOrDefault(name)) ?? "unset";
            if (transition) transitions.Read(d.Name, value);
            else if (d.Name == "translate") translate = starting ? Individual(d.Name, value) : null;
            else if (d.Name == "rotate") rotate = starting ? Individual(d.Name, value) : null;
            else if (d.Name == "scale") scale = starting ? Individual(d.Name, value) : null;
            else Apply(ref start, d with { Value = ResolveViewportUnits(d.Name, value, _width, _height) }, parent, rootFont);
        }
        var fade = transitions.Get("opacity");
        var motion = start.Transform != style.Transform ? transitions.Get("transform") : null;
        // Tailwind v4 emits individual 2D transforms in starting utilities. Compose them
        // before transform, using the same timing when they share one animation plane.
        var prefix = "";
        AddIndividual("translate", translate);
        AddIndividual("rotate", rotate);
        AddIndividual("scale", scale);
        if (prefix.Length != 0) start.Transform = prefix + start.Transform;
        var changed = false;
        if (fade is { } f && start.LocalOpacity != style.LocalOpacity)
        {
            clock.Include(f);
            style.Fade = new(parent.Fade, clock, f, start.LocalOpacity, style.LocalOpacity);
            style.Opacity = 1; // Apply this factor at paint time, including to descendants.
            changed = true;
        }
        if (motion is { } m && start.Transform != style.Transform &&
            style.Animations?.Any(static animation => animation.Transform is not null) != true)
        {
            clock.Include(m);
            style.Animation = new(m.Duration, 1, m.Timing, [(0, start.Transform ?? "none")], clock, m.Delay);
            changed = true;
        }
        if (changed) (_entries ??= new(ReferenceEqualityComparer.Instance))[element] = clock;

        void AddIndividual(string name, string? function)
        {
            if (function is null || transitions.Get(name) is not { } timing) return;
            motion ??= timing;
            prefix += function + " ";
        }

        string? Individual(string name, string value)
        {
            var parts = TransitionList.Split(ResolveViewportUnits("transform", value, _width, _height), " \t\r\n\f");
            var function = $"{name}({string.Join(',', parts)})";
            return CssTransform.IsValid(function) ? function : null;
        }

        IEnumerable<(Declaration Declaration, bool Starting)> Cascade()
        {
            foreach (var rule in _matchingHost)
                foreach (var d in rule.Declarations)
                    if (!d.Important) yield return (d, rule.Starting);
            for (var i = 0; i < 2; i++)
            {
                foreach (var rule in _matching)
                    foreach (var d in rule.Declarations)
                        if (d.Important == (i == 1)) yield return (d, rule.Starting);
                foreach (var d in inline)
                    if (d.Important == (i == 1)) yield return (d, false);
            }
            foreach (var rule in _matchingHost)
                foreach (var d in rule.Declarations)
                    if (d.Important) yield return (d, rule.Starting);
        }
    }

    private sealed class TransitionList
    {
        private string[] _properties = ["all"], _timings = ["ease"];
        private double[] _durations = [0], _delays = [0];

        internal CssTransition? Get(string property)
        {
            for (var i = _properties.Length - 1; i >= 0; i--)
            {
                if (_properties[i] != "all" && _properties[i] != property) continue;
                var duration = _durations[i % _durations.Length];
                var delay = _delays[i % _delays.Length];
                return duration > 0 && duration + delay > 0 ? new(duration, delay, _timings[i % _timings.Length]) : null;
            }
            return null;
        }

        internal void Read(string name, string value)
        {
            var list = Split(value.ToLowerInvariant(), ",");
            if (list.Length == 0) return;
            if (name == "transition-property") _properties = list;
            else if (name == "transition-timing-function") _timings = list;
            else if (name is "transition-duration" or "transition-delay")
            {
                var times = new double[list.Length];
                for (var i = 0; i < times.Length; i++)
                    if (!Time(list[i], out times[i]) || name == "transition-duration" && times[i] < 0) return;
                if (name == "transition-delay") _delays = times; else _durations = times;
            }
            else if (name == "transition")
            {
                var properties = new string[list.Length];
                var timings = new string[list.Length];
                var durations = new double[list.Length];
                var delays = new double[list.Length];
                for (var i = 0; i < list.Length; i++)
                {
                    var count = 0;
                    timings[i] = "ease";
                    foreach (var token in Split(list[i], " \t\r\n\f"))
                    {
                        if (Time(token, out var time))
                        {
                            if (++count == 1 && time >= 0) durations[i] = time;
                            else if (count == 2) delays[i] = time;
                            else return;
                        }
                        else if (token is "linear" or "ease" or "ease-in" or "ease-out" or "ease-in-out" || token.StartsWith("cubic-bezier(")) timings[i] = token;
                        else if (token is "normal" or "allow-discrete") continue;
                        else if (properties[i] is null) properties[i] = token;
                        else return;
                    }
                    properties[i] ??= "all";
                }
                (_properties, _timings, _durations, _delays) = (properties, timings, durations, delays);
            }
        }

        private static bool Time(string token, out double time)
        {
            time = 0;
            var ms = token.EndsWith("ms", StringComparison.Ordinal);
            if (!token.EndsWith('s') || !TryNumber(token.AsSpan(0, token.Length - (ms ? 2 : 1)), out time)) return false;
            if (ms) time /= 1000;
            return true;
        }

        internal static string[] Split(ReadOnlySpan<char> text, string separators)
        {
            List<string> parts = [];
            while (!(text = text.TrimStart()).IsEmpty)
            {
                var end = FindDelimiter(text, separators);
                parts.Add((end < 0 ? text : text[..end]).TrimEnd().ToString());
                if (end < 0) break;
                text = text[(end + 1)..];
            }
            return [.. parts];
        }
    }
}
