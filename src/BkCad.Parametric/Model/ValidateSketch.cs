// Ported from reference/everything/src/parametric/src/model/validate-sketch.ts (AGPL-3.0-only).
// Validate sketch structure at the file boundary. Invalid geometric values
// (such as conflicting dimensions) can still be shown as modeling errors;
// missing objects and broken references must not reach the editor or renderer.

using System.Text.Json.Nodes;

namespace BkCad.Parametric.Model;

public static class ValidateSketch
{
    private static bool Obj(JsonNode? v) => v is JsonObject;
    private static bool Id(JsonNode? v) => JsonUtil.Str(v) is { Length: > 0 };
    private static bool Vector(JsonNode? v, int size)
    {
        if (v is not JsonArray a || a.Count != size) return false;
        foreach (var c in a) if (JsonUtil.Number(c) is not { } n || !double.IsFinite(n)) return false;
        return true;
    }
    private static bool Has(JsonObject o, string key) => o.ContainsKey(key);
    private static bool OptionalBool(JsonObject o, string key) => !o.ContainsKey(key) || JsonUtil.Bool(o[key]) is not null;
    private static readonly HashSet<string> Relations = new() { "coincident", "horizontal", "vertical", "parallel", "perpendicular", "tangent", "equal", "concentric", "midpoint", "collinear", "fix", "symmetric" };

    private static bool Plane(JsonNode? v)
    {
        if (v is not JsonObject o) return false;
        var kind = JsonUtil.Str(o["kind"]);
        if (kind == "base") return JsonUtil.Str(o["plane"]) is "front" or "top" or "right";
        if (kind == "feature") return Id(o["id"]);
        if (kind != "face" || o["face"] is not JsonObject face || !Id(face["name"]) || face["sig"] is not JsonObject s) return false;
        return JsonUtil.Str(s["type"]) is not null && Vector(s["c"], 3) && JsonUtil.Number(s["area"]) is { } area && double.IsFinite(area)
            && (!Has(s, "n") || Vector(s["n"], 3)) && (!Has(o, "x") || Vector(o["x"], 3));
    }

    private static bool EdgeRef(JsonNode? v)
    {
        if (v is not JsonObject o || !Id(o["name"]) || o["sig"] is not JsonObject s) return false;
        return JsonUtil.Str(s["type"]) is not null && Vector(s["m"], 3) && JsonUtil.Number(s["len"]) is { } len && double.IsFinite(len);
    }

    /// <summary>A link to the model on an entity of type t.</summary>
    private static bool Ext(JsonObject e)
    {
        if (!e.ContainsKey("ext")) return true;
        if (e["ext"] is not JsonObject v) return false;
        var t = JsonUtil.Str(e["t"]);
        var kind = JsonUtil.Str(v["kind"]);
        if (kind == "edge") return t is "point" or "line" or "circle" or "arc" && EdgeRef(v["edge"]);
        if (kind == "vertex") return t == "point" && v["edges"] is JsonArray edges && edges.Count > 0 && edges.All(EdgeRef) && Vector(v["p"], 3);
        return false;
    }

    public static bool ValidSketch(JsonNode? sk)
    {
        if (sk is not JsonObject s || !Plane(s["plane"]) || s["entities"] is not JsonArray entitiesArr || s["constraints"] is not JsonArray constraints) return false;
        if (Has(s, "frame"))
        {
            if (s["frame"] is not JsonObject frame) return false;
            if (!new[] { "o", "x", "y", "n" }.All(k => Vector(frame[k], 3))) return false;
        }
        var entities = new Dictionary<string, string> { ["O"] = "point" };
        foreach (var en in entitiesArr)
        {
            if (en is not JsonObject e || !Id(e["id"]) || entities.ContainsKey(JsonUtil.Str(e["id"])!) || !OptionalBool(e, "construction") || !Ext(e)) return false;
            var t = JsonUtil.Str(e["t"]);
            switch (t)
            {
                case "point":
                    if (JsonUtil.Number(e["x"]) is not { } ex || !double.IsFinite(ex) || JsonUtil.Number(e["y"]) is not { } ey || !double.IsFinite(ey)) return false;
                    break;
                case "line": if (!Id(e["a"]) || !Id(e["b"])) return false; break;
                case "arc": if (!Id(e["a"]) || !Id(e["b"]) || !Id(e["c"])) return false; break;
                case "circle": if (!Id(e["c"]) || JsonUtil.Number(e["r"]) is not { } r || !double.IsFinite(r)) return false; break;
                case "spline":
                    if (e["pts"] is not JsonArray pts || pts.Count < 2 || !pts.All(Id)) return false;
                    break;
                default: return false;
            }
            entities[JsonUtil.Str(e["id"])!] = t!;
        }
        foreach (var en in entitiesArr)
        {
            var e = (JsonObject)en!;
            var t = JsonUtil.Str(e["t"]);
            JsonArray points = t switch
            {
                "line" => new JsonArray(e["a"]?.DeepClone(), e["b"]?.DeepClone()),
                "arc" => new JsonArray(e["a"]?.DeepClone(), e["b"]?.DeepClone(), e["c"]?.DeepClone()),
                "circle" => new JsonArray(e["c"]?.DeepClone()),
                "spline" => (JsonArray)e["pts"]!.DeepClone(),
                _ => new JsonArray(),
            };
            if (!points.All(p => entities.TryGetValue(JsonUtil.Str(p) ?? "", out var k) && k == "point")) return false;
        }
        var ids = new HashSet<string>(entities.Keys);
        foreach (var cn in constraints)
        {
            if (cn is not JsonObject c || !Id(c["id"]) || ids.Contains(JsonUtil.Str(c["id"])!) || c["refs"] is not JsonArray refs || refs.Count == 0
                || !refs.All(r => Id(r) && entities.ContainsKey(JsonUtil.Str(r)!))) return false;
            ids.Add(JsonUtil.Str(c["id"])!);
            var type = JsonUtil.Str(c["type"]);
            if (!ConstraintUtil.IsDimensionType(type ?? ""))
            {
                if (type is null || !Relations.Contains(type) || !OptionalBool(c, "internal")) return false;
                continue;
            }
            var valueStr = JsonUtil.Str(c["value"]);
            var valueNum = JsonUtil.Number(c["value"]);
            if (!(valueStr is not null || (valueNum is { } vn && double.IsFinite(vn))) || !Vector(c["at"], 2) || JsonUtil.Str(c["name"]) is null || !OptionalBool(c, "driven")) return false;
            if (Has(c, "sector"))
            {
                var sec = JsonUtil.Number(c["sector"]);
                if (sec is not { } sv || !double.IsFinite(sv) || sv != Math.Floor(sv) || sv < 0 || sv > 3) return false;
            }
            var kinds = refs.Select(r => entities[JsonUtil.Str(r)!]).ToList();
            if (type == "radius" || type == "diameter")
            {
                if (kinds.Count != 1 || kinds[0] is not ("circle" or "arc")) return false;
            }
            else if (type == "angle")
            {
                if (kinds.Count > 2 || !kinds.All(k => k == "line")) return false;
            }
            else if (kinds.Count == 1)
            {
                if (kinds[0] != "line") return false;
            }
            else if (kinds.Count != 2 || !kinds.All(k => k is "point" or "circle" or "arc" || (type == "distance" && k == "line"))) return false;
        }
        return true;
    }
}
