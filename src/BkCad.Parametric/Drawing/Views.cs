// Ported from reference/everything/src/parametric/src/drawing/views.ts (AGPL-3.0-only).
// Drawing views beyond the standard ones: the direction each view looks from (projected,
// section and auxiliary views from their parent), the scale it is drawn at, which axis it
// shares with its parent, its projection request, and the model edges it shows (for
// dimensions and centre marks), plus the 2D geometry they need: hatching and clipping.

using System.Globalization;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Drawing;

/// <summary>Direction toward the viewer, paper x axis and paper up axis of a view, in the model.</summary>
public sealed class Orient
{
    public Vec3 Dir { get; set; }
    public Vec3 X { get; set; }
    public Vec3 Up { get; set; }
    public Orient Clone() => new() { Dir = Dir, X = X, Up = Up };
}

public sealed class DetailClip
{
    public Vec2 C { get; set; }
    public double R { get; set; }
}

public sealed class ResolvedView
{
    public DrawingView V { get; set; } = new();
    public string Type { get; set; } = "model";
    public Orient O { get; set; } = new();
    /// <summary>Model millimetres to sheet millimetres.</summary>
    public double Scale { get; set; } = 1;
    public ResolvedView? Parent { get; set; }
    /// <summary>The sheet axis it shares with its parent: 'x' (placed above or below) or 'y' (left or right).</summary>
    public string? Align { get; set; }
    /// <summary>Section views: the part kept is where (p - section.p) . section.n &gt;= 0.</summary>
    public ProjectionSection? Section { get; set; }
    /// <summary>Detail views: the circle shown, in the view's coordinates.</summary>
    public DetailClip? Clip { get; set; }
    /// <summary>Paper direction from the parent's line toward this view (section and auxiliary views).</summary>
    public Vec2? Toward { get; set; }
    /// <summary>Views that share a key share their projection.</summary>
    public string Key { get; set; } = "";
    public string Source { get; set; } = "part";
}

/// <summary>A model edge as seen in a view (view coordinates).</summary>
public sealed class Prim
{
    public string Edge { get; set; } = "";
    public string Kind { get; set; } = ""; // line | arc | points
    public Vec2 A { get; set; }
    public Vec2 B { get; set; }
    public Vec2 C { get; set; }
    public double R { get; set; }
    public Vec2 M { get; set; }
    public bool Full { get; set; }
}

public sealed class CenterMarkPrim
{
    public Vec2 C { get; set; }
    public double R { get; set; }
    public string Edge { get; set; } = "";
}

public sealed class HoleAxis
{
    public Vec2 A { get; set; }
    public Vec2 B { get; set; }
    public double R { get; set; }
}

