// Ported from reference/everything/src/cad/src/core/geom/fillet.js (AGPL-3.0-only).
//
// Fillet and chamfer.
//
// Fillet / Chamfer return E1 and E2 (updated copies, same id) trimmed or
// extended to the new corner, or null when an entity shrinks to nothing (the
// caller deletes it); Arc / Line is the new connecting entity (no id) or
// null. The functions return null when the operation is not possible.

using BkCad.Core;

namespace BkCad.Geometry;

/// <summary>Result of a corner operation: trimmed objects and the connector.</summary>
public sealed class FilletResult
{
    public Entity? E1;
    public Entity? E2;
    public Entity? Arc;
    public Entity? Line;
}

public static class Fillet
{
    /// <summary>Unit direction and length of a line entity.</summary>
    private static (double X, double Y, double L)? LineDir(LineEntity e)
    {
        var dx = e.X2 - e.X1;
        var dy = e.Y2 - e.Y1;
        var l = Math.Sqrt(dx * dx + dy * dy);
        return l > 0 ? (dx / l, dy / l, l) : null;
    }

    private sealed class Corner
    {
        public bool Parallel;
        public Pt X;
        public Pt V1, V2;
        public (double X, double Y) A, B;
    }

    /// <summary>
    /// Corner analysis of two lines: intersection X and unit directions v1, v2
    /// from X toward the kept (picked) side of each line.
    /// </summary>
    private static Corner? LineCorner(LineEntity e1, Pt p1, LineEntity e2, Pt p2)
    {
        var a = LineDir(e1);
        var b = LineDir(e2);
        if (a == null || b == null) return null;
        var den = a.Value.X * b.Value.Y - a.Value.Y * b.Value.X;
        if (Math.Abs(den) <= 1e-12) return new Corner { Parallel = true, A = (a.Value.X, a.Value.Y), B = (b.Value.X, b.Value.Y) };
        var wx = e2.X1 - e1.X1;
        var wy = e2.Y1 - e1.Y1;
        var t = (wx * b.Value.Y - wy * b.Value.X) / den;
        var X = new Pt(e1.X1 + a.Value.X * t, e1.Y1 + a.Value.Y * t);
        Pt Keep(LineEntity e, (double X, double Y) d, Pt p)
        {
            var s = (p.X - X.X) * d.X + (p.Y - X.Y) * d.Y;
            if (Math.Abs(s) <= Vec.TolFor(X.X, X.Y))
            {
                // Pick at the corner: keep the side holding the farther end point.
                var s1 = (e.X1 - X.X) * d.X + (e.Y1 - X.Y) * d.Y;
                var s2 = (e.X2 - X.X) * d.X + (e.Y2 - X.Y) * d.Y;
                s = Math.Abs(s1) > Math.Abs(s2) ? s1 : s2;
            }
            return s >= 0 ? new Pt(d.X, d.Y) : new Pt(-d.X, -d.Y);
        }
        return new Corner
        {
            X = X,
            V1 = Keep(e1, (a.Value.X, a.Value.Y), p1),
            V2 = Keep(e2, (b.Value.X, b.Value.Y), p2),
            A = (a.Value.X, a.Value.Y),
            B = (b.Value.X, b.Value.Y),
        };
    }

    private enum TrimState
    {
        Ok,
        Vanish,
        TooShort,
    }

