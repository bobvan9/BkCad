// Ported from reference/everything/src/cad/src/core/geom/trim.js (AGPL-3.0-only).
//
// Trim and extend.
//
// Every trimmable entity is given a one-dimensional parameter model: a
// domain [lo, hi] (cyclic for closed curves), a mapping from primitive hits to
// parameters, and a builder for the piece between two parameters. Trimming
// removes the parameter interval around the pick point bounded by the nearest
// cutting intersections.

using BkCad.Core;

namespace BkCad.Geometry;

/// <summary>Result of a trim: remove the entity and add these pieces (no ids).</summary>
public sealed class TrimResult
{
    public bool Remove;
    public List<Entity> Add = new();
}

/// <summary>One-dimensional parameter model of a trimmable entity.</summary>
public sealed class TrimModel
{
    public required List<Prim> Prims;
    public double Lo, Hi;
    public bool Cyclic;
    public double Eps;
    public required Func<Prim, double, double> Param;
    public required Func<double, double, Entity?> Piece;

    /// <summary>Parameter of a hit on prim p of a polyline: segment index + fraction.</summary>
    private static double PolyParam(Prim p, double t)
    {
        if (p is SegPrim) return p.Seg!.Value + t;
        var a = (ArcPrim)p;
        var f = (t - a.A0) / (a.A1 - a.A0);
        if (p.Rev) f = 1 - f;
        return p.Seg!.Value + f;
    }

