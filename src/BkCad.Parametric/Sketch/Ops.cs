// Ported from reference/everything/src/parametric/src/sketch/ops.ts (AGPL-3.0-only).
// Pure sketch editing operations (no DOM): id allocation, deletion with
// dependent cleanup, relation availability, trim, extend, sketch fillet,
// offset, mirror and measurement of dimensions.

using System.Globalization;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Sketch;

public sealed class IdGen
{
    private readonly SketchFeature sk;

    public IdGen(SketchFeature sk) => this.sk = sk;

    public string Next(string prefix)
    {
        var used = new HashSet<string>(sk.Entities.Select(e => e.Id).Concat(sk.Constraints.Select(c => c.Id)));
        var n = used.Count + 1;
        while (used.Contains($"{prefix}{n}")) n++;
        return $"{prefix}{n}";
    }
}

/// <summary>Unique id helper bound to a sketch that also tracks ids handed out in this batch.</summary>
public static class OpsIds
{
    public static Func<string, string> IdFactory(SketchFeature sk)
    {
        var used = new HashSet<string>(sk.Entities.Select(e => e.Id).Concat(sk.Constraints.Select(c => c.Id)));
        var n = 0;
        return prefix =>
        {
            string id;
            do id = $"{prefix}{++n}"; while (used.Contains(id));
            used.Add(id);
            return id;
        };
    }

    public static string NextDimName(SketchFeature sk)
    {
        var used = new HashSet<string>(sk.Constraints.Where(ConstraintUtil.IsDimension).Select(d => d.Name ?? ""));
        var n = 1;
        while (used.Contains($"D{n}")) n++;
        return $"D{n}";
    }

    /// <summary>Points referenced by any curve.</summary>
    public static HashSet<string> UsedPoints(List<SkEntity> entities)
    {
        var s = new HashSet<string>();
        foreach (var e in entities) if (e.T != "point") foreach (var p in SketchGeom.PointIdsOf(e)) s.Add(p);
        return s;
    }

    /// <summary>
    /// Deletes entities and constraints. Curves drop their now-unused end points;
    /// constraints that reference anything deleted are removed too.
    /// </summary>
    public static void DeleteItems(SketchFeature sk, IEnumerable<string> ids)
    {
        var del = new HashSet<string>(ids);
        // Deleting a point that a curve uses deletes the curve.
        foreach (var e in sk.Entities) if (e.T != "point" && SketchGeom.PointIdsOf(e).Any(p => del.Contains(p))) del.Add(e.Id);
        var before = UsedPoints(sk.Entities.Where(e => !del.Contains(e.Id)).ToList());
        var removedCurves = sk.Entities.Where(e => del.Contains(e.Id) && e.T != "point").ToList();
        foreach (var c in removedCurves) foreach (var p in SketchGeom.PointIdsOf(c)) if (!before.Contains(p)) del.Add(p);
        sk.Entities = sk.Entities.Where(e => !del.Contains(e.Id)).ToList();
        sk.Constraints = sk.Constraints.Where(c => !del.Contains(c.Id) && !c.Refs.Any(r => del.Contains(r))).ToList();
        CleanupConstraints(sk);
    }

    /// <summary>Removes constraints whose references no longer exist.</summary>
    public static void CleanupConstraints(SketchFeature sk)
    {
        var ids = new HashSet<string>(sk.Entities.Select(e => e.Id));
        ids.Add(SketchGeom.ORIGIN_ID);
        sk.Constraints = sk.Constraints.Where(c => c.Refs.All(r => ids.Contains(r))).ToList();
    }
}

public static class RelationKinds
{
    public const string PROJECTED_LOCKED = "Projected geometry follows its model edge, so it cannot be trimmed, extended or filleted. Unlink it in the PropertyManager first.";

    public static string? KindOf(SketchFeature sk, string id)
    {
        if (id == SketchGeom.ORIGIN_ID) return "point";
        return sk.Entities.FirstOrDefault(e => e.Id == id)?.T;
    }

    public static readonly IReadOnlyDictionary<string, string> RELATION_LABELS = new Dictionary<string, string>
    {
        ["coincident"] = "Coincident",
        ["horizontal"] = "Horizontal",
        ["vertical"] = "Vertical",
        ["parallel"] = "Parallel",
        ["perpendicular"] = "Perpendicular",
        ["tangent"] = "Tangent",
        ["equal"] = "Equal",
        ["concentric"] = "Concentric",
        ["midpoint"] = "Midpoint",
        ["collinear"] = "Collinear",
        ["fix"] = "Fix",
        ["symmetric"] = "Symmetric",
    };

    /// <summary>Relations that can be added to the current selection (in display order).</summary>
    public static List<string> AvailableRelations(SketchFeature sk, List<string> ids)
    {
        var kinds = ids.Select(id => KindOf(sk, id)).ToList();
        if (kinds.Any(k => k is null)) return new List<string>();
        int Count(string k) => kinds.Count(x => x == k);
        var n = ids.Count;
        var lines = Count("line");
        var pts = Count("point");
        var circs = Count("circle") + Count("arc");
        var outp = new List<string>();
        if (n == 1)
        {
            if (lines == 1) { outp.Add("horizontal"); outp.Add("vertical"); }
            if (ids[0] != SketchGeom.ORIGIN_ID) outp.Add("fix");
            return outp;
        }
        if (lines == n)
        {
            outp.Add("horizontal"); outp.Add("vertical"); outp.Add("parallel"); outp.Add("equal");
            if (n == 2) { outp.Add("perpendicular"); outp.Add("collinear"); }
            if (n == 3) outp.Add("symmetric");
        }
        else if (pts == n)
        {
            outp.Add("horizontal"); outp.Add("vertical");
            // Two points of one line or arc (its ends, or an arc's centre and an
            // end) made coincident collapse it.
            if (n == 2 && !sk.Entities.Any(e => (e is SkLine || e is SkArc) && ids.All(id => SketchGeom.PointIdsOf(e).Contains(id)))) outp.Add("coincident");
        }
        else if (circs == n)
        {
            outp.Add("equal");
            if (n == 2) { outp.Add("concentric"); outp.Add("tangent"); }
        }
        else if (n == 2 && lines == 1 && circs == 1) outp.Add("tangent");
        else if (n == 2 && pts == 1 && (lines == 1 || circs == 1 || Count("spline") == 1))
        {
            // A curve's own points already lie where these would put them, or
            // cannot: a line's end point at its midpoint, or a circle's centre on
            // it, collapses the curve to nothing.
            var curve = sk.Entities.FirstOrDefault(e => e.T != "point" && ids.Contains(e.Id));
            var own = curve is not null && SketchGeom.PointIdsOf(curve).Any(p => ids.Contains(p));
            if (!own)
            {
                if (lines > 0) { outp.Add("coincident"); outp.Add("midpoint"); }
                else if (circs > 0) { outp.Add("coincident"); outp.Add("concentric"); }
                else outp.Add("coincident");
            }
        }
        else if (n == 3 && pts == 2 && lines == 1)
        {
            // A line's own two ends mirrored about it would shrink it to nothing.
            var axis = (SkLine)sk.Entities.First(e => e is SkLine && ids.Contains(e.Id));
            if (!(ids.Contains(axis.A) && ids.Contains(axis.B))) outp.Add("symmetric");
        }
        else if (n == 3 && circs == 2 && lines == 1) outp.Add("symmetric");
        if (!ids.Contains(SketchGeom.ORIGIN_ID)) outp.Add("fix");
        return outp;
    }

    private static string CenterIdOf(SkEntity e) => e is SkCircle c ? c.C : ((SkArc)e).C;

    /// <summary>
    /// Builds the constraint records for a relation applied to a selection.
    /// Horizontal/vertical on several lines or point pairs become one relation
    /// each; fix applies to every entity.
    /// </summary>
    public static List<SkConstraint> MakeRelations(SketchFeature sk, string type, List<string> ids, Func<string, string> newId)
    {
        var ix = new SketchIndex(sk.Entities);
        var kinds = ids.Select(id => KindOf(sk, id)).ToList();
        if ((type == "horizontal" || type == "vertical") && kinds.All(k => k == "line"))
        {
            return ids.Select(id => new SkConstraint { Id = newId("r"), Type = type, Refs = new List<string> { id } }).ToList();
        }
        if ((type == "horizontal" || type == "vertical") && kinds.All(k => k == "point") && ids.Count > 2)
        {
            return ids.Skip(1).Select(id => new SkConstraint { Id = newId("r"), Type = type, Refs = new List<string> { ids[0], id } }).ToList();
        }
        if (type == "fix") return ids.Where(id => id != SketchGeom.ORIGIN_ID).Select(id => new SkConstraint { Id = newId("r"), Type = type, Refs = new List<string> { id } }).ToList();
        if (type == "symmetric" && ids.Count == 3)
        {
            // The symmetry line goes last, wherever it was picked: a centerline if
            // one was selected, else the only line, else the last line.
            var lines = ids.Where((_, i) => kinds[i] == "line").ToList();
            string? axis = null;
            for (var i = lines.Count - 1; i >= 0; i--)
            {
                if (ix.Get(lines[i]) is SkLine l && l.Construction == true) { axis = lines[i]; break; }
            }
            axis ??= lines.Count > 0 ? lines[^1] : null;
            if (axis is not null)
            {
                var refs = ids.Where(id => id != axis).ToList();
                refs.Add(axis);
                return new List<SkConstraint> { new() { Id = newId("r"), Type = type, Refs = refs } };
            }
        }
        if (type == "tangent")
        {
            var circs = ids.Where(id => KindOf(sk, id) is "circle" or "arc").ToList();
            var isInternal = false;
            if (circs.Count == 2)
            {
                var a = sk.Entities.First(e => e.Id == circs[0]);
                var b = sk.Entities.First(e => e.Id == circs[1]);
                var ra = a is SkCircle ca ? ca.R : SketchGeom.ArcRadius(ix, (SkArc)a);
                var rb = b is SkCircle cb ? cb.R : SketchGeom.ArcRadius(ix, (SkArc)b);
                var d = Vec.Dist2(ix.Pt(CenterIdOf(a)), ix.Pt(CenterIdOf(b)));
                isInternal = Math.Abs(d - Math.Abs(ra - rb)) < Math.Abs(d - (ra + rb));
            }
            return new List<SkConstraint> { new() { Id = newId("r"), Type = type, Refs = new List<string>(ids), Internal = isInternal } };
        }
        return new List<SkConstraint> { new() { Id = newId("r"), Type = type, Refs = new List<string>(ids) } };
    }

