// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Globalization;

namespace ShoneHtml;

// CSS column-vector convention: (x', y') = (Ax + Cy + E, Bx + Dy + F).
// Keep double precision until painting: a transform may be far from the document origin.
internal readonly partial record struct CssTransform(double A, double B, double C, double D, double E, double F)
{
    internal static readonly CssTransform Identity = new(1, 0, 0, 1, 0, 0);
    internal double Determinant => A * D - B * C;

    public static CssTransform operator *(CssTransform left, CssTransform right) => new(
        left.A * right.A + left.C * right.B, left.B * right.A + left.D * right.B,
        left.A * right.C + left.C * right.D, left.B * right.C + left.D * right.D,
        left.A * right.E + left.C * right.F + left.E, left.B * right.E + left.D * right.F + left.F);

    internal CssTransform Around(double x, double y) => this with
    {
        E = E + (1 - A) * x - C * y,
        F = F + (1 - D) * y - B * x
    };

    internal static bool IsValid(string? transform) => TryParse(transform, default, out _);
    internal static bool IsValidOrigin(string? origin) => TryOrigin(origin, default, out _);

    internal static (double X, double Y) ResolveOrigin(string? origin, double width, double height, double font, double rootFont)
    {
        TryOrigin(origin, new(width, height, font, rootFont), out var pivot);
        return (pivot.X, pivot.Y);
    }

    internal static bool IsValidIndividual(string property, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Equals("none", StringComparison.OrdinalIgnoreCase)) return true;
        var tokens = HtmlStyles.CssTokens(value);
        return property switch
        {
            "translate" when tokens.Count is 1 or 2 => IsValid($"translate({string.Join(',', tokens)})"),
            "rotate" when tokens.Count == 1 => IsValid($"rotate({tokens[0]})"),
            "scale" when tokens.Count is 1 or 2 => IsValid($"scale({string.Join(',', tokens)})"),
            _ => false
        };
    }

    internal static string? Compose(string? translate, string? rotate, string? scale, string? transform)
    {
        List<string> parts = [];
        Add("translate", translate);
        Add("rotate", rotate);
        Add("scale", scale);
        if (!string.IsNullOrWhiteSpace(transform) && !transform.Equals("none", StringComparison.OrdinalIgnoreCase)) parts.Add(transform);
        return parts.Count == 0 ? null : string.Join(' ', parts);

        void Add(string name, string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Equals("none", StringComparison.OrdinalIgnoreCase)) return;
            parts.Add($"{name}({string.Join(',', HtmlStyles.CssTokens(value))})");
        }
    }

    internal static CssTransform Resolve(string? transform, string? translate, string? rotate, string? scale,
        string? origin, double width, double height, double font, double rootFont)
    {
        var box = new ReferenceBox(width, height, font, rootFont);
        if (!TryParse(Compose(translate, rotate, scale, transform), box, out var matrix)) return Identity;
        TryOrigin(origin, box, out var pivot);
        return matrix.Around(pivot.X, pivot.Y);
    }

    // CSSOM serializes the function list, without transform-origin or ancestor transforms.
    internal static string Computed(string? transform, double width, double height, double font, double rootFont) =>
        TryParse(transform, new(width, height, font, rootFont), out var m)
            ? $"matrix({Format(m.A)}, {Format(m.B)}, {Format(m.C)}, {Format(m.D)}, {Format(m.E)}, {Format(m.F)})"
            : "none";

    internal static string ComputedOrigin(string? origin, double width, double height, double font, double rootFont)
    {
        TryOrigin(origin, new(width, height, font, rootFont), out var p);
        return $"{Format(p.X)}px {Format(p.Y)}px" + (p.Z == 0 ? "" : $" {Format(p.Z)}px");
    }

    private static string Format(double value) => value == 0 ? "0" : value.ToString("g6", CultureInfo.InvariantCulture);

    private static bool TryParse(string? transform, ReferenceBox box, out CssTransform matrix, List<Operation>? operations = null)
    {
        matrix = Identity;
        var list = (transform?.ToLowerInvariant()).AsSpan().Trim();
        if (list.IsEmpty) return false;
        Span<Range> args = stackalloc Range[7];
        while (!list.IsEmpty)
        {
            var open = list.IndexOf('(');
            if (open <= 0) return false;
            var name = list[..open];
            var depth = 1;
            var end = open + 1;
            for (; end < list.Length; end++)
            {
                if (list[end] == '(') depth++;
                if (list[end] == ')' && --depth == 0) break;
            }
            if (end == list.Length) return false;
            var values = list[(open + 1)..end];
            var count = values.Split(args, ',', StringSplitOptions.TrimEntries);
            if (!TryFunction(name, values, args[..count], box, out var next)) return false;
            if (operations is not null)
            {
                double? rotation = name is "rotate" or "rotatez" && Angle(values[args[0]], out var turns) ? turns : null;
                operations.Add(new(next, rotation));
            }
            matrix *= next;
            if (!matrix.IsFinite) return false;
            list = list[(end + 1)..].TrimStart();
        }
        return true;
    }

    internal bool IsFinite => double.IsFinite(A) && double.IsFinite(B) && double.IsFinite(C) &&
        double.IsFinite(D) && double.IsFinite(E) && double.IsFinite(F);

    private static bool TryFunction(ReadOnlySpan<char> name, ReadOnlySpan<char> values, ReadOnlySpan<Range> args,
        ReferenceBox box, out CssTransform matrix)
    {
        matrix = Identity;
        if (args.Length is 0 or > 6) return false;
        var first = values[args[0]];
        var second = args.Length == 2 ? values[args[1]] : default;
        switch (name)
        {
            case "matrix" when args.Length == 6:
                Span<double> numbers = stackalloc double[6];
                for (var i = 0; i < numbers.Length; i++)
                    if (!Number(values[args[i]], out numbers[i])) return false;
                matrix = new(numbers[0], numbers[1], numbers[2], numbers[3], numbers[4], numbers[5]);
                return true;
            case "translate" when args.Length <= 2:
            case "translatex" or "translatey" when args.Length == 1:
                var vertical = name is "translatey";
                double ty = 0;
                if (!box.Length(first, vertical ? box.Height : box.Width, out var tx) ||
                    args.Length == 2 && !box.Length(second, box.Height, out ty)) return false;
                matrix = vertical ? Identity with { F = tx } : Identity with { E = tx, F = ty };
                return true;
            case "scale" when args.Length <= 2:
            case "scalex" or "scaley" when args.Length == 1:
                if (!Scale(first, box, out var sx)) return false;
                var sy = sx;
                if (args.Length == 2 && !Scale(second, box, out sy)) return false;
                matrix = Identity with { A = name is "scaley" ? 1 : sx, D = name is "scalex" ? 1 : sy };
                return true;
            case "rotate" or "rotatez" when args.Length == 1:
                if (!Angle(first, out var angle)) return false;
                var (sin, cos) = double.SinCosPi(angle);
                matrix = new(cos, sin, -sin, cos, 0, 0);
                return true;
            case "skew" when args.Length <= 2:
            case "skewx" or "skewy" when args.Length == 1:
                double ay = 0;
                if (!Angle(first, out var ax) || args.Length == 2 && !Angle(second, out ay)) return false;
                matrix = name is "skewy" ? Identity with { B = Math.Tan(ax * Math.PI) } :
                    Identity with { C = Math.Tan(ax * Math.PI), B = Math.Tan(ay * Math.PI) };
                return true;
            default: return false;
        }
    }

    private static bool Number(ReadOnlySpan<char> token, out double value) =>
        double.TryParse(token, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && token[^1] != '.';

    private static bool Scale(ReadOnlySpan<char> token, ReferenceBox box, out double value)
    {
        if (token.EndsWith('%'))
        {
            if (!Number(token[..^1], out value)) return false;
            value /= 100;
            return true;
        }
        if (Number(token, out value)) return true;
        if (!HtmlStyles.TryTransformLength(token, out var length)) return false;
        value = length.Resolve(0, box.Font, box.RootFont);
        return double.IsFinite(value);
    }

    // Half-turns keep right angles exact, including the serialized zeros.
    internal static bool Angle(ReadOnlySpan<char> token, out double angle)
    {
        if (token.EndsWith("deg") && Number(token[..^3], out angle)) angle /= 180;
        else if (token.EndsWith("grad") && Number(token[..^4], out angle)) angle /= 200;
        else if (token.EndsWith("rad") && Number(token[..^3], out angle)) angle /= Math.PI;
        else if (token.EndsWith("turn") && Number(token[..^4], out angle)) angle *= 2;
        else return Number(token, out angle) && angle == 0;
        return double.IsFinite(angle);
    }

    private static bool TryOrigin(string? value, ReferenceBox box, out (double X, double Y, double Z) pivot)
    {
        pivot = (box.Width / 2, box.Height / 2, 0);
        if (string.IsNullOrWhiteSpace(value)) return false;
        var tokens = value.ToLowerInvariant().AsSpan().Trim();
        var x = NextPosition(ref tokens);
        var y = tokens.IsEmpty ? "center".AsSpan() : NextPosition(ref tokens);
        if (x is "top" or "bottom" || y is "left" or "right")
        {
            if (x is not ("top" or "bottom" or "center") || y is not ("left" or "right" or "center")) return false;
            var vertical = x;
            x = y;
            y = vertical;
        }
        double z = 0;
        if (!box.Length(x switch { "left" => "0", "center" => "50%", "right" => "100%", _ => x }, box.Width, out var px) ||
            !box.Length(y switch { "top" => "0", "center" => "50%", "bottom" => "100%", _ => y }, box.Height, out var py) ||
            !tokens.IsEmpty && (tokens.Contains('%') || !box.Length(tokens, 0, out z))) return false;
        pivot = (px, py, z);
        return true;
    }

    // A calc() length can itself contain whitespace.
    private static ReadOnlySpan<char> NextPosition(ref ReadOnlySpan<char> tokens)
    {
        var depth = 0;
        var end = 0;
        for (; end < tokens.Length; end++)
        {
            if (tokens[end] == '(') depth++;
            if (tokens[end] == ')') depth--;
            if (depth == 0 && char.IsWhiteSpace(tokens[end])) break;
        }
        var token = tokens[..end];
        tokens = tokens[end..].TrimStart();
        return token;
    }

    private readonly record struct ReferenceBox(double Width, double Height, double Font, double RootFont)
    {
        internal bool Length(ReadOnlySpan<char> token, double basis, out double value)
        {
            value = 0;
            if (!token.StartsWith("calc(") && token.ContainsAny(" \t\r\n\f")) return false;
            if (!HtmlStyles.TryTransformLength(token, out var length)) return false;
            value = length.Resolve(basis, Font, RootFont);
            return double.IsFinite(value);
        }
    }
}

internal sealed partial class HtmlStyles
{
    internal static bool TryTransformLength(ReadOnlySpan<char> token, out CssLength length) => TryLength(token, true, out length);
}
