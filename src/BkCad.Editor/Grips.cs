// Ported from reference/everything/src/cad/src/editor/grips.js (AGPL-3.0-only).
//
// Grips: editable handles on selected objects. GripsOf() lists them and
// ApplyGrip() returns the entity after dragging grip `i` to (x, y).

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Editor;

/// <summary>A grip position with the role that decides how dragging it edits the object.</summary>
public sealed class Grip
{
    public double X, Y;
    public string? Kind;
    public int? V, S;

    /// <summary>Owning entity and grip index, filled in for selection grips.</summary>
    public int Id, I;
}

public static class GripOps
{
    private const double Tau = Math.PI * 2;
    private static double Norm(double a) => ((a % Tau) + Tau) % Tau;

    public static List<Grip> GripsOf(Entity ent)
    {
        var output = new List<Grip>();
        switch (ent)
        {
            case LineEntity l:
                output.Add(new Grip { X = l.X1, Y = l.Y1 });
                output.Add(new Grip { X = (l.X1 + l.X2) / 2, Y = (l.Y1 + l.Y2) / 2, Kind = "mid" });
                output.Add(new Grip { X = l.X2, Y = l.Y2 });
                return output;
            case XLineEntity xl:
                output.Add(new Grip { X = xl.X, Y = xl.Y, Kind = "mid" });
                output.Add(new Grip { X = xl.X + xl.Dx * 10, Y = xl.Y + xl.Dy * 10, Kind = "dir" });
                return output;
            case RayEntity ray:
                output.Add(new Grip { X = ray.X, Y = ray.Y, Kind = "mid" });
                output.Add(new Grip { X = ray.X + ray.Dx * 10, Y = ray.Y + ray.Dy * 10, Kind = "dir" });
                return output;
            case CircleEntity c:
                output.Add(new Grip { X = c.Cx, Y = c.Cy, Kind = "mid" });
                output.Add(new Grip { X = c.Cx + c.R, Y = c.Cy, Kind = "rad" });
                output.Add(new Grip { X = c.Cx, Y = c.Cy + c.R, Kind = "rad" });
                output.Add(new Grip { X = c.Cx - c.R, Y = c.Cy, Kind = "rad" });
                output.Add(new Grip { X = c.Cx, Y = c.Cy - c.R, Kind = "rad" });
                return output;
            case ArcEntity a:
            {
                var mid = a.Start + Norm(a.End - a.Start) / 2;
                output.Add(new Grip { X = a.Cx + a.R * Math.Cos(a.Start), Y = a.Cy + a.R * Math.Sin(a.Start) });
                output.Add(new Grip { X = a.Cx + a.R * Math.Cos(mid), Y = a.Cy + a.R * Math.Sin(mid), Kind = "rad" });
                output.Add(new Grip { X = a.Cx + a.R * Math.Cos(a.End), Y = a.Cy + a.R * Math.Sin(a.End) });
                output.Add(new Grip { X = a.Cx, Y = a.Cy, Kind = "mid" });
                return output;
            }
            case EllipseEntity e:
            {
                var nx = -e.My * e.Ratio;
                var ny = e.Mx * e.Ratio;
                output.Add(new Grip { X = e.Cx, Y = e.Cy, Kind = "mid" });
                output.Add(new Grip { X = e.Cx + e.Mx, Y = e.Cy + e.My, Kind = "axis" });
                output.Add(new Grip { X = e.Cx - e.Mx, Y = e.Cy - e.My, Kind = "axis" });
                output.Add(new Grip { X = e.Cx + nx, Y = e.Cy + ny, Kind = "minor" });
                output.Add(new Grip { X = e.Cx - nx, Y = e.Cy - ny, Kind = "minor" });
                // An elliptical arc's ends (grips 5 and 6).
                if (!Ellipse.IsFull(e))
                {
                    var s = Ellipse.Point(e, e.Start);
                    var t = Ellipse.Point(e, e.End);
                    output.Add(new Grip { X = s.X, Y = s.Y });
                    output.Add(new Grip { X = t.X, Y = t.Y });
                }
                return output;
            }
            case PolylineEntity p:
            {
                var pts = p.Pts;
                var n = pts.Count / 3;
                for (var i = 0; i < n; i++) output.Add(new Grip { X = pts[i * 3], Y = pts[i * 3 + 1], V = i });
                var segs = p.Closed ? n : n - 1;
                for (var i = 0; i < segs; i++)
                {
                    var j = (i + 1) % n;
                    var b = pts[i * 3 + 2];
                    var mx = (pts[i * 3] + pts[j * 3]) / 2;
                    var my = (pts[i * 3 + 1] + pts[j * 3 + 1]) / 2;
                    if (b != 0)
                    {
                        var dx = pts[j * 3] - pts[i * 3];
                        var dy = pts[j * 3 + 1] - pts[i * 3 + 1];
                        // Sagitta offset to the arc midpoint.
                        mx += dy * b / 2;
                        my -= dx * b / 2;
                    }
                    output.Add(new Grip { X = mx, Y = my, Kind = "seg", S = i });
                }
                return output;
            }
            case SplineEntity s:
            {
                var src = s.Fit.Count >= 4 ? s.Fit : s.Ctrl;
                for (var i = 0; i + 1 < src.Count; i += 2) output.Add(new Grip { X = src[i], Y = src[i + 1], V = i / 2 });
                return output;
            }
            case PointEntity pt:
                output.Add(new Grip { X = pt.X, Y = pt.Y });
                return output;
            case TextEntity t:
                output.Add(new Grip { X = t.X, Y = t.Y });
                return output;
            case MTextEntity mt:
                output.Add(new Grip { X = mt.X, Y = mt.Y });
                return output;
            case InsertEntity ins:
                output.Add(new Grip { X = ins.X, Y = ins.Y });
                return output;
            case LeaderEntity ld:
                for (var i = 0; i + 1 < ld.Pts.Count; i += 2) output.Add(new Grip { X = ld.Pts[i], Y = ld.Pts[i + 1], V = i / 2 });
                return output;
            case DimensionEntity dim:
                output.Add(new Grip { X = dim.X1, Y = dim.Y1 });
                output.Add(new Grip { X = dim.X2, Y = dim.Y2 });
                output.Add(new Grip { X = dim.Lx, Y = dim.Ly, Kind = "loc" });
                if (dim.DimType == "angular") output.Add(new Grip { X = dim.X3, Y = dim.Y3 });
                return output;
            case HatchEntity h:
                if (h.Loops.Count == 1 && h.Loops[0].Count <= 3 * 64)
                {
                    var loop = h.Loops[0];
                    for (var i = 0; i + 1 < loop.Count; i += 3) output.Add(new Grip { X = loop[i], Y = loop[i + 1], V = i / 3 });
                }
                return output;
            default:
                return output;
        }
    }

