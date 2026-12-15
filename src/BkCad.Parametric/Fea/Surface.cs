// Ported from reference/everything/src/parametric/src/fea/surface.ts (AGPL-3.0-only).
// The part's boundary as the kernel triangulates it (a closed triangle mesh
// whose triangles know their B-rep face), indexed for the queries the mesher
// needs: which side of the boundary a point is on, where a segment crosses
// it, and the nearest point on it (on any face, on given faces, or on the
// edges between two faces).
//
// Inside tests count crossings of a ray along +x. They are exact in the sense
// that matters: a ray through a shared edge or vertex is counted once,
// because every edge function is evaluated with its end points in one
// canonical order (both triangles get the same number) and zeros are broken
// by a fixed rule (as if the ray were moved by an infinitesimal amount).

using BkCad.Parametric.Kernel;

namespace BkCad.Parametric.Fea;

internal static class FeaMath
{
    public static double Hypot3(double a, double b, double c) => Math.Sqrt(a * a + b * b + c * c);

    public static double[] Vec(double x, double y, double z) => new[] { x, y, z };
}

public interface IFeaSurfaceData
{
    double[] Positions { get; }
    int[] Indices { get; }
    int[] TriFace { get; }
}

public sealed class FeaSurfaceData : IFeaSurfaceData
{
    /// <summary>xyz per vertex (a vertex may repeat, once per face it is on).</summary>
    public double[] Positions { get; set; } = Array.Empty<double>();
    /// <summary>Three vertex indices per triangle.</summary>
    public int[] Indices { get; set; } = Array.Empty<int>();
    /// <summary>B-rep face index of each triangle.</summary>
    public int[] TriFace { get; set; } = Array.Empty<int>();

    public static FeaSurfaceData From(Kernel.FeaSurface s)
    {
        var pos = new double[s.Positions.Length];
        for (var i = 0; i < pos.Length; i++) pos[i] = s.Positions[i];
        var ind = new int[s.Indices.Length];
        for (var i = 0; i < ind.Length; i++) ind[i] = (int)s.Indices[i];
        return new FeaSurfaceData { Positions = pos, Indices = ind, TriFace = s.TriFace };
    }
}

public sealed class ClosestHit
{
    public double[] P { get; set; } = new double[3];
    public int Tri { get; set; }
    public double D2 { get; set; }
}

public sealed class SurfaceCorner
{
    public int V { get; set; }
    public int[] Faces { get; set; } = Array.Empty<int>();
}

public sealed class SurfaceSeamPoint
{
    public double[] P { get; set; } = new double[3];
    public double D2 { get; set; }
}

public sealed class SurfaceIndex
{
    private const double EPS_AREA = 0;

    /// <summary>Welded vertices (exact coordinates), xyz.</summary>
    public readonly double[] V;
    /// <summary>Triangles over welded vertices.</summary>
    public readonly int[] T;
    public readonly int[] Face;
    public readonly int Nt;
    public readonly double[] Min = { double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity };
    public readonly double[] Max = { double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity };

    private sealed class YzBins
    {
        public double Y0, Z0, C;
        public int Ny, Nz;
        public int[] Start = Array.Empty<int>();
        public int[] Items = Array.Empty<int>();
    }

    private sealed class GridBins
    {
        public double[] O = new double[3];
        public double C;
        public int[] N = new int[3];
        public int[] Start = Array.Empty<int>();
        public int[] Items = Array.Empty<int>();
    }

    /// <summary>Bins of triangles over (y, z) for rays along x.</summary>
    private readonly YzBins yz;
    /// <summary>3D bins of triangles for segment and nearest point queries.</summary>
    private readonly GridBins g;
    /// <summary>Edges between faces: per face pair key, segments (welded vertex pairs).</summary>
    private readonly Dictionary<long, List<int>> seams = new();
    /// <summary>Welded vertices where three or more faces meet, with their faces.</summary>
    public readonly List<SurfaceCorner> Corners = new();

    public SurfaceIndex(Kernel.FeaSurface data) : this(FeaSurfaceData.From(data)) { }

