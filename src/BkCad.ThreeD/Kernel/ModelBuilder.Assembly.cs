// Assembly builds: each component is named and meshed once; changing which
// components are visible only recombines the cached pieces and their shapes,
// and changing the mesh quality only meshes the components again.

using System.Diagnostics;
using BkCad.ThreeD.Model;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.ThreeD.Kernel;

public sealed partial class ModelBuilder
{
    private sealed class LeafBuild
    {
        public BuildState State = null!;
        /// <summary>The component's mesh at <see cref="assemblyQuality"/>; null until meshed at it.</summary>
        public MeshCache? Cache;
        public BBox? Box;
    }

    private AssemblyModel? assemblyOwner;
    private double assemblyQuality = double.NaN;
    private Quat assemblyRotation = Quat.Identity;
    private Vec3 assemblyOffset = Vec3.Zero;
    private readonly Dictionary<string, LeafBuild> assemblyLeaves = new(StringComparer.Ordinal);

    private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-12;

    private bool SamePlacement(Quat rotation, Vec3 offset) =>
        Near(assemblyRotation.X, rotation.X) && Near(assemblyRotation.Y, rotation.Y)
        && Near(assemblyRotation.Z, rotation.Z) && Near(assemblyRotation.W, rotation.W)
        && Near(assemblyOffset.X, offset.X) && Near(assemblyOffset.Y, offset.Y) && Near(assemblyOffset.Z, offset.Z);

    private void ResetAssemblyCache()
    {
        assemblyOwner = null;
        assemblyLeaves.Clear();
    }

    private void EnsureAssemblyCache(AssemblyModel assembly, double quality, Quat rotation, Vec3 offset)
    {
        if (!ReferenceEquals(assemblyOwner, assembly) || !SamePlacement(rotation, offset))
        {
            assemblyOwner = assembly;
            assemblyRotation = rotation;
            assemblyOffset = offset;
            assemblyLeaves.Clear();
            assemblyQuality = double.NaN;
        }
        if (assemblyQuality == quality) return;
        assemblyQuality = quality;
        // Naming a component's faces and edges is fixed cost no quality level can skip;
        // only the meshes depend on the level.
        foreach (var leaf in assemblyLeaves.Values) leaf.Cache = null;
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
                var box = Occ.Bbox(shape);
                built = new LeafBuild
                {
                    State = st,
                    Box = box is { } vb ? new BBox { Min = vb.Min, Max = vb.Max } : null,
                };
                assemblyLeaves[leaf.Id] = built;
            }
            if (built.Cache is not { } cache)
            {
                cache = MeshState(built.State, quality);
                built.Cache = cache;
            }
            var faceOffset = faces.Count;
            var edgeOffset = edges.Count;
            var vertexOffset = positions.Count / 3;
            bodies.Add(built.State.Body!);
            faces.AddRange(built.State.Faces);
            foreach (var e in built.State.Edges!)
                edges.Add(new NamedEdge { Shape = e.Shape, Name = e.Name, Desc = e.Desc, Faces = e.Faces.Select(f => f + faceOffset).ToList() });
            var mesh = cache.Mesh;
            if (mesh != null)
            {
                positions.AddRange(mesh.Positions);
                normals.AddRange(mesh.Normals);
                foreach (var idx in mesh.Indices) indices.Add(idx + (uint)vertexOffset);
                foreach (var vf in mesh.VertexFace) vertexFaces.Add(vf + faceOffset);
                edgePositions.AddRange(mesh.EdgePositions);
                foreach (var id in mesh.EdgeIds) edgeIds.Add(id + edgeOffset);
                if (mesh.EdgePull.Length == cache.Edges.Count) edgePull.AddRange(mesh.EdgePull);
                else for (var k = 0; k < cache.Edges.Count; k++) edgePull.Add((float)mesh.ChordTolerance);
                vertices.AddRange(mesh.Vertices);
                chordTolerance = Math.Max(chordTolerance, mesh.ChordTolerance);
            }
            faceInfos.AddRange(cache.Faces);
            foreach (var e in cache.Edges)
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

    /// <summary>
    /// Takes over the component <paramref name="source"/>'s assembly build prepared for
    /// <paramref name="assembly"/>, so that <see cref="BuildComponent"/> opens it as a stand-alone
    /// part here without the assembly's other components. False when the source has not built
    /// that component at this placement.
    /// </summary>
    public bool AdoptComponent(ModelBuilder source, AssemblyModel assembly, string leafId, Quat rotation, Vec3 offset)
    {
        if (!ReferenceEquals(source.assemblyOwner, assembly) || !source.SamePlacement(rotation, offset)) return false;
        if (!source.assemblyLeaves.TryGetValue(leafId, out var built)) return false;
        ResetAssemblyCache();
        assemblyOwner = assembly;
        assemblyRotation = rotation;
        assemblyOffset = offset;
        assemblyQuality = source.assemblyQuality;
        assemblyLeaves[leafId] = built;
        return true;
    }

