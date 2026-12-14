// Ported from reference/everything/src/cad/src/core/geom/tessellate.js (AGPL-3.0-only).
//
// Tessellation of curves into world-space polylines with a bounded chord
// deviation. Used by the renderer, exporters and approximate algorithms.
// A curve that needs more than MaxSegments chords gets them only where it
// passes through a clip box around the view (view-dependent refinement:
// FineClip / AppendFine, matching the reference's clip / appendFine).

using BkCad.Core;

namespace BkCad.Geometry;

/// <summary>Flat polyline in world coordinates.</summary>
public sealed class TessPiece
{
    public List<double> Pts = new();
    public bool Closed;
}

public static class Tessellate
{
    public const int MinCircleSegments = 8;
    public const int MaxSegments = 4096;

    /// <summary>Shared state of a view-dependent tessellation (reference: state.used).</summary>
    public sealed class FineState
    {
        public bool Used;
    }

    /// <summary>
    /// View-dependent tessellation: a curve too large for MaxSegments chords is
    /// refined only where it passes through the box (lazy, world coordinates).
    /// </summary>
    public sealed class FineClip
    {
        public required Func<double[]> Box;
        public FineState State = new();
    }

    /// <summary>Limits of view-dependent refinement: per chord, and points added per call.</summary>
    private const int FineMax = 1 << 14;
    private const int FineBudget = 1 << 16;

    /// <summary>
    /// How many times finer than MaxSegments chords an arc must be split to keep
    /// the chord deviation within tol (1 when the limit is fine enough).
    /// </summary>
    private static int FineFactor(double r, double sweep, double tol)
    {
        if (!(tol > 0) || !(r > 0)) return 1;
        var x = tol / r;
        // acos(1 - x) loses its digits for tiny x; sqrt(2x) is its leading term.
        var step = x < 1e-8 ? 2 * Math.Sqrt(2 * x) : 2 * Math.Acos(1 - x);
        var k = Math.Ceiling(Math.Abs(sweep) / step / MaxSegments - 1e-9);
        return k > 1 ? (k < FineMax ? (int)k : FineMax) : 1;
    }

    /// <summary>
    /// Append the points of n chords of a curve given by `at` (pushes x, y) over
    /// t0 .. t0 + sweep, splitting each chord that comes within pad (its distance
    /// from the box) of the clip box k times finer.
    /// </summary>
    private static List<double> AppendFine(List<double> output, Action<double, List<double>> at, double t0,
        double sweep, int n, int k, double pad, FineClip clip, bool withStart)
    {
        clip.State.Used = true;
        var box = clip.Box();
        var x0 = box[0] - pad;
        var y0 = box[1] - pad;
        var x1 = box[2] + pad;
        var y1 = box[3] + pad;
        var p = new List<double>();
        at(t0, p);
        double px = p[0], py = p[1];
        if (withStart)
        {
            output.Add(px);
            output.Add(py);
        }
        var budget = FineBudget;
        for (var i = 1; i <= n; i++)
        {
            var ta = t0 + sweep * (i - 1) / n;
            var tb = t0 + sweep * i / n;
            p.Clear();
            at(tb, p);
            var x = p[0];
            var y = p[1];
            if (budget > 0 && !((px < x0 && x < x0) || (px > x1 && x > x1) || (py < y0 && y < y0) || (py > y1 && y > y1)))
            {
                for (var m = 1; m < k; m++) at(ta + (tb - ta) * m / k, output);
                budget -= k;
            }
            output.Add(x);
            output.Add(y);
            px = x;
            py = y;
        }
        return output;
    }

    /// <summary>AppendArc with view-dependent refinement (see AppendFine).</summary>
    private static List<double> AppendArcFine(List<double> output, double cx, double cy, double r, double a0,
        double sweep, int n, double tol, FineClip clip, bool withStart = true)
    {
        var k = FineFactor(r, sweep, tol);
        if (k < 2) return AppendArc(output, cx, cy, r, a0, sweep, n, withStart);
        var half = Math.Abs(sweep) / n / 2;
        void At(double a, List<double> o)
        {
            o.Add(cx + r * Math.Cos(a));
            o.Add(cy + r * Math.Sin(a));
        }
        return AppendFine(output, At, a0, sweep, n, k, r * half * half * 0.51, clip, withStart);
    }

