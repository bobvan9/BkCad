// Ported from reference/everything/src/parametric/src/fea/results.ts (AGPL-3.0-only).
// What the interface gets from the analysis: the mesh's boundary (the
// surface the results are drawn on, with its own node numbering), the
// fields at those nodes, and a summary over the whole mesh. Also the
// helpers that turn fields into colours and values at a point.

namespace BkCad.Parametric.Fea;

public sealed class FeaMeshInfo
{
    public MeshStats Stats { get; set; } = new();
    /// <summary>xyz of the boundary nodes (corner and midside).</summary>
    public float[] Nodes { get; set; } = Array.Empty<float>();
    /// <summary>6 boundary nodes per triangle: corners, then midside nodes of edges 01, 12, 20.</summary>
    public int[] Tris { get; set; } = Array.Empty<int>();
    /// <summary>B-rep face of each triangle.</summary>
    public int[] TriFace { get; set; } = Array.Empty<int>();
    /// <summary>Element edges on the boundary as segments (each edge through its midside node), for showing the mesh.</summary>
    public float[] Lines { get; set; } = Array.Empty<float>();
}

public enum FieldName
{
    vonMises, p1, p2, p3, disp, ux, uy, uz, strain, fos,
}

public sealed class Extreme
{
    public double Value { get; set; }
    public Vec3 At { get; set; }
}

public sealed class FeaSummary
{
    public Extreme MaxVonMises { get; set; } = new();
    public Extreme MaxDisplacement { get; set; } = new();
    public Extreme MaxP1 { get; set; } = new();
    public Extreme MinP3 { get; set; } = new();
    public Extreme MaxStrain { get; set; } = new();
    public Vec3[] Reactions { get; set; } = Array.Empty<Vec3>();
    public Vec3 Applied { get; set; }
    public double[] LoadAreas { get; set; } = Array.Empty<double>();
    public int Dofs { get; set; }
    public int Iterations { get; set; }
    public double Residual { get; set; }
    public string Solver { get; set; } = "";
    public StaticMs Ms { get; set; } = new();
    /// <summary>Mass of the part (kg) when gravity is applied, else 0.</summary>
    public double Mass { get; set; }
    public List<string> Warnings { get; set; } = new();
}

public sealed class FeaSolution
{
    /// <summary>Per boundary node: displacement (3 per node), von Mises, principal stresses 1-3, equivalent strain.</summary>
    public float[][] Fields { get; set; } = Array.Empty<float[]>();
    public FeaSummary Summary { get; set; } = new();
}

public sealed class RayHit
{
    public int Tri { get; init; }
    public double U { get; init; }
    public double V { get; init; }
    public double T { get; init; }
}

public static class Results
{
    /// <summary>The boundary of a mesh with its nodes renumbered; `map` gives each boundary node's mesh node.</summary>
    public static (FeaMeshInfo Info, int[] Map) MeshView(TetMesh mesh)
    {
        var remap = new Dictionary<int, int>();
        var map = new List<int>();
        var tris = new int[mesh.Tris.Length];
        for (var q = 0; q < mesh.Tris.Length; q++)
        {
            var v = mesh.Tris[q];
            if (!remap.TryGetValue(v, out var id))
            {
                id = map.Count;
                remap[v] = id;
                map.Add(v);
            }
            tris[q] = id;
        }
        var nodes = new float[map.Count * 3];
        for (var i = 0; i < map.Count; i++)
        {
            var v = map[i];
            nodes[i * 3] = (float)mesh.Nodes[v * 3];
            nodes[i * 3 + 1] = (float)mesh.Nodes[v * 3 + 1];
            nodes[i * 3 + 2] = (float)mesh.Nodes[v * 3 + 2];
        }
        var seen = new HashSet<int>();
        var lines = new List<float>();
        var nt = tris.Length / 6;
        int[][] edges = { new[] { 0, 1, 3 }, new[] { 1, 2, 4 }, new[] { 2, 0, 5 } };
        for (var f = 0; f < nt; f++)
        {
            foreach (var e in edges)
            {
                int a = e[0], b = e[1], m = e[2];
                var key = tris[f * 6 + m];
                if (!seen.Add(key)) continue;
                int[][] segs = { new[] { a, m }, new[] { m, b } };
                foreach (var seg in segs)
                {
                    var i = tris[f * 6 + seg[0]] * 3;
                    var j = tris[f * 6 + seg[1]] * 3;
                    lines.Add(nodes[i]); lines.Add(nodes[i + 1]); lines.Add(nodes[i + 2]);
                    lines.Add(nodes[j]); lines.Add(nodes[j + 1]); lines.Add(nodes[j + 2]);
                }
            }
        }
        var info = new FeaMeshInfo
        {
            Stats = mesh.Stats,
            Nodes = nodes,
            Tris = tris,
            TriFace = (int[])mesh.TriFace.Clone(),
            Lines = lines.ToArray(),
        };
        return (info, map.ToArray());
    }

