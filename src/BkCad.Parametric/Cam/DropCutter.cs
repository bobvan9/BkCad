// Ported from reference/everything/src/parametric/src/cam/dropcutter.ts (AGPL-3.0-only).
// Drop-cutter: the lowest height the tip of a cutter can go down to at a
// point without cutting into the part (a triangle mesh in work coordinates).
// The cutter touches a triangle on its face, along an edge or at a corner;
// each is solved for the cutter's shape (flat, ball, bull nose or cone),
// exactly where a closed form exists and by golden-section search otherwise
// (the height along an edge is concave in its parameter for these shapes).

using BkCad.Parametric.Model;

namespace BkCad.Parametric.Cam;

/// <summary>A rotationally symmetric cutter: the height of its surface above the tip at a radius.</summary>
public sealed class Cutter
{
    private readonly double r0;

    public Cutter(string kind, double r, double rc, double k)
    {
        Kind = kind;
        R = r;
        Rc = rc;
        K = k;
        r0 = r - rc;
    }

    /// <summary>Radius (beyond it the cutter is a vertical shank).</summary>
    public double R { get; }
    /// <summary>flat | ball | bull | cone</summary>
    public string Kind { get; }
    /// <summary>Corner radius (ball: r; bull: the corner).</summary>
    public double Rc { get; }
    /// <summary>Cone: height gained per unit of radius (1 / tan of the half angle).</summary>
    public double K { get; }

    public double H(double rr) => Kind switch
    {
        "ball" => R - Math.Sqrt(Math.Max(0, R * R - rr * rr)),
        "bull" => rr <= r0 ? 0 : Rc - Math.Sqrt(Math.Max(0, Rc * Rc - (rr - r0) * (rr - r0))),
        "cone" => rr * K,
        _ => 0,
    };
}

public static class Cutters
{
    /// <summary>A cutter of the tool's shape, grown by a radial and lowered by an axial allowance.</summary>
    public static Cutter CutterOf(CamTool tool, double radial = 0) => CutterOf(tool.Type, tool.Diameter, tool.CornerRadius, tool.TipAngle, radial);

    public static Cutter CutterOf(CamToolType type, double diameter, double? cornerRadius, double? tipAngle, double radial = 0)
    {
        var r = diameter / 2 + radial;
        switch (type)
        {
            case CamToolType.ball:
                return MakeCutter("ball", r, r, 0);
            case CamToolType.bull:
                {
                    var rc = Math.Min(Math.Max(cornerRadius ?? 0, 0), diameter / 2) + radial;
                    return rc > 1e-9 ? MakeCutter("bull", r, Math.Min(rc, r), 0) : MakeCutter("flat", r, 0, 0);
                }
            case CamToolType.drill:
            case CamToolType.chamfer:
                {
                    var half = Math.Max(1, Math.Min(179, tipAngle ?? (type == CamToolType.drill ? 118 : 90))) / 2;
                    return MakeCutter("cone", r, 0, 1 / Math.Tan((half * Math.PI) / 180));
                }
            default:
                return MakeCutter("flat", r, 0, 0);
        }
    }

    public static Cutter MakeCutter(string kind, double r, double rc, double k) => new(kind, r, rc, k);
}

/// <summary>Triangles bucketed on a grid in XY for neighbourhood queries.</summary>
public sealed class TriIndex
{
    public int N { get; }
    public double X0 { get; }
    public double Y0 { get; }
    public double Cell { get; }
    public int Nx { get; }
    public int Ny { get; }
    public double ZMin { get; }
    public double ZMax { get; }
    private readonly int[] starts;
    private readonly int[] items;
    private readonly int[] stamp;
    private int stampId = 0;
    /// <summary>Per triangle: xy bounds and the plane (normal with nz >= 0, and d) used by the facet test.</summary>
    public double[] Bounds { get; }
    public double[] Planes { get; }
    public double[] Tris { get; }

