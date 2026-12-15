// Ported from reference/everything/src/parametric/src/sketch/geom.ts (AGPL-3.0-only).
// 2D sketch geometry: lookups, tessellation, projections and intersections.

using BkCad.Parametric.Model;

namespace BkCad.Parametric.Sketch;

public static class SketchGeom
{
    public const string ORIGIN_ID = "O";

    /// <summary>Circle centre through three points; null when the points are collinear.</summary>
    public static Vec2? Circumcenter(Vec2 a, Vec2 b, Vec2 c)
    {
        // Work relative to a picked point. Squaring world coordinates loses small
        // radii when the sketch is far from the origin.
        var bx = b.X - a.X; var by = b.Y - a.Y;
        var cx = c.X - a.X; var cy = c.Y - a.Y;
        var d = 2 * (bx * cy - by * cx);
        if (Math.Abs(d) < 1e-12) return null;
        var b2 = bx * bx + by * by; var c2 = cx * cx + cy * cy;
        return new Vec2(a.X + (b2 * cy - c2 * by) / d, a.Y + (bx * c2 - cx * b2) / d);
    }

    public static bool IsCurve(SkEntity e) => e.T != "point";

    public static List<string> PointIdsOf(SkEntity e) => e switch
    {
        SkPoint => new List<string> { e.Id },
        SkLine l => new List<string> { l.A, l.B },
        SkCircle c => new List<string> { c.C },
        SkArc a => new List<string> { a.C, a.A, a.B },
        SkSpline s => new List<string>(s.Pts),
        _ => new List<string>(),
    };

    public static double ArcRadius(SketchIndex ix, SkArc a) => Vec.Dist2(ix.Pt(a.C), ix.Pt(a.A));

    /// <summary>Start angle and positive sweep of an arc (counter-clockwise).</summary>
    public static (double Start, double Sweep, double R, Vec2 C) ArcAngles(SketchIndex ix, SkArc a)
    {
        var c = ix.Pt(a.C);
        var pa = ix.Pt(a.A);
        var pb = ix.Pt(a.B);
        var start = Vec.Angle2(Vec.Sub2(pa, c));
        var sweep = Vec.Wrap2Pi(Vec.Angle2(Vec.Sub2(pb, c)) - start);
        if (sweep < 1e-9) sweep = 2 * Math.PI;
        return (start, sweep, Vec.Dist2(c, pa), c);
    }

    public static Vec2 ArcMid(SketchIndex ix, SkArc a)
    {
        var (start, sweep, r, c) = ArcAngles(ix, a);
        var t = start + sweep / 2;
        return new Vec2(c.X + r * Math.Cos(t), c.Y + r * Math.Sin(t));
    }

    // ---- Splines: centripetal Catmull-Rom through points, as cubic Beziers ----

