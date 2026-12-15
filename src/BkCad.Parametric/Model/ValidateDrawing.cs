// Ported from reference/everything/src/parametric/src/model/validate-drawing.ts (AGPL-3.0-only).

using System.Text.Json.Nodes;

namespace BkCad.Parametric.Model;

public static class ValidateDrawing
{
    private static readonly HashSet<string> Sheets = new() { "A4", "A3", "A2", "A1", "Letter", "Tabloid", "ANSI C", "ANSI D" };
    private static readonly HashSet<string> Kinds = new() { "front", "back", "left", "right", "top", "bottom", "isometric" };
    private static readonly HashSet<string> Types = new() { "model", "projected", "section", "detail", "auxiliary", "flat" };
    private static readonly HashSet<string> Sides = new() { "left", "right", "above", "below" };
    private static readonly HashSet<string> DimKinds = new() { "horizontal", "vertical", "aligned", "radius", "diameter", "angle" };
    private static readonly HashSet<string> RefAts = new() { "edge", "start", "end", "center" };

    private static bool Obj(JsonNode? v) => v is JsonObject;
    private static bool Finite(JsonNode? v) => JsonUtil.Number(v) is { } n && double.IsFinite(n);
    private static bool IsStr(JsonNode? v) => JsonUtil.Str(v) is not null;
    private static bool IsBool(JsonNode? v) => JsonUtil.Bool(v) is not null;

    private static bool Nums(JsonNode? v, int n)
    {
        if (v is not JsonArray a || a.Count != n) return false;
        foreach (var c in a) if (JsonUtil.Number(c) is not { } x || !double.IsFinite(x)) return false;
        return true;
    }
    private static bool Point(JsonNode? v) => Nums(v, 2);
    private static bool IsInt(JsonNode? v) => JsonUtil.Number(v) is { } n && double.IsFinite(n) && n == Math.Floor(n);

    private static bool Ref(JsonNode? v)
    {
        if (v is not JsonObject o) return false;
        return JsonUtil.Str(o["edge"]) is not null && JsonUtil.Str(o["at"]) is { } at && RefAts.Contains(at);
    }

