// Ported from reference/everything/src/parametric/src/model/assembly.ts (AGPL-3.0-only).
// Assembly documents: components (placed instances of part files), mates
// between their faces and edges, and exploded view steps. An assembly is
// saved in a .parametric file like a part, told apart by its format.
//
// Every component references its part file by location AND the assembly
// embeds a copy of each part document it uses (once per part, however many
// instances), so it still opens when a part file is moved, deleted, shared
// or downloaded as one file. The copies live in `blobs` as part file text,
// keyed by an id that changes whenever a newer copy is taken: blobs are kept
// out of undo snapshots, and undo goes back to the copy it referenced.
//
// The document keeps the fields every part document has (name, units,
// variables, an always empty feature list...) so the document store, file
// operations, history and recovery treat both kinds alike.

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace BkCad.Parametric.Model;

public static class AsmConst
{
    public const string ASSEMBLY_FORMAT = "parametric-assembly";
    /// <summary>The most components (and parts), mates and explode steps an assembly file may have.</summary>
    public const int MAX_COMPONENTS = 2000, MAX_MATES = 10000, MAX_EXPLODE_STEPS = 1000;
    /// <summary>The most motion studies, motors per study, and frames a study may compute.</summary>
    public const int MAX_STUDIES = 100, MAX_MOTORS = 50, MAX_FRAMES = 20000;
}

/// <summary>Where a part file lives (the same shape as platform/files Location).</summary>
public sealed class PartSource
{
    /// <summary>cloud | local</summary>
    public string Type { get; set; } = "cloud";
    public string? Path { get; set; }
    public string? Id { get; set; }
    public PartSource Clone() => new() { Type = Type, Path = Path, Id = Id };
}

/// <summary>Rigid placement of a component: world = rotate(q, local) + p.</summary>
public sealed class Placement
{
    public Vec3 P { get; set; }
    /// <summary>Unit quaternion (x, y, z, w).</summary>
    public Quat Q { get; set; } = Quat.Identity;
    public Placement Clone() => new() { P = P, Q = Q };
}

public static class PlacementUtil
{
    public static Placement Identity => new() { P = Vec3.Zero, Q = new Quat(0, 0, 0, 1) };
}

public sealed class PartVersion
{
    public double Modified { get; set; }
    public double? Size { get; set; }
}

public sealed class AsmPart
{
    public string Id { get; set; } = "";
    /// <summary>The part's name (its file's name when it has one).</summary>
    public string Name { get; set; } = "";
    /// <summary>The part file; null for parts that exist only inside the assembly (an uploaded STEP model).</summary>
    public PartSource? Source { get; set; }
    /// <summary>Version of the source file the embedded copy was read from, to tell when the file is newer.</summary>
    public PartVersion? Version { get; set; }
    /// <summary>Key into the document's blobs of the embedded part document's file text.</summary>
    public string Blob { get; set; } = "";
    /// <summary>Appearance colour of this part's components (#rrggbb).</summary>
    public string Color { get; set; } = "#b8c4d2";
}

public sealed class AsmComponent
{
    public string Id { get; set; } = "";
    /// <summary>Instance name, e.g. "bracket&lt;1&gt;".</summary>
    public string Name { get; set; } = "";
    public string Part { get; set; } = "";
    public Placement Placement { get; set; } = PlacementUtil.Identity;
    /// <summary>Fixed components never move; the first one inserted is fixed.</summary>
    public bool Fixed { get; set; }
    public bool? Hidden { get; set; }
    public bool? Suppressed { get; set; }
}

public static class MateInfo
{
    public static readonly string[] MECHANICAL_MATES = { "hinge", "slider", "gear", "rackPinion", "screw", "width", "slot", "cam", "universal" };
    public static bool IsMechanical(string t) => MECHANICAL_MATES.Contains(t);

    public static readonly IReadOnlyDictionary<string, string> MATE_LABELS = new Dictionary<string, string>
    {
        ["coincident"] = "Coincident", ["parallel"] = "Parallel", ["perpendicular"] = "Perpendicular", ["distance"] = "Distance",
        ["angle"] = "Angle", ["concentric"] = "Concentric", ["tangent"] = "Tangent", ["lock"] = "Lock",
        ["hinge"] = "Hinge", ["slider"] = "Slider", ["gear"] = "Gear", ["rackPinion"] = "Rack Pinion", ["screw"] = "Screw", ["width"] = "Width", ["slot"] = "Slot", ["cam"] = "Cam", ["universal"] = "Universal Joint",
    };

    /// <summary>Distinct component colours, picked in turn for each new part.</summary>
    public static readonly string[] PART_COLORS = { "#b8c4d2", "#e0a85a", "#7fb37c", "#c98bb9", "#6fa8dc", "#d9776a", "#a7a35a", "#8e8fd6", "#5fb3a8", "#c7a27c" };
}

/// <summary>What a mate references: a face, edge or point of a component, an assembly plane, or a whole component (lock).</summary>
public sealed class MateRef
{
    public string Kind { get; set; } = "comp"; // "comp" | "plane"
    public string? Comp { get; set; }
    public FaceRef? Face { get; set; }
    public EdgeRef? Edge { get; set; }
    /// <summary>A vertex of a component, in its part's coordinates (cam followers).</summary>
    public Vec3? Point { get; set; }
    public BasePlane Plane { get; set; }

    public MateRef Clone() => new()
    {
        Kind = Kind, Comp = Comp, Plane = Plane,
        Face = Face is null ? null : new FaceRef { Name = Face.Name, Sig = Face.Sig.Clone() },
        Edge = Edge is null ? null : new EdgeRef { Name = Edge.Name, Sig = Edge.Sig.Clone() },
        Point = Point,
    };
}

