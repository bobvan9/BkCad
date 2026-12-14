// Ported from reference/everything/src/cad/src/core/geom/join.js (AGPL-3.0-only).
//
// Join: merge collinear lines, co-circular arcs, and chains of touching
// lines, arcs and open polylines into polylines.

using BkCad.Core;

namespace BkCad.Geometry;

/// <summary>One joinable piece: the entity to keep (no id when derived) and the inputs it replaces.</summary>
public sealed class JoinItem
{
    public required Entity Ent;
    public List<int> Ids = new();
    public List<Entity> Srcs = new();
    public bool Merged;
    public bool Poly;
    public int Order;
    public List<double> Pts = new();
}

/// <summary>Join output: new entities (no ids) and the ids of replaced inputs.</summary>
public sealed class JoinResult
{
    public List<Entity> Result = new();
    public List<int> ConsumedIds = new();
}

public static class Join
{
    private sealed class LineRec
    {
        public required LineEntity E;
        public double Th, C, Len;
    }

    /// <summary>Merge collinear overlapping or touching lines.</summary>
    private static List<JoinItem> MergeLines(List<LineEntity> lines, double tol)
    {
        var recs = new List<LineRec>();
        double maxLen = 0;
        foreach (var e in lines)
        {
            var dx = e.X2 - e.X1;
            var dy = e.Y2 - e.Y1;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (!(len > tol)) continue;
            var th = Math.Atan2(dy, dx);
            if (th < 0) th += Math.PI;
            if (th >= Math.PI) th -= Math.PI;
            var c = -Math.Sin(th) * e.X1 + Math.Cos(th) * e.Y1;
            if (th > Math.PI - 1e-12)
            {
                th -= Math.PI;
                c = -c;
            }
            recs.Add(new LineRec { E = e, Th = th, C = c, Len = len });
            if (len > maxLen) maxLen = len;
        }
        var angTol = Math.Max(1e-12, tol / Math.Max(maxLen, tol));
        recs.Sort((a, b) => a.Th.CompareTo(b.Th));
        // Angle runs (also join the wrap-around run near 0 / PI).
        var run = new List<LineRec>();
        var runs = new List<List<LineRec>>();
        foreach (var r in recs)
        {
            if (run.Count > 0 && r.Th - run[^1].Th > angTol)
            {
                runs.Add(run);
                run = new List<LineRec>();
            }
            run.Add(r);
        }
        if (run.Count > 0) runs.Add(run);
        if (runs.Count > 1)
        {
            var first = runs[0];
            var last = runs[^1];
            if (first[0].Th + Math.PI - last[^1].Th <= angTol)
            {
                foreach (var r in last)
                {
                    r.Th -= Math.PI;
                    r.C = -r.C;
                }
                runs[0] = last.Concat(first).ToList();
                runs.RemoveAt(runs.Count - 1);
            }
        }
        var groups = new List<List<LineRec>>();
        foreach (var rr in runs)
        {
            rr.Sort((a, b) => a.C.CompareTo(b.C));
            var g = new List<LineRec> { rr[0] };
            for (var i = 1; i < rr.Count; i++)
            {
                if (rr[i].C - g[^1].C > tol)
                {
                    groups.Add(g);
                    g = new List<LineRec>();
                }
                g.Add(rr[i]);
            }
            groups.Add(g);
        }
        var output = new List<JoinItem>();
        foreach (var g in groups)
        {
            var th = g[0].Th;
            var ux = Math.Cos(th);
            var uy = Math.Sin(th);
            var iv = new List<(double S0, double S1, double[] P0, double[] P1, LineEntity E, bool Fwd)>();
            foreach (var r in g)
            {
                var s1 = r.E.X1 * ux + r.E.Y1 * uy;
                var s2 = r.E.X2 * ux + r.E.Y2 * uy;
                iv.Add(s1 <= s2
                    ? (s1, s2, [r.E.X1, r.E.Y1], [r.E.X2, r.E.Y2], r.E, true)
                    : (s2, s1, [r.E.X2, r.E.Y2], [r.E.X1, r.E.Y1], r.E, false));
            }
            iv.Sort((a, b) => a.S0.CompareTo(b.S0));
            (double S0, double S1, double[] P0, double[] P1, List<(double, double, double[], double[], LineEntity, bool)> Members)? cur = null;
            void Flush()
            {
                if (cur == null) return;
                var c = cur.Value;
                var src = c.Members[0];
                Entity ent;
                if (c.Members.Count == 1) ent = src.Item5;
                else
                {
                    // Keep the direction of the first member.
                    var (a, b) = src.Item6 ? (c.P0, c.P1) : (c.P1, c.P0);
                    ent = EntityOps.Derive(src.Item5, new LineEntity { X1 = a[0], Y1 = a[1], X2 = b[0], Y2 = b[1] });
                }
                output.Add(new JoinItem
                {
                    Ent = ent,
                    Ids = c.Members.Select(m => m.Item5.Id).ToList(),
                    Srcs = c.Members.Select(m => (Entity)m.Item5).ToList(),
                    Merged = c.Members.Count > 1,
                });
            }
            foreach (var v in iv)
            {
                if (cur != null && v.S0 <= cur.Value.S1 + tol)
                {
                    var c = cur.Value;
                    if (v.S1 > c.S1)
                    {
                        c.S1 = v.S1;
                        c.P1 = v.P1;
                    }
                    c.Members.Add(v);
                    cur = c;
                }
                else
                {
                    Flush();
                    cur = (v.S0, v.S1, v.P0, v.P1, new List<(double, double, double[], double[], LineEntity, bool)> { v });
                }
            }
            Flush();
        }
        return output;
    }

