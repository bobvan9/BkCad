// Ported from reference/everything/src/parametric/src/model/sheetmetal.ts (AGPL-3.0-only).
// Sheet metal features: types, factories, validation and the bend math the
// geometry kernel and the flat pattern share. Lengths are millimetres and
// angles degrees, as everywhere in the document.

using System.Text.Json.Nodes;
using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;

namespace BkCad.Parametric.Model;

public class BendParams
{
    public double Thickness { get; set; }
    public double Radius { get; set; }
    public string Allowance { get; set; } = "kFactor";
    public double KFactor { get; set; }
    public double AllowanceValue { get; set; }
}

public sealed class ChainSeg
{
    public string K = "line"; // "line" | "arc"
    public Vec2 A;
    public Vec2 B;
    public Vec2 C;
    public double R;
    /// <summary>sweep: signed angle in radians, positive turning left (counter-clockwise).</summary>
    public double Sweep;
    public string Src = "";
}

public sealed class OpenRun
{
    /// <summary>Flat x range of the straight part.</summary>
    public double X0;
    public double X1;
    /// <summary>Start of the straight part in the sketch, and its direction.</summary>
    public Vec2 A;
    public Vec2 D;
    public string Src = "";
}

public sealed class OpenBend
{
    /// <summary>Flat x where the bend starts, and its flat width (bend allowance).</summary>
    public double X;
    public double Width;
    public double Angle;
    public bool Up;
    public double Radius;
    public string Src = "";
    public double Setback;
}

public sealed class OpenChainResult
{
    public List<ChainSeg>? Segs;
    public string? Error;
}

public sealed class OpenProfileLayout
{
    public List<OpenRun>? Runs;
    public List<OpenBend>? Bends;
    public string? Error;
}

public static class SheetMetal
{
    public static readonly string[] SHEET_METAL_TYPES = { "baseFlange", "edgeFlange", "sketchedBend", "hem" };

    public static bool IsSheetMetalType(string t) => SHEET_METAL_TYPES.Contains(t);

    /// <summary>Gap a closed hem leaves between the layers, as a fraction of the thickness (a zero radius has no bend).</summary>
    public const double CLOSED_HEM_GAP = 0.02;

    public static SheetMetalParams DefaultSheetParams(double thickness) => new()
    {
        Thickness = thickness, Radius = thickness, Allowance = "kFactor", KFactor = 0.5, AllowanceValue = thickness * 1.5, Relief = "rectangular", ReliefRatio = 0.5,
    };

    public static BaseFlangeFeature NewBaseFlange(string id, string name, string sketch, double thickness, double depth) => new()
    {
        Id = id, Name = name, Sketch = sketch, Sm = DefaultSheetParams(thickness), Flip = false, Mid = false, Depth = depth, DepthEnd = "blind", DepthFlip = false,
    };

    public static EdgeFlangeFeature NewEdgeFlange(string id, string name, double length) => new()
    {
        Id = id, Name = name, Edges = new(), Length = length, Angle = 90, LengthRef = "outer", Position = "materialInside", Flip = false, Offset1 = 0, Offset2 = 0,
    };

    public static SketchedBendFeature NewSketchedBend(string id, string name, string sketch) => new()
    {
        Id = id, Name = name, Sketch = sketch, Angle = 90, Position = "centerline", Flip = false, FlipFixed = false,
    };

    public static HemFeature NewHem(string id, string name, double length, double gap) => new()
    {
        Id = id, Name = name, Edges = new(), Kind = "closed", Length = length, Gap = gap, Position = "materialInside", Flip = false,
    };

    // ---- bend math ----

    private static double Rad(double deg) => (deg * Math.PI) / 180;

    /// <summary>Outside setback: from the bend's tangent line to the virtual sharp of a surface of radius r.</summary>
    public static double Setback(double angleDeg, double r) => Math.Tan(Rad(angleDeg) / 2) * r;