public sealed class MateLimit
{
    public Param Min { get; set; }
    public Param Max { get; set; }
}

public sealed class Mate
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "coincident";
    public MateRef A { get; set; } = new();
    public MateRef B { get; set; } = new();
    /// <summary>Directions (normals, axes) point the same way (true) or opposite ways (false).</summary>
    public bool Aligned { get; set; }
    /// <summary>Distance (mm) or angle (degrees); expressions allowed.</summary>
    public Param? Value { get; set; }
    /// <summary>Distance and tangent mates: the second entity lies on the other side of the first.</summary>
    public bool? Flip { get; set; }
    public bool? Suppressed { get; set; }
    /// <summary>
    /// Lock mates: where b sits in a's frame. Hinges with angle limits: where b
    /// sat in a's frame at 0°. Sliders: where b sat when added (their turn is
    /// held, their travel measured from there). Universal joints: where the
    /// shafts were when added (the yokes' directions are taken from it).
    /// </summary>
    public Placement? Rel { get; set; }
    /// <summary>
    /// The second pair of entities: a hinge's coincident faces (a2 on a's
    /// component, b2 on b's), a width mate's groove (a, a2) and tab (b, b2)
    /// faces, a slot's two end faces (a, a2; b is the pin), a slider's second
    /// planar face on each component.
    /// </summary>
    public MateRef? A2 { get; set; }
    public MateRef? B2 { get; set; }
    /// <summary>Hinge, slider: alignment of the second pair (aligned is that of the first).</summary>
    public bool? Aligned2 { get; set; }
    /// <summary>Cam: the profile's faces after a (all on a's component); b is the follower.</summary>
    public List<FaceRef>? Chain { get; set; }
    /// <summary>
    /// Distance and angle mates: the entities move freely between these values
    /// (value is where they were set up). Hinges: the turn from where the hinge
    /// was added (rel), in degrees.
    /// </summary>
    public MateLimit? Limit { get; set; }
    /// <summary>Gear: b's pitch diameter (value is a's), or b's part of the ratio.</summary>
    public Param? Value2 { get; set; }
    /// <summary>
    /// Gear: 'ratio' when the values are a ratio rather than pitch diameters.
    /// Rack and pinion: 'revolution' when value is the rack's travel per turn
    /// rather than the pinion's pitch diameter. Universal joint: 'point' when
    /// the shafts' axes meet at a joint point, value along a's axis from its
    /// entity.
    /// </summary>
    public string? By { get; set; } // 'ratio' | 'revolution' | 'point'
    /// <summary>Gear, rack and pinion: the other way round. Screw: a left-hand thread. Cam: the flat follower's other side.</summary>
    public bool? Reverse { get; set; }
}

public static class MotionProfiles
{
    public const string Constant = "constant";
    public const string Oscillate = "oscillate";
    public const string Ramp = "ramp";
}

/// <summary>
/// A motor of a motion study. Rotary motors turn a component about an axis,
/// linear motors move it along a direction (both taken from a face or edge;
/// the component is that of the entity); a mate driver changes the value of
/// a distance or angle mate. Values are in mm, degrees and seconds.
/// </summary>
public sealed class MotionMotor
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>rotary | linear | mate</summary>
    public string Kind { get; set; } = "rotary";
    /// <summary>Rotary and linear: the axis or direction, on the component it moves (or `mate`).</summary>
    public MateRef? Ref { get; set; }
    /// <summary>Mate driver: the distance or angle mate. Rotary: a hinge it turns; linear: a slider it moves (b relative to a).</summary>
    public string? Mate { get; set; }
    public string Profile { get; set; } = "constant";
    /// <summary>Constant: speed (mm/s, deg/s, or rpm when `rpm`).</summary>
    public Param? Speed { get; set; }
    public bool? Rpm { get; set; }
    /// <summary>Oscillate: amplitude (mm or degrees) and frequency (Hz).</summary>
    public Param? Amplitude { get; set; }
    public Param? Frequency { get; set; }
    /// <summary>Ramp (mate drivers): the value at the start and at the end of the study.</summary>
    public Param? From { get; set; }
    public Param? To { get; set; }
    public bool? Reverse { get; set; }
    public bool? Suppressed { get; set; }
}

public sealed class MotionStudy
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Seconds.</summary>
    public double Duration { get; set; }
    /// <summary>Frames computed per second.</summary>
    public double Fps { get; set; }
    public List<MotionMotor> Motors { get; set; } = new();
}

public sealed class ExplodeStep
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Comps { get; set; } = new();
    /// <summary>Unit direction in assembly coordinates.</summary>
    public Vec3 Dir { get; set; }
    public Param Distance { get; set; }
}

public sealed class AssemblyDocument : PartDocument
{
    public List<AsmPart> Parts { get; set; } = new();
    public List<AsmComponent> Components { get; set; } = new();
    public List<Mate> Mates { get; set; } = new();
    public List<ExplodeStep> Explode { get; set; } = new();
    /// <summary>Whether the exploded view is shown.</summary>
    public bool Exploded { get; set; }
    /// <summary>Motion studies (absent when there are none, as in files from before them).</summary>
    public List<MotionStudy>? Studies { get; set; }
}

public sealed class BomRow
{
    /// <summary>Item number, from 1, in the order parts first appear in the assembly.</summary>
    public int Item { get; set; }
    public string Part { get; set; } = "";
    public string Name { get; set; } = "";
    public int Quantity { get; set; }
    /// <summary>Material name, or '' when the part has none.</summary>
    public string Material { get; set; } = "";
    /// <summary>Where the part file is, for reference.</summary>
    public PartSource? Source { get; set; }
}