    private static Extreme ExtremeOf(TetMesh mesh, double[] values, int sign = 1)
    {
        var best = 0;
        var bv = double.NegativeInfinity;
        for (var v = 0; v < values.Length; v++)
            if (sign * values[v] > bv) { bv = sign * values[v]; best = v; }
        return new Extreme
        {
            Value = best < values.Length ? values[best] : 0,
            At = new Vec3(mesh.Nodes[best * 3], mesh.Nodes[best * 3 + 1], mesh.Nodes[best * 3 + 2]),
        };
    }

    public static FeaSolution SolutionOf(TetMesh mesh, int[] map, StaticResult r, StaticInput input)
    {
        var n = map.Length;
        var U = new float[n * 3];
        float[] Pick(double[] src)
        {
            var output = new float[n];
            for (var i = 0; i < n; i++) output[i] = (float)src[map[i]];
            return output;
        }
        for (var i = 0; i < n; i++)
            for (var k = 0; k < 3; k++)
                U[i * 3 + k] = (float)r.U[map[i] * 3 + k];
        var N = r.VonMises.Length;
        var disp = new double[N];
        for (var v = 0; v < N; v++)
            disp[v] = Math.Sqrt(r.U[v * 3] * r.U[v * 3] + r.U[v * 3 + 1] * r.U[v * 3 + 1] + r.U[v * 3 + 2] * r.U[v * 3 + 2]);
        var gravity = input.Loads.FirstOrDefault(l => l.Kind == "gravity");
        var g = gravity != null
            ? Math.Sqrt(gravity.Accel.X * gravity.Accel.X + gravity.Accel.Y * gravity.Accel.Y + gravity.Accel.Z * gravity.Accel.Z)
            : 0;
        return new FeaSolution
        {
            Fields = new[] { U, Pick(r.VonMises), Pick(r.P1), Pick(r.P2), Pick(r.P3), Pick(r.Strain) },
            Summary = new FeaSummary
            {
                MaxVonMises = ExtremeOf(mesh, r.VonMises),
                MaxDisplacement = ExtremeOf(mesh, disp),
                MaxP1 = ExtremeOf(mesh, r.P1),
                MinP3 = ExtremeOf(mesh, r.P3, -1),
                MaxStrain = ExtremeOf(mesh, r.Strain),
                Reactions = r.Reactions,
                Applied = r.Applied,
                LoadAreas = r.LoadAreas,
                Dofs = r.Dofs,
                Iterations = r.Iterations,
                Residual = r.Residual,
                Solver = r.Solver,
                Ms = r.Ms,
                Mass = g > 0 ? mesh.Stats.Volume * input.Density * 1000 : 0,
                Warnings = r.Warnings,
            },
        };
    }

    /// <summary>Values of a field at the boundary nodes (factor of safety needs the yield strength).</summary>
    public static float[] FieldValues(FeaSolution sol, FieldName field, double yieldStrength)
    {
        var U = sol.Fields[0];
        var vm = sol.Fields[1];
        var p1 = sol.Fields[2];
        var p2 = sol.Fields[3];
        var p3 = sol.Fields[4];
        var strain = sol.Fields[5];
        var n = vm.Length;
        if (field == FieldName.vonMises) return vm;
        if (field == FieldName.p1) return p1;
        if (field == FieldName.p2) return p2;
        if (field == FieldName.p3) return p3;
        if (field == FieldName.strain) return strain;
        var output = new float[n];
        if (field == FieldName.fos)
        {
            for (var i = 0; i < n; i++) output[i] = vm[i] > 0 ? (float)(yieldStrength / vm[i]) : float.PositiveInfinity;
            return output;
        }
        if (field == FieldName.disp)
        {
            for (var i = 0; i < n; i++) output[i] = (float)Math.Sqrt(U[i * 3] * U[i * 3] + U[i * 3 + 1] * U[i * 3 + 1] + U[i * 3 + 2] * U[i * 3 + 2]);
            return output;
        }
        var k = field == FieldName.ux ? 0 : field == FieldName.uy ? 1 : 2;
        for (var i = 0; i < n; i++) output[i] = U[i * 3 + k];
        return output;
    }

