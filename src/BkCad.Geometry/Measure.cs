// Ported from reference/everything/src/cad/src/core/geom/measure.js (AGPL-3.0-only).
//
// Lengths, areas and centroids.

using BkCad.Core;

namespace BkCad.Geometry;

public static class Measure
{
    private static readonly double[] Gx = [0, -0.5384693101056831, 0.5384693101056831, -0.906179845938664, 0.906179845938664];
    private static readonly double[] Gw = [0.5688888888888889, 0.4786286704993665, 0.4786286704993665, 0.2369268850561891, 0.2369268850561891];

    private static double Gauss5(Func<double, double> f, double a, double b)
    {
        var h = (b - a) / 2;
        var m = (a + b) / 2;
        double s = 0;
        for (var i = 0; i < 5; i++) s += Gw[i] * f(m + h * Gx[i]);
        return s * h;
    }

    private static double Adapt(Func<double, double> f, double a, double b, double whole, double tol, int depth)
    {
        var m = (a + b) / 2;
        var l = Gauss5(f, a, m);
        var r = Gauss5(f, m, b);
        if (depth >= 24 || Math.Abs(l + r - whole) <= tol) return l + r;
        return Adapt(f, a, m, l, tol / 2, depth + 1) + Adapt(f, m, b, r, tol / 2, depth + 1);
    }

    /// <summary>Adaptive Gauss-Legendre integral of f over [a, b], split into panels first.</summary>
    public static double Integrate(Func<double, double> f, double a, double b, double relTol = 1e-12, int panels = 4)
    {
        if (!(b > a)) return 0;
        double total = 0;
        var parts = new double[panels];
        for (var i = 0; i < panels; i++)
        {
            var x0 = a + (b - a) * i / panels;
            var x1 = a + (b - a) * (i + 1) / panels;
            var g = Gauss5(f, x0, x1);
            parts[i] = g;
            total += Math.Abs(g);
        }
        var tol = Math.Max(relTol * total, 1e-300);
        double s = 0;
        for (var i = 0; i < panels; i++)
        {
            var x0 = a + (b - a) * i / panels;
            var x1 = a + (b - a) * (i + 1) / panels;
            s += Adapt(f, x0, x1, parts[i], tol / panels, 0);
        }
        return s;
    }

    /// <summary>Arc length of an ellipse between parameters t0 and t0 + sweep.</summary>
    public static double EllipseArcLength(EllipseEntity e, double t0, double sweep)
    {
        var (a, b, _, _) = Ellipse.Axes(e);
        if (!(a > 0)) return 0;
        double F(double t)
        {
            var s = Math.Sin(t);
            var c = Math.Cos(t);
            return Math.Sqrt(a * a * s * s + b * b * c * c);
        }
        return Integrate(F, t0, t0 + sweep, 1e-13, Math.Max(4, (int)Math.Ceiling(sweep / Vec.TwoPi * 16)));
    }

    /// <summary>Arc length of a spline over its whole domain.</summary>
    public static double SplineLength(SplineEntity s)
    {
        var br = Spline.Breaks(s);
        double len = 0;
        // Measure a copy moved to the origin: far from it the rounding noise of
        // the control points exceeds the integration tolerance, which then never converges.
        var c = s.Ctrl;
        var local = (SplineEntity)s.Clone();
        var ctrl = new List<double>(c.Count);
        for (var i = 0; i + 1 < c.Count; i += 2)
        {
            ctrl.Add(c[i] - c[0]);
            ctrl.Add(c[i + 1] - c[1]);
        }
        local.Ctrl = ctrl;
        double F(double u)
        {
            var r = Spline.EvalFull(local, u);
            return Math.Sqrt(r.D.X * r.D.X + r.D.Y * r.D.Y);
        }
        for (var k = 0; k + 1 < br.Count; k++) len += Integrate(F, br[k], br[k + 1], 1e-12, 2);
        return len;
    }

    /// <summary>Length of a stride-3 bulged point list.</summary>
    public static double BulgeListLength(IReadOnlyList<double> pts, bool closed)
    {
        var n = pts.Count / 3;
        if (n < 2) return 0;
        var segs = closed ? n : n - 1;
        double len = 0;
        for (var i = 0; i < segs; i++)
        {
            int a = i * 3;
            var b = (i + 1) % n * 3;
            len += Bulge.BulgeLength(pts[a], pts[a + 1], pts[b], pts[b + 1], pts[a + 2]);
        }
        return len;
    }

