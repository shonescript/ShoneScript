using System.Globalization;
using System.Text;
using AngleSharp.Dom;

namespace ShoneHtml;

internal sealed record HtmlFontRule(string Family, int Weight, bool Italic, string[] Sources,
    (int First, int Last)[] Ranges, string[] Media, IElement? Link)
{
    // Match a whole shaped run. In particular, never split a surrogate pair or a grapheme
    // to use an icon face for just part of it.
    internal static HtmlFontRule? Match(HtmlFontRule[] rules, string[] families, string text, bool bold, bool italic)
    {
        if (rules.Length == 0 || text.Length == 0) return null;
        foreach (var family in families)
        {
            HtmlFontRule? best = null;
            var score = int.MaxValue;
            foreach (var rule in rules)
            {
                if (!rule.Family.Equals(family, StringComparison.OrdinalIgnoreCase)) continue;
                var distance = (rule.Italic == italic ? 0 : 1000) + Math.Abs(rule.Weight - (bold ? 700 : 400));
                if (distance > score || !rule.Covers(text)) continue;
                best = rule;
                score = distance;
            }
            if (best is not null) return best;
        }
        return null;
    }

    private bool Covers(string text)
    {
        if (Ranges.Length == 0) return true;
        foreach (var rune in text.EnumerateRunes())
        {
            var found = false;
            foreach (var (first, last) in Ranges)
                if (rune.Value >= first && rune.Value <= last) { found = true; break; }
            if (!found) return false;
        }
        return true;
    }
}

internal sealed partial class HtmlStyles
{
    internal HtmlFontRule[] ActiveFontFaces()
    {
        List<HtmlFontRule>? rules = null;
        foreach (var sheet in _sheets)
        foreach (var rule in sheet.FontFaces)
        {
            if (!MatchesAllMedia(rule.Media)) continue;
            (rules ??= []).Add(rule);
            if (rules.Count == 256) return [.. rules];
        }
        return rules is null ? [] : [.. rules];
    }

    private static void ReadFontFace(ParsedSheet sheet, ReadOnlySpan<char> body, string[] media, IElement? link)
    {
        if (sheet.FontFaces.Count >= 256 || body.Length > 512_000) return;
        string? family = null, src = null, range = null;
        var weight = 400;
        var italic = false;
        foreach (var declaration in ReadDeclarations(body))
        {
            var value = declaration.Value;
            switch (declaration.Name)
            {
                case "font-family": family = DecodeCssString(value.Trim('\'', '"')); break;
                case "src": src = value; break;
                case "font-style": italic = value.ToLowerInvariant() is "italic" or "oblique"; break;
                case "font-weight":
                    weight = value.Equals("bold", StringComparison.OrdinalIgnoreCase) ? 700 :
                        int.TryParse(value, out var w) && w is >= 1 and <= 1000 ? w : 400;
                    break;
                case "unicode-range": range = value; break;
            }
        }
        if (family is not { Length: > 0 and <= 256 } || src is null) return;
        List<string> sources = [];
        foreach (var candidate in CssTokens(src, ","))
        {
            // AwAUI.Text 0.2.25 reads sfnt, not WOFF. Skip unsupported formats,
            // local() and collections without probing the user's installed fonts.
            var parts = CssTokens(candidate);
            if (parts.Count is < 1 or > 2 || !parts[0].StartsWith("url(", StringComparison.OrdinalIgnoreCase) || !parts[0].EndsWith(')')) continue;
            if (parts.Count == 2 && (!parts[1].StartsWith("format(", StringComparison.OrdinalIgnoreCase) || !parts[1].EndsWith(')') ||
                parts[1][7..^1].Trim().Trim('\'', '"').ToLowerInvariant() is not ("truetype" or "opentype"))) continue;
            var url = DecodeCssString(parts[0][4..^1].Trim().Trim('\'', '"'));
            if (url.Length == 0 || url.Length > 8192 && !url.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
            if (parts.Count == 1 && Path.GetExtension(url.Split('?', '#')[0]).ToLowerInvariant() is ".woff2" or ".woff" or ".eot" or ".svg") continue;
            sources.Add(url);
            if (sources.Count == 4) break;
        }
        if (sources.Count == 0) return;
        List<(int, int)> ranges = [];
        foreach (var part in CssTokens(range ?? "", ","))
        {
            if (ranges.Count >= 128 || !part.StartsWith("u+", StringComparison.OrdinalIgnoreCase)) return;
            var ends = part[2..].Split('-');
            if (ends.Length > 2 || ends.Any(s => s.Length is < 1 or > 6) ||
                (part.IndexOf('?') is var wildcard && wildcard >= 0 && (ends.Length != 1 || part.AsSpan(wildcard).ContainsAnyExcept('?'))) ||
                !int.TryParse(ends[0].Replace('?', '0'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var first) ||
                !int.TryParse(ends[^1].Replace('?', 'F'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var last) ||
                first > last || first > 0x10ffff) return;
            ranges.Add((first, last));
        }
        sheet.FontFaces.Add(new(family, weight, italic, [.. sources], [.. ranges], media, link));
    }
}