    public SurfaceIndex(IFeaSurfaceData data)
    {
        double[] P = data.Positions;
        int[] I = data.Indices;
        var key = new Dictionary<(double, double, double), int>();
        var remap = new int[P.Length / 3];
        var vs = new List<double>();
        for (var i = 0; i < remap.Length; i++)
        {
            var x = P[i * 3];
            var y = P[i * 3 + 1];
            var z = P[i * 3 + 2];
            var k = (Nz(x), Nz(y), Nz(z));
            if (!key.TryGetValue(k, out var id))
            {
                id = vs.Count / 3;
                key[k] = id;
                vs.Add(x);
                vs.Add(y);
                vs.Add(z);
            }
            remap[i] = id;
        }
        V = vs.ToArray();
        // Triangles that collapse after welding have no area and carry nothing.
        var tris = new List<int>();
        var faces = new List<int>();
        var ntIn = Math.Min(I.Length, data.TriFace.Length * 3) / 3;
        for (var k = 0; k < ntIn; k++)
        {
            var a = remap[I[k * 3]];
            var b = remap[I[k * 3 + 1]];
            var c = remap[I[k * 3 + 2]];
            if (a == b || b == c || a == c) continue;
            tris.Add(a);
            tris.Add(b);
            tris.Add(c);
            faces.Add(data.TriFace[k]);
        }
        T = tris.ToArray();
        Face = faces.ToArray();
        Nt = Face.Length;
        var Vv = V;
        for (var i = 0; i < Vv.Length; i += 3)
        {
            for (var k = 0; k < 3; k++)
            {
                Min[k] = Math.Min(Min[k], Vv[i + k]);
                Max[k] = Math.Max(Max[k], Vv[i + k]);
            }
        }
        yz = BuildYz();
        g = BuildGrid();
        BuildSeams();
    }

    private static double Nz(double x) => x == 0 ? 0 : x;

    public double Diag => FeaMath.Hypot3(Max[0] - Min[0], Max[1] - Min[1], Max[2] - Min[2]);

    /// <summary>Area of each face (by index, up to the largest index present).</summary>
    public double[] FaceAreas()
    {
        var res = new List<double>();
        for (var k = 0; k < Nt; k++)
        {
            var f = Face[k];
            while (res.Count <= f) res.Add(0);
            res[f] += TriArea(k);
        }
        return res.ToArray();
    }

    public double TriArea(int k)
    {
        double[] Vv = V;
        var a = T[k * 3] * 3;
        var b = T[k * 3 + 1] * 3;
        var c = T[k * 3 + 2] * 3;
        var ux = Vv[b] - Vv[a];
        var uy = Vv[b + 1] - Vv[a + 1];
        var uz = Vv[b + 2] - Vv[a + 2];
        var wx = Vv[c] - Vv[a];
        var wy = Vv[c + 1] - Vv[a + 1];
        var wz = Vv[c + 2] - Vv[a + 2];
        return 0.5 * FeaMath.Hypot3(uy * wz - uz * wy, uz * wx - ux * wz, ux * wy - uy * wx);
    }

    /// <summary>Volume enclosed (divergence theorem; positive when the triangles face outward).</summary>
    public double Volume()
    {
        double[] Vv = V;
        int[] Tt = T;
        var s = 0.0;
        for (var k = 0; k < Nt; k++)
        {
            var a = Tt[k * 3] * 3;
            var b = Tt[k * 3 + 1] * 3;
            var c = Tt[k * 3 + 2] * 3;
            s += Vv[a] * (Vv[b + 1] * Vv[c + 2] - Vv[b + 2] * Vv[c + 1]) - Vv[a + 1] * (Vv[b] * Vv[c + 2] - Vv[b + 2] * Vv[c]) + Vv[a + 2] * (Vv[b] * Vv[c + 1] - Vv[b + 1] * Vv[c]);
        }
        return s / 6;
    }

    // ---------- rays along x ----------

