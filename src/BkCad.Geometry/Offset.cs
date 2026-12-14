// Ported from reference/everything/src/cad/src/core/geom/offset.js (AGPL-3.0-only).
//
// Offset curves. OffsetEntity(ent, dist, sideX, sideY) builds new entities
// parallel to ent at distance dist on the side of the point (sideX, sideY).

using BkCad.Core;

namespace BkCad.Geometry;

public sealed class OffsetOptions
{
    public double RelTol = 2e-5;
}

public static class Offset
{
    private sealed class RawSeg
    {
        public bool Arc;
        public double Cx, Cy, R, Sweep, A0, A1;
        public double X1, Y1, X2, Y2;
        public double Vx, Vy;
        public double Ux, Uy;
        public double T0x, T0y, T1x, T1y;
    }

    private sealed class ChainSeg
    {
        public required RawSeg G;
        public double X1, Y1, X2, Y2;
        public double? Join;
        public double Sweep;
        public ChainSeg? Prev, Next;
        public bool Dead;
    }

    private sealed class LoopSeg
    {
        public required RawSeg G;
        public double X1, Y1, X2, Y2;
        public double? Join;
        public bool Trim;
    }

    private sealed class WedgeBound
    {
        public bool Normal;
        public double X, Y, Nx, Ny;
        public double Cx, Cy, R;
        public bool Out;
    }

    private sealed class Wedge
    {
        public double Vx, Vy, Tax, Tay, Tbx, Tby;
        public required WedgeBound A, B;
        public List<double> Box = new();
    }

    /// <summary>Signed side of (px, py) relative to a direction: +1 left, -1 right, 0 on.</summary>
    private static int SideOf(double x, double y, double dx, double dy, double px, double py)
    {
        var c = dx * (py - y) - dy * (px - x);
        var t = 1e-12 * Math.Sqrt(dx * dx + dy * dy) * Math.Max(1, Math.Sqrt((px - x) * (px - x) + (py - y) * (py - y)));
        return c > t ? 1 : c < -t ? -1 : 0;
    }

    /// <summary>Unit tangent (direction of travel) at the closest point of a primitive.</summary>
    private static (double X, double Y) PrimTangent(Prim p, double t)
    {
        switch (p)
        {
            case SegPrim s:
            {
                var l = Math.Sqrt(s.Dx * s.Dx + s.Dy * s.Dy);
                if (l == 0) l = 1;
                return (s.Dx / l, s.Dy / l);
            }
            case InfPrim inf:
                return (inf.Dx, inf.Dy);
            case ArcPrim a:
            {
                var k = a.Rev ? -1.0 : 1.0;
                return (-Math.Sin(t) * k, Math.Cos(t) * k);
            }
            default:
            {
                var c = Intersect.CurveAt(((PlPrim)p).Src, t);
                var l = Math.Sqrt(c.D.X * c.D.X + c.D.Y * c.D.Y);
                if (l == 0) l = 1;
                return (c.D.X / l, c.D.Y / l);
            }
        }
    }

    /// <summary>+1 when (px, py) is left of the entity's direction of travel, -1 right, 0 on it.</summary>
    private static int PickSide(IReadOnlyList<Prim> prims, double px, double py)
    {
        var c = Nearest.ClosestOnPrims(prims, px, py);
        if (c == null) return 0;
        var tg = PrimTangent(c.Prim!, c.T);
        return SideOf(c.X, c.Y, tg.X, tg.Y, px, py);
    }

    /// <summary>
    /// Offset a polyline by signed distance s (positive = left of travel).
    /// Returns the stride-3 point list or null.
    /// </summary>
    public static (List<double> Pts, bool Closed)? OffsetPolylinePts(IReadOnlyList<double> pts, bool closed, double s)
    {
        var n = pts.Count / 3;
        if (n < 2) return null;
        var segCount = closed ? n : n - 1;
        var scale = 0.0;
        for (var i = 0; i < n * 3; i += 3) scale = Math.Max(scale, Math.Max(Math.Abs(pts[i]), Math.Abs(pts[i + 1])));
        var tol = Vec.TolFor(scale, s);
        // Raw offset segments.
        var raw = new List<RawSeg>();
        for (var i = 0; i < segCount; i++)
        {
            var a = i * 3;
            var b = ((i + 1) % n) * 3;
            var x1 = pts[a];
            var y1 = pts[a + 1];
            var x2 = pts[b];
            var y2 = pts[b + 1];
            var len = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
            if (!(len > tol)) continue;
            var bulge = pts[a + 2];
            if (Math.Abs(bulge) > Bulge.BulgeEps)
            {
                var arc = Bulge.ArcFromBulge(x1, y1, x2, y2, bulge);
                if (arc is not { } ar) continue;
                var r = ar.Ccw ? ar.R - s : ar.R + s;
                if (!(r > tol)) continue;
                var a1 = ar.A0 + ar.Sweep;
                raw.Add(new RawSeg
                {
                    Arc = true,
                    Cx = ar.Cx,
                    Cy = ar.Cy,
                    R = r,
                    Sweep = ar.Sweep,
                    A0 = ar.A0,
                    A1 = a1,
                    X1 = ar.Cx + r * Math.Cos(ar.A0),
                    Y1 = ar.Cy + r * Math.Sin(ar.A0),
                    X2 = ar.Cx + r * Math.Cos(a1),
                    Y2 = ar.Cy + r * Math.Sin(a1),
                    Vx = x2,
                    Vy = y2,
                });
            }
            else
            {
                var ux = (x2 - x1) / len;
                var uy = (y2 - y1) / len;
                var ox = -uy * s;
                var oy = ux * s;
                raw.Add(new RawSeg { Ux = ux, Uy = uy, X1 = x1 + ox, Y1 = y1 + oy, X2 = x2 + ox, Y2 = y2 + oy, Vx = x2, Vy = y2 });
            }
        }
        var m0 = raw.Count;
        if (m0 == 0) return null;
        // Segments that collapse (reverse once trimmed to their neighbours) are
        // removed and their neighbours re-joined, round after round. Only
        // segments next to a removal change, so each round revisits just those.
        var res = raw.Select(g => new ChainSeg { G = g, X1 = g.X1, Y1 = g.Y1, X2 = g.X2, Y2 = g.Y2 }).ToList();
        for (var k = 0; k < m0; k++)
        {
            res[k].Prev = closed || k > 0 ? res[(k + m0 - 1) % m0] : null;
            res[k].Next = closed || k < m0 - 1 ? res[(k + 1) % m0] : null;
            res[k].Dead = false;
        }
        foreach (var r in res) if (r.Next != null) JoinSegs(r, r.Next, s, tol);
        void Rejoin(ChainSeg a, ChainSeg b)
        {
            a.X2 = a.G.X2;
            a.Y2 = a.G.Y2;
            a.Join = null;
            b.X1 = b.G.X1;
            b.Y1 = b.G.Y1;
            JoinSegs(a, b, s, tol);
        }
        // Validity: segments must keep their direction after trimming.
        bool IsBad(ChainSeg r)
        {
            if (r.G.Arc)
            {
                var ds = Vec.WrapPi(Math.Atan2(r.Y1 - r.G.Cy, r.X1 - r.G.Cx) - r.G.A0);
                var de = Vec.WrapPi(Math.Atan2(r.Y2 - r.G.Cy, r.X2 - r.G.Cx) - r.G.A1);
                r.Sweep = r.G.Sweep - ds + de;
                return r.Sweep * r.G.Sweep <= 0 || Math.Abs(r.Sweep) >= Vec.TwoPi;
            }
            var along = (r.X2 - r.X1) * r.G.Ux + (r.Y2 - r.Y1) * r.G.Uy;
            return !(along > tol);
        }
        var live = m0;
        var check = res;
        while (!(closed && live == 1))
        {
            var bad = check.Where(IsBad).ToList();
            if (bad.Count == 0) break;
            if (bad.Count == live) return null;
            foreach (var r in bad) r.Dead = true;
            live -= bad.Count;
            var near = new List<ChainSeg>();
            void AddNear(ChainSeg? c)
            {
                if (c != null && !c.Dead && !near.Contains(c)) near.Add(c);
            }
            foreach (var r in bad)
            {
                var p = r.Prev;
                var q = r.Next;
                if (p != null) p.Next = q;
                if (q != null) q.Prev = p;
                AddNear(p);
                AddNear(q);
            }
            var next = new List<ChainSeg>();
            void AddNext(ChainSeg? c)
            {
                if (c != null && !next.Contains(c)) next.Add(c);
            }
            foreach (var c in near)
            {
                if (c.Prev != null) Rejoin(c.Prev, c);
                else
                {
                    c.X1 = c.G.X1;
                    c.Y1 = c.G.Y1;
                }
                if (c.Next != null) Rejoin(c, c.Next);
                else
                {
                    c.X2 = c.G.X2;
                    c.Y2 = c.G.Y2;
                    c.Join = null;
                }
                AddNext(c);
                AddNext(c.Prev);
                AddNext(c.Next);
            }
            check = next;
        }
        // Emit vertices, starting from the first surviving segment.
        var first = res.FirstOrDefault(g => !g.Dead);
        if (first == null) return null;
        ChainSeg? cur = first;
        if (closed && live == 1) IsBad(cur);
        var output = new List<double>();
        for (var k = 0; k < live && cur != null; k++)
        {
            output.Add(cur.X1);
            output.Add(cur.Y1);
            output.Add(cur.G.Arc ? Math.Tan(cur.Sweep / 4) : 0);
            if (cur.Join != null)
            {
                output.Add(cur.X2);
                output.Add(cur.Y2);
                output.Add(cur.Join.Value);
            }
            if (cur.Next == null)
            {
                output.Add(cur.X2);
                output.Add(cur.Y2);
                output.Add(0);
            }
            cur = cur.Next;
        }
        return (output, closed);
    }

