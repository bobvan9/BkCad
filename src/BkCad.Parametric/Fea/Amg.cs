// Ported from reference/everything/src/parametric/src/fea/amg.ts (AGPL-3.0-only).
// Sparse block matrices and the linear solver: preconditioned conjugate
// gradients with a smoothed aggregation algebraic multigrid preconditioner
// (Vanek, Mandel and Brezina 1996) built for elasticity: nodes are grouped
// into aggregates, each aggregate's six rigid body motions (three
// translations, three rotations) span its coarse degrees of freedom, and the
// tentative prolongator is smoothed with one damped block Jacobi step. A
// V-cycle with block Gauss-Seidel smoothing (forward before, backward after:
// symmetric, so conjugate gradients may use it) and a dense Cholesky solve on
// the coarsest level. Block Jacobi is kept as a fallback preconditioner.
//
// Matrices are stored in block rows: the fine level in 3 x 3 node blocks,
// coarse levels in 6 x 6 aggregate blocks.

using System.Diagnostics;

namespace BkCad.Parametric.Fea;

public sealed class BlockMatrix
{
    /// <summary>Block rows (= block columns).</summary>
    public int N { get; set; }
    /// <summary>Block size.</summary>
    public int B { get; set; }
    public int[] RowPtr { get; set; } = Array.Empty<int>();
    public int[] Col { get; set; } = Array.Empty<int>();
    /// <summary>B * B values per block, row-major.</summary>
    public double[] Val { get; set; } = Array.Empty<double>();
}

/// <summary>Prolongator: N fine block rows of size B, M coarse block columns of size C.</summary>
public sealed class Prolongator
{
    public int N { get; set; }
    public int M { get; set; }
    public int B { get; set; }
    public int C { get; set; }
    public int[] RowPtr { get; set; } = Array.Empty<int>();
    public int[] Col { get; set; } = Array.Empty<int>();
    public double[] Val { get; set; } = Array.Empty<double>();
}

public static class Amg
{
    /// <summary>y = A x</summary>
    public static void Matvec(BlockMatrix A, double[] x, double[] y)
    {
        var n = A.N;
        var b = A.B;
        var rowPtr = A.RowPtr;
        var col = A.Col;
        var val = A.Val;
        if (b == 3)
        {
            for (var i = 0; i < n; i++)
            {
                double y0 = 0, y1 = 0, y2 = 0;
                for (var q = rowPtr[i]; q < rowPtr[i + 1]; q++)
                {
                    var j = col[q] * 3;
                    var v = q * 9;
                    double x0 = x[j], x1 = x[j + 1], x2 = x[j + 2];
                    y0 += val[v] * x0 + val[v + 1] * x1 + val[v + 2] * x2;
                    y1 += val[v + 3] * x0 + val[v + 4] * x1 + val[v + 5] * x2;
                    y2 += val[v + 6] * x0 + val[v + 7] * x1 + val[v + 8] * x2;
                }
                y[i * 3] = y0; y[i * 3 + 1] = y1; y[i * 3 + 2] = y2;
            }
            return;
        }
        var bb = b * b;
        if (b == 6)
        {
            // Coarse levels: the same sums with the six x values in registers.
            for (var i = 0; i < n; i++)
            {
                for (var r = 0; r < 6; r++) y[i * 6 + r] = 0;
                for (var q = rowPtr[i]; q < rowPtr[i + 1]; q++)
                {
                    var j = col[q] * 6;
                    var v = q * 36;
                    double x0 = x[j], x1 = x[j + 1], x2 = x[j + 2], x3 = x[j + 3], x4 = x[j + 4], x5 = x[j + 5];
                    for (var r = 0; r < 6; r++)
                    {
                        var w = v + r * 6;
                        y[i * 6 + r] += val[w] * x0 + val[w + 1] * x1 + val[w + 2] * x2 + val[w + 3] * x3 + val[w + 4] * x4 + val[w + 5] * x5;
                    }
                }
            }
            return;
        }
        for (var i = 0; i < n; i++)
        {
            for (var r = 0; r < b; r++) y[i * b + r] = 0;
            for (var q = rowPtr[i]; q < rowPtr[i + 1]; q++)
            {
                var j = col[q] * b;
                var v = q * bb;
                for (var r = 0; r < b; r++)
                {
                    double s = 0;
                    for (var c = 0; c < b; c++) s += val[v + r * b + c] * x[j + c];
                    y[i * b + r] += s;
                }
            }
        }
    }

    /// <summary>Sparsity pattern of the node blocks of a mesh (nodes sharing an element), columns sorted.</summary>
    public static BlockMatrix MeshPattern(int nNodes, int[] elems, int perElem)
    {
        var ne = elems.Length / perElem;
        var start = new int[nNodes + 1];
        for (var q = 0; q < elems.Length; q++) start[elems[q] + 1]++;
        for (var i = 0; i < nNodes; i++) start[i + 1] += start[i];
        var fill = (int[])start.Clone();
        var items = new int[elems.Length];
        for (var e = 0; e < ne; e++)
            for (var k = 0; k < perElem; k++)
                items[fill[elems[e * perElem + k]]++] = e;
        var stamp = new int[nNodes];
        Array.Fill(stamp, -1);
        var rowPtr = new int[nNodes + 1];
        var cols = new List<int>();
        var row = new List<int>();
        for (var i = 0; i < nNodes; i++)
        {
            row.Clear();
            for (var q = start[i]; q < start[i + 1]; q++)
            {
                var e = items[q];
                for (var k = 0; k < perElem; k++)
                {
                    var j = elems[e * perElem + k];
                    if (stamp[j] != i) { stamp[j] = i; row.Add(j); }
                }
            }
            row.Sort();
            cols.AddRange(row);
            rowPtr[i + 1] = cols.Count;
        }
        var col = cols.ToArray();
        return new BlockMatrix { N = nNodes, B = 3, RowPtr = rowPtr, Col = col, Val = new double[col.Length * 9] };
    }

