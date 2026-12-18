// Ported from reference/everything/src/parametric/src/formats/sldprt/geom.ts (AGPL-3.0-only).
// Evaluation of Parasolid curves and surfaces in their own parametrizations,
// with closest-point projection. The STEP writer uses it where a node has no
// exact STEP counterpart: intersection curves are refined onto both of their
// surfaces, curves in a surface's parameter space are sampled through it, and
// rolling-ball blends are rebuilt from their spine and supports.

using BkCad.Core;

namespace BkCad.ThreeD.Formats.Sldprt;

public sealed class Graph
{
    public IReadOnlyDictionary<int, XtNode> Nodes { get; }
    /// <summary>Geometry that fell back to a lower-fidelity path during evaluation, for diagnostics.</summary>
    public List<string> Problems { get; } = new();
    public Graph(IReadOnlyDictionary<int, XtNode> nodes) { Nodes = nodes; }

    public void AddProblem(string problem)
    {
        if (!Problems.Contains(problem)) Problems.Add(problem);
    }

    public XtNode? Get(object? id)
    {
        if (id is double d) return Nodes.TryGetValue((int)d, out var n) ? n : null;
        if (id is int k) return Nodes.TryGetValue(k, out var n2) ? n2 : null;
        return null;
    }

    public XtNode? Ref(XtNode n, string field) => Get(n[field]);

    public List<XtNode?> Refs(XtNode n, string field)
    {
        var v = n[field];
        var result = new List<XtNode?>();
        if (v is object?[] arr)
        {
            foreach (var x in arr) result.Add(Get(x));
            return result;
        }
        if (v is double[] da)
        {
            foreach (var x in da) result.Add(Get(x));
            return result;
        }
        result.Add(Get(v));
        return result;
    }
}

public sealed class GeomError : Exception
{
    public GeomError(string message) : base(message) { }
}

internal static class XtValues
{
    public static Vec3 Vec(XtNode n, string field)
    {
        if (n[field] is double[] v && v.Length == 3 && v.All(double.IsFinite)) return new Vec3(v[0], v[1], v[2]);
        throw new GeomError($"{n.Name} has no {field}");
    }

    public static double Num(XtNode n, string field)
    {
        if (n[field] is double v && double.IsFinite(v)) return v;
        throw new GeomError($"{n.Name} has no {field}");
    }

    public static int Sign(XtNode? n) => n != null && n["sense"] as string == "-" ? -1 : 1;

    public static double[]? NumArray(XtNode? n, string field)
    {
        if (n == null) return null;
        var v = n[field];
        if (v is double[] d) return d;
        if (v is object?[] o)
        {
            var r = new double[o.Length];
            for (var i = 0; i < o.Length; i++) { if (o[i] is double x) r[i] = x; else return null; }
            return r;
        }
        return null;
    }

    public static bool IsMinus(XtNode n) => n["sense"] as string == "-";
    public static bool IsPlus(XtNode n) => n["sense"] as string == "+";
}

// ---- NURBS ----

public sealed class Nurbs
{
    public int Degree { get; set; }
    /// <summary>Expanded knot vector.</summary>
    public double[] Knots { get; set; } = Array.Empty<double>();
    /// <summary>Control points, homogeneous (w·x, w·y, ..., w) when rational.</summary>
    public double[][] Ctrl { get; set; } = Array.Empty<double[]>();
    public bool Rational { get; set; }
}

public sealed class NurbsSurf
{
    public int Du { get; set; }
    public int Dv { get; set; }
    public double[] Uk { get; set; } = Array.Empty<double>();
    public double[] Vk { get; set; } = Array.Empty<double>();
    public int Nu { get; set; }
    public int Nv { get; set; }
    /// <summary>ctrl[iu][iv]</summary>
    public double[][][] Ctrl { get; set; } = Array.Empty<double[][]>();
    public bool Rational { get; set; }
}

public interface Curve
{
    Vec3 Eval(double t);
    /// <summary>Parameter range, or null when unbounded (lines).</summary>
    (double Lo, double Hi)? Range { get; }
    double? Period { get; }
    /// <summary>Parameter of the point on the curve closest to p.</summary>
    double Param(Vec3 p, double? near = null);
}

public interface Surface
{
    string Name { get; }
    Vec3 Eval(double u, double v);
    /// <summary>Point and first partial derivatives.</summary>
    (Vec3 P, Vec3 Pu, Vec3 Pv) D(double u, double v);
    /// <summary>Closest point: parameters, point and unit natural normal there.</summary>
    SurfacePoint Project(Vec3 p, (double U, double V)? seed = null);
}

public readonly record struct SurfacePoint(double U, double V, Vec3 P, Vec3 N);

internal readonly record struct NewtonPoint(double U, double V, Vec3 P, Vec3 N, bool Ok);

internal sealed class FuncCurve : Curve
{
    public required Func<double, Vec3> EvalFn { get; init; }
    public required Func<Vec3, double?, double> ParamFn { get; init; }
    public (double Lo, double Hi)? RangeVal { get; init; }
    public double? PeriodVal { get; init; }
    public Vec3 Eval(double t) => EvalFn(t);
    public (double Lo, double Hi)? Range => RangeVal;
    public double? Period => PeriodVal;
    public double Param(Vec3 p, double? near = null) => ParamFn(p, near);
}

internal sealed class DelegateSurface : Surface
{
    public string Name { get; init; } = "";
    public required Func<double, double, Vec3> EvalFn { get; init; }
    public required Func<double, double, (Vec3 P, Vec3 Pu, Vec3 Pv)> DFn { get; init; }
    public required Func<Vec3, (double U, double V)?, SurfacePoint> ProjectFn { get; init; }
    public Vec3 Eval(double u, double v) => EvalFn(u, v);
    public (Vec3 P, Vec3 Pu, Vec3 Pv) D(double u, double v) => DFn(u, v);
    public SurfacePoint Project(Vec3 p, (double U, double V)? seed = null) => ProjectFn(p, seed);
}

