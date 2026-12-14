// Ported from reference/everything/src/cad/src/core/geom/break.js (AGPL-3.0-only).
//
// Break: remove part of a curve between two points, or split it at a point.

using BkCad.Core;

namespace BkCad.Geometry;

public static class Break
{
    private static double? ParamAt(TrimModel model, double x, double y)
    {
        var c = Nearest.ClosestOnPrims(model.Prims, x, y);
        if (c == null) return null;
        var u = model.Param(c.Prim!, c.T);
        if (model.Cyclic)
        {
            var per = model.Hi - model.Lo;
            u = model.Lo + (((u - model.Lo) % per) + per) % per;
        }
        return u;
    }

    /// <summary>
    /// Remove the part of ent between the projections of (x1, y1) and
    /// (x2, y2). Closed curves (circles, full ellipses, closed polylines and
    /// splines) lose the part running forward (CCW for circles, vertex order
    /// for polylines) from the first point to the second. Returns the
    /// remaining entities (no ids), or null when the entity cannot be broken.
    /// </summary>
    public static List<Entity>? BreakEntity(Entity ent, double x1, double y1, double x2, double y2)
    {
        // Relative to the object, where the tolerances do not grow with its coordinates.
        var o = EntityOps.LocalOrigin(ent);
        if (o != null)
        {
            var r = BreakEntity(EntityOps.ShiftEntity(ent, -o.Value.X, -o.Value.Y), x1 - o.Value.X, y1 - o.Value.Y, x2 - o.Value.X, y2 - o.Value.Y);
            return r?.Select(e => EntityOps.ShiftEntity(e, o.Value.X, o.Value.Y)).ToList();
        }
        var model = TrimModel.Create(ent);
        if (model == null) return null;
        var u1 = ParamAt(model, x1, y1);
        var u2 = ParamAt(model, x2, y2);
        if (u1 == null || u2 == null) return null;
        var lo = model.Lo;
        var hi = model.Hi;
        var eps = model.Eps;
        if (model.Cyclic)
        {
            var per = hi - lo;
            if (Math.Abs(u2.Value - u1.Value) <= eps || per - Math.Abs(u2.Value - u1.Value) <= eps) return BreakAtPoint(ent, x1, y1);
            var piece = u2 > u1 ? model.Piece(u2.Value, u1.Value + per) : model.Piece(u2.Value, u1.Value);
            return piece != null ? new List<Entity> { piece } : new List<Entity>();
        }
        var a = Math.Min(u1.Value, u2.Value);
        var b = Math.Max(u1.Value, u2.Value);
        var output = new List<Entity>();
        if (a > lo + eps)
        {
            var p = model.Piece(lo, a);
            if (p != null) output.Add(p);
        }
        if (b < hi - eps)
        {
            var p = model.Piece(b, hi);
            if (p != null) output.Add(p);
        }
        return output;
    }

    /// <summary>
    /// Split ent at the projection of (x, y). Open curves give two entities;
    /// closed polylines and splines give one open entity starting and ending
    /// there. Returns null when the point is at an end or the entity cannot be
    /// split (circles, full ellipses).
    /// </summary>
    public static List<Entity>? BreakAtPoint(Entity ent, double x, double y)
    {
        var o = EntityOps.LocalOrigin(ent);
        if (o != null)
        {
            var r = BreakAtPoint(EntityOps.ShiftEntity(ent, -o.Value.X, -o.Value.Y), x - o.Value.X, y - o.Value.Y);
            return r?.Select(e => EntityOps.ShiftEntity(e, o.Value.X, o.Value.Y)).ToList();
        }
        var model = TrimModel.Create(ent);
        if (model == null) return null;
        var u = ParamAt(model, x, y);
        if (u == null) return null;
        var lo = model.Lo;
        var hi = model.Hi;
        var eps = model.Eps;
        if (model.Cyclic)
        {
            if (ent is CircleEntity or EllipseEntity) return null;
            var p = model.Piece(u.Value, u.Value + (hi - lo));
            return p != null ? new List<Entity> { p } : null;
        }
        if (!(u > lo + eps && u < hi - eps)) return null;
        var a = model.Piece(lo, u.Value);
        var b = model.Piece(u.Value, hi);
        return a != null && b != null ? new List<Entity> { a, b } : null;
    }
}