    public TriIndex(double[] tris)
    {
        Tris = tris;
        var n = N = tris.Length / 9;
        Bounds = new double[n * 4];
        Planes = new double[n * 4];
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity, x1 = double.NegativeInfinity, y1 = double.NegativeInfinity, z0 = double.PositiveInfinity, z1 = double.NegativeInfinity;
        double area = 0;
        for (var t = 0; t < n; t++)
        {
            var o = t * 9;
            double ax = tris[o], ay = tris[o + 1], az = tris[o + 2], bx = tris[o + 3], by = tris[o + 4], bz = tris[o + 5], cx = tris[o + 6], cy = tris[o + 7], cz = tris[o + 8];
            var mnx = Math.Min(ax, Math.Min(bx, cx));
            var mny = Math.Min(ay, Math.Min(by, cy));
            var mxx = Math.Max(ax, Math.Max(bx, cx));
            var mxy = Math.Max(ay, Math.Max(by, cy));
            Bounds[t * 4] = mnx;
            Bounds[t * 4 + 1] = mny;
            Bounds[t * 4 + 2] = mxx;
            Bounds[t * 4 + 3] = mxy;
            x0 = Math.Min(x0, mnx);
            y0 = Math.Min(y0, mny);
            x1 = Math.Max(x1, mxx);
            y1 = Math.Max(y1, mxy);
            z0 = Math.Min(z0, Math.Min(az, Math.Min(bz, cz)));
            z1 = Math.Max(z1, Math.Max(az, Math.Max(bz, cz)));
            var ux = bx - ax;
            var uy = by - ay;
            var uz = bz - az;
            var vx = cx - ax;
            var vy = cy - ay;
            var vz = cz - az;
            var nx = uy * vz - uz * vy;
            var ny = uz * vx - ux * vz;
            var nz = ux * vy - uy * vx;
            var l = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (l > 0) { nx /= l; ny /= l; nz /= l; }
            if (nz < 0) { nx = -nx; ny = -ny; nz = -nz; }
            Planes[t * 4] = nx;
            Planes[t * 4 + 1] = ny;
            Planes[t * 4 + 2] = nz;
            Planes[t * 4 + 3] = nx * ax + ny * ay + nz * az;
            area += (mxx - mnx) * (mxy - mny);
        }
        if (n == 0) { x0 = y0 = 0; x1 = y1 = 1; z0 = z1 = 0; }
        ZMin = z0;
        ZMax = z1;
        // Buckets about the size of a typical triangle, at most ~1M of them.
        var w = Math.Max(x1 - x0, 1e-6);
        var hgt = Math.Max(y1 - y0, 1e-6);
        var typical = n != 0 ? Math.Sqrt(area / n) : 1;
        var cell = Math.Max(typical * 1.5, Math.Sqrt((w * hgt) / 1e6));
        cell = Math.Max(cell, 0.05);
        cell = Math.Max(cell, Math.Max(w, hgt) / 2048);
        Cell = cell;
        X0 = x0;
        Y0 = y0;
        Nx = Math.Max(1, (int)Math.Ceiling(w / cell) + 1);
        Ny = Math.Max(1, (int)Math.Ceiling(hgt / cell) + 1);
        var counts = new int[Nx * Ny + 1];
        (int I0, int J0, int I1, int J1) Span(int t)
        {
            var b = t * 4;
            return (
                (int)Math.Floor((Bounds[b] - x0) / cell),
                (int)Math.Floor((Bounds[b + 1] - y0) / cell),
                (int)Math.Floor((Bounds[b + 2] - x0) / cell),
                (int)Math.Floor((Bounds[b + 3] - y0) / cell));
        }
        for (var t = 0; t < n; t++)
        {
            var (i0, j0, i1, j1) = Span(t);
            for (var j = j0; j <= j1; j++) for (var i = i0; i <= i1; i++) counts[j * Nx + i + 1]++;
        }
        for (var k = 1; k < counts.Length; k++) counts[k] += counts[k - 1];
        starts = counts;
        items = new int[counts[counts.Length - 1]];
        var fill = new int[counts.Length - 1];
        Array.Copy(counts, fill, counts.Length - 1);
        for (var t = 0; t < n; t++)
        {
            var (i0, j0, i1, j1) = Span(t);
            for (var j = j0; j <= j1; j++) for (var i = i0; i <= i1; i++) items[fill[j * Nx + i]++] = t;
        }
        stamp = new int[n];
    }