    /// <summary>
    /// Number of chords for an arc of radius r and the given sweep so that the
    /// chord deviation stays within tol. At least 8 per full turn, at most 4096.
    /// </summary>
    public static int ArcSegments(double r, double sweep, double tol)
    {
        var s = Math.Abs(sweep);
        if (!(r > 0) || !(s > 0)) return 1;
        if (!(tol > 0)) tol = r * 1e-3;
        var c = 1 - tol / r;
        var step = c <= -1 ? Vec.TwoPi : 2 * Math.Acos(c);
        double n = Math.Ceiling(s / step - 1e-9);
        var lo = Math.Ceiling(MinCircleSegments * s / Vec.TwoPi - 1e-9);
        if (n < lo) n = lo;
        if (n < 1) n = 1;
        return n > MaxSegments ? MaxSegments : (int)n;
    }

    /// <summary>Append points of an arc (a0 .. a0 + sweep, signed) to output, n chords.</summary>
    public static List<double> AppendArc(List<double> output, double cx, double cy, double r, double a0, double sweep, int n, bool withStart = true)
    {
        for (var i = withStart ? 0 : 1; i <= n; i++)
        {
            var a = a0 + sweep * i / n;
            output.Add(cx + r * Math.Cos(a));
            output.Add(cy + r * Math.Sin(a));
        }
        return output;
    }

    /// <summary>Flat points of an ellipse arc (parametric t0 .. t0 + sweep), n chords.</summary>
    public static List<double> AppendEllipse(List<double> output, EllipseEntity e, double t0, double sweep, int n, bool withStart = true)
    {
        var r = e.Ratio;
        for (var i = withStart ? 0 : 1; i <= n; i++)
        {
            var t = t0 + sweep * i / n;
            var c = Math.Cos(t);
            var s = Math.Sin(t);
            output.Add(e.Cx + e.Mx * c - r * e.My * s);
            output.Add(e.Cy + e.My * c + r * e.Mx * s);
        }
        return output;
    }

    /// <summary>
    /// Flat points of a stride-3 bulged point list (polyline or hatch loop).
    /// For closed lists the closing segment is included but the first point is
    /// not repeated.
    /// </summary>
    public static List<double> BulgePolyPoints(IReadOnlyList<double> pts, bool closed, double tol, FineClip? clip = null)
    {
        var n = pts.Count / 3;
        var output = new List<double>();
        if (n == 0) return output;
        var segs = closed ? n : n - 1;
        output.Add(pts[0]);
        output.Add(pts[1]);
        for (var i = 0; i < segs; i++)
        {
            int a = i * 3;
            var j = (i + 1) % n;
            var b = j * 3;
            var x1 = pts[a];
            var y1 = pts[a + 1];
            var x2 = pts[b];
            var y2 = pts[b + 1];
            var arc = Bulge.ArcFromBulge(x1, y1, x2, y2, pts[a + 2]);
            if (arc is { } ra)
            {
                var k = ArcSegments(ra.R, ra.Sweep, tol);
                if (k == MaxSegments && clip != null)
                {
                    AppendArcFine(output, ra.Cx, ra.Cy, ra.R, ra.A0, ra.Sweep, k, tol, clip, false);
                    output.RemoveRange(output.Count - 2, 2);
                }
                else
                    for (var m = 1; m < k; m++)
                    {
                        var ang = ra.A0 + ra.Sweep * m / k;
                        output.Add(ra.Cx + ra.R * Math.Cos(ang));
                        output.Add(ra.Cy + ra.R * Math.Sin(ang));
                    }
            }
            if (j != 0 || !closed)
            {
                output.Add(x2);
                output.Add(y2);
            }
        }
        return output;
    }

    /// <summary>Number of chords for an elliptical sweep (uniform parametric steps).</summary>
    public static int EllipseSegments(EllipseEntity e, double sweep, double tol) =>
        ArcSegments(Ellipse.Axes(e).A, sweep, tol);

