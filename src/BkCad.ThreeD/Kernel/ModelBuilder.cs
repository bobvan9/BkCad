// Ported from reference/everything/src/parametric/src/kernel/build.ts (AGPL-3.0-only).
// Body assembly. Imported bodies are applied in order to a single body; each
// step is cached under a key chained from all previous features, so a rebuild
// that changes nothing before step k reuses steps k and on.
//
// Topological naming: faces of the new body inherit names from faces of the
// previous body (or of the imported tool) lying on the same surface. Edges are
// named by the pair of faces they separate. Faces and edges carry the name of
// the import that brought them in, so picking survives rebuilds.

using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using BkCad.ThreeD.Formats.Stl;
using BkCad.ThreeD.Model;
using OCC.Core.BRepGProp;
using OCC.Core.GProp;
using OCC.Core.gp;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.ThreeD.Kernel;

public sealed class NamedFace
{
    public Sh Shape { get; set; } = null!;
    public string Name { get; set; } = "";
    public SurfDesc Desc { get; set; } = new();
    public string Feature { get; set; } = "";
    /// <summary>File-supplied sRGB color (RGBA, alpha 255) overriding the model color; null keeps the model color.</summary>
    public byte[]? Color { get; set; }
}

public sealed class NamedEdge
{
    public Sh Shape { get; set; } = null!;
    public string Name { get; set; } = "";
    public EdgeDesc Desc { get; set; } = new();
    public List<int> Faces { get; set; } = new();
}

public sealed class BuildState
{
    public Sh? Body { get; set; }
    public List<NamedFace> Faces { get; set; } = new();
    public List<NamedEdge>? Edges { get; set; }
    /// <summary>Triangle mesh body of an STL import; it replaces the B-rep body.</summary>
    public StlMesh? MeshBody { get; set; }
    public string MeshFeatureId { get; set; } = "";
}

public sealed class Step
{
    public string Key { get; set; } = "";
    public BuildState State { get; set; } = new();
    public FeatureStatus Status { get; set; } = new();
}

public sealed class CurrentShapesData
{
    public Sh? Body { get; set; }
    public List<(Sh Shape, SurfDesc Desc)> Faces { get; set; } = new();
    public List<Sh> Edges { get; set; } = new();
}

public sealed partial class ModelBuilder
{
    internal sealed class MeshCache
    {
        public MeshData? Mesh;
        public List<FaceInfo> Faces = new();
        public List<EdgeInfo> Edges = new();
    }

    internal sealed class MeshKey
    {
        public Sh? Body;
        public StlMesh? MeshBody;
        public List<NamedFace>? Faces;
        public double Quality;
    }

    private sealed class ImportVersionEntry
    {
        public string? Text;
        public string? SourcePath;
        public int Version;
    }

    public const string DefaultNoGain = "The imported body adds no material: it lies inside the part.";

    /// <summary>Surface types that sameSurface compares exactly.</summary>
    private static readonly HashSet<string> ExactSurfaces = new() { "plane", "cylinder", "sphere" };

    private List<Step> steps = new();
    private BuildState current = EmptyState();
    private MeshKey? meshKey;
    private MeshCache? meshCache;

    private readonly Dictionary<Sh, BBox?> boxes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Sh, double> volumes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, Sh> importCache = new();
    private readonly Dictionary<string, StlMesh> meshImports = new();
    private readonly Dictionary<string, ImportVersionEntry> importVersions = new();
    private int importSerial;

    /// <summary>Non-fatal message for the feature being built.</summary>
    internal string? warning;

    private static BuildState EmptyState() => new();

    private static BuildState CloneState(BuildState s) => new()
    {
        Body = s.Body,
        Faces = s.Faces,
        Edges = s.Edges,
        MeshBody = s.MeshBody,
        MeshFeatureId = s.MeshFeatureId,
    };

    public BuildState Current => current;

    /// <summary>Makes the geometry of another builder's latest build this builder's current state.</summary>
    public void AdoptState(BuildState source)
    {
        current = new BuildState
        {
            Body = source.Body,
            Faces = source.Faces,
            Edges = source.Edges,
            MeshBody = source.MeshBody,
            MeshFeatureId = source.MeshFeatureId,
        };
    }

    /// <summary>Imported shapes currently held by this builder (for the import-cache tests).</summary>
    internal int ImportCacheSize => importCache.Count;

    public void Reset()
    {
        steps = new List<Step>();
        current = EmptyState();
        warning = null;
        meshKey = null;
        meshCache = null;
        lock (boxes) boxes.Clear();
        lock (volumes) volumes.Clear();
        importCache.Clear();
        meshImports.Clear();
        importVersions.Clear();
        importSerial = 0;
        ResetAssemblyCache();
    }

    /// <summary>
    /// What a feature's geometry depends on, for the step cache key. Its name
    /// does not change the geometry, so renaming must not rebuild anything after it.
    /// </summary>
    private static string StepText(Feature f)
    {
        var node = JsonNode.Parse(ThreeDJson.Serialize(f))!.AsObject();
        node.Remove("name");
        return node.ToJsonString(ThreeDJson.Options);
    }

    /// <summary>Bounding box of a shape, computed once per shape.</summary>
    internal BBox? BoxOf(Sh shape)
    {
        lock (boxes)
        {
            if (boxes.TryGetValue(shape, out var b)) return b;
            var r = Occ.Bbox(shape);
            b = r is { } v ? new BBox { Min = v.Min, Max = v.Max } : null;
            boxes[shape] = b;
            return b;
        }
    }

