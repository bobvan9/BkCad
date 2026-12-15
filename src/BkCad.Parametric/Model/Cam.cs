// Ported from reference/everything/src/parametric/src/model/cam.ts (AGPL-3.0-only).
// CAM (computer-aided manufacturing) data kept with the part: the cutting
// tools, the setups (how the part sits on the machine, its stock and work
// origin) and each setup's machining operations. Plain JSON like the rest of
// the part, in millimetres, degrees, millimetres per minute and revolutions
// per minute. Toolpaths are not stored: they are generated from the part.

using System.Text.Json.Nodes;

namespace BkCad.Parametric.Model;

// ---- types ----

public sealed class CamTool
{
    public string Id { get; set; } = "";
    /// <summary>Tool number in the machine's tool changer (T1...).</summary>
    public double Number { get; set; }
    public string Name { get; set; } = "";
    /// <summary>flat | ball | bull | drill | chamfer</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<CamToolType>))]
    public CamToolType Type { get; set; }
    public double Diameter { get; set; }
    /// <summary>Bull nose end mills: radius of the rounded corners.</summary>
    public double? CornerRadius { get; set; }
    /// <summary>Drills and chamfer mills: included angle of the point (118 for a drill, 90 for a chamfer mill).</summary>
    public double? TipAngle { get; set; }
    /// <summary>Length of the cutting part.</summary>
    public double FluteLength { get; set; }
    public double Flutes { get; set; }
    /// <summary>Spindle speed (rpm).</summary>
    public double Rpm { get; set; }
    /// <summary>Cutting feed (mm/min).</summary>
    public double Feed { get; set; }
    /// <summary>Plunge and ramp feed (mm/min).</summary>
    public double Plunge { get; set; }
    public bool Coolant { get; set; }
}

public enum CamToolType { flat, ball, bull, drill, chamfer }
public enum CamAxis
{
    [System.Text.Json.Serialization.JsonStringEnumMemberName("+X")] PX,
    [System.Text.Json.Serialization.JsonStringEnumMemberName("-X")] NX,
    [System.Text.Json.Serialization.JsonStringEnumMemberName("+Y")] PY,
    [System.Text.Json.Serialization.JsonStringEnumMemberName("-Y")] NY,
    [System.Text.Json.Serialization.JsonStringEnumMemberName("+Z")] PZ,
    [System.Text.Json.Serialization.JsonStringEnumMemberName("-Z")] NZ,
}
public enum CamOrigin { topCenter, topFrontLeft, topBackLeft, bottomFrontLeft, modelOrigin }
public enum CamOpType { face, contour, pocket, drill, bore, rough, parallel, waterline }
public enum CamController { fanuc, haas, linuxcnc, mach3, grbl }
public enum CamStockMode { offset, @fixed }
public enum CamDirection { climb, conventional }
public enum ClearingPattern { offset, zigzag }
public enum EntryKind { helix, ramp, plunge }
public enum DrillCycle { drill, peck, chipBreak }
public enum ParallelBoundary { stock, silhouette }

public sealed class CamStock
{
    /// <summary>'offset': the part's bounding box grown by the offsets; 'fixed': a box of this size around the part.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<CamStockMode>))]
    public CamStockMode Mode { get; set; }
    /// <summary>Offset mode: added around the sides, above and below the part.</summary>
    public double Side { get; set; }
    public double Top { get; set; }
    public double Bottom { get; set; }
    /// <summary>Fixed mode: width (X), depth (Y) and height (Z) on the machine.</summary>
    public double[] Size { get; set; } = new double[3];
}

public abstract class CamOperation
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public abstract CamOpType Type { get; }
    public string Tool { get; set; } = "";
    public bool? Suppressed { get; set; }
    /// <summary>Feeds and speeds overriding the tool's (absent: the tool's).</summary>
    public double? Rpm { get; set; }
    public double? Feed { get; set; }
    public double? Plunge { get; set; }
}

/// <summary>Faces the top of the stock down to the top of the part.</summary>
public sealed class FaceOp : CamOperation
{
    public override CamOpType Type => CamOpType.face;
    public double Stepover { get; set; }
    public double Stepdown { get; set; }
    /// <summary>Left on top of the part (absent: 0).</summary>
    public double Leave { get; set; }
    /// <summary>Angle of the passes from the machine's X axis (degrees).</summary>
    public double Angle { get; set; }
}

public sealed class ContourTabs
{
    public double Count { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
}

/// <summary>Cuts around the outside of the part, through its full height.</summary>
public sealed class ContourOp : CamOperation
{
    public override CamOpType Type => CamOpType.contour;
    public double Stepdown { get; set; }
    /// <summary>Stock to leave on the walls.</summary>
    public double Leave { get; set; }
    /// <summary>How far below the bottom of the part to cut.</summary>
    public double Breakthrough { get; set; }
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<CamDirection>))]
    public CamDirection Direction { get; set; }
    /// <summary>Holding tabs left in the last passes (count 0: none).</summary>
    public ContourTabs Tabs { get; set; } = new();
    /// <summary>Radius of the arcs leading on and off the wall (0: straight on).</summary>
    public double Lead { get; set; }
    /// <summary>Angle the passes ramp down at along the contour (degrees from horizontal).</summary>
    public double RampAngle { get; set; }
}

