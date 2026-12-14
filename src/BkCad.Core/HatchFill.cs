// Ported from reference/everything/src/cad/src/core/hatch/fill.js (AGPL-3.0-only).
//
// Hatch geometry: boundary loops to rings, even-odd polygon grouping, and
// pattern line generation. (The reference's earcut triangulation is not
// ported: the Skia renderer fills polygons directly through its path
// geometry, so triangle lists are never needed.)
//
// Loops use the schema hatch format: flat [x, y, bulge, ...], implicitly
// closed. Rings are flat [x, y, ...], implicitly closed, without a repeated
// closing point.

namespace BkCad.Core;

/// <summary>Generated pattern segments and dots (flat [x, y, ...] buffers).</summary>
public sealed class PatternSegmentsResult
{
    public double[] Segs = [];
    public double[] Dots = [];
    public bool Truncated;
}

public static class HatchFill
{
    private const double D2R = Math.PI / 180;
    private const double TwoPi = Math.PI * 2;

    /// <summary>Default segment cap for PatternSegments.</summary>
    public const int MaxPatternSegments = 200000;

    private readonly record struct ArcData(double Cx, double Cy, double R, double A0, double Sweep);

    /// <summary>Arc data for a bulged segment, or null when it is straight.</summary>
    private static ArcData? BulgeArc(double x0, double y0, double x1, double y1, double b)
    {
        if (b == 0 || !double.IsFinite(b)) return null;
        var dx = x1 - x0;
        var dy = y1 - y0;
        var l = Math.Sqrt(dx * dx + dy * dy);
        if (l == 0) return null;
        var sweep = 4 * Math.Atan(b);
        var h = l / 2 / Math.Tan(sweep / 2);
        var cx = (x0 + x1) / 2 - dy / l * h;
        var cy = (y0 + y1) / 2 + dx / l * h;
        var r = Math.Sqrt((x0 - cx) * (x0 - cx) + (y0 - cy) * (y0 - cy));
        return new ArcData(cx, cy, r, Math.Atan2(y0 - cy, x0 - cx), sweep);
    }

    /// <summary>Append (x, y) unless it repeats the last point.</summary>
    private static void PushPt(List<double> output, double x, double y)
    {
        var n = output.Count;
        if (n >= 2 && output[n - 2] == x && output[n - 1] == y) return;
        output.Add(x);
        output.Add(y);
    }

    /// <summary>
    /// Bounding box [minX, minY, maxX, maxY] of hatch loops, including the
    /// extent of bulge arcs, or null when there are no vertices.
    /// </summary>
    public static double[]? HatchBounds(IReadOnlyList<List<double>>? loops)
    {
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
        double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
        void Add(double x, double y)
        {
            if (x < x0) x0 = x;
            if (x > x1) x1 = x;
            if (y < y0) y0 = y;
            if (y > y1) y1 = y;
        }
        foreach (var loop in loops ?? [])
        {
            var n = loop.Count / 3;
            for (var i = 0; i < n; i++)
            {
                var ax = loop[i * 3];
                var ay = loop[i * 3 + 1];
                Add(ax, ay);
                var j = (i + 1) % n;
                if (BulgeArc(ax, ay, loop[j * 3], loop[j * 3 + 1], loop[i * 3 + 2]) is not { } arc) continue;
                for (var q = 0; q < 4; q++)
                {
                    var phi = q * Math.PI / 2;
                    var rel = arc.Sweep > 0 ? phi - arc.A0 : arc.A0 - phi;
                    var m = (rel % TwoPi + TwoPi) % TwoPi;
                    if (m <= Math.Abs(arc.Sweep)) Add(arc.Cx + arc.R * Math.Cos(phi), arc.Cy + arc.R * Math.Sin(phi));
                }
            }
        }
        return x0 == double.PositiveInfinity ? null : [x0, y0, x1, y1];
    }