    /// <summary>Volume of a body, computed once per shape (each body is compared with the next one).</summary>
    private double VolumeOfBody(Sh shape)
    {
        lock (volumes)
        {
            if (!volumes.TryGetValue(shape, out var v))
            {
                v = Occ.VolumeOf(shape);
                volumes[shape] = v;
            }
            return v;
        }
    }

    /// <summary>53-bit FNV-1a style hash of a string, as base36.</summary>
    public static string HashString(string s, int seed = 0)
    {
        unchecked
        {
            const int P1 = 16777619;
            const int P2 = (int)2246822507u;
            const int P3 = (int)3266489909u;
            var h1 = (int)0x811c9dc5 ^ seed;
            var h2 = (int)0x1b873593 ^ seed;
            foreach (var ch in s)
            {
                var c = (int)ch;
                h1 = (h1 ^ c) * P1;
                h2 = (h2 ^ c) * P2;
            }
            h1 = ((h1 ^ (int)((uint)h1 >> 15)) * P2) ^ ((h2 ^ (int)((uint)h2 >> 15)) * P3);
            h2 = ((h2 ^ (int)((uint)h2 >> 15)) * P2) ^ ((h1 ^ (int)((uint)h1 >> 15)) * P3);
            var value = 4294967296L * (2097151 & h2) + (long)(uint)h1;
            if (value == 0) return "0";
            var digits = new List<char>();
            while (value > 0)
            {
                var d = (int)(value % 36);
                digits.Add((char)(d < 10 ? '0' + d : 'a' + d - 10));
                value /= 36;
            }
            digits.Reverse();
            return new string(digits.ToArray());
        }
    }

    public BuildResult Build(BuildRequest req, CancellationToken cancel = default)
    {
        var t0 = Stopwatch.GetTimestamp();
        cancel.ThrowIfCancellationRequested();
        var state = EmptyState();
        var chain = "root";
        var status = new List<FeatureStatus>();
        for (var i = 0; i < req.Features.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var f = req.Features[i];
            var imported = f is ImportFeature imp
                ? ":" + ImportVersion(imp.Blob, req.Blobs.TryGetValue(imp.Blob, out var blobText) ? blobText : null, imp.SourcePath)
                : "";
            var key = HashString(chain + (char)0 + StepText(f) + imported);
            if (i < steps.Count && steps[i].Key == key)
            {
                state = steps[i].State;
                status.Add(steps[i].Status);
                chain = key;
                continue;
            }
            if (steps.Count > i) steps.RemoveRange(i, steps.Count - i);
            var next = CloneState(state);
            var st = new FeatureStatus { Id = f.Id, Ok = true };
            try
            {
                warning = null;
                Apply(f, next, req, cancel);
                if (warning != null) st.Warning = warning;
            }
            catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
            {
                st = new FeatureStatus { Id = f.Id, Ok = false, Error = ErrorText(e) };
                // Keep previous geometry.
                next.Body = state.Body;
                next.Faces = state.Faces;
                next.Edges = state.Edges;
                next.MeshBody = state.MeshBody;
                next.MeshFeatureId = state.MeshFeatureId;
            }
            steps.Add(new Step { Key = key, State = next, Status = st });
            state = next;
            status.Add(st);
            chain = key;
        }
        cancel.ThrowIfCancellationRequested();
        current = state;
        // Imported shapes of parts no longer open (their file data is gone from
        // the request) would otherwise be kept for the life of the builder.
        var referenced = req.Features.OfType<ImportFeature>().Select(f => f.Blob).ToHashSet();
        foreach (var blob in importCache.Keys.ToList())
            if (!req.Blobs.ContainsKey(blob) && !referenced.Contains(blob)) importCache.Remove(blob);
        foreach (var blob in meshImports.Keys.ToList())
            if (!req.Blobs.ContainsKey(blob) && !referenced.Contains(blob)) meshImports.Remove(blob);
        if (importVersions.Count > 0)
        {
            foreach (var blob in importVersions.Keys.ToList())
                if (!req.Blobs.ContainsKey(blob) && !referenced.Contains(blob)) importVersions.Remove(blob);
        }

        var k = meshKey;
        if (k is null || !ReferenceEquals(k.Body, state.Body) || !ReferenceEquals(k.MeshBody, state.MeshBody) || !ReferenceEquals(k.Faces, state.Faces)
            || (state.MeshBody == null && k.Quality != req.Quality) || meshCache is null)
        {
            meshCache = MeshState(state, req.Quality, true, cancel);
            meshKey = new MeshKey { Body = state.Body, MeshBody = state.MeshBody, Faces = state.Faces, Quality = req.Quality };
        }
        cancel.ThrowIfCancellationRequested();
        return new BuildResult
        {
            Mesh = meshCache.Mesh,
            Faces = meshCache.Faces,
            Edges = meshCache.Edges,
            Status = status,
            Bbox = state.Body != null ? BoxOf(state.Body) : state.MeshBody?.Bbox,
            MeshOnly = state.MeshBody != null,
            Ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency,
        };
    }

    // ---- feature dispatch ----

    private void Apply(Feature f, BuildState st, BuildRequest req, CancellationToken cancel = default)
    {
        if (f is ImportFeature im)
        {
            ApplyImport(im, st, req, cancel);
            return;
        }
        throw new FeatureError($"Unsupported feature type: {JsonUtil.EnumName(f.Type)}");
    }