public static class AssemblyModel
{
    public static bool IsAssembly(object? doc)
    {
        if (doc is null) return false;
        if (doc is AssemblyDocument) return true;
        if (doc is PartDocument pd) return pd.Format == AsmConst.ASSEMBLY_FORMAT;
        return false;
    }

    public static AssemblyDocument? AsAssembly(object? doc) => doc is AssemblyDocument a ? a : null;

    public static AssemblyDocument NewAssembly(string? name = null, UnitSystem units = UnitSystem.MMGS)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return new AssemblyDocument
        {
            Format = AsmConst.ASSEMBLY_FORMAT,
            Version = 1,
            Name = name ?? "Assembly1",
            Units = units,
            Decimals = units == UnitSystem.IPS ? 3 : 2,
            Material = null,
            Color = "#b8c4d2",
            Variables = new(),
            Features = new(),
            Rollback = null,
            Blobs = new(),
            Parts = new(),
            Components = new(),
            Mates = new(),
            Explode = new(),
            Exploded = false,
            NextId = 1,
            Created = now,
            Modified = now,
        };
    }

    // ---------- validation ----------

    private static bool isObj(JsonNode? v) => v is JsonObject;
    private static bool isStr(JsonNode? v) => JsonUtil.Str(v) is { Length: > 0 };
    private static bool isNum(JsonNode? v) => JsonUtil.Number(v) is { } n && double.IsFinite(n);
    private static bool isVec(JsonNode? v) => v is JsonArray a && a.Count == 3 && a.All(isNum);
    private static bool isParam(JsonNode? v) => isNum(v) || JsonUtil.Str(v) is not null;
    private static readonly string[] BASE_PLANES = { "front", "top", "right" };

    private static bool validPlacement(JsonNode? v)
    {
        if (!isObj(v)) return false;
        var o = v!.AsObject();
        if (!isVec(o["p"])) return false;
        if (o["q"] is not JsonArray q || q.Count != 4 || !q.All(isNum)) return false;
        var x = JsonUtil.Number(q[0])!.Value; var y = JsonUtil.Number(q[1])!.Value; var z = JsonUtil.Number(q[2])!.Value; var w = JsonUtil.Number(q[3])!.Value;
        return Math.Sqrt(x * x + y * y + z * z + w * w) > 1e-9;
    }

    private static bool validFaceRef(JsonNode? v)
    {
        if (!isObj(v)) return false;
        var o = v!.AsObject();
        if (JsonUtil.Str(o["name"]) is null || !isObj(o["sig"])) return false;
        var sig = o["sig"]!.AsObject();
        return JsonUtil.Str(sig["type"]) is not null && isVec(sig["c"]) && isNum(sig["area"]) && (sig["n"] is null || isVec(sig["n"]));
    }

    private static bool validEdgeRef(JsonNode? v)
    {
        if (!isObj(v)) return false;
        var o = v!.AsObject();
        if (JsonUtil.Str(o["name"]) is null || !isObj(o["sig"])) return false;
        var sig = o["sig"]!.AsObject();
        return JsonUtil.Str(sig["type"]) is not null && isVec(sig["m"]) && isNum(sig["len"]);
    }

    private static bool validMateRef(JsonNode? v, HashSet<string> comps)
    {
        if (!isObj(v)) return false;
        var o = v!.AsObject();
        if (o.ContainsKey("plane")) return JsonUtil.Str(o["plane"]) is { } pl && BASE_PLANES.Contains(pl);
        if (!isStr(o["comp"]) || !comps.Contains(JsonUtil.Str(o["comp"])!)) return false;
        if (o.ContainsKey("face")) return validFaceRef(o["face"]);
        if (o.ContainsKey("edge")) return validEdgeRef(o["edge"]);
        if (o.ContainsKey("point")) return isVec(o["point"]);
        return true;
    }

    /// <summary>The new fields of a mate (limits, second entities, mechanical settings), each only where its type has it.</summary>
    private static bool validMateExtras(JsonObject m, HashSet<string> comps)
    {
        var t = JsonUtil.Str(m["type"]) ?? "";
        bool has(string k) => m.ContainsKey(k);
        bool isBool(string k) => !has(k) || JsonUtil.Bool(m[k]) is not null;
        if (has("a2") && (!new[] { "hinge", "width", "slot", "slider" }.Contains(t) || !validMateRef(m["a2"], comps))) return false;
        if (has("b2") && (!new[] { "hinge", "width", "slider" }.Contains(t) || !validMateRef(m["b2"], comps))) return false;
        if (!isBool("aligned2") || !isBool("reverse")) return false;
        if (has("value2") && (t != "gear" || !isParam(m["value2"]))) return false;
        if (has("limit"))
        {
            if (!new[] { "distance", "angle", "hinge", "slider" }.Contains(t) || !isObj(m["limit"])) return false;
            var lim = m["limit"]!.AsObject();
            if (!isParam(lim["min"]) || !isParam(lim["max"])) return false;
        }
        if (has("by") && !((t == "gear" && JsonUtil.Str(m["by"]) == "ratio") || (t == "rackPinion" && JsonUtil.Str(m["by"]) == "revolution") || (t == "universal" && JsonUtil.Str(m["by"]) == "point"))) return false;
        // A cam's other profile faces: faces of its component.
        if (has("chain") && (t != "cam" || m["chain"] is not JsonArray chain || chain.Count > 500 || !chain.All(validFaceRef) || !isObj(m["a"]) || !m["a"]!.AsObject().ContainsKey("face"))) return false;
        // Vertices are followers of cams only.
        var refsToCheck = new List<JsonNode?> { m["a"], m["a2"], m["b2"] };
        if (t != "cam") refsToCheck.Add(m["b"]);
        if (refsToCheck.Any(r => isObj(r) && r!.AsObject().ContainsKey("point"))) return false;
        if (!MateInfo.IsMechanical(t)) return !has("aligned2") && !has("reverse");
        // What each mechanical mate needs; its entities are faces, edges, vertices or planes (not whole components).
        var needs = new Dictionary<string, string[]>
        {
            ["hinge"] = new[] { "a2", "b2" }, ["slider"] = new[] { "rel" }, ["width"] = new[] { "a2", "b2" }, ["slot"] = new[] { "a2" }, ["gear"] = new[] { "value", "value2" }, ["rackPinion"] = new[] { "value" }, ["screw"] = new[] { "value" }, ["cam"] = Array.Empty<string>(), ["universal"] = new[] { "rel" },
        };
        if (needs[t].Any(k => !has(k))) return false;
        // A slider takes one entity, or two faces, on each component; a joint point has its offset.
        if (t == "slider" && has("a2") != has("b2")) return false;
        if (t == "universal" && (JsonUtil.Str(m["by"]) == "point") != has("value")) return false;
        return new[] { m["a"], m["b"], m["a2"], m["b2"] }.All(r => r is null || (isObj(r) && (r!.AsObject().ContainsKey("plane") || r.AsObject().ContainsKey("face") || r.AsObject().ContainsKey("edge") || r.AsObject().ContainsKey("point"))));
    }

    private static bool validMotor(JsonNode? v, HashSet<string> comps, HashSet<string> mates)
    {
        if (!isObj(v)) return false;
        var o = v!.AsObject();
        if (!isStr(o["id"]) || JsonUtil.Str(o["name"]) is null) return false;
        if (JsonUtil.Str(o["kind"]) is not ("rotary" or "linear" or "mate")) return false;
        if (JsonUtil.Str(o["profile"]) is not ("constant" or "oscillate" or "ramp")) return false;
        foreach (var k in new[] { "speed", "amplitude", "frequency", "from", "to" })
            if (o.ContainsKey(k) && o[k] is not null && !(o[k] is JsonValue jv && jv.GetValueKind() == System.Text.Json.JsonValueKind.Null) && !isParam(o[k])) return false;
        foreach (var k in new[] { "rpm", "reverse", "suppressed" })
            if (o.ContainsKey(k) && o[k] is not null && !(o[k] is JsonValue jv2 && jv2.GetValueKind() == System.Text.Json.JsonValueKind.Null) && JsonUtil.Bool(o[k]) is null) return false;
        bool Defined(string k) => o.ContainsKey(k) && !(o[k] is JsonValue jv && jv.GetValueKind() == System.Text.Json.JsonValueKind.Null);
        var profile = JsonUtil.Str(o["profile"]);
        var need = profile == "constant" ? new[] { "speed" } : profile == "oscillate" ? new[] { "amplitude", "frequency" } : new[] { "from", "to" };
        if (need.Any(k => !Defined(k))) return false;
        var kind = JsonUtil.Str(o["kind"]);
        if (kind == "mate") return isStr(o["mate"]) && mates.Contains(JsonUtil.Str(o["mate"])!) && !Defined("ref") && !Defined("rpm");
        // Rotary and linear motors move the component of a face or edge (or turn a hinge, move a slider), at a constant speed or back and forth.
        if (profile == "ramp" || (Defined("rpm") && kind != "rotary")) return false;
        if (Defined("mate")) return isStr(o["mate"]) && mates.Contains(JsonUtil.Str(o["mate"])!) && !Defined("ref");
        if (!isObj(o["ref"])) return false;
        var rf = o["ref"]!.AsObject();
        return isStr(rf["comp"]) && (rf.ContainsKey("face") || rf.ContainsKey("edge")) && validMateRef(rf, comps);
    }

    private static bool validSource(JsonNode? v)
    {
        if (v is null) return true;
        if (v is JsonValue jv && jv.GetValueKind() == System.Text.Json.JsonValueKind.Null) return true;
        if (!isObj(v)) return false;
        var o = v!.AsObject();
        return (JsonUtil.Str(o["type"]) == "cloud" && isStr(o["path"])) || (JsonUtil.Str(o["type"]) == "local" && isStr(o["id"]));
    }

    /// <summary>
    /// Validates and normalises an assembly read from a file (throws a readable
    /// error). Embedded parts are checked when they are used, so one damaged part
    /// shows as a failed component rather than refusing the whole assembly.
    /// </summary>
    public static AssemblyDocument ParseAssembly(string text)
    {
        JsonNode? raw;
        try
        {
            raw = JsonNode.Parse(text);
        }
        catch
        {
            throw new Exception("This file is not a valid assembly file.");
        }
        return ValidateAssembly(raw);
    }

    public static AssemblyDocument ValidateAssembly(JsonNode? raw)
    {
        if (!isObj(raw) || JsonUtil.Str(raw!.AsObject()["format"]) != AsmConst.ASSEMBLY_FORMAT) throw new Exception("This file is not an assembly created with Parametric.");
        var d = raw.AsObject();
        if (JsonUtil.Number(d["version"]) is { } verNum && verNum > 1) throw new Exception("This assembly was created with a newer version of Parametric.");
        if (JsonUtil.Number(d["version"]) != 1) throw new Exception("The assembly file is damaged (unknown version).");
        Exception damaged(string what) => new($"The assembly file is damaged ({what}).");
        var blobs = isObj(d["blobs"]) ? d["blobs"]!.AsObject() : new JsonObject();
        if (!blobs.All(kv => JsonUtil.Str(kv.Value) is not null)) throw damaged("invalid part copy");
        if (d["parts"] is not JsonArray partsArr || d["components"] is not JsonArray compsArr) throw damaged("no component list");
        // Far beyond any assembly made here: a file this big was damaged or made by hand, and would not open in a browser tab.
        var mates0 = d["mates"] as JsonArray ?? new JsonArray();
        var explode0 = d["explode"] as JsonArray ?? new JsonArray();
        foreach (var (list, maxCount, what) in new (JsonArray, int, string)[] { (compsArr, AsmConst.MAX_COMPONENTS, "components"), (partsArr, AsmConst.MAX_COMPONENTS, "parts"), (mates0, AsmConst.MAX_MATES, "mates"), (explode0, AsmConst.MAX_EXPLODE_STEPS, "explode steps") })
            if (list.Count > maxCount) throw new Exception($"This assembly has {list.Count} {what}, more than Parametric can open (at most {maxCount}).");
        var partIds = new HashSet<string>();
        foreach (var p in partsArr)
        {
            if (!isObj(p)) throw damaged("invalid part");
            var po = p!.AsObject();
            var pid = JsonUtil.Str(po["id"]);
            if (!isStr(po["id"]) || partIds.Contains(pid!) || JsonUtil.Str(po["name"]) is null || !isStr(po["blob"]) || !blobs.ContainsKey(JsonUtil.Str(po["blob"])!) || !validSource(po["source"])) throw damaged("invalid part");
            partIds.Add(pid!);
        }
        var compIds = new HashSet<string>();
        foreach (var c in compsArr)
        {
            if (!isObj(c)) throw damaged("invalid component");
            var co = c!.AsObject();
            var cid = JsonUtil.Str(co["id"]);
            if (!isStr(co["id"]) || compIds.Contains(cid!) || partIds.Contains(cid!) || !isStr(co["part"]) || !partIds.Contains(JsonUtil.Str(co["part"])!) || !validPlacement(co["placement"])) throw damaged("invalid component");
            compIds.Add(cid!);
        }
        var mates = d["mates"] as JsonArray ?? new JsonArray();
        var ids = new HashSet<string>(partIds.Concat(compIds));
        foreach (var mNode in mates)
        {
            if (!isObj(mNode)) throw damaged("invalid mate");
            var m = mNode!.AsObject();
            var mid = JsonUtil.Str(m["id"]);
            var mtype = JsonUtil.Str(m["type"]);
            if (!isStr(m["id"]) || ids.Contains(mid!) || mtype is null || !MateInfo.MATE_LABELS.ContainsKey(mtype) || !validMateRef(m["a"], compIds) || !validMateRef(m["b"], compIds)) throw damaged("invalid mate");
            if (m.ContainsKey("value") && m["value"] is not null && !isParam(m["value"])) throw damaged("invalid mate value");
            if (m.ContainsKey("rel") && m["rel"] is not null && !validPlacement(m["rel"])) throw damaged("invalid mate");
            if (!validMateExtras(m, compIds)) throw damaged("invalid mate");
            ids.Add(mid!);
        }
        var mateIds = new HashSet<string>(mates.Select(m => JsonUtil.Str(m!.AsObject()["id"])!));
        var explode = d["explode"] as JsonArray ?? new JsonArray();
        foreach (var sNode in explode)
        {
            if (!isObj(sNode)) throw damaged("invalid explode step");
            var s = sNode!.AsObject();
            var sid = JsonUtil.Str(s["id"]);
            if (!isStr(s["id"]) || ids.Contains(sid!) || s["comps"] is not JsonArray sc || !sc.All(c => compIds.Contains(JsonUtil.Str(c) ?? "")) || !isVec(s["dir"]) || !isParam(s["distance"])) throw damaged("invalid explode step");
            ids.Add(sid!);
        }
        // Motion studies (files from before them have none).
        if (d.ContainsKey("studies") && d["studies"] is not null && d["studies"] is not JsonArray) throw damaged("invalid motion study");
        var studiesNode = d["studies"] as JsonArray;
        var studies = studiesNode ?? new JsonArray();
        if (studies.Count > AsmConst.MAX_STUDIES) throw new Exception($"This assembly has {studies.Count} motion studies, more than Parametric can open (at most {AsmConst.MAX_STUDIES}).");
        foreach (var sNode in studies)
        {
            if (!isObj(sNode)) throw damaged("invalid motion study");
            var s = sNode!.AsObject();
            var sid = JsonUtil.Str(s["id"]);
            var dur = JsonUtil.Number(s["duration"]);
            var fps = JsonUtil.Number(s["fps"]);
            if (!isStr(s["id"]) || ids.Contains(sid!) || JsonUtil.Str(s["name"]) is null || !isNum(s["duration"]) || dur <= 0 || dur > 3600 || !isNum(s["fps"]) || fps < 1 || fps > 240
                || dur * fps > AsmConst.MAX_FRAMES || s["motors"] is not JsonArray motorsArr || motorsArr.Count > AsmConst.MAX_MOTORS) throw damaged("invalid motion study");
            ids.Add(sid!);
            foreach (var mo in motorsArr)
            {
                var moId = isObj(mo) ? JsonUtil.Str(mo!.AsObject()["id"]) : null;
                if (!validMotor(mo, compIds, mateIds) || (moId is not null && ids.Contains(moId))) throw damaged("invalid motor");
                ids.Add(moId!);
            }
        }
        if (d["drawing"] is not null && !(d["drawing"] is JsonValue dv && dv.GetValueKind() == System.Text.Json.JsonValueKind.Null) && !ValidateDrawing.Valid(d["drawing"])) throw damaged("invalid drawing");
        var units = Enum.GetNames<UnitSystem>().Contains(JsonUtil.Str(d["units"]) ?? "") ? Cam.ParseEnum<UnitSystem>(JsonUtil.Str(d["units"])) : UnitSystem.MMGS;
        var docName = JsonUtil.Str(d["name"]) is { Length: > 0 } dn ? dn : null;
        var baseDoc = NewAssembly(docName, units);
        var variables = new List<Variable>();
        if (d["variables"] is JsonArray varsArr)
        {
            var i = 0;
            foreach (var vNode in varsArr)
            {
                i++;
                if (!isObj(vNode)) continue;
                var v = vNode!.AsObject();
                if (JsonUtil.Str(v["name"]) is not { } vn) continue;
                var vid = isStr(v["id"]) ? JsonUtil.Str(v["id"])! : $"v{i}x";
                string expr;
                if (JsonUtil.Str(v["expr"]) is { } es) expr = es;
                else
                {
                    var ev = v["expr"];
                    expr = ev is null ? "" : ev is JsonValue jv ? (jv.GetValueKind() == System.Text.Json.JsonValueKind.String ? jv.GetValue<string>() : jv.ToJsonString()) : ev.ToJsonString();
                }
                variables.Add(new Variable { Id = vid, Name = vn, Expr = expr });
            }
        }
        var doc = new AssemblyDocument
        {
            Format = AsmConst.ASSEMBLY_FORMAT,
            Version = 1,
            Name = docName ?? baseDoc.Name,
            Units = units,
            Decimals = JsonUtil.Number(d["decimals"]) is { } dec && Js.IsInteger(dec) && dec >= 0 && dec <= 8 ? (int)dec : baseDoc.Decimals,
            Material = null,
            Color = baseDoc.Color,
            Variables = variables,
            Features = new(),
            Rollback = null,
            Blobs = blobs.ToDictionary(kv => kv.Key, kv => JsonUtil.Str(kv.Value)!),
            Parts = new(),
            Components = new(),
            Mates = new(),
            Explode = new(),
            Exploded = false,
            Created = isNum(d["created"]) && Math.Abs(JsonUtil.Number(d["created"])!.Value) < 8.64e15 ? JsonUtil.Number(d["created"])!.Value : baseDoc.Created,
            Modified = isNum(d["modified"]) && Math.Abs(JsonUtil.Number(d["modified"])!.Value) < 8.64e15 ? JsonUtil.Number(d["modified"])!.Value : baseDoc.Modified,
            NextId = 1,
            Drawing = null,
            Cam = null,
            Study = null,
        };
        var colorRx = new Regex("^#[0-9a-f]{6}$", RegexOptions.IgnoreCase);
        foreach (var pNode in partsArr)
        {
            var p = pNode!.AsObject();
            PartSource? source = null;
            if (isObj(p["source"]))
            {
                var so = p["source"]!.AsObject();
                source = new PartSource { Type = JsonUtil.Str(so["type"]) ?? "cloud", Path = JsonUtil.Str(so["path"]), Id = JsonUtil.Str(so["id"]) };
            }
            PartVersion? version = null;
            if (isObj(p["version"]) && isNum(p["version"]!.AsObject()["modified"]))
            {
                var vo = p["version"]!.AsObject();
                version = new PartVersion { Modified = JsonUtil.Number(vo["modified"])!.Value, Size = isNum(vo["size"]) ? JsonUtil.Number(vo["size"]) : null };
            }
            var pcolor = JsonUtil.Str(p["color"]);
            doc.Parts.Add(new AsmPart
            {
                Id = JsonUtil.Str(p["id"])!, Name = JsonUtil.Str(p["name"]) ?? "", Source = source, Blob = JsonUtil.Str(p["blob"])!, Version = version,
                Color = pcolor is not null && colorRx.IsMatch(pcolor) ? pcolor : MateInfo.PART_COLORS[0],
            });
        }
        foreach (var cNode in compsArr)
        {
            var c = cNode!.AsObject();
            var pl = c["placement"]!.AsObject();
            var qArr = pl["q"]!.AsArray();
            var q = new Quat(JsonUtil.Number(qArr[0])!.Value, JsonUtil.Number(qArr[1])!.Value, JsonUtil.Number(qArr[2])!.Value, JsonUtil.Number(qArr[3])!.Value);
            doc.Components.Add(new AsmComponent
            {
                Id = JsonUtil.Str(c["id"])!,
                Name = JsonUtil.Str(c["name"]) is { Length: > 0 } cn ? cn : JsonUtil.Str(c["id"])!,
                Part = JsonUtil.Str(c["part"])!,
                Placement = new Placement { P = JsonUtil.Vec3From(pl["p"]), Q = Vec.QNormalize(q) },
                Fixed = JsonUtil.Bool(c["fixed"]) == true,
                Hidden = JsonUtil.Bool(c["hidden"]) == true ? true : null,
                Suppressed = JsonUtil.Bool(c["suppressed"]) == true ? true : null,
            });
        }
        foreach (var mNode in mates)
        {
            var m = ParametricJson.Deserialize<Mate>(mNode!);
            if (m.Name.Length == 0) m.Name = m.Id;
            m.Aligned = m.Aligned == true;
            m.Flip = m.Flip == true ? true : null;
            m.Suppressed = m.Suppressed == true ? true : null;
            doc.Mates.Add(m);
        }
        foreach (var sNode in explode)
        {
            var s = sNode!.AsObject();
            var dist = s["distance"]!;
            var distParam = dist.GetValueKind() == System.Text.Json.JsonValueKind.String ? new Param(JsonUtil.Str(dist)!) : new Param(JsonUtil.Number(dist) ?? 0);
            var compsSeen = new LinkedHashSet<string>();
            foreach (var cn in s["comps"]!.AsArray()) compsSeen.Add(JsonUtil.Str(cn)!);
            doc.Explode.Add(new ExplodeStep
            {
                Id = JsonUtil.Str(s["id"])!,
                Name = JsonUtil.Str(s["name"]) is { Length: > 0 } sn ? sn : JsonUtil.Str(s["id"])!,
                Comps = compsSeen.ToList(),
                Dir = JsonUtil.Vec3From(s["dir"]),
                Distance = distParam,
            });
        }
        doc.Exploded = JsonUtil.Bool(d["exploded"]) == true && explode.Count > 0;
        if (studies.Count > 0)
        {
            doc.Studies = new List<MotionStudy>();
            foreach (var sNode in studies)
            {
                var s = sNode!.AsObject();
                var st = new MotionStudy
                {
                    Id = JsonUtil.Str(s["id"])!,
                    Name = JsonUtil.Str(s["name"]) is { Length: > 0 } sn ? sn : JsonUtil.Str(s["id"])!,
                    Duration = JsonUtil.Number(s["duration"])!.Value,
                    Fps = JsonUtil.Number(s["fps"])!.Value,
                    Motors = new(),
                };
                foreach (var mo in s["motors"]!.AsArray())
                    st.Motors.Add(MotorCopy(ParametricJson.Deserialize<MotionMotor>(mo!)));
                doc.Studies.Add(st);
            }
        }
        if (d["drawing"] is not null && !(d["drawing"] is JsonValue dv2 && dv2.GetValueKind() == System.Text.Json.JsonValueKind.Null))
            doc.Drawing = ParametricJson.Deserialize<DrawingDoc>(d["drawing"]!);
        // New ids must not collide with existing ones, even when the counter is stale.
        double max = 0;
        foreach (var id in ids.Concat(variables.Select(v => v.Id)))
        {
            var mm = Regex.Match(id, "^[a-z]+(\\d+)$", RegexOptions.IgnoreCase);
            if (mm.Success && double.TryParse(mm.Groups[1].Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var num) && Js.IsSafeInteger(num))
                max = Math.Max(max, num);
        }
        var nextId = JsonUtil.Number(d["nextId"]);
        doc.NextId = Math.Max(nextId is { } nid && Js.IsSafeInteger(nid) && nid > 0 ? nid : 1, max + 1);
        return doc;
    }

    /// <summary>
    /// A part or an assembly from a .parametric file's text. Parts take exactly
    /// the path they always did; an assembly is told by its format.
    /// </summary>
    public static PartDocument ParseAnyDocument(string text)
    {
        if (Regex.IsMatch(text[..Math.Min(200, text.Length)], "^\\s*\\{\\s*\"format\"\\s*:\\s*\"parametric-assembly\"")) return ParseAssembly(text);
        try
        {
            return Document.ParseDocument(text);
        }
        catch
        {
            // An assembly whose format is not written first (edited by hand, say).
            if (text.Length < 50_000_000 && text.Contains(AsmConst.ASSEMBLY_FORMAT))
            {
                JsonNode? raw = null;
                try { raw = JsonNode.Parse(text); } catch { /* not JSON: the part error says so */ }
                if (raw is not null && JsonUtil.Str(raw is JsonObject ro ? ro["format"] : null) == AsmConst.ASSEMBLY_FORMAT) return ValidateAssembly(raw);
            }
            throw;
        }
    }

    /// <summary>A motor with only the fields it may have (a file's other fields are dropped).</summary>
    public static MotionMotor MotorCopy(MotionMotor m)
    {
        var o = new MotionMotor
        {
            Id = m.Id, Name = m.Name.Length > 0 ? m.Name : m.Id, Kind = m.Kind, Profile = m.Profile,
            Ref = m.Ref?.Clone(), Mate = m.Mate, Speed = m.Speed, Amplitude = m.Amplitude, Frequency = m.Frequency, From = m.From, To = m.To,
            Rpm = m.Rpm == true ? true : null, Reverse = m.Reverse == true ? true : null, Suppressed = m.Suppressed == true ? true : null,
        };
        return o;
    }

    /// <summary>Allocates a new id in an assembly (components, parts, mates, explode steps, motion studies and motors).</summary>
    public static string NextAsmId(AssemblyDocument doc, string prefix)
    {
        var studies = doc.Studies ?? new List<MotionStudy>();
        var used = new HashSet<string>();
        foreach (var p in doc.Parts) used.Add(p.Id);
        foreach (var c in doc.Components) used.Add(c.Id);
        foreach (var m in doc.Mates) used.Add(m.Id);
        foreach (var s in doc.Explode) used.Add(s.Id);
        foreach (var s in studies) { used.Add(s.Id); foreach (var m in s.Motors) used.Add(m.Id); }
        string id;
        do id = $"{prefix}{Js.Num(doc.NextId++)}"; while (used.Contains(id));
        return id;
    }

    /// <summary>A new key for an embedded part copy (copies are immutable: an update gets a new key).</summary>
    public static string NewPartBlobId(PartDocument doc)
    {
        string id;
        do id = $"a{RandomString(8)}{ToBase36(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())}"; while (doc.Blobs.ContainsKey(id));
        return id;
    }

    private static string RandomString(int len)
    {
        const string chars = "0123456789abcdefghijklmnopqrstuvwxyz";
        var bytes = new byte[len];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        return new string(bytes.Select(b => chars[b % 36]).ToArray());
    }

    private static string ToBase36(long v)
    {
        const string chars = "0123456789abcdefghijklmnopqrstuvwxyz";
        if (v == 0) return "0";
        var s = "";
        while (v > 0) { s = chars[(int)(v % 36)] + s; v /= 36; }
        return s;
    }

    /// <summary>Instance name for a new component of a part: "name&lt;n&gt;" with the first free n.</summary>
    public static string InstanceName(AssemblyDocument doc, string partName)
    {
        var taken = new HashSet<string>(doc.Components.Select(c => c.Name.ToLowerInvariant()));
        var n = 1;
        while (taken.Contains($"{partName}<{n}>".ToLowerInvariant())) n++;
        return $"{partName}<{n}>";
    }

    /// <summary>The colour a newly embedded part gets: the first palette colour not used yet.</summary>
    public static string NextPartColor(AssemblyDocument doc)
    {
        var used = new HashSet<string>(doc.Parts.Select(p => p.Color.ToLowerInvariant()));
        return MateInfo.PART_COLORS.FirstOrDefault(c => !used.Contains(c)) ?? MateInfo.PART_COLORS[doc.Parts.Count % MateInfo.PART_COLORS.Length];
    }

    /// <summary>The entities a mate references (its second pair, and a cam's other faces, too).</summary>
    public static List<MateRef> MateRefs(Mate m)
    {
        var list = new List<MateRef> { m.A, m.B };
        if (m.A2 is not null) list.Add(m.A2);
        if (m.B2 is not null) list.Add(m.B2);
        if (m.Chain is not null && m.A.Kind == "comp")
            foreach (var face in m.Chain)
                list.Add(new MateRef { Kind = "comp", Comp = m.A.Comp, Face = face });
        return list;
    }

    /// <summary>The components a mate references.</summary>
    public static List<string> MateComps(Mate m)
    {
        var output = new List<string>();
        foreach (var r in MateRefs(m))
            if (r.Kind == "comp" && r.Comp is not null && !output.Contains(r.Comp)) output.Add(r.Comp);
        return output;
    }
}

