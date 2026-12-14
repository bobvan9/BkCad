// Ported from reference/everything/src/cad/src/core/geom/bounds.js (AGPL-3.0-only).
//
// Exact axis-aligned bounds of geometric entities.

using BkCad.Core;

namespace BkCad.Geometry;

public static class Bounds
{
    /// <summary>Grow box by the CCW arc a0 .. a0 + sweep (end points and axis crossings).</summary>
    public static void GrowArc(ref BBox box, double cx, double cy, double r, double a0, double sweep)
    {
        box.Grow(cx + r * Math.Cos(a0), cy + r * Math.Sin(a0));
        box.Grow(cx + r * Math.Cos(a0 + sweep), cy + r * Math.Sin(a0 + sweep));
        var s = Vec.NormAngle(a0);
        for (var q = 0; q < 4; q++)
        {
            var a = q * Vec.HalfPi;
            if (Vec.AngleInSweep(a, s, sweep, 0)) box.Grow(cx + r * Math.Cos(a), cy + r * Math.Sin(a));
        }
    }

    /// <summary>Grow box by a stride-3 bulged point list.</summary>
    public static void GrowBulgeList(ref BBox box, IReadOnlyList<double> pts, bool closed)
    {
        var n = pts.Count / 3;
        for (var i = 0; i < n; i++) box.Grow(pts[i * 3], pts[i * 3 + 1]);
        var segs = closed ? n : n - 1;
        for (var i = 0; i < segs; i++)
        {
            int a = i * 3;
            var b = (i + 1) % n * 3;
            var b0 = pts[a + 2];
            if (b0 == 0) continue;
            var arc = Bulge.ArcFromBulge(pts[a], pts[a + 1], pts[b], pts[b + 1], b0);
            if (arc is not { } ra) continue;
            if (ra.Sweep > 0) GrowArc(ref box, ra.Cx, ra.Cy, ra.R, ra.A0, ra.Sweep);
            else GrowArc(ref box, ra.Cx, ra.Cy, ra.R, ra.A1, -ra.Sweep);
        }
    }

    /// <summary>Grow box by an ellipse or elliptical arc.</summary>
    public static void GrowEllipse(ref BBox box, EllipseEntity e)
    {
        var full = Ellipse.IsFull(e);
        var sw = Ellipse.Sweep(e);
        var t0 = Vec.NormAngle(full ? 0 : e.Start);
        var (tx, ty) = Ellipse.ExtremeParams(e);
        double[] cand = [tx, tx + Math.PI, ty, ty + Math.PI];
        foreach (var t in cand)
        {
            if (full || Vec.AngleInSweep(t, t0, sw, 0))
            {
                var p = Ellipse.Point(e, t);
                box.Grow(p.X, p.Y);
            }
        }
        if (!full)
        {
            var p = Ellipse.Point(e, t0);
            var q = Ellipse.Point(e, t0 + sw);
            box.Grow(p.X, p.Y);
            box.Grow(q.X, q.Y);
        }
    }

    /// <summary>Root of one derivative component in [a, b] (opposite signs) by Illinois regula falsi.</summary>
    private static double DerivRoot(SplineEntity s, double a, double b, double fa, double fb, bool useY)
    {
        var side = 0;
        for (var it = 0; it < 60; it++)
        {
            var m = (a * fb - b * fa) / (fb - fa);
            var r = Spline.EvalFull(s, m);
            var fm = useY ? r.D.Y : r.D.X;
            if (fm * fb > 0)
            {
                b = m;
                fb = fm;
                if (side == -1) fa /= 2;
                side = -1;
            }
            else if (fa * fm > 0)
            {
                a = m;
                fa = fm;
                if (side == 1) fb /= 2;
                side = 1;
            }
            else return m;
            if (Math.Abs(b - a) <= 1e-15 * Math.Max(1, Math.Abs(a))) break;
        }
        return (a + b) / 2;
    }

    /// <summary>Grow box by a spline: sampled points plus the roots of x' and y'.</summary>
    public static void GrowSpline(ref BBox box, SplineEntity s)
    {
        var br = Spline.Breaks(s);
        if (br.Count < 2)
        {
            var p = Spline.EvalFull(s, br.Count > 0 ? br[0] : 0);
            box.Grow(p.P.X, p.P.Y);
            return;
        }
        const int sub = 8;
        for (var k = 0; k + 1 < br.Count; k++)
        {
            var ua = br[k];
            var ub = br[k + 1];
            var prev = Spline.EvalFull(s, ua);
            var pu = ua;
            box.Grow(prev.P.X, prev.P.Y);
            for (var i = 1; i <= sub; i++)
            {
                var u = i == sub ? ub : ua + (ub - ua) * i / sub;
                var cur = Spline.EvalFull(s, u);
                box.Grow(cur.P.X, cur.P.Y);
                if (prev.D.X * cur.D.X < 0)
                {
                    var p = Spline.EvalFull(s, DerivRoot(s, pu, u, prev.D.X, cur.D.X, false));
                    box.Grow(p.P.X, p.P.Y);
                }
                if (prev.D.Y * cur.D.Y < 0)
                {
                    var p = Spline.EvalFull(s, DerivRoot(s, pu, u, prev.D.Y, cur.D.Y, true));
                    box.Grow(p.P.X, p.P.Y);
                }
                prev = cur;
                pu = u;
            }
        }
    }

    /// <summary>
    /// Bounds of an entity, or null for unbounded (xline, ray), empty or
    /// non-geometric entities (text, mtext, dimension, insert).
    /// </summary>
    public static BBox? EntityBounds(Entity ent)
    {
        var box = BBox.Empty;
        switch (ent)
        {
            case LineEntity l:
                box.Grow(l.X1, l.Y1);
                box.Grow(l.X2, l.Y2);
                break;
            case CircleEntity c:
                return new BBox(c.Cx - c.R, c.Cy - c.R, c.Cx + c.R, c.Cy + c.R);
            case ArcEntity a:
                GrowArc(ref box, a.Cx, a.Cy, a.R, a.Start, Vec.CcwSweep(a.Start, a.End));
                break;
            case EllipseEntity e:
                GrowEllipse(ref box, e);
                break;
            case PolylineEntity p:
                GrowBulgeList(ref box, p.Pts, p.Closed);
                break;
            case SplineEntity s:
                if (s.Ctrl.Count < 4) return null;
                GrowSpline(ref box, s);
                break;
            case PointEntity pt:
                return new BBox(pt.X, pt.Y, pt.X, pt.Y);
            case LeaderEntity ld:
            {
                var p = ld.Pts;
                for (var i = 0; i + 1 < p.Count; i += 2) box.Grow(p[i], p[i + 1]);
                break;
            }
            case HatchEntity h:
                foreach (var l in h.Loops) GrowBulgeList(ref box, l, true);
                break;
            default:
                return null;
        }
        return box.MinX == double.PositiveInfinity ? null : box;
    }

    /// <summary>Union of two boxes (either may be null).</summary>
    public static BBox? Union(BBox? a, BBox? b)
    {
        if (a is not { } ba) return b;
        if (b is not { } bb) return ba;
        var u = ba;
        u.Grow(bb);
        return u;
    }
}
