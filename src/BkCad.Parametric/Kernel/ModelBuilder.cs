// Ported from reference/everything/src/parametric/src/kernel/build.ts (AGPL-3.0-only).
// Feature regeneration. Features are applied in order to a single body.
// Every step is cached under a key chained from all previous features, so
// editing feature k rebuilds only k and what follows (like a history-based
// modeler should).
//
// Topological naming: each face is named after the feature (and sketch
// entity) that created its underlying surface. After every operation, faces
// of the new body inherit names from faces of the previous body (or of the
// tool) lying on the same surface. Edges are named by the pair of faces they
// separate. References stored in features (fillet edges, sketch faces...)
// use these names, so they survive dimension edits.

using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;
using OCC.Core.BRep;
using OCC.Core.BRepGProp;
using OCC.Core.GProp;
using OCC.Core.gp;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.Parametric.Kernel;

// STL holds closed meshes for printing: surface bodies are left out of it.
// Thin (wall) extrudes and revolves are not built yet; failing beats
// silently making a solid where a wall was asked for.

public sealed class NamedFace
{
    public Sh Shape { get; set; } = null!;
    public string Name { get; set; } = "";
    public SurfDesc Desc { get; set; } = new();
    public string Feature { get; set; } = "";
}

public sealed class NamedEdge
{
    public Sh Shape { get; set; } = null!;
    public string Name { get; set; } = "";
    public EdgeDesc Desc { get; set; } = new();
    public List<int> Faces { get; set; } = new();
}

public sealed class Tool
{
    public Sh Shape { get; set; } = null!;
    public bool Cut { get; set; }
    public List<NamedFace> Faces { get; set; } = new();
    /// <summary>Patterns and mirrors of bosses and cuts together: the copies of each seed, so a copy of them cuts what was cut.</summary>
    public List<Tool>? Parts { get; set; }
}

public sealed class BuildState
{
    public Sh? Body { get; set; }
    public List<NamedFace> Faces { get; set; } = new();
    public List<NamedEdge>? Edges { get; set; }
    public Dictionary<string, Frame> Frames { get; set; } = new();
    public Dictionary<string, SketchFeature> Sketches { get; set; } = new();
    /// <summary>Projected sketch entities whose model edge or vertex is gone, by sketch.</summary>
    public Dictionary<string, List<string>> LostRefs { get; set; } = new();
    public Dictionary<string, Tool> Tools { get; set; } = new();
    public List<SurfaceBody> Surfaces { get; set; } = new();
    public SheetModel? Sheet { get; set; }
    public WeldState? Weld { get; set; }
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
    public List<Sh> Surfaces { get; set; } = new();
    public List<Sh> SurfaceFaces { get; set; } = new();
    public List<Sh> SurfaceEdges { get; set; } = new();
}

public sealed partial class ModelBuilder
{
    internal sealed class OrderEntry
    {
        public int Index;
        public FeatureType Type;
        public string Name = "";
    }

    internal sealed class MeshCache
    {
        public MeshData? Mesh;
        public List<FaceInfo> Faces = new();
        public List<EdgeInfo> Edges = new();
    }

    internal sealed class MeshKey
    {
        public Sh? Body;
        public List<NamedFace>? Faces;
        public double Quality;
        public List<SurfaceBody>? Surfaces;
    }

    private sealed class ImportVersionEntry
    {
        public string? Text;
        public int Version;
    }

    public const string DefaultNoGain = "The feature adds no material: it lies inside the part. Check its direction.";
    private const string SweepFailed = "The sweep could not be created. The profile should start at the path and be roughly perpendicular to it.";
    private const string ExtraContours = "Only the first closed contour of each profile was used; the other contours were ignored";
    private const string ThinUnsupported = "Thin features are not supported yet. Sketch the wall as two offset contours instead.";

    private static readonly string NameMarkStart = ((char)1).ToString();
    private static readonly string NameMarkEnd = ((char)2).ToString();
    private static readonly Regex NameRef = new(((char)1) + "([^" + (char)2 + "]*)" + (char)2);

    /// <summary>Surface types that sameSurface compares exactly.</summary>
    private static readonly HashSet<string> ExactSurfaces = new() { "plane", "cylinder", "sphere" };

    /// <summary>Features whose tool body patterns and mirrors can copy.</summary>
    private static readonly HashSet<FeatureType> SeedTypes = new()
    {
        FeatureType.extrude, FeatureType.revolve, FeatureType.hole, FeatureType.loft, FeatureType.sweep, FeatureType.import,
        FeatureType.linearPattern, FeatureType.circularPattern, FeatureType.mirror,
    };

    private static string NameOf(string id) => NameMarkStart + id + NameMarkEnd;

    private List<Step> steps = new();
    private BuildState current = EmptyState();
    /// <summary>Number of features the current state was built from.</summary>
    private int currentUpTo;
    private MeshKey? meshKey;
    private MeshCache? meshCache;

    private readonly Dictionary<string, OrderEntry> order = new();
    private readonly Dictionary<Sh, BBox?> boxes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Sh, double> volumes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, Sh> importCache = new();
    private readonly Dictionary<string, ImportVersionEntry> importVersions = new();
    private int importSerial;

    /// <summary>Position of the feature being applied (a preview goes at the build position).</summary>
    private int at;

    /// <summary>Non-fatal message for the feature being built.</summary>
    internal string? warning;

    /// <summary>Set when a region's holes were cut out because they touch (see regionSolid).</summary>
    private bool touchingHoles;

    private static BuildState EmptyState() => new();

    private static BuildState CloneState(BuildState s) => new()
    {
        Body = s.Body,
        Faces = s.Faces,
        Edges = s.Edges,
        Frames = new Dictionary<string, Frame>(s.Frames),
        Sketches = new Dictionary<string, SketchFeature>(s.Sketches),
        LostRefs = new Dictionary<string, List<string>>(s.LostRefs),
        Tools = new Dictionary<string, Tool>(s.Tools),
        Surfaces = s.Surfaces,
        Sheet = s.Sheet,
        Weld = s.Weld,
    };

    public BuildState Current => current;

    /// <summary>Imported shapes currently held by this builder (for the import-cache tests).</summary>
    internal int ImportCacheSize => importCache.Count;

    public void Reset()
    {
        steps = new List<Step>();
        meshKey = null;
        meshCache = null;
        importCache.Clear();
        importVersions.Clear();
    }

