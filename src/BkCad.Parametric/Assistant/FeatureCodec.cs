// Ported from reference/everything/src/parametric/src/assistant/features.ts (AGPL-3.0-only).
// Features as the assistant reads and writes them: the same argument shape
// for adding a feature, editing it (any subset of the arguments) and reading
// it back, with lengths in display units, faces and edges by name, and planes
// and axes as short specs (see refs.ts).

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Assistant;

public sealed class FeatureCodec
{
    private readonly Units u;
    private readonly Refs refs;

    public FeatureCodec(Units u, Refs refs)
    {
        this.u = u;
        this.refs = refs;
    }

    /// <summary>Tool name for adding each feature type the assistant can create.</summary>
    public static readonly IReadOnlyDictionary<FeatureType, string> ADD_TOOLS = new Dictionary<FeatureType, string>
    {
        [FeatureType.extrude] = "add_extrude", [FeatureType.revolve] = "add_revolve", [FeatureType.fillet] = "add_fillet", [FeatureType.chamfer] = "add_chamfer",
        [FeatureType.shell] = "add_shell", [FeatureType.hole] = "add_hole", [FeatureType.linearPattern] = "add_linear_pattern",
        [FeatureType.circularPattern] = "add_circular_pattern", [FeatureType.mirror] = "add_mirror", [FeatureType.plane] = "add_plane",
        [FeatureType.loft] = "add_loft", [FeatureType.sweep] = "add_sweep", [FeatureType.draft] = "add_draft",
    };

    private static readonly Dictionary<string, string> END = new()
    {
        ["blind"] = "blind", ["through_all"] = "throughAll", ["throughall"] = "throughAll", ["mid_plane"] = "midPlane", ["midplane"] = "midPlane", ["symmetric"] = "midPlane",
    };
    private static readonly Dictionary<string, string> END2 = new() { ["blind"] = "blind", ["through_all"] = "throughAll", ["throughall"] = "throughAll" };
    private static readonly Dictionary<string, string> REVOLVE_END = new() { ["blind"] = "blind", ["one_direction"] = "blind", ["mid_plane"] = "midPlane", ["midplane"] = "midPlane", ["symmetric"] = "midPlane" };
    private static readonly Dictionary<string, string> END_OUT = new() { ["blind"] = "blind", ["throughAll"] = "through_all", ["midPlane"] = "mid_plane" };
    private static readonly Dictionary<string, string> HOLE_KIND = new() { ["simple"] = "simple", ["counterbore"] = "counterbore", ["countersink"] = "countersink" };
    private static readonly Dictionary<string, string> CHAMFER_MODE = new()
    {
        ["distance"] = "distance", ["equal_distance"] = "distance", ["two_distances"] = "twoDistance", ["two_distance"] = "twoDistance", ["distance_angle"] = "distanceAngle",
    };
    private static readonly Dictionary<string, string> CHAMFER_OUT = new() { ["distance"] = "distance", ["twoDistance"] = "two_distances", ["distanceAngle"] = "distance_angle" };

    public static bool Bool(JsonNode? v, string what)
    {
        if (JsonUtil.Bool(v) is bool b) return b;
        if (JsonUtil.Str(v) is string s)
        {
            if (s == "true") return true;
            if (s == "false") return false;
        }
        if (JsonUtil.Number(v) is double n)
        {
            if (n == 1) return true;
            if (n == 0) return false;
        }
        throw new ToolError($"{what}: expected true or false");
    }

    private static string Choice(JsonNode? v, Dictionary<string, string> options, string what)
    {
        var s = JsonUtil.Str(v) is string raw ? RegexReplace(raw.Trim().ToLowerInvariant()) : "";
        if (s.Length > 0 && options.TryGetValue(s, out var r) && !string.IsNullOrEmpty(r)) return r;
        throw new ToolError($"{what}: one of {string.Join(", ", options.Keys.Distinct().Where(k => !k.Contains("__")))}");
    }

    private static string RegexReplace(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"[\s-]+", "_");

    private static Feature? CloneBase(Feature? f)
    {
        if (f is null) return null;
        var node = JsonSerializer.SerializeToNode(f, typeof(Feature), ParametricJson.Options)!;
        return node.Deserialize<Feature>(ParametricJson.Options);
    }