    /// <summary>
    /// Flat length of a bend of the given angle and inner radius (the bend
    /// allowance). K-factor: BA = pi/180 * angle * (R + K*T). A bend allowance is
    /// used as given; a bend deduction BD gives BA = 2 * OSSB - BD, with the
    /// outside setback OSSB = tan(angle/2) * (R + T), up to 90 degrees. Past 90
    /// degrees the setback grows without bound (a 180 degree hem has no virtual
    /// sharp), so those bends use the K-factor the deduction gives a 90 degree
    /// bend of the sheet's radius and thickness.
    /// </summary>
    public static double BendAllowance(double angleDeg, double radius, BendParams p)
    {
        switch (p.Allowance)
        {
            case "bendAllowance": return p.AllowanceValue;
            case "bendDeduction":
            {
                if (angleDeg <= 90) return 2 * Setback(angleDeg, radius + p.Thickness) - p.AllowanceValue;
                var ba90 = 2 * (p.Radius + p.Thickness) - p.AllowanceValue;
                return Rad(angleDeg) * (radius - p.Radius) + (angleDeg / 90) * ba90;
            }
            default: return Rad(angleDeg) * (radius + p.KFactor * p.Thickness);
        }
    }

    /// <summary>Why sheet metal parameters cannot be used, or null.</summary>
    public static string? SheetParamsError(BendParams p)
    {
        if (!(p.Thickness > 0)) return "Thickness must be greater than zero";
        if (!(p.Radius >= 0)) return "The bend radius cannot be negative";
        if (p.Allowance == "kFactor" && !(p.KFactor >= 0 && p.KFactor <= 1)) return "The K-factor must be between 0 and 1";
        if (p.Allowance != "kFactor" && !double.IsFinite(p.AllowanceValue)) return "The bend allowance has an invalid value";
        return null;
    }

    // ---- validation of files ----

    private static bool Obj(JsonNode? v) => v is JsonObject;
    private static bool ParamOk(JsonNode? v) => (JsonUtil.Number(v) is { } n && double.IsFinite(n)) || JsonUtil.Str(v) is not null;
    private static bool Finite(JsonNode? v) => JsonUtil.Number(v) is { } n && double.IsFinite(n);
    private static bool OneOf(JsonNode? v, params string[] list) => JsonUtil.Str(v) is { } s && list.Contains(s);
    private static bool EdgeList(JsonNode? v) => v is JsonArray a && a.All(e => e is JsonObject o && JsonUtil.Str(o["name"]) is not null);

    private static bool ValidParams(JsonNode? v) =>
        v is JsonObject o && ParamOk(o["thickness"]) && ParamOk(o["radius"]) && OneOf(o["allowance"], "kFactor", "bendAllowance", "bendDeduction") && Finite(o["kFactor"])
        && ParamOk(o["allowanceValue"]) && OneOf(o["relief"], "rectangular", "obround", "none") && Finite(o["reliefRatio"]);

    /// <summary>Checks a sheet metal feature read from a file (its fields are walked by the tree and the rebuild).</summary>
    public static bool ValidSheetMetalFeature(JsonObject r)
    {
        switch (JsonUtil.Str(r["type"]))
        {
            case "baseFlange":
                return JsonUtil.Str(r["sketch"]) is not null && ValidParams(r["sm"]) && ParamOk(r["depth"]) && OneOf(r["depthEnd"], "blind", "midPlane");
            case "edgeFlange":
                return EdgeList(r["edges"]) && ParamOk(r["length"]) && ParamOk(r["angle"]) && ParamOk(r["offset1"]) && ParamOk(r["offset2"])
                    && OneOf(r["lengthRef"], "outer", "inner", "tangent") && OneOf(r["position"], "materialInside", "materialOutside", "bendOutside");
            case "sketchedBend":
                return JsonUtil.Str(r["sketch"]) is not null && ParamOk(r["angle"]) && OneOf(r["position"], "centerline", "materialInside", "materialOutside", "bendOutside");
            case "hem":
                return EdgeList(r["edges"]) && ParamOk(r["length"]) && ParamOk(r["gap"]) && OneOf(r["kind"], "closed", "open") && OneOf(r["position"], "materialInside", "bendOutside");
            default:
                return true;
        }
    }

    // ---- open profiles ----

