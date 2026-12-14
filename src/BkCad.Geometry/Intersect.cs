// Ported from reference/everything/src/cad/src/core/geom/intersect.js (AGPL-3.0-only).
//
// Intersections between primitives (see Prims.cs).
// Results carry Ta / Tb parameters on a / b:
//   seg  fraction along x1,y1 -> x2,y2 (0..1 unless extended)
//   inf  signed distance from (x, y) along the unit direction
//   arc  absolute angle a0 + offset (a0 .. a1 unless extended)
//   pl   curve parameter (ellipse parametric angle or spline knot parameter)
// Curve approximations (pl) are refined against the exact ellipse or spline,
// so intersections with them are accurate to machine precision in the usual
// transversal case.

using BkCad.Core;

namespace BkCad.Geometry;

public struct Hit
{
    public double X, Y, Ta, Tb;
}

public sealed class IntersectOpts
{
    /// <summary>Treat a seg as an infinite line, an arc as its full circle and a ray as a full line.</summary>
    public bool ExtA, ExtB;
    public double? Tol;
}

public static class Intersect
{
    /// <summary>Largest absolute coordinate or size of a primitive (for tolerances).</summary>
    public static double PrimScale(Prim p)
    {
        switch (p)
        {
            case SegPrim s:
                return Math.Max(Math.Max(Math.Abs(s.X1), Math.Abs(s.Y1)), Math.Max(Math.Abs(s.X2), Math.Abs(s.Y2)));
            case InfPrim inf:
                return Math.Max(Math.Abs(inf.X), Math.Abs(inf.Y));
            case ArcPrim a:
                return Math.Max(Math.Abs(a.Cx), Math.Abs(a.Cy)) + a.R;
            case PlPrim pl:
            {
                if (pl.CachedScale is { } cached) return cached;
                double m = 0;
                foreach (var v in pl.Pts) m = Math.Max(m, Math.Abs(v));
                pl.CachedScale = m;
                return m;
            }
            default:
                return 0;
        }
    }

    /// <summary>Extent of a primitive (0 for infinite lines).</summary>
    public static double PrimSize(Prim p)
    {
        switch (p)
        {
            case SegPrim s:
                return Math.Max(Math.Abs(s.X2 - s.X1), Math.Abs(s.Y2 - s.Y1));
            case ArcPrim a:
                return a.R;
            case PlPrim pl:
            {
                var b = PlBox(pl);
                return Math.Max(b.MaxX - b.MinX, b.MaxY - b.MinY);
            }
            default:
                return 0;
        }
    }

    /// <summary>
    /// Radius within which hits count as duplicates: 1e3 x the tolerance, but
    /// relative to the primitives' size so distinct hits on small curves far
    /// from the origin stay apart.
    /// </summary>
    public static double HitMergeTol(double tol, double size) =>
        Math.Max(tol, Math.Min(tol * 1e3, Vec.Eps * 1e3 * Math.Max(1, size)));

    /// <summary>Point and derivative of the exact curve behind a pl primitive.</summary>
    public static (Pt P, Pt D) CurveAt(Entity src, double u)
    {
        if (src is EllipseEntity e) return (Ellipse.Point(e, u), Ellipse.Deriv(e, u));
        return Spline.EvalFull((SplineEntity)src, u);
    }

    /// <summary>Line-like view of a seg or inf primitive: point, direction, parameter range.</summary>
    private sealed class LineView
    {
        public double Px, Py, Dx, Dy, Lo, Hi;
    }

    private static LineView LineOf(Prim p, bool ext)
    {
        if (p is SegPrim s)
            return new LineView { Px = s.X1, Py = s.Y1, Dx = s.X2 - s.X1, Dy = s.Y2 - s.Y1, Lo = ext ? double.NegativeInfinity : 0, Hi = ext ? double.PositiveInfinity : 1 };
        var inf = (InfPrim)p;
        return new LineView
        {
            Px = inf.X, Py = inf.Y, Dx = inf.Dx, Dy = inf.Dy,
            Lo = inf.Ray && !ext ? 0 : double.NegativeInfinity, Hi = double.PositiveInfinity,
        };
    }