public static class Geom
{
    private static bool Truthy(double x) => x != 0 && !double.IsNaN(x);
    private static Vec3 Unit(Vec3 a)
    {
        var l = Vec.Len(a);
        return l > 1e-300 ? Vec.Scale(a, 1 / l) : Vec3.Zero;
    }

    /// <summary>The expanded knot vector, which must have <paramref name="count"/> knots.</summary>
    private static double[] KnotVector(Graph g, XtNode owner, string knotsField, string multField, double count)
    {
        var ks = XtValues.NumArray(g.Ref(owner, knotsField), "knots");
        var ms = XtValues.NumArray(g.Ref(owner, multField), "mult");
        if (ks == null || ms == null || ks.Length != ms.Length) throw new GeomError("Bad B-spline knots");
        // Checked before expanding: a damaged file's multiplicities could ask for billions of knots.
        long total = 0;
        foreach (var m in ms)
        {
            if (!(double.IsFinite(m) && Math.Floor(m) == m) || m < 0) throw new GeomError("Bad B-spline knots");
            total += (long)m;
        }
        if (total != (long)count) throw new GeomError("Bad B-spline knot count");
        var output = new List<double>();
        for (var i = 0; i < ks.Length; i++)
            for (var j = 0; j < (int)ms[i]; j++) output.Add(ks[i]);
        return output.ToArray();
    }

    public static Nurbs NurbsCurve(Graph g, XtNode bcurve)
    {
        var nc = g.Ref(bcurve, "nurbs");
        if (nc == null) throw new GeomError("B-curve without data");
        var degree = XtValues.Num(nc, "degree");
        var n = XtValues.Num(nc, "n_vertices");
        var dim = XtValues.Num(nc, "vertex_dim");
        var flat = XtValues.NumArray(g.Ref(nc, "bspline_vertices"), "vertices");
        if (flat == null || flat.Length < n * dim) throw new GeomError("Bad B-curve vertices");
        var nInt = (int)n;
        var dimInt = (int)dim;
        var ctrl = new double[nInt][];
        for (var i = 0; i < nInt; i++)
        {
            var row = new double[dimInt];
            Array.Copy(flat, i * dimInt, row, 0, dimInt);
            ctrl[i] = row;
        }
        var knots = KnotVector(g, nc, "knots", "knot_mult", n + degree + 1);
        return new Nurbs { Degree = (int)degree, Knots = knots, Ctrl = ctrl, Rational = nc["rational"] is bool rb && rb };
    }

    public static NurbsSurf NurbsSurface(Graph g, XtNode bsurf)
    {
        var ns = g.Ref(bsurf, "nurbs");
        if (ns == null) throw new GeomError("B-surface without data");
        var du = XtValues.Num(ns, "u_degree");
        var dv = XtValues.Num(ns, "v_degree");
        var nu = XtValues.Num(ns, "n_u_vertices");
        var nv = XtValues.Num(ns, "n_v_vertices");
        var dim = XtValues.Num(ns, "vertex_dim");
        var flat = XtValues.NumArray(g.Ref(ns, "bspline_vertices"), "vertices");
        if (flat == null || flat.Length < nu * nv * dim) throw new GeomError("Bad B-surface vertices");
        var nuInt = (int)nu;
        var nvInt = (int)nv;
        var dimInt = (int)dim;
        // Stored with v varying fastest.
        var ctrl = new double[nuInt][][];
        for (var iu = 0; iu < nuInt; iu++)
        {
            ctrl[iu] = new double[nvInt][];
            for (var iv = 0; iv < nvInt; iv++)
            {
                var row = new double[dimInt];
                Array.Copy(flat, (iu * nvInt + iv) * dimInt, row, 0, dimInt);
                ctrl[iu][iv] = row;
            }
        }
        var uk = KnotVector(g, ns, "u_knots", "u_knot_mult", nu + du + 1);
        var vk = KnotVector(g, ns, "v_knots", "v_knot_mult", nv + dv + 1);
        return new NurbsSurf { Du = (int)du, Dv = (int)dv, Uk = uk, Vk = vk, Nu = nuInt, Nv = nvInt, Ctrl = ctrl, Rational = ns["rational"] is bool rb && rb };
    }

    private static int Span(double[] knots, int p, int n, double t)
    {
        if (t >= knots[n]) return n - 1;
        if (t <= knots[p]) return p;
        var lo = p;
        var hi = n;
        while (hi - lo > 1) { var mid = (lo + hi) >> 1; if (t < knots[mid]) hi = mid; else lo = mid; }
        return lo;
    }

    /// <summary>Basis functions and their first derivatives at t (The NURBS Book A2.3).</summary>
    private static (double[] N, double[] D) Basis(double[] knots, int p, int i, double t)
    {
        var ndu = new double[p + 1][];
        for (var k = 0; k <= p; k++) ndu[k] = new double[p + 1];
        var left = new double[p + 1];
        var right = new double[p + 1];
        ndu[0][0] = 1;
        for (var j = 1; j <= p; j++)
        {
            left[j] = t - knots[i + 1 - j];
            right[j] = knots[i + j] - t;
            var saved = 0.0;
            for (var r = 0; r < j; r++)
            {
                ndu[j][r] = right[r + 1] + left[j - r];
                var tmp = Truthy(ndu[j][r]) ? ndu[r][j - 1] / ndu[j][r] : 0;
                ndu[r][j] = saved + right[r + 1] * tmp;
                saved = left[j - r] * tmp;
            }
            ndu[j][j] = saved;
        }
        var N = new double[p + 1];
        for (var j = 0; j <= p; j++) N[j] = ndu[j][p];
        var D = new double[p + 1];
        if (p > 0)
        {
            for (var r = 0; r <= p; r++)
            {
                var d = 0.0;
                if (r >= 1) d += Truthy(ndu[p][r - 1]) ? ndu[r - 1][p - 1] / ndu[p][r - 1] : 0;
                if (r <= p - 1) d -= Truthy(ndu[p][r]) ? ndu[r][p - 1] / ndu[p][r] : 0;
                D[r] = d * p;
            }
        }
        return (N, D);
    }