    /// <summary>Position of block (i, j) in A, or -1.</summary>
    public static int BlockAt(BlockMatrix A, int i, int j)
    {
        var lo = A.RowPtr[i];
        var hi = A.RowPtr[i + 1] - 1;
        var col = A.Col;
        while (lo <= hi)
        {
            var m = (lo + hi) >> 1;
            var c = col[m];
            if (c == j) return m;
            if (c < j) lo = m + 1;
            else hi = m - 1;
        }
        return -1;
    }

    // ---------- small dense helpers ----------

    /// <summary>Inverse of a symmetric positive b x b block (Gauss-Jordan); a singular one gives the inverse of its diagonal part where possible.</summary>
    private static void InvertBlock(double[] src, int off, int b, double[] @out, int oOff)
    {
        var a = new double[b * b * 2];
        for (var r = 0; r < b; r++)
        {
            for (var c = 0; c < b; c++) a[r * 2 * b + c] = src[off + r * b + c];
            a[r * 2 * b + b + r] = 1;
        }
        double scale = 0;
        for (var r = 0; r < b; r++) scale = Math.Max(scale, Math.Abs(src[off + r * b + r]));
        for (var c = 0; c < b; c++)
        {
            int p = c;
            var pv = Math.Abs(a[c * 2 * b + c]);
            for (var r = c + 1; r < b; r++)
            {
                var v = Math.Abs(a[r * 2 * b + c]);
                if (v > pv) { pv = v; p = r; }
            }
            if (!(pv > 1e-12 * scale) || !(pv > 0))
            {
                // A degree of freedom with no stiffness (a dummy coarse one): leave it alone.
                for (var r = 0; r < b; r++) a[r * 2 * b + c] = r == c ? 1 : 0;
                for (var k = 0; k < 2 * b; k++) a[c * 2 * b + k] = k == c || k == b + c ? 1 : 0;
                for (var r = 0; r < b; r++) if (r != c) a[r * 2 * b + b + c] = 0;
                continue;
            }
            if (p != c)
                for (var k = 0; k < 2 * b; k++)
                {
                    var t = a[c * 2 * b + k];
                    a[c * 2 * b + k] = a[p * 2 * b + k];
                    a[p * 2 * b + k] = t;
                }
            var d = a[c * 2 * b + c];
            for (var k = 0; k < 2 * b; k++) a[c * 2 * b + k] /= d;
            for (var r = 0; r < b; r++)
            {
                if (r == c) continue;
                var f = a[r * 2 * b + c];
                if (f == 0) continue;
                for (var k = 0; k < 2 * b; k++) a[r * 2 * b + k] -= f * a[c * 2 * b + k];
            }
        }
        for (var r = 0; r < b; r++)
            for (var c = 0; c < b; c++)
                @out[oOff + r * b + c] = a[r * 2 * b + b + c];
    }

    private static double[] BlockDiagInverse(BlockMatrix A)
    {
        var n = A.N;
        var b = A.B;
        var bb = b * b;
        var output = new double[n * bb];
        for (var i = 0; i < n; i++)
        {
            var q = BlockAt(A, i, i);
            if (q < 0)
            {
                for (var r = 0; r < b; r++) output[i * bb + r * b + r] = 1;
                continue;
            }
            InvertBlock(A.Val, q * bb, b, output, i * bb);
        }
        return output;
    }

    // ---------- multigrid ----------

    /// <summary>Strength of connection for aggregation (relative block norm).</summary>
    private const double THETA = 0.08;

    private sealed class Level
    {
        public BlockMatrix A = null!;
        public double[] Dinv = null!;
        public Prolongator? P;
        /// <summary>Work vectors.</summary>
        public double[] X = null!;
        public double[] R = null!;
        public double[] T = null!;
    }

    /// <summary>Block Jacobi preconditioner.</summary>
    public static Preconditioner BlockJacobi(BlockMatrix A)
    {
        var D = BlockDiagInverse(A);
        var b = A.B;
        var bb = b * b;
        return new Preconditioner
        {
            Levels = 1,
            Description = "block Jacobi",
            Apply = (r, z) =>
            {
                for (var i = 0; i < A.N; i++)
                    for (var p = 0; p < b; p++)
                    {
                        double s = 0;
                        for (var c = 0; c < b; c++) s += D[i * bb + p * b + c] * r[i * b + c];
                        z[i * b + p] = s;
                    }
            },
        };
    }

