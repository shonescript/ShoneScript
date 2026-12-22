using System.Globalization;
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Graphics.Text;
using AwAUI.Svg;
using AwAUI.Text;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal static class CanvasSvgPath
{
    internal static void Parse(CanvasPath path, string data)
    {
        if (data.Length > 65536) throw new JsException(JsValue.From(new JsError("RangeError", "Path data too long")));
        Interpreter.ChargeNativeWork(data.Length);
        // Use the SVG parser for relative commands, shorthand curves and elliptical arcs.
        if (data.Any(c => !char.IsAsciiLetterOrDigit(c) && !char.IsWhiteSpace(c) && c is not ('.' or ',' or '-' or '+'))) return;
        try
        {
            var svg = SvgDocument.Parse($"<svg xmlns='http://www.w3.org/2000/svg' width='100' height='100'><path stroke='black' d='{data}'/></svg>",
                new SvgParseOptions { MaxPathSegments = 16384, MaxFlattenedPoints = 131072 });
            var list = svg.ToDisplayList(new AwAUI.Rect(0,0,100,100));
            if (list.Resources.OfType<VectorPath>().FirstOrDefault() is { } geometry) path.Append(geometry, Matrix3x2.Identity);
        }
        catch (SvgParseException) { /* Invalid path data produces an empty path. */ }
    }
}

internal sealed partial class HtmlScriptHost
{
    private DefaultTextEngine? _canvasText;

    private static DefaultTextEngine CreateCanvasTextEngine()
    {
        var fonts = SystemFonts.CreateCollection();
        // Chromium's Windows sans-serif is Arial, not the system UI font.
        if (OperatingSystem.IsWindows()) fonts.SetGenericFamily("sans-serif", "Arial");
        return new DefaultTextEngine(fonts);
    }

    private readonly record struct CanvasFont(float Size, string[] Families, bool Bold, bool Italic)
    {
        internal static bool TryParse(string value, out CanvasFont font)
        {
            font = default;
            var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            bool bold = false, italic = false;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                var token = parts[i].Split('/')[0].ToLowerInvariant();
                if (token is "bold" or "bolder" or "600" or "700" or "800" or "900") { bold = true; continue; }
                if (token is "italic" or "oblique") { italic = true; continue; }
                if (token is "normal" or "100" or "200" or "300" or "400" or "500") continue;
                if (token.Length < 3 || !float.TryParse(token.AsSpan(0, token.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out var size)) return false;
                size *= token[^2..] switch { "pt" => 96f / 72, "px" => 1, "em" => 16, _ => 0 };
                if (!(size > 0 && size <= TextStyle.MaxFontSize)) return false;
                var families = string.Join(' ', parts[(i + 1)..]).Split(',').Select(s => s.Trim(' ', '\'', '"')).ToArray();
                font = new(size, families, bold, italic);
                return true;
            }
            return false;
        }
    }

