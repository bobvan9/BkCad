// Ported from reference/everything/src/parametric/src/formats/iges/nurbs.ts (AGPL-3.0-only).
// NURBS curves and surfaces for the IGES translator: evaluation, exact
// rational arcs and surfaces of revolution, reversal, clamping by knot
// insertion, and cubic interpolation for geometry with no exact form.
//
// Points are plain number arrays (2D or 3D). Knot vectors are expanded
// (each knot repeated by its multiplicity).

namespace BkCad.Parametric.Formats.Iges;

public sealed class NurbsCurve
{
    public int Degree { get; set; }
    /// <summary>Expanded knot vector: Poles.Length + Degree + 1 values.</summary>
    public double[] Knots { get; set; } = Array.Empty<double>();
    public double[][] Poles { get; set; } = Array.Empty<double[]>();
    /// <summary>Null for a polynomial curve (all weights 1).</summary>
    public double[]? Weights { get; set; }

    public NurbsCurve Clone() => new() { Degree = Degree, Knots = Knots, Poles = Poles, Weights = Weights };
}

public sealed class NurbsSurface
{
    public int DegU { get; set; }
    public int DegV { get; set; }
    public double[] KnotsU { get; set; } = Array.Empty<double>();
    public double[] KnotsV { get; set; } = Array.Empty<double>();
    /// <summary>Poles[i][j]: i runs along U, j along V.</summary>
    public double[][][] Poles { get; set; } = Array.Empty<double[][]>();
    public double[][]? Weights { get; set; }

    public NurbsSurface Clone() => new() { DegU = DegU, DegV = DegV, KnotsU = KnotsU, KnotsV = KnotsV, Poles = Poles, Weights = Weights };
}

/// <summary>NURBS helpers (the functions of the reference nurbs module).</summary>
public static class Nurbs
{
    // ---------- basics ----------

    public static double[] Add(double[] a, double[] b)
    {
        var o = new double[a.Length];
        for (var i = 0; i < a.Length; i++) o[i] = a[i] + b[i];
        return o;
    }

    public static double[] Sub(double[] a, double[] b)
    {
        var o = new double[a.Length];
        for (var i = 0; i < a.Length; i++) o[i] = a[i] - b[i];
        return o;
    }

    public static double[] Mul(double[] a, double s)
    {
        var o = new double[a.Length];
        for (var i = 0; i < a.Length; i++) o[i] = a[i] * s;
        return o;
    }

    public static double Dot(double[] a, double[] b)
    {
        var s = 0.0;
        for (var i = 0; i < a.Length; i++) s += a[i] * b[i];
        return s;
    }

    public static double Norm(double[] a) => Math.Sqrt(Dot(a, a));

    public static double Distance(double[] a, double[] b) => Norm(Sub(a, b));

    public static double[] Cross(double[] a, double[] b) => new[]
    {
        a[1] * b[2] - a[2] * b[1],
        a[2] * b[0] - a[0] * b[2],
        a[0] * b[1] - a[1] * b[0],
    };

    public static double[] Unit(double[] a)
    {
        var l = Norm(a);
        return l > 0 ? Mul(a, 1 / l) : (double[])a.Clone();
    }

    /// <summary>The parameter range a curve is defined on.</summary>
    public static (double A, double B) CurveDomain(NurbsCurve c) => (c.Knots[c.Degree], c.Knots[c.Poles.Length]);

    public static (double U0, double U1, double V0, double V1) SurfaceDomain(NurbsSurface s) =>
        (s.KnotsU[s.DegU], s.KnotsU[s.Poles.Length], s.KnotsV[s.DegV], s.KnotsV[s.Poles[0].Length]);

    /// <summary>Knot span index (The NURBS Book A2.1) for n control points.</summary>
    public static int FindSpan(int n, int p, double t, double[] knots)
    {
        if (t >= knots[n])
        {
            var k = n - 1;
            while (k > p && knots[k] >= knots[n]) k--;
            return k;
        }
        if (t <= knots[p])
        {
            var k = p;
            while (k < n - 1 && knots[k + 1] <= knots[p]) k++;
            return k;
        }
        int lo = p, hi = n;
        while (hi - lo > 1)
        {
            var mid = (lo + hi) >> 1;
            if (t < knots[mid]) hi = mid;
            else lo = mid;
        }
        return lo;
    }

    /// <summary>The p+1 non-zero basis functions at t in span k (A2.2).</summary>
    public static double[] BasisFuns(int k, double t, int p, double[] knots)
    {
        var N = new double[p + 1];
        var left = new double[p + 1];
        var right = new double[p + 1];
        N[0] = 1;
        for (var j = 1; j <= p; j++)
        {
            left[j] = t - knots[k + 1 - j];
            right[j] = knots[k + j] - t;
            var saved = 0.0;
            for (var r = 0; r < j; r++)
            {
                var den = right[r + 1] + left[j - r];
                var tmp = den == 0 ? 0 : N[r] / den;
                N[r] = saved + right[r + 1] * tmp;
                saved = left[j - r] * tmp;
            }
            N[j] = saved;
        }
        return N;
    }

