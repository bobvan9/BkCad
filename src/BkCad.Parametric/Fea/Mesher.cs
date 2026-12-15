// Ported from reference/everything/src/parametric/src/fea/mesher.ts (AGPL-3.0-only).
// Volume mesher: 10-node tetrahedra filling the part.
//
// 1. Isosurface stuffing (after Labelle and Shewchuk, 2007): a body-centred
//    cubic lattice is laid over the part; lattice points are classified inside
//    or outside by exact ray crossing counts, lattice edges that cross the
//    boundary are cut where they cross it, lattice points close to a cut are
//    moved onto it ("warped"), and every lattice tetrahedron is clipped to the
//    part with fixed stencils. Quadrilaterals shared by neighbours are split
//    through their lowest numbered corner, so neighbours always agree.
// 2. Feature recovery: the stuffed boundary passes through the part's
//    surface but cuts across its edges and corners. Mesh vertices are moved
//    onto the corners and then onto the edges between faces, so that every
//    boundary triangle lies on one B-rep face (faces carrying loads and
//    fixtures are covered exactly). Moves that would spoil a tetrahedron are
//    refused.
// 3. Interior vertices are smoothed where that improves the worst element
//    around them.
// 4. Quadratic nodes are added at edge midpoints; those on the boundary are
//    put on the curved surface (or on the edge between two faces).
//
// The lattice is uniform: features thinner than about the element size are
// meshed coarsely or missed, which the volume check reports.

using System.Globalization;
using static BkCad.Parametric.Js;

namespace BkCad.Parametric.Fea;

public sealed class MeshOptions
{
    /// <summary>Target element size (lattice spacing), mm.</summary>
    public double Size { get; set; }
    /// <summary>Smallest size meshWalls may go down to when the walls are thin.</summary>
    public double Min { get; set; }
    public Action<string, double>? Progress { get; set; }
    /// <summary>Development: logs statistics after each stage.</summary>
    public Action<string>? Debug { get; set; }
}

public sealed class TetMesh
{
    /// <summary>xyz of every node: corner nodes first, then midside nodes.</summary>
    public double[] Nodes { get; set; } = Array.Empty<double>();
    /// <summary>Number of corner nodes.</summary>
    public int Corners { get; set; }
    /// <summary>10 nodes per element: corners 0-3, then midside nodes of edges 01, 12, 20, 03, 13, 23.</summary>
    public int[] Tets { get; set; } = Array.Empty<int>();
    /// <summary>6 nodes per boundary triangle: corners, then midside nodes of edges 01, 12, 20 (outward normal by the right hand rule).</summary>
    public int[] Tris { get; set; } = Array.Empty<int>();
    /// <summary>B-rep face of each boundary triangle.</summary>
    public int[] TriFace { get; set; } = Array.Empty<int>();
    public MeshStats Stats { get; set; } = new();
}

public sealed class MeshStats
{
    public double Size { get; set; }
    public int Nodes { get; set; }
    public int Elements { get; set; }
    /// <summary>Volume of the mesh and of the boundary it was made from (mm^3).</summary>
    public double Volume { get; set; }
    public double SurfaceVolume { get; set; }
    /// <summary>Mean ratio quality (1 regular, 0 flat): worst and average.</summary>
    public double MinQuality { get; set; }
    public double MeanQuality { get; set; }
    /// <summary>Smallest and largest dihedral angle of the corner tetrahedra (degrees).</summary>
    public double MinDihedral { get; set; }
    public double MaxDihedral { get; set; }
    /// <summary>Elements whose quadratic shape had to be straightened (their surface stays flat).</summary>
    public int Straightened { get; set; }
    /// <summary>Boundary triangles whose face could not be told from their corners.</summary>
    public int Unassigned { get; set; }
    /// <summary>Separate pieces of mesh.</summary>
    public int Pieces { get; set; }
}

public sealed class MeshError : Exception
{
    /// <summary>thin: the elements were too large for the part's walls (a finer mesh may work).</summary>
    public bool Thin { get; }

    public MeshError(string message, bool thin = false) : base(message)
    {
        Thin = thin;
    }
}

public sealed class LinearMesh
{
    public double[] P { get; set; } = Array.Empty<double>();
    public int[] Tets { get; set; } = Array.Empty<int>();
    public int Nn { get; set; }
    public int Nt { get; set; }
}

public static class Mesher
{
    private const double ALPHA_LONG = 0.24917;
    private const double ALPHA_SHORT = 0.41189;

    /// <summary>Edges of a 10-node tetrahedron (corner pairs), in midside node order.</summary>
    public static readonly (int A, int B)[] TET_EDGES = { (0, 1), (1, 2), (2, 0), (0, 3), (1, 3), (2, 3) };

    public static double TetVolume(IReadOnlyList<double> P, int a, int b, int c, int d)
    {
        var ax = P[a * 3];
        var ay = P[a * 3 + 1];
        var az = P[a * 3 + 2];
        var bx = P[b * 3] - ax;
        var by = P[b * 3 + 1] - ay;
        var bz = P[b * 3 + 2] - az;
        var cx = P[c * 3] - ax;
        var cy = P[c * 3 + 1] - ay;
        var cz = P[c * 3 + 2] - az;
        var dx = P[d * 3] - ax;
        var dy = P[d * 3 + 1] - ay;
        var dz = P[d * 3 + 2] - az;
        return (bx * (cy * dz - cz * dy) - by * (cx * dz - cz * dx) + bz * (cx * dy - cy * dx)) / 6;
    }

    /// <summary>Mean ratio quality of a tetrahedron: 1 for a regular one, 0 (or negative) for flat (inverted) ones.</summary>
    public static double TetQuality(IReadOnlyList<double> P, int a, int b, int c, int d)
    {
        var v = TetVolume(P, a, b, c, d);
        double L2(int i, int j) => (P[i * 3] - P[j * 3]) * (P[i * 3] - P[j * 3]) + (P[i * 3 + 1] - P[j * 3 + 1]) * (P[i * 3 + 1] - P[j * 3 + 1]) + (P[i * 3 + 2] - P[j * 3 + 2]) * (P[i * 3 + 2] - P[j * 3 + 2]);
        var s = L2(a, b) + L2(a, c) + L2(a, d) + L2(b, c) + L2(b, d) + L2(c, d);
        if (!(s > 0)) return 0;
        return 12 * Math.Sign(v) * Math.Cbrt(9 * v * v) / s;
    }