    public static List<Vec2[]> SplineBeziers(List<Vec2> pts)
    {
        var n = pts.Count;
        var outp = new List<Vec2[]>();
        if (n < 2) return outp;
        if (n == 2)
        {
            var a = pts[0]; var b = pts[1];
            outp.Add(new[]
            {
                a,
                new Vec2(a.X + (b.X - a.X) / 3, a.Y + (b.Y - a.Y) / 3),
                new Vec2(a.X + (2 * (b.X - a.X)) / 3, a.Y + (2 * (b.Y - a.Y)) / 3),
                b,
            });
            return outp;
        }
        Vec2 Ext(Vec2 p, Vec2 q) => new(2 * p.X - q.X, 2 * p.Y - q.Y);
        // A closed spline (ending where it starts) runs smoothly through that
        // point, as through the others, instead of making a corner there.
        var closed = n >= 4 && pts[0].X == pts[n - 1].X && pts[0].Y == pts[n - 1].Y;
        for (var i = 0; i < n - 1; i++)
        {
            var p0 = i > 0 ? pts[i - 1] : closed ? pts[n - 2] : Ext(pts[0], pts[1]);
            var p1 = pts[i];
            var p2 = pts[i + 1];
            var p3 = i + 2 < n ? pts[i + 2] : closed ? pts[1] : Ext(pts[n - 1], pts[n - 2]);
            var d1 = Math.Pow(Math.Max(Vec.Dist2(p0, p1), 1e-12), 0.5);
            var d2 = Math.Pow(Math.Max(Vec.Dist2(p1, p2), 1e-12), 0.5);
            var d3 = Math.Pow(Math.Max(Vec.Dist2(p2, p3), 1e-12), 0.5);
            // Barry-Goldman tangents for centripetal parameterization.
            var t1 = new Vec2(
                (p1.X - p0.X) / d1 - (p2.X - p0.X) / (d1 + d2) + (p2.X - p1.X) / d2,
                (p1.Y - p0.Y) / d1 - (p2.Y - p0.Y) / (d1 + d2) + (p2.Y - p1.Y) / d2);
            var t2 = new Vec2(
                (p2.X - p1.X) / d2 - (p3.X - p1.X) / (d2 + d3) + (p3.X - p2.X) / d3,
                (p2.Y - p1.Y) / d2 - (p3.Y - p1.Y) / (d2 + d3) + (p3.Y - p2.Y) / d3);
            outp.Add(new[]
            {
                p1,
                new Vec2(p1.X + (t1.X * d2) / 3, p1.Y + (t1.Y * d2) / 3),
                new Vec2(p2.X - (t2.X * d2) / 3, p2.Y - (t2.Y * d2) / 3),
                p2,
            });
        }
        return outp;
    }

    public static Vec2 BezierPoint(Vec2[] b, double t)
    {
        var u = 1 - t;
        var a = u * u * u; var c1 = 3 * u * u * t; var c2 = 3 * u * t * t; var d = t * t * t;
        return new Vec2(a * b[0].X + c1 * b[1].X + c2 * b[2].X + d * b[3].X, a * b[0].Y + c1 * b[1].Y + c2 * b[2].Y + d * b[3].Y);
    }

    /// <summary>
    /// Polyline approximation of a curve. `tol` is the maximum chord error in
    /// sketch units.
    /// </summary>
    public static Vec2[] Tessellate(SketchIndex ix, SkEntity e, double tol = 0.01)
    {
        switch (e)
        {
            case SkLine l:
                return new[] { ix.Pt(l.A), ix.Pt(l.B) };
            case SkCircle c:
            {
                var ctr = ix.Pt(c.C);
                var n = SegmentsFor(c.R, 2 * Math.PI, tol);
                var outp = new Vec2[n + 1];
                for (var i = 0; i <= n; i++)
                {
                    var t = ((double)i / n) * 2 * Math.PI;
                    outp[i] = new Vec2(ctr.X + c.R * Math.Cos(t), ctr.Y + c.R * Math.Sin(t));
                }
                return outp;
            }
            case SkArc a:
            {
                var (start, sweep, r, center) = ArcAngles(ix, a);
                var n = SegmentsFor(r, sweep, tol);
                var outp = new List<Vec2> { ix.Pt(a.A) };
                for (var i = 1; i < n; i++)
                {
                    var t = start + ((double)i / n) * sweep;
                    outp.Add(new Vec2(center.X + r * Math.Cos(t), center.Y + r * Math.Sin(t)));
                }
                outp.Add(ix.Pt(a.B));
                return outp.ToArray();
            }
            case SkSpline s:
            {
                var bz = SplineBeziers(s.Pts.Select(p => ix.Pt(p)).ToList());
                var outp = new List<Vec2>();
                foreach (var b in bz)
                {
                    var span = Vec.Dist2(b[0], b[1]) + Vec.Dist2(b[1], b[2]) + Vec.Dist2(b[2], b[3]);
                    var n = Math.Max(4, Math.Min(64, Math.Ceiling(Math.Sqrt(span / Math.Max(tol, 1e-6)))));
                    for (var i = outp.Count > 0 ? 1 : 0; i <= n; i++) outp.Add(BezierPoint(b, (double)i / n));
                }
                return outp.ToArray();
            }
            default:
                return Array.Empty<Vec2>();
        }
    }