/// <summary>Clears pockets down to picked flat floors.</summary>
public sealed class PocketOp : CamOperation
{
    public override CamOpType Type => CamOpType.pocket;
    /// <summary>Floors of the pockets (planar faces facing the tool).</summary>
    public List<FaceRef> Faces { get; set; } = new();
    public double Stepover { get; set; }
    public double Stepdown { get; set; }
    /// <summary>Stock to leave on the walls and floor.</summary>
    public double Leave { get; set; }
    public double FloorLeave { get; set; }
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ClearingPattern>))]
    public ClearingPattern Pattern { get; set; }
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<CamDirection>))]
    public CamDirection Direction { get; set; }
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<EntryKind>))]
    public EntryKind Entry { get; set; }
    /// <summary>Ramp and helix angle (degrees from horizontal).</summary>
    public double RampAngle { get; set; }
}

public sealed class HoleRef
{
    /// <summary>One of the hole's cylindrical faces.</summary>
    public FaceRef Face { get; set; } = new();
}

/// <summary>Drills holes with a drill (canned cycles).</summary>
public sealed class DrillOp : CamOperation
{
    public override CamOpType Type => CamOpType.drill;
    /// <summary>Holes to drill; empty: every hole of the tool's diameter that opens toward the tool.</summary>
    public List<HoleRef> Holes { get; set; } = new();
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<DrillCycle>))]
    public DrillCycle Cycle { get; set; }
    /// <summary>Peck depth (peck and chip break cycles).</summary>
    public double Peck { get; set; }
    /// <summary>Dwell at the bottom (seconds).</summary>
    public double Dwell { get; set; }
    /// <summary>Extra depth through holes that go through the part.</summary>
    public double Breakthrough { get; set; }
    /// <summary>Through holes: the drill point goes all the way through (adds the point's length).</summary>
    public bool TipThrough { get; set; }
}

/// <summary>Mills holes larger than the tool along a helix.</summary>
public sealed class BoreOp : CamOperation
{
    public override CamOpType Type => CamOpType.bore;
    public List<HoleRef> Holes { get; set; } = new();
    /// <summary>Depth per turn of the helix.</summary>
    public double Pitch { get; set; }
    public double Leave { get; set; }
    public double Breakthrough { get; set; }
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<CamDirection>))]
    public CamDirection Direction { get; set; }
}

/// <summary>Removes the bulk of the stock around the part in levels (3D).</summary>
public sealed class RoughOp : CamOperation
{
    public override CamOpType Type => CamOpType.rough;
    public double Stepover { get; set; }
    public double Stepdown { get; set; }
    public double Leave { get; set; }
    public double FloorLeave { get; set; }
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ClearingPattern>))]
    public ClearingPattern Pattern { get; set; }
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<CamDirection>))]
    public CamDirection Direction { get; set; }
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<EntryKind>))]
    public EntryKind Entry { get; set; }
    public double RampAngle { get; set; }
}

/// <summary>Finishes the surfaces with parallel passes (3D).</summary>
public sealed class ParallelOp : CamOperation
{
    public override CamOpType Type => CamOpType.parallel;
    public double Stepover { get; set; }
    /// <summary>Angle of the passes from the machine's X axis (degrees).</summary>
    public double Angle { get; set; }
    public double Leave { get; set; }
    /// <summary>Chord tolerance of the passes.</summary>
    public double Tolerance { get; set; }
    /// <summary>Area machined: the stock, or the part's outline (plus the tool radius).</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ParallelBoundary>))]
    public ParallelBoundary Boundary { get; set; }
    /// <summary>Only surfaces flatter than this (degrees from horizontal); 90: all.</summary>
    public double MaxSlope { get; set; }
}

/// <summary>Finishes steep walls with constant-height passes (3D).</summary>
public sealed class WaterlineOp : CamOperation
{
    public override CamOpType Type => CamOpType.waterline;
    public double Stepdown { get; set; }
    public double Leave { get; set; }
    public double Tolerance { get; set; }
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<CamDirection>))]
    public CamDirection Direction { get; set; }
}

public sealed class CamSetup
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<CamAxis>))]
    public CamAxis Axis { get; set; }
    /// <summary>Turn of the part about the tool axis (degrees, a multiple of 90).</summary>
    public double Rotation { get; set; }
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<CamOrigin>))]
    public CamOrigin Origin { get; set; }
    public CamStock Stock { get; set; } = new();
    /// <summary>Heights above the top of the stock: rapid moves above clearance, feeds start from retract.</summary>
    public double Clearance { get; set; }
    public double Retract { get; set; }
    /// <summary>Work offset (54 for G54 ... 59).</summary>
    public double WorkOffset { get; set; }
    public List<CamOperation> Ops { get; set; } = new();
}

