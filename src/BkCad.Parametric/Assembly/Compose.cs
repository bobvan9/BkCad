// Ported from reference/everything/src/parametric/src/assembly/compose.ts (AGPL-3.0-only).
// Combines the meshes of an assembly's components into one model for the
// renderer: every component's part mesh is placed by its transform and its
// faces and edges are numbered after those of the components before it, so
// picking, selection states, display styles and section views work on an
// assembly as they do on a part. A combined face or edge remembers its
// component and its index in the part.

using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Assembly;

/// <summary>What the worker built for a part.</summary>
public sealed class PartGeometry
{
    public MeshData? Mesh { get; set; }
    public List<FaceInfo> Faces { get; set; } = new();
    public List<EdgeInfo> Edges { get; set; } = new();
    public BBox? Bbox { get; set; }
    public Dictionary<int, ConeAxis> Cones { get; set; } = new();
}

public sealed class ConeAxis
{
    public Vec3 P { get; set; }
    public Vec3 D { get; set; }
}

public sealed class ComposedModel
{
    public MeshData? Mesh { get; set; }
    public List<FaceInfo> Faces { get; set; } = new();
    public List<EdgeInfo> Edges { get; set; } = new();
    public BBox? Bbox { get; set; }
    /// <summary>RGBA of every combined face (the component's part colour).</summary>
    public byte[] FaceColors { get; set; } = Array.Empty<byte>();
    /// <summary>For each combined face and edge: the component (index into <see cref="Comps"/>) and the index in its part.</summary>
    public int[] FaceComp { get; set; } = Array.Empty<int>();
    public int[] FaceLocal { get; set; } = Array.Empty<int>();
    public int[] EdgeComp { get; set; } = Array.Empty<int>();
    public int[] EdgeLocal { get; set; } = Array.Empty<int>();
    /// <summary>The components in the model, in order (what FaceComp indexes).</summary>
    public List<string> Comps { get; set; } = new();
}

public sealed class ComposeItem
{
    public AsmComponent Comp { get; set; } = new();
    public Placement Placement { get; set; } = PlacementUtil.Identity;
    public PartGeometry Geom { get; set; } = new();
    /// <summary>RGB, 0..1 each.</summary>
    public double[] Color { get; set; } = new double[] { 1, 1, 1 };
}

public static class Compose
{
    /// <summary>Separates a component id from a face or edge name in the combined lists.</summary>
    public const char NAME_SEP = '#';

    public static string CombinedName(string comp, string name) => comp + NAME_SEP + name;

    public static (string Comp, string Name)? SplitName(string name)
    {
        var i = name.IndexOf(NAME_SEP);
        return i > 0 ? (name.Substring(0, i), name.Substring(i + 1)) : null;
    }

    /// <summary>A placement as a 3x4 row-major matrix (rotation | translation).</summary>
    public static double[] PlacementMatrix(Placement pl)
    {
        var x = Vec.QRotate(pl.Q, new Vec3(1, 0, 0));
        var y = Vec.QRotate(pl.Q, new Vec3(0, 1, 0));
        var z = Vec.QRotate(pl.Q, new Vec3(0, 0, 1));
        return new[]
        {
            x.X, y.X, z.X, pl.P.X,
            x.Y, y.Y, z.Y, pl.P.Y,
            x.Z, y.Z, z.Z, pl.P.Z,
        };
    }

