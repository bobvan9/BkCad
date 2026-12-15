// Ported from reference/everything/src/parametric/src/assistant/sketch.ts (AGPL-3.0-only).
// Sketch editing for the assistant: shapes at exact coordinates, relations,
// dimensions and sketch operations, applied to a copy of the sketch, solved,
// and described back (entities with coordinates, definition status, closed
// profiles). Coordinates in arguments are display units: [x, y] in the
// sketch plane, or [x, y, z] in world space projected onto the plane.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;

namespace BkCad.Parametric.Assistant;

/// <summary>Works on a copy of one sketch; nothing reaches the document until commit.</summary>
public sealed class SketchEdit
{
    private static readonly string[] RELATIONS = { "coincident", "horizontal", "vertical", "parallel", "perpendicular", "tangent", "equal", "concentric", "midpoint", "collinear", "fix", "symmetric" };
    public static readonly string[] DIMENSIONS = { "distance", "hdistance", "vdistance", "radius", "diameter", "angle" };
    private static readonly Regex ID_RE = new(@"^[A-Za-z][A-Za-z0-9_-]{0,39}\z");
    private static readonly Regex NAME_RE = new(@"^[A-Za-z][A-Za-z0-9_]{0,31}\z");

    public readonly SketchFeature Sk;
    public readonly Frame Frame;
    private readonly Units units;
    private readonly DocStore store;
    private SketchIndex? ix;
    private readonly HashSet<string> used;
    private readonly Func<string, string> gen;
    /// <summary>Messages for the model (projections, merged points, skipped items).</summary>
    public readonly List<string> Notes = new();
    /// <summary>Ids created by this edit, in order.</summary>
    public readonly List<string> Created = new();
    /// <summary>Points move_points moved, and where to.</summary>
    public readonly List<(string Id, Vec2 To)> Moved = new();
    public bool AutoRelations = true;

    public SketchEdit(SketchFeature sketch, Frame frame, Units units, DocStore store)
    {
        this.units = units;
        this.store = store;
        Frame = frame;
        units.onUnlinked = (what, expr, mm) => Notes.Add($"{what}: \"{expr}\" was used as its value now, {units.Len(mm, true)}; sketch coordinates and shape sizes do not follow variables. To keep it linked, add a dimension with value \"{expr}\".");
        var node = JsonSerializer.SerializeToNode(sketch, typeof(Feature), ParametricJson.Options)!;
        Sk = (SketchFeature)node.Deserialize<Feature>(ParametricJson.Options)!;
        used = new HashSet<string>(Sk.Entities.Select(e => e.Id).Concat(Sk.Constraints.Select(c => c.Id)).Append(SketchGeom.ORIGIN_ID));
        var raw = OpsIds.IdFactory(Sk);
        gen = p =>
        {
            string id;
            do id = raw(p); while (used.Contains(id));
            used.Add(id);
            return id;
        };
    }

    private SketchIndex Index()
    {
        ix = new SketchIndex(Sk.Entities);
        return ix;
    }

    /// <summary>A model-chosen id (checked) or a generated one.</summary>
    private string Claim(JsonNode? v, string prefix)
    {
        if (v == null || (JsonUtil.Str(v) is string s0 && s0.Length == 0)) return gen(prefix);
        var id = Args.Str(v);
        if (!ID_RE.IsMatch(id)) throw new ToolError($"id \"{id}\": use a letter followed by letters, digits, _ or - (at most 40 characters)");
        if (used.Contains(id)) throw new ToolError($"id \"{id}\" is already used in {Sk.Id}");
        used.Add(id);
        return id;
    }

    private string Sub(string b, string part)
    {
        var id = $"{b}_{part}";
        if (used.Contains(id)) return gen($"{b}_{part}_");
        used.Add(id);
        return id;
    }

    /// <summary>Sketch coordinates (mm) for a point argument.</summary>
    public Vec2 Pt(JsonNode? v, string what)
    {
        var p = units.Point(v, what);
        if (p.Count == 2) return new Vec2(p[0], p[1]);
        var w = new Vec3(p[0], p[1], p[2]);
        var off = Vec.Dot(Vec.Sub(w, Frame.O), Frame.N);
        var local = Vec.ToLocal(Frame, w);
        if (Math.Abs(off) > 1e-6) Notes.Add($"{what} {units.Pt(w)} is {units.Len(Math.Abs(off), true)} off the sketch plane; projected to sketch {units.Pt(local)}");
        return local;
    }

    private void Constraint(SkConstraint c)
    {
        Sk.Constraints.Add(c);
    }

    private void Relation(string type, List<string> refs)
    {
        Constraint(new SkConstraint { Id = gen("r"), Type = type, Refs = refs });
    }

    /// <summary>A point entity; reuses an existing curve end point at the same place.</summary>
    private string Point(Vec2 p, string id, bool merge = false, bool construction = false)
    {
        if (merge)
        {
            var ends = OpsIds.UsedPoints(Sk.Entities.Where(e => e.T == "line" || e.T == "arc" || e.T == "spline").ToList());
            var hit = Sk.Entities.OfType<SkPoint>().FirstOrDefault(e => ends.Contains(e.Id) && Math.Sqrt((e.X - p.X) * (e.X - p.X) + (e.Y - p.Y) * (e.Y - p.Y)) < 1e-6);
            if (hit != null) { used.Remove(id); return hit.Id; }
        }
        Sk.Entities.Add(new SkPoint { Id = id, X = p.X, Y = p.Y, Construction = construction ? true : null });
        if (AutoRelations && Math.Sqrt(p.X * p.X + p.Y * p.Y) < 1e-9) Relation("coincident", new List<string> { id, SketchGeom.ORIGIN_ID });
        return id;
    }