    /// <summary>
    /// Line from its far end (along v from X) to point T, keeping the original
    /// orientation. TooShort when the kept side is too short to reach T (the
    /// line would flip), Vanish when it would shrink to nothing.
    /// </summary>
    private static (TrimState State, LineEntity? Result) TrimLineTo(LineEntity e, Pt X, Pt v, Pt T, double dist)
    {
        var k1 = (e.X1 - X.X) * v.X + (e.Y1 - X.Y) * v.Y;
        var k2 = (e.X2 - X.X) * v.X + (e.Y2 - X.Y) * v.Y;
        var far = Math.Max(k1, k2);
        var tol = Vec.TolFor(e.X1, e.Y1, Math.Sqrt((e.X2 - e.X1) * (e.X2 - e.X1) + (e.Y2 - e.Y1) * (e.Y2 - e.Y1)));
        if (far < dist - tol) return (TrimState.TooShort, null);
        if (far <= dist + tol) return (TrimState.Vanish, null);
        return (TrimState.Ok, k1 >= k2
            ? EntityOps.Update(e, u => { u.X2 = T.X; u.Y2 = T.Y; })
            : EntityOps.Update(e, u => { u.X1 = T.X; u.Y1 = T.Y; }));
    }

    private static FilletResult? FilletParallel(LineEntity e1, Pt p1, LineEntity e2, (double X, double Y) a)
    {
        var h = (e2.X1 - e1.X1) * -a.Y + (e2.Y1 - e1.Y1) * a.X;
        if (!(Math.Abs(h) > Vec.TolFor(e1.X1, e1.Y1, e2.X1))) return null;
        // End of e1 nearest the pick, and the outward direction w there.
        var d1 = Math.Sqrt((e1.X1 - p1.X) * (e1.X1 - p1.X) + (e1.Y1 - p1.Y) * (e1.Y1 - p1.Y));
        var d2 = Math.Sqrt((e1.X2 - p1.X) * (e1.X2 - p1.X) + (e1.Y2 - p1.Y) * (e1.Y2 - p1.Y));
        var atEnd = d2 <= d1;
        var E = atEnd ? new Pt(e1.X2, e1.Y2) : new Pt(e1.X1, e1.Y1);
        var w = atEnd ? new Pt(a.X, a.Y) : new Pt(-a.X, -a.Y);
        // Foot of E on the second line.
        var t = (E.X - e2.X1) * a.X + (E.Y - e2.Y1) * a.Y;
        var F = new Pt(e2.X1 + a.X * t, e2.Y1 + a.Y * t);
        var k1 = (e2.X1 - E.X) * w.X + (e2.Y1 - E.Y) * w.Y;
        var k2 = (e2.X2 - E.X) * w.X + (e2.Y2 - E.Y) * w.Y;
        var n2 = k1 >= k2
            ? EntityOps.Update(e2, u => { u.X1 = F.X; u.Y1 = F.Y; })
            : EntityOps.Update(e2, u => { u.X2 = F.X; u.Y2 = F.Y; });
        var c = new Pt((E.X + F.X) / 2, (E.Y + F.Y) / 2);
        var r = Math.Abs(h) / 2;
        var aE = Vec.NormAngle(Math.Atan2(E.Y - c.Y, E.X - c.X));
        var aF = Vec.NormAngle(Math.Atan2(F.Y - c.Y, F.X - c.X));
        var aw = Math.Atan2(w.Y, w.X);
        var ccwFromE = Vec.NormAngle(aw - aE) < Math.PI;
        var arc = ccwFromE
            ? EntityOps.ArcFrom(e1, c.X, c.Y, r, aE, aF)
            : EntityOps.ArcFrom(e1, c.X, c.Y, r, aF, aE);
        return new FilletResult { E1 = (LineEntity)e1.Clone(), E2 = n2, Arc = arc };
    }

