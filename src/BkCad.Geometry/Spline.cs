// Ported from reference/everything/src/cad/src/core/geom/spline.js (AGPL-3.0-only).
//
// B-spline evaluation, construction and splitting. A spline entity has
// Degree, flat control points Ctrl and a clamped knot vector Knots
// (length = Ctrl.Count/2 + Degree + 1). The parameter domain is
// [Knots[Degree], Knots[nCtrl]].

using BkCad.Core;

namespace BkCad.Geometry;

/// <summary>Spline geometry result: { degree, ctrl, knots }.</summary>
public sealed record SplineGeom(int Degree, List<double> Ctrl, List<double> Knots);

public static class Spline
{
    /// <summary>Effective degree (never more than control points - 1).</summary>
    public static int DegreeOf(SplineEntity s)
    {
        var nc = s.Ctrl.Count >> 1;
        var d = s.Degree is 0 ? 3 : s.Degree;
        return Math.Max(1, Math.Min(d, nc - 1));
    }

    private static int DegreeOf(SplineGeom s)
    {
        var nc = s.Ctrl.Count >> 1;
        var d = s.Degree is 0 ? 3 : s.Degree;
        return Math.Max(1, Math.Min(d, nc - 1));
    }

    /// <summary>Clamped uniform knot vector for nc control points and degree p.</summary>
    public static List<double> ClampedUniformKnots(int nc, int p)
    {
        var knots = new List<double>(nc + p + 1);
        var inner = nc - p;
        for (var i = 0; i <= p; i++) knots.Add(0);
        for (var i = 1; i < inner; i++) knots.Add((double)i / inner);
        for (var i = 0; i <= p; i++) knots.Add(1);
        return knots;
    }

    /// <summary>Knot vector of s, rebuilt as clamped uniform when missing or inconsistent.</summary>
    private static List<double> KnotsOf(SplineEntity s, int p)
    {
        var nc = s.Ctrl.Count >> 1;
        var k = s.Knots;
        if (k.Count == nc + p + 1) return k;
        return ClampedUniformKnots(nc, p);
    }

    private static List<double> KnotsOf(SplineGeom s, int p)
    {
        var nc = s.Ctrl.Count >> 1;
        var k = s.Knots;
        if (k.Count == nc + p + 1) return k;
        return ClampedUniformKnots(nc, p);
    }

    /// <summary>Parameter domain [u0, u1] of a spline.</summary>
    public static (double U0, double U1) Domain(SplineEntity s)
    {
        var nc = s.Ctrl.Count >> 1;
        if (nc < 2) return (0, 0);
        var p = DegreeOf(s);
        var u = KnotsOf(s, p);
        return (u[p], u[nc]);
    }

    /// <summary>Distinct knot values bounding the non-empty spans, in increasing order.</summary>
    public static List<double> Breaks(SplineEntity s)
    {
        var nc = s.Ctrl.Count >> 1;
        if (nc < 2) return new List<double>();
        var p = DegreeOf(s);
        var u = KnotsOf(s, p);
        var output = new List<double> { u[p] };
        for (var k = p + 1; k <= nc; k++)
            if (u[k] > output[^1]) output.Add(u[k]);
        return output;
    }

    /// <summary>Knot span index k with U[k] &lt;= u &lt; U[k + 1], restricted to [p, nc - 1].</summary>
    private static int FindSpan(int nc, int p, double u, IReadOnlyList<double> uKnots)
    {
        if (u >= uKnots[nc])
        {
            var k = nc - 1;
            while (k > p && uKnots[k] >= uKnots[nc]) k--;
            return k;
        }
        if (u <= uKnots[p])
        {
            var k = p;
            while (k < nc - 1 && uKnots[k + 1] <= uKnots[p]) k++;
            return k;
        }
        var lo = p;
        var hi = nc;
        while (hi - lo > 1)
        {
            var mid = (lo + hi) >> 1;
            if (u < uKnots[mid]) hi = mid;
            else lo = mid;
        }
        return lo;
    }

