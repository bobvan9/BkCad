// Ported from reference/everything/src/parametric/src/kernel/assembly.ts (AGPL-3.0-only).
// Assemblies in the geometry worker. Every part an assembly uses is built by
// a ModelBuilder of its own (kept while the assembly uses it), and the
// components are placed copies of those bodies. The main thread places the
// meshes itself, so moving a component never needs the worker; the worker
// keeps the current placement of every component (the scene) for what needs
// the exact solids: measuring between components, interference, mass
// properties, drawing projections and STEP, IGES and STL export.

using System.Buffers.Binary;
using System.Text;
using BkCad.Parametric.Formats.Iges;
using BkCad.Parametric.Model;
using OCC.Core.BRepBuilderAPI;
using OCC.Core.BRepGProp;
using OCC.Core.GProp;
using OCC.Core.gp;
using OCC.Core.TopoDS;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.Parametric.Kernel;

public sealed class AsmPartBuild
{
    /// <summary>Identifies the part's content (the key of its embedded copy).</summary>
    public string Key { get; set; } = "";
    public List<Feature> Features { get; set; } = new();
    public Dictionary<string, string> Blobs { get; set; } = new();
    public double Quality { get; set; }
    public Dictionary<string, string>? Invalid { get; set; }
}

public sealed class AsmPartResult
{
    public string Key { get; set; } = "";
    public double Quality { get; set; }
    public MeshData? Mesh { get; set; }
    public List<FaceInfo> Faces { get; set; } = new();
    public List<EdgeInfo> Edges { get; set; } = new();
    public BBox? Bbox { get; set; }
    public List<FeatureStatus> Status { get; set; } = new();
    /// <summary>Axes of conical faces (by face index), which the part's face list does not carry.</summary>
    public Dictionary<int, AxisInfo> Cones { get; set; } = new();
}

/// <summary>A component in the worker's scene: its part and its placement as a 3×4 row-major matrix.</summary>
public sealed class AsmSceneItem
{
    public string Part { get; set; } = "";
    public double[] M { get; set; } = new double[12];
    public string Name { get; set; } = "";
    public string Color { get; set; } = "";
    /// <summary>Hidden components are in the scene for mass properties (hiding only changes what is shown), but not in the graphics area's face and edge lists, measuring, interference, drawings or export.</summary>
    public bool? Hidden { get; set; }
}

public sealed class InterferencePair
{
    /// <summary>Scene indices of the two components.</summary>
    public int A { get; set; }
    public int B { get; set; }
    public double Volume { get; set; }
    public MeshData? Mesh { get; set; }
    /// <summary>The overlap of the two could not be computed: they were not checked (volume 0, no mesh).</summary>
    public bool? Failed { get; set; }
}

public sealed class AsmInterferenceOptions
{
    /// <summary>Pairs in one group are not checked.</summary>
    public List<int>? Groups { get; set; }
    /// <summary>False leaves out the meshes of the shared solids.</summary>
    public bool? Mesh { get; set; }
}

public sealed class AsmMassResult
{
    /// <summary>Some component has no closed solid (its volume is left out).</summary>
    public List<string> Open { get; set; } = new();
    /// <summary>kg</summary>
    public double Mass { get; set; }
    /// <summary>mm³</summary>
    public double Volume { get; set; }
    /// <summary>mm²</summary>
    public double Area { get; set; }
    public Vec3 Center { get; set; }
    /// <summary>About the centre of mass, assembly axes, kg·mm², row-major 3×3.</summary>
    public double[] Inertia { get; set; } = new double[9];
    public PrincipalProps Principal { get; set; } = new();
}