    /// <summary>Point and first derivative of a NURBS curve, in its (non-homogeneous) dimension.</summary>
    public static (double[] P, double[] dP) NurbsCurveEval(Nurbs c, double t)
    {
        var n = c.Ctrl.Length;
        var p = c.Degree;
        var s = Span(c.Knots, p, n, t);
        var (N, D) = Basis(c.Knots, p, s, t);
        var dim = c.Ctrl[0].Length;
        var P = new double[dim];
        var dP = new double[dim];
        for (var j = 0; j <= p; j++)
        {
            var cp = c.Ctrl[s - p + j];
            for (var k = 0; k < dim; k++) { P[k] += N[j] * cp[k]; dP[k] += D[j] * cp[k]; }
        }
        if (!c.Rational) return (P, dP);
        var w = P[dim - 1];
        var dw = dP[dim - 1];
        var pt = new double[dim - 1];
        for (var k = 0; k < dim - 1; k++) pt[k] = P[k] / w;
        var outD = new double[dim - 1];
        for (var k = 0; k < dim - 1; k++) outD[k] = (dP[k] - dw * pt[k]) / w;
        return (pt, outD);
    }

    public static (Vec3 P, Vec3 Pu, Vec3 Pv) NurbsSurfEval(NurbsSurf s, double u, double v)
    {
        var iu = Span(s.Uk, s.Du, s.Nu, u);
        var iv = Span(s.Vk, s.Dv, s.Nv, v);
        var (Nu, Du) = Basis(s.Uk, s.Du, iu, u);
        var (Nv, Dv) = Basis(s.Vk, s.Dv, iv, v);
        var dim = s.Ctrl[0][0].Length;
        var P = new double[dim];
        var Pu = new double[dim];
        var Pv = new double[dim];
        for (var a = 0; a <= s.Du; a++)
        {
            var row = s.Ctrl[iu - s.Du + a];
            for (var b = 0; b <= s.Dv; b++)
            {
                var cp = row[iv - s.Dv + b];
                var nn = Nu[a] * Nv[b];
                var nu = Du[a] * Nv[b];
                var nv = Nu[a] * Dv[b];
                for (var k = 0; k < dim; k++) { P[k] += nn * cp[k]; Pu[k] += nu * cp[k]; Pv[k] += nv * cp[k]; }
            }
        }
        if (!s.Rational) return (new Vec3(P[0], P[1], P[2]), new Vec3(Pu[0], Pu[1], Pu[2]), new Vec3(Pv[0], Pv[1], Pv[2]));
        var w = P[3];
        var pt = new Vec3(P[0] / w, P[1] / w, P[2] / w);
        Vec3 DvOf(double[] D) => new((D[0] - D[3] * pt.X) / w, (D[1] - D[3] * pt.Y) / w, (D[2] - D[3] * pt.Z) / w);
        return (pt, DvOf(Pu), DvOf(Pv));
    }

    // ---- curves ----

    /// <summary>Curve parameter closest to p: the best of a coarse sampling (optionally
    /// of a cheaper approximation of the curve), refined by Gauss-Newton.</summary>
    private static double ParamBySearch(Func<double, Vec3> eval, double lo, double hi, Vec3 p, int samples = 64, Func<double, Vec3>? coarse = null)
    {
        coarse ??= eval;
        var best = lo;
        var bd = double.PositiveInfinity;
        for (var i = 0; i <= samples; i++)
        {
            var t = lo + (hi - lo) * i / samples;
            var d = Vec.Dist(coarse(t), p);
            if (d < bd) { bd = d; best = t; }
        }
        var tt = best;
        var P = eval(tt);
        bd = Vec.Dist(P, p);
        var h = (hi - lo) * 1e-7;
        for (var k = 0; k < 30; k++)
        {
            var tp = Math.Min(hi, tt + h);
            var tm = Math.Max(lo, tt - h);
            var D = Vec.Scale(Vec.Sub(eval(tp), eval(tm)), 1 / (tp - tm));
            var dd = Vec.Dot(D, D);
            if (!(dd > 1e-300)) break;
            var step = -Vec.Dot(Vec.Sub(P, p), D) / dd;
            // Damp until the distance does not grow.
            for (var j = 0; j < 30; j++, step /= 2)
            {
                var tn = Math.Min(hi, Math.Max(lo, tt + step));
                var Pn = eval(tn);
                var dn = Vec.Dist(Pn, p);
                if (dn <= bd)
                {
                    var done = Math.Abs(tn - tt) < 1e-14 * (1 + Math.Abs(tt)) + (hi - lo) * 1e-15;
                    tt = tn; P = Pn; bd = dn;
                    if (done) return tt;
                    break;
                }
                if (j == 29) return tt;
            }
        }
        return tt;
    }