    private static bool InRange(double t, double lo, double hi, double tolT) => t >= lo - tolT && t <= hi + tolT;

    private static void Hit(List<Hit> output, double x, double y, double ta, double tb, bool swap)
    {
        output.Add(swap ? new Hit { X = x, Y = y, Ta = tb, Tb = ta } : new Hit { X = x, Y = y, Ta = ta, Tb = tb });
    }

    private static void LineLine(LineView A, LineView B, double tol, List<Hit> output, bool swap)
    {
        var la = Math.Sqrt(A.Dx * A.Dx + A.Dy * A.Dy);
        var lb = Math.Sqrt(B.Dx * B.Dx + B.Dy * B.Dy);
        if (!(la > 0 && lb > 0)) return;
        var den = A.Dx * B.Dy - A.Dy * B.Dx;
        if (Math.Abs(den) <= 1e-12 * la * lb) return;
        var wx = B.Px - A.Px;
        var wy = B.Py - A.Py;
        var ta = (wx * B.Dy - wy * B.Dx) / den;
        var tb = (wx * A.Dy - wy * A.Dx) / den;
        if (!InRange(ta, A.Lo, A.Hi, tol / la) || !InRange(tb, B.Lo, B.Hi, tol / lb)) return;
        Hit(output, A.Px + A.Dx * ta, A.Py + A.Dy * ta, ta, tb, swap);
    }

    private static double ArcParam(ArcPrim c, double x, double y)
    {
        var ang = Math.Atan2(y - c.Cy, x - c.Cx);
        var sw = c.A1 - c.A0;
        return c.A0 + Vec.SweepOffset(ang, c.A0, sw);
    }

    private static bool OnArc(ArcPrim c, bool ext, double x, double y, double tol)
    {
        if (ext || c.Full) return true;
        var sw = c.A1 - c.A0;
        if (sw >= Vec.TwoPi) return true;
        return Vec.AngleInSweep(Math.Atan2(y - c.Cy, x - c.Cx), c.A0, sw, tol / c.R);
    }

    /// <summary>
    /// Tolerance for telling a tangent circle from a crossing one. It follows
    /// the circle's size and the rounding noise at its position, not its
    /// distance from the origin like `tol`: with that, far from the origin a
    /// line cutting well into a circle would count as tangent and give one
    /// hit for its two.
    /// </summary>
    private static double TangentTol(double tol, double r, double cx, double cy) =>
        Math.Min(tol, Math.Max(Vec.Eps * Math.Max(1, r), 64 * 2.220446049250313e-16 * (Math.Abs(cx) + Math.Abs(cy) + r)));

    private static void LineArc(LineView L, ArcPrim C, bool extC, double tol, List<Hit> output, bool swap)
    {
        var a = L.Dx * L.Dx + L.Dy * L.Dy;
        if (!(a > 0) || !(C.R > 0)) return;
        var fx = L.Px - C.Cx;
        var fy = L.Py - C.Cy;
        var t0 = -(fx * L.Dx + fy * L.Dy) / a;
        var qx = fx + t0 * L.Dx;
        var qy = fy + t0 * L.Dy;
        var d = Math.Sqrt(qx * qx + qy * qy);
        var r = C.R;
        if (d > r + tol) return;
        var la = Math.Sqrt(a);
        var tolT = tol / la;
        void Emit(double t)
        {
            if (!InRange(t, L.Lo, L.Hi, tolT)) return;
            var x = L.Px + L.Dx * t;
            var y = L.Py + L.Dy * t;
            if (!OnArc(C, extC, x, y, tol)) return;
            Hit(output, x, y, t, ArcParam(C, x, y), swap);
        }
        if (d >= r - TangentTol(tol, r, C.Cx, C.Cy))
        {
            Emit(t0);
            return;
        }
        var h = Math.Sqrt((r - d) * (r + d)) / la;
        Emit(t0 - h);
        Emit(t0 + h);
    }