    private sealed class ArcRec
    {
        public required ArcEntity E;
        public double A0, Sw;
        public bool Used;
    }

    /// <summary>Merge arcs on the same circle that touch or overlap.</summary>
    private static List<JoinItem> MergeArcs(List<ArcEntity> arcs, double tol)
    {
        var recs = arcs.Where(e => e.R > tol)
            .Select(e => new ArcRec { E = e, A0 = Vec.NormAngle(e.Start), Sw = Vec.CcwSweep(e.Start, e.End) })
            .ToList();
        recs.Sort((a, b) => a.E.Cx.CompareTo(b.E.Cx));
        var output = new List<JoinItem>();
        for (var i = 0; i < recs.Count; i++)
        {
            if (recs[i].Used) continue;
            var ri = recs[i].E;
            var grp = new List<ArcRec> { recs[i] };
            recs[i].Used = true;
            for (var j = i + 1; j < recs.Count && recs[j].E.Cx - ri.Cx <= tol; j++)
            {
                var rj = recs[j];
                if (rj.Used) continue;
                if (Math.Abs(rj.E.Cy - ri.Cy) <= tol && Math.Abs(rj.E.R - ri.R) <= tol)
                {
                    rj.Used = true;
                    grp.Add(rj);
                }
            }
            var angTol = tol / ri.R;
            grp.Sort((a, b) => a.A0.CompareTo(b.A0));
            var iv = new List<(double Start, double End, List<ArcEntity> Members)>();
            foreach (var g in grp)
            {
                if (iv.Count > 0 && g.A0 <= iv[^1].End + angTol)
                {
                    var last = iv[^1];
                    last.End = Math.Max(last.End, g.A0 + g.Sw);
                    last.Members.Add(g.E);
                    iv[^1] = last;
                }
                else iv.Add((g.A0, g.A0 + g.Sw, new List<ArcEntity> { g.E }));
            }
            if (iv.Count > 1)
            {
                var f = iv[0];
                var l = iv[^1];
                if (l.End + angTol >= f.Start + Vec.TwoPi)
                {
                    f.Start = l.Start - Vec.TwoPi;
                    f.End = Math.Max(f.End, l.End - Vec.TwoPi);
                    f.Members = l.Members.Concat(f.Members).ToList();
                    iv[0] = f;
                    iv.RemoveAt(iv.Count - 1);
                }
            }
            foreach (var v in iv)
            {
                var src = v.Members[0];
                Entity ent;
                if (v.Members.Count == 1) ent = src;
                else if (v.End - v.Start >= Vec.TwoPi - angTol) ent = EntityOps.Derive(src, new CircleEntity { Cx = src.Cx, Cy = src.Cy, R = src.R });
                else ent = EntityOps.Derive(src, new ArcEntity { Cx = src.Cx, Cy = src.Cy, R = src.R, Start = Vec.NormAngle(v.Start), End = Vec.NormAngle(v.End) });
                output.Add(new JoinItem
                {
                    Ent = ent,
                    Ids = v.Members.Select(m => m.Id).ToList(),
                    Srcs = v.Members.Select(m => (Entity)m).ToList(),
                    Merged = v.Members.Count > 1,
                });
            }
        }
        return output;
    }