    /// <summary>Unit tangent of a bulge segment at its start (at = 0) or end (at = 1).</summary>
    private static (double X, double Y) BulgeTangent(double x1, double y1, double x2, double y2, double b, bool at)
    {
        var dx = x2 - x1;
        var dy = y2 - y1;
        var l = Math.Sqrt(dx * dx + dy * dy);
        if (l == 0) l = 1;
        // A bulge b arc leaves at 2 atan(b) clockwise from the chord and
        // arrives as far the other way.
        var t = (at ? 2 : -2) * Math.Atan(b);
        var c = Math.Cos(t);
        var sn = Math.Sin(t);
        return ((dx * c - dy * sn) / l, (dx * sn + dy * c) / l);
    }

    private static Prim SegPrimOf(RawSeg g)
        => g.Arc
            ? new ArcPrim { Cx = g.Cx, Cy = g.Cy, R = g.R, A0 = 0, A1 = Vec.TwoPi, Full = true }
            : new SegPrim { X1 = g.X1, Y1 = g.Y1, X2 = g.X2, Y2 = g.Y2 };

    private static Prim OwnPrim(RawSeg g)
    {
        if (!g.Arc) return new SegPrim { X1 = g.X1, Y1 = g.Y1, X2 = g.X2, Y2 = g.Y2 };
        var a0 = Vec.NormAngle(g.Sweep > 0 ? g.A0 : g.A1);
        return new ArcPrim { Cx = g.Cx, Cy = g.Cy, R = g.R, A0 = a0, A1 = a0 + Math.Abs(g.Sweep), Full = false };
    }

    /// <summary>Direction of travel of an offset segment at a point on it (or its extension).</summary>
    private static (double X, double Y) DirAt(RawSeg g, double x, double y)
    {
        if (!g.Arc) return (g.Ux, g.Uy);
        var k = g.Sweep > 0 ? 1.0 : -1.0;
        return (-(y - g.Cy) / g.R * k, (x - g.Cx) / g.R * k);
    }

    /// <summary>The offset curve as the outer boundary of a wedge, seen from the vertex.</summary>
    private static WedgeBound BoundOf(RawSeg g, double x, double y, double vx, double vy)
    {
        if (!g.Arc)
        {
            var l = Math.Sqrt((x - vx) * (x - vx) + (y - vy) * (y - vy));
            if (l == 0) l = 1;
            return new WedgeBound { Normal = true, X = x, Y = y, Nx = (x - vx) / l, Ny = (y - vy) / l };
        }
        var dvx = vx - g.Cx;
        var dvy = vy - g.Cy;
        return new WedgeBound { Cx = g.Cx, Cy = g.Cy, R = g.R, Out = g.R > Math.Sqrt(dvx * dvx + dvy * dvy) };
    }

    /// <summary>Points strictly between two points of an offset arc, along its travel.</summary>
    private static void ArcPts(RawSeg g, double xa, double ya, double xb, double yb, List<double> output)
    {
        var aa = Math.Atan2(ya - g.Cy, xa - g.Cx);
        var sw = Vec.WrapPi(Math.Atan2(yb - g.Cy, xb - g.Cx) - aa);
        for (var k = 1; k < 6; k++)
        {
            var ang = aa + sw * k / 6;
            output.Add(g.Cx + g.R * Math.Cos(ang));
            output.Add(g.Cy + g.R * Math.Sin(ang));
        }
    }

