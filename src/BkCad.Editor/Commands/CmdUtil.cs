// Ported from reference/everything/src/cad/src/editor/commands/util.js (AGPL-3.0-only).
//
// Small geometric helpers shared by commands.

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Editor.Commands;

public static class CmdUtil
{
    public const double Tau = Math.PI * 2;

    public static double Norm(double a) => ((a % Tau) + Tau) % Tau;
    public static double Dist(Pt a, Pt b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
    public static double AngleOf(Pt a, Pt b) => Math.Atan2(b.Y - a.Y, b.X - a.X);
    public static Pt Polar(Pt p, double a, double d) => new(p.X + Math.Cos(a) * d, p.Y + Math.Sin(a) * d);

    public readonly record struct Circ(double Cx, double Cy, double R);
    public sealed record ArcSpec(double Cx, double Cy, double R, double Start, double End);

    /// <summary>Circle through three points, or null when collinear.</summary>
    public static Circ? Circle3(Pt a, Pt b, Pt c)
    {
        // Relative to a, so points far from the origin keep their precision.
        var bx = b.X - a.X;
        var by = b.Y - a.Y;
        var cx = c.X - a.X;
        var cy = c.Y - a.Y;
        var b2 = bx * bx + by * by;
        var c2 = cx * cx + cy * cy;
        var d = 2 * (bx * cy - by * cx);
        if (!(Math.Abs(d) > 1e-12 * Math.Max(b2, c2))) return null;
        var ux = (cy * b2 - by * c2) / d;
        var uy = (bx * c2 - cx * b2) / d;
        return new Circ(a.X + ux, a.Y + uy, Math.Sqrt(ux * ux + uy * uy));
    }

    /// <summary>Arc fields from start, a point on the arc, and end.</summary>
    public static ArcSpec? Arc3(Pt a, Pt b, Pt c)
    {
        if (Circle3(a, b, c) is not { } k) return null;
        var s = Math.Atan2(a.Y - k.Cy, a.X - k.Cx);
        var e = Math.Atan2(c.Y - k.Cy, c.X - k.Cx);
        var m = Math.Atan2(b.Y - k.Cy, b.X - k.Cx);
        if (Norm(m - s) > Norm(e - s)) (s, e) = (e, s);
        return new ArcSpec(k.Cx, k.Cy, k.R, Norm(s), Norm(e));
    }

    /// <summary>
    /// Bulge for a polyline arc segment that starts at p, leaves in direction
    /// (tx, ty) (unit), and ends at q.
    /// </summary>
    public static double TangentBulge(Pt p, double tx, double ty, Pt q)
    {
        var cx = q.X - p.X;
        var cy = q.Y - p.Y;
        var cl = Math.Sqrt(cx * cx + cy * cy);
        if (cl < 1e-12) return 0;
        // Angle between the tangent and the chord; the sweep is twice that.
        var cross = tx * cy - ty * cx;
        var dot = tx * cx + ty * cy;
        var half = Math.Atan2(cross, dot);
        return Math.Tan(half / 2);
    }

    /// <summary>Unit tangent at the end of the last segment of a polyline vertex list.</summary>
    public static (double X, double Y)? EndTangent(IReadOnlyList<(Pt P, double B)> verts)
    {
        var n = verts.Count;
        if (n < 2) return null;
        var a = verts[n - 2];
        var b = verts[n - 1];
        var dx = b.P.X - a.P.X;
        var dy = b.P.Y - a.P.Y;
        var l = Math.Sqrt(dx * dx + dy * dy);
        if (l < 1e-12) return null;
        var ux = dx / l;
        var uy = dy / l;
        if (a.B != 0)
        {
            // Rotate the chord direction by half the sweep to get the end tangent.
            var sweep = 4 * Math.Atan(a.B);
            var r = sweep / 2;
            var c = Math.Cos(r);
            var s = Math.Sin(r);
            (ux, uy) = (ux * c - uy * s, ux * s + uy * c);
        }
        return (ux, uy);
    }

    /// <summary>Points of a regular polygon.</summary>
    public static List<double> PolygonPoints(Pt c, int n, double r, double a0, bool circumscribed)
    {
        var R = circumscribed ? r / Math.Cos(Math.PI / n) : r;
        var start = circumscribed ? a0 + Math.PI / n : a0;
        var pts = new List<double>(n * 3);
        for (var i = 0; i < n; i++)
        {
            var a = start + i * Tau / n;
            pts.Add(c.X + R * Math.Cos(a));
            pts.Add(c.Y + R * Math.Sin(a));
            pts.Add(0);
        }
        return pts;
    }

    /// <summary>
    /// Offset curves used for tangent-tangent-radius circles: a line becomes
    /// two parallel lines at distance r, a circle becomes concentric circles.
    /// </summary>
    private readonly record struct Ana(bool IsCircle, double X, double Y, double Dx, double Dy, double R);

    private static List<Ana> OffsetsFor(Entity ent, double r)
    {
        if (ent is LineEntity line)
        {
            var dx = line.X2 - line.X1;
            var dy = line.Y2 - line.Y1;
            var l = Math.Sqrt(dx * dx + dy * dy);
            var nx = -dy / l;
            var ny = dx / l;
            return
            [
                new Ana(false, line.X1 + nx * r, line.Y1 + ny * r, dx / l, dy / l, 0),
                new Ana(false, line.X1 - nx * r, line.Y1 - ny * r, dx / l, dy / l, 0),
            ];
        }
        if (ent is CircleEntity or ArcEntity)
        {
            double cx, cy, rr;
            if (ent is CircleEntity c) { cx = c.Cx; cy = c.Cy; rr = c.R; }
            else { var a = (ArcEntity)ent; cx = a.Cx; cy = a.Cy; rr = a.R; }
            var output = new List<Ana> { new(true, cx, cy, 0, 0, rr + r) };
            if (rr - r > 1e-12) output.Add(new Ana(true, cx, cy, 0, 0, rr - r));
            if (r - rr > 1e-12) output.Add(new Ana(true, cx, cy, 0, 0, r - rr));
            return output;
        }
        return new List<Ana>();
    }

    private static List<(double X, double Y)> IntersectAnalytic(Ana a, Ana b)
    {
        if (!a.IsCircle && !b.IsCircle)
        {
            var den = a.Dx * b.Dy - a.Dy * b.Dx;
            if (Math.Abs(den) < 1e-12) return new List<(double, double)>();
            var t = ((b.X - a.X) * b.Dy - (b.Y - a.Y) * b.Dx) / den;
            return new List<(double, double)> { (a.X + a.Dx * t, a.Y + a.Dy * t) };
        }
        if (a.IsCircle && !b.IsCircle) return IntersectAnalytic(b, a);
        if (!a.IsCircle && b.IsCircle)
        {
            var fx = a.X - b.X;
            var fy = a.Y - b.Y;
            var B = fx * a.Dx + fy * a.Dy;
            var C = fx * fx + fy * fy - b.R * b.R;
            var disc = B * B - C;
            if (disc < -1e-12) return new List<(double, double)>();
            var s = Math.Sqrt(Math.Max(0, disc));
            return new List<(double, double)> { (a.X + a.Dx * (-B - s), a.Y + a.Dy * (-B - s)), (a.X + a.Dx * (-B + s), a.Y + a.Dy * (-B + s)) };
        }
        else
        {
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var d = Math.Sqrt(dx * dx + dy * dy);
            if (d < 1e-12 || d > a.R + b.R + 1e-9 || d < Math.Abs(a.R - b.R) - 1e-9) return new List<(double, double)>();
            var l = (a.R * a.R - b.R * b.R + d * d) / (2 * d);
            var hh = Math.Sqrt(Math.Max(0, a.R * a.R - l * l));
            var mx = a.X + dx * l / d;
            var my = a.Y + dy * l / d;
            return new List<(double, double)> { (mx + dy * hh / d, my - dx * hh / d), (mx - dy * hh / d, my + dx * hh / d) };
        }
    }

    /// <summary>
    /// Circle of radius r tangent to two lines/circles/arcs, nearest to the
    /// pick points p1 and p2. Returns null when no candidate exists.
    /// </summary>
    public static Circ? CircleTTR(Entity e1, Pt p1, Entity e2, Pt p2, double r)
    {
        Circ? best = null;
        var bestD = double.PositiveInfinity;
        foreach (var a in OffsetsFor(e1, r))
        {
            foreach (var b in OffsetsFor(e2, r))
            {
                foreach (var c in IntersectAnalytic(a, b))
                {
                    // Prefer the candidate whose tangent points are near the picks.
                    double d;
                    var t1 = Nearest.ClosestPoint(e1, c.X, c.Y);
                    var t2 = Nearest.ClosestPoint(e2, c.X, c.Y);
                    if (t1 != null && t2 != null)
                        d = Math.Sqrt((t1.X - p1.X) * (t1.X - p1.X) + (t1.Y - p1.Y) * (t1.Y - p1.Y))
                          + Math.Sqrt((t2.X - p2.X) * (t2.X - p2.X) + (t2.Y - p2.Y) * (t2.Y - p2.Y));
                    else
                        d = Math.Sqrt((c.X - p1.X) * (c.X - p1.X) + (c.Y - p1.Y) * (c.Y - p1.Y))
                          + Math.Sqrt((c.X - p2.X) * (c.X - p2.X) + (c.Y - p2.Y) * (c.Y - p2.Y));
                    if (d < bestD)
                    {
                        bestD = d;
                        best = new Circ(c.X, c.Y, r);
                    }
                }
            }
        }
        return best;
    }

    /// <summary>Copy of an entity with no id (for adding as a new object).</summary>
    public static Entity Fresh(Entity ent)
    {
        var copy = ent.Clone();
        copy.Id = 0;
        return copy;
    }

    /// <summary>Closed boundary loops (hatch format) from a closed entity, or null.</summary>
    public static List<double>? LoopFromEntity(Entity ent)
    {
        if (ent is CircleEntity circle)
            return [circle.Cx + circle.R, circle.Cy, 1, circle.Cx - circle.R, circle.Cy, 1];
        if (ent is PolylineEntity poly && (poly.Closed || ClosesItself(poly.Pts)))
        {
            var p = new List<double>(poly.Pts);
            if (!poly.Closed) p.RemoveRange(p.Count - 3, 3);
            return p;
        }
        if (ent is EllipseEntity || ent is SplineEntity)
        {
            // Elliptical arcs are open, like arcs.
            if (ent is EllipseEntity el && !Ellipse.IsFull(el)) return null;
            var prims = Prims.ToPrims(ent);
            var output = new List<double>();
            foreach (var pr in prims)
                if (pr is PlPrim pl)
                    for (var i = 0; i < pl.Pts.Count; i += 2)
                    {
                        output.Add(pl.Pts[i]);
                        output.Add(pl.Pts[i + 1]);
                        output.Add(0);
                    }
            // A spline is a boundary only when it ends where it starts, as a polyline is.
            if (ent is SplineEntity && !ClosesItself(output)) return null;
            return output.Count >= 9 ? output : null;
        }
        return null;
    }

    private static bool ClosesItself(IReadOnlyList<double> p)
    {
        var n = p.Count / 3;
        return n > 2 && Math.Sqrt((p[0] - p[(n - 1) * 3]) * (p[0] - p[(n - 1) * 3]) + (p[1] - p[(n - 1) * 3 + 1]) * (p[1] - p[(n - 1) * 3 + 1])) < 1e-9;
    }
}
