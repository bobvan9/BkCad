// Ported from reference/everything/src/cad/src/core/geom/snaps.js (AGPL-3.0-only).
//
// Object snap candidates. Every function returns a list of points.

using BkCad.Core;

namespace BkCad.Geometry;

public static class Snaps
{
    /// <summary>Visit every segment of a stride-3 bulged point list.</summary>
    private static void EachBulgeSeg(IReadOnlyList<double> pts, bool closed, Action<double, double, double, double, double, int> fn)
    {
        var n = pts.Count / 3;
        if (n < 2) return;
        var segs = closed ? n : n - 1;
        for (var i = 0; i < segs; i++)
        {
            var a = i * 3;
            var b = (i + 1) % n * 3;
            fn(pts[a], pts[a + 1], pts[b], pts[b + 1], pts[a + 2], i);
        }
    }

    private static List<Pt> Vertices(IReadOnlyList<double> pts, int stride)
    {
        var output = new List<Pt>();
        for (var i = 0; i + 1 < pts.Count; i += stride) output.Add(new Pt(pts[i], pts[i + 1]));
        return output;
    }

    private static List<Pt> SplineEndpoints(SplineEntity s)
    {
        if (s.Ctrl.Count < 4) return [];
        var (u0, u1) = Spline.Domain(s);
        var a = Spline.Eval(s, u0);
        return s.Closed ? [a] : [a, Spline.Eval(s, u1)];
    }

    /// <summary>End points (and polyline / leader vertices).</summary>
    public static List<Pt> Endpoints(Entity ent) => ent switch
    {
        LineEntity l => [new Pt(l.X1, l.Y1), new Pt(l.X2, l.Y2)],
        ArcEntity a =>
        [
            new Pt(a.Cx + a.R * Math.Cos(a.Start), a.Cy + a.R * Math.Sin(a.Start)),
            new Pt(a.Cx + a.R * Math.Cos(a.End), a.Cy + a.R * Math.Sin(a.End)),
        ],
        EllipseEntity e => Ellipse.IsFull(e) ? [] : [Ellipse.Point(e, e.Start), Ellipse.Point(e, e.End)],
        PolylineEntity p => Vertices(p.Pts, 3),
        SplineEntity s => SplineEndpoints(s),
        RayEntity r => [new Pt(r.X, r.Y)],
        LeaderEntity ld => Vertices(ld.Pts, 2),
        HatchEntity h => HatchVertices(h),
        _ => [],
    };

    private static List<Pt> HatchVertices(HatchEntity h)
    {
        var output = new List<Pt>();
        foreach (var l in h.Loops) output.AddRange(Vertices(l, 3));
        return output;
    }

    /// <summary>Midpoints of lines, arcs and each polyline / leader / hatch segment.</summary>
    public static List<Pt> Midpoints(Entity ent)
    {
        switch (ent)
        {
            case LineEntity l:
                return [new Pt((l.X1 + l.X2) / 2, (l.Y1 + l.Y2) / 2)];
            case ArcEntity a:
            {
                var ang = a.Start + Vec.CcwSweep(a.Start, a.End) / 2;
                return [new Pt(a.Cx + a.R * Math.Cos(ang), a.Cy + a.R * Math.Sin(ang))];
            }
            case PolylineEntity p:
            {
                var output = new List<Pt>();
                EachBulgeSeg(p.Pts, p.Closed, (x1, y1, x2, y2, b, _) =>
                {
                    if (x1 != x2 || y1 != y2) output.Add(Bulge.BulgeMidpoint(x1, y1, x2, y2, b));
                });
                return output;
            }
            case LeaderEntity ld:
            {
                var output = new List<Pt>();
                var p = ld.Pts;
                for (var i = 0; i + 3 < p.Count; i += 2)
                    output.Add(new Pt((p[i] + p[i + 2]) / 2, (p[i + 1] + p[i + 3]) / 2));
                return output;
            }
            case HatchEntity h:
            {
                var output = new List<Pt>();
                foreach (var l in h.Loops)
                    EachBulgeSeg(l, true, (x1, y1, x2, y2, b, _) => output.Add(Bulge.BulgeMidpoint(x1, y1, x2, y2, b)));
                return output;
            }
            default:
                return [];
        }
    }

