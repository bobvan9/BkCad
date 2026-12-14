// Ported from reference/everything/src/cad/src/core/geom/transform.js (AGPL-3.0-only).
//
// 2D affine transforms. A matrix maps (x, y) to
//   x' = A * x + C * y + E
//   y' = B * x + D * y + F
// and is compatible with the reference's [a, b, c, d, e, f] lists.

using BkCad.Core;

namespace BkCad.Geometry;

public readonly record struct Matrix2D(double A, double B, double C, double D, double E, double F)
{
    public static readonly Matrix2D Identity = new(1, 0, 0, 1, 0, 0);

    public static Matrix2D Translate(double dx, double dy) => new(1, 0, 0, 1, dx, dy);

    /// <summary>Rotation by angle (radians, CCW) about (cx, cy).</summary>
    public static Matrix2D Rotate(double angle, double cx = 0, double cy = 0)
    {
        var c = Math.Cos(angle);
        var s = Math.Sin(angle);
        return new Matrix2D(c, s, -s, c, cx - c * cx + s * cy, cy - s * cx - c * cy);
    }

    /// <summary>Scale by s (and sy, default s) about (cx, cy).</summary>
    public static Matrix2D Scale(double s, double cx = 0, double cy = 0, double? sy = null)
    {
        var s2 = sy ?? s;
        return new Matrix2D(s, 0, 0, s2, cx - s * cx, cy - s2 * cy);
    }

    /// <summary>Reflection across the line through (x1, y1) and (x2, y2).</summary>
    public static Matrix2D Mirror(double x1, double y1, double x2, double y2)
    {
        var l = Math.Sqrt(Vec.Dist2(x1, y1, x2, y2));
        if (!(l > 0)) return Identity;
        var ux = (x2 - x1) / l;
        var uy = (y2 - y1) / l;
        var a = 2 * ux * ux - 1;
        var b = 2 * ux * uy;
        var d = 2 * uy * uy - 1;
        return new Matrix2D(a, b, b, d, x1 - (a * x1 + b * y1), y1 - (b * x1 + d * y1));
    }

    /// <summary>Product m1 * m2: applies m2 first, then m1.</summary>
    public static Matrix2D Multiply(Matrix2D m1, Matrix2D m2) => new(
        m1.A * m2.A + m1.C * m2.B,
        m1.B * m2.A + m1.D * m2.B,
        m1.A * m2.C + m1.C * m2.D,
        m1.B * m2.C + m1.D * m2.D,
        m1.A * m2.E + m1.C * m2.F + m1.E,
        m1.B * m2.E + m1.D * m2.F + m1.F);

    /// <summary>Inverse matrix, or null when singular.</summary>
    public Matrix2D? Invert()
    {
        var det = A * D - B * C;
        if (!(Math.Abs(det) > 1e-300) || !double.IsFinite(det)) return null;
        return new Matrix2D(D / det, -B / det, -C / det, A / det, (C * F - D * E) / det, (B * E - A * F) / det);
    }

    /// <summary>Apply m to a point.</summary>
    public Pt Apply(double x, double y) => new(A * x + C * y + E, B * x + D * y + F);
    public Pt Apply(Pt p) => Apply(p.X, p.Y);

    /// <summary>Apply m to a flat point list with the given stride (copies other values).</summary>
    public List<double> ApplyFlat(IReadOnlyList<double> pts, int stride = 2)
    {
        var output = new List<double>(pts);
        for (var i = 0; i + 1 < output.Count; i += stride)
        {
            var x = pts[i];
            var y = pts[i + 1];
            output[i] = A * x + C * y + E;
            output[i + 1] = B * x + D * y + F;
        }
        return output;
    }

    public double Determinant => A * D - B * C;

    /// <summary>True when m is a rotation / uniform scale / reflection (plus translation).</summary>
    public bool IsSimilarity
    {
        get
        {
            var s = Math.Max(Math.Max(Math.Abs(A), Math.Abs(B)), Math.Max(Math.Abs(C), Math.Abs(D)));
            if (s == 0) s = 1;
            var t = 1e-10 * s;
            return (Math.Abs(A - D) <= t && Math.Abs(B + C) <= t) || (Math.Abs(A + D) <= t && Math.Abs(B - C) <= t);
        }
    }

    /// <summary>Uniform scale factor of the linear part (sqrt |det|).</summary>
    public double ScaleFactor => Math.Sqrt(Math.Abs(Determinant));

    /// <summary>Angle of the direction at angle `ang` after the linear part of m.</summary>
    public double MapAngle(double ang)
    {
        var c = Math.Cos(ang);
        var s = Math.Sin(ang);
        return Math.Atan2(B * c + D * s, A * c + C * s);
    }
}