    /// <summary>A bounded curve whose ends meet behaves as periodic, so that a point at the
    /// closure has a parameter at either end.</summary>
    private static Curve CloseUp(Curve c)
    {
        if (c.Range == null || c.Period != null) return c;
        var (lo, hi) = c.Range.Value;
        var a = c.Eval(lo);
        var b = c.Eval(hi);
        if (Vec.Dist(a, b) > 1e-9 * Math.Max(1, Vec.Len(a))) return c;
        var P = hi - lo;
        double Wrap(double t) => t >= lo && t <= hi ? t : lo + (((t - lo) % P) + P) % P;
        return new FuncCurve
        {
            EvalFn = t => c.Eval(Wrap(t)),
            RangeVal = c.Range,
            PeriodVal = P,
            ParamFn = (q, near) => c.Param(q, near),
        };
    }

    public static Curve MakeCurve(Graph g, XtNode n)
    {
        var c = MakeOpenCurve(g, n);
        return n.Name == "TRIMMED_CURVE" ? c : CloseUp(c);
    }

    private static Curve MakeOpenCurve(Graph g, XtNode n)
    {
        switch (n.Name)
        {
            case "LINE":
            {
                var p = XtValues.Vec(n, "pvec");
                var d = Vec.Normalize(XtValues.Vec(n, "direction"));
                return new FuncCurve
                {
                    EvalFn = t => Vec.Add(p, Vec.Scale(d, t)),
                    ParamFn = (q, near) => Vec.Dot(Vec.Sub(q, p), d),
                };
            }
            case "CIRCLE":
            case "ELLIPSE":
            {
                var c = XtValues.Vec(n, "centre");
                var nz = Vec.Normalize(XtValues.Vec(n, "normal"));
                var x = Vec.Normalize(XtValues.Vec(n, "x_axis"));
                var y = Vec.Cross(nz, x);
                var r1 = n.Name == "CIRCLE" ? XtValues.Num(n, "radius") : XtValues.Num(n, "major_radius");
                var r2 = n.Name == "CIRCLE" ? r1 : XtValues.Num(n, "minor_radius");
                return new FuncCurve
                {
                    EvalFn = t => Vec.Add(c, Vec.Add(Vec.Scale(x, r1 * Math.Cos(t)), Vec.Scale(y, r2 * Math.Sin(t)))),
                    RangeVal = (0, 2 * Math.PI),
                    PeriodVal = 2 * Math.PI,
                    ParamFn = (q, near) =>
                    {
                        var d = Vec.Sub(q, c);
                        var t = Math.Atan2(Vec.Dot(d, y) / r2, Vec.Dot(d, x) / r1);
                        return t < 0 ? t + 2 * Math.PI : t;
                    },
                };
            }
            case "B_CURVE":
            {
                var nc = NurbsCurve(g, n);
                var lo = nc.Knots[nc.Degree];
                var hi = nc.Knots[nc.Ctrl.Length];
                Vec3 Ev(double t) { var p = NurbsCurveEval(nc, t).P; return new Vec3(p[0], p[1], p[2]); }
                return new FuncCurve
                {
                    EvalFn = Ev,
                    RangeVal = (lo, hi),
                    ParamFn = (q, near) => ParamBySearch(Ev, lo, hi, q, Math.Max(64, nc.Ctrl.Length * 8)),
                };
            }
            case "TRIMMED_CURVE":
            {
                var b = g.Ref(n, "basis_curve");
                if (b == null) throw new GeomError("Trimmed curve without basis");
                var baseCurve = MakeCurve(g, b);
                // A basis of sense '-' is run backwards, from parm_1 down to parm_2.
                var t1 = XtValues.Num(n, "parm_1");
                var t2 = XtValues.Num(n, "parm_2");
                if (baseCurve.Period.HasValue && t2 <= t1 && XtValues.Sign(b) > 0) t2 += baseCurve.Period.Value;
                if (t2 < t1) (t1, t2) = (t2, t1);
                return new FuncCurve
                {
                    EvalFn = baseCurve.Eval,
                    RangeVal = (t1, t2),
                    ParamFn = (q, near) => ParamBySearch(baseCurve.Eval, t1, t2, q),
                };
            }
            case "SP_CURVE":
            {
                var s = g.Ref(n, "surface");
                var b = g.Ref(n, "b_curve");
                if (s == null || b == null) throw new GeomError("SP-curve without data");
                var surf = MakeSurface(g, s);
                var nc = NurbsCurve(g, b);
                var lo = nc.Knots[nc.Degree];
                var hi = nc.Knots[nc.Ctrl.Length];
                Vec3 Ev(double t) { var uv = NurbsCurveEval(nc, t).P; return surf.Eval(uv[0], uv[1]); }
                return new FuncCurve
                {
                    EvalFn = Ev,
                    RangeVal = (lo, hi),
                    ParamFn = (q, near) => ParamBySearch(Ev, lo, hi, q, Math.Max(64, nc.Ctrl.Length * 8)),
                };
            }
            case "INTERSECTION":
            {
                var pts = IntersectionPoints(g, n);
                var refine = IntersectionRefiner(g, n, pts);
                // Piecewise linear in the chart, each evaluation pulled onto the true curve.
                Vec3 Lin(double t)
                {
                    var i = Math.Max(0, Math.Min(pts.Count - 2, (int)Math.Floor(t)));
                    var f = t - i;
                    return Vec.Add(Vec.Scale(pts[i], 1 - f), Vec.Scale(pts[i + 1], f));
                }
                Vec3 Ev(double t) => refine(Lin(t));
                return new FuncCurve
                {
                    EvalFn = Ev,
                    RangeVal = (0, pts.Count - 1),
                    ParamFn = (q, near) => ParamBySearch(Ev, 0, pts.Count - 1, q, (pts.Count - 1) * 8, Lin),
                };
            }
        }
        throw new GeomError($"Unsupported curve {n.Name}");
    }