    /// <summary>
    /// Tessellate an entity into world-space polylines. tol is the maximum
    /// chord deviation in world units. Non-curve entities (text, dimensions,
    /// inserts, xlines, rays, points) return an empty list. clip (optional)
    /// makes circles, arcs, ellipses and polyline arcs too large for
    /// MaxSegments chords exact inside a box around the view: see AppendFine.
    /// </summary>
    public static List<TessPiece> TessellateEntity(Entity ent, double tol, FineClip? clip = null, int depth = 0)
    {
        switch (ent)
        {
            case LineEntity l:
                return [new TessPiece { Pts = [l.X1, l.Y1, l.X2, l.Y2] }];
            case CircleEntity c:
            {
                var n = Math.Max(MinCircleSegments, ArcSegments(c.R, Vec.TwoPi, tol));
                var pts = n == MaxSegments && clip != null
                    ? AppendArcFine(new List<double>(), c.Cx, c.Cy, c.R, 0, Vec.TwoPi, n, tol, clip)
                    : AppendArc(new List<double>(), c.Cx, c.Cy, c.R, 0, Vec.TwoPi, n);
                pts.RemoveRange(pts.Count - 2, 2);
                return [new TessPiece { Pts = pts, Closed = true }];
            }
            case ArcEntity a:
            {
                var sw = Vec.CcwSweep(a.Start, a.End);
                var n = ArcSegments(a.R, sw, tol);
                if (n == MaxSegments && clip != null)
                    return [new TessPiece { Pts = AppendArcFine(new List<double>(), a.Cx, a.Cy, a.R, a.Start, sw, n, tol, clip) }];
                return [new TessPiece { Pts = AppendArc(new List<double>(), a.Cx, a.Cy, a.R, a.Start, sw, n) }];
            }
            case EllipseEntity e:
            {
                var full = Ellipse.IsFull(e);
                var sw = Ellipse.Sweep(e);
                var t0 = full ? 0 : e.Start;
                var n = Math.Max(full ? MinCircleSegments : 1, EllipseSegments(e, sw, tol));
                List<double> pts;
                if (n == MaxSegments && clip != null)
                {
                    // Uniform parametric steps deviate at most like a circle of the major radius.
                    var major = Ellipse.Axes(e).A;
                    var k = FineFactor(major, sw, tol);
                    var half = Math.Abs(sw) / n / 2;
                    var ratio = e.Ratio;
                    void At(double t, List<double> o)
                    {
                        var ct = Math.Cos(t);
                        var st = Math.Sin(t);
                        o.Add(e.Cx + e.Mx * ct - ratio * e.My * st);
                        o.Add(e.Cy + e.My * ct + ratio * e.Mx * st);
                    }
                    pts = k < 2
                        ? AppendEllipse(new List<double>(), e, t0, sw, n)
                        : AppendFine(new List<double>(), At, t0, sw, n, k, major * half * half * 0.51, clip, true);
                }
                else pts = AppendEllipse(new List<double>(), e, t0, sw, n);
                if (full) pts.RemoveRange(pts.Count - 2, 2);
                return [new TessPiece { Pts = pts, Closed = full }];
            }
            case PolylineEntity p:
            {
                if (p.Pts.Count < 6) return new List<TessPiece>();
                return [new TessPiece { Pts = BulgePolyPoints(p.Pts, p.Closed, tol, clip), Closed = p.Closed }];
            }
            case SplineEntity s:
            {
                var pts = Spline.Tessellate(s, tol);
                if (pts.Count < 4) return new List<TessPiece>();
                var closed = s.Closed;
                if (closed)
                {
                    var n = pts.Count;
                    var scale = Math.Max(1, Math.Max(Math.Abs(pts[0]), Math.Abs(pts[1])));
                    if (Math.Abs(pts[n - 2] - pts[0]) + Math.Abs(pts[n - 1] - pts[1]) <= 1e-9 * scale) pts.RemoveRange(pts.Count - 2, 2);
                }
                return [new TessPiece { Pts = pts, Closed = closed }];
            }
            case LeaderEntity ld:
                return ld.Pts.Count >= 4 ? [new TessPiece { Pts = new List<double>(ld.Pts) }] : new List<TessPiece>();
            case HatchEntity h:
                return h.Loops.Where(l => l.Count >= 6)
                    .Select(l => new TessPiece { Pts = BulgePolyPoints(l, true, tol), Closed = true })
                    .ToList();
            default:
                return new List<TessPiece>();
        }
    }
}
