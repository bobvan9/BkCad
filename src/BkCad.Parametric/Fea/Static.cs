// Ported from reference/everything/src/parametric/src/fea/static.ts (AGPL-3.0-only).
// Linear static analysis on a quadratic tetrahedral mesh: assembly of the
// stiffness matrix, loads, fixtures (as constraints in each node's own
// directions), the check that the fixtures hold the part, the solve, and the
// stresses, strains and reactions that come out of it.
//
// Units: millimetres, newtons, megapascals (N/mm^2), tonnes per cubic
// millimetre for density (so density times mm/s^2 is N/mm^3).

using System.Diagnostics;
using System.Globalization;
using BkCad.Parametric.Kernel;

namespace BkCad.Parametric.Fea;

public sealed class StudyError : Exception
{
    public StudyError(string message) : base(message) { }
}

public sealed class FixtureInput
{
    public string Kind { get; set; } = "";
    public List<int> Faces { get; set; } = new();
    /// <summary>Optional per-face surface description for rollers (one per face), else found from the mesh.</summary>
    public FeaFaceSurface?[]? Surfaces { get; set; }
    public AxisInfo Axis { get; set; } = new();
}

public sealed class LoadInput
{
    public string Kind { get; set; } = "";
    public List<int> Faces { get; set; } = new();
    public double Total { get; set; }
    public Vec3? Dir { get; set; }
    public double Value { get; set; }
    public Vec3 Accel { get; set; }
}

public sealed class StaticInput
{
    /// <summary>Elastic modulus (MPa), Poisson's ratio, density (t/mm^3).</summary>
    public double E { get; set; }
    public double Nu { get; set; }
    public double Density { get; set; }
    public List<FixtureInput> Fixtures { get; set; } = new();
    public List<LoadInput> Loads { get; set; } = new();
}

public sealed class StaticMs
{
    public double Assemble { get; set; }
    public double Setup { get; set; }
    public double Solve { get; set; }
    public double Stress { get; set; }
}

public sealed class StaticResult
{
    /// <summary>Displacement per node (x, y, z).</summary>
    public double[] U { get; set; } = Array.Empty<double>();
    /// <summary>Per node: von Mises stress, principal stresses (largest first), equivalent strain.</summary>
    public double[] VonMises { get; set; } = Array.Empty<double>();
    public double[] P1 { get; set; } = Array.Empty<double>();
    public double[] P2 { get; set; } = Array.Empty<double>();
    public double[] P3 { get; set; } = Array.Empty<double>();
    public double[] Strain { get; set; } = Array.Empty<double>();
    /// <summary>Stress components per node (xx, yy, zz, xy, yz, zx).</summary>
    public double[] Stress { get; set; } = Array.Empty<double>();
    /// <summary>Reaction force of each fixture, and the sum of the applied loads (N).</summary>
    public Vec3[] Reactions { get; set; } = Array.Empty<Vec3>();
    public Vec3 Applied { get; set; }
    /// <summary>Area each load acts on, as meshed (mm^2): 0 for gravity.</summary>
    public double[] LoadAreas { get; set; } = Array.Empty<double>();
    public int Dofs { get; set; }
    /// <summary>Things the user should know about the solution (a free motion held by weak springs).</summary>
    public List<string> Warnings { get; set; } = new();
    public int Iterations { get; set; }
    public double Residual { get; set; }
    public string Solver { get; set; } = "";
    public StaticMs Ms { get; set; } = new();
}

/// <summary>A rigid motion the fixtures allow: u = t + w x (x - c) / L on the nodes of one piece.</summary>
public sealed class FreeMotion
{
    public string Text { get; init; } = "";
    public double[] V { get; init; } = Array.Empty<double>();
    public Vec3 C { get; init; }
    public double L { get; init; }
    /// <summary>Whether a node belongs to the piece.</summary>
    public Func<int, bool> Has { get; init; } = _ => false;
}

public static class StaticSolver
{
    private static readonly string[] AXES = { "X", "Y", "Z" };

    private static double Hypot3(double x, double y, double z) => Math.Sqrt(x * x + y * y + z * z);

    private static double NowMs() => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    /// <summary>
    /// Whether the fixtures hold every piece of the mesh: rigid motions they do
    /// not stop are described ('free to move along X', 'free to turn about ...').
    /// </summary>
    public static List<string> RigidMotions(TetMesh mesh, Dictionary<int, List<Vec3>> constrained)
        => FreeMotions(mesh, constrained).Select(m => m.Text).ToList();

    private sealed class Piece
    {
        public double[] C = new double[3];
        public int N;
        public double[] M = new double[36];
    }

