// Ported from reference/everything/src/cad/src/editor/snap.js (AGPL-3.0-only).
//
// Object snaps: find the most relevant precise point near the cursor
// (endpoints, midpoints, centres, intersections, ...).

using System.Runtime.CompilerServices;
using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Editor;

/// <summary>One object-snap mode (id and display label).</summary>
public sealed record SnapMode(string Id, string Label);

/// <summary>A snap result: where, which mode and the entity that owns it.</summary>
public sealed class SnapHit
{
    public double X, Y;
    public string Mode = "";
    public int Id;
    public bool Tracked;
}

public static class ObjectSnap
{
    public static readonly SnapMode[] Modes =
    [
        new("end", "Endpoint"),
        new("mid", "Midpoint"),
        new("cen", "Center"),
        new("gcen", "Geometric center"),
        new("node", "Node"),
        new("quad", "Quadrant"),
        new("int", "Intersection"),
        new("ext", "Extension"),
        new("ins", "Insertion"),
        new("per", "Perpendicular"),
        new("tan", "Tangent"),
        new("nea", "Nearest"),
    ];

    public static readonly string[] DefaultSnaps = ["end", "mid", "cen", "int", "ext", "node", "quad", "ins"];

    /// <summary>Lower wins when two candidates are about equally close.</summary>
    private static readonly Dictionary<string, int> Priority = new()
    {
        ["end"] = 0, ["int"] = 1, ["mid"] = 2, ["cen"] = 3, ["gcen"] = 3, ["node"] = 2,
        ["quad"] = 3, ["ins"] = 2, ["per"] = 4, ["tan"] = 4, ["ext"] = 6, ["nea"] = 8,
    };

    public static string? LabelOf(string mode) => Modes.FirstOrDefault(m => m.Id == mode)?.Label;

    private static readonly ConditionalWeakTable<Entity, List<Prim>> PrimCache = new();

    private static List<Prim> PrimsOf(Entity ent) =>
        PrimCache.GetValue(ent, e =>
        {
            try
            {
                return Prims.ToPrims(e);
            }
            catch (Exception err)
            {
                Diagnostics.Report($"Snap: primitives for {e.Type} #{e.Id}", err);
                return [];
            }
        });

    private static readonly ConditionalWeakTable<InsertEntity, ExpandEntry> ExpandCache = new();

    private sealed class ExpandEntry
    {
        public List<(string Name, Block? Block)> Used = new();
        public List<Entity> List = new();
    }

    /// <summary>Geometric sub-entities of a block reference in world space, cached per reference.</summary>
    private static List<Entity> ExpandInsert(Drawing drawing, InsertEntity ins, int depth = 0, Matrix2D? m0 = null, List<(string, Block?)>? used = null)
    {
        if (m0 == null)
        {
            if (ExpandCache.TryGetValue(ins, out var hit) && hit.Used.All(u => drawing.Blocks.GetValueOrDefault(u.Name) == u.Block))
                return hit.List;
            used = new List<(string, Block?)>();
        }
        var block = drawing.Blocks.GetValueOrDefault(ins.Name);
        used!.Add((ins.Name, block));
        var list = new List<Entity>();
        if (block != null && depth < 4)
        {
            var m = m0 != null ? Emit.MulMatrix(m0.Value, Emit.InsertMatrix(ins, block)) : Emit.InsertMatrix(ins, block);
            foreach (var e in block.Entities)
            {
                if (e is InsertEntity sub)
                    list.AddRange(ExpandInsert(drawing, sub, depth + 1, m, used));
                else if (e.Type is EntityType.Line or EntityType.XLine or EntityType.Ray or EntityType.Circle or EntityType.Arc
                         or EntityType.Ellipse or EntityType.Polyline or EntityType.Spline or EntityType.Point
                         or EntityType.Leader or EntityType.Hatch)
                {
                    try
                    {
                        list.Add(Transform.TransformEntity(e, m));
                    }
                    catch (Exception err)
                    {
                        Diagnostics.Report($"Snap: block member {e.Type} #{e.Id} in '{ins.Name}'", err);
                    }
                }
            }
        }
        if (m0 == null) ExpandCache.AddOrUpdate(ins, new ExpandEntry { Used = used, List = list });
        return list;
    }

    /// <summary>
    /// Spacing of the origins used for local intersection coordinates. A power
    /// of two, so moving a nearby coordinate there and back is exact, and
    /// drawings within half of it of the origin are not moved at all.
    /// </summary>
    private const double LocalGrid = 1024;