    /// <summary>Length of an entity (infinity for xline / ray, null when not a curve).</summary>
    public static double? LengthOf(Entity ent)
    {
        switch (ent)
        {
            case LineEntity l:
                return Vec.Dist(l.X1, l.Y1, l.X2, l.Y2);
            case CircleEntity c:
                return Vec.TwoPi * c.R;
            case ArcEntity a:
                return a.R * Vec.CcwSweep(a.Start, a.End);
            case EllipseEntity e:
                return EllipseArcLength(e, Ellipse.IsFull(e) ? 0 : e.Start, Ellipse.Sweep(e));
            case PolylineEntity p:
                return BulgeListLength(p.Pts, p.Closed);
            case SplineEntity s:
                return s.Ctrl.Count >= 4 ? SplineLength(s) : 0;
            case LeaderEntity ld:
            {
                double len = 0;
                var p = ld.Pts;
                for (var i = 0; i + 3 < p.Count; i += 2) len += Vec.Dist(p[i], p[i + 1], p[i + 2], p[i + 3]);
                return len;
            }
            case HatchEntity h:
            {
                double len = 0;
                foreach (var l in h.Loops) len += BulgeListLength(l, true);
                return len;
            }
            case XLineEntity:
            case RayEntity:
                return double.PositiveInfinity;
            case PointEntity:
                return 0;
            default:
                return null;
        }
    }

    /// <summary>
    /// Signed area of a stride-3 bulged point list (positive = CCW). Open lists
    /// are closed with a straight chord.
    /// </summary>
    public static double SignedAreaPolyline(IReadOnlyList<double> pts, bool closed = true)
    {
        var n = pts.Count / 3;
        if (n < 2) return 0;
        // Shift coordinates to the first vertex for precision far from the origin.
        var ox = pts[0];
        var oy = pts[1];
        double a = 0;
        for (var i = 0; i < n; i++)
        {
            int p = i * 3;
            var q = (i + 1) % n * 3;
            var x1 = pts[p] - ox;
            var y1 = pts[p + 1] - oy;
            var x2 = pts[q] - ox;
            var y2 = pts[q + 1] - oy;
            a += (x1 * y2 - x2 * y1) / 2;
            var b = closed || i < n - 1 ? pts[p + 2] : 0;
            if (Math.Abs(b) > Bulge.BulgeEps)
            {
                var th = 4 * Math.Atan(b);
                var ch = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
                var r = ch * (1 + b * b) / (4 * Math.Abs(b));
                a += r * r / 2 * (th - Math.Sin(th));
            }
        }
        return a;
    }

    /// <summary>Signed area of a flat [x, y, ...] polygon (positive = CCW).</summary>
    public static double SignedAreaFlat(IReadOnlyList<double> pts)
    {
        var n = pts.Count >> 1;
        if (n < 3) return 0;
        var ox = pts[0];
        var oy = pts[1];
        double a = 0;
        for (var i = 0; i < n; i++)
        {
            var j = (i + 1) % n;
            a += (pts[2 * i] - ox) * (pts[2 * j + 1] - oy) - (pts[2 * j] - ox) * (pts[2 * i + 1] - oy);
        }
        return a / 2;
    }

    /// <summary>Area centroid of a closed stride-3 bulged point list: (X, Y, Area), null when the area vanishes.</summary>
    public static (double X, double Y, double Area)? CentroidPolyline(IReadOnlyList<double> pts)
    {
        var n = pts.Count / 3;
        if (n < 2) return null;
        var ox = pts[0];
        var oy = pts[1];
        double A = 0, mx = 0, my = 0;
        for (var i = 0; i < n; i++)
        {
            int p = i * 3;
            var q = (i + 1) % n * 3;
            var x1 = pts[p] - ox;
            var y1 = pts[p + 1] - oy;
            var x2 = pts[q] - ox;
            var y2 = pts[q + 1] - oy;
            var cr = x1 * y2 - x2 * y1;
            A += cr / 2;
            mx += (x1 + x2) * cr / 6;
            my += (y1 + y2) * cr / 6;
            var b = pts[p + 2];
            if (Math.Abs(b) > Bulge.BulgeEps)
            {
                var th = 4 * Math.Atan(b);
                var ch = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
                if (!(ch > 0)) continue;
                var r = ch * (1 + b * b) / (4 * Math.Abs(b));
                var sa = r * r / 2 * (th - Math.Sin(th));
                // Arc midpoint direction from the chord midpoint (right of travel for CCW).
                var hx = (x1 + x2) / 2 + (y2 - y1) * b / 2;
                var hy = (y1 + y2) / 2 - (x2 - x1) * b / 2;
                var k = (1 - b * b) / (4 * b);
                var cx = (x1 + x2) / 2 - (y2 - y1) * k;
                var cy = (y1 + y2) / 2 + (x2 - x1) * k;
                var at = Math.Abs(th);
                var s = Math.Sin(at / 2);
                var d = 4 * r * s * s * s / (3 * (at - Math.Sin(at)));
                var ux = (hx - cx) / r;
                var uy = (hy - cy) / r;
                A += sa;
                mx += sa * (cx + ux * d);
                my += sa * (cy + uy * d);
            }
        }
        if (!(Math.Abs(A) > 0)) return null;
        return (ox + mx / A, oy + my / A, A);
    }