    /// <summary>Centers of circles, arcs, ellipses and polyline arc segments.</summary>
    public static List<Pt> Centers(Entity ent)
    {
        switch (ent)
        {
            case CircleEntity c:
                return [new Pt(c.Cx, c.Cy)];
            case ArcEntity a:
                return [new Pt(a.Cx, a.Cy)];
            case EllipseEntity e:
                return [new Pt(e.Cx, e.Cy)];
            case PolylineEntity p:
            {
                var output = new List<Pt>();
                EachBulgeSeg(p.Pts, p.Closed, (x1, y1, x2, y2, b, _) =>
                {
                    if (Bulge.ArcFromBulge(x1, y1, x2, y2, b) is { } a) output.Add(new Pt(a.Cx, a.Cy));
                });
                var x0 = output.Count > 0 ? output[0].X : 0;
                var y0 = output.Count > 0 ? output[0].Y : 0;
                return Vec.DedupePoints(output, Vec.TolFor(x0, y0));
            }
            default:
                return [];
        }
    }

    private static void CircleQuads(List<Pt> output, double cx, double cy, double r, double a0, double sweep)
    {
        for (var q = 0; q < 4; q++)
        {
            var a = q * Vec.HalfPi;
            if (sweep >= Vec.TwoPi || Vec.AngleInSweep(a, Vec.NormAngle(a0), sweep, 1e-12))
                output.Add(new Pt(cx + r * Math.Cos(a), cy + r * Math.Sin(a)));
        }
    }

    /// <summary>Quadrant points (0, 90, 180, 270 degrees) that lie on the curve.</summary>
    public static List<Pt> Quadrants(Entity ent)
    {
        switch (ent)
        {
            case CircleEntity c:
            {
                var output = new List<Pt>();
                CircleQuads(output, c.Cx, c.Cy, c.R, 0, Vec.TwoPi);
                return output;
            }
            case ArcEntity a:
            {
                var output = new List<Pt>();
                CircleQuads(output, a.Cx, a.Cy, a.R, a.Start, Vec.CcwSweep(a.Start, a.End));
                return output;
            }
            case EllipseEntity e:
            {
                var output = new List<Pt>();
                var full = Ellipse.IsFull(e);
                var sw = Ellipse.Sweep(e);
                for (var q = 0; q < 4; q++)
                {
                    var t = q * Vec.HalfPi;
                    if (full || Vec.AngleInSweep(t, Vec.NormAngle(e.Start), sw, 1e-12)) output.Add(Ellipse.Point(e, t));
                }
                return output;
            }
            case PolylineEntity p:
            {
                var output = new List<Pt>();
                EachBulgeSeg(p.Pts, p.Closed, (x1, y1, x2, y2, b, _) =>
                {
                    if (Bulge.ArcFromBulge(x1, y1, x2, y2, b) is not { } a) return;
                    if (a.Sweep > 0) CircleQuads(output, a.Cx, a.Cy, a.R, a.A0, a.Sweep);
                    else CircleQuads(output, a.Cx, a.Cy, a.R, a.A1, -a.Sweep);
                });
                return output;
            }
            default:
                return [];
        }
    }

    /// <summary>Node points (point entities).</summary>
    public static List<Pt> Nodes(Entity ent) =>
        ent is PointEntity p ? [new Pt(p.X, p.Y)] : [];