    private static FilletResult? FilletLines(LineEntity e1, Pt p1, LineEntity e2, Pt p2, double? r)
    {
        var c = LineCorner(e1, p1, e2, p2);
        if (c == null) return null;
        if (c.Parallel) return r is null || r.Value > 0 ? FilletParallel(e1, p1, e2, c.A) : null;
        var X = c.X;
        var v1 = c.V1;
        var v2 = c.V2;
        var T1 = X;
        var T2 = X;
        double t = 0;
        ArcEntity? arc = null;
        if (r is { } rr && rr > 0)
        {
            var th = Math.Acos(Vec.Clamp(v1.X * v2.X + v1.Y * v2.Y, -1, 1));
            if (!(th > 1e-12) || !(th < Math.PI - 1e-12)) return null;
            t = rr / Math.Tan(th / 2);
            T1 = new Pt(X.X + v1.X * t, X.Y + v1.Y * t);
            T2 = new Pt(X.X + v2.X * t, X.Y + v2.Y * t);
            var bx = v1.X + v2.X;
            var by = v1.Y + v2.Y;
            var bl = Math.Sqrt(bx * bx + by * by);
            bx /= bl;
            by /= bl;
            var cd = rr / Math.Sin(th / 2);
            var C = new Pt(X.X + bx * cd, X.Y + by * cd);
            var a1 = Vec.NormAngle(Math.Atan2(T1.Y - C.Y, T1.X - C.X));
            var a2 = Vec.NormAngle(Math.Atan2(T2.Y - C.Y, T2.X - C.X));
            var left = v1.X * v2.Y - v1.Y * v2.X > 0;
            arc = left
                ? EntityOps.ArcFrom(e1, C.X, C.Y, rr, a2, a1)
                : EntityOps.ArcFrom(e1, C.X, C.Y, rr, a1, a2);
        }
        var (s1, n1) = TrimLineTo(e1, X, v1, T1, t);
        var (s2, n2) = TrimLineTo(e2, X, v2, T2, t);
        if (s1 == TrimState.TooShort || s2 == TrimState.TooShort) return null;
        return new FilletResult { E1 = n1, E2 = n2, Arc = arc };
    }

    /// <summary>Infinite / full-circle primitive of a line or arc entity.</summary>
    private static Prim CurvePrim(Entity e) => e switch
    {
        LineEntity l => new SegPrim { X1 = l.X1, Y1 = l.Y1, X2 = l.X2, Y2 = l.Y2 },
        ArcEntity a => new ArcPrim { Cx = a.Cx, Cy = a.Cy, R = a.R, A0 = 0, A1 = Vec.TwoPi, Full = true },
        _ => new SegPrim(),
    };

    /// <summary>Offsets of a line or circle by +-r (as extended primitives).</summary>
    private static List<Prim> OffsetPrims(Entity e, double r)
    {
        if (e is LineEntity l)
        {
            var d = LineDir(l)!.Value;
            var ox = -d.Y * r;
            var oy = d.X * r;
            return
            [
                new SegPrim { X1 = l.X1 + ox, Y1 = l.Y1 + oy, X2 = l.X2 + ox, Y2 = l.Y2 + oy },
                new SegPrim { X1 = l.X1 - ox, Y1 = l.Y1 - oy, X2 = l.X2 - ox, Y2 = l.Y2 - oy },
            ];
        }
        var a = (ArcEntity)e;
        var output = new List<Prim> { new ArcPrim { Cx = a.Cx, Cy = a.Cy, R = a.R + r, A0 = 0, A1 = Vec.TwoPi, Full = true } };
        if (Math.Abs(a.R - r) > Vec.TolFor(a.R))
            output.Add(new ArcPrim { Cx = a.Cx, Cy = a.Cy, R = Math.Abs(a.R - r), A0 = 0, A1 = Vec.TwoPi, Full = true });
        return output;
    }

    /// <summary>Tangent point on entity e of a circle of radius r and centre C tangent to it.</summary>
    private static Pt FootOn(Entity e, Pt C, double r)
    {
        if (e is LineEntity l)
        {
            var d = LineDir(l)!.Value;
            var t = (C.X - l.X1) * d.X + (C.Y - l.Y1) * d.Y;
            return new Pt(l.X1 + d.X * t, l.Y1 + d.Y * t);
        }
        var a = (ArcEntity)e;
        var dx = C.X - a.Cx;
        var dy = C.Y - a.Cy;
        var len = Math.Sqrt(dx * dx + dy * dy);
        var l2 = len > 0 ? len : 1;
        // A larger circle around the arc's circle touches it on the far side of
        // the arc's centre; outside it or inside it, on the near side.
        var k = r > a.R && l2 < r ? -a.R / l2 : a.R / l2;
        return new Pt(a.Cx + dx * k, a.Cy + dy * k);
    }