    /// <summary>Even-odd point in polygon test for a flat [x, y, ...] ring.</summary>
    public static bool PointInPolygon(double x, double y, IReadOnlyList<double> pts)
    {
        var n = pts.Count >> 1;
        var inside = false;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var xi = pts[2 * i];
            var yi = pts[2 * i + 1];
            var xj = pts[2 * j];
            var yj = pts[2 * j + 1];
            if (yi > y != yj > y && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
        }
        return inside;
    }

    /// <summary>Net area of hatch loops: nested loops alternate between fill and hole.</summary>
    public static double HatchArea(IReadOnlyList<List<double>> loops)
    {
        var valid = loops.Where(l => l.Count >= 6).ToList();
        if (valid.Count == 0) return 0;
        var areas = valid.Select(l => Math.Abs(SignedAreaPolyline(l, true))).ToList();
        var rings = new List<List<double>>();
        for (var i = 0; i < valid.Count; i++)
        {
            var size = Math.Sqrt(areas[i]);
            if (size == 0) size = 1;
            rings.Add(Tessellate.BulgePolyPoints(valid[i], true, size * 1e-4));
        }
        double total = 0;
        for (var i = 0; i < valid.Count; i++)
        {
            // Probe slightly inside the loop's first edge to avoid touching vertices.
            var r = rings[i];
            var px = (r[0] + r[2]) / 2;
            var py = (r[1] + r[3]) / 2;
            var depth = 0;
            for (var j = 0; j < valid.Count; j++)
                if (j != i && areas[j] > areas[i] && PointInPolygon(px, py, rings[j])) depth++;
            total += depth % 2 == 1 ? -areas[i] : areas[i];
        }
        return Math.Abs(total);
    }

    /// <summary>
    /// Area of an entity. Closed shapes give their enclosed area; open arcs,
    /// polylines and splines are closed with a straight chord. Hatches subtract
    /// holes. Returns 0 for other entities.
    /// </summary>
    public static double AreaOf(Entity ent)
    {
        switch (ent)
        {
            case CircleEntity c:
                return Math.PI * c.R * c.R;
            case ArcEntity a:
            {
                var sw = Vec.CcwSweep(a.Start, a.End);
                return a.R * a.R / 2 * (sw - Math.Sin(sw));
            }
            case EllipseEntity e:
            {
                var (a, b, _, _) = Ellipse.Axes(e);
                if (Ellipse.IsFull(e)) return Math.PI * a * b;
                var sw = Ellipse.Sweep(e);
                return a * b / 2 * (sw - Math.Sin(sw));
            }
            case PolylineEntity p:
                return Math.Abs(SignedAreaPolyline(p.Pts, p.Closed));
            case SplineEntity s:
            {
                if (s.Ctrl.Count < 6) return 0;
                double x0 = double.PositiveInfinity, x1 = double.NegativeInfinity;
                double y0 = double.PositiveInfinity, y1 = double.NegativeInfinity;
                var c = s.Ctrl;
                for (var i = 0; i + 1 < c.Count; i += 2)
                {
                    x0 = Math.Min(x0, c[i]);
                    x1 = Math.Max(x1, c[i]);
                    y0 = Math.Min(y0, c[i + 1]);
                    y1 = Math.Max(y1, c[i + 1]);
                }
                var tol = Math.Max(x1 - x0, y1 - y0) * 1e-6;
                if (tol == 0) tol = 1e-9;
                var pts = Spline.Sample(s, tol).Pts;
                return Math.Abs(SignedAreaFlat(pts));
            }
            case HatchEntity h:
                return HatchArea(h.Loops);
            default:
                return 0;
        }
    }
}