    /// <summary>
    /// Convert hatch loops to flat xy rings. Bulge arcs are tessellated so the
    /// chord deviation stays within `tol` (default: 1e-4 of the bounds diagonal).
    /// Rings with fewer than 3 distinct points are dropped.
    /// </summary>
    public static List<double[]> LoopsToRings(IReadOnlyList<List<double>>? loops, double tol = 0)
    {
        if (!(tol > 0))
        {
            var b = HatchBounds(loops);
            tol = b != null ? Math.Max(Math.Sqrt((b[2] - b[0]) * (b[2] - b[0]) + (b[3] - b[1]) * (b[3] - b[1])) * 1e-4, 1e-9) : 1e-3;
        }
        var rings = new List<double[]>();
        foreach (var loop in loops ?? [])
        {
            var n = loop.Count / 3;
            if (n < 2) continue;
            var output = new List<double>();
            for (var i = 0; i < n; i++)
            {
                var x0 = loop[i * 3];
                var y0 = loop[i * 3 + 1];
                PushPt(output, x0, y0);
                var j = (i + 1) % n;
                if (BulgeArc(x0, y0, loop[j * 3], loop[j * 3 + 1], loop[i * 3 + 2]) is not { } arc) continue;
                var da = tol < arc.R ? 2 * Math.Acos(1 - tol / arc.R) : Math.PI / 2;
                var steps = Math.Min(4096, Math.Max(2, (int)Math.Ceiling(Math.Abs(arc.Sweep) / Math.Min(da, Math.PI / 4))));
                for (var k = 1; k < steps; k++)
                {
                    var a = arc.A0 + arc.Sweep * k / steps;
                    PushPt(output, arc.Cx + arc.R * Math.Cos(a), arc.Cy + arc.R * Math.Sin(a));
                }
            }
            while (output.Count >= 4 && output[0] == output[^2] && output[1] == output[^1]) output.RemoveRange(output.Count - 2, 2);
            if (output.Count >= 6) rings.Add(output.ToArray());
        }
        return rings;
    }

    /// <summary>Signed area of a flat ring (positive = counter-clockwise).</summary>
    public static double RingArea(IReadOnlyList<double> r)
    {
        double s = 0;
        var n = r.Count;
        for (int i = 0, j = n - 2; i < n; j = i, i += 2) s += (r[j] - r[i]) * (r[j + 1] + r[i + 1]);
        return s / 2;
    }

    /// <summary>Reversed copy of a flat ring.</summary>
    private static double[] ReverseRing(double[] r)
    {
        var output = new double[r.Length];
        for (int i = 0, j = r.Length - 2; j >= 0; i += 2, j -= 2)
        {
            output[i] = r[j];
            output[i + 1] = r[j + 1];
        }
        return output;
    }

    private static double[] RingBox(double[] r)
    {
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
        double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
        for (var i = 0; i + 1 < r.Length; i += 2)
        {
            if (r[i] < x0) x0 = r[i];
            if (r[i] > x1) x1 = r[i];
            if (r[i + 1] < y0) y0 = r[i + 1];
            if (r[i + 1] > y1) y1 = r[i + 1];
        }
        return [x0, y0, x1, y1];
    }

