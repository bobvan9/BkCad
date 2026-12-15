// Ported from reference/everything/src/parametric/src/cam/grid.ts (AGPL-3.0-only).
// Sampled fields on a regular XY grid and the curves read from them:
// contours by marching squares (oriented with the inside on the left, with an
// optional exact refinement of each crossing), Euclidean distance transforms
// and polyline simplification.

namespace BkCad.Parametric.Cam;

public sealed class GridSpec
{
    public double X0 { get; set; }
    public double Y0 { get; set; }
    /// <summary>Node spacing.</summary>
    public double C { get; set; }
    public int Nx { get; set; }
    public int Ny { get; set; }
}

/// <summary>A polyline as x, y pairs (or x, y, z triples for 3D paths).</summary>
public sealed class Polyline
{
    public double[] Pts { get; set; } = Array.Empty<double>();
    public bool Closed { get; set; }
}

public static class Grid
{
    public static GridSpec GridOver(double x0, double y0, double x1, double y1, double c, int maxNodes = 600_000)
    {
        var cell = c;
        var w = Math.Max(x1 - x0, 1e-6);
        var h = Math.Max(y1 - y0, 1e-6);
        if ((w / cell + 1) * (h / cell + 1) > maxNodes) cell = Math.Sqrt((w * h) / maxNodes) * 1.02;
        var nx = Math.Max(2, (int)Math.Ceiling(w / cell) + 1);
        var ny = Math.Max(2, (int)Math.Ceiling(h / cell) + 1);
        return new GridSpec { X0 = x0, Y0 = y0, C = cell, Nx = nx, Ny = ny };
    }

    /// <summary>
    /// Contours where `v` crosses `level`, the region v >= level kept on the left.
    /// `refine(ax, ay, bx, by, t)` may move a crossing found at fraction t of the
    /// way from node a (inside) to node b (outside) and returns the new fraction.
    /// </summary>
    public static List<Polyline> Contours(GridSpec g, double[] v, double level, Func<double, double, double, double, double, double>? refine = null)
    {
        var nx = g.Nx;
        var ny = g.Ny;
        var x0 = g.X0;
        var y0 = g.Y0;
        var c = g.C;
        bool Inside(int i, int j) => v[j * nx + i] >= level;
        // Edge ids: horizontal edge (i,j)-(i+1,j): j*(nx-1)+i; vertical (i,j)-(i,j+1): H + j*nx + i.
        var H = (nx - 1) * ny;
        var edgeCount = H + nx * (ny - 1);
        var px = new double[edgeCount];
        var py = new double[edgeCount];
        var done = new byte[edgeCount];
        void Point(int e)
        {
            if (done[e] != 0) return;
            done[e] = 1;
            int ai, aj, bi, bj;
            if (e < H) { aj = e / (nx - 1); ai = e - aj * (nx - 1); bi = ai + 1; bj = aj; }
            else { var k = e - H; aj = k / nx; ai = k - aj * nx; bi = ai; bj = aj + 1; }
            var va = v[aj * nx + ai];
            var vb = v[bj * nx + bi];
            // From the inside node to the outside one.
            if (va < level) { (ai, aj, bi, bj) = (bi, bj, ai, aj); (va, vb) = (vb, va); }
            var t = va == vb ? 0.5 : (va - level) / (va - vb);
            t = Math.Max(0, Math.Min(1, t));
            var ax = x0 + ai * c;
            var ay = y0 + aj * c;
            var bx = x0 + bi * c;
            var by = y0 + bj * c;
            if (refine != null) t = Math.Max(0, Math.Min(1, refine(ax, ay, bx, by, t)));
            px[e] = ax + (bx - ax) * t;
            py[e] = ay + (by - ay) * t;
        }
        // next[e]: the edge the contour goes to after entering at edge e (-1 none).
        var next = new int[edgeCount];
        Array.Fill(next, -1);
        var hasPrev = new byte[edgeCount];
        var starts = new List<int>();
        for (var j = 0; j < ny - 1; j++)
        {
            for (var i = 0; i < nx - 1; i++)
            {
                var a = Inside(i, j);
                var b = Inside(i + 1, j);
                var cc = Inside(i + 1, j + 1);
                var d = Inside(i, j + 1);
                if (a == b && b == cc && cc == d) continue;
                // Corners and edges counter-clockwise: 00 -e0- 10 -e1- 11 -e2- 01 -e3- 00.
                var corners = new[] { a, b, cc, d };
                var edges = new[] { j * (nx - 1) + i, H + j * nx + i + 1, (j + 1) * (nx - 1) + i, H + j * nx + i };
                var crossing = new List<(int E, bool Out)>();
                for (var k = 0; k < 4; k++)
                {
                    var p = corners[k];
                    var q = corners[(k + 1) % 4];
                    if (p != q) crossing.Add((edges[k], p));
                }
                var centerIn = true;
                if (crossing.Count == 4)
                {
                    var m = (v[j * nx + i] + v[j * nx + i + 1] + v[(j + 1) * nx + i + 1] + v[(j + 1) * nx + i]) / 4;
                    centerIn = m >= level;
                }
                for (var k = 0; k < crossing.Count; k++)
                {
                    if (!crossing[k].Out) continue;
                    var to = crossing.Count == 2 ? crossing[(k + 1) % 2] : crossing[centerIn ? (k + 1) % 4 : (k + 3) % 4];
                    // Leaving across edge `from` into... the segment runs from the in->out edge to the out->in edge.
                    var from = crossing[k].E;
                    next[from] = to.E;
                    hasPrev[to.E] = 1;
                    starts.Add(from);
                }
            }
        }
        var output = new List<Polyline>();
        var used = new byte[edgeCount];
        void Trace(int s)
        {
            var pts = new List<double>();
            var e = s;
            while (e >= 0 && used[e] == 0)
            {
                used[e] = 1;
                Point(e);
                pts.Add(px[e]);
                pts.Add(py[e]);
                e = next[e];
            }
            var closed = e == s;
            if (pts.Count >= 4) output.Add(new Polyline { Pts = pts.ToArray(), Closed = closed });
        }
        // Open chains first (they start on the border), then loops.
        foreach (var s in starts) if (hasPrev[s] == 0 && used[s] == 0) Trace(s);
        foreach (var s in starts) if (used[s] == 0) Trace(s);
        return output;
    }

