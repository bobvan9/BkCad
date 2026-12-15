// Ported from reference/everything/src/parametric/src/sketch/profiles.ts (AGPL-3.0-only).
// Turns sketch curves into closed profile regions for extrude/revolve.
//
// Non-construction curves form a planar graph whose vertices are curve end
// points (merged by position). Dangling edges are pruned, then a half-edge
// traversal finds every face boundary: counter-clockwise cycles bound regions,
// clockwise cycles are the outside of a connected component and become holes
// of the smallest region that contains them. Regions alternate between
// material and empty by nesting depth (even-odd), which matches what people
// expect from nested profiles. Explicit sample points can pick regions instead.

using System.Runtime.CompilerServices;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Sketch;

/// <summary>Oriented profile segment. `Src` is the sketch entity it came from.</summary>
public sealed class Seg2
{
    public string K = "line"; // line | arc | circle | bez
    public Vec2 A;
    public Vec2 B;
    public Vec2 C;
    public double R;
    public bool Ccw;
    public Vec2[] P = Array.Empty<Vec2>();
    public string? Src;

    public static Seg2 Line(Vec2 a, Vec2 b, string? src = null) => new() { K = "line", A = a, B = b, Src = src };
    public static Seg2 Arc(Vec2 c, double r, Vec2 a, Vec2 b, bool ccw, string? src = null) => new() { K = "arc", C = c, R = r, A = a, B = b, Ccw = ccw, Src = src };
    public static Seg2 Circle(Vec2 c, double r, bool ccw, string? src = null) => new() { K = "circle", C = c, R = r, Ccw = ccw, Src = src };
    public static Seg2 Bez(Vec2[] p, string? src = null) => new() { K = "bez", P = p, Src = src };

    public Seg2 Clone() => new()
    {
        K = K, A = A, B = B, C = C, R = R, Ccw = Ccw, P = (Vec2[])P.Clone(), Src = Src,
    };
}

public sealed class Loop
{
    public List<Seg2> Segs = new();
    /// <summary>Dense polygon used for containment tests and areas.</summary>
    public List<Vec2> Poly = new();
    public double Area;
}

public sealed class Region
{
    public Loop Outer = new();
    public List<Loop> Holes = new();
    /// <summary>A point strictly inside the region (not in a hole).</summary>
    public Vec2 Sample;
}

public sealed class ProfileResult
{
    public List<Region> Regions = new();
    /// <summary>Every bounded region, material or not (for contour picking).</summary>
    public List<Region> All = new();
    public List<Vec2> OpenEnds = new();
    /// <summary>Some closed contours cross each other (they are not trimmed where they meet).</summary>
    public bool Crossing;
}

public static class Profiles
{
    private sealed class HalfEdge
    {
        public int Curve;
        public int From;
        public int To;
        public bool Forward;
        /// <summary>Outgoing tangent angle at `From`.</summary>
        public double Angle;
        public int Twin;
        public int Next = -1;
        public bool Used;
    }

    /// <summary>An open curve, or the part of a line or arc between two points on it.</summary>
    private sealed class Piece
    {
        public SkEntity C = null!;
        public Vec2 A;
        public Vec2 B;
        public int Va;
        public int Vb;
        /// <summary>The whole curve, not split.</summary>
        public bool Whole;
        /// <summary>Pieces of one curve are consecutive and numbered from 0.</summary>
        public int Part;
        public int Parts;
    }

    private const double CHORD_TOL = 0.002;