    /// <summary>
    /// Point in ring (even-odd): 1 inside, 0 outside, -1 within eps of the
    /// boundary.
    /// </summary>
    public static int PointInRing(double x, double y, IReadOnlyList<double> r, double eps = 0)
    {
        var inside = false;
        var n = r.Count;
        for (int i = 0, j = n - 2; i < n; j = i, i += 2)
        {
            var xi = r[i];
            var yi = r[i + 1];
            var xj = r[j];
            var yj = r[j + 1];
            if (eps > 0)
            {
                var ex = xi - xj;
                var ey = yi - yj;
                var l2 = ex * ex + ey * ey;
                var t = l2 > 0 ? ((x - xj) * ex + (y - yj) * ey) / l2 : 0;
                t = t < 0 ? 0 : t > 1 ? 1 : t;
                if (Math.Sqrt((xj + t * ex - x) * (xj + t * ex - x) + (yj + t * ey - y) * (yj + t * ey - y)) <= eps) return -1;
            }
            if (yi > y != yj > y && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
        }
        return inside ? 1 : 0;
    }

    /// <summary>True when ring `a` lies inside ring `b` (rings assumed not to cross).</summary>
    private static bool RingInside(double[] a, double[] b, double eps)
    {
        for (var i = 0; i + 1 < a.Length; i += 2)
        {
            var s = PointInRing(a[i], a[i + 1], b, eps);
            if (s >= 0) return s == 1;
        }
        // Every vertex touches b: decide with the midpoint of the first edge.
        return PointInRing((a[0] + a[2]) / 2, (a[1] + a[3]) / 2, b) == 1;
    }

    /// <summary>
    /// Group rings into polygons by even-odd nesting. Returns an array of
    /// polygons, each [outer, ...holes]: a ring inside an even number of other
    /// rings is an outer boundary, inside an odd number it is a hole of its
    /// nearest container. Outers come back counter-clockwise, holes clockwise.
    /// Rings are assumed not to cross each other.
    /// </summary>
    public static List<double[][]> SolidPolygons(IReadOnlyList<double[]>? rings)
    {
        var items = new List<(double[] R, double Abs, bool Ccw, double[] Box)>();
        foreach (var r in rings ?? [])
        {
            if (r == null || r.Length < 6) continue;
            var area = RingArea(r);
            if (area == 0) continue;
            items.Add((r, Math.Abs(area), area > 0, RingBox(r)));
        }
        items.Sort((a, b) => b.Abs.CompareTo(a.Abs));
        var depth = new int[items.Count];
        var polyOf = new int[items.Count];
        Array.Fill(polyOf, -1);
        var polys = new List<double[][]>();
        for (var i = 0; i < items.Count; i++)
        {
            var it = items[i];
            var eps = 1e-12 * Math.Max(Math.Max(it.Box[2] - it.Box[0], it.Box[3] - it.Box[1]), 1);
            var parent = -1;
            for (var j = i - 1; j >= 0; j--)
            {
                var bj = items[j].Box;
                if (it.Box[0] < bj[0] || it.Box[1] < bj[1] || it.Box[2] > bj[2] || it.Box[3] > bj[3]) continue;
                if (RingInside(it.R, items[j].R, eps))
                {
                    parent = j;
                    break;
                }
            }
            depth[i] = parent < 0 ? 0 : depth[parent] + 1;
            if (depth[i] % 2 == 0)
            {
                polyOf[i] = polys.Count;
                polys.Add([it.Ccw ? (double[])it.R.Clone() : ReverseRing(it.R)]);
            }
            else
            {
                var poly = new List<double[]>(polys[polyOf[parent]]) { it.Ccw ? ReverseRing(it.R) : (double[])it.R.Clone() };
                polys[polyOf[parent]] = poly.ToArray();
            }
        }
        return polys;
    }

    /// <summary>
    /// Pattern lines clipped to rings with the even-odd rule.
    ///
    /// Each family is swept as a scanline: ring edges are expressed in the
    /// family frame, sorted by the first line they cross and kept in an active
    /// list, so each line only looks at the edges it crosses. Dash phase is
    /// measured from each line's own start point, so dashes line up between
    /// lines as the family offset defines.
    /// </summary>
    public static PatternSegmentsResult PatternSegments(
        IReadOnlyList<double[]>? rings, IReadOnlyList<HatchFamily>? families,
        double scale = 1, double angleRad = 0, int maxSegments = MaxPatternSegments)
    {
        var segs = new List<double>();
        var dots = new List<double>();
        var result = new PatternSegmentsResult();
        var truncated = false;
        PatternSegmentsResult Result()
        {
            result.Segs = segs.ToArray();
            result.Dots = dots.ToArray();
            result.Truncated = truncated;
            return result;
        }
        var cap = maxSegments;
        if (families == null || families.Count == 0 || !(scale > 0) || rings == null || rings.Count == 0) return Result();

        // Flatten ring vertices and edges once.
        var nv = 0;
        foreach (var r in rings) if (r.Length >= 6) nv += r.Length >> 1;
        var x = new double[nv];
        var y = new double[nv];
        var ea = new int[nv];
        var eb = new int[nv];
        var v = 0;
        foreach (var r in rings)
        {
            if (r.Length < 6) continue;
            var n = r.Length >> 1;
            for (var i = 0; i < n; i++)
            {
                x[v + i] = r[i * 2];
                y[v + i] = r[i * 2 + 1];
                ea[v + i] = v + i;
                eb[v + i] = v + (i + 1) % n;
            }
            v += n;
        }
        var ne = nv;
        var sArr = new double[nv];
        var tArr = new double[nv];
        var eKmin = new double[ne];
        var eKmax = new double[ne];
        var eA = new double[ne];
        var eB = new double[ne];
        var eLo = new double[ne];
        var eHi = new double[ne];
        var xs = new double[64];
        var ca = Math.Cos(angleRad);
        var sa = Math.Sin(angleRad);
        var count = 0;
        var work = 0;
        var workCap = cap * 4;

        foreach (var fam in families)
        {
            var th = fam.Angle * D2R + angleRad;
            var ux = Math.Cos(th);
            var uy = Math.Sin(th);
            var ox = (fam.X * ca - fam.Y * sa) * scale;
            var oy = (fam.X * sa + fam.Y * ca) * scale;
            var dx = fam.Dx * scale;
            var dy = fam.Dy * scale;
            if (dy < 0)
            {
                dx = -dx;
                dy = -dy;
            }
            if (!(dy > 0)) continue;
            var dashes = fam.Dashes.Select(d => d * scale).ToArray();
            var period = HatchPattern.DashPeriod(dashes);
            var solid = dashes.Length == 0;
            if (!solid && !(period > 0)) continue;

            // Ring vertices in the family frame: s along the lines, t across them.
            for (var i = 0; i < nv; i++)
            {
                var px = x[i] - ox;
                var py = y[i] - oy;
                sArr[i] = px * ux + py * uy;
                tArr[i] = py * ux - px * uy;
            }
            // Edges crossing at least one line: line k (t = k * dy) crosses an edge
            // when klo <= k * dy < khi (half-open, so shared vertices count once).
            var order = new List<int>();
            double kLo = double.PositiveInfinity, kHi = double.NegativeInfinity;
            for (var e = 0; e < ne; e++)
            {
                var a = ea[e];
                var b = eb[e];
                var t1 = tArr[a];
                var t2 = tArr[b];
                if (t1 == t2) continue;
                var lo = Math.Min(t1, t2);
                var hi = Math.Max(t1, t2);
                var k0 = Math.Ceiling(lo / dy);
                var k1 = Math.Ceiling(hi / dy) - 1;
                if (k1 < k0) continue;
                var slope = (sArr[b] - sArr[a]) / (t2 - t1);
                eKmin[e] = k0;
                eKmax[e] = k1;
                eA[e] = sArr[a] - t1 * slope;
                eB[e] = dy * slope;
                eLo[e] = Math.Min(sArr[a], sArr[b]);
                eHi[e] = Math.Max(sArr[a], sArr[b]);
                order.Add(e);
                if (k0 < kLo) kLo = k0;
                if (k1 > kHi) kHi = k1;
            }
            if (order.Count == 0) continue;
            if (kHi - kLo + 1 > workCap - work)
            {
                truncated = true;
                break;
            }
            order.Sort((p, q) => eKmin[p].CompareTo(eKmin[q]));

            var active = new List<int>();
            var ptr = 0;
            var k = kLo;
            while (k <= kHi)
            {
                if (active.Count == 0 && ptr < order.Count && eKmin[order[ptr]] > k) k = eKmin[order[ptr]];
                while (ptr < order.Count && eKmin[order[ptr]] <= k) active.Add(order[ptr++]);
                var m = 0;
                var w = 0;
                if (xs.Length < active.Count) xs = new double[active.Count * 2];
                for (var i = 0; i < active.Count; i++)
                {
                    var e = active[i];
                    if (eKmax[e] < k) continue;
                    active[w++] = e;
                    // A crossing lies on its edge. For an edge almost along the lines
                    // (rounding in t) the slope is huge and the formula meaningless.
                    var xx = eA[e] + eB[e] * k;
                    xs[m++] = xx < eLo[e] ? eLo[e] : xx > eHi[e] ? eHi[e] : xx;
                }
                active.RemoveRange(w, active.Count - w);
                work++;
                if (m >= 2)
                {
                    Array.Sort(xs, 0, m);
                    var t = k * dy;
                    var bx = ox - t * uy;
                    var by = oy + t * ux;
                    var p0 = k * dx;
                    for (var i = 0; i + 1 < m; i += 2)
                    {
                        var s0 = xs[i];
                        var s1 = xs[i + 1];
                        if (!(s1 > s0)) continue;
                        if (solid)
                        {
                            if (count >= cap)
                            {
                                truncated = true;
                                return Result();
                            }
                            segs.Add(bx + s0 * ux);
                            segs.Add(by + s0 * uy);
                            segs.Add(bx + s1 * ux);
                            segs.Add(by + s1 * uy);
                            count++;
                            continue;
                        }
                        // Walk the dash pattern from the cycle containing s0.
                        var cyc = Math.Floor((s0 - p0) / period);
                        for (;;)
                        {
                            var off = p0 + cyc * period;
                            if (off > s1) break;
                            foreach (var len in dashes)
                            {
                                var e0 = off;
                                var e1 = off + Math.Abs(len);
                                off = e1;
                                if (e0 > s1) break;
                                if (len > 0)
                                {
                                    if (e1 <= s0) continue;
                                    var a = e0 > s0 ? e0 : s0;
                                    var b = e1 < s1 ? e1 : s1;
                                    if (!(b > a)) continue;
                                    if (count >= cap)
                                    {
                                        truncated = true;
                                        return Result();
                                    }
                                    segs.Add(bx + a * ux);
                                    segs.Add(by + a * uy);
                                    segs.Add(bx + b * ux);
                                    segs.Add(by + b * uy);
                                    count++;
                                }
                                else if (len == 0 && e0 >= s0)
                                {
                                    if (count >= cap)
                                    {
                                        truncated = true;
                                        return Result();
                                    }
                                    dots.Add(bx + e0 * ux);
                                    dots.Add(by + e0 * uy);
                                    count++;
                                }
                            }
                            cyc++;
                            if (++work > workCap)
                            {
                                truncated = true;
                                return Result();
                            }
                        }
                    }
                }
                k++;
                if (active.Count == 0 && ptr >= order.Count) break;
            }
        }
        return Result();
    }
}