    /// <summary>
    /// Whether relation `a` already holds everything relation `b` asks for, so
    /// keeping both would count the same equation twice and over-define the
    /// sketch: an identical relation, a midpoint over the point lying on that
    /// line, collinear over parallel for the same lines, and coincident points
    /// over a horizontal or vertical between them.
    /// </summary>
    public static bool RelationIncludes(SketchFeature sk, SkConstraint a, SkConstraint b)
    {
        if (ConstraintUtil.IsDimension(a) || ConstraintUtil.IsDimension(b)) return false;
        static bool Same(List<string> x, List<string> y) => x.Count == y.Count && string.Join('\u0000', x.OrderBy(s => s, StringComparer.Ordinal)) == string.Join('\u0000', y.OrderBy(s => s, StringComparer.Ordinal));
        if (a.Type == b.Type)
        {
            if (a.Type == "symmetric") return string.Join('\u0000', a.Refs) == string.Join('\u0000', b.Refs);
            if (a.Type == "tangent" && (a.Internal ?? false) != (b.Internal ?? false)) return false;
            return Same(a.Refs, b.Refs);
        }
        if (!Same(a.Refs, b.Refs) || a.Refs.Count != 2) return false;
        var kinds = a.Refs.Select(id => KindOf(sk, id)).ToList();
        if (a.Type == "midpoint" && b.Type == "coincident") return kinds.Contains("point") && kinds.Contains("line");
        if (a.Type == "collinear" && b.Type == "parallel") return kinds.All(k => k == "line");
        if (a.Type == "coincident" && (b.Type == "horizontal" || b.Type == "vertical")) return kinds.All(k => k == "point");
        return false;
    }

    /// <summary>Relations on a sketch that involve any of the ids.</summary>
    public static List<SkConstraint> RelationsOf(SketchFeature sk, List<string> ids)
    {
        var set = new HashSet<string>(ids);
        // A curve's relations include those on its end points.
        foreach (var e in sk.Entities) if (set.Contains(e.Id) && e.T != "point") foreach (var p in SketchGeom.PointIdsOf(e)) set.Add(p);
        return sk.Constraints.Where(c => c.Refs.Any(r => set.Contains(r))).ToList();
    }
}

public sealed class AddedRelations
{
    /// <summary>The relations added.</summary>
    public List<SkConstraint> Added = new();
    /// <summary>New relations left out because an existing one already holds them.</summary>
    public List<(SkConstraint C, SkConstraint By)> Skipped = new();
    /// <summary>Existing relations removed because a new one includes them.</summary>
    public List<(SkConstraint C, SkConstraint By)> Replaced = new();
}

/// <summary>Current value of a dimension as the geometry stands (mm or degrees).</summary>
public sealed class DimSpec
{
    public string Type = "";
    public List<string> Refs = new();
    public double Value;
    public int? Sector;
}

public sealed class MirrorPick
{
    public string? Axis;
    public string? Error;
}

public static class SketchOps
{
    /// <summary>
    /// Adds relations to a sketch without doubling up on ones already there: a
    /// relation an existing one already holds is left out, and an existing one a
    /// new relation includes is replaced by it.
    /// </summary>
    public static AddedRelations AddRelations(SketchFeature sk, List<SkConstraint> list)
    {
        var outp = new AddedRelations();
        foreach (var c in list)
        {
            var by = sk.Constraints.FirstOrDefault(e => RelationKinds.RelationIncludes(sk, e, c));
            if (by is not null) { outp.Skipped.Add((c, by)); continue; }
            var kept = new List<SkConstraint>();
            foreach (var e in sk.Constraints)
            {
                if (RelationKinds.RelationIncludes(sk, c, e))
                {
                    outp.Replaced.Add((e, c));
                    continue;
                }
                kept.Add(e);
            }
            sk.Constraints = kept;
            sk.Constraints.Add(c);
            outp.Added.Add(c);
        }
        return outp;
    }

    /// <summary>Current value of a dimension as the geometry stands (mm or degrees).</summary>
    public static double MeasureDimension(SketchFeature sk, SkConstraint d, SketchIndex? ix = null)
        => MeasureDimension(sk, new DimSpec { Type = d.Type, Refs = d.Refs, Sector = d.Sector }, ix);

    public static double MeasureDimension(SketchFeature sk, DimSpec d, SketchIndex? ix = null)
    {
        ix ??= new SketchIndex(sk.Entities);
        SkEntity? Ent(string id) => id == SketchGeom.ORIGIN_ID ? null : ix.Get(id);
        Vec2 CenterOrPt(string id)
        {
            var e = Ent(id);
            if (e is SkCircle or SkArc) return ix.Pt(e is SkCircle cc ? cc.C : ((SkArc)e).C);
            return ix.Pt(id);
        }
        var a = d.Refs.Count > 0 ? d.Refs[0] : "";
        var b = d.Refs.Count > 1 ? d.Refs[1] : null;
        switch (d.Type)
        {
            case "radius":
            case "diameter":
            {
                var e = Ent(a)!;
                var r = e is SkCircle c ? c.R : SketchGeom.ArcRadius(ix, (SkArc)e);
                return d.Type == "diameter" ? 2 * r : r;
            }
            case "angle":
            {
                var l1 = (SkLine)Ent(a)!;
                var da = Vec.Sub2(ix.Pt(l1.B), ix.Pt(l1.A));
                Vec2 db = new(1, 0);
                if (!string.IsNullOrEmpty(b)) { var l2 = (SkLine)Ent(b)!; db = Vec.Sub2(ix.Pt(l2.B), ix.Pt(l2.A)); }
                var s = d.Sector ?? 0;
                var s1 = (s & 1) != 0 ? -1 : 1;
                var s2 = (s & 2) != 0 ? -1 : 1;
                Vec2 va = new(da.X * s1, da.Y * s1);
                Vec2 vb = new(db.X * s2, db.Y * s2);
                var ang = Math.Atan2(Vec.Cross2(va, vb), Vec.Dot2(va, vb));
                return (Math.Abs(ang) * 180) / Math.PI;
            }
            case "hdistance":
            case "vdistance":
            {
                var axis = d.Type == "hdistance" ? 0 : 1;
                Vec2 p, q;
                if (d.Refs.Count == 1) { var l = (SkLine)Ent(a)!; p = ix.Pt(l.A); q = ix.Pt(l.B); }
                else { p = CenterOrPt(a); q = CenterOrPt(b!); }
                return Math.Abs((axis == 0 ? q.X : q.Y) - (axis == 0 ? p.X : p.Y));
            }
            case "distance":
            {
                if (d.Refs.Count == 1)
                {
                    var l = (SkLine)Ent(a)!;
                    return Vec.Dist2(ix.Pt(l.A), ix.Pt(l.B));
                }
                var ea = Ent(a);
                var eb = Ent(b!);
                if (ea is SkLine || eb is SkLine)
                {
                    var line = (SkLine)(ea is SkLine ? ea : eb)!;
                    var other = ReferenceEquals(line, ea) ? b! : a;
                    var oe = Ent(other);
                    var la = ix.Pt(line.A);
                    var lb = ix.Pt(line.B);
                    Vec2 p;
                    if (oe is SkLine ol)
                    {
                        var q1 = ix.Pt(ol.A);
                        var q2 = ix.Pt(ol.B);
                        p = new Vec2((q1.X + q2.X) / 2, (q1.Y + q2.Y) / 2);
                    }
                    else p = CenterOrPt(other);
                    var dir = Vec.Norm2(Vec.Sub2(lb, la));
                    return Math.Abs(Vec.Cross2(dir, Vec.Sub2(p, la)));
                }
                return Vec.Dist2(CenterOrPt(a), CenterOrPt(b!));
            }
            default:
                throw new InvalidOperationException($"unknown dimension type: {d.Type}");
        }
    }

