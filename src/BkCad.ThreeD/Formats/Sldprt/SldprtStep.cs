// Ported from reference/everything/src/parametric/src/formats/sldprt/step.ts (AGPL-3.0-only).
// Writes Parasolid bodies as a STEP (AP214) B-rep that the geometry kernel's
// STEP reader imports. Geometry is exact wherever STEP has the type; curves
// with no counterpart are sampled into cubic splines, and rolling-ball blends
// are rebuilt as rational B-spline surfaces. Parasolid works in metres; the
// file is written in millimetres.

using System.Globalization;
using BkCad.Core;

namespace BkCad.ThreeD.Formats.Sldprt;

public sealed class StepResult
{
    public string Text { get; set; } = "";
    public int Solids { get; set; }
    public int Sheets { get; set; }
    public int Faces { get; set; }
    /// <summary>Faces whose surface was rebuilt approximately (blends).</summary>
    public int Approximated { get; set; }
    /// <summary>Faces left out because their surface could not be represented.</summary>
    public int Skipped { get; set; }
    /// <summary>Why faces or edges were left out, for diagnostics.</summary>
    public List<string> Problems { get; set; } = new();
}

public sealed class StepPart
{
    public Graph Graph { get; set; } = null!;
    public List<XtNode> Bodies { get; set; } = new();
}

public static class SldprtStep
{
    private const double MM = 1000;

    private static string Real(double x)
    {
        if (!double.IsFinite(x)) return "0.";
        if (x == 0) return "0.";
        var s = Js.Num(x);
        var e = s.IndexOf('e');
        if (e >= 0)
        {
            var m = s[..e];
            if (!m.Contains('.')) m += ".";
            return m + "E" + s[(e + 1)..].Replace("+", "");
        }
        return s.Contains('.') ? s : s + ".";
    }

    private static string Ref(int id) => $"#{id}";
    private static string IdList(IEnumerable<int> ids) => $"({string.Join(",", ids.Select(Ref))})";
    private static string Reals(IEnumerable<double> xs) => $"({string.Join(",", xs.Select(Real))})";
    private static string Ints(IEnumerable<int> xs) => $"({string.Join(",", xs)})";
    private static string Bool(bool b) => b ? ".T." : ".F.";

    /// <summary>Distinct knots and multiplicities of an expanded knot vector.</summary>
    private static (double[] K, int[] M) Compress(IReadOnlyList<double> knots)
    {
        var k = new List<double>();
        var m = new List<int>();
        foreach (var t in knots)
        {
            if (k.Count > 0 && Math.Abs(t - k[^1]) <= 1e-14 * (1 + Math.Abs(t))) m[^1]++;
            else { k.Add(t); m.Add(1); }
        }
        return (k.ToArray(), m.ToArray());
    }

    private sealed class Spline
    {
        public Vec3[] Pts { get; set; } = Array.Empty<Vec3>();
        public double[] Knots { get; set; } = Array.Empty<double>();
    }

    /// <summary>A cubic spline through a curve within tol: Bezier segments from the
    /// curve's points and tangents, split until each matches the curve.</summary>
    private static Spline SampleCurve(Func<double, Vec3> ev, double t0, double t1, double tol, int maxSegs = 1024)
    {
        var h = (t1 - t0) * 1e-6;
        Vec3 DFwd(double t) => Vec.Scale(Vec.Sub(ev(t + h), ev(t)), 1 / h);
        Vec3 DBwd(double t) => Vec.Scale(Vec.Sub(ev(t), ev(t - h)), 1 / h);
        Vec3[] Seg(double a, double b)
        {
            var P0 = ev(a);
            var P3 = ev(b);
            var k = (b - a) / 3;
            return new[] { P0, Vec.Add(P0, Vec.Scale(DFwd(a), k)), Vec.Sub(P3, Vec.Scale(DBwd(b), k)), P3 };
        }
        Vec3 Bez(Vec3[] c, double s)
        {
            var r = 1 - s;
            return Vec.Add(Vec.Add(Vec.Scale(c[0], r * r * r), Vec.Scale(c[1], 3 * r * r * s)),
                Vec.Add(Vec.Scale(c[2], 3 * r * s * s), Vec.Scale(c[3], s * s * s)));
        }
        var output = new List<(double A, Vec3[] C)>();
        var stack = new List<(double A, double B, int Depth)>();
        const int n0 = 4;
        for (var i = n0 - 1; i >= 0; i--) stack.Add((t0 + ((t1 - t0) * i) / n0, t0 + ((t1 - t0) * (i + 1)) / n0, 0));
        while (stack.Count > 0)
        {
            var (a, b, depth) = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            var c = Seg(a, b);
            var err = 0.0;
            foreach (var s in new[] { 0.25, 0.5, 0.75 }) err = Math.Max(err, Vec.Dist(Bez(c, s), ev(a + (b - a) * s)));
            if (err > tol && depth < 12 && output.Count + stack.Count < maxSegs)
            {
                var m = (a + b) / 2;
                stack.Add((m, b, depth + 1));
                stack.Add((a, m, depth + 1));
            }
            else output.Add((a, c));
        }
        var pts = new List<Vec3> { output[0].C[0] };
        var knots = new List<double> { 0, 0, 0, 0 };
        var acc = 0.0;
        foreach (var (_, c) in output)
        {
            pts.Add(c[1]);
            pts.Add(c[2]);
            pts.Add(c[3]);
            acc += Math.Max(Vec.Dist(c[0], c[3]), 1e-12);
            knots.Add(acc);
            knots.Add(acc);
            knots.Add(acc);
        }
        knots.Add(acc);
        return new Spline { Pts = pts.ToArray(), Knots = knots.ToArray() };
    }

    private sealed class Fit
    {
        public double[][] Ctrl { get; set; } = Array.Empty<double[]>();
        public double[] Knots { get; set; } = Array.Empty<double>();
    }

