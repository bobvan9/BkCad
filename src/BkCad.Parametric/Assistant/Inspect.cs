// Ported from reference/everything/src/parametric/src/assistant/inspect.ts (AGPL-3.0-only).
// Text descriptions of the part for the model: feature list with status,
// variables, body summary, faces and edges, selection and mode. Compact and
// exact: every name and id the tools accept appears as written.

using System.Text.Json;
using System.Text.Json.Nodes;
using BkCad.Parametric.App;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Assistant;

public sealed class FindGeometryOptions
{
    public string Kind { get; set; } = "faces"; // faces | edges
    public string? Feature { get; set; }
    public string? Type { get; set; }
    public Vec3? Normal { get; set; }
    public Vec3? Direction { get; set; }
    public string? OfFace { get; set; }
    public Vec3? Near { get; set; }
    public string? NameContains { get; set; }
    public int Limit { get; set; } = 60;
}

public sealed class Inspector
{
    private const char ELL = (char)0x2026;

    private readonly AssistantHost host;
    private readonly Units u;
    public readonly Refs refs;
    public readonly FeatureCodec codec;

    public Inspector(AssistantHost host, Units u)
    {
        this.host = host;
        this.u = u;
        refs = new Refs(host);
        codec = new FeatureCodec(u, refs);
    }

    private PartDocument doc => host.Store.Doc;

    /// <summary>Errors of built features (id → message).</summary>
    public Dictionary<string, string> Errors()
    {
        var output = new Dictionary<string, string>();
        var n = host.Store.BuiltCount;
        foreach (var f in doc.Features.Take(n))
        {
            if (f.Suppressed == true) continue;
            var s = host.FeatureStatus(f.Id);
            if (s != null && !s.Ok) output[f.Id] = s.Error ?? "failed";
        }
        return output;
    }

    /// <summary>Warnings of built features (id → message).</summary>
    public Dictionary<string, string> Warnings()
    {
        var output = new Dictionary<string, string>();
        foreach (var f in doc.Features.Take(host.Store.BuiltCount))
        {
            var w = f.Suppressed == true ? null : host.FeatureStatus(f.Id)?.Warning;
            if (!string.IsNullOrEmpty(w)) output[f.Id] = w;
        }
        return output;
    }

    public string Status(Feature f, int index)
    {
        if (f.Suppressed == true) return "suppressed";
        if (index >= host.Store.BuiltCount) return "rolled back (not built)";
        var s = host.FeatureStatus(f.Id);
        if (s is null) return "not built yet";
        if (s.Suppressed == true) return "suppressed (it depends on a suppressed feature)";
        if (!s.Ok) return $"ERROR: {s.Error}";
        return !string.IsNullOrEmpty(s.Warning) ? $"ok, warning: {s.Warning}" : "ok";
    }

    private static JsonNode? DropEmpty(JsonNode? v)
    {
        if (v is null) return null;
        if (v is JsonObject o)
        {
            var res = new JsonObject();
            foreach (var kv in o)
            {
                var val = DropEmpty(kv.Value);
                if (val is null) continue;
                res[kv.Key] = val;
            }
            return res;
        }
        if (v is JsonArray arr)
        {
            var res = new JsonArray();
            foreach (var item in arr)
            {
                var val = DropEmpty(item);
                res.Add(val);
            }
            return res;
        }
        var jv = (JsonValue)v;
        var kind = jv.GetValueKind();
        if (kind is JsonValueKind.Null or JsonValueKind.False) return null;
        if (kind is JsonValueKind.True or JsonValueKind.Number) return jv.DeepClone();
        return jv.DeepClone();
    }

    /// <summary>JSON as JSON.stringify(args, replacer) writes it: dropping undefined, null, false and empty arrays.</summary>
    public static string CompactArgs(JsonObject args)
    {
        var walked = DropEmpty(args);
        if (walked is JsonObject o && o.Count == 0 && args.Count > 0)
        {
            // An object whose every member was dropped still serializes as {}.
        }
        return walked is null ? "{}" : JsonSerializer.Serialize(walked, Agent.JsonWriteOptions);
    }