    /// <summary>Pulls a point near an intersection curve onto it. A side may be a blend's
    /// boundary rather than a surface: there the curve is where the blend touches
    /// its support, found from the ball centre on the spine.</summary>
    private static Func<Vec3, Vec3> IntersectionRefiner(Graph g, XtNode n, List<Vec3> pts)
    {
        Func<Vec3, Vec3?>? contact = null;
        var surfs = new List<Surface>();
        foreach (var s in g.Refs(n, "surface"))
        {
            if (s == null) continue;
            if (s.Name == "BLEND_BOUND")
            {
                // The boundary's own side index is not reliable; take the support whose
                // contact line passes through the stored points.
                var blend = g.Ref(s, "blend");
                if (blend == null) continue;
                var probe = pts[pts.Count / 2];
                Func<Vec3, Vec3?>? best = null;
                var bd = double.PositiveInfinity;
                for (var side = 0; side < 2; side++)
                {
                    var f = BlendContact(g, blend, side);
                    var p = f(probe);
                    if (p != null && Vec.Dist(p.Value, probe) < bd) { bd = Vec.Dist(p.Value, probe); best = f; }
                }
                if (best != null && contact == null) contact = best;
                continue;
            }
            try { surfs.Add(MakeSurface(g, s)); }
            catch (Exception err) { g.AddProblem($"curve {n.Id}: support surface {s.Id}: {err.Message}"); }
        }
        if (contact != null)
        {
            var c = contact;
            return q => c(q) ?? q;
        }
        if (surfs.Count == 2) return q => OnBoth(surfs[0], surfs[1], q);
        if (surfs.Count == 1) return q => surfs[0].Project(q).P;
        return q => q;
    }

    /// <summary>Closest point to c on one of a blend's supports. A zero-radius blend
    /// support stands for its spine, a sharp edge the ball rolls along.</summary>
    public static Func<Vec3, Vec3>? SupportContact(Graph g, XtNode support)
    {
        if (support.Name == "BLENDED_EDGE")
        {
            var range = XtValues.NumArray(support, "range");
            var sp = g.Ref(support, "spine");
            if (sp == null || range == null || !range.All(x => Math.Abs(x) < 1e-12)) return null;
            var spine = MakeCurve(g, sp);
            return c => spine.Eval(spine.Param(c));
        }
        try
        {
            var s = MakeSurface(g, support);
            return c => s.Project(c).P;
        }
        catch (Exception err)
        {
            Diagnostics.Report($"SLDPRT: support surface {support.Id} for blend contact failed", err);
            return null;
        }
    }

    /// <summary>Where a rolling-ball blend touches support <paramref name="side"/>, for a point near that contact line.</summary>
    private static Func<Vec3, Vec3?> BlendContact(Graph g, XtNode blend, int side)
    {
        var sp = g.Ref(blend, "spine");
        var supports = g.Refs(blend, "surface");
        var support = side < supports.Count ? supports[side] : null;
        if (sp == null || support == null) return _ => null;
        Curve spine;
        Func<Vec3, Vec3>? touch;
        try { spine = MakeCurve(g, sp); touch = SupportContact(g, support); }
        catch (Exception err)
        {
            Diagnostics.Report($"SLDPRT: blend contact for spine {sp.Id} failed", err);
            return _ => null;
        }
        if (touch == null) return _ => null;
        return q => touch(spine.Eval(spine.Param(q)));
    }

    /// <summary>The stored polyline of an intersection curve, from its start to end limit.</summary>
    public static List<Vec3> IntersectionPoints(Graph g, XtNode n)
    {
        var chart = g.Ref(n, "chart");
        var pts = new List<Vec3>();
        if (chart != null && chart["hvec"] is object?[] hv)
            foreach (var item in hv)
                if (item is double[] p && p.All(double.IsFinite)) pts.Add(new Vec3(p[0], p[1], p[2]));
        Vec3? Lim(string field)
        {
            var node = g.Ref(n, field);
            if (node == null) return null;
            var h = node["hvec"];
            double[]? first = null;
            if (h is object?[] arr && arr.Length > 0 && arr[0] is double[] a) first = a;
            if (first == null || first.Length != 3) return null;
            return new Vec3(first[0], first[1], first[2]);
        }
        var s = Lim("start");
        var e = Lim("end");
        if (s != null && (pts.Count == 0 || Vec.Dist(s.Value, pts[0]) > 1e-12)) pts.Insert(0, s.Value);
        if (e != null && Vec.Dist(e.Value, pts[^1]) > 1e-12) pts.Add(e.Value);
        if (pts.Count < 2) throw new GeomError("Intersection curve without points");
        return pts;
    }

    // ---- surfaces ----