    private static double[] Dihedrals(double[] P, int[] n)
    {
        double[] Point(int i) => new[] { P[n[i] * 3], P[n[i] * 3 + 1], P[n[i] * 3 + 2] };
        double[] Sub(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
        double[] Cross(double[] a, double[] b) => new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
        var res = new List<double>();
        foreach (var (i, j) in TET_EDGES)
        {
            int k = -1, l = -1;
            for (var q = 0; q < 4; q++)
            {
                if (q == i || q == j) continue;
                if (k < 0) k = q; else l = q;
            }
            var e = Sub(Point(j), Point(i));
            var n1 = Cross(e, Sub(Point(k), Point(i)));
            var n2 = Cross(e, Sub(Point(l), Point(i)));
            var den = FeaMath.Hypot3(n1[0], n1[1], n1[2]) * FeaMath.Hypot3(n2[0], n2[1], n2[2]);
            if (den == 0 || double.IsNaN(den)) den = 1;
            var c = (n1[0] * n2[0] + n1[1] * n2[1] + n1[2] * n2[2]) / den;
            res.Add(Math.Acos(Math.Max(-1, Math.Min(1, c))) * 180 / Math.PI);
        }
        return res.ToArray();
    }

    /// <summary>
    /// Unknowns a part may be solved with: about 2 GB at the peak in the browser's worker and 20 s (measured:
    /// 961k unknowns, 2.4 GB, 21 s; 2.1M took 4.3 GB). Finer meshes are not offered.
    /// </summary>
    public const int MAX_DOFS = 1_000_000;

    /// <summary>Default element size for a part: fine enough for its walls, bounded so the problem stays solvable in a browser.</summary>
    public static double DefaultElementSize(double volume, double area, double diag)
    {
        // 2V/A is the thickness of a plate (and a third of a cube's side).
        var wall = area > 0 ? 2 * volume / area : diag / 10;
        var h = Math.Min(diag / 25, wall / 1.5);
        // Keep the default near 150k unknowns.
        var floor = Math.Cbrt(Math.Max(volume, 1e-9) / 2300);
        // Thin walls (a plate, sheet metal): a solid mesh needs elements no thicker than the walls, as many as that
        // takes (up to the most a browser can solve).
        if (floor > wall) floor = Math.Max(wall, SizeForDofs(volume, area, MAX_DOFS));
        return Math.Max(h, Math.Max(floor, diag / 400));
    }

    /// <summary>Largest element size that still meshes the part's walls (about their thickness).</summary>
    public static double MaxElementSize(double volume, double area, double diag)
    {
        var wall = area > 0 ? 2 * volume / area : diag / 10;
        return Math.Max(wall, DefaultElementSize(volume, area, diag));
    }

    /// <summary>Smallest element size offered: no more than about MAX_DOFS unknowns (nor larger than the default).</summary>
    public static double MinElementSize(double volume, double area, double diag)
        => Math.Min(DefaultElementSize(volume, area, diag), SizeForDofs(volume, area, MAX_DOFS));

    /// <summary>
    /// Estimated degrees of freedom of a mesh of the given element size: a part of the volume and a part of the
    /// surface (the elements cut at the boundary), fitted to meshes of a cube, a bracket and a 1.5 mm plate (within 3%).
    /// </summary>
    public static double EstimateDofs(double volume, double size, double area = 0)
        => Math.Round(47.3 * volume / (size * size * size) + 20.9 * area / (size * size));

    /// <summary>Element size whose mesh has about `dofs` degrees of freedom (see estimateDofs).</summary>
    public static double SizeForDofs(double volume, double area, double dofs)
    {
        var V = Math.Max(volume, 1e-9);
        var A = Math.Max(area, 0);
        var lo = Math.Cbrt(47.3 * V / dofs);
        var hi = 2 * (lo + Math.Sqrt(20.9 * A / dofs));
        for (var i = 0; i < 60; i++)
        {
            var m = (lo + hi) / 2;
            if (EstimateDofs(V, m, A) > dofs) lo = m; else hi = m;
        }
        return hi;
    }

    /// <summary>
    /// Meshes at the element size asked for or, where the part's walls are thinner than that, at the largest
    /// size down to `min` (in steps of 1.25) that meshes them; the mesh's stats give the size used.
    /// </summary>
    public static TetMesh MeshWalls(SurfaceIndex surf, MeshOptions opts)
    {
        var size = opts.Size;
        while (true)
        {
            try
            {
                return MeshSolid(surf, new MeshOptions { Size = size, Min = opts.Min, Progress = opts.Progress, Debug = opts.Debug });
            }
            catch (MeshError e)
            {
                if (!e.Thin) throw;
                if (size <= opts.Min * 1.001)
                {
                    const string tail = " Choose a finer mesh.";
                    var msg = e.Message.EndsWith(tail) ? e.Message[..^tail.Length] : e.Message;
                    throw new MeshError($"{msg} Elements small enough for those walls would make more unknowns than a browser can solve.", true);
                }
            }
            size = Math.Max(opts.Min, size / 1.25);
        }
    }

    public static TetMesh MeshSolid(SurfaceIndex surf, MeshOptions opts)
    {
        var h = opts.Size;
        Action<string, double> progress = opts.Progress ?? ((_, _) => { });
        if (!(h > 0) || surf.Nt == 0) throw new MeshError("The part has no solid to mesh.");
        var ext = new[] { surf.Max[0] - surf.Min[0], surf.Max[1] - surf.Min[1], surf.Max[2] - surf.Min[2] };
        // Lattice origin a cell and an odd fraction outside the part: no lattice point lands exactly on a flat face.
        var frac = new[] { 0.1374, 0.2653, 0.3917 };
        var o = new[] { surf.Min[0] - h * (1 + frac[0]), surf.Min[1] - h * (1 + frac[1]), surf.Min[2] - h * (1 + frac[2]) };
        var nd = new double[3];
        for (var d = 0; d < 3; d++) nd[d] = Math.Ceiling((ext[d] + 2 * h) / h) + 1;
        var nx = (int)nd[0];
        var ny = (int)nd[1];
        var nz = (int)nd[2];
        var nbD = ((double)nx + 1) * (ny + 1) * (nz + 1);
        var nrD = (double)nx * ny * nz;
        if (nbD + nrD > 60e6) throw new MeshError("The elements are too small for this part. Choose a coarser mesh.");
        var NB = (int)nbD;
        var NV = NB + (int)nrD;
        int bId(int i, int j, int k) => i + (nx + 1) * (j + (ny + 1) * k);
        int rId(int i, int j, int k) => NB + i + nx * (j + ny * k);
        double[] latticePos(int v, double[] @out)
        {
            if (v < NB)
            {
                var i = v % (nx + 1);
                var r = (v - i) / (nx + 1);
                var j = r % (ny + 1);
                var k = (r - j) / (ny + 1);
                @out[0] = o[0] + i * h; @out[1] = o[1] + j * h; @out[2] = o[2] + k * h;
            }
            else
            {
                var w = v - NB;
                var i = w % nx;
                var r = (w - i) / nx;
                var j = r % ny;
                var k = (r - j) / ny;
                @out[0] = o[0] + (i + 0.5) * h; @out[1] = o[1] + (j + 0.5) * h; @out[2] = o[2] + (k + 0.5) * h;
            }
            return @out;
        }

        // ---- classify lattice points ----
        progress("Classifying lattice points", 0);
        var sign = new sbyte[NV];
        Array.Fill(sign, (sbyte)-1);
        void scan(Func<int, int, (double Y, double Z)> yz, int count, Func<int, double> xAt, Func<int, int, int, int> id, int nj, int nk)
        {
            for (var k = 0; k < nk; k++)
            {
                for (var j = 0; j < nj; j++)
                {
                    var (y, z) = yz(j, k);
                    var (x, _) = surf.XCrossings(y, z);
                    if (x.Length == 0) continue;
                    // Points before the first crossing are outside; each crossing flips.
                    var c = 0;
                    for (var i = 0; i < count; i++)
                    {
                        var xi = xAt(i);
                        while (c < x.Length && x[c] <= xi) c++;
                        if ((c & 1) != 0) sign[id(i, j, k)] = 1;
                    }
                }
            }
        }
        scan((j, k) => (o[1] + j * h, o[2] + k * h), nx + 1, i => o[0] + i * h, bId, ny + 1, nz + 1);
        scan((j, k) => (o[1] + (j + 0.5) * h, o[2] + (k + 0.5) * h), nx, i => o[0] + (i + 0.5) * h, rId, ny, nz);

        // ---- neighbours of a lattice point: [vertex, long edge?] ----
        int neighbours(int v, int[] @out)
        {
            var m = 0;
            if (v < NB)
            {
                var i = v % (nx + 1);
                var r = (v - i) / (nx + 1);
                var j = r % (ny + 1);
                var k = (r - j) / (ny + 1);
                if (i > 0) @out[m++] = bId(i - 1, j, k);
                if (i < nx) @out[m++] = bId(i + 1, j, k);
                if (j > 0) @out[m++] = bId(i, j - 1, k);
                if (j < ny) @out[m++] = bId(i, j + 1, k);
                if (k > 0) @out[m++] = bId(i, j, k - 1);
                if (k < nz) @out[m++] = bId(i, j, k + 1);
                var longEdge = m;
                for (var c = 0; c < 8; c++)
                {
                    var a = i - 1 + (c & 1);
                    var b = j - 1 + ((c >> 1) & 1);
                    var dd = k - 1 + ((c >> 2) & 1);
                    if (a >= 0 && b >= 0 && dd >= 0 && a < nx && b < ny && dd < nz) @out[m++] = rId(a, b, dd);
                }
                return m * 16 + longEdge;
            }
            {
                var w = v - NB;
                var i = w % nx;
                var r = (w - i) / nx;
                var j = r % ny;
                var k = (r - j) / ny;
                if (i > 0) @out[m++] = rId(i - 1, j, k);
                if (i < nx - 1) @out[m++] = rId(i + 1, j, k);
                if (j > 0) @out[m++] = rId(i, j - 1, k);
                if (j < ny - 1) @out[m++] = rId(i, j + 1, k);
                if (k > 0) @out[m++] = rId(i, j, k - 1);
                if (k < nz - 1) @out[m++] = rId(i, j, k + 1);
                var longEdge = m;
                for (var c = 0; c < 8; c++) @out[m++] = bId(i + (c & 1), j + ((c >> 1) & 1), k + ((c >> 2) & 1));
                return m * 16 + longEdge;
            }
        }

        long ekey(int a, int b) => a < b ? (long)a * NV + b : (long)b * NV + a;

        // ---- cut points ----
        progress("Cutting the lattice", 0.15);
        var cutIndex = new Dictionary<long, int>();
        var cutKeyOrder = new List<long>();
        var cutPos = new List<double>();
        var cutTri = new List<int>();
        var nb = new int[14];
        var pa = new double[3];
        var pb = new double[3];
        for (var v = 0; v < NV; v++)
        {
            if (sign[v] != 1) continue;
            var m = neighbours(v, nb) >> 4;
            latticePos(v, pa);
            for (var q = 0; q < m; q++)
            {
                var w = nb[q];
                if (sign[w] != -1) continue;
                latticePos(w, pb);
                var hit = surf.SegmentHit(pa, pb);
                double[] p;
                int tri;
                if (hit != null)
                {
                    var t = hit.Value.T;
                    p = new[] { pa[0] + (pb[0] - pa[0]) * t, pa[1] + (pb[1] - pa[1]) * t, pa[2] + (pb[2] - pa[2]) * t };
                    tri = hit.Value.Tri;
                }
                else
                {
                    // A crossing too close to a triangle edge for the segment test: the nearest boundary point to the edge's middle.
                    var midP = new[] { (pa[0] + pb[0]) / 2, (pa[1] + pb[1]) / 2, (pa[2] + pb[2]) / 2 };
                    var c = surf.Closest(midP, h * 2);
                    if (c == null) { p = midP; tri = -1; }
                    else
                    {
                        var dx = pb[0] - pa[0];
                        var dy = pb[1] - pa[1];
                        var dz = pb[2] - pa[2];
                        var t = Math.Max(0.05, Math.Min(0.95, ((c.P[0] - pa[0]) * dx + (c.P[1] - pa[1]) * dy + (c.P[2] - pa[2]) * dz) / (dx * dx + dy * dy + dz * dz)));
                        p = new[] { pa[0] + dx * t, pa[1] + dy * t, pa[2] + dz * t };
                        tri = c.Tri;
                    }
                }
                var key = ekey(v, w);
                cutIndex[key] = cutTri.Count;
                cutKeyOrder.Add(key);
                cutPos.Add(p[0]);
                cutPos.Add(p[1]);
                cutPos.Add(p[2]);
                cutTri.Add(tri);
            }
        }

        // ---- warp lattice points onto cuts close to them ----
        progress("Warping", 0.3);
        var warped = new Dictionary<int, (double[] P, int Tri)>();
        var candidates = new HashSet<int>();
        foreach (var k in cutKeyOrder)
        {
            var a = (int)(k / NV);
            candidates.Add(a);
            candidates.Add((int)(k - a * (long)NV));
        }
        foreach (var v in candidates.OrderBy(a => a))
        {
            var meta = neighbours(v, nb);
            var m = meta >> 4;
            var longEdge = meta & 15;
            latticePos(v, pa);
            var best = -1;
            var bd = double.PositiveInfinity;
            for (var q = 0; q < m; q++)
            {
                if (!cutIndex.TryGetValue(ekey(v, nb[q]), out var ci)) continue;
                latticePos(nb[q], pb);
                var L = FeaMath.Hypot3(pb[0] - pa[0], pb[1] - pa[1], pb[2] - pa[2]);
                var d = FeaMath.Hypot3(cutPos[ci * 3] - pa[0], cutPos[ci * 3 + 1] - pa[1], cutPos[ci * 3 + 2] - pa[2]);
                if (d < (q < longEdge ? ALPHA_LONG : ALPHA_SHORT) * L && d < bd) { bd = d; best = ci; }
            }
            if (best < 0) continue;
            warped[v] = (new[] { cutPos[best * 3], cutPos[best * 3 + 1], cutPos[best * 3 + 2] }, cutTri[best]);
            sign[v] = 0;
            for (var q = 0; q < m; q++) cutIndex.Remove(ekey(v, nb[q]));
        }

        // ---- stuff the lattice tetrahedra ----
        progress("Filling", 0.4);
        // Node references: lattice points (< NV), cut points (NV + cut), Steiner points (NV + cuts + s).
        var NC = cutTri.Count;
        var steiner = new List<double>();
        var @out = new List<int>();
        var coned = 0;
        void refPos(int r, double[] dst, int at)
        {
            if (r < NV)
            {
                if (warped.TryGetValue(r, out var w)) { dst[at] = w.P[0]; dst[at + 1] = w.P[1]; dst[at + 2] = w.P[2]; return; }
                latticePos(r, pa);
                dst[at] = pa[0]; dst[at + 1] = pa[1]; dst[at + 2] = pa[2];
            }
            else if (r < NV + NC)
            {
                var c = r - NV;
                dst[at] = cutPos[c * 3]; dst[at + 1] = cutPos[c * 3 + 1]; dst[at + 2] = cutPos[c * 3 + 2];
            }
            else
            {
                var s = r - NV - NC;
                dst[at] = steiner[s * 3]; dst[at + 1] = steiner[s * 3 + 1]; dst[at + 2] = steiner[s * 3 + 2];
            }
        }
        var tmp = new double[12];
        double vol4(int a, int b, int c, int d)
        {
            refPos(a, tmp, 0); refPos(b, tmp, 3); refPos(c, tmp, 6); refPos(d, tmp, 9);
            return TetVolume(tmp, 0, 1, 2, 3);
        }
        int cut(int p, int m)
        {
            if (!cutIndex.TryGetValue(ekey(p, m), out var c)) throw new MeshError("The mesher lost a boundary crossing.");
            return NV + c;
        }
        // Emits sub-tetrahedra of one convex piece; they must all have one orientation, else the piece is coned from its centroid.
        void emit(List<int[]> tets, List<int[]>? faces)
        {
            var vols = new double[tets.Count];
            for (var i = 0; i < tets.Count; i++) vols[i] = vol4(tets[i][0], tets[i][1], tets[i][2], tets[i][3]);
            var scale = vols.Length > 0 ? vols.Select(Math.Abs).Max() : double.NegativeInfinity;
            var pos = vols.All(v => v > 1e-9 * scale);
            var neg = vols.All(v => v < -1e-9 * scale);
            if (pos || neg || faces == null)
            {
                for (var i = 0; i < tets.Count; i++)
                {
                    var t = tets[i];
                    if (vols[i] < 0) @out.AddRange(new[] { t[0], t[2], t[1], t[3] });
                    else if (vols[i] > 0) @out.AddRange(new[] { t[0], t[1], t[2], t[3] });
                }
                return;
            }
            // Cone the faces from the centroid of the piece's corners.
            var corners = new List<int>();
            foreach (var f in faces) foreach (var r0 in f) if (!corners.Contains(r0)) corners.Add(r0);
            var c = new double[3];
            foreach (var r0 in corners) { refPos(r0, tmp, 0); c[0] += tmp[0]; c[1] += tmp[1]; c[2] += tmp[2]; }
            var s = NV + NC + steiner.Count / 3;
            steiner.Add(c[0] / corners.Count);
            steiner.Add(c[1] / corners.Count);
            steiner.Add(c[2] / corners.Count);
            var cone = faces.Select(f => new[] { f[0], f[1], f[2], s }).ToList();
            var cv = cone.Select(t => vol4(t[0], t[1], t[2], t[3])).ToArray();
            coned++;
            for (var i = 0; i < cone.Count; i++)
            {
                var t = cone[i];
                if (cv[i] < 0) @out.AddRange(new[] { t[0], t[2], t[1], t[3] });
                else if (cv[i] > 0) @out.AddRange(new[] { t[0], t[1], t[2], t[3] });
            }
        }
        // A quadrilateral (cyclic) as two triangles split through its lowest reference.
        int[][] quad(int[] q)
        {
            var mi = 0;
            for (var i = 1; i < q.Length; i++) if (q[i] < q[mi]) mi = i;
            return mi % 2 == 0
                ? new[] { new[] { q[0], q[1], q[2] }, new[] { q[0], q[2], q[3] } }
                : new[] { new[] { q[1], q[2], q[3] }, new[] { q[1], q[3], q[0] } };
        }
        void prism(int a, int b, int c, int d, int e, int f)
        {
            // Rotate and turn over until the lowest reference is a (Dompierre et al. 1999).
            var P = new[] { a, b, c, d, e, f };
            var mi = 0;
            for (var i = 1; i < 6; i++) if (P[i] < P[mi]) mi = i;
            if (mi >= 3) P = new[] { P[3], P[4], P[5], P[0], P[1], P[2] };
            var r = mi % 3;
            P = new[] { P[r], P[(r + 1) % 3], P[(r + 2) % 3], P[3 + r], P[3 + (r + 1) % 3], P[3 + (r + 2) % 3] };
            int A = P[0], B = P[1], C = P[2], D = P[3], E = P[4], F = P[5];
            var tets = Math.Min(B, F) < Math.Min(C, E)
                ? new List<int[]> { new[] { A, B, C, F }, new[] { A, B, F, E }, new[] { A, E, F, D } }
                : new List<int[]> { new[] { A, B, C, E }, new[] { A, E, C, F }, new[] { A, E, F, D } };
            var faces = new List<int[]> { new[] { A, B, C }, new[] { D, E, F } };
            faces.AddRange(quad(new[] { A, B, E, D }));
            faces.AddRange(quad(new[] { B, C, F, E }));
            faces.AddRange(quad(new[] { C, A, D, F }));
            emit(tets, faces);
        }
        void pyramid(int[] q, int apex)
        {
            var bq = quad(q);
            var tets = bq.Select(t => new[] { t[0], t[1], t[2], apex }).ToList();
            var faces = new List<int[]>(bq)
            {
                new[] { q[0], q[1], apex }, new[] { q[1], q[2], apex }, new[] { q[2], q[3], apex }, new[] { q[3], q[0], apex },
            };
            emit(tets, faces);
        }
        var centroid = new double[3];
        void stuff(int[] t)
        {
            var P = new List<int>();
            var Z = new List<int>();
            var M = new List<int>();
            foreach (var v in t)
            {
                if (sign[v] > 0) P.Add(v);
                else if (sign[v] < 0) M.Add(v);
                else Z.Add(v);
            }
            if (P.Count == 0)
            {
                if (Z.Count != 4) return;
                // Four boundary points: inside if its middle is.
                centroid[0] = centroid[1] = centroid[2] = 0;
                foreach (var v in t) { refPos(v, tmp, 0); centroid[0] += tmp[0] / 4; centroid[1] += tmp[1] / 4; centroid[2] += tmp[2] / 4; }
                if (surf.Inside(centroid)) emit(new List<int[]> { t }, null);
                return;
            }
            if (M.Count == 0) { emit(new List<int[]> { t }, null); return; }
            if (P.Count == 1)
            {
                var p = P[0];
                if (M.Count == 3) emit(new List<int[]> { new[] { p, cut(p, M[0]), cut(p, M[1]), cut(p, M[2]) } }, null);
                else if (M.Count == 2) emit(new List<int[]> { new[] { p, Z[0], cut(p, M[0]), cut(p, M[1]) } }, null);
                else emit(new List<int[]> { new[] { p, Z[0], Z[1], cut(p, M[0]) } }, null);
            }
            else if (P.Count == 2)
            {
                int p0 = P[0], p1 = P[1];
                if (M.Count == 2) prism(p0, cut(p0, M[0]), cut(p0, M[1]), p1, cut(p1, M[0]), cut(p1, M[1]));
                else pyramid(new[] { p0, p1, cut(p1, M[0]), cut(p0, M[0]) }, Z[0]);
            }
            else
            {
                var m = M[0];
                prism(P[0], P[1], P[2], cut(P[0], m), cut(P[1], m), cut(P[2], m));
            }
        }
        var four = new int[4];
        int[][] cells = { new[] { 0, 0 }, new[] { -1, 0 }, new[] { -1, -1 }, new[] { 0, -1 } };
        for (var d = 0; d < 3; d++)
        {
            var d1 = (d + 1) % 3;
            var d2 = (d + 2) % 3;
            var lim = new[] { nx, ny, nz };
            for (var k = 0; k <= nz; k++)
                for (var j = 0; j <= ny; j++)
                    for (var i = 0; i <= nx; i++)
                    {
                        var idx = new[] { i, j, k };
                        if (idx[d] >= lim[d]) continue;
                        var b0 = bId(i, j, k);
                        var e = new[] { i, j, k };
                        e[d]++;
                        var b1 = bId(e[0], e[1], e[2]);
                        var r = new List<int>();
                        foreach (var cell in cells)
                        {
                            var c = new[] { i, j, k };
                            c[d1] += cell[0];
                            c[d2] += cell[1];
                            if (c[0] < 0 || c[1] < 0 || c[2] < 0 || c[0] >= nx || c[1] >= ny || c[2] >= nz) break;
                            r.Add(rId(c[0], c[1], c[2]));
                        }
                        if (r.Count < 4) continue;
                        if (sign[b0] < 0 && sign[b1] < 0 && r.All(v => sign[v] < 0)) continue;
                        for (var q = 0; q < 4; q++)
                        {
                            four[0] = b0;
                            four[1] = b1;
                            four[2] = r[q];
                            four[3] = r[(q + 1) % 4];
                            stuff(four);
                        }
                    }
        }
        if (@out.Count == 0) throw new MeshError("The mesh is empty: the elements are too large for this part. Choose a finer mesh.", true);

        // ---- compact the nodes ----
        progress("Recovering edges", 0.55);
        var refMap = new Dictionary<int, int>();
        var tets = new int[@out.Count];
        var posList = new List<double>();
        var triOf = new List<int>();
        for (var q = 0; q < @out.Count; q++)
        {
            var r = @out[q];
            if (!refMap.TryGetValue(r, out var id))
            {
                id = triOf.Count;
                refMap[r] = id;
                refPos(r, tmp, 0);
                posList.Add(tmp[0]);
                posList.Add(tmp[1]);
                posList.Add(tmp[2]);
                triOf.Add(r < NV ? (warped.TryGetValue(r, out var ww) ? ww.Tri : -1) : r < NV + NC ? cutTri[r - NV] : -1);
            }
            tets[q] = id;
        }
        var W = new WorkMesh(posList, tets.ToList(), h);
        void qstat(string label)
        {
            if (opts.Debug == null) return;
            var mq = double.PositiveInfinity;
            var bad = 0;
            for (var t = 0; t < W.Nt; t++) { var q = W.Quality(t); mq = Math.Min(mq, q); if (q < 0.2) bad++; }
            opts.Debug($"{label}: min quality {mq.ToString("F3", CultureInfo.InvariantCulture)}, below 0.2: {bad} of {W.Nt}, coned {coned}, nodes {W.Nn}");
        }
        qstat("stuffed");
        {
            var bt = BoundaryOf(W.Typed());
            foreach (var v in bt) W.OnB[v] = 1;
        }
        // Labels: the faces a boundary vertex is on.
        for (var v = 0; v < W.Nn; v++)
        {
            if (W.OnB[v] == 0) continue;
            if (triOf[v] >= 0) { W.Labels[v] = new List<int> { surf.Face[triOf[v]] }; continue; }
            var c = surf.Closest(W.Pos(v), h);
            W.Labels[v] = c != null ? new List<int> { surf.Face[c.Tri] } : new List<int>();
        }

        // ---- corners ----
        var bverts = new List<int>();
        for (var v = 0; v < W.Nn; v++) if (W.OnB[v] != 0) bverts.Add(v);
        var vgrid = new PointGrid(W.P, bverts, h);
        foreach (var c in surf.Corners)
        {
            var cp = surf.Vertex(c.V);
            var near = vgrid.Near(cp, h * 0.9)
                .Where(v => W.Locked[v] == 0 && W.Labels[v].Any(f => c.Faces.Contains(f)))
                .OrderBy(v => Dist2(W.P, v, cp))
                .ToList();
            foreach (var v in near.Take(4))
            {
                if (W.Move(v, cp, 0.1)) { W.Locked[v] = 1; W.Labels[v] = c.Faces.ToList(); break; }
            }
        }

        // ---- edges between faces ----
        bool disjoint(List<int> a, List<int> b) => !a.Any(x => b.Contains(x));
        // Faces a, b of two vertices' labels that meet along an edge of the part.
        (int A, int B)? seamOf(int u, int w)
        {
            foreach (var fa in W.Labels[u])
                foreach (var fb in W.Labels[w])
                    if (fa >= 0 && fb >= 0 && fa != fb && surf.Adjacent(fa, fb)) return (fa, fb);
            return null;
        }
        var lastEdges = double.PositiveInfinity;
        for (var pass = 0; pass < 6; pass++)
        {
            var edges = new List<(int U, int W, int A, int B, double D2)>();
            ForBoundaryEdges(BoundaryOf(W.Typed()), (u, w) =>
            {
                if (!disjoint(W.Labels[u], W.Labels[w])) return;
                var s = seamOf(u, w);
                if (s == null) return;
                var m = new[] { (W.P[u * 3] + W.P[w * 3]) / 2, (W.P[u * 3 + 1] + W.P[w * 3 + 1]) / 2, (W.P[u * 3 + 2] + W.P[w * 3 + 2]) / 2 };
                var q = surf.ClosestOnSeam(s.Value.A, s.Value.B, m);
                if (q != null && q.D2 < h * h) edges.Add((u, w, s.Value.A, s.Value.B, q.D2));
            });
            if (edges.Count == 0) break;
            // No fewer crossings than the last pass (moves refused, splits making new ones): more passes would only
            // split and squash elements (slivers of quality 0.01 on a coarse bracket), so stop.
            if (edges.Count >= lastEdges) break;
            lastEdges = edges.Count;
            var sortedEdges = edges.OrderBy(e => e.D2).ToList();
            int moved = 0, split = 0, refused = 0;
            foreach (var e in sortedEdges)
            {
                var (u, w, a, b) = (e.U, e.W, e.A, e.B);
                // Still a crossing edge (an earlier move may have settled it)?
                if (!disjoint(W.Labels[u], W.Labels[w]) || !W.HasEdge(u, w)) continue;
                // Move the end nearer the seam onto it, else the other end.
                var ends = new[] { u, w }
                    .Where(v => W.Locked[v] == 0)
                    .Select(v => (V: v, Q: surf.ClosestOnSeam(a, b, W.Pos(v))))
                    .Where(x => x.Q != null && x.Q.D2 < h * h)
                    .OrderBy(x => x.Q!.D2)
                    .ToList();
                var done = false;
                foreach (var x in ends)
                {
                    if (W.Move(x.V, x.Q!.P, 0.12)) { W.Locked[x.V] = 1; W.Labels[x.V] = new List<int> { a, b }; moved++; done = true; break; }
                }
                if (done) continue;
                // Neither end can go: split the edge and put the new vertex on the seam.
                var midP = new[] { (W.P[u * 3] + W.P[w * 3]) / 2, (W.P[u * 3 + 1] + W.P[w * 3 + 1]) / 2, (W.P[u * 3 + 2] + W.P[w * 3 + 2]) / 2 };
                var q = surf.ClosestOnSeam(a, b, midP);
                if (q == null) continue;
                var x2 = W.Split(u, w);
                W.OnB[x2] = 1;
                if (W.Move(x2, q.P, 0.05)) { W.Locked[x2] = 1; W.Labels[x2] = new List<int> { a, b }; split++; continue; }
                // Partly there is still better than across the corner.
                var half = new[] { (midP[0] + q.P[0]) / 2, (midP[1] + q.P[1]) / 2, (midP[2] + q.P[2]) / 2 };
                W.Move(x2, half, 0.05);
                var c = surf.Closest(W.Pos(x2), h, new HashSet<int> { a, b });
                W.Labels[x2] = c != null ? new List<int> { surf.Face[c.Tri] } : new List<int> { a };
                refused++;
            }
            opts.Debug?.Invoke($"pass {pass}: {edges.Count} crossing edges, {moved} moved, {split} split, {refused} left");
            if (moved == 0 && split == 0) break;
        }

        qstat("snapped");
        if (opts.Debug != null)
        {
            var open = 0;
            ForBoundaryEdges(BoundaryOf(W.Typed()), (u, w) => { if (disjoint(W.Labels[u], W.Labels[w])) open++; });
            opts.Debug($"crossing edges left: {open}");
        }
        // ---- smooth interior vertices ----
        progress("Improving elements", 0.65);
        W.Smooth(4);
        qstat("smoothed");

        // Elements that ended up flat are dropped.
        var ideal = h * h * h / 12;
        var lin = W.Typed();
        var P = lin.P;
        var nn = lin.Nn;
        var labels = W.Labels;
        var keep = new List<int>();
        for (var t = 0; t < lin.Nt; t++)
            if (TetVolume(P, lin.Tets[t * 4], lin.Tets[t * 4 + 1], lin.Tets[t * 4 + 2], lin.Tets[t * 4 + 3]) > 1e-9 * ideal) keep.Add(t);
        var T4 = lin.Tets;
        if (keep.Count < lin.Nt)
        {
            T4 = new int[keep.Count * 4];
            for (var i = 0; i < keep.Count; i++)
            {
                var t = keep[i];
                Array.Copy(lin.Tets, t * 4, T4, i * 4, 4);
            }
        }
        var bnd = BoundaryOf(new LinearMesh { P = P, Tets = T4, Nn = nn, Nt = T4.Length / 4 });
        var NT = T4.Length / 4;

        // ---- faces of boundary triangles ----
        var B = bnd;
        var nb3 = B.Length / 3;
        var triFace = new int[nb3];
        Array.Fill(triFace, -1);
        var unassigned = 0;
        for (var f = 0; f < nb3; f++)
        {
            var a = B[f * 3];
            var b = B[f * 3 + 1];
            var c = B[f * 3 + 2];
            foreach (var v in new[] { a, b, c })
            {
                if (labels[v].Count != 0) continue;
                var q = surf.Closest(new[] { P[v * 3], P[v * 3 + 1], P[v * 3 + 2] }, h * 2);
                labels[v] = q != null ? new List<int> { surf.Face[q.Tri] } : new List<int> { -1 };
            }
            var common = labels[a].Where(x => x >= 0 && labels[b].Contains(x) && labels[c].Contains(x)).ToList();
            if (common.Count == 1) { triFace[f] = common[0]; continue; }
            var cen = new[]
            {
                (P[a * 3] + P[b * 3] + P[c * 3]) / 3, (P[a * 3 + 1] + P[b * 3 + 1] + P[c * 3 + 1]) / 3, (P[a * 3 + 2] + P[b * 3 + 2] + P[c * 3 + 2]) / 3,
            };
            var qc = surf.Closest(cen, h * 2, common.Count > 0 ? new HashSet<int>(common) : null) ?? surf.Closest(cen, h * 4);
            triFace[f] = qc != null ? surf.Face[qc.Tri] : -1;
            if (common.Count == 0) unassigned++;
        }

        // ---- quadratic nodes ----
        progress("Adding midside nodes", 0.75);
        var edgeMap = new Dictionary<long, int>();
        var mid = new List<double>();
        var T10 = new int[NT * 10];
        long eKey(int a, int b) => a < b ? (long)a * nn + b : (long)b * nn + a;
        for (var t = 0; t < NT; t++)
        {
            for (var k = 0; k < 4; k++) T10[t * 10 + k] = T4[t * 4 + k];
            for (var e = 0; e < TET_EDGES.Length; e++)
            {
                var (i, j) = TET_EDGES[e];
                var a = T4[t * 4 + i];
                var b = T4[t * 4 + j];
                var key = eKey(a, b);
                if (!edgeMap.TryGetValue(key, out var m))
                {
                    m = nn + mid.Count / 3;
                    edgeMap[key] = m;
                    mid.Add((P[a * 3] + P[b * 3]) / 2);
                    mid.Add((P[a * 3 + 1] + P[b * 3 + 1]) / 2);
                    mid.Add((P[a * 3 + 2] + P[b * 3 + 2]) / 2);
                }
                T10[t * 10 + 4 + e] = m;
            }
        }
        var N = new double[P.Length + mid.Count];
        Array.Copy(P, N, P.Length);
        for (var i = 0; i < mid.Count; i++) N[P.Length + i] = mid[i];
        var straight = mid.ToArray();
        // Boundary midside nodes onto the curved surface: the faces of the triangles beside the edge.
        var edgeFaces = new Dictionary<long, List<int>>();
        for (var f = 0; f < nb3; f++)
        {
            foreach (var (i, j) in new[] { (0, 1), (1, 2), (2, 0) })
            {
                var key = eKey(B[f * 3 + i], B[f * 3 + j]);
                if (!edgeFaces.TryGetValue(key, out var l))
                {
                    l = new List<int>();
                    edgeFaces[key] = l;
                }
                if (triFace[f] >= 0 && !l.Contains(triFace[f])) l.Add(triFace[f]);
            }
        }
        var movedMid = new List<int>();
        foreach (var (key, faces) in edgeFaces)
        {
            if (!edgeMap.TryGetValue(key, out var m) || faces.Count == 0) continue;
            var a = (int)(key / nn);
            var b = (int)(key - (long)a * nn);
            var p = new[] { N[m * 3], N[m * 3 + 1], N[m * 3 + 2] };
            var len = Math.Sqrt(Dist2(N, a, new[] { N[b * 3], N[b * 3 + 1], N[b * 3 + 2] }));
            double[]? q = null;
            // An edge along the seam of two faces stays on the seam (both its ends are on it).
            var seam = faces.Count == 2 ? faces : new List<int>();
            if (seam.Count == 2 && labels[a].Contains(seam[0]) && labels[a].Contains(seam[1]) && labels[b].Contains(seam[0]) && labels[b].Contains(seam[1]))
            {
                var s = surf.ClosestOnSeam(seam[0], seam[1], p);
                if (s != null && s.D2 < (len * 0.5) * (len * 0.5)) q = s.P;
            }
            if (q == null && faces.Count == 1)
            {
                var c = surf.Closest(p, len * 0.5, new HashSet<int>(faces));
                if (c != null) q = c.P;
            }
            if (q == null) continue;
            N[m * 3] = q[0];
            N[m * 3 + 1] = q[1];
            N[m * 3 + 2] = q[2];
            movedMid.Add(m);
        }
        // Curved elements must stay valid: straighten those with a non-positive Jacobian anywhere.
        progress("Checking elements", 0.85);
        var straightened = 0;
        for (var pass = 0; pass < 4; pass++)
        {
            var bad = 0;
            for (var t = 0; t < NT; t++)
            {
                if (QuadraticValid(N, T10, t)) continue;
                bad++;
                for (var k = 4; k < 10; k++)
                {
                    var m = T10[t * 10 + k];
                    var s = (m - nn) * 3;
                    N[m * 3] = straight[s];
                    N[m * 3 + 1] = straight[s + 1];
                    N[m * 3 + 2] = straight[s + 2];
                }
            }
            straightened += bad;
            if (bad == 0) break;
        }

        // Boundary triangles with their midside nodes.
        var tris = new int[nb3 * 6];
        for (var f = 0; f < nb3; f++)
        {
            var a = B[f * 3];
            var b = B[f * 3 + 1];
            var c = B[f * 3 + 2];
            tris[f * 6] = a;
            tris[f * 6 + 1] = b;
            tris[f * 6 + 2] = c;
            tris[f * 6 + 3] = edgeMap[eKey(a, b)];
            tris[f * 6 + 4] = edgeMap[eKey(b, c)];
            tris[f * 6 + 5] = edgeMap[eKey(c, a)];
        }

        // ---- statistics ----
        progress("Statistics", 0.95);
        var minQ = double.PositiveInfinity;
        var sumQ = 0.0;
        var minD = 180.0;
        var maxD = 0.0;
        for (var t = 0; t < NT; t++)
        {
            var n4 = new[] { T4[t * 4], T4[t * 4 + 1], T4[t * 4 + 2], T4[t * 4 + 3] };
            var q = TetQuality(P, n4[0], n4[1], n4[2], n4[3]);
            minQ = Math.Min(minQ, q);
            sumQ += q;
            foreach (var d in Dihedrals(P, n4)) { minD = Math.Min(minD, d); maxD = Math.Max(maxD, d); }
        }
        var volume = 0.0;
        for (var t = 0; t < NT; t++) volume += QuadraticVolume(N, T10, t);
        // Walls much thinner than the elements come out ragged, with whole layers missing: results on such a mesh mean nothing.
        var surfaceVolume = surf.Volume();
        var off = volume / Math.Abs(surfaceVolume) - 1;
        if (!(Math.Abs(off) <= 0.1)) throw new MeshError($"The mesh {(off < 0 ? "misses" : "adds")} {Round(Math.Abs(off) * 100)}% of the part's volume: some of its walls are thinner than the elements. Choose a finer mesh.", true);
        return new TetMesh
        {
            Nodes = N,
            Corners = nn,
            Tets = T10,
            Tris = tris,
            TriFace = triFace,
            Stats = new MeshStats
            {
                Size = h,
                Nodes = N.Length / 3,
                Elements = NT,
                Volume = volume,
                SurfaceVolume = surfaceVolume,
                MinQuality = minQ,
                MeanQuality = sumQ / NT,
                MinDihedral = minD,
                MaxDihedral = maxD,
                Straightened = straightened,
                Unassigned = unassigned,
                Pieces = CountPieces(T4, nn),
            },
        };
    }

    // ---------- helpers ----------

    private static double Dist2(IReadOnlyList<double> P, int v, double[] p)
        => (P[v * 3] - p[0]) * (P[v * 3] - p[0]) + (P[v * 3 + 1] - p[1]) * (P[v * 3 + 1] - p[1]) + (P[v * 3 + 2] - p[2]) * (P[v * 3 + 2] - p[2]);

    /// <summary>Boundary triangles (faces of one tetrahedron only), oriented outward, in the order they are first met.</summary>
    public static int[] BoundaryOf(LinearMesh m)
    {
        var tets = m.Tets;
        var nn = m.Nn;
        var nt = tets.Length / 4;
        // Faces opposite each corner, ordered so their normal points out of a positive tetrahedron.
        int[][] F = { new[] { 1, 2, 3 }, new[] { 0, 3, 2 }, new[] { 0, 1, 3 }, new[] { 0, 2, 1 } };
        // Faces by their two lowest corners: [third corner, face number] pairs.
        var byPair = new Dictionary<long, List<int>>();
        var @out = new int[nt * 12];
        var single = new byte[nt * 4];
        var nf = 0;
        for (var t = 0; t < nt; t++)
        {
            foreach (var f in F)
            {
                var a = tets[t * 4 + f[0]];
                var b = tets[t * 4 + f[1]];
                var c = tets[t * 4 + f[2]];
                var lo = Math.Min(a, Math.Min(b, c));
                var hi = Math.Max(a, Math.Max(b, c));
                var mid = a + b + c - lo - hi;
                var key = lo * (long)nn + mid;
                if (!byPair.TryGetValue(key, out var l))
                {
                    l = new List<int>();
                    byPair[key] = l;
                }
                var twin = -1;
                for (var q = 0; q < l.Count; q += 2)
                    if (l[q] == hi) { twin = l[q + 1]; break; }
                if (twin >= 0) { single[twin] = 0; continue; }
                l.Add(hi);
                l.Add(nf);
                @out[nf * 3] = a;
                @out[nf * 3 + 1] = b;
                @out[nf * 3 + 2] = c;
                single[nf++] = 1;
            }
        }
        var n = 0;
        for (var f = 0; f < nf; f++) if (single[f] != 0) n++;
        var tris = new int[n * 3];
        var k = 0;
        for (var f = 0; f < nf; f++)
            if (single[f] != 0)
            {
                tris[k++] = @out[f * 3];
                tris[k++] = @out[f * 3 + 1];
                tris[k++] = @out[f * 3 + 2];
            }
        return tris;
    }

    private static void ForBoundaryEdges(int[] tris, Action<int, int> fn)
    {
        var seen = new HashSet<long>();
        for (var f = 0; f < tris.Length; f += 3)
        {
            foreach (var (i, j) in new[] { (0, 1), (1, 2), (2, 0) })
            {
                var a = tris[f + i];
                var b = tris[f + j];
                var key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                if (!seen.Add(key)) continue;
                fn(a, b);
            }
        }
    }

    public static (int[] Start, int[] Items) VertexTets(LinearMesh m)
    {
        var tets = m.Tets;
        var nn = m.Nn;
        var nt = tets.Length / 4;
        var start = new int[nn + 1];
        for (var q = 0; q < tets.Length; q++) start[tets[q] + 1]++;
        for (var i = 0; i < nn; i++) start[i + 1] += start[i];
        var fill = (int[])start.Clone();
        var items = new int[tets.Length];
        for (var t = 0; t < nt; t++)
            for (var k = 0; k < 4; k++)
                items[fill[tets[t * 4 + k]]++] = t;
        return (start, items);
    }

    private static int CountPieces(int[] tets, int nn)
    {
        var parent = new int[nn];
        for (var i = 0; i < nn; i++) parent[i] = i;
        int find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }
        var used = new byte[nn];
        for (var t = 0; t < tets.Length; t += 4)
        {
            for (var k = 0; k < 4; k++) used[tets[t + k]] = 1;
            var a = find(tets[t]);
            for (var k = 1; k < 4; k++)
            {
                var b = find(tets[t + k]);
                if (a != b) parent[b] = a;
            }
        }
        var n = 0;
        for (var i = 0; i < nn; i++) if (used[i] != 0 && find(i) == i) n++;
        return n;
    }