public sealed class CamPost
{
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<CamController>))]
    public CamController Controller { get; set; }
    /// <summary>Program number (O-number for Fanuc and Haas).</summary>
    public double Program { get; set; }
    /// <summary>Output inch (G20) or millimetre (G21) values; absent: the part's units.</summary>
    public string? Units { get; set; } // "mm" | "in"
    /// <summary>Write arcs as G2/G3 (else as short lines).</summary>
    public bool Arcs { get; set; }
    /// <summary>Write line numbers (N10, N20...).</summary>
    public bool LineNumbers { get; set; }
    /// <summary>Write drilling as canned cycles (G81/G83/G73); else as moves.</summary>
    public bool CannedCycles { get; set; }
    /// <summary>Rapid feed of the machine, for the cycle time estimate (mm/min).</summary>
    public double RapidFeed { get; set; }
}

public sealed class CamDoc
{
    public List<CamTool> Tools { get; set; } = new();
    public List<CamSetup> Setups { get; set; } = new();
    public CamPost Post { get; set; } = new();
}

// ---- labels ----

public static class CamInfo
{
    public static readonly IReadOnlyDictionary<CamOpType, string> CAM_OP_LABELS = new Dictionary<CamOpType, string>
    {
        [CamOpType.face] = "Face",
        [CamOpType.contour] = "2D Contour",
        [CamOpType.pocket] = "2D Pocket",
        [CamOpType.drill] = "Drill",
        [CamOpType.bore] = "Bore",
        [CamOpType.rough] = "3D Rough",
        [CamOpType.parallel] = "Parallel",
        [CamOpType.waterline] = "Waterline",
    };

    public static readonly IReadOnlyDictionary<CamOpType, string> CAM_OP_ICONS = new Dictionary<CamOpType, string>
    {
        [CamOpType.face] = "camFace",
        [CamOpType.contour] = "camContour",
        [CamOpType.pocket] = "camPocket",
        [CamOpType.drill] = "camDrill",
        [CamOpType.bore] = "camBore",
        [CamOpType.rough] = "camRough",
        [CamOpType.parallel] = "camParallel",
        [CamOpType.waterline] = "camWaterline",
    };

    public static readonly IReadOnlyDictionary<CamToolType, string> TOOL_TYPE_LABELS = new Dictionary<CamToolType, string>
    {
        [CamToolType.flat] = "Flat end mill",
        [CamToolType.ball] = "Ball end mill",
        [CamToolType.bull] = "Bull nose end mill",
        [CamToolType.drill] = "Drill",
        [CamToolType.chamfer] = "Chamfer mill",
    };

    public static readonly IReadOnlyDictionary<CamController, string> CONTROLLER_LABELS = new Dictionary<CamController, string>
    {
        [CamController.fanuc] = "Fanuc (generic)",
        [CamController.haas] = "Haas",
        [CamController.linuxcnc] = "LinuxCNC",
        [CamController.mach3] = "Mach3 / Mach4",
        [CamController.grbl] = "Grbl",
    };

    public static readonly CamAxis[] AXES = { CamAxis.PX, CamAxis.NX, CamAxis.PY, CamAxis.NY, CamAxis.PZ, CamAxis.NZ };
    public static readonly CamAxis[] ALL_AXES = AXES;
    public static readonly CamOrigin[] ORIGINS = { CamOrigin.topCenter, CamOrigin.topFrontLeft, CamOrigin.topBackLeft, CamOrigin.bottomFrontLeft, CamOrigin.modelOrigin };
    public static readonly CamToolType[] TOOL_TYPES = { CamToolType.flat, CamToolType.ball, CamToolType.bull, CamToolType.drill, CamToolType.chamfer };
    public static readonly CamOpType[] OP_TYPES = { CamOpType.face, CamOpType.contour, CamOpType.pocket, CamOpType.drill, CamOpType.bore, CamOpType.rough, CamOpType.parallel, CamOpType.waterline };
    public static readonly CamController[] CONTROLLERS = { CamController.fanuc, CamController.haas, CamController.linuxcnc, CamController.mach3, CamController.grbl };
}

public static class Cam
{
    /// <summary>The tool types an operation can use.</summary>
    public static CamToolType[] OpToolTypes(CamOpType type)
    {
        switch (type)
        {
            case CamOpType.drill: return new[] { CamToolType.drill, CamToolType.flat };
            case CamOpType.face: case CamOpType.contour: case CamOpType.pocket: case CamOpType.bore: case CamOpType.rough: return new[] { CamToolType.flat, CamToolType.bull };
            case CamOpType.parallel: return new[] { CamToolType.ball, CamToolType.bull, CamToolType.flat, CamToolType.chamfer };
            case CamOpType.waterline: return new[] { CamToolType.ball, CamToolType.bull, CamToolType.flat };
        }
        return Array.Empty<CamToolType>();
    }

    /// <summary>New CAM data; `id` gives ids from the part's counter (so they never meet a feature's).</summary>
    public static CamDoc NewCamDoc(Func<string, string> id, bool inch = false)
    {
        var cam = new CamDoc
        {
            Tools = DefaultTools(id, inch),
            Setups = new List<CamSetup>(),
            Post = NewDefaultPost(),
        };
        return cam;
    }