    public static double[] CurvePoint(NurbsCurve c, double t)
    {
        int n = c.Poles.Length, p = c.Degree, dim = c.Poles[0].Length;
        var k = FindSpan(n, p, t, c.Knots);
        var N = BasisFuns(k, t, p, c.Knots);
        var output = new double[dim];
        var w = 0.0;
        for (var j = 0; j <= p; j++)
        {
            var i = k - p + j;
            var wi = c.Weights != null ? c.Weights[i] : 1;
            var f = N[j] * wi;
            for (var d = 0; d < dim; d++) output[d] += f * c.Poles[i][d];
            w += f;
        }
        if (w == 0) return output;
        for (var d = 0; d < dim; d++) output[d] /= w;
        return output;
    }

    public static double[] SurfacePoint(NurbsSurface s, double u, double v)
    {
        int nu = s.Poles.Length, nv = s.Poles[0].Length;
        int ku = FindSpan(nu, s.DegU, u, s.KnotsU), kv = FindSpan(nv, s.DegV, v, s.KnotsV);
        var Nu = BasisFuns(ku, u, s.DegU, s.KnotsU);
        var Nv = BasisFuns(kv, v, s.DegV, s.KnotsV);
        var output = new double[3];
        var w = 0.0;
        for (var a = 0; a <= s.DegU; a++)
        {
            var i = ku - s.DegU + a;
            for (var b = 0; b <= s.DegV; b++)
            {
                var j = kv - s.DegV + b;
                var f = Nu[a] * Nv[b] * (s.Weights != null ? s.Weights[i][j] : 1);
                var P = s.Poles[i][j];
                output[0] += f * P[0];
                output[1] += f * P[1];
                output[2] += f * P[2];
                w += f;
            }
        }
        if (w == 0) return output;
        output[0] /= w;
        output[1] /= w;
        output[2] /= w;
        return output;
    }

    /// <summary>Distinct knots and their multiplicities.</summary>
    public static (double[] Knots, int[] Mults) CompressKnots(double[] knots)
    {
        var k = new List<double>();
        var m = new List<int>();
        foreach (var t in knots)
        {
            if (k.Count > 0 && Math.Abs(t - k[k.Count - 1]) <= 1e-13 * (1 + Math.Abs(t))) m[m.Count - 1]++;
            else { k.Add(t); m.Add(1); }
        }
        return (k.ToArray(), m.ToArray());
    }

    public static double[] ExpandKnots(double[] knots, int[] mults)
    {
        var output = new List<double>();
        for (var i = 0; i < knots.Length; i++) for (var m = 0; m < mults[i]; m++) output.Add(knots[i]);
        return output.ToArray();
    }

    private static bool AllOne(double[]? w)
    {
        if (w == null) return true;
        foreach (var x in w) if (!(Math.Abs(x - 1) < 1e-12)) return false;
        return true;
    }

    /// <summary>Drops weights that are all 1.</summary>
    public static NurbsCurve SimplifyCurve(NurbsCurve c) => AllOne(c.Weights) ? new NurbsCurve { Degree = c.Degree, Knots = c.Knots, Poles = c.Poles, Weights = null } : c;

    public static NurbsSurface SimplifySurface(NurbsSurface s)
    {
        var allOne = true;
        if (s.Weights != null) foreach (var r in s.Weights) if (!AllOne(r)) { allOne = false; break; }
        return allOne ? new NurbsSurface { DegU = s.DegU, DegV = s.DegV, KnotsU = s.KnotsU, KnotsV = s.KnotsV, Poles = s.Poles, Weights = null } : s;
    }

    // ---------- transforms ----------

    /// <summary>The same curve traversed the other way over the same parameter range.</summary>
    public static NurbsCurve ReverseCurve(NurbsCurve c)
    {
        var a = c.Knots[0];
        var b = c.Knots[c.Knots.Length - 1];
        var knots = c.Knots.Select(t => a + b - t).Reverse().ToArray();
        var poles = c.Poles.Reverse().ToArray();
        var weights = c.Weights != null ? c.Weights.Reverse().ToArray() : null;
        return new NurbsCurve { Degree = c.Degree, Knots = knots, Poles = poles, Weights = weights };
    }

    /// <summary>The surface with its U direction reversed: (u, v) maps to (a + b - u, v).</summary>
    public static NurbsSurface ReverseSurfaceU(NurbsSurface s)
    {
        var a = s.KnotsU[0];
        var b = s.KnotsU[s.KnotsU.Length - 1];
        return new NurbsSurface
        {
            DegU = s.DegU, DegV = s.DegV,
            KnotsU = s.KnotsU.Select(t => a + b - t).Reverse().ToArray(),
            KnotsV = s.KnotsV,
            Poles = s.Poles.Reverse().ToArray(),
            Weights = s.Weights != null ? s.Weights.Reverse().ToArray() : null,
        };
    }