    /// <summary>
    /// Chooses the dimension type for a selection and label position, the way
    /// a "smart" dimension tool does.
    /// </summary>
    public static DimSpec? SmartDimension(SketchFeature sk, List<string> ids, Vec2 at)
    {
        var ix = new SketchIndex(sk.Entities);
        var k = ids.Select(id => RelationKinds.KindOf(sk, id)).ToList();
        // Spline points can be dimensioned, but the curve itself has no dimension reference.
        if (k.Contains("spline")) return null;
        Vec2 Center(string id)
        {
            var e = id == SketchGeom.ORIGIN_ID ? null : ix.Get(id);
            return e is SkCircle or SkArc ? ix.Pt(e is SkCircle c ? c.C : ((SkArc)e).C) : ix.Pt(id);
        }
        DimSpec ByPlacement(Vec2 p, Vec2 q, List<string> refs)
        {
            var minX = Math.Min(p.X, q.X);
            var maxX = Math.Max(p.X, q.X);
            var minY = Math.Min(p.Y, q.Y);
            var maxY = Math.Max(p.Y, q.Y);
            var inX = at.X >= minX && at.X <= maxX;
            var inY = at.Y >= minY && at.Y <= maxY;
            var type = "distance";
            if (inX && !inY && maxX - minX > 1e-9) type = "hdistance";
            else if (inY && !inX && maxY - minY > 1e-9) type = "vdistance";
            else if (Math.Abs(p.Y - q.Y) < 1e-9) type = "hdistance";
            else if (Math.Abs(p.X - q.X) < 1e-9) type = "vdistance";
            var spec = new DimSpec { Type = type, Refs = new List<string>(refs), Value = 0 };
            spec.Value = MeasureDimension(sk, spec);
            return spec;
        }
        if (ids.Count == 1)
        {
            if (k[0] == "line")
            {
                var l = (SkLine)ix.Get(ids[0])!;
                return ByPlacement(ix.Pt(l.A), ix.Pt(l.B), ids);
            }
            if (k[0] == "circle") return new DimSpec { Type = "diameter", Refs = new List<string>(ids), Value = MeasureDimension(sk, new DimSpec { Type = "diameter", Refs = ids }) };
            if (k[0] == "arc") return new DimSpec { Type = "radius", Refs = new List<string>(ids), Value = MeasureDimension(sk, new DimSpec { Type = "radius", Refs = ids }) };
            return null;
        }
        if (ids.Count != 2) return null;
        var a = ids[0];
        var b = ids[1];
        if (k[0] == "line" && k[1] == "line")
        {
            var l1 = (SkLine)ix.Get(a)!;
            var l2 = (SkLine)ix.Get(b)!;
            var d1 = Vec.Norm2(Vec.Sub2(ix.Pt(l1.B), ix.Pt(l1.A)));
            var d2 = Vec.Norm2(Vec.Sub2(ix.Pt(l2.B), ix.Pt(l2.A)));
            if (Math.Abs(Vec.Cross2(d1, d2)) < 0.017)
            {
                var spec = new DimSpec { Type = "distance", Refs = new List<string> { a, b }, Value = 0 };
                spec.Value = MeasureDimension(sk, spec);
                return spec;
            }
            // Angle: choose the sector containing the label position.
            var p = LineIntersection(ix.Pt(l1.A), ix.Pt(l1.B), ix.Pt(l2.A), ix.Pt(l2.B)) ?? ix.Pt(l1.A);
            var v = Vec.Norm2(Vec.Sub2(at, p));
            var best = 0;
            var bestScore = double.NegativeInfinity;
            for (var s = 0; s < 4; s++)
            {
                Vec2 u1 = (s & 1) != 0 ? new Vec2(-d1.X, -d1.Y) : d1;
                Vec2 u2 = (s & 2) != 0 ? new Vec2(-d2.X, -d2.Y) : d2;
                var bis = Vec.Norm2(new Vec2(u1.X + u2.X, u1.Y + u2.Y));
                var score = Vec.Dot2(bis, v);
                if (score > bestScore) { bestScore = score; best = s; }
            }
            var angleSpec = new DimSpec { Type = "angle", Refs = new List<string> { a, b }, Value = 0, Sector = best };
            angleSpec.Value = MeasureDimension(sk, angleSpec);
            return angleSpec;
        }
        if (k.Contains("line"))
        {
            var li = k.IndexOf("line");
            var other = ids[1 - li];
            var spec = new DimSpec { Type = "distance", Refs = new List<string> { ids[li], other }, Value = 0 };
            spec.Value = MeasureDimension(sk, spec);
            return spec;
        }
        return ByPlacement(Center(a), Center(b), new List<string> { a, b });
    }

    /// <summary>
    /// Why a dimension measuring zero cannot be added (dimensions must be greater
    /// than zero, and a zero distance is a relation, not a size), or null.
    /// </summary>
    public static string? ZeroDimensionReason(SketchFeature sk, DimSpec spec)
    {
        if (spec.Type == "angle" || spec.Value > 1e-9) return null;
        var k = spec.Refs.Select(id => RelationKinds.KindOf(sk, id)).ToList();
        var lines = k.Count(x => x == "line");
        if (lines == 2) return "These lines are in line with each other, so there is no distance to dimension. Use a Collinear constraint to keep them that way.";
        if (lines == 1)
        {
            var l = (SkLine)sk.Entities.First(e => e.Id == spec.Refs[k.IndexOf("line")]);
            if (spec.Refs.Count == 2 && (spec.Refs.Contains(l.A) || spec.Refs.Contains(l.B))) return "That point is an end of the line, so its distance to the line is always zero. Pick another point or line to dimension to.";
            return "That point lies on the line, so there is no distance to dimension. Use a Coincident constraint to keep it on the line.";
        }
        if (k.Any(x => x == "circle" || x == "arc")) return "These centres are at the same place, so there is no distance to dimension. Use a Concentric or Coincident constraint to keep them together.";
        return "These points are at the same place, so there is no distance to dimension. Use a Coincident constraint to keep them together.";
    }

    public static Vec2? LineIntersection(Vec2 a, Vec2 b, Vec2 c, Vec2 d)
    {
        var r = Vec.Sub2(b, a);
        var s = Vec.Sub2(d, c);
        var den = Vec.Cross2(r, s);
        if (Math.Abs(den) < 1e-14) return null;
        var t = Vec.Cross2(Vec.Sub2(c, a), s) / den;
        return new Vec2(a.X + r.X * t, a.Y + r.Y * t);
    }

    // ---------- trim / extend ----------

    private sealed class Cut
    {
        public Vec2 P;
        public string? By;
        public string? At;
        public double T;
    }

    /// <summary>All cut points on curve `e` from other curves.</summary>
    private static List<Cut> CutPoints(SketchFeature sk, SkEntity e)
    {
        var ix = new SketchIndex(sk.Entities);
        var mine = SketchGeom.PrimsOf(ix, e);
        var pts = new List<Cut>();
        foreach (var o in sk.Entities)
        {
            if (o.T == "point" || o.Id == e.Id) continue;
            // `by`: the cutting curve, which the new end point is kept on.
            var by = o.Id;
            foreach (var p in mine) foreach (var q in SketchGeom.PrimsOf(ix, o)) foreach (var x in SketchGeom.IntersectPrims(p, q)) pts.Add(new Cut { P = x, By = by });
        }
        // Points lying on the curve (e.g. end points of other curves) also cut.
        // Another circle's or arc's centre is not a boundary drawn on the curve (a
        // line through a hole's centre trims from one side of the hole to the
        // other), unless a curve also ends there.
        var ends = new HashSet<string>();
        foreach (var x in sk.Entities)
        {
            if (x is SkLine l) { ends.Add(l.A); ends.Add(l.B); }
            else if (x is SkArc a) { ends.Add(a.A); ends.Add(a.B); }
            else if (x is SkSpline s) foreach (var p in s.Pts) ends.Add(p);
        }
        var centers = new HashSet<string>();
        foreach (var x in sk.Entities)
        {
            if (x is SkCircle c && !ends.Contains(c.C)) centers.Add(c.C);
            else if (x is SkArc a && !ends.Contains(a.C)) centers.Add(a.C);
        }
        var ownPoints = SketchGeom.PointIdsOf(e);
        foreach (var o in sk.Entities)
        {
            if (o is not SkPoint op || centers.Contains(o.Id)) continue;
            if (ownPoints.Contains(o.Id)) continue;
            var p = new Vec2(op.X, op.Y);
            foreach (var prim in mine)
            {
                if (prim.Kind == "seg" && SketchGeom.ClosestOnSegment(p, prim.A, prim.B).D < 1e-7) pts.Add(new Cut { P = p, At = o.Id });
                // On a circle or arc too (within its sweep), as on a line.
                else if (prim.Kind == "circ" && Math.Abs(Vec.Dist2(p, prim.C) - prim.R) < 1e-7 + 1e-12 * prim.R
                    && (prim.Start is null || Vec.Wrap2Pi(Vec.Angle2(Vec.Sub2(p, prim.C)) - prim.Start.Value) <= prim.Sweep!.Value + 1e-9)) pts.Add(new Cut { P = p, At = o.Id });
            }
        }
        return pts;
    }

    /// <summary>
    /// New end point of `curve` at a cut, kept on the curve that made the cut, or
    /// on the sketch point it was made at (a hole's position stays a point of its own).
    /// </summary>
    private static string CutEnd(SketchFeature sk, Cut cut, Func<string, string> newId, string curve)
    {
        var id = newId("p");
        sk.Entities.Add(new SkPoint { Id = id, X = cut.P.X, Y = cut.P.Y });
        if (cut.By is not null) sk.Constraints.Add(new SkConstraint { Id = newId("r"), Type = "coincident", Refs = new List<string> { id, cut.By } });
        else if (cut.At is not null)
        {
            // That point now lies at the curve's end, so its own relation putting it
            // on the curve would count twice (over defined).
            var at = cut.At;
            sk.Constraints = sk.Constraints.Where(k => !(k.Type == "coincident" && k.Refs.Count == 2 && k.Refs.Contains(at) && k.Refs.Contains(curve))).ToList();
            sk.Constraints.Add(new SkConstraint { Id = newId("r"), Type = "coincident", Refs = new List<string> { id, at } });
        }
        return id;
    }

    /// <summary>
    /// Drops what measures a line's length or ends, which no longer applies once
    /// it is trimmed or extended: its own length dimensions, and its place in
    /// equal-length, midpoint and symmetric relations (an equal polygon side would
    /// otherwise pull every other side to its new length).
    /// </summary>
    private static void DropLengthDimensions(SketchFeature sk, string lineId)
    {
        var outp = new List<SkConstraint>();
        foreach (var k in sk.Constraints)
        {
            if (ConstraintUtil.IsDimension(k))
            {
                if (!(k.Refs.Count == 1 && k.Refs[0] == lineId && (k.Type == "distance" || k.Type == "hdistance" || k.Type == "vdistance"))) outp.Add(k);
                continue;
            }
            if (k.Type == "equal" && k.Refs.Contains(lineId))
            {
                var refs = k.Refs.Where(r => r != lineId).ToList();
                if (refs.Count >= 2)
                {
                    var copy = k.Clone();
                    copy.Refs = refs;
                    outp.Add(copy);
                }
                continue;
            }
            if (k.Type == "midpoint" && k.Refs.Contains(lineId)) continue;
            if (k.Type == "symmetric" && k.Refs.Take(Math.Max(0, k.Refs.Count - 1)).Contains(lineId)) continue;
            outp.Add(k);
        }
        sk.Constraints = outp;
    }

    private sealed class TrimPlan
    {
        public string Kind = "none"; // none | delete | open | circle
        public SkEntity? E;
        public Cut? Before;
        public Cut? After;
        public Cut? Lo;
        public Cut? Hi;
    }