    /// <summary>Check the sheet, every view and every annotation before a file can replace the open document.</summary>
    public static bool Valid(JsonNode? value)
    {
        if (value is not JsonObject d || JsonUtil.Str(d["sheet"]) is not { } sheet || !Sheets.Contains(sheet)
            || JsonUtil.Bool(d["landscape"]) is null || !(JsonUtil.Number(d["scale"]) is { } scale && double.IsFinite(scale) && scale > 0)
            || JsonUtil.Str(d["title"]) is null || JsonUtil.Str(d["drawnBy"]) is null || JsonUtil.Str(d["notes"]) is null
            || d["views"] is not JsonArray views) return false;
        if (d.ContainsKey("projection") && !(JsonUtil.Str(d["projection"]) is "third" or "first")) return false;
        if (d.ContainsKey("titleBlock") && !(JsonUtil.Str(d["titleBlock"]) is "basic" or "full")) return false;
        if (d.ContainsKey("revision") && !IsStr(d["revision"])) return false;
        var ids = new HashSet<string>();
        foreach (var vn in views)
        {
            if (vn is not JsonObject v || JsonUtil.Str(v["id"]) is not { Length: > 0 } id || ids.Contains(id)
                || JsonUtil.Str(v["kind"]) is not { } kind || !Kinds.Contains(kind) || !Finite(v["x"]) || !Finite(v["y"])
                || JsonUtil.Bool(v["hidden"]) is null || JsonUtil.Bool(v["dims"]) is null) return false;
            if (v.ContainsKey("type") && !(JsonUtil.Str(v["type"]) is { } t0 && Types.Contains(t0))) return false;
            if (v.ContainsKey("parent") && !(JsonUtil.Str(v["parent"]) is { Length: > 0 })) return false;
            if (v.ContainsKey("side") && !(JsonUtil.Str(v["side"]) is { } sd && Sides.Contains(sd))) return false;
            if (v.ContainsKey("line"))
            {
                if (!Nums(v["line"], 4)) return false;
                var l = (JsonArray)v["line"]!;
                var l0 = JsonUtil.Number(l[0])!.Value; var l1 = JsonUtil.Number(l[1])!.Value;
                var l2 = JsonUtil.Number(l[2])!.Value; var l3 = JsonUtil.Number(l[3])!.Value;
                if (l0 == l2 && l1 == l3) return false;
            }
            if (v.ContainsKey("circle") && !(Nums(v["circle"], 3) && JsonUtil.Number(((JsonArray)v["circle"]!)[2])!.Value > 0)) return false;
            if (v.ContainsKey("scale") && !(JsonUtil.Number(v["scale"]) is { } vs && double.IsFinite(vs) && vs > 0)) return false;
            if (v.ContainsKey("label") && !IsStr(v["label"])) return false;
            if (v.ContainsKey("tangent") && !IsBool(v["tangent"])) return false;
            if (v.ContainsKey("centerMarks") && !IsBool(v["centerMarks"])) return false;
            if (v.ContainsKey("source") && !IsStr(v["source"])) return false;
            var vtype = JsonUtil.Str(v["type"]);
            // A flat pattern view stands alone (its geometry is the flat pattern, not a direction).
            if (vtype == "flat" && v.ContainsKey("parent")) return false;
            // A view made from another names it, and what defines it.
            if (vtype is not null && vtype != "model" && vtype != "flat")
            {
                if (JsonUtil.Str(v["parent"]) is null) return false;
                if ((vtype == "section" || vtype == "auxiliary") && v["line"] is null) return false;
                if (vtype == "detail" && v["circle"] is null) return false;
            }
            ids.Add(id);
        }
        // Parents exist (a view whose parent is missing could not be drawn or edited).
        foreach (var vn in views)
        {
            var v = (JsonObject)vn!;
            if (JsonUtil.Str(v["parent"]) is { } parent && (!ids.Contains(parent) || parent == JsonUtil.Str(v["id"]))) return false;
        }
        // Nor do views made from each other in a loop.
        var parentOf = new Dictionary<string, string?>();
        foreach (var vn in views)
        {
            var v = (JsonObject)vn!;
            parentOf[JsonUtil.Str(v["id"])!] = JsonUtil.Str(v["parent"]);
        }
        var rooted = new HashSet<string>();
        foreach (var id in ids)
        {
            var chain = new HashSet<string>();
            string? p = id;
            while (p is not null && !rooted.Contains(p))
            {
                if (chain.Contains(p)) return false;
                chain.Add(p);
                p = parentOf.TryGetValue(p, out var pp) ? pp : null;
            }
            foreach (var c in chain) rooted.Add(c);
        }
        // Only a detail view can be made from a flat pattern view (it has no direction to project from).
        var flat = new HashSet<string>();
        foreach (var vn in views)
        {
            var v = (JsonObject)vn!;
            if (JsonUtil.Str(v["type"]) == "flat") flat.Add(JsonUtil.Str(v["id"])!);
        }
        foreach (var vn in views)
        {
            var v = (JsonObject)vn!;
            if (JsonUtil.Str(v["parent"]) is { } parent && flat.Contains(parent) && JsonUtil.Str(v["type"]) != "detail") return false;
        }
        if (d.ContainsKey("annotations"))
        {
            if (d["annotations"] is not JsonArray anns) return false;
            var aids = new HashSet<string>();
            foreach (var an in anns)
            {
                if (an is not JsonObject a || JsonUtil.Str(a["id"]) is not { Length: > 0 } aid || aids.Contains(aid)) return false;
                aids.Add(aid);
                if (a.ContainsKey("view") && !(JsonUtil.Str(a["view"]) is { } av && ids.Contains(av))) return false;
                switch (JsonUtil.Str(a["type"]))
                {
                    case "dimension":
                        if (JsonUtil.Str(a["view"]) is null || JsonUtil.Str(a["kind"]) is not { } ak || !DimKinds.Contains(ak) || a["refs"] is not JsonArray refs || refs.Count < 1 || refs.Count > 2
                            || !refs.All(Ref) || !Point(a["at"])
                            || (a.ContainsKey("decimals") && !(IsInt(a["decimals"]) && JsonUtil.Number(a["decimals"])!.Value >= 0 && JsonUtil.Number(a["decimals"])!.Value <= 8))
                            || (a.ContainsKey("prefix") && !IsStr(a["prefix"]))) return false;
                        break;
                    case "note":
                        if (JsonUtil.Str(a["text"]) is null || !Point(a["at"])
                            || (a.ContainsKey("leader") && !Point(a["leader"]))
                            || (a.ContainsKey("size") && !(Finite(a["size"]) && JsonUtil.Number(a["size"])!.Value > 0))) return false;
                        break;
                    case "centerMark":
                        if (JsonUtil.Str(a["view"]) is null || !Ref(a["ref"])) return false;
                        break;
                    case "centerline":
                        if (JsonUtil.Str(a["view"]) is null || a["refs"] is not JsonArray clrefs || clrefs.Count != 2 || !clrefs.All(Ref)) return false;
                        break;
                    case "holeCallout":
                    case "balloon":
                        if (JsonUtil.Str(a["view"]) is null || !Ref(a["ref"]) || !Point(a["at"])
                            || (a.ContainsKey("item") && !(IsInt(a["item"]) && JsonUtil.Number(a["item"])!.Value > 0))
                            || (a.ContainsKey("t") && !(Finite(a["t"]) && JsonUtil.Number(a["t"])!.Value >= 0 && JsonUtil.Number(a["t"])!.Value <= 1))) return false;
                        break;
                    case "bom":
                        if (!Point(a["at"]) || (a.ContainsKey("source") && !IsStr(a["source"])) || (a.ContainsKey("anchor") && JsonUtil.Str(a["anchor"]) != "bottomRight")) return false;
                        break;
                    case "cutList":
                        if (!Point(a["at"]) || (a.ContainsKey("anchor") && JsonUtil.Str(a["anchor"]) != "bottomRight")) return false;
                        break;
                    default:
                        return false;
                }
            }
        }
        return true;
    }
}