    public static List<FreeMotion> FreeMotions(TetMesh mesh, Dictionary<int, List<Vec3>> constrained)
    {
        var X = mesh.Nodes;
        var nn = mesh.Nodes.Length / 3;
        // Pieces of the mesh (connected through elements).
        var parent = new int[nn];
        for (var i = 0; i < nn; i++) parent[i] = i;
        int Find(int x)
        {
            while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
            return x;
        }
        var T = mesh.Tets;
        for (var e = 0; e < T.Length; e += 10)
        {
            var a = Find(T[e]);
            for (var k = 1; k < 10; k++)
            {
                var b = Find(T[e + k]);
                if (a != b) parent[b] = a;
            }
        }
        var pieces = new Dictionary<int, Piece>();
        var pieceOrder = new List<int>();
        for (var e = 0; e < T.Length; e += 10)
        {
            for (var k = 0; k < 10; k++)
            {
                var v = T[e + k];
                var r = Find(v);
                if (!pieces.ContainsKey(r))
                {
                    pieces[r] = new Piece();
                    pieceOrder.Add(r);
                }
            }
        }
        var seen = new bool[nn];
        for (var e = 0; e < T.Length; e++)
        {
            var v = T[e];
            if (seen[v]) continue;
            seen[v] = true;
            var p = pieces[Find(v)];
            p.C[0] += X[v * 3]; p.C[1] += X[v * 3 + 1]; p.C[2] += X[v * 3 + 2]; p.N++;
        }
        double L = 0;
        foreach (var r in pieceOrder)
        {
            var p = pieces[r];
            p.C[0] /= p.N; p.C[1] /= p.N; p.C[2] /= p.N;
        }
        for (var v = 0; v < nn; v++)
            if (seen[v])
            {
                var p = pieces[Find(v)];
                L = Math.Max(L, Hypot3(X[v * 3] - p.C[0], X[v * 3 + 1] - p.C[1], X[v * 3 + 2] - p.C[2]));
            }
        if (L == 0) L = 1;
        // Each constrained direction d at x stops the rigid motions (t, w) with d.t + ((x - c) x d).w != 0.
        foreach (var (v, dirs) in constrained)
        {
            if (!pieces.TryGetValue(Find(v), out var p)) continue;
            double r0 = (X[v * 3] - p.C[0]) / L, r1 = (X[v * 3 + 1] - p.C[1]) / L, r2 = (X[v * 3 + 2] - p.C[2]) / L;
            foreach (var dv in dirs)
            {
                double d0 = dv.X, d1 = dv.Y, d2 = dv.Z;
                double[] row = { d0, d1, d2, r1 * d2 - r2 * d1, r2 * d0 - r0 * d2, r0 * d1 - r1 * d0 };
                for (var i = 0; i < 6; i++)
                    for (var j = 0; j < 6; j++)
                        p.M[i * 6 + j] += row[i] * row[j];
            }
        }
        var free = new List<FreeMotion>();
        var several = pieces.Count > 1;
        var pieceNo = 0;
        foreach (var root in pieceOrder)
        {
            var p = pieces[root];
            pieceNo++;
            FreeMotion Motion(string text, double[] v) => new()
            {
                Text = text, V = v, C = new Vec3(p.C[0], p.C[1], p.C[2]), L = L,
                Has = node => Find(node) == root,
            };
            var (values, vectors) = JacobiEigen(p.M, 6);
            double top = 0;
            foreach (var lam in values) top = Math.Max(top, lam);
            // The free motions: eigenvectors of (nearly) zero eigenvalues.
            var nul = new List<double[]>();
            for (var i = 0; i < 6; i++)
                if (!(top > 0) || values[i] <= 1e-9 * top)
                    nul.Add(vectors.Skip(i * 6).Take(6).ToArray());
            if (nul.Count == 0) continue;
            var where = several ? $" (piece {pieceNo} of {pieces.Count})" : "";
            // Name them along the axes where they are: a motion along X is free if its projection on the free motions is whole.
            double InNull(double[] v)
            {
                double s = 0;
                foreach (var n in nul)
                {
                    double d = 0;
                    for (var q = 0; q < 6; q++) d += n[q] * v[q];
                    s += d * d;
                }
                return s;
            }
            var named = new List<string>();
            for (var a = 0; a < 3; a++)
            {
                var v = new double[6];
                v[a] = 1;
                if (InNull(v) > 0.98) named.Add($"free to move along {AXES[a]}");
            }
            // Turning about an axis along X (through any point): some free motion has a rotation part along X alone.
            for (var a = 0; a < 3; a++)
            {
                // Largest |w_a| / |w| over the free motions' span: the rotation parts' Gram matrix.
                var W = nul.Select(n => new[] { n[3], n[4], n[5] }).ToList();
                var G = W.Select(x => W.Select(y => x[0] * y[0] + x[1] * y[1] + x[2] * y[2]).ToList()).ToList();
                var g = W.Select(x => x[a]).ToList();
                // Best combination c maximising (g.c)^2 / (c.G.c): solve G c = g (least squares by Jacobi eigen).
                var m = W.Count;
                var (gv, gV) = JacobiEigen(G.SelectMany(r => r).ToArray(), m);
                double ratio = 0;
                double gmax = 0;
                foreach (var lam in gv) gmax = Math.Max(gmax, lam);
                for (var i = 0; i < m; i++)
                {
                    var lam = gv[i];
                    if (lam > 1e-9 * gmax && gmax > 0)
                    {
                        double d = 0;
                        for (var q = 0; q < m; q++) d += gV[i * m + q] * g[q];
                        ratio += (d * d) / lam;
                    }
                }
                if (ratio > 0.98) named.Add($"free to turn about {AXES[a]}");
            }
            if (named.Count >= nul.Count)
            {
                for (var i = 0; i < named.Count; i++)
                    free.Add(Motion(named[i] + where, nul[Math.Min(i, nul.Count - 1)]));
                for (var i = named.Count; i < nul.Count; i++)
                    free.Add(Motion("", nul[i]));
                continue;
            }
            // Otherwise the eigenvectors as they are.
            foreach (var v in nul)
            {
                double t = Hypot3(v[0], v[1], v[2]), w = Hypot3(v[3], v[4], v[5]);
                if (w < 0.05 * t) free.Add(Motion($"free to move {DescribeDir(new[] { v[0], v[1], v[2] })}{where}", v));
                else free.Add(Motion($"free to turn {DescribeDir(new[] { v[3] / w, v[4] / w, v[5] / w }, "about")}{where}", v));
            }
        }
        return free;
    }

    private static string DescribeDir(double[] d, string prep = "along")
    {
        var n = Hypot3(d[0], d[1], d[2]);
        if (n == 0) n = 1;
        var u = d.Select(x => x / n).ToArray();
        var i = 0;
        for (var k = 1; k < 3; k++)
            if (Math.Abs(u[k]) > Math.Abs(u[i])) i = k;
        if (Math.Abs(u[i]) > 0.999) return $"{prep} {AXES[i]}";
        return $"{prep} ({string.Join(", ", u.Select(x => x.ToString("F2", CultureInfo.InvariantCulture)))})";
    }

    /// <summary>Eigenvalues and vectors (rows of `vectors`) of a symmetric n x n matrix (cyclic Jacobi).</summary>
    public static (double[] Values, double[] Vectors) JacobiEigen(double[] Ain, int n)
    {
        var A = (double[])Ain.Clone();
        var V = new double[n * n];
        for (var i = 0; i < n; i++) V[i * n + i] = 1;
        for (var sweep = 0; sweep < 60; sweep++)
        {
            double off = 0;
            for (var i = 0; i < n; i++)
                for (var j = i + 1; j < n; j++)
                    off += A[i * n + j] * A[i * n + j];
            if (off < 1e-30) break;
            for (var p = 0; p < n; p++)
                for (var q = p + 1; q < n; q++)
                {
                    var apq = A[p * n + q];
                    if (Math.Abs(apq) < 1e-300) continue;
                    var theta = (A[q * n + q] - A[p * n + p]) / (2 * apq);
                    var t = (theta != 0 && !double.IsNaN(theta) ? Math.Sign(theta) : 1) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    var c = 1 / Math.Sqrt(t * t + 1);
                    var s = t * c;
                    for (var k = 0; k < n; k++)
                    {
                        double akp = A[k * n + p], akq = A[k * n + q];
                        A[k * n + p] = c * akp - s * akq; A[k * n + q] = s * akp + c * akq;
                    }
                    for (var k = 0; k < n; k++)
                    {
                        double apk = A[p * n + k], aqk = A[q * n + k];
                        A[p * n + k] = c * apk - s * aqk; A[q * n + k] = s * apk + c * aqk;
                    }
                    for (var k = 0; k < n; k++)
                    {
                        double vkp = V[k * n + p], vkq = V[k * n + q];
                        V[k * n + p] = c * vkp - s * vkq; V[k * n + q] = s * vkp + c * vkq;
                    }
                }
        }
        var values = new double[n];
        for (var i = 0; i < n; i++) values[i] = A[i * n + i];
        var vectors = new double[n * n];
        var at = 0;
        for (var i = 0; i < n; i++)
            for (var k = 0; k < n; k++)
                vectors[at++] = V[k * n + i];
        return (values, vectors);
    }

