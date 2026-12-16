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
    // Static vector content only. In particular, never install an image resolver or follow external hrefs.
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

    private sealed record SvgCache(int Version, float Width, float Height, HtmlColor Color, string? Source, DisplayList? List);
    private readonly Dictionary<IElement, SvgCache> _inlineSvg = new(ReferenceEqualityComparer.Instance);
    private int _svgSourceChars;

    private void RemoveSvg(IElement element)
    {
        if (_inlineSvg.Remove(element, out var cached)) _svgSourceChars -= cached.Source?.Length ?? 0;
    }

    private void PaintInlineSvg(DrawingContext drawing, in HtmlDrawItem item, UiRect bounds)
    {
        if (item.Opacity <= 0 || bounds.IsEmpty || !bounds.IsFinite || bounds.Width > HtmlRaster.MaximumImageDimension ||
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
        if (!_inlineSvg.TryGetValue(element, out var cached) || cached.Version != LayoutVersion ||
            cached.Width != bounds.Width || cached.Height != bounds.Height || cached.Color != color)
        {
            string? source = null;
            DisplayList? list = null;
            try
            {
                source = SvgSource(element, bounds, item.TextStyle);
                // The page can change for unrelated reasons. Compare the complete bounded snapshot,
                // including referenced sprite symbols, before paying for another parse/recording.
                if (cached is not null && cached.Source == source && cached.Color == color)
                    list = cached.List;
                else if (source is not null)
                    list = RecordSvg(source, new UiRect(0, 0, bounds.Width, bounds.Height), color);
            }
            catch (Exception error) when (error is SvgParseException or XmlException or ArgumentException or
                InvalidOperationException or OverflowException or FormatException or NotSupportedException)
            {
                // Invalid input is a transparent replacement, not a failed page frame.
            }
            RemoveSvg(element);
            _svgSourceChars += source?.Length ?? 0;
            while (_inlineSvg.Count >= 256 || _svgSourceChars > 4 * 1024 * 1024)
                RemoveSvg(_inlineSvg.Keys.First());
            _inlineSvg[element] = cached = new(LayoutVersion, bounds.Width, bounds.Height, color, source, list);
        }
        if (cached.List is not { } content) return;
        drawing.Translate(bounds.X, bounds.Y);
        drawing.DrawDisplayList(content);
    }

    private string? SvgSource(IElement root, UiRect bounds, HtmlTextStyle inherited)
    {
        // HTML serialization can omit the xlink namespace, contain non-XML text and include unrelated
        // HTML subtrees. Copy just the supported SVG vocabulary with XML escaping and pre-parse limits.
        var buffer = new StringBuilder();
        using var xml = XmlWriter.Create(buffer, new XmlWriterSettings { OmitXmlDeclaration = true });
        var remaining = SvgOptions.MaxElements;
        var chars = SvgOptions.MaxInputLength;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var references = new List<string>();
        if (!WriteNode(root, 1)) return null;
        if (references.Count > 0)
        {
            xml.WriteStartElement("defs");
            for (var i = 0; i < references.Count; i++)
            {
                var id = references[i];
                if (!ids.Add(id)) continue;
                if (i >= 256) return null;
                if (_page.Document.GetElementById(id) is { } target && target.NamespaceUri == root.NamespaceUri &&
                    !WriteNode(target, 3)) return null;
            }
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
        xml.Flush();
        return buffer.Length <= SvgOptions.MaxInputLength ? buffer.ToString() : null;

        bool WriteNode(IElement element, int depth)
        {
            if (--remaining < 0 || depth > SvgOptions.MaxDepth || element.Attributes.Length > SvgOptions.MaxAttributesPerElement) return false;
            var name = element.LocalName;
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
            if (element.Id is { Length: > 0 } id) ids.Add(id);
            foreach (var attribute in element.Attributes)
            {
                var key = attribute.Name;
                var value = attribute.Value;
                if ((chars -= key.Length + value.Length + 4) < 0) return false;
                if (key is "href" or "xlink:href" || key.Contains(':') || key == "xmlns" ||
                    key.StartsWith("on", StringComparison.OrdinalIgnoreCase) || (depth == 1 && key is "width" or "height")) continue;
                xml.WriteAttributeString(key switch { "viewbox" => "viewBox", "preserveaspectratio" => "preserveAspectRatio", _ => key }, value);
            }
            if (name is "use" or "linearGradient" or "radialGradient")
            {
                var href = element.GetAttribute("href") ?? element.GetAttribute("xlink:href");
                if (href is { Length: > 1 } && href[0] == '#')
                {
                    xml.WriteAttributeString("href", href);
                    references.Add(href[1..]);
                }
            }
            for (var child = element.FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is IElement nested && !WriteNode(nested, depth + 1)) return false;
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
