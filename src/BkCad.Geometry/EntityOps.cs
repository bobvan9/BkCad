// Ported from reference/everything/src/cad/src/core/geom/entity.js (AGPL-3.0-only).
//
// Helpers for building entities from other entities. In the reference the
// non-geometric fields are copied by property bag; here CopyPropsTo does it.

using BkCad.Core;

namespace BkCad.Geometry;

public static class EntityOps
{
    /// <summary>Copy of src with fields replaced by mutate; keeps the id (an in-place edit).</summary>
    public static T Update<T>(T src, Action<T> mutate) where T : Entity
    {
        var copy = (T)src.Clone();
        mutate(copy);
        return copy;
    }

    /// <summary>New entity of the type of target with the non-geometric fields of src (no id).</summary>
    public static T Derive<T>(Entity src, T target) where T : Entity => src.CopyPropsTo(target);

    /// <summary>Line derived from src (keeps layer, color, linetype, ... but not the id).</summary>
    public static LineEntity LineFrom(Entity src, double x1, double y1, double x2, double y2) =>
        src.CopyPropsTo(new LineEntity { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 });

    /// <summary>Arc derived from src.</summary>
    public static ArcEntity ArcFrom(Entity src, double cx, double cy, double r, double start, double end) =>
        src.CopyPropsTo(new ArcEntity { Cx = cx, Cy = cy, R = r, Start = start, End = end });

    /// <summary>Polyline derived from src (keeps width when src is a polyline).</summary>
    public static PolylineEntity PolylineFrom(Entity src, List<double> pts, bool closed = false)
    {
        var width = src is PolylineEntity p ? p.Width : 0;
        return src.CopyPropsTo(new PolylineEntity { Pts = pts, Closed = closed, Width = width });
    }

    private static List<double> ShiftFlat(IReadOnlyList<double> pts, double dx, double dy, int stride)
    {
        var output = new List<double>(pts);
        for (var i = 0; i + 1 < output.Count; i += stride)
        {
            output[i] += dx;
            output[i + 1] += dy;
        }
        return output;
    }

    /// <summary>
    /// Copy of a curve entity moved by (dx, dy). Only coordinates change
    /// (angles, bulges and radii are kept bit for bit), so moving by -p and
    /// back by p, with p one of the entity's own points, restores every
    /// original coordinate exactly.
    /// </summary>
    public static Entity ShiftEntity(Entity ent, double dx, double dy)
    {
        switch (ent)
        {
            case LineEntity l:
            {
                var e = (LineEntity)l.Clone();
                e.X1 += dx;
                e.Y1 += dy;
                e.X2 += dx;
                e.Y2 += dy;
                return e;
            }
            case XLineEntity x:
            {
                var e = (XLineEntity)x.Clone();
                e.X += dx;
                e.Y += dy;
                return e;
            }
            case RayEntity r:
            {
                var e = (RayEntity)r.Clone();
                e.X += dx;
                e.Y += dy;
                return e;
            }
            case PointEntity p:
            {
                var e = (PointEntity)p.Clone();
                e.X += dx;
                e.Y += dy;
                return e;
            }
            case CircleEntity c:
            {
                var e = (CircleEntity)c.Clone();
                e.Cx += dx;
                e.Cy += dy;
                return e;
            }
            case ArcEntity a:
            {
                var e = (ArcEntity)a.Clone();
                e.Cx += dx;
                e.Cy += dy;
                return e;
            }
            case EllipseEntity el:
            {
                var e = (EllipseEntity)el.Clone();
                e.Cx += dx;
                e.Cy += dy;
                return e;
            }
            case PolylineEntity pl:
            {
                var e = (PolylineEntity)pl.Clone();
                e.Pts = ShiftFlat(pl.Pts, dx, dy, 3);
                return e;
            }
            case SplineEntity s:
            {
                var e = (SplineEntity)s.Clone();
                e.Ctrl = ShiftFlat(s.Ctrl, dx, dy, 2);
                if (s.Fit.Count > 0) e.Fit = ShiftFlat(s.Fit, dx, dy, 2);
                return e;
            }
            default:
                return ent.Clone();
        }
    }

    /// <summary>The first point of a curve entity when it is not the origin, else null.</summary>
    public static Pt? LocalOrigin(Entity ent)
    {
        double x = 0, y = 0;
        switch (ent)
        {
            case LineEntity l: x = l.X1; y = l.Y1; break;
            case XLineEntity xl: x = xl.X; y = xl.Y; break;
            case RayEntity r: x = r.X; y = r.Y; break;
            case CircleEntity c: x = c.Cx; y = c.Cy; break;
            case ArcEntity a: x = a.Cx; y = a.Cy; break;
            case EllipseEntity e: x = e.Cx; y = e.Cy; break;
            case PolylineEntity p:
                if (p.Pts.Count < 2) return null;
                x = p.Pts[0];
                y = p.Pts[1];
                break;
            case SplineEntity s:
                if (s.Ctrl.Count < 2) return null;
                x = s.Ctrl[0];
                y = s.Ctrl[1];
                break;
            default:
                return null;
        }
        return x != 0 || y != 0 ? new Pt(x, y) : null;
    }
}