    /// <summary>Nodes of the boundary triangles on the given faces.</summary>
    private static List<int> FaceNodes(TetMesh mesh, HashSet<int> faces)
    {
        var output = new List<int>();
        var seen = new HashSet<int>();
        for (var f = 0; f < mesh.TriFace.Length; f++)
            if (faces.Contains(mesh.TriFace[f]))
                for (var a = 0; a < 6; a++)
                {
                    var v = mesh.Tris[f * 6 + a];
                    if (seen.Add(v)) output.Add(v);
                }
        return output;
    }

    private sealed class FlatInfo
    {
        public double[] N = new double[3];
        public double On;
        public double All;
    }

    private sealed class DirAxis
    {
        public double[] C = new double[3];
        public double[] A = new double[3];
    }

    /// <summary>The constrained directions of each node (global unit vectors); `by` gets the fixture of each direction.</summary>
    public static Dictionary<int, List<Vec3>> ConstraintsOf(TetMesh mesh, List<FixtureInput> fixtures, Dictionary<int, List<int>>? by = null)
    {
        var X = mesh.Nodes;
        var output = new Dictionary<int, List<Vec3>>();
        var fixture = 0;
        void Add(int v, double dx, double dy, double dz)
        {
            if (!output.TryGetValue(v, out var l)) output[v] = l = new List<Vec3>();
            l.Add(new Vec3(dx, dy, dz));
            if (by != null)
            {
                if (!by.TryGetValue(v, out var w)) by[v] = w = new List<int>();
                w.Add(fixture);
            }
        }
        for (var i = 0; i < fixtures.Count; i++)
        {
            fixture = i;
            var fx = fixtures[i];
            var faces = new HashSet<int>(fx.Faces);
            var nodes = FaceNodes(mesh, faces);
            if (nodes.Count == 0) throw new StudyError($"Fixture {i + 1}: its faces are not in the mesh.");
            if (fx.Kind == "fixed")
            {
                foreach (var v in nodes) { Add(v, 1, 0, 0); Add(v, 0, 1, 0); Add(v, 0, 0, 1); }
                continue;
            }
            if (fx.Kind == "roller")
            {
                // The surface normal at each node on each face: the (area weighted) normals of the face's triangles around it.
                double[] TriNormal(int f)
                {
                    var a = mesh.Tris[f * 6] * 3; var b = mesh.Tris[f * 6 + 1] * 3; var c = mesh.Tris[f * 6 + 2] * 3;
                    double ux = X[b] - X[a], uy = X[b + 1] - X[a + 1], uz = X[b + 2] - X[a + 2];
                    double wx = X[c] - X[a], wy = X[c + 1] - X[a + 1], wz = X[c + 2] - X[a + 2];
                    return new[] { uy * wz - uz * wy, uz * wx - ux * wz, ux * wy - uy * wx };
                }
                // A flat face is held along its own normal at every node: the odd triangle the mesher could not fit
                // to a sharp corner would otherwise hold the part in directions a roller leaves free.
                // Its normal: the mean of the triangles' normals, then again of those near it.
                var flat = new Dictionary<int, FlatInfo>();
                foreach (var near in new[] { -1.0, 0.95, 0.9999 })
                {
                    var sum = new Dictionary<int, double[]>();
                    var sumOrder = new List<int>();
                    for (var f = 0; f < mesh.TriFace.Length; f++)
                    {
                        if (!faces.Contains(mesh.TriFace[f])) continue;
                        var fn = TriNormal(f);
                        double[]? was = flat.TryGetValue(mesh.TriFace[f], out var wf) ? wf.N : null;
                        if (was != null && !(fn[0] * was[0] + fn[1] * was[1] + fn[2] * was[2] > near * Hypot3(fn[0], fn[1], fn[2]))) continue;
                        if (!sum.TryGetValue(mesh.TriFace[f], out var s))
                        {
                            s = new double[3];
                            sum[mesh.TriFace[f]] = s;
                            sumOrder.Add(mesh.TriFace[f]);
                        }
                        s[0] += fn[0]; s[1] += fn[1]; s[2] += fn[2];
                    }
                    foreach (var face in sumOrder)
                    {
                        var s = sum[face];
                        var l = Hypot3(s[0], s[1], s[2]);
                        if (l > 0) flat[face] = new FlatInfo { N = new[] { s[0] / l, s[1] / l, s[2] / l }, On = 0, All = 0 };
                    }
                }
                for (var f = 0; f < mesh.TriFace.Length; f++)
                {
                    if (!flat.TryGetValue(mesh.TriFace[f], out var p)) continue;
                    var fn = TriNormal(f);
                    var l = Hypot3(fn[0], fn[1], fn[2]);
                    p.All += l;
                    if (fn[0] * p.N[0] + fn[1] * p.N[1] + fn[2] * p.N[2] > l * (1 - 1e-9)) p.On += l;
                }
                foreach (var face in flat.Keys.ToList())
                    if (!(flat[face].On >= 0.95 * flat[face].All)) flat.Remove(face);
                // The faces' surfaces where the part says what they are (else found from the mesh as far as it tells).
                double[] Unit(Vec3 d)
                {
                    var l = Hypot3(d.X, d.Y, d.Z);
                    if (l == 0) l = 1;
                    return new[] { d.X / l, d.Y / l, d.Z / l };
                }
                var cyl = new Dictionary<int, DirAxis>();
                var sphere = new Dictionary<int, double[]>();
                var rev = new Dictionary<int, DirAxis>();
                if (fx.Surfaces != null)
                {
                    for (var si = 0; si < fx.Surfaces.Length && si < fx.Faces.Count; si++)
                    {
                        var sf = fx.Surfaces[si];
                        var face = fx.Faces[si];
                        if (sf == null) continue;
                        if (sf.Kind == "plane") flat[face] = new FlatInfo { N = Unit(sf.N), On = 0, All = 0 };
                        else if (sf.Kind == "sphere")
                        {
                            flat.Remove(face);
                            sphere[face] = new[] { sf.C.X, sf.C.Y, sf.C.Z };
                        }
                        else
                        {
                            flat.Remove(face);
                            (sf.Cylinder ? cyl : rev)[face] = new DirAxis { C = new[] { sf.P.X, sf.P.Y, sf.P.Z }, A = Unit(sf.D) };
                        }
                    }
                }
                // A cylindrical face is held radially from its axis: the facets' normals lean along the axis and around
                // it, and would hold a shaft on a roller against sliding along and turning about its axis.
                foreach (var face in faces)
                    if (!flat.ContainsKey(face) && !cyl.ContainsKey(face) && !sphere.ContainsKey(face) && !rev.ContainsKey(face))
                    {
                        var c = CylinderOf(mesh, face);
                        if (c != null) cyl[face] = c;
                    }
                double[] Radial(int v, DirAxis ax)
                {
                    double r0 = X[v * 3] - ax.C[0], r1 = X[v * 3 + 1] - ax.C[1], r2 = X[v * 3 + 2] - ax.C[2];
                    var t = r0 * ax.A[0] + r1 * ax.A[1] + r2 * ax.A[2];
                    return new[] { r0 - t * ax.A[0], r1 - t * ax.A[1], r2 - t * ax.A[2] };
                }
                var nrm = new Dictionary<int, Dictionary<int, double[]>>();
                for (var f = 0; f < mesh.TriFace.Length; f++)
                {
                    var face = mesh.TriFace[f];
                    if (!faces.Contains(face)) continue;
                    cyl.TryGetValue(face, out var cf);
                    double[]? fn = flat.TryGetValue(face, out var fi) ? fi.N : (cf != null || sphere.ContainsKey(face) ? null : TriNormal(f));
                    for (var q = 0; q < 6; q++)
                    {
                        var v = mesh.Tris[f * 6 + q];
                        sphere.TryGetValue(face, out var sc);
                        if (!nrm.TryGetValue(v, out var byFace)) nrm[v] = byFace = new Dictionary<int, double[]>();
                        if (cf != null || sc != null)
                        {
                            byFace[face] = cf != null
                                ? Radial(v, cf)
                                : new[] { X[v * 3] - sc![0], X[v * 3 + 1] - sc[1], X[v * 3 + 2] - sc[2] };
                            continue;
                        }
                        if (!byFace.TryGetValue(face, out var n)) byFace[face] = n = new double[3];
                        n[0] += fn![0]; n[1] += fn[1]; n[2] += fn[2];
                    }
                }
                // A node on the edge between two of the faces is held normal to each (to their average where they meet
                // nearly tangent, as a fillet meets a flat face).
                foreach (var (v, byFace) in nrm)
                {
                    var dirs = new List<double[]>();
                    foreach (var (face, n) in byFace)
                    {
                        // On a surface of revolution (a cone, a torus) the normal has no part around the axis: turning about
                        // the axis stays free however the facets lean.
                        if (rev.TryGetValue(face, out var rf))
                        {
                            var r = Radial(v, rf);
                            var t = new[]
                            {
                                rf.A[1] * r[2] - rf.A[2] * r[1],
                                rf.A[2] * r[0] - rf.A[0] * r[2],
                                rf.A[0] * r[1] - rf.A[1] * r[0],
                            };
                            var tl = Hypot3(t[0], t[1], t[2]);
                            if (tl > 0)
                            {
                                var s = (n[0] * t[0] + n[1] * t[1] + n[2] * t[2]) / (tl * tl);
                                n[0] -= s * t[0]; n[1] -= s * t[1]; n[2] -= s * t[2];
                            }
                        }
                        var l = Hypot3(n[0], n[1], n[2]);
                        if (!(l > 0)) continue;
                        var u = new[] { n[0] / l, n[1] / l, n[2] / l };
                        double[]? near = null;
                        foreach (var d in dirs)
                            if ((d[0] * u[0] + d[1] * u[1] + d[2] * u[2]) / Hypot3(d[0], d[1], d[2]) > 0.85) { near = d; break; }
                        if (near != null) { near[0] += u[0]; near[1] += u[1]; near[2] += u[2]; }
                        else dirs.Add(u);
                    }
                    foreach (var d in dirs)
                    {
                        var l = Hypot3(d[0], d[1], d[2]);
                        Add(v, d[0] / l, d[1] / l, d[2] / l);
                    }
                }
                continue;
            }
            var axis = fx.Axis;
            var dl = Hypot3(axis.D.X, axis.D.Y, axis.D.Z);
            if (dl == 0) dl = 1;
            double ax0 = axis.D.X / dl, ax1 = axis.D.Y / dl, ax2 = axis.D.Z / dl;
            foreach (var v in nodes)
            {
                double r0 = X[v * 3] - axis.P.X, r1 = X[v * 3 + 1] - axis.P.Y, r2 = X[v * 3 + 2] - axis.P.Z;
                var t = r0 * ax0 + r1 * ax1 + r2 * ax2;
                double d0 = r0 - t * ax0, d1 = r1 - t * ax1, d2 = r2 - t * ax2;
                var rl = Hypot3(d0, d1, d2);
                Add(v, ax0, ax1, ax2);
                if (rl > 1e-9) Add(v, d0 / rl, d1 / rl, d2 / rl);
                else { Add(v, 1, 0, 0); Add(v, 0, 1, 0); Add(v, 0, 0, 1); }
            }
        }
        return output;
    }