    /// <summary>Trim or extend a line or arc to point T, keeping the side containing pick p.</summary>
    private static Entity? TrimTo(Entity e, Pt T, Pt p)
    {
        if (e is LineEntity l)
        {
            var d = LineDir(l)!.Value;
            var tT = (T.X - l.X1) * d.X + (T.Y - l.Y1) * d.Y;
            var tp = (p.X - l.X1) * d.X + (p.Y - l.Y1) * d.Y;
            if (tp < tT)
                return Math.Abs(tT) <= Vec.TolFor(l.X1, l.Y1, d.L) ? null : EntityOps.Update(l, u => { u.X2 = T.X; u.Y2 = T.Y; });
            return Math.Abs(d.L - tT) <= Vec.TolFor(l.X1, l.Y1, d.L) ? null : EntityOps.Update(l, u => { u.X1 = T.X; u.Y1 = T.Y; });
        }
        var a = (ArcEntity)e;
        var sw = Vec.CcwSweep(a.Start, a.End);
        var aT = Math.Atan2(T.Y - a.Cy, T.X - a.Cx);
        var uT = Vec.NormAngle(aT - a.Start);
        // A pick at the very start of the arc may come out a rounding error before
        // it; that still is the start, not a full turn later.
        var up = Vec.SweepOffset(Math.Atan2(p.Y - a.Cy, p.X - a.Cx), a.Start, sw);
        bool keepStart;
        if (uT <= sw) keepStart = up < uT;
        else keepStart = uT - sw < Vec.TwoPi - uT;
        var tol = Vec.TolFor(a.R) / a.R;
        if (keepStart) return uT <= tol ? null : EntityOps.Update(a, u => { u.End = Vec.NormAngle(aT); });
        return Math.Abs(sw - uT) <= tol ? null : EntityOps.Update(a, u => { u.Start = Vec.NormAngle(aT); });
    }

    /// <summary>Copy of a line or arc moved by (dx, dy).</summary>
    private static Entity Moved(Entity e, double dx, double dy) => EntityOps.ShiftEntity(e, dx, dy);

    /// <summary>
    /// Result res for the moved copy loc of orig, moved back by (dx, dy);
    /// coordinates the operation left alone keep their original values exactly.
    /// </summary>
    private static Entity? MovedBack(Entity orig, Entity loc, Entity? res, double dx, double dy)
    {
        if (res == null) return null;
        switch (res)
        {
            case LineEntity r when orig is LineEntity o && loc is LineEntity l:
            {
                var e = (LineEntity)r.Clone();
                e.X1 = r.X1 == l.X1 ? o.X1 : r.X1 + dx;
                e.Y1 = r.Y1 == l.Y1 ? o.Y1 : r.Y1 + dy;
                e.X2 = r.X2 == l.X2 ? o.X2 : r.X2 + dx;
                e.Y2 = r.Y2 == l.Y2 ? o.Y2 : r.Y2 + dy;
                return e;
            }
            case ArcEntity r when orig is ArcEntity o && loc is ArcEntity l:
            {
                var e = (ArcEntity)r.Clone();
                e.Cx = r.Cx == l.Cx ? o.Cx : r.Cx + dx;
                e.Cy = r.Cy == l.Cy ? o.Cy : r.Cy + dy;
                return e;
            }
            default:
                return res;
        }
    }

