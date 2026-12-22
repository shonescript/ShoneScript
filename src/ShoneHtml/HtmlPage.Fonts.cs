using System.Buffers.Binary;
using System.Text;
using AwAUI.Graphics.Text;
using AwAUI.Text;
using AwAUI.Text.OpenType;

namespace ShoneHtml;

public sealed partial class HtmlPage
{
    // Keep both successful and failed loads page-local. Never register web content
    // with the host's FontManager (which can outlive the document and its origin).
    private const int FontByteLimit = 2 * 1024 * 1024;
    private readonly Dictionary<string, FontDownload> _fonts = new(StringComparer.Ordinal);
    internal int FontRevision { get; private set; }
    internal int PendingFonts { get; private set; }
    internal sealed class FontDownload
    {
        internal bool Loading;
        internal OpenTypeFace? Face;
        internal TextEngine? Engine;
    }

    private HtmlFontRule[]? _scriptFontFaces;
    private (long Revision, double Width, double Height, HtmlViewportRange Range) _fontSnapshot;

    internal HtmlFontRule[] ScriptFontFaces()
    {
        var metrics = GetLayoutMetrics();
        var snapshot = (LayoutRevision, metrics.Width, metrics.Height, metrics.ViewportRange);
        if (_scriptFontFaces is not null && _fontSnapshot == snapshot) return _scriptFontFaces;
        var styles = PrepareStyles(metrics, reuseSnapshot: true);
        try
        {
            _fontSnapshot = snapshot;
            return _scriptFontFaces = styles.ActiveFontFaces();
        }
        finally { styles.EndLayout(); }
    }

    internal TextEngine SelectFont(HtmlFontRule[] rules, ref string text, bool bold, bool italic, ref string[] families, TextEngine fallback)
    {
        if (HtmlFontRule.Match(rules, families, text, bold, italic) is not { } rule) return fallback;
        if (RequestFont(rule, true) is { Loading: false, Face: { } face, Engine: { } engine } && HasGlyphs(face, text))
        {
            families = [face.Descriptor.FamilyName];
            return engine;
        }
        // A system font's unrelated private-use glyph can look like a different action.
        // Keep the DOM/layout text intact but use a neutral box until the icon is available.
        if (Rune.TryGetRuneAt(text, 0, out var first) && first.Utf16SequenceLength == text.Length &&
            Rune.GetUnicodeCategory(first) == System.Globalization.UnicodeCategory.PrivateUse) text = "\u25a1";
        return fallback;

        static bool HasGlyphs(OpenTypeFace face, string text)
        {
            foreach (var rune in text.EnumerateRunes())
                if (!face.TryGetGlyph(rune.Value, out var id) || id == 0) return false;
            return true;
        }
    }

    internal FontDownload? RequestFont(HtmlFontRule rule, bool start)
    {
        // AwAUI's managed OpenType reader is not an untrusted-font sanitizer.
        // Public/isolated mode must not transfer or decode font bytes in this process.
        if (Lifetime.IsCancellationRequested || IsRendererMirror || RendererContext is not null || _publicScope is not null ||
            (Browser is null ? _pageOptions?.EnableScripts != true : Browser.Options.ScriptMode != HtmlBrowserScriptMode.TrustedInProcess)) return null;
        if (rule.Link is not null && CurrentStyleLink(rule.Link) is { } link && !CanReadStyleRules(link)) return null;
        if (_mediaDirty) RefreshMediaPolicies();
        if (_mediaPolicyOverflow) return null;
        var options = Browser?.Options;
        foreach (var source in rule.Sources)
        {
            var embedded = source.StartsWith("data:", StringComparison.OrdinalIgnoreCase);
            Uri? url = null;
            if (!embedded)
            {
                if (Browser is null || Context is null || Address is null || ResolveBackgroundAddress(rule.Link, source) is not { } resolved ||
                    !HtmlResources.SameOrigin(Address, resolved)) continue;
                url = HtmlResources.WithoutFragment(resolved);
            }
            if (!AllowsSource(_mediaPolicies, Address, url, "font-src")) continue;
            var key = url?.AbsoluteUri ?? source;
            if (_fonts.TryGetValue(key, out var cached))
            {
                if (cached.Loading || cached.Engine is not null) return cached;
                continue;
            }
            if (!start || _fonts.Count >= 16) return null;
            var download = new FontDownload();
            _fonts.Add(key, download);
            if (!ReserveImageRequest(options?.MaximumPageResources ?? 48))
            {
                RecordResourceFailure(url, "font", HtmlResourceFailureCategory.Budget, "Page resource count limit was exceeded.");
                return null;
            }
            if (url is not null)
            {
                download.Loading = true;
                if (++PendingFonts == 1) ScriptHost?.FontLoadingStarted();
                _ = DownloadFont(url, download, _mediaPolicies.ToArray(), Address!, ReferrerFor(rule.Link));
                return download;
            }
            var comma = source.IndexOf(',');
            if (comma > 5 && source.AsSpan(5, comma - 5).EndsWith(";base64", StringComparison.OrdinalIgnoreCase) &&
                FontMime(source[5..comma].Split(';')[0]) && HtmlDataUrl.TryDecodeBase64(source.AsSpan(comma + 1),
                    Math.Min(FontByteLimit, options?.MaximumResponseBytes ?? FontByteLimit), out var bytes) &&
                CountResourceBytes(bytes.Length, options?.MaximumPageResourceBytes ?? 16 * 1024 * 1024) && DecodeFont(bytes, download))
                return download;
            RecordResourceFailure(null, "font", HtmlResourceFailureCategory.Decode, "Embedded font data could not be decoded.");
        }
        return null;
    }