    /// <summary>Gauss-Newton closest point on a parametric surface, from a seed.</summary>
    private static NewtonPoint NewtonProject(Func<double, double, (Vec3 P, Vec3 Pu, Vec3 Pv)> d, Vec3 p, double u0, double v0, Func<double, double, (double U, double V)>? clamp = null)
    {
        var u = u0;
        var v = v0;
        for (var k = 0; k < 40; k++)
        {
            var (S, Su, Sv) = d(u, v);
            var r = Vec.Sub(S, p);
            var a = Vec.Dot(Su, Su);
            var b = Vec.Dot(Su, Sv);
            var c = Vec.Dot(Sv, Sv);
            var ru = Vec.Dot(r, Su);
            var rv = Vec.Dot(r, Sv);
            var det = a * c - b * b;
            if (!(Math.Abs(det) > 1e-300)) break;
            var du = -(c * ru - b * rv) / det;
            var dv = -(a * rv - b * ru) / det;
            // Keep steps bounded so a poor seed cannot fly off the patch.
            var stepLen = double.Hypot(du * Math.Sqrt(a), dv * Math.Sqrt(c));
            var lim = Math.Max(Vec.Len(r), 1e-12) * 2;
            if (stepLen > lim) { du *= lim / stepLen; dv *= lim / stepLen; }
            var nu = u + du;
            var nv = v + dv;
            if (clamp != null) (nu, nv) = clamp(nu, nv);
            var moved = Math.Abs(nu - u) + Math.Abs(nv - v);
            u = nu; v = nv;
            if (moved < 1e-15 * (1 + Math.Abs(u) + Math.Abs(v))) break;
        }
        var (S2, Su2, Sv2) = d(u, v);
        // Converged when the offset to p is normal to the surface.
        var r2 = Vec.Sub(S2, p);
        var lr = Vec.Len(r2);
        var ok = lr < 1e-12 || (Math.Abs(Vec.Dot(r2, Su2)) <= 1e-8 * lr * Vec.Len(Su2) && Math.Abs(Vec.Dot(r2, Sv2)) <= 1e-8 * lr * Vec.Len(Sv2));
        return new NewtonPoint(u, v, S2, Unit(Vec.Cross(Su2, Sv2)), ok);
    }

    /// <summary>Projection seeded from the nearest point of a parameter grid.</summary>
    private static Func<Vec3, (double U, double V)?, NewtonPoint> GridProject(Func<double, double, (Vec3 P, Vec3 Pu, Vec3 Pv)> d, double u0, double u1, double v0, double v1, int n = 16, Func<double, double, (double U, double V)>? clamp = null)
    {
        List<(double U, double V, Vec3 P)>? grid = null;
        return (p, seed) =>
        {
            if (seed != null)
            {
                var r = NewtonProject(d, p, seed.Value.U, seed.Value.V, clamp);
                if (r.Ok) return r;
            }
            if (grid == null)
            {
                grid = new List<(double U, double V, Vec3 P)>();
                for (var k = 0; k < (n + 1) * (n + 1); k++)
                {
                    var u = u0 + ((u1 - u0) * (k % (n + 1))) / n;
                    var v = v0 + ((v1 - v0) * (k / (n + 1))) / n;
                    grid.Add((u, v, d(u, v).P));
                }
            }
            // Newton from the three nearest grid points.
            var near = new List<((double U, double V, Vec3 P) Q, double D)>();
            foreach (var q in grid)
            {
                var dq = Vec.Dist(q.P, p);
                if (near.Count < 3 || dq < near[2].D)
                {
                    near.Add((q, dq));
                    var sorted = near.OrderBy(x => x.D).ToList();
                    near.Clear();
                    near.AddRange(sorted);
                    if (near.Count > 3) near.RemoveAt(near.Count - 1);
                }
            }
            NewtonPoint? best = null;
            foreach (var (q, _) in near)
            {
                var r = NewtonProject(d, p, q.U, q.V, clamp);
                if (best == null || Vec.Dist(r.P, p) < Vec.Dist(best.Value.P, p)) best = r;
            }
            return best!.Value;
        };
    }

    private static (Vec3 Z, Vec3 X, Vec3 Y) Frame(XtNode n, string zField)
    {
        var z = Vec.Normalize(XtValues.Vec(n, zField));
        var x = Vec.Normalize(XtValues.Vec(n, "x_axis"));
        return (z, x, Vec.Cross(z, x));
    }

