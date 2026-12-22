using System.Globalization;

namespace ShoneHtml;

internal sealed partial class HtmlStyles
{
    // Preserve the original declaration for CSSOM. Only the selected candidate is requested.
    internal static (string Url, float Density)? SelectImageSet(string token, double scale)
    {
        if (!token.EndsWith(')')) return null;
        var open = token.IndexOf('(');
        if (open < 0 || token[..open].ToLowerInvariant() is not
            ("image-set" or "-moz-image-set" or "-webkit-image-set")) return null;

        (string Url, float Density)? best = null;
        foreach (var candidate in CssTokens(token[(open + 1)..^1], ","))
        {
            var parts = CssTokens(candidate);
            if (parts.Count is < 1 or > 3) continue;
            var url = parts[0];
            if (url.Length >= 2 && url[0] is '\'' or '"' && url[^1] == url[0]) url = $"url({url})";
            if (!url.StartsWith("url(", StringComparison.OrdinalIgnoreCase) || !url.EndsWith(')') ||
                url[4..^1].Trim().Trim('\'', '"').Length == 0) continue;
            var density = CandidateDensity(parts);
            if (density <= 0) continue;
            // Prefer the smallest density meeting the device scale, otherwise the largest available.
            if (best is not { } previous || (previous.Density < scale ? density > previous.Density :
                density >= scale && density < previous.Density)) best = (url, density);
        }
        return best;
    }

    private static float CandidateDensity(List<string> parts)
    {
        float? density = null;
        var typed = false;
        for (var i = 1; i < parts.Count; i++)
        {
            var descriptor = parts[i].ToLowerInvariant();
            if (!typed && descriptor.StartsWith("type(", StringComparison.Ordinal) && descriptor.EndsWith(')'))
            {
                if (!HtmlPage.IsImageType(descriptor[5..^1].Trim().Trim('\'', '"'))) return 0;
                typed = true;
                continue;
            }
            if (density.HasValue) return 0;
            var (unit, divisor) = descriptor switch
            {
                [.., 'd', 'p', 'p', 'x'] => (4, 1f),
                [.., 'x'] => (1, 1f),
                [.., 'd', 'p', 'i'] => (3, 96f),
                [.., 'd', 'p', 'c', 'm'] => (4, 96f / 2.54f),
                _ => (0, 1f)
            };
            if (unit == 0 || !float.TryParse(descriptor.AsSpan(0, descriptor.Length - unit), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var number) || !float.IsFinite(number)) return 0;
            density = number / divisor;
        }
        return density ?? 1;
    }
}
