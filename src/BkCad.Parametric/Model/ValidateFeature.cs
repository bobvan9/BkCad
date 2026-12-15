// Ported from reference/everything/src/parametric/src/model/validate-feature.ts (AGPL-3.0-only).
// Validate the references of features other than sketches at the file
// boundary. The feature tree, delete checks and the rebuild walk these lists
// and references, so a missing list or a reference without a name broke the
// app after the file had replaced the open document.

using System.Text.Json.Nodes;

namespace BkCad.Parametric.Model;

public static class ValidateFeature
{
    private static bool Obj(JsonNode? v) => v is JsonObject;
    private static bool Id(JsonNode? v) => JsonUtil.Str(v) is { Length: > 0 };
    private static bool Named(JsonNode? v) => v is JsonObject o && JsonUtil.Str(o["name"]) is not null;
    private static bool Num(JsonNode? v) => JsonUtil.Number(v) is { } n && double.IsFinite(n);

    // Face and edge references: a name, and a geometric signature that panels show
    // ("Edge (line)") and the rebuild falls back on to tell split faces apart. A
    // reference whose signature is missing or partly damaged still opens: the
    // missing values are filled with neutral ones (no type, no position), so the
    // panel says "Edge" and the rebuild finds the reference by its name, or says it
    // is gone. Only a reference or signature that is not an object is refused.
    private static JsonObject? SigOf(JsonNode? v)
    {
        if (!Named(v)) return null;
        var r = (JsonObject)v!;
        if (r["sig"] is null) r["sig"] = new JsonObject();
        return r["sig"] as JsonObject;
    }

    private static bool FaceRef(JsonNode? v)
    {
        var s = SigOf(v);
        if (s is null) return false;
        if (JsonUtil.Str(s["type"]) is null) s["type"] = "";
        if (!Vec3Ok(s["c"])) s["c"] = new JsonArray(0, 0, 0);
        if (!Num(s["area"])) s["area"] = 0;
        if (s["n"] is not null && !Vec3Ok(s["n"])) s.Remove("n");
        return true;
    }

    private static bool EdgeRef(JsonNode? v)
    {
        var s = SigOf(v);
        if (s is null) return false;
        if (JsonUtil.Str(s["type"]) is null) s["type"] = "";
        if (!Vec3Ok(s["m"])) s["m"] = new JsonArray(0, 0, 0);
        if (!Num(s["len"])) s["len"] = 0;
        return true;
    }

    private static bool List(JsonNode? v, Func<JsonNode?, bool> item) => v is JsonArray a && a.All(item);

    // A feature's own sketch may be '' (a panel or the Assistant creates it before a
    // sketch is picked); the rebuild reports that feature instead of failing the file.
    private static bool SketchId(JsonNode? v) => JsonUtil.Str(v) is not null;

    private static bool Vec3Ok(JsonNode? v) => v is JsonArray a && a.Count == 3 && a.All(c => JsonUtil.Number(c) is { } n && double.IsFinite(n));

    private static bool Plane(JsonNode? v)
    {
        if (v is null) return true;
        if (v is not JsonObject o) return false;
        var kind = JsonUtil.Str(o["kind"]);
        if (kind == "base") return JsonUtil.Str(o["plane"]) is "front" or "top" or "right";
        if (kind == "feature") return Id(o["id"]);
        return kind == "face" && FaceRef(o["face"]) && (o["x"] is null || Vec3Ok(o["x"]));
    }

    private static bool Axis(JsonNode? v)
    {
        if (v is null) return true;
        if (v is not JsonObject o) return false;
        var kind = JsonUtil.Str(o["kind"]);
        if (kind == "base") return JsonUtil.Str(o["axis"]) is "x" or "y" or "z";
        if (kind == "edge") return EdgeRef(o["edge"]);
        if (kind == "face") return FaceRef(o["face"]);
        return kind == "sketchLine" && Id(o["sketch"]) && Id(o["entity"]);
    }