    private string Line(string id, string a, string b, bool construction = false)
    {
        Sk.Entities.Add(new SkLine { Id = id, A = a, B = b, Construction = construction ? true : null });
        Created.Add(id);
        if (AutoRelations)
        {
            var ix = Index();
            var pa = ix.Pt(a); var pb = ix.Pt(b);
            if (Math.Abs(pa.Y - pb.Y) < 1e-9) Relation("horizontal", new List<string> { id });
            else if (Math.Abs(pa.X - pb.X) < 1e-9) Relation("vertical", new List<string> { id });
        }
        return id;
    }

    // ---------- shapes ----------

    public void AddShape(JsonNode? s, int i)
    {
        if (s is not JsonObject so) throw new ToolError($"shapes[{i}]: expected an object with a \"type\"");
        var type = Args.Str(so["type"]).ToLowerInvariant();
        var w = $"shapes[{i}] ({(type.Length > 0 ? type : "?")})";
        var constr = JsonUtil.Bool(so["construction"]) == true;
        switch (type)
        {
            case "point":
            {
                var id = Claim(so["id"], "pt");
                Point(Pt(so["at"] ?? so["point"] ?? so["position"], $"{w}.at"), id, construction: constr);
                Created.Add(id);
                return;
            }
            case "line":
            case "centerline":
            {
                var id = Claim(so["id"], type == "line" ? "line" : "cl");
                var a = Point(Pt(so["from"] ?? so["start"], $"{w}.from"), Sub(id, "a"), merge: true);
                var b = Point(Pt(so["to"] ?? so["end"], $"{w}.to"), Sub(id, "b"), merge: true);
                if (Vec.Dist2(Index().Pt(a), ix!.Pt(b)) < 1e-9) throw new ToolError($"{w}: the line has zero length");
                Line(id, a, b, constr || type == "centerline");
                return;
            }
            case "polyline":
            case "polygon_points":
            {
                var id = Claim(so["id"], "poly");
                var pts = Args.List(so["points"]).Select((p, k) => Pt(p, $"{w}.points[{k}]")).ToList();
                var closed = JsonUtil.Bool(so["closed"]) == true;
                if (closed && pts.Count > 2 && Vec.Dist2(pts[0], pts[^1]) < 1e-9) pts.RemoveAt(pts.Count - 1);
                if (pts.Count < 2 || (closed && pts.Count < 3)) throw new ToolError($"{w}: needs at least {(closed ? 3 : 2)} distinct points");
                var ids = pts.Select((p, k) => Point(p, Sub(id, $"p{k}"), merge: true)).ToList();
                var n = closed ? ids.Count : ids.Count - 1;
                for (int k = 0; k < n; k++)
                {
                    if (Vec.Dist2(pts[k], pts[(k + 1) % pts.Count]) < 1e-9) throw new ToolError($"{w}: points {k} and {(k + 1) % pts.Count} are the same");
                    Line(Sub(id, $"l{k}"), ids[k], ids[(k + 1) % ids.Count], constr);
                }
                return;
            }
            case "rectangle":
            case "center_rectangle":
            {
                var id = Claim(so["id"], "rect");
                double x0, y0, x1, y1;
                Vec2? center = null;
                if (so["center"] != null)
                {
                    center = Pt(so["center"], $"{w}.center");
                    var wd = units.Size(so["width"], $"{w}.width"); var ht = units.Size(so["height"], $"{w}.height");
                    x0 = center.Value.X - wd / 2; y0 = center.Value.Y - ht / 2; x1 = center.Value.X + wd / 2; y1 = center.Value.Y + ht / 2;
                }
                else
                {
                    var a = Pt(so["corner1"] ?? so["from"], $"{w}.corner1"); var b = Pt(so["corner2"] ?? so["to"], $"{w}.corner2");
                    x0 = Math.Min(a.X, b.X); y0 = Math.Min(a.Y, b.Y); x1 = Math.Max(a.X, b.X); y1 = Math.Max(a.Y, b.Y);
                    if (x1 - x0 < 1e-9 || y1 - y0 < 1e-9) throw new ToolError($"{w}: the corners must differ in both x and y");
                }
                var corners = new List<Vec2> { new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1) };
                var ids = corners.Select((p, k) => Point(p, Sub(id, $"p{k}"), merge: true)).ToList();
                var auto = AutoRelations;
                AutoRelations = false;
                var lines = ids.Select((p, k) => Line(Sub(id, $"l{k}"), p, ids[(k + 1) % 4], constr)).ToList();
                AutoRelations = auto;
                Relation("horizontal", new List<string> { lines[0] });
                Relation("horizontal", new List<string> { lines[2] });
                Relation("vertical", new List<string> { lines[1] });
                Relation("vertical", new List<string> { lines[3] });
                if (center != null && (type == "center_rectangle" || JsonUtil.Bool(so["center_point"]) != false))
                {
                    var c = Point(center.Value, Sub(id, "c"), construction: true);
                    var d0 = Sub(id, "d0"); var d1 = Sub(id, "d1");
                    Sk.Entities.Add(new SkLine { Id = d0, A = ids[0], B = ids[2], Construction = true });
                    Sk.Entities.Add(new SkLine { Id = d1, A = ids[1], B = ids[3], Construction = true });
                    // One midpoint relation fixes the centre; the other diagonal passes through it anyway.
                    Relation("midpoint", new List<string> { c, d0 });
                }
                return;
            }
            case "circle":
            {
                var id = Claim(so["id"], "circle");
                var c = Pt(so["center"], $"{w}.center");
                var r = so["diameter"] != null ? units.Size(so["diameter"], $"{w}.diameter") / 2 : units.Size(so["radius"], $"{w}.radius");
                var cid = Point(c, Sub(id, "c"));
                Sk.Entities.Add(new SkCircle { Id = id, C = cid, R = r, Construction = constr ? true : null });
                Created.Add(id);
                return;
            }
            case "arc":
            {
                var id = Claim(so["id"], "arc");
                Vec2 c, a, b;
                if (so["through"] != null)
                {
                    a = Pt(so["start"] ?? so["from"], $"{w}.start");
                    b = Pt(so["end"] ?? so["to"], $"{w}.end");
                    var m = Pt(so["through"], $"{w}.through");
                    var cc = SketchGeom.Circumcenter(a, m, b);
                    if (cc is null) throw new ToolError($"{w}: the three points are on one line");
                    c = cc.Value;
                    // Counter-clockwise from a to b must pass through m; else swap.
                    if (!CcwContains(c, a, b, m)) (a, b) = (b, a);
                }
                else
                {
                    c = Pt(so["center"], $"{w}.center");
                    if (so["start_angle"] != null || so["end_angle"] != null)
                    {
                        var r = units.Size(so["radius"], $"{w}.radius");
                        var a0 = (Num_(so["start_angle"], $"{w}.start_angle") * Math.PI) / 180; var a1 = (Num_(so["end_angle"], $"{w}.end_angle") * Math.PI) / 180;
                        a = new Vec2(c.X + r * Math.Cos(a0), c.Y + r * Math.Sin(a0));
                        b = new Vec2(c.X + r * Math.Cos(a1), c.Y + r * Math.Sin(a1));
                    }
                    else
                    {
                        a = Pt(so["start"] ?? so["from"], $"{w}.start");
                        var e = Pt(so["end"] ?? so["to"], $"{w}.end");
                        var r = Vec.Dist2(a, c);
                        var d = Vec.Norm2(Vec.Sub2(e, c));
                        b = new Vec2(c.X + d.X * r, c.Y + d.Y * r);
                        if (Math.Abs(Vec.Dist2(e, c) - r) > 1e-6) Notes.Add($"{w}: end point moved onto the arc's radius {units.Len(r, true)}");
                    }
                }
                if (Vec.Dist2(a, b) < 1e-9) throw new ToolError($"{w}: start and end are the same point (use a circle for a full circle)");
                var cid = Point(c, Sub(id, "c"));
                var aid = Point(a, Sub(id, "a"), merge: true);
                var bid = Point(b, Sub(id, "b"), merge: true);
                Sk.Entities.Add(new SkArc { Id = id, C = cid, A = aid, B = bid, Construction = constr ? true : null });
                Created.Add(id);
                return;
            }
            case "polygon":
            {
                var id = Claim(so["id"], "polygon");
                var c = Pt(so["center"], $"{w}.center");
                var n = (int)Js.Round(Num_(so["sides"], $"{w}.sides"));
                if (n < 3 || n > 64) throw new ToolError($"{w}.sides: 3 to 64");
                var r = units.Size(so["radius"], $"{w}.radius");
                if (JsonUtil.Bool(so["inscribed"]) == false) r /= Math.Cos(Math.PI / n);
                var a0 = so["angle"] != null ? (Num_(so["angle"], $"{w}.angle") * Math.PI) / 180 : Math.PI / 2;
                var cid = Point(c, Sub(id, "c"));
                var circ = Sub(id, "circle");
                Sk.Entities.Add(new SkCircle { Id = circ, C = cid, R = r, Construction = true });
                var ids = Enumerable.Range(0, n).Select(k => Point(new Vec2(c.X + r * Math.Cos(a0 + (k * 2 * Math.PI) / n), c.Y + r * Math.Sin(a0 + (k * 2 * Math.PI) / n)), Sub(id, $"p{k}"))).ToList();
                var auto = AutoRelations;
                AutoRelations = false;
                var lines = ids.Select((p, k) => Line(Sub(id, $"l{k}"), p, ids[(k + 1) % n], constr)).ToList();
                AutoRelations = auto;
                foreach (var p in ids) Relation("coincident", new List<string> { p, circ });
                Relation("equal", lines);
                return;
            }
            case "slot":
            {
                var id = Claim(so["id"], "slot");
                Vec2 p, q;
                if (so["center1"] != null)
                {
                    p = Pt(so["center1"], $"{w}.center1");
                    q = Pt(so["center2"], $"{w}.center2");
                }
                else
                {
                    var c = Pt(so["center"], $"{w}.center");
                    var L = units.Size(so["length"], $"{w}.length");
                    var ang = so["angle"] != null ? (Num_(so["angle"], $"{w}.angle") * Math.PI) / 180 : 0;
                    p = new Vec2(c.X - (Math.Cos(ang) * L) / 2, c.Y - (Math.Sin(ang) * L) / 2);
                    q = new Vec2(c.X + (Math.Cos(ang) * L) / 2, c.Y + (Math.Sin(ang) * L) / 2);
                }
                if (Vec.Dist2(p, q) < 1e-9) throw new ToolError($"{w}: the two arc centres are the same");
                var r = units.Size(so["width"], $"{w}.width") / 2;
                var u = Vec.Norm2(Vec.Sub2(q, p));
                var nrm = new Vec2(-u.Y, u.X);
                Vec2 Off(Vec2 o, double k) => new(o.X + nrm.X * r * k, o.Y + nrm.Y * r * k);
                var ca = Point(p, Sub(id, "c0")); var cb = Point(q, Sub(id, "c1"));
                var p1 = Point(Off(p, 1), Sub(id, "p0")); var p2 = Point(Off(p, -1), Sub(id, "p1"));
                var q1 = Point(Off(q, 1), Sub(id, "p2")); var q2 = Point(Off(q, -1), Sub(id, "p3"));
                var l1 = Sub(id, "l0"); var l2 = Sub(id, "l1"); var arcA = Sub(id, "a0"); var arcB = Sub(id, "a1"); var axis = Sub(id, "axis");
                Sk.Entities.Add(new SkLine { Id = l1, A = p1, B = q1 });
                Sk.Entities.Add(new SkLine { Id = l2, A = q2, B = p2 });
                Sk.Entities.Add(new SkArc { Id = arcB, C = cb, A = q2, B = q1 });
                Sk.Entities.Add(new SkArc { Id = arcA, C = ca, A = p1, B = p2 });
                Sk.Entities.Add(new SkLine { Id = axis, A = ca, B = cb, Construction = true });
                Created.AddRange(new[] { l1, l2, arcA, arcB, axis });
                foreach (var (l, a) in new[] { (l1, arcA), (l1, arcB), (l2, arcA), (l2, arcB) }) Relation("tangent", new List<string> { l, a });
                Relation("equal", new List<string> { arcA, arcB });
                if (Math.Abs(u.Y) < 1e-9) Relation("horizontal", new List<string> { axis });
                else if (Math.Abs(u.X) < 1e-9) Relation("vertical", new List<string> { axis });
                return;
            }
            case "spline":
            {
                var id = Claim(so["id"], "spline");
                var pts = Args.List(so["points"]).Select((p, k) => Pt(p, $"{w}.points[{k}]")).ToList();
                if (pts.Count < 2) throw new ToolError($"{w}: needs at least 2 points");
                var ids = pts.Select((p, k) => Point(p, Sub(id, $"p{k}"), merge: k == 0 || k == pts.Count - 1)).ToList();
                Sk.Entities.Add(new SkSpline { Id = id, Pts = ids, Construction = constr ? true : null });
                Created.Add(id);
                return;
            }
            default:
                throw new ToolError($"{w}: unknown shape type. Use point, line, centerline, polyline, rectangle, center_rectangle, circle, arc, polygon, slot or spline");
        }
    }

    // ---------- relations and dimensions ----------

    private List<string> RefIds(JsonNode? v, string what)
    {
        var ids = Args.List(v).Select(Args.Str).ToList();
        foreach (var id in ids)
        {
            if (id != SketchGeom.ORIGIN_ID && !Sk.Entities.Any(e => e.Id == id)) throw new ToolError($"{what}: {Sk.Id} has no entity \"{id}\"");
        }
        return ids;
    }

    public void AddRelation(JsonNode? r, int i)
    {
        if (r is not JsonObject ro) throw new ToolError($"relations[{i}]: expected {{ type, refs }}");
        var type = Args.Str(ro["type"]).ToLowerInvariant();
        if (!RELATIONS.Contains(type)) throw new ToolError($"relations[{i}].type: one of {string.Join(", ", RELATIONS)}");
        var refs = RefIds(ro["refs"] ?? ro["entities"], $"relations[{i}].refs");
        if (refs.Count == 0) throw new ToolError($"relations[{i}].refs: give the entity ids it relates");
        var ok = RelationKinds.AvailableRelations(Sk, refs);
        if (!ok.Contains(type))
        {
            var kinds = string.Join(", ", refs.Select(id => $"{id} ({(id == SketchGeom.ORIGIN_ID ? "origin" : RelationKinds.KindOf(Sk, id))})"));
            throw new ToolError($"relations[{i}]: {type} cannot apply to {kinds}. Relations that can: {(ok.Count > 0 ? string.Join(", ", ok) : "none")}. Symmetric takes two points (or two lines, or two circles) then the symmetry line last.");
        }
        var res = SketchOps.AddRelations(Sk, RelationKinds.MakeRelations(Sk, type, refs, gen));
        foreach (var (c, by) in res.Skipped)
        {
            Notes.Add(by.Type == c.Type ? $"{type} on {string.Join(", ", c.Refs)} already exists" : $"{type} on {string.Join(", ", c.Refs)} is already included in the existing {by.Type} ({by.Id})");
        }
        foreach (var (c, by) in res.Replaced)
        {
            Notes.Add($"{by.Type} on {string.Join(", ", by.Refs)} includes the existing {c.Type} ({c.Id}), which was removed");
            var at = Created.IndexOf(c.Id);
            if (at >= 0) Created.RemoveAt(at);
        }
        foreach (var c in res.Added) Created.Add(c.Id);
    }

    private Param DimValue(JsonNode? v, string type, string what)
    {
        var p = units.ParseParam(v, type == "angle" ? ArgKind.Angle : ArgKind.Length, what);
        if (type == "angle") return p;
        // A zero size was solved, collapsing the profile, and reported done; a negative one read as conflicting constraints.
        var mm = double.NaN;
        try { mm = store.EvalParam(p, ArgKind.Length); } catch { /* reported by the rebuild */ }
        if (mm <= 0) throw new ToolError($"{what}: a {(type == "radius" || type == "diameter" ? type : "distance")} must be greater than zero{(p.IsExpr ? $" ({p.Text} is {units.Len(mm, true)})" : "")}. For no distance, use a relation (coincident, horizontal, vertical or collinear).");
        return p;
    }

    public void AddDimension(JsonNode? d, int i)
    {
        if (d is not JsonObject dob) throw new ToolError($"dimensions[{i}]: expected {{ refs, type?, value? }}");
        var w = $"dimensions[{i}]";
        var refs = RefIds(dob["refs"] ?? dob["entities"], $"{w}.refs");
        if (refs.Count == 0 || refs.Count > 2) throw new ToolError($"{w}.refs: one or two entity ids");
        var kinds = refs.Select(id => RelationKinds.KindOf(Sk, id)).ToList();
        var type = Args.Str(dob["type"]).ToLowerInvariant();
        Index();
        if (type.Length == 0)
        {
            if (refs.Count == 1) type = kinds[0] == "circle" ? "diameter" : kinds[0] == "arc" ? "radius" : "distance";
            else if (kinds[0] == "line" && kinds[1] == "line")
            {
                var l1 = (SkLine)ix!.Get(refs[0])!;
                var l2 = (SkLine)ix.Get(refs[1])!;
                var d1 = Vec.Norm2(Vec.Sub2(ix.Pt(l1.B), ix.Pt(l1.A))); var d2 = Vec.Norm2(Vec.Sub2(ix.Pt(l2.B), ix.Pt(l2.A)));
                type = Math.Abs(Vec.Cross2(d1, d2)) < 0.017 ? "distance" : "angle";
            }
            else type = "distance";
        }
        if (!DIMENSIONS.Contains(type)) throw new ToolError($"{w}.type: one of {string.Join(", ", DIMENSIONS)}");
        ToolError Bad(string msg) => new($"{w}: {type} {msg} (got {string.Join(", ", refs.Select((id, k) => $"{id} {(id == SketchGeom.ORIGIN_ID ? "origin" : kinds[k])}"))})");
        bool PtLike(int k) => kinds[k] == "point" || kinds[k] == "circle" || kinds[k] == "arc";
        if (type == "radius" || type == "diameter")
        {
            if (refs.Count != 1 || (kinds[0] != "circle" && kinds[0] != "arc")) throw Bad("takes one circle or arc");
        }
        else if (type == "angle")
        {
            if (kinds.Any(k => k != "line")) throw Bad("takes one line (angle from horizontal) or two lines");
        }
        else if (refs.Count == 1)
        {
            if (kinds[0] != "line") throw Bad("of one entity takes a line (its length)");
        }
        else if (type == "distance")
        {
            if (kinds.Contains("spline")) throw Bad("cannot measure a spline");
        }
        else if (!PtLike(0) || !PtLike(1)) throw Bad("takes a line or two points (circle and arc centres count as points)");
        var spec = new DimSpec { Type = type, Refs = refs };
        Param value;
        if (dob["value"] == null || (JsonUtil.Str(dob["value"]) is string sv && sv.Length == 0)) value = new Param(SketchOps.MeasureDimension(Sk, spec));
        else value = DimValue(dob["value"], type, $"{w}.value");
        if (type == "angle" && refs.Count == 2)
        {
            // The sector whose current angle is nearest the wanted one, so the solver does not flip lines.
            var want = value.IsNumber ? value.Number : store.EvalParam(value, ArgKind.Angle);
            int best = 0; double bd = double.PositiveInfinity;
            for (int s = 0; s < 4; s++)
            {
                var m = SketchOps.MeasureDimension(Sk, new DimSpec { Type = type, Refs = refs, Sector = s });
                if (Math.Abs(m - want) < bd) { bd = Math.Abs(m - want); best = s; }
            }
            spec.Sector = best;
        }
        var name = dob["name"] != null ? Args.Str(dob["name"]) : OpsIds.NextDimName(Sk);
        if (!NAME_RE.IsMatch(name)) throw new ToolError($"{w}.name: letters, digits and _ (start with a letter)");
        if (Sk.Constraints.Any(c => ConstraintUtil.IsDimension(c) && c.Name == name)) throw new ToolError($"{w}.name: {name} is already used in {Sk.Id}");
        var id = Claim(dob["id"], "d");
        var dim = new SkConstraint
        {
            Id = id, Type = type, Refs = refs, Value = value, At = LabelAt(spec), Name = name,
            Sector = spec.Sector, Driven = JsonUtil.Bool(dob["driven"]) == true ? true : null,
        };
        Constraint(dim);
        Created.Add(id);
    }

    /// <summary>A label position near what a dimension measures, outside the sketch's middle.</summary>
    private Vec2 LabelAt(DimSpec d)
    {
        var ix = Index();
        var all = Sk.Entities.OfType<SkPoint>().ToList();
        var cx = all.Count > 0 ? all.Sum(p => p.X) / all.Count : 0; var cy = all.Count > 0 ? all.Sum(p => p.Y) / all.Count : 0;
        var xs = all.Select(p => p.X).ToList(); var ys = all.Select(p => p.Y).ToList();
        var size = Math.Max(10, Math.Max(xs.Count > 0 ? xs.Max() - xs.Min() : 0, ys.Count > 0 ? ys.Max() - ys.Min() : 0));
        var gap = size * 0.12;
        Vec2 At(string id)
        {
            var e = id == SketchGeom.ORIGIN_ID ? null : ix.Get(id);
            if (e is SkLine line) { var a = ix.Pt(line.A); var b = ix.Pt(line.B); return new Vec2((a.X + b.X) / 2, (a.Y + b.Y) / 2); }
            if (e is SkCircle cir) return ix.Pt(cir.C);
            if (e is SkArc arc) return ix.Pt(arc.C);
            return ix.Pt(id);
        }
        if (d.Type == "radius" || d.Type == "diameter")
        {
            var e = ix.Get(d.Refs[0])!;
            var r = e is SkCircle sc ? sc.R : SketchGeom.ArcRadius(ix, (SkArc)e);
            var c = At(d.Refs[0]);
            return new Vec2(c.X + r * 0.9 + gap * 0.4, c.Y + r * 0.9 + gap * 0.4);
        }
        var pts = d.Refs.Select(At).ToList();
        var m = pts.Count == 1 ? pts[0] : new Vec2((pts[0].X + pts[1].X) / 2, (pts[0].Y + pts[1].Y) / 2);
        if (d.Type == "hdistance") return new Vec2(m.X, (pts.Count > 0 ? pts.Min(p => p.Y) : m.Y) - gap);
        if (d.Type == "vdistance") return new Vec2((pts.Count > 0 ? pts.Max(p => p.X) : m.X) + gap, m.Y);
        var away = Vec.Norm2(new Vec2(m.X - cx, m.Y - cy));
        var dir = Vec.Len2(away) > 0.5 ? away : new Vec2(0, -1);
        return new Vec2(m.X + dir.X * gap, m.Y + dir.Y * gap);
    }

    public void SetDimension(JsonNode? v, int i)
    {
        if (v is not JsonObject vo) throw new ToolError($"set_dimensions[{i}]: expected {{ dimension, value }}");
        var key = Args.Str(vo["dimension"] ?? vo["id"] ?? vo["name"]);
        var d = Sk.Constraints.FirstOrDefault(c => ConstraintUtil.IsDimension(c) && (c.Id == key || c.Name == key));
        if (d is null)
        {
            var list = string.Join(", ", Sk.Constraints.Where(ConstraintUtil.IsDimension).Select(c => $"{c.Id} ({c.Name})"));
            throw new ToolError($"set_dimensions[{i}]: {Sk.Id} has no dimension \"{key}\". Dimensions: {(list.Length > 0 ? list : "none")}");
        }
        if (vo["value"] != null) d.Value = DimValue(vo["value"], d.Type, $"set_dimensions[{i}].value");
        if (JsonUtil.Bool(vo["driven"]) is bool dr) d.Driven = dr ? true : null;
    }

    // ---------- other operations ----------

    public void Delete(JsonNode? v)
    {
        var ids = Args.List(v).Select(Args.Str).Where(s => s.Length > 0).ToList();
        var known = new HashSet<string>(Sk.Entities.Select(e => e.Id).Concat(Sk.Constraints.Select(c => c.Id)));
        var missing = ids.Where(id => !known.Contains(id)).ToList();
        if (missing.Count > 0) throw new ToolError($"delete: {Sk.Id} has no {string.Join(", ", missing)}");
        OpsIds.DeleteItems(Sk, ids);
    }

    public void MovePoint(JsonNode? v, int i)
    {
        if (v is not JsonObject vo) throw new ToolError($"move_points[{i}]: expected {{ point, to }}");
        var id = Args.Str(vo["point"] ?? vo["id"]);
        var p = Sk.Entities.FirstOrDefault(e => e.Id == id);
        if (p is not SkPoint sp) throw new ToolError($"move_points[{i}]: {Sk.Id} has no point \"{id}\"");
        var to = Pt(vo["to"] ?? vo["at"], $"move_points[{i}].to");
        sp.X = to.X;
        sp.Y = to.Y;
        Moved.Add((id, to));
    }

    public void SetRadius(JsonNode? v, int i)
    {
        if (v is not JsonObject vo) throw new ToolError($"set_radius[{i}]: expected {{ circle, radius }}");
        var id = Args.Str(vo["circle"] ?? vo["id"]);
        var c = Sk.Entities.FirstOrDefault(e => e.Id == id);
        if (c is not SkCircle sc) throw new ToolError($"set_radius[{i}]: {Sk.Id} has no circle \"{id}\"");
        sc.R = units.Size(vo["radius"], $"set_radius[{i}].radius");
    }

    public void SetConstruction(JsonNode? v, bool on)
    {
        foreach (var id in Args.List(v).Select(Args.Str))
        {
            var e = Sk.Entities.FirstOrDefault(x => x.Id == id);
            if (e is null) throw new ToolError($"construction: {Sk.Id} has no entity \"{id}\"");
            e.Construction = on ? true : null;
        }
    }

    public void Fillet(JsonNode? v, int i)
    {
        if (v is not JsonObject vo) throw new ToolError($"fillets[{i}]: expected {{ point, radius }}");
        var r = units.Size(vo["radius"], $"fillets[{i}].radius");
        var corners = Args.List(vo["point"] ?? vo["points"]).Select(Args.Str).ToList();
        if (corners.Count == 0) throw new ToolError($"fillets[{i}].point: give the corner point id");
        foreach (var id in corners)
        {
            var before = new HashSet<string>(Sk.Entities.Select(e => e.Id));
            var err = SketchOps.FilletCorner(Sk, id, r, gen);
            if (!string.IsNullOrEmpty(err)) throw new ToolError($"fillets[{i}] at {id}: {err}");
            foreach (var e in Sk.Entities) if (!before.Contains(e.Id) && e.T == "arc") Created.Add(e.Id);
        }
    }

    public void Offset(JsonNode? v, int i)
    {
        if (v is not JsonObject vo) throw new ToolError($"offsets[{i}]: expected {{ curves, distance }}");
        var ids = RefIds(vo["curves"] ?? vo["entities"], $"offsets[{i}].curves");
        var d = units.Coord(vo["distance"], $"offsets[{i}].distance");
        var made = SketchOps.OffsetCurves(Sk, ids, d, gen);
        if (made.Count == 0) throw new ToolError($"offsets[{i}]: nothing could be offset (lines, arcs and circles only)");
        Created.AddRange(made);
    }

    public void Mirror(JsonNode? v, int i)
    {
        if (v is not JsonObject vo) throw new ToolError($"mirrors[{i}]: expected {{ entities, axis }}");
        var ids = RefIds(vo["entities"], $"mirrors[{i}].entities");
        var axes = RefIds(vo["axis"], $"mirrors[{i}].axis");
        var axis = axes.FirstOrDefault();
        if (axis is null || RelationKinds.KindOf(Sk, axis) != "line") throw new ToolError($"mirrors[{i}].axis: must be a line");
        if (SketchOps.MirrorAxisDirection(Index(), axis) is null) throw new ToolError($"mirrors[{i}].axis: choose a line with distinct endpoints");
        var made = SketchOps.MirrorEntities(Sk, ids, axis, gen);
        if (made.Count == 0) throw new ToolError($"mirrors[{i}]: nothing was mirrored");
        Created.AddRange(made);
    }

    public void Project(List<EdgeInfo> edges)
    {
        var r = BkCad.Parametric.Sketch.Convert.ConvertEdges(Sk, Frame, edges, gen);
        Created.AddRange(r.Ids);
        if (r.Skipped > 0) Notes.Add($"{r.Skipped} edge(s) could not be projected (only lines, and circles or arcs parallel to the sketch plane)");
    }

    /// <summary>Cleans up and solves; returns the analysis.</summary>
    public SolveResult Solve()
    {
        OpsIds.CleanupConstraints(Sk);
        var vars = store.Resolve().Variables;
        return Solver.SolveSketch(Sk.Entities, Sk.Constraints, new SolveOptions { ValueOf = d => store.DimensionValue(d, vars) });
    }

    private static double Num_(JsonNode? v, string what)
    {
        double n;
        if (JsonUtil.Str(v) is string sv && sv.Trim().Length > 0)
        {
            n = double.TryParse(sv.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : double.NaN;
        }
        else if (JsonUtil.Number(v) is double d) n = d;
        else n = double.NaN;
        if (!double.IsFinite(n)) throw new ToolError($"{what}: expected a number");
        return n;
    }

    /// <summary>Whether m lies on the counter-clockwise arc around c from a to b.</summary>
    private static bool CcwContains(Vec2 c, Vec2 a, Vec2 b, Vec2 m)
    {
        double Ang(Vec2 p) => Math.Atan2(p.Y - c.Y, p.X - c.X);
        double Norm(double x) => ((x % (2 * Math.PI)) + 2 * Math.PI) % (2 * Math.PI);
        return Norm(Ang(m) - Ang(a)) < Norm(Ang(b) - Ang(a));
    }
}

