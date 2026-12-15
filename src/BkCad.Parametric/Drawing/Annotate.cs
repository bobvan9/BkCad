// Ported from reference/everything/src/parametric/src/drawing/annotate.ts (AGPL-3.0-only).
// Drawing annotations: dimensions measured from the model edges a view shows (which follow
// the model as it changes), centre marks and centrelines, notes, hole callouts, and the
// marks a section or detail view leaves on its parent. Everything is drawn as display-list
// items in sheet millimetres.

using System.Globalization;
using System.Text.RegularExpressions;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Drawing;

/// <summary>What a reference points at, in view coordinates.</summary>
public sealed class Geo
{
    public string Kind { get; set; } = ""; // point | line | circle
    public Vec2 P { get; set; }
    public Vec2 A { get; set; }
    public Vec2 B { get; set; }
    public Vec2 C { get; set; }
    public double R { get; set; }
    public bool Full { get; set; }
    public Vec2 M { get; set; }
}

/// <summary>The measured geometry of a dimension, in view coordinates.</summary>
public sealed class Measured
{
    public string Kind { get; set; } = ""; // linear | radial | angle
    public Vec2 P1 { get; set; }
    public Vec2 P2 { get; set; }
    public Vec2 U { get; set; }
    public double Value { get; set; }
    public Vec2 C { get; set; }
    public double R { get; set; }
    public bool Diameter { get; set; }
    public Vec2 V { get; set; }
    public Vec2 D1 { get; set; }
    public Vec2 D2 { get; set; }
    public List<Vec2> E1 { get; set; } = new();
    public List<Vec2> E2 { get; set; } = new();
}

public sealed class Placement
{
    /// <summary>View coordinates to sheet.</summary>
    public Func<Vec2, Vec2> T { get; set; } = p => p;
    public double S { get; set; } = 1;
}

public sealed class AnnoFormat
{
    public Func<double, int?, string> Length { get; set; } = (v, _) => v.ToString(CultureInfo.InvariantCulture);
    public Func<double, int?, string> Angle { get; set; } = (v, _) => v.ToString(CultureInfo.InvariantCulture);
}

public sealed class HoleSpec
{
    public string Kind { get; set; } = "simple"; // simple | counterbore | countersink
    public double Diameter { get; set; }
    /// <summary>Absent: through all.</summary>
    public double? Depth { get; set; }
    public double? CbDiameter { get; set; }
    public double? CbDepth { get; set; }
    public double? CsDiameter { get; set; }
    public double? CsAngle { get; set; }
    /// <summary>Holes made by the same feature with this size.</summary>
    public int Count { get; set; } = 1;
}

public sealed class HoleInstance
{
    public string Feature { get; set; } = "";
    public string Key { get; set; } = "";
}