    private static T WithProps<T>(T e, Entity src) where T : Entity
    {
        src.CopyPropsTo(e);
        e.Id = src.Id;
        return e;
    }

    /// <summary>Entity after moving grip `i` to (x, y).</summary>
    public static Entity ApplyGrip(Entity ent, int i, double x, double y)
    {
        var grips = GripsOf(ent);
        if (i < 0 || i >= grips.Count) return ent;
        var g = grips[i];
        var dx = x - g.X;
        var dy = y - g.Y;
        switch (ent)
        {
            case LineEntity l:
                if (i == 0) return WithProps(new LineEntity { X1 = x, Y1 = y, X2 = l.X2, Y2 = l.Y2 }, l);
                if (i == 2) return WithProps(new LineEntity { X1 = l.X1, Y1 = l.Y1, X2 = x, Y2 = y }, l);
                return WithProps(new LineEntity { X1 = l.X1 + dx, Y1 = l.Y1 + dy, X2 = l.X2 + dx, Y2 = l.Y2 + dy }, l);
            case XLineEntity xl:
                if (i == 0) return WithProps(new XLineEntity { X = x, Y = y, Dx = xl.Dx, Dy = xl.Dy }, xl);
                else
                {
                    var len = Math.Sqrt((x - xl.X) * (x - xl.X) + (y - xl.Y) * (y - xl.Y));
                    if (len < 1e-12) return ent;
                    return WithProps(new XLineEntity { X = xl.X, Y = xl.Y, Dx = (x - xl.X) / len, Dy = (y - xl.Y) / len }, xl);
                }
            case RayEntity r:
                if (i == 0) return WithProps(new RayEntity { X = x, Y = y, Dx = r.Dx, Dy = r.Dy }, r);
                else
                {
                    var len = Math.Sqrt((x - r.X) * (x - r.X) + (y - r.Y) * (y - r.Y));
                    if (len < 1e-12) return ent;
                    return WithProps(new RayEntity { X = r.X, Y = r.Y, Dx = (x - r.X) / len, Dy = (y - r.Y) / len }, r);
                }
            case CircleEntity c:
                if (i == 0) return WithProps(new CircleEntity { Cx = x, Cy = y, R = c.R }, c);
                return WithProps(new CircleEntity
                {
                    Cx = c.Cx, Cy = c.Cy,
                    R = Math.Max(1e-9, Math.Sqrt((x - c.Cx) * (x - c.Cx) + (y - c.Cy) * (y - c.Cy))),
                }, c);
            case ArcEntity a:
            {
                if (i == 3) return WithProps(new ArcEntity { Cx = x, Cy = y, R = a.R, Start = a.Start, End = a.End }, a);
                if (i == 1) return WithProps(new ArcEntity
                {
                    Cx = a.Cx, Cy = a.Cy,
                    R = Math.Max(1e-9, Math.Sqrt((x - a.Cx) * (x - a.Cx) + (y - a.Cy) * (y - a.Cy))),
                    Start = a.Start, End = a.End,
                }, a);
                // Moving an end keeps the other end and the arc's middle point: recompute through 3 points.
                var a0 = i == 0 ? new Pt(x, y) : new Pt(grips[0].X, grips[0].Y);
                var b = new Pt(grips[1].X, grips[1].Y);
                var c2 = i == 2 ? new Pt(x, y) : new Pt(grips[2].X, grips[2].Y);
                var arc = ArcThrough(a0, b, c2);
                if (arc == null) return ent;
                var (cx, cy, r, start, end) = arc.Value;
                return WithProps(new ArcEntity { Cx = cx, Cy = cy, R = r, Start = start, End = end }, a);
            }
            case EllipseEntity e:
            {
                if (i == 0) return WithProps(new EllipseEntity { Cx = x, Cy = y, Mx = e.Mx, My = e.My, Ratio = e.Ratio, Start = e.Start, End = e.End }, e);
                if (i >= 5)
                {
                    // Move an end along the ellipse; it may not land on the other end (that reads as closed).
                    var t = Ellipse.ParamOf(e, x, y);
                    var gap = Norm(t - (i == 5 ? e.End : e.Start));
                    if (gap < 1e-6 || gap > Tau - 1e-6) return ent;
                    return WithProps(new EllipseEntity
                    {
                        Cx = e.Cx, Cy = e.Cy, Mx = e.Mx, My = e.My, Ratio = e.Ratio,
                        Start = i == 5 ? t : e.Start, End = i == 5 ? e.End : t,
                    }, e);
                }
                var vx = x - e.Cx;
                var vy = y - e.Cy;
                var major = Math.Sqrt(e.Mx * e.Mx + e.My * e.My);
                if (i == 1 || i == 2)
                {
                    var len = Math.Sqrt(vx * vx + vy * vy);
                    if (len < 1e-12) return ent;
                    var s = i == 1 ? 1 : -1;
                    var minor = major * e.Ratio;
                    // Keep the minor radius; swap axes if the new major gets shorter.
                    if (len >= minor)
                        return WithProps(new EllipseEntity
                        {
                            Cx = e.Cx, Cy = e.Cy, Mx = s * vx, My = s * vy, Ratio = minor / len,
                            Start = e.Start, End = e.End,
                        }, e);
                    var ux = -vy / len;
                    var uy = vx / len;
                    // Either end gives the same new major axis (s undoes the sign of v), so the same shift.
                    var swap = ShiftParams(e, -Math.PI / 2);
                    return WithProps(new EllipseEntity
                    {
                        Cx = e.Cx, Cy = e.Cy, Mx = ux * minor * s, My = uy * minor * s, Ratio = len / minor,
                        Start = swap?.Start ?? e.Start, End = swap?.End ?? e.End,
                    }, e);
                }
                else
                {
                    var ux = e.Mx / major;
                    var uy = e.My / major;
                    var d = Math.Abs(-uy * vx + ux * vy);
                    if (d < 1e-12) return ent;
                    if (d <= major)
                        return WithProps(new EllipseEntity
                        {
                            Cx = e.Cx, Cy = e.Cy, Mx = e.Mx, My = e.My, Ratio = d / major,
                            Start = e.Start, End = e.End,
                        }, e);
                    var swap = ShiftParams(e, -Math.PI / 2);
                    return WithProps(new EllipseEntity
                    {
                        Cx = e.Cx, Cy = e.Cy, Mx = -uy * d, My = ux * d, Ratio = major / d,
                        Start = swap?.Start ?? e.Start, End = swap?.End ?? e.End,
                    }, e);
                }
            }
            case PolylineEntity p:
            {
                var pts = new List<double>(p.Pts);
                var n = pts.Count / 3;
                if (g.V is { } v)
                {
                    pts[v * 3] = x;
                    pts[v * 3 + 1] = y;
                    return WithProps(new PolylineEntity { Pts = pts, Closed = p.Closed, Width = p.Width }, p);
                }
                var s = g.S!.Value;
                var j = (s + 1) % n;
                if (pts[s * 3 + 2] != 0)
                {
                    // Arc segment midpoint: keep ends, pass through the new point.
                    var b = BulgeThrough(pts[s * 3], pts[s * 3 + 1], x, y, pts[j * 3], pts[j * 3 + 1]);
                    if (b is { } bb) pts[s * 3 + 2] = bb;
                    return WithProps(new PolylineEntity { Pts = pts, Closed = p.Closed, Width = p.Width }, p);
                }
                pts[s * 3] += dx;
                pts[s * 3 + 1] += dy;
                pts[j * 3] += dx;
                pts[j * 3 + 1] += dy;
                return WithProps(new PolylineEntity { Pts = pts, Closed = p.Closed, Width = p.Width }, p);
            }
            case SplineEntity sp:
            {
                if (sp.Fit.Count >= 4)
                {
                    var fit = new List<double>(sp.Fit);
                    fit[g.V!.Value * 2] = x;
                    fit[g.V!.Value * 2 + 1] = y;
                    // No curve when every fit point would coincide: leave it as it was.
                    var geom = Spline.Refit(sp, fit);
                    if (geom == null) return ent;
                    return WithProps(new SplineEntity
                    {
                        Degree = geom.Degree, Ctrl = geom.Ctrl, Knots = geom.Knots, Fit = fit, Closed = sp.Closed,
                    }, sp);
                }
                var ctrl = new List<double>(sp.Ctrl);
                ctrl[g.V!.Value * 2] = x;
                ctrl[g.V!.Value * 2 + 1] = y;
                // Keep the knots (as imported splines have): moving one control point
                // then changes the curve only near it.
                if (sp.Knots.Count == (ctrl.Count >> 1) + sp.Degree + 1)
                    return WithProps(new SplineEntity { Degree = sp.Degree, Ctrl = ctrl, Knots = sp.Knots, Fit = [], Closed = sp.Closed }, sp);
                var g2 = Spline.FromControlPoints(ctrl, sp.Degree);
                return WithProps(new SplineEntity { Degree = g2.Degree, Ctrl = g2.Ctrl, Knots = g2.Knots, Fit = [], Closed = sp.Closed }, sp);
            }
            case PointEntity pe:
                return WithProps(new PointEntity { X = x, Y = y }, pe);
            case TextEntity te:
                return WithProps(new TextEntity
                {
                    X = x, Y = y, H = te.H, Rot = te.Rot, Value = te.Value, Style = te.Style,
                    Halign = te.Halign, Valign = te.Valign, WidthFactor = te.WidthFactor, Oblique = te.Oblique,
                }, te);
            case MTextEntity me:
                return WithProps(new MTextEntity
                {
                    X = x, Y = y, H = me.H, Rot = me.Rot, Value = me.Value, Style = me.Style,
                    Width = me.Width, Attach = me.Attach, LineSpacing = me.LineSpacing,
                }, me);
            case InsertEntity ie:
                return WithProps(new InsertEntity { Name = ie.Name, X = x, Y = y, Sx = ie.Sx, Sy = ie.Sy, Rot = ie.Rot }, ie);
            case LeaderEntity le:
            {
                var pts = new List<double>(le.Pts);
                pts[g.V!.Value * 2] = x;
                pts[g.V!.Value * 2 + 1] = y;
                return WithProps(new LeaderEntity { Pts = pts, Text = le.Text, H = le.H, Style = le.Style }, le);
            }
            case DimensionEntity de:
            {
                var next = (DimensionEntity)de.Clone();
                if (i == 0) { next.X1 = x; next.Y1 = y; }
                else if (i == 1) { next.X2 = x; next.Y2 = y; }
                else if (i == 2) { next.Lx = x; next.Ly = y; }
                else { next.X3 = x; next.Y3 = y; }
                return next;
            }
            case HatchEntity he:
            {
                var loops = he.Loops.Select(l => new List<double>(l)).ToList();
                loops[0][g.V!.Value * 3] = x;
                loops[0][g.V!.Value * 3 + 1] = y;
                return WithProps(new HatchEntity
                {
                    Loops = loops, Pattern = he.Pattern, Scale = he.Scale, Angle = he.Angle, Families = he.Families, Mirror = he.Mirror,
                }, he);
            }
            default:
                return ent;
        }
    }

