// Ported from reference/everything/src/cad/src/core/geom/nearest.js (AGPL-3.0-only).
//
// Nearest points on primitives and entities.

using BkCad.Core;

namespace BkCad.Geometry;

/// <summary>Closest point on a primitive: coordinates, squared distance, parameter and the primitive.</summary>
public sealed class ClosestHit
{
    public double X, Y, D2, T;
    public Prim? Prim;
}

/// <summary>Nearest point on an entity: coordinates, distance, parameter and primitive.</summary>
public sealed class ClosestEntity
{
    public double X, Y, D, T;
    public Prim? Prim;
}

public static class Nearest
{
    /// <summary>Closest point on a primitive, t in the primitive's parameter convention (see Intersect.cs).</summary>
    public static ClosestHit? ClosestOnPrim(Prim p, double x, double y)
    {
        switch (p)
        {
            case SegPrim s:
            {
                var dx = s.X2 - s.X1;
                var dy = s.Y2 - s.Y1;
                var l2 = dx * dx + dy * dy;
                var t = l2 > 0 ? Vec.Clamp(((x - s.X1) * dx + (y - s.Y1) * dy) / l2, 0, 1) : 0;
                var qx = s.X1 + dx * t;
                var qy = s.Y1 + dy * t;
                return new ClosestHit { X = qx, Y = qy, D2 = (qx - x) * (qx - x) + (qy - y) * (qy - y), T = t };
            }
            case InfPrim inf:
            {
                var t = (x - inf.X) * inf.Dx + (y - inf.Y) * inf.Dy;
                if (inf.Ray && t < 0) t = 0;
                var qx = inf.X + inf.Dx * t;
                var qy = inf.Y + inf.Dy * t;
                return new ClosestHit { X = qx, Y = qy, D2 = (qx - x) * (qx - x) + (qy - y) * (qy - y), T = t };
            }
            case ArcPrim a:
            {
                var sw = a.A1 - a.A0;
                var vx = x - a.Cx;
                var vy = y - a.Cy;
                var ang = vx == 0 && vy == 0 ? a.A0 : Math.Atan2(vy, vx);
                if (!(a.Full || sw >= Vec.TwoPi) && !Vec.AngleInSweep(ang, a.A0, sw))
                {
                    var ex = a.Cx + a.R * Math.Cos(a.A1);
                    var ey = a.Cy + a.R * Math.Sin(a.A1);
                    var sx = a.Cx + a.R * Math.Cos(a.A0);
                    var sy = a.Cy + a.R * Math.Sin(a.A0);
                    var ds = (sx - x) * (sx - x) + (sy - y) * (sy - y);
                    var de = (ex - x) * (ex - x) + (ey - y) * (ey - y);
                    return ds <= de
                        ? new ClosestHit { X = sx, Y = sy, D2 = ds, T = a.A0 }
                        : new ClosestHit { X = ex, Y = ey, D2 = de, T = a.A1 };
                }
                var qx = a.Cx + a.R * Math.Cos(ang);
                var qy = a.Cy + a.R * Math.Sin(ang);
                return new ClosestHit { X = qx, Y = qy, D2 = (qx - x) * (qx - x) + (qy - y) * (qy - y), T = a.A0 + Vec.SweepOffset(ang, a.A0, sw) };
            }
            case PlPrim pl:
                return ClosestOnPl(pl, x, y);
            default:
                return null;
        }
    }