    /// <summary>Derivatives of the 10-node shape functions in volume coordinates (L1, L2, L3; L0 = 1 - L1 - L2 - L3) at a point.</summary>
    public static void QuadDerivs(double l1, double l2, double l3, double[] @out)
    {
        var l0 = 1 - l1 - l2 - l3;
        Array.Clear(@out);
        // dN/dL1, dN/dL2, dN/dL3 for each node (3 per node).
        // Corners: N0 = L0(2L0-1), Ni = Li(2Li-1).
        var d0 = 1 - 4 * l0;
        @out[0] = d0; @out[1] = d0; @out[2] = d0;
        @out[3] = 4 * l1 - 1;
        @out[7] = 4 * l2 - 1;
        @out[11] = 4 * l3 - 1;
        // Edges 01, 12, 20, 03, 13, 23: N = 4 La Lb.
        // 01: 4 L0 L1
        @out[12] = 4 * (l0 - l1); @out[13] = -4 * l1; @out[14] = -4 * l1;
        // 12: 4 L1 L2
        @out[15] = 4 * l2; @out[16] = 4 * l1; @out[17] = 0;
        // 20: 4 L2 L0
        @out[18] = -4 * l2; @out[19] = 4 * (l0 - l2); @out[20] = -4 * l2;
        // 03: 4 L0 L3
        @out[21] = -4 * l3; @out[22] = -4 * l3; @out[23] = 4 * (l0 - l3);
        // 13: 4 L1 L3
        @out[24] = 4 * l3; @out[25] = 0; @out[26] = 4 * l1;
        // 23: 4 L2 L3
        @out[27] = 0; @out[28] = 4 * l3; @out[29] = 4 * l2;
    }

