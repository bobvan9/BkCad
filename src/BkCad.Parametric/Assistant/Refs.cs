// Ported from reference/everything/src/parametric/src/assistant/refs.ts (AGPL-3.0-only).
// Names the model uses for things in the part, and the document references
// they stand for. Features are named by id or display name; faces and edges by
// their topological names from the last rebuild (find_geometry lists them);
// planes and axes by short specs:
//   plane: "front" | "top" | "right" | a reference plane feature | a planar face name
//   axis:  "x" | "y" | "z" | an edge name | a face name | { sketch, line }

using System.Text.Json.Nodes;
using BkCad.Parametric.App;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Assistant;

public sealed class Refs
{
    private static readonly IReadOnlyDictionary<string, string> AXIS_ALIASES = new Dictionary<string, string>
    {
        ["x"] = "x", ["x axis"] = "x", ["x-axis"] = "x",
        ["y"] = "y", ["y axis"] = "y", ["y-axis"] = "y",
        ["z"] = "z", ["z axis"] = "z", ["z-axis"] = "z",
    };

    private readonly AssistantHost host;

    public Refs(AssistantHost host) => this.host = host;

    private List<Feature> features => host.Store.Doc.Features;

    /// <summary>Up to n names closest to a wanted one (shared prefix, then edit distance).</summary>
    private static List<string> Similar(string want, List<string> names, int n = 6)
    {
        var w = want.ToLowerInvariant();
        int Score(string s)
        {
            var t = s.ToLowerInvariant();
            if (t.Contains(w) || w.Contains(t)) return 0;
            int p = 0;
            while (p < t.Length && p < w.Length && t[p] == w[p]) p++;
            return 100 - p;
        }
        return names.Distinct().OrderBy(Score).Take(n).ToList();
    }

    /// <summary>A feature by id or display name (case-insensitive).</summary>
    public Feature Feature(JsonNode? v, string what = "feature")
    {
        var s = Args.Str(v);
        if (s.Length == 0) throw new ToolError($"{what}: give a feature id or name");
        var f = features.FirstOrDefault(x => x.Id == s) ?? features.FirstOrDefault(x => x.Name.Equals(s, StringComparison.OrdinalIgnoreCase));
        if (f is null)
        {
            var list = features.Select(x => $"{x.Id} ({x.Name})").ToList();
            throw new ToolError($"{what}: no feature \"{s}\". Features: {(list.Count > 0 ? string.Join(", ", list) : "none yet")}");
        }
        return f;
    }

    /// <summary>
    /// A display name to give a feature (self, when renaming one). A name another
    /// feature or a base plane answers to is refused: references by name would
    /// find that one instead.
    /// </summary>
    public string NewName(JsonNode? v, Feature? self = null, string what = "name")
    {
        var s = Args.Str(v);
        var low = s.ToLowerInvariant();
        if (self != null && (low == self.Name.ToLowerInvariant() || low == self.Id.ToLowerInvariant())) return s;
        if (Planes.BASE_PLANE_ALIASES.TryGetValue(low, out var basePlane))
            throw new ToolError($"{what}: \"{s}\" names the base plane {basePlane}, so plane arguments would mean that plane. Choose another name.");
        var id = features.FirstOrDefault(x => x.Id.ToLowerInvariant() == low);
        if (id != null) throw new ToolError($"{what}: \"{s}\" is the id of {id.Id} ({id.Name}). Choose another name.");
        var named = features.FirstOrDefault(x => !ReferenceEquals(x, self) && x.Name.ToLowerInvariant() == low);
        if (named != null) throw new ToolError($"{what}: \"{s}\" is already the name of {named.Id}. Choose another name.");
        return s;
    }

    public SketchFeature Sketch(JsonNode? v, string what = "sketch")
    {
        var f = Feature(v, what);
        if (f.Type != FeatureType.sketch) throw new ToolError($"{what}: {f.Id} ({f.Name}) is a {f.Type}, not a sketch");
        return (SketchFeature)f;
    }

    public List<Feature> Features_(JsonNode? v, string what)
    {
        var list = Args.ListOrEmptyStr(v);
        return list.Select((x, i) => Feature(x, $"{what}[{i}]")).ToList();
    }