// ---------- describing sketches ----------

public static class SketchText
{
    public static string EntityLine(SketchFeature sk, SkEntity e, Units u, SketchIndex? ix = null)
    {
        ix ??= new SketchIndex(sk.Entities);
        var cons = e.Construction == true ? " [construction]" : "";
        switch (e)
        {
            case SkPoint p: return $"{p.Id} point {u.Pt(new Vec2(p.X, p.Y))}{cons}";
            case SkLine l:
            {
                var a = ix.Pt(l.A); var b = ix.Pt(l.B);
                return $"{l.Id} line {l.A}{u.Pt(a)} → {l.B}{u.Pt(b)} length {u.Len(Vec.Dist2(a, b))}{cons}";
            }
            case SkCircle c: return $"{c.Id} circle centre {c.C}{u.Pt(ix.Pt(c.C))} radius {u.Len(c.R)}{cons}";
            case SkArc arc:
            {
                var g = SketchGeom.ArcAngles(ix, arc);
                var s = (g.Start * 180) / Math.PI; var sw = (g.Sweep * 180) / Math.PI;
                return $"{arc.Id} arc centre {arc.C}{u.Pt(ix.Pt(arc.C))} radius {u.Len(g.R)} from {arc.A}{u.Pt(ix.Pt(arc.A))} to {arc.B}{u.Pt(ix.Pt(arc.B))} counter-clockwise (start {Units.Num(s, 2)}°, sweep {Units.Num(sw, 2)}°){cons}";
            }
            case SkSpline sp: return $"{sp.Id} spline through {string.Join(" ", sp.Pts.Select(p => $"{p}{u.Pt(ix.Pt(p))}"))}{cons}";
            default: return "";
        }
    }