    public static CamPost NewDefaultPost() => new()
    {
        Controller = CamController.fanuc, Program = 1001, Arcs = true, LineNumbers = false, CannedCycles = true, RapidFeed = 5000,
    };

    /// <summary>A starting tool library: common end mills and drills.</summary>
    public static List<CamTool> DefaultTools(Func<string, string> id, bool inch = false)
    {
        double Mm(double v, double i) => inch ? i * 25.4 : v;
        CamTool T(double number, string name, CamToolType type, double d, double? tipAngle = null, double? feed = null, double? plunge = null, double? rpm = null)
        {
            return new CamTool
            {
                Id = id("t"), Number = number, Name = name, Type = type, Diameter = d, FluteLength = Math.Max(3 * d, 6), Flutes = type == CamToolType.drill ? 2 : 3,
                Rpm = rpm ?? Js.Round(Math.Min(18000, 80000 / Math.Max(1, d))), Feed = feed ?? Js.Round(Math.Max(150, Math.Min(2500, 120 * d))), Plunge = plunge ?? Js.Round(Math.Max(80, Math.Min(800, 40 * d))), Coolant = true,
                TipAngle = tipAngle,
            };
        }
        return new List<CamTool>
        {
            T(1, inch ? "1/2\" flat end mill" : "12 mm flat end mill", CamToolType.flat, Mm(12, 0.5)),
            T(2, inch ? "1/4\" flat end mill" : "6 mm flat end mill", CamToolType.flat, Mm(6, 0.25)),
            T(3, inch ? "1/8\" flat end mill" : "3 mm flat end mill", CamToolType.flat, Mm(3, 0.125)),
            T(4, inch ? "1/4\" ball end mill" : "6 mm ball end mill", CamToolType.ball, Mm(6, 0.25)),
            T(5, inch ? "1/8\" ball end mill" : "3 mm ball end mill", CamToolType.ball, Mm(3, 0.125)),
            T(6, inch ? "#7 drill (M5 tap)" : "4.2 mm drill (M5 tap)", CamToolType.drill, inch ? 0.201 * 25.4 : 4.2, tipAngle: 118, feed: 200, plunge: 200, rpm: 2500),
            T(7, inch ? "1/4\" drill" : "5 mm drill", CamToolType.drill, Mm(5, 0.25), tipAngle: 118, feed: 220, plunge: 220, rpm: 2200),
            T(8, inch ? "1/2\" chamfer mill 90°" : "10 mm chamfer mill 90°", CamToolType.chamfer, Mm(10, 0.5), tipAngle: 90),
        };
    }

    internal static bool Finite(JsonNode? v, double lo = double.NegativeInfinity, double hi = double.PositiveInfinity)
        => JsonUtil.Number(v) is { } n && double.IsFinite(n) && n >= lo && n <= hi;
    internal static bool IsObj(JsonNode? v) => JsonUtil.IsObj(v);
    private static bool OneOf<T>(JsonNode? v, T[] all) where T : struct, Enum
    {
        var s = JsonUtil.Str(v);
        if (s is null) return false;
        foreach (var e in all) if (JsonUtil.EnumName(e) == s) return true;
        return false;
    }

    private static bool ValidFaceRef(JsonNode? v)
    {
        if (!IsObj(v)) return false;
        var o = v!.AsObject();
        if (JsonUtil.Str(o["name"]) is null) return false;
        if (!IsObj(o["sig"])) return false;
        var sig = o["sig"]!.AsObject();
        return JsonUtil.Str(sig["type"]) is not null && sig["c"] is JsonArray;
    }

    private static bool ValidTool(JsonNode? t)
    {
        if (!IsObj(t)) return false;
        var o = t!.AsObject();
        return JsonUtil.Str(o["id"]) is not null && JsonUtil.Str(o["name"]) is not null && OneOf(o["type"], CamInfo.TOOL_TYPES) && Finite(o["diameter"], 1e-3, 1e4)
            && Finite(o["number"], 0, 1e6) && Finite(o["rpm"], 0) && Finite(o["feed"], 0) && Finite(o["plunge"], 0);
    }

    private static bool ValidOp(JsonNode? o)
    {
        if (!IsObj(o)) return false;
        var m = o!.AsObject();
        if (JsonUtil.Str(m["id"]) is null || JsonUtil.Str(m["name"]) is null || !OneOf(m["type"], CamInfo.OP_TYPES) || JsonUtil.Str(m["tool"]) is null) return false;
        var type = JsonUtil.Str(m["type"]);
        if (type == "pocket" && !(m["faces"] is JsonArray faces && faces.All(ValidFaceRef))) return false;
        if ((type == "drill" || type == "bore") && !(m["holes"] is JsonArray holes && holes.All(x => IsObj(x) && ValidFaceRef(x!.AsObject()["face"])))) return false;
        return true;
    }