    /// <summary>Global cubic interpolation of rows of values (The NURBS Book A9.1), chord-length parametrized.</summary>
    private static Fit Interpolate(double[][] rows, double[] param)
    {
        var n = rows.Length;
        var p = Math.Min(3, n - 1);
        var knots = new double[n + p + 1];
        for (var i = 0; i <= p; i++) { knots[i] = param[0]; knots[n + i] = param[n - 1]; }
        for (var j = 1; j < n - p; j++)
        {
            var s = 0.0;
            for (var i = j; i < j + p; i++) s += param[i];
            knots[j + p] = s / p;
        }
        double[] BasisRow(double t)
        {
            var N = new double[n];
            if (t >= knots[n]) { N[n - 1] = 1; return N; }
            var k = p;
            while (k < n - 1 && t >= knots[k + 1]) k++;
            var b = new double[p + 1];
            var left = new double[p + 1];
            var right = new double[p + 1];
            b[0] = 1;
            for (var j = 1; j <= p; j++)
            {
                left[j] = t - knots[k + 1 - j];
                right[j] = knots[k + j] - t;
                var saved = 0.0;
                for (var r = 0; r < j; r++)
                {
                    var tmp = b[r] / (right[r + 1] + left[j - r]);
                    b[r] = saved + right[r + 1] * tmp;
                    saved = left[j - r] * tmp;
                }
                b[j] = saved;
            }
            for (var j = 0; j <= p; j++) N[k - p + j] = b[j];
            return N;
        }
        var A = param.Select(BasisRow).ToArray();
        var m = rows[0].Length;
        var B = rows.Select(r => (double[])r.Clone()).ToArray();
        // Gaussian elimination with partial pivoting (systems are small).
        for (var c = 0; c < n; c++)
        {
            var piv = c;
            for (var r = c + 1; r < n; r++) if (Math.Abs(A[r][c]) > Math.Abs(A[piv][c])) piv = r;
            (A[c], A[piv]) = (A[piv], A[c]);
            (B[c], B[piv]) = (B[piv], B[c]);
            var d = A[c][c];
            if (Math.Abs(d) < 1e-300) throw new GeomError("Singular interpolation");
            for (var r = c + 1; r < n; r++)
            {
                var f = A[r][c] / d;
                if (f == 0 || double.IsNaN(f)) continue;
                for (var k = c; k < n; k++) A[r][k] -= f * A[c][k];
                for (var k = 0; k < m; k++) B[r][k] -= f * B[c][k];
            }
        }
        var X = new double[n][];
        for (var r = 0; r < n; r++) X[r] = new double[m];
        for (var r = n - 1; r >= 0; r--)
        {
            for (var k = 0; k < m; k++)
            {
                var s = B[r][k];
                for (var c = r + 1; c < n; c++) s -= A[r][c] * X[c][k];
                X[r][k] = s / A[r][r];
            }
        }
        return new Fit { Ctrl = X, Knots = knots };
    }

    private sealed class StepWriter
    {
        private readonly List<string> lines = new();
        private int n;

        public int Add(string s)
        {
            n++;
            lines.Add($"#{n}={s};");
            return n;
        }

        public int Point(Vec3 p) => Add($"CARTESIAN_POINT('',({Real(p.X * MM)},{Real(p.Y * MM)},{Real(p.Z * MM)}))");

        public int Dir(Vec3 d)
        {
            var u = Vec.Normalize(d);
            return Add($"DIRECTION('',({Real(u.X)},{Real(u.Y)},{Real(u.Z)}))");
        }

        public int Axis2(Vec3 o, Vec3 z, Vec3 x)
        {
            // Re-orthogonalize x against z: STEP readers reject skewed placements.
            var zz = Vec.Normalize(z);
            var xx = Vec.Normalize(Vec.Sub(x, Vec.Scale(zz, Vec.Dot(x, zz))));
            return Add($"AXIS2_PLACEMENT_3D('',#{Point(o)},#{Dir(zz)},#{Dir(xx)})");
        }

        public string Body => string.Join("\n", lines);
    }

    public static StepResult WriteStep(IReadOnlyList<StepPart> parts, string name, string source = "a SolidWorks part")
    {
        var w = new StepWriter();
        var res = new StepResult();

        // Model extent sets the sampling tolerance.
        var lo = new Vec3(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);
        var hi = new Vec3(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity);
        foreach (var pt in parts)
        {
            foreach (var n in pt.Graph.Nodes.Values)
            {
                if (n.Name != "POINT") continue;
                if (n["pvec"] is not double[] p || p.Length != 3 || !p.All(double.IsFinite)) continue;
                lo = new Vec3(Math.Min(lo.X, p[0]), Math.Min(lo.Y, p[1]), Math.Min(lo.Z, p[2]));
                hi = new Vec3(Math.Max(hi.X, p[0]), Math.Max(hi.Y, p[1]), Math.Max(hi.Z, p[2]));
            }
        }
        var diag = double.IsFinite(lo.X) ? Math.Max(Vec.Dist(lo, hi), 1e-3) : 0.1;
        var tol = Math.Max(diag * 1e-6, 1e-9);

        var items = new List<int>();
        foreach (var pt in parts) items.AddRange(EmitBodies(w, pt.Graph, pt.Bodies, tol, res));
        foreach (var pt in parts)
            foreach (var problem in pt.Graph.Problems)
                if (!res.Problems.Contains(problem)) res.Problems.Add(problem);

        var sb = new System.Text.StringBuilder();
        foreach (var ch in name)
        {
            var c = ch < 0x20 || ch > 0x7e ? '_' : ch;
            if (c == '\'') sb.Append("''"); else sb.Append(c);
        }
        var safe = sb.ToString();
        var appCtx = w.Add("APPLICATION_CONTEXT('automotive design')");
        w.Add($"APPLICATION_PROTOCOL_DEFINITION('international standard','automotive_design',2000,{Ref(appCtx)})");
        var prodCtx = w.Add($"PRODUCT_CONTEXT('',{Ref(appCtx)},'mechanical')");
        var prod = w.Add($"PRODUCT('{safe}','{safe}','',({Ref(prodCtx)}))");
        var pdf = w.Add($"PRODUCT_DEFINITION_FORMATION('','',{Ref(prod)})");
        var pdc = w.Add($"PRODUCT_DEFINITION_CONTEXT('part definition',{Ref(appCtx)},'design')");
        var pd = w.Add($"PRODUCT_DEFINITION('design','',{Ref(pdf)},{Ref(pdc)})");
        var pds = w.Add($"PRODUCT_DEFINITION_SHAPE('','',{Ref(pd)})");
        var lu = w.Add("(LENGTH_UNIT()NAMED_UNIT(*)SI_UNIT(.MILLI.,.METRE.))");
        var au = w.Add("(NAMED_UNIT(*)PLANE_ANGLE_UNIT()SI_UNIT($,.RADIAN.))");
        var su = w.Add("(NAMED_UNIT(*)SI_UNIT($,.STERADIAN.)SOLID_ANGLE_UNIT())");
        var unc = w.Add($"UNCERTAINTY_MEASURE_WITH_UNIT(LENGTH_MEASURE({Real(Math.Max(tol * MM, 1e-6))}),{Ref(lu)},'distance_accuracy_value','')");
        var gctx = w.Add($"(GEOMETRIC_REPRESENTATION_CONTEXT(3)GLOBAL_UNCERTAINTY_ASSIGNED_CONTEXT(({Ref(unc)}))GLOBAL_UNIT_ASSIGNED_CONTEXT(({Ref(lu)},{Ref(au)},{Ref(su)}))REPRESENTATION_CONTEXT('',''))");
        var origin = w.Axis2(new Vec3(0, 0, 0), new Vec3(0, 0, 1), new Vec3(1, 0, 0));
        var allItems = new List<int> { origin };
        allItems.AddRange(items);
        var rep = w.Add($"ADVANCED_BREP_SHAPE_REPRESENTATION('',{IdList(allItems)},{Ref(gctx)})");
        w.Add($"SHAPE_DEFINITION_REPRESENTATION({Ref(pds)},{Ref(rep)})");

        res.Text = string.Join("\n", new[]
        {
            "ISO-10303-21;",
            "HEADER;",
            $"FILE_DESCRIPTION(('Converted from {source}'),'2;1');",
            $"FILE_NAME('{safe}','{DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)}',(''),(''),'3D','3D','');",
            "FILE_SCHEMA(('AUTOMOTIVE_DESIGN { 1 0 10303 214 1 1 1 1 }'));",
            "ENDSEC;",
            "DATA;",
            w.Body,
            "ENDSEC;",
            "END-ISO-10303-21;",
            "",
        });
        return res;
    }