    /// <summary>
    /// Run a corner operation on copies moved so the first object starts at the
    /// origin, and move its result back. The tolerances grow with the
    /// coordinates: far from the origin they take crossing circles for tangent
    /// ones and lines a few thousandths long for nothing.
    /// </summary>
    private static FilletResult? NearOrigin(Entity e1, Pt p1, Entity e2, Pt p2, Func<Entity, Pt, Entity, Pt, FilletResult?> fn)
    {
        double ox, oy;
        if (e1 is LineEntity l)
        {
            ox = l.X1;
            oy = l.Y1;
        }
        else
        {
            ox = ((ArcEntity)e1).Cx;
            oy = ((ArcEntity)e1).Cy;
        }
        if (ox == 0 && oy == 0) return fn(e1, p1, e2, p2);
        var l1 = EntityOps.ShiftEntity(e1, -ox, -oy);
        var l2 = EntityOps.ShiftEntity(e2, -ox, -oy);
        var res = fn(l1, new Pt(p1.X - ox, p1.Y - oy), l2, new Pt(p2.X - ox, p2.Y - oy));
        if (res == null) return null;
        return new FilletResult
        {
            E1 = MovedBack(e1, l1, res.E1, ox, oy),
            E2 = MovedBack(e2, l2, res.E2, ox, oy),
            Arc = res.Arc != null ? Moved(res.Arc, ox, oy) : null,
            Line = res.Line != null ? Moved(res.Line, ox, oy) : null,
        };
    }

    private static FilletResult? FilletGeneral(Entity e1, Pt p1, Entity e2, Pt p2, double? r)
    {
        if (!(r is { } rr0 && rr0 > 0))
        {
            var hits = Intersect.IntersectPrims(CurvePrim(e1), CurvePrim(e2), new IntersectOpts { ExtA = true, ExtB = true });
            Hit? best = null;
            var bs = double.PositiveInfinity;
            foreach (var h in hits)
            {
                var s = Math.Sqrt((h.X - p1.X) * (h.X - p1.X) + (h.Y - p1.Y) * (h.Y - p1.Y))
                        + Math.Sqrt((h.X - p2.X) * (h.X - p2.X) + (h.Y - p2.Y) * (h.Y - p2.Y));
                if (s < bs)
                {
                    bs = s;
                    best = h;
                }
            }
            if (best == null) return null;
            var T = new Pt(best.Value.X, best.Value.Y);
            return new FilletResult { E1 = TrimTo(e1, T, p1), E2 = TrimTo(e2, T, p2), Arc = null };
        }
        var rr = r!.Value;
        Pt? bestC = null;
        Pt bestT1 = default, bestT2 = default;
        var bestS = double.PositiveInfinity;
        foreach (var a in OffsetPrims(e1, rr))
        {
            foreach (var b in OffsetPrims(e2, rr))
            {
                foreach (var h in Intersect.IntersectPrims(a, b, new IntersectOpts { ExtA = true, ExtB = true }))
                {
                    var C = new Pt(h.X, h.Y);
                    var T1 = FootOn(e1, C, rr);
                    var T2 = FootOn(e2, C, rr);
                    var s = Math.Sqrt((T1.X - p1.X) * (T1.X - p1.X) + (T1.Y - p1.Y) * (T1.Y - p1.Y))
                            + Math.Sqrt((T2.X - p2.X) * (T2.X - p2.X) + (T2.Y - p2.Y) * (T2.Y - p2.Y));
                    if (s < bestS)
                    {
                        bestS = s;
                        bestC = C;
                        bestT1 = T1;
                        bestT2 = T2;
                    }
                }
            }
        }
        if (bestC == null) return null;
        var CC = bestC.Value;
        var a1 = Vec.NormAngle(Math.Atan2(bestT1.Y - CC.Y, bestT1.X - CC.X));
        var a2 = Vec.NormAngle(Math.Atan2(bestT2.Y - CC.Y, bestT2.X - CC.X));
        var arc = Vec.NormAngle(a2 - a1) <= Math.PI
            ? EntityOps.ArcFrom(e1, CC.X, CC.Y, rr, a1, a2)
            : EntityOps.ArcFrom(e1, CC.X, CC.Y, rr, a2, a1);
        return new FilletResult { E1 = TrimTo(e1, bestT1, p1), E2 = TrimTo(e2, bestT2, p2), Arc = arc };
    }