/// <summary>Ellipse geometry fields in canonical form.</summary>
public sealed record EllipseGeom(double Cx, double Cy, double Mx, double My, double Ratio, double Start, double End);

public static class Transform
{
    /// <summary>
    /// Transform an ellipse given by centre, conjugate semi-diameters M and N
    /// and a parameter range. Returns ellipse geometry fields in canonical form.
    /// </summary>
    public static EllipseGeom TransformEllipseGeom(
        double cx, double cy, double mx0, double my0, double nx0, double ny0,
        double start, double end, bool full, Matrix2D m)
    {
        var c = m.Apply(cx, cy);
        var mx = m.A * mx0 + m.C * my0;
        var my = m.B * mx0 + m.D * my0;
        var nx = m.A * nx0 + m.C * ny0;
        var ny = m.B * nx0 + m.D * ny0;
        var shift = 0.5 * Math.Atan2(2 * (mx * nx + my * ny), mx * mx + my * my - (nx * nx + ny * ny));
        var cs = Math.Cos(shift);
        var sn = Math.Sin(shift);
        var ax = mx * cs + nx * sn;
        var ay = my * cs + ny * sn;
        var bx = -mx * sn + nx * cs;
        var by = -my * sn + ny * cs;
        if (Math.Sqrt(bx * bx + by * by) > Math.Sqrt(ax * ax + ay * ay))
        {
            var tx = ax;
            var ty = ay;
            ax = bx;
            ay = by;
            bx = -tx;
            by = -ty;
            shift += Vec.HalfPi;
        }
        var la = Math.Sqrt(ax * ax + ay * ay);
        var lb = Math.Sqrt(bx * bx + by * by);
        var ratio = la > 0 ? Math.Min(1, lb / la) : 1;
        var orient = ax * by - ay * bx;
        double s0, s1;
        if (full)
        {
            s0 = 0;
            s1 = Vec.TwoPi;
        }
        else if (orient >= 0)
        {
            s0 = Vec.NormAngle(start - shift);
            s1 = Vec.NormAngle(end - shift);
        }
        else
        {
            s0 = Vec.NormAngle(shift - end);
            s1 = Vec.NormAngle(shift - start);
        }
        return new EllipseGeom(c.X, c.Y, ax, ay, ratio, s0, s1);
    }

    // A vertical flip mirrors the band between the baseline and the cap height,
    // which 'baseline' and 'top' text hang from ('bottom' is moved to its baseline).
    private static string VFlip(string v) => v switch
    {
        "baseline" => "top",
        "bottom" => "top",
        "top" => "baseline",
        _ => v,
    };

    private static string HFlip(string v) => v switch
    {
        "left" => "right",
        "right" => "left",
        _ => v,
    };

    private static char RowFlip(char v) => v switch { 't' => 'b', 'b' => 't', _ => v };
    private static char ColFlip(char v) => v switch { 'l' => 'r', 'r' => 'l', _ => v };