    public static string ConstraintLine(SketchFeature sk, SkConstraint c, Units u, DocStore store)
    {
        if (ConstraintUtil.IsDimension(c))
        {
            string now;
            try
            {
                var v = SketchOps.MeasureDimension(sk, c);
                now = c.Type == "angle" ? $"{Units.Num(v, 3)}°" : u.Len(v, true);
            }
            catch { now = "?"; }
            // Linked values are stored with their "=": " = " before it read "40 mm = =W*2".
            var set = c.Value is Param pv && pv.IsExpr ? $" ({pv.Text})" : "";
            return $"{c.Id} {c.Name} {c.Type} [{string.Join(", ", c.Refs)}] {now}{set}{(c.Driven == true ? " (driven, reference only)" : "")}";
        }
        return $"{c.Id} {RelationKinds.RELATION_LABELS[c.Type].ToLowerInvariant()} [{string.Join(", ", c.Refs)}]";
    }

    /// <summary>
    /// The area a loop encloses, from its lines, arcs and curves themselves (Green's theorem):
    /// the polygon drawn for it reads a circle of radius 10 as 313.935, not 314.159.
    /// </summary>
    public static double LoopArea(Loop l)
    {
        var twice = 0.0;
        foreach (var s in l.Segs)
        {
            if (s.K == "line") twice += s.A.X * s.B.Y - s.B.X * s.A.Y;
            else if (s.K == "circle") twice += (s.Ccw ? 2 : -2) * Math.PI * s.R * s.R;
            else if (s.K == "arc")
            {
                var t0 = Math.Atan2(s.A.Y - s.C.Y, s.A.X - s.C.X);
                var sweep = Math.Atan2(s.B.Y - s.C.Y, s.B.X - s.C.X) - t0;
                if (s.Ccw) { while (sweep <= 1e-12) sweep += 2 * Math.PI; } else { while (sweep >= -1e-12) sweep -= 2 * Math.PI; }
                var t1 = t0 + sweep;
                twice += s.R * s.C.X * (Math.Sin(t1) - Math.Sin(t0)) - s.R * s.C.Y * (Math.Cos(t1) - Math.Cos(t0)) + s.R * s.R * sweep;
            }
            else
            {
                // A cubic Bezier: x dy - y dx integrated exactly by Gauss-Legendre (the integrand is of degree 5).
                var p0 = s.P[0]; var p1 = s.P[1]; var p2 = s.P[2]; var p3 = s.P[3];
                double At(double t, int d) { var u = 1 - t; return u * u * u * p0[d] + 3 * u * u * t * p1[d] + 3 * u * t * t * p2[d] + t * t * t * p3[d]; }
                double Der(double t, int d) { var u = 1 - t; return 3 * (u * u * (p1[d] - p0[d]) + 2 * u * t * (p2[d] - p1[d]) + t * t * (p3[d] - p2[d])); }
                var g = Math.Sqrt(3.0 / 5);
                foreach (var (x, w) in new[] { (-g, 5.0 / 9), (0.0, 8.0 / 9), (g, 5.0 / 9) })
                {
                    var t = (x + 1) / 2;
                    twice += (w / 2) * (At(t, 0) * Der(t, 1) - At(t, 1) * Der(t, 0));
                }
            }
        }
        return Math.Abs(twice / 2);
    }