    /// <summary>Calls fn with each triangle whose XY bounds overlap the box (once each).</summary>
    public void Query(double x0, double y0, double x1, double y1, Action<int> fn)
    {
        var c = Cell;
        var i0 = Math.Max(0, (int)Math.Floor((x0 - X0) / c));
        var j0 = Math.Max(0, (int)Math.Floor((y0 - Y0) / c));
        var i1 = Math.Min(Nx - 1, (int)Math.Floor((x1 - X0) / c));
        var j1 = Math.Min(Ny - 1, (int)Math.Floor((y1 - Y0) / c));
        if (i0 > i1 || j0 > j1) return;
        var id = ++stampId;
        if (id >= 0x7fffffff) { Array.Fill(stamp, 0); id = stampId = 1; }
        var b = Bounds;
        for (var j = j0; j <= j1; j++)
        {
            for (var i = i0; i <= i1; i++)
            {
                var cellIdx = j * Nx + i;
                for (int k = starts[cellIdx], e = starts[cellIdx + 1]; k < e; k++)
                {
                    var t = items[k];
                    if (stamp[t] == id) continue;
                    stamp[t] = id;
                    var o = t * 4;
                    if (b[o] > x1 || b[o + 2] < x0 || b[o + 1] > y1 || b[o + 3] < y0) continue;
                    fn(t);
                }
            }
        }
    }
}

/// <summary>Drop-cutter queries for one cutter on one mesh. Not reentrant: it keeps scratch state between calls for speed.</summary>
public sealed class DropCutter
{
    /// <summary>Height reported where the cutter touches nothing.</summary>
    public const double NO_CONTACT = -1e9;

    private static readonly double GOLDEN = (Math.Sqrt(5) - 1) / 2;

    private double best = NO_CONTACT;
    private double px = 0;
    private double py = 0;
    private readonly Action<int> visit;
    /// <summary>Number of triangles tested (for diagnostics).</summary>
    public int Tested;

    public TriIndex Index { get; }
    public Cutter Cutter { get; }

    public DropCutter(TriIndex index, Cutter cutter)
    {
        Index = index;
        Cutter = cutter;
        visit = TestTriangle;
    }

    /// <summary>Lowest tip height at (x, y), or `floor` where the cutter touches nothing higher.</summary>
    public double Drop(double x, double y, double floor = NO_CONTACT)
    {
        best = floor;
        px = x;
        py = y;
        var r = Cutter.R;
        Index.Query(x - r, y - r, x + r, y + r, visit);
        return best;
    }

    private void TestTriangle(int t)
    {
        Tested++;
        var T = Index.Tris;
        var o = t * 9;
        double px = this.px, py = this.py;
        var c = Cutter;
        double r = c.R, r2 = r * r;
        // Quick reject: the triangle's top is below the best height found.
        var top = Math.Max(T[o + 2], Math.Max(T[o + 5], T[o + 8]));
        if (top <= best) return;
        // Corners.
        for (var k = 0; k < 9; k += 3)
        {
            var dx = T[o + k] - px;
            var dy = T[o + k + 1] - py;
            var d2 = dx * dx + dy * dy;
            if (d2 <= r2)
            {
                var z = T[o + k + 2] - c.H(Math.Sqrt(d2));
                if (z > best) best = z;
            }
        }
        // Face.
        var pl = Index.Planes;
        var q = t * 4;
        double nx = pl[q], ny = pl[q + 1], nz = pl[q + 2], d = pl[q + 3];
        if (nz > 1e-9)
        {
            var gx = -nx / nz;
            var gy = -ny / nz;
            var s = Math.Sqrt(gx * gx + gy * gy);
            double rr = 0, ux = 0, uy = 0;
            if (s > 1e-12)
            {
                ux = gx / s;
                uy = gy / s;
                rr = ContactRadius(c, s);
            }
            var cx = px + ux * rr;
            var cy = py + uy * rr;
            if (InTriangle(T, o, cx, cy))
            {
                var zc = (d - nx * cx - ny * cy) / nz;
                var z = zc - c.H(rr);
                if (z > best) best = z;
            }
        }
        // Edges.
        Edge(T[o], T[o + 1], T[o + 2], T[o + 3], T[o + 4], T[o + 5]);
        Edge(T[o + 3], T[o + 4], T[o + 5], T[o + 6], T[o + 7], T[o + 8]);
        Edge(T[o + 6], T[o + 7], T[o + 8], T[o], T[o + 1], T[o + 2]);
    }

