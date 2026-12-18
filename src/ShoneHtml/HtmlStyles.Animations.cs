// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneHtml;

internal sealed record CssAnimation(double Duration, double Iterations, string Timing, (double At, string Transform)[] Frames,
    CssEntryClock? Entry = null, double Delay = 0);

internal sealed partial class HtmlStyles
{
    private readonly Dictionary<string, List<(string[] Media, (double At, string Transform)[] Frames)>> _keyframes = new(StringComparer.Ordinal);

    private void ReadKeyframes(string name, ReadOnlySpan<char> css, string[] media)
    {
        var frames = new SortedDictionary<double, string>();
        while (!css.IsEmpty)
        {
            var open = FindDelimiter(css, "{");
            if (open < 0) break;
            var selectors = css[..open];
            css = css[(open + 1)..];
            var end = EndBlock(css);
            if (end < 0) break;
            var declarations = ReadDeclarations(css[..end]);
            css = css[(end + 1)..];
            foreach (var d in declarations)
            {
                if (d.Name != "transform" || d.Important || d.Value != "none" && !CssTransform.IsValid(d.Value)) continue;
                foreach (var range in selectors.Split(','))
                {
                    var key = selectors[range].Trim();
                    if (key.Equals("from", StringComparison.OrdinalIgnoreCase)) frames[0] = d.Value;
                    else if (key.Equals("to", StringComparison.OrdinalIgnoreCase)) frames[1] = d.Value;
                    else if (key.EndsWith('%') && TryNumber(key[..^1], out var p) && p is >= 0 and <= 100) frames[p / 100] = d.Value;
                }
            }
        }
        if (!_keyframes.TryGetValue(name, out var rules)) _keyframes.Add(name, rules = []);
        rules.Add((media, frames.Select(f => (f.Key, f.Value)).ToArray()));
    }

    // Single animation shorthand. Ignore unsupported lists rather than combining their timings.
    private CssAnimation? ReadAnimation(string value)
    {
        string? name = null;
        var duration = 0d;
        var iterations = 1d;
        var timing = "ease";
        foreach (var token in value.Split(HtmlSpace, StringSplitOptions.RemoveEmptyEntries))
        {
            var key = token.ToLowerInvariant();
            if (key is "linear" or "ease" or "ease-in" or "ease-out" or "ease-in-out") timing = key;
            else if (key == "infinite") iterations = double.PositiveInfinity;
            else if (key.EndsWith('s') && TryNumber(key.AsSpan(0, key.Length - (key.EndsWith("ms") ? 2 : 1)), out var seconds))
            {
                if (duration != 0) return null;
                duration = key.EndsWith("ms") ? seconds / 1000 : seconds;
            }
            else if (TryNumber(key, out var count)) iterations = count;
            else if (name is null) name = token;
            else return null;
        }
        if (duration <= 0 || iterations <= 0 || name is null or "none" || !_keyframes.TryGetValue(name, out var rules)) return null;
        var frames = rules.LastOrDefault(r => r.Media.All(MatchesMedia)).Frames;
        return frames is { Length: > 0 } ? new(duration, iterations, timing, frames) : null;
    }
}

internal readonly partial record struct CssTransform
{
    private readonly record struct Operation(CssTransform Matrix, double? Rotation);

    // Resolve units once per layout. Interpolate rotations as angles (including whole turns)
    // and translations/scales as linear coefficients, preserving CSS function order.
    internal sealed class Animation
    {
        private readonly (double At, Operation[] Ops)[] _frames;
        private readonly double _x, _y;
        private readonly CssAnimation _spec;
        internal bool Active(double seconds) => (_spec.Entry?.Elapsed(seconds) ?? seconds) < _spec.Delay + _spec.Duration * _spec.Iterations;

        internal Animation(CssAnimation spec, string? underlying, string? origin, double width, double height, double font, double rootFont)
        {
            _spec = spec;
            var box = new ReferenceBox(width, height, font, rootFont);
            TryOrigin(origin, box, out var pivot);
            (_x, _y) = (pivot.X, pivot.Y);
            var frames = new List<(double, Operation[])>();
            if (spec.Frames[0].At > 0) Add(0, underlying);
            foreach (var (at, transform) in spec.Frames) Add(at, transform);
            if (spec.Frames[^1].At < 1) Add(1, underlying);
            _frames = [.. frames];

            void Add(double at, string? transform)
            {
                List<Operation> ops = [];
                TryParse(transform, box, out _, ops);
                frames.Add((at, [.. ops]));
            }
        }

        internal CssTransform Sample(double seconds)
        {
            var elapsed = _spec.Entry?.Elapsed(seconds) ?? seconds;
            var t = Math.Max(0, elapsed - _spec.Delay) % _spec.Duration / _spec.Duration;
            var i = 1;
            while (i < _frames.Length - 1 && t > _frames[i].At) i++;
            var (start, a) = _frames[i - 1];
            var (end, b) = _frames[i];
            var p = Ease((t - start) / (end - start), _spec.Timing);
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

        internal static double Ease(double p, string timing)
        {
            if (timing == "linear" || p is 0 or 1) return p;
            var (x1, y1, x2) = timing switch
            {
                "ease-in-out" => (.42, 0d, .58), "ease-in" => (.42, 0d, 1d),
                "ease-out" => (0d, 0d, .58), _ => (.25, .1, .25)
            };
            var y2 = 1d;
            if (timing.StartsWith("cubic-bezier(", StringComparison.Ordinal) && timing.EndsWith(')'))
            {
                var args = timing.AsSpan(13, timing.Length - 14);
                Span<Range> ranges = stackalloc Range[4];
                if (args.Split(ranges, ',', StringSplitOptions.TrimEntries) == 4 &&
                    Number(args[ranges[0]], out var a) && Number(args[ranges[1]], out var b) &&
                    Number(args[ranges[2]], out var c) && Number(args[ranges[3]], out var d) && a is >= 0 and <= 1 && c is >= 0 and <= 1)
                    (x1, y1, x2, y2) = (a, b, c, d);
            }
            static double Curve(double t, double a, double b) => t * (3 * (1 - t) * ((1 - t) * a + t * b) + t * t);
            double low = 0, high = 1;
            for (var i = 0; i < 18; i++)
            {
                var mid = (low + high) / 2;
                if (Curve(mid, x1, x2) < p) low = mid; else high = mid;
            }
            return Curve((low + high) / 2, y1, y2);
        }
    }
}
