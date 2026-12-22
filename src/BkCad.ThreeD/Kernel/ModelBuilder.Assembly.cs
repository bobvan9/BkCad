// Assembly builds: each component is named and meshed once; changing which
// components are visible only recombines the cached pieces and their shapes,
// and changing the mesh quality only meshes the components again.

using System.Diagnostics;
using System.Runtime.ExceptionServices;
using BkCad.Core;
using BkCad.ThreeD.Model;
using OCC.Core.gp;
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
    private double assemblyScale = 1;
    private readonly Dictionary<string, LeafBuild> assemblyLeaves = new(StringComparer.Ordinal);

    private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-12;

    private bool SamePlacement(Quat rotation, Vec3 offset, double scale) =>
        Near(assemblyRotation.X, rotation.X) && Near(assemblyRotation.Y, rotation.Y)
        && Near(assemblyRotation.Z, rotation.Z) && Near(assemblyRotation.W, rotation.W)
        && Near(assemblyOffset.X, offset.X) && Near(assemblyOffset.Y, offset.Y) && Near(assemblyOffset.Z, offset.Z)
        && Near(assemblyScale, scale);

    private void ResetAssemblyCache()
    {
        assemblyOwner = null;
        assemblyQuality = double.NaN;
        assemblyRotation = Quat.Identity;
        assemblyOffset = Vec3.Zero;
        assemblyScale = 1;
        assemblyLeaves.Clear();
    }

    private void EnsureAssemblyCache(AssemblyModel assembly, double quality, Quat rotation, Vec3 offset, double scale)
    {
        if (!ReferenceEquals(assemblyOwner, assembly) || !SamePlacement(rotation, offset, scale))
        {
            assemblyOwner = assembly;
            assemblyRotation = rotation;
            assemblyOffset = offset;
            assemblyScale = scale;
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
        Action<int, int, string>? progress = null, Action<BuildResult>? partial = null, CancellationToken cancel = default) =>
        BuildAssembly(assembly, visible, quality, rotation, offset, 1, featureId, progress, partial, cancel);

    public BuildResult BuildAssembly(AssemblyModel assembly, Func<AssemblyNode, bool> visible, double quality, Quat rotation, Vec3 offset, double scale, string featureId,
        Action<int, int, string>? progress = null, Action<BuildResult>? partial = null, CancellationToken cancel = default)
    {
        var t0 = Stopwatch.GetTimestamp();
        cancel.ThrowIfCancellationRequested();
        EnsureAssemblyCache(assembly, quality, rotation, offset, scale);
        var leaves = new List<AssemblyNode>();
        foreach (var leaf in assembly.Leaves)
            if (visible(leaf) && leaf.WorldShape is { } world && !world.IsNull()) leaves.Add(leaf);
        cancel.ThrowIfCancellationRequested();
        var leafBuilds = new LeafBuild?[leaves.Count];
        var pending = new List<int>();
        for (var i = 0; i < leaves.Count; i++)
        {
            if (assemblyLeaves.TryGetValue(leaves[i].Id, out var cached)) leafBuilds[i] = cached;
            else pending.Add(i);
        }
        var previewSent = false;
        var diskPath = assembly.MeshCachePrefix is { } source && pending.Count == assembly.Leaves.Count && pending.Count > 0
            ? StepMeshCache.Key(source, quality, rotation, offset, scale) : null;
        var restored = diskPath == null ? null : assembly.TakePreviewEntries(diskPath) ?? StepMeshCache.Read(diskPath, leaves.Count, cancel);
        var firstGroup = new List<int>();
        if (diskPath != null && restored == null && partial != null && pending.Count > 2 &&
            Environment.ProcessorCount >= 4 && Occ.SubShapes(leaves[0].WorldShape!, TopoKind.face).Count >= 500)
        {
            // OCCT writes triangulation to shared topology, so keep every instance in the same batch.
            foreach (var i in pending)
                if (leaves[i].WorldShape!.IsPartner(leaves[0].WorldShape!)) firstGroup.Add(i);
        }
        if (firstGroup.Count > 0 && firstGroup.Count < pending.Count)
        {
            PrepareLeaves(leaves, firstGroup, leafBuilds, featureId, rotation, offset, scale, cancel);
            var batch = firstGroup.Select(i => leafBuilds[i]).ToArray();
            var firstTask = Task.Run(() => MeshLeaves(batch, quality, cancel), cancel);
            try
            {
                PrepareLeaves(leaves, pending.Except(firstGroup).ToList(), leafBuilds, featureId, rotation, offset, scale, cancel);
            }
            finally
            {
                firstTask.GetAwaiter().GetResult();
            }
            PreviewFirst();
        }
        else if (pending.Count > 0)
            PrepareLeaves(leaves, pending, leafBuilds, featureId, rotation, offset, scale, cancel);
        cancel.ThrowIfCancellationRequested();
        if (restored != null && restored.Length == leaves.Count && leafBuilds.Select((b, i) =>
                restored[i].FaceCount == b!.State.Faces.Count && restored[i].EdgeCount == b.State.Edges!.Count &&
                restored[i].Id == leaves[i].Id && restored[i].Mesh.ChordTolerance == MeshParams(b.State.Body!, quality).Tol).All(ok => ok))
        {
            for (var i = 0; i < restored.Length; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var leaf = leafBuilds[i]!;
                leaf.Cache = DescribeMesh(leaf.State, restored[i].Mesh, leaf.State.Edges!);
            }
            diskPath = null;
        }
        void PreviewFirst()
        {
            var first = leafBuilds[0]!.Cache!;
            if (first.Mesh is not { Indices.Length: > 0 }) return;
            var boxes = leafBuilds.Select(b => b!.Box).OfType<BBox>().ToArray();
            if (boxes.Length == 0) return;
            cancel.ThrowIfCancellationRequested();
            partial!(new BuildResult
            {
                Mesh = first.Mesh, Faces = new(first.Faces), Edges = new(first.Edges), Status = new(),
                Bbox = new BBox
                {
                    Min = new Vec3(boxes.Min(b => b.Min.X), boxes.Min(b => b.Min.Y), boxes.Min(b => b.Min.Z)),
                    Max = new Vec3(boxes.Max(b => b.Max.X), boxes.Max(b => b.Max.Y), boxes.Max(b => b.Max.Z)),
                },
                Ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds,
            });
            previewSent = true;
        }
        var preview = partial != null && pending.Count == leaves.Count && leaves.Count > 1 &&
            leafBuilds.Sum(b => b!.State.Faces.Count) >= 5000;
        if (preview && previewSent && quality >= 1 && diskPath != null &&
            TryPreviewAssembly(leafBuilds, quality, partial!, cancel))
        {
            partial = null;
        }
        else
        {
            MeshLeaves(leafBuilds, quality, cancel, preview ? PreviewFirst : null);
        }
        cancel.ThrowIfCancellationRequested();

        var faces = new List<NamedFace>();
        var edges = new List<NamedEdge>();
        var bodies = new List<Sh>();
        var meshes = leafBuilds.Select(b => b!.Cache!.Mesh).OfType<MeshData>().ToArray();
        var positions = new float[meshes.Sum(m => m.Positions.Length)];
        var normals = new float[meshes.Sum(m => m.Normals.Length)];
        var indices = new uint[meshes.Sum(m => m.Indices.Length)];
        var vertexFaces = new float[meshes.Sum(m => m.VertexFace.Length)];
        var edgePositions = new float[meshes.Sum(m => m.EdgePositions.Length)];
        var edgeIds = new float[meshes.Sum(m => m.EdgeIds.Length)];
        var edgePull = new float[leafBuilds.Sum(b => b!.Cache!.Mesh == null ? 0 : b.Cache.Edges.Count)];
        var vertices = new float[meshes.Sum(m => m.Vertices.Length)];
        int pos = 0, normal = 0, index = 0, vertexFace = 0, edgePos = 0, edgeId = 0, pull = 0, vertex = 0;
        var faceInfos = new List<FaceInfo>();
        var edgeInfos = new List<EdgeInfo>();
        Vec3? min = null, max = null;
        var chordTolerance = 0.0;

        static T[] Prefix<T>(T[] data, int length) => length == data.Length ? data : data[..length];
        BuildResult Snapshot(List<FeatureStatus> status) => new()
        {
            Mesh = bodies.Count == 0 ? null : new MeshData
            {
                Positions = Prefix(positions, pos),
                Normals = Prefix(normals, normal),
                Indices = Prefix(indices, index),
                VertexFace = Prefix(vertexFaces, vertexFace),
                EdgePositions = Prefix(edgePositions, edgePos),
                EdgeIds = Prefix(edgeIds, edgeId),
                Vertices = Prefix(vertices, vertex),
                ChordTolerance = chordTolerance,
                EdgePull = Prefix(edgePull, pull),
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
        var lastPartial = previewSent ? Stopwatch.GetTimestamp() : 0L;
        for (var li = 0; li < total; li++)
        {
            cancel.ThrowIfCancellationRequested();
            var leaf = leaves[li];
            progress?.Invoke(done + 1, total, leaf.Name);
            var built = leafBuilds[li]!;
            var cache = built.Cache!;
            var faceOffset = faces.Count;
            var edgeOffset = edges.Count;
            var vertexOffset = pos / 3;
            bodies.Add(built.State.Body!);
            faces.AddRange(built.State.Faces);
            foreach (var e in built.State.Edges!)
                edges.Add(new NamedEdge { Shape = e.Shape, Name = e.Name, Desc = e.Desc, Faces = e.Faces.Select(f => f + faceOffset).ToList() });
            var mesh = cache.Mesh;
            if (mesh != null)
            {
                mesh.Positions.CopyTo(positions, pos);
                pos += mesh.Positions.Length;
                mesh.Normals.CopyTo(normals, normal);
                normal += mesh.Normals.Length;
                foreach (var idx in mesh.Indices) indices[index++] = idx + (uint)vertexOffset;
                foreach (var vf in mesh.VertexFace) vertexFaces[vertexFace++] = vf + faceOffset;
                mesh.EdgePositions.CopyTo(edgePositions, edgePos);
                edgePos += mesh.EdgePositions.Length;
                foreach (var id in mesh.EdgeIds) edgeIds[edgeId++] = id + edgeOffset;
                if (mesh.EdgePull.Length == cache.Edges.Count)
                    mesh.EdgePull.CopyTo(edgePull, pull);
                else
                    Array.Fill(edgePull, (float)mesh.ChordTolerance, pull, cache.Edges.Count);
                pull += cache.Edges.Count;
                mesh.Vertices.CopyTo(vertices, vertex);
                vertex += mesh.Vertices.Length;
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

        cancel.ThrowIfCancellationRequested();
        var body = bodies.Count == 0 ? null : bodies.Count == 1 ? bodies[0] : Occ.Compound(bodies);
        current = new BuildState { Body = body, Faces = faces, Edges = edges };
        meshKey = null;
        meshCache = null;
        var status = new List<FeatureStatus>();
        if (!string.IsNullOrEmpty(featureId)) status.Add(new FeatureStatus { Id = featureId, Ok = true });
        if (diskPath != null && leafBuilds.All(b => b!.Cache!.Mesh != null))
        {
            var entries = leafBuilds.Select((b, i) => MeshEntry(leaves[i].Id, b!.Cache!)).ToArray();
            StepMeshCache.Write(diskPath, entries, cancel);
        }
        return Snapshot(status);
    }

    // A translation or a quarter-turn about a coordinate axis maps axis-aligned boxes
    // onto axis-aligned boxes: coordinate i of a moved point is Sign[i] * Old[Axis[i]] +
    // Shift[i] (i = 0..2). Anything else gives null.
    private static (int[] Axis, double[] Sign, Vec3 Shift)? AxisBoxMove(gp_Trsf rel)
    {
        var m = rel.GetRotation().GetMatrix();
        var axis = new int[3];
        var sign = new double[3];
        for (var i = 0; i < 3; i++)
        {
            var ones = 0;
            for (var j = 0; j < 3; j++)
            {
                var v = m.Value(i + 1, j + 1);
                if (Math.Abs(v) > 0.5)
                {
                    if (Math.Abs(Math.Abs(v) - 1) > 1e-12) return null;
                    axis[i] = j;
                    sign[i] = Math.Sign(v);
                    ones++;
                }
                else if (Math.Abs(v) > 1e-12) return null;
            }
            if (ones != 1) return null;
        }
        if (axis[0] == axis[1] || axis[0] == axis[2] || axis[1] == axis[2]) return null;
        var t = rel.TranslationPart();
        return (axis, sign, new Vec3(t.X(), t.Y(), t.Z()));
    }

    private static (Vec3 Min, Vec3 Max) MoveBox((Vec3 Min, Vec3 Max) box, (int[] Axis, double[] Sign, Vec3 Shift) move)
    {
        double[] lo = { box.Min.X, box.Min.Y, box.Min.Z };
        double[] hi = { box.Max.X, box.Max.Y, box.Max.Z };
        double[] shift = { move.Shift.X, move.Shift.Y, move.Shift.Z };
        var min = new double[3];
        var max = new double[3];
        for (var i = 0; i < 3; i++)
        {
            var a = move.Axis[i];
            if (move.Sign[i] > 0) { min[i] = lo[a] + shift[i]; max[i] = hi[a] + shift[i]; }
            else { min[i] = -hi[a] + shift[i]; max[i] = -lo[a] + shift[i]; }
        }
        return (new Vec3(min[0], min[1], min[2]), new Vec3(max[0], max[1], max[2]));
    }

    // Maps head-final coordinates onto instance-final coordinates: both are the
    // world placement composed with the build's own rotation and offset.
    private static gp_Trsf? RelativePlacement(gp_Trsf place, Sh headShape, Sh shape)
    {
        try
        {
            var head = place.Multiplied(headShape.Location().Transformation());
            var inst = place.Multiplied(shape.Location().Transformation());
            var rel = inst.Multiplied(head.Inverted());
            if (rel.IsNegative() || Math.Abs(rel.ScaleFactor() - 1) > 1e-9) return null;
            return rel;
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("3D: relative placement of assembly component failed; component is placed directly", err);
            return null;
        }
    }

    // Names, describes and bounds the leaves not in the cache yet. Instances of one
    // part share their faces up to a rigid motion, so a topology's faces are described
    // once and the descriptors moved to the other instances. A face's box is measured
    // per instance too, unless the instance's motion carries axis-aligned boxes onto
    // axis-aligned boxes (a translation or an axis-aligned quarter-turn): those
    // instances take the head's face boxes moved. The measuring and the per-leaf
    // naming run on all cores.
    private void PrepareLeaves(List<AssemblyNode> leaves, List<int> pending, LeafBuild?[] leafBuilds, string featureId, Quat rotation, Vec3 offset, double scale,
        CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        var count = pending.Count;
        var shapes = new Sh[count];
        var faceLists = new List<Sh>[count];
        var faceOffsets = new int[count];
        var faceCount = 0;
        for (var p = 0; p < count; p++)
        {
            cancel.ThrowIfCancellationRequested();
            var shape = Occ.Transform(leaves[pending[p]].WorldShape!, rotation, offset, scale);
            shapes[p] = shape;
            faceLists[p] = Occ.SubShapes(shape, TopoKind.face);
            faceOffsets[p] = faceCount;
            faceCount += faceLists[p].Count;
        }
        var allFaces = new List<Sh>(faceCount);
        foreach (var list in faceLists) allFaces.AddRange(list);
        cancel.ThrowIfCancellationRequested();

        var place = Occ.Placement(rotation, offset, scale);
        var headOf = new int[count];
        var relTo = new gp_Trsf?[count];
        var boxMoves = new (int[] Axis, double[] Sign, Vec3 Shift)?[count];
        var heads = new List<int>();
        var uniqueFaces = new List<Sh>();
        var uniqueOffsets = new int[count];
        for (var p = 0; p < count; p++)
        {
            cancel.ThrowIfCancellationRequested();
            var head = -1;
            gp_Trsf? rel = null;
            for (var k = 0; k < heads.Count; k++)
            {
                var h = heads[k];
                if (!leaves[pending[h]].WorldShape!.IsPartner(leaves[pending[p]].WorldShape!)
                    || leaves[pending[h]].WorldShape!.Orientation() != leaves[pending[p]].WorldShape!.Orientation()
                    || faceLists[p].Count != faceLists[h].Count) continue;
                rel = RelativePlacement(place, leaves[pending[h]].WorldShape!, leaves[pending[p]].WorldShape!);
                if (rel != null) head = h;
                break;
            }
            if (head >= 0)
            {
                headOf[p] = head;
                relTo[p] = rel;
                boxMoves[p] = AxisBoxMove(rel!.Value);
            }
            else
            {
                headOf[p] = -1;
                heads.Add(p);
                uniqueOffsets[p] = uniqueFaces.Count;
                uniqueFaces.AddRange(faceLists[p]);
            }
        }

        var descs = new SurfDesc[uniqueFaces.Count];
        var faceBoxes = new (Vec3 Min, Vec3 Max)?[faceCount];
        // The faces still needing a description and a measured box, and for the
        // described ones the index their head's descriptor goes to.
        var uniqOfFace = new int[faceCount];
        Array.Fill(uniqOfFace, -1);
        var measured = new List<int>(faceCount);
        for (var p = 0; p < count; p++)
        {
            if (headOf[p] < 0)
            {
                for (var k = 0; k < faceLists[p].Count; k++)
                {
                    uniqOfFace[faceOffsets[p] + k] = uniqueOffsets[p] + k;
                    measured.Add(faceOffsets[p] + k);
                }
            }
            else if (boxMoves[p] == null)
            {
                for (var k = 0; k < faceLists[p].Count; k++) measured.Add(faceOffsets[p] + k);
            }
        }
        void DescribeAndBound(int i)
        {
            var f = measured[i];
            if (uniqOfFace[f] >= 0) descs[uniqOfFace[f]] = Occ.DescribeFace(allFaces[f]);
            faceBoxes[f] = Occ.Bbox(allFaces[f], cancel);
        }
        if (measured.Count >= 16) Occ.ForAll(measured.Count, DescribeAndBound, cancel);
        else
        {
            for (var i = 0; i < measured.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                DescribeAndBound(i);
            }
        }
        for (var p = 0; p < count; p++)
        {
            cancel.ThrowIfCancellationRequested();
            if (boxMoves[p] is not { } move) continue;
            var headOffset = faceOffsets[headOf[p]];
            for (var k = 0; k < faceLists[p].Count; k++)
                faceBoxes[faceOffsets[p] + k] = faceBoxes[headOffset + k] is { } hb ? MoveBox(hb, move) : null;
        }

        var pendingBuilt = new LeafBuild?[count];
        void Finish(int p)
        {
            cancel.ThrowIfCancellationRequested();
            var leaf = leaves[pending[p]];
            var shape = shapes[p];
            var shapeFaces = faceLists[p];
            var head = headOf[p];
            var rel = relTo[p];
            var k0 = uniqueOffsets[head < 0 ? p : head];
            var named = new List<NamedFace>(shapeFaces.Count);
            for (var k = 0; k < shapeFaces.Count; k++)
            {
                var desc = rel is { } t ? Occ.MoveDesc(descs[k0 + k], t) : descs[k0 + k];
                named.Add(new NamedFace { Shape = shapeFaces[k], Desc = desc, Name = $"{featureId}:{leaf.Id}:f{k}", Feature = featureId });
            }
            if (leaf.FaceColors is { } colors)
            {
                for (var k = 0; k < named.Count && k * 4 + 3 < colors.Length; k++)
                {
                    if (colors[k * 4 + 3] == 0) continue;
                    named[k].Color = new[] { colors[k * 4], colors[k * 4 + 1], colors[k * 4 + 2], (byte)255 };
                }
            }
            var st = new BuildState { Body = shape, Faces = named };
            EdgesOf(st, cancel);
            Vec3? min = null, max = null;
            for (var k = faceOffsets[p]; k < faceOffsets[p] + shapeFaces.Count; k++)
            {
                if (faceBoxes[k] is not { } fb) continue;
                min = min is { } a ? new Vec3(Math.Min(a.X, fb.Min.X), Math.Min(a.Y, fb.Min.Y), Math.Min(a.Z, fb.Min.Z)) : fb.Min;
                max = max is { } b ? new Vec3(Math.Max(b.X, fb.Max.X), Math.Max(b.Y, fb.Max.Y), Math.Max(b.Z, fb.Max.Z)) : fb.Max;
            }
            // A shape's optimal box is the union of its faces' boxes; edges or vertices
            // outside every face (wires) still take the whole-shape computation.
            var whole = shapeFaces.Count == 0 || min == null
                || st.Edges!.Exists(e => e.Faces.Count == 0)
                || Occ.SubShapes(shape, TopoKind.vertex, TopoKind.edge).Count > 0;
            var box = whole
                ? Occ.Bbox(shape, cancel) is { } vb ? new BBox { Min = vb.Min, Max = vb.Max } : null
                : new BBox { Min = min!.Value, Max = max!.Value };
            lock (boxes) boxes[shape] = box;
            pendingBuilt[p] = new LeafBuild { State = st, Box = box };
        }
        if (count >= 2) Occ.ForAll(count, Finish, cancel);
        else for (var p = 0; p < count; p++) Finish(p);
        cancel.ThrowIfCancellationRequested();
        for (var p = 0; p < count; p++)
        {
            assemblyLeaves[leaves[pending[p]].Id] = pendingBuilt[p]!;
            leafBuilds[pending[p]] = pendingBuilt[p];
        }
    }

    private static StepMeshCache.Entry MeshEntry(string id, MeshCache cache)
    {
        var colors = new byte[cache.Faces.Count * 4];
        for (var i = 0; i < cache.Faces.Count; i++)
            if (cache.Faces[i].Color is { Length: 4 } c) c.CopyTo(colors, i * 4);
        return new StepMeshCache.Entry(id, cache.Faces.Count, cache.Edges.Count, cache.Mesh!, colors);
    }

    private bool TryPreviewAssembly(LeafBuild?[] builds, double quality, Action<BuildResult> publish, CancellationToken cancel)
    {
        var heavy = builds.Where(b => b!.Cache == null).MaxBy(b => b!.State.Faces.Count);
        if (heavy == null || heavy.State.Faces.Count < 2000 || heavy.Box == null) return false;
        var body = heavy.State.Body!;
        if (builds.Any(b => b != heavy && b!.State.Body!.IsPartner(body))) return false;
        // OCCT attaches triangulations to topology. Keep the coarse pass off the exact shape.
        Sh copy;
        try { copy = new OCC.Core.BRepBuilderAPI.BRepBuilderAPI_Copy(body, true, false).Shape(); }
        catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
        {
            Diagnostics.Report("3D preview copy failed", e);
            return false;
        }
        cancel.ThrowIfCancellationRequested();
        var exact = Task.Run(() => MeshState(heavy.State, quality, true, cancel), cancel);
        try
        {
            MeshLeaves(builds.Where(b => b != heavy).ToArray(), quality, cancel);
            if (exact.IsCompleted || builds.Any(b => b != heavy && b!.Cache?.Mesh == null)) return true;
            var tolerance = Math.Max(0.0001, Vec.Dist(heavy.Box.Min, heavy.Box.Max) * 0.005);
            RawMesh raw;
            try { raw = Occ.MeshShape(copy, tolerance, 0.65, true, cancel); }
            catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
            {
                Diagnostics.Report("3D preview meshing failed", e);
                return true;
            }
            if (exact.IsCompleted || raw.Indices.Length == 0) return true;
            var simplified = new MeshData
            {
                Positions = raw.Positions, Normals = raw.Normals, Indices = raw.Indices,
                VertexFace = new float[raw.Positions.Length / 3], ChordTolerance = tolerance,
            };
            var faces = Occ.SubShapes(copy, TopoKind.face);
            if (faces.Count != heavy.State.Faces.Count) return true;
            var faceIndex = new Occ.ShapeIndex(faces);
            var claimed = new HashSet<int>();
            for (var g = 0; g + 2 < raw.FaceGroups.Length; g += 3)
            {
                var fi = PickClaimed(faceIndex.FindHash(raw.FaceGroups[g + 2]), claimed, 0);
                claimed.Add(fi);
                var start = raw.FaceGroups[g];
                for (var k = start; k < start + raw.FaceGroups[g + 1]; k++) simplified.VertexFace[raw.Indices[k]] = fi;
            }
            var coarse = DescribeMesh(heavy.State, simplified, new List<NamedEdge>());
            var entries = builds.Select(b => MeshEntry("", b == heavy ? coarse : b!.Cache!)).ToArray();
            if (StepMeshCache.Preview(entries, cancel) is { } display && !exact.IsCompleted)
                publish(new BuildResult { DisplayOnly = display });
        }
        finally
        {
            heavy.Cache = exact.GetAwaiter().GetResult();
        }
        return true;
    }

    // Instances share OCCT triangulations, but each placement needs its own mesh readback.
    private void MeshLeaves(LeafBuild?[] leafBuilds, double quality, CancellationToken cancel = default, Action? firstReady = null)
    {
        cancel.ThrowIfCancellationRequested();
        var todo = new List<int>();
        for (var i = 0; i < leafBuilds.Length; i++)
            if (leafBuilds[i]!.Cache == null) todo.Add(i);
        if (todo.Count == 0) return;
        var heads = new List<Sh>();
        var headLeaf = new List<int>();
        var gateOf = new int[leafBuilds.Length];
        foreach (var i in todo)
        {
            var body = leafBuilds[i]!.State.Body!;
            var g = -1;
            for (var k = 0; k < heads.Count; k++) if (heads[k].IsPartner(body)) { g = k; break; }
            if (g < 0)
            {
                heads.Add(body);
                headLeaf.Add(i);
                g = heads.Count - 1;
            }
            gateOf[i] = g;
        }
        var threads = Environment.ProcessorCount;
        if (todo.Count == 1 || threads <= 1)
        {
            foreach (var i in todo)
            {
                cancel.ThrowIfCancellationRequested();
                leafBuilds[i]!.Cache = MeshState(leafBuilds[i]!.State, quality, true, cancel);
                if (i == 0) firstReady?.Invoke();
            }
            return;
        }
        // The first leaf of a topology meshes it for all of its instances, with that
        // head leaf's parameters so the triangulation does not depend on scheduling.
        var tolOf = new double[heads.Count];
        var angOf = new double[heads.Count];
        var gates = new object[heads.Count];
        var meshed = new bool[heads.Count];
        for (var g = 0; g < heads.Count; g++)
        {
            var (tol, ang) = MeshParams(leafBuilds[headLeaf[g]]!.State.Body!, quality);
            tolOf[g] = tol;
            angOf[g] = ang;
            gates[g] = new object();
        }
        // One gate per topology: the group's leaves read their meshes back on their
        // own cores as soon as the topology is meshed, overlapping with the other
        // groups' triangulation instead of waiting for all of them.
        try
        {
            Parallel.ForEach(todo, new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = cancel }, i =>
            {
                cancel.ThrowIfCancellationRequested();
                var built = leafBuilds[i]!;
                var g = gateOf[i];
                lock (gates[g])
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!meshed[g])
                    {
                        Occ.EnsureMeshed(leafBuilds[headLeaf[g]]!.State.Body!, tolOf[g], angOf[g], cancel);
                        meshed[g] = true;
                    }
                }
                cancel.ThrowIfCancellationRequested();
                built.Cache = MeshState(built.State, quality, false, cancel);
                if (i == 0) firstReady?.Invoke();
            });
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancel);
        }
        catch (AggregateException e)
        {
            var inner = e.Flatten().InnerExceptions.FirstOrDefault(x => x is OperationCanceledException)
                ?? e.Flatten().InnerException ?? e;
            ExceptionDispatchInfo.Capture(inner).Throw();
        }
    }

    /// <summary>
    /// Takes over the component <paramref name="source"/>'s assembly build prepared for
    /// <paramref name="assembly"/>, so that <see cref="BuildComponent"/> opens it as a stand-alone
    /// part here without the assembly's other components. False when the source has not built
    /// every listed component at this placement.
    /// </summary>
    public bool AdoptComponent(ModelBuilder source, AssemblyModel assembly, string leafId, Quat rotation, Vec3 offset) =>
        AdoptComponent(source, assembly, new[] { leafId }, rotation, offset, 1);

    public bool AdoptComponent(ModelBuilder source, AssemblyModel assembly, string leafId, Quat rotation, Vec3 offset, double scale) =>
        AdoptComponent(source, assembly, new[] { leafId }, rotation, offset, scale);

    public bool AdoptComponent(ModelBuilder source, AssemblyModel assembly, IReadOnlyList<string> leafIds, Quat rotation, Vec3 offset) =>
        AdoptComponent(source, assembly, leafIds, rotation, offset, 1);

    public bool AdoptComponent(ModelBuilder source, AssemblyModel assembly, IReadOnlyList<string> leafIds, Quat rotation, Vec3 offset, double scale)
    {
        if (leafIds.Count == 0) return false;
        if (!ReferenceEquals(source.assemblyOwner, assembly) || !source.SamePlacement(rotation, offset, scale)) return false;
        var builds = new LeafBuild[leafIds.Count];
        for (var i = 0; i < leafIds.Count; i++)
            if (!source.assemblyLeaves.TryGetValue(leafIds[i], out var built)) return false;
            else builds[i] = built;
        ResetAssemblyCache();
        assemblyOwner = assembly;
        assemblyRotation = rotation;
        assemblyOffset = offset;
        assemblyScale = scale;
        assemblyQuality = source.assemblyQuality;
        for (var i = 0; i < leafIds.Count; i++) assemblyLeaves[leafIds[i]] = builds[i];
        return true;
    }

    /// <summary>
    /// Builds one or more components of the last assembly build as the stand-alone part of
    /// <paramref name="req"/> (one import feature holding the components as placed). The faces and
    /// edges already named for the assembly are renamed as that part's import names them, and the
    /// assembly's meshes are reused when they were meshed at the requested quality; the part's
    /// later builds take the same step from the step cache. Null when the components were not built
    /// by the last assembly build at this rotation and offset.
    /// </summary>
    public BuildResult? BuildComponent(AssemblyModel assembly, string leafId, Quat rotation, Vec3 offset, BuildRequest req,
        CancellationToken cancel = default) =>
        BuildComponent(assembly, new[] { leafId }, rotation, offset, 1, req, cancel);

    public BuildResult? BuildComponent(AssemblyModel assembly, string leafId, Quat rotation, Vec3 offset, double scale, BuildRequest req,
        CancellationToken cancel = default) =>
        BuildComponent(assembly, new[] { leafId }, rotation, offset, scale, req, cancel);

    public BuildResult? BuildComponent(AssemblyModel assembly, IReadOnlyList<string> leafIds, Quat rotation, Vec3 offset, BuildRequest req,
        CancellationToken cancel = default) =>
        BuildComponent(assembly, leafIds, rotation, offset, 1, req, cancel);

    public BuildResult? BuildComponent(AssemblyModel assembly, IReadOnlyList<string> leafIds, Quat rotation, Vec3 offset, double scale, BuildRequest req,
        CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (leafIds.Count == 0) return null;
        if (!ReferenceEquals(assemblyOwner, assembly) || !SamePlacement(rotation, offset, scale)) return null;
        if (req.Features.Count != 1 || req.Features[0] is not ImportFeature feature) return null;
        if (!Near(PartTransform.ScaleOf(feature), scale)) return null;
        var builds = new LeafBuild[leafIds.Count];
        var reuse = assemblyQuality == req.Quality;
        for (var i = 0; i < leafIds.Count; i++)
        {
            if (!assemblyLeaves.TryGetValue(leafIds[i], out var built)) return null;
            builds[i] = built;
            if (built.Cache == null) reuse = false;
        }
        var t0 = Stopwatch.GetTimestamp();

        var names = new List<string>();
        var faces = new List<NamedFace>();
        var edges = new List<NamedEdge>();
        var bodies = new List<Sh>();
        Vec3? min = null, max = null;
        var faceInfos = new List<FaceInfo>();
        var edgeInfos = new List<EdgeInfo>();
        var positions = new List<float>();
        var normals = new List<float>();
        var indices = new List<uint>();
        var vertexFaces = new List<float>();
        var edgePositions = new List<float>();
        var edgeIds = new List<float>();
        var edgePull = new List<float>();
        var vertices = new List<float>();
        var chordTolerance = 0.0;
        var anyMesh = false;

        foreach (var built in builds)
        {
            cancel.ThrowIfCancellationRequested();
            var st = built.State;
            var leafEdges = st.Edges ?? EdgesOf(st, cancel);
            var faceOffset = faces.Count;
            var edgeOffset = edges.Count;
            var vertexOffset = positions.Count / 3;
            // Part imports name their faces "{feature}:i{k}"; an edge is named after the faces it bounds.
            var oldNames = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var k = 0; k < st.Faces.Count; k++)
            {
                var f = st.Faces[k];
                var name = $"{feature.Id}:i{names.Count}";
                names.Add(name);
                oldNames[f.Name] = name;
                faces.Add(new NamedFace { Shape = f.Shape, Desc = f.Desc, Name = name, Feature = feature.Id, Color = f.Color });
            }
            foreach (var e in leafEdges)
            {
                edges.Add(new NamedEdge
                {
                    Shape = e.Shape, Desc = e.Desc, Name = RenameEdge(e.Name, oldNames),
                    Faces = e.Faces.Select(f => f + faceOffset).ToList(),
                });
            }
            if (st.Body != null) bodies.Add(st.Body);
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
            if (!reuse) continue;
            var cached = built.Cache!;
            for (var k = 0; k < cached.Faces.Count && faceOffset + k < names.Count; k++)
            {
                var f = cached.Faces[k];
                faceInfos.Add(new FaceInfo
                {
                    Name = names[faceOffset + k], Type = f.Type, Center = f.Center, Area = f.Area, Normal = f.Normal, Frame = f.Frame,
                    Axis = f.Axis, Radius = f.Radius, Feature = feature.Id, Color = f.Color,
                });
            }
            foreach (var e in cached.Edges)
            {
                edgeInfos.Add(new EdgeInfo
                {
                    Name = RenameEdge(e.Name, oldNames), Type = e.Type, A = e.A, B = e.B, Mid = e.Mid, Length = e.Length,
                    Faces = e.Faces.Select(f => f + faceOffset).ToList(), Dir = e.Dir, Center = e.Center, Axis = e.Axis, Radius = e.Radius,
                });
            }
            if (cached.Mesh is { } mesh)
            {
                anyMesh = true;
                positions.AddRange(mesh.Positions);
                normals.AddRange(mesh.Normals);
                foreach (var idx in mesh.Indices) indices.Add(idx + (uint)vertexOffset);
                foreach (var vf in mesh.VertexFace) vertexFaces.Add(vf + faceOffset);
                edgePositions.AddRange(mesh.EdgePositions);
                foreach (var id in mesh.EdgeIds) edgeIds.Add(id + edgeOffset);
                if (mesh.EdgePull.Length == cached.Edges.Count) edgePull.AddRange(mesh.EdgePull);
                else for (var k = 0; k < cached.Edges.Count; k++) edgePull.Add((float)mesh.ChordTolerance);
                vertices.AddRange(mesh.Vertices);
                chordTolerance = Math.Max(chordTolerance, mesh.ChordTolerance);
            }
        }

        var body = bodies.Count == 0 ? null : bodies.Count == 1 ? bodies[0] : Occ.Compound(bodies);
        var state = new BuildState { Body = body, Faces = faces, Edges = edges };
        MeshCache cache;
        if (reuse)
        {
            cache = new MeshCache { Faces = faceInfos, Edges = edgeInfos };
            if (anyMesh)
            {
                cache.Mesh = new MeshData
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
                };
            }
        }
        else cache = MeshState(state, req.Quality, true, cancel);

        var imported = ":" + ImportVersion(feature.Blob, req.Blobs.TryGetValue(feature.Blob, out var text) ? text : null, feature.SourcePath);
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
            Bbox = min is { } mn && max is { } mx ? new BBox { Min = mn, Max = mx } : null,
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