    private void ApplyImport(ImportFeature f, BuildState st, BuildRequest req, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        ImportVersion(f.Blob, req.Blobs.TryGetValue(f.Blob, out var blobText) ? blobText : null, f.SourcePath);
        if (f.Format == "stl")
        {
            if (st.Body != null || st.MeshBody != null) throw new FeatureError("A mesh body cannot be combined with another body.");
            if (!meshImports.TryGetValue(f.Blob, out var mesh))
            {
                if (!req.Blobs.TryGetValue(f.Blob, out var text) || string.IsNullOrEmpty(text)) throw new FeatureError("The imported file data is missing");
                mesh = StlMesh.Decode(text);
                meshImports[f.Blob] = mesh;
            }
            var scale = PartTransform.ScaleOf(f);
            if (f.Rotation != null || f.Offset != null || !PartTransform.IsUnitScale(scale))
            {
                var rot = f.Rotation ?? Quat.Identity;
                var off = f.Offset ?? Vec3.Zero;
                var verts = new Vec3[mesh.Vertices.Length];
                for (var i = 0; i < verts.Length; i++) verts[i] = Vec.QRotate(rot, mesh.Vertices[i]) * scale + off;
                mesh = StlMesh.Prepare(verts, mesh.Triangles);
            }
            st.Body = null;
            st.Faces = new List<NamedFace>();
            st.Edges = new List<NamedEdge>();
            st.MeshBody = mesh;
            st.MeshFeatureId = f.Id;
            return;
        }
        if (!importCache.TryGetValue(f.Blob, out var shape))
        {
            var hasText = req.Blobs.TryGetValue(f.Blob, out var text) && !string.IsNullOrEmpty(text);
            if (req.Prepared != null && req.Prepared.TryGetValue(f.Blob, out var handed) && handed is { } && !handed.IsNull())
            {
                shape = handed;
            }
            else if (f.Format == "brep")
            {
                if (!hasText) throw new FeatureError("The imported file data is missing");
                shape = ReadBrepCached(text!, cancel);
            }
            else if (hasText)
            {
                shape = ReadStepCached(text!, null, null, cancel);
            }
            else if (!string.IsNullOrEmpty(f.SourcePath))
            {
                if (!File.Exists(f.SourcePath)) throw new FeatureError("The source STEP file is no longer available");
                shape = ReadStepCached(null, f.SourcePath, null, cancel);
            }
            else
            {
                throw new FeatureError("The imported file data is missing");
            }
            importCache[f.Blob] = shape;
        }
        var importScale = PartTransform.ScaleOf(f);
        if (f.Rotation != null || f.Offset != null || !PartTransform.IsUnitScale(importScale))
            shape = Occ.Transform(shape, f.Rotation ?? Quat.Identity, f.Offset ?? Vec3.Zero, importScale);
        var named = NameTool(f.Id, shape, (_d, k, _s) => $"i{k}", cancel);
        ApplyTool(f.Id, st, shape, named, cancel: cancel);
    }

    private double Tol(BuildState st)
    {
        if (st.Body is null) return 1e-6;
        var b = BoxOf(st.Body);
        return b != null ? Math.Max(1e-7, Vec.Dist(b.Min, b.Max) * 1e-7) : 1e-6;
    }