    /// <summary>Swaps U and V.</summary>
    public static NurbsSurface TransposeSurface(NurbsSurface s)
    {
        int nu = s.Poles.Length, nv = s.Poles[0].Length;
        var poles = new double[nv][][];
        var weights = s.Weights != null ? new double[nv][] : null;
        for (var j = 0; j < nv; j++)
        {
            poles[j] = new double[nu][];
            if (weights != null) weights[j] = new double[nu];
            for (var i = 0; i < nu; i++)
            {
                poles[j][i] = s.Poles[i][j];
                if (weights != null) weights[j][i] = s.Weights![i][j];
            }
        }
        return new NurbsSurface { DegU = s.DegV, DegV = s.DegU, KnotsU = s.KnotsV, KnotsV = s.KnotsU, Poles = poles, Weights = weights };
    }

    /// <summary>Applies a map to every pole (exact for affine maps).</summary>
    public static NurbsCurve MapCurve(NurbsCurve c, Func<double[], double[]> f) =>
        new() { Degree = c.Degree, Knots = c.Knots, Poles = c.Poles.Select(f).ToArray(), Weights = c.Weights };

    public static NurbsSurface MapSurface(NurbsSurface s, Func<double[], double[]> f) =>
        new()
        {
            DegU = s.DegU, DegV = s.DegV, KnotsU = s.KnotsU, KnotsV = s.KnotsV,
            Poles = s.Poles.Select(row => row.Select(f).ToArray()).ToArray(), Weights = s.Weights,
        };

    /// <summary>Moves a curve's parameter range to [t0, t1] (an affine change of parameter).</summary>
    public static NurbsCurve ReparamCurve(NurbsCurve c, double t0, double t1)
    {
        double a = c.Knots[0], b = c.Knots[c.Knots.Length - 1];
        var s = b > a ? (t1 - t0) / (b - a) : 1;
        return new NurbsCurve { Degree = c.Degree, Knots = c.Knots.Select(t => t0 + (t - a) * s).ToArray(), Poles = c.Poles, Weights = c.Weights };
    }

    // ---------- knot insertion and clamping ----------

    /// <summary>Homogeneous form: each pole times its weight, with the weight appended.</summary>
    public static double[][] ToH(NurbsCurve c)
    {
        var o = new double[c.Poles.Length][];
        for (var i = 0; i < c.Poles.Length; i++)
        {
            var p = c.Poles[i];
            var w = c.Weights != null ? c.Weights[i] : 1.0;
            var h = new double[p.Length + 1];
            for (var d = 0; d < p.Length; d++) h[d] = p[d] * w;
            h[p.Length] = w;
            o[i] = h;
        }
        return o;
    }

    public static NurbsCurve FromH(int degree, double[] knots, double[][] hp, bool rational)
    {
        var dim = hp[0].Length - 1;
        var poles = new double[hp.Length][];
        var weights = rational ? new double[hp.Length] : null;
        for (var i = 0; i < hp.Length; i++)
        {
            var h = hp[i];
            var w = h[dim];
            var p = new double[dim];
            for (var d = 0; d < dim; d++) p[d] = w == 0 ? h[d] : h[d] / w;
            poles[i] = p;
            if (weights != null) weights[i] = w;
        }
        return new NurbsCurve { Degree = degree, Knots = knots, Poles = poles, Weights = weights };
    }

    /// <summary>Inserts knot t r times into homogeneous poles (The NURBS Book A5.1).</summary>
    public static (double[] Knots, double[][] Hp) InsertKnotH(int p, double[] knots, double[][] hp, double t, int r)
    {
        var n = hp.Length;
        // The span with knots[k] <= t < knots[k + 1]; t must lie strictly inside the knot vector.
        var k = -1;
        for (var i = 0; i < knots.Length; i++) if (knots[i] <= t) k = i;
        if (k < p || k >= knots.Length - 1) return (knots, hp);
        var s = 0;
        foreach (var x in knots) if (x == t) s++;
        r = Math.Min(r, p - s);
        if (r <= 0) return (knots, hp);
        var nk = knots.Take(k + 1).Concat(Enumerable.Repeat(t, r)).Concat(knots.Skip(k + 1)).ToArray();
        var Q = new double[n + r][];
        for (var i = 0; i <= k - p; i++) Q[i] = hp[i];
        for (var i = k - s; i < n; i++) Q[i + r] = hp[i];
        var R = new double[p - s + 1][];
        for (var i = 0; i <= p - s; i++) R[i] = (double[])hp[k - p + i].Clone();
        var L = 0;
        for (var j = 1; j <= r; j++)
        {
            L = k - p + j;
            for (var i = 0; i <= p - j - s; i++)
            {
                var den = knots[i + k + 1] - knots[L + i];
                var a = den == 0 ? 0 : (t - knots[L + i]) / den;
                var ri = R[i];
                var rn = R[i + 1];
                var next = new double[ri.Length];
                for (var d = 0; d < ri.Length; d++) next[d] = a * rn[d] + (1 - a) * ri[d];
                R[i] = next;
            }
            Q[L] = R[0];
            Q[k + r - j - s] = R[p - j - s];
        }
        for (var i = L + 1; i < k - s; i++) Q[i] = R[i - L];
        return (nk, Q);
    }