    /// <summary>One line per feature: id, name, type, arguments and status.</summary>
    public string FeatureLine(Feature f, int index)
    {
        string what;
        if (f.Type == FeatureType.sketch)
        {
            var sk = (SketchFeature)f;
            var users = doc.Features.Where(x => Features.ConsumedSketches(x).Contains(f.Id)).Select(x => x.Id).ToList();
            what = $"sketch on {PlaneName(Refs.PlaneSpec(sk.Plane))}, {sk.Entities.Count} entities, {sk.Constraints.Count} constraints{(users.Count > 0 ? $", used by {string.Join(", ", users)}" : ", unused")}";
        }
        else
        {
            var args = codec.Args(f);
            what = $"{f.Type} {CompactArgs(args)}";
            if (what.Length > 400) what = what[..397] + ELL;
        }
        return $"{f.Id} \"{f.Name}\" {what}{(f.Hidden == true ? " [hidden]" : "")} → {Status(f, index)}";
    }

    public string PlaneName(string? spec)
    {
        if (string.IsNullOrEmpty(spec)) return "no plane";
        if (spec is "front" or "top" or "right")
        {
            var bp = spec == "front" ? BasePlane.front : spec == "top" ? BasePlane.top : BasePlane.right;
            return $"{Planes.BASE_PLANE_NAMES[bp]} ({spec})";
        }
        var f = doc.Features.FirstOrDefault(x => x.Id == spec);
        return f != null ? $"{f.Name} ({f.Id})" : $"face {spec}";
    }

    public string VariablesText()
    {
        var vars = doc.Variables;
        if (vars.Count == 0) return "Global variables: none.";
        var (values, errors) = Expr.EvaluateVariables(vars.Select(v => (v.Name, v.Expr)).ToList());
        var items = vars.Select(v =>
            $"- {v.Name} = {v.Expr}{(errors.TryGetValue(v.Name, out var err) ? $"  ERROR: {err}" : values.TryGetValue(v.Name, out var val) && Js.Num(val) != v.Expr ? $"  (= {Units.Num(val)})" : "")}");
        return $"Global variables (values in display units):\n{string.Join("\n", items)}";
    }

    public string BodyText()
    {
        var b = host.Bbox;
        if (b is null) return "Body: none yet (nothing solid has been built).";
        var u = this.u;
        double[] lo = { b.Min.X, b.Min.Y, b.Min.Z };
        double[] hi = { b.Max.X, b.Max.Y, b.Max.Z };
        var size = Enumerable.Range(0, 3).Select(i => u.Len(hi[i] - lo[i])).ToList();
        // Faces and edges of surface bodies come after the solid's: counted apart, as they are not part of it.
        var faces = host.Faces.Count(f => string.IsNullOrEmpty(f.Body));
        var edges = host.Edges.Count(e => string.IsNullOrEmpty(e.Body));
        var sheets = new HashSet<string>(host.Faces.Where(f => !string.IsNullOrEmpty(f.Body)).Select(f => f.Body!));
        var solid = faces > 0 ? $"{faces} faces, {edges} edges" : "no solid";
        var surfaces = sheets.Count > 0
            ? $"; {sheets.Count} surface bod{(sheets.Count == 1 ? "y" : "ies")} apart from the solid ({host.Faces.Count - faces} faces, {host.Edges.Count - edges} edges)"
            : "";
        return $"Body: {solid}{surfaces}; bounding box X {u.Len(lo[0])}{ELL}{u.Len(hi[0])}, Y {u.Len(lo[1])}{ELL}{u.Len(hi[1])}, Z {u.Len(lo[2])}{ELL}{u.Len(hi[2])} (size {string.Join(" × ", size)} {u.unit}).";
    }

    public string PartHeader()
    {
        var d = doc;
        var us = Model.Units.UNIT_SYSTEMS[d.Units];
        return $"Part \"{d.Name}\". Units {d.Units}: lengths in {us.Length}, angles in degrees, mass in {us.Mass}. Material: {(d.Material != null ? $"{d.Material.Name} ({Js.Num(d.Material.Density)} kg/m³)" : "not set")}. Colour {d.Color}.";
    }

    public string FeaturesText(int max = 80)
    {
        var fs = doc.Features;
        if (fs.Count == 0) return "Features: none (empty part).";
        var lines = fs.Select((f, i) => FeatureLine(f, i)).ToList();
        var r = doc.Rollback;
        if (r != null && r.Value < fs.Count) lines.Insert(r.Value, "--- rollback bar: features below are not built ---");
        var shown = lines.Count > max
            ? lines.Take(10)
                .Concat(new[] { $"{ELL} {lines.Count - max} more (get_model without feature ids lists them all) {ELL}" })
                .Concat(lines.Skip(lines.Count - (max - 10)))
                .ToList()
            : lines;
        return $"Features in build order:\n{string.Join("\n", shown.Select(l => $"- {l}"))}";
    }

