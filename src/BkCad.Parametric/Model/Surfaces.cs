// Ported from reference/everything/src/parametric/src/model/surfaces.ts (AGPL-3.0-only).
// Surface modeling features: names, parameters, references and factories.
// The geometry is built in src/kernel/surfaces.ts.

using System.Text.Json.Nodes;

namespace BkCad.Parametric.Model;

public static class Surfaces
{
    public static readonly IReadOnlyDictionary<FeatureType, string> SURFACE_LABELS = new Dictionary<FeatureType, string>
    {
        [FeatureType.surfaceExtrude] = "Extruded Surface",
        [FeatureType.surfaceRevolve] = "Revolved Surface",
        [FeatureType.surfaceSweep] = "Swept Surface",
        [FeatureType.surfaceLoft] = "Lofted Surface",
        [FeatureType.surfacePlanar] = "Planar Surface",
        [FeatureType.surfaceOffset] = "Offset Surface",
        [FeatureType.surfaceFill] = "Filled Surface",
        [FeatureType.surfaceTrim] = "Trim Surface",
        [FeatureType.surfaceExtend] = "Extend Surface",
        [FeatureType.surfaceKnit] = "Knit Surface",
        [FeatureType.thicken] = "Thicken",
        [FeatureType.surfaceCut] = "Cut With Surface",
        [FeatureType.deleteFace] = "Delete Face",
    };

    /// <summary>Base of the default names in the tree ("Surface-Extrude1", as other CAD systems name them).</summary>
    public static readonly IReadOnlyDictionary<FeatureType, string> SURFACE_BASE_NAMES = new Dictionary<FeatureType, string>
    {
        [FeatureType.surfaceExtrude] = "Surface-Extrude",
        [FeatureType.surfaceRevolve] = "Surface-Revolve",
        [FeatureType.surfaceSweep] = "Surface-Sweep",
        [FeatureType.surfaceLoft] = "Surface-Loft",
        [FeatureType.surfacePlanar] = "Surface-Plane",
        [FeatureType.surfaceOffset] = "Surface-Offset",
        [FeatureType.surfaceFill] = "Surface-Fill",
        [FeatureType.surfaceTrim] = "Surface-Trim",
        [FeatureType.surfaceExtend] = "Surface-Extend",
        [FeatureType.surfaceKnit] = "Surface-Knit",
        [FeatureType.thicken] = "Thicken",
        [FeatureType.surfaceCut] = "SurfaceCut",
        [FeatureType.deleteFace] = "Delete Face",
    };

    public static readonly HashSet<FeatureType> SURFACE_TYPES = new(SURFACE_LABELS.Keys);

    /// <summary>The feature that made a surface body: its id before any ".n" ("f7.2" is f7's second body).</summary>
    public static string BodyFeatureOf(string body) => body.Split('.')[0];

    public static bool IsSurfaceFeature(Feature f) => SURFACE_TYPES.Contains(f.Type);
    public static bool IsSurfaceFeature(FeatureType t) => SURFACE_TYPES.Contains(t);

    /// <summary>Surface features whose result is a surface body (shown, hidden and picked like one).</summary>
    public static bool MakesSurfaceBody(Feature f)
    {
        if (!IsSurfaceFeature(f)) return false;
        if (f.Type == FeatureType.thicken || f.Type == FeatureType.surfaceCut) return false;
        if (f is SurfaceKnitFeature k) return !k.Solid;
        if (f is DeleteFaceFeature d) return d.Mode == "delete";
        return true;
    }

    public static readonly IReadOnlyDictionary<FeatureType, List<ParamField>> SURFACE_PARAM_FIELDS = new Dictionary<FeatureType, List<ParamField>>
    {
        [FeatureType.surfaceExtrude] = new() { new("depth", "length", "Depth"), new("dir2.depth", "length", "Depth (Direction 2)") },
        [FeatureType.surfaceRevolve] = new() { new("angle", "angle", "Angle") },
        [FeatureType.surfaceOffset] = new() { new("distance", "length", "Offset distance") },
        [FeatureType.surfaceExtend] = new() { new("distance", "length", "Distance") },
        [FeatureType.surfaceKnit] = new() { new("tolerance", "length", "Knit tolerance") },
        [FeatureType.thicken] = new() { new("thickness", "length", "Thickness") },
    };