    /// <summary>
    /// When the major axis turns by 90 degrees the parameter frame turns with
    /// it; shift an elliptical arc's start and end so the arc stays in place.
    /// </summary>
    private static (double Start, double End)? ShiftParams(EllipseEntity e, double by)
    {
        var full = Math.Abs(Norm(e.End - e.Start)) < 1e-9 || Math.Abs(e.End - e.Start - Tau) < 1e-9;
        return full ? null : (Norm(e.Start + by), Norm(e.End + by));
    }

    private static (double Cx, double Cy, double R, double Start, double End)? ArcThrough(Pt a, Pt b, Pt c)
    {
        var d = 2 * (a.X * (b.Y - c.Y) + b.X * (c.Y - a.Y) + c.X * (a.Y - b.Y));
        if (Math.Abs(d) < 1e-12) return null;
        var a2 = a.X * a.X + a.Y * a.Y;
        var b2 = b.X * b.X + b.Y * b.Y;
        var c2 = c.X * c.X + c.Y * c.Y;
        var cx = (a2 * (b.Y - c.Y) + b2 * (c.Y - a.Y) + c2 * (a.Y - b.Y)) / d;
        var cy = (a2 * (c.X - b.X) + b2 * (a.X - c.X) + c2 * (b.X - a.X)) / d;
        var r = Math.Sqrt((a.X - cx) * (a.X - cx) + (a.Y - cy) * (a.Y - cy));
        var s = Math.Atan2(a.Y - cy, a.X - cx);
        var e = Math.Atan2(c.Y - cy, c.X - cx);
        var m = Math.Atan2(b.Y - cy, b.X - cx);
        // Keep the orientation that passes through b.
        if (Norm(m - s) > Norm(e - s)) (s, e) = (e, s);
        return (cx, cy, r, Norm(s), Norm(e));
    }

    /// <summary>Bulge of the arc from (x1, y1) to (x2, y2) through (mx, my).</summary>
    private static double? BulgeThrough(double x1, double y1, double mx, double my, double x2, double y2)
    {
        var arc = ArcThrough(new Pt(x1, y1), new Pt(mx, my), new Pt(x2, y2));
        if (arc == null) return 0;
        var (cx, cy, _, _, _) = arc.Value;
        // The through point decides which of the two arcs (and so the sweep sign).
        var a0 = Math.Atan2(y1 - cy, x1 - cx);
        var a1 = Math.Atan2(y2 - cy, x2 - cx);
        var am = Math.Atan2(my - cy, mx - cx);
        var ccw = Norm(am - a0) < Norm(a1 - a0);
        var sweep = ccw ? Norm(a1 - a0) : -Norm(a0 - a1);
        return Math.Tan(sweep / 4);
    }
}