    public static int SegmentsFor(double r, double sweep, double tol)
    {
        if (r <= tol) return (int)Math.Max(4, Math.Ceiling(sweep / (Math.PI / 4)));
        var step = 2 * Math.Acos(Math.Max(-1, Math.Min(1, 1 - tol / r)));
        return (int)Math.Max(4, Math.Min(512, Math.Ceiling(sweep / Math.Max(step, 1e-3))));
    }

    /// <summary>Closest point on segment ab to p, with parameter t in [0,1].</summary>
    public static (Vec2 Q, double T, double D) ClosestOnSegment(Vec2 p, Vec2 a, Vec2 b)
    {
        var ab = Vec.Sub2(b, a);
        var l2 = Vec.Dot2(ab, ab);
        var t = l2 < 1e-24 ? 0 : Vec.Dot2(Vec.Sub2(p, a), ab) / l2;
        t = Math.Max(0, Math.Min(1, t));
        var q = new Vec2(a.X + ab.X * t, a.Y + ab.Y * t);
        return (q, t, Vec.Dist2(p, q));
    }

    /// <summary>
    /// Distance from p to a curve (using its tessellation for splines). With
    /// `within`, a spline segment whose control points all lie farther away is
    /// skipped (a cubic stays inside their bounds) and the result may be Infinity:
    /// snapping and picking ask only about nearby curves, and tessellating every
    /// spline on each pointer move was most of their cost.
    /// </summary>
    public static (double D, Vec2 Q) DistanceToCurve(SketchIndex ix, SkEntity e, Vec2 p, double within = double.PositiveInfinity)
    {
        switch (e)
        {
            case SkLine l:
            {
                var r = ClosestOnSegment(p, ix.Pt(l.A), ix.Pt(l.B));
                return (r.D, r.Q);
            }
            case SkCircle c:
            {
                var ctr = ix.Pt(c.C);
                var v = Vec.Sub2(p, ctr);
                var len = Vec.Len2(v);
                if (len == 0) len = 1e-12;
                var q = new Vec2(ctr.X + (v.X / len) * c.R, ctr.Y + (v.Y / len) * c.R);
                return (Math.Abs(len - c.R), q);
            }
            case SkArc a:
            {
                var (start, sweep, r, ctr) = ArcAngles(ix, a);
                var v = Vec.Sub2(p, ctr);
                var ang = Vec.Wrap2Pi(Vec.Angle2(v) - start);
                if (ang <= sweep)
                {
                    var len = Vec.Len2(v);
                    if (len == 0) len = 1e-12;
                    return (Math.Abs(len - r), new Vec2(ctr.X + (v.X / len) * r, ctr.Y + (v.Y / len) * r));
                }
                var pa = ix.Pt(a.A); var pb = ix.Pt(a.B);
                var da = Vec.Dist2(p, pa); var db = Vec.Dist2(p, pb);
                return da < db ? (da, pa) : (db, pb);
            }
            case SkSpline s:
            {
                var best = (D: double.PositiveInfinity, Q: p);
                // The same points tessellate() makes at this tolerance, segment by segment.
                const double tol = 0.005;
                foreach (var b in SplineBeziers(s.Pts.Select(id => ix.Pt(id)).ToList()))
                {
                    if (within < double.PositiveInfinity)
                    {
                        var x0 = Math.Min(Math.Min(b[0].X, b[1].X), Math.Min(b[2].X, b[3].X));
                        var x1 = Math.Max(Math.Max(b[0].X, b[1].X), Math.Max(b[2].X, b[3].X));
                        var y0 = Math.Min(Math.Min(b[0].Y, b[1].Y), Math.Min(b[2].Y, b[3].Y));
                        var y1 = Math.Max(Math.Max(b[0].Y, b[1].Y), Math.Max(b[2].Y, b[3].Y));
                        if (Math.Sqrt(Math.Pow(Math.Max(Math.Max(x0 - p.X, 0), p.X - x1), 2) + Math.Pow(Math.Max(Math.Max(y0 - p.Y, 0), p.Y - y1), 2)) > within) continue;
                    }
                    var span = Vec.Dist2(b[0], b[1]) + Vec.Dist2(b[1], b[2]) + Vec.Dist2(b[2], b[3]);
                    var n = Math.Max(4, Math.Min(64, Math.Ceiling(Math.Sqrt(span / tol))));
                    var prev = b[0];
                    for (var i = 1; i <= n; i++)
                    {
                        var q = BezierPoint(b, (double)i / n);
                        var r = ClosestOnSegment(p, prev, q);
                        if (r.D < best.D) best = (r.D, r.Q);
                        prev = q;
                    }
                }
                return best;
            }
            default:
                return (double.PositiveInfinity, p);
        }
    }