    /// <summary>
    /// Evaluate a spline at parameter t (clamped to the domain) by de Boor's
    /// algorithm; returns the point and its derivative.
    /// </summary>
    public static (Pt P, Pt D) EvalFull(SplineEntity s, double t)
        => EvalFull(s.Ctrl, KnotsOf(s, DegreeOf(s)), DegreeOf(s), t);

    private static (Pt P, Pt D) EvalFull(SplineGeom s, double t)
        => EvalFull(s.Ctrl, KnotsOf(s, DegreeOf(s)), DegreeOf(s), t);

    private static (Pt P, Pt D) EvalFull(IReadOnlyList<double> ctrl, IReadOnlyList<double> knotVec, int p, double t)
    {
        var nc = ctrl.Count >> 1;
        if (nc == 0) return (Pt.Origin, Pt.Origin);
        if (nc == 1) return (new Pt(ctrl[0], ctrl[1]), Pt.Origin);
        var u = knotVec;
        var ut = t < u[p] ? u[p] : t > u[nc] ? u[nc] : t;
        var k = FindSpan(nc, p, ut, u);
        var d = new double[2 * (p + 1)];
        for (var j = 0; j <= p; j++)
        {
            var i = k - p + j;
            d[2 * j] = ctrl[2 * i];
            d[2 * j + 1] = ctrl[2 * i + 1];
        }
        double tx = 0, ty = 0;
        for (var r = 1; r <= p; r++)
        {
            if (r == p)
            {
                var den = u[k + 1] - u[k];
                var f = den > 0 ? p / den : 0;
                tx = (d[2 * p] - d[2 * p - 2]) * f;
                ty = (d[2 * p + 1] - d[2 * p - 1]) * f;
            }
            for (var j = p; j >= r; j--)
            {
                var i = k - p + j;
                var den = u[i + p - r + 1] - u[i];
                var a = den > 0 ? (ut - u[i]) / den : 0;
                d[2 * j] = (1 - a) * d[2 * j - 2] + a * d[2 * j];
                d[2 * j + 1] = (1 - a) * d[2 * j - 1] + a * d[2 * j + 1];
            }
        }
        if (p == 0) return (new Pt(d[0], d[1]), Pt.Origin);
        return (new Pt(d[2 * p], d[2 * p + 1]), new Pt(tx, ty));
    }

    /// <summary>Point on a spline at parameter t.</summary>
    public static Pt Eval(SplineEntity s, double t) => EvalFull(s, t).P;

    /// <summary>Values of the p + 1 nonzero basis functions at u in span k.</summary>
    private static double[] BasisFuns(int k, double u, int p, IReadOnlyList<double> uKnots, double[]? n)
    {
        n ??= new double[p + 1];
        var left = new double[p + 1];
        var right = new double[p + 1];
        n[0] = 1;
        for (var j = 1; j <= p; j++)
        {
            left[j] = u - uKnots[k + 1 - j];
            right[j] = uKnots[k + j] - u;
            double saved = 0;
            for (var r = 0; r < j; r++)
            {
                var den = right[r + 1] + left[j - r];
                var tmp = den != 0 ? n[r] / den : 0;
                n[r] = saved + right[r + 1] * tmp;
                saved = left[j - r] * tmp;
            }
            n[j] = saved;
        }
        return n;
    }

    /// <summary>Remove consecutive duplicate points from a flat [x, y, ...] list.</summary>
    private static List<double> DedupeFlat(IReadOnlyList<double> pts)
    {
        double scale = 0;
        for (var i = 0; i < pts.Count; i++) scale = Math.Max(scale, Math.Abs(pts[i]));
        var tol = 1e-12 * Math.Max(1, scale);
        var output = new List<double>();
        for (var i = 0; i + 1 < pts.Count; i += 2)
        {
            var n = output.Count;
            if (n > 0 && Math.Abs(output[n - 2] - pts[i]) <= tol && Math.Abs(output[n - 1] - pts[i + 1]) <= tol) continue;
            output.Add(pts[i]);
            output.Add(pts[i + 1]);
        }
        return output;
    }