    /// <summary>
    /// A feature from tool arguments: a new one (base null) or the base with the
    /// given arguments changed. Throws ToolError for anything unusable.
    /// </summary>
    public Feature Build(FeatureType type, JsonObject a, Feature? baseF, string id, string name)
    {
        bool Has(string k) => a.ContainsKey(k);
        var u = this.u;
        var refs = this.refs;
        Param Len(string k, string? what = null) => u.ParseParam(a[k], ArgKind.Length, what ?? k);
        Param Ang(string k, string? what = null) => u.ParseParam(a[k], ArgKind.Angle, what ?? k);
        Param Cnt(string k, string? what = null) => u.ParseParam(a[k], ArgKind.Count, what ?? k);
        void Need(params string[] keys)
        {
            if (baseF is null)
                foreach (var k in keys)
                    if (!Has(k)) throw new ToolError($"{k} is required");
        }
        // The kernel does not build thin (wall) features; one can only be cleared.
        static ThinOptions? Thin(JsonNode? v)
        {
            if (v is null || JsonUtil.Bool(v) == false) return null;
            throw new ToolError("thin: thin (wall) features are not supported. Sketch the wall as a closed profile (e.g. an offset of the outline), or build the solid and use add_shell.");
        }
        List<Vec2>? Regions(JsonNode? v, string sketch)
        {
            if (v is null || (v is JsonArray ea && ea.Count == 0)) return null;
            if (v is not JsonArray arr) throw new ToolError("regions: a list of points inside the profile regions to use");
            var sk = refs.Sketch(JsonValue.Create(sketch)!);
            var fr = refs.SketchFrame(sk);
            var res = new List<Vec2>();
            for (int i = 0; i < arr.Count; i++)
            {
                var q = u.Point(arr[i], $"regions[{i}]");
                if (q.Count == 2) res.Add(new Vec2(q[0], q[1]));
                else if (fr is not Frame frame) throw new ToolError($"regions[{i}]: the sketch plane is not resolved yet; give sketch coordinates [x, y]");
                else res.Add(Vec.ToLocal(frame, new Vec3(q[0], q[1], q[2])));
            }
            return res;
        }
        var output = CloneBase(baseF);

        switch (type)
        {
            case FeatureType.extrude:
            {
                Need("sketch");
                var cut = Has("cut") ? Bool(a["cut"], "cut") : (baseF is ExtrudeFeature bcut && bcut.Cut);
                var f = output as ExtrudeFeature ?? Features.NewExtrude(id, name, "", cut, 10);
                f.Cut = cut;
                if (Has("sketch")) f.Sketch = refs.Sketch(a["sketch"]).Id;
                if (Has("end")) f.End = Choice(a["end"], END, "end");
                // A depth given without an end means that depth, also for a cut (new cuts default to through_all).
                if (Has("depth"))
                {
                    f.Depth = Len("depth");
                    if (!Has("end") && f.End == "throughAll") f.End = "blind";
                }
                else if (baseF is null && f.End != "throughAll") throw new ToolError("depth is required unless end is through_all");
                if (Has("reverse")) f.Flip = Bool(a["reverse"], "reverse");
                if (Has("direction2"))
                {
                    var d = a["direction2"] as JsonObject;
                    // What is not given stays as it was, like the feature's other arguments; a depth alone means blind, as above.
                    var cur = f.Dir2;
                    var kept = cur != null && (cur.Depth.IsExpr || cur.Depth.Number > 0) ? (Param?)cur.Depth : null;
                    var depth = d != null && d["depth"] != null ? u.ParseParam(d["depth"], ArgKind.Length, "direction2.depth") : kept;
                    if (d != null)
                    {
                        var end2 = d["end"] != null ? Choice(d["end"], END2, "direction2.end") : d["depth"] != null ? "blind" : cur?.End ?? "blind";
                        f.Dir2 = new ExtrudeDir2 { End = end2, Depth = depth ?? 0 };
                    }
                    else f.Dir2 = null;
                    if (f.Dir2 != null && f.Dir2.End == "blind" && depth == null) throw new ToolError("direction2.depth is required for a blind second direction");
                }
                if (Has("draft")) f.Draft = Ang("draft");
                if (Has("draft_outward")) f.DraftOutward = Bool(a["draft_outward"], "draft_outward");
                if (Has("thin")) f.Thin = Thin(a["thin"]);
                if (Has("regions")) { var r = Regions(a["regions"], f.Sketch); if (r != null) f.Contours = r; else f.Contours = null; }
                return f;
            }
            case FeatureType.revolve:
            {
                Need("sketch");
                var cut = Has("cut") ? Bool(a["cut"], "cut") : (baseF is RevolveFeature bcut && bcut.Cut);
                var f = output as RevolveFeature ?? Features.NewRevolve(id, name, "", cut);
                f.Cut = cut;
                if (Has("sketch")) f.Sketch = refs.Sketch(a["sketch"]).Id;
                if (Has("axis")) f.Axis = a["axis"] is null ? null : refs.Axis(a["axis"], "axis", f.Axis);
                // The kernel builds at most a full turn: 720 was kept and reported back while 360 was built.
                if (Has("angle"))
                {
                    f.Angle = Ang("angle");
                    if (u.EvalAngle(f.Angle) > 360) throw new ToolError("angle: at most 360 (a full revolve)");
                }
                if (Has("end")) f.End = Choice(a["end"], REVOLVE_END, "end");
                if (Has("reverse")) f.Flip = Bool(a["reverse"], "reverse");
                if (Has("thin")) f.Thin = Thin(a["thin"]);
                if (Has("regions")) { var r = Regions(a["regions"], f.Sketch); if (r != null) f.Contours = r; else f.Contours = null; }
                return f;
            }
            case FeatureType.fillet:
            {
                Need("radius");
                var f = output as FilletFeature ?? Features.NewFillet(id, name, 1);
                if (Has("radius")) f.Radius = Len("radius");
                if (Has("edges")) f.Edges = refs.EdgeRefs(a["edges"], "edges", f.Edges);
                if (Has("faces")) f.Faces = refs.FaceRefs(a["faces"], "faces", f.Faces);
                if (f.Edges.Count == 0 && f.Faces.Count == 0) throw new ToolError("give edges and/or faces (every edge of a face is filleted)");
                return f;
            }
            case FeatureType.chamfer:
            {
                Need("distance");
                var f = output as ChamferFeature ?? Features.NewChamfer(id, name, 1);
                if (Has("mode")) f.Mode = Choice(a["mode"], CHAMFER_MODE, "mode");
                if (Has("distance"))
                {
                    f.Distance = Len("distance");
                    if (baseF is null && !Has("distance2")) f.Distance2 = f.Distance;
                }
                if (Has("distance2")) f.Distance2 = Len("distance2");
                if (Has("angle")) f.Angle = Ang("angle");
                if (Has("flip")) f.Flip = Bool(a["flip"], "flip");
                if (Has("edges")) f.Edges = refs.EdgeRefs(a["edges"], "edges", f.Edges);
                if (Has("faces")) f.Faces = refs.FaceRefs(a["faces"], "faces", f.Faces);
                if (f.Edges.Count == 0 && f.Faces.Count == 0) throw new ToolError("give edges and/or faces (every edge of a face is chamfered)");
                return f;
            }
            case FeatureType.shell:
            {
                Need("thickness");
                var f = output as ShellFeature ?? Features.NewShell(id, name, 1);
                if (Has("thickness")) f.Thickness = Len("thickness");
                if (Has("faces_to_remove")) f.Faces = refs.FaceRefs(a["faces_to_remove"], "faces_to_remove", f.Faces);
                if (Has("outward")) f.Outward = Bool(a["outward"], "outward");
                return f;
            }
            case FeatureType.hole:
            {
                Need("sketch", "diameter");
                var f = output as HoleFeature ?? Features.NewHole(id, name, "", 5);
                if (Has("sketch")) f.Sketch = refs.Sketch(a["sketch"]).Id;
                if (Has("kind")) f.Kind = Choice(a["kind"], HOLE_KIND, "kind");
                if (Has("diameter"))
                {
                    f.Diameter = Len("diameter");
                    // Sizes not given follow the diameter, also one given as an expression ("=D").
                    var d = baseF != null ? double.NaN : u.EvalLength(f.Diameter);
                    if (d > 0)
                    {
                        f.Depth = d * 2;
                        f.CbDiameter = d * 1.8;
                        f.CbDepth = d * 0.6;
                        f.CsDiameter = d * 2;
                    }
                }
                if (Has("end")) f.End = Choice(a["end"], END2, "end");
                else if (Has("depth") && f.End == "throughAll") f.End = "blind";
                if (Has("depth")) f.Depth = Len("depth");
                if (Has("cb_diameter")) f.CbDiameter = Len("cb_diameter");
                if (Has("cb_depth")) f.CbDepth = Len("cb_depth");
                if (Has("cs_diameter")) f.CsDiameter = Len("cs_diameter");
                if (Has("cs_angle")) f.CsAngle = Ang("cs_angle");
                if (Has("reverse")) f.Flip = Bool(a["reverse"], "reverse");
                return f;
            }
            case FeatureType.linearPattern:
            {
                Need("features", "direction", "spacing", "count");
                var f = output as LinearPatternFeature ?? Features.NewLinearPattern(id, name, new List<string>(), 10);
                if (Has("features")) f.Seeds = refs.Features_(a["features"], "features").Select(x => x.Id).ToList();
                if (Has("direction")) f.Dir1.Ref = refs.Axis(a["direction"], "direction", f.Dir1.Ref);
                if (Has("spacing")) f.Dir1.Spacing = Len("spacing");
                if (Has("count")) f.Dir1.Count = Cnt("count");
                if (Has("reverse")) f.Dir1.Flip = Bool(a["reverse"], "reverse");
                if (Has("direction2"))
                {
                    var d = a["direction2"] as JsonObject;
                    if (d is null) f.Dir2 = null;
                    else
                    {
                        var cur = f.Dir2 ?? new PatternDir { Ref = null, Spacing = 10, Count = 2, Flip = false };
                        if (d.ContainsKey("direction")) cur.Ref = refs.Axis(d["direction"], "direction2.direction", cur.Ref);
                        if (d.ContainsKey("spacing")) cur.Spacing = u.ParseParam(d["spacing"], ArgKind.Length, "direction2.spacing");
                        if (d.ContainsKey("count")) cur.Count = u.ParseParam(d["count"], ArgKind.Count, "direction2.count");
                        if (d.ContainsKey("reverse")) cur.Flip = Bool(d["reverse"], "direction2.reverse");
                        if (cur.Ref is null) throw new ToolError("direction2.direction is required");
                        f.Dir2 = cur;
                    }
                }
                return f;
            }
            case FeatureType.circularPattern:
            {
                Need("features", "axis", "count");
                var f = output as CircularPatternFeature ?? Features.NewCircularPattern(id, name, new List<string>());
                if (Has("features")) f.Seeds = refs.Features_(a["features"], "features").Select(x => x.Id).ToList();
                if (Has("axis")) f.Axis = refs.Axis(a["axis"], "axis", f.Axis);
                if (Has("count")) f.Count = Cnt("count");
                if (Has("angle")) f.Angle = Ang("angle");
                if (Has("equal_spacing")) f.Equal = Bool(a["equal_spacing"], "equal_spacing");
                if (Has("reverse")) f.Flip = Bool(a["reverse"], "reverse");
                return f;
            }
            case FeatureType.mirror:
            {
                Need("plane");
                var f = output as MirrorFeature ?? Features.NewMirror(id, name, new List<string>());
                if (Has("features")) f.Seeds = refs.Features_(a["features"], "features").Select(x => x.Id).ToList();
                if (Has("plane")) f.Plane = refs.Plane(a["plane"], "plane", f.Plane);
                return f;
            }
            case FeatureType.plane:
            {
                Need("reference");
                var f = output as PlaneFeature ?? Features.NewPlane(id, name, null, 0);
                if (Has("reference")) f.Ref = refs.Plane(a["reference"], "reference", f.Ref);
                if (Has("offset")) f.Offset = Len("offset");
                if (Has("reverse")) f.Flip = Bool(a["reverse"], "reverse");
                return f;
            }
            case FeatureType.loft:
            {
                Need("profiles");
                var f = output as LoftFeature ?? Features.NewLoft(id, name, new List<string>(), false);
                if (Has("profiles"))
                {
                    var arr = a["profiles"] as JsonArray ?? new JsonArray();
                    var profs = new List<string>();
                    for (int i = 0; i < arr.Count; i++) profs.Add(refs.Sketch(arr[i], $"profiles[{i}]").Id);
                    f.Profiles = profs;
                    if (f.Profiles.Count < 2) throw new ToolError("profiles: at least two sketches, in order");
                }
                if (Has("cut")) f.Cut = Bool(a["cut"], "cut");
                if (Has("ruled")) f.Ruled = Bool(a["ruled"], "ruled");
                return f;
            }
            case FeatureType.sweep:
            {
                Need("profile", "path");
                var f = output as SweepFeature ?? Features.NewSweep(id, name, false);
                if (Has("profile")) f.Profile = refs.Sketch(a["profile"], "profile").Id;
                if (Has("path")) f.Path = refs.Sketch(a["path"], "path").Id;
                if (Has("cut")) f.Cut = Bool(a["cut"], "cut");
                return f;
            }
            case FeatureType.draft:
            {
                Need("faces", "neutral_plane", "angle");
                var f = output as DraftFeature ?? Features.NewDraft(id, name);
                if (Has("faces")) f.Faces = refs.FaceRefs(a["faces"], "faces", f.Faces);
                if (Has("neutral_plane")) f.Neutral = refs.Plane(a["neutral_plane"], "neutral_plane", f.Neutral);
                if (Has("angle")) f.Angle = Ang("angle");
                if (Has("reverse")) f.Flip = Bool(a["reverse"], "reverse");
                return f;
            }
            default:
                throw new ToolError($"{type} features cannot be created or changed this way");
        }
    }

