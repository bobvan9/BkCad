// Ported from reference/everything/src/cad/src/core/hatch/boundary.js (AGPL-3.0-only).
//
// Boundary detection for "pick an internal point" hatching.
//
// The candidate curves (already tessellated) are turned into a planar graph:
// segments are split at every intersection, nearly coincident vertices are
// merged, dangling edges and bridges are removed, and faces are traced with
// half-edges. The smallest bounded face containing the pick point is the
// outer boundary; closed components lying directly inside it are islands.

namespace BkCad.Core;

/// <summary>One tessellated curve in world coordinates (flat x, y pairs).</summary>
public sealed class BoundaryCurve
{
    public List<double> Pts = new();
    public bool Closed;
}

public sealed class BoundaryOpts
{
    /// <summary>Vertex merge tolerance (0: 1e-9 of the extent).</summary>
    public double Tol;
    /// <summary>Loose ends closer than this to another curve are bridged (0: no gap closing).</summary>
    public double GapTol;
}

/// <summary>Flat xy rings: outer counter-clockwise, islands clockwise.</summary>
public sealed class BoundaryResult
{
    public List<double> Outer = new();
    public List<List<double>> Islands = new();
}

public static class HatchBoundary
{
    /// <summary>
    /// Find the smallest closed region around (px, py). Returns null when the
    /// point is not enclosed.
    /// </summary>
    public static BoundaryResult? FindBoundary(double px, double py, IReadOnlyList<BoundaryCurve>? curves, BoundaryOpts? opts = null)
    {
        opts ??= new BoundaryOpts();
        // Work relative to the pick point: the merge tolerance follows the size of
        // the coordinates, and far from the origin it would swallow small shapes
        // and close small gaps.
        if ((px != 0 || py != 0) && double.IsFinite(px) && double.IsFinite(py))
        {
            var near = new List<BoundaryCurve>();
            foreach (var c in curves ?? [])
                near.Add(new BoundaryCurve { Pts = Move(c.Pts, -px, -py), Closed = c.Closed });
            var r = FindBoundary(0, 0, near, opts);
            if (r == null) return null;
            return new BoundaryResult
            {
                Outer = Move(r.Outer, px, py),
                Islands = r.Islands.Select(i => Move(i, px, py)).ToList(),
            };
        }
        var segs = new List<double>();
        var x0 = double.PositiveInfinity;
        var y0 = double.PositiveInfinity;
        var x1 = double.NegativeInfinity;
        var y1 = double.NegativeInfinity;
        foreach (var c in curves ?? [])
        {
            if (c?.Pts is not { } p) continue;
            var n = p.Count >> 1;
            void AddSeg(int i, int j)
            {
                var ax = p[i * 2];
                var ay = p[i * 2 + 1];
                var bx = p[j * 2];
                var by = p[j * 2 + 1];
                if (!double.IsFinite(ax + ay + bx + by) || (ax == bx && ay == by)) return;
                segs.Add(ax);
                segs.Add(ay);
                segs.Add(bx);
                segs.Add(by);
                x0 = Math.Min(x0, Math.Min(ax, bx));
                y0 = Math.Min(y0, Math.Min(ay, by));
                x1 = Math.Max(x1, Math.Max(ax, bx));
                y1 = Math.Max(y1, Math.Max(ay, by));
            }
            for (var i = 0; i + 1 < n; i++) AddSeg(i, i + 1);
            if (c.Closed && n > 2) AddSeg(n - 1, 0);
        }
        if (segs.Count == 0) return null;
        if (px < x0 || px > x1 || py < y0 || py > y1) return null;
        var extent = Math.Max(Math.Max(x1 - x0, y1 - y0), Math.Max(Math.Max(Math.Abs(x0), Math.Abs(y0)), Math.Max(Math.Abs(x1), Math.Abs(y1))));
        var tol = opts.Tol > 0 ? opts.Tol : Math.Max(extent * 1e-9, 1e-12);
        var gapTol = opts.GapTol > 0 ? opts.GapTol : 0;

        var g = BuildGraph(segs, tol);
        if (gapTol > tol)
        {
            var bridges = GapBridges(g, gapTol);
            if (bridges.Count > 0) g = BuildGraph([.. segs, .. bridges], tol);
        }
        Prune(g);
        var faces = TraceFaces(g);
        var removed = false;
        for (var e = 0; e < g.Ne; e++)
        {
            if (g.Alive[e] && faces.FaceOf[e * 2] == faces.FaceOf[e * 2 + 1])
            {
                g.Alive[e] = false;
                removed = true;
            }
        }
        if (removed)
        {
            Prune(g);
            faces = TraceFaces(g);
        }

        // Smallest bounded face containing the point.
        var best = -1;
        for (var f = 0; f < faces.List.Count; f++)
        {
            var F = faces.List[f];
            if (F.Area <= 0) continue;
            if (best >= 0 && F.Area >= faces.List[best].Area) continue;
            var b = F.Box;
            if (px < b[0] || px > b[2] || py < b[1] || py > b[3]) continue;
            if (HatchFill.PointInRing(px, py, F.Ring) == 1) best = f;
        }
        if (best < 0) return null;
        var outerFace = faces.List[best];
        var outer = Simplify(outerFace.Ring, tol);

        // Islands: outer boundaries of other components inside the outer face.
        var comp = Components(g);
        var outerComp = comp[outerFace.V0];
        var compOuter = new Dictionary<int, Face>();
        foreach (var F in faces.List)
        {
            if (F.Area >= 0) continue;
            var c = comp[F.V0];
            if (!compOuter.TryGetValue(c, out var prev) || F.Area < prev.Area) compOuter[c] = F;
        }
        var ob = outerFace.Box;
        var cands = new List<Face>();
        foreach (var (c, F) in compOuter)
        {
            if (c == outerComp) continue;
            var b = F.Box;
            if (b[0] < ob[0] || b[1] < ob[1] || b[2] > ob[2] || b[3] > ob[3]) continue;
            if (HatchFill.PointInRing(F.Ring[0], F.Ring[1], outerFace.Ring) != 1) continue;
            if (HatchFill.PointInRing(px, py, F.Ring) == 1) continue;
            cands.Add(F);
        }
        // Keep direct children only.
        cands.Sort((a, b) => a.Area.CompareTo(b.Area));
        var islands = new List<List<double>>();
        for (var i = 0; i < cands.Count; i++)
        {
            var F = cands[i];
            var nested = false;
            for (var j = 0; j < i && !nested; j++)
            {
                var P = cands[j];
                var b = P.Box;
                if (F.Box[0] < b[0] || F.Box[1] < b[1] || F.Box[2] > b[2] || F.Box[3] > b[3]) continue;
                nested = HatchFill.PointInRing(F.Ring[0], F.Ring[1], P.Ring) == 1;
            }
            if (!nested) islands.Add(Simplify(F.Ring, tol));
        }
        return new BoundaryResult { Outer = outer, Islands = islands };
    }