    /// <summary>Parameter model of an entity, or null when it cannot be trimmed.</summary>
    public static TrimModel? Create(Entity ent)
    {
        var prims = BkCad.Geometry.Prims.ToPrims(ent);
        if (prims.Count == 0) return null;
        switch (ent)
        {
            case LineEntity l:
            {
                var dx = l.X2 - l.X1;
                var dy = l.Y2 - l.Y1;
                var len = Math.Sqrt(dx * dx + dy * dy);
                if (!(len > 0)) return null;
                Pt PointAt(double u) => new(l.X1 + dx * u, l.Y1 + dy * u);
                return new TrimModel
                {
                    Prims = prims,
                    Lo = 0,
                    Hi = 1,
                    Cyclic = false,
                    Eps = Vec.TolFor(l.X1, l.Y1, len) / len,
                    Param = (p, t) => t,
                    Piece = (u0, u1) =>
                    {
                        var a = PointAt(u0);
                        var b = PointAt(u1);
                        return EntityOps.LineFrom(l, a.X, a.Y, b.X, b.Y);
                    },
                };
            }
            case XLineEntity xl:
            case RayEntity _:
            {
                var p0 = (InfPrim)prims[0];
                var ray = ent is RayEntity;
                Pt PointAt(double u) => new(p0.X + p0.Dx * u, p0.Y + p0.Dy * u);
                return new TrimModel
                {
                    Prims = prims,
                    Lo = ray ? 0 : double.NegativeInfinity,
                    Hi = double.PositiveInfinity,
                    Cyclic = false,
                    Eps = Vec.TolFor(ent is XLineEntity x2 ? x2.X : ((RayEntity)ent).X, ent is XLineEntity x3 ? x3.Y : ((RayEntity)ent).Y),
                    Param = (p, t) => t,
                    Piece = (u0, u1) =>
                    {
                        if (double.IsNegativeInfinity(u0) && double.IsPositiveInfinity(u1))
                            return ent is XLineEntity x4
                                ? EntityOps.Derive(ent, new XLineEntity { X = x4.X, Y = x4.Y, Dx = p0.Dx, Dy = p0.Dy })
                                : EntityOps.Derive(ent, new RayEntity { X = ((RayEntity)ent).X, Y = ((RayEntity)ent).Y, Dx = p0.Dx, Dy = p0.Dy });
                        if (double.IsNegativeInfinity(u0))
                        {
                            var b = PointAt(u1);
                            return EntityOps.Derive(ent, new RayEntity { X = b.X, Y = b.Y, Dx = -p0.Dx, Dy = -p0.Dy });
                        }
                        var a = PointAt(u0);
                        if (double.IsPositiveInfinity(u1))
                            return EntityOps.Derive(ent, new RayEntity { X = a.X, Y = a.Y, Dx = p0.Dx, Dy = p0.Dy });
                        var b2 = PointAt(u1);
                        return EntityOps.LineFrom(ent, a.X, a.Y, b2.X, b2.Y);
                    },
                };
            }
            case CircleEntity c:
            case ArcEntity _:
            {
                var p0 = (ArcPrim)prims[0];
                var isCircle = ent is CircleEntity;
                var (cx, cy, r) = ent is CircleEntity cc ? (cc.Cx, cc.Cy, cc.R) : (((ArcEntity)ent).Cx, ((ArcEntity)ent).Cy, ((ArcEntity)ent).R);
                return new TrimModel
                {
                    Prims = prims,
                    Lo = p0.A0,
                    Hi = p0.A1,
                    Cyclic = isCircle,
                    Eps = Vec.TolFor(cx, cy, r) / r,
                    Param = (p, t) => isCircle ? Vec.NormAngle(t) : t,
                    Piece = (u0, u1) => EntityOps.ArcFrom(ent, cx, cy, r, Vec.NormAngle(u0), Vec.NormAngle(u1)),
                };
            }
            case EllipseEntity el:
            {
                var full = Ellipse.IsFull(el);
                var t0 = full ? 0 : Vec.NormAngle(el.Start);
                return new TrimModel
                {
                    Prims = prims,
                    Lo = t0,
                    Hi = t0 + Ellipse.Sweep(el),
                    Cyclic = full,
                    Eps = 1e-9,
                    Param = (p, t) => full ? Vec.NormAngle(t) : t,
                    Piece = (u0, u1) => EntityOps.Derive(el, new EllipseEntity
                    {
                        Cx = el.Cx, Cy = el.Cy, Mx = el.Mx, My = el.My, Ratio = el.Ratio,
                        Start = Vec.NormAngle(u0), End = Vec.NormAngle(u1),
                    }),
                };
            }
            case PolylineEntity pl:
            {
                var closed = pl.Closed;
                var m = Poly.SegmentCount(pl.Pts, closed);
                if (m == 0) return null;
                return new TrimModel
                {
                    Prims = prims,
                    Lo = 0,
                    Hi = m,
                    Cyclic = closed,
                    Eps = 1e-9,
                    Param = PolyParam,
                    Piece = (u0, u1) =>
                    {
                        var pts = Poly.SubPolyline(pl.Pts, closed, u0, u1);
                        return Poly.VertexCount(pts) >= 2 ? EntityOps.PolylineFrom(pl, pts, false) : null;
                    },
                };
            }
            case SplineEntity sp:
            {
                var (d0, d1) = Spline.Domain(sp);
                if (!(d1 > d0)) return null;
                var cyclic = sp.Closed;
                Entity? Mk(SplineGeom? s) => s == null
                    ? null
                    : EntityOps.Derive(sp, new SplineEntity
                    {
                        Degree = s.Degree, Ctrl = s.Ctrl, Knots = s.Knots, Fit = new List<double>(), Closed = false,
                    });
                return new TrimModel
                {
                    Prims = prims,
                    Lo = d0,
                    Hi = d1,
                    Cyclic = cyclic,
                    Eps = 1e-9 * (d1 - d0),
                    Param = (p, t) => t,
                    Piece = (u0, u1) =>
                    {
                        var per = d1 - d0;
                        if (u1 <= d1 + 1e-12 * per) return Mk(Spline.Sub(sp, u0, Math.Min(u1, d1)));
                        var a = Spline.Sub(sp, u0, d1);
                        var b = Spline.Sub(sp, d0, u1 - per);
                        if (a != null && b != null) return Mk(Spline.Join(a, b));
                        return Mk(a ?? b);
                    },
                };
            }
            default:
                return null;
        }
    }
}

public static class Trim
{
    /// <summary>Box of a primitive grown past the intersection tolerance and a curve's chord error.</summary>
    private static double[] PaddedBox(Prim p)
    {
        var b = Intersect.PrimBox(p);
        var pad = 1e-7 * Math.Max(1, Intersect.PrimScale(p)) + (p is PlPrim pl ? Intersect.PlSlack(pl) : 0);
        return [b.MinX - pad, b.MinY - pad, b.MaxX + pad, b.MaxY + pad];
    }