    /// <summary>Definition status, problems and closed profiles of a sketch.</summary>
    public static string SketchReport(SketchFeature sk, SolveResult? solve, Units u, DocStore store)
    {
        var lines = new List<string>();
        if (solve != null)
        {
            var st = solve.Status == SketchStatus.full ? "fully defined" : solve.Status == SketchStatus.over ? "OVER-DEFINED" : $"under-defined, {solve.Dof} degree(s) of freedom left";
            lines.Add($"Status: {st}{(solve.Converged ? "" : " (the solver did not converge)")}.");
            if (solve.BadConstraints.Count > 0)
            {
                var bad = sk.Constraints.Where(c => solve.BadConstraints.Contains(c.Id)).Select(c => $"{ConstraintLine(sk, c, u, store)}{(solve.Conflicting.Contains(c.Id) ? " (conflicting)" : " (redundant)")}").ToList();
                lines.Add($"Problem constraints:\n{string.Join("\n", bad.Select(b => $"- {b}"))}");
            }
            if (solve.Status == SketchStatus.under && solve.FreeEntities.Count > 0 && solve.FreeEntities.Count <= 30) lines.Add($"Entities that can still move: {string.Join(", ", solve.FreeEntities)}.");
        }
        var prof = Profiles.BuildProfiles(sk.Entities);
        if (prof.Regions.Count > 0)
        {
            lines.Add($"Closed profiles: {prof.Regions.Count} region(s) to extrude or revolve:");
            foreach (var r in prof.Regions.Take(12))
            {
                var area = LoopArea(r.Outer) - r.Holes.Sum(h => LoopArea(h));
                var xs = r.Outer.Poly.Select(p => p.X).ToList(); var ys = r.Outer.Poly.Select(p => p.Y).ToList();
                lines.Add($"- area {u.Area(area)}, x {u.Len(xs.Min())} to {u.Len(xs.Max())}, y {u.Len(ys.Min())} to {u.Len(ys.Max())}{(r.Holes.Count > 0 ? $", {r.Holes.Count} hole(s)" : "")}, inside point {u.Pt(r.Sample)}");
            }
            if (prof.Regions.Count > 12) lines.Add($"- … {prof.Regions.Count - 12} more");
        }
        else lines.Add("Closed profiles: none.");
        if (prof.OpenEnds.Count > 0) lines.Add($"Open contour ends at {string.Join(", ", prof.OpenEnds.Take(10).Select(p => u.Pt(p)))}{(prof.OpenEnds.Count > 10 ? " …" : "")} (fine for a sweep path; a profile must be closed).");
        var pts = Profiles.SketchPoints(sk.Entities);
        if (pts.Count > 0) lines.Add($"Stand-alone points (hole centres): {string.Join(", ", pts.Take(40).Select(p => $"{p.Id}{u.Pt(new Vec2(p.X, p.Y))}"))}{(pts.Count > 40 ? " …" : "")}.");
        return string.Join("\n", lines);
    }
}