    private void Edge(double ax, double ay, double az, double bx, double by, double bz)
    {
        var c = Cutter;
        if (Math.Max(az, bz) <= best) return;
        double px = this.px, py = this.py, r = c.R;
        var ex = bx - ax;
        var ey = by - ay;
        var L2 = ex * ex + ey * ey;
        if (L2 < 1e-18) return;
        // Parameter range of the edge within the cutter's radius.
        var fx = ax - px;
        var fy = ay - py;
        var B = 2 * (fx * ex + fy * ey);
        var C = fx * fx + fy * fy - r * r;
        var disc = B * B - 4 * L2 * C;
        if (disc < 0) return;
        var sq = Math.Sqrt(disc);
        var t0 = (-B - sq) / (2 * L2);
        var t1 = (-B + sq) / (2 * L2);
        if (t1 < 0 || t0 > 1) return;
        t0 = Math.Max(0, t0);
        t1 = Math.Min(1, t1);
        var ez = bz - az;
        double ZAt(double t)
        {
            var x = ax + ex * t - px;
            var y = ay + ey * t - py;
            return az + ez * t - c.H(Math.Sqrt(x * x + y * y));
        }
        double z;
        if (c.Kind == "flat")
        {
            z = Math.Max(az + ez * t0, az + ez * t1);
        }
        else if (c.Kind == "ball")
        {
            // In the vertical plane through the edge the ball is a circle of radius
            // R' = sqrt(R^2 - d^2), d the distance from the cutter axis to the edge's line.
            var L = Math.Sqrt(L2);
            var tf = -(fx * ex + fy * ey) / L2; // foot of the perpendicular
            var dx = ax + ex * tf - px;
            var dy = ay + ey * tf - py;
            var d2 = dx * dx + dy * dy;
            var rp2 = r * r - d2;
            if (rp2 <= 0) return;
            var rp = Math.Sqrt(rp2);
            var m = ez / L; // slope along the edge
            var k = Math.Sqrt(1 + m * m);
            var tc = tf + (rp * m) / k / L; // contact point
            if (tc < t0 || tc > t1)
            {
                z = Math.Max(ZAt(t0), ZAt(t1));
            }
            else
            {
                var zl = az + ez * tf;
                z = zl + rp * k - r;
            }
        }
        else
        {
            // Concave in t: golden-section search.
            double lo = t0, hi = t1;
            var a = hi - GOLDEN * (hi - lo);
            var b = lo + GOLDEN * (hi - lo);
            var fa = ZAt(a);
            var fb = ZAt(b);
            for (var i = 0; i < 40 && hi - lo > 1e-7; i++)
            {
                if (fa < fb) { lo = a; a = b; fa = fb; b = lo + GOLDEN * (hi - lo); fb = ZAt(b); }
                else { hi = b; b = a; fb = fa; a = hi - GOLDEN * (hi - lo); fa = ZAt(a); }
            }
            z = Math.Max(Math.Max(fa, fb), Math.Max(ZAt(t0), ZAt(t1)));
        }
        if (z > best) best = z;
    }

    /// <summary>Radius at which a cutter touches a plane of slope s (rise per run).</summary>
    private static double ContactRadius(Cutter c, double s) => c.Kind switch
    {
        "flat" => c.R,
        "ball" => (c.R * s) / Math.Sqrt(1 + s * s),
        "bull" => c.R - c.Rc + (c.Rc * s) / Math.Sqrt(1 + s * s),
        "cone" => s > c.K ? c.R : 0,
        _ => 0,
    };

    private static bool InTriangle(double[] T, int o, double x, double y)
    {
        var ax = T[o];
        var ay = T[o + 1];
        var bx = T[o + 3];
        var by = T[o + 4];
        var cx = T[o + 6];
        var cy = T[o + 7];
        var d1 = (x - bx) * (ay - by) - (ax - bx) * (y - by);
        var d2 = (x - cx) * (by - cy) - (bx - cx) * (y - cy);
        var d3 = (x - ax) * (cy - ay) - (cx - ax) * (y - ay);
        const double eps = 1e-12;
        var neg = d1 < -eps || d2 < -eps || d3 < -eps;
        var pos = d1 > eps || d2 > eps || d3 > eps;
        return !(neg && pos);
    }
}