    /// <summary>
    /// The axis of a face if it is cylindrical (as far as the mesh tells): its triangles' normals all square to
    /// one direction, and its corner nodes lie at one distance from a line along it. A point on the axis and its
    /// unit direction, or null.
    /// </summary>
    private static DirAxis? CylinderOf(TetMesh mesh, int face)
    {
        var X = mesh.Nodes;
        var T = mesh.Tris;
        var C = new double[9];
        var nodes = new List<int>();
        var nodeSeen = new HashSet<int>();
        for (var f = 0; f < mesh.TriFace.Length; f++)
        {
            if (mesh.TriFace[f] != face) continue;
            var a = T[f * 6] * 3; var b = T[f * 6 + 1] * 3; var c = T[f * 6 + 2] * 3;
            double ux = X[b] - X[a], uy = X[b + 1] - X[a + 1], uz = X[b + 2] - X[a + 2];
            double wx = X[c] - X[a], wy = X[c + 1] - X[a + 1], wz = X[c + 2] - X[a + 2];
            var n = new[] { uy * wz - uz * wy, uz * wx - ux * wz, ux * wy - uy * wx };
            var l = Hypot3(n[0], n[1], n[2]);
            if (!(l > 0)) continue;
            for (var i = 0; i < 3; i++)
                for (var j = 0; j < 3; j++)
                    C[i * 3 + j] += n[i] * n[j] / l;
            for (var q = 0; q < 3; q++)
            {
                var v = T[f * 6 + q];
                if (nodeSeen.Add(v)) nodes.Add(v);
            }
        }
        var (values, vectors) = JacobiEigen(C, 3);
        var order = Enumerable.Range(0, 3).OrderBy(i => values[i]).ToArray();
        var tr = values[0] + values[1] + values[2];
        // The normals go round the axis (not a nearly flat strip, nor a sphere or cone).
        if (!(tr > 0) || !(values[order[0]] < 0.05 * tr) || !(values[order[1]] > 0.1 * tr)) return null;
        var a3 = new[] { vectors[order[0] * 3], vectors[order[0] * 3 + 1], vectors[order[0] * 3 + 2] };
        var e1 = new[] { vectors[order[1] * 3], vectors[order[1] * 3 + 1], vectors[order[1] * 3 + 2] };
        var e2 = new[] { a3[1] * e1[2] - a3[2] * e1[1], a3[2] * e1[0] - a3[0] * e1[2], a3[0] * e1[1] - a3[1] * e1[0] };
        // Circle through the nodes in the plane across the axis (least squares: u^2 + v^2 + D u + E v + F = 0).
        var pts = new List<(double U, double V)>();
        foreach (var v in nodes)
        {
            double x = X[v * 3], y = X[v * 3 + 1], z = X[v * 3 + 2];
            pts.Add((x * e1[0] + y * e1[1] + z * e1[2], x * e2[0] + y * e2[1] + z * e2[2]));
        }
        if (pts.Count < 6) return null;
        double u0 = pts.Average(p => p.U), v0 = pts.Average(p => p.V);
        var N = new double[9];
        var rhs = new double[3];
        foreach (var (pu, pv) in pts)
        {
            double u = pu - u0, v = pv - v0;
            double[] row = { u, v, 1 };
            var w = -(u * u + v * v);
            for (var i = 0; i < 3; i++)
            {
                rhs[i] += row[i] * w;
                for (var j = 0; j < 3; j++) N[i * 3 + j] += row[i] * row[j];
            }
        }
        var sol = Solve3(N, rhs);
        if (sol == null) return null;
        double cu = -sol[0] / 2, cv = -sol[1] / 2, r2 = cu * cu + cv * cv - sol[2];
        if (!(r2 > 0)) return null;
        var r = Math.Sqrt(r2);
        var near = 0;
        foreach (var (pu, pv) in pts)
            if (Math.Abs(Hypot3(pu - u0 - cu, pv - v0 - cv, 0) - r) < 0.02 * r) near++;
        if (near < 0.9 * pts.Count) return null;
        var U = cu + u0;
        var V = cv + v0;
        var c3 = new[] { U * e1[0] + V * e2[0], U * e1[1] + V * e2[1], U * e1[2] + V * e2[2] };
        // The facets face (nearly) straight away from the axis found.
        double on = 0, all = 0;
        for (var f = 0; f < mesh.TriFace.Length; f++)
        {
            if (mesh.TriFace[f] != face) continue;
            var p = new double[3];
            for (var q = 0; q < 3; q++)
                for (var d = 0; d < 3; d++)
                    p[d] += X[T[f * 6 + q] * 3 + d] / 3 - c3[d] / 3;
            var t = p[0] * a3[0] + p[1] * a3[1] + p[2] * a3[2];
            var rad = new[] { p[0] - t * a3[0], p[1] - t * a3[1], p[2] - t * a3[2] };
            var A = T[f * 6] * 3; var B = T[f * 6 + 1] * 3; var Cc = T[f * 6 + 2] * 3;
            double ux = X[B] - X[A], uy = X[B + 1] - X[A + 1], uz = X[B + 2] - X[A + 2];
            double wx = X[Cc] - X[A], wy = X[Cc + 1] - X[A + 1], wz = X[Cc + 2] - X[A + 2];
            var n = new[] { uy * wz - uz * wy, uz * wx - ux * wz, ux * wy - uy * wx };
            var l = Hypot3(n[0], n[1], n[2]);
            var rl = Hypot3(rad[0], rad[1], rad[2]);
            all += l;
            if (rl > 0 && Math.Abs(n[0] * rad[0] + n[1] * rad[1] + n[2] * rad[2]) > 0.95 * l * rl) on += l;
        }
        return on >= 0.9 * all ? new DirAxis { C = c3, A = a3 } : null;
    }

