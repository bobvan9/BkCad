// Ported from reference/everything/src/parametric/src/sketch/external.ts (AGPL-3.0-only).
// Geometry projected from the model into a sketch ("external geometry").
// A projected entity keeps a reference to the model edge or vertex it came
// from. Every rebuild moves it back onto that edge, so sketch geometry
// constrained to it follows the model when an earlier feature changes, and
// the solver holds it fixed. No DOM and no geometry kernel: the worker and the
// editor both use it.

using BkCad.Parametric.Model;

namespace BkCad.Parametric.Sketch;

/// <summary>What projection needs to know about a model edge. EdgeInfo and the kernel's edge descriptions both fit.</summary>
public class ModelEdge
{
    public string Type = "";
    public Vec3 A;
    public Vec3 B;
    public Vec3 Mid;
    public Vec3? Center;
    public Vec3? Axis;
    public double? Radius;
}

/// <summary>A model edge that can be referenced by name.</summary>
public sealed class NamedModelEdge : ModelEdge
{
    public string Name = "";
    public double Length;
}

public sealed class Projection
{
    public string T = ""; // "line" | "point" | "circle" | "arc"
    public Vec2 A;
    public Vec2 B;
    public Vec2 P;
    public Vec2 C;
    public double R;
}

public sealed class ExternalResult
{
    /// <summary>Whether any projected geometry moved.</summary>
    public bool Moved;
    /// <summary>Projected entities whose model edge or vertex is gone (they keep their last position).</summary>
    public List<string> Lost = new();
}

public static class External
{
    public static EdgeRef EdgeRefOf(NamedModelEdge e) => new() { Name = e.Name, Sig = new EdgeSig { Type = e.Type, M = e.Mid, Len = e.Length } };

    /// <summary>Distance under which two model points are the same vertex.</summary>
    private static double VertexTol(Vec3 p) => 1e-5 * (1 + Math.Max(Math.Abs(p.X), Math.Max(Math.Abs(p.Y), Math.Abs(p.Z))));

    /// <summary>
    /// The sketch curve a model edge projects to: lines (or a point, seen end-on),
    /// and circles and arcs whose plane is parallel to the sketch. Other edges
    /// (ellipses, splines, tilted circles) cannot be projected.
    /// </summary>
    public static Projection? ProjectEdge(Frame fr, ModelEdge e)
    {
        var a = Vec.ToLocal(fr, e.A); var b = Vec.ToLocal(fr, e.B);
        if (e.Type == "line")
        {
            var size = 1 + Math.Max(Math.Abs(a.X), Math.Abs(a.Y));
            return Vec.Dist2(a, b) < 1e-9 * size
                ? new Projection { T = "point", P = a }
                : new Projection { T = "line", A = a, B = b };
        }
        if (e.Type == "circle" && e.Center is { } center && e.Axis is { } axis && e.Radius is { } radius && radius != 0 && !double.IsNaN(radius) && Vec.Len(Vec.Cross(Vec.Normalize(axis), fr.N)) < 1e-6)
        {
            var c = Vec.ToLocal(fr, center);
            if (Vec.Dist2(a, b) < 1e-7 * Math.Max(1, radius)) return new Projection { T = "circle", C = c, R = radius };
            var m = Vec.ToLocal(fr, e.Mid);
            var ccw = (a.X - c.X) * (m.Y - c.Y) - (a.Y - c.Y) * (m.X - c.X) > 0;
            return ccw ? new Projection { T = "arc", C = c, A = a, B = b } : new Projection { T = "arc", C = c, A = b, B = a };
        }
        return null;
    }

    /// <summary>Points of projected curves and projected points: the solver holds them fixed.</summary>
    public static HashSet<string> ExternalPointIds(List<SkEntity> entities)
    {
        var outp = new HashSet<string>();
        foreach (var e in entities) if (e.Ext is not null) foreach (var p in SketchGeom.PointIdsOf(e)) outp.Add(p);
        return outp;
    }

    public static bool HasExternal(SketchFeature sk) => sk.Entities.Any(e => e.Ext is not null);

    /// <summary>Whether an entity is projected geometry or a point of projected geometry.</summary>
    public static bool IsExternal(SketchFeature sk, string id)
    {
        var e = sk.Entities.FirstOrDefault(x => x.Id == id);
        if (e is null) return false;
        if (e.Ext is not null) return true;
        return e.T == "point" && ExternalPointIds(sk.Entities).Contains(id);
    }