    /// <summary>Stride-3 forward point list of a chain piece.</summary>
    private static List<double> PiecePts(Entity e)
    {
        switch (e)
        {
            case LineEntity l:
                return [l.X1, l.Y1, 0, l.X2, l.Y2, 0];
            case ArcEntity a:
            {
                var sw = Vec.CcwSweep(a.Start, a.End);
                return
                [
                    a.Cx + a.R * Math.Cos(a.Start),
                    a.Cy + a.R * Math.Sin(a.Start),
                    Math.Tan(sw / 4),
                    a.Cx + a.R * Math.Cos(a.End),
                    a.Cy + a.R * Math.Sin(a.End),
                    0,
                ];
            }
            case PolylineEntity p:
            {
                var pts = new List<double>(p.Pts);
                if (pts.Count > 0) pts[^1] = 0;
                return pts;
            }
            default:
                return new List<double>();
        }
    }

    private static long CellKey(long i, long j) => i * 73856093 + j * 19349663;

    /// <summary>
    /// Join entities. Collinear touching / overlapping lines merge into one
    /// line, touching arcs on the same circle merge (into a circle when they
    /// close), and chains of lines, arcs and open polylines meeting end to end
    /// within tol become polylines (closed when the chain closes). Returns the
    /// new entities (no ids) and the ids of replaced inputs.
    /// </summary>
    public static JoinResult JoinEntities(List<Entity> ents, double tol)
    {
        if (!(tol > 0))
        {
            // Relative to the size of the selection (not its distance from the
            // origin), above float noise at its position; matches the JOIN command.
            var x0 = double.PositiveInfinity;
            var y0 = double.PositiveInfinity;
            var x1 = double.NegativeInfinity;
            var y1 = double.NegativeInfinity;
            void Add(double x, double y, double r = 0)
            {
                x0 = Math.Min(x0, x - r);
                y0 = Math.Min(y0, y - r);
                x1 = Math.Max(x1, x + r);
                y1 = Math.Max(y1, y + r);
            }
            foreach (var e in ents)
            {
                switch (e)
                {
                    case LineEntity l:
                        Add(l.X1, l.Y1);
                        Add(l.X2, l.Y2);
                        break;
                    case ArcEntity a:
                        Add(a.Cx, a.Cy, a.R);
                        break;
                    case PolylineEntity p:
                        for (var i = 0; i + 1 < p.Pts.Count; i += 3) Add(p.Pts[i], p.Pts[i + 1]);
                        break;
                }
            }
            var ok = double.IsFinite(x0) && double.IsFinite(x1);
            var size = ok ? Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0)) : 1;
            var far = ok ? Math.Max(Math.Max(Math.Abs(x0), Math.Abs(y0)), Math.Max(Math.Abs(x1), Math.Abs(y1))) : 1;
            tol = Math.Max(1e-6 * Math.Max(size, 1e-3), Math.Max(1e-11 * far, 1e-12));
        }
        var lines = ents.OfType<LineEntity>().ToList();
        var arcs = ents.OfType<ArcEntity>().ToList();
        var polys = ents.OfType<PolylineEntity>().Where(p => !p.Closed && Poly.VertexCount(p.Pts) >= 2).ToList();
        var items = MergeLines(lines, tol);
        items.AddRange(MergeArcs(arcs, tol));
        foreach (var p in polys)
            items.Add(new JoinItem { Ent = p, Ids = [p.Id], Srcs = [p], Merged = false, Poly = true });
        var index = new Dictionary<Entity, int>();
        for (var i = 0; i < ents.Count; i++) index[ents[i]] = i;
        foreach (var it in items)
        {
            var min = int.MaxValue;
            foreach (var s in it.Srcs)
                if (index.TryGetValue(s, out var v) && v < min)
                    min = v;
            it.Order = min;
        }
        var result = new List<Entity>();
        var consumed = new List<int>();
        // Circles produced by arc merging are final.
        var pieces = new List<JoinItem>();
        foreach (var it in items)
        {
            if (it.Ent is CircleEntity)
            {
                result.Add(it.Ent);
                consumed.AddRange(it.Ids);
            }
            else
            {
                it.Pts = PiecePts(it.Ent);
                pieces.Add(it);
            }
        }
        var m = pieces.Count;
        // Endpoints: 2k = start of piece k, 2k + 1 = end.
        var ex = new double[2 * m];
        var ey = new double[2 * m];
        for (var k = 0; k < m; k++)
        {
            var p = pieces[k].Pts;
            ex[2 * k] = p[0];
            ey[2 * k] = p[1];
            ex[2 * k + 1] = p[^3];
            ey[2 * k + 1] = p[^2];
        }
        var cell = tol * 4;
        var grid = new Dictionary<long, List<int>>();
        for (var q = 0; q < 2 * m; q++)
        {
            var k = CellKey((long)Math.Floor(ex[q] / cell), (long)Math.Floor(ey[q] / cell));
            if (!grid.TryGetValue(k, out var b)) grid[k] = b = new List<int>();
            b.Add(q);
        }
        var partner = new int[2 * m];
        Array.Fill(partner, -1);
        for (var q = 0; q < 2 * m; q++)
        {
            if (partner[q] >= 0) continue;
            var ci = (long)Math.Floor(ex[q] / cell);
            var cj = (long)Math.Floor(ey[q] / cell);
            var best = -1;
            var bd = double.PositiveInfinity;
            for (var di = -1; di <= 1; di++)
            {
                for (var dj = -1; dj <= 1; dj++)
                {
                    if (!grid.TryGetValue(CellKey(ci + di, cj + dj), out var b)) continue;
                    foreach (var o in b)
                    {
                        if (o == q || partner[o] >= 0) continue;
                        if (o >> 1 == q >> 1 && !pieces[q >> 1].Poly) continue;
                        var d = Math.Sqrt((ex[o] - ex[q]) * (ex[o] - ex[q]) + (ey[o] - ey[q]) * (ey[o] - ey[q]));
                        if (d <= tol && d < bd)
                        {
                            bd = d;
                            best = o;
                        }
                    }
                }
            }
            if (best >= 0)
            {
                partner[q] = best;
                partner[best] = q;
            }
        }
        var visited = new bool[m];
        (List<(int K, bool Fwd)> Chain, int EndQ, bool Closed) EmitChain(int startQ)
        {
            // startQ: an endpoint index where the chain begins (entering piece startQ >> 1).
            var chain = new List<(int K, bool Fwd)>();
            var q = startQ;
            var closed = false;
            for (; ; )
            {
                var k = q >> 1;
                if (visited[k])
                {
                    closed = true;
                    break;
                }
                visited[k] = true;
                var fwd = (q & 1) == 0;
                chain.Add((k, fwd));
                var exitQ = fwd ? 2 * k + 1 : 2 * k;
                var nq = partner[exitQ];
                if (nq < 0) break;
                q = nq;
            }
            if (closed && chain.Count > 0 && (chain[0].Fwd ? 2 * chain[0].K : 2 * chain[0].K + 1) != q) closed = false;
            return (chain, q, closed);
        }
        var chains = new List<(List<(int K, bool Fwd)> Chain, int EndQ, bool Closed)>();
        for (var k = 0; k < m; k++)
        {
            if (visited[k]) continue;
            if (partner[2 * k] < 0) chains.Add(EmitChain(2 * k));
            else if (partner[2 * k + 1] < 0) chains.Add(EmitChain(2 * k + 1));
        }
        for (var k = 0; k < m; k++)
            if (!visited[k])
                chains.Add(EmitChain(2 * k));
        foreach (var c in chains)
        {
            // Orient and rotate the chain so the earliest input piece keeps its direction.
            var chain = c.Chain;
            var closed = c.Closed;
            var best = 0;
            for (var i = 1; i < chain.Count; i++)
                if (pieces[chain[i].K].Order < pieces[chain[best].K].Order)
                    best = i;
            if (!chain[best].Fwd)
            {
                chain = chain.Select(s => (s.K, !s.Fwd)).Reverse().ToList();
                best = chain.Count - 1 - best;
            }
            if (closed && best != 0)
            {
                chain = chain.Skip(best).Concat(chain.Take(best)).ToList();
                best = 0;
            }
            var first = pieces[chain[best].K];
            if (chain.Count == 1 && !closed)
            {
                if (first.Merged)
                {
                    result.Add(first.Ent);
                    consumed.AddRange(first.Ids);
                }
                continue;
            }
            var pts = new List<double>();
            for (var i = 0; i < chain.Count; i++)
            {
                var pc = pieces[chain[i].K];
                List<double> p = chain[i].Fwd ? pc.Pts : new List<double>(Poly.Reverse(pc.Pts, false));
                var last = i == chain.Count - 1;
                var upto = last && !closed ? p.Count : p.Count - 3;
                for (var j = 0; j < upto; j++) pts.Add(p[j]);
                consumed.AddRange(pc.Ids);
            }
            result.Add(EntityOps.PolylineFrom(first.Ent, pts, closed));
        }
        return new JoinResult { Result = result, ConsumedIds = consumed };
    }
}