    /// <summary>Rainbow colour map (blue low, red high), t in 0..1, as RGB 0..255.</summary>
    public static int[] ColorAt(double t)
    {
        var x = Math.Max(0, Math.Min(1, t));
        // Blue, cyan, green, yellow, red.
        int[][] stops =
        {
            new[] { 20, 60, 220 }, new[] { 0, 190, 230 }, new[] { 40, 200, 80 }, new[] { 250, 220, 30 }, new[] { 225, 40, 30 },
        };
        var s = x * (stops.Length - 1);
        var i = Math.Min(stops.Length - 2, (int)Math.Floor(s));
        var f = s - i;
        var output = new int[3];
        for (var k = 0; k < 3; k++)
            output[k] = (int)Js.Round(stops[i][k] + (stops[i + 1][k] - stops[i][k]) * f);
        return output;
    }

    // Sub-triangles of a six-node triangle (slots), with the map from their barycentric coordinates to the parent's (r, s, t).
    private static readonly int[][] SUB_TRI =
    {
        new[] { 0, 3, 5 }, new[] { 3, 1, 4 }, new[] { 5, 4, 2 }, new[] { 3, 4, 5 },
    };

    private static (double S, double T) SubMap(int k, double a, double b, double c) => k switch
    {
        0 => (b / 2, c / 2),
        1 => (a / 2 + b + c / 2, c / 2),
        2 => (b / 2, a / 2 + b / 2 + c),
        _ => (a / 2 + b / 2, b / 2 + c / 2),
    };

    /// <summary>
    /// Where a ray first meets the (possibly deformed) result surface: the triangle,
    /// its barycentric coordinates on the flat corner triangle, and the point.
    /// </summary>
    public static RayHit? RayHit(float[] positions, int[] tris, Vec3 o, Vec3 d)
    {
        RayHit? best = null;
        var nt = tris.Length / 6;
        for (var f = 0; f < nt; f++)
        {
            // The six-node triangle as four flat ones (corners and midside nodes).
            for (var k = 0; k < SUB_TRI.Length; k++)
            {
                var sub = SUB_TRI[k];
                int a = sub[0], b = sub[1], c = sub[2];
                var ia = tris[f * 6 + a] * 3;
                var ib = tris[f * 6 + b] * 3;
                var ic = tris[f * 6 + c] * 3;
                var e1 = new[] { positions[ib] - positions[ia], positions[ib + 1] - positions[ia + 1], positions[ib + 2] - positions[ia + 2] };
                var e2 = new[] { positions[ic] - positions[ia], positions[ic + 1] - positions[ia + 1], positions[ic + 2] - positions[ia + 2] };
                var p = new[] { d.Y * e2[2] - d.Z * e2[1], d.Z * e2[0] - d.X * e2[2], d.X * e2[1] - d.Y * e2[0] };
                var det = e1[0] * p[0] + e1[1] * p[1] + e1[2] * p[2];
                if (Math.Abs(det) < 1e-12) continue;
                var s = new[] { o.X - positions[ia], o.Y - positions[ia + 1], o.Z - positions[ia + 2] };
                var u = (s[0] * p[0] + s[1] * p[1] + s[2] * p[2]) / det;
                if (u < 0 || u > 1) continue;
                var q = new[] { s[1] * e1[2] - s[2] * e1[1], s[2] * e1[0] - s[0] * e1[2], s[0] * e1[1] - s[1] * e1[0] };
                var v = (d.X * q[0] + d.Y * q[1] + d.Z * q[2]) / det;
                if (v < 0 || u + v > 1) continue;
                var t = (e2[0] * q[0] + e2[1] * q[1] + e2[2] * q[2]) / det;
                if (t <= 0 || (best != null && t >= best.T)) continue;
                // Back to the parent triangle's coordinates.
                var L = SubMap(k, 1 - u - v, u, v);
                best = new RayHit { Tri = f, U = L.S, V = L.T, T = t };
            }
        }
        return best;
    }

    /// <summary>Value of a node field at (s, t) on six-node triangle f (quadratic interpolation).</summary>
    public static double Interpolate(double[] values, int[] tris, int f, double s, double t, int stride = 1, int comp = 0)
    {
        var r = 1 - s - t;
        double[] N = { r * (2 * r - 1), s * (2 * s - 1), t * (2 * t - 1), 4 * r * s, 4 * s * t, 4 * t * r };
        double output = 0;
        for (var a = 0; a < 6; a++) output += N[a] * values[tris[f * 6 + a] * stride + comp];
        return output;
    }

    public static double Interpolate(float[] values, int[] tris, int f, double s, double t, int stride = 1, int comp = 0)
    {
        var r = 1 - s - t;
        double[] N = { r * (2 * r - 1), s * (2 * s - 1), t * (2 * t - 1), 4 * r * s, 4 * s * t, 4 * t * r };
        double output = 0;
        for (var a = 0; a < 6; a++) output += N[a] * values[tris[f * 6 + a] * stride + comp];
        return output;
    }
}