    /// <summary>
    /// Smoothed aggregation multigrid for a 3D elasticity matrix in node blocks,
    /// with the nodes' coordinates for the rigid body motions.
    /// </summary>
    public static Preconditioner SmoothedAggregation(BlockMatrix A, double[] coords, SmoothedAggregationOptions? opts = null)
    {
        opts ??= new SmoothedAggregationOptions();
        var coarsest = opts.Coarsest;
        // Rigid body motions of each node, about the centroid and scaled to the part's size (well conditioned).
        var n0 = A.N;
        double c0x = 0, c0y = 0, c0z = 0;
        for (var i = 0; i < n0; i++)
        {
            c0x += coords[i * 3] / n0;
            c0y += coords[i * 3 + 1] / n0;
            c0z += coords[i * 3 + 2] / n0;
        }
        double L = 0;
        for (var i = 0; i < n0; i++)
            L = Math.Max(L, Math.Sqrt((coords[i * 3] - c0x) * (coords[i * 3] - c0x) + (coords[i * 3 + 1] - c0y) * (coords[i * 3 + 1] - c0y) + (coords[i * 3 + 2] - c0z) * (coords[i * 3 + 2] - c0z)));
        if (L == 0) L = 1;
        // B: per node b x 6 (row-major).
        var B = new double[n0 * 18];
        for (var i = 0; i < n0; i++)
        {
            double x = (coords[i * 3] - c0x) / L, y = (coords[i * 3 + 1] - c0y) / L, z = (coords[i * 3 + 2] - c0z) / L;
            // u = t + w x r: rows ux, uy, uz; columns tx, ty, tz, wx, wy, wz.
            double[] bi = { 1, 0, 0, 0, z, -y, 0, 1, 0, -z, 0, x, 0, 0, 1, y, -x, 0 };
            Array.Copy(bi, 0, B, i * 18, 18);
            // The motions in the node's own frame (R^T B), none in the held directions.
            var R = opts.Frames;
            var k = (int)(opts.Held?[i] ?? 0);
            if (R != null && (k != 0 || R[i * 9] != 1 || R[i * 9 + 4] != 1 || R[i * 9 + 8] != 1))
            {
                var g = new double[18];
                Array.Copy(B, i * 18, g, 0, 18);
                for (var r = 0; r < 3; r++)
                    for (var j = 0; j < 6; j++)
                        B[i * 18 + r * 6 + j] = r < k ? 0 : R[i * 9 + r] * g[j] + R[i * 9 + 3 + r] * g[6 + j] + R[i * 9 + 6 + r] * g[12 + j];
            }
        }
        var levels = new List<Level>();
        var cur = A;
        for (var depth = 0; depth < 12; depth++)
        {
            var Dinv = BlockDiagInverse(cur);
            var N = cur.N * cur.B;
            var lvl = new Level
            {
                A = cur, Dinv = Dinv, P = null,
                X = new double[N], R = new double[N], T = new double[N],
            };
            levels.Add(lvl);
            if (N <= coarsest) break;
            var sw = Stopwatch.StartNew();
            void Lap(string what)
            {
                if (opts.Debug == null) return;
                var n = sw.Elapsed.TotalMilliseconds;
                opts.Debug($"level {depth} {what}: {n.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)} ms");
                sw.Restart();
            }
            var agg = Aggregate(cur, depth == 0 ? THETA : THETA * Math.Pow(0.5, depth));
            Lap($"aggregate ({agg.Count} of {cur.N})");
            if (agg.Count * 6 >= N * 0.8 || agg.Count < 2) break;
            var (P, Bc) = Tentative(cur.B, agg, B);
            Lap("tentative");
            var Ps = SmoothProlongator(cur, Dinv, P);
            Lap($"smooth ({Ps.Col.Length} blocks)");
            var Ac = Galerkin(cur, Ps);
            Lap($"galerkin ({Ac.Col.Length} blocks)");
            lvl.P = Ps;
            B = Bc;
            cur = Ac;
            opts.Progress?.Invoke(Math.Min(0.9, (depth + 1) / 4.0));
        }
        // Coarsest level: dense Cholesky (with a tiny shift if the level has dummy degrees of freedom).
        var last = levels[levels.Count - 1];
        var dense = DenseCholesky(last.A);
        void Vcycle(int k, double[] b, double[] x)
        {
            var lv = levels[k];
            if (k == levels.Count - 1) { dense(b, x); return; }
            Array.Clear(x);
            GaussSeidel(lv.A, lv.Dinv, b, x, true);
            Matvec(lv.A, x, lv.T);
            for (var i = 0; i < b.Length; i++) lv.R[i] = b[i] - lv.T[i];
            var nx = levels[k + 1];
            var rc = new double[nx.A.N * nx.A.B];
            Restrict(lv.P!, lv.R, rc);
            var xc = new double[rc.Length];
            Vcycle(k + 1, rc, xc);
            ProlongAdd(lv.P!, xc, x);
            GaussSeidel(lv.A, lv.Dinv, b, x, false);
        }
        return new Preconditioner
        {
            Levels = levels.Count,
            Description = $"smoothed aggregation multigrid, {levels.Count} levels ({string.Join(", ", levels.Select(l => (l.A.N * l.A.B).ToString()))} unknowns)",
            Apply = (r, z) => Vcycle(0, r, z),
        };
    }