    /// <summary>
    /// Fillet two lines and / or arcs with radius r. p1 and p2 are pick points
    /// on the parts to keep. r = 0 (or null) trims or extends both to a sharp
    /// corner. Parallel lines get a half circle at the end of e1 nearest p1.
    /// </summary>
    public static FilletResult? Run(Entity e1, Pt p1, Entity e2, Pt p2, double? r)
    {
        if (e1 == null || e2 == null || ReferenceEquals(e1, e2)) return null;
        bool Ok(Entity e) => (e is LineEntity l && LineDir(l) != null) || (e is ArcEntity a && a.R > 0);
        if (!Ok(e1) || !Ok(e2)) return null;
        var lines = e1 is LineEntity && e2 is LineEntity;
        return NearOrigin(e1, p1, e2, p2, (a, pa, b, pb) =>
            lines ? FilletLines((LineEntity)a, pa, (LineEntity)b, pb, r) : FilletGeneral(a, pa, b, pb, r));
    }

    /// <summary>
    /// Chamfer two lines: distance d1 along e1 and d2 along e2 from their
    /// intersection. Returns E1, E2 and the connecting Line, or null.
    /// </summary>
    public static FilletResult? RunChamfer(Entity e1, Pt p1, Entity e2, Pt p2, double d1, double? d2 = null)
    {
        if (e1 == null || e2 == null || e1 is not LineEntity || e2 is not LineEntity) return null;
        var dd2 = d2 ?? d1;
        return NearOrigin(e1, p1, e2, p2, (a, pa, b, pb) => ChamferLines((LineEntity)a, pa, (LineEntity)b, pb, d1, dd2));
    }

    private static FilletResult? ChamferLines(LineEntity e1, Pt p1, LineEntity e2, Pt p2, double d1, double d2)
    {
        var c = LineCorner(e1, p1, e2, p2);
        if (c == null || c.Parallel) return null;
        var X = c.X;
        var C1 = new Pt(X.X + c.V1.X * d1, X.Y + c.V1.Y * d1);
        var C2 = new Pt(X.X + c.V2.X * d2, X.Y + c.V2.Y * d2);
        var (s1, n1) = TrimLineTo(e1, X, c.V1, C1, d1);
        var (s2, n2) = TrimLineTo(e2, X, c.V2, C2, d2);
        if (s1 == TrimState.TooShort || s2 == TrimState.TooShort) return null;
        var line = Math.Sqrt((C2.X - C1.X) * (C2.X - C1.X) + (C2.Y - C1.Y) * (C2.Y - C1.Y)) > Vec.TolFor(X.X, X.Y)
            ? EntityOps.LineFrom(e1, C1.X, C1.Y, C2.X, C2.Y)
            : null;
        return new FilletResult { E1 = n1, E2 = n2, Line = line };
    }

    private readonly record struct PolyCorner(double Tin, double Tout, double Bulge);