    /// <summary>
    /// Builds a component of the last assembly build as the stand-alone part of
    /// <paramref name="req"/> (one import feature holding the component as placed). The faces and
    /// edges already named for the assembly are renamed as that part's import names them, and the
    /// assembly's mesh is reused when it was meshed at the requested quality; the part's later
    /// builds take the same step from the step cache. Null when the component was not built by
    /// the last assembly build at this rotation and offset.
    /// </summary>
    public BuildResult? BuildComponent(AssemblyModel assembly, string leafId, Quat rotation, Vec3 offset, BuildRequest req)
    {
        if (!ReferenceEquals(assemblyOwner, assembly) || !SamePlacement(rotation, offset)) return null;
        if (!assemblyLeaves.TryGetValue(leafId, out var built)) return null;
        if (req.Features.Count != 1 || req.Features[0] is not ImportFeature feature) return null;
        var t0 = Stopwatch.GetTimestamp();
        var st = built.State;
        var edges = st.Edges ?? EdgesOf(st);
        // Part imports name their faces "{feature}:i{k}"; an edge is named after the faces it bounds.
        var names = new string[st.Faces.Count];
        var oldNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var faces = new List<NamedFace>(st.Faces.Count);
        for (var k = 0; k < st.Faces.Count; k++)
        {
            var f = st.Faces[k];
            names[k] = $"{feature.Id}:i{k}";
            oldNames[f.Name] = names[k];
            faces.Add(new NamedFace { Shape = f.Shape, Desc = f.Desc, Name = names[k], Feature = feature.Id, Color = f.Color });
        }
        var state = new BuildState { Body = st.Body, Faces = faces, Edges = new List<NamedEdge>(edges.Count) };
        foreach (var e in edges)
            state.Edges.Add(new NamedEdge { Shape = e.Shape, Desc = e.Desc, Faces = e.Faces, Name = RenameEdge(e.Name, oldNames) });

        MeshCache cache;
        if (built.Cache is { } cached && assemblyQuality == req.Quality)
        {
            cache = new MeshCache { Mesh = cached.Mesh };
            for (var k = 0; k < cached.Faces.Count; k++)
            {
                var f = cached.Faces[k];
                cache.Faces.Add(new FaceInfo
                {
                    Name = names[k], Type = f.Type, Center = f.Center, Area = f.Area, Normal = f.Normal, Frame = f.Frame,
                    Axis = f.Axis, Radius = f.Radius, Feature = feature.Id, Color = f.Color,
                });
            }
            foreach (var e in cached.Edges)
            {
                cache.Edges.Add(new EdgeInfo
                {
                    Name = RenameEdge(e.Name, oldNames), Type = e.Type, A = e.A, B = e.B, Mid = e.Mid, Length = e.Length,
                    Faces = new List<int>(e.Faces), Dir = e.Dir, Center = e.Center, Axis = e.Axis, Radius = e.Radius,
                });
            }
        }
        else cache = MeshState(state, req.Quality);

        var imported = ":" + ImportVersion(feature.Blob, req.Blobs.TryGetValue(feature.Blob, out var text) ? text : null);
        var status = new FeatureStatus { Id = feature.Id, Ok = true };
        steps = new List<Step> { new() { Key = HashString("root" + (char)0 + StepText(feature) + imported), State = state, Status = status } };
        current = state;
        meshKey = new MeshKey { Body = state.Body, MeshBody = null, Faces = state.Faces, Quality = req.Quality };
        meshCache = cache;
        return new BuildResult
        {
            Mesh = cache.Mesh,
            Faces = cache.Faces,
            Edges = cache.Edges,
            Status = new List<FeatureStatus> { status },
            Bbox = built.Box,
            Ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency,
        };
    }

    private static string RenameEdge(string name, Dictionary<string, string> faceNames)
    {
        var suffix = "";
        var hash = name.IndexOf('#');
        if (hash >= 0)
        {
            suffix = name[hash..];
            name = name[..hash];
        }
        var parts = name.Split('|');
        for (var i = 0; i < parts.Length; i++)
            if (faceNames.TryGetValue(parts[i], out var renamed)) parts[i] = renamed;
        return string.Join("|", parts) + suffix;
    }
}