    private sealed class ShiftEntry
    {
        public double Ox, Oy;
        public Prim? Prim;
    }

    private static readonly ConditionalWeakTable<PlPrim, ShiftEntry> ShiftCache = new();

    /// <summary>The primitives that pass within `pad` of (x, y), moved by (-ox, -oy).</summary>
    private static List<Prim> PrimsNear(List<Prim> prims, double x, double y, double pad, double ox, double oy)
    {
        var output = new List<Prim>();
        var x0 = x - pad;
        var x1 = x + pad;
        var y0 = y - pad;
        var y1 = y + pad;
        var moved = ox != 0 || oy != 0;
        foreach (var p in prims)
        {
            if (p is SegPrim s)
            {
                if ((s.X1 < x0 && s.X2 < x0) || (s.X1 > x1 && s.X2 > x1)) continue;
                if ((s.Y1 < y0 && s.Y2 < y0) || (s.Y1 > y1 && s.Y2 > y1)) continue;
            }
            else if (p is ArcPrim a)
            {
                var dx = a.Cx - x;
                var dy = a.Cy - y;
                var far = a.R + pad * 1.5;
                if (dx > far || -dx > far || dy > far || -dy > far) continue;
                var d2 = dx * dx + dy * dy;
                if (d2 > far * far) continue;
                var inner = a.R - pad * 1.5;
                if (inner > 0 && d2 < inner * inner) continue;
            }
            else if (p is PlPrim pl && moved)
            {
                var hit = ShiftCache.GetValue(pl, _ => new ShiftEntry { Ox = double.NaN, Oy = double.NaN });
                if (hit.Ox != ox || hit.Oy != oy)
                {
                    hit.Ox = ox;
                    hit.Oy = oy;
                    hit.Prim = Prims.ShiftPrim(pl, -ox, -oy);
                }
                output.Add(hit.Prim!);
                continue;
            }
            output.Add(moved ? Prims.ShiftPrim(p, -ox, -oy) : p);
        }
        return output;
    }

    private static List<Pt> Safe(Func<Entity, List<Pt>> fn, Entity ent)
    {
        try
        {
            return fn(ent) ?? [];
        }
        catch (Exception err)
        {
            Diagnostics.Report($"Snap: {fn.Method.Name} for {ent.Type} #{ent.Id}", err);
            return [];
        }
    }

