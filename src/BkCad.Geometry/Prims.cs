// Ported from reference/everything/src/cad/src/core/geom/prims.js (AGPL-3.0-only).
//
// Decomposition of entities into primitives for intersection, trimming and
// snapping. Primitives are classes here; the type switch replaces p.t.
//   SegPrim  straight segment
//   ArcPrim  CCW circle/arc with A0 in [0, 2PI) and A1 = A0 + sweep (may
//            exceed 2PI); a full circle has A0 = 0, A1 = 2PI
//   InfPrim  xline (Ray = false) or ray
//   PlPrim   flat polyline approximation of an ellipse or spline; Us[i] is
//            the curve parameter of vertex i, Src the entity and Dev the
//            chord tolerance it was sampled with
// Primitives from polylines, leaders and hatch loops carry Seg (index of the
// source segment); bulge arcs traversed clockwise also carry Rev. Hatch
// primitives carry Loop (loop index).

using BkCad.Core;

namespace BkCad.Geometry;

/// <summary>Relative tolerance used for curve approximations inside primitives.</summary>
public static class PrimTol
{
    public const double PlRelTol = 1e-4;
}

public abstract class Prim
{
    public int? Seg;
    public bool Rev;
    public int? Loop;
}

public sealed class SegPrim : Prim
{
    public double X1, Y1, X2, Y2;
    public double Dx => X2 - X1;
    public double Dy => Y2 - Y1;
}

public sealed class ArcPrim : Prim
{
    public double Cx, Cy, R, A0, A1;
    public bool Full;
}

public sealed class InfPrim : Prim
{
    public double X, Y, Dx, Dy;
    public bool Ray;
}

public sealed class PlPrim : Prim
{
    public List<double> Pts = new();
    public List<double> Us = new();
    public Entity Src = null!;
    public double Dev;

    // Lazily computed caches (the reference memoizes _scale / _box).
    public double? CachedScale;
    public BBox? CachedBox;
}

public static class Prims
{
    /// <summary>Push the primitive of one bulged segment (skips zero-length ones).</summary>
    public static List<Prim> BulgeSegPrim(List<Prim> output, double x1, double y1, double x2, double y2, double b, int seg)
    {
        if (x1 == x2 && y1 == y2) return output;
        if (!(Math.Abs(b) > Bulge.BulgeEps))
        {
            output.Add(new SegPrim { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Seg = seg });
            return output;
        }
        var a = Bulge.ArcFromBulge(x1, y1, x2, y2, b);
        if (a is not { } arc) return output;
        if (arc.Sweep > 0)
        {
            var a0 = Vec.NormAngle(arc.A0);
            output.Add(new ArcPrim { Cx = arc.Cx, Cy = arc.Cy, R = arc.R, A0 = a0, A1 = a0 + arc.Sweep, Full = false, Seg = seg });
        }
        else
        {
            var a0 = Vec.NormAngle(arc.A1);
            output.Add(new ArcPrim { Cx = arc.Cx, Cy = arc.Cy, R = arc.R, A0 = a0, A1 = a0 - arc.Sweep, Full = false, Seg = seg, Rev = true });
        }
        return output;
    }

    private static List<Prim> BulgeListPrims(List<Prim> output, IReadOnlyList<double> pts, bool closed, int? loop = null)
    {
        var n = pts.Count / 3;
        if (n < 2) return output;
        var segs = closed ? n : n - 1;
        var start = output.Count;
        for (var i = 0; i < segs; i++)
        {
            int a = i * 3;
            var b = (i + 1) % n * 3;
            BulgeSegPrim(output, pts[a], pts[a + 1], pts[b], pts[b + 1], pts[a + 2], i);
        }
        if (loop is { } k)
            for (var i = start; i < output.Count; i++) output[i].Loop = k;
        return output;
    }

    /// <summary>Flat polyline primitive for an ellipse (Us = parametric angles).</summary>
    public static PlPrim EllipsePrim(EllipseEntity e, double relTol = PrimTol.PlRelTol)
    {
        var a = Ellipse.Axes(e).A;
        var full = Ellipse.IsFull(e);
        var sw = Ellipse.Sweep(e);
        var t0 = full ? 0 : Vec.NormAngle(e.Start);
        var n = Math.Max(full ? 16 : 4, Tessellate.EllipseSegments(e, sw, a * relTol));
        var pts = Tessellate.AppendEllipse(new List<double>(), e, t0, sw, n);
        var us = new List<double>(n + 1);
        for (var i = 0; i <= n; i++) us.Add(t0 + sw * i / n);
        return new PlPrim { Pts = pts, Us = us, Src = e, Dev = a * relTol };
    }