    /// <summary>
    /// Cubic spline through fit points the way AutoCAD builds it: global C2
    /// interpolation with chord-length parameters, interior knots at the fit
    /// points and, unless end tangents are given, zero curvature at the ends.
    /// </summary>
    public static SplineGeom? FromFitPoints(IReadOnlyList<double> fit, bool closed = false,
        double[]? startTan = null, double[]? endTan = null)
    {
        var q = DedupeFlat(fit);
        if (closed && q.Count >= 6)
        {
            var n0 = q.Count;
            if (Math.Abs(q[n0 - 2] - q[0]) + Math.Abs(q[n0 - 1] - q[1]) > 0) { q.Add(q[0]); q.Add(q[1]); }
        }
        var n = (q.Count >> 1) - 1;
        if (n < 1) return null;
        // Chord-length parameters.
        var u = new double[n + 1];
        for (var i = 1; i <= n; i++) u[i] = u[i - 1] + Math.Sqrt(Vec.Dist2(q[2 * i - 2], q[2 * i - 1], q[2 * i], q[2 * i + 1]));
        var total = u[n];
        var geomKnots = new List<double> { 0, 0, 0, 0 };
        for (var i = 1; i < n; i++) geomKnots.Add(u[i] / total);
        geomKnots.AddRange([1, 1, 1, 1]);
        // End derivatives with respect to the normalized parameter.
        double[]? Tan(double[]? t) => t != null && (t[0] != 0 || t[1] != 0) ? [t[0] * total, t[1] * total] : null;
        var d0 = Tan(startTan);
        var d1 = Tan(endTan);
        if (closed && n >= 3 && d0 == null && d1 == null)
        {
            var h = u[1] + u[n] - u[n - 1];
            d0 = [(q[2] - q[2 * n - 2]) / h * total, (q[3] - q[2 * n - 1]) / h * total];
            d1 = d0;
        }
        // Tridiagonal system for control points 1..n+1 (0 and n+2 are the ends):
        // a fixed end derivative, or zero second derivative, then one row per
        // interior fit point.
        var m = n + 1;
        var sub = new double[m];
        var dia = new double[m];
        var sup = new double[m];
        var rx = new double[m];
        var ry = new double[m];
        var a = geomKnots[4];
        var b = geomKnots[5];
        if (d0 != null)
        {
            dia[0] = 1;
            rx[0] = q[0] + a / 3 * d0[0];
            ry[0] = q[1] + a / 3 * d0[1];
        }
        else
        {
            dia[0] = 1 / a + 1 / b;
            sup[0] = -1 / b;
            rx[0] = q[0] / a;
            ry[0] = q[1] / a;
        }
        for (var k = 1; k < n; k++)
        {
            var nBasis = BasisFuns(k + 3, geomKnots[k + 3], 3, geomKnots, null);
            sub[k] = nBasis[0];
            dia[k] = nBasis[1];
            sup[k] = nBasis[2];
            rx[k] = q[2 * k];
            ry[k] = q[2 * k + 1];
        }
        var l = geomKnots.Count;
        var c = 1 - geomKnots[l - 5];
        var dd = 1 - geomKnots[l - 6];
        if (d1 != null)
        {
            dia[n] = 1;
            rx[n] = q[2 * n] - c / 3 * d1[0];
            ry[n] = q[2 * n + 1] - c / 3 * d1[1];
        }
        else
        {
            dia[n] = 1 / c + 1 / dd;
            sub[n] = -1 / dd;
            rx[n] = q[2 * n] / c;
            ry[n] = q[2 * n + 1] / c;
        }
        // Thomas algorithm.
        for (var j = 1; j < m; j++)
        {
            var w = sub[j] / dia[j - 1];
            dia[j] -= w * sup[j - 1];
            rx[j] -= w * rx[j - 1];
            ry[j] -= w * ry[j - 1];
        }
        rx[m - 1] /= dia[m - 1];
        ry[m - 1] /= dia[m - 1];
        for (var j = m - 2; j >= 0; j--)
        {
            rx[j] = (rx[j] - sup[j] * rx[j + 1]) / dia[j];
            ry[j] = (ry[j] - sup[j] * ry[j + 1]) / dia[j];
        }
        var ctrl = new List<double> { q[0], q[1] };
        for (var j = 0; j < m; j++) { ctrl.Add(rx[j]); ctrl.Add(ry[j]); }
        ctrl.Add(q[2 * n]);
        ctrl.Add(q[2 * n + 1]);
        return new SplineGeom(3, ctrl, geomKnots);
    }

