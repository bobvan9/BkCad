// Ported from reference/everything/src/cad/src/core/geom/vec.js (AGPL-3.0-only).
//
// Scalar, point and angle helpers shared by the geometry kernel.
// Angles are radians, counter-clockwise from +X. A CCW sweep is described by
// a start angle a0 and a positive sweep s, covering a0 .. a0 + s.

namespace BkCad.Geometry;

/// <summary>A point in drawing (world) coordinates.</summary>
public readonly record struct Pt(double X, double Y)
{
    public static readonly Pt Origin = new(0, 0);
    public Pt Add(Pt o) => new(X + o.X, Y + o.Y);
    public Pt Sub(Pt o) => new(X - o.X, Y - o.Y);
    public Pt Scale(double f) => new(X * f, Y * f);
    public double Dot(Pt o) => X * o.X + Y * o.Y;
    public double Cross(Pt o) => X * o.Y - Y * o.X;
    public double Length => Math.Sqrt(X * X + Y * Y);
    public double DistTo(Pt o) => Math.Sqrt(Dist2To(o));
    public double Dist2To(Pt o) { var dx = o.X - X; var dy = o.Y - Y; return dx * dx + dy * dy; }
    public Pt Normalized() { var l = Length; return l > 0 ? new(X / l, Y / l) : new(1, 0); }

    /// <summary>Rotate 90° counter-clockwise.</summary>
    public Pt Perp() => new(-Y, X);
}

/// <summary>Axis-aligned bounding box in world coordinates.</summary>
public struct BBox
{
    public double MinX, MinY, MaxX, MaxY;

    public BBox(double minX, double minY, double maxX, double maxY)
    {
        MinX = minX; MinY = minY; MaxX = maxX; MaxY = maxY;
    }

    public static BBox Empty => new(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);
    public readonly bool IsValid => MinX <= MaxX && MinY <= MaxY;
    public readonly double Width => MaxX - MinX;
    public readonly double Height => MaxY - MinY;
    public readonly Pt Center => new((MinX + MaxX) / 2, (MinY + MaxY) / 2);

    public void Grow(Pt p) => Grow(p.X, p.Y);

    public void Grow(double x, double y)
    {
        if (x < MinX) MinX = x;
        if (y < MinY) MinY = y;
        if (x > MaxX) MaxX = x;
        if (y > MaxY) MaxY = y;
    }

    public void Grow(BBox b)
    {
        if (b.MinX < MinX) MinX = b.MinX;
        if (b.MinY < MinY) MinY = b.MinY;
        if (b.MaxX > MaxX) MaxX = b.MaxX;
        if (b.MaxY > MaxY) MaxY = b.MaxY;
    }

    public readonly bool Intersects(BBox o) => !(o.MinX > MaxX || o.MaxX < MinX || o.MinY > MaxY || o.MaxY < MinY);

    public readonly bool Contains(BBox o) => o.MinX >= MinX && o.MaxX <= MaxX && o.MinY >= MinY && o.MaxY <= MaxY;

    public readonly BBox Expanded(double d)
    {
        var b = this;
        b.MinX -= d; b.MinY -= d; b.MaxX += d; b.MaxY += d;
        return b;
    }
}

/// <summary>Scalar and angle helpers.</summary>
public static class Vec
{
    public const double TwoPi = Math.PI * 2;
    public const double HalfPi = Math.PI / 2;

    /// <summary>Relative tolerance for geometric comparisons.</summary>
    public const double Eps = 1e-9;

    /// <summary>Absolute tolerance for values of the given magnitude(s).</summary>
    public static double TolFor(double a, double b = 0, double c = 0)
        => Eps * Math.Max(1, Math.Max(Math.Abs(a), Math.Max(Math.Abs(b), Math.Abs(c))));

    public static double Dist(double x1, double y1, double x2, double y2) => Math.Sqrt(Dist2(x1, y1, x2, y2));

    public static double Dist2(double x1, double y1, double x2, double y2)
    {
        var dx = x2 - x1;
        var dy = y2 - y1;
        return dx * dx + dy * dy;
    }

    public static double Lerp(double a, double b, double t) => a + (b - a) * t;

    public static double Clamp(double v, double lo, double hi) => v < lo ? lo : v > hi ? hi : v;