    private static TrimPlan TrimPlanOf(SketchFeature sk, SketchIndex ix, string curveId, Vec2 at)
    {
        var found = ix.Get(curveId);
        // Projected geometry is where its model edge is: trimming it would not last.
        if (found is null || found.T == "point" || found.Ext is not null) return new TrimPlan { Kind = "none" };
        var e = found;
        var cuts = CutPoints(sk, e);
        foreach (var c in cuts) c.T = SketchGeom.CurveParam(ix, e, c.P);
        var tc = SketchGeom.CurveParam(ix, e, at);
        if (e is SkLine or SkArc or SkSpline)
        {
            var start = ix.Pt(e is SkSpline sp ? sp.Pts[0] : e is SkLine l ? l.A : ((SkArc)e).A);
            var end = ix.Pt(e is SkSpline sp2 ? sp2.Pts[^1] : e is SkLine l2 ? l2.B : ((SkArc)e).B);
            // An endpoint hit must be close in both parameter and physical distance.
            // Parameter alone discards real cuts on long curves; distance alone loses
            // valid cuts on tiny curves. Keep out-of-range intersections excluded.
            var inner = cuts.Where(c => c.T > 0 && c.T < 1
                && (c.T > 1e-6 || Vec.Dist2(c.P, start) > 1e-7)
                && (c.T < 1 - 1e-6 || Vec.Dist2(c.P, end) > 1e-7)).ToList();
            // A cut itself does not identify either adjacent portion. Ignoring it
            // would let one click remove both sides (or the entire curve).
            if (inner.Any(c => c.T == tc)) return new TrimPlan { Kind = "none" };
            var before = inner.Where(c => c.T < tc).OrderByDescending(c => c.T).FirstOrDefault();
            var after = inner.Where(c => c.T > tc).OrderBy(c => c.T).FirstOrDefault();
            if (before is null && after is null) return new TrimPlan { Kind = "delete" };
            if (e.T == "spline") return new TrimPlan { Kind = "none" };
            return new TrimPlan { Kind = "open", E = e, Before = before, After = after };
        }
        // Circle: needs two cuts and becomes an arc covering the rest.
        // Several cutting curves can report the same point. Count locations,
        // including across the angle seam, rather than producing a full-circle
        // arc from two coincident ends. Bound merging in both angle and length.
        var r = ((SkCircle)e).R;
        var tolerance = Math.Min(1e-9, 1e-7 / r);
        var sorted = new List<Cut>();
        foreach (var cut in cuts.OrderBy(c => c.T))
        {
            if (sorted.Count == 0 || cut.T - sorted[^1].T > tolerance) sorted.Add(cut);
        }
        if (sorted.Count > 1 && 2 * Math.PI - sorted[^1].T + sorted[0].T <= tolerance) sorted.RemoveAt(sorted.Count - 1);
        if (sorted.Count < 2) return new TrimPlan { Kind = "delete" };
        if (cuts.Any(c => c.T == tc)) return new TrimPlan { Kind = "none" };
        var lo = sorted[^1];
        var hi = sorted[0];
        for (var i = 0; i + 1 < sorted.Count; i++) if (tc >= sorted[i].T && tc <= sorted[i + 1].T) { lo = sorted[i]; hi = sorted[i + 1]; }
        return new TrimPlan { Kind = "circle", E = e, Lo = lo, Hi = hi };
    }