    /// <summary>
    /// Checks and completes CAM data read from a file. Returns null for data that
    /// is not CAM data at all; drops tools and operations that are damaged, and
    /// fills in values added since the file was written from the defaults.
    /// </summary>
    public static CamDoc? NormalizeCam(JsonNode? raw)
    {
        if (!IsObj(raw)) return null;
        var r = raw!.AsObject();
        var basePost = NewDefaultPost();
        var tools = new List<CamTool>();
        if (r["tools"] is JsonArray rawTools)
        {
            foreach (var tNode in rawTools)
            {
                if (!ValidTool(tNode)) continue;
                var m = tNode!.AsObject();
                var tool = new CamTool
                {
                    Id = JsonUtil.Str(m["id"])!,
                    Number = Js.Round(JsonUtil.Number(m["number"])!.Value),
                    Name = JsonUtil.Str(m["name"])!,
                    Type = ParseEnum<CamToolType>(JsonUtil.Str(m["type"])),
                    Diameter = JsonUtil.Number(m["diameter"])!.Value,
                    FluteLength = Finite(m["fluteLength"], 0) ? JsonUtil.Number(m["fluteLength"])!.Value : JsonUtil.Number(m["diameter"])!.Value * 3,
                    Flutes = Finite(m["flutes"], 1, 20) ? Js.Round(JsonUtil.Number(m["flutes"])!.Value) : 2,
                    Rpm = JsonUtil.Number(m["rpm"])!.Value,
                    Feed = JsonUtil.Number(m["feed"])!.Value,
                    Plunge = JsonUtil.Number(m["plunge"])!.Value,
                    Coolant = JsonUtil.Bool(m["coolant"]) != false,
                };
                if (m.ContainsKey("cornerRadius") && Finite(m["cornerRadius"], 0)) tool.CornerRadius = JsonUtil.Number(m["cornerRadius"])!.Value;
                if (m.ContainsKey("tipAngle") && Finite(m["tipAngle"], 1, 179)) tool.TipAngle = JsonUtil.Number(m["tipAngle"])!.Value;
                tools.Add(tool);
            }
        }
        var ids = new HashSet<string>();
        var uniqueTools = tools.Where(t => !ids.Contains(t.Id) && ids.Add(t.Id)).ToList();
        var setups = new List<CamSetup>();
        if (r["setups"] is JsonArray rawSetups)
        {
            foreach (var sNode in rawSetups)
            {
                if (!IsObj(sNode)) continue;
                var s = sNode!.AsObject();
                var sid = JsonUtil.Str(s["id"]);
                if (sid is null || ids.Contains(sid)) continue;
                ids.Add(sid);
                var st = IsObj(s["stock"]) ? s["stock"]!.AsObject() : new JsonObject();
                var size = st["size"] is JsonArray sz && sz.Count == 3 && sz.All(v => Finite(v, 0)) ? new[] { JsonUtil.Number(sz[0])!.Value, JsonUtil.Number(sz[1])!.Value, JsonUtil.Number(sz[2])!.Value } : new double[] { 100, 100, 25 };
                var ops = new List<CamOperation>();
                if (s["ops"] is JsonArray rawOps)
                {
                    var validOps = rawOps.Where(ValidOp).Select(o => o!.AsObject()).ToList();
                    foreach (var o in validOps)
                    {
                        var oid = JsonUtil.Str(o["id"])!;
                        if (ids.Contains(oid) || !ids.Add(oid)) continue;
                        ops.Add(WithOpDefaults(o));
                    }
                }
                setups.Add(new CamSetup
                {
                    Id = sid,
                    Name = JsonUtil.Str(s["name"]) ?? "Setup",
                    Axis = OneOf(s["axis"], CamInfo.AXES) ? ParseEnum<CamAxis>(JsonUtil.Str(s["axis"])) : CamAxis.PY,
                    Rotation = Finite(s["rotation"]) ? ((((Js.Round(JsonUtil.Number(s["rotation"])!.Value / 90) * 90) % 360) + 360) % 360) : 0,
                    Origin = OneOf(s["origin"], CamInfo.ORIGINS) ? ParseEnum<CamOrigin>(JsonUtil.Str(s["origin"])) : CamOrigin.topFrontLeft,
                    Stock = new CamStock
                    {
                        Mode = JsonUtil.Str(st["mode"]) == "fixed" ? CamStockMode.@fixed : CamStockMode.offset,
                        Side = Finite(st["side"], 0) ? JsonUtil.Number(st["side"])!.Value : 2,
                        Top = Finite(st["top"], 0) ? JsonUtil.Number(st["top"])!.Value : 1,
                        Bottom = Finite(st["bottom"], 0) ? JsonUtil.Number(st["bottom"])!.Value : 0,
                        Size = size,
                    },
                    Clearance = Finite(s["clearance"], 0) ? JsonUtil.Number(s["clearance"])!.Value : 10,
                    Retract = Finite(s["retract"], 0) ? JsonUtil.Number(s["retract"])!.Value : 3,
                    WorkOffset = Finite(s["workOffset"], 54, 59) ? Js.Round(JsonUtil.Number(s["workOffset"])!.Value) : 54,
                    Ops = ops,
                });
            }
        }
        var p = IsObj(r["post"]) ? r["post"]!.AsObject() : new JsonObject();
        var post = new CamPost
        {
            Controller = OneOf(p["controller"], CamInfo.CONTROLLERS) ? ParseEnum<CamController>(JsonUtil.Str(p["controller"])) : basePost.Controller,
            Program = Finite(p["program"], 1, 99999) ? Js.Round(JsonUtil.Number(p["program"])!.Value) : basePost.Program,
            Units = JsonUtil.Str(p["units"]) is "mm" or "in" ? JsonUtil.Str(p["units"]) : null,
            Arcs = JsonUtil.Bool(p["arcs"]) != false,
            LineNumbers = JsonUtil.Bool(p["lineNumbers"]) == true,
            CannedCycles = JsonUtil.Bool(p["cannedCycles"]) != false,
            RapidFeed = Finite(p["rapidFeed"], 1) ? JsonUtil.Number(p["rapidFeed"])!.Value : basePost.RapidFeed,
        };
        return new CamDoc { Tools = uniqueTools, Setups = setups, Post = post };
    }