    /// <summary>
    /// Raw offset loop of a closed polyline by signed distance s that keeps
    /// every segment: convex corners get a sharp corner (or a round one when
    /// the sharp one is out of reach), concave ones are trimmed where the
    /// neighbours cross or linked by a chord inside the offset band when they
    /// don't, and arcs that collapse become chords through their centre.
    /// Every point of the true offset lies on this loop and its pieces only
    /// change between valid and invalid where it crosses itself (or enters a
    /// sharp corner's wedge). Returns the points and the flat polygons that
    /// sharp corners add beyond round ones.
    /// </summary>
    private static (List<double> Pts, List<Wedge> Wedges)? RawOffsetLoop(IReadOnlyList<double> pts, double s, double tol)
    {
        var n = pts.Count / 3;
        var segs = new List<RawSeg>();
        for (var i = 0; i < n; i++)
        {
            var a = i * 3;
            var b = ((i + 1) % n) * 3;
            var x1 = pts[a];
            var y1 = pts[a + 1];
            var x2 = pts[b];
            var y2 = pts[b + 1];
            var len = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
            if (!(len > tol)) continue;
            var bulge = pts[a + 2];
            var t0 = BulgeTangent(x1, y1, x2, y2, bulge, false);
            var t1 = BulgeTangent(x1, y1, x2, y2, bulge, true);
            var g = new RawSeg { Vx = x2, Vy = y2, T0x = t0.X, T0y = t0.Y, T1x = t1.X, T1y = t1.Y };
            var arc = Math.Abs(bulge) > Bulge.BulgeEps ? Bulge.ArcFromBulge(x1, y1, x2, y2, bulge) : null;
            if (arc is { } ar)
            {
                var r = ar.Ccw ? ar.R - s : ar.R + s;
                var a1 = ar.A0 + ar.Sweep;
                // Past the centre the offset of the arc is a chord between its reflected ends.
                var rr = r > tol ? r : Math.Min(r, 0);
                g.X1 = ar.Cx + rr * Math.Cos(ar.A0);
                g.Y1 = ar.Cy + rr * Math.Sin(ar.A0);
                g.X2 = ar.Cx + rr * Math.Cos(a1);
                g.Y2 = ar.Cy + rr * Math.Sin(a1);
                if (r > tol)
                {
                    g.Arc = true;
                    g.Cx = ar.Cx;
                    g.Cy = ar.Cy;
                    g.R = r;
                    g.Sweep = ar.Sweep;
                    g.A0 = ar.A0;
                    g.A1 = a1;
                }
            }
            else
            {
                g.X1 = x1 - t0.Y * s;
                g.Y1 = y1 + t0.X * s;
                g.X2 = x2 - t0.Y * s;
                g.Y2 = y2 + t0.X * s;
            }
            if (!g.Arc)
            {
                var l = Math.Sqrt((g.X2 - g.X1) * (g.X2 - g.X1) + (g.Y2 - g.Y1) * (g.Y2 - g.Y1));
                g.Ux = l > 0 ? (g.X2 - g.X1) / l : 0;
                g.Uy = l > 0 ? (g.Y2 - g.Y1) / l : 0;
            }
            segs.Add(g);
        }
        var m = segs.Count;
        if (m == 0) return null;
        var res = segs.Select(g => new LoopSeg { G = g, X1 = g.X1, Y1 = g.Y1, X2 = g.X2, Y2 = g.Y2 }).ToList();
        var wedges = new List<Wedge>();
        for (var k = 0; k < m; k++)
        {
            var A = res[k];
            var B = res[(k + 1) % m];
            var ex = A.G.X2;
            var ey = A.G.Y2;
            var sx = B.G.X1;
            var sy = B.G.Y1;
            if (Math.Sqrt((ex - sx) * (ex - sx) + (ey - sy) * (ey - sy)) <= tol * 10)
            {
                A.X2 = B.X1 = (ex + sx) / 2;
                A.Y2 = B.Y1 = (ey + sy) / 2;
                continue;
            }
            var vx = A.G.Vx;
            var vy = A.G.Vy;
            // Round join from A's end to B's start around the vertex, turning
            // away from the offset side; it is the short way round at convex
            // corners.
            var sw = Vec.NormAngle(Math.Atan2(sy - vy, sx - vx) - Math.Atan2(ey - vy, ex - vx));
            if (s > 0) sw -= Vec.TwoPi;
            if (Math.Abs(sw) <= Math.PI + 1e-9)
            {
                Hit? best = null;
                var bd = double.PositiveInfinity;
                foreach (var h in Intersect.IntersectPrims(SegPrimOf(A.G), SegPrimOf(B.G), new IntersectOpts { ExtA = true, ExtB = true }))
                {
                    var dd = Math.Sqrt((h.X - vx) * (h.X - vx) + (h.Y - vy) * (h.Y - vy));
                    if (dd < bd)
                    {
                        bd = dd;
                        best = h;
                    }
                }
                if (best is { } bh && bd <= Math.Abs(s) * 1e3)
                {
                    // The corner must lie ahead of A's end and behind B's start.
                    var da = DirAt(A.G, ex, ey);
                    var db = DirAt(B.G, sx, sy);
                    var ahead = (bh.X - ex) * da.X + (bh.Y - ey) * da.Y;
                    var behind = (sx - bh.X) * db.X + (sy - bh.Y) * db.Y;
                    var ea = A.G.Arc
                        ? Math.Abs(Vec.WrapPi(Math.Atan2(bh.Y - A.G.Cy, bh.X - A.G.Cx) - A.G.A1))
                        : 0;
                    var eb = B.G.Arc
                        ? Math.Abs(Vec.WrapPi(Math.Atan2(bh.Y - B.G.Cy, bh.X - B.G.Cx) - B.G.A0))
                        : 0;
                    if (ahead >= -tol && behind >= -tol && ea < Math.PI / 2 && eb < Math.PI / 2)
                    {
                        var box = new List<double> { vx, vy, ex, ey, bh.X, bh.Y, sx, sy };
                        if (A.G.Arc) ArcPts(A.G, ex, ey, bh.X, bh.Y, box);
                        if (B.G.Arc) ArcPts(B.G, bh.X, bh.Y, sx, sy, box);
                        wedges.Add(new Wedge
                        {
                            Vx = vx,
                            Vy = vy,
                            Tax = A.G.T1x,
                            Tay = A.G.T1y,
                            Tbx = B.G.T0x,
                            Tby = B.G.T0y,
                            A = BoundOf(A.G, ex, ey, vx, vy),
                            B = BoundOf(B.G, sx, sy, vx, vy),
                            Box = box,
                        });
                        A.X2 = B.X1 = bh.X;
                        A.Y2 = B.Y1 = bh.Y;
                        continue;
                    }
                }
                A.Join = Math.Tan(sw / 4);
                continue;
            }
            Hit? bestLong = null;
            var bdLong = double.PositiveInfinity;
            foreach (var h in Intersect.IntersectPrims(OwnPrim(A.G), OwnPrim(B.G)))
            {
                var dd = Math.Sqrt((h.X - vx) * (h.X - vx) + (h.Y - vy) * (h.Y - vy));
                if (dd < bdLong)
                {
                    bdLong = dd;
                    bestLong = h;
                }
            }
            if (bestLong is { } bl)
            {
                A.X2 = B.X1 = bl.X;
                A.Y2 = B.Y1 = bl.Y;
                A.Trim = true;
            }
            else A.Join = 0;
        }
        // A segment trimmed from both ends may turn around: link its neighbours
        // with chords instead (that only lengthens segments).
        double SweepOf(LoopSeg r)
        {
            var ds = Vec.WrapPi(Math.Atan2(r.Y1 - r.G.Cy, r.X1 - r.G.Cx) - r.G.A0);
            var de = Vec.WrapPi(Math.Atan2(r.Y2 - r.G.Cy, r.X2 - r.G.Cx) - r.G.A1);
            return r.G.Sweep - ds + de;
        }
        bool Reversed(LoopSeg r)
        {
            if (r.G.Arc)
            {
                var sw2 = SweepOf(r);
                return sw2 * r.G.Sweep <= 0 || Math.Abs(sw2) >= Vec.TwoPi;
            }
            return (r.X2 - r.X1) * r.G.Ux + (r.Y2 - r.Y1) * r.G.Uy < -tol;
        }
        void Untrim(LoopSeg a, LoopSeg b)
        {
            if (!a.Trim) return;
            a.Trim = false;
            a.X2 = a.G.X2;
            a.Y2 = a.G.Y2;
            b.X1 = b.G.X1;
            b.Y1 = b.G.Y1;
            a.Join = 0;
        }
        for (var k = 0; k < m; k++)
        {
            var r = res[k];
            if (!Reversed(r)) continue;
            Untrim(res[(k + m - 1) % m], r);
            Untrim(r, res[(k + 1) % m]);
        }
        var output = new List<double>();
        foreach (var r in res)
        {
            output.Add(r.X1);
            output.Add(r.Y1);
            output.Add(r.G.Arc ? Math.Tan(SweepOf(r) / 4) : 0);
            if (r.Join != null)
            {
                output.Add(r.X2);
                output.Add(r.Y2);
                output.Add(r.Join.Value);
            }
        }
        return (output, wedges);
    }