    public static ComposedModel ComposeModel(IReadOnlyList<ComposeItem> items)
    {
        int nv = 0, ni = 0, ne = 0, nvert = 0;
        foreach (var it in items)
        {
            var m = it.Geom.Mesh;
            if (m is null) continue;
            nv += m.Positions.Length; ni += m.Indices.Length; ne += m.EdgePositions.Length; nvert += m.Vertices.Length;
        }
        var faces = new List<FaceInfo>();
        var edges = new List<EdgeInfo>();
        var faceComp = new List<int>(); var faceLocal = new List<int>(); var edgeComp = new List<int>(); var edgeLocal = new List<int>();
        var colors = new List<byte>();
        if (nv == 0)
        {
            return new ComposedModel
            {
                Mesh = null, Faces = faces, Edges = edges, Bbox = null,
                FaceColors = Array.Empty<byte>(), FaceComp = Array.Empty<int>(), FaceLocal = Array.Empty<int>(),
                EdgeComp = Array.Empty<int>(), EdgeLocal = Array.Empty<int>(),
                Comps = items.Select(i => i.Comp.Id).ToList(),
            };
        }
        var positions = new float[nv]; var normals = new float[nv]; var vertexFace = new float[nv / 3];
        var indices = new uint[ni]; var edgePositions = new float[ne]; var edgeIds = new float[ne / 3]; var vertices = new float[nvert];
        int ov = 0, oi = 0, oe = 0, overt = 0;
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
        for (var ci = 0; ci < items.Count; ci++)
        {
            var it = items[ci];
            var geom = it.Geom;
            var pl = it.Placement;
            var faceBase = faces.Count;
            var edgeBase = edges.Count;
            var m = geom.Mesh;
            var R = Rotation(pl);
            var t = pl.P;
            if (m is not null)
            {
                var vBase = ov / 3;
                for (var k = 0; k < m.Positions.Length; k += 3)
                {
                    var x = (double)m.Positions[k]; var y = (double)m.Positions[k + 1]; var z = (double)m.Positions[k + 2];
                    var px = R[0] * x + R[1] * y + R[2] * z + t.X; var py = R[3] * x + R[4] * y + R[5] * z + t.Y; var pz = R[6] * x + R[7] * y + R[8] * z + t.Z;
                    positions[ov + k] = (float)px; positions[ov + k + 1] = (float)py; positions[ov + k + 2] = (float)pz;
                    if (px < minX) minX = px; if (py < minY) minY = py; if (pz < minZ) minZ = pz;
                    if (px > maxX) maxX = px; if (py > maxY) maxY = py; if (pz > maxZ) maxZ = pz;
                    var nx = (double)m.Normals[k]; var ny = (double)m.Normals[k + 1]; var nz = (double)m.Normals[k + 2];
                    normals[ov + k] = (float)(R[0] * nx + R[1] * ny + R[2] * nz);
                    normals[ov + k + 1] = (float)(R[3] * nx + R[4] * ny + R[5] * nz);
                    normals[ov + k + 2] = (float)(R[6] * nx + R[7] * ny + R[8] * nz);
                }
                for (var k = 0; k < m.VertexFace.Length; k++) vertexFace[ov / 3 + k] = m.VertexFace[k] + faceBase;
                for (var k = 0; k < m.Indices.Length; k++) indices[oi + k] = m.Indices[k] + (uint)vBase;
                for (var k = 0; k < m.EdgePositions.Length; k += 3)
                {
                    var x = (double)m.EdgePositions[k]; var y = (double)m.EdgePositions[k + 1]; var z = (double)m.EdgePositions[k + 2];
                    edgePositions[oe + k] = (float)(R[0] * x + R[1] * y + R[2] * z + t.X);
                    edgePositions[oe + k + 1] = (float)(R[3] * x + R[4] * y + R[5] * z + t.Y);
                    edgePositions[oe + k + 2] = (float)(R[6] * x + R[7] * y + R[8] * z + t.Z);
                }
                for (var k = 0; k < m.EdgeIds.Length; k++) edgeIds[oe / 3 + k] = m.EdgeIds[k] + edgeBase;
                for (var k = 0; k < m.Vertices.Length; k += 3)
                {
                    var x = (double)m.Vertices[k]; var y = (double)m.Vertices[k + 1]; var z = (double)m.Vertices[k + 2];
                    vertices[overt + k] = (float)(R[0] * x + R[1] * y + R[2] * z + t.X);
                    vertices[overt + k + 1] = (float)(R[3] * x + R[4] * y + R[5] * z + t.Y);
                    vertices[overt + k + 2] = (float)(R[6] * x + R[7] * y + R[8] * z + t.Z);
                }
                ov += m.Positions.Length; oi += m.Indices.Length; oe += m.EdgePositions.Length; overt += m.Vertices.Length;
            }
            Vec3 P(Vec3 p) => AssemblySolver.ApplyPlacement(pl, p);
            Vec3 D(Vec3 d) => Vec.QRotate(pl.Q, d);
            var id = it.Comp.Id;
            for (var i = 0; i < geom.Faces.Count; i++)
            {
                var f = geom.Faces[i];
                var outF = new FaceInfo
                {
                    Name = CombinedName(id, f.Name), Type = f.Type, Center = P(f.Center), Area = f.Area, Feature = id,
                    Normal = f.Normal is not null ? D(f.Normal.Value) : null,
                    Frame = f.Frame is not null ? PlaceFrame(f.Frame.Value, pl) : null,
                    Axis = f.Axis is not null ? new AxisInfo { P = P(f.Axis.P), D = D(f.Axis.D) } : null,
                    Radius = f.Radius, Body = f.Body,
                };
                faces.Add(outF);
                faceComp.Add(ci); faceLocal.Add(i);
                foreach (var c in it.Color) colors.Add((byte)Math.Floor(c * 255 + 0.5));
                colors.Add(255);
            }
            for (var i = 0; i < geom.Edges.Count; i++)
            {
                var e = geom.Edges[i];
                var outE = new EdgeInfo
                {
                    Name = CombinedName(id, e.Name), Type = e.Type,
                    A = P(e.A), B = P(e.B), Mid = P(e.Mid), Length = e.Length,
                    Faces = e.Faces.Select(x => x + faceBase).ToList(),
                    Dir = e.Dir is not null ? D(e.Dir.Value) : null,
                    Center = e.Center is not null ? P(e.Center.Value) : null,
                    Axis = e.Axis is not null ? D(e.Axis.Value) : null,
                    Radius = e.Radius, Body = e.Body,
                };
                edges.Add(outE);
                edgeComp.Add(ci); edgeLocal.Add(i);
            }
        }
        var bbox = minX <= maxX ? new BBox { Min = new Vec3(minX, minY, minZ), Max = new Vec3(maxX, maxY, maxZ) } : null;
        return new ComposedModel
        {
            Mesh = new MeshData { Positions = positions, Normals = normals, Indices = indices, VertexFace = vertexFace, EdgePositions = edgePositions, EdgeIds = edgeIds, Vertices = vertices },
            Faces = faces, Edges = edges, Bbox = bbox,
            FaceColors = colors.ToArray(), FaceComp = faceComp.ToArray(), FaceLocal = faceLocal.ToArray(), EdgeComp = edgeComp.ToArray(), EdgeLocal = edgeLocal.ToArray(),
            Comps = items.Select(i => i.Comp.Id).ToList(),
        };
    }