    // ---- Intersections (for trim / extend) ----

    public sealed class Prim
    {
        public string Kind = "seg"; // "seg" | "circ"
        public Vec2 A;
        public Vec2 B;
        public Vec2 C;
        public double R;
        /// <summary>Arc limits; null for a full circle.</summary>
        public double? Start;
        public double? Sweep;
    }

    public static List<Prim> PrimsOf(SketchIndex ix, SkEntity e)
    {
        switch (e)
        {
            case SkLine l:
                return new List<Prim> { new() { Kind = "seg", A = ix.Pt(l.A), B = ix.Pt(l.B) } };
            case SkCircle c:
                return new List<Prim> { new() { Kind = "circ", C = ix.Pt(c.C), R = c.R } };
            case SkArc a:
            {
                var (start, sweep, r, c) = ArcAngles(ix, a);
                return new List<Prim> { new() { Kind = "circ", C = c, R = r, Start = start, Sweep = sweep } };
            }
            case SkSpline s:
            {
                var poly = Tessellate(ix, s, 0.002);
                var outp = new List<Prim>();
                for (var i = 0; i + 1 < poly.Length; i++) outp.Add(new Prim { Kind = "seg", A = poly[i], B = poly[i + 1] });
                return outp;
            }
            default:
                return new List<Prim>();
        }
    }

    private static bool OnArc(Prim p, Vec2 pt)
    {
        if (p.Start is not { } start || p.Sweep is not { } sweep) return true;
        var ang = Vec.Wrap2Pi(Vec.Angle2(Vec.Sub2(pt, p.C)) - start);
        return ang <= sweep + 1e-9 || ang >= 2 * Math.PI - 1e-9;
    }