    private JsValue CanvasText(HtmlCanvas canvas, JsValue[] args, bool? stroke)
    {
        var text = Arg(args,0).ToJsString();
        if (text.Length > 4096) throw new JsException(Error("RangeError", "Canvas text too long"));
        Interpreter.ChargeNativeWork(text.Length * 64);
        text = text.Replace('\n',' ').Replace('\r',' ').Replace('\t',' ').Replace('\f',' ');
        var s = canvas.State;
        CanvasFont.TryParse(s.Font, out var font);
        Px(s.LetterSpacing, out var spacing);
        Px(s.WordSpacing, out var wordSpacing);
        // Canvas uses the browser default when none of its requested families exist.
        // Keep a generic system fallback after explicit names such as Opificio.
        var families = font.Families.Length == 0 || !font.Families.Contains("sans-serif", StringComparer.OrdinalIgnoreCase)
            ? [.. font.Families, "sans-serif"] : font.Families;
        var engine = _page.SelectFont(_page.ScriptFontFaces(), ref text, font.Bold, font.Italic, ref families,
            _canvasText ??= CreateCanvasTextEngine());
        var style = new TextStyle
        {
            FontSize = font.Size, FontFamilies = families,
            FontWeight = font.Bold ? FontWeight.Bold : FontWeight.Normal,
            FontStyle = font.Italic ? FontStyle.Italic : FontStyle.Normal,
            LetterSpacing = spacing, WordSpacing = wordSpacing
        };
        var rtl = s.Direction == "rtl";
        var layout = engine.CreateLayout(text, new ParagraphStyle { TextStyle = style,
            Direction = rtl ? ParagraphDirection.RightToLeft : ParagraphDirection.LeftToRight });
        var width = layout.Width;
        var baseline = layout.FirstBaseline;
        var offset = s.Baseline switch
        {
            "top" => 0, "hanging" => baseline * .2f, "middle" => layout.Height / 2,
            "bottom" or "ideographic" => layout.Height, _ => baseline
        };
        var left = s.Align switch { "center" => width / 2, "right" => width, "end" when !rtl => width, "start" when rtl => width, _ => 0 };
        var builder = new PathBuilder();
        using var recording = new DrawingContext();
        // PaintDirect records a nonzero origin as a separate translation, not in
        // DrawGlyphRun. Apply the anchor once to the outlines shared by measure and paint.
        layout.PaintDirect(recording, default);
        var list = recording.Finish();
        var reader = list.GetReader();
        while (reader.MoveNext())
        {
            if (reader.Op == DrawOp.DrawGlyphRun)
            {
                var cmd = reader.Read<DrawGlyphRunCmd>();
                var run = reader.GetGlyphRun(cmd);
                var scale = Matrix3x2.CreateScale(run.Face.Metrics.GetScale(run.Size));
                for (int i = 0; i < run.Glyphs.Length; i++)
                {
                    var p = run.Positions[i];
                    var transform = scale * Matrix3x2.CreateTranslation(cmd.Origin.X + p.X - left, cmd.Origin.Y + p.Y - offset);
                    run.Face.GetOutline(run.Glyphs[i], run.Variation, builder, transform);
                }
            }
            else if (reader.Op == DrawOp.DrawGlyphRunInline)
            {
                // AwAUI 0.2.25 records PaintDirect text as a zero-allocation inline run.
                // Canvas needs glyph outlines for measureText and fillText/strokeText.
                var cmd = reader.Read<DrawGlyphRunInlineCmd>();
                var face = reader.GetInlineGlyphRun(cmd, out var xs, out var glyphs);
                var scale = Matrix3x2.CreateScale(face.Metrics.GetScale(cmd.Size));
                for (int i = 0; i < glyphs.Length; i++)
                {
                    var transform = scale * Matrix3x2.CreateTranslation(cmd.Origin.X + xs[i] - left, cmd.Origin.Y - offset);
                    face.GetOutline(glyphs[i], default, builder, transform);
                }
            }
        }
        var outline = builder.ToPath();
        if (stroke == null)
        {
            var result = NewObject();
            void Set(string key, double n) => result.Set(key, JsValue.From(n));
            var box = outline.Bounds;
            Set("width", width); Set("actualBoundingBoxLeft", -box.X); Set("actualBoundingBoxRight", box.X + box.Width);
            Set("actualBoundingBoxAscent", -box.Y); Set("actualBoundingBoxDescent", box.Y + box.Height);
            Set("fontBoundingBoxAscent", offset); Set("fontBoundingBoxDescent", layout.Height - offset);
            Set("emHeightAscent", offset); Set("emHeightDescent", layout.Height - offset);
            Set("alphabeticBaseline", offset - baseline); Set("hangingBaseline", offset - baseline * .2); Set("ideographicBaseline", offset - layout.Height);
            return JsValue.From(result);
        }
        var max = args.Length > 3 ? (float)args[3].ToNumber() : float.MaxValue;
        if (max > 0 && !outline.IsEmpty && Numbers(args,2,1) is { } n)
        {
            var m = Matrix3x2.CreateScale(width > max ? max / width : 1, 1) * Matrix3x2.CreateTranslation(n[0],n[1]);
            canvas.PaintPath(CanvasPath.Map(outline,m), stroke.Value);
        }
        return JsValue.Undefined;
    }
}