    /// <summary>Hatch loops ([x, y, 0, ...], outer first) from a FindBoundary result.</summary>
    public static List<List<double>> ToHatchLoops(BoundaryResult? result)
    {
        var output = new List<List<double>>();
        if (result == null) return output;
        var rings = new List<List<double>> { result.Outer };
        rings.AddRange(result.Islands);
        foreach (var r in rings)
        {
            var loop = new List<double>(r.Count / 2 * 3);
            for (var i = 0; i + 1 < r.Count; i += 2)
            {
                loop.Add(r[i]);
                loop.Add(r[i + 1]);
                loop.Add(0);
            }
            output.Add(loop);
        }
        return output;
    }

    private static List<double> Move(IReadOnlyList<double> pts, double dx, double dy)
    {
        var output = new List<double>(pts.Count);
        for (var i = 0; i + 1 < pts.Count; i += 2)
        {
            output.Add(pts[i] + dx);
            output.Add(pts[i + 1] + dy);
        }
        return output;
    }

    private sealed class Graph
    {
        public List<double> Xs = new(), Ys = new();
        public List<int> Ea = new(), Eb = new();
        public bool[] Alive = [];
        public int Nv => Xs.Count;
        public int Ne => Ea.Count;
    }

    private readonly record struct Box(double MinX, double MinY, double MaxX, double MaxY)
    {
        public bool Overlaps(Box b) => !(MinX > b.MaxX || b.MinX > MaxX || MinY > b.MaxY || b.MinY > MaxY);
    }