    /// <summary>Intersection points of two primitives (segments clipped, arcs limited).</summary>
    public static List<Vec2> IntersectPrims(Prim p, Prim q, bool extendFirst = false)
    {
        var outp = new List<Vec2>();
        if (p.Kind == "seg" && q.Kind == "seg")
        {
            var r = Vec.Sub2(p.B, p.A);
            var s = Vec.Sub2(q.B, q.A);
            var den = Vec.Cross2(r, s);
            if (Math.Abs(den) < 1e-14) return outp;
            var qp = Vec.Sub2(q.A, p.A);
            var t = Vec.Cross2(qp, s) / den;
            var u = Vec.Cross2(qp, r) / den;
            const double e = 1e-9;
            if ((extendFirst || (t >= -e && t <= 1 + e)) && u >= -e && u <= 1 + e) outp.Add(new Vec2(p.A.X + r.X * t, p.A.Y + r.Y * t));
            return outp;
        }
        if (p.Kind == "circ" && q.Kind == "circ")
        {
            var d = Vec.Dist2(p.C, q.C);
            var r0 = p.R; var r1 = q.R;
            if (d < 1e-12 || d > r0 + r1 + 1e-9 || d < Math.Abs(r0 - r1) - 1e-9) return outp;
            // Anchor the chord on the smaller circle: subtracting its offset from a
            // much larger radius can erase the chord entirely. Factor the difference
            // of the two largest squared lengths before adding the smallest square.
            var swapped = r0 > r1;
            var small = swapped ? q : p;
            var r = Math.Min(r0, r1); var R = Math.Max(r0, r1);
            var a = (d > r
                ? (d - R) * (d + R) + r * r
                : (r - R) * (r + R) + d * d) / (2 * d);
            var h = Math.Sqrt(Math.Max(0, (r - a) * (r + a)));
            var ex = new Vec2((q.C.X - p.C.X) / d, (q.C.Y - p.C.Y) / d);
            var offset = swapped ? -a : a;
            var m = new Vec2(small.C.X + ex.X * offset, small.C.Y + ex.Y * offset);
            var pts = h < 1e-12
                ? new List<Vec2> { m }
                : new List<Vec2> { new(m.X - ex.Y * h, m.Y + ex.X * h), new(m.X + ex.Y * h, m.Y - ex.X * h) };
            return pts.Where(x => (extendFirst || OnArc(p, x)) && OnArc(q, x)).ToList();
        }
        var seg = p.Kind == "seg" ? p : q;
        var circ = p.Kind == "seg" ? q : p;
        var dd = Vec.Sub2(seg.B, seg.A);
        var f = Vec.Sub2(seg.A, circ.C);
        var length = Math.Sqrt(dd.X * dd.X + dd.Y * dd.Y);
        if (length < 1e-12) return outp;
        var ux = dd.X / length; var uy = dd.Y / length;
        // Intersect around the circle's perpendicular projection onto the line.
        // The quadratic discriminant subtracts enormous nearly equal products for
        // long lines, losing both roots (or inventing an intersection on a miss).
        var perpendicular = ux * f.Y - uy * f.X;
        var distance = Math.Abs(perpendicular); var radius = circ.R;
        // A line tangent to the circle (a slot side ending where it touches) can
        // miss it by rounding; it touches, as two circles within 1e-9 do.
        if (distance > radius + 1e-9 * Math.Max(1, radius)) return outp;
        var halfChord = distance >= radius ? 0 : Math.Sqrt((radius - distance) * (radius + distance));
        var along = -(f.X * ux + f.Y * uy);
        var center = new Vec2(circ.C.X - uy * perpendicular, circ.C.Y + ux * perpendicular);
        double[] offsets = halfChord < 1e-12 ? new double[] { 0 } : new[] { -halfChord, halfChord };
        var segIsFirst = p.Kind == "seg";
        foreach (var off in offsets)
        {
            var t = (along + off) / length;
            var pt = new Vec2(center.X + ux * off, center.Y + uy * off);
            var segOk = (segIsFirst && extendFirst) || (t >= -1e-9 && t <= 1 + 1e-9);
            var arcOk = (!segIsFirst && extendFirst) || OnArc(circ, pt);
            if (segOk && arcOk) outp.Add(pt);
        }
        return outp;
    }