    private static JsonArray StrArray(IEnumerable<string> xs) => new(xs.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());

    private static void SetMapped(JsonObject o, string key, Dictionary<string, string> map, string value)
    {
        if (map.TryGetValue(value, out var mapped)) o[key] = mapped;
    }

    /// <summary>A feature's arguments as the add_/edit_ tools take them.</summary>
    public JsonObject Args(Feature f)
    {
        var u = this.u;
        JsonNode L(Param p) => u.ParamJson(p, ArgKind.Length);
        JsonNode A(Param p) => u.ParamJson(p, ArgKind.Angle);
        JsonNode C(Param p) => u.ParamJson(p, ArgKind.Count);
        JsonArray? Regions(List<Vec2>? c) => c?.Count > 0
            ? new JsonArray(c.Select(p => (JsonNode?)new JsonArray(
                JsonValue.Create(double.Parse(u.Len(p.X), CultureInfo.InvariantCulture)),
                JsonValue.Create(double.Parse(u.Len(p.Y), CultureInfo.InvariantCulture)))).ToArray())
            : null;
        void AddThin(JsonObject o, ThinOptions? t)
        {
            // Only reported when set (outside the assistant): thin features are not built; edit_feature clears one with thin: null.
            if (t != null) o["thin"] = new JsonObject { ["thickness"] = L(t.Thickness), ["side"] = t.Side, ["not_supported"] = true };
        }
        switch (f.Type)
        {
            case FeatureType.sketch:
            {
                var sk = (SketchFeature)f;
                return new JsonObject { ["plane"] = Refs.PlaneSpec(sk.Plane), ["entities"] = sk.Entities.Count, ["constraints"] = sk.Constraints.Count };
            }
            case FeatureType.extrude:
            {
                var e = (ExtrudeFeature)f;
                var o = new JsonObject { ["sketch"] = e.Sketch, ["cut"] = e.Cut };
                SetMapped(o, "end", END_OUT, e.End);
                if (e.End != "throughAll") o["depth"] = L(e.Depth);
                o["reverse"] = e.Flip;
                if (e.Dir2 is { } d2)
                {
                    var dir2 = new JsonObject();
                    SetMapped(dir2, "end", END_OUT, d2.End);
                    if (d2.End != "throughAll") dir2["depth"] = L(d2.Depth);
                    o["direction2"] = dir2;
                }
                else o["direction2"] = null;
                o["draft"] = A(e.Draft);
                o["draft_outward"] = e.DraftOutward;
                AddThin(o, e.Thin);
                var regs = Regions(e.Contours);
                if (regs != null) o["regions"] = regs;
                return o;
            }
            case FeatureType.revolve:
            {
                var r = (RevolveFeature)f;
                var o = new JsonObject { ["sketch"] = r.Sketch, ["cut"] = r.Cut, ["axis"] = Refs.AxisSpec(r.Axis), ["angle"] = A(r.Angle) };
                SetMapped(o, "end", END_OUT, r.End);
                o["reverse"] = r.Flip;
                AddThin(o, r.Thin);
                var regs = Regions(r.Contours);
                if (regs != null) o["regions"] = regs;
                return o;
            }
            case FeatureType.fillet:
            {
                var fi = (FilletFeature)f;
                return new JsonObject { ["edges"] = StrArray(fi.Edges.Select(e => e.Name)), ["faces"] = StrArray(fi.Faces.Select(x => x.Name)), ["radius"] = L(fi.Radius) };
            }
            case FeatureType.chamfer:
            {
                var c = (ChamferFeature)f;
                var o = new JsonObject { ["edges"] = StrArray(c.Edges.Select(e => e.Name)), ["faces"] = StrArray(c.Faces.Select(x => x.Name)) };
                SetMapped(o, "mode", CHAMFER_OUT, c.Mode);
                o["distance"] = L(c.Distance);
                o["distance2"] = L(c.Distance2);
                o["angle"] = A(c.Angle);
                o["flip"] = c.Flip;
                return o;
            }
            case FeatureType.shell:
            {
                var s = (ShellFeature)f;
                return new JsonObject { ["faces_to_remove"] = StrArray(s.Faces.Select(x => x.Name)), ["thickness"] = L(s.Thickness), ["outward"] = s.Outward };
            }
            case FeatureType.hole:
            {
                var h = (HoleFeature)f;
                var o = new JsonObject { ["sketch"] = h.Sketch, ["kind"] = h.Kind, ["diameter"] = L(h.Diameter) };
                SetMapped(o, "end", END_OUT, h.End);
                if (h.End != "throughAll") o["depth"] = L(h.Depth);
                if (h.Kind == "counterbore")
                {
                    o["cb_diameter"] = L(h.CbDiameter);
                    o["cb_depth"] = L(h.CbDepth);
                }
                if (h.Kind == "countersink")
                {
                    o["cs_diameter"] = L(h.CsDiameter);
                    o["cs_angle"] = A(h.CsAngle);
                }
                o["reverse"] = h.Flip;
                return o;
            }
            case FeatureType.linearPattern:
            {
                var p = (LinearPatternFeature)f;
                var o = new JsonObject
                {
                    ["features"] = StrArray(p.Seeds), ["direction"] = Refs.AxisSpec(p.Dir1.Ref), ["spacing"] = L(p.Dir1.Spacing), ["count"] = C(p.Dir1.Count), ["reverse"] = p.Dir1.Flip,
                };
                o["direction2"] = p.Dir2 is { } d2
                    ? new JsonObject { ["direction"] = Refs.AxisSpec(d2.Ref), ["spacing"] = L(d2.Spacing), ["count"] = C(d2.Count), ["reverse"] = d2.Flip }
                    : null;
                return o;
            }
            case FeatureType.circularPattern:
            {
                var p = (CircularPatternFeature)f;
                return new JsonObject
                {
                    ["features"] = StrArray(p.Seeds), ["axis"] = Refs.AxisSpec(p.Axis), ["count"] = C(p.Count), ["angle"] = A(p.Angle), ["equal_spacing"] = p.Equal, ["reverse"] = p.Flip,
                };
            }
            case FeatureType.mirror:
            {
                var m = (MirrorFeature)f;
                return new JsonObject { ["features"] = StrArray(m.Seeds), ["plane"] = Refs.PlaneSpec(m.Plane) };
            }
            case FeatureType.plane:
            {
                var p = (PlaneFeature)f;
                return new JsonObject { ["reference"] = Refs.PlaneSpec(p.Ref), ["offset"] = L(p.Offset), ["reverse"] = p.Flip };
            }
            case FeatureType.loft:
            {
                var l = (LoftFeature)f;
                return new JsonObject { ["profiles"] = StrArray(l.Profiles), ["cut"] = l.Cut, ["ruled"] = l.Ruled };
            }
            case FeatureType.sweep:
            {
                var s = (SweepFeature)f;
                return new JsonObject { ["profile"] = s.Profile, ["path"] = s.Path, ["cut"] = s.Cut };
            }
            case FeatureType.draft:
            {
                var d = (DraftFeature)f;
                return new JsonObject { ["faces"] = StrArray(d.Faces.Select(x => x.Name)), ["neutral_plane"] = Refs.PlaneSpec(d.Neutral), ["angle"] = A(d.Angle), ["reverse"] = d.Flip };
            }
            case FeatureType.import:
            {
                var im = (ImportFeature)f;
                return new JsonObject { ["format"] = im.Format, ["file"] = im.FileName };
            }
            // Sheet metal and weldment features are made in their ribbon tabs, not by the assistant.
            default:
                return new JsonObject { ["read_only"] = true };
        }
    }
}