    private static (int[] Of, int Count) Aggregate(BlockMatrix A, double theta)
    {
        var n = A.N;
        var b = A.B;
        var rowPtr = A.RowPtr;
        var col = A.Col;
        var val = A.Val;
        var bb = b * b;
        double Norm(int q)
        {
            double s = 0;
            for (var k = 0; k < bb; k++) { var v = val[q * bb + k]; s += v * v; }
            return Math.Sqrt(s);
        }
        var diag = new double[n];
        for (var i = 0; i < n; i++)
        {
            var q = BlockAt(A, i, i);
            diag[i] = q >= 0 ? Norm(q) : 0;
        }
        bool Strong(int i, int q)
        {
            var j = col[q];
            return j != i && Norm(q) > theta * Math.Sqrt(diag[i] * diag[j]);
        }
        var of = new int[n];
        Array.Fill(of, -1);
        var count = 0;
        // Pass 1: whole neighbourhoods.
        for (var i = 0; i < n; i++)
        {
            if (of[i] >= 0) continue;
            var free = true;
            var any = false;
            for (var q = rowPtr[i]; q < rowPtr[i + 1]; q++)
                if (Strong(i, q))
                {
                    any = true;
                    if (of[col[q]] >= 0) { free = false; break; }
                }
            if (!free || !any) continue;
            of[i] = count;
            for (var q = rowPtr[i]; q < rowPtr[i + 1]; q++)
                if (Strong(i, q)) of[col[q]] = count;
            count++;
        }
        // Pass 2: the rest join the neighbouring aggregate they are most strongly connected to.
        var pass1 = (int[])of.Clone();
        for (var i = 0; i < n; i++)
        {
            if (of[i] >= 0) continue;
            var best = -1;
            double bv = 0;
            for (var q = rowPtr[i]; q < rowPtr[i + 1]; q++)
            {
                var j = col[q];
                if (j == i || pass1[j] < 0) continue;
                var dd = diag[i] * diag[j];
                var v = Norm(q) / Math.Sqrt(dd != 0 ? dd : 1);
                if (v > bv) { bv = v; best = pass1[j]; }
            }
            if (best >= 0) of[i] = best;
        }
        // Pass 3: whatever is left (isolated groups) makes aggregates of its own.
        for (var i = 0; i < n; i++)
        {
            if (of[i] >= 0) continue;
            of[i] = count;
            for (var q = rowPtr[i]; q < rowPtr[i + 1]; q++)
                if (of[col[q]] < 0) of[col[q]] = count;
            count++;
        }
        return (of, count);
    }

    /// <summary>
    /// Tentative prolongator: per aggregate, the rigid body motions of its nodes
    /// orthonormalised (QR); R becomes the coarse level's rigid body motions.
    /// </summary>
    private static (Prolongator P, double[] Bc) Tentative(int b, (int[] Of, int Count) agg, double[] B)
    {
        var of = agg.Of;
        var count = agg.Count;
        var n = of.Length;
        var members = new List<int>[count];
        for (var a = 0; a < count; a++) members[a] = new List<int>();
        for (var i = 0; i < n; i++) members[of[i]].Add(i);
        const int c = 6;
        var val = new double[n * b * c];
        var Bc = new double[count * c * c];
        for (var a = 0; a < count; a++)
        {
            var nodes = members[a];
            var rows = nodes.Count * b;
            // Q: rows x 6, column-major for Gram-Schmidt.
            var Q = new double[rows * c];
            for (var k = 0; k < nodes.Count; k++)
            {
                var i = nodes[k];
                for (var r = 0; r < b; r++)
                    for (var j = 0; j < c; j++)
                        Q[j * rows + k * b + r] = B[i * b * c + r * c + j];
            }
            var R = new double[c * c];
            double reference = 0;
            for (var j = 0; j < c; j++)
            {
                double s = 0;
                for (var r = 0; r < rows; r++) { var qv = Q[j * rows + r]; s += qv * qv; }
                reference = Math.Max(reference, Math.Sqrt(s));
            }
            for (var j = 0; j < c; j++)
            {
                // Twice, for orthogonality to machine precision.
                for (var pass = 0; pass < 2; pass++)
                {
                    for (var k = 0; k < j; k++)
                    {
                        double d = 0;
                        for (var r = 0; r < rows; r++) d += Q[k * rows + r] * Q[j * rows + r];
                        R[k * c + j] += d;
                        for (var r = 0; r < rows; r++) Q[j * rows + r] -= d * Q[k * rows + r];
                    }
                }
                double sj = 0;
                for (var r = 0; r < rows; r++) { var qv = Q[j * rows + r]; sj += qv * qv; }
                sj = Math.Sqrt(sj);
                if (sj > 1e-10 * reference)
                {
                    R[j * c + j] = sj;
                    for (var r = 0; r < rows; r++) Q[j * rows + r] /= sj;
                }
                else
                {
                    // Dependent motion (too few nodes to tell it apart): a dummy coarse unknown.
                    for (var r = 0; r < rows; r++) Q[j * rows + r] = 0;
                }
            }
            for (var k = 0; k < nodes.Count; k++)
            {
                var i = nodes[k];
                for (var r = 0; r < b; r++)
                    for (var j = 0; j < c; j++)
                        val[i * b * c + r * c + j] = Q[j * rows + k * b + r];
            }
            Array.Copy(R, 0, Bc, a * c * c, c * c);
        }
        var rowPtr = new int[n + 1];
        for (var i = 0; i < n; i++) rowPtr[i + 1] = i + 1;
        return (new Prolongator { N = n, M = count, B = b, C = c, RowPtr = rowPtr, Col = (int[])of.Clone(), Val = val }, Bc);
    }

    /// <summary>Largest eigenvalue of D^-1 A, by power iteration.</summary>
    private static double SpectralRadius(BlockMatrix A, double[] Dinv)
    {
        var N = A.N * A.B;
        var b = A.B;
        var bb = b * b;
        var x = new double[N];
        for (var i = 0; i < N; i++) x[i] = Math.Sin(i * 12.9898 + 1) + 1.1;
        var y = new double[N];
        double lam = 1;
        for (var it = 0; it < 15; it++)
        {
            double nx = 0;
            for (var i = 0; i < N; i++) nx += x[i] * x[i];
            nx = Math.Sqrt(nx);
            for (var i = 0; i < N; i++) x[i] /= nx;
            Matvec(A, x, y);
            var z = new double[N];
            for (var i = 0; i < A.N; i++)
                for (var p = 0; p < b; p++)
                {
                    double s = 0;
                    for (var c = 0; c < b; c++) s += Dinv[i * bb + p * b + c] * y[i * b + c];
                    z[i * b + p] = s;
                }
            double nz = 0;
            for (var i = 0; i < N; i++) nz += z[i] * z[i];
            lam = Math.Sqrt(nz);
            x = z;
        }
        return lam;
    }