/// <summary>
/// Parses embedded part documents. Kept by blob key: a key always holds the
/// same text, so the parsed document can be reused until the key goes away.
/// </summary>
public sealed class PartCache
{
    private sealed class Entry
    {
        public string Text = "";
        public PartDocument? Doc;
        public string? Error;
    }

    private readonly Dictionary<string, Entry> _cache = new();
    private readonly Func<string, PartDocument> _parse;

    public PartCache(Func<string, PartDocument> parse) { _parse = parse; }

    public (PartDocument? Doc, string? Error) Get(AssemblyDocument doc, string partId)
    {
        var p = doc.Parts.FirstOrDefault(x => x.Id == partId);
        if (p is null) return (null, "The part is missing from the assembly");
        if (!doc.Blobs.TryGetValue(p.Blob, out var text)) return (null, "The copy of the part kept in the assembly is missing");
        if (_cache.TryGetValue(p.Blob, out var hit) && hit.Text == text) return (hit.Doc, hit.Error);
        PartDocument? parsed = null;
        string? error = null;
        try
        {
            parsed = _parse(text);
        }
        catch (Exception e)
        {
            error = e.Message;
        }
        var entry = new Entry { Text = text, Doc = parsed, Error = error };
        _cache[p.Blob] = entry;
        return (parsed, error);
    }