    public string FaceLine(FaceInfo f)
    {
        var u = this.u;
        var parts = new List<string> { f.Name, f.Type, $"centre {u.Pt(f.Center)}" };
        if (f.Normal is Vec3 n) parts.Add($"normal {u.Dir(n)}");
        if (f.Radius != null) parts.Add($"radius {u.Len(f.Radius.Value)}");
        if (f.Axis is AxisInfo axis) parts.Add($"axis {u.Dir(Vec.Normalize(axis.D))} through {u.Pt(axis.P)}");
        parts.Add($"area {u.Area(f.Area)}");
        parts.Add($"from {f.Feature}");
        return string.Join(" | ", parts);
    }

    public string EdgeLine(EdgeInfo e)
    {
        var u = this.u;
        var parts = new List<string> { e.Name, e.Type };
        if (e.Type == "circle" && e.Center is Vec3 center)
        {
            var closed = Vec.Dist(e.A, e.B) < 1e-7;
            parts.Add($"{(closed ? "full circle" : "arc")} centre {u.Pt(center)} radius {u.Len(e.Radius ?? 0)}{(e.Axis is Vec3 axis ? $" axis {u.Dir(Vec.Normalize(axis))}" : "")}");
            if (!closed) parts.Add($"from {u.Pt(e.A)} to {u.Pt(e.B)}");
        }
        else
        {
            parts.Add($"from {u.Pt(e.A)} to {u.Pt(e.B)}");
            if (e.Dir is Vec3 dir) parts.Add($"direction {u.Dir(dir)}");
        }
        parts.Add($"length {u.Len(e.Length)}");
        return string.Join(" | ", parts);
    }

    /// <summary>Faces of a feature (named after it), for reports after adding one.</summary>
    public string FacesOf(string id, int max = 40)
    {
        var faces = host.Faces.Where(f => f.Feature == id).ToList();
        if (faces.Count == 0) return "";
        return $"Faces of {id} ({faces.Count}):\n{string.Join("\n", faces.Take(max).Select(f => $"- {FaceLine(f)}"))}{(faces.Count > max ? $"\n- {ELL} {faces.Count - max} more (find_geometry)" : "")}";
    }