    private static int Count(double[] knots, double t)
    {
        var n = 0;
        foreach (var x in knots) if (x == t) n++;
        return n;
    }

    /// <summary>Drops what lies before t, leaving t as a clamped start (multiplicity p+1).</summary>
    private static (double[] Knots, double[][] Hp) CutStart(int p, double[] knots, double[][] hp, double t)
    {
        if (Count(knots, t) < p) (knots, hp) = InsertKnotH(p, knots, hp, t, p - Count(knots, t));
        var m = Count(knots, t);
        var i0 = Array.IndexOf(knots, t);
        if (i0 < 0) return (knots, hp);
        if (m >= p + 1)
        {
            var start = i0 + (m - p - 1);
            return (knots.Skip(start).ToArray(), hp.Skip(start).ToArray());
        }
        // Multiplicity p: pole i0-1 is the curve's point at t.
        return (new[] { t }.Concat(knots.Skip(i0)).ToArray(), hp.Skip(i0 - 1).ToArray());
    }

    /// <summary>Drops what lies after t, leaving t as a clamped end.</summary>
    private static (double[] Knots, double[][] Hp) CutEnd(int p, double[] knots, double[][] hp, double t)
    {
        if (Count(knots, t) < p) (knots, hp) = InsertKnotH(p, knots, hp, t, p - Count(knots, t));
        var m = Count(knots, t);
        var last = Array.LastIndexOf(knots, t);
        if (last < 0) return (knots, hp);
        if (m >= p + 1)
        {
            var k = knots.Take(last + 1 - (m - p - 1)).ToArray();
            return (k, hp.Take(k.Length - p - 1).ToArray());
        }
        var i0 = last - p + 1;
        return (knots.Take(last + 1).Append(t).ToArray(), hp.Take(i0).ToArray());
    }

    /// <summary>Restricts homogeneous poles to [t0, t1] with clamped ends.</summary>
    private static (double[] Knots, double[][] Hp) ClampH(int p, double[] knots, double[][] hp, double t0, double t1)
    {
        // Snap to existing knots so equality tests find them.
        double Snap(double t)
        {
            foreach (var x in knots) if (Math.Abs(x - t) <= 1e-12 * (1 + Math.Abs(t))) return x;
            return t;
        }
        var a = CutStart(p, knots, hp, Snap(t0));
        return CutEnd(p, a.Knots, a.Hp, Snap(t1));
    }

    private static bool AllEq(double[] arr, int start, int count, double v)
    {
        var end = Math.Min(arr.Length, start + count);
        for (var i = start; i < end; i++) if (arr[i] != v) return false;
        return true;
    }

    /// <summary>
    /// The curve on [t0, t1] with clamped ends (first and last knots repeated
    /// degree+1 times), so its end poles are its end points.
    /// </summary>
    public static NurbsCurve ClampCurve(NurbsCurve c, double? t0 = null, double? t1 = null)
    {
        var (a, b) = CurveDomain(c);
        var lo = Math.Max(a, t0 ?? a);
        var hi = Math.Min(b, t1 ?? b);
        var p = c.Degree;
        var clamped = AllEq(c.Knots, 0, p + 1, lo) && AllEq(c.Knots, c.Knots.Length - p - 1, p + 1, hi);
        if (clamped && c.Knots.Length == c.Poles.Length + p + 1) return c;
        var (knots, hp) = ClampH(p, c.Knots, ToH(c), lo, hi);
        return FromH(p, knots, hp, c.Weights != null);
    }

    /// <summary>Surface U-direction rows as homogeneous curves whose "poles" are whole V-columns.</summary>
    private static double[][] SurfaceRowsH(NurbsSurface s)
    {
        var rows = new double[s.Poles.Length][];
        for (var i = 0; i < s.Poles.Length; i++)
        {
            var row = s.Poles[i];
            var r = new double[row.Length * 4];
            for (var j = 0; j < row.Length; j++)
            {
                var p = row[j];
                var w = s.Weights != null ? s.Weights[i][j] : 1.0;
                r[4 * j] = p[0] * w;
                r[4 * j + 1] = p[1] * w;
                r[4 * j + 2] = p[2] * w;
                r[4 * j + 3] = w;
            }
            rows[i] = r;
        }
        return rows;
    }

    private static NurbsSurface SurfaceFromRowsH(NurbsSurface s, double[] knotsU, double[][] rows)
    {
        var nv = rows[0].Length / 4;
        var poles = new double[rows.Length][][];
        var weights = new double[rows.Length][];
        for (var i = 0; i < rows.Length; i++)
        {
            var r = rows[i];
            var pr = new double[nv][];
            var wr = new double[nv];
            for (var j = 0; j < nv; j++)
            {
                var w = r[4 * j + 3];
                pr[j] = new[]
                {
                    w == 0 ? r[4 * j] : r[4 * j] / w,
                    w == 0 ? r[4 * j + 1] : r[4 * j + 1] / w,
                    w == 0 ? r[4 * j + 2] : r[4 * j + 2] / w,
                };
                wr[j] = w;
            }
            poles[i] = pr;
            weights[i] = wr;
        }
        return new NurbsSurface
        {
            DegU = s.DegU, DegV = s.DegV, KnotsU = knotsU, KnotsV = s.KnotsV, Poles = poles, Weights = s.Weights != null ? weights : null,
        };
    }