    /// <summary>A feature's numeric value at a path (dir1.count), named by its label when it is not a number.</summary>
    internal static double Num(Feature f, string path)
    {
        var p = Features.GetPath(f, path);
        double v;
        if (p is null) v = double.NaN;
        else if (p.Value.IsNumber) v = p.Value.Number;
        else
        {
            var t = p.Value.Text.Trim();
            if (t.Length == 0) v = 0;
            else if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) v = d;
            else v = double.NaN;
        }
        if (!double.IsFinite(v))
        {
            // Only a damaged or hand-edited file gets here; "A parameter" did not say which.
            var label = Features.PARAM_FIELDS.TryGetValue(f.Type, out var fields) ? fields.FirstOrDefault(x => x.Path == path)?.Label ?? path : path;
            throw new FeatureError($"{label} has an invalid value");
        }
        return v;
    }

    /// <summary>
    /// What a feature's geometry depends on, for the step cache key. Its name,
    /// visibility and a sketch's display frame do not change the geometry, so
    /// renaming or hiding a feature must not rebuild everything after it.
    /// </summary>
    private static string StepText(Feature f)
    {
        var node = JsonNode.Parse(ParametricJson.Serialize(f))!.AsObject();
        node.Remove("name");
        node.Remove("hidden");
        if (f is SketchFeature) node.Remove("frame");
        return node.ToJsonString(ParametricJson.Options);
    }

    /// <summary>Bounding box of a shape, computed once per shape.</summary>
    internal BBox? BoxOf(Sh shape)
    {
        if (!boxes.TryGetValue(shape, out var b))
        {
            var r = Occ.Bbox(shape);
            b = r is { } v ? new BBox { Min = v.Min, Max = v.Max } : null;
            boxes[shape] = b;
        }
        return b;
    }

    /// <summary>Volume of a body, computed once per shape (each body is compared with the next one).</summary>
    private double VolumeOfBody(Sh shape)
    {
        if (!volumes.TryGetValue(shape, out var v))
        {
            v = Occ.VolumeOf(shape);
            volumes[shape] = v;
        }
        return v;
    }

    /// <summary>Whether the bounding boxes of two shapes meet (within tol).</summary>
    private bool Touching(Sh a, Sh b, double tol)
    {
        var p = BoxOf(a);
        var q = BoxOf(b);
        if (p is null || q is null) return true;
        for (var k = 0; k < 3; k++) if (p.Min[k] > q.Max[k] + tol || q.Min[k] > p.Max[k] + tol) return false;
        return true;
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
            h1 = ((h1 ^ (int)((uint)h1 >> 15)) * P2) ^ ((h2 ^ (int)((uint)h2 >> 13)) * P3);
            h2 = ((h2 ^ (int)((uint)h2 >> 15)) * P2) ^ ((h1 ^ (int)((uint)h1 >> 13)) * P3);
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

    /// <summary>A status with the features its message names under their names in this request.</summary>
    private FeatureStatus Named(FeatureStatus st)
    {
        var err = st.Error;
        var warn = st.Warning;
        var hasMark = (err?.Contains((char)1) ?? false) || (warn?.Contains((char)1) ?? false);
        if (!hasMark) return st;
        string? Text(string? m) => m == null ? null : NameRef.Replace(m, match => order.TryGetValue(match.Groups[1].Value, out var o) ? o.Name : match.Groups[1].Value);
        return new FeatureStatus
        {
            Id = st.Id,
            Ok = st.Ok,
            Suppressed = st.Suppressed,
            Error = err != null ? Text(err) : null,
            Warning = warn != null ? Text(warn) : null,
        };
    }

    /// <summary>
    /// Why a feature or sketch a feature uses is not there, naming it: in a long
    /// tree "the profile sketch is missing" did not say which one to look at.
    /// </summary>
    internal FeatureError Missing(string? id, string what)
    {
        if (string.IsNullOrEmpty(id)) return new FeatureError($"Select the {what}");
        if (!order.TryGetValue(id, out var o)) return new FeatureError($"The {what} no longer exists");
        if (o.Index >= at) return new FeatureError($"The {what} ({NameOf(id)}) comes after this feature in the tree");
        return new FeatureError($"The {what} ({NameOf(id)}) failed to build");
    }

    /// <summary>The feature that made a named face or edge, for messages.</summary>
    private string Maker(string name)
    {
        foreach (var part in name.Split('|'))
        {
            // A copy ("f3:cap1@f7.4") was made by its pattern or mirror, not by the seed:
            // a copy gone after its pattern lost instances named the seed feature.
            var ids = Features.RefFeatureIds(part);
            var id = ids.Count > 0 ? ids[^1] : null;
            if (id != null && order.ContainsKey(id)) return $" (made by {NameOf(id)})";
        }
        return "";
    }

    public BuildResult Build(BuildRequest req)
    {
        var t0 = Stopwatch.GetTimestamp();
        order.Clear();
        for (var i = 0; i < req.Features.Count; i++)
        {
            var f = req.Features[i];
            order[f.Id] = new OrderEntry { Index = i, Type = f.Type, Name = f.Name };
        }
        var state = EmptyState();
        var chain = "root";
        var status = new List<FeatureStatus>();
        var upTo = Math.Max(0, Math.Min(req.UpTo, req.Features.Count));
        // Suppressed features, and features built on them (their children are
        // suppressed with them rather than failing for want of their parent).
        var off = new HashSet<string>();
        (string Key, bool Suppressed, string? Invalid) KeyOf(int i, string chainIn)
        {
            var f = req.Features[i];
            var deps = Features.Dependencies(f);
            var suppressed = f.Suppressed == true || deps.Any(off.Contains);
            if (suppressed) off.Add(f.Id);
            var imported = f is ImportFeature imp ? ":" + ImportVersion(imp.Blob, req.Blobs.TryGetValue(imp.Blob, out var blobText) ? blobText : null) : "";
            string? invalid = null;
            if (!suppressed && req.Invalid != null && req.Invalid.TryGetValue(f.Id, out var inv)) invalid = inv;
            // Features it uses that come after it, or are gone, are not in the chain
            // but decide its message: deleting a sketch that came after it left
            // "comes after this feature" in place of "no longer exists".
            var refs = string.Join(",", deps.Select(d => !order.TryGetValue(d, out var o) ? "-" : o.Index < i ? "" : "+" + JsonUtil.EnumName(o.Type)));
            var key = HashString(chainIn + (char)0 + StepText(f) + imported + (invalid != null ? (char)0 + "!" + invalid : "") + (char)0 + refs);
            return (key, suppressed, invalid);
        }
        for (var i = 0; i < upTo; i++)
        {
            var (key, suppressed, invalid) = KeyOf(i, chain);
            var f = req.Features[i];
            if (i < steps.Count && steps[i].Key == key)
            {
                state = steps[i].State;
                status.Add(Named(steps[i].Status));
                chain = key;
                continue;
            }
            if (steps.Count > i) steps.RemoveRange(i, steps.Count - i);
            var next = CloneState(state);
            var st = suppressed ? new FeatureStatus { Id = f.Id, Ok = true, Suppressed = true } : new FeatureStatus { Id = f.Id, Ok = true };
            // A value that could not be evaluated stands at zero: building with it
            // gave later features the wrong geometry under a feature marked failed.
            if (invalid != null) st = new FeatureStatus { Id = f.Id, Ok = false, Error = invalid };
            else if (!suppressed)
            {
                try
                {
                    warning = null;
                    at = i;
                    Apply(f, next, req);
                    if (warning != null) st = new FeatureStatus { Id = f.Id, Ok = true, Warning = warning };
                }
                catch (Exception e)
                {
                    st = new FeatureStatus { Id = f.Id, Ok = false, Error = ErrorText(e) };
                    // Keep frames of failed sketches/planes out; keep previous geometry.
                    next.Body = state.Body;
                    next.Faces = state.Faces;
                    next.Edges = state.Edges;
                    next.Surfaces = state.Surfaces;
                    next.Sheet = state.Sheet;
                    next.Weld = state.Weld;
                }
            }
            steps.Add(new Step { Key = key, State = next, Status = st });
            state = next;
            status.Add(Named(st));
            chain = key;
        }
        for (var i = upTo; i < req.Features.Count; i++) status.Add(new FeatureStatus { Id = req.Features[i].Id, Ok = true });
        current = state;
        currentUpTo = upTo;
        // Imported shapes of parts no longer open (their file data is gone from
        // the request) would otherwise be kept for the life of the worker.
        foreach (var blob in importCache.Keys.ToList()) if (!req.Blobs.ContainsKey(blob)) importCache.Remove(blob);
        if (importVersions.Count > 0)
        {
            var referenced = new HashSet<string>(req.Features.OfType<ImportFeature>().Select(f => f.Blob));
            if (req.Preview is ImportFeature pi) referenced.Add(pi.Blob);
            foreach (var blob in importVersions.Keys.ToList()) if (!req.Blobs.ContainsKey(blob) && !referenced.Contains(blob)) importVersions.Remove(blob);
        }

        var k = meshKey;
        if (k is null || !ReferenceEquals(k.Body, state.Body) || !ReferenceEquals(k.Faces, state.Faces) || k.Quality != req.Quality || meshCache is null || !ReferenceEquals(k.Surfaces, state.Surfaces))
        {
            meshCache = MeshState(state, req.Quality);
            if (state.Surfaces.Count > 0) meshCache = Surf.Mesh(meshCache, state, req.Quality);
            meshKey = new MeshKey { Body = state.Body, Faces = state.Faces, Quality = req.Quality, Surfaces = state.Surfaces };
        }
        var frames = new Dictionary<string, Frame>();
        foreach (var kv in state.Frames) frames[kv.Key] = kv.Value;
        var sketches = new Dictionary<string, SketchLink>();
        void Linked(BuildState s, string id, SketchFeature sk)
        {
            if (External.HasExternal(sk)) sketches[id] = new SketchLink { Entities = sk.Entities, Lost = s.LostRefs.TryGetValue(id, out var l) ? l : new List<string>() };
        }
        foreach (var kv in state.Sketches) Linked(state, kv.Key, kv.Value);
        // Frames of features beyond the rollback bar that were built before stay
        // useful for display; take them from the deepest cached step that is
        // still this part's.
        BuildState? last = null;
        {
            var key = chain;
            for (var i = upTo; i < Math.Min(steps.Count, req.Features.Count); i++)
            {
                key = KeyOf(i, key).Key;
                if (steps[i].Key != key) break;
                last = steps[i].State;
            }
        }
        if (last != null) foreach (var kv in last.Frames) if (!frames.ContainsKey(kv.Key)) frames[kv.Key] = kv.Value;

        var result = new BuildResult
        {
            Mesh = meshCache.Mesh,
            Faces = meshCache.Faces,
            Edges = meshCache.Edges,
            Status = status,
            Frames = frames,
            Bbox = state.Body != null ? BoxOf(state.Body) : null,
            Ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency,
            Preview = null,
            Sketches = sketches,
        };
        if (state.Surfaces.Count > 0)
        {
            result.Bbox = Surf.Box(state);
            result.Surfaces = new SurfaceSplit { Face = state.Faces.Count, Edge = EdgesOf(state).Count };
        }
        if (state.Weld != null) result.Weldments = state.Weld.Members.Select(m => m.Info).ToList();

        if (req.Preview != null)
        {
            var p = CloneState(state);
            try
            {
                warning = null;
                at = upTo;
                var kind = Apply(req.Preview, p, req);
                // Shown while the feature is edited, when it can still be fixed.
                if (warning != null) result.PreviewWarning = Named(new FeatureStatus { Id = "", Ok = true, Warning = warning }).Warning;
                if (kind == "tool")
                {
                    if (p.Tools.TryGetValue(req.Preview.Id, out var tool)) result.Preview = MeshBody(tool.Shape, req.Quality);
                    result.PreviewKind = "tool";
                }
                else if (kind == "body" && p.Body != null)
                {
                    result.Preview = MeshBody(p.Body, req.Quality);
                    result.PreviewKind = "body";
                }
                else if (kind == "surface")
                {
                    var shape = Surf.PreviewShape(p, req.Preview.Id);
                    if (shape != null) result.Preview = MeshBody(shape, req.Quality);
                    result.PreviewKind = "tool";
                }
                if (req.Preview is SketchFeature or PlaneFeature && p.Frames.TryGetValue(req.Preview.Id, out var fr)) result.Frames[req.Preview.Id] = fr;
                if (req.Preview is SketchFeature && p.Sketches.TryGetValue(req.Preview.Id, out var sk)) Linked(p, req.Preview.Id, sk);
            }
            catch (Exception e)
            {
                result.PreviewError = Named(new FeatureStatus { Id = "", Ok = false, Error = ErrorText(e) }).Error;
            }
        }
        return result;
    }

    // ---- feature dispatch ----

    /// <summary>Applies a feature to the state. Returns what a preview should show.</summary>
    private string Apply(Feature f, BuildState st, BuildRequest req)
    {
        switch (f)
        {
            case SketchFeature sf:
            {
                var frame = ResolvePlane(sf.Plane, st);
                st.Frames[sf.Id] = frame;
                st.Sketches[sf.Id] = LinkSketch(sf, frame, st);
                return "none";
            }
            case PlaneFeature pf: ApplyPlane(pf, st); return "none";
            case ExtrudeFeature ef: ApplyExtrude(ef, st); return "tool";
            case RevolveFeature rf: ApplyRevolve(rf, st); return "tool";
            case FilletFeature ff: ApplyFillet(ff, st); return "body";
            case ChamferFeature cf: ApplyChamfer(cf, st); return "body";
            case ShellFeature shf: ApplyShell(shf, st); return "body";
            case HoleFeature hf: ApplyHole(hf, st); return "tool";
            case LinearPatternFeature lp: ApplyLinearPattern(lp, st); return "tool";
            case CircularPatternFeature cp: ApplyCircularPattern(cp, st); return "tool";
            case MirrorFeature mf: ApplyMirror(mf, st); return "tool";
            case LoftFeature lf: ApplyLoft(lf, st); return "tool";
            case SweepFeature swf: ApplySweep(swf, st); return "tool";
            case DraftFeature df: ApplyDraft(df, st); return "body";
            case ImportFeature im: ApplyImport(im, st, req); return "body";
            case BaseFlangeFeature:
            case EdgeFlangeFeature:
            case SketchedBendFeature:
            case HemFeature:
                Sheet.Apply(f, st);
                // Its booleans leave a tool that is not the feature (a flange's cut or wall alone): it cannot be a pattern seed.
                st.Tools.Remove(f.Id);
                return "body";
            case StructuralMemberFeature:
            case TrimExtendFeature:
            case EndCapFeature:
            case GussetFeature:
            case WeldBeadFeature:
                WeldKit.Apply(f, st);
                return f is TrimExtendFeature ? "body" : "tool";
        }
        if (Surfaces.IsSurfaceFeature(f)) return Surf.Apply(f, st);
        return "none";
    }

    /// <summary>
    /// A sketch with geometry projected from the model, its projected entities
    /// moved onto their model edges as the model now stands. When they moved,
    /// the sketch is solved again so the geometry constrained to them follows.
    /// </summary>
    private SketchFeature LinkSketch(SketchFeature f, Frame frame, BuildState st)
    {
        if (!External.HasExternal(f)) return f;
        var sk = ParametricJson.Deserialize<SketchFeature>(ParametricJson.Serialize(f));
        ModelEdge? Find(EdgeRef r)
        {
            try
            {
                var onSurface = st.Surfaces.Count > 0 ? Surf.SurfaceEdgeDesc(r, st) : null;
                if (onSurface != null)
                    return new ModelEdge { Type = onSurface.Type, A = onSurface.A, B = onSurface.B, Mid = onSurface.Mid, Center = onSurface.Center, Axis = onSurface.Axis, Radius = onSurface.Radius };
                var d = EdgesOf(st)[ResolveEdge(r, st)].Desc;
                return new ModelEdge { Type = d.Type, A = d.A, B = d.B, Mid = d.Mid, Center = d.Center, Axis = d.Axis, Radius = d.Radius };
            }
            catch (FeatureError)
            {
                return null;
            }
        }
        var res = External.ResolveExternal(sk, frame, Find);
        if (res.Lost.Count > 0)
        {
            st.LostRefs[f.Id] = res.Lost;
            warning = res.Lost.Count == 1
                ? "A projected sketch entity lost its model edge and stays where it was. Delete it or project it again."
                : $"{res.Lost.Count} projected sketch entities lost their model edges and stay where they were. Delete them or project them again.";
        }
        else st.LostRefs.Remove(f.Id);
        if (res.Moved)
        {
            // Dimension values arrive evaluated; one that could not be keeps the size it has.
            var ix = new SketchIndex(sk.Entities);
            var opts = new SolveOptions
            {
                ValueOf = d => d.Value is { } v && v.IsNumber ? v.Number : SketchOps.MeasureDimension(sk, d, ix),
                Analyze = false,
            };
            Solver.SolveSketch(sk.Entities, sk.Constraints, opts);
        }
        return sk;
    }

    // ---- references ----

    internal Frame ResolvePlane(PlaneRef? r, BuildState st)
    {
        if (r is null) throw new FeatureError("Select a plane or planar face");
        if (r.Kind == "base") return Planes.BASE_FRAMES[r.Plane];
        if (r.Kind == "feature")
        {
            if (!st.Frames.TryGetValue(r.Id ?? "", out var f)) throw Missing(r.Id, "reference plane");
            return f;
        }
        var onSurface = st.Surfaces.Count > 0 ? Surf.SurfacePlane(r.Face!, st, r.X) : null;
        if (onSurface is { } sf) return sf;
        var i = ResolveFace(r.Face!, st);
        var d = st.Faces[i].Desc;
        if (d.Type != "plane") throw new FeatureError("The selected face is not planar");
        return Occ.PlanarFaceFrame(d, r.X);
    }

    private double Tol(BuildState st)
    {
        if (st.Body is null) return 1e-6;
        var b = BoxOf(st.Body);
        return b != null ? Math.Max(1e-7, Vec.Dist(b.Min, b.Max) * 1e-7) : 1e-6;
    }

    public int ResolveFace(FaceRef r, BuildState st)
    {
        var cands = new List<int>();
        for (var i = 0; i < st.Faces.Count; i++) if (st.Faces[i].Name == r.Name) cands.Add(i);
        // A copy's face level with its original's used to take the original's name
        // (see nameFaces): a reference saved then to a copy carries the original's
        // name and the copy's place. When the one face of that name is not there,
        // its copies ("name@pattern.n") are candidates too.
        if (cands.Count == 1 && !r.Name.Contains('@') && Vec.Dist(st.Faces[cands[0]].Desc.Center, r.Sig.C) > Tol(st) * 10)
            for (var i = 0; i < st.Faces.Count; i++) if (st.Faces[i].Name.StartsWith(r.Name + "@")) cands.Add(i);
        int Near(List<int> list)
        {
            var best = -1;
            foreach (var i in list)
                if (best < 0 || Vec.Dist(st.Faces[i].Desc.Center, r.Sig.C) < Vec.Dist(st.Faces[best].Desc.Center, r.Sig.C)) best = i;
            return best;
        }
        bool Fits(SurfDesc d) => d.Type == r.Sig.Type && (r.Sig.N is null || Vec.Dot(d.D, r.Sig.N.Value) > 0.999);
        // A single face of that name is it, unless it is plainly another kind of
        // face (references saved before a naming fix): then the signature decides.
        if (cands.Count == 1 && Fits(st.Faces[cands[0]].Desc)) return cands[0];
        if (cands.Count > 1) return Near(cands);
        if (cands.Count == 0 && st.Surfaces.Count > 0 && Surf.FindFace(r, st) != null) throw new FeatureError($"A selected face{Maker(r.Name)} is on a surface body, not the solid. Edit the feature and select a face of the solid.");
        // Fallback: same type and orientation, nearest centre.
        var b = st.Body != null ? BoxOf(st.Body) : null;
        var lim = b != null ? Vec.Dist(b.Min, b.Max) * 0.05 : 1;
        var alt = new List<int>();
        for (var i = 0; i < st.Faces.Count; i++)
            if (Fits(st.Faces[i].Desc) && Vec.Dist(st.Faces[i].Desc.Center, r.Sig.C) < lim) alt.Add(i);
        if (alt.Count > 0) return Near(alt);
        if (cands.Count == 1) return cands[0];
        throw new FeatureError($"A referenced face{Maker(r.Name)} no longer exists. Edit the feature and select it again.");
    }

    internal int ResolveEdge(EdgeRef r, BuildState st) => ResolveEdgePieces(r, st, false)[0];

    /// <summary>
    /// The edges a reference stands for now. split: an edge an upstream feature
    /// cut in two (its name gained #0, #1...) is all its pieces, as a fillet or
    /// chamfer on it should round all of it (it rounded the nearest half). An
    /// edge found only by its place, its name gone, is said in a warning: the
    /// fillet moved onto a neighbouring edge without a word.
    /// </summary>
    private List<int> ResolveEdgePieces(EdgeRef r, BuildState st, bool split)
    {
        var edges = EdgesOf(st);
        var exact = new List<int>();
        for (var i = 0; i < edges.Count; i++) if (edges[i].Name == r.Name) exact.Add(i);
        int Near(List<int> list)
        {
            var best = -1;
            foreach (var i in list)
                if (best < 0 || Vec.Dist(edges[i].Desc.Mid, r.Sig.M) < Vec.Dist(edges[best].Desc.Mid, r.Sig.M)) best = i;
            return best;
        }
        if (exact.Count == 1) return exact;
        var baseName = TrailingHash.Replace(r.Name, "");
        var same = new List<int>();
        for (var i = 0; i < edges.Count; i++) if (TrailingHash.Replace(edges[i].Name, "") == baseName) same.Add(i);
        if (same.Count > 0) return split && baseName == r.Name ? same : new List<int> { Near(same) };
        if (st.Surfaces.Count > 0 && Surf.FindEdge(r, st) != null) throw new FeatureError($"A selected edge{Maker(r.Name)} is on a surface body, not the solid. Edit the feature and select an edge of the solid.");
        var b = st.Body != null ? BoxOf(st.Body) : null;
        var lim = b != null ? Vec.Dist(b.Min, b.Max) * 0.02 : 1;
        var alt = new List<int>();
        for (var i = 0; i < edges.Count; i++) if (edges[i].Desc.Type == r.Sig.Type && Vec.Dist(edges[i].Desc.Mid, r.Sig.M) < lim) alt.Add(i);
        if (alt.Count > 0)
        {
            if (split) warning = $"A selected edge{Maker(r.Name)} is gone; the edge nearest its place was used. Check the result, or edit the feature and select the edge again.";
            return new List<int> { Near(alt) };
        }
        throw new FeatureError($"A referenced edge{Maker(r.Name)} no longer exists. Edit the feature and select it again.");
    }

    private static readonly Regex TrailingHash = new("#[0-9]+$");

    /// <summary>Point and unit direction of an axis reference.</summary>
    internal (Vec3 P, Vec3 D) ResolveAxis(AxisRef? r, BuildState st)
    {
        if (r is null) throw new FeatureError("Select a direction or axis");
        var onSurface = st.Surfaces.Count > 0 ? Surf.SurfaceAxis(r, st) : null;
        if (onSurface is { } sa) return sa;
        switch (r.Kind)
        {
            case "base":
                return (new Vec3(0, 0, 0), r.Axis == "x" ? new Vec3(1, 0, 0) : r.Axis == "y" ? new Vec3(0, 1, 0) : new Vec3(0, 0, 1));
            case "edge":
            {
                var e = EdgesOf(st)[ResolveEdge(r.Edge!, st)].Desc;
                if (e.Type == "line") return (e.A, e.Dir!.Value);
                if (e.Type == "circle") return (e.Center!.Value, Vec.Normalize(e.Axis!.Value));
                throw new FeatureError("The selected edge is not straight or circular");
            }
            case "face":
            {
                var f = st.Faces[ResolveFace(r.Face!, st)].Desc;
                if (f.Type == "plane") return (f.Center, f.D);
                if (f.Type == "cylinder" || f.Type == "sphere") return (f.P, f.D);
                throw new FeatureError("Select a planar or cylindrical face");
            }
            case "sketchLine":
            {
                var sk = r.Sketch != null && st.Sketches.TryGetValue(r.Sketch, out var s) ? s : null;
                Frame fr = default;
                var hasFr = r.Sketch != null && st.Frames.TryGetValue(r.Sketch, out fr);
                if (sk is null || !hasFr) throw Missing(r.Sketch, "axis sketch");
                var ix = new SketchIndex(sk.Entities);
                var l = r.Entity != null ? ix.Get(r.Entity) : null;
                if (l is not SkLine line) throw new FeatureError("The axis line is missing");
                var a = Vec.ToWorld(fr, ix.Pt(line.A));
                var b = Vec.ToWorld(fr, ix.Pt(line.B));
                return (a, Vec.Normalize(Vec.Sub(b, a)));
            }
        }
        throw new FeatureError("Select a direction or axis");
    }

    public List<NamedEdge> EdgesOf(BuildState st)
    {
        if (st.Edges != null) return st.Edges;
        if (st.Body is null) return st.Edges = new List<NamedEdge>();
        var edges = Occ.SubShapes(st.Body, TopoKind.edge);
        var index = new Occ.ShapeIndex(edges);
        var adj = new List<int>[edges.Count];
        for (var i = 0; i < edges.Count; i++) adj[i] = new List<int>();
        for (var fi = 0; fi < st.Faces.Count; fi++)
        {
            foreach (var e in Occ.SubShapes(st.Faces[fi].Shape, TopoKind.edge))
            {
                var j = index.Find(e);
                if (j >= 0 && !adj[j].Contains(fi)) adj[j].Add(fi);
            }
        }
        var named = new List<NamedEdge>();
        for (var i = 0; i < edges.Count; i++)
        {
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

    /// <summary>
    /// copies: the tool faces are copies (pattern or mirror) placed elsewhere. A
    /// copy's face lying on the surface of a face of the body (a copy's top face
    /// level with its seed's) took the body face's name: two faces of one name,
    /// found again only by position (a sketch on a copy went to another copy when
    /// the spacing changed) and with no sign of the pattern (suppressing it left
    /// that sketch on the seed). Such a face keeps the body face's name only when
    /// the two touch.
    /// </summary>
    private List<NamedFace> NameFaces(string featId, Sh body, BuildState st, List<NamedFace> tool, Func<SurfDesc, int, string>? fallback = null, bool copies = false)
    {
        var tol = Math.Max(Tol(st), 1e-6);
        var prev = st.Faces;
        static double Score(SurfDesc d, NamedFace c) => Vec.Dist(d.Center, c.Desc.Center) / Math.Sqrt(Math.Max(c.Desc.Area, 1e-12));
        // Faces without an exact descriptor are compared by centre, which moves
        // when a later feature trims them: then their surface tells.
        var surfaces = new Occ.SurfaceCache();
        bool Same(Sh shape, SurfDesc d, NamedFace c) =>
            Occ.SameSurface(d, c.Desc, tol) || (!ExactSurfaces.Contains(d.Type) && d.Type == c.Desc.Type && Occ.SharesSurface(shape, c.Shape, surfaces));
        var k = 0;
        var output = new List<NamedFace>();
        foreach (var shape in Occ.SubShapes(body, TopoKind.face))
        {
            var desc = Occ.DescribeFace(shape);
            NamedFace? best = null;
            var bestS = double.PositiveInfinity;
            foreach (var c in prev)
            {
                if (!Same(shape, desc, c)) continue;
                if (copies && !Touching(shape, c.Shape, tol) && tool.Any(t => Same(shape, desc, t))) continue;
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

    private List<NamedFace> NameTool(string featId, Sh tool, Func<SurfDesc, int, Sh, string> classify)
    {
        var output = new List<NamedFace>();
        var k = 0;
        foreach (var shape in Occ.SubShapes(tool, TopoKind.face))
        {
            var desc = Occ.DescribeFace(shape);
            output.Add(new NamedFace { Shape = shape, Desc = desc, Name = $"{featId}:{classify(desc, k, shape)}", Feature = featId });
            k++;
        }
        return output;
    }

    /// <summary>Combines a tool with the body and renames faces.</summary>
    private void ApplyTool(string featId, BuildState st, Sh tool, List<NamedFace> toolFaces, bool isCut, string noGain = DefaultNoGain, bool copies = false)
    {
        Sh body;
        if (isCut)
        {
            if (st.Body is null) throw new FeatureError("There is no material to cut");
            body = Occ.Cut(st.Body, tool);
            if (Occ.IsEmpty(body)) throw new FeatureError("The cut removes all material");
            var v0 = VolumeOfBody(st.Body);
            if (v0 > 0 && VolumeOfBody(body) >= v0 * (1 - 1e-9)) warning = "The cut does not remove any material. Check its direction.";
        }
        else
        {
            body = st.Body != null ? Occ.Fuse(st.Body, tool) : tool;
            // A boss extruded into the part (Reverse direction by mistake) changed nothing, without a word.
            var v0 = st.Body != null ? VolumeOfBody(st.Body) : 0;
            if (v0 > 0 && VolumeOfBody(body) <= v0 * (1 + 1e-9)) warning = noGain;
        }
        st.Faces = NameFaces(featId, body, st, toolFaces, null, copies);
        st.Body = body;
        st.Edges = null;
        st.Tools[featId] = new Tool { Shape = tool, Cut = isCut, Faces = toolFaces };
    }

    // ---- sketches to faces ----

    internal (List<Region> Regions, Frame Frame, SketchFeature Sketch) SketchRegions(string sketchId, BuildState st, List<Vec2>? picks = null)
    {
        if (!st.Sketches.TryGetValue(sketchId, out var sketch) || !st.Frames.TryGetValue(sketchId, out var frame)) throw Missing(sketchId, "profile sketch");
        var prof = Profiles.BuildProfiles(sketch.Entities, picks);
        // Selected regions are kept as points inside them; a sketch edit can
        // move a region off its point.
        var hasPicks = picks is { Count: > 0 };
        var lost = hasPicks ? picks!.Count(p => !prof.All.Any(r => Profiles.InRegion(p, r))) : 0;
        if (lost > 0 && lost == picks!.Count && prof.All.Count > 0) throw new FeatureError("The selected regions are no longer in the sketch. Edit the feature and select them again.");
        if (prof.Regions.Count == 0)
        {
            if (prof.OpenEnds.Count > 0) throw new FeatureError("The sketch has open contours. Close the profile to use it.");
            // Contours drawn over each other in part make no faces, which said nothing about why.
            if (Profiles.HasOverlappingLines(sketch.Entities)) throw new FeatureError("Lines in the sketch lie over each other. Trim them where they meet, or delete the copies.");
            throw new FeatureError("The sketch has no closed profile");
        }
        if (lost > 0) warning = "A selected region is no longer in the sketch and was left out. Edit the feature and select the regions again.";
        else if (prof.OpenEnds.Count > 0 && !hasPicks) warning = "Open contours in the sketch were ignored";
        else if (prof.Crossing && !hasPicks) warning = "Contours that cross each other were combined. Trim them where they cross, or select the regions to use.";
        return (prof.Regions, frame, sketch);
    }

    private Sh SegEdge(Seg2 s, Frame fr)
    {
        var w = (Vec2 p) => Vec.ToWorld(fr, p);
        switch (s.K)
        {
            case "line": return Occ.MakeLine(w(s.A), w(s.B));
            case "arc":
            {
                var poly = Profiles.SegPolyline(s);
                var mid = poly[poly.Length / 2];
                return Occ.MakeThreePointArc(w(s.A), w(mid), w(s.B));
            }
            case "circle": return Occ.MakeCircle(s.R, w(s.C), s.Ccw ? fr.N : Vec.Scale(fr.N, -1));
            case "bez": return Occ.MakeBezierCurve(s.P.Select(w).ToList());
        }
        throw new FeatureError("The geometry kernel could not build this feature");
    }

    private Sh LoopWire(List<Seg2> segs, Frame fr) => Occ.AssembleWire(segs.Select(s => SegEdge(s, fr)).ToList());

    private Sh RegionFace(Region r, Frame fr)
    {
        var face = Occ.MakeFace(LoopWire(r.Outer.Segs, fr));
        if (r.Holes.Count > 0) face = Occ.AddHolesInFace(face, r.Holes.Select(h => LoopWire(h.Segs, fr)).ToList());
        return face;
    }

    /// <summary>
    /// The solid a region sweeps (make turns a face into it). A hole touching its
    /// outline or another hole (a circle tangent to an edge) makes an invalid face
    /// and so an invalid solid, which later features fail on: then the holes'
    /// solids are cut from the outline's instead, which the boolean keeps valid.
    /// </summary>
    private Sh RegionSolid(Region r, Frame fr, Func<Sh, Sh> make)
    {
        var face = RegionFace(r, fr);
        if (!Profiles.HolesMayTouch(r) || Occ.IsValid(face)) return make(face);
        touchingHoles = true;
        var outer = make(Occ.MakeFace(LoopWire(r.Outer.Segs, fr)));
        var holes = r.Holes.Select(h => make(Occ.MakeFace(LoopWire(Profiles.ReverseLoop(h).Segs, fr)))).ToList();
        return Occ.Cut(outer, Occ.FuseAll(holes));
    }

    /// <summary>Nearest profile segment to a sketch-plane point: used to name side faces.</summary>
    private string NearestSrc(List<Region> regions, Vec2 p)
    {
        var best = double.PositiveInfinity;
        var src = "x";
        foreach (var r in regions)
        {
            foreach (var loop in new[] { r.Outer }.Concat(r.Holes))
            {
                foreach (var s in loop.Segs)
                {
                    // Arcs by their own sweep: two arcs of one circle are both at no
                    // distance from a point on either if only the circle counts.
                    var d = Seg2Dist(p, s);
                    if (d < best) { best = d; src = s.Src ?? "x"; }
                }
            }
        }
        return src;
    }

    // ---- output ----

    private (double Tol, double Ang) MeshParams(Sh shape, double quality)
    {
        var b = BoxOf(shape);
        var diag = b != null ? Vec.Dist(b.Min, b.Max) : 1;
        var q = Math.Max(0, Math.Min(2, quality));
        var qi = (int)q;
        double[] tolFactors = { 0.002, 0.0006, 0.0002 };
        double[] angles = { 0.5, 0.25, 0.12 };
        return (Math.Max(diag * tolFactors[qi], 1e-4), angles[qi]);
    }

    private MeshData MeshBody(Sh shape, double quality)
    {
        var (tol, ang) = MeshParams(shape, quality);
        var m = Occ.MeshShape(shape, tol, ang);
        var e = Occ.MeshEdgesOf(shape, tol, ang);
        return new MeshData
        {
            Positions = m.Positions,
            Normals = m.Normals,
            Indices = m.Indices,
            VertexFace = new float[m.Positions.Length / 3],
            EdgePositions = e.Lines,
            EdgeIds = new float[e.Lines.Length / 3],
            Vertices = Array.Empty<float>(),
        };
    }

    private static int PickClaimed(List<int> cands, HashSet<int> claimed, int fallback)
    {
        foreach (var c in cands) if (!claimed.Contains(c)) return c;
        if (cands.Count > 0) return cands[0];
        return fallback;
    }

    private MeshCache MeshState(BuildState st, double quality)
    {
        if (st.Body is null) return new MeshCache { Mesh = null, Faces = new List<FaceInfo>(), Edges = new List<EdgeInfo>() };
        var (tol, ang) = MeshParams(st.Body, quality);
        var m = Occ.MeshShape(st.Body, tol, ang);
        var faceIndex = new Occ.ShapeIndex(st.Faces.Select(f => f.Shape).ToList());
        var vertexFace = new float[m.Positions.Length / 3];
        var claimed = new HashSet<int>();
        for (var g = 0; g + 2 < m.FaceGroups.Length; g += 3)
        {
            var start = m.FaceGroups[g];
            var count = m.FaceGroups[g + 1];
            var hash = m.FaceGroups[g + 2];
            var cands = faceIndex.FindHash(hash);
            var fi = PickClaimed(cands, claimed, 0);
            claimed.Add(fi);
            for (var t = start; t < start + count; t++) vertexFace[m.Indices[t]] = fi;
        }
        var edges = EdgesOf(st);
        var edgeIndex = new Occ.ShapeIndex(edges.Select(e => e.Shape).ToList());
        var em = Occ.MeshEdgesOf(st.Body, tol, ang);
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
        var faces = new List<FaceInfo>();
        foreach (var f in st.Faces)
        {
            var d = f.Desc;
            var info = new FaceInfo { Name = f.Name, Type = d.Type, Center = d.Center, Area = d.Area, Feature = f.Feature };
            if (d.Type == "plane") { info.Normal = d.D; info.Frame = Occ.PlanarFaceFrame(d); }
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
            Mesh = new MeshData
            {
                Positions = m.Positions,
                Normals = m.Normals,
                Indices = m.Indices,
                VertexFace = vertexFace,
                EdgePositions = keptLines.ToArray(),
                EdgeIds = keptIds.ToArray(),
                Vertices = vertices,
            },
            Faces = faces,
            Edges = edgeInfos,
        };
    }

    // ---- evaluation ----

    /// <summary>
    /// Volumes of the structural members as the part now stands, for the cut
    /// list: what a later cut or hole took from a member is left out (the member
    /// less those tools, a small boolean each, so this runs when the cut list is
    /// asked for, not on every rebuild). `approximate` when a later feature of
    /// another kind (a fillet, a shell) changed the body: those changes are not
    /// measured. Members not listed keep their volume as built.
    /// </summary>
    public WeldVolumes WeldVolumes()
    {
        var st = current;
        var output = new WeldVolumes();
        if (st.Weld is null || st.Weld.Members.Count == 0 || st.Body is null) return output;
        var first = st.Weld.Members.Min(m => order.TryGetValue(m.Feature, out var o0) ? o0.Index : int.MaxValue);
        // The cut tools of the features after the first member, and whether any other feature changed the body there.
        var after = new List<(int Index, Sh Cut)>();
        var ids = new List<string>();
        foreach (var kv in order)
        {
            while (ids.Count <= kv.Value.Index) ids.Add("");
            ids[kv.Value.Index] = kv.Key;
        }
        for (var i = first + 1; i < currentUpTo; i++)
        {
            var prev = i - 1 < steps.Count ? steps[i - 1].State.Body : null;
            var cur = i < steps.Count ? steps[i].State.Body : null;
            if (cur is null || ReferenceEquals(cur, prev)) continue;
            if (i >= ids.Count || !order.TryGetValue(ids[i], out var o)) continue;
            if (WeldTypes.Contains(o.Type)) continue;
            if (i >= steps.Count || !steps[i].State.Tools.TryGetValue(ids[i], out var t)) { output.Approximate = true; continue; }
            foreach (var p in t.Parts ?? new List<Tool> { t }) if (p.Cut) after.Add((i, p.Shape));
        }
        if (after.Count == 0) return output;
        bool Meets(Sh a, Sh b)
        {
            var p = BoxOf(a);
            var q = BoxOf(b);
            if (p is null || q is null) return false;
            return p.Min.X <= q.Max.X + 1e-6 && q.Min.X <= p.Max.X + 1e-6
                && p.Min.Y <= q.Max.Y + 1e-6 && q.Min.Y <= p.Max.Y + 1e-6
                && p.Min.Z <= q.Max.Z + 1e-6 && q.Min.Z <= p.Max.Z + 1e-6;
        }
        foreach (var m in st.Weld.Members)
        {
            var from = order.TryGetValue(m.Feature, out var o) ? o.Index : int.MaxValue;
            var tools = after.Where(a => a.Index > from && Meets(a.Cut, m.Solid)).Select(a => a.Cut).ToList();
            if (tools.Count == 0) continue;
            var left = Occ.Cut(m.Solid, tools.Count == 1 ? tools[0] : Occ.Compound(tools));
            output.Volumes.Add(new WeldVolumeEntry { Feature = m.Feature, Member = m.Key, Volume = Occ.IsEmpty(left) ? 0 : Occ.VolumeOf(left) });
        }
        return output;
    }

    public MassProperties? MassProperties()
    {
        var body = current.Body;
        // Only surfaces: no volume or mass; their area is stated apart.
        if (body is null && current.Surfaces.Count > 0)
            return new MassProperties { Solid = false, Volume = 0, Area = 0, Center = new Vec3(0, 0, 0), Inertia = new double[9], Principal = EigenSym3(new double[9]), SurfaceArea = Surf.Area(current) };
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
            SurfaceArea = current.Surfaces.Count > 0 ? Surf.Area(current) : null,
        };
    }

    public MeasureResult Measure(MeasureTarget a, MeasureTarget b)
    {
        Sh ShapeOf(MeasureTarget t)
        {
            if (t.Kind == "vertex") return Occ.MakeVertex(t.P);
            if (t.Kind == "face")
            {
                var f = t.Index >= 0 && t.Index < current.Faces.Count ? current.Faces[t.Index].Shape : null;
                var s = f == null && current.Surfaces.Count > 0 ? Surf.ShapeAt(current, "face", t.Index, current.Faces.Count) : null;
                if (s != null) return s;
                if (f == null) throw new FeatureError("Face not found");
                return f;
            }
            var se = current.Surfaces.Count > 0 ? Surf.ShapeAt(current, "edge", t.Index, EdgesOf(current).Count) : null;
            if (se != null) return se;
            var edges = EdgesOf(current);
            if (t.Index < 0 || t.Index >= edges.Count) throw new FeatureError("Edge not found");
            return edges[t.Index].Shape;
        }
        var s1 = ShapeOf(a);
        var s2 = ShapeOf(b);
        var r = Occ.DistShapeShape(s1, s2);
        return new MeasureResult { Distance = r.Distance, P1 = r.P1, P2 = r.P2 };
    }

    /// <summary>Hidden-line removal projections of the current body.</summary>
    public List<ProjectionResult> Project(List<ProjectionRequest> views)
    {
        // Hidden surface bodies are not drawn (the views of one request share what is hidden).
        var hidden = new HashSet<string>(views.Count > 0 && views[0].HideSurfaces != null ? views[0].HideSurfaces! : new List<string>());
        var body = current.Surfaces.Count > 0 ? Surf.AllShapes(current, hidden) : current.Body;
        var b = body != null ? BoxOf(body) : null;
        // Curves other than lines and arcs are drawn within a thousandth of the part's size.
        var tol = b != null ? Math.Max(Vec.Dist(b.Min, b.Max) * 1e-3, 1e-4) : 0.01;
        var output = new List<ProjectionResult>();
        foreach (var v in views)
        {
            if (body == null)
            {
                output.Add(new ProjectionResult { Id = v.Id, Visible = new(), Hidden = new(), Bounds = null });
                continue;
            }
            if (v.Section != null && b != null)
            {
                output.Add(DrawingSection.ProjectSection(body, (b.Min, b.Max), v, tol));
                continue;
            }
            var lines = Occ.ProjectShape(body, v.Dir, v.X, tol, tol / 10, v.Hidden != false, v.Smooth != false);
            output.Add(new ProjectionResult { Id = v.Id, Visible = lines.Visible, Hidden = lines.Hidden, Bounds = lines.Bounds });
        }
        return output;
    }

    /// <summary>A STEP file of the current body; its product (what other CAD systems list the body as) is named `name`.</summary>
    public byte[] ExportStep(string? name = null)
    {
        // Surface bodies go into the file as shells beside the solid.
        var body = current.Surfaces.Count > 0 ? Surf.AllShapes(current) : current.Body;
        if (body is null) throw new FeatureError("There is no geometry to export");
        return Occ.WriteStepShape(body, name);
    }

    /// <summary>An IGES file of the current body (and surface bodies), named `name`.</summary>
    public byte[] ExportIges(string? name = null)
    {
        var body = current.Surfaces.Count > 0 ? Surf.AllShapes(current) : current.Body;
        if (body is null) throw new FeatureError("There is no geometry to export");
        return Iges.Export(new List<IgesExportItem> { new() { Shape = body } }, name ?? "Part");
    }

    /// <summary>
    /// The solid's boundary triangulated for the stress analysis mesher: each
    /// triangle with the index of its face (as in the build result's faces),
    /// at a chordal tolerance (mm), with the solid's exact volume.
    /// </summary>
    public FeaSurface FeaSurface(double tolerance)
    {
        var st = current;
        if (st.Body is null) throw new FeatureError("The part has no solid body to analyze.");
        var b = BoxOf(st.Body);
        var tol = Math.Max(tolerance, (b != null ? Vec.Dist(b.Min, b.Max) : 1) * 2e-5);
        // Half the deflection: the C# OpenCascade build tessellates curved faces (circles) more coarsely than the
        // reference build at the same setting; the stress mesher snaps boundary nodes onto these triangles.
        var m = Occ.MeshShape(st.Body, tol * 0.5, 0.075);
        var faceIndex = new Occ.ShapeIndex(st.Faces.Select(f => f.Shape).ToList());
        var triFace = new int[m.Indices.Length / 3];
        var claimed = new HashSet<int>();
        for (var g = 0; g + 2 < m.FaceGroups.Length; g += 3)
        {
            var start = m.FaceGroups[g];
            var count = m.FaceGroups[g + 1];
            var hash = m.FaceGroups[g + 2];
            var cands = faceIndex.FindHash(hash);
            var fi = PickClaimed(cands, claimed, -1);
            claimed.Add(fi);
            for (var t = start; t < start + count; t += 3) triFace[t / 3] = fi;
        }
        // The circular edges of each face (the axes of its surfaces of revolution).
        var circles = new List<EdgeDesc>?[st.Faces.Count];
        foreach (var e in EdgesOf(st))
        {
            if (e.Desc.Type != "circle") continue;
            foreach (var fi in e.Faces)
            {
                if (fi < 0 || fi >= circles.Length) continue;
                (circles[fi] ??= new List<EdgeDesc>()).Add(e.Desc);
            }
        }
        return new FeaSurface
        {
            Positions = m.Positions,
            Indices = m.Indices,
            TriFace = triFace,
            Volume = Occ.VolumeOf(st.Body),
            FaceNames = st.Faces.Select(f => f.Name).ToArray(),
            Surfaces = st.Faces.Select((f, i) => FeaFaceSurfaceOf(f.Desc, circles[i] ?? new List<EdgeDesc>())).ToArray(),
        };
    }

    /// <summary>Binary STL of the current body.</summary>
    public byte[] ExportStl(double quality)
    {
        var body = current.Body;
        if (body is null && current.Surfaces.Count > 0) throw new FeatureError("STL files hold solids only, and this part has only surfaces. Thicken or knit the surfaces into a solid, or export STEP to keep them.");
        if (body is null) throw new FeatureError("There is no geometry to export");
        var (tol, ang) = MeshParams(body, Math.Max(1, quality));
        var m = Occ.MeshShape(body, tol * 0.5, ang * 0.5);
        var tris = m.Indices.Length / 3;
        var buf = new byte[84 + tris * 50];
        var header = Encoding.ASCII.GetBytes("Parametric binary STL");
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

    /// <summary>The body built last with its faces and edges, in the order the build result lists them.</summary>
    public CurrentShapesData CurrentShapes()
    {
        var st = current;
        return new CurrentShapesData
        {
            Body = st.Body,
            Faces = st.Faces.Select(f => (f.Shape, f.Desc)).ToList(),
            Edges = st.Body != null ? EdgesOf(st).Select(e => e.Shape).ToList() : new List<Sh>(),
            Surfaces = st.Surfaces.Select(b => b.Shape).ToList(),
            SurfaceFaces = st.Surfaces.SelectMany(b => b.Faces.Select(f => f.Shape)).ToList(),
            SurfaceEdges = st.Surfaces.SelectMany(b => SurfaceKit.BodyEdges(b).Select(e => e.Shape)).ToList(),
        };
    }

    public List<SurfaceBody> SurfaceBodies() => current.Surfaces;

    private SurfaceKit? surfaceKit;

    private SurfaceKit Surf => surfaceKit ??= new SurfaceKit(new SurfaceHost
    {
        Fail = m => new FeatureError(m),
        Missing = (id, what) => Missing(id, what),
        Warn = m => warning = m,
        Num = (f, path) => Num(f, path),
        SketchRegions = (id, s) => SketchRegions(id, s),
        RegionFace = (r, fr) => RegionFace(r, fr),
        ResolvePlane = (r, s) => ResolvePlane(r, s),
        ResolveAxis = (r, s) => ResolveAxis(r, s),
        ResolveFace = (r, s) => ResolveFace(r, s),
        ResolveEdge = (r, s) => ResolveEdge(r, s),
        EdgesOf = s => EdgesOf(s),
        ApplyTool = (id, s, tool, faces, isCut, noGain) => ApplyTool(id, s, tool, faces, isCut, noGain ?? DefaultNoGain),
        NameFaces = (id, body, s, tool) => NameFaces(id, body, s, tool),
    });

    private SheetMetalKit? sheetKit;

    private SheetMetalKit Sheet => sheetKit ??= new SheetMetalKit(new SheetHost
    {
        Fail = m => new FeatureError(m),
        Missing = (id, what) => Missing(id, what),
        Warn = m => warning = m,
        SketchRegions = (id, s) => SketchRegions(id, s),
        RegionFace = (r, fr) => RegionFace(r, fr),
        NearestSrc = (regions, p) => NearestSrc(regions, p),
        ApplyTool = (id, s, tool, faces, isCut, noGain) => ApplyTool(id, s, tool, faces, isCut, noGain ?? DefaultNoGain),
        NameFaces = (id, body, s, tool) => NameFaces(id, body, s, tool),
        EdgesOf = s => EdgesOf(s),
        ResolveEdge = (r, s) => ResolveEdge(r, s),
    });

    private static readonly HashSet<FeatureType> WeldToolTypes = new()
    {
        FeatureType.structuralMember, FeatureType.endCap, FeatureType.gusset, FeatureType.weldBead,
    };

    private static readonly HashSet<FeatureType> WeldTypes = new()
    {
        FeatureType.structuralMember, FeatureType.endCap, FeatureType.gusset, FeatureType.weldBead, FeatureType.trimExtend,
    };

    private WeldKit? weldKit;

    private WeldKit WeldKit => weldKit ??= new WeldKit(new WeldHost
    {
        Fail = m => new FeatureError(m),
        Warn = m => warning = m,
        Name = id => NameOf(id),
        Sketch = (id, s) =>
        {
            if (!s.Sketches.TryGetValue(id, out var sk) || !s.Frames.TryGetValue(id, out var frame)) throw Missing(id, "layout sketch");
            return (sk.Entities, frame);
        },
        Face = (r, s) => { var fc = s.Faces[ResolveFace(r, s)]; return (fc.Name, fc.Desc); },
        Edge = (r, s) =>
        {
            var e = EdgesOf(s)[ResolveEdge(r, s)];
            return (e.Desc, e.Faces.Select(i => (s.Faces[i].Desc, s.Faces[i].Shape)).ToList());
        },
        NameTool = (prefix, shape, classify) => NameTool(prefix, shape, (_d, k, _sh) => classify(k)),
        ApplyTool = (id, s, tool, faces, isCut, noGain) => ApplyTool(id, s, tool, faces, isCut, noGain ?? DefaultNoGain),
        SetBody = (id, s, body, faces) =>
        {
            s.Faces = NameFaces(id, body, s, faces);
            s.Body = body;
            s.Edges = null;
        },
        BodyBefore = (s, id) =>
        {
            var i = order.TryGetValue(id, out var o) ? o.Index : -1;
            return i > 0 && i - 1 < steps.Count ? steps[i - 1].State.Body : null;
        },
        ToolsAfter = (s, id) =>
        {
            var adds = new List<Sh>();
            var cuts = new List<Sh>();
            var from = order.TryGetValue(id, out var o0) ? o0.Index : int.MaxValue;
            foreach (var kv in s.Tools)
            {
                var o = order.TryGetValue(kv.Key, out var e) ? e : null;
                // Members, caps, gussets and beads are in the weld state as they now stand (a trim may have changed them).
                if (o is null || o.Index <= from || WeldToolTypes.Contains(o.Type)) continue;
                foreach (var p in kv.Value.Parts ?? new List<Tool> { kv.Value }) (p.Cut ? cuts : adds).Add(p.Shape);
            }
            return (adds, cuts);
        },
    });

    /// <summary>The flat pattern of the sheet metal part as last built.</summary>
    public FlatPatternResult FlatPattern(double quality = 1)
    {
        var r = Sheet.FlatPatternOf(current);
        if (r.Error != null) return new FlatPatternResult { Pattern = null, Error = r.Error, Mesh = null };
        return new FlatPatternResult { Pattern = r.Pattern, Mesh = r.Solid != null ? MeshBody(r.Solid, quality) : null };
    }

    public bool HasBody => current.Body != null;

    public int FaceCount() => current.Faces.Count;

    public List<string> FaceNames() => current.Faces.Select(f => f.Name).ToList();

    public List<string> EdgeNames() => EdgesOf(current).Select(e => e.Name).ToList();

    /// <summary>Hash of the body's topology (for tests).</summary>
    public int TopologyHash() => current.Body != null ? Occ.HashOf(current.Body) : 0;

    // ---- imports ----

    /// <summary>A file key is local to its document; another part may reuse it for other data.</summary>
    private int ImportVersion(string blob, string? text)
    {
        if (importVersions.TryGetValue(blob, out var previous) && previous.Text == text) return previous.Version;
        var version = ++importSerial;
        importVersions[blob] = new ImportVersionEntry { Text = text, Version = version };
        importCache.Remove(blob);
        return version;
    }

    /// <summary>
    /// Recently read STEP files by content. Checking an import reads the file,
    /// and the build that follows reuses that shape instead of reading it again
    /// (seconds for a large file).
    /// </summary>
    private static readonly Dictionary<string, Sh> StepCache = new();
    private static readonly LinkedList<string> StepOrder = new();

    public static Sh ReadStepCached(string text)
    {
        var key = HashString(text) + ":" + text.Length;
        if (StepCache.TryGetValue(key, out var shape)) StepOrder.Remove(key);
        else
        {
            shape = Occ.ReadStep(text);
            StepCache[key] = shape;
        }
        StepOrder.AddLast(key);
        while (StepCache.Count > 3)
        {
            var oldest = StepOrder.First!.Value;
            StepOrder.RemoveFirst();
            StepCache.Remove(oldest);
        }
        return shape;
    }

    /// <summary>Null when the STEP text reads into geometry, else a readable error.</summary>
    public static string? CheckStep(string text)
    {
        try
        {
            ReadStepCached(text);
            return null;
        }
        catch (Exception e)
        {
            return ErrorText(e);
        }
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

    /// <summary>
    /// A face's surface for the stress analysis (see FeaFaceSurface): a plane, a sphere or a surface of
    /// revolution (a cone, a torus or other, its axis read from a circular edge of the face: this build of
    /// OpenCascade cannot give a cone's or a torus's axis).
    /// </summary>
    private static FeaFaceSurface? FeaFaceSurfaceOf(SurfDesc d, List<EdgeDesc> circles)
    {
        if (d.Type == "plane") return new FeaFaceSurface { Kind = "plane", N = d.D };
        if (d.Type == "sphere") return new FeaFaceSurface { Kind = "sphere", C = d.P };
        if (d.Type == "cylinder") return new FeaFaceSurface { Kind = "revolution", P = d.P, D = d.D, Cylinder = true };
        if (d.Type != "cone" && d.Type != "torus" && d.Type != "revolution") return null;
        var c = circles.FirstOrDefault(e => e.Center != null && e.Axis != null);
        return c != null ? new FeaFaceSurface { Kind = "revolution", P = c.Center!.Value, D = c.Axis!.Value, Cylinder = false } : null;
    }

    internal sealed class PathPiece
    {
        public List<Sh> Edges = new();
        public Vec2? A;
        public Vec2? B;
    }

    /// <summary>
    /// Orders path pieces end to end (sketch entities come in drawing order,
    /// and a wire is assembled edge by edge, so a piece drawn out of order was
    /// silently left out of the path).
    /// </summary>
    internal static List<PathPiece> ChainPieces(List<PathPiece> pieces)
    {
        if (pieces.Count < 2) return pieces;
        if (pieces.Any(p => p.A is null || p.B is null)) throw new FeatureError("A closed path must be a single curve");
        var size = 0.0;
        foreach (var p in pieces)
        {
            var pa = p.A!.Value;
            var pb = p.B!.Value;
            size = Math.Max(size, Math.Max(Math.Max(Math.Abs(pa.X), Math.Abs(pa.Y)), Math.Max(Math.Abs(pb.X), Math.Abs(pb.Y))));
        }
        var tol = 1e-6 * (1 + size);
        bool Same(Vec2 p, Vec2 q) => Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y)) < tol;
        var rest = pieces.Skip(1).ToList();
        var chain = new List<PathPiece> { pieces[0] };
        var head = pieces[0].A!.Value;
        var tail = pieces[0].B!.Value;
        while (rest.Count > 0)
        {
            var i = rest.FindIndex(p => Same(p.A!.Value, tail) || Same(p.B!.Value, tail) || Same(p.A!.Value, head) || Same(p.B!.Value, head));
            if (i < 0) throw new FeatureError("The path must be one connected chain of curves");
            var p = rest[i];
            rest.RemoveAt(i);
            if (Same(p.A!.Value, tail)) { chain.Add(p); tail = p.B!.Value; }
            else if (Same(p.B!.Value, tail)) { chain.Add(p); tail = p.A!.Value; }
            else if (Same(p.A!.Value, head)) { chain.Insert(0, p); head = p.B!.Value; }
            else { chain.Insert(0, p); head = p.A!.Value; }
        }
        return chain;
    }

    /// <summary>True when a generated solid has no volume to speak of.</summary>
    private static bool Flat(Sh tool)
    {
        var b = Occ.Bbox(tool);
        var size = b is { } v ? Vec.Dist(v.Min, v.Max) : 0;
        return !(Math.Abs(Occ.VolumeOf(tool)) > Math.Pow(size, 3) * 1e-9);
    }

    /// <summary>True when an operation on a solid left no material (empty, flat or inside-out).</summary>
    private static bool Degenerate(Sh body, Sh before)
    {
        if (Occ.IsEmpty(body)) return true;
        // Bodies without volume (imported surfaces) cannot be checked this way.
        var v0 = Math.Abs(Occ.VolumeOf(before));
        return v0 > 0 && !(Occ.VolumeOf(body) > v0 * 1e-6);
    }

    /// <summary>Rotates a point about an axis through p with unit direction d.</summary>
    internal static Vec3 RotatePoint(Vec3 q, Vec3 p, Vec3 d, double angle)
    {
        if (angle == 0) return q;
        var v = Vec.Sub(q, p);
        var c = Math.Cos(angle);
        var s = Math.Sin(angle);
        var k = Vec.Dot(d, v);
        var x = new Vec3(d.Y * v.Z - d.Z * v.Y, d.Z * v.X - d.X * v.Z, d.X * v.Y - d.Y * v.X);
        return Vec.Add(p, Vec.Add(Vec.Add(Vec.Scale(v, c), Vec.Scale(x, s)), Vec.Scale(d, k * (1 - c))));
    }

    /// <summary>Distance from a point to a profile segment.</summary>
    private static double Seg2Dist(Vec2 p, Seg2 s)
    {
        if (s.K == "line") return SegDist(p, s.A, s.B);
        if (s.K == "circle") return Math.Abs(Math.Sqrt((p.X - s.C.X) * (p.X - s.C.X) + (p.Y - s.C.Y) * (p.Y - s.C.Y)) - s.R);
        if (s.K == "arc")
        {
            // On the arc's sweep: distance to its circle; otherwise to an end.
            var ang = (Vec2 q) => Math.Atan2(q.Y - s.C.Y, q.X - s.C.X);
            var turn = (double from, double to) =>
            {
                var d = (s.Ccw ? to - from : from - to) % (2 * Math.PI);
                if (d < 0) d += 2 * Math.PI;
                return d;
            };
            if (turn(ang(s.A), ang(p)) <= turn(ang(s.A), ang(s.B))) return Math.Abs(Math.Sqrt((p.X - s.C.X) * (p.X - s.C.X) + (p.Y - s.C.Y) * (p.Y - s.C.Y)) - s.R);
            var da = Math.Sqrt((p.X - s.A.X) * (p.X - s.A.X) + (p.Y - s.A.Y) * (p.Y - s.A.Y));
            var db = Math.Sqrt((p.X - s.B.X) * (p.X - s.B.X) + (p.Y - s.B.Y) * (p.Y - s.B.Y));
            return Math.Min(da, db);
        }
        var poly = Profiles.SegPolyline(s);
        var best = double.PositiveInfinity;
        for (var i = 0; i + 1 < poly.Length; i++) best = Math.Min(best, SegDist(p, poly[i], poly[i + 1]));
        return best;
    }

    /// <summary>
    /// Radius of the largest circle inside a loop (and outside its holes): how
    /// far the profile can be inset before it vanishes. A grid search refined by
    /// pattern search; it can only come out slightly small.
    /// </summary>
    private static double Inradius(List<Seg2> outer, List<List<Seg2>> holes)
    {
        var outerPoly = outer.SelectMany(Profiles.SegPolyline).ToList();
        var holePolys = holes.Select(h => h.SelectMany(Profiles.SegPolyline).ToList()).ToList();
        var segs = outer.Concat(holes.SelectMany(h => h)).ToList();
        bool Inside(Vec2 p) => Profiles.PointInPoly(p, outerPoly) && !holePolys.Any(h => Profiles.PointInPoly(p, h));
        double Room(Vec2 p) => Inside(p) ? segs.Min(s => Seg2Dist(p, s)) : -1;
        var x0 = double.PositiveInfinity; var y0 = double.PositiveInfinity; var x1 = double.NegativeInfinity; var y1 = double.NegativeInfinity;
        foreach (var q in outerPoly)
        {
            x0 = Math.Min(x0, q.X); y0 = Math.Min(y0, q.Y);
            x1 = Math.Max(x1, q.X); y1 = Math.Max(y1, q.Y);
        }
        const int n = 32;
        var best = new Vec2((x0 + x1) / 2, (y0 + y1) / 2);
        var bestR = Room(best);
        for (var i = 0; i <= n; i++)
        {
            for (var j = 0; j <= n; j++)
            {
                var p = new Vec2(x0 + ((x1 - x0) * i) / n, y0 + ((y1 - y0) * j) / n);
                var r = Room(p);
                if (r > bestR) { best = p; bestR = r; }
            }
        }
        var size = Math.Max(x1 - x0, y1 - y0);
        for (var step = size / n; step > size * 1e-9;)
        {
            var moved = false;
            foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1) })
            {
                var p = new Vec2(best.X + dx * step, best.Y + dy * step);
                var r = Room(p);
                if (r > bestR) { best = p; bestR = r; moved = true; }
            }
            if (!moved) step /= 2;
        }
        return Math.Max(0, bestR);
    }

    private static double SegDist(Vec2 p, Vec2 a, Vec2 b)
    {
        var abx = b.X - a.X;
        var aby = b.Y - a.Y;
        var l2 = abx * abx + aby * aby;
        var t = l2 != 0 ? ((p.X - a.X) * abx + (p.Y - a.Y) * aby) / l2 : 0;
        t = Math.Max(0, Math.Min(1, t));
        var dx = p.X - a.X - abx * t;
        var dy = p.Y - a.Y - aby * t;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static string NearestName(List<(Vec3 M, string Name)> list, Vec3 p)
    {
        var best = list.Count > 0 ? list[0].Name : "x";
        var bd = double.PositiveInfinity;
        foreach (var e in list)
        {
            var d = Vec.Dist(e.M, p);
            if (d < bd) { bd = d; best = e.Name; }
        }
        return best;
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