    /// <summary>Split segments at mutual intersections, merge vertices within tol.</summary>
    private static Graph BuildGraph(List<double> segs, double tol)
    {
        var ns = segs.Count >> 2;
        var boxes = new Box[ns];
        for (var i = 0; i < ns; i++)
        {
            var ax = segs[i * 4];
            var ay = segs[i * 4 + 1];
            var bx = segs[i * 4 + 2];
            var by = segs[i * 4 + 3];
            boxes[i] = new Box(Math.Min(ax, bx) - tol, Math.Min(ay, by) - tol, Math.Max(ax, bx) + tol, Math.Max(ay, by) + tol);
        }
        var splits = new List<double>?[ns];
        void AddSplit(int i, double t, double x, double y)
        {
            (splits[i] ??= new List<double>()).Add(t);
            splits[i]!.Add(x);
            splits[i]!.Add(y);
        }
        // Parameter of (x, y) projected onto segment i.
        double Proj(int i, double x, double y)
        {
            var ax = segs[i * 4];
            var ay = segs[i * 4 + 1];
            var rx = segs[i * 4 + 2] - ax;
            var ry = segs[i * 4 + 3] - ay;
            return ((x - ax) * rx + (y - ay) * ry) / (rx * rx + ry * ry);
        }
        // Split i at a point of another segment when it lies inside i.
        void SplitAtPoint(int i, double x, double y, double eps)
        {
            var t = Proj(i, x, y);
            if (t > eps && t < 1 - eps) AddSplit(i, t, x, y);
        }

        for (var i = 0; i < ns; i++)
        {
            var ax = segs[i * 4];
            var ay = segs[i * 4 + 1];
            var rx = segs[i * 4 + 2] - ax;
            var ry = segs[i * 4 + 3] - ay;
            var rl = Math.Sqrt(rx * rx + ry * ry);
            var ei = tol / rl;
            for (var j = i + 1; j < ns; j++)
            {
                if (!boxes[i].Overlaps(boxes[j])) continue;
                var cx = segs[j * 4];
                var cy = segs[j * 4 + 1];
                var sx = segs[j * 4 + 2] - cx;
                var sy = segs[j * 4 + 3] - cy;
                var sl = Math.Sqrt(sx * sx + sy * sy);
                var ej = tol / sl;
                var den = rx * sy - ry * sx;
                var qx = cx - ax;
                var qy = cy - ay;
                if (Math.Abs(den) <= 1e-10 * rl * sl)
                {
                    // Parallel: only collinear overlaps matter.
                    if (Math.Abs(qx * ry - qy * rx) / rl > tol) continue;
                    SplitAtPoint(i, cx, cy, ei);
                    SplitAtPoint(i, cx + sx, cy + sy, ei);
                    SplitAtPoint(j, ax, ay, ej);
                    SplitAtPoint(j, ax + rx, ay + ry, ej);
                    continue;
                }
                var t = (qx * sy - qy * sx) / den;
                var u = (qx * ry - qy * rx) / den;
                if (t < -ei || t > 1 + ei || u < -ej || u > 1 + ej) continue;
                // Prefer an existing endpoint so T-junctions meet exactly.
                double x, y;
                if (Math.Abs(u) <= ej) (x, y) = (cx, cy);
                else if (Math.Abs(u - 1) <= ej) (x, y) = (cx + sx, cy + sy);
                else if (Math.Abs(t) <= ei) (x, y) = (ax, ay);
                else if (Math.Abs(t - 1) <= ei) (x, y) = (ax + rx, ay + ry);
                else (x, y) = (ax + t * rx, ay + t * ry);
                SplitAtPoint(i, x, y, ei);
                SplitAtPoint(j, x, y, ej);
            }
        }

        // Vertex merging on a hash grid: columns by cell x, each a map by cell y.
        var g = new Graph();
        var cell = tol * 2;
        var grid = new Dictionary<long, Dictionary<long, List<int>>>();
        int Vertex(double x, double y)
        {
            var gx = (long)Math.Floor(x / cell);
            var gy = (long)Math.Floor(y / cell);
            for (var a = gx - 1; a <= gx + 1; a++)
            {
                if (!grid.TryGetValue(a, out var col)) continue;
                for (var b = gy - 1; b <= gy + 1; b++)
                {
                    if (!col.TryGetValue(b, out var list)) continue;
                    foreach (var v in list)
                        if (Math.Abs(g.Xs[v] - x) <= tol && Math.Abs(g.Ys[v] - y) <= tol) return v;
                }
            }
            var nv = g.Xs.Count;
            g.Xs.Add(x);
            g.Ys.Add(y);
            if (!grid.TryGetValue(gx, out var c2)) grid[gx] = c2 = new Dictionary<long, List<int>>();
            if (c2.TryGetValue(gy, out var l2)) l2.Add(nv);
            else c2[gy] = [nv];
            return nv;
        }

        var seen = new HashSet<(int A, int B)>();
        void AddEdge(int a, int b)
        {
            if (a == b) return;
            var key = a < b ? (a, b) : (b, a);
            if (!seen.Add(key)) return;
            g.Ea.Add(a);
            g.Eb.Add(b);
        }
        for (var i = 0; i < ns; i++)
        {
            var prev = Vertex(segs[i * 4], segs[i * 4 + 1]);
            var sp = splits[i];
            if (sp != null)
            {
                var idx = new List<int>();
                for (var k = 0; k < sp.Count; k += 3) idx.Add(k);
                idx.Sort((p, q) => sp[p].CompareTo(sp[q]));
                foreach (var k in idx)
                {
                    var v = Vertex(sp[k + 1], sp[k + 2]);
                    AddEdge(prev, v);
                    prev = v;
                }
            }
            AddEdge(prev, Vertex(segs[i * 4 + 2], segs[i * 4 + 3]));
        }
        g.Alive = new bool[g.Ne];
        Array.Fill(g.Alive, true);
        return g;
    }