    /// <summary>The surface on the given range with clamped knots in both directions.</summary>
    public static NurbsSurface ClampSurface(NurbsSurface s, double[]? range = null)
    {
        var (u0, u1, v0, v1) = SurfaceDomain(s);
        var r = range ?? new[] { u0, u1, v0, v1 };
        static double Lo(double x, double a, double b) => Math.Min(Math.Max(x, a), b);
        double U0 = Lo(r[0], u0, u1), U1 = Lo(r[1], u0, u1), V0 = Lo(r[2], v0, v1), V1 = Lo(r[3], v0, v1);
        var output = s;
        var p = s.DegU;
        var clampedU = AllEq(s.KnotsU, 0, p + 1, U0) && AllEq(s.KnotsU, s.KnotsU.Length - p - 1, p + 1, U1);
        if (!clampedU)
        {
            var (knots, hp) = ClampH(p, s.KnotsU, SurfaceRowsH(s), U0, U1);
            output = SurfaceFromRowsH(s, knots, hp);
        }
        var q = output.DegV;
        var clampedV = AllEq(output.KnotsV, 0, q + 1, V0) && AllEq(output.KnotsV, output.KnotsV.Length - q - 1, q + 1, V1);
        if (!clampedV)
        {
            var t = TransposeSurface(output);
            var (knots, hp) = ClampH(q, t.KnotsU, SurfaceRowsH(t), V0, V1);
            output = TransposeSurface(SurfaceFromRowsH(t, knots, hp));
        }
        return output;
    }

    /// <summary>The iso-curve of a surface at constant v (along U), or at constant u (along V).</summary>
    public static NurbsCurve IsoCurve(NurbsSurface s, string dir, double at)
    {
        // An iso-curve along U at v: combine the V-direction basis per U row.
        var src = dir == "u" ? s : TransposeSurface(s);
        int nv = src.Poles[0].Length, q = src.DegV;
        var k = FindSpan(nv, q, at, src.KnotsV);
        var N = BasisFuns(k, at, q, src.KnotsV);
        var hp = new double[src.Poles.Length][];
        for (var i = 0; i < src.Poles.Length; i++)
        {
            var row = src.Poles[i];
            var h = new double[4];
            for (var b = 0; b <= q; b++)
            {
                var j = k - q + b;
                var w = src.Weights != null ? src.Weights[i][j] : 1.0;
                h[0] += N[b] * row[j][0] * w;
                h[1] += N[b] * row[j][1] * w;
                h[2] += N[b] * row[j][2] * w;
                h[3] += N[b] * w;
            }
            hp[i] = h;
        }
        return FromH(src.DegU, src.KnotsU, hp, src.Weights != null);
    }

    // ---------- exact arcs and swept surfaces ----------

    /// <summary>How a circular arc from a0 to a1 is split into rational quadratic pieces of at most 90 degrees.</summary>
    public static int ArcPieces(double a0, double a1) => Math.Max(1, (int)Math.Ceiling((a1 - a0) / (Math.PI / 2) - 1e-9));

    /// <summary>
    /// An exact rational arc c + cos(t) e1 + sin(t) e2 for t in [a0, a1] (an
    /// ellipse when e1 and e2 differ in length). The knots are the angles at the
    /// piece boundaries, so the arc's parameter agrees with the angle there;
    /// AngleToParam gives it everywhere.
    /// </summary>
    public static NurbsCurve ArcCurve(double[] c, double[] e1, double[] e2, double a0, double a1)
    {
        var n = ArcPieces(a0, a1);
        var d = (a1 - a0) / n;
        var w = Math.Cos(d / 2);
        double[] At(double t) => Add(c, Add(Mul(e1, Math.Cos(t)), Mul(e2, Math.Sin(t))));
        var poles = new List<double[]> { At(a0) };
        var weights = new List<double> { 1 };
        var knots = new List<double> { a0, a0, a0 };
        for (var i = 0; i < n; i++)
        {
            var s = a0 + i * d;
            var e = s + d;
            var m = s + d / 2;
            poles.Add(Add(c, Mul(Add(Mul(e1, Math.Cos(m)), Mul(e2, Math.Sin(m))), 1 / w)));
            poles.Add(At(e));
            weights.Add(w);
            weights.Add(1);
            if (i < n - 1) { knots.Add(e); knots.Add(e); }
        }
        knots.Add(a1); knots.Add(a1); knots.Add(a1);
        return new NurbsCurve { Degree = 2, Knots = knots.ToArray(), Poles = poles.ToArray(), Weights = weights.ToArray() };
    }