    private YzBins BuildYz()
    {
        if (Nt == 0 || !double.IsFinite(Diag)) return new YzBins { Start = new int[1] };
        double[] Vv = V;
        int[] Tt = T;
        var area = (Max[1] - Min[1]) * (Max[2] - Min[2]);
        var c = Math.Max(Math.Sqrt(Math.Max(area, 1e-12) / Math.Max(1, Nt)) * 2, 1e-9);
        var ny = Math.Max(1, Math.Min(2048, Math.Ceiling((Max[1] - Min[1]) / c) + 1));
        var nz = Math.Max(1, Math.Min(2048, Math.Ceiling((Max[2] - Min[2]) / c) + 1));
        var cy = Math.Max((Max[1] - Min[1]) / ny, 1e-12);
        var cz = Math.Max((Max[2] - Min[2]) / nz, 1e-12);
        var cc = Math.Max(cy, cz);
        var y0 = Min[1];
        var z0 = Min[2];
        var nY = Math.Max(1, Math.Ceiling((Max[1] - y0) / cc) + 1);
        var nZ = Math.Max(1, Math.Ceiling((Max[2] - z0) / cc) + 1);
        int[] Range(int k)
        {
            var ya = double.PositiveInfinity;
            var yb = double.NegativeInfinity;
            var za = double.PositiveInfinity;
            var zb = double.NegativeInfinity;
            for (var q = 0; q < 3; q++)
            {
                var i = Tt[k * 3 + q] * 3;
                ya = Math.Min(ya, Vv[i + 1]);
                yb = Math.Max(yb, Vv[i + 1]);
                za = Math.Min(za, Vv[i + 2]);
                zb = Math.Max(zb, Vv[i + 2]);
            }
            return new[]
            {
                (int)Math.Max(0, Math.Floor((ya - y0) / cc)), (int)Math.Min(nY - 1, Math.Floor((yb - y0) / cc)),
                (int)Math.Max(0, Math.Floor((za - z0) / cc)), (int)Math.Min(nZ - 1, Math.Floor((zb - z0) / cc)),
            };
        }
        var count = new int[(int)(nY * nZ + 1)];
        for (var k = 0; k < Nt; k++)
        {
            var r = Range(k);
            for (var j = r[2]; j <= r[3]; j++)
                for (var i = r[0]; i <= r[1]; i++)
                    count[(int)(j * nY + i + 1)]++;
        }
        for (var i = 1; i < count.Length; i++) count[i] += count[i - 1];
        var fill = (int[])count.Clone();
        var items = new int[count[count.Length - 1]];
        for (var k = 0; k < Nt; k++)
        {
            var r = Range(k);
            for (var j = r[2]; j <= r[3]; j++)
                for (var i = r[0]; i <= r[1]; i++)
                    items[fill[(int)(j * nY + i)]++] = k;
        }
        return new YzBins { Y0 = y0, Z0 = z0, C = cc, Ny = (int)nY, Nz = (int)nZ, Start = count, Items = items };
    }

    /// <summary>
    /// Edge function of welded vertices a, b at point (y, z) in the (y, z) projection,
    /// evaluated with the end points in a fixed order so that both triangles on an edge agree.
    /// </summary>
    private double EdgeFn(int a, int b, double y, double z)
    {
        double[] Vv = V;
        if (a > b) return -EdgeFn(b, a, y, z);
        var ay = Vv[a * 3 + 1];
        var az = Vv[a * 3 + 2];
        var by = Vv[b * 3 + 1];
        var bz = Vv[b * 3 + 2];
        return (by - ay) * (z - az) - (bz - az) * (y - ay);
    }

    /// <summary>Whether an edge (a to b, the triangle on its left in (y, z)) owns points exactly on it.</summary>
    private bool Owns(int a, int b)
    {
        double[] Vv = V;
        var dy = Vv[b * 3 + 1] - Vv[a * 3 + 1];
        var dz = Vv[b * 3 + 2] - Vv[a * 3 + 2];
        return dz > 0 || (dz == 0 && dy < 0);
    }