    /// <summary>Connect the end of A to the start of B (extend / trim or round join).</summary>
    private static void JoinSegs(ChainSeg a, ChainSeg b, double s, double tol)
    {
        var ex = a.X2;
        var ey = a.Y2;
        var sx = b.X1;
        var sy = b.Y1;
        if (Math.Sqrt((ex - sx) * (ex - sx) + (ey - sy) * (ey - sy)) <= tol * 10)
        {
            var mx = (ex + sx) / 2;
            var my = (ey + sy) / 2;
            a.X2 = b.X1 = mx;
            a.Y2 = b.Y1 = my;
            return;
        }
        var hits = Intersect.IntersectPrims(SegPrimOf(a.G), SegPrimOf(b.G), new IntersectOpts { ExtA = true, ExtB = true });
        // Reference: the original vertex the two segments met at.
        var rx = a.G.Vx;
        var ry = a.G.Vy;
        Hit? best = null;
        var bd = double.PositiveInfinity;
        foreach (var h in hits)
        {
            var d = Math.Sqrt((h.X - rx) * (h.X - rx) + (h.Y - ry) * (h.Y - ry));
            if (d < bd)
            {
                bd = d;
                best = h;
            }
        }
        // Accept the corner when it is not absurdly far compared to the offset.
        if (best is { } bh && bd <= Math.Abs(s) * 1e3)
        {
            a.X2 = b.X1 = bh.X;
            a.Y2 = b.Y1 = bh.Y;
            return;
        }
        // Round join around the original vertex.
        var a0 = Math.Atan2(ey - ry, ex - rx);
        var a1 = Math.Atan2(sy - ry, sx - rx);
        var sw = Vec.NormAngle(a1 - a0);
        if (s > 0) sw -= Vec.TwoPi;
        if (sw == 0 || Math.Abs(sw) >= Vec.TwoPi) return;
        if (Math.Abs(sw) > Math.PI + 1e-9)
        {
            // The join would go the long way round: the corner is concave and
            // the offsets just miss each other, so link them straight.
            a.Join = 0;
            return;
        }
        a.Join = Math.Tan(sw / 4);
    }

    /// <summary>Polyline parameter (segment index + fraction) of a hit on a bulge-list primitive.</summary>
    private static double HitParam(Prim p, double t)
    {
        var seg = p.Seg ?? 0;
        if (p is SegPrim) return seg + t;
        var a = (ArcPrim)p;
        var f = (t - a.A0) / (a.A1 - a.A0);
        return seg + (a.Rev ? 1 - f : f);
    }

    /// <summary>Pairs of primitives with overlapping boxes (sweep along x).</summary>
    private static void OverlappingPairs(IReadOnlyList<Prim> prims, Action<Prim, Prim> fn)
    {
        var boxes = new List<(double X0, double Y0, double X1, double Y1)>();
        foreach (var p in prims)
        {
            if (p is SegPrim s)
                boxes.Add((Math.Min(s.X1, s.X2), Math.Min(s.Y1, s.Y2), Math.Max(s.X1, s.X2), Math.Max(s.Y1, s.Y2)));
            else
            {
                var a = (ArcPrim)p;
                boxes.Add((a.Cx - a.R, a.Cy - a.R, a.Cx + a.R, a.Cy + a.R));
            }
        }
        var order = Enumerable.Range(0, prims.Count).OrderBy(k => boxes[k].X0).ToList();
        for (var k = 0; k < order.Count; k++)
        {
            var a = boxes[order[k]];
            for (var l = k + 1; l < order.Count; l++)
            {
                var b = boxes[order[l]];
                if (b.X0 > a.X1) break;
                if (b.Y0 <= a.Y1 && b.Y1 >= a.Y0) fn(prims[order[k]], prims[order[l]]);
            }
        }
    }

    /// <summary>Drop vertices of a closed stride-3 list between two collinear straight segments.</summary>
    private static List<double> DropCollinear(IReadOnlyList<double> pts, double tol)
    {
        var output = new List<double>();
        var n = pts.Count / 3;
        for (var i = 0; i < n; i++)
        {
            var p = ((i + n - 1) % n) * 3;
            var c = i * 3;
            var q = ((i + 1) % n) * 3;
            if (n - i + output.Count / 3 > 3 && pts[p + 2] == 0 && pts[c + 2] == 0)
            {
                var ax = pts[c] - pts[p];
                var ay = pts[c + 1] - pts[p + 1];
                var bx = pts[q] - pts[c];
                var by = pts[q + 1] - pts[c + 1];
                var la = Math.Sqrt(ax * ax + ay * ay);
                var lb = Math.Sqrt(bx * bx + by * by);
                if (Math.Abs(ax * by - ay * bx) <= tol * (la + lb) && ax * bx + ay * by > 0) continue;
            }
            output.Add(pts[c]);
            output.Add(pts[c + 1]);
            output.Add(pts[c + 2]);
        }
        return output;
    }

    /// <summary>
    /// Uniform grid over boxes [x0, y0, x1, y1]; the visit function calls
    /// fn(index) for the boxes in the cells a query box touches (possibly more
    /// than once) until fn returns true, and returns whether it did.
    /// </summary>
    private static Func<double, double, double, double, Func<int, bool>, bool> BoxGrid(
        IReadOnlyList<(double X0, double Y0, double X1, double Y1)> boxes, double cell)
    {
        var gx0 = double.PositiveInfinity;
        var gy0 = double.PositiveInfinity;
        var gx1 = double.NegativeInfinity;
        var gy1 = double.NegativeInfinity;
        foreach (var b in boxes)
        {
            gx0 = Math.Min(gx0, b.X0);
            gy0 = Math.Min(gy0, b.Y0);
            gx1 = Math.Max(gx1, b.X1);
            gy1 = Math.Max(gy1, b.Y1);
        }
        // At most ~4 cells per box on average and a bounded total.
        var area = Math.Max((gx1 - gx0) * (gy1 - gy0), 1e-300);
        var h = Math.Max(cell, Math.Max(Math.Sqrt(area / Math.Max(1, boxes.Count * 4)), 1e-300));
        var nx = (int)Math.Min(4096, Math.Floor((gx1 - gx0) / h) + 1);
        var ny = (int)Math.Min(4096, Math.Floor((gy1 - gy0) / h) + 1);
        var hx = (gx1 - gx0) / nx;
        if (hx == 0) hx = h;
        var hy = (gy1 - gy0) / ny;
        if (hy == 0) hy = h;
        int Ix(double x) => (int)Math.Max(0, Math.Min(nx - 1, Math.Floor((x - gx0) / hx)));
        int Iy(double y) => (int)Math.Max(0, Math.Min(ny - 1, Math.Floor((y - gy0) / hy)));
        var cells = new Dictionary<long, List<int>>();
        for (var k = 0; k < boxes.Count; k++)
        {
            var b = boxes[k];
            for (var j = Iy(b.Y0); j <= Iy(b.Y1); j++)
            {
                for (var i = Ix(b.X0); i <= Ix(b.X1); i++)
                {
                    var key = (long)j * nx + i;
                    if (!cells.TryGetValue(key, out var c)) cells[key] = c = new List<int>();
                    c.Add(k);
                }
            }
        }
        return (x0, y0, x1, y1, fn) =>
        {
            if (x1 < gx0 || y1 < gy0 || x0 > gx1 || y0 > gy1) return false;
            // The middle cell first: point queries usually end there.
            if (cells.TryGetValue((long)Iy((y0 + y1) / 2) * nx + Ix((x0 + x1) / 2), out var mc))
                foreach (var k in mc)
                    if (fn(k))
                        return true;
            for (var j = Iy(y0); j <= Iy(y1); j++)
            {
                for (var i = Ix(x0); i <= Ix(x1); i++)
                {
                    if (!cells.TryGetValue((long)j * nx + i, out var c)) continue;
                    foreach (var k in c)
                        if (fn(k))
                            return true;
                }
            }
            return false;
        };
    }