    public string SelectionText(List<SelItem> items)
    {
        if (items.Count == 0) return "Selection: nothing.";
        var u = this.u;
        var output = items.Take(30).Select(it =>
        {
            switch (it.Kind)
            {
                case SelKinds.Face:
                {
                    var f = it.Index >= 0 && it.Index < host.Faces.Count ? host.Faces[it.Index] : null;
                    return f != null ? $"face {FaceLine(f)}" : $"face {it.Name}";
                }
                case SelKinds.Edge:
                {
                    var e = it.Index >= 0 && it.Index < host.Edges.Count ? host.Edges[it.Index] : null;
                    return e != null ? $"edge {EdgeLine(e)}" : $"edge {it.Name}";
                }
                case SelKinds.Vertex:
                    return $"vertex at {u.Pt(it.P)}";
                case SelKinds.Plane:
                    return $"plane {(it.Ref!.Kind == "base" ? it.Ref.Plane.ToString() : it.Ref.Id)}";
                case SelKinds.Origin:
                    return "the origin";
                case SelKinds.Axis:
                    return $"{it.Axis} axis";
                case SelKinds.Feature:
                {
                    var f = doc.Features.FirstOrDefault(x => x.Id == it.Id);
                    return $"feature {it.Id}{(f != null ? $" \"{f.Name}\" ({f.Type})" : "")}";
                }
                case SelKinds.Sk:
                    return $"sketch entity {it.Id}";
                case SelKinds.SkDim:
                    return $"sketch dimension {it.Id}";
                case SelKinds.SkRel:
                    return $"sketch relation {it.Id}";
                default:
                    return "undefined";
            }
        });
        return $"Selection ({items.Count}):\n{string.Join("\n", output.Select(l => $"- {l}"))}";
    }

    /// <summary>Sketch header: plane and how sketch coordinates map to world space.</summary>
    public string SketchFrameText(SketchFeature sk)
    {
        var fr = refs.SketchFrame(sk);
        var u = this.u;
        var plane = PlaneName(Refs.PlaneSpec(sk.Plane));
        if (fr is not Frame f) return $"Sketch {sk.Id} \"{sk.Name}\" on {plane} (plane not resolved yet).";
        return $"Sketch {sk.Id} \"{sk.Name}\" on {plane}. Sketch (x, y) maps to world origin {u.Pt(f.O)} + x·{u.Dir(f.X)} + y·{u.Dir(f.Y)}; sketch normal {u.Dir(f.N)} (bosses extrude along it, cuts against it).";
    }

    /// <summary>Faces or edges matching filters, nearest first when `near` is given.</summary>
    public string FindGeometry(FindGeometryOptions o)
    {
        var faces = host.Faces;
        var edges = host.Edges;
        var ofFace = o.OfFace ?? "";
        var feature = o.Feature ?? "";
        var type = o.Type ?? "";
        var nameContains = o.NameContains ?? "";
        var fi = !string.IsNullOrEmpty(ofFace) ? faces.ToList().FindIndex(f => f.Name == ofFace) : -1;
        if (o.Kind == "faces")
        {
            var list = faces.Select((f, i) => (f, i)).ToList();
            if (!string.IsNullOrEmpty(feature)) list = list.Where(x => x.f.Feature == feature || x.f.Name.StartsWith($"{feature}:", StringComparison.Ordinal)).ToList();
            if (!string.IsNullOrEmpty(type)) list = list.Where(x => x.f.Type == type).ToList();
            if (o.Normal is Vec3 nv)
            {
                var n = Vec.Normalize(nv);
                list = list.Where(x => x.f.Normal is Vec3 fn && Vec.Dot(fn, n) > 0.9999).ToList();
            }
            if (!string.IsNullOrEmpty(nameContains)) list = list.Where(x => x.f.Name.Contains(nameContains, StringComparison.Ordinal)).ToList();
            if (o.Near is Vec3 p) list = list.OrderBy(x => Vec.Dist(x.f.Center, p)).ToList();
            var shown = list.Take(o.Limit).ToList();
            if (list.Count == 0 && !string.IsNullOrEmpty(type))
                return $"0 of {faces.Count} faces match. Face types in the body: {string.Join(", ", faces.Select(f => f.Type).Distinct())}.";
            return $"{list.Count} of {faces.Count} faces match{(list.Count > shown.Count ? $" (showing {shown.Count})" : "")}:\n{string.Join("\n", shown.Select(x => $"- {FaceLine(x.f)}"))}";
        }
        {
            var list = edges.Select((e, i) => (e, i)).ToList();
            if (fi >= 0) list = list.Where(x => x.e.Faces.Contains(fi)).ToList();
            if (!string.IsNullOrEmpty(feature))
            {
                var own = new HashSet<int>(faces.Select((f, i) => (f, i)).Where(x => x.f.Feature == feature || x.f.Name.StartsWith($"{feature}:", StringComparison.Ordinal)).Select(x => x.i));
                list = list.Where(x => x.e.Faces.Any(own.Contains)).ToList();
            }
            if (!string.IsNullOrEmpty(type)) list = list.Where(x => x.e.Type == type).ToList();
            if (o.Direction is Vec3 dv)
            {
                var d = Vec.Normalize(dv);
                list = list.Where(x => (x.e.Dir is Vec3 ed && Math.Abs(Vec.Dot(ed, d)) > 0.9999) || (x.e.Type == "circle" && x.e.Axis is Vec3 ea && Math.Abs(Vec.Dot(Vec.Normalize(ea), d)) > 0.9999)).ToList();
            }
            if (!string.IsNullOrEmpty(nameContains)) list = list.Where(x => x.e.Name.Contains(nameContains, StringComparison.Ordinal)).ToList();
            if (o.Near is Vec3 np) list = list.OrderBy(x => Vec.Dist(x.e.Mid, np)).ToList();
            var shown = list.Take(o.Limit).ToList();
            var head = !string.IsNullOrEmpty(ofFace) && fi < 0 ? $"No face named {ofFace}. " : "";
            if (list.Count == 0 && !string.IsNullOrEmpty(type))
                return $"{head}0 of {edges.Count} edges match. Edge types in the body: {string.Join(", ", edges.Select(e => e.Type).Distinct())}.";
            return $"{head}{list.Count} of {edges.Count} edges match{(list.Count > shown.Count ? $" (showing {shown.Count})" : "")}:\n{string.Join("\n", shown.Select(x => $"- {EdgeLine(x.e)}"))}";
        }
    }
}