public static class Views
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static readonly (string Kind, Vec3 Dir, Vec3 X)[] STD =
    {
        ("front", new Vec3(0, 0, 1), new Vec3(1, 0, 0)),
        ("back", new Vec3(0, 0, -1), new Vec3(-1, 0, 0)),
        ("top", new Vec3(0, 1, 0), new Vec3(1, 0, 0)),
        ("bottom", new Vec3(0, -1, 0), new Vec3(1, 0, 0)),
        ("right", new Vec3(1, 0, 0), new Vec3(0, 0, -1)),
        ("left", new Vec3(-1, 0, 0), new Vec3(0, 0, 1)),
        ("isometric", Vec.Normalize(new Vec3(1, 1, 1)), Vec.Normalize(Vec.Cross(new Vec3(0, 1, 0), Vec.Normalize(new Vec3(1, 1, 1))))),
    };

    /// <summary>The source of flat pattern views (the sheet metal part's flat pattern).</summary>
    public const string FLAT_SOURCE = "flat";

    public static readonly IReadOnlyDictionary<string, Vec2> SIDE_VECTORS = new Dictionary<string, Vec2>
    {
        ["right"] = new(1, 0), ["left"] = new(-1, 0), ["above"] = new(0, -1), ["below"] = new(0, 1),
    };

    private static double R6(double v)
    {
        var r = Js.Round(v * 1e6) / 1e6;
        return r == 0 ? 0 : r;
    }

    private static double[] RV(Vec3 v) => new[] { R6(v.X), R6(v.Y), R6(v.Z) };

    private static string Join(double[] a) => string.Join(",", a.Select(x => x.ToString("R", Inv)));

    /// <summary>A view's coordinates (model millimetres, x right, y down) of a model point.</summary>
    public static Vec2 ToView(Orient o, Vec3 p) => new(Vec.Dot(p, o.X), -Vec.Dot(p, o.Up));

    /// <summary>A model point (on the plane through the origin facing the viewer) at view coordinates q.</summary>
    public static Vec3 FromView(Orient o, Vec2 q) => new(
        o.X.X * q.X - o.Up.X * q.Y,
        o.X.Y * q.X - o.Up.Y * q.Y,
        o.X.Z * q.X - o.Up.Z * q.Y);

    private static double Zc(double v) => v == 0 ? 0 : v;

    private static Vec3 Z(Vec3 v) => new(Zc(v.X), Zc(v.Y), Zc(v.Z));

    /// <summary>
    /// The view placed beside a parent, in the direction n2 on paper (y down), as the projection
    /// angle places it: in third angle a view sits on the side it is seen from, in first angle on
    /// the opposite side. Placed above or below, the parent's view direction is the view's up (or
    /// down); placed left or right, the parent's up stays up as nearly as the direction allows.
    /// </summary>
    public static Orient BesideOrient(Orient p, Vec2 n2, bool first)
    {
        var nx = n2.X;
        var ny = n2.Y;
        var N = Vec.Normalize(new Vec3(
            p.X.X * nx - p.Up.X * ny,
            p.X.Y * nx - p.Up.Y * ny,
            p.X.Z * nx - p.Up.Z * ny));
        var dir = first ? Vec.Scale(N, -1) : N;
        Vec3 up;
        if (Math.Abs(ny) >= Math.Abs(nx)) up = Vec.Scale(p.Dir, (first ? 1 : -1) * Math.Sign(-ny));
        else up = Vec.Normalize(Vec.Sub(p.Up, Vec.Scale(dir, Vec.Dot(p.Up, dir))));
        return new Orient { Dir = Z(dir), Up = Z(up), X = Z(Vec.Normalize(Vec.Cross(up, dir))) };
    }

    public static Orient StandardOrient(string kind)
    {
        var s = STD.FirstOrDefault(q => q.Kind == kind);
        if (s.Kind == null) s = STD[0];
        return new Orient { Dir = s.Dir, X = s.X, Up = Vec.Cross(s.Dir, s.X) };
    }

    /// <summary>Unit left normal of a line on paper (y down): the side its view lies on.</summary>
    public static Vec2 LineNormal(double[] l)
    {
        var dx = l[2] - l[0];
        var dy = l[3] - l[1];
        var n = Math.Sqrt(dx * dx + dy * dy);
        if (n == 0) n = 1;
        return new Vec2(-dy / n, dx / n);
    }

    private const double EPS_AXIS = 1e-9;

    /// <summary>
    /// Every view's direction, scale and relation to its parent. Views whose parent is missing
    /// (or that form a cycle) are left out.
    /// </summary>
    public static Dictionary<string, ResolvedView> ResolveViews(DrawingDoc d)
    {
        var output = new Dictionary<string, ResolvedView>();
        var byId = new Dictionary<string, DrawingView>();
        foreach (var v in d.Views) byId[v.Id] = v;
        var first = d.Projection == "first";
        ResolvedView? Visit(DrawingView v, int depth)
        {
            if (output.TryGetValue(v.Id, out var done)) return done;
            if (depth > 32) return null;
            var type = string.IsNullOrEmpty(v.Type) ? "model" : v.Type!;
            var source = string.IsNullOrEmpty(v.Source) ? "part" : v.Source!;
            ResolvedView r;
            if (type == "flat")
            {
                // The flat pattern, seen from its top face (its own x and y on paper).
                r = new ResolvedView { V = v, Type = type, O = StandardOrient("front"), Scale = v.Scale ?? d.Scale, Key = "", Source = FLAT_SOURCE };
            }
            else if (type == "model" || string.IsNullOrEmpty(v.Parent))
            {
                var o = StandardOrient(v.Kind);
                r = new ResolvedView { V = v, Type = "model", O = o, Scale = v.Scale ?? d.Scale, Key = "", Source = source };
            }
            else
            {
                byId.TryGetValue(v.Parent!, out var pv);
                var parent = pv != null && pv.Id != v.Id ? Visit(pv, depth + 1) : null;
                if (parent == null) return null;
                if (type == "detail")
                {
                    var c = v.Circle ?? new double[] { 0, 0, 10 };
                    r = new ResolvedView
                    {
                        V = v, Type = type, O = parent.O, Scale = v.Scale ?? parent.Scale * 2, Parent = parent,
                        Clip = new DetailClip { C = new Vec2(c[0], c[1]), R = Math.Abs(c[2]) },
                        Section = parent.Section, Key = "", Source = parent.Source,
                    };
                }
                else if (type == "projected")
                {
                    var side = string.IsNullOrEmpty(v.Side) ? "right" : v.Side!;
                    r = new ResolvedView
                    {
                        V = v, Type = type, O = BesideOrient(parent.O, SIDE_VECTORS[side], first), Scale = parent.Scale, Parent = parent,
                        Align = side == "left" || side == "right" ? "y" : "x", Key = "", Source = parent.Source,
                    };
                }
                else
                {
                    // Section and auxiliary views: beside the parent's line, on its left normal's side.
                    var l = v.Line ?? new double[] { 0, 0, 1, 0 };
                    var n2 = LineNormal(l);
                    var o = BesideOrient(parent.O, n2, first);
                    var align = Math.Abs(n2.X) < EPS_AXIS ? "x" : Math.Abs(n2.Y) < EPS_AXIS ? "y" : null;
                    r = new ResolvedView
                    {
                        V = v, Type = type, O = o, Scale = parent.Scale, Parent = parent, Align = align, Toward = n2,
                        Key = "", Source = parent.Source,
                    };
                    if (type == "section")
                    {
                        // The plane holds the line and the parent's direction; what lies between it and the viewer goes.
                        var p = FromView(parent.O, new Vec2(l[0], l[1]));
                        var pv3 = RV(p);
                        var nv3 = RV(Vec.Scale(o.Dir, -1));
                        r.Section = new ProjectionSection { P = new Vec3(pv3[0], pv3[1], pv3[2]), N = new Vec3(nv3[0], nv3[1], nv3[2]) };
                    }
                }
            }
            var secKey = r.Section == null ? "null" : $"p:{Join(RV(r.Section.P))};n:{Join(RV(r.Section.N))}";
            r.Key = $"{r.Source}|{Join(RV(r.O.Dir))}|{Join(RV(r.O.X))}|{secKey}|{v.Tangent != false}";
            output[v.Id] = r;
            return r;
        }
        foreach (var v in d.Views) Visit(v, 0);
        return output;
    }

    /// <summary>The projection request of a view (id: its key).</summary>
    public static ProjectionRequest ProjectionRequest(ResolvedView r, bool hidden)
    {
        var q = new ProjectionRequest { Id = r.Key, Dir = r.O.Dir, X = r.O.X, Hidden = hidden };
        if (r.V.Tangent == false) q.Smooth = false;
        if (r.Section != null) q.Section = r.Section;
        return q;
    }

    /// <summary>The views that depend on a view (projected from it, its sections and details...), deepest last.</summary>
    public static List<string> Dependents(DrawingDoc d, string id)
    {
        var output = new List<string>();
        void Walk(string p)
        {
            foreach (var v in d.Views)
            {
                if (v.Parent == p && !output.Contains(v.Id) && v.Id != id)
                {
                    output.Add(v.Id);
                    Walk(v.Id);
                }
            }
        }
        Walk(id);
        return output;
    }

    /// <summary>The standard view a view's direction matches, if any.</summary>
    public static string? StandardKindOf(Orient o)
    {
        foreach (var (k, dir, x) in STD)
        {
            if (k == "isometric") continue;
            if (Math.Abs(Vec.Dot(dir, o.Dir) - 1) < 1e-9 && Math.Abs(Vec.Dot(x, o.X) - 1) < 1e-9) return k;
        }
        return null;
    }

    // ---------- model edges seen in a view ----------

    private static bool Near(double a, double b, double tol = 1e-6) => Math.Abs(a - b) <= tol;

    /// <summary>
    /// The named model edges as seen in a view: lines, circles and arcs facing the viewer, and
    /// circles seen edge on (as the line across them). A section view sees only what it keeps.
    /// </summary>
    public static List<Prim> ViewPrims(ResolvedView r, List<EdgeInfo> edges)
    {
        var o = r.O;
        var output = new List<Prim>();
        bool Keep(Vec3 p) => r.Section == null || Vec.Dot(Vec.Sub(p, r.Section.P), r.Section.N) >= -1e-6 * (1 + Math.Abs(Vec.Dot(p, r.Section.N)));
        foreach (var e in edges)
        {
            // Seams (where a closed face meets itself) are not edges on a drawing.
            if (e.Faces.Count == 1) continue;
            if (r.Section != null && !(Keep(e.A) && Keep(e.B) && Keep(e.Mid))) continue;
            var a = ToView(o, e.A);
            var b = ToView(o, e.B);
            if (e.Type == "line")
            {
                if (double.Hypot(a.X - b.X, a.Y - b.Y) < 1e-9) output.Add(new Prim { Edge = e.Name, Kind = "points", A = a, B = b });
                else output.Add(new Prim { Edge = e.Name, Kind = "line", A = a, B = b });
                continue;
            }
            if (e.Type == "circle" && e.Center != null && e.Axis != null && e.Radius is double radius && radius != 0)
            {
                var c = ToView(o, e.Center.Value);
                var ad = Math.Abs(Vec.Dot(Vec.Normalize(e.Axis.Value), o.Dir));
                var full = double.Hypot(a.X - b.X, a.Y - b.Y) < 1e-7 * (1 + radius) && e.Length > radius;
                if (Near(ad, 1, 1e-9))
                {
                    output.Add(new Prim { Edge = e.Name, Kind = "arc", C = c, R = radius, A = a, B = b, M = ToView(o, e.Mid), Full = full });
                    continue;
                }
                if (Near(ad, 0, 1e-9) && full)
                {
                    // Edge on: the line across it.
                    var across = Vec.Normalize(Vec.Cross(e.Axis.Value, o.Dir));
                    var u = ToView(o, across);
                    var k = radius;
                    // toView of a direction includes no translation (it is linear).
                    output.Add(new Prim
                    {
                        Edge = e.Name, Kind = "line",
                        A = new Vec2(c.X - u.X * k, c.Y - u.Y * k),
                        B = new Vec2(c.X + u.X * k, c.Y + u.Y * k),
                    });
                    continue;
                }
            }
            output.Add(new Prim { Edge = e.Name, Kind = "points", A = a, B = b });
        }
        return output;
    }

    /// <summary>Holes and bosses seen end on: one circle per centre (the largest), and arcs of more than half a turn.</summary>
    public static List<CenterMarkPrim> CenterMarks(List<Prim> prims)
    {
        var output = new List<CenterMarkPrim>();
        foreach (var p in prims)
        {
            if (p.Kind != "arc") continue;
            if (!p.Full && !ArcOverHalf(p)) continue;
            var same = output.FirstOrDefault(q => double.Hypot(q.C.X - p.C.X, q.C.Y - p.C.Y) < 1e-6 * (1 + p.R));
            if (same != null)
            {
                if (p.R > same.R) { same.R = p.R; same.Edge = p.Edge; }
                continue;
            }
            output.Add(new CenterMarkPrim { C = p.C, R = p.R, Edge = p.Edge });
        }
        return output;
    }

    /// <summary>An arc of more than half a turn: its centre lies between its chord and its middle.</summary>
    public static bool ArcOverHalf(Prim p)
    {
        var mx = (p.A.X + p.B.X) / 2;
        var my = (p.A.Y + p.B.Y) / 2;
        return (p.M.X - mx) * (p.C.X - mx) + (p.M.Y - my) * (p.C.Y - my) > 0;
    }

    /// <summary>
    /// Axes of holes and bosses seen from the side: the line between the centres of full circles of
    /// the same radius on one axis, which the view sees edge on.
    /// </summary>
    public static List<HoleAxis> HoleAxes(ResolvedView r, List<EdgeInfo> edges)
    {
        var o = r.O;
        var groups = new List<(Vec3 P, Vec3 D, double Rad, List<double> Ts)>();
        bool Keep(Vec3 p) => r.Section == null || Vec.Dot(Vec.Sub(p, r.Section.P), r.Section.N) >= -1e-6 * (1 + Math.Abs(Vec.Dot(p, r.Section.N)));
        foreach (var e in edges)
        {
            if (e.Type != "circle" || e.Center == null || e.Axis == null || e.Radius is not double radius || radius == 0) continue;
            var ab = Vec.Sub(e.B, e.A);
            if (Vec.Len(ab) > 1e-7 * (1 + radius)) continue;
            var d = Vec.Normalize(e.Axis.Value);
            if (Math.Abs(Vec.Dot(d, o.Dir)) > 1e-9) continue;
            if (!Keep(e.Center.Value)) continue;
            var center = e.Center.Value;
            var gi = groups.FindIndex(q => Near(q.Rad, radius, 1e-6 * (1 + radius)) && Math.Abs(Math.Abs(Vec.Dot(q.D, d)) - 1) < 1e-9
                && Vec.Len(Vec.Cross(Vec.Sub(center, q.P), q.D)) < 1e-6 * (1 + radius));
            if (gi >= 0)
            {
                var g = groups[gi];
                g.Ts.Add(Vec.Dot(Vec.Sub(center, g.P), g.D));
            }
            else groups.Add((center, d, radius, new List<double> { 0 }));
        }
        var output = new List<HoleAxis>();
        foreach (var g in groups)
        {
            if (g.Ts.Count < 2) continue;
            var t0 = g.Ts.Min();
            var t1 = g.Ts.Max();
            if (t1 - t0 < 1e-9) continue;
            Vec3 At(double t) => new(g.P.X + g.D.X * t, g.P.Y + g.D.Y * t, g.P.Z + g.D.Z * t);
            output.Add(new HoleAxis { A = ToView(o, At(t0)), B = ToView(o, At(t1)), R = g.Rad });
        }
        return output;
    }

    // ---------- 2D geometry ----------

    /// <summary>
    /// Hatch lines inside the regions bounded by the segments (even-odd), at `angle` degrees and
    /// `spacing` apart, as segments [x1, y1, x2, y2]. The lines are spaced from the origin, so
    /// the hatching of neighbouring regions lines up.
    /// </summary>
    public static List<double[]> Hatch(List<double[]> polylines, double angle, double spacing)
    {
        var a = (angle * Math.PI) / 180;
        var ca = Math.Cos(a);
        var sa = Math.Sin(a);
        // Rotate so the hatch lines run along x: v = -x sin + y cos is constant along a line.
        var segs = new List<double[]>();
        double v0 = double.PositiveInfinity, v1 = double.NegativeInfinity;
        foreach (var pl in polylines)
        {
            for (var i = 0; i + 3 < pl.Length; i += 2)
            {
                double x1 = pl[i], y1 = pl[i + 1], x2 = pl[i + 2], y2 = pl[i + 3];
                var u1 = x1 * ca + y1 * sa;
                var w1 = -x1 * sa + y1 * ca;
                var u2 = x2 * ca + y2 * sa;
                var w2 = -x2 * sa + y2 * ca;
                segs.Add(new[] { u1, w1, u2, w2 });
                v0 = Math.Min(v0, Math.Min(w1, w2));
                v1 = Math.Max(v1, Math.Max(w1, w2));
            }
        }
        var output = new List<double[]>();
        if (segs.Count == 0 || !(spacing > 0)) return output;
        if ((v1 - v0) / spacing > 20000) return output;
        for (var k = Math.Ceiling(v0 / spacing); k * spacing <= v1; k++)
        {
            var w = k * spacing;
            var xs = new List<double>();
            foreach (var s in segs)
            {
                double u1 = s[0], w1 = s[1], u2 = s[2], w2 = s[3];
                // Half-open in w, so a line through a vertex counts it once.
                if ((w1 <= w && w2 > w) || (w2 <= w && w1 > w)) xs.Add(u1 + ((w - w1) * (u2 - u1)) / (w2 - w1));
            }
            xs.Sort((p, q) => p.CompareTo(q));
            for (var i = 0; i + 1 < xs.Count; i += 2)
            {
                if (xs[i + 1] - xs[i] < 1e-9) continue;
                var ua = xs[i];
                var ub = xs[i + 1];
                output.Add(new[] { ua * ca - w * sa, ua * sa + w * ca, ub * ca - w * sa, ub * sa + w * ca });
            }
        }
        return output;
    }

    /// <summary>SVG path data (lines, arcs, curves) as polylines, transformed by x * s + t.</summary>
    public static List<List<Vec2>> FlattenPath(string d, double tx, double ty, double s, double tol = 0.05)
    {
        var output = new List<List<Vec2>>();
        var cur = new List<Vec2>();
        var start = new Vec2(0, 0);
        Vec2 T(double[] p) => new(p[0] * s + tx, p[1] * s + ty);
        foreach (var g in SvgPath.ParseSvgPath(d))
        {
            if (g.Op == "M")
            {
                if (cur.Count > 1) output.Add(cur);
                start = T(g.P!);
                cur = new List<Vec2> { start };
            }
            else if (g.Op == "L") cur.Add(T(g.P!));
            else if (g.Op == "C")
            {
                var p0 = cur.Count > 0 ? cur[^1] : start;
                var c1 = T(g.C1!);
                var c2 = T(g.C2!);
                var p3 = T(g.P!);
                var L = double.Hypot(c1.X - p0.X, c1.Y - p0.Y) + double.Hypot(c2.X - c1.X, c2.Y - c1.Y) + double.Hypot(p3.X - c2.X, p3.Y - c2.Y);
                var n = Math.Max(2, Math.Min(64, Math.Ceiling(Math.Sqrt(L / Math.Max(tol, 1e-6)))));
                for (var i = 1; i <= n; i++)
                {
                    var t = i / n;
                    var m = 1 - t;
                    cur.Add(new Vec2(
                        m * m * m * p0.X + 3 * m * m * t * c1.X + 3 * m * t * t * c2.X + t * t * t * p3.X,
                        m * m * m * p0.Y + 3 * m * m * t * c1.Y + 3 * m * t * t * c2.Y + t * t * t * p3.Y));
                }
            }
            else if (g.Op == "Z") cur.Add(start);
        }
        if (cur.Count > 1) output.Add(cur);
        return output;
    }

    /// <summary>The parts of a polyline inside a circle.</summary>
    public static List<List<Vec2>> ClipToCircle(List<Vec2> pl, Vec2 c, double r)
    {
        var output = new List<List<Vec2>>();
        var cur = new List<Vec2>();
        bool Inside(Vec2 p) => (p.X - c.X) * (p.X - c.X) + (p.Y - c.Y) * (p.Y - c.Y) <= r * r;
        for (var i = 0; i + 1 < pl.Count; i++)
        {
            var p = pl[i];
            var q = pl[i + 1];
            var dx = q.X - p.X;
            var dy = q.Y - p.Y;
            var fx = p.X - c.X;
            var fy = p.Y - c.Y;
            var A = dx * dx + dy * dy;
            var B = 2 * (fx * dx + fy * dy);
            var C = fx * fx + fy * fy - r * r;
            double t0 = 0, t1 = 1;
            if (A < 1e-18) { if (!Inside(p)) { if (cur.Count > 1) output.Add(cur); cur = new List<Vec2>(); } continue; }
            var disc = B * B - 4 * A * C;
            if (disc <= 0) { if (cur.Count > 1) output.Add(cur); cur = new List<Vec2>(); continue; }
            var sq = Math.Sqrt(disc);
            t0 = Math.Max(0, (-B - sq) / (2 * A));
            t1 = Math.Min(1, (-B + sq) / (2 * A));
            if (t0 >= t1) { if (cur.Count > 1) output.Add(cur); cur = new List<Vec2>(); continue; }
            var a = new Vec2(p.X + dx * t0, p.Y + dy * t0);
            var b = new Vec2(p.X + dx * t1, p.Y + dy * t1);
            if (t0 > 0 || cur.Count == 0) { if (cur.Count > 1) output.Add(cur); cur = new List<Vec2> { a }; }
            cur.Add(b);
            if (t1 < 1) { output.Add(cur); cur = new List<Vec2>(); }
        }
        if (cur.Count > 1) output.Add(cur);
        return output;
    }

    public static string PolyPath(List<Vec2> pl) =>
        "M" + string.Join("L", pl.Select(p => $"{Js.Num(Flat.R4(p.X))} {Js.Num(Flat.R4(p.Y))}"));
}
