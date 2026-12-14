// Ported from reference/everything/src/cad/src/core/geom/poly.js (AGPL-3.0-only).
//
// Polyline vertex helpers. Polyline points are flat [x, y, bulge, ...]
// (stride 3). A position along a polyline is a parameter U = i + f: segment
// index i plus fraction f in [0, 1] (by sweep angle for arc segments).

namespace BkCad.Geometry;

public static class Poly
{
    /// <summary>Number of vertices in a stride-3 point array.</summary>
    public static int VertexCount(IReadOnlyList<double> pts) => pts.Count / 3;

    /// <summary>Number of segments of a polyline.</summary>
    public static int SegmentCount(IReadOnlyList<double> pts, bool closed)
    {
        var n = VertexCount(pts);
        if (n < 2) return 0;
        return closed ? n : n - 1;
    }

    /// <summary>Point at parameter U.</summary>
    public static Pt PointAt(IReadOnlyList<double> pts, bool closed, double u)
    {
        var n = VertexCount(pts);
        var m = SegmentCount(pts, closed);
        if (m == 0) return n > 0 ? new Pt(pts[0], pts[1]) : Pt.Origin;
        if (closed) u = (u % m + m) % m;
        var i = (int)Math.Floor(u);
        if (i >= m) i = m - 1;
        if (i < 0) i = 0;
        var f = u - i;
        var j = (i + 1) % n;
        return Bulge.BulgePoint(pts[i * 3], pts[i * 3 + 1], pts[j * 3], pts[j * 3 + 1], pts[i * 3 + 2], f);
    }

    /// <summary>Bulge of the part [f0, f1] of a segment with bulge b.</summary>
    private static double PartBulge(double b, double f0, double f1)
    {
        if (!(Math.Abs(b) > Bulge.BulgeEps)) return 0;
        return Math.Tan(Math.Atan(b) * (f1 - f0));
    }

    /// <summary>
    /// Open piece of a polyline between parameters u0 &lt; u1, as stride-3 points.
    /// For closed polylines u1 may exceed the segment count (wraps around).
    /// </summary>
    public static List<double> SubPolyline(IReadOnlyList<double> pts, bool closed, double u0, double u1)
    {
        var n = VertexCount(pts);
        var m = SegmentCount(pts, closed);
        var output = new List<double>();
        if (m == 0 || !(u1 > u0)) return output;
        if (!closed)
        {
            u0 = Math.Max(0, u0);
            u1 = Math.Min(m, u1);
        }
        var i = (int)Math.Floor(u0);
        var f0 = u0 - i;
        if (f0 > 1 - 1e-12) { i++; f0 = 0; }
        for (; ; )
        {
            var si = (i % m + m) % m;
            int a = si * 3, b = (si + 1) % n * 3;
            var bulge = pts[a + 2];
            var segEndU = (double)i + 1;
            var f1 = u1 < segEndU ? u1 - i : 1;
            var p = f0 == 0
                ? new Pt(pts[a], pts[a + 1])
                : Bulge.BulgePoint(pts[a], pts[a + 1], pts[b], pts[b + 1], bulge, f0);
            if (f1 - f0 > 1e-12) output.AddRange([p.X, p.Y, PartBulge(bulge, f0, f1)]);
            if (u1 <= segEndU + 1e-12)
            {
                var q = f1 == 1
                    ? new Pt(pts[b], pts[b + 1])
                    : Bulge.BulgePoint(pts[a], pts[a + 1], pts[b], pts[b + 1], bulge, f1);
                output.AddRange([q.X, q.Y, 0]);
                break;
            }
            i++;
            f0 = 0;
        }
        return output;
    }

    /// <summary>Reverse a stride-3 point array, negating and shifting bulges.</summary>
    public static double[] Reverse(IReadOnlyList<double> pts, bool closed)
    {
        var n = VertexCount(pts);
        var output = new double[n * 3];
        for (var j = 0; j < n; j++)
        {
            var o = (n - 1 - j) * 3;
            output[j * 3] = pts[o];
            output[j * 3 + 1] = pts[o + 1];
            double b = 0;
            if (j < n - 1) b = -pts[(n - 2 - j) * 3 + 2];
            else if (closed) b = -pts[(n - 1) * 3 + 2];
            output[j * 3 + 2] = b == 0 ? 0 : b; // avoid -0
        }
        return output;
    }

    /// <summary>Arc of segment i, or null when the segment is straight.</summary>
    public static BulgeArc? SegmentArc(IReadOnlyList<double> pts, int i)
    {
        var n = VertexCount(pts);
        int a = i * 3, b = (i + 1) % n * 3;
        return Bulge.ArcFromBulge(pts[a], pts[a + 1], pts[b], pts[b + 1], pts[a + 2]);
    }
}