    private const double GA = 0.5854101966249685, GB = 0.1381966011250105;

    /// <summary>4-point Gauss rule on the tetrahedron (degree 2): volume coordinates (L1, L2, L3) and weight (of the unit tetrahedron, volume 1/6).</summary>
    public static readonly (double L1, double L2, double L3, double W)[] GAUSS4 =
    {
        (GB, GB, GB, 1.0 / 24), (GA, GB, GB, 1.0 / 24), (GB, GA, GB, 1.0 / 24), (GB, GB, GA, 1.0 / 24),
    };

    /// <summary>Jacobian determinant of element t at volume coordinates (l1, l2, l3).</summary>
    public static double QuadJacobian(double[] N, int[] T, int t, double l1, double l2, double l3)
    {
        var dN = new double[30];
        QuadDerivs(l1, l2, l3, dN);
        double j00 = 0, j01 = 0, j02 = 0, j10 = 0, j11 = 0, j12 = 0, j20 = 0, j21 = 0, j22 = 0;
        for (var a = 0; a < 10; a++)
        {
            var n = T[t * 10 + a] * 3;
            double x = N[n], y = N[n + 1], z = N[n + 2];
            double g0 = dN[a * 3], g1 = dN[a * 3 + 1], g2 = dN[a * 3 + 2];
            j00 += g0 * x; j01 += g0 * y; j02 += g0 * z;
            j10 += g1 * x; j11 += g1 * y; j12 += g1 * z;
            j20 += g2 * x; j21 += g2 * y; j22 += g2 * z;
        }
        return j00 * (j11 * j22 - j12 * j21) - j01 * (j10 * j22 - j12 * j20) + j02 * (j10 * j21 - j11 * j20);
    }

