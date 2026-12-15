// Ported from reference/everything/src/parametric/src/model/fea.ts (AGPL-3.0-only).
// Static stress analysis study kept with the part: fixtures and loads on
// faces (by reference, so they follow the part through dimension changes)
// and the mesh setting. Values are stored in millimetres, newtons,
// megapascals (N/mm^2) and mm/s^2, whatever the display units. Results are
// not stored: they are computed again from the part and the study.

using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace BkCad.Parametric.Model;

public sealed class FeaFixture
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>fixed | roller | hinge</summary>
    public string Type { get; set; } = "fixed";
    public List<FaceRef> Faces { get; set; } = new();
    public bool? Suppressed { get; set; }
}

[JsonConverter(typeof(FeaLoadJsonConverter))]
public abstract class FeaLoad
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    [JsonIgnore] public abstract string LoadType { get; }
    public double Value { get; set; }
    public bool Flip { get; set; }
    public bool? Suppressed { get; set; }
}

/// <summary>A total force spread over the faces: normal to them (dir null, pressing on them) or along a direction.</summary>
public sealed class FeaForce : FeaLoad
{
    [JsonIgnore] public override string LoadType => "force";
    public List<FaceRef> Faces { get; set; } = new();
    /// <summary>A direction: a base axis, an edge, or a face.</summary>
    public AxisRef? Dir { get; set; }
}

/// <summary>A pressure on the faces, pushing into them (flip: pulling).</summary>
public sealed class FeaPressure : FeaLoad
{
    [JsonIgnore] public override string LoadType => "pressure";
    public List<FaceRef> Faces { get; set; } = new();
}

/// <summary>The part's own weight: the acceleration of gravity along a direction.</summary>
public sealed class FeaGravity : FeaLoad
{
    [JsonIgnore] public override string LoadType => "gravity";
    public AxisRef Dir { get; set; } = new();
}

public sealed class FeaMesh
{
    /// <summary>Mesh fineness from 0 (coarse: twice the automatic element size) to 1 (fine: half of it).</summary>
    public double Fineness { get; set; }
}

public sealed class StaticStudy
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<FeaFixture> Fixtures { get; set; } = new();
    public List<FeaLoad> Loads { get; set; } = new();
    public FeaMesh Mesh { get; set; } = new();
}

public sealed record FeaUnits(string Force, double ForceScale, string Stress, double StressScale, string Accel, double AccelScale, string Length, double LengthScale);

public static class FeaInfo
{
    public static readonly IReadOnlyDictionary<string, string> FIXTURE_LABELS = new Dictionary<string, string> { ["fixed"] = "Fixed", ["roller"] = "Roller/Slider", ["hinge"] = "Fixed Hinge" };
    public static readonly IReadOnlyDictionary<string, string> LOAD_LABELS = new Dictionary<string, string> { ["force"] = "Force", ["pressure"] = "Pressure", ["gravity"] = "Gravity" };
    public static readonly IReadOnlyDictionary<string, string> FIXTURE_ICONS = new Dictionary<string, string> { ["fixed"] = "feaFixed", ["roller"] = "feaRoller", ["hinge"] = "feaHinge" };
    public static readonly IReadOnlyDictionary<string, string> LOAD_ICONS = new Dictionary<string, string> { ["force"] = "feaForce", ["pressure"] = "feaPressure", ["gravity"] = "feaGravity" };
    /// <summary>Standard gravity, mm/s^2.</summary>
    public const double GRAVITY = 9806.65;
}

public static class Fea
{
    public static StaticStudy NewStudy(string id) => new() { Id = id, Name = "Static Study", Fixtures = new(), Loads = new(), Mesh = new FeaMesh { Fineness = 0.5 } };

    /// <summary>Element size for a fineness, from the automatic size (no larger than the part's walls allow, nor smaller than min).</summary>
    public static double ElementSizeFor(double auto, double max, double fineness, double min = 0)
        => Math.Max(min, Math.Min(max, auto * Math.Pow(2, 1 - 2 * Math.Max(0, Math.Min(1, fineness)))));

    public static FeaUnits GetFeaUnits(UnitSystem units)
    {
        var u = Units.UNIT_SYSTEMS[units];
        if (units == UnitSystem.IPS) return new FeaUnits("lbf", 4.4482216152605, "psi", 0.00689475729316836, "in/s²", 25.4, u.Length, u.Scale);
        return new FeaUnits("N", 1, "MPa", 1, "m/s²", 1000, u.Length, u.Scale);
    }