    private static void ArcArc(ArcPrim A, ArcPrim B, bool extA, bool extB, double tol, List<Hit> output)
    {
        var dx = B.Cx - A.Cx;
        var dy = B.Cy - A.Cy;
        var d = Math.Sqrt(dx * dx + dy * dy);
        var tight = TangentTol(tol, Math.Max(A.R, B.R), A.Cx, A.Cy);
        if (d <= tight || !(A.R > 0) || !(B.R > 0)) return;
        var sum = A.R + B.R;
        var diff = Math.Abs(A.R - B.R);
        if (d > sum + tol || d < diff - tol) return;
        var a = (d * d + A.R * A.R - B.R * B.R) / (2 * d);
        var h2 = A.R * A.R - a * a;
        var tangent = Math.Abs(d - sum) <= tight || Math.Abs(d - diff) <= tight || h2 <= 0;
        var ux = dx / d;
        var uy = dy / d;
        var bx = A.Cx + a * ux;
        var by = A.Cy + a * uy;
        void Emit(double x, double y)
        {
            if (!OnArc(A, extA, x, y, tol) || !OnArc(B, extB, x, y, tol)) return;
            output.Add(new Hit { X = x, Y = y, Ta = ArcParam(A, x, y), Tb = ArcParam(B, x, y) });
        }
        if (tangent)
        {
            Emit(bx, by);
            return;
        }
        var h = Math.Sqrt(h2);
        Emit(bx - h * uy, by + h * ux);
        Emit(bx + h * uy, by - h * ux);
    }

    /// <summary>Signed residual of a point against a line (mode 0) or circle (mode 1).</summary>
    private static double Resid(int mode, LineView? line, ArcPrim? arc, double x, double y)
    {
        if (mode == 0)
        {
            var o = line!;
            return ((x - o.Px) * o.Dy - (y - o.Py) * o.Dx) / Math.Sqrt(o.Dx * o.Dx + o.Dy * o.Dy);
        }
        var c = arc!;
        return Math.Sqrt((x - c.Cx) * (x - c.Cx) + (y - c.Cy) * (y - c.Cy)) - c.R;
    }

    /// <summary>Refine the curve parameter of a hit near segment i of pl (fraction s).</summary>
    private static double RefineCurve(PlPrim pl, int i, double s, int mode, LineView? line, ArcPrim? arc)
    {
        var src = pl.Src;
        var us = pl.Us;
        var pts = pl.Pts;
        var a = us[i];
        var b = us[i + 1];
        var fa = Resid(mode, line, arc, pts[2 * i], pts[2 * i + 1]);
        var fb = Resid(mode, line, arc, pts[2 * i + 2], pts[2 * i + 3]);
        if (fa == 0) return a;
        if (fb == 0) return b;
        if (fa * fb < 0)
        {
            var side = 0;
            var u = a + (b - a) * s;
            for (var it = 0; it < 60; it++)
            {
                u = (a * fb - b * fa) / (fb - fa);
                var c = CurveAt(src, u);
                var fu = Resid(mode, line, arc, c.P.X, c.P.Y);
                if (fu == 0) return u;
                if (fu * fb > 0)
                {
                    b = u;
                    fb = fu;
                    if (side == -1) fa /= 2;
                    side = -1;
                }
                else
                {
                    a = u;
                    fa = fu;
                    if (side == 1) fb /= 2;
                    side = 1;
                }
                if (Math.Abs(b - a) <= 1e-15 * Math.Max(1, Math.Abs(u))) break;
            }
            return u;
        }
        // No sign change (near tangency): a few damped Newton steps.
        var un0 = a + (b - a) * s;
        var lo = us[Math.Max(0, i - 1)];
        var hi = us[Math.Min(us.Count - 1, i + 2)];
        var uu = un0;
        for (var it = 0; it < 20; it++)
        {
            var c = CurveAt(src, uu);
            var f = Resid(mode, line, arc, c.P.X, c.P.Y);
            double df;
            if (mode == 0)
            {
                var o = line!;
                df = (c.D.X * o.Dy - c.D.Y * o.Dx) / Math.Sqrt(o.Dx * o.Dx + o.Dy * o.Dy);
            }
            else
            {
                var o = arc!;
                var rr = Math.Sqrt((c.P.X - o.Cx) * (c.P.X - o.Cx) + (c.P.Y - o.Cy) * (c.P.Y - o.Cy));
                if (rr == 0) rr = 1;
                df = ((c.P.X - o.Cx) * c.D.X + (c.P.Y - o.Cy) * c.D.Y) / rr;
            }
            if (!(Math.Abs(df) > 0)) break;
            var un = uu - f / df;
            if (un < lo) un = lo;
            if (un > hi) un = hi;
            if (Math.Abs(un - uu) <= 1e-15 * Math.Max(1, Math.Abs(uu))) break;
            uu = un;
        }
        return uu;
    }