    /// <summary>P = (I - w D^-1 A) P0, with w = 4 / (3 rho(D^-1 A)).</summary>
    private static Prolongator SmoothProlongator(BlockMatrix A, double[] Dinv, Prolongator P0)
    {
        var w = 4 / 3 / SpectralRadius(A, Dinv);
        var n = A.N;
        var b = A.B;
        var rowPtr = A.RowPtr;
        var col = A.Col;
        var val = A.Val;
        var c = P0.C;
        var bb = b * b;
        var bc = b * c;
        var outPtr = new int[n + 1];
        var outCol = new int[Math.Max(16, n * 8)];
        var outVal = new double[outCol.Length * bc];
        var nnz = 0;
        // (A P0) row block i in a dense accumulator over the coarse columns, with the columns it touches.
        var acc = new double[P0.M * bc];
        var mark = new int[P0.M];
        Array.Fill(mark, -1);
        var rows = new List<int>();
        for (var i = 0; i < n; i++)
        {
            rows.Clear();
            // (A P0) row block i: sum over j of A_ij P0_j (P0 has one block per row).
            for (var q = rowPtr[i]; q < rowPtr[i + 1]; q++)
            {
                var j = col[q];
                var J = P0.Col[j];
                var o = J * bc;
                if (mark[J] != i)
                {
                    mark[J] = i;
                    rows.Add(J);
                    Array.Clear(acc, o, bc);
                }
                for (var r = 0; r < b; r++)
                    for (var k = 0; k < c; k++)
                    {
                        double s = 0;
                        for (var m = 0; m < b; m++) s += val[q * bb + r * b + m] * P0.Val[j * bc + m * c + k];
                        acc[o + r * c + k] += s;
                    }
            }
            var own = P0.Col[i];
            var hasOwn = mark[own] == i;
            if (!hasOwn) rows.Add(own);
            rows.Sort();
            if (nnz + rows.Count > outCol.Length)
            {
                var size = Math.Max(outCol.Length * 2, nnz + rows.Count);
                var gc = new int[size];
                Array.Copy(outCol, gc, outCol.Length);
                outCol = gc;
                var gv = new double[size * bc];
                Array.Copy(outVal, gv, outVal.Length);
                outVal = gv;
            }
            foreach (var J in rows)
            {
                // -w D^-1 (A P0)
                var t = nnz * bc;
                var o = J * bc;
                if (J != own || hasOwn)
                    for (var r = 0; r < b; r++)
                        for (var k = 0; k < c; k++)
                        {
                            double s = 0;
                            for (var m = 0; m < b; m++) s += Dinv[i * bb + r * b + m] * acc[o + m * c + k];
                            outVal[t + r * c + k] = -w * s;
                        }
                if (J == own)
                    for (var r = 0; r < bc; r++) outVal[t + r] += P0.Val[i * bc + r];
                outCol[nnz++] = J;
            }
            outPtr[i + 1] = nnz;
        }
        var finalCol = new int[nnz];
        Array.Copy(outCol, finalCol, nnz);
        var finalVal = new double[nnz * bc];
        Array.Copy(outVal, finalVal, nnz * bc);
        return new Prolongator { N = n, M = P0.M, B = b, C = c, RowPtr = outPtr, Col = finalCol, Val = finalVal };
    }