    /// <summary>Vertex degrees over alive edges.</summary>
    private static int[] Degrees(Graph g)
    {
        var deg = new int[g.Nv];
        for (var e = 0; e < g.Ne; e++)
        {
            if (!g.Alive[e]) continue;
            deg[g.Ea[e]]++;
            deg[g.Eb[e]]++;
        }
        return deg;
    }

    /// <summary>Remove dangling edges until every vertex has degree 0 or >= 2.</summary>
    private static void Prune(Graph g)
    {
        var deg = Degrees(g);
        var inc = Incidence(g);
        var stack = new Stack<int>();
        for (var v = 0; v < g.Nv; v++)
            if (deg[v] == 1) stack.Push(v);
        while (stack.Count > 0)
        {
            var v = stack.Pop();
            if (deg[v] != 1) continue;
            foreach (var e in inc[v])
            {
                if (!g.Alive[e]) continue;
                g.Alive[e] = false;
                var w = g.Ea[e] == v ? g.Eb[e] : g.Ea[e];
                deg[v]--;
                deg[w]--;
                if (deg[w] == 1) stack.Push(w);
                break;
            }
        }
    }

    /// <summary>Alive edge ids per vertex.</summary>
    private static List<int>[] Incidence(Graph g)
    {
        var inc = new List<int>[g.Nv];
        for (var i = 0; i < inc.Length; i++) inc[i] = new List<int>();
        for (var e = 0; e < g.Ne; e++)
        {
            if (!g.Alive[e]) continue;
            inc[g.Ea[e]].Add(e);
            inc[g.Eb[e]].Add(e);
        }
        return inc;
    }