    /// <summary>Sorted, de-duplicated parameters where cutter primitives cross the entity.</summary>
    private static List<double> CutParams(TrimModel model, List<Prim> cutters, IntersectOpts? opts)
    {
        var output = new List<double>();
        var per = model.Hi - model.Lo;
        // A cutter whose box is clear of a piece cannot cross it (extended ones
        // can): skipping those keeps a long polyline among many cutters fast.
        var boxes = opts != null && (opts.ExtA || opts.ExtB) ? null : cutters.Select(PaddedBox).ToList();
        foreach (var p in model.Prims)
        {
            double[]? pb = boxes != null ? PaddedBox(p) : null;
            for (var k = 0; k < cutters.Count; k++)
            {
                var c = cutters[k];
                if (pb != null)
                {
                    var cb = boxes![k];
                    if (cb[0] > pb[2] || cb[2] < pb[0] || cb[1] > pb[3] || cb[3] < pb[1]) continue;
                }
                foreach (var h in Intersect.IntersectPrims(p, c, opts))
                {
                    var u = model.Param(p, h.Ta);
                    if (model.Cyclic)
                    {
                        u = model.Lo + (((u - model.Lo) % per) + per) % per;
                        if (model.Hi - u <= model.Eps) u = model.Lo;
                    }
                    output.Add(u);
                }
            }
        }
        output.Sort();
        var result = new List<double>();
        foreach (var u in output)
            if (result.Count == 0 || u - result[^1] > model.Eps)
                result.Add(u);
        if (model.Cyclic && result.Count > 1 && result[0] + per - result[^1] <= model.Eps) result.RemoveAt(result.Count - 1);
        return result;
    }

    /// <summary>Parameter of the point of the entity closest to (px, py).</summary>
    private static double? PickParam(TrimModel model, double px, double py)
    {
        var c = Nearest.ClosestOnPrims(model.Prims, px, py);
        return c != null ? model.Param(c.Prim!, c.T) : null;
    }

    /// <summary>
    /// Trim ent with cutting primitives at the pick point (px, py). Returns a
    /// TrimResult (added entities have no id) or null when nothing would be
    /// trimmed.
    /// </summary>
    public static TrimResult? TrimEntity(Entity ent, List<Prim>? cutters, double px, double py, IntersectOpts? opts = null)
    {
        // Work relative to the object: tolerances follow the coordinates, and far
        // from the origin they would merge cuts a few thousandths apart.
        var o = EntityOps.LocalOrigin(ent);
        if (o != null)
        {
            var near = cutters?.Select(p => Prims.ShiftPrim(p, -o.Value.X, -o.Value.Y)).ToList();
            var r = TrimEntity(EntityOps.ShiftEntity(ent, -o.Value.X, -o.Value.Y), near, px - o.Value.X, py - o.Value.Y, opts);
            if (r != null) r.Add = r.Add.Select(e => EntityOps.ShiftEntity(e, o.Value.X, o.Value.Y)).ToList();
            return r;
        }
        var model = TrimModel.Create(ent);
        if (model == null || cutters == null || cutters.Count == 0) return null;
        var u = PickParam(model, px, py);
        if (u == null) return null;
        var all = CutParams(model, cutters, opts);
        var lo = model.Lo;
        var hi = model.Hi;
        var eps = model.Eps;
        if (model.Cyclic)
        {
            if (all.Count < 2) return null;
            var per = hi - lo;
            var below = double.NegativeInfinity;
            var above = double.PositiveInfinity;
            foreach (var c in all)
            {
                if (c <= u && c > below) below = c;
                if (c > u && c < above) above = c;
            }
            if (double.IsNegativeInfinity(below)) below = all[^1] - per;
            if (double.IsPositiveInfinity(above)) above = all[0] + per;
            // A pick past the last cut keeps [first cut, last cut]: shift it back a
            // period so models that only wrap once (splines) see it in their domain.
            var shift = above >= hi ? per : 0;
            var piece = model.Piece(above - shift, below + per - shift);
            return new TrimResult { Remove = true, Add = piece != null ? new List<Entity> { piece } : new List<Entity>() };
        }
        var cuts = all.Where(c => c > lo + eps && c < hi - eps).ToList();
        if (cuts.Count == 0) return null;
        var below2 = lo;
        var above2 = hi;
        foreach (var c in cuts)
        {
            if (c <= u && c > below2) below2 = c;
            if (c > u && c < above2) above2 = c;
        }
        if (below2 == lo && above2 == hi) return null;
        var add = new List<Entity>();
        if (below2 > lo)
        {
            var p = model.Piece(lo, below2);
            if (p != null) add.Add(p);
        }
        if (above2 < hi)
        {
            var p = model.Piece(above2, hi);
            if (p != null) add.Add(p);
        }
        return new TrimResult { Remove = true, Add = add };
    }

