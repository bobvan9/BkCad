// Assembly builds: each component is named and meshed once; changing which
// components are visible only recombines the cached pieces and their shapes.

using System.Diagnostics;
using BkCad.ThreeD.Model;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.ThreeD.Kernel;

public sealed partial class ModelBuilder
{
    private sealed class LeafBuild
    {
        public BuildState State = null!;
        public MeshCache Cache = null!;
        public BBox? Box;
    }

    private AssemblyModel? assemblyOwner;
    private double assemblyQuality = double.NaN;
    private Quat assemblyRotation = Quat.Identity;
    private Vec3 assemblyOffset = Vec3.Zero;
    private readonly Dictionary<string, LeafBuild> assemblyLeaves = new(StringComparer.Ordinal);

    private void ResetAssemblyCache()
    {
        assemblyOwner = null;
        assemblyLeaves.Clear();
    }

    private void EnsureAssemblyCache(AssemblyModel assembly, double quality, Quat rotation, Vec3 offset)
    {
        static bool Near(double a, double b) => Math.Abs(a - b) < 1e-12;
        var same = ReferenceEquals(assemblyOwner, assembly)
            && assemblyQuality == quality
            && Near(assemblyRotation.X, rotation.X) && Near(assemblyRotation.Y, rotation.Y)
            && Near(assemblyRotation.Z, rotation.Z) && Near(assemblyRotation.W, rotation.W)
            && Near(assemblyOffset.X, offset.X) && Near(assemblyOffset.Y, offset.Y) && Near(assemblyOffset.Z, offset.Z);
        if (same) return;
        assemblyOwner = assembly;
        assemblyQuality = quality;
        assemblyRotation = rotation;
        assemblyOffset = offset;
        assemblyLeaves.Clear();
    }

