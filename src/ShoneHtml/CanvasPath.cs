using System.Numerics;
using AwAUI.Graphics;
using ShoneJs.Runtime;
using Point = AwAUI.Point;

namespace ShoneHtml;

// The current path captures the CTM at command time. Standalone Path2D objects use identity.
internal sealed class CanvasPath : JsObject
{
    private readonly PathBuilder _builder = new();
    private Vector2? _current;
    private Vector2 _start;
    private int _count;
    internal VectorPath Snapshot()
    {
        Interpreter.ChargeNativeWork(_count);
        return _builder.ToPath();
    }

    internal void Begin()
    {
        _builder.Clear();
        _current = null;
        _count = 0;
    }

    private void Check()
    {
        if (++_count > 16384) throw new JsException(JsValue.From(new JsError("RangeError", "Canvas path limit exceeded")));
    }

    private static Point P(Vector2 v) => new(v.X, v.Y);
    private void Move(Vector2 v)
    {
        Check();
        _builder.MoveTo(P(v));
        _current = _start = v;
    }
    private void Line(Vector2 v)
    {
        if (_current is null) { Move(v); return; }
        Check();
        _builder.LineTo(P(v));
        _current = v;
    }
    private void Quad(Vector2 c, Vector2 v)
    {
        if (_current is null) Move(c);
        Check();
        _builder.QuadTo(P(c), P(v));
        _current = v;
    }
    private void Cubic(Vector2 c1, Vector2 c2, Vector2 v)
    {
        if (_current is null) Move(c1);
        Check();
        _builder.CubicTo(P(c1), P(c2), P(v));
        _current = v;
    }
    private void Close()
    {
        if (_current is null) return;
        Check();
        _builder.Close();
        _current = _start;
    }

    internal void Append(VectorPath path, Matrix3x2 transform)
    {
        var index = 0;
        Vector2 Next()
        {
            var p = path.Points[index++];
            return Vector2.Transform(new Vector2(p.X, p.Y), transform);
        }
        foreach (var verb in path.Verbs)
            switch (verb)
            {
                case PathVerb.Move: Move(Next()); break;
                case PathVerb.Line: Line(Next()); break;
                case PathVerb.Quad: Quad(Next(), Next()); break;
                case PathVerb.Cubic: Cubic(Next(), Next(), Next()); break;
                case PathVerb.Close: Close(); break;
            }
    }

    internal static VectorPath Map(VectorPath path, Matrix3x2 transform)
    {
        if (transform.IsIdentity) return path;
        var copy = new CanvasPath();
        copy.Append(path, transform);
        return copy.Snapshot().WithFillRule(path.FillRule);
    }

    internal void Command(string name, float[] a, Matrix3x2 m, bool reverse, Vector2[]? radii)
    {
        Vector2 At(int i) => Vector2.Transform(new Vector2(a[i], a[i + 1]), m);
        switch (name)
        {
            case "closePath": Close(); break;
            case "moveTo": Move(At(0)); break;
            case "lineTo": Line(At(0)); break;
            case "quadraticCurveTo": Quad(At(0), At(2)); break;
            case "bezierCurveTo": Cubic(At(0), At(2), At(4)); break;
            case "rect": case "roundRect": Rectangle(a[0], a[1], a[2], a[3], m, radii); break;
            case "arc": Ellipse(m, a[0], a[1], a[2], a[2], 0, a[3], a[4], reverse); break;
            case "ellipse": Ellipse(m, a[0], a[1], a[2], a[3], a[4], a[5], a[6], reverse); break;
            case "arcTo": ArcTo(m, new(a[0], a[1]), new(a[2], a[3]), a[4]); break;
        }
    }

    private static void Radius(float r)
    {
        if (r < 0) throw new JsException(JsValue.From(new JsError("IndexSizeError", "Negative canvas radius")));
    }