    /// <summary>
    /// Projects a model edge into the sketch as linked geometry, or returns the
    /// entity that already projects it. Null if the edge cannot be projected.
    /// </summary>
    public static string? ProjectEdgeInto(SketchFeature sk, Frame fr, NamedModelEdge edge, Func<string, string> newId, bool constructionOpt = false)
    {
        var existing = sk.Entities.FirstOrDefault(e => e.Ext?.Kind == "edge" && e.Ext.Edge is not null && e.Ext.Edge.Name == edge.Name);
        var pr = ProjectEdge(fr, edge);
        if (pr is null) return null;
        if (existing is not null && existing.T == pr.T)
        {
            // A constraint to a model edge projects it as reference geometry; Convert
            // Entities on that edge afterwards asks for real geometry (a profile).
            if (!constructionOpt && (existing.Construction ?? false)) existing.Construction = null;
            return existing.Id;
        }
        var ext = new ExtRef { Kind = "edge", Edge = EdgeRefOf(edge) };
        bool? construction = constructionOpt ? true : null;
        // End points shared by projected curves are one point, so a projected
        // outline is a closed profile. Points the user drew are never taken over.
        var owned = ExternalPointIds(sk.Entities);
        string PointAt(Vec2 p)
        {
            foreach (var e in sk.Entities)
                if (e is SkPoint sp && owned.Contains(e.Id) && Math.Sqrt((sp.X - p.X) * (sp.X - p.X) + (sp.Y - p.Y) * (sp.Y - p.Y)) < 1e-6) return e.Id;
            var id2 = newId("p");
            sk.Entities.Add(new SkPoint { Id = id2, X = p.X, Y = p.Y });
            owned.Add(id2);
            return id2;
        }
        var id = newId(pr.T == "line" ? "l" : pr.T == "circle" ? "c" : pr.T == "arc" ? "a" : "p");
        switch (pr.T)
        {
            case "point":
                sk.Entities.Add(new SkPoint { Id = id, X = pr.P.X, Y = pr.P.Y, Ext = ext });
                break;
            case "line":
                sk.Entities.Add(new SkLine { Id = id, A = PointAt(pr.A), B = PointAt(pr.B), Construction = construction, Ext = ext });
                break;
            case "circle":
            {
                var c = newId("p");
                sk.Entities.Add(new SkPoint { Id = c, X = pr.C.X, Y = pr.C.Y });
                sk.Entities.Add(new SkCircle { Id = id, C = c, R = pr.R, Construction = construction, Ext = ext });
                break;
            }
            case "arc":
                sk.Entities.Add(new SkArc { Id = id, C = PointAt(pr.C), A = PointAt(pr.A), B = PointAt(pr.B), Construction = construction, Ext = ext });
                break;
        }
        return id;
    }

    /// <summary>Model edges with an end at a point, nearest first.</summary>
    public static List<(E Edge, Vec3 End)> EdgesAtVertex<E>(List<E> edges, Vec3 p) where E : ModelEdge
    {
        var tol = Math.Max(VertexTol(p), 1e-4);
        var outp = new List<(E Edge, Vec3 End, double D)>();
        foreach (var e in edges)
        {
            var da = Vec.Dist(e.A, p); var db = Vec.Dist(e.B, p);
            var d = Math.Min(da, db);
            if (d < tol) outp.Add((e, da <= db ? e.A : e.B, d));
        }
        return outp.OrderBy(x => x.D).Select(x => (x.Edge, x.End)).ToList();
    }

    /// <summary>
    /// Projects a model vertex into the sketch as a linked point, or returns the
    /// point that already sits on it (a projected point or a projected curve's
    /// end). Null if no edge ends there.
    /// </summary>
    public static string? ProjectVertexInto(SketchFeature sk, Frame fr, Vec3 p, List<NamedModelEdge> edges, Func<string, string> newId)
    {
        var at = EdgesAtVertex(edges, p);
        if (at.Count == 0) return null;
        var q = at[0].End;
        var local = Vec.ToLocal(fr, q);
        var owned = ExternalPointIds(sk.Entities);
        var size = 1 + Math.Max(Math.Abs(local.X), Math.Abs(local.Y));
        foreach (var e in sk.Entities)
            if (e is SkPoint sp && owned.Contains(e.Id) && Math.Sqrt((sp.X - local.X) * (sp.X - local.X) + (sp.Y - local.Y) * (sp.Y - local.Y)) < 1e-7 * size) return e.Id;
        var id = newId("p");
        // A few edges are enough to find the vertex again; more only add lookups.
        sk.Entities.Add(new SkPoint
        {
            Id = id, X = local.X, Y = local.Y,
            Ext = new ExtRef { Kind = "vertex", Edges = at.Take(3).Select(x => EdgeRefOf(x.Edge)).ToList(), P = q },
        });
        return id;
    }