    /// <summary>Critical points of the distance from (bx, by) on a curve primitive.</summary>
    private static void PlFeet(PlPrim p, double bx, double by, List<Pt> output)
    {
        var us = p.Us;
        var src = p.Src;
        var n = us.Count;
        if (n == 0) return;
        double G((Pt P, Pt D) c) => (c.P.X - bx) * c.D.X + (c.P.Y - by) * c.D.Y;
        var gp = G(Intersect.CurveAt(src, us[0]));
        for (var i = 1; i < n; i++)
        {
            var cur = Intersect.CurveAt(src, us[i]);
            var gc = G(cur);
            if (gc == 0) output.Add(cur.P);
            else if (gp * gc < 0)
            {
                double a = us[i - 1], b = us[i], fa = gp, fb = gc;
                var side = 0;
                var u = a;
                for (var it = 0; it < 60; it++)
                {
                    u = (a * fb - b * fa) / (fb - fa);
                    var fu = G(Intersect.CurveAt(src, u));
                    if (fu == 0) break;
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
                output.Add(Intersect.CurveAt(src, u).P);
            }
            gp = gc;
        }
    }

    /// <summary>
    /// Feet of perpendiculars from (bx, by) that lie on the entity itself (lines
    /// are not extended).
    /// </summary>
    public static List<Pt> PerpendicularFrom(Entity ent, double bx, double by)
    {
        var output = new List<Pt>();
        double size = 0;
        foreach (var p in Prims.ToPrims(ent))
        {
            size = Math.Max(size, Intersect.PrimSize(p));
            switch (p)
            {
                case SegPrim s:
                {
                    var dx = s.X2 - s.X1;
                    var dy = s.Y2 - s.Y1;
                    var l2 = dx * dx + dy * dy;
                    if (!(l2 > 0)) continue;
                    var t = ((bx - s.X1) * dx + (by - s.Y1) * dy) / l2;
                    const double E = 1e-12;
                    if (t >= -E && t <= 1 + E) output.Add(new Pt(s.X1 + dx * t, s.Y1 + dy * t));
                    break;
                }
                case InfPrim inf:
                {
                    var t = (bx - inf.X) * inf.Dx + (by - inf.Y) * inf.Dy;
                    if (!inf.Ray || t >= 0) output.Add(new Pt(inf.X + inf.Dx * t, inf.Y + inf.Dy * t));
                    break;
                }
                case ArcPrim a:
                {
                    var vx = bx - a.Cx;
                    var vy = by - a.Cy;
                    if (vx == 0 && vy == 0) continue;
                    var ang = Math.Atan2(vy, vx);
                    var sw = a.A1 - a.A0;
                    foreach (var q in (double[])[ang, ang + Math.PI])
                        if (a.Full || Vec.AngleInSweep(q, a.A0, sw, 1e-12))
                            output.Add(new Pt(a.Cx + a.R * Math.Cos(q), a.Cy + a.R * Math.Sin(q)));
                    break;
                }
                case PlPrim pl:
                    PlFeet(pl, bx, by, output);
                    break;
            }
        }
        return Vec.DedupePoints(output, Intersect.HitMergeTol(Vec.TolFor(bx, by), size));
    }

    private static void CircleTangents(List<Pt> output, double cx, double cy, double r, double a0, double sweep, bool full, double bx, double by)
    {
        var vx = bx - cx;
        var vy = by - cy;
        var d = Math.Sqrt(vx * vx + vy * vy);
        if (!(d > r * (1 + 1e-12))) return;
        var phi = Math.Atan2(vy, vx);
        var al = Math.Acos(r / d);
        foreach (var ang in (double[])[phi - al, phi + al])
            if (full || Vec.AngleInSweep(ang, a0, sweep, 1e-12))
                output.Add(new Pt(cx + r * Math.Cos(ang), cy + r * Math.Sin(ang)));
    }

    /// <summary>Points where a line through (bx, by) touches a circle, arc or ellipse.</summary>
    public static List<Pt> TangentsFrom(Entity ent, double bx, double by)
    {
        var output = new List<Pt>();
        if (ent is EllipseEntity e)
        {
            var (a, b, ux, uy) = Ellipse.Axes(e);
            if (!(a > 0 && b > 0)) return output;
            var dx = bx - e.Cx;
            var dy = by - e.Cy;
            var u = (dx * ux + dy * uy) / a;
            var v = (-dx * uy + dy * ux) / b;
            var d = Math.Sqrt(u * u + v * v);
            if (!(d > 1 + 1e-12)) return output;
            var phi = Math.Atan2(v, u);
            var al = Math.Acos(1 / d);
            var full = Ellipse.IsFull(e);
            var sw = Ellipse.Sweep(e);
            foreach (var t in (double[])[phi - al, phi + al])
                if (full || Vec.AngleInSweep(t, Vec.NormAngle(e.Start), sw, 1e-12))
                    output.Add(Ellipse.Point(e, t));
            return output;
        }
        foreach (var p in Prims.ToPrims(ent))
            if (p is ArcPrim a) CircleTangents(output, a.Cx, a.Cy, a.R, a.A0, a.A1 - a.A0, a.Full, bx, by);
        return output;
    }

    /// <summary>
    /// Geometric center: area centroid of a closed polyline, center of a circle
    /// or full ellipse. Null otherwise.
    /// </summary>
    public static Pt? GeometricCenter(Entity ent)
    {
        if (ent is PolylineEntity { Closed: true } pl && pl.Pts.Count >= 6)
        {
            var c = Measure.CentroidPolyline(pl.Pts);
            return c is { } cc ? new Pt(cc.X, cc.Y) : null;
        }
        if (ent is CircleEntity circle) return new Pt(circle.Cx, circle.Cy);
        if (ent is EllipseEntity e && Ellipse.IsFull(e)) return new Pt(e.Cx, e.Cy);
        return null;
    }
}