    private void ArcTo(Matrix3x2 m, Vector2 p, Vector2 end, float r)
    {
        Radius(r);
        var corner = Vector2.Transform(p, m);
        if (_current is not { } current || !Matrix3x2.Invert(m, out var inv)) { Line(corner); return; }
        var u = Vector2.Normalize(Vector2.Transform(current, inv) - p);
        var v = Vector2.Normalize(end - p);
        var cross = u.X * v.Y - u.Y * v.X;
        if (!float.IsFinite(cross) || Math.Abs(cross) < 1e-6f || r == 0) { Line(corner); return; }
        var d = r * (1 + Vector2.Dot(u, v)) / Math.Abs(cross);
        var first = p + u * d;
        var center = first + new Vector2(-u.Y, u.X) * MathF.CopySign(r, cross);
        var from = first - center;
        var to = p + v * d - center;
        Ellipse(m, center.X, center.Y, r, r, 0, MathF.Atan2(from.Y, from.X), MathF.Atan2(to.Y, to.X), cross > 0);
    }

    private void Ellipse(Matrix3x2 m, float x, float y, float rx, float ry, float rotation, float start, float end, bool reverse)
    {
        Radius(rx); Radius(ry);
        var sweep = end - start;
        if (reverse ? sweep <= -MathF.Tau : sweep >= MathF.Tau) sweep = reverse ? -MathF.Tau : MathF.Tau;
        else
        {
            sweep %= MathF.Tau;
            if (reverse && sweep > 0) sweep -= MathF.Tau;
            if (!reverse && sweep < 0) sweep += MathF.Tau;
        }
        var transform = Matrix3x2.CreateScale(rx, ry) * Matrix3x2.CreateRotation(rotation) * Matrix3x2.CreateTranslation(x, y) * m;
        var count = Math.Max(1, (int)MathF.Ceiling(Math.Abs(sweep) / (MathF.PI / 2)));
        var step = sweep / count;
        var k = 4f / 3 * MathF.Tan(step / 4);
        Vector2 Pos(float t, float tangent) => Vector2.Transform(new Vector2(MathF.Cos(t) - tangent * MathF.Sin(t), MathF.Sin(t) + tangent * MathF.Cos(t)), transform);
        Line(Pos(start, 0));
        for (var i = 0; i < count && step != 0; i++)
        {
            var t = start + step * i;
            Cubic(Pos(t, k), Pos(t + step, -k), Pos(t + step, 0));
        }
    }

    private void Rectangle(float x, float y, float w, float h, Matrix3x2 m, Vector2[]? radii)
    {
        m = Matrix3x2.CreateScale(Math.Sign(w), Math.Sign(h)) * Matrix3x2.CreateTranslation(x, y) * m;
        w = Math.Abs(w); h = Math.Abs(h);
        Vector2 At(float px, float py) => Vector2.Transform(new Vector2(px, py), m);
        if (radii is null)
        {
            Move(At(0, 0)); Line(At(w, 0)); Line(At(w, h)); Line(At(0, h)); Close();
            return;
        }
        var (a, b, c, d) = (radii[0], radii[1], radii[2], radii[3]);
        var scale = Math.Min(1, Math.Min(w / Math.Max(1e-10f, Math.Max(a.X + b.X, c.X + d.X)),
            h / Math.Max(1e-10f, Math.Max(a.Y + d.Y, b.Y + c.Y))));
        a *= scale; b *= scale; c *= scale; d *= scale;
        Move(At(a.X, 0));
        const float q = MathF.PI / 2;
        Ellipse(m, w - b.X, b.Y, b.X, b.Y, 0, -q, 0, false);
        Ellipse(m, w - c.X, h - c.Y, c.X, c.Y, 0, 0, q, false);
        Ellipse(m, d.X, h - d.Y, d.X, d.Y, 0, q, 2 * q, false);
        Ellipse(m, a.X, a.Y, a.X, a.Y, 0, 2 * q, 3 * q, false);
        Close();
        Move(At(0, 0));
    }
}