    private static bool PatternDir(JsonNode? v) => v is JsonObject o && Axis(o["ref"]);

    // Weldments: segments of layout sketches and members of structural member features.
    private static bool Segment(JsonNode? v) => v is JsonObject o && Id(o["sketch"]) && Id(o["entity"]);
    private static bool Group(JsonNode? v) => v is JsonObject o && List(o["segments"], Segment);
    private static bool MemberRef(JsonNode? v) => v is JsonObject o && Id(o["feature"]) && JsonUtil.Str(o["member"]) is not null;
    private static bool Text(JsonNode? v) => JsonUtil.Str(v) is not null;
    private static bool OneOf(JsonNode? v, params string[] values) => JsonUtil.Str(v) is { } s && values.Contains(s);

    /// <summary>
    /// The face and edge references of any feature type (every "faces" and "edges"
    /// list, and a single "face"), with damaged signatures repaired in place.
    /// </summary>
    private static bool RefsValid(JsonObject r)
    {
        if (r["edges"] is JsonArray && !((JsonArray)r["edges"]!).All(EdgeRef)) return false;
        if (r["faces"] is JsonArray && !((JsonArray)r["faces"]!).All(FaceRef)) return false;
        if (r["face"] is not null && !FaceRef(r["face"])) return false;
        return !(r["tool"] is JsonObject tool && tool["face"] is not null && !FaceRef(tool["face"]));
    }

    public static bool ValidFeature(JsonNode? f)
    {
        if (f is not JsonObject r) return false;
        if (!RefsValid(r)) return false;
        var typeStr = JsonUtil.Str(r["type"]);
        if (typeStr is null) return true;
        var ft = Cam.ParseEnum<FeatureType>(typeStr);
        if (Surfaces.IsSurfaceFeature(ft)) return Surfaces.ValidSurfaceFeature(r, Plane, Axis);
        switch (typeStr)
        {
            case "extrude":
            case "hole":
                return SketchId(r["sketch"]);
            case "revolve":
                return SketchId(r["sketch"]) && Axis(r["axis"]);
            case "fillet":
            case "chamfer":
                return List(r["edges"], Named) && List(r["faces"], Named);
            case "shell":
                return List(r["faces"], Named);
            case "draft":
                return List(r["faces"], Named) && Plane(r["neutral"]);
            case "mirror":
                return List(r["seeds"], Id) && Plane(r["plane"]);
            case "plane":
                return Plane(r["ref"]);
            case "linearPattern":
                return List(r["seeds"], Id) && PatternDir(r["dir1"]) && (r["dir2"] is null || PatternDir(r["dir2"]));
            case "circularPattern":
                return List(r["seeds"], Id) && Axis(r["axis"]);
            case "loft":
                return List(r["profiles"], Id);
            case "sweep":
                return (r["profile"] is null || Id(r["profile"])) && (r["path"] is null || Id(r["path"]));
            case "baseFlange":
            case "edgeFlange":
            case "sketchedBend":
            case "hem":
                return SheetMetal.ValidSheetMetalFeature(r);
            case "structuralMember":
                return Text(r["standard"]) && Text(r["profile"]) && Text(r["size"]) && Text(r["pierce"]) && List(r["groups"], Group) && OneOf(r["corner"], "miter", "butt1", "butt2");
            case "trimExtend":
                return List(r["members"], MemberRef) && List(r["boundaryMembers"], MemberRef) && List(r["faces"], Named) && OneOf(r["boundary"], "faces", "members");
            case "endCap":
                return List(r["faces"], Named);
            case "gusset":
                return List(r["faces"], Named) && OneOf(r["shape"], "triangular", "polygonal") && OneOf(r["location"], "center", "side1", "side2");
            case "weldBead":
                return List(r["edges"], Named);
            default:
                return true;
        }
    }
}