    /// <summary>Builds the visible components of an assembly as one body.</summary>
    /// <param name="progress">Called on the building thread before each component: its 1-based position, the component count and its name.</param>
    /// <param name="partial">Called on the building thread with the components finished so far, at most about once a second.</param>
    public BuildResult BuildAssembly(AssemblyModel assembly, Func<AssemblyNode, bool> visible, double quality, Quat rotation, Vec3 offset, string featureId,
        Action<int, int, string>? progress = null, Action<BuildResult>? partial = null)
    {
        var t0 = Stopwatch.GetTimestamp();
        EnsureAssemblyCache(assembly, quality, rotation, offset);
        var leaves = new List<AssemblyNode>();
        foreach (var leaf in assembly.Leaves)
            if (visible(leaf) && leaf.WorldShape is { } world && !world.IsNull()) leaves.Add(leaf);
        var faces = new List<NamedFace>();
        var edges = new List<NamedEdge>();
        var bodies = new List<Sh>();
        var positions = new List<float>();
        var normals = new List<float>();
        var indices = new List<uint>();
        var vertexFaces = new List<float>();
        var edgePositions = new List<float>();
        var edgeIds = new List<float>();
        var edgePull = new List<float>();
        var vertices = new List<float>();
        var faceInfos = new List<FaceInfo>();
        var edgeInfos = new List<EdgeInfo>();
        Vec3? min = null, max = null;
        var chordTolerance = 0.0;

        BuildResult Snapshot(List<FeatureStatus> status) => new()
        {
            Mesh = bodies.Count == 0 ? null : new MeshData
            {
                Positions = positions.ToArray(),
                Normals = normals.ToArray(),
                Indices = indices.ToArray(),
                VertexFace = vertexFaces.ToArray(),
                EdgePositions = edgePositions.ToArray(),
                EdgeIds = edgeIds.ToArray(),
                Vertices = vertices.ToArray(),
                ChordTolerance = chordTolerance,
                EdgePull = edgePull.ToArray(),
            },
            Faces = new List<FaceInfo>(faceInfos),
            Edges = new List<EdgeInfo>(edgeInfos),
            Status = status,
            Bbox = min is { } mn && max is { } mx ? new BBox { Min = mn, Max = mx } : null,
            Ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency,
        };

        const double PartialIntervalMs = 800;
        var total = leaves.Count;
        var done = 0;
        var lastPartial = 0L;
        foreach (var leaf in leaves)
        {
            progress?.Invoke(done + 1, total, leaf.Name);
            if (!assemblyLeaves.TryGetValue(leaf.Id, out var built))
            {
                var shape = Occ.Transform(leaf.WorldShape!, rotation, offset);
                var named = NameTool(featureId, shape, (_, k, _) => $"{leaf.Id}:f{k}");
                if (leaf.FaceColors is { } colors)
                {
                    for (var k = 0; k < named.Count && k * 4 + 3 < colors.Length; k++)
                    {
                        if (colors[k * 4 + 3] == 0) continue;
                        named[k].Color = new[] { colors[k * 4], colors[k * 4 + 1], colors[k * 4 + 2], (byte)255 };
                    }
                }
                var st = new BuildState { Body = shape, Faces = named };
                EdgesOf(st);
                var cache = MeshState(st, quality);
                var box = Occ.Bbox(shape);
                built = new LeafBuild
                {
                    State = st,
                    Cache = cache,
                    Box = box is { } vb ? new BBox { Min = vb.Min, Max = vb.Max } : null,
                };
                assemblyLeaves[leaf.Id] = built;
            }
            var faceOffset = faces.Count;
            var edgeOffset = edges.Count;
            var vertexOffset = positions.Count / 3;
            bodies.Add(built.State.Body!);
            faces.AddRange(built.State.Faces);
            foreach (var e in built.State.Edges!)
                edges.Add(new NamedEdge { Shape = e.Shape, Name = e.Name, Desc = e.Desc, Faces = e.Faces.Select(f => f + faceOffset).ToList() });
            var mesh = built.Cache.Mesh;
            if (mesh != null)
            {
                positions.AddRange(mesh.Positions);
                normals.AddRange(mesh.Normals);
                foreach (var idx in mesh.Indices) indices.Add(idx + (uint)vertexOffset);
                foreach (var vf in mesh.VertexFace) vertexFaces.Add(vf + faceOffset);
                edgePositions.AddRange(mesh.EdgePositions);
                foreach (var id in mesh.EdgeIds) edgeIds.Add(id + edgeOffset);
                if (mesh.EdgePull.Length == built.Cache.Edges.Count) edgePull.AddRange(mesh.EdgePull);
                else for (var k = 0; k < built.Cache.Edges.Count; k++) edgePull.Add((float)mesh.ChordTolerance);
                vertices.AddRange(mesh.Vertices);
                chordTolerance = Math.Max(chordTolerance, mesh.ChordTolerance);
            }
            faceInfos.AddRange(built.Cache.Faces);
            foreach (var e in built.Cache.Edges)
            {
                edgeInfos.Add(new EdgeInfo
                {
                    Name = e.Name, Type = e.Type, A = e.A, B = e.B, Mid = e.Mid, Length = e.Length,
                    Faces = e.Faces.Select(f => f + faceOffset).ToList(),
                    Dir = e.Dir, Center = e.Center, Axis = e.Axis, Radius = e.Radius,
                });
            }
            if (built.Box != null)
            {
                if (min == null)
                {
                    min = built.Box.Min;
                    max = built.Box.Max;
                }
                else
                {
                    min = new Vec3(Math.Min(min.Value.X, built.Box.Min.X), Math.Min(min.Value.Y, built.Box.Min.Y), Math.Min(min.Value.Z, built.Box.Min.Z));
                    max = new Vec3(Math.Max(max!.Value.X, built.Box.Max.X), Math.Max(max.Value.Y, built.Box.Max.Y), Math.Max(max.Value.Z, built.Box.Max.Z));
                }
            }
            done++;
            if (partial != null && done < total)
            {
                var now = Stopwatch.GetTimestamp();
                if (lastPartial == 0 || (now - lastPartial) * 1000.0 / Stopwatch.Frequency >= PartialIntervalMs)
                {
                    lastPartial = now;
                    partial(Snapshot(new List<FeatureStatus>()));
                }
            }
        }

        var body = bodies.Count == 0 ? null : bodies.Count == 1 ? bodies[0] : Occ.Compound(bodies);
        current = new BuildState { Body = body, Faces = faces, Edges = edges };
        meshKey = null;
        meshCache = null;
        var status = new List<FeatureStatus>();
        if (!string.IsNullOrEmpty(featureId)) status.Add(new FeatureStatus { Id = featureId, Ok = true });
        return Snapshot(status);
    }
}