    private static readonly (double L1, double L2, double L3)[] CHECK_POINTS = Elements.TET_NODES.Concat(GAUSS4.Select(g => (g.L1, g.L2, g.L3))).ToArray();

    /// <summary>Whether a curved element's Jacobian is positive at its nodes and quadrature points (and not much smaller than its straight value).</summary>
    private static bool QuadraticValid(double[] N, int[] T, int t)
    {
        var lin = 6 * TetVolume(N, T[t * 10], T[t * 10 + 1], T[t * 10 + 2], T[t * 10 + 3]);
        foreach (var (a, b, c) in CHECK_POINTS)
            if (!(QuadJacobian(N, T, t, a, b, c) > 0.1 * lin)) return false;
        return true;
    }

    public static double QuadraticVolume(double[] N, int[] T, int t)
    {
        var v = 0.0;
        foreach (var (a, b, c, w) in GAUSS4) v += QuadJacobian(N, T, t, a, b, c) * w;
        return v;
    }

    /// <summary>Points near a point, by bins.</summary>
    private sealed class PointGrid
    {
        private readonly Dictionary<(long, long, long), List<int>> bins = new();
        private readonly IReadOnlyList<double> P;
        private readonly double c;

        public PointGrid(IReadOnlyList<double> P, List<int> ids, double c)
        {
            this.P = P;
            this.c = c;
            foreach (var v in ids)
            {
                var k = Key(P[v * 3], P[v * 3 + 1], P[v * 3 + 2]);
                if (!bins.TryGetValue(k, out var l))
                {
                    l = new List<int>();
                    bins[k] = l;
                }
                l.Add(v);
            }
        }

