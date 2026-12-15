using System.Globalization;
using System.Numerics;
using AwAUI.Graphics;
using ShoneJs.Runtime;
using State = ShoneHtml.HtmlCanvas.DrawState;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private static HtmlCanvas Surface(JsValue receiver) => Context2D(receiver).Canvas;
    private static float[]? Numbers(JsValue[] args, int count, int start = 0)
    {
        var values = new float[count];
        for (int i = 0; i < count; i++)
        {
            var value = (float)Arg(args, start + i).ToNumber();
            if (!float.IsFinite(value)) return null;
            values[i] = value;
        }
        return values;
    }

    private void BindCanvasDrawing()
    {
        var ctx = _canvasContextPrototype;
        void Number(string name, Func<State, float> get, Func<State, float, State> set, float min = float.MinValue)
            => Accessor(ctx, name, e => JsValue.From((double)get(Surface(e).State)), (e, v) =>
            {
                var c = Surface(e);
                var n = (float)v.ToNumber();
                if (float.IsFinite(n) && n >= min) c.State = set(c.State, n);
            });
        void Text(string name, Func<State, string> get, Func<State, string, State> set, params string[] choices)
            => Accessor(ctx, name, e => JsValue.From(get(Surface(e).State)), (e, v) =>
            {
                var c = Surface(e);
                var s = v.ToJsString();
                if (s.Length <= 512 && (choices.Length == 0 || choices.Contains(s))) c.State = set(c.State, s);
            });
        Number("lineWidth", s => s.LineWidth, (s,n) => s with { LineWidth = n }, float.Epsilon);
        Number("miterLimit", s => s.Miter, (s,n) => s with { Miter = n }, float.Epsilon);
        Number("lineDashOffset", s => s.DashOffset, (s,n) => s with { DashOffset = n });
        Number("shadowOffsetX", s => s.ShadowX, (s,n) => s with { ShadowX = n });
        Number("shadowOffsetY", s => s.ShadowY, (s,n) => s with { ShadowY = n });
        Number("shadowBlur", s => s.Blur, (s,n) => s with { Blur = Math.Min(256,n) }, 0);
        Text("lineCap", s => s.Cap, (s,v) => s with { Cap = v }, "butt", "square", "round");
        Text("lineJoin", s => s.Join, (s,v) => s with { Join = v }, "bevel", "miter", "round");
        Text("globalCompositeOperation", s => s.Composite, (s,v) => HtmlCanvas.ValidMode(v) ? s with { Composite = v } : s);
        Text("shadowColor", s => HtmlCanvas.CssColor(s.Shadow), (s,v) => HtmlStyles.TryColor(v.AsSpan().Trim(), out var color) ? s with { Shadow = color } : s);
        Text("filter", s => s.FilterText, CanvasFilter);
        Text("imageSmoothingQuality", s => s.Quality, (s,v) => s with { Quality = v }, "low", "medium", "high");
        Accessor(ctx, "imageSmoothingEnabled", e => JsValue.From(Surface(e).State.Smooth), (e,v) =>
        {
            var c = Surface(e); c.State = c.State with { Smooth = v.ToBoolean() };
        });
        Text("textAlign", s => s.Align, (s,v) => s with { Align = v }, "start", "end", "left", "right", "center");
        Text("textBaseline", s => s.Baseline, (s,v) => s with { Baseline = v }, "top", "hanging", "middle", "alphabetic", "ideographic", "bottom");
        Text("direction", s => s.Direction, (s,v) => s with { Direction = v }, "ltr", "rtl", "inherit");
        Text("font", s => s.Font, (s,v) => CanvasFont.TryParse(v, out _) ? s with { Font = v } : s);
        Text("fontKerning", s => s.Kerning, (s,v) => s with { Kerning = v }, "auto", "normal", "none");
        Text("letterSpacing", s => s.LetterSpacing, (s,v) => Px(v, out _) ? s with { LetterSpacing = v } : s);
        Text("wordSpacing", s => s.WordSpacing, (s,v) => Px(v, out _) ? s with { WordSpacing = v } : s);
        foreach (var stroke in new[] { false, true })
        {
            Accessor(ctx, stroke ? "strokeStyle" : "fillStyle", e =>
            {
                var state = Surface(e).State;
                var style = stroke ? state.StrokeStyle : state.Fill;
                return style is Color color ? JsValue.From(HtmlCanvas.CssColor(color)) : JsValue.From((JsObject)style);
            }, (e,v) =>
            {
                var c = Surface(e);
                object style;
                if (v.Data is CanvasGradient or CanvasPattern) style = v.Data;
                else if (v.ToJsString() is { Length: <= 128 } text && HtmlStyles.TryColor(text.AsSpan().Trim(), out var color)) style = color;
                else return;
                c.State = stroke ? c.State with { StrokeStyle = style } : c.State with { Fill = style };
            });
            Method(ctx, stroke ? "strokeText" : "fillText", 3, (e,a) => CanvasText(Surface(e), a, stroke));
        }
        Method(ctx, "measureText", 1, (e,a) => CanvasText(Surface(e), a, null));
        Method(ctx, "isContextLost", 0, (e,_) => { Context2D(e); return JsValue.From(false); });
        Method(ctx, "strokeRect", 4, (e,a) =>
        {
            var c = Surface(e);
            if (Numbers(a, 4) is { } n) c.PaintRectangle(n[0], n[1], n[2], n[3], false, true);
            return JsValue.Undefined;
        });
        Method(ctx, "getLineDash", 0, (e,_) =>
        {
            var result = NewArray();
            foreach (var n in Surface(e).State.Dash) result.Add(JsValue.From((double)n));
            return JsValue.From(result);
        });
        Method(ctx, "setLineDash", 1, (e,a) =>
        {
            var c = Surface(e);
            if (Arg(a,0).Data is not JsArray list) throw TypeError("Expected dash array");
            if (list.Length > 1024) throw new JsException(Error("RangeError", "Too many dash segments"));
            var dash = new float[list.Length];
            for (int i = 0; i < dash.Length; i++)
            {
                dash[i] = (float)list.Get(i.ToString(CultureInfo.InvariantCulture)).ToNumber();
                if (!float.IsFinite(dash[i]) || dash[i] < 0) return JsValue.Undefined;
            }
            c.State = c.State with { Dash = dash.Length % 2 == 0 ? dash : [..dash, ..dash] };
            return JsValue.Undefined;
        });
        BindCanvasPaths(ctx);
        BindCanvasTransforms(ctx);
        var gradient = NewObject();
        Constructor("CanvasGradient", 0, _ => throw TypeError("Illegal constructor"), gradient);
        Method(gradient, "addColorStop", 2, (e,a) =>
        {
            if (e.Data is not CanvasGradient g) throw TypeError("Expected CanvasGradient");
            var t = Arg(a,0).ToNumber();
            if (t is not (>= 0 and <= 1)) throw new JsException(Error("IndexSizeError", "Offset outside [0,1]"));
            if (!HtmlStyles.TryColor(Arg(a,1).ToJsString().AsSpan().Trim(), out var color)) throw new JsException(Error("SyntaxError", "Invalid gradient color"));
            if (g.Stops.Count >= 1024) throw new JsException(Error("RangeError", "Too many gradient stops"));
            var i = g.Stops.FindIndex(s => s.Offset > (float)t);
            g.Stops.Insert(i < 0 ? g.Stops.Count : i, new((float)t, HtmlCanvas.ToUi(color)));
            return JsValue.Undefined;
        });
        foreach (var (name, count) in new[] { ("createLinearGradient",4), ("createRadialGradient",6), ("createConicGradient",3) })
            Method(ctx, name, count, (e,a) =>
            {
                Context2D(e);
                var n = Numbers(a,count) ?? throw TypeError("Nonfinite gradient coordinates");
                if (count == 6 && (n[2] < 0 || n[5] < 0)) throw new JsException(Error("IndexSizeError", "Negative gradient radius"));
                return JsValue.From(new CanvasGradient(n) { Prototype = gradient });
            });
    }

    private static bool Px(string text, out float value)
    {
        value = 0;
        return text.EndsWith("px", StringComparison.OrdinalIgnoreCase) && float.TryParse(text.AsSpan(0, text.Length - 2), NumberStyles.Float,
            CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
    }

    private static State CanvasFilter(State s, string text)
    {
        if (text == "none") return s with { Filters = [], FilterText = text };
        var ops = new List<FilterOperation>();
        foreach (var part in text.Split(')', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int i = part.IndexOf('(');
            if (i < 1 || ops.Count >= 8) return s;
            var name = part[..i];
            var arg = part[(i + 1)..].Trim();
            var value = name == "blur" ? arg.Replace("px", "") : name == "hue-rotate" ? arg.Replace("deg", "") : arg.TrimEnd('%');
            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || !float.IsFinite(n)) return s;
            if (arg.EndsWith('%')) n /= 100;
            FilterOperation? op = name switch
            {
                "blur" => FilterOperation.Blur(Math.Clamp(n, 0, 128)), "brightness" => FilterOperation.Brightness(n),
                "contrast" => FilterOperation.Contrast(n), "grayscale" => FilterOperation.Grayscale(n), "invert" => FilterOperation.Invert(n),
                "opacity" => FilterOperation.Opacity(n), "sepia" => FilterOperation.Sepia(n), "saturate" => FilterOperation.Saturate(n),
                "hue-rotate" => FilterOperation.HueRotate(n), _ => null
            };
            if (op == null) return s;
            ops.Add(op);
        }
        return ops.Count == 0 || !text.TrimEnd().EndsWith(')') ? s : s with { Filters = [..ops], FilterText = text };
    }

    private static Matrix3x2 ReadMatrix(JsValue arg)
    {
        if (arg.Data is not JsObject obj) return Matrix3x2.Identity;
        float Get(string key, string alias, float fallback = 0)
        {
            var v = obj.Get(key);
            if (v.Type == JsType.Undefined) v = obj.Get(alias);
            return v.Type == JsType.Undefined ? fallback : (float)v.ToNumber();
        }
        return new(Get("a","m11",1), Get("b","m12"), Get("c","m21"), Get("d","m22",1), Get("e","m41"), Get("f","m42"));
    }

    private void BindCanvasTransforms(JsObject ctx)
    {
        var proto = NewObject();
        JsValue MatrixObject(Matrix3x2 m)
        {
            var result = NewObject(); result.Prototype = proto;
            var values = new[] { m.M11,m.M12,m.M21,m.M22,m.M31,m.M32 };
            for (int i = 0; i < 6; i++) result.Set("abcdef"[i].ToString(), JsValue.From((double)values[i]));
            result.Set("is2D", JsValue.From(true));
            result.Set("isIdentity", JsValue.From(m.IsIdentity));
            return JsValue.From(result);
        }
        Constructor("DOMMatrix", 0, a =>
        {
            if (Arg(a,0).Data is not JsArray list) return MatrixObject(ReadMatrix(Arg(a,0)));
            float At(int i) => (float)list.Get(i.ToString(CultureInfo.InvariantCulture)).ToNumber();
            return MatrixObject(new(At(0), At(1), At(2), At(3), At(4), At(5)));
        }, proto);
        Method(ctx, "getTransform", 0, (e,_) => MatrixObject(Surface(e).State.Transform));
        foreach (var (name, count) in new[] { ("resetTransform",0), ("setTransform",6), ("transform",6), ("translate",2), ("scale",2), ("rotate",1) })
            Method(ctx, name, count, (e,a) =>
            {
                var c = Surface(e);
                Matrix3x2 m;
                if (name == "setTransform" && a.Length < 2) m = ReadMatrix(Arg(a,0));
                else if (Numbers(a,count) is { } n) m = name switch
                {
                    "resetTransform" => Matrix3x2.Identity, "scale" => Matrix3x2.CreateScale(n[0],n[1]),
                    "translate" => Matrix3x2.CreateTranslation(n[0],n[1]), "rotate" => Matrix3x2.CreateRotation(n[0]),
                    _ => new(n[0],n[1],n[2],n[3],n[4],n[5])
                };
                else return JsValue.Undefined;
                if (name is not ("setTransform" or "resetTransform")) m *= c.State.Transform;
                if (float.IsFinite(m.M11 + m.M12 + m.M21 + m.M22 + m.M31 + m.M32)) c.State = c.State with { Transform = m };
                return JsValue.Undefined;
            });
    }

    private void BindCanvasPaths(JsObject ctx)
    {
        var proto = NewObject();
        Constructor("Path2D", 0, a =>
        {
            var path = new CanvasPath { Prototype = proto };
            if (Arg(a,0).Data is CanvasPath other) path.Append(other.Snapshot(), Matrix3x2.Identity);
            else if (Arg(a,0).Data is string svg) CanvasSvgPath.Parse(path, svg);
            return JsValue.From(path);
        }, proto);
        Method(proto, "addPath", 1, (e,a) =>
        {
            if (e.Data is not CanvasPath path || Arg(a,0).Data is not CanvasPath other) throw TypeError("Expected Path2D");
            path.Append(other.Snapshot(), ReadMatrix(Arg(a,1)));
            return JsValue.Undefined;
        });
        Method(ctx, "beginPath", 0, (e,_) => { Surface(e).Path.Begin(); return JsValue.Undefined; });
        foreach (var target in new[] { ctx, proto })
        foreach (var (name, count) in new[] { ("closePath",0), ("moveTo",2), ("lineTo",2), ("rect",4), ("roundRect",4), ("arc",5),
                     ("arcTo",5), ("ellipse",7), ("quadraticCurveTo",4), ("bezierCurveTo",6) })
            Method(target, name, count, (e,a) =>
            {
                var c = target == ctx ? Surface(e) : null;
                var path = c?.Path ?? e.Data as CanvasPath ?? throw TypeError("Expected Path2D");
                if (Numbers(a,count) is { } n)
                    path.Command(name, n, c?.State.Transform ?? Matrix3x2.Identity, Arg(a,count).ToBoolean(), name == "roundRect" ? Radii(Arg(a,4)) : null);
                return JsValue.Undefined;
            });
        foreach (var name in new[] { "fill", "stroke", "clip", "isPointInPath", "isPointInStroke" })
        {
            bool hit = name.StartsWith("isPoint", StringComparison.Ordinal), stroke = name is "stroke" or "isPointInStroke";
            Method(ctx, name, hit ? 2 : 0, (e,a) =>
            {
                var c = Surface(e);
                var explicitPath = Arg(a,0).Data as CanvasPath;
                int i = explicitPath == null ? 0 : 1;
                var rule = !stroke && Arg(a,i + (hit ? 2 : 0)).Data is "evenodd" ? FillRule.EvenOdd : FillRule.NonZero;
                var path = c.LocalPath(explicitPath, rule);
                if (hit) return JsValue.From(path != null && Numbers(a,2,i) is { } n && c.Hit(path,n[0],n[1],stroke));
                if (name == "clip")
                {
                    if (c.State.Clip.Length >= 64) throw new JsException(Error("RangeError", "Clip depth exceeded"));
                    var clip = path == null ? new PathBuilder().ToPath() : CanvasPath.Map(path,c.State.Transform);
                    c.State = c.State with { Clip = [..c.State.Clip, clip] };
                }
                else if (path != null) c.PaintPath(path,stroke);
                return JsValue.Undefined;
            });
        }
    }

    private static Vector2[]? Radii(JsValue arg)
    {
        if (arg.Type == JsType.Undefined) return null;
        var list = arg.Data as JsArray;
        int count = (int)(list?.Length ?? 1);
        if (count is < 1 or > 4) throw new JsException(Error("RangeError", "Expected 1-4 radii"));
        var r = new Vector2[4];
        for (int i = 0; i < count; i++)
        {
            var v = list == null ? arg : list.Get(i.ToString(CultureInfo.InvariantCulture));
            r[i] = v.Data is JsObject p ? new((float)p.Get("x").ToNumber(), (float)p.Get("y").ToNumber()) : new((float)v.ToNumber());
            if (!(r[i].X >= 0 && r[i].Y >= 0)) throw new JsException(Error("RangeError", "Invalid radius"));
        }
        if (count == 1) r[1] = r[0];
        if (count < 3) r[2] = r[0];
        if (count < 4) r[3] = r[1];
        return r;
    }
}