    /// <summary>
    /// Where the line {(t, y, z)} crosses the boundary: x values in increasing
    /// order, with the triangle crossed. Triangles seen edge-on are not crossed.
    /// </summary>
    public (double[] X, int[] Tri) XCrossings(double y, double z)
    {
        YzBins gb = yz;
        var i = (int)Math.Floor((y - gb.Y0) / gb.C);
        var j = (int)Math.Floor((z - gb.Z0) / gb.C);
        var xs = new List<double>();
        var ts = new List<int>();
        if (i < 0 || j < 0 || i >= gb.Ny || j >= gb.Nz) return (xs.ToArray(), ts.ToArray());
        var cell = j * gb.Ny + i;
        int[] Tt = T;
        double[] Vv = V;
        for (var q = gb.Start[cell]; q < gb.Start[cell + 1]; q++)
        {
            var k = gb.Items[q];
            var a = Tt[k * 3];
            var b = Tt[k * 3 + 1];
            var c = Tt[k * 3 + 2];
            var o = EdgeFn(a, b, Vv[c * 3 + 1], Vv[c * 3 + 2]);
            if (o == EPS_AREA) continue;
            if (o < 0) { var s = b; b = c; c = s; o = -o; }
            var w0 = EdgeFn(b, c, y, z);
            var w1 = EdgeFn(c, a, y, z);
            var w2 = EdgeFn(a, b, y, z);
            if (w0 < 0 || w1 < 0 || w2 < 0) continue;
            if ((w0 == 0 && !Owns(b, c)) || (w1 == 0 && !Owns(c, a)) || (w2 == 0 && !Owns(a, b))) continue;
            var sSum = w0 + w1 + w2;
            if (!(sSum > 0)) continue;
            xs.Add((w0 * Vv[a * 3] + w1 * Vv[b * 3] + w2 * Vv[c * 3]) / sSum);
            ts.Add(k);
        }
        var order = Enumerable.Range(0, xs.Count).OrderBy(n => xs[n]).ToArray();
        return (order.Select(n => xs[n]).ToArray(), order.Select(n => ts[n]).ToArray());
    }

    /// <summary>Whether a point is inside the closed boundary.</summary>
    public bool Inside(double[] p)
    {
        var (x, _) = XCrossings(p[1], p[2]);
        var n = 0;
        foreach (var v in x) if (v > p[0]) n++;
        return (n & 1) == 1;
    }

    // ---------- 3D bins ----------

    private GridBins BuildGrid()
    {
        if (Nt == 0 || !double.IsFinite(Diag)) return new GridBins { Start = new int[1] };
        double[] Vv = V;
        int[] Tt = T;
        var ext = new[] { Max[0] - Min[0], Max[1] - Min[1], Max[2] - Min[2] };
        // About two triangles per occupied cell, bounded in total.
        var avgEdge = Math.Sqrt((FaceAreas().Sum() / Math.Max(1, Nt)) * 2);
        var c = Math.Max(avgEdge * 1.5, Math.Max(Diag / 400, 1e-9));
        while ((ext[0] / c + 1) * (ext[1] / c + 1) * (ext[2] / c + 1) > 8e6) c *= 1.5;
        var o = new[] { Min[0] - c * 0.5, Min[1] - c * 0.5, Min[2] - c * 0.5 };
        var n = new[]
        {
            (int)(Math.Ceiling(ext[0] / c) + 2), (int)(Math.Ceiling(ext[1] / c) + 2), (int)(Math.Ceiling(ext[2] / c) + 2),
        };
        int[] Range(int k)
        {
            var lo = new[] { double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity };
            var hi = new[] { double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity };
            for (var q = 0; q < 3; q++)
            {
                for (var d = 0; d < 3; d++)
                {
                    var v = Vv[Tt[k * 3 + q] * 3 + d];
                    lo[d] = Math.Min(lo[d], v);
                    hi[d] = Math.Max(hi[d], v);
                }
            }
            return new[]
            {
                (int)Math.Max(0, Math.Floor((lo[0] - o[0]) / c)), (int)Math.Min(n[0] - 1, Math.Floor((hi[0] - o[0]) / c)),
                (int)Math.Max(0, Math.Floor((lo[1] - o[1]) / c)), (int)Math.Min(n[1] - 1, Math.Floor((hi[1] - o[1]) / c)),
                (int)Math.Max(0, Math.Floor((lo[2] - o[2]) / c)), (int)Math.Min(n[2] - 1, Math.Floor((hi[2] - o[2]) / c)),
            };
        }
        var count = new int[n[0] * n[1] * n[2] + 1];
        for (var k = 0; k < Nt; k++)
        {
            var r = Range(k);
            for (var z = r[4]; z <= r[5]; z++)
                for (var y = r[2]; y <= r[3]; y++)
                    for (var x = r[0]; x <= r[1]; x++)
                        count[(z * n[1] + y) * n[0] + x + 1]++;
        }
        for (var i = 1; i < count.Length; i++) count[i] += count[i - 1];
        var fill = (int[])count.Clone();
        var items = new int[count[count.Length - 1]];
        for (var k = 0; k < Nt; k++)
        {
            var r = Range(k);
            for (var z = r[4]; z <= r[5]; z++)
                for (var y = r[2]; y <= r[3]; y++)
                    for (var x = r[0]; x <= r[1]; x++)
                        items[fill[(z * n[1] + y) * n[0] + x]++] = k;
        }
        return new GridBins { O = o, C = c, N = n, Start = count, Items = items };
    }

