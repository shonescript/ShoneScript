using System.Globalization;
using System.Text;
using System.Xml;
using AngleSharp.Dom;
using AwAUI.Graphics;
using AwAUI.Svg;
using AwAUI.Text;
using AwAUI.UI;
using ShoneHtml.Layout;
using UiRect = AwAUI.Rect;

namespace ShoneHtml.AwAUI;

public sealed partial class HtmlAwAUILayoutSurface
{
    // Never install an image resolver or follow external hrefs.
    private TextEngine? _svgTextEngine;
    private SvgParseOptions? _svgOptions;
    private SvgParseOptions SvgOptions => _svgOptions ??= new()
    {
        // Without a renderer at parse time AwAUI discards <text> nodes entirely.
        TextRenderer = new TextEngineSvgTextRenderer(_textEngine!),
        MaxInputLength = 512 * 1024, MaxDepth = 64, MaxElements = 4096, MaxAttributesPerElement = 96,
        MaxUseDepth = 16, MaxRenderNodes = 8192, MaxPathSegments = 65536, MaxFlattenedPoints = 131072,
        MaxDashSegments = 8192, MaxSelectorWork = 500000, MaxImagePixels = 0
    };

    private static SvgRenderOptions SvgPaintOptions(HtmlColor color) => new() { CurrentColor = ToUiColor(color) };

    private sealed record SvgCache(int Version, float Width, float Height, HtmlColor Color, string? Source, int UnresolvedUses)
    {
        internal SvgTimeline? Animation;
        internal DisplayList? List;
        internal bool HasDrawing;
    }

    private int _svgLayoutVersion;
    private readonly Dictionary<IElement, SvgCache> _inlineSvg = new(ReferenceEqualityComparer.Instance);
    private int _svgSourceChars;

    /// <summary>Nonempty, visible inline SVG viewports considered in the last surface paint, even if empty or invalid.</summary>
    public int LastInlineSvgVisible { get; private set; }

    /// <summary>Missing, external or unsupported use targets in those snapshots, including imported sprite definitions.
    /// Counts references rather than unique IDs or roots. This is not a document-wide DOM count.</summary>
    public int LastInlineSvgUnresolvedUses { get; private set; }

    /// <summary>Visible inline SVG roots with supported animation tracks, including completed tracks.</summary>
    public int LastInlineSvgAnimated { get; private set; }

    private void ResetSvgMetrics() =>
        LastInlineSvgVisible = LastInlineSvgUnresolvedUses = LastInlineSvgAnimated = LastInlineSvgPainted = 0;

    /// <summary>Inline SVG display lists with drawing commands submitted in the last surface paint,
    /// including cache hits. This is not a count of decoded images or nontransparent pixels.</summary>
    public int LastInlineSvgPainted { get; private set; }

    private void RemoveSvg(IElement element)
    {
        if (_inlineSvg.Remove(element, out var cached)) _svgSourceChars -= cached.Source?.Length ?? 0;
    }

    private void PaintInlineSvg(DrawingContext drawing, HtmlScrollFrame frame, in HtmlDrawItem item, UiRect bounds)
    {
        if (item.Opacity <= 0 || bounds.IsEmpty || !bounds.IsFinite) return;
        LastInlineSvgVisible++;
        if (bounds.Width > HtmlRaster.MaximumImageDimension ||
            bounds.Height > HtmlRaster.MaximumImageDimension || bounds.Width * bounds.Height > HtmlRaster.MaximumImagePixels) return;

        if (!ReferenceEquals(_svgTextEngine, _textEngine))
        {
            _svgTextEngine = _textEngine;
            _svgOptions = null;
            _inlineSvg.Clear();
            _svgSourceChars = 0;
        }
        var element = item.Element;
        var color = item.TextStyle.Color;
        string? recording = null;
        if (!_inlineSvg.TryGetValue(element, out var cached) || cached.Version != _svgLayoutVersion ||
            cached.Width != bounds.Width || cached.Height != bounds.Height || cached.Color != color)
        {
            string? source = null;
            var unresolved = 0;
            try
            {
                source = SvgSource(element, bounds, item.TextStyle, out unresolved);
            }
            catch (Exception error) when (IsSvgError(error)) { }
            RemoveSvg(element);
            _svgSourceChars += source?.Length ?? 0;
            while (_inlineSvg.Count >= 256 || _svgSourceChars > 4 * 1024 * 1024)
                RemoveSvg(_inlineSvg.Keys.First());
            // Unrelated relayouts must not discard a recording or restart the timeline.
            if (cached is not null && cached.Source == source && cached.Color == color)
                cached = cached with { Version = _svgLayoutVersion, UnresolvedUses = unresolved };
            else
            {
                cached = new(_svgLayoutVersion, bounds.Width, bounds.Height, color, source, unresolved);
                recording = source;
            }
            _inlineSvg[element] = cached;
        }
        LastInlineSvgUnresolvedUses += cached.UnresolvedUses;
        try
        {
            if (recording is not null) cached.Animation = SvgTimeline.Parse(ref recording);
            if (cached.Animation is { } timeline)
            {
                LastInlineSvgAnimated++;
                recording = timeline.Sample(frame) ?? recording;
            }
            if (recording is not null)
            {
                cached.List = RecordSvg(recording, new UiRect(0, 0, bounds.Width, bounds.Height), color);
                cached.HasDrawing = cached.List is not null && HasSvgDrawing(cached.List);
            }
        }
        catch (Exception error) when (IsSvgError(error))
        {
            // Invalid input is a transparent replacement, not a failed page frame.
            cached.List = null;
        }
        if (cached.List is not { } content) return;
        drawing.Translate(bounds.X, bounds.Y);
        drawing.DrawDisplayList(content);
        if (cached.HasDrawing) LastInlineSvgPainted++;
    }