    /// <summary>The parameter of ArcCurve(..., a0, a1) at angle t (tangent half-angle within each piece).</summary>
    public static double AngleToParam(double a0, double a1, double t)
    {
        var n = ArcPieces(a0, a1);
        var d = (a1 - a0) / n;
        var i = (int)Math.Floor((t - a0) / d);
        i = Math.Min(Math.Max(i, 0), n - 1);
        var s = a0 + i * d;
        var tau = Math.Tan((t - (s + d / 2)) / 2) / Math.Tan(d / 4);
        return s + d * (1 + tau) / 2;
    }

    /// <summary>The angle at which ArcCurve(..., a0, a1) has parameter u: the inverse of AngleToParam.</summary>
    public static double ParamToAngle(double a0, double a1, double u)
    {
        var n = ArcPieces(a0, a1);
        var d = (a1 - a0) / n;
        var i = (int)Math.Floor((u - a0) / d);
        i = Math.Min(Math.Max(i, 0), n - 1);
        var s = a0 + i * d;
        var tau = (2 * (u - s)) / d - 1;
        return s + d / 2 + 2 * Math.Atan(tau * Math.Tan(d / 4));
    }

    /// <summary>
    /// Revolves a generatrix about an axis through angles [a0, a1]: U is the
    /// angle direction (with ArcCurve's parameter), V the generatrix's. `handed`
    /// is -1 to turn the other way around the axis (a left-handed frame).
    /// </summary>
    public static NurbsSurface RevolveCurve(NurbsCurve gen, double[] O, double[] Z, double a0, double a1, double handed = 1)
    {
        var z = Unit(Z);
        var cols = gen.Poles.Select(Q =>
        {
            var c = Add(O, Mul(z, Dot(Sub(Q, O), z)));
            var e1 = Sub(Q, c);
            var e2 = Mul(Cross(z, e1), handed);
            return ArcCurve(c, e1, e2, a0, a1);
        }).ToArray();
        var arc = cols[0];
        var poles = new double[arc.Poles.Length][][];
        var weights = new double[arc.Poles.Length][];
        for (var i = 0; i < arc.Poles.Length; i++)
        {
            poles[i] = new double[cols.Length][];
            weights[i] = new double[cols.Length];
            for (var j = 0; j < cols.Length; j++)
            {
                poles[i][j] = cols[j].Poles[i];
                weights[i][j] = arc.Weights![i] * (gen.Weights != null ? gen.Weights[j] : 1);
            }
        }
        return new NurbsSurface { DegU = 2, DegV = gen.Degree, KnotsU = arc.Knots, KnotsV = gen.Knots, Poles = poles, Weights = weights };
    }

    /// <summary>Sweeps a curve (U) along a vector: P(u, v) = C(u) + v d for v in [v0, v1].</summary>
    public static NurbsSurface ExtrudeCurve(NurbsCurve c, double[] d, double v0, double v1)
    {
        var poles = c.Poles.Select(p => new[] { Add(p, Mul(d, v0)), Add(p, Mul(d, v1)) }).ToArray();
        var weights = c.Weights != null ? c.Weights.Select(w => new[] { w, w }).ToArray() : null;
        return new NurbsSurface { DegU = c.Degree, DegV = 1, KnotsU = c.Knots, KnotsV = new[] { v0, v0, v1, v1 }, Poles = poles, Weights = weights };
    }

    /// <summary>A straight segment as a degree-1 curve on [t0, t1].</summary>
    public static NurbsCurve LineCurve(double[] a, double[] b, double t0 = 0, double t1 = 1) =>
        new() { Degree = 1, Knots = new[] { t0, t0, t1, t1 }, Poles = new[] { a, b }, Weights = null };

    /// <summary>The ruled surface between two curves (U along the curves, V from c0 to c1).</summary>
    public static NurbsSurface? RuledSurface(NurbsCurve c0, NurbsCurve c1)
    {
        var (a, b) = Compatible(c0, c1);
        if (a == null) return null;
        var poles = new double[a.Poles.Length][][];
        var anyWeights = a.Weights != null || b!.Weights != null;
        var weights = anyWeights ? new double[a.Poles.Length][] : null;
        for (var i = 0; i < a.Poles.Length; i++)
        {
            poles[i] = new[] { a.Poles[i], b!.Poles[i] };
            if (weights != null) weights[i] = new[] { a.Weights != null ? a.Weights[i] : 1, b!.Weights != null ? b!.Weights[i] : 1 };
        }
        return new NurbsSurface { DegU = a.Degree, DegV = 1, KnotsU = a.Knots, KnotsV = new double[] { 0, 0, 1, 1 }, Poles = poles, Weights = weights };
    }

    /// <summary>Two curves on [0, 1] with the same degree and knots (by degree elevation and knot insertion), or [null, null].</summary>
    private static (NurbsCurve? A, NurbsCurve? B) Compatible(NurbsCurve c0, NurbsCurve c1)
    {
        var a = ReparamCurve(ClampCurve(c0), 0, 1);
        var b = ReparamCurve(ClampCurve(c1), 0, 1);
        while (a.Degree < b.Degree) a = ElevateDegree(a);
        while (b.Degree < a.Degree) b = ElevateDegree(b);
        var merged = MergeKnots(a.Knots, b.Knots);
        a = Refine(a, merged);
        b = Refine(b, merged);
        if (a.Poles.Length != b.Poles.Length) return (null, null);
        // Ruled surfaces need one weight per pole pair to stay exact; mismatched weights are approximated.
        if (a.Weights != null && b.Weights != null)
            for (var i = 0; i < a.Weights.Length; i++)
                if (Math.Abs(a.Weights[i] - b.Weights[i]) > 1e-12) return (null, null);
        return (a, b);
    }