    /// <summary>Bridge segments from loose ends to the nearest other loose end, or else the nearest point on a non-incident edge.</summary>
    private static List<double> GapBridges(Graph g, double gapTol)
    {
        var output = new List<double>();
        var deg = Degrees(g);
        var ends = new List<int>();
        for (var v = 0; v < g.Nv; v++)
            if (deg[v] == 1) ends.Add(v);
        if (ends.Count == 0) return output;
        var inc = Incidence(g);
        foreach (var v in ends)
        {
            var x = g.Xs[v];
            var y = g.Ys[v];
            var own = inc[v][0];
            var nb = g.Ea[own] == v ? g.Eb[own] : g.Ea[own];
            var bd = gapTol;
            double bx = 0, by = 0;
            var found = false;
            foreach (var w in ends)
            {
                if (w == v || w == nb) continue;
                var d = Math.Sqrt((g.Xs[w] - x) * (g.Xs[w] - x) + (g.Ys[w] - y) * (g.Ys[w] - y));
                if (d <= bd)
                {
                    bd = d;
                    bx = g.Xs[w];
                    by = g.Ys[w];
                    found = true;
                }
            }
            if (!found)
            {
                for (var e = 0; e < g.Ne; e++)
                {
                    if (!g.Alive[e] || g.Ea[e] == v || g.Eb[e] == v) continue;
                    var ax = g.Xs[g.Ea[e]];
                    var ay = g.Ys[g.Ea[e]];
                    var ex = g.Xs[g.Eb[e]] - ax;
                    var ey = g.Ys[g.Eb[e]] - ay;
                    var l2 = ex * ex + ey * ey;
                    var t = l2 > 0 ? ((x - ax) * ex + (y - ay) * ey) / l2 : 0;
                    t = t < 0 ? 0 : t > 1 ? 1 : t;
                    var qx = ax + t * ex;
                    var qy = ay + t * ey;
                    var d = Math.Sqrt((qx - x) * (qx - x) + (qy - y) * (qy - y));
                    if (d <= bd)
                    {
                        bd = d;
                        bx = qx;
                        by = qy;
                        found = true;
                    }
                }
            }
            if (found && bd > 0) output.AddRange([x, y, bx, by]);
        }
        return output;
    }

    private sealed class Face
    {
        public List<double> Ring = new();
        public double Area;
        public double[] Box = [0, 0, 0, 0];
        public int V0;
    }

    private sealed class FaceSet
    {
        public List<Face> List = new();
        public int[] FaceOf = [];
    }