    private async Task DownloadFont(Uri url, FontDownload download, string[] policies, Uri origin, HtmlReferrer referrer)
    {
        var options = Browser!.Options;
        HtmlResourceFailure? failure = null;
        var decoded = new FontDownload();
        bool Redirect(Uri _, Uri next) => HtmlResources.SameOrigin(origin, next) && AllowsSource(policies, origin, next, "font-src");
        try
        {
            await ResourceTransfers.WaitAsync(Lifetime).ConfigureAwait(false);
            try
            {
                var resource = await Browser.Resources.LoadAsync(url, Lifetime, allowRedirect: Redirect, referrer: referrer,
                    responseLimit: FontByteLimit).ConfigureAwait(false);
                if (!CountResourceBytes(resource.Bytes.Length, options.MaximumPageResourceBytes))
                    failure = new(url, "font", HtmlResourceFailureCategory.Budget, "Page resource byte limit was exceeded.");
                else if (!resource.IsSuccess)
                    failure = new(url, "font", HtmlResourceFailureCategory.HttpStatus, $"HTTP {(int)resource.Status} {resource.Status}.");
                else if (!FontMime(resource.ContentType))
                    failure = new(url, "font", HtmlResourceFailureCategory.ContentType, "Expected a TrueType font.");
                else if (!DecodeFont(resource.Bytes, decoded))
                    failure = new(url, "font", HtmlResourceFailureCategory.Decode, "Font data could not be decoded.");
            }
            finally { ResourceTransfers.Release(); }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or ObjectDisposedException)
        {
            failure = DescribeAssetLoadFailure(url, "font", url.AbsoluteUri, error);
        }
        if (Lifetime.IsCancellationRequested) return;
        Context!.Post(_ =>
        {
            if (Lifetime.IsCancellationRequested) return;
            if (failure is not null) RecordResourceFailure(url, "font", failure.Category, failure.Message);
            download.Face = decoded.Face;
            download.Engine = decoded.Engine;
            download.Loading = false;
            PendingFonts--;
            FontRevision++;
            MarkDirty();
            PublishChanges();
            ScriptHost?.FontLoadingChanged(failure is not null);
        }, null);
    }

    private static bool FontMime(string? type) => type?.Split(';')[0].Trim().ToLowerInvariant() is
        "font/ttf" or "font/otf" or "font/sfnt" or "application/font-sfnt" or "application/x-font-ttf" or
        "application/x-font-truetype" or "application/octet-stream";

    private static bool DecodeFont(byte[] bytes, FontDownload download)
    {
        // Only standalone, uncompressed TrueType outlines. No collections or
        // compressed/variable/bitmap fonts; cap table counts before parsing.
        if (bytes.Length < 12 || BinaryPrimitives.ReadInt32BigEndian(bytes) != 0x10000) return false;
        int count = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(4));
        if (count is < 1 or > 64 || bytes.Length < 12 + 16 * count) return false;
        for (var i = 0; i < count; i++)
        {
            var table = bytes.AsSpan(12 + i * 16, 16);
            var offset = BinaryPrimitives.ReadUInt32BigEndian(table[8..]);
            var length = BinaryPrimitives.ReadUInt32BigEndian(table[12..]);
            if (offset > bytes.Length || length > bytes.Length - offset ||
                Encoding.ASCII.GetString(table[..4]) is "fvar" or "sbix" or "CBDT" or "SVG " or "COLR") return false;
        }
        try
        {
            if (!OpenTypeFace.TryLoad(bytes, 0, out var face) || face.GlyphCount is < 1 or > 16384 ||
                face.Metrics.UnitsPerEm is < 16 or > 16384) return false;
            var fonts = new FontCollection();
            fonts.Register(face);
            download.Face = face;
            download.Engine = new DefaultTextEngine(fonts);
            return true;
        }
        catch (Exception ex) when (ex is InvalidFontException or ArgumentException or InvalidOperationException or
            IndexOutOfRangeException or OverflowException or InvalidDataException or NotSupportedException) { return false; }
    }
}
