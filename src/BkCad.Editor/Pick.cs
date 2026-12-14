// Ported from reference/everything/src/cad/src/editor/pick.js (AGPL-3.0-only).
//
// Hit testing against what is actually drawn: entities are emitted through
// the display-list pipeline into small sinks that measure distance to a
// point or test overlap with a rectangle. This keeps picking consistent
// with the screen for text, dimensions, hatches and block references.

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Editor;

/// <summary>Pick result: entity id and distance from the pick point (world units).</summary>
public sealed class PickResult
{
    public int Id;
    public double D;
}

public static class Pick
{
    private static double SegPointDist2(double ax, double ay, double bx, double by, double px, double py)
    {
        var dx = bx - ax;
        var dy = by - ay;
        var l2 = dx * dx + dy * dy;
        var t = l2 > 0 ? ((px - ax) * dx + (py - ay) * dy) / l2 : 0;
        t = t < 0 ? 0 : t > 1 ? 1 : t;
        var x = ax + dx * t - px;
        var y = ay + dy * t - py;
        return x * x + y * y;
    }

    private static bool PointInRings(IReadOnlyList<double[]> rings, double px, double py)
    {
        var inside = false;
        foreach (var r in rings)
        {
            var n = r.Length >> 1;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                var xi = r[i * 2];
                var yi = r[i * 2 + 1];
                var xj = r[j * 2];
                var yj = r[j * 2 + 1];
                if (yi > py != yj > py && px < (xj - xi) * (py - yi) / (yj - yi) + xi) inside = !inside;
            }
        }
        return inside;
    }

    private sealed class DistanceSink : IDisplaySink
    {
        private readonly double _px;
        private readonly double _py;
        public double D2 = double.PositiveInfinity;
        public bool InFill;

        public DistanceSink(double px, double py)
        {
            _px = px;
            _py = py;
        }

        public void Line(double[] p, bool closed, DisplayStyle style)
        {
            var n = p.Length >> 1;
            if (n == 1)
            {
                D2 = Math.Min(D2, (p[0] - _px) * (p[0] - _px) + (p[1] - _py) * (p[1] - _py));
                return;
            }
            var segs = closed ? n : n - 1;
            for (var i = 0; i < segs; i++)
            {
                var j = (i + 1) % n;
                var d = SegPointDist2(p[i * 2], p[i * 2 + 1], p[j * 2], p[j * 2 + 1], _px, _py);
                if (d < D2) D2 = d;
            }
        }

        public void Fill(double[][] rings, DisplayStyle style)
        {
            if (PointInRings(rings, _px, _py)) InFill = true;
        }
    }

    private static bool SegIntersectsRect(double ax, double ay, double bx, double by, double[] r)
    {
        double x0 = r[0], y0 = r[1], x1 = r[2], y1 = r[3];
        if (Math.Max(ax, bx) < x0 || Math.Min(ax, bx) > x1 || Math.Max(ay, by) < y0 || Math.Min(ay, by) > y1) return false;
        if (ax >= x0 && ax <= x1 && ay >= y0 && ay <= y1) return true;
        if (bx >= x0 && bx <= x1 && by >= y0 && by <= y1) return true;
        // Liang-Barsky style clip.
        double t0 = 0, t1 = 1;
        var dx = bx - ax;
        var dy = by - ay;
        double[] p = [-dx, dx, -dy, dy];
        double[] q = [ax - x0, x1 - ax, ay - y0, y1 - ay];
        for (var i = 0; i < 4; i++)
        {
            if (p[i] == 0)
            {
                if (q[i] < 0) return false;
            }
            else
            {
                var t = q[i] / p[i];
                if (p[i] < 0)
                {
                    if (t > t1) return false;
                    if (t > t0) t0 = t;
                }
                else
                {
                    if (t < t0) return false;
                    if (t < t1) t1 = t;
                }
            }
        }
        return t0 <= t1;
    }

    private sealed class RectSink : IDisplaySink
    {
        private readonly double[] _rect;
        public bool Hit;

        public RectSink(double[] rect) => _rect = rect;

        public void Line(double[] p, bool closed, DisplayStyle style)
        {
            if (Hit) return;
            var n = p.Length >> 1;
            if (n == 1)
            {
                Hit = p[0] >= _rect[0] && p[0] <= _rect[2] && p[1] >= _rect[1] && p[1] <= _rect[3];
                return;
            }
            var segs = closed ? n : n - 1;
            for (var i = 0; i < segs && !Hit; i++)
            {
                var j = (i + 1) % n;
                if (SegIntersectsRect(p[i * 2], p[i * 2 + 1], p[j * 2], p[j * 2 + 1], _rect)) Hit = true;
            }
        }

        public void Fill(double[][] rings, DisplayStyle style)
        {
            if (Hit) return;
            foreach (var r in rings)
            {
                Line(r, true, style);
                if (Hit) return;
            }
            if (PointInRings(rings, (_rect[0] + _rect[2]) / 2, (_rect[1] + _rect[3]) / 2)) Hit = true;
        }
    }

    private static EmitContext Ctx(Drawing drawing, double tol, double[] view, double pointSize, Tessellate.FineClip? clip)
    {
        var ctx = EmitContext.Make(drawing);
        ctx.Tol = tol;
        ctx.View = view;
        ctx.PointSize = pointSize;
        ctx.Patterns = true;
        ctx.Clip = clip;
        return ctx;
    }

    /// <summary>Distance from (px, py) to the entity's strokes, and whether the point is inside one of its fills.</summary>
    private static (double D, bool InFill) Measure(Drawing drawing, Entity ent, double px, double py, double tol)
    {
        var sink = new DistanceSink(px, py);
        // The screen draws very large curves with extra chords inside the view;
        // hit tests ask for the same around the place they look at.
        var r = tol * 8;
        var near = new[] { px - r, py - r, px + r, py + r };
        var clip = new Tessellate.FineClip { Box = () => near };
        Emit.EmitEntity(ent, sink, Ctx(drawing, tol, [px - 1e6, py - 1e6, px + 1e6, py + 1e6], tol * 20, clip));
        return (Math.Sqrt(sink.D2), sink.InFill);
    }

    /// <summary>Distance from (px, py) to the entity as drawn, in world units (0 inside fills).</summary>
    public static double EntityDistance(Drawing drawing, Entity ent, double px, double py, double tol)
    {
        var (d, inFill) = Measure(drawing, ent, px, py, tol);
        return inFill ? 0 : d;
    }

    /// <summary>True when any drawn part of the entity touches the rectangle.</summary>
    public static bool EntityCrossesRect(Drawing drawing, Entity ent, double[] rect, double tol)
    {
        var sink = new RectSink(rect);
        var clip = new Tessellate.FineClip { Box = () => rect };
        Emit.EmitEntity(ent, sink, Ctx(drawing, tol, rect, tol * 20, clip));
        return sink.Hit;
    }

    /// <summary>
    /// Pick the topmost entity within `radius` of (px, py). `candidates` are ids
    /// from the spatial index; the object drawn later (on top) wins ties.
    /// </summary>
    public static PickResult? PickEntity(Drawing drawing, IEnumerable<int> candidates, double px, double py,
        double radius, Func<Entity, bool>? filter = null)
    {
        PickResult? best = null;
        PickResult? fillHit = null;
        var tol = radius / 4;
        // Place in the draw order, which DRAWORDER changes without changing ids.
        double Above(int id) => drawing.OrderKey.GetValueOrDefault(id, id);
        foreach (var id in candidates)
        {
            var ent = drawing.Entities.Get(id);
            if (ent == null || (filter != null && !filter(ent))) continue;
            var (d, inFill) = Measure(drawing, ent, px, py, tol);
            // Lines and edges near the cursor win over filled areas under it.
            if (d <= radius)
            {
                if (best == null || d < best.D || (d == best.D && Above(id) > Above(best.Id)))
                    best = new PickResult { Id = id, D = d };
            }
            else if (inFill && (fillHit == null || Above(id) > Above(fillHit.Id)))
            {
                fillHit = new PickResult { Id = id, D = 0 };
            }
        }
        return best ?? fillHit;
    }
}