    public static ProfileResult BuildProfiles(List<SkEntity> entities, List<Vec2>? picks = null)
    {
        var ix = new SketchIndex(entities);
        var curves = entities.Where(e => e.T != "point" && e.Construction != true).ToList();
        var bounds = BoundsOf(ix, curves);
        var tol = Math.Max(1e-7, bounds * 1e-9);

        // Closed curves (circles, closed splines) are complete loops by themselves.
        var closedLoops = new List<Loop>();
        var openCurves = new List<SkEntity>();
        foreach (var c in curves)
        {
            if (c.T == "circle")
            {
                var cc = (SkCircle)c;
                if (cc.R > tol) closedLoops.Add(MakeLoop(new List<Seg2> { Seg2.Circle(ix.Pt(cc.C), cc.R, true, cc.Id) }));
            }
            else if (c.T == "spline" && ((SkSpline)c).Pts.Count > 2 && Vec.Dist2(ix.Pt(((SkSpline)c).Pts[0]), ix.Pt(((SkSpline)c).Pts[^1])) < tol)
            {
                var loop = MakeLoop(CurveSegs(ix, c, true));
                if (Math.Abs(loop.Area) > tol * tol) closedLoops.Add(loop.Area > 0 ? loop : ReverseLoop(loop));
            }
            else openCurves.Add(c);
        }

        // Merge end points by position. Small sketches use a short linear scan;
        // larger ones only inspect the nearby cells of a spatial index.
        var verts = new List<Vec2>();
        var mergeTol = tol * 10;
        Dictionary<(double, double), List<int>>? cells = null;
        void IndexVertex(int i)
        {
            var p = verts[i];
            var key = (Math.Floor(p.X / mergeTol), Math.Floor(p.Y / mergeTol));
            if (cells!.TryGetValue(key, out var bucket)) bucket.Add(i);
            else cells[key] = new List<int> { i };
        }
        int VertexOf(Vec2 p)
        {
            var x = verts.Count < 64 ? double.NaN : Math.Floor(p.X / mergeTol);
            var y = verts.Count < 64 ? double.NaN : Math.Floor(p.Y / mergeTol);
            // Extremely large coordinates cannot reliably address neighbouring cells.
            if (verts.Count < 64 || !Js.IsSafeInteger(x - 1) || !Js.IsSafeInteger(x + 1) || !Js.IsSafeInteger(y - 1) || !Js.IsSafeInteger(y + 1))
            {
                for (var i = 0; i < verts.Count; i++) if (Vec.Dist2(verts[i], p) <= mergeTol) return i;
            }
            else
            {
                if (cells is null)
                {
                    cells = new();
                    for (var i = 0; i < verts.Count; i++) IndexVertex(i);
                }
                var first = int.MaxValue;
                for (var dx = -1; dx <= 1; dx++)
                {
                    for (var dy = -1; dy <= 1; dy++)
                    {
                        if (!cells.TryGetValue((x + dx, y + dy), out var bucket)) continue;
                        foreach (var i in bucket)
                        {
                            // Keep the same first-match rule when a point is close to two
                            // distinct vertices; cell traversal order must not change topology.
                            if (i < first && Vec.Dist2(verts[i], p) <= mergeTol) first = i;
                        }
                    }
                }
                if (first != int.MaxValue) return first;
            }
            verts.Add(p);
            if (cells is not null) IndexVertex(verts.Count - 1);
            return verts.Count - 1;
        }
        var curveEnds = openCurves.Select(c => EndPoints(ix, c)).ToList();
        var curveVerts = curveEnds.Select(e => (A: VertexOf(e.A), B: VertexOf(e.B))).ToList();

        // A curve end lying on another line or arc (a T junction, as Extend and
        // snapping onto a curve make) splits that curve there: otherwise the
        // contour it closes was pruned as open.
        var pieces = SplitAtJunctions(ix, openCurves, curveEnds, curveVerts, verts, mergeTol);
        var ends = pieces.Select(p => (p.Va, p.Vb)).ToList();

        // Peel dangling edges from their end vertices. Each edge is visited a
        // bounded number of times, even when a long chain is ordered centre-out.
        // A curve drawn twice (two rectangles sharing a side) counts once: the
        // copies made faces of no area between them and broke the loops.
        var duplicate = DuplicatePieces(ix, pieces, mergeTol);
        var alive = pieces.Select((p, i) => !duplicate[i] && (p.Va != p.Vb || p.C.T == "spline")).ToArray();
        var degree = new int[verts.Count];
        for (var i = 0; i < pieces.Count; i++)
        {
            if (alive[i])
            {
                degree[ends[i].Va]++;
                degree[ends[i].Vb]++;
            }
        }
        var pending = new List<int>();
        for (var i = 0; i < degree.Length; i++) if (degree[i] == 1) pending.Add(i);
        // Closed profiles need no adjacency lists or pruning work.
        if (pending.Count > 0)
        {
            var incident = verts.Select(_ => new List<int>()).ToArray();
            for (var i = 0; i < pieces.Count; i++)
            {
                if (alive[i])
                {
                    incident[ends[i].Va].Add(i);
                    incident[ends[i].Vb].Add(i);
                }
            }
            for (var at = 0; at < pending.Count; at++)
            {
                foreach (var i in incident[pending[at]])
                {
                    if (!alive[i]) continue;
                    var (a, b) = ends[i];
                    alive[i] = false;
                    if (--degree[a] == 1) pending.Add(a);
                    if (--degree[b] == 1) pending.Add(b);
                }
            }
        }
        var openEnds = new List<Vec2>();
        var reported = new bool[verts.Count];
        for (var i = 0; i < pieces.Count; i++)
        {
            if (alive[i] || duplicate[i]) continue;
            // Different vertex ids are already farther apart than the merge tolerance.
            foreach (var v in new[] { ends[i].Va, ends[i].Vb })
            {
                if (degree[v] <= 0 && !reported[v])
                {
                    reported[v] = true;
                    openEnds.Add(verts[v]);
                }
            }
        }

        // Half-edges. A curve split where nothing else is left meeting it (the
        // curve ending there was open) is whole again.
        var edges = RejoinPieces(pieces, alive, degree);
        var hes = new List<HalfEdge>();
        for (var i = 0; i < edges.Count; i++)
        {
            var p = edges[i];
            var tangents = PieceTangents(ix, p);
            var h0 = hes.Count;
            HalfEdge Half(int from, int to, bool forward, Vec2 t, int twin)
                => new() { Curve = i, From = from, To = to, Forward = forward, Angle = Vec.Angle2(t), Twin = twin, Next = -1, Used = false };
            hes.Add(Half(p.Va, p.Vb, true, tangents.Ta, h0 + 1));
            hes.Add(Half(p.Vb, p.Va, false, tangents.Tb, h0));
        }
        var outgoing = verts.Select(_ => new List<int>()).ToArray();
        for (var i = 0; i < hes.Count; i++) outgoing[hes[i].From].Add(i);
        foreach (var list in outgoing) list.Sort((p, q) => hes[p].Angle.CompareTo(hes[q].Angle));
        for (var i = 0; i < hes.Count; i++)
        {
            var h = hes[i];
            var list = outgoing[h.To];
            var k = list.IndexOf(h.Twin);
            // Next edge clockwise from the twin keeps the face on the left.
            h.Next = list[(k - 1 + list.Count) % list.Count];
        }

        var ccw = new List<Loop>(closedLoops);
        var cw = closedLoops.Select(ReverseLoop).ToList();
        for (var i = 0; i < hes.Count; i++)
        {
            if (hes[i].Used) continue;
            var segs = new List<Seg2>();
            var j = i;
            var guard = 0;
            while (!hes[j].Used && guard++ < hes.Count + 2)
            {
                hes[j].Used = true;
                var h = hes[j];
                segs.AddRange(PieceSegs(ix, edges[h.Curve], h.Forward));
                j = h.Next;
            }
            if (j != i || segs.Count == 0) continue;
            var loop = MakeLoop(segs);
            if (Math.Abs(loop.Area) < tol * tol) continue;
            (loop.Area > 0 ? ccw : cw).Add(loop);
        }

        // Contours drawn across each other without being trimmed (two overlapping
        // circles, a circle over a rectangle's edge) are not split where they cross.
        // Such a contour is never a hole of, nor nested in, one it crosses: each
        // stays a region of its own (they combine when used), whichever of its
        // points happens to be tested, and no hole ever crosses its outer boundary.
        bool Crosses(Loop a, Loop b) => LoopsCross(a, b, tol);

        // Assign component outer boundaries (cw) as holes of the smallest ccw loop
        // that contains them, excluding the loop that is the same boundary.
        var regionHoles = ccw.Select(_ => new List<Loop>()).ToList();
        foreach (var h in cw)
        {
            var best = -1;
            var bestArea = double.PositiveInfinity;
            var hArea = Math.Abs(h.Area);
            for (var k = 0; k < ccw.Count; k++)
            {
                var o = ccw[k];
                if (o.Area <= hArea * (1 + 1e-9)) continue;
                if (SameBoundary(o, h)) continue;
                // Test a point of h off o's boundary: a hole touching its outline at
                // h's first point would otherwise be found outside it.
                if (o.Area < bestArea && PointInPoly(PointOff(h, o, tol), o.Poly) && !Crosses(o, h)) { best = k; bestArea = o.Area; }
            }
            if (best >= 0) regionHoles[best].Add(h);
        }

        var all = ccw.Select((outer, k) => new Region { Outer = outer, Holes = regionHoles[k], Sample = InteriorPoint(outer, regionHoles[k]) }).ToList();
        List<Region> regions;
        if (picks is { Count: > 0 })
        {
            regions = new();
            foreach (var p in picks)
            {
                Region? best = null;
                foreach (var r in all)
                {
                    if (!InRegion(p, r)) continue;
                    if (best is null || r.Outer.Area < best.Outer.Area) best = r;
                }
                if (best is not null && !regions.Contains(best)) regions.Add(best);
            }
        }
        else
        {
            regions = all.Where(r =>
            {
                var depth = 0;
                foreach (var g in all)
                    if (g != r && g.Outer.Area > r.Outer.Area && PointInPoly(r.Sample, g.Outer.Poly) && !Crosses(g.Outer, r.Outer)) depth++;
                return depth % 2 == 0;
            }).ToList();
        }
        var crossing = false;
        // Boxes first: most pairs of a big sketch (a plate's many holes) are far apart.
        var boxes = ccw.Select(l => LoopInfo(l).Box).ToList();
        for (var i = 0; i < ccw.Count && !crossing; i++)
        {
            var p = boxes[i];
            for (var j = i + 1; j < ccw.Count && !crossing; j++)
            {
                var q = boxes[j];
                if (p[0] - q[2] > tol || q[0] - p[2] > tol || p[1] - q[3] > tol || q[1] - p[3] > tol) continue;
                crossing = Crosses(ccw[i], ccw[j]);
            }
        }
        return new ProfileResult { Regions = regions, All = all, OpenEnds = openEnds, Crossing = crossing };
    }