    public static Surface MakeSurface(Graph g, XtNode n)
    {
        var name = n.Name;
        switch (name)
        {
            case "PLANE":
            {
                var p = XtValues.Vec(n, "pvec");
                var (z, x, y) = Frame(n, "normal");
                (Vec3 P, Vec3 Pu, Vec3 Pv) D(double u, double v) => (Vec.Add(p, Vec.Add(Vec.Scale(x, u), Vec.Scale(y, v))), x, y);
                return new DelegateSurface
                {
                    Name = name,
                    DFn = D,
                    EvalFn = (u, v) => D(u, v).P,
                    ProjectFn = (q, seed) =>
                    {
                        var r = Vec.Sub(q, p);
                        var u = Vec.Dot(r, x);
                        var v = Vec.Dot(r, y);
                        return new SurfacePoint(u, v, D(u, v).P, z);
                    },
                };
            }
            case "CYLINDER":
            case "CONE":
            {
                var p = XtValues.Vec(n, "pvec");
                var (a, x, y) = Frame(n, "axis");
                var r = XtValues.Num(n, "radius");
                var tan = name == "CONE" ? XtValues.Num(n, "sin_half_angle") / XtValues.Num(n, "cos_half_angle") : 0;
                (Vec3 P, Vec3 Pu, Vec3 Pv) D(double u, double v)
                {
                    var c = Math.Cos(u);
                    var s = Math.Sin(u);
                    var rad = r + v * tan;
                    var dir = Vec.Add(Vec.Scale(x, c), Vec.Scale(y, s));
                    return (Vec.Add(p, Vec.Add(Vec.Scale(dir, rad), Vec.Scale(a, v))),
                        Vec.Scale(Vec.Add(Vec.Scale(x, -s), Vec.Scale(y, c)), rad),
                        Vec.Add(Vec.Scale(dir, tan), a));
                }
                SurfacePoint Proj(Vec3 q, (double U, double V)? seed)
                {
                    var w = Vec.Sub(q, p);
                    var u0 = Math.Atan2(Vec.Dot(w, y), Vec.Dot(w, x));
                    if (!Truthy(tan))
                    {
                        var vv = Vec.Dot(w, a);
                        return new SurfacePoint(u0, vv, D(u0, vv).P, Vec.Add(Vec.Scale(x, Math.Cos(u0)), Vec.Scale(y, Math.Sin(u0))));
                    }
                    var nr = NewtonProject(D, q, u0, seed?.V ?? Vec.Dot(w, a));
                    return new SurfacePoint(nr.U, nr.V, nr.P, nr.N);
                }
                return new DelegateSurface { Name = name, DFn = D, EvalFn = (u, v) => D(u, v).P, ProjectFn = Proj };
            }
            case "SPHERE":
            {
                var c = XtValues.Vec(n, "centre");
                var (a, x, y) = Frame(n, "axis");
                var r = XtValues.Num(n, "radius");
                (Vec3 P, Vec3 Pu, Vec3 Pv) D(double u, double v)
                {
                    var cu = Math.Cos(u);
                    var su = Math.Sin(u);
                    var cv = Math.Cos(v);
                    var sv = Math.Sin(v);
                    var dir = Vec.Add(Vec.Scale(x, cu), Vec.Scale(y, su));
                    return (
                        Vec.Add(c, Vec.Scale(Vec.Add(Vec.Scale(dir, cv), Vec.Scale(a, sv)), r)),
                        Vec.Scale(Vec.Add(Vec.Scale(x, -su), Vec.Scale(y, cu)), r * cv),
                        Vec.Scale(Vec.Add(Vec.Scale(dir, -sv), Vec.Scale(a, cv)), r));
                }
                return new DelegateSurface
                {
                    Name = name,
                    DFn = D,
                    EvalFn = (u, v) => D(u, v).P,
                    ProjectFn = (q, seed) =>
                    {
                        var w = Vec.Sub(q, c);
                        var u = Math.Atan2(Vec.Dot(w, y), Vec.Dot(w, x));
                        var v = Math.Atan2(Vec.Dot(w, a), double.Hypot(Vec.Dot(w, x), Vec.Dot(w, y)));
                        var pt = D(u, v).P;
                        return new SurfacePoint(u, v, pt, Unit(Vec.Sub(pt, c)));
                    },
                };
            }
            case "TORUS":
            {
                var c = XtValues.Vec(n, "centre");
                var (a, x, y) = Frame(n, "axis");
                var R = XtValues.Num(n, "major_radius");
                var r = XtValues.Num(n, "minor_radius");
                (Vec3 P, Vec3 Pu, Vec3 Pv) D(double u, double v)
                {
                    var cu = Math.Cos(u);
                    var su = Math.Sin(u);
                    var cv = Math.Cos(v);
                    var sv = Math.Sin(v);
                    var dir = Vec.Add(Vec.Scale(x, cu), Vec.Scale(y, su));
                    return (
                        Vec.Add(c, Vec.Add(Vec.Scale(dir, R + r * cv), Vec.Scale(a, r * sv))),
                        Vec.Scale(Vec.Add(Vec.Scale(x, -su), Vec.Scale(y, cu)), R + r * cv),
                        Vec.Add(Vec.Scale(dir, -r * sv), Vec.Scale(a, r * cv)));
                }
                return new DelegateSurface
                {
                    Name = name,
                    DFn = D,
                    EvalFn = (u, v) => D(u, v).P,
                    ProjectFn = (q, seed) =>
                    {
                        var w = Vec.Sub(q, c);
                        var u = Math.Atan2(Vec.Dot(w, y), Vec.Dot(w, x));
                        var dir = Vec.Add(Vec.Scale(x, Math.Cos(u)), Vec.Scale(y, Math.Sin(u)));
                        var v = Math.Atan2(Vec.Dot(w, a), Vec.Dot(w, dir) - R);
                        var pt = D(u, v).P;
                        return new SurfacePoint(u, v, pt, Unit(Vec.Sub(pt, Vec.Add(c, Vec.Scale(dir, R)))));
                    },
                };
            }
            case "B_SURFACE":
                return NurbsSurfaceOf(NurbsSurface(g, n));
            case "SWEPT_SURF":
            {
                var sec = g.Ref(n, "section");
                if (sec == null) throw new GeomError("Swept surface without section");
                var c = MakeCurve(g, sec);
                var dir = XtValues.Vec(n, "sweep");
                var h = 1e-7 * (c.Range.HasValue ? c.Range.Value.Hi - c.Range.Value.Lo : 1);
                (Vec3 P, Vec3 Pu, Vec3 Pv) D(double u, double v)
                {
                    var P = c.Eval(u);
                    return (Vec.Add(P, Vec.Scale(dir, v)), Vec.Scale(Vec.Sub(c.Eval(u + h), c.Eval(u - h)), 1 / (2 * h)), dir);
                }
                return new DelegateSurface
                {
                    Name = name,
                    DFn = D,
                    EvalFn = (u, v) => D(u, v).P,
                    ProjectFn = (q, seed) =>
                    {
                        var du = Vec.Normalize(dir);
                        var u = seed?.U ?? c.Param(Vec.Sub(q, Vec.Scale(du, Vec.Dot(q, du))));
                        var baseP = c.Eval(u);
                        var nr = NewtonProject(D, q, u, Vec.Dot(Vec.Sub(q, baseP), dir) / Vec.Dot(dir, dir));
                        return new SurfacePoint(nr.U, nr.V, nr.P, nr.N);
                    },
                };
            }
            case "SPUN_SURF":
            {
                var prof = g.Ref(n, "profile");
                if (prof == null) throw new GeomError("Spun surface without profile");
                var c = MakeCurve(g, prof);
                var baseP = XtValues.Vec(n, "base");
                var a = Vec.Normalize(XtValues.Vec(n, "axis"));
                Vec3 Rot(Vec3 q, double ang)
                {
                    var w = Vec.Sub(q, baseP);
                    var along = Vec.Scale(a, Vec.Dot(w, a));
                    var perp = Vec.Sub(w, along);
                    return Vec.Add(baseP, Vec.Add(along, Vec.Add(Vec.Scale(perp, Math.Cos(ang)), Vec.Scale(Vec.Cross(a, perp), Math.Sin(ang)))));
                }
                var h = 1e-7 * (c.Range.HasValue ? c.Range.Value.Hi - c.Range.Value.Lo : 1);
                // u: profile parameter, v: rotation angle.
                (Vec3 P, Vec3 Pu, Vec3 Pv) D(double u, double v)
                {
                    var P = Rot(c.Eval(u), v);
                    var Pu = Vec.Scale(Vec.Sub(Rot(c.Eval(u + h), v), Rot(c.Eval(u - h), v)), 1 / (2 * h));
                    return (P, Pu, Vec.Cross(a, Vec.Sub(P, baseP)));
                }
                return new DelegateSurface
                {
                    Name = name,
                    DFn = D,
                    EvalFn = (u, v) => D(u, v).P,
                    ProjectFn = (q, seed) =>
                    {
                        // Rotate q into the profile's half-plane, find the profile parameter, then refine.
                        var p0 = c.Eval(c.Range.HasValue ? (c.Range.Value.Lo + c.Range.Value.Hi) / 2 : 0);
                        var w0 = Vec.Sub(p0, baseP);
                        var x0 = Unit(Vec.Sub(w0, Vec.Scale(a, Vec.Dot(w0, a))));
                        var wq = Vec.Sub(q, baseP);
                        var xq = Vec.Sub(wq, Vec.Scale(a, Vec.Dot(wq, a)));
                        var ang = Math.Atan2(Vec.Dot(Vec.Cross(x0, xq), a), Vec.Dot(x0, xq));
                        var u = c.Param(Rot(q, -ang));
                        var nr = NewtonProject(D, q, u, ang);
                        return new SurfacePoint(nr.U, nr.V, nr.P, nr.N);
                    },
                };
            }
            case "OFFSET_SURF":
            {
                var bn = g.Ref(n, "surface");
                if (bn == null) throw new GeomError("Offset surface without base");
                var b = MakeSurface(g, bn);
                var o = XtValues.Num(n, "offset") * XtValues.Sign(bn);
                var h = 1e-6;
                Vec3 At(double u, double v)
                {
                    var (P, Pu, Pv) = b.D(u, v);
                    return Vec.Add(P, Vec.Scale(Unit(Vec.Cross(Pu, Pv)), o));
                }
                (Vec3 P, Vec3 Pu, Vec3 Pv) D(double u, double v) => (
                    At(u, v),
                    Vec.Scale(Vec.Sub(At(u + h, v), At(u - h, v)), 1 / (2 * h)),
                    Vec.Scale(Vec.Sub(At(u, v + h), At(u, v - h)), 1 / (2 * h)));
                return new DelegateSurface
                {
                    Name = name,
                    EvalFn = At,
                    DFn = D,
                    ProjectFn = (q, seed) =>
                    {
                        var r = b.Project(q);
                        var nr = NewtonProject(D, q, r.U, r.V);
                        return new SurfacePoint(nr.U, nr.V, nr.P, nr.N);
                    },
                };
            }
        }
        throw new GeomError($"Unsupported surface {name}");
    }