    /// <summary>
    /// Coarse matrix P^T A P (A symmetric): the pattern first, then fine row by
    /// fine row, (A P)_i in a dense accumulator over the coarse columns and
    /// P_iI^T (A P)_iJ added into the upper blocks (J >= I) of the coarse row,
    /// which are mirrored into the lower ones at the end.
    /// </summary>
    public static BlockMatrix Galerkin(BlockMatrix A, Prolongator P)
    {
        var n = A.N;
        var b = A.B;
        var rowPtr = A.RowPtr;
        var col = A.Col;
        var val = A.Val;
        var M = P.M;
        var c = P.C;
        var bb = b * b;
        var bc = b * c;
        var cc = c * c;
        var mark = new int[M];
        Array.Fill(mark, -1);
        // Pattern of A P: coarse columns of each fine row.
        var apPtr = new int[n + 1];
        var apCol = new int[Math.Max(16, n * 8)];
        var na = 0;
        for (var i = 0; i < n; i++)
        {
            for (var q = rowPtr[i]; q < rowPtr[i + 1]; q++)
            {
                var j = col[q];
                for (var p = P.RowPtr[j]; p < P.RowPtr[j + 1]; p++)
                {
                    var J = P.Col[p];
                    if (mark[J] == i) continue;
                    mark[J] = i;
                    if (na == apCol.Length)
                    {
                        var g = new int[na * 2];
                        Array.Copy(apCol, g, apCol.Length);
                        apCol = g;
                    }
                    apCol[na++] = J;
                }
            }
            apPtr[i + 1] = na;
        }
        // Pattern of the coarse matrix: row I gathers the columns of (A P)_i over the fine rows i that P maps to I.
        var tPtr = new int[M + 1];
        for (var p = 0; p < P.Col.Length; p++) tPtr[P.Col[p] + 1]++;
        for (var I = 0; I < M; I++) tPtr[I + 1] += tPtr[I];
        var tRow = new int[P.Col.Length];
        {
            var fill = (int[])tPtr.Clone();
            for (var i = 0; i < n; i++)
                for (var p = P.RowPtr[i]; p < P.RowPtr[i + 1]; p++)
                    tRow[fill[P.Col[p]]++] = i;
        }
        Array.Fill(mark, -1);
        var rp = new int[M + 1];
        var cl = new int[Math.Max(16, M * 16)];
        var nnz = 0;
        for (var I = 0; I < M; I++)
        {
            var s0 = nnz;
            for (var t = tPtr[I]; t < tPtr[I + 1]; t++)
            {
                var i = tRow[t];
                for (var q = apPtr[i]; q < apPtr[i + 1]; q++)
                {
                    var J = apCol[q];
                    if (mark[J] == I) continue;
                    mark[J] = I;
                    if (nnz == cl.Length)
                    {
                        var g = new int[nnz * 2];
                        Array.Copy(cl, g, cl.Length);
                        cl = g;
                    }
                    cl[nnz++] = J;
                }
            }
            Array.Sort(cl, s0, nnz - s0);
            rp[I + 1] = nnz;
        }
        var clFinal = new int[nnz];
        Array.Copy(cl, clFinal, nnz);
        var vl = new double[nnz * cc];
        int Find(int I, int J)
        {
            var lo = rp[I];
            var hi = rp[I + 1] - 1;
            while (lo <= hi)
            {
                var m = (lo + hi) >> 1;
                var x = clFinal[m];
                if (x == J) return m;
                if (x < J) lo = m + 1;
                else hi = m - 1;
            }
            return -1;
        }
        // Values.
        var acc = new double[M * bc];
        var Pv = P.Val;
        for (var i = 0; i < n; i++)
        {
            var a0 = apPtr[i];
            var a1 = apPtr[i + 1];
            for (var q = a0; q < a1; q++) Array.Clear(acc, apCol[q] * bc, bc);
            for (var q = rowPtr[i]; q < rowPtr[i + 1]; q++)
            {
                var j = col[q];
                var av = q * bb;
                for (var p = P.RowPtr[j]; p < P.RowPtr[j + 1]; p++)
                {
                    var o = P.Col[p] * bc;
                    var pv = p * bc;
                    for (var r = 0; r < b; r++)
                    {
                        var ar = av + r * b;
                        var orow = o + r * c;
                        for (var m = 0; m < b; m++)
                        {
                            var x = val[ar + m];
                            if (x == 0) continue;
                            var pm = pv + m * c;
                            if (c == 6)
                            {
                                acc[orow] += x * Pv[pm]; acc[orow + 1] += x * Pv[pm + 1]; acc[orow + 2] += x * Pv[pm + 2];
                                acc[orow + 3] += x * Pv[pm + 3]; acc[orow + 4] += x * Pv[pm + 4]; acc[orow + 5] += x * Pv[pm + 5];
                            }
                            else
                                for (var k = 0; k < c; k++) acc[orow + k] += x * Pv[pm + k];
                        }
                    }
                }
            }
            for (var p = P.RowPtr[i]; p < P.RowPtr[i + 1]; p++)
            {
                var I = P.Col[p];
                var pv = p * bc;
                for (var q = a0; q < a1; q++)
                {
                    var J = apCol[q];
                    if (J < I) continue;
                    var d = Find(I, J) * cc;
                    var o = J * bc;
                    // P_iI^T (b x c)^T * (A P)_iJ (b x c)
                    for (var m = 0; m < b; m++)
                    {
                        var pm = pv + m * c;
                        var om = o + m * c;
                        for (var r = 0; r < c; r++)
                        {
                            var x = Pv[pm + r];
                            if (x == 0) continue;
                            var dr = d + r * c;
                            if (c == 6)
                            {
                                vl[dr] += x * acc[om]; vl[dr + 1] += x * acc[om + 1]; vl[dr + 2] += x * acc[om + 2];
                                vl[dr + 3] += x * acc[om + 3]; vl[dr + 4] += x * acc[om + 4]; vl[dr + 5] += x * acc[om + 5];
                            }
                            else
                                for (var k = 0; k < c; k++) vl[dr + k] += x * acc[om + k];
                        }
                    }
                }
            }
        }
        // Lower blocks from the upper ones.
        for (var I = 0; I < M; I++)
        {
            for (var q = rp[I]; q < rp[I + 1]; q++)
            {
                var J = clFinal[q];
                if (J <= I) continue;
                var d = Find(J, I) * cc;
                var s = q * cc;
                for (var r = 0; r < c; r++)
                    for (var k = 0; k < c; k++)
                        vl[d + k * c + r] = vl[s + r * c + k];
            }
        }
        for (var I = 0; I < M; I++)
        {
            // A dummy coarse unknown (no stiffness) gets a unit diagonal so the level stays solvable.
            var f = Find(I, I);
            if (f >= 0)
            {
                var d = f * cc;
                double scale = 0;
                for (var r = 0; r < c; r++) scale = Math.Max(scale, vl[d + r * c + r]);
                for (var r = 0; r < c; r++)
                    if (!(vl[d + r * c + r] > 1e-12 * scale))
                    {
                        double off = 0;
                        for (var k = 0; k < c; k++) off += Math.Abs(vl[d + r * c + k]);
                        if (off <= 1e-12 * scale) vl[d + r * c + r] = scale != 0 ? scale : 1;
                    }
            }
        }
        return new BlockMatrix { N = P.M, B = c, RowPtr = rp, Col = clFinal, Val = vl };
    }