    public FaceInfo FaceInfo(JsonNode? v, string what = "face")
    {
        var s = Args.Str(v);
        var faces = host.Faces;
        var f = faces.FirstOrDefault(x => x.Name == s);
        if (f != null) return f;
        if (faces.Count == 0) throw new ToolError($"{what}: the part has no faces yet");
        throw new ToolError($"{what}: no face named \"{s}\" in the current model. Similar names: {string.Join(", ", Similar(s, faces.Select(x => x.Name).ToList()))}. Use find_geometry to list faces.");
    }

    public EdgeInfo EdgeInfo(JsonNode? v, string what = "edge")
    {
        var s = Args.Str(v);
        var edges = host.Edges;
        var e = edges.FirstOrDefault(x => x.Name == s);
        if (e != null) return e;
        if (edges.Count == 0) throw new ToolError($"{what}: the part has no edges yet");
        throw new ToolError($"{what}: no edge named \"{s}\" in the current model. Similar names: {string.Join(", ", Similar(s, edges.Select(x => x.Name).ToList()))}. Use find_geometry to list edges.");
    }

    /// <summary>The error for a name that is neither a face nor an edge (measure takes either).</summary>
    public ToolError NoFaceOrEdge(string s, string what)
    {
        var names = host.Faces.Select(x => x.Name).Concat(host.Edges.Select(x => x.Name)).ToList();
        if (names.Count == 0) return new ToolError($"{what}: the part has no faces or edges yet");
        return new ToolError($"{what}: no face or edge named \"{s}\" in the current model. Similar names: {string.Join(", ", Similar(s, names))}. Use find_geometry to list faces and edges.");
    }

    // A name a feature already stores keeps its reference: what it names may be gone
    // from the final body (a fillet's own edges), and the model gives back what get_model said.
    public List<FaceRef> FaceRefs(JsonNode? v, string what, List<FaceRef>? stored = null)
    {
        stored ??= new List<FaceRef>();
        var list = Args.ListOrEmptyStr(v);
        return list.Select((x, i) => stored.FirstOrDefault(r => r.Name == Args.Str(x)) ?? SelItem.FaceRefOf(FaceInfo(x, $"{what}[{i}]"))).ToList();
    }

    public List<EdgeRef> EdgeRefs(JsonNode? v, string what, List<EdgeRef>? stored = null)
    {
        stored ??= new List<EdgeRef>();
        var list = Args.ListOrEmptyStr(v);
        return list.Select((x, i) => stored.FirstOrDefault(r => r.Name == Args.Str(x)) ?? SelItem.EdgeRefOf(EdgeInfo(x, $"{what}[{i}]"))).ToList();
    }

    public PlaneRef Plane(JsonNode? v, string what = "plane", PlaneRef? stored = null)
    {
        var s = Args.Str(v);
        if (s.Length == 0) throw new ToolError($"{what}: give \"front\", \"top\", \"right\", a reference plane feature or a planar face name");
        if (stored?.Kind == "face" && stored.Face?.Name == s) return stored;
        if (Planes.BASE_PLANE_ALIASES.TryGetValue(s.ToLowerInvariant(), out var basePlane)) return PlaneRef.OfBase(basePlane);
        var feat = features.FirstOrDefault(x => x.Id == s) ?? features.FirstOrDefault(x => x.Name.Equals(s, StringComparison.OrdinalIgnoreCase));
        if (feat != null)
        {
            if (feat.Type != FeatureType.plane) throw new ToolError($"{what}: {feat.Id} ({feat.Name}) is a {feat.Type}; only reference planes (add_plane), base planes and planar faces can be used");
            return PlaneRef.OfFeature(feat.Id);
        }
        var face = host.Faces.FirstOrDefault(x => x.Name == s);
        if (face != null)
        {
            if (face.Type != "plane") throw new ToolError($"{what}: face {s} is {face.Type}, not planar");
            return SelItem.FacePlaneRef(face);
        }
        throw new ToolError($"{what}: \"{s}\" is not a base plane (front, top, right), a reference plane or a face of the current model");
    }