    public List<NamedEdge> EdgesOf(BuildState st, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (st.Edges != null) return st.Edges;
        if (st.Body is null) return st.Edges = new List<NamedEdge>();
        var edges = Occ.SubShapes(st.Body, TopoKind.edge);
        var index = new Occ.ShapeIndex(edges);
        var adj = new List<int>[edges.Count];
        for (var i = 0; i < edges.Count; i++) adj[i] = new List<int>();
        for (var fi = 0; fi < st.Faces.Count; fi++)
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var e in Occ.SubShapes(st.Faces[fi].Shape, TopoKind.edge))
            {
                var j = index.Find(e);
                if (j >= 0 && !adj[j].Contains(fi)) adj[j].Add(fi);
            }
        }
        var named = new List<NamedEdge>();
        for (var i = 0; i < edges.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var desc = Occ.DescribeEdge(edges[i]);
            var names = adj[i].Select(fi => st.Faces[fi].Name).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            named.Add(new NamedEdge { Shape = edges[i], Desc = desc, Faces = adj[i], Name = names.Count > 0 ? string.Join("|", names) : "free" });
        }
        // Disambiguate edges sharing the same pair of faces by position.
        var groups = new Dictionary<string, List<int>>();
        for (var i = 0; i < named.Count; i++)
        {
            if (groups.TryGetValue(named[i].Name, out var g)) g.Add(i);
            else groups[named[i].Name] = new List<int> { i };
        }
        foreach (var ids0 in groups.Values)
        {
            if (ids0.Count < 2) continue;
            var ids = ids0.OrderBy(x => x, Comparer<int>.Create((a, b) => CmpVec(named[a].Desc.Mid, named[b].Desc.Mid))).ToList();
            for (var k = 0; k < ids.Count; k++) named[ids[k]].Name += "#" + k;
        }
        return st.Edges = named;
    }

    // ---- naming ----

    /// <summary>Names the faces of a body after the faces of the previous body or of the tool they lie on.</summary>
    private List<NamedFace> NameFaces(string featId, Sh body, BuildState st, List<NamedFace> tool, Func<SurfDesc, int, string>? fallback = null, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        var tol = Math.Max(Tol(st), 1e-6);
        var prev = st.Faces;
        static double Score(SurfDesc d, NamedFace c) => Vec.Dist(d.Center, c.Desc.Center) / Math.Sqrt(Math.Max(c.Desc.Area, 1e-12));
        // Faces without an exact descriptor are compared by centre, which moves
        // when a later operation trims them: then their surface tells.
        var surfaces = new Occ.SurfaceCache();
        bool Same(Sh shape, SurfDesc d, NamedFace c) =>
            Occ.SameSurface(d, c.Desc, tol) || (!ExactSurfaces.Contains(d.Type) && d.Type == c.Desc.Type && Occ.SharesSurface(shape, c.Shape, surfaces));
        var k = 0;
        var output = new List<NamedFace>();
        foreach (var shape in Occ.SubShapes(body, TopoKind.face))
        {
            cancel.ThrowIfCancellationRequested();
            var desc = Occ.DescribeFace(shape);
            NamedFace? best = null;
            var bestS = double.PositiveInfinity;
            foreach (var c in prev)
            {
                if (!Same(shape, desc, c)) continue;
                var s = Score(desc, c);
                if (s < bestS) { bestS = s; best = c; }
            }
            if (best is null)
            {
                foreach (var c in tool)
                {
                    if (!Same(shape, desc, c)) continue;
                    var s = Score(desc, c);
                    if (s < bestS) { bestS = s; best = c; }
                }
            }
            if (best != null) output.Add(new NamedFace { Shape = shape, Desc = desc, Name = best.Name, Feature = best.Feature });
            else
            {
                var name = fallback != null ? fallback(desc, k) : $"{featId}:n{k}";
                k++;
                output.Add(new NamedFace { Shape = shape, Desc = desc, Name = name, Feature = featId });
            }
        }
        return output;
    }

    private List<NamedFace> NameTool(string featId, Sh tool, Func<SurfDesc, int, Sh, string> classify, CancellationToken cancel = default)
    {
        var shapes = Occ.SubShapes(tool, TopoKind.face);
        var descs = DescribeFaces(shapes, cancel);
        var output = new List<NamedFace>(shapes.Count);
        for (var k = 0; k < shapes.Count; k++)
        {
            cancel.ThrowIfCancellationRequested();
            output.Add(new NamedFace { Shape = shapes[k], Desc = descs[k], Name = $"{featId}:{classify(descs[k], k, shapes[k])}", Feature = featId });
        }
        return output;
    }

    /// <summary>Describes each face; plenty of faces are described on all cores.</summary>
    private static SurfDesc[] DescribeFaces(List<Sh> shapes, CancellationToken cancel = default)
    {
        var descs = new SurfDesc[shapes.Count];
        if (shapes.Count >= 16)
        {
            Occ.ForAll(shapes.Count, i => descs[i] = Occ.DescribeFace(shapes[i]), cancel);
            return descs;
        }
        for (var i = 0; i < shapes.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            descs[i] = Occ.DescribeFace(shapes[i]);
        }
        return descs;
    }

    /// <summary>Combines an imported body with the part and renames faces.</summary>
    private void ApplyTool(string featId, BuildState st, Sh tool, List<NamedFace> toolFaces, string noGain = DefaultNoGain, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (st.Body == null)
        {
            // The first body is the tool itself: its faces are already named and described.
            st.Body = tool;
            st.Faces = toolFaces;
            st.Edges = null;
            return;
        }
        var body = Occ.Fuse(st.Body, tool);
        // An imported body wholly inside the part changed nothing, without a word.
        var v0 = VolumeOfBody(st.Body);
        if (v0 > 0 && VolumeOfBody(body) <= v0 * (1 + 1e-9)) warning = noGain;
        st.Faces = NameFaces(featId, body, st, toolFaces, cancel: cancel);
        st.Body = body;
        st.Edges = null;
    }

    // ---- output ----

    /// <summary>Finest image-quality level (tightest tessellation).</summary>
    public const int MaxQuality = 2;

    private static readonly double[] TolFactors = { 0.0012, 0.0004, 0.00012 };
    private static readonly double[] Angles = { 0.35, 0.18, 0.08 };

    /// <summary>Chord tolerance in world units on a part whose bounding box has this diagonal.</summary>
    public static double MeshTolerance(double diagonal, double quality)
    {
        var q = Math.Max(0, Math.Min(MaxQuality, quality));
        return Math.Max(diagonal * TolFactors[(int)q], 1e-4);
    }

    /// <summary>True when the view is close enough for the chord tolerance at this quality to show as facets.</summary>
    public static bool NeedsFinerMesh(double pixelSize, double diagonal, double quality)
    {
        if (quality >= MaxQuality || !(pixelSize > 0) || !(diagonal > 0)) return false;
        return pixelSize < MeshTolerance(diagonal, quality);
    }

    private (double Tol, double Ang) MeshParams(Sh shape, double quality)
    {
        var b = BoxOf(shape);
        var diag = b != null ? Vec.Dist(b.Min, b.Max) : 1;
        var q = (int)Math.Max(0, Math.Min(MaxQuality, quality));
        return (MeshTolerance(diag, quality), Angles[q]);
    }

    private static int PickClaimed(List<int> cands, HashSet<int> claimed, int fallback)
    {
        foreach (var c in cands) if (!claimed.Contains(c)) return c;
        if (cands.Count > 0) return cands[0];
        return fallback;
    }

    private MeshCache MeshState(BuildState st, double quality, bool ensureMesh = true, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (st.MeshBody != null)
        {
            var mesh = st.MeshBody.BuildRenderMesh(st.MeshFeatureId, out var meshFaces, out var meshEdges);
            return new MeshCache { Mesh = mesh, Faces = meshFaces, Edges = meshEdges };
        }
        if (st.Body is null) return new MeshCache { Mesh = null, Faces = new List<FaceInfo>(), Edges = new List<EdgeInfo>() };
        var (tol, ang) = MeshParams(st.Body, quality);
        var m = Occ.MeshShape(st.Body, tol, ang, ensureMesh, cancel);
        var faceIndex = new Occ.ShapeIndex(st.Faces.Select(f => f.Shape).ToList());
        var vertexFace = new float[m.Positions.Length / 3];
        var claimed = new HashSet<int>();
        for (var g = 0; g + 2 < m.FaceGroups.Length; g += 3)
        {
            cancel.ThrowIfCancellationRequested();
            var start = m.FaceGroups[g];
            var count = m.FaceGroups[g + 1];
            var hash = m.FaceGroups[g + 2];
            var cands = faceIndex.FindHash(hash);
            var fi = PickClaimed(cands, claimed, 0);
            claimed.Add(fi);
            for (var t = start; t < start + count; t++) vertexFace[m.Indices[t]] = fi;
        }
        var edges = EdgesOf(st, cancel);
        var edgeIndex = new Occ.ShapeIndex(edges.Select(e => e.Shape).ToList());
        var em = Occ.MeshEdgesOf(st.Body, tol, ang, cancel);
        // Seam edges (a periodic face meeting itself) are not drawn.
        var periodic = new HashSet<string> { "cylinder", "cone", "sphere", "torus", "revolution" };
        bool IsSeam(int ei)
        {
            if (ei < 0 || ei >= edges.Count) return false;
            var e = edges[ei];
            return e.Faces.Count == 1 && e.Faces[0] >= 0 && e.Faces[0] < st.Faces.Count && periodic.Contains(st.Faces[e.Faces[0]].Desc.Type);
        }
        var keptLines = new List<float>();
        var keptIds = new List<float>();
        var claimedE = new HashSet<int>();
        for (var g = 0; g + 2 < em.Groups.Length; g += 3)
        {
            cancel.ThrowIfCancellationRequested();
            var start = em.Groups[g];
            var count = em.Groups[g + 1];
            var hash = em.Groups[g + 2];
            var cands = edgeIndex.FindHash(hash);
            var ei = PickClaimed(cands, claimedE, 0);
            claimedE.Add(ei);
            if (IsSeam(ei)) continue;
            for (var k = start; k < start + count; k++)
            {
                keptLines.Add(em.Lines[k * 3]);
                keptLines.Add(em.Lines[k * 3 + 1]);
                keptLines.Add(em.Lines[k * 3 + 2]);
                keptIds.Add(ei);
            }
        }
        var verts = Occ.SubShapes(st.Body, TopoKind.vertex).Select(Occ.VertexPoint).ToList();
        var vertices = new float[verts.Count * 3];
        for (var i = 0; i < verts.Count; i++)
        {
            vertices[i * 3] = (float)verts[i].X;
            vertices[i * 3 + 1] = (float)verts[i].Y;
            vertices[i * 3 + 2] = (float)verts[i].Z;
        }
        var edgePull = new float[edges.Count];
        for (var i = 0; i < edges.Count; i++)
        {
            var e = edges[i];
            // Only a straight edge between planar faces is drawn exactly; a curved edge or a curved
            // face carries tessellation error and needs the chord tolerance pull.
            var exact = e.Desc.Type == "line";
            if (exact)
            {
                foreach (var fi in e.Faces)
                {
                    if (fi < 0 || fi >= st.Faces.Count) { exact = false; break; }
                    var d = st.Faces[fi].Desc;
                    if (d.Type != "plane" && !d.Planar) { exact = false; break; }
                }
            }
            edgePull[i] = exact ? 0f : (float)tol;
        }
        return DescribeMesh(st, new MeshData
        {
            Positions = m.Positions,
            Normals = m.Normals,
            Indices = m.Indices,
            VertexFace = vertexFace,
            EdgePositions = keptLines.ToArray(),
            EdgeIds = keptIds.ToArray(),
            Vertices = vertices,
            ChordTolerance = tol,
            EdgePull = edgePull,
        }, edges);
    }

    private static MeshCache DescribeMesh(BuildState st, MeshData mesh, List<NamedEdge> edges)
    {
        var faces = new List<FaceInfo>(st.Faces.Count);
        foreach (var f in st.Faces)
        {
            var d = f.Desc;
            var info = new FaceInfo { Name = f.Name, Type = d.Type, Center = d.Center, Area = d.Area, Feature = f.Feature, Color = f.Color };
            if (d.Type == "plane" || d.Planar) { info.Normal = d.D; info.Frame = Occ.PlanarFaceFrame(d); }
            if (d.Type == "cylinder" || d.Type == "sphere") { info.Axis = new AxisInfo { P = d.P, D = d.D }; info.Radius = d.R; }
            faces.Add(info);
        }
        var edgeInfos = edges.Select(e => new EdgeInfo
        {
            Name = e.Name,
            Type = e.Desc.Type,
            A = e.Desc.A,
            B = e.Desc.B,
            Mid = e.Desc.Mid,
            Length = e.Desc.Length,
            Faces = e.Faces,
            Dir = e.Desc.Dir,
            Center = e.Desc.Center,
            Axis = e.Desc.Axis,
            Radius = e.Desc.Radius,
        }).ToList();
        return new MeshCache
        {
            Mesh = mesh,
            Faces = faces,
            Edges = edgeInfos,
        };
    }

    // ---- evaluation ----

    public MassProperties? MassProperties()
    {
        if (current.MeshBody != null) return current.MeshBody.MassProperties();
        var body = current.Body;
        if (body is null) return null;
        var props = new GProp_GProps();
        var sprops = new GProp_GProps();
        BRepGProp.VolumeProperties(body, props, true, false, false);
        BRepGProp.SurfaceProperties(body, sprops, true, false);
        var center = Occ.Xyz(props.CentreOfMass());
        double Moment(Vec3 d)
        {
            var gp = Occ.Pnt(center);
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
        var inertia = new[] { ixx, ixy, ixz, ixy, iyy, iyz, ixz, iyz, izz };
        var volume = props.Mass();
        var b = BoxOf(body);
        var solid = volume > Math.Pow(b != null ? Vec.Dist(b.Min, b.Max) : 1, 3) * 1e-12;
        return new MassProperties
        {
            Solid = solid,
            Volume = volume,
            Area = sprops.Mass(),
            Center = center,
            Inertia = inertia,
            Principal = EigenSym3(inertia),
        };
    }

    public MeasureResult Measure(MeasureTarget a, MeasureTarget b)
    {
        if (current.MeshBody != null) return current.MeshBody.Measure(a, b);
        Sh ShapeOf(MeasureTarget t)
        {
            if (t.Kind == "vertex") return Occ.MakeVertex(t.P);
            if (t.Kind == "face")
            {
                var f = t.Index >= 0 && t.Index < current.Faces.Count ? current.Faces[t.Index].Shape : null;
                if (f == null) throw new FeatureError("Face not found");
                return f;
            }
            var edges = EdgesOf(current);
            if (t.Index < 0 || t.Index >= edges.Count) throw new FeatureError("Edge not found");
            return edges[t.Index].Shape;
        }
        var s1 = ShapeOf(a);
        var s2 = ShapeOf(b);
        var r = Occ.DistShapeShape(s1, s2);
        return new MeasureResult { Distance = r.Distance, P1 = r.P1, P2 = r.P2 };
    }

    /// <summary>A STEP file of the current body; its product (what other CAD systems list the body as) is named `name`.</summary>
    public byte[] ExportStep(string? name = null)
    {
        if (current.MeshBody != null) throw new FeatureError("Mesh parts cannot be exported as STEP or IGES.");
        var body = current.Body;
        if (body is null) throw new FeatureError("There is no geometry to export");
        return Occ.WriteStepShape(body, name);
    }

    /// <summary>An IGES file of the current body, named `name`.</summary>
    public byte[] ExportIges(string? name = null)
    {
        if (current.MeshBody != null) throw new FeatureError("Mesh parts cannot be exported as STEP or IGES.");
        var body = current.Body;
        if (body is null) throw new FeatureError("There is no geometry to export");
        return Iges.Export(new List<IgesExportItem> { new() { Shape = body } }, name ?? "Part");
    }

    public byte[] ExportStl(double quality)
    {
        if (current.MeshBody != null) return current.MeshBody.ExportStl();
        var body = current.Body;
        if (body is null) throw new FeatureError("There is no geometry to export");
        var (tol, ang) = MeshParams(body, Math.Max(1, quality));
        var m = Occ.MeshShape(body, tol * 0.5, ang * 0.5);
        var tris = m.Indices.Length / 3;
        var buf = new byte[84 + tris * 50];
        var header = Encoding.ASCII.GetBytes("3D binary STL");
        Array.Copy(header, 0, buf, 0, header.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(80), (uint)tris);
        var o = 84;
        var P = m.Positions;
        for (var t = 0; t < tris; t++)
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
        return buf;
    }

    public bool HasBody => current.Body != null || current.MeshBody != null;

    public int FaceCount() => current.Faces.Count;

    public List<string> FaceNames() => current.Faces.Select(f => f.Name).ToList();

    public List<string> EdgeNames() => EdgesOf(current).Select(e => e.Name).ToList();

    public CurrentShapesData CurrentShapes()
    {
        var st = current;
        return new CurrentShapesData
        {
            Body = st.Body,
            Faces = st.Faces.Select(f => (f.Shape, f.Desc)).ToList(),
            Edges = st.Body != null ? EdgesOf(st).Select(e => e.Shape).ToList() : new List<Sh>(),
        };
    }

    /// <summary>Hash of the body's topology (for tests).</summary>
    public int TopologyHash() => current.Body != null ? Occ.HashOf(current.Body) : 0;

    // ---- imports ----

    /// <summary>A file key is local to its document; another part may reuse it for other data.</summary>
    private int ImportVersion(string blob, string? text, string? sourcePath = null)
    {
        if (importVersions.TryGetValue(blob, out var previous) && previous.Text == text
            && string.Equals(previous.SourcePath, sourcePath, StringComparison.OrdinalIgnoreCase)) return previous.Version;
        var version = ++importSerial;
        importVersions[blob] = new ImportVersionEntry { Text = text, SourcePath = sourcePath, Version = version };
        importCache.Remove(blob);
        meshImports.Remove(blob);
        return version;
    }

    private const long CacheMaxEntryBytes = 16_000_000;
    private const long CacheMaxTotalBytes = 48_000_000;

    private static void EvictCache<T>(Dictionary<string, (T Value, long Cost)> cache, LinkedList<string> order, ref long total)
    {
        while (order.Count > 3 || (total > CacheMaxTotalBytes && order.Count > 1))
        {
            var oldest = order.First!.Value;
            order.RemoveFirst();
            if (cache.Remove(oldest, out var removed)) total -= removed.Cost;
        }
    }

    /// <summary>
    /// Recently read STEP files by content. Checking an import reads the file,
    /// and the build that follows reuses that shape instead of reading it again
    /// (seconds for a large file). Oversized shapes are not retained here.
    /// </summary>
    private static readonly Dictionary<string, (Sh Shape, long Cost)> StepCache = new();
    private static readonly LinkedList<string> StepOrder = new();
    private static readonly object StepCacheLock = new();

    private static string StepCacheKey(string? text, string? sourcePath)
    {
        if (!string.IsNullOrEmpty(text)) return HashString(text) + ":" + text.Length;
        var info = new FileInfo(sourcePath!);
        var stamp = info.Exists ? info.LastWriteTimeUtc.Ticks : 0;
        var len = info.Exists ? info.Length : 0;
        return "f:" + sourcePath!.ToUpperInvariant() + ":" + len + ":" + stamp;
    }

    public static Sh ReadStepCached(string? text, string? sourcePath = null, Action<double>? progress = null,
        CancellationToken cancel = default, Action<ReadStage, double>? stagedProgress = null)
    {
        cancel.ThrowIfCancellationRequested();
        var hasText = !string.IsNullOrEmpty(text);
        if (!hasText && string.IsNullOrWhiteSpace(sourcePath)) throw new FeatureError("The imported file data is missing");
        var key = StepCacheKey(text, sourcePath);
        long cost;
        if (hasText) cost = (long)text!.Length * 2;
        else
        {
            try { cost = new FileInfo(sourcePath!).Length; }
            catch (Exception e) when (e is not OutOfMemoryException) { cost = CacheMaxEntryBytes + 1; }
        }
        lock (StepCacheLock)
        {
            if (StepCache.TryGetValue(key, out var hit))
            {
                cancel.ThrowIfCancellationRequested();
                StepOrder.Remove(key);
                StepOrder.AddLast(key);
                return hit.Shape;
            }
            var shape = sourcePath != null
                ? Occ.ReadStepFile(sourcePath, progress, cancel, stagedProgress)
                : Occ.ReadStep(text!, progress, cancel, stagedProgress);
            shape = Occ.Repair(shape, cancel).Shape;
            cancel.ThrowIfCancellationRequested();
            if (cost <= CacheMaxEntryBytes)
            {
                StepCache[key] = (shape, cost);
                StepOrder.AddLast(key);
                var total = 0L;
                foreach (var entry in StepCache.Values) total += entry.Cost;
                EvictCache(StepCache, StepOrder, ref total);
            }
            return shape;
        }
    }

    /// <summary>
    /// Null when the STEP text reads into geometry, else a readable error.
    /// <paramref name="sourcePath"/> may name the file the text was decoded from
    /// (or the file to read when the text is not loaded), which the shape is then read
    /// out of directly. <paramref name="progress"/> receives OCCT's overall transfer
    /// position (0..1) while the file is read.
    /// </summary>
    public static string? CheckStep(string? text, string? sourcePath = null, Action<double>? progress = null,
        CancellationToken cancel = default, Action<ReadStage, double>? stagedProgress = null)
    {
        try
        {
            ReadStepCached(text, sourcePath, progress, cancel, stagedProgress);
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (OutOfMemoryException)
        {
            throw;
        }
        catch (Exception e)
        {
            return ErrorText(e);
        }
    }

    /// <summary>Reads a STEP import for a check and returns the shape for a following build; throws on failure.</summary>
    public static Sh CheckStepShape(string? text, string? sourcePath = null, Action<double>? progress = null,
        CancellationToken cancel = default, Action<ReadStage, double>? stagedProgress = null) =>
        ReadStepCached(text, sourcePath, progress, cancel, stagedProgress);

    private static readonly Dictionary<string, (Sh Shape, long Cost)> BrepCache = new();
    private static readonly LinkedList<string> BrepOrder = new();
    private static readonly object BrepCacheLock = new();

    public static Sh ReadBrepCached(string text, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        var key = HashString(text) + ":" + text.Length;
        var cost = (long)text.Length * 2;
        lock (BrepCacheLock)
        {
            if (BrepCache.TryGetValue(key, out var hit))
            {
                cancel.ThrowIfCancellationRequested();
                BrepOrder.Remove(key);
                BrepOrder.AddLast(key);
                return hit.Shape;
            }
            var shape = Occ.ReadBrep(text);
            shape = Occ.Repair(shape, cancel).Shape;
            cancel.ThrowIfCancellationRequested();
            if (cost <= CacheMaxEntryBytes)
            {
                BrepCache[key] = (shape, cost);
                BrepOrder.AddLast(key);
                var total = 0L;
                foreach (var entry in BrepCache.Values) total += entry.Cost;
                EvictCache(BrepCache, BrepOrder, ref total);
            }
            return shape;
        }
    }

    /// <summary>Null when the BREP text reads into geometry, else a readable error.</summary>
    public static string? CheckBrep(string text, CancellationToken cancel = default)
    {
        try
        {
            ReadBrepCached(text, cancel);
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (OutOfMemoryException)
        {
            throw;
        }
        catch (Exception e)
        {
            return ErrorText(e);
        }
    }

    /// <summary>Drops the kernel shapes cached for a closed document's imports, so they can be collected.</summary>
    public static void ReleaseReadCache(PartDocument doc)
    {
        foreach (var f in doc.Features.OfType<ImportFeature>())
        {
            if (f.Format == "stl") continue;
            if (f.Format == "brep")
            {
                if (!string.IsNullOrEmpty(f.Blob) && doc.Blobs.TryGetValue(f.Blob, out var brep) && !string.IsNullOrEmpty(brep))
                    ForgetBrepCache(HashString(brep) + ":" + brep.Length);
                continue;
            }
            if (!string.IsNullOrEmpty(f.Blob) && doc.Blobs.TryGetValue(f.Blob, out var text) && !string.IsNullOrEmpty(text))
                ForgetStepCache(HashString(text) + ":" + text.Length);
            if (!string.IsNullOrEmpty(f.SourcePath)) ForgetStepSourceCache(f.SourcePath);
        }
    }

    private static void ForgetStepCache(string key)
    {
        if (!Monitor.TryEnter(StepCacheLock))
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                lock (StepCacheLock) RemoveStepCacheKey(key);
            });
            return;
        }
        try { RemoveStepCacheKey(key); }
        finally { Monitor.Exit(StepCacheLock); }
    }

    private static void RemoveStepCacheKey(string key)
    {
        if (StepCache.Remove(key)) StepOrder.Remove(key);
    }

    private static void ForgetStepSourceCache(string sourcePath)
    {
        var prefix = "f:" + sourcePath.ToUpperInvariant() + ":";
        if (!Monitor.TryEnter(StepCacheLock))
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                lock (StepCacheLock) RemoveStepCachePrefix(prefix);
            });
            return;
        }
        try { RemoveStepCachePrefix(prefix); }
        finally { Monitor.Exit(StepCacheLock); }
    }

    private static void RemoveStepCachePrefix(string prefix)
    {
        foreach (var key in StepCache.Keys.ToList())
        {
            if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            StepCache.Remove(key);
            StepOrder.Remove(key);
        }
    }

    private static void ForgetBrepCache(string key)
    {
        if (!Monitor.TryEnter(BrepCacheLock))
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                lock (BrepCacheLock) RemoveBrepCacheKey(key);
            });
            return;
        }
        try { RemoveBrepCacheKey(key); }
        finally { Monitor.Exit(BrepCacheLock); }
    }

    private static void RemoveBrepCacheKey(string key)
    {
        if (BrepCache.Remove(key)) BrepOrder.Remove(key);
    }

    public static string ErrorText(Exception e)
    {
        if (e is FeatureError) return e.Message;
        return !string.IsNullOrEmpty(e.Message) ? e.Message : "The feature could not be built";
    }

    // ---- geometry helpers ----

    internal static PrincipalProps EigenSym3(double[] m)
    {
        var a = new double[3, 3];
        for (var p = 0; p < 3; p++) for (var q = 0; q < 3; q++) a[p, q] = m[p * 3 + q];
        var v = new double[3, 3];
        for (var i = 0; i < 3; i++) v[i, i] = 1;
        for (var sweep = 0; sweep < 50; sweep++)
        {
            var off = 0.0;
            for (var p = 0; p < 3; p++) for (var q = p + 1; q < 3; q++) off += a[p, q] * a[p, q];
            if (off < 1e-24) break;
            for (var p = 0; p < 3; p++)
            {
                for (var q = p + 1; q < 3; q++)
                {
                    if (Math.Abs(a[p, q]) < 1e-30) continue;
                    var theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                    var sg = theta == 0 || double.IsNaN(theta) ? 1 : Math.Sign(theta);
                    var t = sg / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    var c = 1 / Math.Sqrt(t * t + 1);
                    var s = t * c;
                    for (var k = 0; k < 3; k++)
                    {
                        var akp = a[k, p];
                        var akq = a[k, q];
                        a[k, p] = c * akp - s * akq;
                        a[k, q] = s * akp + c * akq;
                    }
                    for (var k = 0; k < 3; k++)
                    {
                        var apk = a[p, k];
                        var aqk = a[q, k];
                        a[p, k] = c * apk - s * aqk;
                        a[q, k] = s * apk + c * aqk;
                    }
                    for (var k = 0; k < 3; k++)
                    {
                        var vkp = v[k, p];
                        var vkq = v[k, q];
                        v[k, p] = c * vkp - s * vkq;
                        v[k, q] = s * vkp + c * vkq;
                    }
                }
            }
        }
        var orderIdx = new[] { 0, 1, 2 }.OrderBy(i => a[i, i]).ToArray();
        var moments = new Vec3(a[orderIdx[0], orderIdx[0]], a[orderIdx[1], orderIdx[1]], a[orderIdx[2], orderIdx[2]]);
        var axes = new Vec3[3];
        for (var k = 0; k < 3; k++)
        {
            var i = orderIdx[k];
            axes[k] = Vec.Normalize(new Vec3(v[0, i], v[1, i], v[2, i]));
        }
        return new PrincipalProps { Moments = moments, Axes = axes };
    }

    private static int CmpVec(Vec3 a, Vec3 b)
    {
        for (var i = 0; i < 3; i++)
        {
            var d = (long)Math.Round(a[i] * 1e6) - (long)Math.Round(b[i] * 1e6);
            if (d != 0) return d < 0 ? -1 : 1;
        }
        return 0;
    }
}