    /// <summary>Solution of a 3 x 3 system (Cramer's rule), or null if it is singular.</summary>
    private static double[]? Solve3(double[] M, double[] b)
    {
        static double Det(double[] m) => m[0] * (m[4] * m[8] - m[5] * m[7]) - m[1] * (m[3] * m[8] - m[5] * m[6]) + m[2] * (m[3] * m[7] - m[4] * m[6]);
        var d = Det(M);
        if (!(Math.Abs(d) > 0)) return null;
        var output = new double[3];
        for (var k = 0; k < 3; k++)
        {
            var m = (double[])M.Clone();
            for (var i = 0; i < 3; i++) m[i * 3 + k] = b[i];
            output[k] = Det(m) / d;
        }
        return output;
    }

    /// <summary>The unit part of d across the (orthonormal) directions, or null if d is (nearly) in their span.</summary>
    private static Vec3? OrthogonalTo(Vec3 dir, List<Vec3> basis)
    {
        double d0 = dir.X, d1 = dir.Y, d2 = dir.Z;
        foreach (var e in basis)
        {
            var s = d0 * e.X + d1 * e.Y + d2 * e.Z;
            d0 -= s * e.X; d1 -= s * e.Y; d2 -= s * e.Z;
        }
        var l = Hypot3(d0, d1, d2);
        return l > 1e-3 ? new Vec3(d0 / l, d1 / l, d2 / l) : null;
    }

    /// <summary>Orthonormal basis (columns of a 3 x 3 rotation, row-major) whose first k columns span the directions; returns k.</summary>
    private static int ConstraintBasis(List<Vec3> dirs, double[] R, int off)
    {
        var basis = new List<Vec3>();
        foreach (var d in dirs)
        {
            double v0 = d.X, v1 = d.Y, v2 = d.Z;
            foreach (var b in basis)
            {
                var s = v0 * b.X + v1 * b.Y + v2 * b.Z;
                v0 -= s * b.X; v1 -= s * b.Y; v2 -= s * b.Z;
            }
            var l = Hypot3(v0, v1, v2);
            if (l > 1e-3) basis.Add(new Vec3(v0 / l, v1 / l, v2 / l));
            if (basis.Count == 3) break;
        }
        var k = basis.Count;
        // Complete to a right-handed frame.
        Vec3[] axes = { new(1, 0, 0), new(0, 1, 0), new(0, 0, 1) };
        foreach (var e in axes)
        {
            if (basis.Count == 3) break;
            double v0 = e.X, v1 = e.Y, v2 = e.Z;
            foreach (var b in basis)
            {
                var s = v0 * b.X + v1 * b.Y + v2 * b.Z;
                v0 -= s * b.X; v1 -= s * b.Y; v2 -= s * b.Z;
            }
            var l = Hypot3(v0, v1, v2);
            if (l > 0.3) basis.Add(new Vec3(v0 / l, v1 / l, v2 / l));
        }
        for (var r = 0; r < 3; r++)
            for (var c = 0; c < 3; c++)
                R[off + r * 3 + c] = basis[c][r];
        return k;
    }