    /// <summary>Flat polyline primitive for a spline (Us = knot parameters).</summary>
    public static PlPrim SplinePrim(SplineEntity s, double relTol = PrimTol.PlRelTol)
    {
        var c = s.Ctrl;
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
        double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
        for (var i = 0; i + 1 < c.Count; i += 2)
        {
            if (c[i] < x0) x0 = c[i];
            if (c[i] > x1) x1 = c[i];
            if (c[i + 1] < y0) y0 = c[i + 1];
            if (c[i + 1] > y1) y1 = c[i + 1];
        }
        var size = Math.Max(x1 - x0, y1 - y0);
        var dev = size > 0 ? size * relTol : 1e-9;
        var (pts, us) = Spline.Sample(s, dev);
        return new PlPrim { Pts = pts, Us = us, Src = s, Dev = dev };
    }

    /// <summary>Copy of a primitive moved by (dx, dy).</summary>
    public static Prim ShiftPrim(Prim p, double dx, double dy)
    {
        switch (p)
        {
            case SegPrim s:
                return new SegPrim { X1 = s.X1 + dx, Y1 = s.Y1 + dy, X2 = s.X2 + dx, Y2 = s.Y2 + dy, Seg = s.Seg };
            case ArcPrim a:
                return new ArcPrim { Cx = a.Cx + dx, Cy = a.Cy + dy, R = a.R, A0 = a.A0, A1 = a.A1, Full = a.Full, Seg = a.Seg, Rev = a.Rev, Loop = a.Loop };
            case InfPrim inf:
                return new InfPrim { X = inf.X + dx, Y = inf.Y + dy, Dx = inf.Dx, Dy = inf.Dy, Ray = inf.Ray };
            case PlPrim pl:
            {
                var pts = new List<double>(pl.Pts);
                for (var i = 0; i + 1 < pts.Count; i += 2)
                {
                    pts[i] += dx;
                    pts[i + 1] += dy;
                }
                return new PlPrim { Pts = pts, Us = pl.Us, Src = EntityOps.ShiftEntity(pl.Src, dx, dy), Dev = pl.Dev };
            }
            default:
                return p;
        }
    }

    private static List<Prim> InfFrom(double x, double y, double dx, double dy, bool ray)
    {
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (!(len > 0)) return new List<Prim>();
        return [new InfPrim { X = x, Y = y, Dx = dx / len, Dy = dy / len, Ray = ray }];
    }

    /// <summary>Decompose an entity into primitives (see the module comment).</summary>
    public static List<Prim> ToPrims(Entity ent)
    {
        switch (ent)
        {
            case LineEntity l:
                return [new SegPrim { X1 = l.X1, Y1 = l.Y1, X2 = l.X2, Y2 = l.Y2 }];            case XLineEntity x:
                return InfFrom(x.X, x.Y, x.Dx, x.Dy, false);
            case RayEntity r:
                return InfFrom(r.X, r.Y, r.Dx, r.Dy, true);
            case CircleEntity c:
                return c.R > 0 ? [new ArcPrim { Cx = c.Cx, Cy = c.Cy, R = c.R, A0 = 0, A1 = Vec.TwoPi, Full = true }] : new List<Prim>();
            case ArcEntity a:
            {
                if (!(a.R > 0)) return new List<Prim>();
                var a0 = Vec.NormAngle(a.Start);
                return [new ArcPrim { Cx = a.Cx, Cy = a.Cy, R = a.R, A0 = a0, A1 = a0 + Vec.CcwSweep(a.Start, a.End), Full = false }];
            }
            case EllipseEntity e:
                return Ellipse.Axes(e).A > 0 ? [EllipsePrim(e)] : new List<Prim>();
            case SplineEntity s:
                return s.Ctrl.Count >= 4 ? [SplinePrim(s)] : new List<Prim>();
            case PolylineEntity p:
                return BulgeListPrims(new List<Prim>(), p.Pts, p.Closed);
            case LeaderEntity ld:
            {
                var output = new List<Prim>();
                var p = ld.Pts;
                for (var i = 0; i + 3 < p.Count; i += 2)
                {
                    if (p[i] == p[i + 2] && p[i + 1] == p[i + 3]) continue;
                    output.Add(new SegPrim { X1 = p[i], Y1 = p[i + 1], X2 = p[i + 2], Y2 = p[i + 3], Seg = i >> 1 });
                }
                return output;
            }
            case HatchEntity h:
            {
                var output = new List<Prim>();
                for (var k = 0; k < h.Loops.Count; k++) BulgeListPrims(output, h.Loops[k], true, k);
                return output;
            }
            default:
                return new List<Prim>();
        }
    }
}