    /// <summary>Closest point on a curve approximation, refined on the exact curve.</summary>
    private static ClosestHit ClosestOnPl(PlPrim p, double x, double y)
    {
        var src = p.Src;
        if (src is EllipseEntity e)
        {
            var t = Ellipse.ClosestParamFull(e, x, y);
            var q = Ellipse.Point(e, t);
            var u = t;
            var u0 = p.Us[0];
            while (u < u0 - 1e-12) u += Vec.TwoPi;
            while (u > u0 + Vec.TwoPi + 1e-12) u -= Vec.TwoPi;
            return new ClosestHit { X = q.X, Y = q.Y, D2 = (q.X - x) * (q.X - x) + (q.Y - y) * (q.Y - y), T = u };
        }
        var pts = p.Pts;
        var us = p.Us;
        var n = (pts.Count >> 1) - 1;
        if (n < 1) return new ClosestHit { X = pts[0], Y = pts[1], D2 = (pts[0] - x) * (pts[0] - x) + (pts[1] - y) * (pts[1] - y), T = us[0] };
        var best = 0;
        double bestS = 0, bestD = double.PositiveInfinity;
        for (var i = 0; i < n; i++)
        {
            var x1 = pts[2 * i];
            var y1 = pts[2 * i + 1];
            var dx = pts[2 * i + 2] - x1;
            var dy = pts[2 * i + 3] - y1;
            var l2 = dx * dx + dy * dy;
            var s = l2 > 0 ? Vec.Clamp(((x - x1) * dx + (y - y1) * dy) / l2, 0, 1) : 0;
            var d = (x1 + dx * s - x) * (x1 + dx * s - x) + (y1 + dy * s - y) * (y1 + dy * s - y);
            if (d < bestD)
            {
                bestD = d;
                best = i;
                bestS = s;
            }
        }
        var lo = us[Math.Max(0, best - 1)];
        var hi = us[Math.Min(n, best + 2)];
        var u0v = us[best] + (us[best + 1] - us[best]) * bestS;
        var uu = u0v;
        // Solve g(u) = (C(u) - P) . C'(u) = 0 near u (Gauss-Newton, kept in [lo, hi]).
        for (var it = 0; it < 30; it++)
        {
            var c = Intersect.CurveAt(src, uu);
            var g = (c.P.X - x) * c.D.X + (c.P.Y - y) * c.D.Y;
            var h = c.D.X * c.D.X + c.D.Y * c.D.Y;
            if (!(h > 0)) break;
            var un = uu - g / h;
            if (un < lo) un = lo;
            if (un > hi) un = hi;
            if (Math.Abs(un - uu) <= 1e-14 * Math.Max(1, Math.Abs(uu)))
            {
                uu = un;
                break;
            }
            uu = un;
        }
        var cc = Intersect.CurveAt(src, uu);
        var dd = (cc.P.X - x) * (cc.P.X - x) + (cc.P.Y - y) * (cc.P.Y - y);
        // Should that diverge, fall back to the curve (not the chord, which can be
        // closer to the point than the curve is) at the starting parameter.
        var c0 = Intersect.CurveAt(src, u0v);
        var d0 = (c0.P.X - x) * (c0.P.X - x) + (c0.P.Y - y) * (c0.P.Y - y);
        if (dd <= d0) return new ClosestHit { X = cc.P.X, Y = cc.P.Y, D2 = dd, T = uu };
        return new ClosestHit { X = c0.P.X, Y = c0.P.Y, D2 = d0, T = u0v };
    }

    /// <summary>Closest point among a list of primitives.</summary>
    public static ClosestHit? ClosestOnPrims(IReadOnlyList<Prim> prims, double x, double y)
    {
        ClosestHit? best = null;
        foreach (var p in prims)
        {
            var c = ClosestOnPrim(p, x, y);
            if (c != null && (best == null || c.D2 < best.D2))
            {
                best = c;
                best.Prim = p;
            }
        }
        return best;
    }

    /// <summary>
    /// Nearest point on an entity, or null for entities without geometry here
    /// (text, mtext, dimension, insert).
    /// </summary>
    public static ClosestEntity? ClosestPoint(Entity ent, double x, double y)
    {
        if (ent is PointEntity pe) return new ClosestEntity { X = pe.X, Y = pe.Y, D = Vec.Dist(pe.X, pe.Y, x, y), T = 0 };
        if (ent is EllipseEntity e)
        {
            if (!(Ellipse.Axes(e).A > 0)) return new ClosestEntity { X = e.Cx, Y = e.Cy, D = Vec.Dist(e.Cx, e.Cy, x, y), T = 0 };
            var t = Ellipse.ClosestParam(e, x, y);
            var q = Ellipse.Point(e, t);
            return new ClosestEntity { X = q.X, Y = q.Y, D = Vec.Dist(q.X, q.Y, x, y), T = t };
        }
        var prims = Prims.ToPrims(ent);
        if (prims.Count == 0)
        {
            if (ent is CircleEntity c) return new ClosestEntity { X = c.Cx, Y = c.Cy, D = Vec.Dist(c.Cx, c.Cy, x, y), T = 0 };
            if (ent is ArcEntity a) return new ClosestEntity { X = a.Cx, Y = a.Cy, D = Vec.Dist(a.Cx, a.Cy, x, y), T = 0 };
            if (ent is PolylineEntity p && p.Pts.Count >= 2)
                return new ClosestEntity { X = p.Pts[0], Y = p.Pts[1], D = Vec.Dist(p.Pts[0], p.Pts[1], x, y), T = 0 };
            return null;
        }
        var b = ClosestOnPrims(prims, x, y);
        if (b == null) return null;
        return new ClosestEntity { X = b.X, Y = b.Y, D = Math.Sqrt(b.D2), T = b.T, Prim = b.Prim };
    }

    /// <summary>Distance from (x, y) to an entity (infinity when it has no geometry).</summary>
    public static double DistanceTo(Entity ent, double x, double y) =>
        ClosestPoint(ent, x, y)?.D ?? double.PositiveInfinity;
}