    private static bool IsSvgError(Exception error) => error is SvgParseException or XmlException or ArgumentException or
        InvalidOperationException or OverflowException or FormatException or NotSupportedException;

    // Empty definitions and unresolved uses can still record viewport clips and transforms.
    private static bool HasSvgDrawing(DisplayList list)
    {
        var reader = list.GetReader();
        while (reader.MoveNext())
            if (reader.Op is DrawOp.FillPath or DrawOp.StrokePath or DrawOp.FillRect or DrawOp.StrokeRect or
                DrawOp.FillRoundRect or DrawOp.StrokeRoundRect or DrawOp.FillEllipse or DrawOp.DrawLine or
                DrawOp.DrawPolyline or DrawOp.DrawCurve or DrawOp.DrawGlyphRun or
                DrawOp.DrawGlyphRunInline or DrawOp.DrawDisplayList) return true;
        return false;
    }

    private string? SvgSource(IElement root, UiRect bounds, HtmlTextStyle inherited, out int unresolved)
    {
        var styles = _layout.BeginStyles();
        try { return SvgSource(root, bounds, inherited, styles, out unresolved); }
        finally { styles.EndLayout(); }
    }

    private string? SvgSource(IElement root, UiRect bounds, HtmlTextStyle inherited, HtmlStyles styles, out int unresolved)
    {
        unresolved = 0;
        // HTML serialization can omit the xlink namespace, contain non-XML text and include unrelated
        // HTML subtrees. Copy just the supported SVG vocabulary with XML escaping and pre-parse limits.
        var buffer = new StringBuilder();
        using var xml = XmlWriter.Create(buffer, new XmlWriterSettings { OmitXmlDeclaration = true });
        var remaining = SvgOptions.MaxElements;
        var chars = SvgOptions.MaxInputLength;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var references = new List<string>();
        List<string?>? uses = null;
        var useTargets = new HashSet<string>(StringComparer.Ordinal);
        var declarations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var rootFont = HtmlTextStyle.Default.FontSize;
        var rootStyle = default(HtmlStyle);
        if (!WriteNode(root, 1, default)) return null;
        if (references.Count > 0)
        {
            xml.WriteStartElement("defs");
            var lookups = 0;
            for (var i = 0; i < references.Count; i++)
            {
                var id = references[i];
                if (!ids.Add(id)) continue;
                if (++lookups > 256) return null;
                if (_page.Document.GetElementById(id) is { } target && target.NamespaceUri == root.NamespaceUri &&
                    !WriteNode(target, 3, rootStyle)) return null;
            }
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
        xml.Flush();
        // Wait for forward references and transitive symbol imports before classifying use targets.
        if (uses is not null) unresolved = uses.Count(id => id is null || !useTargets.Contains(id));
        return buffer.Length <= SvgOptions.MaxInputLength ? buffer.ToString() : null;

        void AddPaintReference(string value)
        {
            var text = value.AsSpan().Trim();
            var end = text.IndexOf(')');
            if (end <= 4 || !text.StartsWith("url(", StringComparison.OrdinalIgnoreCase)) return;
            var url = text[4..end].Trim().Trim("\"'");
            if (url.Length > 1 && url[0] == '#') references.Add(url[1..].ToString());
        }

        bool WriteNode(IElement element, int depth, in HtmlStyle parent)
        {
            if (--remaining < 0 || depth > SvgOptions.MaxDepth || element.Attributes.Length > SvgOptions.MaxAttributesPerElement) return false;
            var name = element.LocalName;
            if (name is "animate" or "animateTransform")
            {
                foreach (var attribute in element.Attributes)
                    if ((chars -= attribute.Name.Length + attribute.Value.Length + 4) < 0) return false;
                WriteSvgAnimation(xml, element);
                return true;
            }
            if (name is not ("svg" or "g" or "defs" or "symbol" or "use" or "path" or "line" or "text" or "tspan" or "circle" or
                "ellipse" or "rect" or "polyline" or "polygon" or "clipPath" or "linearGradient" or "radialGradient" or
                "stop" or "marker" or "style" or "filter" or "feGaussianBlur" or "feDropShadow" or "fedropshadow")) return true;
            xml.WriteStartElement(name);
            if (depth == 1)
            {
                // Without a viewBox, user units are CSS pixels in the final viewport (not 300x150).
                xml.WriteAttributeString("width", bounds.Width.ToString(CultureInfo.InvariantCulture));
                xml.WriteAttributeString("height", bounds.Height.ToString(CultureInfo.InvariantCulture));
                // The standalone SVG snapshot has no HTML ancestors from which to inherit typography.
                if (!element.HasAttribute("font-family") && inherited.FontFamily is { Length: > 0 } family)
                {
                    if ((chars -= family.Length) < 0) return false;
                    xml.WriteAttributeString("font-family", family);
                }
                if (!element.HasAttribute("font-size") && inherited.FontSize > 0)
                    xml.WriteAttributeString("font-size", inherited.FontSize.ToString(CultureInfo.InvariantCulture));
            }
            if (element.Id is { Length: > 0 } id)
            {
                ids.Add(id);
                if (name is "svg" or "g" or "symbol" or "use" or "path" or "line" or "text" or "circle" or
                    "ellipse" or "rect" or "polyline" or "polygon") useTargets.Add(id);
            }
            foreach (var attribute in element.Attributes)
            {
                var key = attribute.Name;
                var value = attribute.Value;
                if ((chars -= key.Length + value.Length + 4) < 0) return false;
                if (key is "href" or "xlink:href" or "style" || key.Contains(':') || key == "xmlns" ||
                    key.StartsWith("on", StringComparison.OrdinalIgnoreCase) || (depth == 1 && key is "width" or "height")) continue;
                if (key is "fill" or "stroke" or "clip-path" or "filter" or "marker-start" or "marker-mid" or "marker-end")
                    AddPaintReference(value);
                xml.WriteAttributeString(key switch { "viewbox" => "viewBox", "preserveaspectratio" => "preserveAspectRatio", _ => key }, value);
            }

            // The standalone SVG parser can't see document selectors or inherited CSS variables.
            // Pass only authored vector declarations; leave unspecified paint to SVG inheritance,
            // especially when a hidden sprite is instantiated under a differently colored <use>.
            declarations.Clear();
            var style = depth == 1
                ? rootStyle = styles.ComputeInherited(element, rootFont, declarations, out rootFont)
                : styles.Compute(element, parent, rootFont, declarations, forPaint: false);
            var inline = element.GetAttribute("style");
            StringBuilder? resolved = null;
            foreach (var (property, value) in declarations)
            {
                if (property is not ("fill" or "fill-opacity" or "fill-rule" or "stroke" or "stroke-width" or
                    "stroke-opacity" or "stroke-linecap" or "stroke-linejoin" or "stroke-dasharray" or "stroke-dashoffset" or
                    "color" or "stop-color" or "stop-opacity" or "clip-path" or "clip-rule" or "marker-start" or "marker-mid" or "marker-end")) continue;
                if ((chars -= property.Length + value.Length + 2) < 0) return false;
                AddPaintReference(value);
                (resolved ??= new StringBuilder(inline)).Append(';').Append(property).Append(':').Append(value);
            }
            if (resolved is not null || !string.IsNullOrEmpty(inline)) xml.WriteAttributeString("style", resolved?.ToString() ?? inline);
            if (name is "use" or "linearGradient" or "radialGradient")
            {
                var href = (element.GetAttribute("href") ?? element.GetAttribute("xlink:href"))?.Trim();
                var target = href is { Length: > 1 } && href[0] == '#' ? href[1..] : null;
                if (name == "use") (uses ??= []).Add(target);
                if (target is not null)
                {
                    xml.WriteAttributeString("href", href);
                    references.Add(target);
                }
            }
            for (var child = element.FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is IElement nested && !WriteNode(nested, depth + 1, style)) return false;
                if (name is "style" or "text" or "tspan" && child is IText text)
                {
                    if ((chars -= text.Data.Length) < 0) return false;
                    xml.WriteString(text.Data);
                }
            }
            if (depth > 1) xml.WriteEndElement();
            return true;
        }
    }
}