    private static double[] MergeKnots(double[] k0, double[] k1)
    {
        var (ka, ma) = CompressKnots(k0);
        var (kb, mb) = CompressKnots(k1);
        var output = new List<(double T, int M)>();
        void Put(double t, int m)
        {
            for (var i = 0; i < output.Count; i++)
                if (Math.Abs(output[i].T - t) < 1e-10) { output[i] = (output[i].T, Math.Max(output[i].M, m)); return; }
            output.Add((t, m));
        }
        for (var i = 0; i < ka.Length; i++) Put(ka[i], ma[i]);
        for (var i = 0; i < kb.Length; i++) Put(kb[i], mb[i]);
        var result = new List<double>();
        foreach (var (t, m) in output.OrderBy(x => x.T)) for (var j = 0; j < m; j++) result.Add(t);
        return result.ToArray();
    }

    /// <summary>Inserts knots until the curve's knot vector contains `target`.</summary>
    private static NurbsCurve Refine(NurbsCurve c, double[] target)
    {
        var knots = c.Knots;
        var hp = ToH(c);
        var (tk, tm) = CompressKnots(target);
        for (var i = 0; i < tk.Length; i++)
        {
            var t = tk[i];
            var have = knots.Count(x => Math.Abs(x - t) < 1e-10);
            var snapped = t;
            foreach (var x in knots) if (Math.Abs(x - t) < 1e-10) { snapped = x; break; }
            if (tm[i] > have) (knots, hp) = InsertKnotH(c.Degree, knots, hp, snapped, tm[i] - have);
        }
        return FromH(c.Degree, knots, hp, c.Weights != null);
    }

    /// <summary>Raises a clamped curve's degree by one, exactly (via Bezier pieces).</summary>
    public static NurbsCurve ElevateDegree(NurbsCurve c)
    {
        var p = c.Degree;
        // Split into Bezier pieces by raising every interior knot to multiplicity p.
        var (ks, mults) = CompressKnots(c.Knots);
        var knots = c.Knots;
        var hp = ToH(c);
        for (var i = 1; i < ks.Length - 1; i++) if (mults[i] < p) (knots, hp) = InsertKnotH(p, knots, hp, ks[i], p - mults[i]);
        var pieces = ks.Length - 1;
        var outH = new List<double[]>();
        for (var s = 0; s < pieces; s++)
        {
            var seg = hp.Skip(s * p).Take(p + 1).ToArray();
            var el = new List<double[]> { seg[0] };
            for (var i = 1; i <= p; i++)
            {
                var a = (double)i / (p + 1);
                var si = seg[i];
                var sp = seg[i - 1];
                var next = new double[si.Length];
                for (var d = 0; d < si.Length; d++) next[d] = a * sp[d] + (1 - a) * si[d];
                el.Add(next);
            }
            el.Add(seg[p]);
            if (s > 0) el.RemoveAt(0);
            outH.AddRange(el);
        }
        var outKnots = new List<double>();
        for (var i = 0; i < ks.Length; i++)
        {
            var m = i == 0 || i == ks.Length - 1 ? p + 2 : p + 1;
            for (var j = 0; j < m; j++) outKnots.Add(ks[i]);
        }
        return FromH(p + 1, outKnots.ToArray(), outH.ToArray(), c.Weights != null);
    }

    // ---------- interpolation ----------

    /// <summary>
    /// Solves A x = B for a banded matrix whose row i has non-zeros only in
    /// columns [i - w, i + w] (B-spline collocation matrices are totally
    /// positive, so no pivoting is needed). Each B row is a vector.
    /// </summary>
    public static double[][] SolveBanded(double[][] A, double[][] B, int w)
    {
        var n = A.Length;
        var a = A.Select(r => (double[])r.Clone()).ToArray();
        var b = B.Select(r => (double[])r.Clone()).ToArray();
        for (var c = 0; c < n; c++)
        {
            var piv = a[c][c];
            if (Math.Abs(piv) < 1e-300) throw new Exception("Singular interpolation system");
            for (var r = c + 1; r <= Math.Min(n - 1, c + w); r++)
            {
                var f = a[r][c] / piv;
                if (f == 0) continue;
                for (var k = c; k <= Math.Min(n - 1, c + w); k++) a[r][k] -= f * a[c][k];
                for (var d = 0; d < b[r].Length; d++) b[r][d] -= f * b[c][d];
            }
        }
        for (var r = n - 1; r >= 0; r--)
        {
            for (var k = r + 1; k <= Math.Min(n - 1, r + w); k++)
            {
                var f = a[r][k];
                if (f == 0) continue;
                for (var d = 0; d < b[r].Length; d++) b[r][d] -= f * b[k][d];
            }
            for (var d = 0; d < b[r].Length; d++) b[r][d] /= a[r][r];
        }
        return b;
    }