    /// <summary>Calls fn with each triangle whose bins meet the box (a triangle may come more than once).</summary>
    private void EachNear(double[] lo, double[] hi, Action<int> fn)
    {
        GridBins gb = g;
        var r = new int[6];
        for (var d = 0; d < 3; d++)
        {
            r[d * 2] = (int)Math.Max(0, Math.Floor((lo[d] - gb.O[d]) / gb.C));
            r[d * 2 + 1] = (int)Math.Min(gb.N[d] - 1, Math.Floor((hi[d] - gb.O[d]) / gb.C));
        }
        for (var z = r[4]; z <= r[5]; z++)
            for (var y = r[2]; y <= r[3]; y++)
                for (var x = r[0]; x <= r[1]; x++)
                {
                    var cell = (z * gb.N[1] + y) * gb.N[0] + x;
                    for (var q = gb.Start[cell]; q < gb.Start[cell + 1]; q++) fn(gb.Items[q]);
                }
    }

    /// <summary>
    /// Where the segment p-q crosses the boundary: the parameter t in (0, 1) and
    /// the triangle, the crossing nearest to p; null when none is found.
    /// </summary>
    public (double T, int Tri)? SegmentHit(double[] p, double[] q)
    {
        var lo = new[] { Math.Min(p[0], q[0]), Math.Min(p[1], q[1]), Math.Min(p[2], q[2]) };
        var hi = new[] { Math.Max(p[0], q[0]), Math.Max(p[1], q[1]), Math.Max(p[2], q[2]) };
        var dx = q[0] - p[0];
        var dy = q[1] - p[1];
        var dz = q[2] - p[2];
        double[] Vv = V;
        int[] Tt = T;
        (double T, int Tri)? best = null;
        EachNear(lo, hi, k =>
        {
            var a = Tt[k * 3] * 3;
            var b = Tt[k * 3 + 1] * 3;
            var c = Tt[k * 3 + 2] * 3;
            var e1x = Vv[b] - Vv[a];
            var e1y = Vv[b + 1] - Vv[a + 1];
            var e1z = Vv[b + 2] - Vv[a + 2];
            var e2x = Vv[c] - Vv[a];
            var e2y = Vv[c + 1] - Vv[a + 1];
            var e2z = Vv[c + 2] - Vv[a + 2];
            var px = dy * e2z - dz * e2y;
            var py = dz * e2x - dx * e2z;
            var pz = dx * e2y - dy * e2x;
            var det = e1x * px + e1y * py + e1z * pz;
            if (det == 0) return;
            var inv = 1 / det;
            var sx = p[0] - Vv[a];
            var sy = p[1] - Vv[a + 1];
            var sz = p[2] - Vv[a + 2];
            var u = (sx * px + sy * py + sz * pz) * inv;
            if (u < -1e-12 || u > 1 + 1e-12) return;
            var qx = sy * e1z - sz * e1y;
            var qy = sz * e1x - sx * e1z;
            var qz = sx * e1y - sy * e1x;
            var v = (dx * qx + dy * qy + dz * qz) * inv;
            if (v < -1e-12 || u + v > 1 + 1e-12) return;
            var t = (e2x * qx + e2y * qy + e2z * qz) * inv;
            if (t < 0 || t > 1) return;
            if (best is null || t < best.Value.T) best = (t, k);
        });
        return best;
    }