    /// <summary>
    /// Text frame after a transform: rotation, height scale, width scale and
    /// how the alignment must flip so mirrored text stays readable.
    /// </summary>
    private static (double Rot, double Hs, double Ws, bool FlipH, bool FlipV) TextFrame(Matrix2D m, double rot)
    {
        var c = Math.Cos(rot);
        var s = Math.Sin(rot);
        var ux = m.A * c + m.C * s;
        var uy = m.B * c + m.D * s;
        var vx = -m.A * s + m.C * c;
        var vy = -m.B * s + m.D * c;
        var lu = Math.Sqrt(ux * ux + uy * uy);
        if (lu == 0) lu = 1;
        var perp = Math.Abs(ux * vy - uy * vx) / lu;
        var det = m.Determinant;
        var r = Math.Atan2(uy, ux);
        var flipH = false;
        var flipV = false;
        if (det < 0)
        {
            // Mirrored: either reverse the baseline (flip horizontally) or keep
            // it and flip the box to the other side of the baseline, whichever
            // keeps the reading direction closest to the original.
            if (ux * c + uy * s < -1e-12)
            {
                r += Math.PI;
                flipH = true;
            }
            else flipV = true;
        }
        return (Vec.NormAngle(r), perp, lu / (perp != 0 ? perp : 1), flipH, flipV);
    }

    /// <summary>Transform a stride-3 bulged list; non-similar maps flatten arc segments.</summary>
    private static List<double> TransformBulgeList(Matrix2D m, IReadOnlyList<double> pts, bool closed, bool similar, bool mirrored)
    {
        var n = pts.Count / 3;
        if (similar)
        {
            var output = m.ApplyFlat(pts, 3);
            if (mirrored)
                for (var i = 2; i < output.Count; i += 3)
                    output[i] = output[i] == 0 ? 0 : -output[i];
            return output;
        }
        var result = new List<double>();
        var segs = closed ? n : n - 1;
        for (var i = 0; i < n; i++)
        {
            int a = i * 3;
            var p = m.Apply(pts[a], pts[a + 1]);
            result.Add(p.X);
            result.Add(p.Y);
            result.Add(0);
            if (i >= segs) continue;
            var b = (i + 1) % n * 3;
            var arc = Bulge.ArcFromBulge(pts[a], pts[a + 1], pts[b], pts[b + 1], pts[a + 2]);
            if (arc is not { } ra) continue;
            var k = Tessellate.ArcSegments(ra.R, ra.Sweep, ra.R * 1e-4);
            for (var j = 1; j < k; j++)
            {
                var ang = ra.A0 + ra.Sweep * j / k;
                var q = m.Apply(ra.Cx + ra.R * Math.Cos(ang), ra.Cy + ra.R * Math.Sin(ang));
                result.Add(q.X);
                result.Add(q.Y);
                result.Add(0);
            }
        }
        return result;
    }