    private const double INF = 1e20;

    /// <summary>Squared distance transform (in cells squared) of the nodes where `feature` is set, to the nearest such node.</summary>
    public static double[] Edt(GridSpec g, Func<int, bool> feature)
    {
        var nx = g.Nx;
        var ny = g.Ny;
        var d = new double[nx * ny];
        for (var k = 0; k < d.Length; k++) d[k] = feature(k) ? 0 : INF;
        var n = Math.Max(nx, ny);
        var f = new double[n];
        var z = new double[n + 1];
        var vv = new int[n];
        var output = new double[n];
        void Pass(int len, Func<int, double> get, Action<int, double> set)
        {
            for (var i = 0; i < len; i++) f[i] = get(i);
            var k = 0;
            vv[0] = 0;
            z[0] = -INF;
            z[1] = INF;
            for (var q = 1; q < len; q++)
            {
                var s = ((f[q] + q * q) - (f[vv[k]] + vv[k] * vv[k])) / (2 * q - 2 * vv[k]);
                while (s <= z[k])
                {
                    k--;
                    s = ((f[q] + q * q) - (f[vv[k]] + vv[k] * vv[k])) / (2 * q - 2 * vv[k]);
                }
                k++;
                vv[k] = q;
                z[k] = s;
                z[k + 1] = INF;
            }
            k = 0;
            for (var q = 0; q < len; q++)
            {
                while (z[k + 1] < q) k++;
                output[q] = (q - vv[k]) * (q - vv[k]) + f[vv[k]];
            }
            for (var i = 0; i < len; i++) set(i, output[i]);
        }
        for (var i = 0; i < nx; i++) Pass(ny, j => d[j * nx + i], (j, x) => { d[j * nx + i] = x; });
        for (var j = 0; j < ny; j++) Pass(nx, i => d[j * nx + i], (i, x) => { d[j * nx + i] = x; });
        return d;
    }

    /// <summary>
    /// Signed distance (model units) to the boundary of a region of nodes:
    /// positive inside, negative outside, the boundary halfway between nodes.
    /// </summary>
    public static double[] SignedDistance(GridSpec g, byte[] inside)
    {
        var dOut = Edt(g, k => inside[k] == 0);
        var dIn = Edt(g, k => inside[k] != 0);
        var s = new double[inside.Length];
        for (var k = 0; k < s.Length; k++) s[k] = inside[k] != 0 ? (Math.Sqrt(dOut[k]) - 0.5) * g.C : -(Math.Sqrt(dIn[k]) - 0.5) * g.C;
        return s;
    }