    /// <summary>Nearest point of triangle k to p.</summary>
    public double[] ClosestOnTri(int k, double[] p)
    {
        double[] Vv = V;
        int[] Tt = T;
        var a = Tt[k * 3] * 3;
        var b = Tt[k * 3 + 1] * 3;
        var c = Tt[k * 3 + 2] * 3;
        return ClosestOnTriangle(p, Vv[a], Vv[a + 1], Vv[a + 2], Vv[b], Vv[b + 1], Vv[b + 2], Vv[c], Vv[c + 1], Vv[c + 2]);
    }

    /// <summary>
    /// Nearest point on the boundary within radius r of p (on the given faces
    /// only, if any), or null when there is none that close.
    /// </summary>
    public ClosestHit? Closest(double[] p, double r, HashSet<int>? faces = null)
    {
        ClosestHit? best = null;
        var lim = r * r;
        EachNear(new[] { p[0] - r, p[1] - r, p[2] - r }, new[] { p[0] + r, p[1] + r, p[2] + r }, k =>
        {
            if (faces != null && !faces.Contains(Face[k])) return;
            var c = ClosestOnTri(k, p);
            var d2 = (c[0] - p[0]) * (c[0] - p[0]) + (c[1] - p[1]) * (c[1] - p[1]) + (c[2] - p[2]) * (c[2] - p[2]);
            if (d2 <= lim && (best is null || d2 < best.D2))
            {
                best = new ClosestHit { P = c, Tri = k, D2 = d2 };
                lim = d2;
            }
        });
        return best;
    }

    // ---------- face boundaries ----------