public static class Annotate
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public const string DANGER = "#d32f2f";
    private const double THIN = 0.18;
    private const double ARROW = 2.4, AW = 0.8;
    public const double DIM_TEXT_SIZE = 3;
    public const double NOTE_SIZE = 3.5;
    public static readonly double[] CHAIN = { 6, 1.2, 1, 1.2 };

    private static Vec2 Add(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    private static Vec2 Sub(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    private static double Dot(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;
    private static double Len(Vec2 a) => Math.Sqrt(a.X * a.X + a.Y * a.Y);
    private static Vec2 Unit(Vec2 a)
    {
        var l = Len(a);
        if (l == 0) l = 1;
        return new Vec2(a.X / l, a.Y / l);
    }
    private static Vec2 Perp(Vec2 a) => new(-a.Y, a.X);
    private static Vec2 Scale(Vec2 a, double k) => new(a.X * k, a.Y * k);

    public static Geo? ResolveRef(List<Prim> prims, DrawingRef @ref)
    {
        foreach (var p in prims)
        {
            if (p.Edge != @ref.Edge) continue;
            if (@ref.At == "start") return new Geo { Kind = "point", P = p.A };
            if (@ref.At == "end") return new Geo { Kind = "point", P = p.B };
            if (@ref.At == "center")
            {
                if (p.Kind == "arc") return new Geo { Kind = "point", P = p.C };
                continue;
            }
            if (p.Kind == "line") return new Geo { Kind = "line", A = p.A, B = p.B };
            if (p.Kind == "arc") return new Geo { Kind = "circle", C = p.C, R = p.R, Full = p.Full, A = p.A, B = p.B, M = p.M };
        }
        return null;
    }

    private static Vec2 PointOf(Geo g) =>
        g.Kind == "point" ? g.P : g.Kind == "circle" ? g.C : new Vec2((g.A.X + g.B.X) / 2, (g.A.Y + g.B.Y) / 2);

    /// <summary>Where the line through p in direction u meets the line through a, b (null when parallel).</summary>
    private static Vec2? Meet(Vec2 p, Vec2 u, Vec2 a, Vec2 b)
    {
        var d = Sub(b, a);
        var den = u.X * d.Y - u.Y * d.X;
        if (Math.Abs(den) < 1e-12) return null;
        var t = ((a.X - p.X) * d.Y - (a.Y - p.Y) * d.X) / den;
        return new Vec2(p.X + u.X * t, p.Y + u.Y * t);
    }

    private static Vec2 Foot(Vec2 p, Vec2 a, Vec2 b)
    {
        var d = Unit(Sub(b, a));
        var t = Dot(Sub(p, a), d);
        return new Vec2(a.X + d.X * t, a.Y + d.Y * t);
    }

    /// <summary>
    /// The kind of dimension a selection gives, placed at `at`: a circle its diameter (an arc its
    /// radius), two lines that meet their angle, else a distance, horizontal or vertical when the
    /// value is placed beyond the ends of what it measures (or that is what the geometry is), else
    /// aligned with it.
    /// </summary>
    public static string GuessKind(List<Geo> gs, Vec2 at)
    {
        if (gs.Count == 1 && gs[0].Kind == "circle")
            return gs[0].Full || ArcOverHalfGeo(gs[0]) ? "diameter" : "radius";
        if (gs.Count == 2 && gs[0].Kind == "line" && gs[1].Kind == "line")
        {
            var d1 = Unit(Sub(gs[0].B, gs[0].A));
            var d2 = Unit(Sub(gs[1].B, gs[1].A));
            if (Math.Abs(d1.X * d2.Y - d1.Y * d2.X) > 1e-6) return "angle";
            // Parallel: the distance across them.
            if (Math.Abs(d1.Y) < 1e-9) return "vertical";
            if (Math.Abs(d1.X) < 1e-9) return "horizontal";
            return "aligned";
        }
        Vec2 p1, p2;
        if (gs.Count == 1 && gs[0].Kind == "line") { p1 = gs[0].A; p2 = gs[0].B; }
        else if (gs.Count == 2 && (gs[0].Kind == "line" || gs[1].Kind == "line"))
        {
            var l = gs[0].Kind == "line" ? gs[0] : gs[1];
            var o = gs[0].Kind == "line" ? gs[1] : gs[0];
            var d = Unit(Sub(l.B, l.A));
            if (Math.Abs(d.Y) < 1e-9) return "vertical";
            if (Math.Abs(d.X) < 1e-9) return "horizontal";
            p1 = PointOf(o);
            p2 = Foot(p1, l.A, l.B);
        }
        else if (gs.Count == 2) { p1 = PointOf(gs[0]); p2 = PointOf(gs[1]); }
        else return "aligned";
        var dx = Math.Abs(p2.X - p1.X);
        var dy = Math.Abs(p2.Y - p1.Y);
        if (dy < 1e-9) return "horizontal";
        if (dx < 1e-9) return "vertical";
        var inX = at.X > Math.Min(p1.X, p2.X) && at.X < Math.Max(p1.X, p2.X);
        var inY = at.Y > Math.Min(p1.Y, p2.Y) && at.Y < Math.Max(p1.Y, p2.Y);
        if (inX && !inY) return "horizontal";
        if (inY && !inX) return "vertical";
        return "aligned";
    }

    private static bool ArcOverHalfGeo(Geo g)
    {
        var mx = (g.A.X + g.B.X) / 2;
        var my = (g.A.Y + g.B.Y) / 2;
        return (g.M.X - mx) * (g.C.X - mx) + (g.M.Y - my) * (g.C.Y - my) > 0;
    }

    /// <summary>Measures a dimension of the given kind on the geometry (view coordinates, model millimetres).</summary>
    public static Measured? Measure(string kind, List<Geo> gs)
    {
        if (kind == "radius" || kind == "diameter")
        {
            var c = gs.FirstOrDefault(g => g.Kind == "circle");
            if (c == null) return null;
            return new Measured { Kind = "radial", C = c.C, R = c.R, Diameter = kind == "diameter", Value = kind == "diameter" ? 2 * c.R : c.R };
        }
        if (kind == "angle")
        {
            if (gs.Count != 2 || gs[0].Kind != "line" || gs[1].Kind != "line") return null;
            var l1 = gs[0];
            var l2 = gs[1];
            var d1 = Unit(Sub(l1.B, l1.A));
            var d2 = Unit(Sub(l2.B, l2.A));
            var v = Meet(l1.A, d1, l2.A, l2.B);
            if (v == null) return null;
            var dot = Math.Max(-1, Math.Min(1, Math.Abs(Dot(d1, d2))));
            return new Measured
            {
                Kind = "angle", V = v.Value, D1 = d1, D2 = d2, Value = (Math.Acos(dot) * 180) / Math.PI,
                E1 = new List<Vec2> { l1.A, l1.B }, E2 = new List<Vec2> { l2.A, l2.B },
            };
        }
        var u = kind == "horizontal" ? new Vec2(1, 0) : kind == "vertical" ? new Vec2(0, 1) : (Vec2?)null;
        Vec2 p1, p2;
        if (gs.Count == 1)
        {
            var g = gs[0];
            if (g.Kind == "line") { p1 = g.A; p2 = g.B; }
            else if (g.Kind == "circle")
            {
                // A circle alone measured linearly: its width across.
                var w = u ?? new Vec2(1, 0);
                p1 = new Vec2(g.C.X - w.X * g.R, g.C.Y - w.Y * g.R);
                p2 = new Vec2(g.C.X + w.X * g.R, g.C.Y + w.Y * g.R);
            }
            else return null;
        }
        else if (gs.Count == 2)
        {
            var g1 = gs[0];
            var g2 = gs[1];
            if (g1.Kind == "line" && g2.Kind == "line")
            {
                // Parallel lines: from the middle of the first across to the second.
                p1 = PointOf(g1);
                var dir = u ?? Perp(Unit(Sub(g1.B, g1.A)));
                p2 = Meet(p1, dir, g2.A, g2.B) ?? Foot(p1, g2.A, g2.B);
            }
            else if (g1.Kind == "line" || g2.Kind == "line")
            {
                var l = g1.Kind == "line" ? g1 : g2;
                var o = g1.Kind == "line" ? g2 : g1;
                p1 = PointOf(o);
                if (u != null)
                {
                    var q = Meet(p1, u.Value, l.A, l.B);
                    p2 = q ?? Foot(p1, l.A, l.B);
                }
                else p2 = Foot(p1, l.A, l.B);
                if (g1.Kind == "line") (p1, p2) = (p2, p1);
            }
            else { p1 = PointOf(g1); p2 = PointOf(g2); }
        }
        else return null;
        var dirL = u ?? Unit(Sub(p2, p1));
        var value = Math.Abs(Dot(Sub(p2, p1), dirL));
        return new Measured { Kind = "linear", P1 = p1, P2 = p2, U = dirL, Value = value };
    }

    /// <summary>Box around text placed at x, y with the given anchor.</summary>
    public static double[] TextBox(string s, double x, double y, double size, string anchor)
    {
        var w = Pdf.TextWidth(s, size);
        var x0 = anchor == "middle" ? x - w / 2 : anchor == "end" ? x - w : x;
        return new[] { x0 - 0.5, y - size * 0.8, x0 + w + 0.5, y + size * 0.25 };
    }

    private static void Arrow(List<Item> items, Vec2 tip, Vec2 dir, string? color = null)
    {
        var d = Unit(dir);
        var n = Perp(d);
        items.Add(new Item
        {
            T = "tri",
            A = new[] { tip.X, tip.Y },
            B = new[] { tip.X - d.X * ARROW + n.X * AW, tip.Y - d.Y * ARROW + n.Y * AW },
            C = new[] { tip.X - d.X * ARROW - n.X * AW, tip.Y - d.Y * ARROW - n.Y * AW },
            Color = color,
        });
    }

    private static void Line(List<Item> items, Vec2 a, Vec2 b, string? color = null, double w = THIN, double[]? dash = null)
    {
        items.Add(new Item
        {
            T = "line", X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, W = w, Color = color,
            Dash = dash != null ? (double[])dash.Clone() : null,
        });
    }

    /// <summary>Readable text rotation (degrees, SVG sense) for text along direction u: never upside down, verticals read upward.</summary>
    private static double Readable(Vec2 u)
    {
        var a = (Math.Atan2(u.Y, u.X) * 180) / Math.PI;
        if (a >= 90 - 1e-9) a -= 180;
        if (a < -90 - 1e-9) a += 180;
        return Math.Abs(a) < 1e-9 ? 0 : a;
    }

    /// <summary>Draws a dimension. Returns the box its value takes (for picking), or null when it cannot be measured.</summary>
    public static double[] DrawDimension(List<Item> items, DrawingDimension dim, Measured? m, Placement pl, AnnoFormat fmt)
    {
        var at = pl.T(new Vec2(dim.At[0], dim.At[1]));
        var pre = dim.Prefix ?? "";
        if (m == null)
        {
            // Its geometry is gone: the dimension stays where it was, plainly marked.
            var s = $"{pre}{(dim.Kind == "diameter" ? "Ø" : dim.Kind == "radius" ? "R" : "")}? (missing)";
            items.Add(new Item { T = "text", Text = s, X = at.X, Y = at.Y, Size = DIM_TEXT_SIZE, Anchor = "middle", Color = DANGER });
            return TextBox(s, at.X, at.Y, DIM_TEXT_SIZE, "middle");
        }
        if (m.Kind == "radial")
        {
            var s = $"{pre}{(m.Diameter ? "Ø" : "R")}{fmt.Length(m.Value, dim.Decimals)}";
            var c = pl.T(m.C);
            var r = m.R * pl.S;
            var toAt = Sub(at, c);
            var d = Unit(Len(toAt) > 1e-9 ? toAt : new Vec2(1, -1));
            var rim = new Vec2(c.X + d.X * r, c.Y + d.Y * r);
            var tw = Pdf.TextWidth(s, DIM_TEXT_SIZE);
            if (Len(toAt) > r)
            {
                // Outside: a leader from the value to the circle, arrow pointing at the centre, a short shoulder under the value.
                var right = at.X >= c.X;
                var shoulder = new Vec2(at.X + (right ? -3 : 3), at.Y);
                Line(items, rim, shoulder);
                Line(items, shoulder, at);
                Arrow(items, rim, Sub(rim, shoulder));
                if (m.Diameter)
                {
                    // The other side of a diameter: arrow inward from outside too.
                    var far = new Vec2(c.X - d.X * r, c.Y - d.Y * r);
                    Line(items, far, new Vec2(far.X - d.X * 4, far.Y - d.Y * 4));
                    Arrow(items, far, d);
                }
                var x = right ? at.X + 0.8 : at.X - 0.8;
                items.Add(new Item { T = "text", Text = s, X = x, Y = at.Y - 0.8, Size = DIM_TEXT_SIZE, Anchor = right ? "start" : "end" });
                return TextBox(s, x, at.Y - 0.8, DIM_TEXT_SIZE, right ? "start" : "end");
            }
            // Inside: across the circle (diameter) or from the centre (radius), the value at the point placed.
            var from = m.Diameter ? new Vec2(c.X - d.X * r, c.Y - d.Y * r) : c;
            Line(items, from, rim);
            Arrow(items, rim, d);
            if (m.Diameter) Arrow(items, from, new Vec2(-d.X, -d.Y));
            items.Add(new Item { T = "text", Text = s, X = at.X, Y = at.Y - 0.8, Size = DIM_TEXT_SIZE, Anchor = "middle" });
            _ = tw;
            return TextBox(s, at.X, at.Y - 0.8, DIM_TEXT_SIZE, "middle");
        }
        if (m.Kind == "angle")
        {
            var s = $"{pre}{fmt.Angle(m.Value, dim.Decimals)}";
            var v = pl.T(m.V);
            var rho = Math.Max(Len(Sub(at, v)), 3);
            // The two rays bounding the angle the value was placed in.
            var ta = Math.Atan2(at.Y - v.Y, at.X - v.X);
            var cands = new List<(Vec2 A, Vec2 B)>();
            foreach (var a in new[] { m.D1, new Vec2(-m.D1.X, -m.D1.Y) })
                foreach (var b in new[] { m.D2, new Vec2(-m.D2.X, -m.D2.Y) })
                    cands.Add((a, b));
            var best = (Aa: 0.0, Sw: 0.0);
            foreach (var (a, b) in cands)
            {
                var aa = Math.Atan2(a.Y, a.X);
                var sw = Math.Atan2(b.Y, b.X) - aa;
                while (sw <= -Math.PI) sw += 2 * Math.PI;
                while (sw > Math.PI) sw -= 2 * Math.PI;
                var rel = ta - aa;
                while (rel <= -Math.PI) rel += 2 * Math.PI;
                while (rel > Math.PI) rel -= 2 * Math.PI;
                if ((sw >= 0 && rel >= 0 && rel <= sw) || (sw < 0 && rel <= 0 && rel >= sw)) { best = (aa, sw); break; }
            }
            var (a0, swv) = best;
            var n = Math.Max(8, Math.Ceiling(Math.Abs(swv) / 0.08));
            var pts = new List<Vec2>();
            for (var i = 0; i <= n; i++)
            {
                var t = a0 + (swv * i) / n;
                pts.Add(new Vec2(v.X + rho * Math.Cos(t), v.Y + rho * Math.Sin(t)));
            }
            for (var i = 0; i < n; i++) Line(items, pts[i], pts[i + 1]);
            var sg = Math.Sign(swv);
            if (sg == 0) sg = 1;
            Arrow(items, pts[0], new Vec2(Math.Sin(a0) * sg, -Math.Cos(a0) * sg));
            var a1 = a0 + swv;
            Arrow(items, pts[(int)n], new Vec2(-Math.Sin(a1) * sg, Math.Cos(a1) * sg));
            // Extension lines from the edges out to the arc.
            foreach (var (ang, ends) in new[] { (a0, m.E1), (a1, m.E2) })
            {
                var dir = new Vec2(Math.Cos(ang), Math.Sin(ang));
                var far = ends.Max(e => Dot(Sub(pl.T(e), v), dir));
                if (rho > far + 1)
                    Line(items,
                        new Vec2(v.X + dir.X * (far + 1), v.Y + dir.Y * (far + 1)),
                        new Vec2(v.X + dir.X * (rho + 1.5), v.Y + dir.Y * (rho + 1.5)));
            }
            items.Add(new Item { T = "text", Text = s, X = at.X, Y = at.Y, Size = DIM_TEXT_SIZE, Anchor = "middle" });
            return TextBox(s, at.X, at.Y, DIM_TEXT_SIZE, "middle");
        }
        // Linear: extension lines from the points to the dimension line through the value.
        {
            var s = $"{pre}{fmt.Length(m.Value, dim.Decimals)}";
            var p1 = pl.T(m.P1);
            var p2 = pl.T(m.P2);
            var u = m.U;
            var n = Perp(u);
            var o1 = Dot(Sub(at, p1), n);
            var o2 = Dot(Sub(at, p2), n);
            var d1 = new Vec2(p1.X + n.X * o1, p1.Y + n.Y * o1);
            var d2 = new Vec2(p2.X + n.X * o2, p2.Y + n.Y * o2);
            foreach (var (p, d, o) in new[] { (p1, d1, o1), (p2, d2, o2) })
            {
                if (Math.Abs(o) < 1e-6) continue;
                var sg = Math.Sign(o);
                Line(items, new Vec2(p.X + n.X * sg * 1, p.Y + n.Y * sg * 1), new Vec2(d.X + n.X * sg * 2, d.Y + n.Y * sg * 2));
            }
            // From d1 toward d2 along u (or against it).
            var span = Dot(Sub(d2, d1), u);
            var e = span >= 0 ? u : new Vec2(-u.X, -u.Y);
            var L = Math.Abs(span);
            var tw = Pdf.TextWidth(s, DIM_TEXT_SIZE);
            // The value's place along the line, from d1.
            var ta = Dot(Sub(at, d1), e);
            var outside = L < 2 * ARROW + 1;
            var lo = Math.Min(0, ta - tw / 2 - 0.5);
            var hi = Math.Max(L, ta + tw / 2 + 0.5);
            if (outside) { lo = Math.Min(lo, -ARROW - 2); hi = Math.Max(hi, L + ARROW + 2); }
            Line(items, new Vec2(d1.X + e.X * lo, d1.Y + e.Y * lo), new Vec2(d1.X + e.X * hi, d1.Y + e.Y * hi));
            Arrow(items, d1, outside ? e : new Vec2(-e.X, -e.Y));
            Arrow(items, d2, outside ? new Vec2(-e.X, -e.Y) : e);
            var rot = Readable(u);
            var ra = (rot * Math.PI) / 180;
            var textUp = new Vec2(Math.Sin(ra), -Math.Cos(ra));
            var b0 = new Vec2(d1.X + e.X * ta + textUp.X * 1, d1.Y + e.Y * ta + textUp.Y * 1);
            items.Add(new Item
            {
                T = "text", Text = s, X = b0.X, Y = b0.Y, Size = DIM_TEXT_SIZE, Anchor = "middle",
                Rotate = rot != 0 ? rot : null,
            });
            var half = tw / 2 + 0.5;
            var h = DIM_TEXT_SIZE;
            var ux = new Vec2(Math.Cos(ra), Math.Sin(ra));
            var corners = new List<Vec2>();
            foreach (var a in new[] { -half, half })
                foreach (var b in new[] { -0.3, h })
                    corners.Add(new Vec2(b0.X + ux.X * a + textUp.X * b, b0.Y + ux.Y * a + textUp.Y * b));
            return new[]
            {
                corners.Min(c => c.X), corners.Min(c => c.Y), corners.Max(c => c.X), corners.Max(c => c.Y),
            };
        }
    }

    /// <summary>Centre mark: a small cross at the centre and lines out past the circle.</summary>
    public static void DrawCenterMark(List<Item> items, Vec2 c, double r, string? color = null)
    {
        const double g = 1.5, ext = 2.5;
        foreach (var d in new[] { new Vec2(1, 0), new Vec2(0, 1) })
        {
            Line(items, new Vec2(c.X - d.X * g, c.Y - d.Y * g), new Vec2(c.X + d.X * g, c.Y + d.Y * g), color);
            if (r > g + 1)
            {
                Line(items, new Vec2(c.X + d.X * (g + 1), c.Y + d.Y * (g + 1)), new Vec2(c.X + d.X * (r + ext), c.Y + d.Y * (r + ext)), color);
                Line(items, new Vec2(c.X - d.X * (g + 1), c.Y - d.Y * (g + 1)), new Vec2(c.X - d.X * (r + ext), c.Y - d.Y * (r + ext)), color);
            }
        }
    }

    /// <summary>Centreline between two points (sheet), running a little past both.</summary>
    public static void DrawCenterline(List<Item> items, Vec2 a, Vec2 b, string? color = null)
    {
        var u = Unit(Sub(b, a));
        const double ext = 2.5;
        Line(items, new Vec2(a.X - u.X * ext, a.Y - u.Y * ext), new Vec2(b.X + u.X * ext, b.Y + u.Y * ext), color, THIN, CHAIN);
    }

    /// <summary>A note: lines of text from `at` (top line's baseline), with a leader arrow to `tip`.</summary>
    public static double[] DrawNote(List<Item> items, string text, Vec2 at, double size, Vec2? tip = null, string? color = null)
    {
        var lines = text.Split((char)10);
        double w = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            items.Add(new Item { T = "text", Text = lines[i], X = at.X, Y = at.Y + i * size * 1.4, Size = size, Color = color });
            w = Math.Max(w, Pdf.TextWidth(lines[i], size));
        }
        var box = new[]
        {
            at.X - 0.5, at.Y - size * 0.8, at.X + w + 0.5, at.Y + (lines.Length - 1) * size * 1.4 + size * 0.25,
        };
        if (tip != null)
        {
            // From the side of the text nearer the tip, at the first line's middle height.
            var y = at.Y - size * 0.35;
            var from = tip.Value.X < at.X + w / 2 ? new Vec2(at.X - 1, y) : new Vec2(at.X + w + 1, y);
            Line(items, tip.Value, from, color);
            Arrow(items, tip.Value, Sub(tip.Value, from), color);
        }
        return box;
    }

    /// <summary>The cutting line of a section view on its parent: thick ends, a chain line between, arrows and letters.</summary>
    public static void DrawCuttingLine(List<Item> items, Vec2 a, Vec2 b, Vec2 sight, string letter)
    {
        var u = Unit(Sub(b, a));
        var end = Math.Min(5, Len(Sub(b, a)) / 3);
        Line(items, a, new Vec2(a.X + u.X * end, a.Y + u.Y * end), null, 0.6);
        Line(items, b, new Vec2(b.X - u.X * end, b.Y - u.Y * end), null, 0.6);
        Line(items, new Vec2(a.X + u.X * end, a.Y + u.Y * end), new Vec2(b.X - u.X * end, b.Y - u.Y * end), null, THIN, new[] { 8.0, 1.5, 1.5, 1.5 });
        var w = Unit(sight);
        foreach (var p in new[] { a, b })
        {
            var tip = new Vec2(p.X + w.X * 7, p.Y + w.Y * 7);
            Line(items, p, tip, null, 0.35);
            Arrow(items, tip, w);
            var q = new Vec2(tip.X + w.X * 2.5, tip.Y + w.Y * 2.5 + 1.75);
            items.Add(new Item { T = "text", Text = letter, X = q.X, Y = q.Y, Size = 3.5, Bold = true, Anchor = "middle" });
        }
    }

    /// <summary>
    /// The viewing arrow of an auxiliary view on its parent: square to the edge it looks at, on the
    /// side it is seen from, pointing at the edge's middle `m`, with the view's letter at its tail.
    /// </summary>
    public static void DrawViewArrow(List<Item> items, Vec2 m, Vec2 sight, string letter)
    {
        var w = Unit(sight);
        var tip = new Vec2(m.X - w.X * 2, m.Y - w.Y * 2);
        var tail = new Vec2(m.X - w.X * 12, m.Y - w.Y * 12);
        Line(items, tail, tip, null, 0.35);
        Arrow(items, tip, w);
        var q = new Vec2(tail.X - w.X * 2.5, tail.Y - w.Y * 2.5 + 1.75);
        items.Add(new Item { T = "text", Text = letter, X = q.X, Y = q.Y, Size = 3.5, Bold = true, Anchor = "middle" });
    }

    /// <summary>The circle of a detail view on its parent, with its letter.</summary>
    public static void DrawDetailCircle(List<Item> items, Vec2 c, double r, string letter)
    {
        items.Add(new Item { T = "circle", Cx = c.X, Cy = c.Y, R = r, W = 0.35, Dash = new[] { 6.0, 1.2, 1, 1.2 } });
        var k = Math.Sqrt(0.5);
        items.Add(new Item { T = "text", Text = letter, X = c.X + (r + 1.5) * k, Y = c.Y - (r + 1.5) * k, Size = 3.5, Bold = true, Anchor = "start" });
    }

    private static readonly Regex HashDigitsEnd = new("#[0-9]+$", RegexOptions.Compiled);

    /// <summary>
    /// The hole feature a face was made by and which hole of it the face belongs to, from the
    /// face's name: "f2:p1:1" is face 1 of the hole at sketch point p1, and "f2:p1:1@f5.3" the same
    /// face of copy 3 of a pattern or mirror f5 (see the kernel's naming). Null when the name does
    /// not have that form; the caller checks that the feature is a hole.
    /// </summary>
    public static HoleInstance? HoleInstance(string name)
    {
        var parts0 = HashDigitsEnd.Replace(name, "").Split('@');
        var parts = parts0[0].Split(':');
        if (parts.Length < 3 || parts[0].Length == 0 || parts[1].Length == 0) return null;
        var key = string.Join("@", new[] { parts[1] }.Concat(parts0.Skip(1)));
        return new HoleInstance { Feature = parts[0], Key = key };
    }

    /// <summary>How many holes of a hole feature the part has: one per hole centre, and per pattern or mirror copy of it.</summary>
    public static int HoleCount(List<string> faceNames, string feature)
    {
        var keys = new HashSet<string>();
        foreach (var n in faceNames)
        {
            var h = HoleInstance(n);
            if (h?.Feature == feature) keys.Add(h.Key);
        }
        return keys.Count;
    }

    private static double ParamNum(Param p)
    {
        if (p.IsNumber) return p.Number;
        return double.TryParse(p.Text, NumberStyles.Float, Inv, out var d) && double.IsFinite(d) ? d : 0;
    }

    /// <summary>The sizes of a hole feature (its Params evaluated) for a callout of `count` holes.</summary>
    public static HoleSpec HoleSpecOf(HoleFeature f, int count)
    {
        return new HoleSpec
        {
            Kind = f.Kind == "counterbore" ? "counterbore" : f.Kind == "countersink" ? "countersink" : "simple",
            Diameter = ParamNum(f.Diameter),
            Depth = f.End == "blind" ? ParamNum(f.Depth) : null,
            CbDiameter = ParamNum(f.CbDiameter),
            CbDepth = ParamNum(f.CbDepth),
            CsDiameter = ParamNum(f.CsDiameter),
            CsAngle = ParamNum(f.CsAngle),
            Count = Math.Max(1, count),
        };
    }

    /// <summary>A hole callout's lines: count, diameter and depth, then the counterbore or countersink.</summary>
    public static string HoleCalloutText(HoleSpec h, AnnoFormat fmt)
    {
        var lines = new List<string>();
        var n = h.Count > 1 ? $"{h.Count}X " : "";
        lines.Add($"{n}Ø{fmt.Length(h.Diameter, null)} {(h.Depth == null ? "THRU" : $"DEEP {fmt.Length(h.Depth.Value, null)}")}");
        if (h.Kind == "counterbore" && h.CbDiameter != null)
            lines.Add($"CBORE Ø{fmt.Length(h.CbDiameter.Value, null)} DEEP {fmt.Length(h.CbDepth ?? 0, null)}");
        if (h.Kind == "countersink" && h.CsDiameter != null)
            lines.Add($"CSK Ø{fmt.Length(h.CsDiameter.Value, null)} X {fmt.Angle(h.CsAngle ?? 90, 0)}");
        return string.Join("\n", lines);
    }

    private static string? ViewOf(DrawingAnnotation a) => a switch
    {
        DrawingDimension d => d.View,
        DrawingNote n => n.View,
        DrawingCenterMark m => m.View,
        DrawingCenterline c => c.View,
        DrawingHoleCallout h => h.View,
        DrawingBalloon b => b.View,
        _ => null,
    };

    /// <summary>Annotations belonging to a view (deleted with it).</summary>
    public static List<DrawingAnnotation> AnnotationsOf(List<DrawingAnnotation>? list, List<string> views)
    {
        return (list ?? new List<DrawingAnnotation>()).Where(a =>
        {
            var v = ViewOf(a);
            return !string.IsNullOrEmpty(v) && views.Contains(v!);
        }).ToList();
    }
}