    /// <summary>The loads as nodal forces; also the total applied force and each load's meshed area.</summary>
    public static (double[] F, Vec3 Applied, double[] Areas) LoadVector(TetMesh mesh, StaticInput input)
    {
        var X = mesh.Nodes;
        var N = X.Length / 3;
        var F = new double[N * 3];
        var areas = new List<double>();
        for (var i = 0; i < input.Loads.Count; i++)
        {
            var ld = input.Loads[i];
            if (ld.Kind == "gravity")
            {
                var b = new[] { input.Density * ld.Accel.X, input.Density * ld.Accel.Y, input.Density * ld.Accel.Z };
                for (var e = 0; e < mesh.Tets.Length / 10; e++) Elements.AddBodyForce(X, mesh.Tets, e, b, F);
                areas.Add(0);
                continue;
            }
            var faces = new HashSet<int>(ld.Faces);
            var tris = new List<int>();
            for (var f = 0; f < mesh.TriFace.Length; f++)
                if (faces.Contains(mesh.TriFace[f])) tris.Add(f);
            if (tris.Count == 0) throw new StudyError($"Load {i + 1}: its faces are not in the mesh.");
            double area = 0;
            foreach (var f in tris) area += Elements.IntegrateTriangle(X, mesh.Tris, f);
            areas.Add(area);
            if (ld.Kind == "force" && ld.Dir.HasValue)
            {
                var dir = ld.Dir.Value;
                var l = Hypot3(dir.X, dir.Y, dir.Z);
                if (l == 0) l = 1;
                var t = new[] { ld.Total * dir.X / l / area, ld.Total * dir.Y / l / area, ld.Total * dir.Z / l / area };
                foreach (var f in tris)
                    Elements.IntegrateTriangle(X, mesh.Tris, f, (a, w, nx, ny, nz) =>
                    {
                        var n = mesh.Tris[f * 6 + a] * 3;
                        F[n] += t[0] * w; F[n + 1] += t[1] * w; F[n + 2] += t[2] * w;
                    });
                continue;
            }
            // Pressure (or a normal force as the pressure that adds up to it on a flat face): along the inward normal.
            var p = ld.Kind == "pressure" ? ld.Value : ld.Total / area;
            foreach (var f in tris)
                Elements.IntegrateTriangle(X, mesh.Tris, f, (a, w, nx, ny, nz) =>
                {
                    var n = mesh.Tris[f * 6 + a] * 3;
                    F[n] -= p * nx; F[n + 1] -= p * ny; F[n + 2] -= p * nz;
                });
        }
        var applied = new double[3];
        for (var v = 0; v < N; v++)
        {
            applied[0] += F[v * 3]; applied[1] += F[v * 3 + 1]; applied[2] += F[v * 3 + 2];
        }
        return (F, new Vec3(applied[0], applied[1], applied[2]), areas.ToArray());
    }