    private static void Restrict(Prolongator P, double[] r, double[] @out)
    {
        Array.Clear(@out);
        var n = P.N;
        var b = P.B;
        var c = P.C;
        var rowPtr = P.RowPtr;
        var col = P.Col;
        var val = P.Val;
        var bc = b * c;
        if (b == 3 && c == 6)
        {
            for (var i = 0; i < n; i++)
            {
                double r0 = r[i * 3], r1 = r[i * 3 + 1], r2 = r[i * 3 + 2];
                for (var p = rowPtr[i]; p < rowPtr[i + 1]; p++)
                {
                    var J = col[p] * 6;
                    var v = p * 18;
                    for (var k = 0; k < 6; k++) @out[J + k] += val[v + k] * r0 + val[v + 6 + k] * r1 + val[v + 12 + k] * r2;
                }
            }
            return;
        }
        for (var i = 0; i < n; i++)
        {
            for (var p = rowPtr[i]; p < rowPtr[i + 1]; p++)
            {
                var J = col[p] * c;
                for (var k = 0; k < c; k++)
                {
                    double s = 0;
                    for (var m = 0; m < b; m++) s += val[p * bc + m * c + k] * r[i * b + m];
                    @out[J + k] += s;
                }
            }
        }
    }

    private static void ProlongAdd(Prolongator P, double[] xc, double[] x)
    {
        var n = P.N;
        var b = P.B;
        var c = P.C;
        var rowPtr = P.RowPtr;
        var col = P.Col;
        var val = P.Val;
        var bc = b * c;
        if (b == 3 && c == 6)
        {
            for (var i = 0; i < n; i++)
            {
                double x0 = 0, x1 = 0, x2 = 0;
                for (var p = rowPtr[i]; p < rowPtr[i + 1]; p++)
                {
                    var J = col[p] * 6;
                    var v = p * 18;
                    double c0 = xc[J], c1 = xc[J + 1], c2 = xc[J + 2], c3 = xc[J + 3], c4 = xc[J + 4], c5 = xc[J + 5];
                    x0 += val[v] * c0 + val[v + 1] * c1 + val[v + 2] * c2 + val[v + 3] * c3 + val[v + 4] * c4 + val[v + 5] * c5;
                    x1 += val[v + 6] * c0 + val[v + 7] * c1 + val[v + 8] * c2 + val[v + 9] * c3 + val[v + 10] * c4 + val[v + 11] * c5;
                    x2 += val[v + 12] * c0 + val[v + 13] * c1 + val[v + 14] * c2 + val[v + 15] * c3 + val[v + 16] * c4 + val[v + 17] * c5;
                }
                x[i * 3] += x0; x[i * 3 + 1] += x1; x[i * 3 + 2] += x2;
            }
            return;
        }
        for (var i = 0; i < n; i++)
        {
            for (var p = rowPtr[i]; p < rowPtr[i + 1]; p++)
            {
                var J = col[p] * c;
                for (var m = 0; m < b; m++)
                {
                    double s = 0;
                    for (var k = 0; k < c; k++) s += val[p * bc + m * c + k] * xc[J + k];
                    x[i * b + m] += s;
                }
            }
        }
    }

    /// <summary>One block Gauss-Seidel sweep, forward or backward.</summary>
    private static void GaussSeidel(BlockMatrix A, double[] Dinv, double[] rhs, double[] x, bool forward)
    {
        var n = A.N;
        var b = A.B;
        var rowPtr = A.RowPtr;
        var col = A.Col;
        var val = A.Val;
        if (b == 3)
        {
            // The fine level (most of the time): the same sums, unrolled.
            for (var k = 0; k < n; k++)
            {
                var i = forward ? k : n - 1 - k;
                double s0 = rhs[i * 3], s1 = rhs[i * 3 + 1], s2 = rhs[i * 3 + 2];
                for (var q = rowPtr[i]; q < rowPtr[i + 1]; q++)
                {
                    var j = col[q];
                    if (j == i) continue;
                    var v = q * 9;
                    double x0 = x[j * 3], x1 = x[j * 3 + 1], x2 = x[j * 3 + 2];
                    s0 -= val[v] * x0 + val[v + 1] * x1 + val[v + 2] * x2;
                    s1 -= val[v + 3] * x0 + val[v + 4] * x1 + val[v + 5] * x2;
                    s2 -= val[v + 6] * x0 + val[v + 7] * x1 + val[v + 8] * x2;
                }
                var d = i * 9;
                x[i * 3] = Dinv[d] * s0 + Dinv[d + 1] * s1 + Dinv[d + 2] * s2;
                x[i * 3 + 1] = Dinv[d + 3] * s0 + Dinv[d + 4] * s1 + Dinv[d + 5] * s2;
                x[i * 3 + 2] = Dinv[d + 6] * s0 + Dinv[d + 7] * s1 + Dinv[d + 8] * s2;
            }
            return;
        }
        var bb = b * b;
        var s = new double[b];
        for (var k = 0; k < n; k++)
        {
            var i = forward ? k : n - 1 - k;
            for (var r = 0; r < b; r++) s[r] = rhs[i * b + r];
            for (var q = rowPtr[i]; q < rowPtr[i + 1]; q++)
            {
                var j = col[q];
                if (j == i) continue;
                if (b == 6)
                {
                    var o = j * 6;
                    double x0 = x[o], x1 = x[o + 1], x2 = x[o + 2], x3 = x[o + 3], x4 = x[o + 4], x5 = x[o + 5];
                    for (var r = 0; r < 6; r++)
                    {
                        var w = q * 36 + r * 6;
                        s[r] -= val[w] * x0 + val[w + 1] * x1 + val[w + 2] * x2 + val[w + 3] * x3 + val[w + 4] * x4 + val[w + 5] * x5;
                    }
                    continue;
                }
                for (var r = 0; r < b; r++)
                {
                    double t = 0;
                    for (var m = 0; m < b; m++) t += val[q * bb + r * b + m] * x[j * b + m];
                    s[r] -= t;
                }
            }
            for (var r = 0; r < b; r++)
            {
                double t = 0;
                for (var m = 0; m < b; m++) t += Dinv[i * bb + r * b + m] * s[m];
                x[i * b + r] = t;
            }
        }
    }