    private static BBox SegBox(List<double> pts, int i, BBox box)
    {
        var x1 = pts[2 * i];
        var y1 = pts[2 * i + 1];
        var x2 = pts[2 * i + 2];
        var y2 = pts[2 * i + 3];
        return new BBox(Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));
    }

    private static BBox PlBox(PlPrim pl)
    {
        if (pl.CachedBox is { } cached) return cached;
        var box = BBox.Empty;
        var p = pl.Pts;
        for (var i = 0; i + 1 < p.Count; i += 2) box.Grow(p[i], p[i + 1]);
        pl.CachedBox = box;
        return box;
    }

    /// <summary>
    /// How far the chords of a pl primitive may lie from its curve. An end
    /// point that lies exactly on the curve can be that far from the chords
    /// (a line drawn to the convex side of an ellipse stops short of them), so
    /// ends are also tested against the curve itself, see EndTouch.
    /// </summary>
    public static double PlSlack(PlPrim pl) => 4 * (pl.Dev != 0 ? pl.Dev : 1e-3 * PrimSize(pl));

    /// <summary>
    /// Load the end points of p that lie within pad of the box b into ends
    /// (triples x, y, parameter) and return how many (none for extended
    /// primitives, lines and closed curves).
    /// </summary>
    private static int NearEnds(Prim p, bool ext, BBox b, double pad, double[] ends)
    {
        if (ext) return 0;
        if (p is ArcPrim { Full: true }) return 0;
        var x0 = b.MinX - pad;
        var y0 = b.MinY - pad;
        var x1 = b.MaxX + pad;
        var y1 = b.MaxY + pad;
        var n = 0;
        switch (p)
        {
            case SegPrim s:
                n = EndIf(n, s.X1, s.Y1, 0, x0, y0, x1, y1, ends);
                n = EndIf(n, s.X2, s.Y2, 1, x0, y0, x1, y1, ends);
                break;
            case InfPrim inf:
                if (inf.Ray) n = EndIf(n, inf.X, inf.Y, 0, x0, y0, x1, y1, ends);
                break;
            case ArcPrim a:
                if (a.A1 - a.A0 < Vec.TwoPi)
                {
                    n = EndIf(n, a.Cx + a.R * Math.Cos(a.A0), a.Cy + a.R * Math.Sin(a.A0), a.A0, x0, y0, x1, y1, ends);
                    n = EndIf(n, a.Cx + a.R * Math.Cos(a.A1), a.Cy + a.R * Math.Sin(a.A1), a.A1, x0, y0, x1, y1, ends);
                }
                break;
            case PlPrim pl:
            {
                var q = pl.Pts;
                var m = q.Count;
                if (m >= 4 && (q[0] != q[m - 2] || q[1] != q[m - 1]))
                {
                    n = EndIf(n, q[0], q[1], pl.Us[0], x0, y0, x1, y1, ends);
                    n = EndIf(n, q[m - 2], q[m - 1], pl.Us[^1], x0, y0, x1, y1, ends);
                }
                break;
            }
        }
        return n;
    }

    /// <summary>Store end n (point and parameter) in ends when it is inside the box; returns the new count.</summary>
    private static int EndIf(int n, double x, double y, double t, double x0, double y0, double x1, double y1, double[] ends)
    {
        if (x < x0 || x > x1 || y < y0 || y > y1) return n;
        ends[n * 3] = x;
        ends[n * 3 + 1] = y;
        ends[n * 3 + 2] = t;
        return n + 1;
    }

    /// <summary>
    /// Curve parameter where the end point (ex, ey) touches the curve of pl
    /// next to its chord i, or null: the foot of the point on the curve when
    /// the chord is within `pad` of it and the foot within `tol`.
    /// </summary>
    private static double? EndTouch(PlPrim pl, int i, double ex, double ey, double pad, double tol)
    {
        var pts = pl.Pts;
        var us = pl.Us;
        var x1 = pts[2 * i];
        var y1 = pts[2 * i + 1];
        var dx = pts[2 * i + 2] - x1;
        var dy = pts[2 * i + 3] - y1;
        var l2 = dx * dx + dy * dy;
        var s = l2 > 0 ? ((ex - x1) * dx + (ey - y1) * dy) / l2 : 0;
        s = s < 0 ? 0 : s > 1 ? 1 : s;
        if ((x1 + dx * s - ex) * (x1 + dx * s - ex) + (y1 + dy * s - ey) * (y1 + dy * s - ey) > pad * pad) return null;
        var lo = us[i];
        var hi = us[i + 1];
        var u = lo + (hi - lo) * s;
        for (var it = 0; it < 20; it++)
        {
            var c = CurveAt(pl.Src, u);
            var h = c.D.X * c.D.X + c.D.Y * c.D.Y;
            if (!(h > 0)) break;
            var un = u - ((c.P.X - ex) * c.D.X + (c.P.Y - ey) * c.D.Y) / h;
            if (un < lo) un = lo;
            if (un > hi) un = hi;
            if (Math.Abs(un - u) <= 1e-15 * Math.Max(1, Math.Abs(u))) break;
            u = un;
        }
        var cc = CurveAt(pl.Src, u);
        return Vec.Dist2(cc.P.X, cc.P.Y, ex, ey) <= tol * tol ? u : null;
    }

    /// <summary>Hits of a pl primitive against a seg / inf / arc primitive.</summary>
    private static void PlOther(PlPrim pl, Prim o, bool extO, double tol, List<Hit> output, bool plIsA)
    {
        var pts = pl.Pts;
        var nseg = (pts.Count >> 1) - 1;
        var tmp = new List<Hit>();
        LineView? L = o is ArcPrim ? null : LineOf(o, extO);
        var mode = L != null ? 0 : 1;
        var arc = o as ArcPrim;
        var pad = tol + PlSlack(pl);
        // Quick reject against an arc's circle box or a bounded segment's box.
        BBox? ob = null;
        if (o is ArcPrim oa) ob = new BBox(oa.Cx - oa.R - pad, oa.Cy - oa.R - pad, oa.Cx + oa.R + pad, oa.Cy + oa.R + pad);
        else if (o is SegPrim os && !extO)
            ob = new BBox(Math.Min(os.X1, os.X2) - pad, Math.Min(os.Y1, os.Y2) - pad, Math.Max(os.X1, os.X2) + pad, Math.Max(os.Y1, os.Y2) + pad);
        if (ob is { } obb)
        {
            var pb = PlBox(pl);
            if (pb.MinX > obb.MaxX || pb.MaxX < obb.MinX || pb.MinY > obb.MaxY || pb.MaxY < obb.MinY) return;
        }
        var ends = new double[6];
        var endCount = NearEnds(o, extO, PlBox(pl), pad, ends);
        var S = new LineView { Lo = 0, Hi = 1 };
        for (var i = 0; i < nseg; i++)
        {
            BBox sbox = default;
            if (ob is { } obb2)
            {
                sbox = SegBox(pts, i, sbox);
                if (sbox.MinX > obb2.MaxX || sbox.MaxX < obb2.MinX || sbox.MinY > obb2.MaxY || sbox.MaxY < obb2.MinY) continue;
            }
            S.Px = pts[2 * i];
            S.Py = pts[2 * i + 1];
            S.Dx = pts[2 * i + 2] - S.Px;
            S.Dy = pts[2 * i + 3] - S.Py;
            tmp.Clear();
            if (L != null) LineLine(S, L, tol, tmp, false);
            else LineArc(S, arc!, extO, tol, tmp, false);
            foreach (var h in tmp)
            {
                var u = RefineCurve(pl, i, Math.Min(1, Math.Max(0, h.Ta)), mode, L, arc);
                var c = CurveAt(pl.Src, u);
                double to;
                if (L != null)
                {
                    var l2 = L.Dx * L.Dx + L.Dy * L.Dy;
                    to = ((c.P.X - L.Px) * L.Dx + (c.P.Y - L.Py) * L.Dy) / l2;
                    if (!InRange(to, L.Lo, L.Hi, tol / Math.Sqrt(l2))) continue;
                }
                else
                {
                    if (!OnArc(arc!, extO, c.P.X, c.P.Y, tol * 10)) continue;
                    to = ArcParam(arc!, c.P.X, c.P.Y);
                }
                Hit(output, c.P.X, c.P.Y, u, to, !plIsA);
            }
            for (var k = 0; k < endCount; k++)
            {
                var ex = ends[k * 3];
                var ey = ends[k * 3 + 1];
                if (ob == null) sbox = SegBox(pts, i, sbox);
                if (ex < sbox.MinX - pad || ex > sbox.MaxX + pad || ey < sbox.MinY - pad || ey > sbox.MaxY + pad) continue;
                var u = EndTouch(pl, i, ex, ey, pad, tol);
                if (u is { } uu) Hit(output, ex, ey, uu, ends[k * 3 + 2], !plIsA);
            }
        }
    }

    /// <summary>Hits between two pl primitives (2D Newton refinement on both curves).</summary>
    private static void PlPl(PlPrim A, PlPrim B, double tol, List<Hit> output)
    {
        var ba = PlBox(A);
        var bb = PlBox(B);
        if (ba.MinX > bb.MaxX + tol || ba.MaxX < bb.MinX - tol || ba.MinY > bb.MaxY + tol || ba.MaxY < bb.MinY - tol) return;
        var pa = A.Pts;
        var pb = B.Pts;
        var na = (pa.Count >> 1) - 1;
        var nb = (pb.Count >> 1) - 1;
        var tmp = new List<Hit>();
        for (var i = 0; i < na; i++)
        {
            var boxA = SegBox(pa, i, default);
            if (boxA.MinX > bb.MaxX + tol || boxA.MaxX < bb.MinX - tol || boxA.MinY > bb.MaxY + tol || boxA.MaxY < bb.MinY - tol) continue;
            var S = new LineView { Px = pa[2 * i], Py = pa[2 * i + 1], Dx = pa[2 * i + 2] - pa[2 * i], Dy = pa[2 * i + 3] - pa[2 * i + 1], Lo = 0, Hi = 1 };
            for (var j = 0; j < nb; j++)
            {
                var boxB = SegBox(pb, j, default);
                if (boxA.MinX > boxB.MaxX + tol || boxA.MaxX < boxB.MinX - tol || boxA.MinY > boxB.MaxY + tol || boxA.MaxY < boxB.MinY - tol) continue;
                var T = new LineView { Px = pb[2 * j], Py = pb[2 * j + 1], Dx = pb[2 * j + 2] - pb[2 * j], Dy = pb[2 * j + 3] - pb[2 * j + 1], Lo = 0, Hi = 1 };
                tmp.Clear();
                LineLine(S, T, tol, tmp, false);
                if (tmp.Count == 0) continue;
                var h = tmp[0];
                var u = A.Us[i] + (A.Us[i + 1] - A.Us[i]) * h.Ta;
                var v = B.Us[j] + (B.Us[j + 1] - B.Us[j]) * h.Tb;
                var ulo = A.Us[0];
                var uhi = A.Us[^1];
                var vlo = B.Us[0];
                var vhi = B.Us[^1];
                var ok = false;
                var cx = h.X;
                var cy = h.Y;
                for (var it = 0; it < 16; it++)
                {
                    var ca = CurveAt(A.Src, u);
                    var cb = CurveAt(B.Src, v);
                    var fx = ca.P.X - cb.P.X;
                    var fy = ca.P.Y - cb.P.Y;
                    if (Math.Abs(fx) + Math.Abs(fy) <= tol * 1e-3)
                    {
                        ok = true;
                        cx = ca.P.X;
                        cy = ca.P.Y;
                        break;
                    }
                    var a = ca.D.X;
                    var b = -cb.D.X;
                    var c = ca.D.Y;
                    var d = -cb.D.Y;
                    var det = a * d - b * c;
                    if (!(Math.Abs(det) > 0)) break;
                    u += (-fx * d + b * fy) / det;
                    v += (-a * fy + c * fx) / det;
                    if (u < ulo) u = ulo;
                    if (u > uhi) u = uhi;
                    if (v < vlo) v = vlo;
                    if (v > vhi) v = vhi;
                    if (it == 15)
                    {
                        var ca2 = CurveAt(A.Src, u);
                        var cb2 = CurveAt(B.Src, v);
                        if (Math.Sqrt((ca2.P.X - cb2.P.X) * (ca2.P.X - cb2.P.X) + (ca2.P.Y - cb2.P.Y) * (ca2.P.Y - cb2.P.Y)) <= tol)
                        {
                            ok = true;
                            cx = ca2.P.X;
                            cy = ca2.P.Y;
                        }
                    }
                }
                if (!ok)
                {
                    u = A.Us[i] + (A.Us[i + 1] - A.Us[i]) * h.Ta;
                    v = B.Us[j] + (B.Us[j + 1] - B.Us[j]) * h.Tb;
                }
                output.Add(new Hit { X = cx, Y = cy, Ta = u, Tb = v });
            }
        }
        // An end of one curve lying on the other one.
        foreach (var (P, Q, swap) in new[] { (A, B, false), (B, A, true) })
        {
            var pad = tol + PlSlack(Q);
            var ends = new double[6];
            var endCount = NearEnds(P, false, PlBox(Q), pad, ends);
            var nq = (Q.Pts.Count >> 1) - 1;
            for (var k = 0; k < endCount; k++)
            {
                var ex = ends[k * 3];
                var ey = ends[k * 3 + 1];
                for (var j = 0; j < nq; j++)
                {
                    var boxB = SegBox(Q.Pts, j, default);
                    if (ex < boxB.MinX - pad || ex > boxB.MaxX + pad || ey < boxB.MinY - pad || ey > boxB.MaxY + pad) continue;
                    var u = EndTouch(Q, j, ex, ey, pad, tol);
                    if (u is { } uu) Hit(output, ex, ey, ends[k * 3 + 2], uu, swap);
                }
            }
        }
    }

    /// <summary>Remove hits closer than tol to an earlier hit.</summary>
    public static List<Hit> DedupeHits(List<Hit> hits, double tol)
    {
        if (hits.Count < 2) return hits;
        var t2 = tol * tol;
        var output = new List<Hit>();
        foreach (var h in hits)
        {
            var dup = false;
            foreach (var q in output)
                if (Vec.Dist2(h.X, h.Y, q.X, q.Y) <= t2) { dup = true; break; }
            if (!dup) output.Add(h);
        }
        return output;
    }

    /// <summary>
    /// Intersections of two primitives. opts.ExtA / opts.ExtB treat a seg as
    /// an infinite line, an arc as its full circle and a ray as a full line.
    /// opts.Tol overrides the absolute tolerance.
    /// </summary>
    public static List<Hit> IntersectPrims(Prim a, Prim b, IntersectOpts? opts = null)
    {
        var extA = opts?.ExtA ?? false;
        var extB = opts?.ExtB ?? false;
        var tol = opts?.Tol ?? Vec.Eps * Math.Max(1, Math.Max(PrimScale(a), PrimScale(b)));
        var output = new List<Hit>();
        var lineA = a is SegPrim or InfPrim;
        var lineB = b is SegPrim or InfPrim;
        if (lineA && lineB) LineLine(LineOf(a, extA), LineOf(b, extB), tol, output, false);
        else if (lineA && b is ArcPrim) LineArc(LineOf(a, extA), (ArcPrim)b, extB, tol, output, false);
        else if (a is ArcPrim && lineB) LineArc(LineOf(b, extB), (ArcPrim)a, extA, tol, output, true);
        else if (a is ArcPrim && b is ArcPrim) ArcArc((ArcPrim)a, (ArcPrim)b, extA, extB, tol, output);
        else if (a is PlPrim && b is PlPrim) PlPl((PlPrim)a, (PlPrim)b, tol, output);
        else if (a is PlPrim) PlOther((PlPrim)a, b, extB, tol, output, true);
        else if (b is PlPrim) PlOther((PlPrim)b, a, extA, tol, output, false);
        if (output.Count < 2) return output;
        return DedupeHits(output, HitMergeTol(tol, Math.Max(PrimSize(a), PrimSize(b))));
    }

    /// <summary>Intersection points between two entities.</summary>
    public static List<Pt> IntersectEntities(Entity e1, Entity e2, IntersectOpts? opts = null)
    {
        var pa = Prims.ToPrims(e1);
        var pb = Prims.ToPrims(e2);
        var output = new List<Pt>();
        double scale = 1, size = 0;
        foreach (var p in pa)
        foreach (var q in pb)
        foreach (var h in IntersectPrims(p, q, opts))
        {
            output.Add(new Pt(h.X, h.Y));
            scale = Math.Max(scale, Math.Max(Math.Abs(h.X), Math.Abs(h.Y)));
            size = Math.Max(size, Math.Max(PrimSize(p), PrimSize(q)));
        }
        var tol = HitMergeTol(Vec.Eps * scale, size);
        var t2 = tol * tol;
        var deduped = new List<Pt>();
        foreach (var h in output)
        {
            var dup = false;
            foreach (var q in deduped) if (Vec.Dist2(h.X, h.Y, q.X, q.Y) <= t2) { dup = true; break; }
            if (!dup) deduped.Add(h);
        }
        return deduped;
    }

    /// <summary>
    /// Self-intersections of a polyline: crossings between segments other than
    /// neighbours meeting at their shared vertex. Returns (x, y, i, j) with
    /// the two segment indices.
    /// </summary>
    public static List<(double X, double Y, int I, int J)> SelfIntersections(PolylineEntity poly)
    {
        var prims = Prims.ToPrims(poly);
        var n = prims.Count;
        var output = new List<(double X, double Y, int I, int J)>();
        if (n < 2) return output;
        var pts = poly.Pts;
        var boxes = prims.Select(PrimBox).ToList();
        var nv = pts.Count / 3;
        double scale = 0;
        for (var k = 0; k < nv * 3; k += 3) scale = Math.Max(scale, Math.Max(Math.Abs(pts[k]), Math.Abs(pts[k + 1])));
        var tol2 = Vec.Eps * 100 * Math.Max(1, scale);
        tol2 *= tol2;
        // Neighbours meet at their shared vertex; only other hits count.
        bool AtVertex(Hit h, int v) => Vec.Dist2(h.X, h.Y, pts[v * 3], pts[v * 3 + 1]) <= tol2;
        for (var i = 0; i < n; i++)
        {
            var A = prims[i];
            var bi = boxes[i];
            for (var j = i + 1; j < n; j++)
            {
                var B = prims[j];
                var bj = boxes[j];
                if (bi.MinX > bj.MaxX || bi.MaxX < bj.MinX || bi.MinY > bj.MaxY || bi.MaxY < bj.MinY) continue;
                // Consecutive primitives (zero-length segments are skipped) and
                // the last and first of a closed polyline.
                var next = j == i + 1;
                var wrap = poly.Closed && i == 0 && j == n - 1;
                foreach (var h in IntersectPrims(A, B))
                {
                    if (next && AtVertex(h, B.Seg ?? 0)) continue;
                    if (wrap && AtVertex(h, A.Seg ?? 0)) continue;
                    output.Add((h.X, h.Y, A.Seg ?? 0, B.Seg ?? 0));
                }
            }
        }
        return output;
    }

    /// <summary>Box of a primitive: an arc's whole circle, a curve's chords; infinite for xlines and rays.</summary>
    public static BBox PrimBox(Prim p)
    {
        switch (p)
        {
            case SegPrim s:
                return new BBox(Math.Min(s.X1, s.X2), Math.Min(s.Y1, s.Y2), Math.Max(s.X1, s.X2), Math.Max(s.Y1, s.Y2));
            case ArcPrim a:
                return new BBox(a.Cx - a.R, a.Cy - a.R, a.Cx + a.R, a.Cy + a.R);
            case PlPrim pl:
                return PlBox(pl);
            default:
                return new BBox(double.NegativeInfinity, double.NegativeInfinity, double.PositiveInfinity, double.PositiveInfinity);
        }
    }
}