    public static StaticResult SolveStatic(TetMesh mesh, StaticInput input, Action<string, double>? progress = null, Action<string>? debug = null)
    {
        var t0 = NowMs();
        var X = mesh.Nodes;
        var N = X.Length / 3;
        if (!(input.E > 0) || !(input.Nu >= 0 && input.Nu < 0.5)) throw new StudyError("The material's elastic properties are not valid.");
        if (input.Fixtures.Count == 0) throw new StudyError("The study has no fixtures: the part is free to move. Add a fixture to hold it.");
        if (input.Loads.Count == 0) throw new StudyError("The study has no loads. Add a force, pressure or gravity.");
        var fixtureOf = new Dictionary<int, List<int>>();
        var constrained = ConstraintsOf(mesh, input.Fixtures, fixtureOf);
        var free = FreeMotions(mesh, constrained);
        var loaded = LoadVector(mesh, input);
        var F = loaded.F;
        var applied = loaded.Applied;
        var areas = loaded.Areas;
        var warnings = new List<string>();
        // A free rigid motion is acceptable only if the loads do no work on it (a pinned link pulled along its
        // length): it is then held by springs too weak to change the result. Otherwise the part would accelerate.
        string Texts() => string.Join(", ", free.Select(m => m.Text).Where(t => t != "").Distinct());
        if (free.Count > 0)
        {
            double[] ModeAt(FreeMotion m, int v)
            {
                var r0 = (X[v * 3] - m.C.X) / m.L;
                var r1 = (X[v * 3 + 1] - m.C.Y) / m.L;
                var r2 = (X[v * 3 + 2] - m.C.Z) / m.L;
                return new[]
                {
                    m.V[0] + m.V[4] * r2 - m.V[5] * r1,
                    m.V[1] + m.V[5] * r0 - m.V[3] * r2,
                    m.V[2] + m.V[3] * r1 - m.V[4] * r0,
                };
            }
            // The loads' work on the motion against what they could do at most (all of them along it where they act).
            var unbalanced = free.Any(m =>
            {
                double work = 0, most = 0;
                for (var v = 0; v < N; v++)
                {
                    if (!m.Has(v)) continue;
                    var f = Hypot3(F[v * 3], F[v * 3 + 1], F[v * 3 + 2]);
                    if (f == 0) continue;
                    var u = ModeAt(m, v);
                    work += F[v * 3] * u[0] + F[v * 3 + 1] * u[1] + F[v * 3 + 2] * u[2];
                    most += f * Hypot3(u[0], u[1], u[2]);
                }
                return Math.Abs(work) > 1e-3 * most;
            });
            if (unbalanced) throw new StudyError($"The fixtures do not hold the part against its loads: it is {Texts()}, and the loads would move it that way (an unstable study). Add fixtures (or change them) so that it cannot move or turn as a rigid body.");
            // What is left of that work comes from the mesh not being exactly symmetric: take it out of the loads.
            for (var pass = 0; pass < 2; pass++)
                foreach (var m in free)
                {
                    double fu = 0, uu = 0;
                    for (var v = 0; v < N; v++)
                    {
                        if (!m.Has(v)) continue;
                        var u = ModeAt(m, v);
                        fu += F[v * 3] * u[0] + F[v * 3 + 1] * u[1] + F[v * 3 + 2] * u[2];
                        uu += u[0] * u[0] + u[1] * u[1] + u[2] * u[2];
                    }
                    if (!(uu > 0)) continue;
                    for (var v = 0; v < N; v++)
                    {
                        if (!m.Has(v)) continue;
                        var u = ModeAt(m, v);
                        for (var c = 0; c < 3; c++) F[v * 3 + c] -= (fu / uu) * u[c];
                    }
                }
            var ap = new double[3];
            for (var v = 0; v < N; v++)
                for (var c = 0; c < 3; c++)
                    ap[c] += F[v * 3 + c];
            applied = new Vec3(ap[0], ap[1], ap[2]);
            warnings.Add($"The fixtures leave the part {Texts()}; the loads do not push it that way, so it was solved with weak springs holding that motion. Check that this is intended.");
        }

        // ---- assembly ----
        progress?.Invoke("Assembling", 0);
        var A = Amg.MeshPattern(N, mesh.Tets, 10);
        var lame = Elements.Lame(input.E, input.Nu);
        var lambda = lame.Lambda;
        var mu = lame.Mu;
        var Ke = new double[900];
        var ne = mesh.Tets.Length / 10;
        var slot = new int[100];
        for (var e = 0; e < ne; e++)
        {
            if (!Elements.ElementStiffness(X, mesh.Tets, e, lambda, mu, Ke)) throw new StudyError("The mesh has an inverted element. Try another mesh size.");
            for (var a = 0; a < 10; a++)
                for (var b = 0; b < 10; b++)
                    slot[a * 10 + b] = Amg.BlockAt(A, mesh.Tets[e * 10 + a], mesh.Tets[e * 10 + b]);
            for (var a = 0; a < 10; a++)
                for (var b = 0; b < 10; b++)
                {
                    var q = slot[a * 10 + b] * 9;
                    for (var i = 0; i < 3; i++)
                        for (var j = 0; j < 3; j++)
                            A.Val[q + i * 3 + j] += Ke[(a * 3 + i) * 30 + b * 3 + j];
                }
            if ((e & 4095) == 0) progress?.Invoke("Assembling", (double)e / ne);
        }
        // Rows of the constrained nodes as assembled, for the reactions.
        var reactionRows = new Dictionary<int, (int[] Cols, double[] Vals)>();
        foreach (var v in constrained.Keys)
        {
            var c0 = A.RowPtr[v];
            var c1 = A.RowPtr[v + 1];
            var cols = new int[c1 - c0];
            Array.Copy(A.Col, c0, cols, 0, c1 - c0);
            var vals = new double[(c1 - c0) * 9];
            Array.Copy(A.Val, c0 * 9, vals, 0, (c1 - c0) * 9);
            reactionRows[v] = (cols, vals);
        }
        var Forig = (double[])F.Clone();

        // ---- constraints: each constrained node in its own frame, the constrained directions removed ----
        var R = new double[N * 9];
        var k = new sbyte[N];
        for (var v = 0; v < N; v++) R[v * 9] = R[v * 9 + 4] = R[v * 9 + 8] = 1;
        foreach (var (v, dirs) in constrained) k[v] = (sbyte)ConstraintBasis(dirs, R, v * 9);
        var rotated = new bool[N];
        foreach (var v in constrained.Keys) rotated[v] = k[v] < 3;
        var tmp = new double[9];
        for (var i = 0; i < N; i++)
        {
            for (var q = A.RowPtr[i]; q < A.RowPtr[i + 1]; q++)
            {
                var j = A.Col[q];
                if (!rotated[i] && !rotated[j] && k[i] == 0 && k[j] == 0) continue;
                var o = q * 9;
                if (rotated[i] || rotated[j])
                {
                    // R_i^T A_ij R_j
                    for (var r = 0; r < 3; r++)
                        for (var c = 0; c < 3; c++)
                        {
                            double s = 0;
                            for (var m = 0; m < 3; m++)
                                for (var l = 0; l < 3; l++)
                                    s += R[i * 9 + m * 3 + r] * A.Val[o + m * 3 + l] * R[j * 9 + l * 3 + c];
                            tmp[r * 3 + c] = s;
                        }
                    Array.Copy(tmp, 0, A.Val, o, 9);
                }
                for (var r = 0; r < k[i]; r++)
                    for (var c = 0; c < 3; c++)
                        A.Val[o + r * 3 + c] = 0;
                for (var c = 0; c < k[j]; c++)
                    for (var r = 0; r < 3; r++)
                        A.Val[o + r * 3 + c] = 0;
            }
        }
        double diagScale = 0;
        for (var i = 0; i < N; i++)
        {
            var q = Amg.BlockAt(A, i, i) * 9;
            diagScale = Math.Max(diagScale, A.Val[q]);
            diagScale = Math.Max(diagScale, A.Val[q + 4]);
            diagScale = Math.Max(diagScale, A.Val[q + 8]);
        }
        if (free.Count > 0)
        {
            // Weak springs hold the free motions: on the free directions of the held nodes (they hardly move there),
            // or on every node of a piece nothing holds.
            var onHeld = free.All(m => constrained.Keys.Any(v => m.Has(v)));
            var ks = diagScale * (onHeld ? 1e-6 : 1e-10);
            for (var i = 0; i < N; i++)
            {
                if (onHeld ? k[i] == 0 : false) continue;
                var q = Amg.BlockAt(A, i, i) * 9;
                for (int r = k[i]; r < 3; r++) A.Val[q + r * 4] += ks;
            }
        }
        for (var i = 0; i < N; i++)
        {
            if (k[i] == 0) continue;
            var q = Amg.BlockAt(A, i, i) * 9;
            for (var r = 0; r < k[i]; r++) A.Val[q + r * 4] = diagScale;
            double f0 = F[i * 3], f1 = F[i * 3 + 1], f2 = F[i * 3 + 2];
            for (var r = 0; r < 3; r++)
                F[i * 3 + r] = r < k[i] ? 0 : R[i * 9 + r] * f0 + R[i * 9 + 3 + r] * f1 + R[i * 9 + 6 + r] * f2;
        }
        var tAsm = NowMs();

        // ---- solve ----
        progress?.Invoke("Preparing the solver", 0);
        Preconditioner M;
        try
        {
            M = Amg.SmoothedAggregation(A, X, new SmoothedAggregationOptions
            {
                Progress = f => progress?.Invoke("Preparing the solver", f),
                Debug = debug,
                Frames = R,
                Held = k,
            });
        }
        catch
        {
            M = Amg.BlockJacobi(A);
        }
        var tSetup = NowMs();
        var Ul = new double[N * 3];
        // Progress: the residual's fall from 1 to the tolerance (it may first rise above 1).
        static double Solved(double rel) => Math.Max(0, Math.Min(0.99, Math.Log10(1 / Math.Max(rel, 1e-12)) / 9));
        const int maxIter = 800;
        var res = Amg.Pcg(A, F, Ul, M, new PcgOptions
        {
            Tol = 1e-9, MaxIter = maxIter,
            Progress = (it, rel) => { if (it % 5 == 0) progress?.Invoke("Solving", Solved(rel)); },
        });
        if (!res.Converged && M.Levels > 1 && res.Iterations < maxIter)
        {
            // The multigrid broke down: fall back on the simple preconditioner (slow, but it does not depend on the
            // aggregation). Not when it merely converged slowly: block Jacobi would take far longer to fail too.
            M = Amg.BlockJacobi(A);
            res = Amg.Pcg(A, F, Ul, M, new PcgOptions
            {
                Tol = 1e-9, MaxIter = 20000,
                Progress = (it, rel) => { if (it % 25 == 0) progress?.Invoke("Solving", Solved(rel)); },
            });
        }
        if (!res.Converged && !(res.Residual < 1e-5))
        {
            throw new StudyError(input.Nu > 0.49
                ? $"The solver did not converge: the material's Poisson's ratio ({Js.Num(input.Nu)}) is so close to 0.5 that it is nearly incompressible, which this solver cannot handle. Use a Poisson's ratio of 0.49 or less."
                : "The solver did not converge. The study may be poorly constrained, or the mesh may have very poor elements: try another mesh size.");
        }
        var tSolve = NowMs();
        // Back to global directions.
        var U = new double[N * 3];
        for (var v = 0; v < N; v++)
            for (var r = 0; r < 3; r++)
                U[v * 3 + r] = R[v * 9 + r * 3] * Ul[v * 3] + R[v * 9 + r * 3 + 1] * Ul[v * 3 + 1] + R[v * 9 + r * 3 + 2] * Ul[v * 3 + 2];

        // ---- reactions ----
        var reactions = new double[input.Fixtures.Count][];
        for (var i = 0; i < reactions.Length; i++) reactions[i] = new double[3];
        foreach (var (v, row) in reactionRows)
        {
            var r = new[] { -Forig[v * 3], -Forig[v * 3 + 1], -Forig[v * 3 + 2] };
            for (var q = 0; q < row.Cols.Length; q++)
            {
                var j = row.Cols[q] * 3;
                var o = q * 9;
                for (var a = 0; a < 3; a++)
                    r[a] += row.Vals[o + a * 3] * U[j] + row.Vals[o + a * 3 + 1] * U[j + 1] + row.Vals[o + a * 3 + 2] * U[j + 2];
            }
            // A node held by several fixtures: the reaction along each direction held there (as the constraint frame
            // takes them) is shared equally by the fixtures that hold that direction (two fixed fixtures on one face,
            // a roller and a fixed face on their common edge), the first one gets what is left (the weak springs' share).
            var dirs = constrained[v];
            var who = fixtureOf[v];
            var own = new Dictionary<int, List<Vec3>>();
            for (var q = 0; q < dirs.Count; q++)
            {
                if (!own.TryGetValue(who[q], out var b)) own[who[q]] = b = new List<Vec3>();
                var d = OrthogonalTo(dirs[q], b);
                if (d.HasValue) b.Add(d.Value);
            }
            var basis = new List<Vec3>();
            for (var q = 0; q < dirs.Count && basis.Count < 3; q++)
            {
                var e = OrthogonalTo(dirs[q], basis);
                if (!e.HasValue) continue;
                var ev = e.Value;
                basis.Add(ev);
                var c = r[0] * ev.X + r[1] * ev.Y + r[2] * ev.Z;
                var sharers = new List<int>();
                foreach (var (f, b) in own)
                {
                    double sum = 0;
                    foreach (var x in b)
                    {
                        var dp = x.X * ev.X + x.Y * ev.Y + x.Z * ev.Z;
                        sum += dp * dp;
                    }
                    if (sum > 0.999) sharers.Add(f);
                }
                if (sharers.Count == 0) sharers.Add(who[q]);
                foreach (var f in sharers)
                    for (var a = 0; a < 3; a++)
                        reactions[f][a] += (c * ev[a]) / sharers.Count;
                for (var a = 0; a < 3; a++) r[a] -= c * ev[a];
            }
            for (var a = 0; a < 3; a++) reactions[who[0]][a] += r[a];
        }

        // ---- stresses ----
        progress?.Invoke("Computing stresses", 0);
        var S = new double[N * 6];
        var Eps = new double[N * 6];
        var count = new double[N];
        var strains = new double[60];
        for (var e = 0; e < ne; e++)
        {
            Elements.ElementNodeStrains(X, mesh.Tets, e, U, strains);
            for (var a = 0; a < 10; a++)
            {
                var v = mesh.Tets[e * 10 + a];
                count[v]++;
                for (var c = 0; c < 6; c++) Eps[v * 6 + c] += strains[a * 6 + c];
            }
        }
        var vonMises = new double[N];
        var p1 = new double[N];
        var p2 = new double[N];
        var p3 = new double[N];
        var strain = new double[N];
        for (var v = 0; v < N; v++)
        {
            var n = count[v] != 0 ? count[v] : 1;
            double exx = Eps[v * 6] / n, eyy = Eps[v * 6 + 1] / n, ezz = Eps[v * 6 + 2] / n;
            double exy = Eps[v * 6 + 3] / n, eyz = Eps[v * 6 + 4] / n, ezx = Eps[v * 6 + 5] / n;
            var tr = exx + eyy + ezz;
            double sxx = lambda * tr + 2 * mu * exx, syy = lambda * tr + 2 * mu * eyy, szz = lambda * tr + 2 * mu * ezz;
            double sxy = 2 * mu * exy, syz = 2 * mu * eyz, szx = 2 * mu * ezx;
            S[v * 6] = sxx; S[v * 6 + 1] = syy; S[v * 6 + 2] = szz;
            S[v * 6 + 3] = sxy; S[v * 6 + 4] = syz; S[v * 6 + 5] = szx;
            vonMises[v] = Math.Sqrt(0.5 * ((sxx - syy) * (sxx - syy) + (syy - szz) * (syy - szz) + (szz - sxx) * (szz - sxx)) + 3 * (sxy * sxy + syz * syz + szx * szx));
            var pr = Elements.Principal(sxx, syy, szz, sxy, syz, szx);
            p1[v] = pr[0]; p2[v] = pr[1]; p3[v] = pr[2];
            var m = tr / 3;
            var dev = (exx - m) * (exx - m) + (eyy - m) * (eyy - m) + (ezz - m) * (ezz - m) + 2 * (exy * exy + eyz * eyz + ezx * ezx);
            strain[v] = Math.Sqrt((2.0 / 3) * dev);
        }
        var tEnd = NowMs();
        var reactionsOut = new Vec3[reactions.Length];
        for (var i = 0; i < reactions.Length; i++) reactionsOut[i] = new Vec3(reactions[i][0], reactions[i][1], reactions[i][2]);
        return new StaticResult
        {
            U = U, VonMises = vonMises, P1 = p1, P2 = p2, P3 = p3, Strain = strain, Stress = S,
            Reactions = reactionsOut, Applied = applied, LoadAreas = areas, Dofs = N * 3, Warnings = warnings,
            Iterations = res.Iterations, Residual = res.Residual, Solver = M.Description,
            Ms = new StaticMs { Assemble = tAsm - t0, Setup = tSetup - tAsm, Solve = tSolve - tSetup, Stress = tEnd - tSolve },
        };
    }
}