    public static Surface NurbsSurfaceOf(NurbsSurf s, string name = "B_SURFACE")
    {
        var u0 = s.Uk[s.Du];
        var u1 = s.Uk[s.Nu];
        var v0 = s.Vk[s.Dv];
        var v1 = s.Vk[s.Nv];
        (double U, double V) Clamp(double u, double v) => (Math.Min(u1, Math.Max(u0, u)), Math.Min(v1, Math.Max(v0, v)));
        (Vec3 P, Vec3 Pu, Vec3 Pv) D(double u, double v) => NurbsSurfEval(s, u, v);
        var proj = GridProject(D, u0, u1, v0, v1, Math.Min(48, 4 * Math.Max(s.Nu, s.Nv)), Clamp);
        return new DelegateSurface
        {
            Name = name,
            DFn = D,
            EvalFn = (u, v) => D(u, v).P,
            ProjectFn = (p, seed) =>
            {
                var r = proj(p, seed);
                return new SurfacePoint(r.U, r.V, r.P, r.N);
            },
        };
    }

    /// <summary>Point on the intersection of two surfaces nearest to q.</summary>
    public static Vec3 OnBoth(Surface a, Surface b, Vec3 q)
    {
        var x = q;
        (double U, double V)? sa = null, sb = null;
        for (var k = 0; k < 12; k++)
        {
            var pa = a.Project(x, sa);
            var pb = b.Project(x, sb);
            sa = (pa.U, pa.V);
            sb = (pb.U, pb.V);
            var da = Vec.Dot(pa.N, Vec.Sub(x, pa.P));
            var db = Vec.Dot(pb.N, Vec.Sub(x, pb.P));
            if (Math.Abs(da) + Math.Abs(db) < 1e-13) break;
            var c = Vec.Dot(pa.N, pb.N);
            if (1 - Math.Abs(c) < 1e-6) { x = Vec.Scale(Vec.Add(pa.P, pb.P), 0.5); continue; }
            // Move within span(na, nb) so both signed distances vanish.
            var s = -da;
            var t = -db;
            var det = 1 - c * c;
            var alpha = (s - c * t) / det;
            var beta = (t - c * s) / det;
            x = Vec.Add(x, Vec.Add(Vec.Scale(pa.N, alpha), Vec.Scale(pb.N, beta)));
        }
        return x;
    }
}
