using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using AngleSharp.Dom;
using ShoneHtml.Layout;

namespace ShoneHtml.AwAUI;

public sealed partial class HtmlAwAUILayoutSurface
{
    // Keep animation inputs in the cache key, but never give the renderer executable
    // SMIL or a URI. Only direct-child, replace-mode animations are supported.
    private static void WriteSvgAnimation(XmlWriter xml, IElement element)
    {
        if (element.HasAttribute("href") || element.HasAttribute("xlink:href") || element.HasAttribute("end") ||
            element.HasAttribute("repeatDur") || element.HasAttribute("keyTimes") ||
            element.GetAttribute("calcMode") is not (null or "linear") ||
            element.GetAttribute("additive") is not (null or "replace") ||
            element.GetAttribute("accumulate") is not (null or "none")) return;

        xml.WriteStartElement(element.LocalName);
        foreach (var attribute in element.Attributes)
        {
            if (attribute.Name is "attributeName" or "type" or "from" or "to" or "values" or "begin" or "dur" or "repeatCount" or "fill")
                xml.WriteAttributeString(attribute.Name, attribute.Value);
        }
        xml.WriteEndElement();
    }

    // A private, bounded XML snapshot is mutated instead of the DOM. Static icons
    // never allocate a timeline; dynamic icons do not recompute CSS or chase IDs per tick.
    private sealed class SvgTimeline(XElement root, List<SvgTrack> tracks)
    {
        internal static SvgTimeline? Parse(ref string source)
        {
            if (!source.Contains("<animate", StringComparison.Ordinal)) return null;
            var root = XElement.Parse(source, LoadOptions.PreserveWhitespace);
            var targets = root.Descendants("use").Select(use => (string?)use.Attribute("href")).ToHashSet(StringComparer.Ordinal);
            List<SvgTrack> tracks = [];
            foreach (var node in root.Descendants().Where(n => n.Name.LocalName is "animate" or "animateTransform").ToArray())
            {
                if (tracks.Count < 128 && SvgTrack.Parse(node) is { } track &&
                    !tracks.Any(t => t.Target == track.Target && t.Property == track.Property) &&
                    IsInstantiated(track.Target)) tracks.Add(track);
                node.Remove();
            }
            source = root.ToString(SaveOptions.DisableFormatting);
            return tracks.Count == 0 ? null : new(root, tracks);

            bool IsInstantiated(XElement target)
            {
                foreach (var ancestor in target.AncestorsAndSelf())
                {
                    if (ancestor.Attribute("id") is { } id && targets.Contains("#" + id.Value)) return true;
                    if (ancestor.Name.LocalName is "defs" or "symbol") return false;
                }
                return true;
            }
        }

        internal string? Sample(HtmlScrollFrame frame)
        {
            var changed = false;
            foreach (var track in tracks)
            {
                var value = track.Sample(frame);
                if ((string?)track.Target.Attribute(track.Property) == value) continue;
                track.Target.SetAttributeValue(track.Property, value);
                changed = true;
            }
            return changed ? root.ToString(SaveOptions.DisableFormatting) : null;
        }
    }

    private sealed record SvgTrack(XElement Target, string Property, string? BaseValue, string? Transform,
        float[][] Values, double Begin, double Duration, double Repeats, bool Freeze)
    {
        internal static SvgTrack? Parse(XElement node)
        {
            var target = node.Parent!;
            var property = (string?)node.Attribute("attributeName");
            string? transform = null;
            if (node.Name == "animateTransform")
            {
                if (property is not (null or "transform")) return null;
                property = "transform";
                transform = (string?)node.Attribute("type");
                if (transform is not ("rotate" or "translate" or "scale")) return null;
            }
            else if (property is not ("opacity" or "fill-opacity" or "stroke-opacity" or "stroke-width" or "stroke-dashoffset" or
                "x" or "y" or "x1" or "x2" or "y1" or "y2" or "cx" or "cy" or "r" or "rx" or "ry" or "width" or "height")) return null;
            if (target.Parent is null && property is "width" or "height") return null;

            var begin = Milliseconds((string?)node.Attribute("begin") ?? "0");
            var duration = Milliseconds((string?)node.Attribute("dur") ?? "");
            // Keep all arithmetic within the range of the document clock, even for huge exponents.
            if (!(Math.Abs(begin) <= TimeSpan.MaxValue.TotalMilliseconds &&
                duration >= .001 && duration <= TimeSpan.MaxValue.TotalMilliseconds)) return null;
            var repeat = (string?)node.Attribute("repeatCount") ?? "1";
            var repeats = double.PositiveInfinity;
            if (repeat != "indefinite" && (!double.TryParse(repeat, NumberStyles.Float, CultureInfo.InvariantCulture, out repeats) ||
                !double.IsFinite(repeats) || repeats <= 0)) return null;

            string[] keys;
            if (node.Attribute("values") is { } values) keys = values.Value.TrimEnd(';').Split(';', 65);
            else if (node.Attribute("from") is { } from && node.Attribute("to") is { } to) keys = [from.Value, to.Value];
            else return null;
            if (keys.Length is < 2 or > 64) return null;
            if (keys.Any(key => key.Length > 256)) return null;
            var frames = Array.ConvertAll(keys, Numbers);
            var width = frames[0].Length;
            if (!(transform switch { "rotate" => width is 1 or 3, "translate" or "scale" => width is 1 or 2, _ => width == 1 }) ||
                frames.Any(key => key.Length != width || key.Any(n => !float.IsFinite(n) || Math.Abs(n) > 1_000_000))) return null;
            return new(target, property, (string?)target.Attribute(property), transform, frames, begin, duration, repeats,
                (string?)node.Attribute("fill") == "freeze");
        }

        private static double Milliseconds(string text)
        {
            var span = text.AsSpan().Trim();
            var ms = span.EndsWith("ms", StringComparison.Ordinal);
            if (ms) span = span[..^2];
            else if (span.EndsWith('s')) span = span[..^1];
            return double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n * (ms ? 1 : 1000) : double.NaN;
        }

        internal string? Sample(HtmlScrollFrame frame)
        {
            var cycles = (frame.AnimationTime.TotalMilliseconds - Begin) / Duration;
            var finished = cycles >= Repeats;
            if (!finished) frame.NeedsAnimationFrame = true;
            if (cycles < 0 || finished && !Freeze) return BaseValue;
            var phase = finished ? Repeats - Math.Ceiling(Repeats) + 1 : cycles - Math.Floor(cycles);
            var position = phase * (Values.Length - 1);
            var index = Math.Min((int)position, Values.Length - 2);
            var a = Values[index];
            var b = Values[index + 1];
            float Value(int i) => float.Lerp(a[i], b[i], (float)(position - index));
            return a.Length switch
            {
                3 => FormattableString.Invariant($"rotate({Value(0)} {Value(1)} {Value(2)})"),
                2 => FormattableString.Invariant($"{Transform}({Value(0)} {Value(1)})"),
                _ when Transform is not null => FormattableString.Invariant($"{Transform}({Value(0)})"),
                _ => Value(0).ToString(CultureInfo.InvariantCulture)
            };
        }
    }
}