    /// <summary>
    /// The part of a curve that trimming at `at` would remove, as a polyline
    /// (`tol` is its chord error), or null when the click would trim nothing.
    /// </summary>
    public static Vec2[]? TrimPreview(SketchFeature sk, string curveId, Vec2 at, double tol = 0.01)
    {
        var ix = new SketchIndex(sk.Entities);
        var plan = TrimPlanOf(sk, ix, curveId, at);
        if (plan.Kind == "none") return null;
        if (plan.Kind == "delete") return SketchGeom.Tessellate(ix, ix.Get(curveId)!, tol);
        Vec2[] ArcPart(Vec2 c, double r, double a0, double sweep)
        {
            var n = SketchGeom.SegmentsFor(r, sweep, tol);
            var outp = new Vec2[n + 1];
            for (var i = 0; i <= n; i++)
            {
                var ang = a0 + (sweep * i) / n;
                outp[i] = new Vec2(c.X + r * Math.Cos(ang), c.Y + r * Math.Sin(ang));
            }
            return outp;
        }
        if (plan.Kind == "circle")
        {
            var e = (SkCircle)plan.E!;
            var c = ix.Pt(e.C);
            var w = Vec.Wrap2Pi(plan.Hi!.T - plan.Lo!.T);
            return ArcPart(c, e.R, plan.Lo.T, w != 0 ? w : 2 * Math.PI);
        }
        var ee = plan.E!;
        var t0 = plan.Before?.T ?? 0;
        var t1 = plan.After?.T ?? 1;
        if (ee is SkLine line)
        {
            var a = ix.Pt(line.A);
            var b = ix.Pt(line.B);
            Vec2 At2(double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
            return new[] { At2(t0), At2(t1) };
        }
        var aa = SketchGeom.ArcAngles(ix, (SkArc)ee);
        return ArcPart(aa.C, aa.R, aa.Start + t0 * aa.Sweep, (t1 - t0) * aa.Sweep);
    }

    /// <summary>
    /// Removes the portion of a curve around `at` bounded by its nearest
    /// intersections with other curves. Returns false if nothing changed.
    /// </summary>
    public static bool TrimAt(SketchFeature sk, string curveId, Vec2 at, Func<string, string> newId)
    {
        var ix = new SketchIndex(sk.Entities);
        var plan = TrimPlanOf(sk, ix, curveId, at);
        if (plan.Kind == "none") return false;
        if (plan.Kind == "delete") { OpsIds.DeleteItems(sk, new[] { curveId }); return true; }
        if (plan.Kind == "open")
        {
            var e = plan.E!;
            var before = plan.Before;
            var after = plan.After;
            var startId = e is SkLine l0 ? l0.A : ((SkArc)e).A;
            var endId = e is SkLine l1 ? l1.B : ((SkArc)e).B;
            if (e is SkLine) DropLengthDimensions(sk, e.Id);
            if (before is not null && after is not null)
            {
                // Split: keep [start, before] on this entity and add [after, end].
                var p1 = CutEnd(sk, before, newId, e.Id);
                var p2 = CutEnd(sk, after, newId, e.Id);
                SkEntity copy;
                if (e is SkLine el)
                {
                    copy = new SkLine { Id = newId("l"), A = p2, B = endId, Construction = el.Construction };
                    el.B = p1;
                }
                else
                {
                    var ea = (SkArc)e;
                    copy = new SkArc { Id = newId("a"), C = ea.C, A = p2, B = endId, Construction = ea.Construction };
                    ea.B = p1;
                }
                sk.Entities.Add(copy);
                // The two pieces stay one curve: the far piece would otherwise lose the
                // original's relations (horizontal, tangent...) and swing free. Arcs
                // already share their centre point, so equal radii keep them coradial.
                sk.Constraints.Add(new SkConstraint { Id = newId("r"), Type = e.T == "line" ? "collinear" : "equal", Refs = new List<string> { e.Id, copy.Id } });
                MoveConstraintsOnPoint(sk, endId, copy.Id, e.Id);
                return true;
            }
            if (before is not null)
            {
                if (e is SkLine el2) el2.B = CutEnd(sk, before, newId, e.Id);
                else ((SkArc)e).B = CutEnd(sk, before, newId, e.Id);
                DropOrphan(sk, endId);
            }
            else if (after is not null)
            {
                if (e is SkLine el3) el3.A = CutEnd(sk, after, newId, e.Id);
                else ((SkArc)e).A = CutEnd(sk, after, newId, e.Id);
                DropOrphan(sk, startId);
            }
            OpsIds.CleanupConstraints(sk);
            return true;
        }
        var ce = (SkCircle)plan.E!;
        var ctr = ix.Pt(ce.C);
        Cut On(Cut cut) => new()
        {
            P = new Vec2(ctr.X + ce.R * Math.Cos(cut.T), ctr.Y + ce.R * Math.Sin(cut.T)),
            By = cut.By, At = cut.At, T = cut.T,
        };
        var ia = CutEnd(sk, On(plan.Hi!), newId, ce.Id);
        var ib = CutEnd(sk, On(plan.Lo!), newId, ce.Id);
        var idx = sk.Entities.IndexOf(ce);
        var arc = new SkArc { Id = ce.Id, C = ce.C, A = ia, B = ib, Construction = ce.Construction };
        sk.Entities[idx] = arc;
        // Radius-based constraints still apply to the arc; nothing else to fix.
        return true;
    }

    private static void DropOrphan(SketchFeature sk, string pid)
    {
        if (!OpsIds.UsedPoints(sk.Entities).Contains(pid))
        {
            sk.Entities = sk.Entities.Where(x => x.Id != pid).ToList();
            OpsIds.CleanupConstraints(sk);
        }
    }

    /// <summary>After a split, relations on the far end point follow the new piece.</summary>
    private static void MoveConstraintsOnPoint(SketchFeature sk, string pointId, string newCurve, string oldCurve)
    {
        // End point ids are shared, so point relations need no change. Curve-level
        // relations (horizontal, parallel...) stay on the original piece, except a
        // tangency with a curve that meets the far end point: it belongs to the new
        // piece there. Left on the original piece, it made that piece's extension
        // tangent at a point the new piece also passes through, which pins the
        // same point twice (over defined) and lets the new piece leave tangency.
        var ix = new SketchIndex(sk.Entities);
        var old = ix.Get(oldCurve);
        if (old is not SkLine && old is not SkArc) return;
        var oldA = old is SkLine ol ? ol.A : ((SkArc)old).A;
        var oldB = old is SkLine ol2 ? ol2.B : ((SkArc)old).B;
        bool Meets(string id, string p)
        {
            var o = ix.Get(id);
            if (o is SkLine l) return l.A == p || l.B == p;
            if (o is SkArc a) return a.A == p || a.B == p;
            return false;
        }
        foreach (var k in sk.Constraints)
        {
            if (k.Type != "tangent" || !k.Refs.Contains(oldCurve)) continue;
            var others = k.Refs.Where(r => r != oldCurve).ToList();
            if (others.Any(r => Meets(r, pointId)) && !others.Any(r => Meets(r, oldA) || Meets(r, oldB)))
            {
                k.Refs = k.Refs.Select(r => r == oldCurve ? newCurve : r).ToList();
            }
        }
    }

    private sealed class ExtendPlan
    {
        public string Pid = "";
        public Vec2 From;
        public Vec2 To;
        public SkEntity By = null!;
    }

    /// <summary>Where extending the end of a line nearest `at` takes it, and the curve it reaches.</summary>
    private static ExtendPlan? ExtendPlanOf(SketchFeature sk, string lineId, Vec2 at)
    {
        var ix = new SketchIndex(sk.Entities);
        var l = ix.Get(lineId);
        if (l is not SkLine line || line.Ext is not null) return null;
        var a = ix.Pt(line.A);
        var b = ix.Pt(line.B);
        var fromB = Vec.Dist2(at, b) < Vec.Dist2(at, a);
        var start = fromB ? a : b;
        var end = fromB ? b : a;
        var dir = Vec.Norm2(Vec.Sub2(end, start));
        Vec2? best = null;
        var bestD = double.PositiveInfinity;
        SkEntity? by = null;
        var ray = new SketchGeom.Prim { Kind = "seg", A = start, B = end };
        foreach (var o in sk.Entities)
        {
            if (o.T == "point" || o.Id == lineId) continue;
            foreach (var q in SketchGeom.PrimsOf(ix, o))
            {
                // Extend the supporting line, then keep only forward intersections.
                // A finite proxy both limits reach and admits backward hits within its
                // segment tolerance, which could make Extend shorten the selected line.
                foreach (var p in SketchGeom.IntersectPrims(ray, q, true))
                {
                    var d = Vec.Dot2(Vec.Sub2(p, end), dir);
                    if (d > 1e-7 && d < bestD) { bestD = d; best = p; by = o; }
                }
            }
        }
        return best is { } bp && by is not null
            ? new ExtendPlan { Pid = fromB ? line.B : line.A, From = end, To = bp, By = by }
            : null;
    }

    /// <summary>The segment extending a line at `at` would add, or null when it reaches nothing.</summary>
    public static (Vec2 From, Vec2 To)? ExtendPreview(SketchFeature sk, string lineId, Vec2 at)
    {
        var plan = ExtendPlanOf(sk, lineId, at);
        return plan is null ? null : (plan.From, plan.To);
    }

    /// <summary>
    /// Extends the end of a line nearest `at` to the closest intersection. With
    /// `newId`, the new end is kept on the curve it reached (as trim does).
    /// </summary>
    public static bool ExtendAt(SketchFeature sk, string lineId, Vec2 at, Func<string, string>? newId = null)
    {
        var plan = ExtendPlanOf(sk, lineId, at);
        if (plan is null) return false;
        var line = (SkLine)sk.Entities.First(e => e.Id == lineId);
        var endIsA = line.A == plan.Pid;
        DropLengthDimensions(sk, lineId);
        // An end another curve also uses (a rectangle's corner) stays where it is
        // with that curve: moving it slanted the other side. The line leaves it on
        // a new end point, as an end coincident with another point leaves that one.
        var shared = sk.Entities.Any(e => e.T != "point" && e.Id != lineId && SketchGeom.PointIdsOf(e).Contains(plan.Pid));
        var pid = plan.Pid;
        if (shared)
        {
            pid = (newId ?? OpsIds.IdFactory(sk))("p");
            sk.Entities.Add(new SkPoint { Id = pid, X = plan.To.X, Y = plan.To.Y });
            if (endIsA) line.A = pid; else line.B = pid;
        }
        else
        {
            var pt = (SkPoint)sk.Entities.First(e => e.Id == plan.Pid);
            pt.X = plan.To.X;
            pt.Y = plan.To.Y;
            // The end leaves the curves and points it lay on (a line drawn up to a
            // circle, extended across it): relations holding it there would drag them
            // along to the new end.
            var ix = new SketchIndex(sk.Entities);
            var kept = new List<SkConstraint>();
            foreach (var k in sk.Constraints)
            {
                if ((k.Type != "coincident" && k.Type != "midpoint") || k.Refs.Count != 2 || !k.Refs.Contains(pid)) { kept.Add(k); continue; }
                var otherId = k.Refs[0] == pid ? k.Refs[1] : k.Refs[0];
                if (otherId == SketchGeom.ORIGIN_ID) { if (Vec.Dist2(plan.To, Vec2.Zero) < 1e-9) kept.Add(k); continue; }
                var other = ix.Get(otherId);
                if (other is null) { kept.Add(k); continue; }
                if (other is SkPoint op)
                {
                    if (k.Type != "coincident" || Vec.Dist2(plan.To, new Vec2(op.X, op.Y)) < 1e-9) kept.Add(k);
                    continue;
                }
                if (k.Type == "coincident" && SketchGeom.DistanceToCurve(ix, other, plan.To).D < 1e-7 * (1 + Vec.Dist2(plan.To, Vec2.Zero))) kept.Add(k);
            }
            sk.Constraints = kept;
        }
        if (newId is not null) sk.Constraints.Add(new SkConstraint { Id = newId("r"), Type = "coincident", Refs = new List<string> { pid, plan.By.Id } });
        return true;
    }

    // ---------- fillet ----------

    private sealed class FilletGeo
    {
        public List<SkEntity> Lines = new();
        public Vec2 T1;
        public Vec2 T2;
        public Vec2 C;
        public string? Error;
    }

    /// <summary>
    /// Where a fillet of `radius` goes at a corner where a line and an arc, or two
    /// arcs, meet: the centre where the curves' offsets by the radius cross, whose
    /// tangent points lie on both curves, nearest the corner.
    /// </summary>
    private static FilletGeo CurvedFilletGeometry(SketchIndex ix, string pointId, List<SkEntity> curves, double radius)
    {
        var corner = ix.Pt(pointId);
        List<SketchGeom.Prim> Offsets(SkEntity e)
        {
            if (e is SkLine line)
            {
                var a = ix.Pt(line.A);
                var b = ix.Pt(line.B);
                var u = Vec.Norm2(Vec.Sub2(b, a));
                Vec2 n = new(-u.Y, u.X);
                return new[] { radius, -radius }.Select(k => new SketchGeom.Prim
                {
                    Kind = "seg",
                    A = new Vec2(a.X + n.X * k, a.Y + n.Y * k),
                    B = new Vec2(b.X + n.X * k, b.Y + n.Y * k),
                }).ToList();
            }
            var arc = (SkArc)e;
            var c = ix.Pt(arc.C);
            var r = SketchGeom.ArcRadius(ix, arc);
            return new[] { r + radius, r - radius }.Where(x => x > 1e-9 * Math.Max(1, r))
                .Select(x => new SketchGeom.Prim { Kind = "circ", C = c, R = x }).ToList();
        }
        // Where a circle about `o` touches the curve, if on it and not at the corner itself.
        Vec2? Touch(SkEntity e, Vec2 o)
        {
            var tol = 1e-7 * Math.Max(1, radius);
            Vec2 t;
            if (e is SkLine line)
            {
                t = SketchGeom.ClosestOnSegment(o, ix.Pt(line.A), ix.Pt(line.B)).Q;
                if (Math.Abs(Vec.Dist2(o, t) - radius) > tol) return null;
            }
            else
            {
                var arc = (SkArc)e;
                var c = ix.Pt(arc.C);
                var r = SketchGeom.ArcRadius(ix, arc);
                var v = Vec.Norm2(Vec.Sub2(o, c));
                t = new Vec2(c.X + v.X * r, c.Y + v.Y * r);
                if (SketchGeom.DistanceToCurve(ix, e, t).D > tol) return null;
            }
            return Vec.Dist2(t, corner) > tol ? t : null;
        }
        // Direction along a curve at a point of it, heading for the corner.
        Vec2 Towards(SkEntity e, Vec2 t)
        {
            if (e is SkLine) return Vec.Norm2(Vec.Sub2(corner, t));
            var arc = (SkArc)e;
            var r = Vec.Sub2(t, ix.Pt(arc.C));
            // Arcs run counter-clockwise from a to b.
            return Vec.Norm2(arc.B == pointId ? new Vec2(-r.Y, r.X) : new Vec2(r.Y, -r.X));
        }
        // The round belongs to this corner: not past where the curves cross again.
        var reach = double.PositiveInfinity;
        foreach (var x in SketchGeom.IntersectPrims(SketchGeom.PrimsOf(ix, curves[0])[0], SketchGeom.PrimsOf(ix, curves[1])[0]))
        {
            var d = Vec.Dist2(x, corner);
            if (d > 1e-7 * Math.Max(1, radius)) reach = Math.Min(reach, d);
        }
        Vec2 bestT1 = default, bestT2 = default, bestC = default;
        var found = false;
        var bestD = double.PositiveInfinity;
        foreach (var p in Offsets(curves[0]))
        {
            foreach (var q in Offsets(curves[1]))
            {
                var centres = p.Kind == "seg" ? SketchGeom.IntersectPrims(p, q, true) : q.Kind == "seg" ? SketchGeom.IntersectPrims(q, p, true) : SketchGeom.IntersectPrims(p, q);
                foreach (var o in centres)
                {
                    var t1 = Touch(curves[0], o);
                    var t2 = Touch(curves[1], o);
                    if (t1 is null || t2 is null || Vec.Dist2(o, corner) >= bestD || Vec.Dist2(t1.Value, corner) >= reach || Vec.Dist2(t2.Value, corner) >= reach) continue;
                    // The round must carry on the way the first curve heads for the corner
                    // and leave along the second one: a circle touching both from outside
                    // the corner would reverse at both ends.
                    var ccw = Vec.Cross2(Vec.Sub2(t1.Value, o), Vec.Sub2(t2.Value, o)) > 0;
                    Vec2 Along(Vec2 t)
                    {
                        var r = Vec.Sub2(t, o);
                        return ccw ? new Vec2(-r.Y, r.X) : new Vec2(r.Y, -r.X);
                    }
                    if (Vec.Dot2(Along(t1.Value), Towards(curves[0], t1.Value)) <= 0 || Vec.Dot2(Along(t2.Value), Towards(curves[1], t2.Value)) >= 0) continue;
                    bestD = Vec.Dist2(o, corner);
                    bestT1 = t1.Value;
                    bestT2 = t2.Value;
                    bestC = o;
                    found = true;
                }
            }
        }
        return found
            ? new FilletGeo { T1 = bestT1, T2 = bestT2, C = bestC }
            : new FilletGeo { Error = "The fillet radius is too large for these curves, or they already meet smoothly" };
    }

    /// <summary>Where a fillet of `radius` at a corner shared by two lines, a line and an arc, or two arcs goes, or why it cannot.</summary>
    private static FilletGeo FilletGeometry(SketchFeature sk, SketchIndex ix, string pointId, double radius)
    {
        var lines = sk.Entities.Where(e => e is SkLine l && (l.A == pointId || l.B == pointId)).ToList();
        // Construction lines ending at the corner (a center rectangle's diagonals,
        // the full length an earlier fillet keeps) stay on the virtual sharp.
        if (lines.Count > 2 && lines.Count(l => l.Construction != true) == 2) lines = lines.Where(l => l.Construction != true).ToList();
        if (lines.Count != 2)
        {
            // A line and an arc, or two arcs, meeting at their ends.
            var curves = sk.Entities.Where(e => (e is SkLine or SkArc) && (e is SkLine sl ? sl.A == pointId || sl.B == pointId : ((SkArc)e).A == pointId || ((SkArc)e).B == pointId)).ToList();
            if (curves.Count > 2) curves = curves.Where(e => e.Construction != true).ToList();
            if (curves.Count != 2) return new FilletGeo { Error = "Select a corner where exactly two lines or arcs meet" };
            if (curves.Any(e => e.Ext is not null)) return new FilletGeo { Error = RelationKinds.PROJECTED_LOCKED };
            var g = CurvedFilletGeometry(ix, pointId, curves, radius);
            if (g.Error is not null) return g;
            g.Lines = curves;
            return g;
        }
        if (lines.Any(l => l.Ext is not null)) return new FilletGeo { Error = RelationKinds.PROJECTED_LOCKED };
        var corner = ix.Pt(pointId);
        var far = lines.Select(l => ix.Pt(((SkLine)l).A == pointId ? ((SkLine)l).B : ((SkLine)l).A)).ToList();
        var u1 = Vec.Norm2(Vec.Sub2(far[0], corner));
        var u2 = Vec.Norm2(Vec.Sub2(far[1], corner));
        var cos = Math.Max(-1, Math.Min(1, Vec.Dot2(u1, u2)));
        var theta = Math.Acos(cos);
        if (theta < 1e-3 || Math.PI - theta < 1e-3) return new FilletGeo { Error = "The lines are parallel" };
        var t = radius / Math.Tan(theta / 2);
        if (t >= Vec.Dist2(far[0], corner) - 1e-9 || t >= Vec.Dist2(far[1], corner) - 1e-9) return new FilletGeo { Error = "The fillet radius is too large for these lines" };
        var t1 = new Vec2(corner.X + u1.X * t, corner.Y + u1.Y * t);
        var t2 = new Vec2(corner.X + u2.X * t, corner.Y + u2.Y * t);
        var bis = Vec.Norm2(new Vec2(u1.X + u2.X, u1.Y + u2.Y));
        var cd = radius / Math.Sin(theta / 2);
        var c = new Vec2(corner.X + bis.X * cd, corner.Y + bis.Y * cd);
        return new FilletGeo { Lines = lines, T1 = t1, T2 = t2, C = c };
    }

    /// <summary>The arc a fillet at a corner would make, as a polyline, or null when it cannot be made.</summary>
    public static Vec2[]? FilletPreview(SketchFeature sk, string pointId, double radius, double tol = 0.01)
    {
        var g = FilletGeometry(sk, new SketchIndex(sk.Entities), pointId, radius);
        if (g.Error is not null) return null;
        var a0 = Vec.Angle2(Vec.Sub2(g.T1, g.C));
        var sweep = Vec.Wrap2Pi(Vec.Angle2(Vec.Sub2(g.T2, g.C)) - a0);
        if (sweep > Math.PI) sweep -= 2 * Math.PI;
        var n = SketchGeom.SegmentsFor(radius, Math.Abs(sweep), tol);
        var outp = new Vec2[n + 1];
        for (var i = 0; i <= n; i++)
        {
            var ang = a0 + (sweep * i) / n;
            outp[i] = new Vec2(g.C.X + radius * Math.Cos(ang), g.C.Y + radius * Math.Sin(ang));
        }
        return outp;
    }

    /// <summary>Rounds the corner at a point shared by two lines, a line and an arc, or two arcs.</summary>
    public static string? FilletCorner(SketchFeature sk, string pointId, double radius, Func<string, string> newId)
    {
        var ix = new SketchIndex(sk.Entities);
        var g = FilletGeometry(sk, ix, pointId, radius);
        if (g.Error is not null) return g.Error;
        var lines = g.Lines;
        var t1 = g.T1;
        var t2 = g.T2;
        var c = g.C;
        var p1 = newId("p");
        var p2 = newId("p");
        var pc = newId("p");
        sk.Entities.Add(new SkPoint { Id = p1, X = t1.X, Y = t1.Y });
        sk.Entities.Add(new SkPoint { Id = p2, X = t2.X, Y = t2.Y });
        sk.Entities.Add(new SkPoint { Id = pc, X = c.X, Y = c.Y });
        if (lines[0] is SkLine l0) { if (l0.A == pointId) l0.A = p1; else l0.B = p1; }
        else { var a0 = (SkArc)lines[0]; if (a0.A == pointId) a0.A = p1; else a0.B = p1; }
        if (lines[1] is SkLine l1) { if (l1.A == pointId) l1.A = p2; else l1.B = p2; }
        else { var a1 = (SkArc)lines[1]; if (a1.A == pointId) a1.A = p2; else a1.B = p2; }
        // The lines no longer reach the corner, so their length dimensions would
        // pull them back over the fillet. They measure to the virtual sharp instead.
        // Relations that use a line's ends (equal lengths, a midpoint, a symmetric
        // pair) would likewise shrink the rest of the sketch to match - one fillet
        // on a polygon distorted it - so they move to a construction line that
        // keeps the full length up to the virtual sharp.
        bool UsesEnds(SkConstraint k, string id) => !ConstraintUtil.IsDimension(k)
            && ((k.Type == "equal" || k.Type == "midpoint") ? k.Refs.Contains(id) : k.Type == "symmetric" && k.Refs.Take(Math.Max(0, k.Refs.Count - 1)).Contains(id));
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i] is not SkLine l) continue;
            var farId = l.A == (i == 0 ? p1 : p2) ? l.B : l.A;
            foreach (var k in sk.Constraints)
            {
                if (ConstraintUtil.IsDimension(k) && k.Refs.Count == 1 && k.Refs[0] == l.Id && (k.Type == "distance" || k.Type == "hdistance" || k.Type == "vdistance"))
                    k.Refs = new List<string> { farId, pointId };
            }
            if (!sk.Constraints.Any(k => UsesEnds(k, l.Id))) continue;
            var full = newId("l");
            var fromFar = l.A == farId;
            sk.Entities.Add(new SkLine { Id = full, A = fromFar ? farId : pointId, B = fromFar ? pointId : farId, Construction = true });
            foreach (var k in sk.Constraints)
            {
                if (!UsesEnds(k, l.Id)) continue;
                var refs = k.Refs;
                k.Refs = refs.Select((r, j) => r == l.Id && !(k.Type == "symmetric" && j == refs.Count - 1) ? full : r).ToList();
            }
        }
        // Counter-clockwise from the start tangent point to the end one.
        var ccw = Vec.Cross2(Vec.Sub2(t1, c), Vec.Sub2(t2, c)) > 0;
        var arcId = newId("a");
        sk.Entities.Add(new SkArc { Id = arcId, C = pc, A = ccw ? p1 : p2, B = ccw ? p2 : p1, Construction = lines.All(l => l.Construction == true) ? true : null });
        // The old corner point keeps its relations (e.g. dimensions) as a virtual sharp.
        var cornerUsed = OpsIds.UsedPoints(sk.Entities).Contains(pointId);
        var keepCorner = cornerUsed || sk.Constraints.Any(k => k.Refs.Contains(pointId));
        if (!keepCorner) sk.Entities = sk.Entities.Where(e => e.Id != pointId).ToList();
        else
        {
            if (!cornerUsed) sk.Entities.First(e => e.Id == pointId).Construction = true;
            // Keep the virtual sharp on both lines, including when another curve
            // still uses it as a center or endpoint instead of an explicit relation.
            sk.Constraints.Add(new SkConstraint { Id = newId("r"), Type = "coincident", Refs = new List<string> { pointId, lines[0].Id } });
            sk.Constraints.Add(new SkConstraint { Id = newId("r"), Type = "coincident", Refs = new List<string> { pointId, lines[1].Id } });
        }
        sk.Constraints.Add(new SkConstraint { Id = newId("r"), Type = "tangent", Refs = new List<string> { lines[0].Id, arcId } });
        sk.Constraints.Add(new SkConstraint { Id = newId("r"), Type = "tangent", Refs = new List<string> { lines[1].Id, arcId } });
        return null;
    }

    // ---------- offset ----------

    public sealed class ChainItem
    {
        public SkEntity C = null!;
        /// <summary>Traversed from a to b (true) or b to a.</summary>
        public bool Fwd;
    }

    public sealed class Chain
    {
        public List<ChainItem> Items = new();
        public bool Closed;
    }

    private static (string A, string B) EndIds(SkEntity c) => c is SkLine l ? (l.A, l.B) : (((SkArc)c).A, ((SkArc)c).B);

    /// <summary>Orders connected lines/arcs into chains (open or closed).</summary>
    public static List<Chain> OrderChains(SketchIndex ix, List<SkEntity> curves)
    {
        string Key(string id)
        {
            var p = ix.Pt(id);
            return $"{p.X.ToString("F7", CultureInfo.InvariantCulture)},{p.Y.ToString("F7", CultureInfo.InvariantCulture)}";
        }
        var byPoint = new Dictionary<string, List<SkEntity>>();
        foreach (var c in curves)
        {
            var (ea, eb) = EndIds(c);
            foreach (var p in new[] { ea, eb })
            {
                var k = Key(p);
                if (byPoint.TryGetValue(k, out var bucket)) bucket.Add(c);
                else byPoint[k] = new List<SkEntity> { c };
            }
        }
        int CountAt(string k) => byPoint.TryGetValue(k, out var bucket) ? bucket.Count : 0;
        var used = new HashSet<string>();
        var chains = new List<Chain>();
        // Start open chains at a dangling end so they are walked in one piece.
        var order = curves.OrderBy(c =>
        {
            var (a, b) = EndIds(c);
            return CountAt(Key(a)) < 2 || CountAt(Key(b)) < 2 ? 0 : 1;
        }).ToList();
        foreach (var start in order)
        {
            if (used.Contains(start.Id)) continue;
            used.Add(start.Id);
            // Walk forward from the free end if there is one.
            var startFree = CountAt(Key(EndIds(start).A)) < 2;
            var first = new ChainItem { C = start, Fwd = startFree || CountAt(Key(EndIds(start).B)) >= 2 };
            if (!startFree && CountAt(Key(EndIds(start).B)) < 2) first.Fwd = false;
            var items = new List<ChainItem> { first };
            var tail = first.Fwd ? EndIds(start).B : EndIds(start).A;
            for (;;)
            {
                var tailKey = Key(tail);
                var next = byPoint.TryGetValue(tailKey, out var bucket) ? bucket.FirstOrDefault(c => !used.Contains(c.Id)) : null;
                if (next is null) break;
                used.Add(next.Id);
                var (na, nb) = EndIds(next);
                var fwd = Key(na) == tailKey;
                items.Add(new ChainItem { C = next, Fwd = fwd });
                tail = fwd ? nb : na;
            }
            var head = items[0].Fwd ? EndIds(items[0].C).A : EndIds(items[0].C).B;
            chains.Add(new Chain { Items = items, Closed = items.Count > 1 && Key(head) == Key(tail) });
        }
        return chains;
    }

    private sealed class Off
    {
        public string Kind = "line"; // line | arc
        public Vec2 A;
        public Vec2 B;
        public Vec2 C;
        public double R;
        public SkEntity Src = null!;
        public bool Fwd;
    }

    /// <summary>
    /// Offsets curves by a distance. Connected lines and arcs are treated as
    /// chains: closed chains grow outward for positive distances (shrink for
    /// negative); open chains move to the left of their walking direction.
    /// Circles grow in radius. Corners are re-joined.
    /// </summary>
    public static List<string> OffsetCurves(SketchFeature sk, List<string> ids, double distance, Func<string, string> newId)
    {
        var ix = new SketchIndex(sk.Entities);
        var created = new List<string>();
        string Pt(Vec2 p)
        {
            var id = newId("p");
            sk.Entities.Add(new SkPoint { Id = id, X = p.X, Y = p.Y });
            return id;
        }
        var picked = ids.Select(id => ix.Get(id)).Where(e => e is not null && e.T != "point").Cast<SkEntity>().ToList();
        // A box around a shape also picks its construction lines (a center
        // rectangle's diagonals, a fillet's virtual sharp): offset the outline, not
        // those, which would join the chains and come out as solid lines.
        var solid = picked.Where(c => c.Construction != true).ToList();
        var curves = solid.Count > 0 ? solid : picked;
        foreach (var c in curves)
        {
            if (c is not SkCircle circle) continue;
            var r = circle.R + distance;
            if (r <= 0) continue;
            var id = newId("c");
            sk.Entities.Add(new SkCircle { Id = id, C = Pt(ix.Pt(circle.C)), R = r, Construction = circle.Construction == true ? true : null });
            sk.Constraints.Add(new SkConstraint { Id = newId("r"), Type = "concentric", Refs = new List<string> { circle.Id, id } });
            created.Add(id);
        }
        var chainable = curves.Where(c => c is SkLine or SkArc).ToList();
        foreach (var chain in OrderChains(ix, chainable))
        {
            // Offset to the left of travel by `s`.
            var s = distance;
            if (chain.Closed)
            {
                var area = 0.0;
                // Measure area near the profile, avoiding cancellation of large world-coordinate products.
                var origin = ix.Pt(EndIds(chain.Items[0].C).A);
                foreach (var it in chain.Items)
                {
                    var poly = SketchGeom.Tessellate(ix, it.C, 0.05);
                    if (!it.Fwd) Array.Reverse(poly);
                    for (var i = 0; i + 1 < poly.Length; i++)
                    {
                        var p = poly[i];
                        var q = poly[i + 1];
                        area += (p.X - origin.X) * (q.Y - origin.Y) - (q.X - origin.X) * (p.Y - origin.Y);
                    }
                }
                // Counter-clockwise loops have their inside on the left: outward is right.
                s = area > 0 ? -distance : distance;
            }
            var offs = new List<Off>();
            var failed = false;
            foreach (var it in chain.Items)
            {
                var (ea, eb) = EndIds(it.C);
                if (it.C is SkLine)
                {
                    var p = ix.Pt(it.Fwd ? ea : eb);
                    var q = ix.Pt(it.Fwd ? eb : ea);
                    var len = Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y));
                    Vec2 nrm = len > 0 ? new Vec2(-(q.Y - p.Y) / len, (q.X - p.X) / len) : new Vec2(double.NaN, double.NaN);
                    offs.Add(new Off
                    {
                        Kind = "line",
                        A = new Vec2(p.X + nrm.X * s, p.Y + nrm.Y * s),
                        B = new Vec2(q.X + nrm.X * s, q.Y + nrm.Y * s),
                        Src = it.C,
                    });
                }
                else
                {
                    var arc = (SkArc)it.C;
                    var aa = SketchGeom.ArcAngles(ix, arc);
                    // Travelling counter-clockwise (forward) keeps the centre on the left.
                    var nr = it.Fwd ? aa.R - s : aa.R + s;
                    if (nr <= 1e-9) { failed = true; break; }
                    var p = ix.Pt(it.Fwd ? ea : eb);
                    var q = ix.Pt(it.Fwd ? eb : ea);
                    Vec2 At(Vec2 v)
                    {
                        var u = Vec.Norm2(Vec.Sub2(v, aa.C));
                        return new Vec2(aa.C.X + u.X * nr, aa.C.Y + u.Y * nr);
                    }
                    offs.Add(new Off { Kind = "arc", C = aa.C, R = nr, A = At(p), B = At(q), Src = it.C, Fwd = it.Fwd });
                }
            }
            if (failed || offs.Count == 0) continue;
            // Join neighbours: coincident ends stay, lines meet at their intersection,
            // otherwise the nearer intersection with the arc's circle is used.
            SketchGeom.Prim PrimOf(Off o) => o.Kind == "line"
                ? new SketchGeom.Prim { Kind = "seg", A = o.A, B = o.B }
                : new SketchGeom.Prim { Kind = "circ", C = o.C, R = o.R };
            bool Join(Off x, Off y)
            {
                if (Vec.Dist2(x.B, y.A) < 1e-9) { y.A = x.B; return true; }
                Vec2? p = null;
                if (x.Kind == "line" && y.Kind == "line") p = LineIntersection(x.A, x.B, y.A, y.B);
                else
                {
                    // Joins use supporting lines, with no arbitrary extension-distance cap.
                    var px = PrimOf(x);
                    var py = PrimOf(y);
                    var pts = x.Kind == "line" ? SketchGeom.IntersectPrims(px, py, true)
                        : y.Kind == "line" ? SketchGeom.IntersectPrims(py, px, true) : SketchGeom.IntersectPrims(px, py);
                    var mid = new Vec2((x.B.X + y.A.X) / 2, (x.B.Y + y.A.Y) / 2);
                    if (pts.Count > 0) p = pts.OrderBy(u => Vec.Dist2(u, mid)).First();
                }
                if (p is null) return false;
                x.B = p.Value;
                y.A = p.Value;
                return true;
            }
            for (var i = 0; i + 1 < offs.Count; i++)
            {
                if (!Join(offs[i], offs[i + 1])) { failed = true; break; }
            }
            // Reject the whole chain before writing any geometry if a corner cannot join.
            if (failed || (chain.Closed && !Join(offs[^1], offs[0]))) continue;
            // An offset past the far side of the shape turns pieces around (a line
            // runs backwards, an arc wraps the other way): that is no offset at all.
            var turned = false;
            for (var i = 0; i < offs.Count && !turned; i++)
            {
                var o = offs[i];
                var it = chain.Items[i];
                var (ea, eb) = EndIds(it.C);
                var p = ix.Pt(it.Fwd ? ea : eb);
                var q = ix.Pt(it.Fwd ? eb : ea);
                if (o.Kind == "line")
                {
                    if (Vec.Dot2(Vec.Sub2(o.B, o.A), Vec.Sub2(q, p)) <= 0) turned = true;
                    continue;
                }
                double Sweep(Vec2 u, Vec2 v)
                {
                    var s0 = Vec.Wrap2Pi(Vec.Angle2(Vec.Sub2(v, o.C)) - Vec.Angle2(Vec.Sub2(u, o.C)));
                    return o.Fwd ? s0 : Vec.Wrap2Pi(-s0);
                }
                var before = Sweep(p, q);
                var after = Sweep(o.A, o.B);
                // A collapsed partial arc would be interpreted as a full circle.
                if ((after < 1e-9 && before >= 1e-9) || Math.Abs(after - before) > Math.PI) turned = true;
            }
            if (turned) continue;
            var ptIds = new Dictionary<string, string>();
            string PointFor(Vec2 p)
            {
                var k = $"{p.X.ToString("F9", CultureInfo.InvariantCulture)},{p.Y.ToString("F9", CultureInfo.InvariantCulture)}";
                if (ptIds.TryGetValue(k, out var existing)) return existing;
                var id = Pt(p);
                ptIds[k] = id;
                return id;
            }
            var made = new List<string>();
            var concentric = new List<SkConstraint>();
            var tangent = new List<SkConstraint>();
            var parallel = new List<SkConstraint>();
            foreach (var o in offs)
            {
                if (o.Kind == "line")
                {
                    var id = newId("l");
                    sk.Entities.Add(new SkLine { Id = id, A = PointFor(o.A), B = PointFor(o.B), Construction = o.Src.Construction == true ? true : null });
                    parallel.Add(new SkConstraint { Id = newId("r"), Type = "parallel", Refs = new List<string> { o.Src.Id, id } });
                    made.Add(id);
                }
                else
                {
                    var id = newId("a");
                    var a = PointFor(o.A);
                    var b = PointFor(o.B);
                    // Keep the arc counter-clockwise from its start to its end.
                    var construction = o.Src.Construction == true ? (bool?)true : null;
                    sk.Entities.Add(o.Fwd
                        ? new SkArc { Id = id, C = Pt(o.C), A = a, B = b, Construction = construction }
                        : new SkArc { Id = id, C = Pt(o.C), A = b, B = a, Construction = construction });
                    concentric.Add(new SkConstraint { Id = newId("r"), Type = "concentric", Refs = new List<string> { o.Src.Id, id } });
                    made.Add(id);
                }
            }
            // Pieces that met tangentially still do: an offset fillet stays a fillet.
            Vec2 Travel(ChainItem it, bool atEnd)
            {
                var c = it.C;
                var v = ix.Pt(atEnd == it.Fwd ? EndIds(c).B : EndIds(c).A);
                if (c is SkLine l)
                {
                    var d = Vec.Norm2(Vec.Sub2(ix.Pt(l.B), ix.Pt(l.A)));
                    return it.Fwd ? d : new Vec2(-d.X, -d.Y);
                }
                var r = Vec.Norm2(Vec.Sub2(v, ix.Pt(((SkArc)c).C)));
                return it.Fwd ? new Vec2(-r.Y, r.X) : new Vec2(r.Y, -r.X);
            }
            var n = chain.Items.Count;
            for (var i = 0; i < (chain.Closed ? n : n - 1); i++)
            {
                var j = (i + 1) % n;
                if (chain.Items[i].C is SkLine && chain.Items[j].C is SkLine) continue;
                var t1 = Travel(chain.Items[i], true);
                var t2 = Travel(chain.Items[j], false);
                if (Math.Abs(Vec.Cross2(t1, t2)) < 1e-6 && Vec.Dot2(t1, t2) > 0)
                    tangent.Add(new SkConstraint { Id = newId("r"), Type = "tangent", Refs = new List<string> { made[i], made[j] } });
            }
            // Around a closed loop, some of these relations can follow from the
            // others (parallel sides tangent to concentric arcs): keep only those
            // that add something, so the offset never over-defines the sketch.
            var added = new List<SkConstraint>(concentric.Count + tangent.Count + parallel.Count);
            added.AddRange(concentric);
            added.AddRange(tangent);
            added.AddRange(parallel);
            // Analyze the current geometry only; no solve or coordinate write-back.
            var analysis = new SketchSystem(sk.Entities, sk.Constraints.Concat(added).ToList(), new SolveOptions
            {
                ValueOf = d => MeasureDimension(sk, d),
                MaxIterations = 0,
            }).Run();
            sk.Constraints.AddRange(added.Where(c => !analysis.BadConstraints.Contains(c.Id)));
            created.AddRange(made);
        }
        return created;
    }

    // ---------- mirror ----------

    /// <summary>A mirror needs a resolvable line direction; collapsed axes have none.</summary>
    public static Vec2? MirrorAxisDirection(SketchIndex ix, string axisId)
    {
        var axis = ix.Get(axisId);
        if (axis is not SkLine line) return null;
        var u = Vec.Norm2(Vec.Sub2(ix.Pt(line.B), ix.Pt(line.A)));
        return double.IsFinite(u.X) && double.IsFinite(u.Y) && (u.X != 0 || u.Y != 0) ? u : null;
    }

    /// <summary>
    /// The line a selection is mirrored about: its centerline, or else its last
    /// line. With several centerlines, construction lines that end on other selected
    /// curves (a center rectangle's diagonals, the full length a fillet keeps) are
    /// part of the shape, not the axis; if that still leaves no single centerline
    /// the choice is ambiguous and an error message is returned instead.
    /// </summary>
    public static MirrorPick? PickMirrorAxis(SketchFeature sk, List<string> ids)
    {
        var ix = new SketchIndex(sk.Entities);
        var lines = ids.Select(id => ix.Get(id)).Where(e => e is SkLine).Cast<SkEntity>().ToList();
        var centerlines = lines.Where(l => l.Construction == true).ToList();
        if (centerlines.Count == 0) return lines.Count > 0 ? new MirrorPick { Axis = lines[^1].Id } : null;
        if (centerlines.Count == 1) return new MirrorPick { Axis = centerlines[0].Id };
        List<string> CurvePoints(SkEntity e)
        {
            if (e is SkLine l) return new List<string> { l.A, l.B };
            if (e is SkArc a) return new List<string> { a.A, a.B, a.C };
            if (e is SkCircle c) return new List<string> { c.C };
            if (e is SkSpline s) return s.Pts;
            return new List<string>();
        }
        var free = centerlines.Where(l =>
        {
            var line = (SkLine)l;
            return !ids.Any(id =>
            {
                var e = id == l.Id ? null : ix.Get(id);
                return e is not null && CurvePoints(e).Any(p => p == line.A || p == line.B);
            });
        }).ToList();
        if (free.Count == 1) return new MirrorPick { Axis = free[0].Id };
        return new MirrorPick { Error = "Several centerlines are selected. Deselect all but the one to mirror about." };
    }

    /// <summary>Mirrors entities about a line, adding symmetric relations for points.</summary>
    public static List<string> MirrorEntities(SketchFeature sk, List<string> ids, string axisId, Func<string, string> newId)
    {
        var ix = new SketchIndex(sk.Entities);
        var axis = ix.Get(axisId);
        if (axis is not SkLine axisLine) return new List<string>();
        var u = MirrorAxisDirection(ix, axisId);
        if (u is null) return new List<string>();
        var uu = u.Value;
        var a = ix.Pt(axisLine.A);
        Vec2 Reflect(Vec2 p)
        {
            var v = Vec.Sub2(p, a);
            var t = Vec.Dot2(v, uu);
            Vec2 proj = new(a.X + uu.X * t, a.Y + uu.Y * t);
            return new Vec2(2 * proj.X - p.X, 2 * proj.Y - p.Y);
        }
        var map = new Dictionary<string, string>();
        var created = new List<string>();
        var onAxis = new List<SkConstraint>();
        string MapPoint(string pid)
        {
            if (map.TryGetValue(pid, out var existing)) return existing;
            var p = ix.Pt(pid);
            // Points on the axis are shared rather than duplicated.
            if (Math.Abs(Vec.Cross2(uu, Vec.Sub2(p, a))) < 1e-9)
            {
                map[pid] = pid;
                if (pid != axisLine.A && pid != axisLine.B) onAxis.Add(new SkConstraint { Id = newId("r"), Type = "coincident", Refs = new List<string> { pid, axisId } });
                return pid;
            }
            var r = Reflect(p);
            var id = newId("p");
            sk.Entities.Add(new SkPoint { Id = id, X = r.X, Y = r.Y });
            sk.Constraints.Add(new SkConstraint { Id = newId("r"), Type = "symmetric", Refs = new List<string> { pid, id, axisId } });
            map[pid] = id;
            return id;
        }
        foreach (var id in ids)
        {
            var e = ix.Get(id);
            if (e is null || id == axisId) continue;
            if (e is SkPoint sp) { created.Add(MapPoint(sp.Id)); continue; }
            var nid = newId(e.T.Substring(0, 1));
            if (e is SkLine l)
            {
                var mp0 = MapPoint(l.A);
                var mp1 = MapPoint(l.B);
                sk.Entities.Add(new SkLine { Id = nid, A = mp0, B = mp1, Construction = l.Construction });
            }
            else if (e is SkCircle c)
            {
                var mc = MapPoint(c.C);
                sk.Entities.Add(new SkCircle { Id = nid, C = mc, R = c.R, Construction = c.Construction });
            }
            else if (e is SkArc a2)
            {
                var mc = MapPoint(a2.C);
                var mb = MapPoint(a2.B);
                var ma = MapPoint(a2.A);
                sk.Entities.Add(new SkArc { Id = nid, C = mc, A = mb, B = ma, Construction = a2.Construction });
            }
            else if (e is SkSpline s)
            {
                var pts = s.Pts.Select(MapPoint).ToList();
                sk.Entities.Add(new SkSpline { Id = nid, Pts = pts, Construction = s.Construction });
            }
            // A mirrored arc's radius already follows from its symmetric points.
            if (e is SkCircle) sk.Constraints.Add(new SkConstraint { Id = newId("r"), Type = "equal", Refs = new List<string> { e.Id, nid } });
            created.Add(nid);
        }
        if (onAxis.Count > 0)
        {
            // Keep shared points on the moving axis without duplicating a relation
            // already implied by dimensions, midpoint, coincidence chains, etc.
            // Analyze the current geometry only; no solve or coordinate write-back.
            var analysis = new SketchSystem(sk.Entities, sk.Constraints.Concat(onAxis).ToList(), new SolveOptions
            {
                ValueOf = d => MeasureDimension(sk, d, ix),
                MaxIterations = 0,
            }).Run();
            sk.Constraints.AddRange(onAxis.Where(c => !analysis.BadConstraints.Contains(c.Id)));
        }
        return created;
    }

    /// <summary>Angle of a sketch line in degrees (0..360).</summary>
    public static double LineAngle(SketchFeature sk, string id)
    {
        var ix = new SketchIndex(sk.Entities);
        var l = (SkLine)ix.Get(id)!;
        return (Vec.Wrap2Pi(Vec.Angle2(Vec.Sub2(ix.Pt(l.B), ix.Pt(l.A)))) * 180) / Math.PI;
    }
}
