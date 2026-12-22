using AngleSharp.Dom;

namespace ShoneHtml;

// Per-request snapshot: the transport must not look up the browser's current page during redirects.
internal readonly record struct HtmlReferrer(Uri? Source, string? Policy = null)
{
    internal static readonly string[] Policies = ["no-referrer", "no-referrer-when-downgrade", "origin", "origin-when-cross-origin",
        "same-origin", "strict-origin", "strict-origin-when-cross-origin", "unsafe-url"];

    internal static string? ParsePolicy(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var policy = value.Trim();
        foreach (var known in Policies)
            if (policy.Equals(known, StringComparison.OrdinalIgnoreCase)) return known;
        return null;
    }

    internal static string? HeaderPolicy(string? header)
    {
        // A header can list fallbacks, with the last recognized token taking precedence.
        if (header is null) return null;
        string? policy = null;
        foreach (var token in header.Split(',')) policy = ParsePolicy(token) ?? policy;
        return policy;
    }

    internal Uri? ForTarget(Uri target)
    {
        if (Source is not { } source || !HtmlResources.IsHttpAddress(source) || Policy == "no-referrer") return null;
        var same = HtmlResources.SameOrigin(source, target);
        if (!same && Policy == "same-origin") return null;
        if (source.Scheme == "https" && target.Scheme == "http" &&
            Policy is not ("unsafe-url" or "origin" or "origin-when-cross-origin")) return null;

        // Serialize with an ASCII host and escaped path/query. Never include a fragment or user info.
        var origin = new UriBuilder(source.Scheme, source.IdnHost, source.IsDefaultPort ? -1 : source.Port).Uri;
        if (Policy is "origin" or "strict-origin" || !same && Policy is not ("unsafe-url" or "no-referrer-when-downgrade"))
            return origin;
        var url = origin.GetLeftPart(UriPartial.Authority) + source.PathAndQuery;
        return url.Length > 4096 ? origin : new Uri(url);
    }
}

public sealed partial class HtmlPage
{
    private string? _referrerPolicy;

    private void InitializeReferrerPolicy(HtmlResource resource)
    {
        _referrerPolicy = HtmlReferrer.HeaderPolicy(resource.Headers.GetValueOrDefault("Referrer-Policy"));
        foreach (var meta in Document.QuerySelectorAll("meta[name]"))
            if (string.Equals(meta.GetAttribute("name"), "referrer", StringComparison.OrdinalIgnoreCase))
                _referrerPolicy = HtmlReferrer.ParsePolicy(meta.GetAttribute("content")) ?? _referrerPolicy;
    }

    internal HtmlReferrer ReferrerFor(IElement? element = null) =>
        new(Address, HtmlReferrer.ParsePolicy(element?.GetAttribute("referrerpolicy")) ?? _referrerPolicy);
}