    private static long PairKey(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

    private static long EdgeKey(int a, int b, int nv) => Math.Min(a, b) * (long)nv + Math.Max(a, b);

    private void BuildSeams()
    {
        int[] Tt = T;
        var edgeFaces = new Dictionary<long, List<int>>();
        var edgeOrder = new List<long>();
        var nv = V.Length / 3;
        var vertFaces = new List<int>?[nv];
        for (var k = 0; k < Nt; k++)
        {
            for (var q = 0; q < 3; q++)
            {
                var a = Tt[k * 3 + q];
                var b = Tt[k * 3 + (q + 1) % 3];
                var key = EdgeKey(a, b, nv);
                if (!edgeFaces.TryGetValue(key, out var l))
                {
                    l = new List<int>();
                    edgeFaces[key] = l;
                    edgeOrder.Add(key);
                }
                l.Add(Face[k]);
                var vf = vertFaces[a] ??= new List<int>();
                if (!vf.Contains(Face[k])) vf.Add(Face[k]);
            }
        }
        foreach (var key in edgeOrder)
        {
            var fs = edgeFaces[key];
            var uniq = new List<int>();
            foreach (var f in fs) if (!uniq.Contains(f)) uniq.Add(f);
            if (uniq.Count < 2) continue;
            var a = (int)Math.Floor(key / (double)nv);
            var b = (int)(key - a * (long)nv);
            for (var i = 0; i < uniq.Count; i++)
                for (var j = i + 1; j < uniq.Count; j++)
                {
                    var pk = PairKey(uniq[i], uniq[j]);
                    if (!seams.TryGetValue(pk, out var l))
                    {
                        l = new List<int>();
                        seams[pk] = l;
                    }
                    l.Add(a);
                    l.Add(b);
                }
        }
        for (var v = 0; v < nv; v++)
        {
            var s = vertFaces[v];
            if (s != null && s.Count >= 3) Corners.Add(new SurfaceCorner { V = v, Faces = s.ToArray() });
        }
    }

    /// <summary>Whether faces a and b share an edge.</summary>
    public bool Adjacent(int a, int b) => seams.ContainsKey(PairKey(a, b));

    /// <summary>Nearest point on the edge between faces a and b (squared distance), or null if they do not meet.</summary>
    public SurfaceSeamPoint? ClosestOnSeam(int a, int b, double[] p)
    {
        if (!seams.TryGetValue(PairKey(a, b), out var segs)) return null;
        double[] Vv = V;
        double[]? best = null;
        var bd = double.PositiveInfinity;
        for (var i = 0; i < segs.Count; i += 2)
        {
            var s = segs[i] * 3;
            var e = segs[i + 1] * 3;
            var dx = Vv[e] - Vv[s];
            var dy = Vv[e + 1] - Vv[s + 1];
            var dz = Vv[e + 2] - Vv[s + 2];
            var l2 = dx * dx + dy * dy + dz * dz;
            var t = l2 > 0 ? ((p[0] - Vv[s]) * dx + (p[1] - Vv[s + 1]) * dy + (p[2] - Vv[s + 2]) * dz) / l2 : 0;
            t = Math.Max(0, Math.Min(1, t));
            var c = new[] { Vv[s] + dx * t, Vv[s + 1] + dy * t, Vv[s + 2] + dz * t };
            var d2 = (c[0] - p[0]) * (c[0] - p[0]) + (c[1] - p[1]) * (c[1] - p[1]) + (c[2] - p[2]) * (c[2] - p[2]);
            if (d2 < bd) { bd = d2; best = c; }
        }
        return best != null ? new SurfaceSeamPoint { P = best, D2 = bd } : null;
    }

    public double[] Vertex(int i) => new[] { V[i * 3], V[i * 3 + 1], V[i * 3 + 2] };

    /// <summary>Nearest point of triangle abc to p (Ericson, Real-Time Collision Detection 5.1.5).</summary>
    public static double[] ClosestOnTriangle(double[] p, double ax, double ay, double az, double bx, double by, double bz, double cx, double cy, double cz)
    {
        var abx = bx - ax;
        var aby = by - ay;
        var abz = bz - az;
        var acx = cx - ax;
        var acy = cy - ay;
        var acz = cz - az;
        var apx = p[0] - ax;
        var apy = p[1] - ay;
        var apz = p[2] - az;
        var d1 = abx * apx + aby * apy + abz * apz;
        var d2 = acx * apx + acy * apy + acz * apz;
        if (d1 <= 0 && d2 <= 0) return new[] { ax, ay, az };
        var bpx = p[0] - bx;
        var bpy = p[1] - by;
        var bpz = p[2] - bz;
        var d3 = abx * bpx + aby * bpy + abz * bpz;
        var d4 = acx * bpx + acy * bpy + acz * bpz;
        if (d3 >= 0 && d4 <= d3) return new[] { bx, by, bz };
        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
        {
            var v = d1 / (d1 - d3);
            return new[] { ax + abx * v, ay + aby * v, az + abz * v };
        }
        var cpx = p[0] - cx;
        var cpy = p[1] - cy;
        var cpz = p[2] - cz;
        var d5 = abx * cpx + aby * cpy + abz * cpz;
        var d6 = acx * cpx + acy * cpy + acz * cpz;
        if (d6 >= 0 && d5 <= d6) return new[] { cx, cy, cz };
        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0)
        {
            var w = d2 / (d2 - d6);
            return new[] { ax + acx * w, ay + acy * w, az + acz * w };
        }
        var va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
        {
            var w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
            return new[] { bx + (cx - bx) * w, by + (cy - by) * w, bz + (cz - bz) * w };
        }
        var denom = 1 / (va + vb + vc);
        var vv = vb * denom;
        var ww = vc * denom;
        return new[] { ax + abx * vv + acx * ww, ay + aby * vv + acy * ww, az + abz * vv + acz * ww };
    }
}