    /// <summary>Nearest boundary parameter beyond `from` in direction dir (+1 / -1).</summary>
    private static double? NearestBeyond(List<double> parameters, double from, int dir, double eps, double limit = double.PositiveInfinity)
    {
        double? best = null;
        foreach (var t in parameters)
        {
            var d = (t - from) * dir;
            if (d > eps && d < limit && (best == null || d < (best.Value - from) * dir)) best = t;
        }
        return best;
    }

    /// <summary>Hits of an extended primitive against boundaries.</summary>
    private static List<Hit> ExtHits(Prim prim, List<Prim> boundaries, ExtendOpts? opts)
    {
        var output = new List<Hit>();
        var o = new IntersectOpts { ExtA = true, ExtB = opts?.ExtendBoundaries ?? false };
        foreach (var b in boundaries)
            foreach (var h in Intersect.IntersectPrims(prim, b, o))
                output.Add(h);
        return output;
    }

    /// <summary>Extend the end of a straight or arc piece; returns the new end point.</summary>
    private static Pt? ExtendLineEnd(double x1, double y1, double x2, double y2, bool atEnd, List<Prim> boundaries, ExtendOpts? opts)
    {
        var prim = new SegPrim { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 };
        var len = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
        if (!(len > 0)) return null;
        var eps = Vec.TolFor(x1, y1, len) / len;
        var ts = ExtHits(prim, boundaries, opts).Select(h => h.Ta).ToList();
        var t = atEnd ? NearestBeyond(ts, 1, 1, eps) : NearestBeyond(ts, 0, -1, eps);
        if (t == null) return null;
        return new Pt(x1 + (x2 - x1) * t.Value, y1 + (y2 - y1) * t.Value);
    }

    /// <summary>New angular extension (radians, &gt; 0) for an arc end, or null.</summary>
    private static double? ExtendArcAngle(double cx, double cy, double r, double endAngle, bool ccwDir, double sweepAbs,
        List<Prim> boundaries, ExtendOpts? opts)
    {
        var prim = new ArcPrim { Cx = cx, Cy = cy, R = r, A0 = 0, A1 = Vec.TwoPi, Full = true };
        var eps = Vec.TolFor(cx, cy, r) / r;
        double? best = null;
        foreach (var h in ExtHits(prim, boundaries, opts))
        {
            var d = ccwDir ? Vec.NormAngle(h.Ta - endAngle) : Vec.NormAngle(endAngle - h.Ta);
            if (d > eps && d < Vec.TwoPi - sweepAbs - eps && (best == null || d < best.Value)) best = d;
        }
        return best;
    }