    private static double[] Rotation(Placement pl)
    {
        var x = Vec.QRotate(pl.Q, new Vec3(1, 0, 0));
        var y = Vec.QRotate(pl.Q, new Vec3(0, 1, 0));
        var z = Vec.QRotate(pl.Q, new Vec3(0, 0, 1));
        return new[] { x.X, y.X, z.X, x.Y, y.Y, z.Y, x.Z, y.Z, z.Z };
    }

    private static Frame PlaceFrame(Frame f, Placement pl) =>
        new(AssemblySolver.ApplyPlacement(pl, f.O), Vec.QRotate(pl.Q, f.X), Vec.QRotate(pl.Q, f.Y), Vec.QRotate(pl.Q, f.N));

    // ---------- mate geometry from a part's faces and edges ----------

    /// <summary>The face a reference names in a part's face list (by name, then by signature among same-named pieces).</summary>
    public static int FindFace(IReadOnlyList<FaceInfo> faces, FaceRef @ref)
    {
        var same = new List<int>();
        for (var i = 0; i < faces.Count; i++) if (faces[i].Name == @ref.Name) same.Add(i);
        if (same.Count <= 1) return same.Count > 0 ? same[0] : -1;
        var best = same[0]; var bestD = double.PositiveInfinity;
        foreach (var i in same)
        {
            var c = faces[i].Center;
            var d = Vec.Len(Vec.Sub(c, @ref.Sig.C));
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    public static int FindEdge(IReadOnlyList<EdgeInfo> edges, EdgeRef @ref)
    {
        var same = new List<int>();
        for (var i = 0; i < edges.Count; i++) if (edges[i].Name == @ref.Name) same.Add(i);
        if (same.Count <= 1) return same.Count > 0 ? same[0] : -1;
        var best = same[0]; var bestD = double.PositiveInfinity;
        foreach (var i in same)
        {
            var m = edges[i].Mid;
            var d = Vec.Len(Vec.Sub(m, @ref.Sig.M));
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    /// <summary>Mate geometry of a part face (in the part's coordinates), or null for faces mates cannot use.</summary>
    public static Geo? FaceGeo(PartGeometry geom, int index)
    {
        if (index < 0 || index >= geom.Faces.Count) return null;
        var f = geom.Faces[index];
        if (f.Type == "plane" && f.Normal is not null) return new PlaneGeo { O = f.Center, N = f.Normal.Value };
        if (f.Type == "cylinder" && f.Axis is not null) return new AxisGeo { P = f.Axis.P, D = f.Axis.D, R = f.Radius ?? 0, Surface = "cylinder" };
        if (f.Type == "sphere" && f.Axis is not null) return new SphereGeo { C = f.Axis.P, R = f.Radius ?? 0 };
        if (f.Type == "cone" && geom.Cones.TryGetValue(index, out var cone)) return new AxisGeo { P = cone.P, D = cone.D, R = 0, Surface = "cone" };
        return null;
    }

    public static Geo? EdgeGeo(PartGeometry geom, int index)
    {
        if (index < 0 || index >= geom.Edges.Count) return null;
        var e = geom.Edges[index];
        if (e.Type == "line" && e.Dir is not null) return new LineGeo { P = e.A, D = e.Dir.Value };
        if (e.Type == "circle" && e.Center is not null && e.Axis is not null) return new AxisGeo { P = e.Center.Value, D = e.Axis.Value, R = e.Radius ?? 0, Surface = "circle" };
        return null;
    }

    /// <summary>A cam's profile from the faces of its part, or why it cannot be one.</summary>
    public static object CamProfileOf(PartGeometry g, IReadOnlyList<FaceRef> refs, string name)
    {
        var arcs = new List<ProfileArc>();
        var points = new List<Vec3>();
        Vec3? d = null;
        var normals = new List<Vec3>();
        foreach (var @ref in refs)
        {
            var i = FindFace(g.Faces, @ref);
            if (i < 0) return $"A face of the cam's profile on {name} no longer exists";
            var f = g.Faces[i];
            var edges = g.Edges.Where(e => e.Faces.Contains(i)).ToList();
            if (f.Type == "cylinder" && f.Axis is not null && f.Radius is not null && f.Radius != 0)
            {
                var ax = Vec.Normalize(f.Axis.D);
                if (d is not null && Math.Abs(Vec.Dot(d.Value, ax)) < 0.9999) return "The faces of the cam's profile must all run along one direction (the cam's sides)";
                d ??= ax;
                // Its extent from a circular edge: a whole circle closes on itself.
                var e = edges.FirstOrDefault(x => x.Type == "circle" && x.Radius is not null && x.Radius != 0 && Math.Abs(x.Radius.Value - f.Radius.Value) < 1e-6 * Math.Max(1, f.Radius.Value));
                var whole = e is null || Math.Abs(e.Length - 2 * Math.PI * f.Radius.Value) < 1e-6 * f.Radius.Value;
                arcs.Add(new ProfileArc { C = f.Axis.P, R = f.Radius.Value, Ends = whole ? null : new[] { e!.A, e.B, e.Mid } });
                continue;
            }
            if (f.Type == "plane" && f.Normal is not null) normals.Add(Vec.Normalize(f.Normal.Value));
            foreach (var e in edges) { points.Add(e.A); points.Add(e.B); points.Add(e.Mid); }
            // Curved faces of other kinds: their mesh vertices (as close as the mesh is to the face).
            var m = g.Mesh;
            if (m is not null && f.Type != "plane")
                for (var k = 0; k < m.VertexFace.Length; k++)
                    if (m.VertexFace[k] == i) points.Add(new Vec3(m.Positions[k * 3], m.Positions[k * 3 + 1], m.Positions[k * 3 + 2]));
        }
        if (d is null)
        {
            for (var i = 0; i < normals.Count && d is null; i++)
                for (var j = i + 1; j < normals.Count && d is null; j++)
                {
                    var x = Vec.Cross(normals[i], normals[j]);
                    if (Vec.Len(x) > 1e-3) d = Vec.Normalize(x);
                }
        }
        if (d is null) return "Select the faces around the cam (its sides): their direction cannot be told from these";
        if (normals.Any(n => Math.Abs(Vec.Dot(n, d.Value)) > 1e-6)) return "The faces of the cam's profile must all run along one direction (the cam's sides, not its ends)";
        // The profile goes all the way round: the sides meet along straight edges in the direction
        // of the axis, and a face beside a selected one there must be selected too (else the
        // follower would ride across the gap as if the cam were flat there).
        var picked = new HashSet<int>(refs.Select(r => FindFace(g.Faces, r)));
        foreach (var e in g.Edges)
        {
            if (e.Type != "line" || e.Dir is null || Math.Abs(Vec.Dot(Vec.Normalize(e.Dir.Value), d.Value)) < 0.9999 || !e.Faces.Any(i => picked.Contains(i))) continue;
            if (e.Faces.Any(i => !picked.Contains(i))) return "Select all the faces around the cam (its sides): the profile must go all the way round";
        }
        return AssemblySolver.CamProfile(d.Value, arcs, points);
    }
}