    public AxisRef Axis(JsonNode? v, string what = "axis", AxisRef? stored = null)
    {
        if ((stored?.Kind == "edge" || stored?.Kind == "face") && AxisSpecText(stored) == Args.Str(v)) return stored;
        if (v is JsonObject o)
        {
            if (o["sketch"] != null && o["line"] != null)
            {
                var sk = Sketch(o["sketch"], $"{what}.sketch");
                var id = Args.Str(o["line"]);
                var e = sk.Entities.FirstOrDefault(x => x.Id == id);
                if (e is null || e.T != "line") throw new ToolError($"{what}.line: {sk.Id} has no line \"{id}\"");
                return AxisRef.OfSketchLine(sk.Id, id);
            }
            if (o["edge"] != null) return Axis(o["edge"], what, stored);
            if (o["face"] != null) return Axis(o["face"], what, stored);
            if (o["base"] != null) return Axis(o["base"], what);
        }
        var s = Args.Str(v);
        if (s.Length == 0) throw new ToolError($"{what}: give \"x\", \"y\", \"z\", an edge name, a face name or {{ \"sketch\": id, \"line\": id }}");
        if (AXIS_ALIASES.TryGetValue(s.ToLowerInvariant(), out var ax)) return AxisRef.OfBase(ax);
        var edge = host.Edges.FirstOrDefault(x => x.Name == s);
        if (edge != null)
        {
            if (edge.Type != "line" && edge.Type != "circle") throw new ToolError($"{what}: edge {s} is {edge.Type}; use a straight or circular edge");
            return AxisRef.OfEdge(SelItem.EdgeRefOf(edge));
        }
        var face = host.Faces.FirstOrDefault(x => x.Name == s);
        if (face != null)
        {
            if (face.Type != "plane" && face.Type != "cylinder" && face.Type != "sphere") throw new ToolError($"{what}: face {s} is {face.Type}; use a planar or cylindrical face");
            return AxisRef.OfFace(SelItem.FaceRefOf(face));
        }
        throw new ToolError($"{what}: \"{s}\" is not x, y, z or an edge or face of the current model");
    }

    /// <summary>The frame a plane reference resolves to now.</summary>
    public Frame? PlaneFrame(PlaneRef r)
    {
        if (r.Kind == "base") return Planes.BASE_FRAMES[r.Plane];
        if (r.Kind == "feature") return host.Frames.TryGetValue(r.Id ?? "", out var fr) ? fr : null;
        var face = host.Faces.FirstOrDefault(x => x.Name == r.Face?.Name);
        if (face?.Frame is Frame ff) return r.X is Vec3 x ? Planes.PlaneFrame(ff.O, ff.N, x) : ff;
        return null;
    }

    public Frame? SketchFrame(SketchFeature sk)
    {
        if (host.Frames.TryGetValue(sk.Id, out var fr)) return fr;
        if (sk.Plane.Kind == "base") return Planes.BASE_FRAMES[sk.Plane.Plane];
        return sk.Frame ?? null;
    }

    // ---- references back to the names the model uses ----

    public static string? PlaneSpec(PlaneRef? r)
    {
        if (r is null) return null;
        if (r.Kind == "base") return r.Plane.ToString();
        if (r.Kind == "feature") return r.Id;
        return r.Face?.Name;
    }

    public static JsonNode? AxisSpec(AxisRef? r)
    {
        if (r is null) return null;
        switch (r.Kind)
        {
            case "base": return JsonValue.Create(r.Axis);
            case "edge": return JsonValue.Create(r.Edge?.Name);
            case "face": return JsonValue.Create(r.Face?.Name);
            case "sketchLine": return new JsonObject { ["sketch"] = r.Sketch, ["line"] = r.Entity };
        }
        return null;
    }

    /// <summary>The axis spec as text for the kinds that are named by one, else null (sketch lines are objects).</summary>
    public static string? AxisSpecText(AxisRef? r) => r?.Kind switch
    {
        "base" => r.Axis,
        "edge" => r.Edge?.Name,
        "face" => r.Face?.Name,
        _ => null,
    };
}