    /// <summary>Parameter of a point along a curve, used to order trim cut points.</summary>
    public static double CurveParam(SketchIndex ix, SkEntity e, Vec2 p)
    {
        switch (e)
        {
            case SkLine l:
            {
                var a = ix.Pt(l.A); var b = ix.Pt(l.B);
                var ab = Vec.Sub2(b, a);
                var l2 = Vec.Dot2(ab, ab);
                return Vec.Dot2(Vec.Sub2(p, a), ab) / (l2 == 0 ? 1 : l2);
            }
            case SkCircle c:
                return Vec.Wrap2Pi(Vec.Angle2(Vec.Sub2(p, ix.Pt(c.C))));
            case SkArc arc:
            {
                var (start, sweep, _, _) = ArcAngles(ix, arc);
                var a = Vec.Wrap2Pi(Vec.Angle2(Vec.Sub2(p, ix.Pt(arc.C))) - start);
                if (a > sweep + 1e-9 && a > Math.PI + sweep / 2) a -= 2 * Math.PI;
                return a / sweep;
            }
            case SkSpline s:
            {
                var poly = Tessellate(ix, s, 0.002);
                var best = double.PositiveInfinity; var bestT = 0.0; var acc = 0.0; var total = 0.0;
                for (var i = 0; i + 1 < poly.Length; i++) total += Vec.Dist2(poly[i], poly[i + 1]);
                for (var i = 0; i + 1 < poly.Length; i++)
                {
                    var r = ClosestOnSegment(p, poly[i], poly[i + 1]);
                    var seg = Vec.Dist2(poly[i], poly[i + 1]);
                    if (r.D < best) { best = r.D; bestT = (acc + r.T * seg) / (total == 0 ? 1 : total); }
                    acc += seg;
                }
                return bestT;
            }
            default:
                return 0;
        }
    }

    public static Vec2 LineDir(SketchIndex ix, SkLine l) => Vec.Sub2(ix.Pt(l.B), ix.Pt(l.A));

    public static (Vec2 C, double R) CircleCenterRadius(SketchIndex ix, SkEntity e) => e switch
    {
        SkCircle c => (ix.Pt(c.C), c.R),
        SkArc a => (ix.Pt(a.C), ArcRadius(ix, a)),
        _ => (Vec2.Zero, 0),
    };

    public static List<Vec2> SplinePoints(SketchIndex ix, SkSpline s) => s.Pts.Select(p => ix.Pt(p)).ToList();

    /// <summary>Axis-aligned bounds of all sketch geometry.</summary>
    public static (Vec2 Min, Vec2 Max)? SketchBounds(SketchIndex ix)
    {
        var minX = double.PositiveInfinity; var minY = double.PositiveInfinity; var maxX = double.NegativeInfinity; var maxY = double.NegativeInfinity;
        void AddP(Vec2 p)
        {
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
        foreach (var e in ix.Entities)
        {
            if (e is SkPoint pt) AddP(new Vec2(pt.X, pt.Y));
            else if (e is SkCircle c)
            {
                var ctr = ix.Pt(c.C);
                AddP(new Vec2(ctr.X - c.R, ctr.Y - c.R));
                AddP(new Vec2(ctr.X + c.R, ctr.Y + c.R));
            }
            else foreach (var p in Tessellate(ix, e, 0.1)) AddP(p);
        }
        return minX == double.PositiveInfinity ? null : (new Vec2(minX, minY), new Vec2(maxX, maxY));
    }
}

public sealed class SketchIndex
{
    public readonly Dictionary<string, SkEntity> ById = new();
    public readonly List<SkEntity> Entities;

    public SketchIndex(List<SkEntity> entities)
    {
        Entities = entities;
        foreach (var e in entities) ById[e.Id] = e;
    }

    public SkEntity? Get(string id) => ById.TryGetValue(id, out var e) ? e : null;

    public Vec2 Pt(string id)
    {
        if (id == SketchGeom.ORIGIN_ID) return Vec2.Zero;
        var e = Get(id);
        return e is SkPoint p ? new Vec2(p.X, p.Y) : new Vec2(double.NaN, double.NaN);
    }

    /// <summary>Curves referencing a point id.</summary>
    public List<SkEntity> CurvesUsing(string pointId)
    {
        var outp = new List<SkEntity>();
        foreach (var e in Entities)
        {
            if (e is SkLine l && (l.A == pointId || l.B == pointId)) outp.Add(e);
            else if (e is SkArc a && (a.A == pointId || a.B == pointId || a.C == pointId)) outp.Add(e);
            else if (e is SkCircle c && c.C == pointId) outp.Add(e);
            else if (e is SkSpline s && s.Pts.Contains(pointId)) outp.Add(e);
        }
        return outp;
    }
}