    /// <summary>
    /// Rebuild fit-point spline ent through new fit points, keeping the end
    /// tangents the curve was built with.
    /// </summary>
    public static SplineGeom? Refit(SplineEntity ent, IReadOnlyList<double> fit)
    {
        var closed = ent.Closed;
        var c = ent.Ctrl;
        var k = ent.Knots;
        var n = c.Count >> 1;
        double[]? st = null;
        double[]? et = null;
        var free = FromFitPoints(ent.Fit, closed);
        if (free != null && ent.Degree == 3 && k.Count == n + 4 && k[0] == 0 && k[^1] == 1)
        {
            // tolerance relative to the curve's size: files round control points
            double x0 = double.PositiveInfinity, x1 = double.NegativeInfinity;
            double y0 = double.PositiveInfinity, y1 = double.NegativeInfinity;
            for (var i = 0; i < c.Count; i += 2)
            {
                x0 = Math.Min(x0, c[i]); x1 = Math.Max(x1, c[i]);
                y0 = Math.Min(y0, c[i + 1]); y1 = Math.Max(y1, c[i + 1]);
            }
            var tol = 1e-6 * Math.Max(x1 - x0, y1 - y0);
            var same = free.Ctrl.Count == c.Count && free.Ctrl.Zip(c).All(p => Math.Abs(p.First - p.Second) <= tol);
            var a = k[4];
            var b = 1 - k[^5];
            if (!same && n >= 4 && a > 0 && b > 0)
            {
                // derivative 3 (P1 - P0) / a per unit of the fit points' chord length
                var f = 3 / ChordLength(ent.Fit, closed);
                st = [(c[2] - c[0]) / a * f, (c[3] - c[1]) / a * f];
                et = [(c[2 * n - 2] - c[2 * n - 4]) / b * f, (c[2 * n - 1] - c[2 * n - 3]) / b * f];
            }
        }
        return FromFitPoints(fit, closed, st, et);
    }

    /// <summary>Total chord length of fit points as FromFitPoints measures it.</summary>
    private static double ChordLength(IReadOnlyList<double> fit, bool closed)
    {
        var q = DedupeFlat(fit);
        var m = q.Count;
        if (closed && m >= 6 && (q[m - 2] != q[0] || q[m - 1] != q[1])) { q.Add(q[0]); q.Add(q[1]); }
        double t = 0;
        for (var i = 2; i < q.Count; i += 2) t += Math.Sqrt(Vec.Dist2(q[i - 2], q[i - 1], q[i], q[i + 1]));
        return t;
    }

    /// <summary>Spline from control points with clamped uniform knots.</summary>
    public static SplineGeom FromControlPoints(IReadOnlyList<double> ctrl, int degree = 3)
    {
        var nc = ctrl.Count >> 1;
        var d = degree is 0 ? 3 : degree;
        var p = Math.Max(1, Math.Min(d, nc - 1));
        return new SplineGeom(p, ctrl.ToList(), nc >= 2 ? ClampedUniformKnots(nc, p) : new List<double>());
    }