    private static bool finite(JsonNode? v) => JsonUtil.Number(v) is { } n && double.IsFinite(n);
    private static bool vec3(JsonNode? v) => v is JsonArray a && a.Count == 3 && a.All(finite);
    private static bool str(JsonNode? v) => JsonUtil.Str(v) is not null;

    private static FaceRef? faceRefOf(JsonNode? v)
    {
        if (!JsonUtil.IsObj(v) || !str(v!.AsObject()["name"]) || !JsonUtil.IsObj(v.AsObject()["sig"])) return null;
        var s = v.AsObject()["sig"]!.AsObject();
        if (!str(s["type"]) || !vec3(s["c"]) || !finite(s["area"]) || (s["n"] != null && !vec3(s["n"]))) return null;
        return new FaceRef
        {
            Name = JsonUtil.Str(v.AsObject()["name"])!,
            Sig = new FaceSig
            {
                Type = JsonUtil.Str(s["type"])!,
                C = JsonUtil.Vec3From(s["c"]),
                Area = JsonUtil.Number(s["area"])!.Value,
                N = s["n"] != null ? JsonUtil.Vec3From(s["n"]) : null,
            },
        };
    }

    private static AxisRef? dirOf(JsonNode? v)
    {
        if (!JsonUtil.IsObj(v)) return null;
        var o = v!.AsObject();
        var kind = JsonUtil.Str(o["kind"]);
        if (kind == "base")
        {
            var axis = JsonUtil.Str(o["axis"]);
            return axis is "x" or "y" or "z" ? new AxisRef { Kind = "base", Axis = axis } : null;
        }
        if (kind == "face")
        {
            var face = faceRefOf(o["face"]);
            return face is not null ? new AxisRef { Kind = "face", Face = face } : null;
        }
        if (kind == "edge" && JsonUtil.IsObj(o["edge"]) && str(o["edge"]!.AsObject()["name"]) && JsonUtil.IsObj(o["edge"]!.AsObject()["sig"]))
        {
            var s = o["edge"]!.AsObject()["sig"]!.AsObject();
            if (!str(s["type"]) || !vec3(s["m"]) || !finite(s["len"])) return null;
            return new AxisRef
            {
                Kind = "edge",
                Edge = new EdgeRef
                {
                    Name = JsonUtil.Str(o["edge"]!.AsObject()["name"])!,
                    Sig = new EdgeSig { Type = JsonUtil.Str(s["type"])!, M = JsonUtil.Vec3From(s["m"]), Len = JsonUtil.Number(s["len"])!.Value },
                },
            };
        }
        return null;
    }

    private static List<FaceRef>? facesOf(JsonNode? v)
    {
        if (v is not JsonArray arr) return null;
        var res = new List<FaceRef>();
        foreach (var item in arr)
        {
            var f = faceRefOf(item);
            if (f is null) return null;
            res.Add(f);
        }
        return res;
    }

    private static Exception bad(string what) => new($"The part file is damaged (invalid study: {what}).");