    /// <summary>The model point a vertex reference stands for, or null if none of its edges is left.</summary>
    private static Vec3? ResolveVertex(ExtRef vref, Func<EdgeRef, ModelEdge?> find)
    {
        var found = vref.Edges is null ? new List<ModelEdge>() : vref.Edges.Select(find).Where(e => e is not null).Select(e => e!).ToList();
        if (found.Count == 0) return null;
        // The end the most edges share is the vertex; the one nearest where it was breaks ties.
        Vec3? best = null; var bestScore = -1; var bestD = double.PositiveInfinity;
        foreach (var c in new[] { found[0].A, found[0].B })
        {
            var tol = VertexTol(c);
            var score = found.Skip(1).Count(e => Vec.Dist(e.A, c) < tol || Vec.Dist(e.B, c) < tol);
            var d = Vec.Dist(c, vref.P);
            if (score > bestScore || (score == bestScore && d < bestD)) { best = c; bestScore = score; bestD = d; }
        }
        return best;
    }

    /// <summary>
    /// Moves projected geometry onto its model edges and vertices, in place.
    /// `find` returns the model edge a reference stands for now, or null.
    /// </summary>
    public static ExternalResult ResolveExternal(SketchFeature sk, Frame fr, Func<EdgeRef, ModelEdge?> find)
    {
        var points = new Dictionary<string, SkPoint>();
        foreach (var e in sk.Entities) if (e is SkPoint p) points[e.Id] = p;
        var moved = false;
        var lost = new List<string>();
        void Set(string id, Vec2 p)
        {
            if (!points.TryGetValue(id, out var e)) return;
            if (Math.Abs(e.X - p.X) > 1e-12 * (1 + Math.Abs(p.X)) || Math.Abs(e.Y - p.Y) > 1e-12 * (1 + Math.Abs(p.Y)))
            {
                e.X = p.X;
                e.Y = p.Y;
                moved = true;
            }
        }
        Vec2 Pt(string id) => points.TryGetValue(id, out var e) ? new Vec2(e.X, e.Y) : Vec2.Zero;
        foreach (var e in sk.Entities)
        {
            var ext = e.Ext;
            if (ext is null) continue;
            if (ext.Kind == "vertex")
            {
                var q = e is SkPoint ? ResolveVertex(ext, find) : null;
                if (q is null) { lost.Add(e.Id); continue; }
                Set(e.Id, Vec.ToLocal(fr, q.Value));
                continue;
            }
            var m = ext.Edge is null ? null : find(ext.Edge);
            var pr = m is not null ? ProjectEdge(fr, m) : null;
            // An edge that now projects to another kind of curve (a circle tilted out
            // of the sketch plane) cannot drive this entity any more.
            if (pr is null || pr.T != e.T) { lost.Add(e.Id); continue; }
            if (pr.T == "point") Set(e.Id, pr.P);
            else if (pr.T == "line" && e is SkLine l)
            {
                // Keep the line's direction: the kernel may list the edge's ends the other way round.
                var A = Pt(l.A); var B = Pt(l.B);
                var swap = Vec.Dist2(A, pr.B) + Vec.Dist2(B, pr.A) < Vec.Dist2(A, pr.A) + Vec.Dist2(B, pr.B);
                Set(l.A, swap ? pr.B : pr.A);
                Set(l.B, swap ? pr.A : pr.B);
            }
            else if (pr.T == "circle" && e is SkCircle c)
            {
                Set(c.C, pr.C);
                if (Math.Abs(c.R - pr.R) > 1e-12 * (1 + pr.R)) { c.R = pr.R; moved = true; }
            }
            else if (pr.T == "arc" && e is SkArc a)
            {
                Set(a.C, pr.C);
                Set(a.A, pr.A);
                Set(a.B, pr.B);
            }
        }
        return new ExternalResult { Moved = moved, Lost = lost };
    }

    /// <summary>
    /// Turns linked geometry into ordinary geometry fixed where it is (the link to
    /// the model is dropped).
    /// </summary>
    public static int UnlinkExternal(SketchFeature sk, List<string> ids, Func<string, string> newId)
    {
        var set = new HashSet<string>(ids);
        var n = 0;
        foreach (var e in sk.Entities)
        {
            if (e.Ext is null || !set.Contains(e.Id)) continue;
            e.Ext = null;
            sk.Constraints.Add(new SkConstraint { Id = newId("r"), Type = "fix", Refs = new List<string> { e.Id } });
            n++;
        }
        return n;
    }
}