    /// <summary>
    /// Sample a spline adaptively so the chord deviation stays within tol.
    /// Returns flat points and their parameters.
    /// </summary>
    public static (List<double> Pts, List<double> Us) Sample(SplineEntity s, double tol)
    {
        var ctrl = s.Ctrl;
        var nc = ctrl.Count >> 1;
        var pts = new List<double>();
        var us = new List<double>();
        if (nc < 2)
        {
            if (nc == 1) { pts.Add(ctrl[0]); pts.Add(ctrl[1]); us.Add(0); }
            return (pts, us);
        }
        var p = DegreeOf(s);
        var uKnots = KnotsOf(s, p);
        if (!(tol > 0))
        {
            double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
            double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
            for (var i = 0; i < ctrl.Count; i += 2)
            {
                x0 = Math.Min(x0, ctrl[i]); x1 = Math.Max(x1, ctrl[i]);
                y0 = Math.Min(y0, ctrl[i + 1]); y1 = Math.Max(y1, ctrl[i + 1]);
            }
            tol = Math.Max(x1 - x0, y1 - y0) * 1e-3;
            if (tol == 0) tol = 1e-6;
        }
        const int maxPts = 65536;
        var first = EvalFull(s, uKnots[p]);
        pts.Add(first.P.X);
        pts.Add(first.P.Y);
        us.Add(uKnots[p]);
        if (p == 1)
        {
            for (var k = p + 1; k <= nc; k++)
            {
                if (uKnots[k] <= uKnots[k - 1]) continue;
                var q = EvalFull(s, uKnots[k]);
                pts.Add(q.P.X);
                pts.Add(q.P.Y);
                us.Add(uKnots[k]);
            }
            return (pts, us);
        }
        void Sub(double ua, double ax, double ay, double ub, double bx, double by, int depth)
        {
            var um = (ua + ub) / 2;
            var m = EvalFull(s, um).P;
            var cx = bx - ax;
            var cy = by - ay;
            var cl = Math.Sqrt(cx * cx + cy * cy);
            var dev = cl > 0 ? Math.Abs(cx * (m.Y - ay) - cy * (m.X - ax)) / cl : Math.Sqrt(Vec.Dist2(m.X, m.Y, ax, ay));
            if (depth < 18 && dev > tol && pts.Count < 2 * maxPts)
            {
                Sub(ua, ax, ay, um, m.X, m.Y, depth + 1);
                Sub(um, m.X, m.Y, ub, bx, by, depth + 1);
            }
            else
            {
                pts.Add(bx);
                pts.Add(by);
                us.Add(ub);
            }
        }
        const int init = 4;
        for (var k = p; k < nc; k++)
        {
            var ua = uKnots[k];
            var ub = uKnots[k + 1];
            if (!(ub > ua)) continue;
            var px = pts[^2];
            var py = pts[^1];
            var pu = ua;
            for (var i = 1; i <= init; i++)
            {
                var uu = i == init ? ub : ua + (ub - ua) * i / init;
                var q = EvalFull(s, uu).P;
                Sub(pu, px, py, uu, q.X, q.Y, 0);
                px = q.X;
                py = q.Y;
                pu = uu;
            }
        }
        return (pts, us);
    }

    /// <summary>Flat [x, y, ...] polyline approximating a spline within tol.</summary>
    public static List<double> Tessellate(SplineEntity s, double tol) => Sample(s, tol).Pts;

    /// <summary>Insert knot u (domain interior) until its multiplicity is times more.</summary>
    private static List<double> InsertKnot(int p, List<double> knotVec, List<double> points, double u, int times)
    {
        var uKnots = knotVec;
        var pp = points;
        for (var r = 0; r < times; r++)
        {
            var nc = pp.Count >> 1;
            var k = FindSpan(nc, p, u, uKnots);
            var q = new double[pp.Count + 2];
            for (var i = 0; i <= k - p; i++)
            {
                q[2 * i] = pp[2 * i];
                q[2 * i + 1] = pp[2 * i + 1];
            }
            for (var i = k - p + 1; i <= k; i++)
            {
                var den = uKnots[i + p] - uKnots[i];
                var a = den > 0 ? (u - uKnots[i]) / den : 0;
                q[2 * i] = a * pp[2 * i] + (1 - a) * pp[2 * i - 2];
                q[2 * i + 1] = a * pp[2 * i + 1] + (1 - a) * pp[2 * i - 1];
            }
            for (var i = k + 1; i <= nc; i++)
            {
                q[2 * i] = pp[2 * i - 2];
                q[2 * i + 1] = pp[2 * i - 1];
            }
            uKnots.Insert(k + 1, u);
            pp = q.ToList();
        }
        return pp;
    }