    /// <summary>Dense Cholesky solve of a (small) block matrix; a zero pivot (a free motion) is skipped.</summary>
    private static Action<double[], double[]> DenseCholesky(BlockMatrix A)
    {
        var N = A.N * A.B;
        var bs = A.B;
        var bb = bs * bs;
        var M = new double[N * N];
        for (var i = 0; i < A.N; i++)
            for (var q = A.RowPtr[i]; q < A.RowPtr[i + 1]; q++)
            {
                var j = A.Col[q];
                for (var r = 0; r < bs; r++)
                    for (var c = 0; c < bs; c++)
                        M[(i * bs + r) * N + j * bs + c] = A.Val[q * bb + r * bs + c];
            }
        double scale = 0;
        for (var i = 0; i < N; i++) scale = Math.Max(scale, M[i * N + i]);
        var skip = new bool[N];
        for (var k = 0; k < N; k++)
        {
            var d = M[k * N + k];
            for (var p = 0; p < k; p++) d -= M[k * N + p] * M[k * N + p];
            if (!(d > 1e-13 * scale))
            {
                skip[k] = true;
                M[k * N + k] = 1;
                for (var i = k + 1; i < N; i++) M[i * N + k] = 0;
                continue;
            }
            var l = Math.Sqrt(d);
            M[k * N + k] = l;
            for (var i = k + 1; i < N; i++)
            {
                var s = M[i * N + k];
                for (var p = 0; p < k; p++) s -= M[i * N + p] * M[k * N + p];
                M[i * N + k] = s / l;
            }
        }
        return (b, x) =>
        {
            for (var i = 0; i < N; i++)
            {
                if (skip[i]) { x[i] = 0; continue; }
                var s = b[i];
                for (var p = 0; p < i; p++) s -= M[i * N + p] * x[p];
                x[i] = s / M[i * N + i];
            }
            for (var i = N - 1; i >= 0; i--)
            {
                if (skip[i]) { x[i] = 0; continue; }
                var s = x[i];
                for (var p = i + 1; p < N; p++) s -= M[p * N + i] * x[p];
                x[i] = s / M[i * N + i];
            }
        };
    }

    /// <summary>Preconditioned conjugate gradients from x = 0; tol is relative to |b|.</summary>
    public static CgResult Pcg(BlockMatrix A, double[] b, double[] x, Preconditioner M, PcgOptions? opts = null)
    {
        opts ??= new PcgOptions();
        var N = b.Length;
        var tol = opts.Tol;
        var maxIter = opts.MaxIter;
        var r = new double[N];
        var z = new double[N];
        var p = new double[N];
        var q = new double[N];
        Array.Clear(x);
        Array.Copy(b, r, N);
        double bn = 0;
        for (var i = 0; i < N; i++) bn += b[i] * b[i];
        bn = Math.Sqrt(bn);
        if (!(bn > 0)) return new CgResult { Iterations = 0, Residual = 0, Converged = true };
        M.Apply(r, z);
        Array.Copy(z, p, N);
        double rz = 0;
        for (var i = 0; i < N; i++) rz += r[i] * z[i];
        double rel = 1;
        for (var it = 1; it <= maxIter; it++)
        {
            Matvec(A, p, q);
            double pq = 0;
            for (var i = 0; i < N; i++) pq += p[i] * q[i];
            if (!(pq > 0)) return new CgResult { Iterations = it, Residual = rel, Converged = false };
            var alpha = rz / pq;
            double rn = 0;
            for (var i = 0; i < N; i++) { x[i] += alpha * p[i]; r[i] -= alpha * q[i]; rn += r[i] * r[i]; }
            rel = Math.Sqrt(rn) / bn;
            opts.Progress?.Invoke(it, rel);
            if (rel <= tol) return new CgResult { Iterations = it, Residual = rel, Converged = true };
            M.Apply(r, z);
            double rz2 = 0;
            for (var i = 0; i < N; i++) rz2 += r[i] * z[i];
            var beta = rz2 / rz;
            rz = rz2;
            for (var i = 0; i < N; i++) p[i] = z[i] + beta * p[i];
        }
        return new CgResult { Iterations = maxIter, Residual = rel, Converged = false };
    }
}

public sealed class Preconditioner
{
    public Action<double[], double[]> Apply { get; init; } = null!;
    public int Levels { get; init; }
    public string Description { get; init; } = "";
}

public sealed class SmoothedAggregationOptions
{
    public int Coarsest { get; init; } = 900;
    public Action<double>? Progress { get; init; }
    public Action<string>? Debug { get; init; }
    /// <summary>Nodes whose unknowns are in their own frame: 3 x 3 rotation per node (columns: local axes in global coordinates), row-major.</summary>
    public double[]? Frames { get; init; }
    /// <summary>Number of leading local unknowns of each node that are held (removed from the problem).</summary>
    public sbyte[]? Held { get; init; }
}

public sealed class CgResult
{
    public int Iterations { get; init; }
    public double Residual { get; init; }
    public bool Converged { get; init; }
}

public sealed class PcgOptions
{
    public double Tol { get; init; } = 1e-8;
    public int MaxIter { get; init; } = 2000;
    public Action<int, double>? Progress { get; init; }
}