    /// <summary>
    /// Extend the end of ent nearest the pick point to the nearest boundary
    /// intersection. Supports line, arc, ray and open polyline (first / last
    /// segment, straight or arc). Returns an updated copy (same id) or null.
    /// opts.ExtendBoundaries treats boundary edges as extended.
    /// </summary>
    public static Entity? ExtendEntity(Entity ent, List<Prim>? boundaries, double px, double py, ExtendOpts? opts = null)
    {
        if (boundaries == null || boundaries.Count == 0) return null;
        // Relative to the object, as for trimming.
        var o = EntityOps.LocalOrigin(ent);
        if (o != null)
        {
            var near = boundaries.Select(p => Prims.ShiftPrim(p, -o.Value.X, -o.Value.Y)).ToList();
            var r = ExtendEntity(EntityOps.ShiftEntity(ent, -o.Value.X, -o.Value.Y), near, px - o.Value.X, py - o.Value.Y, opts);
            return r != null ? EntityOps.ShiftEntity(r, o.Value.X, o.Value.Y) : null;
        }
        switch (ent)
        {
            case LineEntity l:
            {
                var dx = l.X2 - l.X1;
                var dy = l.Y2 - l.Y1;
                var l2 = dx * dx + dy * dy;
                if (!(l2 > 0)) return null;
                var t = ((px - l.X1) * dx + (py - l.Y1) * dy) / l2;
                var atEnd = t >= 0.5;
                var p = ExtendLineEnd(l.X1, l.Y1, l.X2, l.Y2, atEnd, boundaries, opts);
                if (p == null) return null;
                return atEnd
                    ? EntityOps.Update(l, u => { u.X2 = p.Value.X; u.Y2 = p.Value.Y; })
                    : EntityOps.Update(l, u => { u.X1 = p.Value.X; u.Y1 = p.Value.Y; });
            }
            case RayEntity ray:
            {
                var p = ExtendLineEnd(ray.X, ray.Y, ray.X + ray.Dx, ray.Y + ray.Dy, false, boundaries, opts);
                return p != null ? EntityOps.Update(ray, u => { u.X = p.Value.X; u.Y = p.Value.Y; }) : null;
            }
            case ArcEntity a:
            {
                var sw = Vec.CcwSweep(a.Start, a.End);
                var angle = Math.Atan2(py - a.Cy, px - a.Cx);
                var off = Vec.NormAngle(angle - a.Start);
                // Pick in the second half of the sweep (or past its end) extends the end.
                var atEnd = off <= sw ? off >= sw / 2 : off - sw < Vec.TwoPi - off;
                var d = ExtendArcAngle(a.Cx, a.Cy, a.R, atEnd ? a.End : a.Start, atEnd, sw, boundaries, opts);
                if (d == null) return null;
                return atEnd
                    ? EntityOps.Update(a, u => { u.End = Vec.NormAngle(u.End + d.Value); })
                    : EntityOps.Update(a, u => { u.Start = Vec.NormAngle(u.Start - d.Value); });
            }
            case PolylineEntity pl:
            {
                if (pl.Closed) return null;
                var pts = pl.Pts;
                var n = Poly.VertexCount(pts);
                if (n < 2) return null;
                var model = TrimModel.Create(pl);
                if (model == null) return null;
                var u = PickParam(model, px, py);
                var atEnd = u >= (n - 1) / 2.0;
                var i = atEnd ? n - 2 : 0;
                var aIdx = i * 3;
                var bIdx = aIdx + 3;
                var x1 = pts[aIdx];
                var y1 = pts[aIdx + 1];
                var x2 = pts[bIdx];
                var y2 = pts[bIdx + 1];
                var bulge = pts[aIdx + 2];
                var output = new List<double>(pts);
                if (!(Math.Abs(bulge) > Bulge.BulgeEps))
                {
                    var p = ExtendLineEnd(x1, y1, x2, y2, atEnd, boundaries, opts);
                    if (p == null) return null;
                    var k = atEnd ? bIdx : aIdx;
                    output[k] = p.Value.X;
                    output[k + 1] = p.Value.Y;
                    return EntityOps.Update(pl, e => e.Pts = output);
                }
                var arc = Bulge.ArcFromBulge(x1, y1, x2, y2, bulge)!.Value;
                var ccw = arc.Sweep > 0;
                var sweepAbs = Math.Abs(arc.Sweep);
                // At the end, the arc continues in its own direction; at the start, against it.
                var dirCcw = atEnd ? ccw : !ccw;
                var d = ExtendArcAngle(arc.Cx, arc.Cy, arc.R, atEnd ? arc.A1 : arc.A0, dirCcw, sweepAbs, boundaries, opts);
                if (d == null) return null;
                var ns = arc.Sweep + (ccw ? d.Value : -d.Value);
                var ang = atEnd
                    ? arc.A1 + (dirCcw ? d.Value : -d.Value)
                    : arc.A0 + (dirCcw ? d.Value : -d.Value);
                var k2 = atEnd ? bIdx : aIdx;
                output[k2] = arc.Cx + arc.R * Math.Cos(ang);
                output[k2 + 1] = arc.Cy + arc.R * Math.Sin(ang);
                output[aIdx + 2] = Math.Tan(ns / 4);
                return EntityOps.Update(pl, e => e.Pts = output);
            }
            default:
                return null;
        }
    }
}

/// <summary>Options of ExtendEntity.</summary>
public sealed class ExtendOpts
{
    public bool ExtendBoundaries;
}