    /// <summary>Split a spline at parameter u; a side that would be empty is null.</summary>
    public static (SplineGeom? Left, SplineGeom? Right) Split(SplineEntity s, double u)
    {
        var nc = s.Ctrl.Count >> 1;
        if (nc < 2) return (null, null);
        var p = DegreeOf(s);
        var uKnots = new List<double>(KnotsOf(s, p));
        double d0 = uKnots[p], d1 = uKnots[nc];
        var tol = 1e-12 * Math.Max(1, Math.Max(Math.Abs(d0), Math.Abs(d1)));
        var whole = new SplineGeom(p, s.Ctrl.ToList(), uKnots.ToList());
        if (u <= d0 + tol) return (null, whole);
        if (u >= d1 - tol) return (whole, null);
        var mult = uKnots.Count(k => Math.Abs(k - u) <= tol);
        var pPts = s.Ctrl.ToList();
        if (mult < p) pPts = InsertKnot(p, uKnots, pPts, u, p - mult);
        // First index f of u in the knot vector.
        var f = 0;
        while (f < uKnots.Count && !(Math.Abs(uKnots[f] - u) <= tol)) f++;
        var left = new SplineGeom(p, pPts.Take(2 * f).ToList(), uKnots.Take(f + p).Concat([u]).ToList());
        var right = new SplineGeom(p, pPts.Skip(2 * (f - 1)).ToList(), new List<double> { u }.Concat(uKnots.Skip(f)).ToList());
        return (left, right);
    }

    /// <summary>Part of a spline between parameters u0 &lt; u1, or null.</summary>
    public static SplineGeom? Sub(SplineEntity s, double u0, double u1)
    {
        if (!(u1 > u0)) return null;
        var (_, right) = Split(s, u0);
        if (right == null) return null;
        return SplitSplineGeom(right, u1).Left;
    }

    private static (SplineGeom? Left, SplineGeom? Right) SplitSplineGeom(SplineGeom s, double u)
    {
        // Same as Split but on a plain geometry record.
        var nc = s.Ctrl.Count >> 1;
        if (nc < 2) return (null, null);
        var p = DegreeOf(s);
        var uKnots = new List<double>(KnotsOf(s, p));
        double d0 = uKnots[p], d1 = uKnots[nc];
        var tol = 1e-12 * Math.Max(1, Math.Max(Math.Abs(d0), Math.Abs(d1)));
        var whole = new SplineGeom(p, s.Ctrl.ToList(), uKnots.ToList());
        if (u <= d0 + tol) return (null, whole);
        if (u >= d1 - tol) return (whole, null);
        var mult = uKnots.Count(k => Math.Abs(k - u) <= tol);
        var pPts = s.Ctrl.ToList();
        if (mult < p) pPts = InsertKnot(p, uKnots, pPts, u, p - mult);
        var f = 0;
        while (f < uKnots.Count && !(Math.Abs(uKnots[f] - u) <= tol)) f++;
        var left = new SplineGeom(p, pPts.Take(2 * f).ToList(), uKnots.Take(f + p).Concat([u]).ToList());
        var right = new SplineGeom(p, pPts.Skip(2 * (f - 1)).ToList(), new List<double> { u }.Concat(uKnots.Skip(f)).ToList());
        return (left, right);
    }

    /// <summary>Join spline b after a (b starts where a ends; same degree).</summary>
    public static SplineGeom Join(SplineGeom a, SplineGeom b)
    {
        var p = a.Degree;
        var aEnd = a.Knots[^1];
        var shift = aEnd - b.Knots[0];
        var knots = a.Knots.Take(a.Knots.Count - 1).ToList();
        for (var i = p + 1; i < b.Knots.Count; i++) knots.Add(b.Knots[i] + shift);
        return new SplineGeom(p, a.Ctrl.Concat(b.Ctrl.Skip(2)).ToList(), knots);
    }
}