        private (long, long, long) Key(double x, double y, double z)
            => ((long)Math.Floor(x / c), (long)Math.Floor(y / c), (long)Math.Floor(z / c));

        public List<int> Near(double[] p, double r)
        {
            var res = new List<int>();
            var lo = new[] { (long)Math.Floor((p[0] - r) / c), (long)Math.Floor((p[1] - r) / c), (long)Math.Floor((p[2] - r) / c) };
            var hi = new[] { (long)Math.Floor((p[0] + r) / c), (long)Math.Floor((p[1] + r) / c), (long)Math.Floor((p[2] + r) / c) };
            for (var x = lo[0]; x <= hi[0]; x++)
                for (var y = lo[1]; y <= hi[1]; y++)
                    for (var z = lo[2]; z <= hi[2]; z++)
                    {
                        if (!bins.TryGetValue((x, y, z), out var l)) continue;
                        foreach (var v in l) if (Dist2(P, v, p) <= r * r) res.Add(v);
                    }
            return res;
        }
    }

    /// <summary>A tetrahedral mesh being edited: vertices move, edges split.</summary>
    private sealed class WorkMesh
    {
        public List<double> P;
        public List<int> T;
        public List<List<int>> Vt;
        public List<int> OnB = new();
        public List<List<int>> Labels = new();
        public List<int> Locked = new();
        private readonly double h;