    /// <summary>Forgets copies no longer referenced by the document.</summary>
    public void Prune(AssemblyDocument doc)
    {
        var keep = new HashSet<string>(doc.Parts.Select(p => p.Blob));
        foreach (var k in _cache.Keys.ToList())
            if (!keep.Contains(k)) _cache.Remove(k);
    }
}

/// <summary>A small insertion-ordered set for normalising lists.</summary>
internal sealed class LinkedHashSet<T> : IEnumerable<T>
{
    private readonly List<T> _list = new();
    private readonly HashSet<T> _set = new();
    public bool Add(T item)
    {
        if (!_set.Add(item)) return false;
        _list.Add(item);
        return true;
    }
    public int Count => _list.Count;
    public IEnumerator<T> GetEnumerator() => _list.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _list.GetEnumerator();
}

public static class AssemblyBom
{
    /// <summary>
    /// The assembly's bill of materials: one row per part, counting its
    /// components that are not suppressed (hidden ones count: they are still in
    /// the assembly). `partDoc` gives the embedded part document (for its material).
    /// </summary>
    public static List<BomRow> AssemblyBomOf(AssemblyDocument doc, Func<string, PartDocument?>? partDoc = null)
    {
        partDoc ??= _ => null;
        var rows = new List<BomRow>();
        foreach (var c in doc.Components)
        {
            if (c.Suppressed == true) continue;
            var row = rows.FirstOrDefault(r => r.Part == c.Part);
            if (row is null)
            {
                var p = doc.Parts.FirstOrDefault(x => x.Id == c.Part);
                if (p is null) continue;
                row = new BomRow { Item = rows.Count + 1, Part = p.Id, Name = p.Name, Quantity = 0, Material = partDoc(p.Id)?.Material?.Name ?? "", Source = p.Source };
                rows.Add(row);
            }
            row.Quantity++;
        }
        return rows;
    }

    /// <summary>The bill of materials as CSV text (for spreadsheets), or tab-separated (`sep` '\t', to paste into one).</summary>
    public static string BomCsv(List<BomRow> rows, string sep = ",")
    {
        string Cell(string v) => Regex.IsMatch(v, "[\\\"\\n\\r]") || v.Contains(sep) ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
        var lines = new List<string> { string.Join(sep, new[] { "Item No.", "Part Name", "Quantity", "Material" }.Select(Cell)) };
        foreach (var r in rows)
            lines.Add(string.Join(sep, new[] { r.Item.ToString(System.Globalization.CultureInfo.InvariantCulture), r.Name, r.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture), r.Material }.Select(Cell)));
        return string.Join("\n", lines);
    }
}