    /// <summary>Normalize an angle to [0, 2PI).</summary>
    public static double NormAngle(double a)
    {
        if (a >= 0 && a < TwoPi) return a;
        if (!double.IsFinite(a)) return 0;
        a %= TwoPi;
        if (a < 0) a += TwoPi;
        return a >= TwoPi ? 0 : a;
    }

    /// <summary>Wrap an angle to (-PI, PI].</summary>
    public static double WrapPi(double a)
    {
        a = NormAngle(a);
        return a > Math.PI ? a - TwoPi : a;
    }

    /// <summary>CCW sweep from a0 to a1 in (0, 2PI]. Equal angles mean a full turn.</summary>
    public static double CcwSweep(double a0, double a1)
    {
        var s = NormAngle(a1 - a0);
        return s == 0 ? TwoPi : s;
    }

    /// <summary>True when angle a lies on the CCW sweep starting at a0 (eps in radians).</summary>
    public static bool AngleInSweep(double a, double a0, double sweep, double eps = 1e-12)
    {
        if (sweep >= TwoPi - eps) return true;
        var d = NormAngle(a - a0);
        return d <= sweep + eps || d >= TwoPi - eps;
    }

    /// <summary>
    /// Offset of angle a from a0 along a CCW sweep, chosen in the window centred
    /// on the sweep, so points just before a0 come out slightly negative.
    /// </summary>
    public static double SweepOffset(double a, double a0, double sweep)
    {
        var d = NormAngle(a - a0);
        return d > sweep / 2 + Math.PI ? d - TwoPi : d;
    }

    /// <summary>Angle of the vector (x, y) in [0, 2PI).</summary>
    public static double AngleOf(double x, double y) => NormAngle(Math.Atan2(y, x));

    /// <summary>2D cross product.</summary>
    public static double Cross(double ax, double ay, double bx, double by) => ax * by - ay * bx;

    /// <summary>Remove points closer than tol to an already kept point.</summary>
    public static List<Pt> DedupePoints(List<Pt> pts, double tol)
    {
        if (pts.Count < 2) return pts;
        List<Pt>? fast = null;
        if (pts.Count > 64 && tol > 0) fast = DedupeGrid(pts, tol);
        if (fast != null) return fast;
        var result = new List<Pt>();
        var t2 = tol * tol;
        foreach (var p in pts)
        {
            var keep = true;
            foreach (var q in result)
                if (p.Dist2To(q) <= t2) { keep = false; break; }
            if (keep) result.Add(p);
        }
        return result;
    }

    /// <summary>Grid-accelerated dedupe; null when the grid cannot index the points.</summary>
    private static List<Pt>? DedupeGrid(List<Pt> pts, double tol)
    {
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
        double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
        foreach (var p in pts)
        {
            if (p.X < x0) x0 = p.X;
            if (p.X > x1) x1 = p.X;
            if (p.Y < y0) y0 = p.Y;
            if (p.Y > y1) y1 = p.Y;
        }
        if (!(Math.Max(x1 - x0, y1 - y0) / tol < 1e12)) return null;
        var cols = new Dictionary<long, Dictionary<long, List<Pt>>>();
        var result = new List<Pt>();
        var t2 = tol * tol;
        foreach (var p in pts)
        {
            var ix = (long)Math.Floor((p.X - x0) / tol);
            var iy = (long)Math.Floor((p.Y - y0) / tol);
            var dup = false;
            // Two cells each way: one for the distance, one for rounding in the division.
            for (var i = ix - 2; i <= ix + 2 && !dup; i++)
            {
                if (!cols.TryGetValue(i, out var col)) continue;
                for (var j = iy - 2; j <= iy + 2 && !dup; j++)
                {
                    if (!col.TryGetValue(j, out var cell)) continue;
                    foreach (var q in cell)
                        if (p.Dist2To(q) <= t2) { dup = true; break; }
                }
            }
            if (dup) continue;
            if (!cols.TryGetValue(ix, out var c2)) cols[ix] = c2 = new();
            if (!c2.TryGetValue(iy, out var cell2)) c2[iy] = cell2 = new();
            cell2.Add(p);
            result.Add(p);
        }
        return result;
    }
}
