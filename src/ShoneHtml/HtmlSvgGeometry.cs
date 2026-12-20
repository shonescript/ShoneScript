using System.Globalization;
using System.Numerics;
using AngleSharp.Dom;
using AwAUI.Graphics;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private readonly JsObject _svgElement = new(), _svgRoot = new(), _svgShape = new(), _svgImage = new();
    private const string SvgNamespace = "http://www.w3.org/2000/svg";

    private JsObject SvgPrototype(string tag) => tag switch
    {
        "svg" => _svgRoot,
        "image" => _svgImage,
        "path" or "line" or "rect" or "circle" or "ellipse" or "polyline" or "polygon" => _svgShape,
        _ => _svgElement
    };

    private void BindSvgGeometry()
    {
        _svgElement.Prototype = _elementPrototype;
        _svgRoot.Prototype = _svgShape.Prototype = _svgImage.Prototype = _svgElement;
        Constructor("SVGElement", 0, _ => throw TypeError("Illegal constructor"), _svgElement);
        Constructor("SVGSVGElement", 0, _ => throw TypeError("Illegal constructor"), _svgRoot);
        Constructor("SVGGeometryElement", 0, _ => throw TypeError("Illegal constructor"), _svgShape);
        Constructor("SVGImageElement", 0, _ => throw TypeError("Illegal constructor"), _svgImage);
        Method(_svgShape, "getTotalLength", 0, (e, _) => JsValue.From(SvgMetrics(Element(e)).Length));
        Method(_svgElement, "getBBox", 0, (e, _) =>
        {
            var (_, rect) = SvgMetrics(Element(e));
            var box = NewObject();
            box.Set("x", JsValue.From(rect.X));
            box.Set("y", JsValue.From(rect.Y));
            box.Set("width", JsValue.From(rect.Width));
            box.Set("height", JsValue.From(rect.Height));
            return JsValue.From(box);
        });
    }

    // System.Numerics uses row vectors: prepend each SVG operation to the accumulated transform.
    private static Matrix3x2 ChildTransform(IElement child)
    {
        var text = child.GetAttribute("transform").AsSpan().Trim();
        if (text.IsEmpty) return Matrix3x2.Identity;
        Interpreter.ChargeNativeWork(text.Length);
        var matrix = Matrix3x2.Identity;
        Span<float> args = stackalloc float[6];
        while (!text.IsEmpty)
        {
            var open = text.IndexOf('(');
            var close = text.IndexOf(')');
            if (open <= 0 || close <= open) return Matrix3x2.Identity;
            var name = text[..open].TrimEnd();
            var numbers = text[(open + 1)..close];
            var count = 0;
            foreach (var range in numbers.SplitAny(", \t\r\n"))
            {
                var token = numbers[range];
                if (token.IsEmpty) continue;
                if (count == args.Length || !float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
                    !float.IsFinite(value)) return Matrix3x2.Identity;
                args[count++] = value;
            }
            const float radians = MathF.PI / 180;
            Matrix3x2 op;
            switch (name)
            {
                case "matrix" when count == 6: op = new(args[0], args[1], args[2], args[3], args[4], args[5]); break;
                case "translate" when count is 1 or 2: op = Matrix3x2.CreateTranslation(args[0], count == 2 ? args[1] : 0); break;
                case "scale" when count is 1 or 2: op = Matrix3x2.CreateScale(args[0], count == 2 ? args[1] : args[0]); break;
                case "rotate" when count is 1 or 3:
                    op = Matrix3x2.CreateRotation(args[0] * radians, count == 3 ? new Vector2(args[1], args[2]) : Vector2.Zero);
                    break;
                case "skewX" when count == 1: op = Matrix3x2.CreateSkew(args[0] * radians, 0); break;
                case "skewY" when count == 1: op = Matrix3x2.CreateSkew(0, args[0] * radians); break;
                default: return Matrix3x2.Identity;
            }
            matrix = op * matrix;
            text = text[(close + 1)..].TrimStart(", \t\r\n");
        }
        return matrix;
    }

    // Geometry is in local SVG user units, independent of CSS layout or attachment.
    private (double Length, HtmlDomRect Box) SvgMetrics(IElement element)
    {
        if (element.NamespaceUri != SvgNamespace) throw TypeError("Expected an SVG element");
        var min = new Vector2(float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity);
        var length = 0d;
        var remaining = 131072;
        var transform = Matrix3x2.Identity;
        void Include(Vector2 point) => IncludeTransformed(Vector2.Transform(point, transform));
        void IncludeTransformed(Vector2 point)
        {
            if (--remaining < 0) throw BudgetError("SVG geometry limit exceeded");
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y)) return;
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }
        void MeasurePath(string data)
        {
            var path = new CanvasPath();
            CanvasSvgPath.Parse(path, data);
            var vector = path.Snapshot();
            var index = 0;
            var start = Vector2.Zero;
            var current = start;
            Vector2 Next()
            {
                var point = vector.Points[index++];
                return new(point.X, point.Y);
            }
            void Line(Vector2 to)
            {
                Include(current);
                Include(to);
                length += Vector2.Distance(current, to);
                current = to;
            }
            foreach (var verb in vector.Verbs)
            {
                switch (verb)
                {
                    case PathVerb.Move: current = start = Next(); break;
                    case PathVerb.Line: Line(Next()); break;
                    case PathVerb.Close: Line(start); break;
                    case PathVerb.Quad:
                    case PathVerb.Cubic:
                        var from = current;
                        var a = Next();
                        var b = Next();
                        var c = verb == PathVerb.Cubic ? Next() : b;
                        for (var i = 1; i <= 32; i++)
                        {
                            var t = i / 32f;
                            var u = 1 - t;
                            Line(verb == PathVerb.Quad ? u*u*from + 2*u*t*a + t*t*b :
                                u*u*u*from + 3*u*u*t*a + 3*u*t*t*b + t*t*t*c);
                        }
                        break;
                }
            }
        }
        var pending = new Stack<(IElement Node, Matrix3x2 Transform)>();
        pending.Push((element, Matrix3x2.Identity));
        while (pending.TryPop(out var item))
        {
            var node = item.Node;
            transform = item.Transform;
            if (--remaining < 0) throw BudgetError("SVG geometry limit exceeded");
            if (node.NamespaceUri != SvgNamespace) continue;
            float N(string name)
            {
                var text = node.GetAttribute(name)?.Trim();
                if (text?.EndsWith("px", StringComparison.OrdinalIgnoreCase) == true) text = text[..^2];
                return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : 0;
            }
            switch (node.LocalName)
            {
                case "svg": case "g": case "a":
                    foreach (var child in node.Children)
                    {
                        if (pending.Count >= remaining) throw BudgetError("SVG geometry limit exceeded");
                        pending.Push((child, ChildTransform(child) * transform));
                    }
                    break;
                case "path": MeasurePath(node.GetAttribute("d") ?? ""); break;
                case "polyline": case "polygon":
                    if (node.GetAttribute("points") is { Length: > 0 } points)
                        MeasurePath("M" + points + (node.LocalName == "polygon" ? "Z" : ""));
                    break;
                case "line":
                    var first = new Vector2(N("x1"), N("y1"));
                    var last = new Vector2(N("x2"), N("y2"));
                    Include(first); Include(last);
                    length += Vector2.Distance(first, last);
                    break;
                case "rect": case "image":
                    var corner = new Vector2(N("x"), N("y"));
                    var w = N("width"); var h = N("height");
                    if (w <= 0 || h <= 0) break;
                    Include(corner); Include(corner + new Vector2(w, h));
                    Include(corner + new Vector2(w, 0)); Include(corner + new Vector2(0, h));
                    length += 2d * (w + h);
                    break;
                case "circle": case "ellipse":
                    var center = new Vector2(N("cx"), N("cy"));
                    var radii = node.LocalName == "circle" ? new Vector2(N("r")) : new Vector2(N("rx"), N("ry"));
                    if (radii.X <= 0 || radii.Y <= 0) break;
                    var origin = Vector2.Transform(center, transform);
                    var extents = new Vector2(float.Hypot(radii.X * transform.M11, radii.Y * transform.M21),
                        float.Hypot(radii.X * transform.M12, radii.Y * transform.M22));
                    IncludeTransformed(origin - extents); IncludeTransformed(origin + extents);
                    // Ramanujan's approximation reduces to the exact circumference for a circle.
                    double x = radii.X, y = radii.Y;
                    length += Math.PI * (3 * (x + y) - Math.Sqrt((3*x + y) * (x + 3*y)));
                    break;
            }
        }
        Interpreter.ChargeNativeWork(131072 - remaining);
        return (length, float.IsFinite(min.X) ? new HtmlDomRect(min.X, min.Y, max.X - min.X, max.Y - min.Y) : default);
    }
}