public class AssemblyBuilder
{
    private static readonly double[] IdentityM = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0 };

    /// <summary>The open document is an assembly: drawings, measure and export use the scene.</summary>
    public bool Active { get; set; }
    private readonly Dictionary<string, ModelBuilder> builders = new();
    private List<AsmSceneItem> scene = new();
    private readonly Dictionary<string, Sh> placedCache = new();

    public void Reset()
    {
        builders.Clear();
        placedCache.Clear();
        scene = new();
    }

    public List<AsmPartResult> Build(List<AsmPartBuild> parts)
    {
        Active = true;
        var output = new List<AsmPartResult>();
        foreach (var p in parts)
        {
            if (!builders.TryGetValue(p.Key, out var b)) builders[p.Key] = b = new ModelBuilder();
            var res = b.Build(new BuildRequest
            {
                Features = p.Features,
                UpTo = p.Features.Count,
                Blobs = p.Blobs,
                Quality = p.Quality,
                Invalid = p.Invalid,
            });
            output.Add(new AsmPartResult
            {
                Key = p.Key,
                Quality = p.Quality,
                Mesh = CopyMesh(res.Mesh),
                Faces = res.Faces,
                Edges = res.Edges,
                Bbox = res.Bbox,
                Status = res.Status,
                Cones = ConeAxes(res),
            });
        }
        placedCache.Clear();
        return output;
    }

    /// <summary>Forgets the parts the assembly no longer uses.</summary>
    public void Drop(List<string> keep)
    {
        var k = new HashSet<string>(keep);
        foreach (var key in builders.Keys.ToList()) if (!k.Contains(key)) builders.Remove(key);
    }

    public void SetScene(List<AsmSceneItem> items)
    {
        Active = true;
        scene = items;
        placedCache.Clear();
    }

    private CurrentShapesData ShapesOf(string key)
    {
        if (!builders.TryGetValue(key, out var b)) throw new FeatureError("A part of the assembly is not built yet. Rebuild the assembly and try again.");
        return b.CurrentShapes();
    }

    /// <summary>A component's body where the scene places it (null when its part has no body).</summary>
    private Sh? PlacedBody(int i)
    {
        var it = scene[i];
        var cacheKey = $"{i}|{it.Part}|{string.Join(",", it.M)}";
        if (placedCache.TryGetValue(cacheKey, out var hit)) return hit;
        var body = ShapesOf(it.Part).Body;
        if (body is null) return null;
        var placed = Place(body, it.M);
        placedCache[cacheKey] = placed;
        return placed;
    }

    /// <summary>The placed bodies of the shown components (`hidden`: of the hidden ones too), with their scene indices.</summary>
    private List<(int I, Sh Shape)> Bodies(bool hidden = false)
    {
        var output = new List<(int, Sh)>();
        for (var i = 0; i < scene.Count; i++)
        {
            var it = scene[i];
            if (it.Hidden == true && !hidden) continue;
            var s = PlacedBody(i);
            if (s != null) output.Add((i, s));
        }
        return output;
    }

    /// <summary>
    /// The shown components' solids with their surface bodies (shells), placed:
    /// what drawings and STEP export show, as a part's do. Mass and interference
    /// take the solids only (bodies).
    /// </summary>
    private List<(int I, Sh Shape)> Shapes()
    {
        var output = new List<(int, Sh)>();
        for (var i = 0; i < scene.Count; i++)
        {
            var it = scene[i];
            if (it.Hidden == true) continue;
            var s = ShapesOf(it.Part);
            if (s.Surfaces.Count == 0)
            {
                var b = PlacedBody(i);
                if (b != null) output.Add((i, b));
                continue;
            }
            var all = new List<Sh>();
            if (s.Body != null) all.Add(s.Body);
            all.AddRange(s.Surfaces);
            output.Add((i, Place(all.Count == 1 ? all[0] : Occ.Compound(all), it.M)));
        }
        return output;
    }

    /// <summary>The face or edge with a combined index (components in scene order, as the main thread lists them).</summary>
    private Sh Locate(string kind, int index)
    {
        var k = index;
        foreach (var it in scene)
        {
            if (it.Hidden == true) continue;
            var s = ShapesOf(it.Part);
            // Numbered as the graphics area lists them: the solid's, then its surface bodies'.
            var list = kind == "face" ? s.Faces.Select(f => f.Shape).Concat(s.SurfaceFaces).ToList() : s.Edges.Concat(s.SurfaceEdges).ToList();
            if (k < list.Count) return Place(list[k], it.M);
            k -= list.Count;
        }
        throw new FeatureError(kind == "face" ? "Face not found" : "Edge not found");
    }

    public MeasureResult Measure(MeasureTarget a, MeasureTarget b)
    {
        Sh ShapeOf(MeasureTarget t) => t.Kind == "vertex" ? Occ.MakeVertex(t.P) : Locate(t.Kind, t.Index);
        var s1 = ShapeOf(a);
        var s2 = ShapeOf(b);
        var r = Occ.DistShapeShape(s1, s2);
        return new MeasureResult { Distance = r.Distance, P1 = r.P1, P2 = r.P2 };
    }

    /// <summary>
    /// The combined solid of the visible components where they are placed:
    /// what a drawing of the assembly projects (see Project).
    /// </summary>
    public Sh? Combined()
    {
        var list = Bodies();
        return list.Count > 0 ? Occ.Compound(list.Select(b => b.Shape).ToList()) : null;
    }

    public List<ProjectionResult> Project(List<ProjectionRequest> views) => ProjectBodies(Shapes().Select(b => b.Shape).ToList(), views);

    /// <summary>
    /// Projections of the components placed as `items` say (a drawing of the assembly
    /// collapsed or exploded, whatever the graphics area shows). Hidden components are drawn.
    /// </summary>
    public List<ProjectionResult> ProjectItems(List<AsmSceneItem> items, List<ProjectionRequest> views)
    {
        var list = new List<Sh>();
        foreach (var it in items)
        {
            var s = ShapesOf(it.Part);
            // Surface bodies are drawn too, as in a drawing of the part.
            var all = new List<Sh>();
            if (s.Body != null) all.Add(s.Body);
            all.AddRange(s.Surfaces);
            if (all.Count > 0) list.Add(Place(all.Count == 1 ? all[0] : Occ.Compound(all), it.M));
        }
        return ProjectBodies(list, views);
    }

    /// <summary>Volume properties per unit density of all components together (what the part's Mass Properties reports).</summary>
    public MassProperties? MassProperties()
    {
        var r = Mass(Enumerable.Repeat(1e9, scene.Count).ToArray());
        if (r is null) return null;
        // At 1e9 kg/m³ a cubic millimetre weighs a kilogram: the values are per unit density in mm.
        return new MassProperties { Solid = r.Open.Count == 0, Volume = r.Volume, Area = r.Area, Center = r.Center, Inertia = r.Inertia, Principal = r.Principal };
    }

    /// <summary>Mass properties of the components (hidden ones too), each with its own density (kg/m³) by scene index.</summary>
    public AsmMassResult? Mass(double[] densities)
    {
        var items = new List<(double M, double V, double Area, Vec3 C, double[] I)>();
        var open = new List<string>();
        foreach (var (i, shape) in Bodies(true))
        {
            var props = new GProp_GProps();
            var sprops = new GProp_GProps();
            BRepGProp.VolumeProperties(shape, props, true, false, false);
            BRepGProp.SurfaceProperties(shape, sprops, true, false);
            var v = props.Mass();
            var b = Occ.Bbox(shape);
            var area = sprops.Mass();
            if (!(v > Math.Pow(b != null ? Vec.Dist(b.Value.Min, b.Value.Max) : 1, 3) * 1e-12))
            {
                open.Add(scene[i].Name);
                items.Add((0, 0, area, new Vec3(0, 0, 0), new double[9]));
                continue;
            }
            var c = Occ.Xyz(props.CentreOfMass());
            double Moment(Vec3 d)
            {
                var gp = Occ.Pnt(c);
                var gd = Occ.Gdir(d);
                var ax = new gp_Ax1(gp, gd);
                return props.MomentOfInertia(ax);
            }
            var ixx = Moment(new Vec3(1, 0, 0));
            var iyy = Moment(new Vec3(0, 1, 0));
            var izz = Moment(new Vec3(0, 0, 1));
            var s = Math.Sqrt(0.5);
            var ixy = Moment(new Vec3(s, s, 0)) - (ixx + iyy) / 2;
            var iyz = Moment(new Vec3(0, s, s)) - (iyy + izz) / 2;
            var ixz = Moment(new Vec3(s, 0, s)) - (ixx + izz) / 2;
            var rho = (i < densities.Length ? densities[i] : 1000) * 1e-9; // kg/mm³
            items.Add((v * rho, v, area, c, new[] { ixx, ixy, ixz, ixy, iyy, iyz, ixz, iyz, izz }.Select(x => x * rho).ToArray()));
        }
        if (items.Count == 0) return null;
        var mass = items.Sum(x => x.M);
        var volume = items.Sum(x => x.V);
        var totalArea = items.Sum(x => x.Area);
        var center = mass > 0 ? Vec.Scale(items.Aggregate(new Vec3(0, 0, 0), (acc, x) => Vec.Add(acc, Vec.Scale(x.C, x.M))), 1 / mass) : new Vec3(0, 0, 0);
        // Each component's inertia moved to the common centre (parallel axis theorem).
        var I = new double[9];
        foreach (var x in items)
        {
            var d = Vec.Sub(x.C, center);
            var d2 = d.X * d.X + d.Y * d.Y + d.Z * d.Z;
            double[] dv = { d.X, d.Y, d.Z };
            for (var r = 0; r < 3; r++) for (var c = 0; c < 3; c++) I[r * 3 + c] += x.I[r * 3 + c] + x.M * ((r == c ? d2 : 0) - dv[r] * dv[c]);
        }
        return new AsmMassResult { Open = open, Mass = mass, Volume = volume, Area = totalArea, Center = center, Inertia = I, Principal = ModelBuilder.EigenSym3(I) };
    }

    /// <summary>The solid two placed bodies share (a method so tests can make it fail).</summary>
    protected virtual Sh SharedSolid(Sh a, Sh b) => Occ.Common(a, b);

    /// <summary>
    /// Pairs of components whose solids overlap, with the volume they share, and
    /// pairs whose overlap could not be computed (`Failed`: never reported as clear).
    /// </summary>
    public List<InterferencePair> Interference(AsmInterferenceOptions? opts = null)
    {
        var list = Bodies().Select(b => (b.I, b.Shape, Box: Occ.Bbox(b.Shape))).ToList();
        var all = Combined();
        var ab = all != null ? Occ.Bbox(all) : null;
        var diag = ab != null ? Vec.Dist(ab.Value.Min, ab.Value.Max) : 1;
        var minVolume = Math.Max(1e-6, 1e-12 * diag * diag * diag);
        var output = new List<InterferencePair>();
        int? Group(int index)
        {
            var g = opts?.Groups;
            if (g == null) return null;
            return index >= 0 && index < g.Count ? g[index] : null;
        }
        for (var x = 0; x < list.Count; x++)
        {
            for (var y = x + 1; y < list.Count; y++)
            {
                var A = list[x];
                var B = list[y];
                if (opts?.Groups != null && Group(A.I) == Group(B.I)) continue;
                if (A.Box == null || B.Box == null || !BoxesOverlap(A.Box.Value, B.Box.Value)) continue;
                Sh shared;
                double v;
                try
                {
                    shared = SharedSolid(A.Shape, B.Shape);
                    v = Occ.IsEmpty(shared) ? 0 : Occ.VolumeOf(shared);
                }
                catch
                {
                    output.Add(new InterferencePair { A = A.I, B = B.I, Volume = 0, Mesh = null, Failed = true });
                    continue;
                }
                if (!double.IsFinite(v))
                {
                    output.Add(new InterferencePair { A = A.I, B = B.I, Volume = 0, Mesh = null, Failed = true });
                    continue;
                }
                if (!(v > minVolume)) continue;
                output.Add(new InterferencePair { A = A.I, B = B.I, Volume = v, Mesh = opts?.Mesh == false ? null : MeshOf(shared, diag) });
            }
        }
        return output;
    }

    /// <summary>A STEP file with every component as a named solid of its own.</summary>
    public byte[] ExportStep()
    {
        // Surface bodies go in as shells beside each component's solid, as a part's export writes them.
        var list = Shapes();
        if (list.Count == 0) throw new FeatureError("There is no geometry to export");
        return Occ.WriteStepAssembly(list.Select(x => (x.Shape, scene[x.I].Name, (string?)scene[x.I].Color)).ToList());
    }

    /// <summary>An IGES file with every component as a named, coloured group of its own.</summary>
    public byte[] ExportIges(string? name = null)
    {
        var list = Shapes();
        if (list.Count == 0) throw new FeatureError("There is no geometry to export");
        var items = list.Select(x => new IgesExportItem { Shape = x.Shape, Name = scene[x.I].Name, Color = scene[x.I].Color }).ToList();
        return Iges.Export(items, name ?? "Assembly", new IgesExportOptions { Groups = true });
    }

    /// <summary>Binary STL of all components where they are placed.</summary>
    public byte[] ExportStl(double quality)
    {
        var list = Bodies();
        if (list.Count == 0) throw new FeatureError("There is no geometry to export");
        var all = Combined()!;
        var b = Occ.Bbox(all);
        var diag = b != null ? Vec.Dist(b.Value.Min, b.Value.Max) : 1;
        var q = (int)Math.Max(1, Math.Min(2, quality));
        double[] tolK = { 0.002, 0.0006, 0.0002 };
        double[] angK = { 0.5, 0.25, 0.12 };
        var meshes = list.Select(x => Occ.MeshShape(x.Shape, Math.Max(diag * tolK[q] * 0.5, 1e-4), angK[q] * 0.5)).ToList();
        var tris = meshes.Sum(m => m.Indices.Length / 3);
        var buf = new byte[84 + tris * 50];
        var header = Encoding.ASCII.GetBytes("Parametric binary STL (assembly)");
        Array.Copy(header, 0, buf, 0, header.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(80), (uint)tris);
        var o = 84;
        foreach (var m in meshes)
        {
            var P = m.Positions;
            for (var t = 0; t < m.Indices.Length / 3; t++)
            {
                var i0 = (int)m.Indices[t * 3] * 3;
                var i1 = (int)m.Indices[t * 3 + 1] * 3;
                var i2 = (int)m.Indices[t * 3 + 2] * 3;
                var ux = (double)P[i1] - P[i0];
                var uy = (double)P[i1 + 1] - P[i0 + 1];
                var uz = (double)P[i1 + 2] - P[i0 + 2];
                var vx = (double)P[i2] - P[i0];
                var vy = (double)P[i2 + 1] - P[i0 + 1];
                var vz = (double)P[i2 + 2] - P[i0 + 2];
                var nx = uy * vz - uz * vy;
                var ny = uz * vx - ux * vz;
                var nz = ux * vy - uy * vx;
                var l = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                if (l == 0) l = 1;
                nx /= l; ny /= l; nz /= l;
                BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(o), (float)nx);
                BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(o + 4), (float)ny);
                BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(o + 8), (float)nz);
                o += 12;
                foreach (var idx in new[] { i0, i1, i2 })
                {
                    BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(o), P[idx]);
                    BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(o + 4), P[idx + 1]);
                    BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(o + 8), P[idx + 2]);
                    o += 12;
                }
                BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(o), 0);
                o += 2;
            }
        }
        return buf;
    }

    /// <summary>The scene item count (tests).</summary>
    public int SceneSize => scene.Count;

    /// <summary>
    /// Hidden-line projections of placed components. A section view cuts each component on its
    /// own (a boolean on all of them at once loses those that touch), and tells which component
    /// each cut outline belongs to, so neighbours are hatched differently.
    /// </summary>
    private static List<ProjectionResult> ProjectBodies(List<Sh> list, List<ProjectionRequest> views)
    {
        var body = list.Count > 0 ? Occ.Compound(list) : null;
        var b = body != null ? Occ.Bbox(body) : null;
        var tol = b != null ? Math.Max(Vec.Dist(b.Value.Min, b.Value.Max) * 1e-3, 1e-4) : 0.01;
        var output = new List<ProjectionResult>();
        foreach (var v in views)
        {
            if (body == null || b == null)
            {
                output.Add(new ProjectionResult { Id = v.Id, Visible = new(), Hidden = new(), Bounds = null });
                continue;
            }
            if (v.Section == null)
            {
                var lines = Occ.ProjectShape(body, v.Dir, v.X, tol, tol / 10, v.Hidden != false, v.Smooth != false);
                output.Add(new ProjectionResult { Id = v.Id, Visible = lines.Visible, Hidden = lines.Hidden, Bounds = lines.Bounds });
                continue;
            }
            var p = v.Section.P;
            var n = v.Section.N;
            var size = 2 * (Vec.Dist(b.Value.Min, b.Value.Max) + Vec.Len(p) + Vec.Len(b.Value.Min) + 1);
            var halves = new List<Sh>();
            var cut = new List<double[]>();
            var cutGroups = new List<int>();
            for (var i = 0; i < list.Count; i++)
            {
                var half = Occ.HalfOf(list[i], p, n, size);
                if (Occ.SubShapes(half, TopoKind.face).Count == 0) continue;
                halves.Add(half);
                foreach (var pl in DrawingSection.CutOutlines(half, p, n, v.Dir, v.X, tol)) { cut.Add(pl); cutGroups.Add(i); }
            }
            if (halves.Count == 0)
            {
                output.Add(new ProjectionResult { Id = v.Id, Visible = new(), Hidden = new(), Bounds = null, Cut = new() });
                continue;
            }
            var res = Occ.ProjectShape(Occ.Compound(halves), v.Dir, v.X, tol, tol / 10, v.Hidden != false, v.Smooth != false);
            output.Add(new ProjectionResult { Id = v.Id, Visible = res.Visible, Hidden = res.Hidden, Bounds = res.Bounds, Cut = cut, CutGroups = cutGroups });
        }
        return output;
    }

    /// <summary>A shape moved by a rigid 3×4 row-major matrix (the geometry is shared, only its location changes).</summary>
    public static Sh Place(Sh shape, double[] m)
    {
        var identity = true;
        for (var i = 0; i < IdentityM.Length; i++) if (Math.Abs(m[i] - IdentityM[i]) >= 1e-15) { identity = false; break; }
        if (identity) return shape;
        var tr = new gp_Trsf();
        tr.SetValues(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11]);
        var t = new BRepBuilderAPI_Transform(shape, tr, false);
        return t.Shape();
    }

    /// <summary>
    /// The axes of a part's conical faces (by face index), from a circular edge of
    /// each (this OpenCascade build cannot give a cone's own axis: its gp_Cone is
    /// not bound).
    /// </summary>
    private static Dictionary<int, AxisInfo> ConeAxes(BuildResult res)
    {
        var cones = new Dictionary<int, AxisInfo>();
        for (var i = 0; i < res.Faces.Count; i++)
        {
            var f = res.Faces[i];
            if (f.Type != "cone") continue;
            var e = res.Edges.FirstOrDefault(x => x.Type == "circle" && x.Center != null && x.Axis != null && x.Faces.Contains(i));
            if (e != null) cones[i] = new AxisInfo { P = e.Center!.Value, D = e.Axis!.Value };
        }
        return cones;
    }

    private static bool BoxesOverlap((Vec3 Min, Vec3 Max) a, (Vec3 Min, Vec3 Max) b)
    {
        for (var k = 0; k < 3; k++)
        {
            double amin = k == 0 ? a.Min.X : k == 1 ? a.Min.Y : a.Min.Z;
            double amax = k == 0 ? a.Max.X : k == 1 ? a.Max.Y : a.Max.Z;
            double bmin = k == 0 ? b.Min.X : k == 1 ? b.Min.Y : b.Min.Z;
            double bmax = k == 0 ? b.Max.X : k == 1 ? b.Max.Y : b.Max.Z;
            if (amax < bmin - 1e-7 || bmax < amin - 1e-7) return false;
        }
        return true;
    }

    private static MeshData? MeshOf(Sh shape, double diag)
    {
        try
        {
            var m = Occ.MeshShape(shape, Math.Max(diag * 0.001, 1e-4), 0.3);
            if (m.Indices.Length == 0) return null;
            return new MeshData
            {
                Positions = m.Positions,
                Normals = m.Normals,
                Indices = m.Indices,
                VertexFace = new float[m.Positions.Length / 3],
                EdgePositions = Array.Empty<float>(),
                EdgeIds = Array.Empty<float>(),
                Vertices = Array.Empty<float>(),
            };
        }
        catch
        {
            return null;
        }
    }

    private static MeshData? CopyMesh(MeshData? m) => m == null ? null : new MeshData
    {
        Positions = (float[])m.Positions.Clone(),
        Normals = (float[])m.Normals.Clone(),
        Indices = (uint[])m.Indices.Clone(),
        VertexFace = (float[])m.VertexFace.Clone(),
        EdgePositions = (float[])m.EdgePositions.Clone(),
        EdgeIds = (float[])m.EdgeIds.Clone(),
        Vertices = (float[])m.Vertices.Clone(),
    };
}