    /// <summary>Bounding box of a seg or arc primitive (whole circle for arcs).</summary>
    private static (double X0, double Y0, double X1, double Y1) PrimBox(Prim p)
    {
        if (p is SegPrim s)
            return (Math.Min(s.X1, s.X2), Math.Min(s.Y1, s.Y2), Math.Max(s.X1, s.X2), Math.Max(s.Y1, s.Y2));
        var a = (ArcPrim)p;
        return (a.Cx - a.R, a.Cy - a.R, a.Cx + a.R, a.Cy + a.R);
    }

    /// <summary>Test for points closer than dmin to any of the (seg / arc) primitives.</summary>
    private static Func<double, double, bool> NearTester(IReadOnlyList<Prim> prims, double dmin)
    {
        var visit = BoxGrid(prims.Select(PrimBox).ToList(), dmin);
        var d2 = dmin * dmin;
        return (x, y) =>
            visit(x - dmin, y - dmin, x + dmin, y + dmin, k =>
            {
                var p = prims[k];
                if (p is SegPrim s)
                {
                    var dx = s.X2 - s.X1;
                    var dy = s.Y2 - s.Y1;
                    var l2 = dx * dx + dy * dy;
                    var t = l2 > 0 ? Math.Max(0, Math.Min(1, ((x - s.X1) * dx + (y - s.Y1) * dy) / l2)) : 0;
                    var ex = s.X1 + dx * t - x;
                    var ey = s.Y1 + dy * t - y;
                    return ex * ex + ey * ey < d2;
                }
                var c = Nearest.ClosestOnPrim(p, x, y);
                return c != null && c.D2 < d2;
            });
    }

    /// <summary>
    /// Test for points strictly inside (by more than eps) any sharp-corner
    /// wedge: past the normal at the end of the first segment, before the
    /// normal at the start of the second, and inside both offset curves.
    /// </summary>
    private static Func<double, double, bool> WedgeTester(IReadOnlyList<Wedge> wedges, double eps)
    {
        if (wedges.Count == 0) return (_, _) => false;
        var boxes = wedges.Select(w =>
        {
            var b = (X0: double.PositiveInfinity, Y0: double.PositiveInfinity, X1: double.NegativeInfinity, Y1: double.NegativeInfinity);
            var box = w.Box;
            for (var i = 0; i < box.Count; i += 2)
            {
                b.X0 = Math.Min(b.X0, box[i]);
                b.Y0 = Math.Min(b.Y0, box[i + 1]);
                b.X1 = Math.Max(b.X1, box[i]);
                b.Y1 = Math.Max(b.Y1, box[i + 1]);
            }
            return b;
        }).ToList();
        bool Inside(WedgeBound c, double x, double y)
        {
            if (c.Normal) return (x - c.X) * c.Nx + (y - c.Y) * c.Ny < -eps;
            var r = Math.Sqrt((x - c.Cx) * (x - c.Cx) + (y - c.Cy) * (y - c.Cy));
            return c.Out ? r < c.R - eps : r > c.R + eps;
        }
        var visit = BoxGrid(boxes, 0);
        return (x, y) =>
            visit(x, y, x, y, k =>
            {
                var b = boxes[k];
                if (x < b.X0 || x > b.X1 || y < b.Y0 || y > b.Y1) return false;
                var w = wedges[k];
                var dx = x - w.Vx;
                var dy = y - w.Vy;
                if (!(dx * w.Tax + dy * w.Tay > eps && dx * w.Tbx + dy * w.Tby < -eps)) return false;
                return Inside(w.A, x, y) && Inside(w.B, x, y);
            });
    }

