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
    private readonly record struct RuleConditions(string[] Media, bool Starting = false, ContainerQuery? Container = null)
    {
        internal bool TryGroup(ReadOnlySpan<char> header, out RuleConditions nested)
        {
            nested = this;
            header = header.TrimEnd();
            if (header.Equals("@starting-style", StringComparison.OrdinalIgnoreCase))
                nested = this with { Starting = true };
            else if (header.StartsWith("@layer", StringComparison.OrdinalIgnoreCase) &&
                     (header.Length == 6 || char.IsWhiteSpace(header[6]))) return true;
            else if (Group(header, "@supports")) return SupportsCondition(header[9..].Trim().ToString());
            else if (Group(header, "@media"))
                nested = this with { Media = [.. Media, header[6..].Trim().ToString()] };
            else if (Group(header, "@container") && ContainerQuery.Parse(header[10..].Trim(), Container) is { } query)
                nested = this with { Container = query };
            else return false;
            return true;

            static bool Group(ReadOnlySpan<char> text, string name) => text.Length > name.Length &&
                text.StartsWith(name, StringComparison.OrdinalIgnoreCase) && (char.IsWhiteSpace(text[name.Length]) || text[name.Length] == '(');
        }
    }

    // Share the parent list, as if each & were :is(parent-list). This avoids both
    // Cartesian products of lists and exponential string growth from repeated &.
    private sealed class NestingSelectors
    {
        internal readonly List<Rule> Rules = [];
        internal Rule MostSpecific = null!;
    }

    private static void ReadStyleRule(ReadOnlySpan<char> selectors, ReadOnlySpan<char> body, ParsedSheet sheet,
        RuleConditions conditions, IElement? link, int depth, NestingSelectors? parents = null)
    {
        if (depth > 32) return;
        NestingSelectors? group = body.Contains('{') ? new() : null;
        Declaration[] declarations = group is null ? ReadDeclarations(body) : [];
        if (group is null && declarations.Length == 0) return;
        while (!selectors.IsEmpty)
        {
            var comma = FindDelimiter(selectors, ",");
            var text = (comma < 0 ? selectors : selectors[..comma]).Trim();
            selectors = comma < 0 ? [] : selectors[(comma + 1)..];
            if (text.IsEmpty) continue;
            if (parents is not null && !HasNestingSelector(text)) text = string.Concat("& ", text);
            if (!Rule.TryParse(text, declarations, conditions.Media, sheet.Order, out var rule, conditions.Starting, parents)) continue;
            rule.SheetIndex = sheet.Index;
            rule.Link = link;
            rule.Container = conditions.Container;
            if (group is null) sheet.Rules.Add(rule);
            else
            {
                if (group.Rules.Count == 0 || Rule.Compare(rule, group.MostSpecific) > 0) group.MostSpecific = rule;
                group.Rules.Add(rule);
            }
        }
        if (group is null) sheet.Order++;
        else if (group.Rules.Count > 0) ReadStyleBlock(group, body, sheet, conditions, link, depth);
    }

    private static bool HasNestingSelector(ReadOnlySpan<char> text)
    {
        if (!text.Contains('&')) return false;
        var quote = '\0';
        var brackets = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\') { i++; continue; }
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '\'' or '"') quote = c;
            else if (c == '[') brackets++;
            else if (c == ']') brackets--;
            else if (c == '&' && brackets == 0) return true;
        }
        return false;
    }

    // Keep declaration runs on either side of nested blocks in their original source order.
    private static void ReadStyleBlock(NestingSelectors selectors, ReadOnlySpan<char> body, ParsedSheet sheet,
        RuleConditions conditions, IElement? link, int depth)
    {
        if (depth > 32) return;
        var offset = 0;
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
            Emit(body[..offset]);
            var header = body[offset..open].Trim();
            body = body[(open + 1)..];
            var end = EndBlock(body);
            if (end < 0) return;
            if (header.StartsWith("@"))
            {
                if (conditions.TryGroup(header, out var nested))
                    ReadStyleBlock(selectors, body[..end], sheet, nested, link, depth + 1);
            }
            else ReadStyleRule(header, body[..end], sheet, conditions, link, depth + 1, selectors);
            body = body[(end + 1)..];
            offset = 0;
        }
        Emit(body);

        void Emit(ReadOnlySpan<char> run)
        {
            if (run.IsEmpty || selectors.Rules.Count > sheet.RemainingNestedRules) return;
            var declarations = ReadDeclarations(run);
            if (declarations.Length == 0) return;
            // Limit amplification from a long selector list followed by many runs.
            sheet.RemainingNestedRules -= selectors.Rules.Count;
            foreach (var rule in selectors.Rules)
                sheet.Rules.Add(rule with { Declarations = declarations, Media = conditions.Media,
                    Starting = conditions.Starting, Container = conditions.Container, Order = sheet.Order });
            sheet.Order++;
        }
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