    internal static T ParseEnum<T>(string? s) where T : struct, Enum
    {
        foreach (var name in Enum.GetNames<T>())
            if (JsonUtil.EnumName(Enum.Parse<T>(name)) == s) return Enum.Parse<T>(name);
        return default;
    }

    /// <summary>Defaults of an operation's values (by type), for a tool of this diameter.</summary>
    public static JsonObject OpDefaults(CamOpType type, double d)
    {
        var r = d / 2;
        var o = new JsonObject();
        switch (type)
        {
            case CamOpType.face:
                o["stepover"] = d * 0.7; o["stepdown"] = 1; o["leave"] = 0; o["angle"] = 0; break;
            case CamOpType.contour:
                o["stepdown"] = Math.Max(0.5, Math.Min(d, 3)); o["leave"] = 0; o["breakthrough"] = 0.5; o["direction"] = "climb";
                o["tabs"] = new JsonObject { ["count"] = 0, ["width"] = Math.Max(3, d), ["height"] = 1.5 };
                o["lead"] = Math.Max(0.5, r * 0.5); o["rampAngle"] = 3; break;
            case CamOpType.pocket:
                o["faces"] = new JsonArray(); o["stepover"] = d * 0.45; o["stepdown"] = Math.Max(0.5, Math.Min(d / 2, 3)); o["leave"] = 0; o["floorLeave"] = 0;
                o["pattern"] = "offset"; o["direction"] = "climb"; o["entry"] = "helix"; o["rampAngle"] = 3; break;
            case CamOpType.drill:
                o["holes"] = new JsonArray(); o["cycle"] = "peck"; o["peck"] = Math.Max(1, d); o["dwell"] = 0; o["breakthrough"] = 1; o["tipThrough"] = true; break;
            case CamOpType.bore:
                o["holes"] = new JsonArray(); o["pitch"] = Math.Max(0.3, d / 6); o["leave"] = 0; o["breakthrough"] = 0.5; o["direction"] = "climb"; break;
            case CamOpType.rough:
                o["stepover"] = d * 0.4; o["stepdown"] = Math.Max(0.5, Math.Min(d / 2, 3)); o["leave"] = 0.3; o["floorLeave"] = 0.2;
                o["pattern"] = "offset"; o["direction"] = "climb"; o["entry"] = "helix"; o["rampAngle"] = 3; break;
            case CamOpType.parallel:
                o["stepover"] = Math.Max(0.05, d * 0.1); o["angle"] = 45; o["leave"] = 0; o["tolerance"] = 0.01; o["boundary"] = "stock"; o["maxSlope"] = 90; break;
            case CamOpType.waterline:
                o["stepdown"] = Math.Max(0.05, d * 0.08); o["leave"] = 0; o["tolerance"] = 0.01; o["direction"] = "climb"; break;
        }
        return o;
    }

    /// <summary>The values an operation's text settings may take.</summary>
    internal static readonly IReadOnlyDictionary<string, string[]> OP_CHOICES = new Dictionary<string, string[]>
    {
        ["direction"] = new[] { "climb", "conventional" },
        ["pattern"] = new[] { "offset", "zigzag" },
        ["entry"] = new[] { "helix", "ramp", "plunge" },
        ["cycle"] = new[] { "drill", "peck", "chipBreak" },
        ["boundary"] = new[] { "stock", "silhouette" },
    };

    /// <summary>Settings that must be above zero (a zero step never finishes).</summary>
    internal static readonly HashSet<string> OP_POSITIVE = new() { "stepover", "stepdown", "pitch", "tolerance" };