    /// <summary>
    /// Remove the invalid parts of a closed raw offset: split it at its
    /// self-intersections, drop the pieces that come closer than d to the
    /// source primitives, lie inside a sharp corner's wedge or leave the side
    /// accepted by onSide (optional), and stitch the rest into closed loops.
    /// slack widens the distance tolerance for approximate sources.
    /// </summary>
    private static List<List<double>> ClipClosedOffset(
        List<double> pts, IReadOnlyList<Prim> srcPrims, double d, Func<double, double, bool>? onSide, IReadOnlyList<Wedge> wedges, double slack = 0)
    {
        var m = Poly.SegmentCount(pts, true);
        var prims = Prims.ToPrims(new PolylineEntity { Pts = pts, Closed = true });
        var scale = 0.0;
        var size = 0.0;
        foreach (var p in prims)
        {
            scale = Math.Max(scale, Intersect.PrimScale(p));
            size = Math.Max(size, Intersect.PrimSize(p));
        }
        var tol = Vec.TolFor(scale, d);
        var joinTol = Math.Max(tol * 10, 1e-9 * size);
        // Arc length along the loop at a parameter.
        var acc = new double[m + 1];
        for (var i = 0; i < m; i++)
        {
            var a = i * 3;
            var b = ((i + 1) % m) * 3;
            var c = Math.Sqrt((pts[b] - pts[a]) * (pts[b] - pts[a]) + (pts[b + 1] - pts[a + 1]) * (pts[b + 1] - pts[a + 1]));
            var h = 2 * Math.Atan(Math.Abs(pts[a + 2]));
            acc[i + 1] = acc[i] + (h > 1e-9 ? c * h / Math.Sin(h) : c);
        }
        double LenAt(double u)
        {
            var i = Math.Min(m - 1, (int)Math.Floor(u));
            return acc[i] + (acc[i + 1] - acc[i]) * (u - i);
        }
        var cuts = new List<double>();
        OverlappingPairs(prims, (a, b) =>
        {
            foreach (var h in Intersect.IntersectPrims(a, b))
            {
                var ua = HitParam(a, h.Ta);
                var ub = HitParam(b, h.Tb);
                // A shared vertex of consecutive segments has the same parameter
                // on both; hits a tiny stretch of the loop apart only touch.
                var du = Math.Abs(LenAt(ua) - LenAt(ub));
                if (Math.Min(du, acc[m] - du) <= joinTol * 10) continue;
                cuts.Add(ua);
                cuts.Add(ub);
            }
        });
        var minD = d - Math.Max(d * 1e-6, Math.Max(tol, slack));
        var inWedge = WedgeTester(wedges, Math.Max(d * 1e-6, tol * 100));
        Func<double, double, bool>? tooNear = null;
        bool Valid(double u0, double u1)
        {
            tooNear ??= NearTester(srcPrims, minD);
            foreach (var f in new[] { 0.5, 0.25, 0.75 })
            {
                var q = Poly.PointAt(pts, true, u0 + (u1 - u0) * f);
                if (tooNear(q.X, q.Y) || (onSide != null && !onSide(q.X, q.Y)) || inWedge(q.X, q.Y)) return false;
            }
            return true;
        }
        if (cuts.Count == 0) return Valid(0, m) ? new List<List<double>> { pts } : new List<List<double>>();
        var us = cuts.Select(u => ((u % m) + m) % m).OrderBy(u => u).ToList();
        var cut = new List<double>();
        foreach (var u in us)
            if (cut.Count == 0 || u - cut[^1] > 1e-9 * m)
                cut.Add(u);
        if (cut.Count > 1 && cut[0] + m - cut[^1] <= 1e-9 * m) cut.RemoveAt(cut.Count - 1);
        var pieces = new List<List<double>>();
        for (var k = 0; k < cut.Count; k++)
        {
            var u0 = cut[k];
            var u1 = k + 1 < cut.Count ? cut[k + 1] : cut[0] + m;
            if (!Valid(u0, u1)) continue;
            var p = Poly.SubPolyline(pts, true, u0, u1);
            if (p.Count >= 6) pieces.Add(p);
        }
        // Stitch pieces end to start. Overlapping pieces (collinear offsets) are
        // kept once when they run the same way and cancel when they run opposite.
        bool Near(double ax, double ay, double bx, double by) =>
            Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by)) <= joinTol;
        var used = new bool[pieces.Count];
        var mids = pieces.Select(p => Poly.PointAt(p, false, Poly.SegmentCount(p, false) / 2.0)).ToList();
        var ends = pieces.Select(p => new[] { p[0], p[1], p[^3], p[^2] }).ToList();
        for (var i = 0; i < pieces.Count; i++)
        {
            double ax = ends[i][0], ay = ends[i][1], bx = ends[i][2], by = ends[i][3];
            for (var j = i + 1; j < pieces.Count && !used[i]; j++)
            {
                if (used[j] || !Near(mids[i].X, mids[i].Y, mids[j].X, mids[j].Y)) continue;
                double cx = ends[j][0], cy = ends[j][1], dx = ends[j][2], dy = ends[j][3];
                if (Near(ax, ay, cx, cy) && Near(bx, by, dx, dy)) used[j] = true;
                else if (Near(ax, ay, dx, dy) && Near(bx, by, cx, cy)) used[i] = used[j] = true;
            }
        }
        var loops = new List<List<double>>();
        for (var i = 0; i < pieces.Count; i++)
        {
            if (used[i]) continue;
            used[i] = true;
            List<List<double>>? chain = new() { pieces[i] };
            for (; ; )
            {
                var last = chain[^1];
                var ex = last[^3];
                var ey = last[^2];
                // Closed when back at the start of a piece of the chain; pieces
                // before that one led into the loop from a stray end and are dropped.
                var k = chain.FindIndex(p => Near(ex, ey, p[0], p[1]));
                if (k >= 0)
                {
                    chain = chain.Skip(k).ToList();
                    break;
                }
                var best = -1;
                var bd = joinTol;
                for (var j = 0; j < pieces.Count; j++)
                {
                    if (used[j]) continue;
                    var dj = Math.Sqrt((pieces[j][0] - ex) * (pieces[j][0] - ex) + (pieces[j][1] - ey) * (pieces[j][1] - ey));
                    if (dj <= bd)
                    {
                        bd = dj;
                        best = j;
                    }
                }
                if (best < 0)
                {
                    // A stray piece (misjudged at a near-tangency): drop it.
                    chain = null;
                    break;
                }
                used[best] = true;
                chain.Add(pieces[best]);
            }
            if (chain == null) continue;
            var loop = new List<double>();
            foreach (var p in chain)
                for (var j = 0; j < p.Count - 3; j++)
                    loop.Add(p[j]);
            var area = Math.Abs(Measure.SignedAreaPolyline(loop, true));
            if (area > joinTol * size) loops.Add(DropCollinear(loop, tol));
        }
        return loops;
    }

    /// <summary>
    /// Remove the invalid parts of an open offset that crosses itself
    /// (neighbours are already trimmed against each other, but a hairpin or
    /// notch narrower than the distance folds parts that are further apart
    /// over one another): split it at its self-intersections, drop the pieces
    /// that come closer than d to the source primitives and join the rest
    /// where they meet. Returns null when there is nothing to remove (no
    /// crossing, every piece valid, or none: the offset is then left as it is).
    /// </summary>
    private static List<List<double>>? ClipOpenOffset(List<double> pts, IReadOnlyList<Prim> srcPrims, double d)
    {
        var m = Poly.SegmentCount(pts, false);
        if (m < 3) return null;
        var prims = Prims.ToPrims(new PolylineEntity { Pts = pts, Closed = false });
        var scale = 0.0;
        var size = 0.0;
        foreach (var p in prims)
        {
            scale = Math.Max(scale, Intersect.PrimScale(p));
            size = Math.Max(size, Intersect.PrimSize(p));
        }
        var tol = Vec.TolFor(scale, d);
        var joinTol = Math.Max(tol * 10, 1e-9 * size);
        var cuts = new List<double>();
        OverlappingPairs(prims, (a, b) =>
        {
            foreach (var h in Intersect.IntersectPrims(a, b))
            {
                var ua = HitParam(a, h.Ta);
                var ub = HitParam(b, h.Tb);
                // Consecutive segments share a vertex: the same parameter on both.
                if (Math.Abs(ua - ub) <= 1e-6) continue;
                var serr = Math.Max(a.Seg ?? 0, b.Seg ?? 0) * 3;
                if (Math.Abs((a.Seg ?? 0) - (b.Seg ?? 0)) == 1
                    && Math.Sqrt((h.X - pts[serr]) * (h.X - pts[serr]) + (h.Y - pts[serr + 1]) * (h.Y - pts[serr + 1])) <= joinTol) continue;
                cuts.Add(ua);
                cuts.Add(ub);
            }
        });
        if (cuts.Count == 0) return null;
        var us = cuts.OrderBy(u => u).ToList();
        var cut = new List<double> { 0 };
        foreach (var u in us)
            if (u - cut[^1] > 1e-9 * m && m - u > 1e-9 * m)
                cut.Add(u);
        cut.Add(m);
        var tooNear = NearTester(srcPrims, d - Math.Max(d * 1e-6, tol));
        var kept = new List<List<double>>();
        var dropped = false;
        for (var k = 0; k + 1 < cut.Count; k++)
        {
            var u0 = cut[k];
            var u1 = cut[k + 1];
            var ok = true;
            foreach (var f in new[] { 0.5, 0.25, 0.75 })
            {
                var q = Poly.PointAt(pts, false, u0 + (u1 - u0) * f);
                if (tooNear(q.X, q.Y)) ok = false;
            }
            var p = ok ? Poly.SubPolyline(pts, false, u0, u1) : null;
            if (p != null && p.Count >= 6) kept.Add(p);
            else dropped = true;
        }
        if (!dropped || kept.Count == 0) return null;
        // Pieces lying on one another (collinear offsets of both sides of a
        // notch) are kept once when they run the same way and cancel when they
        // run opposite.
        bool Near(double ax, double ay, double bx, double by) =>
            Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by)) <= joinTol;
        var used = new bool[kept.Count];
        var mids = kept.Select(p => Poly.PointAt(p, false, Poly.SegmentCount(p, false) / 2.0)).ToList();
        var ends = kept.Select(p => new[] { p[0], p[1], p[^3], p[^2] }).ToList();
        for (var i = 0; i < kept.Count; i++)
        {
            double ax = ends[i][0], ay = ends[i][1], bx = ends[i][2], by = ends[i][3];
            for (var j = i + 1; j < kept.Count && !used[i]; j++)
            {
                if (used[j] || !Near(mids[i].X, mids[i].Y, mids[j].X, mids[j].Y)) continue;
                double cx = ends[j][0], cy = ends[j][1], dx = ends[j][2], dy = ends[j][3];
                if (Near(ax, ay, cx, cy) && Near(bx, by, dx, dy)) used[j] = true;
                else if (Near(ax, ay, dx, dy) && Near(bx, by, cx, cy)) used[i] = used[j] = true;
            }
        }
        // Pieces that meet end to start (at a crossing) go on as one polyline.
        var output = new List<List<double>>();
        for (var i = 0; i < kept.Count; i++)
        {
            if (used[i]) continue;
            var p = kept[i];
            if (output.Count > 0)
            {
                var last = output[^1];
                if (Near(last[^3], last[^2], p[0], p[1]))
                {
                    last.RemoveRange(last.Count - 3, 3);
                    last.AddRange(p);
                    continue;
                }
            }
            output.Add(new List<double>(p));
        }
        if (output.Count == 0) return null;
        // The cuts left vertices in the middle of straight runs: take them out.
        return output.Select(q =>
        {
            var r = new List<double> { q[0], q[1], q[2] };
            for (var i = 3; i + 3 < q.Count; i += 3)
            {
                var k = r.Count - 3;
                var ex = q[i + 3] - r[k];
                var ey = q[i + 4] - r[k + 1];
                var el = Math.Sqrt(ex * ex + ey * ey);
                var straight = r[k + 2] == 0 && q[i + 2] == 0;
                var between = (q[i] - r[k]) * ex + (q[i + 1] - r[k + 1]) * ey > 0 && (q[i + 3] - q[i]) * ex + (q[i + 4] - q[i + 1]) * ey > 0;
                if (straight && between && el > 0 && Math.Abs((q[i] - r[k]) * ey - (q[i + 1] - r[k + 1]) * ex) / el <= tol) continue;
                r.Add(q[i]);
                r.Add(q[i + 1]);
                r.Add(q[i + 2]);
            }
            r.Add(q[^3]);
            r.Add(q[^2]);
            r.Add(q[^1]);
            return r;
        }).ToList();
    }

    /// <summary>Move the polyline(s) of an offset computed near the origin back by (ox, oy).</summary>
    private static List<Entity>? MoveBack(List<Entity>? res, double ox, double oy)
    {
        if (res == null) return null;
        foreach (var e in res)
        {
            if (e is not PolylineEntity p) continue;
            for (var i = 0; i + 1 < p.Pts.Count; i += 3)
            {
                p.Pts[i] += ox;
                p.Pts[i + 1] += oy;
            }
        }
        return res;
    }

    /// <summary>
    /// Offset an entity by dist toward the side of (sideX, sideY). Supports
    /// line, xline, ray, circle, arc, polyline (open / closed, with bulges),
    /// ellipse and spline (approximated by a polyline). Returns the new
    /// entities (no ids) or null.
    /// </summary>
    public static List<Entity>? OffsetEntity(Entity ent, double dist, double sideX, double sideY, OffsetOptions? opts = null)
    {
        var d = Math.Abs(dist);
        if (!(d > 0)) return null;
        switch (ent)
        {
            case LineEntity l:
            {
                var dx = l.X2 - l.X1;
                var dy = l.Y2 - l.Y1;
                var len = Math.Sqrt(dx * dx + dy * dy);
                if (!(len > 0)) return null;
                var side = SideOf(l.X1, l.Y1, dx, dy, sideX, sideY);
                if (side == 0) return null;
                var ox = -dy / len * d * side;
                var oy = dx / len * d * side;
                return new List<Entity>
                {
                    EntityOps.Derive(l, new LineEntity { X1 = l.X1 + ox, Y1 = l.Y1 + oy, X2 = l.X2 + ox, Y2 = l.Y2 + oy }),
                };
            }
            case XLineEntity xl:
            {
                var len = Math.Sqrt(xl.Dx * xl.Dx + xl.Dy * xl.Dy);
                if (!(len > 0)) return null;
                var side = SideOf(xl.X, xl.Y, xl.Dx, xl.Dy, sideX, sideY);
                if (side == 0) return null;
                return new List<Entity>
                {
                    EntityOps.Derive(xl, new XLineEntity
                    {
                        X = xl.X + -xl.Dy / len * d * side,
                        Y = xl.Y + xl.Dx / len * d * side,
                        Dx = xl.Dx,
                        Dy = xl.Dy,
                    }),
                };
            }
            case RayEntity r:
            {
                var len = Math.Sqrt(r.Dx * r.Dx + r.Dy * r.Dy);
                if (!(len > 0)) return null;
                var side = SideOf(r.X, r.Y, r.Dx, r.Dy, sideX, sideY);
                if (side == 0) return null;
                return new List<Entity>
                {
                    EntityOps.Derive(r, new RayEntity
                    {
                        X = r.X + -r.Dy / len * d * side,
                        Y = r.Y + r.Dx / len * d * side,
                        Dx = r.Dx,
                        Dy = r.Dy,
                    }),
                };
            }
            case CircleEntity c:
            {
                var ds = Math.Sqrt((sideX - c.Cx) * (sideX - c.Cx) + (sideY - c.Cy) * (sideY - c.Cy));
                var rr = ds < c.R ? c.R - d : c.R + d;
                if (!(rr > Vec.TolFor(c.R))) return null;
                return new List<Entity> { EntityOps.Derive(c, new CircleEntity { Cx = c.Cx, Cy = c.Cy, R = rr }) };
            }
            case ArcEntity a:
            {
                var ds = Math.Sqrt((sideX - a.Cx) * (sideX - a.Cx) + (sideY - a.Cy) * (sideY - a.Cy));
                var rr = ds < a.R ? a.R - d : a.R + d;
                if (!(rr > Vec.TolFor(a.R))) return null;
                return new List<Entity>
                {
                    EntityOps.Derive(a, new ArcEntity { Cx = a.Cx, Cy = a.Cy, R = rr, Start = a.Start, End = a.End }),
                };
            }
            case PolylineEntity pl:
            {
                if (pl.Pts.Count < 2) return null;
                // Work near the origin: the tolerances below scale with the
                // coordinates, so far away they would swallow a small offset distance.
                var rox = pl.Pts[0];
                var roy = pl.Pts[1];
                if (rox != 0 || roy != 0)
                {
                    var local = (PolylineEntity)pl.Clone();
                    for (var i = 0; i + 1 < local.Pts.Count; i += 3)
                    {
                        local.Pts[i] -= rox;
                        local.Pts[i + 1] -= roy;
                    }
                    return MoveBack(OffsetEntity(local, dist, sideX - rox, sideY - roy, opts), rox, roy);
                }
                var closed = pl.Closed;
                int side;
                Func<double, double, bool>? onSide = null;
                var area = closed ? Measure.SignedAreaPolyline(pl.Pts, true) : 0;
                if (closed && Math.Abs(area) > 0)
                {
                    var size = Math.Sqrt(Math.Abs(area));
                    var ring = Tessellate.BulgePolyPoints(pl.Pts, true, size * 1e-4);
                    var inside = Measure.PointInPolygon(sideX, sideY, ring);
                    side = (inside ? 1 : -1) * (area > 0 ? 1 : -1);
                    // Valid offset points lie on the picked side, at least d from the edges.
                    List<double>? fine = null;
                    onSide = (x, y) =>
                    {
                        fine ??= Tessellate.BulgePolyPoints(pl.Pts, true, Math.Min(size * 1e-4, d * 0.05));
                        return Measure.PointInPolygon(x, y, fine) == inside;
                    };
                }
                else side = PickSide(Prims.ToPrims(pl), sideX, sideY);
                if (side == 0) return null;
                if (!closed)
                {
                    var r2 = OffsetPolylinePts(pl.Pts, false, d * side);
                    if (r2 == null) return null;
                    var parts = ClipOpenOffset(r2.Value.Pts, Prims.ToPrims(pl), d);
                    if (parts == null) return new List<Entity> { EntityOps.PolylineFrom(pl, r2.Value.Pts, false) };
                    return parts.Select(p => (Entity)EntityOps.PolylineFrom(pl, p, false)).ToList();
                }
                var scale = 0.0;
                for (var i = 0; i + 1 < pl.Pts.Count; i += 3)
                    scale = Math.Max(scale, Math.Max(Math.Abs(pl.Pts[i]), Math.Abs(pl.Pts[i + 1])));
                var raw = RawOffsetLoop(pl.Pts, d * side, Vec.TolFor(scale, d));
                if (raw == null) return null;
                var loops = ClipClosedOffset(raw.Value.Pts, Prims.ToPrims(pl), d, onSide, raw.Value.Wedges);
                if (loops.Count == 0) return null;
                return loops.Select(p => (Entity)EntityOps.PolylineFrom(pl, p, true)).ToList();
            }
            case EllipseEntity:
            case SplineEntity:
                return OffsetCurve(ent, d, sideX, sideY, opts?.RelTol ?? 2e-5);
            default:
                return null;
        }
    }

    /// <summary>Offset of an ellipse or spline approximated as a polyline.</summary>
    private static List<Entity>? OffsetCurve(Entity ent, double d, double sideX, double sideY, double relTol)
    {
        if (ent is SplineEntity sp && !(sp.Ctrl.Count >= 4)) return null;
        // Work near the origin, as for polylines.
        var ell = ent is EllipseEntity;
        var ox = ell ? ((EllipseEntity)ent).Cx : ((SplineEntity)ent).Ctrl[0];
        var oy = ell ? ((EllipseEntity)ent).Cy : ((SplineEntity)ent).Ctrl[1];
        if (ox != 0 || oy != 0)
        {
            Entity local;
            if (ent is EllipseEntity e2)
            {
                var l2 = (EllipseEntity)e2.Clone();
                l2.Cx = 0;
                l2.Cy = 0;
                local = l2;
            }
            else
            {
                var s2 = (SplineEntity)ent.Clone();
                for (var i = 0; i < s2.Ctrl.Count; i++) s2.Ctrl[i] -= (i & 1) != 0 ? oy : ox;
                local = s2;
            }
            return MoveBack(OffsetCurve(local, d, sideX - ox, sideY - oy, relTol), ox, oy);
        }
        var prim = ent is EllipseEntity el ? Prims.EllipsePrim(el, relTol) : Prims.SplinePrim((SplineEntity)ent, relTol);
        var side = PickSide(new List<Prim> { prim }, sideX, sideY);
        if (side == 0) return null;
        var s = d * side;
        var p = prim.Pts;
        var us = prim.Us;
        var output = new List<double>();
        var n = us.Count;
        for (var i = 0; i < n; i++)
        {
            var c = Intersect.CurveAt(ent, us[i]);
            var tx = c.D.X;
            var ty = c.D.Y;
            var l = Math.Sqrt(tx * tx + ty * ty);
            if (!(l > 0))
            {
                // Zero derivative (cusp or stacked control points): use the chord direction.
                var a = i < n - 1 ? i : i - 1;
                tx = p[2 * a + 2] - p[2 * a];
                ty = p[2 * a + 3] - p[2 * a + 1];
                l = Math.Sqrt(tx * tx + ty * ty);
                if (l == 0) l = 1;
            }
            output.Add(c.P.X - ty / l * s);
            output.Add(c.P.Y + tx / l * s);
            output.Add(0);
        }
        var closed = ent is EllipseEntity e3 ? Ellipse.IsFull(e3) : ((SplineEntity)ent).Closed;
        if (closed && output.Count >= 6)
        {
            var k = output.Count;
            if (Math.Sqrt((output[k - 3] - output[0]) * (output[k - 3] - output[0]) + (output[k - 2] - output[1]) * (output[k - 2] - output[1]))
                <= Vec.TolFor(output[0], output[1]) * 1e3) output.RemoveRange(k - 3, 3);
        }
        if (!closed || output.Count < 9) return new List<Entity> { EntityOps.PolylineFrom(ent, output, closed) };
        // Where the distance exceeds the curve's radius the offset loops back on
        // itself: keep only the parts at the full distance, on the picked side.
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity, x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
        for (var i = 0; i + 1 < p.Count; i += 2)
        {
            x0 = Math.Min(x0, p[i]);
            y0 = Math.Min(y0, p[i + 1]);
            x1 = Math.Max(x1, p[i]);
            y1 = Math.Max(y1, p[i + 1]);
        }
        var src = new List<Prim>();
        for (var i = 0; i + 3 < p.Count; i += 2)
            src.Add(new SegPrim { X1 = p[i], Y1 = p[i + 1], X2 = p[i + 2], Y2 = p[i + 3] });
        var inside = Measure.PointInPolygon(sideX, sideY, p);
        bool OnSide(double x, double y) => Measure.PointInPolygon(x, y, p) == inside;
        // The source is a chord approximation within relTol of its size.
        var slack = 4 * relTol * Math.Max(x1 - x0, y1 - y0);
        var loops = ClipClosedOffset(output, src, d, OnSide, new List<Wedge>(), slack);
        if (loops.Count == 0) return null;
        return loops.Select(pts => (Entity)EntityOps.PolylineFrom(ent, pts, true)).ToList();
    }
}