    /// <summary>
    /// Checks a study read from a file, strictly: anything that is not a study
    /// as this version writes it is refused with a message (a damaged study is
    /// not silently changed into another one).
    /// </summary>
    public static StaticStudy ParseStudy(JsonNode? raw)
    {
        if (!JsonUtil.IsObj(raw) || !str(raw!.AsObject()["id"]) || JsonUtil.Str(raw.AsObject()["id"])!.Length == 0 || !str(raw.AsObject()["name"])) throw bad("identity");
        var r = raw.AsObject();
        if (r["fixtures"] is not JsonArray rawFixtures || r["loads"] is not JsonArray rawLoads || !JsonUtil.IsObj(r["mesh"])) throw bad("lists");
        var ids = new HashSet<string> { JsonUtil.Str(r["id"])! };
        (string Id, string Name, bool? Suppressed) ident(JsonObject o, string what)
        {
            var id = JsonUtil.Str(o["id"]);
            var name = JsonUtil.Str(o["name"]);
            if (id is null || id.Length == 0 || ids.Contains(id) || name is null) throw bad($"{what} identity");
            ids.Add(id);
            if (o.ContainsKey("suppressed") && JsonUtil.Bool(o["suppressed"]) is null) throw bad($"{what} suppression");
            return (id, name, JsonUtil.Bool(o["suppressed"]) == true ? true : null);
        }
        var fixtures = new List<FeaFixture>();
        foreach (var fn in rawFixtures)
        {
            if (!JsonUtil.IsObj(fn)) throw bad("fixture");
            var f = fn!.AsObject();
            var b = ident(f, "fixture");
            var ftype = JsonUtil.Str(f["type"]);
            if (ftype != "fixed" && ftype != "roller" && ftype != "hinge") throw bad("fixture type");
            var faces = facesOf(f["faces"]) ?? throw bad("fixture faces");
            fixtures.Add(new FeaFixture { Id = b.Id, Name = b.Name, Suppressed = b.Suppressed, Type = ftype, Faces = faces });
        }
        var loads = new List<FeaLoad>();
        foreach (var ln in rawLoads)
        {
            if (!JsonUtil.IsObj(ln)) throw bad("load");
            var l = ln!.AsObject();
            var b = ident(l, "load");
            // Loads are positive amounts (their direction says which way): the panels never write others.
            if (!finite(l["value"]) || JsonUtil.Number(l["value"])!.Value <= 0) throw bad("load value");
            if (JsonUtil.Bool(l["flip"]) is null) throw bad("load direction");
            var value = JsonUtil.Number(l["value"])!.Value;
            var flip = JsonUtil.Bool(l["flip"])!.Value;
            var ltype = JsonUtil.Str(l["type"]);
            if (ltype == "force")
            {
                var faces = facesOf(l["faces"]) ?? throw bad("force faces");
                AxisRef? dir = null;
                if (l["dir"] is not null)
                {
                    dir = dirOf(l["dir"]);
                    if (dir is null) throw bad("force direction");
                }
                loads.Add(new FeaForce { Id = b.Id, Name = b.Name, Suppressed = b.Suppressed, Faces = faces, Value = value, Dir = dir, Flip = flip });
            }
            else if (ltype == "pressure")
            {
                loads.Add(new FeaPressure { Id = b.Id, Name = b.Name, Suppressed = b.Suppressed, Faces = facesOf(l["faces"]) ?? throw bad("pressure faces"), Value = value, Flip = flip });
            }
            else if (ltype == "gravity")
            {
                loads.Add(new FeaGravity { Id = b.Id, Name = b.Name, Suppressed = b.Suppressed, Value = value, Dir = dirOf(l["dir"]) ?? throw bad("gravity direction"), Flip = flip });
            }
            else throw bad("load type");
        }
        var m = r["mesh"]!.AsObject();
        if (!finite(m["fineness"]) || JsonUtil.Number(m["fineness"])!.Value < 0 || JsonUtil.Number(m["fineness"])!.Value > 1) throw bad("mesh");
        return new StaticStudy { Id = JsonUtil.Str(r["id"])!, Name = JsonUtil.Str(r["name"])!, Fixtures = fixtures, Loads = loads, Mesh = new FeaMesh { Fineness = JsonUtil.Number(m["fineness"])!.Value } };
    }

    /// <summary>Ids used by a study (so new ids never collide with them).</summary>
    public static List<string> StudyIds(StaticStudy? s)
    {
        if (s is null) return new List<string>();
        var ids = new List<string> { s.Id };
        ids.AddRange(s.Fixtures.Select(f => f.Id));
        ids.AddRange(s.Loads.Select(l => l.Id));
        return ids;
    }

    public static StaticStudy? StudyOf(PartDocument doc) => doc.Study;

    /// <summary>Name for a new fixture or load, as features and CAM operations are named: the label's words run together and the first number not taken ("FixedHinge1").</summary>
    public static string NextStudyName(StaticStudy s, string label)
    {
        var used = new HashSet<string>(s.Fixtures.Select(x => x.Name.ToLowerInvariant()).Concat(s.Loads.Select(x => x.Name.ToLowerInvariant())));
        var baseName = new string(label.Where(c => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')).ToArray());
        for (var i = 1; ; i++)
            if (!used.Contains($"{baseName}{i}".ToLowerInvariant())) return $"{baseName}{i}";
    }
}