    /// <summary>
    /// Find the best snap near (x, y). `ids` are candidate entity ids (from the
    /// spatial index, aperture-sized query), `radius` the aperture in world
    /// units, `modes` the enabled mode ids, `basePoint` the current base point
    /// (for perpendicular and tangent), or null.
    /// </summary>
    public static SnapHit? FindSnap(Drawing drawing, IEnumerable<int> ids, double x, double y, double radius,
        IReadOnlySet<string> modes, Pt? basePoint)
    {
        var r2 = radius * radius;
        SnapHit? best = null;
        var bestScore = double.PositiveInfinity;
        void Consider(double px, double py, string mode, int id)
        {
            var d2 = (px - x) * (px - x) + (py - y) * (py - y);
            if (d2 > r2) return;
            // Distance in aperture fractions plus a small priority bias.
            var score = Math.Sqrt(d2) / radius + Priority[mode] * 0.08;
            if (score < bestScore)
            {
                bestScore = score;
                best = new SnapHit { X = px, Y = py, Mode = mode, Id = id };
            }
        }
        void AddAll(List<Pt> pts, string mode, int id)
        {
            foreach (var p in pts) Consider(p.X, p.Y, mode, id);
        }

        // Gather geometric entities near the cursor, nearest first.
        var geo = new List<(Entity Ent, int Id)>();
        foreach (var id in ids)
        {
            var ent = drawing.Entities.Get(id);
            if (ent == null || !drawing.LayerVisible(ent.Layer)) continue;
            switch (ent)
            {
                case InsertEntity ins:
                    if (modes.Contains("ins")) Consider(ins.X, ins.Y, "ins", id);
                    foreach (var sub in ExpandInsert(drawing, ins)) geo.Add((sub, id));
                    break;
                case TextEntity text:
                    if (modes.Contains("ins")) Consider(text.X, text.Y, "ins", id);
                    break;
                case MTextEntity mtext:
                    if (modes.Contains("ins")) Consider(mtext.X, mtext.Y, "ins", id);
                    break;
                case DimensionEntity dim:
                    if (modes.Contains("node"))
                    {
                        Consider(dim.X1, dim.Y1, "node", id);
                        Consider(dim.X2, dim.Y2, "node", id);
                    }
                    break;
                default:
                    geo.Add((ent, id));
                    break;
            }
        }
        var near = new List<(Entity Ent, int Id, double D)>();
        foreach (var g in geo)
        {
            var d = double.PositiveInfinity;
            try
            {
                var c = Nearest.ClosestPoint(g.Ent, x, y);
                d = c != null ? c.D : double.PositiveInfinity;
            }
            catch (Exception err)
            {
                Diagnostics.Report($"Snap: nearest point for {g.Ent.Type} #{g.Ent.Id}", err);
            }
            // Centres are reachable when the cursor is near the curve or the centre.
            if (d <= radius * 1.5 || g.Ent is CircleEntity or ArcEntity or EllipseEntity) near.Add((g.Ent, g.Id, d));
        }
        near.Sort((p, q) => p.D.CompareTo(q.D));
        var top = near.Take(24).ToList();

        foreach (var (ent, id, d) in top)
        {
            var onCurve = d <= radius;
            if (modes.Contains("end") && onCurve) AddAll(Safe(Snaps.Endpoints, ent), "end", id);
            if (modes.Contains("mid") && onCurve) AddAll(Safe(Snaps.Midpoints, ent), "mid", id);
            if (modes.Contains("cen")) AddAll(Safe(Snaps.Centers, ent), "cen", id);
            if (modes.Contains("quad") && onCurve) AddAll(Safe(Snaps.Quadrants, ent), "quad", id);
            if (modes.Contains("node")) AddAll(Safe(Snaps.Nodes, ent), "node", id);
            if (modes.Contains("gcen") && onCurve)
            {
                Pt? c = null;
                try
                {
                    c = Snaps.GeometricCenter(ent);
                }
                catch (Exception err)
                {
                    Diagnostics.Report($"Snap: geometric center for {ent.Type} #{ent.Id}", err);
                }
                if (c is { } cc) Consider(cc.X, cc.Y, "gcen", id);
            }
            if (basePoint is { } bp && onCurve)
            {
                if (modes.Contains("per")) AddAll(Safe(e => Snaps.PerpendicularFrom(e, bp.X, bp.Y), ent), "per", id);
                if (modes.Contains("tan")) AddAll(Safe(e => Snaps.TangentsFrom(e, bp.X, bp.Y), ent), "tan", id);
            }
        }

        if (modes.Contains("int"))
        {
            var close = top.Where(g => g.D <= radius).Take(12).ToList();
            // Only primitives that reach the aperture can cross inside it, and
            // they are intersected in coordinates local to the cursor: the
            // kernel's tolerances follow the size of the coordinates, so far
            // from the origin close hits would merge and near misses would count.
            var ox = Math.Floor(x / LocalGrid + 0.5) * LocalGrid;
            var oy = Math.Floor(y / LocalGrid + 0.5) * LocalGrid;
            var lists = close.Select(g => PrimsNear(PrimsOf(g.Ent), x, y, radius * 2 + 1e-6, ox, oy)).ToList();
            for (var i = 0; i < close.Count; i++)
            {
                var pa = lists[i];
                if (pa.Count == 0) continue;
                // Self intersections of polylines are not needed for snapping.
                for (var j = i + 1; j < close.Count; j++)
                {
                    var pb = lists[j];
                    foreach (var a in pa)
                    {
                        foreach (var b in pb)
                        {
                            List<Hit> hits;
                            try
                            {
                                hits = Intersect.IntersectPrims(a, b);
                            }
                            catch (Exception err)
                            {
                                Diagnostics.Report($"Snap: intersection of {a.GetType().Name} and {b.GetType().Name}", err);
                                hits = [];
                            }
                            foreach (var p in hits) Consider(p.X + ox, p.Y + oy, "int", close[i].Id);
                        }
                    }
                }
            }
        }

        if (best == null && modes.Contains("nea") && top.Count > 0 && top[0].D <= radius)
        {
            try
            {
                var c = Nearest.ClosestPoint(top[0].Ent, x, y);
                if (c != null) best = new SnapHit { X = c.X, Y = c.Y, Mode = "nea", Id = top[0].Id };
            }
            catch (Exception err)
            {
                Diagnostics.Report($"Snap: nearest point for {top[0].Ent.Type} #{top[0].Ent.Id}", err);
            }
        }
        return best;
    }
}