    /// <summary>
    /// Transformed copy of an entity (the input is not modified; the id is
    /// kept). Circles and arcs become ellipses under non-uniform scaling;
    /// polyline and hatch arcs are flattened to chords in that case.
    /// </summary>
    public static Entity TransformEntity(Entity ent, Matrix2D m)
    {
        var det = m.Determinant;
        var mirrored = det < 0;
        var similar = m.IsSimilarity;
        var sf = Math.Sqrt(Math.Abs(det));
        switch (ent)
        {
            case LineEntity l0:
            {
                var l = (LineEntity)l0.Clone();
                var p = m.Apply(l.X1, l.Y1);
                var q = m.Apply(l.X2, l.Y2);
                l.X1 = p.X;
                l.Y1 = p.Y;
                l.X2 = q.X;
                l.Y2 = q.Y;
                return l;
            }
            case XLineEntity x0:
            {
                var x = (XLineEntity)x0.Clone();
                var p = m.Apply(x.X, x.Y);
                var dx = m.A * x.Dx + m.C * x.Dy;
                var dy = m.B * x.Dx + m.D * x.Dy;
                var len = Math.Sqrt(dx * dx + dy * dy);
                if (len == 0) len = 1;
                x.X = p.X;
                x.Y = p.Y;
                x.Dx = dx / len;
                x.Dy = dy / len;
                return x;
            }
            case RayEntity r0:
            {
                var r = (RayEntity)r0.Clone();
                var p = m.Apply(r.X, r.Y);
                var dx = m.A * r.Dx + m.C * r.Dy;
                var dy = m.B * r.Dx + m.D * r.Dy;
                var len = Math.Sqrt(dx * dx + dy * dy);
                if (len == 0) len = 1;
                r.X = p.X;
                r.Y = p.Y;
                r.Dx = dx / len;
                r.Dy = dy / len;
                return r;
            }
            case CircleEntity c:
            {
                if (similar)
                {
                    var e = (CircleEntity)c.Clone();
                    var p = m.Apply(e.Cx, e.Cy);
                    e.Cx = p.X;
                    e.Cy = p.Y;
                    e.R = c.R * sf;
                    return e;
                }
                var g = TransformEllipseGeom(c.Cx, c.Cy, c.R, 0, 0, c.R, 0, Vec.TwoPi, true, m);
                return c.CopyPropsTo(new EllipseEntity
                {
                    Cx = g.Cx, Cy = g.Cy, Mx = g.Mx, My = g.My, Ratio = g.Ratio, Start = g.Start, End = g.End,
                });
            }
            case ArcEntity a0:
            {
                if (similar)
                {
                    var a = (ArcEntity)a0.Clone();
                    var p = m.Apply(a.Cx, a.Cy);
                    a.Cx = p.X;
                    a.Cy = p.Y;
                    a.R = a0.R * sf;
                    var s = Vec.NormAngle(m.MapAngle(a0.Start));
                    var e = Vec.NormAngle(m.MapAngle(a0.End));
                    a.Start = mirrored ? e : s;
                    a.End = mirrored ? s : e;
                    return a;
                }
                var sw = Vec.CcwSweep(a0.Start, a0.End);
                // An arc of a full turn (equal angles) becomes a full ellipse; as
                // an arc its mapped end would round to a hair past its start.
                var g = TransformEllipseGeom(a0.Cx, a0.Cy, a0.R, 0, 0, a0.R, a0.Start, a0.Start + sw, sw >= Vec.TwoPi, m);
                return a0.CopyPropsTo(new EllipseEntity
                {
                    Cx = g.Cx, Cy = g.Cy, Mx = g.Mx, My = g.My, Ratio = g.Ratio, Start = g.Start, End = g.End,
                });
            }
            case EllipseEntity el:
            {
                var r = el.Ratio;
                var g = TransformEllipseGeom(el.Cx, el.Cy, el.Mx, el.My, -r * el.My, r * el.Mx, el.Start, el.End, Ellipse.IsFull(el), m);
                var e = (EllipseEntity)el.Clone();
                e.Cx = g.Cx;
                e.Cy = g.Cy;
                e.Mx = g.Mx;
                e.My = g.My;
                e.Ratio = g.Ratio;
                e.Start = g.Start;
                e.End = g.End;
                return e;
            }
            case PolylineEntity p0:
            {
                var p = (PolylineEntity)p0.Clone();
                p.Pts = TransformBulgeList(m, p0.Pts, p0.Closed, similar, mirrored);
                if (p0.Width != 0) p.Width = p0.Width * sf;
                return p;
            }
            case SplineEntity s0:
            {
                var s = (SplineEntity)s0.Clone();
                s.Ctrl = m.ApplyFlat(s0.Ctrl, 2);
                if (s0.Fit.Count > 0) s.Fit = m.ApplyFlat(s0.Fit, 2);
                s.Knots = new List<double>(s0.Knots);
                return s;
            }
            case PointEntity pt0:
            {
                var pt = (PointEntity)pt0.Clone();
                var p = m.Apply(pt.X, pt.Y);
                pt.X = p.X;
                pt.Y = p.Y;
                return pt;
            }
            case TextEntity t0:
            {
                var t = (TextEntity)t0.Clone();
                var f = TextFrame(m, t0.Rot);
                var ax = t0.X;
                var ay = t0.Y;
                if (f.FlipV && t0.Valign == "bottom")
                {
                    var rot = t0.Rot;
                    ax += Math.Sin(rot) * TextFont.Descender * t0.H;
                    ay -= Math.Cos(rot) * TextFont.Descender * t0.H;
                }
                var p = m.Apply(ax, ay);
                t.X = p.X;
                t.Y = p.Y;
                t.Rot = f.Rot;
                t.H = t0.H * f.Hs;
                if (!similar) t.WidthFactor = t0.WidthFactor * f.Ws;
                if (f.FlipH) t.Halign = HFlip(t0.Halign);
                if (f.FlipV) t.Valign = VFlip(t0.Valign);
                return t;
            }
            case MTextEntity mt0:
            {
                var mt = (MTextEntity)mt0.Clone();
                var p = m.Apply(mt0.X, mt0.Y);
                var f = TextFrame(m, mt0.Rot);
                mt.X = p.X;
                mt.Y = p.Y;
                mt.Rot = f.Rot;
                mt.H = mt0.H * f.Hs;
                if (mt0.Width != 0) mt.Width = mt0.Width * f.Hs * f.Ws;
                var att = mt0.Attach is { Length: 2 } s2 ? s2 : "tl";
                var row = att[0];
                var col = att[1];
                if (f.FlipV) row = RowFlip(row);
                if (f.FlipH) col = ColFlip(col);
                mt.Attach = string.Concat(row, col);
                return mt;
            }
            case DimensionEntity d0:
            {
                var d = (DimensionEntity)d0.Clone();
                var p1 = m.Apply(d.X1, d.Y1);
                d.X1 = p1.X; d.Y1 = p1.Y;
                var p2 = m.Apply(d.X2, d.Y2);
                d.X2 = p2.X; d.Y2 = p2.Y;
                var p3 = m.Apply(d.X3, d.Y3);
                d.X3 = p3.X; d.Y3 = p3.Y;
                var pl = m.Apply(d.Lx, d.Ly);
                d.Lx = pl.X; d.Ly = pl.Y;
                if (d.DimType == "angular" && (d.X4 != 0 || d.Y4 != 0))
                {
                    var p4 = m.Apply(d.X4, d.Y4);
                    d.X4 = p4.X;
                    d.Y4 = p4.Y;
                }
                d.Rot = Vec.NormAngle(m.MapAngle(d0.Rot));
                return d;
            }
            case LeaderEntity ld0:
            {
                var ld = (LeaderEntity)ld0.Clone();
                ld.Pts = m.ApplyFlat(ld0.Pts, 2);
                if (ld0.H != 0) ld.H = ld0.H * sf;
                return ld;
            }
            case HatchEntity h0:
            {
                var h = (HatchEntity)h0.Clone();
                h.Loops = h0.Loops.Select(l => TransformBulgeList(m, l, true, similar, mirrored)).ToList();
                h.Angle = Vec.NormAngle(m.MapAngle(h0.Angle));
                if (h0.Scale != 0) h.Scale = h0.Scale * sf;
                // A reflection mirrors the pattern; with the angle mapped as a
                // direction, drawing the pattern reflected (then rotated) gives
                // the mirror image.
                if (mirrored) h.Mirror = !h0.Mirror;
                return h;
            }
            case InsertEntity ins0:
            {
                var ins = (InsertEntity)ins0.Clone();
                var p = m.Apply(ins.X, ins.Y);
                var rot = ins0.Rot;
                var c = Math.Cos(rot);
                var s = Math.Sin(rot);
                // Images of the block's local X and Y axes.
                var ux = m.A * c + m.C * s;
                var uy = m.B * c + m.D * s;
                var vx = -m.A * s + m.C * c;
                var vy = -m.B * s + m.D * c;
                var lu = Math.Sqrt(ux * ux + uy * uy);
                if (lu == 0) lu = 1;
                var r = Math.Atan2(uy, ux);
                var sx = ins0.Sx * lu;
                var sy = ins0.Sy * (ux * vy - uy * vx) / lu;
                if (mirrored)
                {
                    // Express the reflection as a negative X scale.
                    r += Math.PI;
                    sx = -sx;
                    sy = -sy;
                }
                ins.X = p.X;
                ins.Y = p.Y;
                ins.Rot = Vec.NormAngle(r);
                ins.Sx = sx;
                ins.Sy = sy;
                return ins;
            }
            default:
                return ent.Clone();
        }
    }
}