    private static CamOperation WithOpDefaults(JsonObject o)
    {
        var typeName = JsonUtil.Str(o["type"])!;
        var type = ParseEnum<CamOpType>(typeName);
        var defs = OpDefaults(type, 6);
        var merged = (JsonObject)defs.DeepClone();
        foreach (var kv in o) merged[kv.Key] = kv.Value?.DeepClone();
        foreach (var kv in defs)
        {
            var k = kv.Key;
            var cur = merged[k];
            switch (kv.Value)
            {
                case JsonValue v when JsonUtil.Number(v) is { } dv:
                    if (!Finite(cur, OP_POSITIVE.Contains(k) ? 1e-3 : double.NegativeInfinity)) merged[k] = dv;
                    break;
                case JsonValue v when JsonUtil.Str(v) is { } sv:
                    var choices = OP_CHOICES.TryGetValue(k, out var cs) ? cs : new[] { sv };
                    if (JsonUtil.Str(cur) is not { } curS || !choices.Contains(curS)) merged[k] = sv;
                    break;
                case JsonValue v when JsonUtil.Bool(v) is { } bv:
                    if (JsonUtil.Bool(cur) is null || cur is not JsonValue) merged[k] = bv;
                    break;
                case JsonObject _ when k == "tabs":
                    var dt = kv.Value!.AsObject();
                    var t = IsObj(cur) ? cur!.AsObject() : new JsonObject();
                    merged["tabs"] = new JsonObject
                    {
                        ["count"] = Finite(t["count"], 0, 64) ? Js.Round(JsonUtil.Number(t["count"])!.Value) : 0,
                        ["width"] = Finite(t["width"], 0) ? JsonUtil.Number(t["width"])!.Value : JsonUtil.Number(dt["width"])!.Value,
                        ["height"] = Finite(t["height"], 0) ? JsonUtil.Number(t["height"])!.Value : JsonUtil.Number(dt["height"])!.Value,
                    };
                    break;
            }
        }
        foreach (var k in new[] { "rpm", "feed", "plunge" })
            if (merged.ContainsKey(k) && !Finite(merged[k], 1e-3)) merged.Remove(k);
        if (merged.ContainsKey("suppressed") && JsonUtil.Bool(merged["suppressed"]) is null)
            merged["suppressed"] = merged["suppressed"] is null ? false : JsonUtil.Truthy(merged["suppressed"]!);
        return ParseOp(merged);
    }

    internal static CamOperation ParseOp(JsonObject o)
    {
        var type = ParseEnum<CamOpType>(JsonUtil.Str(o["type"]));
        CamOperation op = type switch
        {
            CamOpType.face => new FaceOp(),
            CamOpType.contour => new ContourOp(),
            CamOpType.pocket => new PocketOp(),
            CamOpType.drill => new DrillOp(),
            CamOpType.bore => new BoreOp(),
            CamOpType.rough => new RoughOp(),
            CamOpType.parallel => new ParallelOp(),
            CamOpType.waterline => new WaterlineOp(),
            _ => throw new InvalidOperationException("bad op type"),
        };
        op.Id = JsonUtil.Str(o["id"]) ?? "";
        op.Name = JsonUtil.Str(o["name"]) ?? "";
        op.Tool = JsonUtil.Str(o["tool"]) ?? "";
        op.Suppressed = JsonUtil.Bool(o["suppressed"]);
        if (JsonUtil.Number(o["rpm"]) is { } rpm) op.Rpm = rpm;
        if (JsonUtil.Number(o["feed"]) is { } feed) op.Feed = feed;
        if (JsonUtil.Number(o["plunge"]) is { } plunge) op.Plunge = plunge;
        switch (op)
        {
            case FaceOp f:
                f.Stepover = JsonUtil.Number(o["stepover"]) ?? 0; f.Stepdown = JsonUtil.Number(o["stepdown"]) ?? 0; f.Leave = JsonUtil.Number(o["leave"]) ?? 0; f.Angle = JsonUtil.Number(o["angle"]) ?? 0; break;
            case ContourOp c:
                c.Stepdown = JsonUtil.Number(o["stepdown"]) ?? 0; c.Leave = JsonUtil.Number(o["leave"]) ?? 0; c.Breakthrough = JsonUtil.Number(o["breakthrough"]) ?? 0;
                c.Direction = ParseEnum<CamDirection>(JsonUtil.Str(o["direction"]));
                if (o["tabs"] is JsonObject tob) c.Tabs = new ContourTabs { Count = JsonUtil.Number(tob["count"]) ?? 0, Width = JsonUtil.Number(tob["width"]) ?? 0, Height = JsonUtil.Number(tob["height"]) ?? 0 };
                c.Lead = JsonUtil.Number(o["lead"]) ?? 0; c.RampAngle = JsonUtil.Number(o["rampAngle"]) ?? 0; break;
            case PocketOp p:
                p.Faces = ParseFaceRefs(o["faces"]); p.Stepover = JsonUtil.Number(o["stepover"]) ?? 0; p.Stepdown = JsonUtil.Number(o["stepdown"]) ?? 0; p.Leave = JsonUtil.Number(o["leave"]) ?? 0; p.FloorLeave = JsonUtil.Number(o["floorLeave"]) ?? 0;
                p.Pattern = ParseEnum<ClearingPattern>(JsonUtil.Str(o["pattern"])); p.Direction = ParseEnum<CamDirection>(JsonUtil.Str(o["direction"])); p.Entry = ParseEnum<EntryKind>(JsonUtil.Str(o["entry"])); p.RampAngle = JsonUtil.Number(o["rampAngle"]) ?? 0; break;
            case DrillOp d:
                d.Holes = ParseHoleRefs(o["holes"]); d.Cycle = ParseEnum<DrillCycle>(JsonUtil.Str(o["cycle"])); d.Peck = JsonUtil.Number(o["peck"]) ?? 0; d.Dwell = JsonUtil.Number(o["dwell"]) ?? 0; d.Breakthrough = JsonUtil.Number(o["breakthrough"]) ?? 0; d.TipThrough = JsonUtil.Bool(o["tipThrough"]) ?? false; break;
            case BoreOp b:
                b.Holes = ParseHoleRefs(o["holes"]); b.Pitch = JsonUtil.Number(o["pitch"]) ?? 0; b.Leave = JsonUtil.Number(o["leave"]) ?? 0; b.Breakthrough = JsonUtil.Number(o["breakthrough"]) ?? 0; b.Direction = ParseEnum<CamDirection>(JsonUtil.Str(o["direction"])); break;
            case RoughOp ro:
                ro.Stepover = JsonUtil.Number(o["stepover"]) ?? 0; ro.Stepdown = JsonUtil.Number(o["stepdown"]) ?? 0; ro.Leave = JsonUtil.Number(o["leave"]) ?? 0; ro.FloorLeave = JsonUtil.Number(o["floorLeave"]) ?? 0;
                ro.Pattern = ParseEnum<ClearingPattern>(JsonUtil.Str(o["pattern"])); ro.Direction = ParseEnum<CamDirection>(JsonUtil.Str(o["direction"])); ro.Entry = ParseEnum<EntryKind>(JsonUtil.Str(o["entry"])); ro.RampAngle = JsonUtil.Number(o["rampAngle"]) ?? 0; break;
            case ParallelOp pa:
                pa.Stepover = JsonUtil.Number(o["stepover"]) ?? 0; pa.Angle = JsonUtil.Number(o["angle"]) ?? 0; pa.Leave = JsonUtil.Number(o["leave"]) ?? 0; pa.Tolerance = JsonUtil.Number(o["tolerance"]) ?? 0;
                pa.Boundary = ParseEnum<ParallelBoundary>(JsonUtil.Str(o["boundary"])); pa.MaxSlope = JsonUtil.Number(o["maxSlope"]) ?? 0; break;
            case WaterlineOp w:
                w.Stepdown = JsonUtil.Number(o["stepdown"]) ?? 0; w.Leave = JsonUtil.Number(o["leave"]) ?? 0; w.Tolerance = JsonUtil.Number(o["tolerance"]) ?? 0; w.Direction = ParseEnum<CamDirection>(JsonUtil.Str(o["direction"])); break;
        }
        return op;
    }