    /// <summary>
    /// Apply a corner operation at every vertex of a polyline whose two
    /// adjacent segments are straight. corner(din, dout, len) returns the
    /// cut-backs (distances back along the incoming and forward along the
    /// outgoing segment) or null to skip.
    /// </summary>
    private static PolylineEntity? CornerPolyline(PolylineEntity poly, Func<Pt, Pt, PolyCorner?> corner)
    {
        var pts = poly.Pts;
        var closed = poly.Closed;
        var n = Poly.VertexCount(pts);
        if (n < 3) return null;
        var segs = closed ? n : n - 1;
        var len = new double[segs];
        for (var i = 0; i < segs; i++)
        {
            var j = (i + 1) % n;
            len[i] = Math.Sqrt((pts[j * 3] - pts[i * 3]) * (pts[j * 3] - pts[i * 3]) + (pts[j * 3 + 1] - pts[i * 3 + 1]) * (pts[j * 3 + 1] - pts[i * 3 + 1]));
        }
        var res = new PolyCorner?[n];
        for (var i = 0; i < n; i++)
        {
            if (!closed && (i == 0 || i == n - 1)) continue;
            var ip = (i - 1 + n) % n;
            var inx = (i + 1) % n;
            if (Math.Abs(pts[ip * 3 + 2]) > Bulge.BulgeEps || Math.Abs(pts[i * 3 + 2]) > Bulge.BulgeEps) continue;
            var lin = len[ip];
            var lout = len[i];
            if (!(lin > 0 && lout > 0)) continue;
            var din = new Pt((pts[i * 3] - pts[ip * 3]) / lin, (pts[i * 3 + 1] - pts[ip * 3 + 1]) / lin);
            var dout = new Pt((pts[inx * 3] - pts[i * 3]) / lout, (pts[inx * 3 + 1] - pts[i * 3 + 1]) / lout);
            res[i] = corner(din, dout);
        }
        // Each segment must hold the cut-backs at both of its ends.
        for (var i = 0; i < segs; i++)
        {
            var j = (i + 1) % n;
            var a = res[i]?.Tout ?? 0;
            var b = res[j]?.Tin ?? 0;
            if (a + b > len[i] * (1 + 1e-12))
            {
                res[i] = null;
                res[j] = null;
            }
        }
        var output = new List<double>();
        var count = 0;
        for (var i = 0; i < n; i++)
        {
            var x = pts[i * 3];
            var y = pts[i * 3 + 1];
            var b = pts[i * 3 + 2];
            var c = res[i];
            if (c == null)
            {
                output.AddRange([x, y, b]);
                continue;
            }
            count++;
            var ip = (i - 1 + n) % n;
            var inx = (i + 1) % n;
            var lin = len[ip];
            var lout = len[i];
            var ix = x - ((x - pts[ip * 3]) / lin) * c.Value.Tin;
            var iy = y - ((y - pts[ip * 3 + 1]) / lin) * c.Value.Tin;
            var ox = x + ((pts[inx * 3] - x) / lout) * c.Value.Tout;
            var oy = y + ((pts[inx * 3 + 1] - y) / lout) * c.Value.Tout;
            output.AddRange([ix, iy, c.Value.Bulge]);
            output.AddRange([ox, oy, b]);
        }
        if (count == 0) return null;
        return EntityOps.Update(poly, u => u.Pts = output);
    }

    /// <summary>Fillet every straight-straight vertex of a polyline with radius r.</summary>
    public static PolylineEntity? RunPolyline(PolylineEntity poly, double r)
    {
        if (!(r > 0) || poly == null) return null;
        return CornerPolyline(poly, (din, dout) =>
        {
            var turn = din.X * dout.Y - din.Y * dout.X;
            var phi = Math.Atan2(Math.Abs(turn), din.X * dout.X + din.Y * dout.Y);
            if (!(phi > 1e-9) || !(phi < Math.PI - 1e-9)) return null;
            var t = r * Math.Tan(phi / 2);
            return new PolyCorner(t, t, Math.Sign(turn) * Math.Tan(phi / 4));
        });
    }

    /// <summary>Chamfer every straight-straight vertex of a polyline.</summary>
    public static PolylineEntity? RunChamferPolyline(PolylineEntity poly, double d1, double? d2 = null)
    {
        var dd2 = d2 ?? d1;
        if (!(d1 >= 0 && dd2 >= 0) || !(d1 + dd2 > 0) || poly == null) return null;
        return CornerPolyline(poly, (din, dout) =>
        {
            var turn = din.X * dout.Y - din.Y * dout.X;
            var phi = Math.Atan2(Math.Abs(turn), din.X * dout.X + din.Y * dout.Y);
            if (!(phi > 1e-9) || !(phi < Math.PI - 1e-9)) return null;
            return new PolyCorner(d1, dd2, 0);
        });
    }
}
