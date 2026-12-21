// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text;

namespace ShoneHtml;

// @starting-style uses the separate transition clock and its existing interpolation path.
internal sealed record CssAnimation(double Duration, double Iterations, string Timing, (double At, string Transform)[] Frames,
    CssEntryClock? Entry = null, double Delay = 0);

internal enum CssAnimationDirection { Normal, Reverse, Alternate, AlternateReverse }
internal enum CssAnimationFill { None, Forwards, Backwards, Both }
[Flags]
internal enum CssAnimationProperty { None = 0, Transform = 1, Opacity = 2, Blur = 4, Clip = 8, Translate = 16, Rotate = 32, Scale = 64, OffsetDistance = 128 }

internal sealed record CssEllipse(CssLength RadiusX, CssLength RadiusY, string? Center);
internal readonly record struct CssInset(CssEdges Insets, CssEdges RadiusX, CssEdges RadiusY);
internal readonly record struct CssAnimationFrame<T>(double At, T Value, CssAnimationTiming? Timing);
internal sealed record CssKeyframeAnimation(string Name, int Index, double Duration, double Delay, double Iterations,
    CssAnimationDirection Direction, CssAnimationFill Fill, bool Paused, CssAnimationTiming Timing,
    CssAnimationFrame<string>[]? Transform, CssAnimationFrame<double>[]? Opacity,
    CssAnimationFrame<CssLength>[]? Blur, CssAnimationFrame<CssInset?>[]? Clip, CssAnimationFrame<CssLength>[]? OffsetDistance);