    public static string SurfaceIcon(Feature f)
    {
        if (f is ThickenFeature t) return t.Cut ? "thickenCut" : "thicken";
        return JsonUtil.EnumName(f.Type);
    }

    /// <summary>Sketches a surface feature consumes (shown nested under it in the tree).</summary>
    public static List<string> SurfaceSketches(Feature f)
    {
        switch (f)
        {
            case SurfaceExtrudeFeature se: return string.IsNullOrEmpty(se.Sketch) ? new List<string>() : new List<string> { se.Sketch };
            case SurfaceRevolveFeature sr: return string.IsNullOrEmpty(sr.Sketch) ? new List<string>() : new List<string> { sr.Sketch };
            case SurfaceSweepFeature ss: return new[] { ss.Profile, ss.Path }.Where(x => !string.IsNullOrEmpty(x)).Select(x => x!).ToList();
            case SurfaceLoftFeature sl: return new List<string>(sl.Profiles);
            case SurfacePlanarFeature sp: return string.IsNullOrEmpty(sp.Sketch) ? new List<string>() : new List<string> { sp.Sketch };
            case SurfaceTrimFeature st: return st.Tool?.Kind == "sketch" && st.Tool.Sketch is not null ? new List<string> { st.Tool.Sketch } : new List<string>();
            default: return new List<string>();
        }
    }

    /// <summary>Calls the visitors with every reference of a surface feature (for dependencies).</summary>
    public static void SurfaceRefs(Feature f, Action<string> visitName, Action<PlaneRef?> visitPlane, Action<AxisRef?> visitAxis)
    {
        void Faces(List<FaceRef> l) { foreach (var r in l) visitName(r.Name); }
        void Edges(List<EdgeRef> l) { foreach (var r in l) visitName(r.Name); }
        switch (f)
        {
            case SurfaceRevolveFeature sr: visitAxis(sr.Axis); break;
            case SurfacePlanarFeature sp: Edges(sp.Edges); break;
            case SurfaceOffsetFeature so: Faces(so.Faces); break;
            case SurfaceFillFeature sf: Edges(sf.Edges); break;
            case SurfaceTrimFeature st:
                Faces(st.Faces);
                if (st.Tool?.Kind == "plane") visitPlane(st.Tool.Plane);
                else if (st.Tool?.Kind == "surface" && st.Tool.Face is not null) visitName(st.Tool.Face.Name);
                break;
            case SurfaceExtendFeature se: Edges(se.Edges); break;
            case SurfaceKnitFeature sk: Faces(sk.Faces); break;
            case ThickenFeature th: Faces(th.Faces); break;
            case SurfaceCutFeature sc: if (sc.Face is not null) visitName(sc.Face.Name); break;
            case DeleteFaceFeature df: Faces(df.Faces); break;
        }
    }

    // ---- validation of files ----

    private static bool obj(JsonNode? v) => v is JsonObject;
    private static bool id(JsonNode? v) => JsonUtil.Str(v) is { Length: > 0 };
    private static bool named(JsonNode? v) => obj(v) && JsonUtil.Str(v!.AsObject()["name"]) is not null;
    private static bool list(JsonNode? v, Func<JsonNode?, bool> item) => v is JsonArray a && a.All(item);
    private static bool optId(JsonNode? v) => v is null || (v is JsonValue jv && jv.GetValueKind() == System.Text.Json.JsonValueKind.Null) || JsonUtil.Str(v) is not null;
    private static bool vec3(JsonNode? v) => v is JsonArray a && a.Count == 3 && a.All(c => JsonUtil.Number(c) is { } n && double.IsFinite(n));
    private static bool param(JsonNode? v) => (JsonUtil.Number(v) is { } n && double.IsFinite(n)) || JsonUtil.Str(v) is not null;
    private static bool oneOf(JsonNode? v, string[] values) => JsonUtil.Str(v) is { } s && values.Contains(s);