    internal static List<FaceRef> ParseFaceRefs(JsonNode? node)
    {
        var list = new List<FaceRef>();
        if (node is not JsonArray arr) return list;
        foreach (var item in arr)
            if (item is JsonObject fo) list.Add(JsonUtil.ParseFaceRef(fo));
        return list;
    }

    internal static List<HoleRef> ParseHoleRefs(JsonNode? node)
    {
        var list = new List<HoleRef>();
        if (node is not JsonArray arr) return list;
        foreach (var item in arr)
            if (item is JsonObject ho && ho["face"] is JsonObject fo) list.Add(new HoleRef { Face = JsonUtil.ParseFaceRef(fo) });
        return list;
    }

    /// <summary>The ids CAM data uses (they share the part's id counter).</summary>
    public static List<string> CamIds(CamDoc? cam)
    {
        if (cam is null) return new List<string>();
        var ids = new List<string>();
        ids.AddRange(cam.Tools.Select(t => t.Id));
        foreach (var s in cam.Setups)
        {
            ids.Add(s.Id);
            ids.AddRange(s.Ops.Select(o => o.Id));
        }
        return ids;
    }

    public static CamDoc? CamOf(PartDocument doc) => doc.Cam;

    /// <summary>Name for a new item: the label followed by the first number not taken.</summary>
    public static string NextCamName(IEnumerable<string> taken, string label)
    {
        var used = new HashSet<string>(taken.Select(n => n.ToLowerInvariant()));
        for (var i = 1; ; i++)
            if (!used.Contains($"{label}{i}".ToLowerInvariant())) return $"{label}{i}";
    }

    public static (CamSetup Setup, CamOperation Op)? FindOp(CamDoc cam, string id)
    {
        foreach (var setup in cam.Setups)
        {
            var op = setup.Ops.FirstOrDefault(o => o.Id == id);
            if (op is not null) return (setup, op);
        }
        return null;
    }

    /// <summary>Feeds and speeds an operation runs at.</summary>
    public static (double Rpm, double Feed, double Plunge) OpFeeds(CamOperation op, CamTool tool)
        => (op.Rpm ?? tool.Rpm, op.Feed ?? tool.Feed, op.Plunge ?? tool.Plunge);
}