    public static bool InRegion(Vec2 p, Region r)
    {
        return PointInPoly(p, r.Outer.Poly) && !r.Holes.Any(h => PointInPoly(p, h.Poly));
    }

    private static double BoundsOf(SketchIndex ix, List<SkEntity> curves)
    {
        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;
        void Add(Vec2 p)
        {
            minX = Math.Min(minX, p.X);
            minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X);
            maxY = Math.Max(maxY, p.Y);
        }
        foreach (var c in curves)
        {
            if (c.T == "circle" || c.T == "arc")
            {
                var center = ix.Pt(c is SkCircle cc ? cc.C : ((SkArc)c).C);
                var r = c is SkCircle c2 ? c2.R : SketchGeom.ArcAngles(ix, (SkArc)c).R;
                Add(new Vec2(center.X - r, center.Y - r));
                Add(new Vec2(center.X + r, center.Y + r));
            }
            else if (c is SkLine line)
            {
                Add(ix.Pt(line.A));
                Add(ix.Pt(line.B));
            }
            else if (c is SkSpline sp)
            {
                foreach (var p in sp.Pts) Add(ix.Pt(p));
            }
        }
        // Tolerance follows the geometry's size, not its distance from the origin.
        return Math.Max(1, Math.Max(maxX - minX, maxY - minY));
    }

    private static (Vec2 A, Vec2 B) EndPoints(SketchIndex ix, SkEntity c)
    {
        switch (c)
        {
            case SkLine l: return (ix.Pt(l.A), ix.Pt(l.B));
            case SkArc a: return (ix.Pt(a.A), ix.Pt(a.B));
            case SkSpline s: return (ix.Pt(s.Pts[0]), ix.Pt(s.Pts[^1]));
            case SkCircle cc:
            {
                var p = ix.Pt(cc.C);
                return (p, p);
            }
            default: throw new InvalidOperationException($"not a curve: {c.T}");
        }
    }

    /// <summary>Outgoing tangents at the start (forward) and at the end (reverse direction).</summary>
    private static (Vec2 Ta, Vec2 Tb) EndTangents(SketchIndex ix, SkEntity c)
    {
        switch (c)
        {
            case SkLine l:
            {
                var d = Vec.Sub2(ix.Pt(l.B), ix.Pt(l.A));
                return (d, new Vec2(-d.X, -d.Y));
            }
            case SkArc a:
            {
                var aa = SketchGeom.ArcAngles(ix, a);
                var ctr = aa.C;
                var ra = Vec.Sub2(ix.Pt(a.A), ctr);
                var rb = Vec.Sub2(ix.Pt(a.B), ctr);
                // CCW tangent at a is (-y, x); leaving b backwards is clockwise: (y, -x).
                // Tiny chord offset breaks ties between a line and a tangent arc.
                var ta = new Vec2(-ra.Y, ra.X);
                var tb = new Vec2(rb.Y, -rb.X);
                var poly = SketchGeom.Tessellate(ix, c, CHORD_TOL);
                return (Blend(ta, Vec.Sub2(poly[1], poly[0])), Blend(tb, Vec.Sub2(poly[^2], poly[^1])));
            }
            case SkSpline:
            {
                var poly = SketchGeom.Tessellate(ix, c, CHORD_TOL);
                return (Vec.Sub2(poly[1], poly[0]), Vec.Sub2(poly[^2], poly[^1]));
            }
            case SkCircle:
                return (new Vec2(1, 0), new Vec2(-1, 0));
            default:
                throw new InvalidOperationException($"not a curve: {c.T}");
        }
    }

    private static Vec2 Blend(Vec2 t, Vec2 chord)
    {
        double Or1(double v) => v > 0 ? v : 1;
        var lt = Or1(Math.Sqrt(t.X * t.X + t.Y * t.Y));
        var lc = Or1(Math.Sqrt(chord.X * chord.X + chord.Y * chord.Y));
        return new Vec2(t.X / lt + 1e-3 * (chord.X / lc), t.Y / lt + 1e-3 * (chord.Y / lc));
    }

    private static List<Seg2> CurveSegs(SketchIndex ix, SkEntity c, bool forward)
    {
        switch (c)
        {
            case SkLine l:
            {
                var a = ix.Pt(l.A);
                var b = ix.Pt(l.B);
                return new List<Seg2> { forward ? Seg2.Line(a, b, c.Id) : Seg2.Line(b, a, c.Id) };
            }
            case SkArc a:
            {
                var aa = SketchGeom.ArcAngles(ix, a);
                var pa = ix.Pt(a.A);
                var pb = ix.Pt(a.B);
                return new List<Seg2> { forward ? Seg2.Arc(aa.C, aa.R, pa, pb, true, c.Id) : Seg2.Arc(aa.C, aa.R, pb, pa, false, c.Id) };
            }
            case SkCircle cc:
                return new List<Seg2> { Seg2.Circle(ix.Pt(cc.C), cc.R, forward, c.Id) };
            case SkSpline sp:
            {
                var bz = SketchGeom.SplineBeziers(sp.Pts.Select(p => ix.Pt(p)).ToList());
                var segs = bz.Select(p => Seg2.Bez(p, c.Id)).ToList();
                if (forward) return segs;
                return Enumerable.Reverse(segs).Select(s => Seg2.Bez(Enumerable.Reverse(s.P).ToArray(), c.Id)).ToList();
            }
            default:
                throw new InvalidOperationException($"not a curve: {c.T}");
        }
    }

    private static (Vec2 Ta, Vec2 Tb) PieceTangents(SketchIndex ix, Piece p)
    {
        if (p.C.T == "line") return (Vec.Sub2(p.B, p.A), Vec.Sub2(p.A, p.B));
        if (p.Whole || p.C.T != "arc") return EndTangents(ix, p.C);
        var aa = SketchGeom.ArcAngles(ix, (SkArc)p.C);
        var c = aa.C;
        var r = aa.R;
        var ra = Vec.Sub2(p.A, c);
        var rb = Vec.Sub2(p.B, c);
        var poly = SegPolyline(Seg2.Arc(c, r, p.A, p.B, true));
        var n = poly.Length;
        return (
            Blend(new Vec2(-ra.Y, ra.X), Vec.Sub2(poly[1], poly[0])),
            Blend(new Vec2(rb.Y, -rb.X), Vec.Sub2(poly[n - 2], poly[n - 1]))
        );
    }

    private static List<Seg2> PieceSegs(SketchIndex ix, Piece p, bool forward)
    {
        if (p.Whole) return CurveSegs(ix, p.C, forward);
        var a = forward ? p.A : p.B;
        var b = forward ? p.B : p.A;
        if (p.C.T == "line") return new List<Seg2> { Seg2.Line(a, b, p.C.Id) };
        var aa = SketchGeom.ArcAngles(ix, (SkArc)p.C);
        return new List<Seg2> { Seg2.Arc(aa.C, aa.R, a, b, forward, p.C.Id) };
    }

    /// <summary>Parameter (0 to 1) of a point strictly inside a line or arc, or -1 when it is not on it.</summary>
    private static double OnCurve(SketchIndex ix, SkEntity c, Vec2 p, double tol)
    {
        if (c is SkLine l)
        {
            var a = ix.Pt(l.A);
            var d = Vec.Sub2(ix.Pt(l.B), a);
            var len = Math.Sqrt(d.X * d.X + d.Y * d.Y);
            if (len <= tol) return -1;
            var t = ((p.X - a.X) * d.X + (p.Y - a.Y) * d.Y) / (len * len);
            var off = Math.Abs((p.X - a.X) * d.Y - (p.Y - a.Y) * d.X) / len;
            return t > 0 && t < 1 && off <= tol ? t : -1;
        }
        if (c is SkArc a2)
        {
            var aa = SketchGeom.ArcAngles(ix, a2);
            if (Math.Abs(Vec.Dist2(p, aa.C) - aa.R) > tol) return -1;
            var u = Vec.Wrap2Pi(Vec.Angle2(Vec.Sub2(p, aa.C)) - aa.Start);
            return u > 0 && u < aa.Sweep ? u / aa.Sweep : -1;
        }
        return -1;
    }

    private static List<Piece> SplitAtJunctions(
        SketchIndex ix,
        List<SkEntity> curves,
        List<(Vec2 A, Vec2 B)> curveEnds,
        List<(int A, int B)> curveVerts,
        List<Vec2> verts,
        double tol)
    {
        var uses = new int[verts.Count];
        foreach (var (a, b) in curveVerts) { uses[a]++; uses[b]++; }
        // Sorted by x, so each curve only looks at the ends within its own span.
        var loose = new List<int>();
        for (var v = 0; v < uses.Length; v++) if (uses[v] == 1) loose.Add(v);
        loose.Sort((p, q) => verts[p].X.CompareTo(verts[q].X));
        int FirstFrom(double x)
        {
            int lo = 0, hi = loose.Count;
            while (lo < hi)
            {
                var mid = (lo + hi) >> 1;
                if (verts[loose[mid]].X < x) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }
        var outList = new List<Piece>();
        for (var i = 0; i < curves.Count; i++)
        {
            var c = curves[i];
            var (a, b) = curveEnds[i];
            var (va, vb) = curveVerts[i];
            var cuts = new List<(double T, int V)>();
            if (loose.Count > 0 && (c.T == "line" || c.T == "arc") && va != vb)
            {
                var x0 = Math.Min(a.X, b.X);
                var y0 = Math.Min(a.Y, b.Y);
                var x1 = Math.Max(a.X, b.X);
                var y1 = Math.Max(a.Y, b.Y);
                if (c is SkArc arc)
                {
                    var aa = SketchGeom.ArcAngles(ix, arc);
                    x0 = aa.C.X - aa.R;
                    y0 = aa.C.Y - aa.R;
                    x1 = aa.C.X + aa.R;
                    y1 = aa.C.Y + aa.R;
                }
                for (var k = FirstFrom(x0 - tol); k < loose.Count && verts[loose[k]].X <= x1 + tol; k++)
                {
                    var v = loose[k];
                    var p = verts[v];
                    if (v == va || v == vb || p.Y < y0 - tol || p.Y > y1 + tol) continue;
                    var t = OnCurve(ix, c, p, tol);
                    if (t > 0) cuts.Add((t, v));
                }
            }
            if (cuts.Count == 0)
            {
                outList.Add(new Piece { C = c, A = a, B = b, Va = va, Vb = vb, Whole = true, Part = 0, Parts = 1 });
                continue;
            }
            cuts.Sort((p, q) => p.T.CompareTo(q.T));
            var stops = new List<(Vec2 P, int V)> { (a, va) };
            stops.AddRange(cuts.Select(k => (verts[k.V], k.V)));
            stops.Add((b, vb));
            var parts = stops.Count - 1;
            for (var k = 0; k < parts; k++)
            {
                var s = stops[k];
                var e = stops[k + 1];
                outList.Add(new Piece { C = c, A = s.P, B = e.P, Va = s.V, Vb = e.V, Whole = false, Part = k, Parts = parts });
            }
        }
        return outList;
    }

    /// <summary>Pieces that repeat an earlier one: the same curve between the same two points.</summary>
    private static bool[] DuplicatePieces(SketchIndex ix, List<Piece> pieces, double tol)
    {
        var seen = new Dictionary<string, List<int>>();
        (Vec2 C, double R)CircleOf(Piece p)
        {
            var aa = SketchGeom.ArcAngles(ix, (SkArc)p.C);
            return (aa.C, aa.R);
        }
        bool Same(Piece p, Piece q)
        {
            if (p.C.T != q.C.T) return false;
            if (p.C.T == "line") return true;
            if (p.C.T == "arc")
            {
                // Arcs run counter-clockwise: the other way round they are the rest of the circle.
                var cp = CircleOf(p);
                var cq = CircleOf(q);
                return p.Va == q.Va && Vec.Dist2(cp.C, cq.C) <= tol && Math.Abs(cp.R - cq.R) <= tol;
            }
            if (p.C.T == "spline" && q.C.T == "spline")
            {
                var pp = ((SkSpline)p.C).Pts.Select(id => ix.Pt(id)).ToList();
                var qq = ((SkSpline)q.C).Pts.Select(id => ix.Pt(id)).ToList();
                if (pp.Count != qq.Count) return false;
                if (p.Va != q.Va) qq.Reverse();
                return pp.Select((x, k) => Vec.Dist2(x, qq[k]) <= tol).All(x => x);
            }
            return false;
        }
        var res = new bool[pieces.Count];
        for (var i = 0; i < pieces.Count; i++)
        {
            var p = pieces[i];
            if (p.Va == p.Vb) { res[i] = false; continue; }
            var key = p.Va < p.Vb ? $"{p.Va},{p.Vb}" : $"{p.Vb},{p.Va}";
            if (seen.TryGetValue(key, out var list))
            {
                if (list.Any(j => Same(pieces[j], p))) { res[i] = true; continue; }
                list.Add(i);
            }
            else seen[key] = new List<int> { i };
            res[i] = false;
        }
        return res;
    }

    /// <summary>Live pieces, with the pieces of a curve joined again where only they meet.</summary>
    private static List<Piece> RejoinPieces(List<Piece> pieces, bool[] alive, int[] degree)
    {
        var outList = new List<Piece>();
        for (var i = 0; i < pieces.Count; i++)
        {
            if (!alive[i]) continue;
            var first = pieces[i];
            var last = first;
            var j = i;
            while (last.Part + 1 < last.Parts && j + 1 < pieces.Count && alive[j + 1] && degree[last.Vb] == 2) { j++; last = pieces[j]; }
            i = j;
            if (ReferenceEquals(last, first)) outList.Add(first);
            else
            {
                var whole = first.Part == 0 && last.Part == last.Parts - 1;
                outList.Add(new Piece { C = first.C, A = first.A, B = last.B, Va = first.Va, Vb = last.Vb, Whole = whole, Part = first.Part, Parts = first.Parts });
            }
        }
        return outList;
    }

    public static Vec2[] SegPolyline(Seg2 s)
    {
        switch (s.K)
        {
            case "line":
                return new[] { s.A, s.B };
            case "circle":
            {
                const int n = 96;
                var outPoly = new Vec2[n + 1];
                for (var i = 0; i <= n; i++)
                {
                    var t = ((s.Ccw ? 1 : -1) * i * 2 * Math.PI) / n;
                    outPoly[i] = new Vec2(s.C.X + s.R * Math.Cos(t), s.C.Y + s.R * Math.Sin(t));
                }
                return outPoly;
            }
            case "arc":
            {
                var a0 = Vec.Angle2(Vec.Sub2(s.A, s.C));
                var a1 = Vec.Angle2(Vec.Sub2(s.B, s.C));
                var sweep = s.Ccw ? a1 - a0 : a0 - a1;
                while (sweep <= 1e-12) sweep += 2 * Math.PI;
                var n = Math.Max(8, (int)Math.Ceiling((sweep / (2 * Math.PI)) * 96));
                var outPoly = new List<Vec2> { s.A };
                for (var i = 1; i < n; i++)
                {
                    var t = a0 + (s.Ccw ? 1 : -1) * ((double)i / n) * sweep;
                    outPoly.Add(new Vec2(s.C.X + s.R * Math.Cos(t), s.C.Y + s.R * Math.Sin(t)));
                }
                outPoly.Add(s.B);
                return outPoly.ToArray();
            }
            case "bez":
            {
                var outPoly = new Vec2[25];
                for (var i = 0; i <= 24; i++)
                {
                    var t = i / 24.0;
                    var u = 1 - t;
                    var a = u * u * u;
                    var b = 3 * u * u * t;
                    var c = 3 * u * t * t;
                    var d = t * t * t;
                    outPoly[i] = new Vec2(
                        a * s.P[0].X + b * s.P[1].X + c * s.P[2].X + d * s.P[3].X,
                        a * s.P[0].Y + b * s.P[1].Y + c * s.P[2].Y + d * s.P[3].Y);
                }
                return outPoly;
            }
            default:
                throw new InvalidOperationException($"unknown segment kind: {s.K}");
        }
    }

    private static Loop MakeLoop(List<Seg2> segs)
    {
        var poly = new List<Vec2>();
        foreach (var s in segs)
        {
            var p = SegPolyline(s);
            for (var i = poly.Count > 0 ? 1 : 0; i < p.Length; i++) poly.Add(p[i]);
        }
        return new Loop { Segs = segs, Poly = poly, Area = PolyArea(poly) };
    }

    public static Loop ReverseLoop(Loop l)
    {
        var segs = Enumerable.Reverse(l.Segs).Select(s => s.K switch
        {
            "line" => Seg2.Line(s.B, s.A, s.Src),
            "arc" => Seg2.Arc(s.C, s.R, s.B, s.A, !s.Ccw, s.Src),
            "circle" => Seg2.Circle(s.C, s.R, !s.Ccw, s.Src),
            "bez" => Seg2.Bez(Enumerable.Reverse(s.P).ToArray(), s.Src),
            _ => throw new InvalidOperationException($"unknown segment kind: {s.K}"),
        }).ToList();
        return new Loop { Segs = segs, Poly = Enumerable.Reverse(l.Poly).ToList(), Area = -l.Area };
    }

    /// <summary>How far a loop's polygon can be from its true curves.</summary>
    private static double ChordError(Loop l)
    {
        var e = 0.0;
        foreach (var s in l.Segs)
        {
            if (s.K == "circle") e = Math.Max(e, s.R * (1 - Math.Cos(Math.PI / 96)));
            // Arcs are cut in steps of at most a 96th of a turn, like circles.
            else if (s.K == "arc") e = Math.Max(e, s.R * (1 - Math.Cos(Math.PI / 96)));
            else if (s.K == "bez")
            {
                var poly = SegPolyline(s);
                for (var i = 0; i + 1 < poly.Length; i++)
                {
                    var t = (i + 0.5) / (poly.Length - 1);
                    var u = 1 - t;
                    var a = u * u * u;
                    var b = 3 * u * u * t;
                    var c = 3 * u * t * t;
                    var d = t * t * t;
                    var q = new Vec2(
                        a * s.P[0].X + b * s.P[1].X + c * s.P[2].X + d * s.P[3].X,
                        a * s.P[0].Y + b * s.P[1].Y + c * s.P[2].Y + d * s.P[3].Y);
                    e = Math.Max(e, Vec.Dist2(q, new Vec2((poly[i].X + poly[i + 1].X) / 2, (poly[i].Y + poly[i + 1].Y) / 2)));
                }
            }
        }
        return e;
    }

    private sealed class LoopMeta
    {
        public double[] Box = new double[4];
        public double Err;
    }

    private static readonly ConditionalWeakTable<Loop, LoopMeta> BoxCache = new();

    private static LoopMeta LoopInfo(Loop l)
    {
        return BoxCache.GetValue(l, key =>
        {
            var box = new[] { double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity };
            foreach (var p in key.Poly)
            {
                box[0] = Math.Min(box[0], p.X);
                box[1] = Math.Min(box[1], p.Y);
                box[2] = Math.Max(box[2], p.X);
                box[3] = Math.Max(box[3], p.Y);
            }
            return new LoopMeta { Box = box, Err = ChordError(key) };
        });
    }

    private static double PolyDist(Vec2 p, List<Vec2> poly)
    {
        var d = double.PositiveInfinity;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var a = poly[j];
            var b = poly[i];
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var l2 = dx * dx + dy * dy;
            var t = l2 > 0 ? Math.Max(0, Math.Min(1, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2)) : 0;
            d = Math.Min(d, Math.Sqrt((p.X - a.X - t * dx) * (p.X - a.X - t * dx) + (p.Y - a.Y - t * dy) * (p.Y - a.Y - t * dy)));
        }
        return d;
    }

    /// <summary>Whether an edge of a closed polygon passes within eps of a box (Liang-Barsky clip against the grown box).</summary>
    private static bool NearBox(List<Vec2> poly, double[] box, double eps)
    {
        var bx0 = box[0] - eps;
        var by0 = box[1] - eps;
        var bx1 = box[2] + eps;
        var by1 = box[3] + eps;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var ax = poly[j].X;
            var ay = poly[j].Y;
            var dx = poly[i].X - ax;
            var dy = poly[i].Y - ay;
            double t0 = 0, t1 = 1;
            bool Clip(double p, double q)
            {
                if (p == 0) return q >= 0;
                var r = q / p;
                if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
                else { if (r < t0) return false; if (r < t1) t1 = r; }
                return true;
            }
            if (Clip(-dx, ax - bx0) && Clip(dx, bx1 - ax) && Clip(-dy, ay - by0) && Clip(dy, by1 - ay)) return true;
        }
        return false;
    }

    private static double CrossEps(Loop a, Loop b, double tol) => LoopInfo(a).Err + LoopInfo(b).Err + tol * 10;

    /// <summary>A point of loop a clearly off b's boundary (a's first point if none is).</summary>
    private static Vec2 PointOff(Loop a, Loop b, double tol)
    {
        var eps = CrossEps(a, b, tol);
        var box = LoopInfo(b).Box;
        foreach (var p in a.Poly)
        {
            if (p.X < box[0] - eps || p.X > box[2] + eps || p.Y < box[1] - eps || p.Y > box[3] + eps) return p;
            if (PolyDist(p, b.Poly) > eps) return p;
        }
        return a.Poly[0];
    }

    /// <summary>
    /// Whether two closed contours cross: one has points clearly inside and
    /// clearly outside the other. Points within the polygons' chord error of the
    /// other boundary are left out, so contours that only touch (a hole tangent
    /// to its outline, two faces sharing an edge) do not count.
    /// </summary>
    public static bool LoopsCross(Loop a, Loop b, double tol = 1e-9)
    {
        var A = LoopInfo(a);
        var B = LoopInfo(b);
        var eps = CrossEps(a, b, tol);
        var x0 = Math.Max(A.Box[0], B.Box[0]) - eps;
        var y0 = Math.Max(A.Box[1], B.Box[1]) - eps;
        var x1 = Math.Min(A.Box[2], B.Box[2]) + eps;
        var y1 = Math.Min(A.Box[3], B.Box[3]) + eps;
        if (x0 > x1 || y0 > y1) return false;
        // Each boundary lies in its own box: when one does not come near the other's
        // box (a plate's edges around a hole well inside it), the boundaries cannot
        // touch, let alone cross.
        if (!NearBox(a.Poly, B.Box, eps) || !NearBox(b.Poly, A.Box, eps)) return false;
        // Polygon edges are sampled finely enough to land inside the overlap of the two boxes.
        var step = Math.Max(Math.Min(x1 - x0, y1 - y0) / 4, eps);
        bool Straddles(List<Vec2> pts, Loop other, double[] box)
        {
            bool inside = false, outside = false;
            void Test(Vec2 p)
            {
                if (p.X < box[0] - eps || p.X > box[2] + eps || p.Y < box[1] - eps || p.Y > box[3] + eps) { outside = true; return; }
                if (PolyDist(p, other.Poly) <= eps) return;
                if (PointInPoly(p, other.Poly)) inside = true;
                else outside = true;
            }
            for (var i = 0; i < pts.Count && !(inside && outside); i++)
            {
                var p = pts[i];
                var q = pts[(i + 1) % pts.Count];
                var n = Math.Max(1d, Math.Min(64d, Math.Ceiling(Vec.Dist2(p, q) / step)));
                for (var k = 0; k < n && !(inside && outside); k++)
                    Test(new Vec2(p.X + ((q.X - p.X) * k) / n, p.Y + ((q.Y - p.Y) * k) / n));
            }
            return inside && outside;
        }
        return Straddles(b.Poly, a, A.Box) || Straddles(a.Poly, b, B.Box);
    }

    private static bool SameBoundary(Loop a, Loop b)
    {
        if (Math.Abs(Math.Abs(a.Area) - Math.Abs(b.Area)) > 1e-9 * Math.Max(1, Math.Abs(a.Area))) return false;
        var pa = a.Poly;
        var pb = b.Poly;
        if (pa.Count != pb.Count) return false;
        return pb.Any(p => Vec.Dist2(p, pa[0]) < 1e-9);
    }

    public static double PolyArea(List<Vec2> poly)
    {
        var s = 0.0;
        var origin = poly[0];
        for (var i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            // Subtract a nearby origin before multiplying to avoid cancellation of
            // large, nearly equal products for small profiles at large coordinates.
            s += (a.X - origin.X) * (b.Y - origin.Y) - (b.X - origin.X) * (a.Y - origin.Y);
        }
        return s / 2;
    }

    public static bool PointInPoly(Vec2 p, List<Vec2> poly)
    {
        var inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var a = poly[i];
            var b = poly[j];
            if (a.Y > p.Y != b.Y > p.Y && p.X < ((b.X - a.X) * (p.Y - a.Y)) / (b.Y - a.Y != 0 ? b.Y - a.Y : 1e-300) + a.X) inside = !inside;
        }
        return inside;
    }

    /// <summary>A point inside the outer loop and outside every hole (widest scanline span).</summary>
    private static Vec2 InteriorPoint(Loop outer, List<Loop> holes)
    {
        var minY = double.PositiveInfinity;
        var maxY = double.NegativeInfinity;
        foreach (var p in outer.Poly)
        {
            minY = Math.Min(minY, p.Y);
            maxY = Math.Max(maxY, p.Y);
        }
        var best = outer.Poly[0];
        var bestW = -1.0;
        var loops = new List<List<Vec2>> { outer.Poly };
        loops.AddRange(holes.Select(h => h.Poly));
        for (var k = 1; k < 8; k++)
        {
            // Irrational-ish offsets avoid scanlines passing exactly through vertices.
            var y = minY + (maxY - minY) * ((k + 0.1234567) / 8.2469);
            var xs = new List<double>();
            foreach (var poly in loops)
            {
                for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                {
                    var a = poly[i];
                    var b = poly[j];
                    if (a.Y > y != b.Y > y) xs.Add(((b.X - a.X) * (y - a.Y)) / (b.Y - a.Y) + a.X);
                }
            }
            xs.Sort();
            for (var i = 0; i + 1 < xs.Count; i += 2)
            {
                var w = xs[i + 1] - xs[i];
                if (w > bestW)
                {
                    bestW = w;
                    best = new Vec2((xs[i] + xs[i + 1]) / 2, y);
                }
            }
        }
        return best;
    }

    /// <summary>
    /// Whether two lines of the sketch run along each other for part of their
    /// length (a rectangle drawn in the corner of another, untrimmed). Such
    /// contours cannot be told apart, so a sketch of them can have no profile.
    /// </summary>
    public static bool HasOverlappingLines(List<SkEntity> entities)
    {
        var ix = new SketchIndex(entities);
        var lines = entities.OfType<SkLine>().Where(l => l.Construction != true).Select(l => (A: ix.Pt(l.A), B: ix.Pt(l.B))).ToList();
        var size = BoundsOf(ix, entities.Where(e => e.T != "point" && e.Construction != true).ToList());
        var tol = Math.Max(1e-7, size * 1e-9) * 10;
        for (var i = 0; i < lines.Count; i++)
        {
            var (a, b) = lines[i];
            var d = Vec.Sub2(b, a);
            var l = Math.Sqrt(d.X * d.X + d.Y * d.Y);
            if (l <= tol) continue;
            var u = new Vec2(d.X / l, d.Y / l);
            // Position along line i, or NaN off its supporting line.
            double Along(Vec2 p)
            {
                var w = Vec.Sub2(p, a);
                return Math.Abs(w.X * u.Y - w.Y * u.X) <= tol ? w.X * u.X + w.Y * u.Y : double.NaN;
            }
            for (var j = i + 1; j < lines.Count; j++)
            {
                var s = Along(lines[j].A);
                var t = Along(lines[j].B);
                if (double.IsNaN(s) || double.IsNaN(t)) continue;
                if (Math.Min(l, Math.Max(s, t)) - Math.Max(0, Math.Min(s, t)) > tol) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Whether a hole of the region may touch its outline or another hole (they
    /// cannot cross: such contours are separate regions). Cheap and cautious: true
    /// whenever their polygons come near, so the exact check runs only then.
    /// </summary>
    public static bool HolesMayTouch(Region r)
    {
        if (r.Holes.Count == 0) return false;
        double Eps(Loop l) => LoopInfo(l).Err * 2 + 1e-6 * (1 + Math.Abs(LoopInfo(l).Box[0]) + Math.Abs(LoopInfo(l).Box[1]));
        if (r.Holes.Any(h => NearBox(r.Outer.Poly, LoopInfo(h).Box, Eps(h) + Eps(r.Outer)))) return true;
        var boxes = r.Holes.Select(h => (Box: LoopInfo(h).Box, E: Eps(h))).OrderBy(x => x.Box[0]).ToList();
        for (var i = 0; i < boxes.Count; i++)
        {
            var p = boxes[i];
            for (var j = i + 1; j < boxes.Count && boxes[j].Box[0] <= p.Box[2] + p.E + boxes[j].E; j++)
            {
                var q = boxes[j];
                var m = p.E + q.E;
                if (p.Box[1] <= q.Box[3] + m && q.Box[1] <= p.Box[3] + m) return true;
            }
        }
        return false;
    }

    /// <summary>Stand-alone sketch points (not curve end points) - used by holes.</summary>
    public static List<SkPoint> SketchPoints(List<SkEntity> entities)
    {
        var used = new HashSet<string>();
        foreach (var e in entities)
        {
            switch (e)
            {
                case SkLine l: used.Add(l.A); used.Add(l.B); break;
                case SkArc a: used.Add(a.A); used.Add(a.B); used.Add(a.C); break;
                case SkCircle c: used.Add(c.C); break;
                case SkSpline s: foreach (var p in s.Pts) used.Add(p); break;
            }
        }
        return entities.OfType<SkPoint>().Where(e => !used.Contains(e.Id) && e.Construction != true).ToList();
    }
}