    /// <summary>
    /// Whether a surface feature from a file has the fields the rebuild, the tree
    /// and the panels walk. `plane` and `axis` are the validators of the other features.
    /// </summary>
    public static bool ValidSurfaceFeature(JsonObject r, Func<JsonNode?, bool> plane, Func<JsonNode?, bool> axis)
    {
        var typeStr = JsonUtil.Str(r["type"]);
        if (!Enum.TryParse<FeatureType>(typeStr, true, out var ft) || JsonUtil.EnumName(ft) != typeStr) return true;
        switch (ft)
        {
            case FeatureType.surfaceExtrude:
                return JsonUtil.Str(r["sketch"]) is not null && oneOf(r["end"], new[] { "blind", "midPlane" }) && param(r["depth"])
                    && (r["dir2"] is null || (obj(r["dir2"]) && param(r["dir2"]!.AsObject()["depth"])));
            case FeatureType.surfaceRevolve:
                return JsonUtil.Str(r["sketch"]) is not null && axis(r["axis"]) && oneOf(r["end"], new[] { "blind", "midPlane" }) && param(r["angle"]);
            case FeatureType.surfaceSweep:
                return optId(r["profile"]) && optId(r["path"]);
            case FeatureType.surfaceLoft:
                return list(r["profiles"], id);
            case FeatureType.surfacePlanar:
                return optId(r["sketch"]) && list(r["edges"], named);
            case FeatureType.surfaceOffset:
                return list(r["faces"], named) && param(r["distance"]);
            case FeatureType.surfaceFill:
                return list(r["edges"], named);
            case FeatureType.surfaceTrim:
            {
                var t = r["tool"];
                var toolOk = t is null || (obj(t) && (
                    (JsonUtil.Str(t!.AsObject()["kind"]) == "sketch" && JsonUtil.Str(t.AsObject()["sketch"]) is not null) ||
                    (JsonUtil.Str(t.AsObject()["kind"]) == "plane" && t.AsObject()["plane"] is not null && plane(t.AsObject()["plane"])) ||
                    (JsonUtil.Str(t.AsObject()["kind"]) == "surface" && named(t.AsObject()["face"]))));
                return list(r["faces"], named) && toolOk && list(r["keep"], vec3);
            }
            case FeatureType.surfaceExtend:
                return list(r["edges"], named) && param(r["distance"]) && oneOf(r["mode"], new[] { "same", "linear" });
            case FeatureType.surfaceKnit:
                return list(r["faces"], named) && param(r["tolerance"]);
            case FeatureType.thicken:
                return list(r["faces"], named) && param(r["thickness"]) && oneOf(r["side"], new[] { "front", "back", "both" });
            case FeatureType.surfaceCut:
                return r["face"] is null || named(r["face"]);
            case FeatureType.deleteFace:
                return list(r["faces"], named) && oneOf(r["mode"], new[] { "delete", "patch" });
            default:
                return true;
        }
    }

    // ---- factories ----

    public static Feature NewSurfaceFeature(FeatureType type, string fid, string name, double size)
    {
        Feature f = type switch
        {
            FeatureType.surfaceExtrude => new SurfaceExtrudeFeature { Sketch = "", End = "blind", Depth = size, Flip = false, Dir2 = null },
            FeatureType.surfaceRevolve => new SurfaceRevolveFeature { Sketch = "", Axis = null, End = "blind", Angle = 360, Flip = false },
            FeatureType.surfaceSweep => new SurfaceSweepFeature { Profile = null, Path = null },
            FeatureType.surfaceLoft => new SurfaceLoftFeature { Profiles = new(), Ruled = false },
            FeatureType.surfacePlanar => new SurfacePlanarFeature { Sketch = null, Edges = new() },
            FeatureType.surfaceOffset => new SurfaceOffsetFeature { Faces = new(), Distance = Math.Max(size / 10, 1), Flip = false },
            FeatureType.surfaceFill => new SurfaceFillFeature { Edges = new() },
            FeatureType.surfaceTrim => new SurfaceTrimFeature { Faces = new(), Tool = null, Keep = new(), Flip = false },
            FeatureType.surfaceExtend => new SurfaceExtendFeature { Edges = new(), Distance = Math.Max(size / 5, 1), Mode = "same" },
            FeatureType.surfaceKnit => new SurfaceKnitFeature { Faces = new(), Tolerance = 0.01, Solid = false },
            FeatureType.thicken => new ThickenFeature { Faces = new(), Thickness = Math.Max(size / 20, 1), Side = "front", Cut = false },
            FeatureType.surfaceCut => new SurfaceCutFeature { Face = null, Flip = false },
            FeatureType.deleteFace => new DeleteFaceFeature { Faces = new(), Mode = "delete" },
            _ => throw new ArgumentException($"not a surface type: {type}"),
        };
        f.Id = fid;
        f.Name = name;
        return f;
    }
}
