using System.Globalization;
using System.Xml.Linq;
using AwAUI.Graphics;
using AwAUI.Svg;
using UiRect = AwAUI.Rect;

namespace ShoneHtml.AwAUI;

public sealed partial class HtmlAwAUILayoutSurface
{
    private DisplayList? RecordSvg(string source, UiRect viewport, HtmlColor color)
    {
        var paint = SvgPaintOptions(color);
        DisplayList? Unfiltered()
        {
            var svg = SvgDocument.Parse(source, SvgOptions);
            return svg.IsEmpty ? null : svg.ToDisplayList(viewport, paint);
        }
        if (!source.Contains("<filter", StringComparison.Ordinal)) return Unfiltered();

        // AwAUI.Svg ignores filter references. Record root shapes/groups in document order,
        // isolating each filtered sibling so its blur doesn't sample the preceding artwork.
        // Only parse our bounded, XML-escaped snapshot, never the original HTML.
        var root = XElement.Parse(source, LoadOptions.PreserveWhitespace);
        var filters = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var filter in root.Descendants("filter"))
            if ((string?)filter.Attribute("id") is { Length: > 0 } id) filters.TryAdd($"url(#{id})", filter);
        var definitions = root.Elements().Where(e => e.Name.LocalName is "defs" or "style" or "symbol" or "clipPath" or "linearGradient" or "radialGradient" or "marker").ToArray();
        var parts = root.Elements().Except(definitions).Where(e => e.Name != "filter").ToArray();
        var count = parts.Count(e => filters.ContainsKey((string?)e.Attribute("filter") ?? ""));
        if (count is 0 or > 16 || (2 * count + 1) * source.Length > 2 * 1024 * 1024) return Unfiltered();

        float sx = 1, sy = 1;
        if (root.Attribute("viewBox") is { } viewBox && Numbers(viewBox.Value) is [_, _, > 0 and var w, > 0 and var h])
        {
            sx = viewport.Width / w;
            sy = viewport.Height / h;
            if (!float.IsFinite(sx) || !float.IsFinite(sy)) return Unfiltered();
            var aspect = (string?)root.Attribute("preserveAspectRatio") ?? "";
            if (aspect != "none") sx = sy = aspect.Contains("slice", StringComparison.Ordinal) ? Math.Max(sx, sy) : Math.Min(sx, sy);
        }
        using var dc = new DrawingContext();
        dc.ClipRect(viewport);
        var start = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            if (!filters.TryGetValue((string?)parts[i].Attribute("filter") ?? "", out var def) || SvgFilter(def, sx, sy) is not { } effect) continue;
            Draw(start, i);
            dc.PushLayer(new LayerOptions(1, BlendMode.SrcOver, null, effect));
            Draw(i, i + 1);
            dc.PopLayer();
            start = i + 1;
        }
        Draw(start, parts.Length);
        return dc.Finish();

        void Draw(int from, int to)
        {
            if (from >= to) return;
            var fragment = new XElement(root.Name, root.Attributes(), definitions, parts[from..to]);
            var svg = SvgDocument.Parse(fragment.ToString(SaveOptions.DisableFormatting), SvgOptions);
            if (!svg.IsEmpty) svg.Draw(dc, viewport, paint);
        }
    }

    private static float[] Numbers(string text) => text.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
        .Select(s => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && float.IsFinite(n) ? n : float.NaN).ToArray();

    private static Filter? SvgFilter(XElement definition, float sx, float sy)
    {
        List<FilterOperation> operations = [];
        foreach (var node in definition.Elements())
        {
            if (operations.Count >= 8) return null;
            var drop = node.Name.LocalName is "feDropShadow" or "fedropshadow";
            if (!drop && node.Name != "feGaussianBlur") return null;
            var deviations = Numbers((string?)node.Attribute("stdDeviation") ?? (string?)node.Attribute("stddeviation") ?? (drop ? "2" : "0"));
            if (deviations.Length is not (1 or 2) || deviations.Any(n => !float.IsFinite(n) || n < 0)) return null;
            var x = Math.Min(128, deviations[0] * sx);
            var y = Math.Min(128, deviations[^1] * sy);
            if (!drop) operations.Add(FilterOperation.Blur(x, y));
            else
            {
                float Value(string name, float fallback) => float.TryParse((string?)node.Attribute(name), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : fallback;
                var ink = HtmlStyles.TryColor((string?)node.Attribute("flood-color") ?? "#000", out var parsed) ? parsed : HtmlColor.FromRgb(0, 0, 0);
                var alpha = (byte)Math.Round(ink.A * Math.Clamp(Value("flood-opacity", 1), 0, 1));
                operations.Add(new DropShadowFilterOperation(Value("dx", 2) * sx, Value("dy", 2) * sy, x, y, ToUiColor(ink with { A = alpha })));
            }
        }
        return operations.Count == 0 ? null : new Filter(operations);
    }
}