    /// <summary>
    /// Trace faces with half-edges (2e: ea to eb, 2e + 1: eb to ea). At each
    /// vertex the walk takes the next edge clockwise from the one it arrived
    /// along, so bounded faces come out counter-clockwise (positive area) and
    /// the outside of each component clockwise (negative area).
    /// </summary>
    private static FaceSet TraceFaces(Graph g)
    {
        var outEdges = new List<int>[g.Nv];
        for (var i = 0; i < outEdges.Length; i++) outEdges[i] = new List<int>();
        for (var e = 0; e < g.Ne; e++)
        {
            if (!g.Alive[e]) continue;
            outEdges[g.Ea[e]].Add(e * 2);
            outEdges[g.Eb[e]].Add(e * 2 + 1);
        }
        int From(int h) => (h & 1) == 1 ? g.Eb[h >> 1] : g.Ea[h >> 1];
        int To(int h) => (h & 1) == 1 ? g.Ea[h >> 1] : g.Eb[h >> 1];
        var pos = new int[g.Ne * 2];
        for (var v = 0; v < g.Nv; v++)
        {
            var list = outEdges[v];
            if (list.Count < 2) continue;
            var ang = new Dictionary<int, double>();
            foreach (var h in list)
            {
                var w = To(h);
                ang[h] = Math.Atan2(g.Ys[w] - g.Ys[v], g.Xs[w] - g.Xs[v]);
            }
            list.Sort((a, b) => ang[a].CompareTo(ang[b]));
            for (var i = 0; i < list.Count; i++) pos[list[i]] = i;
        }
        var faceOf = new int[g.Ne * 2];
        Array.Fill(faceOf, -1);
        var faces = new FaceSet { FaceOf = faceOf };
        for (var e = 0; e < g.Ne; e++)
        {
            if (!g.Alive[e]) continue;
            foreach (var h0 in (int[])[e * 2, e * 2 + 1])
            {
                if (faceOf[h0] >= 0) continue;
                var id = faces.List.Count;
                var ring = new List<double>();
                var h = h0;
                var guard = g.Ne * 2 + 2;
                do
                {
                    faceOf[h] = id;
                    var v = From(h);
                    ring.Add(g.Xs[v]);
                    ring.Add(g.Ys[v]);
                    var w = To(h);
                    var around = outEdges[w];
                    var tw = h ^ 1;
                    h = around[(pos[tw] - 1 + around.Count) % around.Count];
                } while (h != h0 && --guard > 0);
                double bx0 = double.PositiveInfinity, by0 = double.PositiveInfinity;
                double bx1 = double.NegativeInfinity, by1 = double.NegativeInfinity;
                for (var i = 0; i + 1 < ring.Count; i += 2)
                {
                    if (ring[i] < bx0) bx0 = ring[i];
                    if (ring[i] > bx1) bx1 = ring[i];
                    if (ring[i + 1] < by0) by0 = ring[i + 1];
                    if (ring[i + 1] > by1) by1 = ring[i + 1];
                }
                faces.List.Add(new Face { Ring = ring, Area = HatchFill.RingArea(ring), Box = [bx0, by0, bx1, by1], V0 = From(h0) });
            }
        }
        return faces;
    }

    /// <summary>Connected component id per vertex over alive edges.</summary>
    private static int[] Components(Graph g)
    {
        var parent = new int[g.Nv];
        for (var i = 0; i < g.Nv; i++) parent[i] = i;
        int Find(int a)
        {
            while (parent[a] != a)
            {
                parent[a] = parent[parent[a]];
                a = parent[a];
            }
            return a;
        }
        for (var e = 0; e < g.Ne; e++)
        {
            if (!g.Alive[e]) continue;
            var a = Find(g.Ea[e]);
            var b = Find(g.Eb[e]);
            if (a != b) parent[a] = b;
        }
        var comp = new int[g.Nv];
        for (var i = 0; i < g.Nv; i++) comp[i] = Find(i);
        return comp;
    }

    /// <summary>Drop vertices that lie on the straight line through their neighbours.</summary>
    private static List<double> Simplify(IReadOnlyList<double> ring, double tol)
    {
        var n = ring.Count >> 1;
        if (n <= 3) return [.. ring];
        var output = new List<double>();
        for (var i = 0; i < n; i++)
        {
            var p = (i - 1 + n) % n;
            var q = (i + 1) % n;
            var ax = ring[p * 2];
            var ay = ring[p * 2 + 1];
            var x = ring[i * 2];
            var y = ring[i * 2 + 1];
            var bx = ring[q * 2];
            var by = ring[q * 2 + 1];
            var ex = bx - ax;
            var ey = by - ay;
            var len = Math.Sqrt(ex * ex + ey * ey);
            var dist = len > 0 ? Math.Abs((x - ax) * ey - (y - ay) * ex) / len : double.PositiveInfinity;
            var between = (x - ax) * ex + (y - ay) * ey > 0 && (bx - x) * ex + (by - y) * ey > 0;
            if (dist <= tol && between) continue;
            output.Add(x);
            output.Add(y);
        }
        return output.Count >= 6 ? output : [.. ring];
    }
}