    /// <summary>Bilinear sample of a node field at a point (clamped to the grid).</summary>
    public static double Sample(GridSpec g, ReadOnlySpan<double> v, double x, double y)
    {
        var fx = Math.Max(0, Math.Min(g.Nx - 1.000001, (x - g.X0) / g.C));
        var fy = Math.Max(0, Math.Min(g.Ny - 1.000001, (y - g.Y0) / g.C));
        var i = (int)Math.Floor(fx);
        var j = (int)Math.Floor(fy);
        var tx = fx - i;
        var ty = fy - j;
        var k = j * g.Nx + i;
        return (v[k] * (1 - tx) + v[k + 1] * tx) * (1 - ty) + (v[k + g.Nx] * (1 - tx) + v[k + g.Nx + 1] * tx) * ty;
    }

    /// <summary>Douglas-Peucker simplification of a polyline with `dim` numbers per point.</summary>
    public static double[] Simplify(double[] pts, double tol, int dim = 2, bool closed = false)
    {
        var n = pts.Length / dim;
        if (n <= 2) return (double[])pts.Clone();
        var keep = new byte[n];
        double Dist2(int p, int a, int b)
        {
            double ab2 = 0, t = 0;
            for (var k = 0; k < dim; k++) { var e = pts[b * dim + k] - pts[a * dim + k]; ab2 += e * e; t += (pts[p * dim + k] - pts[a * dim + k]) * e; }
            t = ab2 > 0 ? Math.Max(0, Math.Min(1, t / ab2)) : 0;
            double d2 = 0;
            for (var k = 0; k < dim; k++) { var q = pts[a * dim + k] + (pts[b * dim + k] - pts[a * dim + k]) * t - pts[p * dim + k]; d2 += q * q; }
            return d2;
        }
        // Simplifies the run of points idx[0..] (indices into pts), marking those kept.
        void Run(List<int> idx)
        {
            var tol2 = tol * tol;
            keep[idx[0]] = keep[idx[^1]] = 1;
            var stack = new List<int> { 0, idx.Count - 1 };
            while (stack.Count > 0)
            {
                var e = stack[^1]; stack.RemoveAt(stack.Count - 1);
                var s = stack[^1]; stack.RemoveAt(stack.Count - 1);
                int best = -1;
                var bd = tol2;
                for (var p = s + 1; p < e; p++) { var d = Dist2(idx[p], idx[s], idx[e]); if (d > bd) { bd = d; best = p; } }
                if (best >= 0) { keep[idx[best]] = 1; stack.Add(s); stack.Add(best); stack.Add(best); stack.Add(e); }
            }
        }
        List<int> Range(int a, int b)
        {
            var list = new List<int>(b - a + 1);
            for (var i = a; i <= b; i++) list.Add(i);
            return list;
        }
        if (closed)
        {
            // Split the loop at the point farthest from the first; the second half closes back to it.
            var far = 0;
            var fd = -1.0;
            for (var p = 1; p < n; p++)
            {
                double d = 0;
                for (var k = 0; k < dim; k++) { var e = pts[p * dim + k] - pts[k]; d += e * e; }
                if (d > fd) { fd = d; far = p; }
            }
            Run(Range(0, far));
            var second = Range(far, n - 1);
            second.Add(0);
            Run(second);
        }
        else Run(Range(0, n - 1));
        var output = new List<double>();
        for (var p = 0; p < n; p++) if (keep[p] != 0) for (var k = 0; k < dim; k++) output.Add(pts[p * dim + k]);
        return output.ToArray();
    }

    /// <summary>Signed area of a closed 2D polyline (positive counter-clockwise).</summary>
    public static double Area(double[] pts)
    {
        double a = 0;
        var n = pts.Length / 2;
        for (int i = 0, j = n - 1; i < n; j = i++) a += pts[j * 2] * pts[i * 2 + 1] - pts[i * 2] * pts[j * 2 + 1];
        return a / 2;
    }

    public static bool PointInPolygon(double[] pts, double x, double y)
    {
        var inside = false;
        var n = pts.Length / 2;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var xi = pts[i * 2];
            var yi = pts[i * 2 + 1];
            var xj = pts[j * 2];
            var yj = pts[j * 2 + 1];
            if ((yi > y) != (yj > y) && x < ((xj - xi) * (y - yi)) / (yj - yi) + xi) inside = !inside;
        }
        return inside;
    }

    public static double PolyLength(double[] pts, int dim = 2, bool closed = false)
    {
        double l = 0;
        var n = pts.Length / dim;
        for (var i = 1; i < n + (closed ? 1 : 0); i++)
        {
            var a = (i - 1) * dim;
            var b = (i % n) * dim;
            double d = 0;
            for (var k = 0; k < dim; k++) { var e = pts[b + k] - pts[a + k]; d += e * e; }
            l += Math.Sqrt(d);
        }
        return l;
    }
}