internal readonly record struct CssAnimationTiming
{
    private enum Kind { Identity, Bezier, Steps, Linear }
    private readonly Kind _kind;
    private readonly double _x1, _y1, _x2, _y2;
    private readonly (double At, double Output)[]? _points;
    private readonly int _steps, _jumpStart, _jumpEnd;

    private CssAnimationTiming(double x1, double y1, double x2, double y2) =>
        (_kind, _x1, _y1, _x2, _y2) = (Kind.Bezier, x1, y1, x2, y2);
    private CssAnimationTiming(int count, int start, int end) =>
        (_kind, _steps, _jumpStart, _jumpEnd) = (Kind.Steps, count, start, end);
    private CssAnimationTiming((double, double)[] points) => (_kind, _points) = (Kind.Linear, points);

    internal static readonly CssAnimationTiming Ease = new(.25, .1, .25, 1);

    internal double Sample(double progress, bool before = false)
    {
        switch (_kind)
        {
            case Kind.Bezier:
                if (progress is 0 or 1) return progress;
                static double Curve(double t, double a, double b) => t * (3 * (1 - t) * ((1 - t) * a + t * b) + t * t);
                double low = 0, high = 1;
                for (var i = 0; i < 24; i++)
                {
                    var mid = (low + high) / 2;
                    if (Curve(mid, _x1, _x2) < progress) low = mid; else high = mid;
                }
                return Curve((low + high) / 2, _y1, _y2);
            case Kind.Steps:
                var scaled = progress * _steps;
                var step = Math.Floor(scaled);
                var index = step + _jumpStart - (before && step == scaled ? 1 : 0);
                var jumps = (double)_steps + _jumpStart + _jumpEnd - 1;
                if (progress >= 0) index = Math.Max(0, index);
                if (progress <= 1) index = Math.Min(jumps, index);
                return index / jumps;
            case Kind.Linear:
                var points = _points!;
                var left = 0;
                var right = points.Length;
                while (left < right)
                {
                    var mid = left + (right - left) / 2;
                    if (points[mid].At <= progress) left = mid + 1; else right = mid;
                }
                var end = Math.Clamp(left, 1, points.Length - 1);
                var (a, y) = points[end - 1];
                var (b, z) = points[end];
                return a == b ? (left == 0 ? y : z) : y + (z - y) * (progress - a) / (b - a);
            default:
                return progress;
        }
    }

    internal static bool TryParse(string value, out CssAnimationTiming result)
    {
        result = default;
        switch (value.ToLowerInvariant())
        {
            case "linear": return true;
            case "ease": result = Ease; return true;
            case "ease-in": result = new(.42, 0, 1, 1); return true;
            case "ease-out": result = new(0, 0, .58, 1); return true;
            case "ease-in-out": result = new(.42, 0, .58, 1); return true;
            case "step-start": result = new(1, 1, 0); return true;
            case "step-end": result = new(1, 0, 1); return true;
        }
        if (HtmlStyles.TryAnimationFunction(value, "cubic-bezier", out var args))
        {
            if (HtmlStyles.AnimationList(args) is not { Count: 4 } numbers ||
                !HtmlStyles.TryNumber(numbers[0], out var x1) || x1 is < 0 or > 1 ||
                !HtmlStyles.TryNumber(numbers[1], out var y1) ||
                !HtmlStyles.TryNumber(numbers[2], out var x2) || x2 is < 0 or > 1 ||
                !HtmlStyles.TryNumber(numbers[3], out var y2)) return false;
            result = new(x1, y1, x2, y2);
            return true;
        }
        if (HtmlStyles.TryAnimationFunction(value, "steps", out args))
        {
            if (HtmlStyles.AnimationList(args) is not { Count: 1 or 2 } parts ||
                !int.TryParse(parts[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var count) || count < 1)
                return false;
            var flags = parts.Count == 1 ? "end" : parts[1].ToLowerInvariant();
            switch (flags)
            {
                case "start": case "jump-start": result = new(count, 1, 0); return true;
                case "end": case "jump-end": result = new(count, 0, 1); return true;
                case "jump-none" when count > 1: result = new(count, 0, 0); return true;
                case "jump-both": result = new(count, 1, 1); return true;
                default: return false;
            }
        }
        if (!HtmlStyles.TryAnimationFunction(value, "linear", out args) ||
            HtmlStyles.AnimationList(args) is not { Count: >= 2 } stops) return false;
        List<(double At, double Output)> points = [];
        foreach (var stop in stops)
        {
            double? output = null, a = null, b = null;
            foreach (var part in HtmlStyles.CssTokens(stop))
            {
                if (part.EndsWith('%') && HtmlStyles.TryNumber(part.AsSpan(0, part.Length - 1), out var percent))
                {
                    if (a is null) a = percent / 100;
                    else if (b is null) b = percent / 100;
                    else return false;
                }
                else if (output is null && HtmlStyles.TryNumber(part, out var number)) output = number;
                else return false;
            }
            if (output is null) return false;
            points.Add((a ?? double.NaN, output.Value));
            if (b is not null) points.Add((b.Value, output.Value));
        }
        if (double.IsNaN(points[0].At)) points[0] = (0, points[0].Output);
        if (double.IsNaN(points[^1].At)) points[^1] = (1, points[^1].Output);
        for (var left = 0; left < points.Count - 1;)
        {
            var right = left + 1;
            while (double.IsNaN(points[right].At)) right++;
            var a = points[left].At;
            var b = Math.Max(a, points[right].At);
            for (var i = left + 1; i < right; i++) points[i] = (a + (b - a) * (i - left) / (right - left), points[i].Output);
            points[right] = (b, points[right].Output);
            left = right;
        }
        result = new([.. points]);
        return true;
    }
}

internal sealed partial class HtmlStyles
{
    private readonly Dictionary<string, List<(string[] Media, KeyframeRule[] Frames)>> _keyframes = new(StringComparer.Ordinal);
    private readonly record struct KeyframeRule(double At, Declaration[] Declarations);
    private sealed record KeyframeTracks(CssAnimationFrame<string>[]? Transform, CssAnimationFrame<double>[]? Opacity,
        CssAnimationFrame<CssLength>[]? Blur, CssAnimationFrame<CssInset?>[]? Clip, CssAnimationFrame<CssLength>[]? OffsetDistance);

    private void ReadKeyframes(string name, ReadOnlySpan<char> css, string[] media)
    {
        if (!TryAnimationName(name, out var identifier) || identifier is null) return;
        List<KeyframeRule> frames = [];
        while (!css.IsEmpty)
        {
            var open = FindDelimiter(css, "{");
            if (open < 0) break;
            var selectors = css[..open];
            css = css[(open + 1)..];
            var end = EndBlock(css);
            if (end < 0) break;
            var declarations = ReadDeclarations(css[..end]).Where(d => !d.Important && d.Name is
                "transform" or "translate" or "rotate" or "scale" or "opacity" or "filter" or "clip-path" or "offset-distance" or "animation-timing-function").ToArray();
            css = css[(end + 1)..];
            if (declarations.Length == 0) continue;
            foreach (var range in selectors.Split(','))
            {
                var key = selectors[range].Trim();
                double at;
                if (key.Equals("from", StringComparison.OrdinalIgnoreCase)) at = 0;
                else if (key.Equals("to", StringComparison.OrdinalIgnoreCase)) at = 1;
                else if (key.EndsWith('%') && TryNumber(key[..^1], out var p) && p is >= 0 and <= 100) at = p / 100;
                else continue;
                frames.Add(new(at, declarations));
            }
        }
        if (!_keyframes.TryGetValue(identifier, out var rules)) _keyframes.Add(identifier, rules = []);
        // OrderBy is stable: declarations at identical offsets cascade in source order.
        rules.Add((media, frames.OrderBy(f => f.At).ToArray()));
    }

    private CssKeyframeAnimation[]? ReadAnimations(in HtmlStyle style, HtmlStyles? attached)
    {
        if (style.AnimationValues is not { } lists || lists.Names is not { } names ||
            (_keyframes.Count == 0 && (attached is null || attached._keyframes.Count == 0))) return null;
        List<CssKeyframeAnimation>? animations = null;
        Dictionary<string, KeyframeTracks>? resolved = null;
        int index;
        for (index = 0; index < names.Length; index++)
        {
            if (names[index] is not { } name) continue;
            if (resolved is null || !resolved.TryGetValue(name, out var tracks))
            {
                var frames = Frames(this, name) ?? (attached is null ? null : Frames(attached, name));
                if (frames is null) continue;
                tracks = ReadTracks(frames, style.Variables, style.ImportantAnimationProperties, style);
                if (names.Length > 1) (resolved ??= new(StringComparer.Ordinal))[name] = tracks;
            }
            // Keep the clock attached even when every track is currently suppressed.
            (animations ??= []).Add(new(name, index, At(lists.Durations, 0d), At(lists.Delays, 0d), At(lists.Iterations, 1d),
                At(lists.Directions, CssAnimationDirection.Normal), At(lists.Fills, CssAnimationFill.None), At(lists.Paused, false),
                At(lists.Timings, CssAnimationTiming.Ease), tracks.Transform, tracks.Opacity, tracks.Blur, tracks.Clip, tracks.OffsetDistance));
        }
        return animations?.ToArray();

        KeyframeRule[]? Frames(HtmlStyles index, string name) => index._keyframes.TryGetValue(name, out var rules)
            ? rules.LastOrDefault(r => r.Media.All(MatchesMedia)).Frames : null;
        T At<T>(T[]? list, T fallback) => list is null ? fallback : list[index % list.Length];
    }

    private KeyframeTracks ReadTracks(KeyframeRule[] frames, IReadOnlyDictionary<string, string>? variables,
        CssAnimationProperty important, in HtmlStyle style)
    {
        List<CssAnimationFrame<string>>? transforms = null;
        List<CssAnimationFrame<double>>? opacities = null;
        List<CssAnimationFrame<CssLength>>? blurs = null;
        List<CssAnimationFrame<CssInset?>>? clips = null;
        List<CssAnimationFrame<CssLength>>? distances = null;
        for (var i = 0; i < frames.Length;)
        {
            var at = frames[i].At;
            string? transform = null, translate = null, rotate = null, scale = null;
            double? opacity = null;
            CssLength? blur = null, distance = null;
            CssInset? clip = null;
            var hasClip = false;
            CssAnimationTiming? timing = null;
            do
            {
                foreach (var d in frames[i].Declarations)
                {
                    var flag = AnimationProperty(d.Name);
                    if ((flag & important) != 0) continue;
                    var value = d.Value.Contains("var(", StringComparison.OrdinalIgnoreCase)
                        ? ExpandVariables(d.Value, name => variables?.GetValueOrDefault(name)) : d.Value;
                    if (value is null) continue;
                    value = ResolveViewportUnits(d.Name, value.Trim(), _width, _height, _viewportRange);
                    switch (flag)
                    {
                        case CssAnimationProperty.Transform when value.Equals("none", StringComparison.OrdinalIgnoreCase) || CssTransform.IsValid(value):
                            transform = value; break;
                        case CssAnimationProperty.Translate when CssTransform.IsValidIndividual("translate", value): translate = value; break;
                        case CssAnimationProperty.Rotate when CssTransform.IsValidIndividual("rotate", value): rotate = value; break;
                        case CssAnimationProperty.Scale when CssTransform.IsValidIndividual("scale", value): scale = value; break;
                        case CssAnimationProperty.Opacity when TryOpacity(value, out var alpha):
                            opacity = alpha; break;
                        case CssAnimationProperty.Blur when TryAnimationBlur(value, out var radius):
                            blur = radius; break;
                        case CssAnimationProperty.OffsetDistance when TryLength(value, true, out var length):
                            distance = length; break;
                        case CssAnimationProperty.Clip when TryAnimationClip(value, out var inset):
                            (clip, hasClip) = (inset, true); break;
                        case CssAnimationProperty.None when CssAnimationTiming.TryParse(value, out var easing):
                            timing = easing; break;
                    }
                }
            } while (++i < frames.Length && frames[i].At == at);
            if (translate is not null || rotate is not null || scale is not null || transform is not null)
                (transforms ??= []).Add(new(at, CssTransform.Compose(translate ?? style.Translate, rotate ?? style.Rotate,
                    scale ?? style.Scale, transform ?? style.Transform) ?? "none", timing));
            if (opacity is { } alphaValue) (opacities ??= []).Add(new(at, alphaValue, timing));
            if (blur is { } blurValue) (blurs ??= []).Add(new(at, blurValue, timing));
            if (hasClip) (clips ??= []).Add(new(at, clip, timing));
            if (distance is { } dValue) (distances ??= []).Add(new(at, dValue, timing));
        }
        return new(transforms?.ToArray(), opacities?.ToArray(), blurs?.ToArray(), clips?.ToArray(), distances?.ToArray());
    }

    private static CssAnimationProperty AnimationProperty(string property) => property switch
    {
        "transform" => CssAnimationProperty.Transform,
        "translate" => CssAnimationProperty.Translate,
        "rotate" => CssAnimationProperty.Rotate,
        "scale" => CssAnimationProperty.Scale,
        "opacity" => CssAnimationProperty.Opacity,
        "filter" => CssAnimationProperty.Blur,
        "clip-path" => CssAnimationProperty.Clip,
        "offset-distance" => CssAnimationProperty.OffsetDistance,
        _ => CssAnimationProperty.None
    };

    private static bool TryOpacity(string value, out double opacity)
    {
        var percent = value.EndsWith('%');
        if (!TryNumber(percent ? value.AsSpan(0, value.Length - 1) : value, out opacity)) return false;
        opacity = Math.Clamp(percent ? opacity / 100 : opacity, 0, 1);
        return true;
    }

    private static bool TryAnimationBlur(string value, out CssLength blur)
    {
        blur = default;
        if (value.Equals("none", StringComparison.OrdinalIgnoreCase)) return true;
        return TryAnimationFunction(value, "blur", out var args) &&
            (args.IsEmpty || TryLength(args, false, out blur) && blur.Unit is not (CssUnit.Percent or CssUnit.MinPercentPixels));
    }

    private static bool TryOffsetPath(string value, out CssEllipse? path)
    {
        path = null;
        if (value == "none") return true;
        if (!TryAnimationFunction(value, "ellipse", out var args)) return false;
        var tokens = CssTokens(args.ToString());
        if (tokens.Count < 2 || !TryLength(tokens[0], false, out var x) || !TryLength(tokens[1], false, out var y)) return false;
        string? center = null;
        if (tokens.Count > 2)
        {
            if (tokens.Count is not (4 or 5) || tokens[2] != "at") return false;
            center = string.Join(' ', tokens.Skip(3));
            if (!CssTransform.IsValidOrigin(center)) return false;
        }
        path = new(x, y, center);
        return true;
    }

    private static bool TryAnimationClip(string value, out CssInset? clip)
    {
        clip = null;
        if (value.Equals("none", StringComparison.OrdinalIgnoreCase)) return true;
        if (!TryAnimationFunction(value, "inset", out var args)) return false;
        var parts = CssTokens(args.ToString());
        var round = parts.FindIndex(static part => part.Equals("round", StringComparison.OrdinalIgnoreCase));
        if (!TryAnimationEdges(parts, round < 0 ? parts.Count : round, true, out var insets)) return false;
        CssEdges x = default, y = default;
        if (round >= 0)
        {
            var radius = string.Join(' ', parts.Skip(round + 1));
            var slash = FindDelimiter(radius, "/");
            if (!TryRadius(slash < 0 ? radius : radius[..slash], out x)) return false;
            if (slash < 0) y = x;
            else if (!TryRadius(radius[(slash + 1)..], out y)) return false;
        }
        clip = new(insets, x, y);
        return true;

        static bool TryRadius(string value, out CssEdges radii)
        {
            var tokens = CssTokens(value);
            return TryAnimationEdges(tokens, tokens.Count, false, out radii);
        }
    }

    private static bool TryAnimationEdges(List<string> tokens, int count, bool negative, out CssEdges edges)
    {
        edges = default;
        if (count is < 1 or > 4) return false;
        Span<CssLength> lengths = stackalloc CssLength[4];
        for (var i = 0; i < count; i++)
            if (!TryLength(tokens[i], negative, out lengths[i])) return false;
        edges = new(lengths[0], count >= 2 ? lengths[1] : lengths[0], count >= 3 ? lengths[2] : lengths[0],
            count == 4 ? lengths[3] : count >= 2 ? lengths[1] : lengths[0]);
        return true;
    }

    internal static bool TryAnimationFunction(string value, string name, out ReadOnlySpan<char> args)
    {
        args = default;
        if (value.Length <= name.Length + 1 || value[name.Length] != '(' || value[^1] != ')' ||
            !value.AsSpan(0, name.Length).Equals(name, StringComparison.OrdinalIgnoreCase)) return false;
        var body = value.AsSpan(name.Length + 1);
        if (FindDelimiter(body, ")") != body.Length - 1) return false;
        args = body[..^1].Trim();
        return true;
    }

    internal static List<string>? AnimationList(ReadOnlySpan<char> value)
    {
        List<string> parts = [];
        while (true)
        {
            var separator = FindDelimiter(value, ",");
            var part = (separator < 0 ? value : value[..separator]).Trim();
            if (part.IsEmpty) return null;
            parts.Add(part.ToString());
            if (separator < 0) return parts;
            value = value[(separator + 1)..];
        }
    }

    private static bool TryAnimationName(string token, out string? name)
    {
        name = null;
        if (token.Length == 0) return false;
        var quote = token[0] is '\'' or '"' ? token[0] : '\0';
        if (quote != '\0')
        {
            if (token.Length < 2 || token[^1] != quote) return false;
            token = token[1..^1];
        }
        else if (!(NameStart(token[0]) || token[0] == '\\' || token[0] == '-' && token.Length > 1 &&
            (NameStart(token[1]) || token[1] is '-' or '\\'))) return false;
        StringBuilder? unescaped = null;
        for (var i = 0; i < token.Length; i++)
        {
            var ch = token[i];
            if (ch != '\\')
            {
                if (quote == '\0' ? !NameStart(ch) && !char.IsAsciiDigit(ch) && ch != '-' : ch == quote || ch is '\r' or '\n' or '\f') return false;
                unescaped?.Append(ch);
                continue;
            }
            unescaped ??= new StringBuilder().Append(token.AsSpan(0, i));
            if (++i == token.Length) return false;
            var start = i;
            while (i < token.Length && i - start < 6 && char.IsAsciiHexDigit(token[i])) i++;
            if (i > start)
            {
                var cp = int.Parse(token.AsSpan(start, i - start), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                unescaped.Append(cp != 0 && Rune.TryCreate(cp, out var rune) ? rune.ToString() : "\uFFFD");
                if (i == token.Length || !char.IsWhiteSpace(token[i])) i--;
            }
            else
            {
                if (token[i] is '\r' or '\n' or '\f') return false;
                unescaped.Append(token[i]);
            }
        }
        token = unescaped?.ToString() ?? token;
        if (quote != '\0') { name = token; return true; }
        if (token.Equals("none", StringComparison.OrdinalIgnoreCase)) return true;
        if (IsAnimationGlobal(token) || token.Equals("default", StringComparison.OrdinalIgnoreCase)) return false;
        name = token;
        return true;

        static bool NameStart(char ch) => char.IsAsciiLetter(ch) || ch == '_' || ch >= '\u0080';
    }

    private static bool IsAnimationGlobal(string value) => value.ToLowerInvariant() is "inherit" or "initial" or "unset" or "revert" or "revert-layer";

    private static bool IsAnimationDeclaration(string name) => name is "animation" or "animation-name" or "animation-duration" or
        "animation-delay" or "animation-timing-function" or "animation-iteration-count" or "animation-direction" or
        "animation-fill-mode" or "animation-play-state";

    internal sealed class AnimationLists
    {
        internal string?[]? Names;
        internal double[]? Durations, Delays, Iterations;
        internal CssAnimationTiming[]? Timings;
        internal CssAnimationDirection[]? Directions;
        internal CssAnimationFill[]? Fills;
        internal bool[]? Paused;

        internal bool Read(string property, string value, AnimationLists? parent, bool fromVariable)
        {
            var reset = IsAnimationGlobal(value);
            if (!value.Equals("inherit", StringComparison.OrdinalIgnoreCase)) parent = null;
            if (reset) { Reset(property, parent); return true; }
            if (AnimationList(value) is { } parts && TryRead(property, parts)) return true;
            // Substitution failed after winning the cascade: use the initial value,
            // not a lower-priority declaration that CSS would already have discarded.
            if (fromVariable) Reset(property, null);
            return fromVariable;
        }

        private bool TryRead(string property, List<string> parts) => property switch
        {
            "animation" => ReadShorthand(parts),
            "animation-name" => ReadList(parts, TryAnimationName, ref Names),
            "animation-duration" => ReadList(parts, TryDuration, ref Durations),
            "animation-delay" => ReadList(parts, TryAnimationTime, ref Delays),
            "animation-timing-function" => ReadList(parts, CssAnimationTiming.TryParse, ref Timings),
            "animation-iteration-count" => ReadList(parts, TryIterations, ref Iterations),
            "animation-direction" => ReadList(parts, TryDirection, ref Directions),
            "animation-fill-mode" => ReadList(parts, TryFill, ref Fills),
            "animation-play-state" => ReadList(parts, TryPlayState, ref Paused),
            _ => false
        };

        private bool ReadShorthand(List<string> parts)
        {
            var items = new AnimationItem[parts.Count];
            for (var i = 0; i < items.Length; i++)
                if (!TryAnimationItem(parts[i], out items[i])) return false;
            Names = Array.ConvertAll(items, static x => x.Name);
            Durations = Array.ConvertAll(items, static x => x.Duration);
            Delays = Array.ConvertAll(items, static x => x.Delay);
            Timings = Array.ConvertAll(items, static x => x.Timing);
            Iterations = Array.ConvertAll(items, static x => x.Iterations);
            Directions = Array.ConvertAll(items, static x => x.Direction);
            Fills = Array.ConvertAll(items, static x => x.Fill);
            Paused = Array.ConvertAll(items, static x => x.Paused);
            return true;
        }

        private void Reset(string property, AnimationLists? parent)
        {
            if (property is "animation" or "animation-name") Names = parent?.Names;
            if (property is "animation" or "animation-duration") Durations = parent?.Durations;
            if (property is "animation" or "animation-delay") Delays = parent?.Delays;
            if (property is "animation" or "animation-timing-function") Timings = parent?.Timings;
            if (property is "animation" or "animation-iteration-count") Iterations = parent?.Iterations;
            if (property is "animation" or "animation-direction") Directions = parent?.Directions;
            if (property is "animation" or "animation-fill-mode") Fills = parent?.Fills;
            if (property is "animation" or "animation-play-state") Paused = parent?.Paused;
        }

        private delegate bool ValueParser<T>(string value, out T parsed);
        private static bool ReadList<T>(List<string> parts, ValueParser<T> parse, ref T[]? destination)
        {
            var list = new T[parts.Count];
            for (var i = 0; i < list.Length; i++)
                if (!parse(parts[i], out list[i])) return false;
            destination = list;
            return true;
        }
    }

    private readonly record struct AnimationItem(string? Name, double Duration, double Delay, double Iterations,
        CssAnimationDirection Direction, CssAnimationFill Fill, bool Paused, CssAnimationTiming Timing);

    private static bool TryAnimationItem(string value, out AnimationItem item)
    {
        item = default;
        string? name = null;
        double? duration = null, delay = null, iterations = null;
        CssAnimationTiming? timing = null;
        CssAnimationDirection? direction = null;
        CssAnimationFill? fill = null;
        bool? paused = null;
        var hasName = false;
        foreach (var token in CssTokens(value))
        {
            if (TryAnimationTime(token, out var time))
            {
                if (duration is null)
                {
                    if (!TryDuration(token, out var first)) return false;
                    duration = first;
                }
                else if (delay is null) delay = time;
                else return false;
            }
            else if (timing is null && CssAnimationTiming.TryParse(token, out var easing)) timing = easing;
            else if (iterations is null && TryIterations(token, out var count)) iterations = count;
            else if (direction is null && TryDirection(token, out var dir)) direction = dir;
            else if (fill is null && TryFill(token, out var mode)) fill = mode;
            else if (paused is null && TryPlayState(token, out var pause)) paused = pause;
            else if (!hasName && TryAnimationName(token, out name)) hasName = true;
            else return false;
        }
        item = new(name, duration ?? 0, delay ?? 0, iterations ?? 1, direction ?? CssAnimationDirection.Normal,
            fill ?? CssAnimationFill.None, paused ?? false, timing ?? CssAnimationTiming.Ease);
        return true;
    }

    private static bool TryIterations(string value, out double result)
    {
        if (value.Equals("infinite", StringComparison.OrdinalIgnoreCase)) { result = double.PositiveInfinity; return true; }
        return TryNumber(value, out result) && result >= 0;
    }

    private static bool TryDirection(string value, out CssAnimationDirection result)
    {
        result = value.ToLowerInvariant() switch
        {
            "normal" => CssAnimationDirection.Normal, "reverse" => CssAnimationDirection.Reverse,
            "alternate" => CssAnimationDirection.Alternate, "alternate-reverse" => CssAnimationDirection.AlternateReverse, _ => (CssAnimationDirection)(-1)
        };
        return (int)result >= 0;
    }

    private static bool TryFill(string value, out CssAnimationFill result)
    {
        result = value.ToLowerInvariant() switch
        {
            "none" => CssAnimationFill.None, "forwards" => CssAnimationFill.Forwards,
            "backwards" => CssAnimationFill.Backwards, "both" => CssAnimationFill.Both, _ => (CssAnimationFill)(-1)
        };
        return (int)result >= 0;
    }

    private static bool TryPlayState(string value, out bool paused) =>
        (paused = value.Equals("paused", StringComparison.OrdinalIgnoreCase)) || value.Equals("running", StringComparison.OrdinalIgnoreCase);

    private static bool TryDuration(string value, out double seconds)
    {
        if (value.Equals("auto", StringComparison.OrdinalIgnoreCase)) { seconds = 0; return true; }
        if (!TryAnimationTime(value, out seconds)) return false;
        if (seconds >= 0) return true;
        seconds = 0;
        return value.Contains('('); // A computed math result is clamped to the duration's range.
    }

    private static bool TryAnimationTime(string value, out double seconds)
    {
        var text = value.AsSpan();
        seconds = 0;
        if (text.Length > 4096) return false;
        if (!text.Contains('(')) return TryTimeDimension(text, out seconds);
        if (!text.StartsWith("calc(", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("min(", StringComparison.OrdinalIgnoreCase) &&
            !text.StartsWith("max(", StringComparison.OrdinalIgnoreCase)) return false;
        return TryTimeExpression(ref text, 0, 0, out seconds, out var time) && text.IsEmpty && time;
    }

    private static bool TryTimeDimension(ReadOnlySpan<char> text, out double seconds)
    {
        seconds = 0;
        if (!text.EndsWith("s", StringComparison.OrdinalIgnoreCase)) return false;
        var ms = text.EndsWith("ms", StringComparison.OrdinalIgnoreCase);
        var digits = text[..^(ms ? 2 : 1)];
        if (digits.IsEmpty || char.IsWhiteSpace(digits[^1]) || !TryNumber(digits, out seconds)) return false;
        if (ms) seconds /= 1000;
        return true;
    }

    private static bool TryTimeExpression(ref ReadOnlySpan<char> text, int depth, int precedence, out double value, out bool time)
    {
        value = 0;
        time = false;
        if (depth > 24 || text.IsEmpty) return false;
        var min = text.StartsWith("min(", StringComparison.OrdinalIgnoreCase);
        var max = text.StartsWith("max(", StringComparison.OrdinalIgnoreCase);
        var calc = text.StartsWith("calc(", StringComparison.OrdinalIgnoreCase);
        if (text[0] == '(' || min || max || calc)
        {
            text = text[(calc ? 5 : min || max ? 4 : 1)..].TrimStart();
            if (!TryTimeExpression(ref text, depth + 1, 0, out value, out time)) return false;
            while ((min || max) && text.StartsWith(','))
            {
                text = text[1..].TrimStart();
                if (!TryTimeExpression(ref text, depth + 1, 0, out var other, out var otherTime) || otherTime != time) return false;
                value = min ? Math.Min(value, other) : Math.Max(value, other);
            }
            if (!text.StartsWith(')')) return false;
            text = text[1..];
        }
        else
        {
            var end = text.IndexOfAny(" \t\r\n\f*/(),");
            var token = end < 0 ? text : text[..end];
            text = end < 0 ? [] : text[end..];
            if (TryTimeDimension(token, out value)) time = true;
            else if (!TryNumber(token, out value)) return false;
        }
        while (!text.IsEmpty)
        {
            var rest = text.TrimStart();
            if (rest.IsEmpty) { text = rest; break; }
            var op = rest[0];
            var priority = op switch { '+' or '-' => 1, '*' or '/' => 2, _ => 0 };
            if (priority <= precedence)
            {
                if (priority == 0) text = rest;
                break; // Preserve the whitespace for the outer operator's token check.
            }
            if (priority == 1 && (rest.Length == text.Length || rest.Length < 2 || !char.IsWhiteSpace(rest[1]))) return false;
            text = rest[1..].TrimStart();
            if (!TryTimeExpression(ref text, depth + 1, priority, out var right, out var rightTime)) return false;
            switch (op)
            {
                case '+' or '-' when time == rightTime: value = op == '+' ? value + right : value - right; break;
                case '*' when !time || !rightTime: value *= right; time |= rightTime; break;
                case '/' when right != 0 && !rightTime: value /= right; break;
                default: return false;
            }
            if (!double.IsFinite(value)) return false;
        }
        return true;
    }
}

internal readonly partial record struct CssTransform
{
    private readonly record struct Operation(CssTransform Matrix, double? Rotation);

    // Resolve units once per layout. Interpolate rotations as angles (including whole turns)
    // and translations/scales as linear coefficients, preserving CSS function order.
    internal sealed class Animation
    {
        private readonly CssAnimationFrame<Operation[]>[] _frames;
        private readonly double _x, _y;
        private readonly CssAnimation? _entry;
        private readonly CssAnimationTiming _timing;

        internal bool Active(double seconds) => _entry is { } spec &&
            (spec.Entry?.Elapsed(seconds) ?? seconds) < spec.Delay + spec.Duration * spec.Iterations;

        internal Animation(CssAnimation spec, string? underlying, string? origin, double width, double height, double font, double rootFont)
            : this(Array.ConvertAll(spec.Frames, static f => new CssAnimationFrame<string>(f.At, f.Transform, null)),
                CssAnimationTiming.TryParse(spec.Timing, out var easing) ? easing : CssAnimationTiming.Ease,
                underlying, origin, width, height, font, rootFont) => _entry = spec;

        internal Animation(CssAnimationFrame<string>[] source, CssAnimationTiming timing, string? underlying, string? origin,
            double width, double height, double font, double rootFont)
        {
            _timing = timing;
            var box = new ReferenceBox(width, height, font, rootFont);
            TryOrigin(origin, box, out var pivot);
            (_x, _y) = (pivot.X, pivot.Y);
            var frames = new List<CssAnimationFrame<Operation[]>>();
            if (source[0].At > 0) Add(0, underlying, null);
            foreach (var frame in source) Add(frame.At, frame.Value, frame.Timing);
            if (source[^1].At < 1) Add(1, underlying, null);
            _frames = [.. frames];

            void Add(double at, string? transform, CssAnimationTiming? easing)
            {
                List<Operation> ops = [];
                TryParse(transform, box, out _, ops);
                frames.Add(new(at, [.. ops], easing));
            }
        }

        internal CssTransform Sample(double seconds)
        {
            var spec = _entry!;
            var elapsed = spec.Entry?.Elapsed(seconds) ?? seconds;
            return SampleProgress(Math.Max(0, elapsed - spec.Delay) % spec.Duration / spec.Duration);
        }

        internal CssTransform SampleProgress(double progress, bool before = false)
        {
            var low = 0;
            var high = _frames.Length - 1;
            while (high - low > 1)
            {
                var mid = (low + high) / 2;
                if (progress < _frames[mid].At || before && progress == _frames[mid].At) high = mid;
                else low = mid;
            }
            var (start, a, timing) = _frames[low];
            var (end, b, _) = _frames[high];
            var p = (timing ?? _timing).Sample((progress - start) / (end - start), before);
            var matrix = Identity;
            for (var j = 0; j < Math.Max(a.Length, b.Length); j++)
            {
                var (m, r) = j < a.Length ? a[j] : new Operation(Identity, null);
                var (n, s) = j < b.Length ? b[j] : new Operation(Identity, null);
                if ((r.HasValue || j >= a.Length) && (s.HasValue || j >= b.Length))
                {
                    var (sin, cos) = double.SinCosPi(Mix(r ?? 0, s ?? 0));
                    matrix *= new CssTransform(cos, sin, -sin, cos, 0, 0);
                }
                else matrix *= new CssTransform(Mix(m.A, n.A), Mix(m.B, n.B), Mix(m.C, n.C), Mix(m.D, n.D), Mix(m.E, n.E), Mix(m.F, n.F));
            }
            return matrix.Around(_x, _y);
            double Mix(double a, double b) => a + (b - a) * p;
        }

        internal static double Ease(double p, string timing) =>
            (CssAnimationTiming.TryParse(timing, out var easing) ? easing : CssAnimationTiming.Ease).Sample(p);
    }
}