    /// <summary>Knots for interpolation at the given parameters by averaging (The NURBS Book 9.8).</summary>
    public static double[] AveragedKnots(double[] parameters, int p)
    {
        var n = parameters.Length;
        var knots = new double[n + p + 1];
        for (var i = 0; i <= p; i++) { knots[i] = parameters[0]; knots[n + i] = parameters[n - 1]; }
        for (var j = 1; j < n - p; j++)
        {
            var s = 0.0;
            for (var i = j; i < j + p; i++) s += parameters[i];
            knots[j + p] = s / p;
        }
        return knots;
    }

    /// <summary>Global interpolation (A9.1): a polynomial curve through the points at the parameters.</summary>
    public static NurbsCurve Interpolate(double[][] points, double[] parameters, int degree = 3)
    {
        var n = points.Length;
        var p = Math.Min(degree, n - 1);
        var knots = AveragedKnots(parameters, p);
        var A = new double[n][];
        for (var r = 0; r < n; r++)
        {
            var row = new double[n];
            var k = FindSpan(n, p, parameters[r], knots);
            var N = BasisFuns(k, parameters[r], p, knots);
            for (var j = 0; j <= p; j++) row[k - p + j] = N[j];
            A[r] = row;
        }
        var poles = SolveBanded(A, points, p);
        return new NurbsCurve { Degree = p, Knots = knots, Poles = poles, Weights = null };
    }

    public static double[] Uniform(double t0, double t1, int n)
    {
        var o = new double[n];
        for (var i = 0; i < n; i++) o[i] = i == n - 1 ? t1 : t0 + ((t1 - t0) * i) / (n - 1);
        return o;
    }

    /// <summary>
    /// A cubic curve through samples of `ev` on [t0, t1], keeping the parameter
    /// (the result at t is close to ev(t)), refined until it is within tol
    /// halfway between samples.
    /// </summary>
    public static NurbsCurve FitCurve(Func<double, double[]> ev, double t0, double t1, double tol, int maxPoints = 2049)
    {
        var n = 9;
        for (;;)
        {
            var parameters = Uniform(t0, t1, n);
            var c = Interpolate(parameters.Select(ev).ToArray(), parameters);
            var err = 0.0;
            for (var i = 0; i + 1 < n && err <= tol; i++)
            {
                var t = (parameters[i] + parameters[i + 1]) / 2;
                err = Math.Max(err, Distance(CurvePoint(c, t), ev(t)));
            }
            if (err <= tol || n >= maxPoints) return c;
            n = Math.Min(maxPoints, 2 * n - 1);
        }
    }

    /// <summary>
    /// A bicubic surface through samples of `ev` on [u0, u1] x [v0, v1], keeping
    /// the parameters, refined until it is within tol between samples.
    /// </summary>
    public static NurbsSurface FitSurface(Func<double, double, double[]> ev, double u0, double u1, double v0, double v1, double tol, int maxPoints = 129)
    {
        int nu = 9, nv = 9;
        for (;;)
        {
            var us = Uniform(u0, u1, nu);
            var vs = Uniform(v0, v1, nv);
            var grid = us.Select(u => vs.Select(v => ev(u, v)).ToArray()).ToArray();
            // Interpolate along V for each u, then the resulting columns along U.
            var rows = grid.Select(row => Interpolate(row, vs)).ToArray();
            var p = Math.Min(3, nu - 1);
            var nvp = rows[0].Poles.Length;
            var cols = new double[nvp][][];
            for (var j = 0; j < nvp; j++) cols[j] = Interpolate(rows.Select(r => r.Poles[j]).ToArray(), us).Poles;
            var knotsU = AveragedKnots(us, p);
            var s = new NurbsSurface
            {
                DegU = p, DegV = rows[0].Degree, KnotsU = knotsU, KnotsV = rows[0].Knots,
                Poles = us.Select((_, i) => cols.Select(c => c[i]).ToArray()).ToArray(), Weights = null,
            };
            double errU = 0, errV = 0;
            for (var i = 0; i + 1 < nu; i++)
            {
                for (var j = 0; j < nv; j++)
                {
                    var u = (us[i] + us[i + 1]) / 2;
                    errU = Math.Max(errU, Distance(SurfacePoint(s, u, vs[j]), ev(u, vs[j])));
                }
            }
            for (var i = 0; i < nu; i++)
            {
                for (var j = 0; j + 1 < nv; j++)
                {
                    var v = (vs[j] + vs[j + 1]) / 2;
                    errV = Math.Max(errV, Distance(SurfacePoint(s, us[i], v), ev(us[i], v)));
                }
            }
            var doneU = errU <= tol || nu >= maxPoints;
            var doneV = errV <= tol || nv >= maxPoints;
            if (doneU && doneV) return s;
            if (!doneU) nu = Math.Min(maxPoints, 2 * nu - 1);
            if (!doneV) nv = Math.Min(maxPoints, 2 * nv - 1);
        }
    }
}