    private static string StepString(string s)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (ch == '\'') { sb.Append("''"); continue; }
            if (ch == '\\') { sb.Append("\\\\"); continue; }
            if (ch >= 0x20 && ch <= 0x7e) { sb.Append(ch); continue; }
            if (ch < 0x20) { sb.Append(' '); continue; }
            sb.Append("\\X2\\");
            while (i < s.Length && s[i] > 0x7e)
            {
                sb.Append(((int)s[i]).ToString("X4", CultureInfo.InvariantCulture));
                i++;
            }
            sb.Append("\\X0\\");
            i--;
        }
        return sb.ToString();
    }

    private sealed record AssemblyProduct(int Product, int Pd, int Pds, int Rep);

    public static StepResult WriteAssembly(StepAssemblyNode root, Graph graph, string name, string source = "a Parasolid X_T file")
    {
        var w = new StepWriter();
        var res = new StepResult();

        var lo = new Vec3(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);
        var hi = new Vec3(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity);
        foreach (var n in graph.Nodes.Values)
        {
            if (n.Name != "POINT") continue;
            if (n["pvec"] is not double[] p || p.Length != 3 || !p.All(double.IsFinite)) continue;
            lo = new Vec3(Math.Min(lo.X, p[0]), Math.Min(lo.Y, p[1]), Math.Min(lo.Z, p[2]));
            hi = new Vec3(Math.Max(hi.X, p[0]), Math.Max(hi.Y, p[1]), Math.Max(hi.Z, p[2]));
        }
        var diag = double.IsFinite(lo.X) ? Math.Max(Vec.Dist(lo, hi), 1e-3) : 0.1;
        var tol = Math.Max(diag * 1e-6, 1e-9);

        foreach (var problem in graph.Problems)
            if (!res.Problems.Contains(problem)) res.Problems.Add(problem);

        var sb = new System.Text.StringBuilder();
        foreach (var ch in name)
        {
            var c = ch < 0x20 || ch > 0x7e ? '_' : ch;
            if (c == '\'') sb.Append("''"); else sb.Append(c);
        }
        var safe = sb.ToString();

        var appCtx = w.Add("APPLICATION_CONTEXT('automotive design')");
        w.Add($"APPLICATION_PROTOCOL_DEFINITION('international standard','automotive_design',2000,{Ref(appCtx)})");
        var origin = w.Axis2(new Vec3(0, 0, 0), new Vec3(0, 0, 1), new Vec3(1, 0, 0));

        var memo = new Dictionary<StepAssemblyNode, AssemblyProduct>();
        var occurrenceIndex = 0;

        AssemblyProduct EmitProduct(StepAssemblyNode node)
        {
            if (memo.TryGetValue(node, out var cached)) return cached;

            var productName = StepString(node.Name);
            var prodCtx = w.Add($"PRODUCT_CONTEXT('',{Ref(appCtx)},'mechanical')");
            var prod = w.Add($"PRODUCT('{productName}','{productName}','',({Ref(prodCtx)}))");
            var pdf = w.Add($"PRODUCT_DEFINITION_FORMATION('','',{Ref(prod)})");
            var pdc = w.Add($"PRODUCT_DEFINITION_CONTEXT('part definition',{Ref(appCtx)},'design')");
            var pd = w.Add($"PRODUCT_DEFINITION('design','',{Ref(pdf)},{Ref(pdc)})");
            var pds = w.Add($"PRODUCT_DEFINITION_SHAPE('','',{Ref(pd)})");

            var axes = new List<(string OccName, AssemblyProduct Child, int Axis)>();
            foreach (var occ in node.Occurrences)
            {
                var child = EmitProduct(occ.Target);
                var z = new Vec3(occ.Rotation[2], occ.Rotation[5], occ.Rotation[8]);
                var x = new Vec3(occ.Rotation[0], occ.Rotation[3], occ.Rotation[6]);
                if (Vec.Len(z) < 1e-6) { z = new Vec3(0, 0, 1); x = new Vec3(1, 0, 0); }
                if (Vec.Len(Vec.Sub(x, Vec.Scale(z, Vec.Dot(x, z) / Vec.Dot(z, z)))) < 1e-6)
                    x = Vec.Perpendicular(z);
                var axis = w.Axis2(
                    new Vec3(occ.Translation[0], occ.Translation[1], occ.Translation[2]), z, x);
                axes.Add((occ.Name, child, axis));
            }

            var lu = w.Add("(LENGTH_UNIT()NAMED_UNIT(*)SI_UNIT(.MILLI.,.METRE.))");
            var au = w.Add("(NAMED_UNIT(*)PLANE_ANGLE_UNIT()SI_UNIT($,.RADIAN.))");
            var su = w.Add("(NAMED_UNIT(*)SI_UNIT($,.STERADIAN.)SOLID_ANGLE_UNIT())");
            var unc = w.Add($"UNCERTAINTY_MEASURE_WITH_UNIT(LENGTH_MEASURE({Real(Math.Max(tol * MM, 1e-6))}),{Ref(lu)},'distance_accuracy_value','')");
            var gctx = w.Add($"(GEOMETRIC_REPRESENTATION_CONTEXT(3)GLOBAL_UNCERTAINTY_ASSIGNED_CONTEXT(({Ref(unc)}))GLOBAL_UNIT_ASSIGNED_CONTEXT(({Ref(lu)},{Ref(au)},{Ref(su)}))REPRESENTATION_CONTEXT('',''))");

            int rep;
            if (node.Body != null)
            {
                var items = new List<int> { origin };
                items.AddRange(EmitBodies(w, graph, new List<XtNode> { node.Body }, tol, res));
                rep = w.Add($"ADVANCED_BREP_SHAPE_REPRESENTATION('',{IdList(items)},{Ref(gctx)})");
            }
            else
            {
                var items = new List<int> { origin };
                items.AddRange(axes.Select(a => a.Axis));
                rep = w.Add($"SHAPE_REPRESENTATION('',{IdList(items)},{Ref(gctx)})");
            }
            w.Add($"SHAPE_DEFINITION_REPRESENTATION({Ref(pds)},{Ref(rep)})");

            var info = new AssemblyProduct(prod, pd, pds, rep);
            memo[node] = info;

            foreach (var (occName, child, axis) in axes)
            {
                var tr = w.Add($"ITEM_DEFINED_TRANSFORMATION('','',{Ref(origin)},{Ref(axis)})");
                var rel = w.Add($"(REPRESENTATION_RELATIONSHIP('','',{Ref(child.Rep)},{Ref(rep)}) REPRESENTATION_RELATIONSHIP_WITH_TRANSFORMATION({Ref(tr)}) SHAPE_REPRESENTATION_RELATIONSHIP())");
                var iid = occurrenceIndex++;
                var nauo = w.Add($"NEXT_ASSEMBLY_USAGE_OCCURRENCE('{iid}','{StepString(occName)}','',{Ref(pd)},{Ref(child.Pd)},$)");
                var occPds = w.Add($"PRODUCT_DEFINITION_SHAPE('Placement','Placement of an item',{Ref(nauo)})");
                w.Add($"CONTEXT_DEPENDENT_SHAPE_REPRESENTATION({Ref(rel)},{Ref(occPds)})");
            }
            w.Add($"PRODUCT_RELATED_PRODUCT_CATEGORY('part',$,({Ref(prod)}))");
            return info;
        }

        EmitProduct(root);

        res.Text = string.Join("\n", new[]
        {
            "ISO-10303-21;",
            "HEADER;",
            $"FILE_DESCRIPTION(('Converted from {source}'),'2;1');",
            $"FILE_NAME('{safe}','{DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)}',(''),(''),'3D','3D','');",
            "FILE_SCHEMA(('AUTOMOTIVE_DESIGN { 1 0 10303 214 1 1 1 1 }'));",
            "ENDSEC;",
            "DATA;",
            w.Body,
            "ENDSEC;",
            "END-ISO-10303-21;",
            "",
        });
        return res;
    }

    private static double[] EvalRows(Fit fit, double t)
    {
        var n = fit.Ctrl.Length;
        var p = Math.Min(3, n - 1);
        var k = fit.Knots;
        // de Boor on the row vectors.
        var s = p;
        while (s < n - 1 && t >= k[s + 1]) s++;
        var d = new double[p + 1][];
        for (var j = 0; j <= p; j++) d[j] = (double[])fit.Ctrl[s - p + j].Clone();
        for (var r = 1; r <= p; r++)
        {
            for (var j = p; j >= r; j--)
            {
                var i = s - p + j;
                var den = k[i + p - r + 1] - k[i];
                var a = den != 0 && !double.IsNaN(den) ? (t - k[i]) / den : 0;
                var row = new double[d[j].Length];
                for (var q = 0; q < row.Length; q++) row[q] = (1 - a) * d[j - 1][q] + a * d[j][q];
                d[j] = row;
            }
        }
        return d[p];
    }

    private static double JsSign(double x) => double.IsNaN(x) ? double.NaN : x > 0 ? 1 : x < 0 ? -1 : 0;

    private sealed class Emitter
    {
        private readonly StepWriter w;
        private readonly Graph g;
        private readonly double tol;
        private readonly StepResult res;
        private readonly Dictionary<int, Curve?> curveCache = new();
        private readonly Dictionary<int, int> vertexIds = new();
        private readonly Dictionary<int, int?> edgeIds = new();
        private readonly record struct SurfaceRef(int Id, bool Flip);
        private readonly Dictionary<int, SurfaceRef?> surfIds = new();

        public Emitter(StepWriter w, Graph g, double tol, StepResult res)
        {
            this.w = w;
            this.g = g;
            this.tol = tol;
            this.res = res;
        }

        private Curve? CurveOf(XtNode n)
        {
            if (!curveCache.TryGetValue(n.Id, out var c))
            {
                try { c = Geom.MakeCurve(g, n); }
                catch (Exception err)
                {
                    g.AddProblem($"curve {n.Id}: {err.Message}");
                    c = null;
                }
                curveCache[n.Id] = c;
            }
            return c;
        }

        private Vec3? PointOf(XtNode? v)
        {
            var p = v != null ? g.Ref(v, "point") : null;
            if (p != null && p["pvec"] is double[] pv && pv.Length == 3 && pv.All(double.IsFinite))
                return new Vec3(pv[0], pv[1], pv[2]);
            return null;
        }

        // ---- vertices ----
        private int VertexOut(XtNode v, Vec3 p)
        {
            if (!vertexIds.TryGetValue(v.Id, out var id) || id == 0)
            {
                id = w.Add($"VERTEX_POINT('',{Ref(w.Point(p))})");
                vertexIds[v.Id] = id;
            }
            return id;
        }

        // ---- curves ----
        private int LineOut(Vec3 p, Vec3 d) => w.Add($"LINE('',{Ref(w.Point(p))},{Ref(w.Add($"VECTOR('',{Ref(w.Dir(d))},1.)"))})");

        private int ConicOut(XtNode n)
        {
            var ax = w.Axis2(XtValues.Vec(n, "centre"), XtValues.Vec(n, "normal"), XtValues.Vec(n, "x_axis"));
            return n.Name == "CIRCLE"
                ? w.Add($"CIRCLE('',{Ref(ax)},{Real(XtValues.Num(n, "radius") * MM)})")
                : w.Add($"ELLIPSE('',{Ref(ax)},{Real(XtValues.Num(n, "major_radius") * MM)},{Real(XtValues.Num(n, "minor_radius") * MM)})");
        }

        private int BCurveOut(XtNode n)
        {
            var c = Geom.NurbsCurve(g, n);
            var pts = c.Ctrl.Select(h => c.Rational ? new Vec3(h[0] / h[3], h[1] / h[3], h[2] / h[3]) : new Vec3(h[0], h[1], h[2])).ToList();
            var (k, m) = Compress(c.Knots);
            var ids = pts.Select(p => w.Point(p)).ToList();
            if (!c.Rational)
                return w.Add($"B_SPLINE_CURVE_WITH_KNOTS('',{c.Degree},{IdList(ids)},.UNSPECIFIED.,.F.,.F.,{Ints(m)},{Reals(k)},.UNSPECIFIED.)");
            return w.Add($"(BOUNDED_CURVE()B_SPLINE_CURVE({c.Degree},{IdList(ids)},.UNSPECIFIED.,.F.,.F.)B_SPLINE_CURVE_WITH_KNOTS({Ints(m)},{Reals(k)},.UNSPECIFIED.)CURVE()GEOMETRIC_REPRESENTATION_ITEM()RATIONAL_B_SPLINE_CURVE({Reals(c.Ctrl.Select(h => h[3]))})REPRESENTATION_ITEM(''))");
        }

        private int SplineOut(Spline s)
        {
            var (k, m) = Compress(s.Knots);
            return w.Add($"B_SPLINE_CURVE_WITH_KNOTS('',3,{IdList(s.Pts.Select(p => w.Point(p)))},.UNSPECIFIED.,.F.,.F.,{Ints(m)},{Reals(k)},.UNSPECIFIED.)");
        }

        private static readonly HashSet<string> exact = new() { "LINE", "CIRCLE", "ELLIPSE", "B_CURVE" };
        private static double WrapPos(double a, double p) => ((a % p) + p) % p;

        /// <summary>The geometry of an edge from S to E: an exact curve and its sense, or a sampled spline.</summary>
        private (int Curve, bool Same) EdgeGeometry(XtNode e, XtNode pos, Vec3 S, Vec3 E, bool closed)
        {
            var c = g.Ref(e, "curve");
            var eCurve = c;
            if (c == null)
            {
                // Tolerant edge: its geometry is the curve of one of its halfedges.
                c = g.Ref(pos, "curve") ?? g.Ref(g.Ref(pos, "other") ?? pos, "curve");
            }
            if (c == null)
            {
                if (!closed && Vec.Dist(S, E) > 0) return (LineOut(S, Vec.Sub(E, S)), true);
                throw new GeomError("Edge without geometry");
            }
            var basis = c;
            XtNode? trimmed = null;
            var basisCurve = g.Ref(c, "basis_curve");
            if (c.Name == "TRIMMED_CURVE" && basisCurve != null) { trimmed = c; basis = basisCurve; }
            // A halfedge's own untrimmed curve runs with the halfedge, not the edge: sample it.
            if (exact.Contains(basis.Name) && (trimmed != null || ReferenceEquals(c, eCurve)))
            {
                bool same;
                if (basis.Name == "LINE") same = closed ? XtValues.Sign(c) > 0 : Vec.Dot(Vec.Sub(E, S), XtValues.Vec(basis, "direction")) > 0;
                else if (trimmed == null || closed) same = XtValues.Sign(c) > 0;
                else if (basis.Name == "B_CURVE")
                {
                    // The trimmed curve runs with the edge when its sense is '+', and
                    // with its basis unless the basis has sense '-'.
                    same = XtValues.Sign(c) * XtValues.Sign(basis) > 0;
                }
                else
                {
                    // On a circle or ellipse, take the arc through the trimmed interval's middle.
                    var cv = CurveOf(basis)!;
                    double ta = XtValues.Num(trimmed!, "parm_1"), tb = XtValues.Num(trimmed!, "parm_2");
                    if (XtValues.Sign(basis) < 0) (ta, tb) = (tb, ta);
                    var P = cv.Period ?? 2 * Math.PI;
                    var mid = cv.Eval(ta + WrapPos(tb - ta, P) / 2);
                    var tS = cv.Param(S);
                    same = WrapPos(cv.Param(mid) - tS, P) < WrapPos(cv.Param(E) - tS, P);
                }
                var curve = basis.Name == "LINE" ? LineOut(XtValues.Vec(basis, "pvec"), XtValues.Vec(basis, "direction"))
                    : basis.Name == "B_CURVE" ? BCurveOut(basis) : ConicOut(basis);
                return (curve, same);
            }
            var curveOf = CurveOf(c);
            if (curveOf == null) throw new GeomError($"Unsupported curve {c.Name}");
            double t0, t1;
            if (closed)
            {
                if (curveOf.Range == null) throw new GeomError("Closed edge on an unbounded curve");
                var range = curveOf.Range.Value;
                if (XtValues.Sign(c) > 0) (t0, t1) = (range.Lo, range.Hi);
                else (t0, t1) = (range.Hi, range.Lo);
            }
            else
            {
                t0 = curveOf.Param(S);
                t1 = curveOf.Param(E, t0);
                if (curveOf.Period.HasValue)
                {
                    // Go the way the curve's sense says.
                    var period = curveOf.Period.Value;
                    if (XtValues.Sign(c) > 0 && t1 <= t0) t1 += period;
                    if (XtValues.Sign(c) < 0 && t1 >= t0) t1 -= period;
                }
            }
            var spline = SampleCurve(curveOf.Eval, t0, t1, tol);
            // Pin the ends to the vertices exactly.
            spline.Pts[0] = S;
            spline.Pts[^1] = closed ? S : E;
            return (SplineOut(spline), true);
        }

        private readonly record struct EdgeEnds(XtNode Pos, XtNode? StartV, XtNode? EndV, Vec3? S, Vec3? E);

        /// <summary>An edge's positive halfedge and its start and end vertices: a
        /// halfedge's vertex is the one at its forward end.</summary>
        private EdgeEnds GetEdgeEnds(XtNode e)
        {
            var h = g.Ref(e, "halfedge");
            if (h == null) throw new GeomError("Edge without halfedges");
            var other = g.Ref(h, "other");
            var pos = h["sense"] as string == "-" && other != null ? other : h;
            var endV = g.Ref(pos, "vertex");
            var startV = g.Ref(g.Ref(pos, "other") ?? g.Ref(pos, "backward") ?? pos, "vertex");
            return new EdgeEnds(pos, startV, endV, PointOf(startV), PointOf(endV));
        }

        private int? EdgeOut(XtNode e)
        {
            if (edgeIds.TryGetValue(e.Id, out var cached)) return cached;
            int? result = null;
            try
            {
                var ends = GetEdgeEnds(e);
                var pos = ends.Pos;
                var startV = ends.StartV;
                var endV = ends.EndV;
                var S = ends.S;
                var E = ends.E;
                var closed = startV == null || endV == null || ReferenceEquals(startV, endV);
                int vs, ve;
                if (closed)
                {
                    var v = startV ?? endV;
                    if (S == null) S = E;
                    if (S == null)
                    {
                        // Ring edge with no vertex: put one where the curve starts.
                        var c = g.Ref(e, "curve") ?? g.Ref(pos, "curve");
                        var cv = c != null ? CurveOf(c) : null;
                        if (cv?.Range == null) throw new GeomError("Ring edge without a bounded curve");
                        S = cv.Eval(XtValues.Sign(c!) > 0 ? cv.Range.Value.Lo : cv.Range.Value.Hi);
                    }
                    E = S;
                    vs = ve = v != null ? VertexOut(v, S!.Value) : w.Add($"VERTEX_POINT('',{Ref(w.Point(S!.Value))})");
                }
                else
                {
                    if (S == null || E == null) throw new GeomError("Vertex without a point");
                    vs = VertexOut(startV!, S.Value);
                    ve = VertexOut(endV!, E.Value);
                }
                var (curve, same) = EdgeGeometry(e, pos, S!.Value, E!.Value, closed);
                result = w.Add($"EDGE_CURVE('',{Ref(vs)},{Ref(ve)},{Ref(curve)},{Bool(same)})");
            }
            catch (Exception err)
            {
                res.Problems.Add($"edge {e.Id}: {err.Message}");
                result = null;
            }
            edgeIds[e.Id] = result;
            return result;
        }

        // ---- surfaces ----
        private int NurbsSurfOut(double[][][] ctrl, int du, int dv, double[] uk, double[] vk, bool rational)
        {
            var rows = ctrl.Select(row => IdList(row.Select(h => w.Point(rational ? new Vec3(h[0] / h[3], h[1] / h[3], h[2] / h[3]) : new Vec3(h[0], h[1], h[2])))));
            var (uK, uM) = Compress(uk);
            var (vK, vM) = Compress(vk);
            var net = $"({string.Join(",", rows)})";
            if (!rational)
                return w.Add($"B_SPLINE_SURFACE_WITH_KNOTS('',{du},{dv},{net},.UNSPECIFIED.,.F.,.F.,.F.,{Ints(uM)},{Ints(vM)},{Reals(uK)},{Reals(vK)},.UNSPECIFIED.)");
            var weights = $"({string.Join(",", ctrl.Select(row => Reals(row.Select(h => h[3]))))})";
            return w.Add($"(BOUNDED_SURFACE()B_SPLINE_SURFACE({du},{dv},{net},.UNSPECIFIED.,.F.,.F.,.F.)B_SPLINE_SURFACE_WITH_KNOTS({Ints(uM)},{Ints(vM)},{Reals(uK)},{Reals(vK)},.UNSPECIFIED.)GEOMETRIC_REPRESENTATION_ITEM()RATIONAL_B_SPLINE_SURFACE({weights})REPRESENTATION_ITEM('')SURFACE())");
        }

        /// <summary>A curve entity for a swept or spun surface's profile.</summary>
        private int ProfileOut(XtNode c)
        {
            if (c.Name == "LINE") return LineOut(XtValues.Vec(c, "pvec"), XtValues.Vec(c, "direction"));
            if (c.Name == "CIRCLE" || c.Name == "ELLIPSE") return ConicOut(c);
            if (c.Name == "B_CURVE") return BCurveOut(c);
            var basis = c.Name == "TRIMMED_CURVE" ? g.Ref(c, "basis_curve") : null;
            if (basis != null) return ProfileOut(basis);
            var cv = CurveOf(c);
            if (cv?.Range == null) throw new GeomError($"Unsupported profile {c.Name}");
            return SplineOut(SampleCurve(cv.Eval, cv.Range.Value.Lo, cv.Range.Value.Hi, tol));
        }

        /// <summary>Exact surface entity, and whether its natural normal is the reverse of Parasolid's.</summary>
        private SurfaceRef? SurfaceOut(XtNode s)
        {
            if (surfIds.TryGetValue(s.Id, out var cached)) return cached;
            SurfaceRef? r = null;
            try
            {
                switch (s.Name)
                {
                    case "PLANE":
                        r = new SurfaceRef(w.Add($"PLANE('',{Ref(w.Axis2(XtValues.Vec(s, "pvec"), XtValues.Vec(s, "normal"), XtValues.Vec(s, "x_axis")))})"), false);
                        break;
                    case "CYLINDER":
                        r = new SurfaceRef(w.Add($"CYLINDRICAL_SURFACE('',{Ref(w.Axis2(XtValues.Vec(s, "pvec"), XtValues.Vec(s, "axis"), XtValues.Vec(s, "x_axis")))},{Real(XtValues.Num(s, "radius") * MM)})"), false);
                        break;
                    case "CONE":
                    {
                        var ang = Math.Atan2(XtValues.Num(s, "sin_half_angle"), XtValues.Num(s, "cos_half_angle"));
                        r = new SurfaceRef(w.Add($"CONICAL_SURFACE('',{Ref(w.Axis2(XtValues.Vec(s, "pvec"), XtValues.Vec(s, "axis"), XtValues.Vec(s, "x_axis")))},{Real(XtValues.Num(s, "radius") * MM)},{Real(ang)})"), false);
                        break;
                    }
                    case "SPHERE":
                        r = new SurfaceRef(w.Add($"SPHERICAL_SURFACE('',{Ref(w.Axis2(XtValues.Vec(s, "centre"), XtValues.Vec(s, "axis"), XtValues.Vec(s, "x_axis")))},{Real(XtValues.Num(s, "radius") * MM)})"), false);
                        break;
                    case "TORUS":
                        r = new SurfaceRef(w.Add($"TOROIDAL_SURFACE('',{Ref(w.Axis2(XtValues.Vec(s, "centre"), XtValues.Vec(s, "axis"), XtValues.Vec(s, "x_axis")))},{Real(XtValues.Num(s, "major_radius") * MM)},{Real(XtValues.Num(s, "minor_radius") * MM)})"), false);
                        break;
                    case "B_SURFACE":
                    {
                        var n = Geom.NurbsSurface(g, s);
                        r = new SurfaceRef(NurbsSurfOut(n.Ctrl, n.Du, n.Dv, n.Uk, n.Vk, n.Rational), false);
                        break;
                    }
                    case "SWEPT_SURF":
                    {
                        var d = XtValues.Vec(s, "sweep");
                        var prof = ProfileOut(g.Ref(s, "section")!);
                        r = new SurfaceRef(w.Add($"SURFACE_OF_LINEAR_EXTRUSION('',{Ref(prof)},{Ref(w.Add($"VECTOR('',{Ref(w.Dir(d))},{Real(Vec.Len(d) * MM)})"))})"), false);
                        break;
                    }
                    case "SPUN_SURF":
                    {
                        var prof = ProfileOut(g.Ref(s, "profile")!);
                        var ax = w.Add($"AXIS1_PLACEMENT('',{Ref(w.Point(XtValues.Vec(s, "base")))},{Ref(w.Dir(XtValues.Vec(s, "axis")))})");
                        // STEP puts the angle in u and the profile in v, the reverse of Parasolid.
                        r = new SurfaceRef(w.Add($"SURFACE_OF_REVOLUTION('',{Ref(prof)},{Ref(ax)})"), true);
                        break;
                    }
                    case "OFFSET_SURF":
                    {
                        var baseNode = g.Ref(s, "surface");
                        var b = baseNode != null ? SurfaceOut(baseNode) : null;
                        if (b == null) break;
                        var bv = b.Value;
                        r = new SurfaceRef(w.Add($"OFFSET_SURFACE('',{Ref(bv.Id)},{Real(XtValues.Num(s, "offset") * XtValues.Sign(baseNode!) * (bv.Flip ? -1 : 1) * MM)},.F.)"), bv.Flip);
                        break;
                    }
                }
            }
            catch (Exception err)
            {
                g.AddProblem($"surface {s.Id}: {err.Message}");
                Diagnostics.Report($"SLDPRT: surface {s.Id} ({s.Name}) could not be converted", err);
                r = null;
            }
            surfIds[s.Id] = r;
            return r;
        }

        // ---- rolling-ball blends ----

        /// <summary>The rolling-ball surface over the spine interval the face occupies.</summary>
        private (int Id, Surface Surf) BlendOut(XtNode s, List<Vec3> facePts)
        {
            var spineNode = g.Ref(s, "spine");
            var spine = spineNode != null ? CurveOf(spineNode) : null;
            var supports = g.Refs(s, "surface");
            if (spine == null || supports.Count != 2 || supports[0] == null || supports[1] == null || facePts.Count == 0)
                throw new GeomError("blend without spine or supports");
            var touch = supports.Select(q => Geom.SupportContact(g, q!)).ToList();
            if (touch[0] == null || touch[1] == null)
                throw new GeomError($"unsupported blend supports {string.Join(",", supports.Select(q => q!.Name))}");
            double[]? Section(double t)
            {
                var c = spine.Eval(t);
                var p1 = touch[0]!(c);
                var p2 = touch[1]!(c);
                var r1 = Vec.Dist(p1, c);
                var r2 = Vec.Dist(p2, c);
                if (r1 < 1e-12 || r2 < 1e-12) return null;
                var e1 = Vec.Scale(Vec.Sub(p1, c), 1 / r1);
                var e2 = Vec.Scale(Vec.Sub(p2, c), 1 / r2);
                var cosT = Math.Max(-1, Math.Min(1, Vec.Dot(e1, e2)));
                if (cosT < -0.999) return null;
                var wgt = Math.Sqrt((1 + cosT) / 2); // cos(theta / 2)
                var r = (r1 + r2) / 2;
                var mid = Vec.Add(c, Vec.Scale(Vec.Normalize(Vec.Add(e1, e2)), r / wgt));
                return new[]
                {
                    p1.X, p1.Y, p1.Z, 1,
                    mid.X * wgt, mid.Y * wgt, mid.Z * wgt, wgt,
                    p2.X, p2.Y, p2.Z, 1,
                };
            }
            // Spine interval covering the face.
            var ts = facePts.Select(p => spine.Param(p)).ToList();
            double t0, t1;
            var P = spine.Period;
            if (P.HasValue)
            {
                // Smallest arc containing every parameter.
                var period = P.Value;
                var sorted = ts.Select(t => ((t % period) + period) % period).OrderBy(x => x).ToList();
                var gap = sorted[0] + period - sorted[^1];
                var at = 0;
                for (var i = 1; i < sorted.Count; i++) if (sorted[i] - sorted[i - 1] > gap) { gap = sorted[i] - sorted[i - 1]; at = i; }
                if (gap < period * 0.02) { t0 = 0; t1 = period; }
                else
                {
                    t0 = sorted[at];
                    t1 = at == 0 ? sorted[^1] : sorted[at - 1] + period;
                    var pad = (t1 - t0) * 0.03;
                    t0 -= pad; t1 += pad;
                }
            }
            else
            {
                t0 = ts.Min();
                t1 = ts.Max();
                var pad = (t1 - t0) * 0.03;
                t0 -= pad; t1 += pad;
                if (spine.Range.HasValue) { t0 = Math.Max(t0, spine.Range.Value.Lo); t1 = Math.Min(t1, spine.Range.Value.Hi); }
            }
            if (!(t1 > t0)) throw new GeomError("blend spans no spine interval");
            // Fit rows of the rational arc along the spine until midway sections agree.
            for (var n = 9; n <= 257; n = 2 * n - 1)
            {
                var param = new double[n];
                for (var i = 0; i < n; i++) param[i] = t0 + ((t1 - t0) * i) / (n - 1);
                var rows = param.Select(t => Section(t)).ToList();
                if (rows.Any(r => r == null))
                    throw new GeomError($"blend section fails (supports {string.Join(",", supports.Select(q => q!.Name))})");
                var fit = Interpolate(rows.Select(r => r!).ToArray(), param);
                var err = 0.0;
                for (var i = 0; i + 1 < n; i++)
                {
                    var t = (param[i] + param[i + 1]) / 2;
                    var exactRow = Section(t);
                    if (exactRow == null) throw new GeomError("blend section fails");
                    var got = EvalRows(fit, t);
                    for (var k = 0; k < 3; k++)
                    {
                        var wa = exactRow[k * 4 + 3];
                        var wb = got[k * 4 + 3];
                        err = Math.Max(err, Vec.Dist(
                            new Vec3(exactRow[k * 4] / wa, exactRow[k * 4 + 1] / wa, exactRow[k * 4 + 2] / wa),
                            new Vec3(got[k * 4] / wb, got[k * 4 + 1] / wb, got[k * 4 + 2] / wb)));
                    }
                }
                if (err <= tol || n >= 257)
                {
                    // u along the spine (cubic), v across the arc (rational quadratic).
                    var ns = new NurbsSurf
                    {
                        Du = Math.Min(3, n - 1),
                        Dv = 2,
                        Uk = fit.Knots,
                        Vk = new[] { 0.0, 0, 0, 1, 1, 1 },
                        Nu = n,
                        Nv = 3,
                        Rational = true,
                        Ctrl = fit.Ctrl.Select(row => new[] { row[0..4], row[4..8], row[8..12] }).ToArray(),
                    };
                    return (NurbsSurfOut(ns.Ctrl, ns.Du, ns.Dv, ns.Uk, ns.Vk, true), Geom.NurbsSurfaceOf(ns, "BLEND"));
                }
            }
            throw new GeomError("blend fit did not converge");
        }

        // ---- topology ----

        /// <summary>The half-edges of a loop in order; none when the loop does not close.
        /// In a damaged file the chain can run into a cycle that misses its start.</summary>
        private List<XtNode> LoopHalfedges(XtNode lp)
        {
            var output = new List<XtNode>();
            var seen = new HashSet<XtNode>();
            var first = g.Ref(lp, "halfedge");
            for (var h = first; h != null; h = g.Ref(h, "forward"))
            {
                if (seen.Contains(h) || output.Count >= 100000) return new List<XtNode>();
                seen.Add(h);
                output.Add(h);
                if (ReferenceEquals(g.Ref(h, "forward"), first)) return output;
            }
            return new List<XtNode>();
        }

        private List<XtNode> FaceLoops(XtNode f)
        {
            var output = new List<XtNode>();
            var seen = new HashSet<XtNode>();
            for (var lp = g.Ref(f, "loop"); lp != null && !seen.Contains(lp) && output.Count < 100000; lp = g.Ref(lp, "next"))
            {
                seen.Add(lp);
                output.Add(lp);
            }
            return output;
        }

        /// <summary>Points along an edge from its start to its end vertex.</summary>
        private List<Vec3> EdgeSamples(XtNode e, int n = 12)
        {
            var ends = GetEdgeEnds(e);
            var c = g.Ref(e, "curve") ?? g.Ref(ends.Pos, "curve");
            var cv = c != null ? CurveOf(c) : null;
            if (cv == null)
                return ends.S != null && ends.E != null ? new List<Vec3> { ends.S.Value, ends.E.Value } : new List<Vec3>();
            double t0, t1;
            if (ends.S == null || ends.E == null || ReferenceEquals(ends.StartV, ends.EndV))
            {
                if (cv.Range == null) return new List<Vec3>();
                var range = cv.Range.Value;
                if (XtValues.Sign(c!) > 0) (t0, t1) = (range.Lo, range.Hi);
                else (t0, t1) = (range.Hi, range.Lo);
            }
            else
            {
                t0 = cv.Param(ends.S.Value);
                t1 = cv.Param(ends.E.Value, t0);
                if (cv.Period.HasValue)
                {
                    var period = cv.Period.Value;
                    if (XtValues.Sign(c!) > 0 && t1 <= t0) t1 += period;
                    if (XtValues.Sign(c!) < 0 && t1 >= t0) t1 -= period;
                }
            }
            var pts = new List<Vec3>(n + 1);
            for (var i = 0; i <= n; i++) pts.Add(cv.Eval(t0 + ((t1 - t0) * i) / n));
            return pts;
        }

        /// <summary>Boundary samples of a face, each with its tangent in loop order.</summary>
        private List<(Vec3 P, Vec3 T)> BoundarySamples(XtNode f)
        {
            var output = new List<(Vec3 P, Vec3 T)>();
            foreach (var lp in FaceLoops(f))
            {
                foreach (var h in LoopHalfedges(lp))
                {
                    var e = g.Ref(h, "edge");
                    if (e == null) continue;
                    var pts = EdgeSamples(e);
                    if (h["sense"] as string == "-") pts.Reverse();
                    for (var i = 1; i + 1 < pts.Count; i++) output.Add((pts[i], Vec.Sub(pts[i + 1], pts[i - 1])));
                }
            }
            return output;
        }

        /// <summary>Whether the face is on the natural-normal side of a surface: the face
        /// lies to the left of its loops seen from its outward normal.</summary>
        private bool NaturalSide(Surface surf, List<(Vec3 P, Vec3 T)> samples)
        {
            if (samples.Count == 0) return true;
            (double U, double V)? seed = null;
            var uv = new List<SurfacePoint>();
            foreach (var q in samples)
            {
                var r = surf.Project(q.P, seed);
                seed = (r.U, r.V);
                uv.Add(r);
            }
            var cu = uv.Average(r => r.U);
            var cvv = uv.Average(r => r.V);
            var vote = 0.0;
            for (var i = 0; i < samples.Count; i++)
            {
                var (_, Su, Sv) = surf.D(uv[i].U, uv[i].V);
                var inward = Vec.Add(Vec.Scale(Su, cu - uv[i].U), Vec.Scale(Sv, cvv - uv[i].V));
                var s = Vec.Dot(Vec.Cross(Vec.Cross(Su, Sv), samples[i].T), inward);
                vote += JsSign(s);
            }
            return vote >= 0;
        }

        private int? FaceOut(XtNode f)
        {
            var s = g.Ref(f, "surface");
            if (s == null) return null;
            SurfaceRef? surf = null;
            var same = (f["sense"] as string) == (s["sense"] as string);
            if (s.Name == "BLENDED_EDGE")
            {
                try
                {
                    var samples = BoundarySamples(f);
                    var blend = BlendOut(s, samples.Select(q => q.P).ToList());
                    res.Approximated++;
                    surf = new SurfaceRef(blend.Id, false);
                    // The rebuilt parametrization is our own: orient by the face's loops.
                    same = NaturalSide(blend.Surf, samples);
                }
                catch (Exception err)
                {
                    res.Problems.Add($"face {f.Id}: {err.Message}");
                    return null;
                }
            }
            else
            {
                surf = SurfaceOut(s);
                if (surf?.Flip == true) same = !same;
            }
            if (surf == null)
            {
                res.Problems.Add($"face {f.Id}: unsupported surface {s.Name}");
                return null;
            }
            var bounds = new List<int>();
            foreach (var lp in FaceLoops(f))
            {
                var hs = LoopHalfedges(lp);
                if (hs.Count == 0)
                {
                    res.Problems.Add($"face {f.Id}: a loop of its edges does not close");
                    return null;
                }
                if (hs.Count == 1 && g.Ref(hs[0], "edge") == null)
                {
                    var v = g.Ref(hs[0], "vertex");
                    var p = PointOf(v);
                    if (v != null && p != null) bounds.Add(w.Add($"FACE_BOUND('',{Ref(w.Add($"VERTEX_LOOP('',{Ref(VertexOut(v, p.Value))})"))},.T.)"));
                    continue;
                }
                var oes = new List<int>();
                foreach (var h in hs)
                {
                    var e = g.Ref(h, "edge");
                    var eo = e != null ? EdgeOut(e) : null;
                    if (eo == null)
                    {
                        res.Problems.Add($"face {f.Id}: an edge failed");
                        return null;
                    }
                    oes.Add(w.Add($"ORIENTED_EDGE('',*,*,{Ref(eo.Value)},{Bool(h["sense"] as string != "-")})"));
                }
                bounds.Add(w.Add($"FACE_BOUND('',{Ref(w.Add($"EDGE_LOOP('',{IdList(oes)})"))},.T.)"));
            }
            res.Faces++;
            return w.Add($"ADVANCED_FACE('',{IdList(bounds)},{Ref(surf.Value.Id)},{Bool(same)})");
        }

        private List<XtNode> ShellFaces(XtNode sh)
        {
            var output = new List<XtNode>();
            var seen = new HashSet<int>();
            foreach (var field in new[] { "face", "front_face" })
            {
                for (var f = g.Ref(sh, field); f != null && !seen.Contains(f.Id); f = g.Ref(f, field == "face" ? "next" : "next_front"))
                {
                    seen.Add(f.Id);
                    output.Add(f);
                }
            }
            return output;
        }

        public List<int> Emit(List<XtNode> bodies)
        {
            var items = new List<int>();
            foreach (var body in bodies)
            {
                // A solid's faces are reached from its solid regions' shells; a sheet
                // body has only void regions, whose shells hold its faces.
                var regions = new List<XtNode>();
                for (var rg = g.Ref(body, "region"); rg != null && regions.Count < 10000 && !regions.Contains(rg); rg = g.Ref(rg, "next")) regions.Add(rg);
                var solid = regions.Any(rg => rg["type"] as string == "S");
                var shells = new List<(List<int> Faces, double Size)>();
                var seen = new HashSet<int>();
                foreach (var rg in regions)
                {
                    if (solid && rg["type"] as string != "S") continue;
                    var j = 0;
                    for (var sh = g.Ref(rg, "shell"); sh != null && j < 10000; sh = g.Ref(sh, "next"), j++)
                    {
                        var faces = new List<int>();
                        var lo = new Vec3(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);
                        var hi = new Vec3(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity);
                        foreach (var f in ShellFaces(sh))
                        {
                            if (seen.Contains(f.Id)) continue;
                            seen.Add(f.Id);
                            var id = FaceOut(f);
                            if (id == null) res.Skipped++;
                            else faces.Add(id.Value);
                            foreach (var lp in FaceLoops(f))
                            {
                                foreach (var h in LoopHalfedges(lp))
                                {
                                    var p = PointOf(g.Ref(h, "vertex"));
                                    if (p != null)
                                    {
                                        lo = new Vec3(Math.Min(lo.X, p.Value.X), Math.Min(lo.Y, p.Value.Y), Math.Min(lo.Z, p.Value.Z));
                                        hi = new Vec3(Math.Max(hi.X, p.Value.X), Math.Max(hi.Y, p.Value.Y), Math.Max(hi.Z, p.Value.Z));
                                    }
                                }
                            }
                        }
                        if (faces.Count > 0) shells.Add((faces, double.IsFinite(lo.X) ? Vec.Dist(lo, hi) : 0));
                    }
                }
                if (shells.Count == 0) continue;
                if (solid)
                {
                    // The outer shell encloses the voids, so it is the largest.
                    var sorted = shells.OrderByDescending(s => s.Size).ToList();
                    var closed = sorted.Select(sh => w.Add($"CLOSED_SHELL('',{IdList(sh.Faces)})")).ToList();
                    if (closed.Count == 1) items.Add(w.Add($"MANIFOLD_SOLID_BREP('',{Ref(closed[0])})"));
                    else
                    {
                        var voids = closed.Skip(1).Select(sh => w.Add($"ORIENTED_CLOSED_SHELL('',*,{Ref(sh)},.F.)")).ToList();
                        items.Add(w.Add($"BREP_WITH_VOIDS('',{Ref(closed[0])},{IdList(voids)})"));
                    }
                    res.Solids++;
                }
                else
                {
                    var allFaces = shells.SelectMany(sh => sh.Faces).ToList();
                    items.Add(w.Add($"SHELL_BASED_SURFACE_MODEL('',({Ref(w.Add($"OPEN_SHELL('',{IdList(allFaces)})"))}))"));
                    res.Sheets++;
                }
            }
            return items;
        }
    }

    private static List<int> EmitBodies(StepWriter w, Graph g, List<XtNode> bodies, double tol, StepResult res)
    {
        var em = new Emitter(w, g, tol, res);
        return em.Emit(bodies);
    }
}