    private static double D2(Vec2 a, Vec2 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>
    /// The lines and arcs of a sketch as one open chain, in order from the end
    /// whose curve comes first in the sketch (so the thickness side stays put when
    /// the sketch is edited). An error says why the sketch is not one.
    /// </summary>
    public static OpenChainResult OpenChain(List<SkEntity> entities)
    {
        var ix = new SketchIndex(entities);
        var curves = entities.Where(e => e.T != "point" && !(e.Construction ?? false)).ToList();
        if (curves.Count == 0) return new() { Error = "The sketch has no lines or arcs" };
        if (curves.Any(c => c.T != "line" && c.T != "arc")) return new() { Error = "An open profile can only have lines and arcs" };
        var ends = new List<(Vec2 A, Vec2 B)>();
        foreach (var c in curves)
            ends.Add(c is SkLine l ? (ix.Pt(l.A), ix.Pt(l.B)) : c is SkArc a ? (ix.Pt(a.A), ix.Pt(a.B)) : (Vec2.Zero, Vec2.Zero));
        double size = 0;
        foreach (var (a, b) in ends) size = Math.Max(size, Math.Max(Math.Max(Math.Abs(a.X), Math.Abs(a.Y)), Math.Max(Math.Max(Math.Abs(b.X), Math.Abs(b.Y)), D2(a, b))));
        var tol = Math.Max(1e-7, size * 1e-7);
        var verts = new List<Vec2>();
        int VertexOf(Vec2 p)
        {
            var i = verts.FindIndex(v => D2(v, p) <= tol);
            if (i >= 0) return i;
            verts.Add(p);
            return verts.Count - 1;
        }
        var cv = ends.Select(e => (A: VertexOf(e.A), B: VertexOf(e.B))).ToList();
        if (cv.Any(p => p.A == p.B)) return new() { Error = "A curve of the profile has no length" };
        var incident = new List<int>[verts.Count];
        for (var i = 0; i < verts.Count; i++) incident[i] = new List<int>();
        for (var i = 0; i < cv.Count; i++) { incident[cv[i].A].Add(i); incident[cv[i].B].Add(i); }
        if (incident.Any(l => l.Count > 2)) return new() { Error = "The open profile must be a single chain of lines and arcs without branches" };
        var tips = new List<int>();
        for (var v = 0; v < incident.Length; v++) if (incident[v].Count == 1) tips.Add(v);
        if (tips.Count != 2) return new() { Error = tips.Count > 0 ? "The open profile must be a single chain of lines and arcs" : "The profile is closed" };
        // Start at the end whose curve comes first in the sketch.
        var at = Math.Min(incident[tips[0]][0], incident[tips[1]][0]) == incident[tips[0]][0] ? tips[0] : tips[1];
        var used = new HashSet<int>();
        var segs = new List<ChainSeg>();
        for (;;)
        {
            var next = incident[at].FirstOrDefault(i => !used.Contains(i), -1);
            if (next < 0) break;
            used.Add(next);
            var c = curves[next];
            var forward = cv[next].A == at;
            var pa = forward ? ends[next].A : ends[next].B;
            var pb = forward ? ends[next].B : ends[next].A;
            if (c is SkLine)
            {
                segs.Add(new ChainSeg { K = "line", A = pa, B = pb, Src = c.Id });
            }
            else if (c is SkArc)
            {
                var ctr = ix.Pt(((SkArc)c).C);
                var sweep = Math.Atan2(ends[next].B.Y - ctr.Y, ends[next].B.X - ctr.X) - Math.Atan2(ends[next].A.Y - ctr.Y, ends[next].A.X - ctr.X);
                while (sweep <= 0) sweep += 2 * Math.PI;
                segs.Add(new ChainSeg { K = "arc", C = ctr, R = D2(ctr, ends[next].A), A = pa, B = pb, Sweep = forward ? sweep : -sweep, Src = c.Id });
            }
            at = forward ? cv[next].B : cv[next].A;
        }
        if (used.Count != curves.Count) return new() { Error = "The open profile must be a single chain of lines and arcs" };
        return new() { Segs = segs };
    }

    /// <summary>
    /// Unrolls an open profile: the straight parts and bends along the flat x
    /// axis. The sketch lies on the surface at height zl of the sheet (0 on the
    /// side the thickness grows from, T on the other, T/2 mid-plane); thickness
    /// grows to the left of the chain. Bends turning left go "up" (toward the
    /// material). A sharp corner gets the sheet's bend radius on its inside and
    /// is the virtual sharp of the sketched surface; an arc between two lines
    /// is a bend of its own radius.
    /// </summary>
    public static OpenProfileLayout LayoutOpenProfile(List<ChainSeg> segs, BendParams p, double zl)
    {
        var T = p.Thickness;
        Vec2 Dir(Vec2 a, Vec2 b) { var l = D2(a, b); return new Vec2((b.X - a.X) / l, (b.Y - a.Y) / l); }
        // Runs of collinear lines with what joins each to the next.
        var runs = new List<(Vec2 A, Vec2 B, string Src)>();
        var joints = new List<(string K, ChainSeg? Seg)>();
        for (var i = 0; i < segs.Count; i++)
        {
            var s = segs[i];
            if (s.K == "arc")
            {
                if (runs.Count == 0 || i == segs.Count - 1 || segs[i + 1].K != "line") return new() { Error = "Arcs in an open profile must lie between two lines" };
                var prev = runs[runs.Count - 1];
                var next = segs[i + 1];
                Vec2 Tangent(Vec2 pt) { var r = new Vec2((pt.X - s.C.X) / s.R, (pt.Y - s.C.Y) / s.R); return s.Sweep > 0 ? new Vec2(-r.Y, r.X) : new Vec2(r.Y, -r.X); }
                var t0 = Tangent(s.A); var t1 = Tangent(s.B); var d0 = Dir(prev.A, prev.B); var d1 = Dir(next.A, next.B);
                if (Math.Abs(t0.X * d0.Y - t0.Y * d0.X) > 1e-4 || t0.X * d0.X + t0.Y * d0.Y < 0 || Math.Abs(t1.X * d1.Y - t1.Y * d1.X) > 1e-4 || t1.X * d1.X + t1.Y * d1.Y < 0)
                {
                    return new() { Error = "Arcs in an open profile must be tangent to the lines they join" };
                }
                joints.Add(("arc", s));
                continue;
            }
            if (runs.Count > 0 && joints.Count < runs.Count)
            {
                // Two lines meeting: one line if they go on straight, else a sharp bend.
                var prev = runs[runs.Count - 1];
                var a = Dir(prev.A, prev.B); var b = Dir(s.A, s.B);
                if (Math.Abs(a.X * b.Y - a.Y * b.X) < 1e-9 && a.X * b.X + a.Y * b.Y > 0)
                {
                    runs[runs.Count - 1] = (prev.A, s.B, prev.Src);
                    continue;
                }
                joints.Add(("sharp", null));
            }
            runs.Add((s.A, s.B, s.Src));
        }
        double TanHalf(double deg) => Math.Tan((deg * Math.PI) / 360);
        var bends = new List<OpenBend>();
        for (var i = 0; i < joints.Count; i++)
        {
            var j = joints[i];
            if (j.K == "arc")
            {
                var sg = j.Seg!;
                var up = sg.Sweep > 0;
                bends.Add(new OpenBend { X = 0, Width = 0, Angle = (Math.Abs(sg.Sweep) * 180) / Math.PI, Up = up, Radius = up ? sg.R - (T - zl) : sg.R - zl, Src = sg.Src, Setback = 0 });
                continue;
            }
            var a = Dir(runs[i].A, runs[i].B); var b = Dir(runs[i + 1].A, runs[i + 1].B);
            var turn = Math.Atan2(a.X * b.Y - a.Y * b.X, a.X * b.X + a.Y * b.Y);
            var angle = (Math.Abs(turn) * 180) / Math.PI;
            var upSharp = turn > 0;
            var R = p.Radius;
            bends.Add(new OpenBend { X = 0, Width = 0, Angle = angle, Up = upSharp, Radius = R, Src = runs[i].Src, Setback = TanHalf(angle) * (upSharp ? R + T - zl : R + zl) });
        }
        foreach (var b in bends)
        {
            if (b.Angle > 179.5) return new() { Error = "The profile folds back on itself; the angle between lines must be less than 180 degrees" };
            if (b.Radius < -1e-9) return new() { Error = "An arc of the profile is too small for the thickness on its inside" };
            b.Radius = Math.Max(0, b.Radius);
            b.Width = BendAllowance(b.Angle, b.Radius, p);
            if (!(b.Width > 0)) return new() { Error = "The bend allowance must be greater than zero" };
        }
        var outRuns = new List<OpenRun>();
        double x = 0;
        for (var i = 0; i < runs.Count; i++)
        {
            var r = runs[i];
            var d = Dir(r.A, r.B);
            var sb0 = i > 0 ? bends[i - 1].Setback : 0; var sb1 = i < bends.Count ? bends[i].Setback : 0;
            var L = D2(r.A, r.B) - sb0 - sb1;
            if (L < 1e-6) return new() { Error = "A line of the profile is too short for the bend radius and thickness" };
            outRuns.Add(new OpenRun { X0 = x, X1 = x + L, A = new Vec2(r.A.X + d.X * sb0, r.A.Y + d.Y * sb0), D = d, Src = r.Src });
            x += L;
            if (i < bends.Count) { bends[i].X = x; x += bends[i].Width; }
        }
        return new() { Runs = outRuns, Bends = bends };
    }
}