        public WorkMesh(List<double> P, List<int> T, double h)
        {
            this.P = P;
            this.T = T;
            this.h = h;
            var n = P.Count / 3;
            Vt = new List<List<int>>();
            for (var i = 0; i < n; i++) Vt.Add(new List<int>());
            for (var t = 0; t < T.Count / 4; t++)
                for (var k = 0; k < 4; k++)
                    Vt[T[t * 4 + k]].Add(t);
            for (var i = 0; i < n; i++) { OnB.Add(0); Locked.Add(0); Labels.Add(new List<int>()); }
        }

        public int Nn => P.Count / 3;
        public int Nt => T.Count / 4;
        public double[] Pos(int v) => new[] { P[v * 3], P[v * 3 + 1], P[v * 3 + 2] };
        public double Quality(int t) => TetQuality(P, T[t * 4], T[t * 4 + 1], T[t * 4 + 2], T[t * 4 + 3]);
        public double Worst(int v)
        {
            var w = double.PositiveInfinity;
            foreach (var t in Vt[v]) w = Math.Min(w, Quality(t));
            return w;
        }
        public bool HasEdge(int u, int w) => Vt[u].Any(t => Vt[w].Contains(t));
        /// <summary>Moves v to p unless an element around it would get worse than minQ (or than the worst it had).</summary>
        public bool Move(int v, double[] p, double minQ)
        {
            var old = Pos(v);
            var before = Worst(v);
            P[v * 3] = p[0]; P[v * 3 + 1] = p[1]; P[v * 3 + 2] = p[2];
            if (Worst(v) >= Math.Min(minQ, before)) return true;
            P[v * 3] = old[0]; P[v * 3 + 1] = old[1]; P[v * 3 + 2] = old[2];
            return false;
        }
        /// <summary>Splits edge u-w at its middle; returns the new vertex.</summary>
        public int Split(int u, int w)
        {
            var x = Nn;
            P.Add((P[u * 3] + P[w * 3]) / 2);
            P.Add((P[u * 3 + 1] + P[w * 3 + 1]) / 2);
            P.Add((P[u * 3 + 2] + P[w * 3 + 2]) / 2);
            Vt.Add(new List<int>());
            OnB.Add(0);
            Locked.Add(0);
            Labels.Add(new List<int>());
            var shared = Vt[u].Where(t => Vt[w].Contains(t)).ToList();
            foreach (var t in shared)
            {
                // t keeps u (w becomes x); the copy keeps w (u becomes x): both keep the orientation.
                var nt = Nt;
                var copy = new[] { T[t * 4], T[t * 4 + 1], T[t * 4 + 2], T[t * 4 + 3] };
                for (var k = 0; k < 4; k++)
                {
                    if (T[t * 4 + k] == w) T[t * 4 + k] = x;
                    if (copy[k] == u) copy[k] = x;
                }
                T.AddRange(copy);
                Vt[w] = Vt[w].Where(q => q != t).ToList();
                Vt[w].Add(nt);
                Vt[x].Add(t);
                Vt[x].Add(nt);
                foreach (var c in copy) if (c != x && c != w) Vt[c].Add(nt);
            }
            return x;
        }
        /// <summary>Moves interior vertices where that raises the worst element around them.</summary>
        public void Smooth(int passes)
        {
            for (var pass = 0; pass < passes; pass++)
            {
                for (var v = 0; v < Nn; v++)
                {
                    if (OnB[v] != 0) continue;
                    var worstQ = Worst(v);
                    if (worstQ > 0.45) continue;
                    var nb = new List<int>();
                    var nbSet = new HashSet<int>();
                    foreach (var t in Vt[v])
                        for (var k = 0; k < 4; k++)
                        {
                            var w = T[t * 4 + k];
                            if (w != v && nbSet.Add(w)) nb.Add(w);
                        }
                    var c = new double[3];
                    foreach (var w in nb)
                    {
                        c[0] += P[w * 3] / nb.Count;
                        c[1] += P[w * 3 + 1] / nb.Count;
                        c[2] += P[w * 3 + 2] / nb.Count;
                    }
                    var old = Pos(v);
                    var best = worstQ;
                    var bestP = old;
                    // The middle of the neighbours, part way there, and small steps along the axes.
                    var step = h * 0.08;
                    var tries = new List<double[]>
                    {
                        c,
                        new[] { old[0] + (c[0] - old[0]) * 0.5, old[1] + (c[1] - old[1]) * 0.5, old[2] + (c[2] - old[2]) * 0.5 },
                    };
                    for (var d = 0; d < 3; d++)
                        foreach (var sgn in new[] { -1, 1 })
                        {
                            var p = (double[])old.Clone();
                            p[d] += sgn * step;
                            tries.Add(p);
                        }
                    foreach (var p in tries)
                    {
                        P[v * 3] = p[0]; P[v * 3 + 1] = p[1]; P[v * 3 + 2] = p[2];
                        var q = Worst(v);
                        if (q > best) { best = q; bestP = p; }
                    }
                    P[v * 3] = bestP[0]; P[v * 3 + 1] = bestP[1]; P[v * 3 + 2] = bestP[2];
                }
            }
        }
        public LinearMesh Typed() => new() { P = P.ToArray(), Tets = T.ToArray(), Nn = Nn, Nt = Nt };
    }
}
