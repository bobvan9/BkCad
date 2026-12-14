// Ported from reference/everything/src/cad/src/core/dims.js (AGPL-3.0-only).
//
// Dimension and leader geometry. Pure functions that turn a 'dimension' or
// 'leader' entity plus its dimension style into drawing primitives:
//
//   DimGeometry { Lines: {Pts, Closed}, Fills: rings, Text: TextEntity }
//     Text is a 'text'-entity-shaped record for LayoutText (Value may hold
//     the diameter and degree signs).
//
// Style sizes are multiplied by style.Scale. Text height comes from the
// style (TextHeight); the font from style.Font when present, else 'sans'.

using BkCad.Core;

namespace BkCad.Geometry;

/// <summary>One polyline of dimension geometry.</summary>
public sealed class DimLine
{
    public required double[] Pts;
    public bool Closed;
}

/// <summary>Primitives a dimension or leader draws.</summary>
public sealed class DimGeometry
{
    public List<DimLine> Lines = new();
    public List<double[][]> Fills = new();
    public TextEntity? Text;
}

public static class Dims
{
    public const string DiameterSign = "\u2300";

    private static readonly DimStyle Defaults = DimStyle.Default();
    private const double TwoPi = Math.PI * 2;
    private const double Eps = 1e-12;

    /// <summary>
    /// The dimension style an entity draws with (named, else 'Standard', else the
    /// defaults), carrying the font of its text style so text is measured with the
    /// font it is drawn in.
    /// </summary>
    public static DimStyle DimStyleOf(Drawing drawing, string name)
    {
        var ds = drawing.DimStyles.GetValueOrDefault(name)
            ?? drawing.DimStyles.GetValueOrDefault("Standard")
            ?? Defaults;
        var font = drawing.TextStyles.GetValueOrDefault(ds.TextStyle)?.Font;
        if (font == null || font == ds.Font) return ds;
        var clone = ds.Clone();
        clone.Font = font;
        return clone;
    }

    private static DimStyle StyleOf(DimStyle? style) => style ?? Defaults;

    private readonly record struct Sizes(double Asz, double Gap, double Th, double Off, double Ext, double Cm, string Font);

    private static Sizes SizesOf(DimStyle st)
    {
        var k = st.Scale > 0 ? st.Scale : 1;
        return new Sizes(st.ArrowSize * k, st.TextGap * k, st.TextHeight * k, st.ExtOffset * k,
            st.ExtExtend * k, st.CenterMark * k, st.Font ?? "sans");
    }

    private static double Norm2Pi(double a)
    {
        a %= TwoPi;
        return a < 0 ? a + TwoPi : a;
    }

    /// <summary>Rotation in (-PI/2, PI/2] so text along a line reads left to right or bottom to top.</summary>
    private static double Readable(double a)
    {
        a = Norm2Pi(a);
        if (a > Math.PI) a -= TwoPi;
        if (a > Math.PI / 2 + 1e-9) a -= Math.PI;
        else if (a <= -Math.PI / 2 + 1e-9) a += Math.PI;
        return a;
    }

    /// <summary>
    /// Arc of an angular dimension as (Start, Sweep) (radians, counter-clockwise):
    /// the sector between the two rays that contains the location point (Lx, Ly).
    /// </summary>
    public static (double Start, double Sweep) AngularSector(DimensionEntity ent)
    {
        var vx = ent.X3;
        var vy = ent.Y3;
        var a1 = Math.Atan2(ent.Y1 - vy, ent.X1 - vx);
        var a2 = Math.Atan2(ent.Y2 - vy, ent.X2 - vx);
        var s = Norm2Pi(a2 - a1);
        var lx = ent.Lx;
        var ly = ent.Ly;
        if (Math.Sqrt((lx - vx) * (lx - vx) + (ly - vy) * (ly - vy)) > Eps)
        {
            if (Norm2Pi(Math.Atan2(ly - vy, lx - vx) - a1) > s) return (a2, TwoPi - s);
        }
        else if (s > Math.PI) return (a2, TwoPi - s);
        return (a1, s);
    }

    /// <summary>
    /// Measured value: length for linear (projected on the dimension line angle
    /// `Rot`), aligned and ordinate (distance from the datum axis), radius or
    /// diameter, and the swept angle in radians for angular.
    /// </summary>
    public static double MeasureDimension(DimensionEntity ent)
    {
        var dx = ent.X2 - ent.X1;
        var dy = ent.Y2 - ent.Y1;
        switch (ent.DimType)
        {
            case "aligned":
                return Math.Sqrt(dx * dx + dy * dy);
            case "angular":
                return AngularSector(ent).Sweep;
            case "radius":
                return Math.Sqrt(dx * dx + dy * dy);
            case "diameter":
                return 2 * Math.Sqrt(dx * dx + dy * dy);
            case "ordinate":
                return Math.Abs(ent.OrdAxis == "y" ? ent.Y1 : ent.X1);
            default:
            {
                var r = ent.Rot;
                return Math.Abs(dx * Math.Cos(r) + dy * Math.Sin(r));
            }
        }
    }

    /// <summary>
    /// Displayed text. The measured value is formatted with the header's linear
    /// or angular format at the style's precision (trailing zeros per
    /// style.TrailingZeros), decorated as prefix + symbol + value + suffix where
    /// the symbol is 'R' for radius and the diameter sign for diameter. Angles
    /// in degrees get the degree sign. ent.Text '' shows that string; otherwise
    /// every '&lt;&gt;' in ent.Text is replaced by it, and text without '&lt;&gt;' is shown as is.
    /// </summary>
    public static string DimensionText(DimensionEntity ent, DimStyle? style, Header? header)
    {
        var st = StyleOf(style);
        var m = MeasureDimension(ent);
        var trimZeros = !st.TrailingZeros;
        string num;
        if (ent.DimType == "angular")
            num = Units.FormatAngle(m, header?.AngularFormat ?? "deg", st.Precision, true, trimZeros);
        else
            num = Units.FormatLinear(m, header?.LinearFormat ?? "decimal", st.Precision, trimZeros);
        // A style prefix replaces the radius and diameter symbols, as AutoCAD's DIMPOST does.
        var sym = st.Prefix != ""
            ? ""
            : ent.DimType == "radius" ? "R" : ent.DimType == "diameter" ? DiameterSign : "";
        var full = $"{st.Prefix}{sym}{num}{st.Suffix}";
        var t = ent.Text ?? "";
        if (t == "") return full;
        return t.Contains("<>") ? t.Replace("<>", full) : t;
    }

    // -----------------------------------------------------------------------
    // Primitives.

    private static void Seg(DimGeometry output, double x0, double y0, double x1, double y1) =>
        output.Lines.Add(new DimLine { Pts = [x0, y0, x1, y1] });

    /// <summary>Arrowhead with its tip at (x, y) pointing along unit vector (dx, dy).</summary>
    private static void Arrow(DimGeometry output, string type, double x, double y, double dx, double dy, double size)
    {
        if (!(size > 0) || type == "none") return;
        var px = -dy;
        var py = dx;
        if (type == "tick")
        {
            var k = size * 0.5 * Math.Sqrt(0.5);
            var hx = (dx + px) * k;
            var hy = (dy + py) * k;
            Seg(output, x - hx, y - hy, x + hx, y + hy);
            return;
        }
        if (type == "dot")
        {
            var r = size * 0.25;
            var ring = new List<double>();
            for (var i = 0; i < 16; i++)
            {
                var a = i / 16.0 * TwoPi;
                ring.Add(x + r * Math.Cos(a));
                ring.Add(y + r * Math.Sin(a));
            }
            output.Fills.Add([ring.ToArray()]);
            return;
        }
        var w = size / 6;
        var bx = x - dx * size;
        var by = y - dy * size;
        if (type == "open")
        {
            output.Lines.Add(new DimLine { Pts = [bx + px * w, by + py * w, x, y, bx - px * w, by - py * w] });
        }
        else
        {
            output.Fills.Add([[x, y, bx + px * w, by + py * w, bx - px * w, by - py * w]]);
        }
    }

    /// <summary>Extension line from near (px, py) to just past (qx, qy).</summary>
    private static void Extension(DimGeometry output, double px, double py, double qx, double qy, Sizes sz)
    {
        var dx = qx - px;
        var dy = qy - py;
        var l = Math.Sqrt(dx * dx + dy * dy);
        if (l <= sz.Off || l < Eps) return;
        var ex = dx / l;
        var ey = dy / l;
        Seg(output, px + ex * sz.Off, py + ey * sz.Off, qx + ex * sz.Ext, qy + ey * sz.Ext);
    }

    /// <summary>Polyline points of a circular arc from a0 to a1 (radians).</summary>
    private static double[] ArcPts(double cx, double cy, double r, double a0, double a1)
    {
        var sw = a1 - a0;
        var n = Math.Max(2, (int)Math.Ceiling(Math.Abs(sw) * 48 / Math.PI));
        var pts = new double[(n + 1) * 2];
        for (var i = 0; i <= n; i++)
        {
            var a = a0 + sw * i / n;
            pts[i * 2] = cx + r * Math.Cos(a);
            pts[i * 2 + 1] = cy + r * Math.Sin(a);
        }
        return pts;
    }

    private sealed class TextOnLine
    {
        public required TextEntity Rec;
        public required double Along;
        public required double Across;
        public required double Nx;
        public required double Ny;
    }

    /// <summary>
    /// Text record centred on (px, py) for a line with unit direction (tx, ty).
    /// The normal (nx, ny) points to the side text goes on: the preferred
    /// direction (rx, ry) when given, else the text's upper side (ties go left).
    /// along / across are the half extents of the text box along the line and
    /// along that normal.
    /// </summary>
    private static TextOnLine TextOnLineOf(string value, double px, double py, double tx, double ty, Sizes sz, DimStyle st, double? rx = null, double? ry = null)
    {
        var w = TextLayout.MeasureText(value, sz.Th, 1, sz.Font);
        var rot = st.TextAlign == "horizontal" ? 0 : Readable(Math.Atan2(ty, tx));
        var c = Math.Cos(rot);
        var s = Math.Sin(rot);
        var nx = -ty;
        var ny = tx;
        var dp = nx * (rx ?? -s) + ny * (ry ?? c);
        if (dp < -1e-9 || (Math.Abs(dp) <= 1e-9 && nx > 0))
        {
            nx = -nx;
            ny = -ny;
        }
        var hw = w / 2;
        var hh = sz.Th / 2;
        return new TextOnLine
        {
            Rec = new TextEntity { X = px, Y = py, H = sz.Th, Rot = rot, Value = value, Halign = "center", Valign = "middle" },
            Along = Math.Abs(hw * (c * tx + s * ty)) + Math.Abs(hh * (c * ty - s * tx)),
            Across = Math.Abs(hw * (c * nx + s * ny)) + Math.Abs(hh * (c * ny - s * nx)),
            Nx = nx,
            Ny = ny,
        };
    }

    /// <summary>Move a text record to the normal side of its line, clear of it by the text gap.</summary>
    private static void Lift(TextOnLine t, double gap)
    {
        t.Rec.X += t.Nx * (gap + t.Across);
        t.Rec.Y += t.Ny * (gap + t.Across);
    }

    // -----------------------------------------------------------------------
    // Dimension types.

    /// <summary>Dimension line from A to B with arrows and text; (fx, fy) is the direction when A = B.</summary>
    private static void DimLineEmit(DimGeometry output, double ax, double ay, double bx, double by,
        double fx, double fy, string value, DimStyle st, Sizes sz)
    {
        var len = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
        var tx = len > Eps ? (bx - ax) / len : fx;
        var ty = len > Eps ? (by - ay) / len : fy;
        var (asz, gap) = (sz.Asz, sz.Gap);
        var centered = st.TextPlacement == "centered";
        var mx = (ax + bx) / 2;
        var my = (ay + by) / 2;
        var t = value != "" ? TextOnLineOf(value, mx, my, tx, ty, sz, st) : null;
        var along = t?.Along ?? 0;
        var need = t != null ? 2 * along + 2 * asz + 2 * gap : 2 * asz;
        if (len >= need - 1e-9)
        {
            if (centered && t != null)
            {
                var d = along + gap;
                Seg(output, ax, ay, mx - tx * d, my - ty * d);
                Seg(output, mx + tx * d, my + ty * d, bx, by);
            }
            else Seg(output, ax, ay, bx, by);
            Arrow(output, st.ArrowType, ax, ay, -tx, -ty, asz);
            Arrow(output, st.ArrowType, bx, by, tx, ty, asz);
            if (t != null)
            {
                if (!centered) Lift(t, gap);
                output.Text = t.Rec;
            }
            return;
        }
        // Too tight: arrows outside pointing in, short tails, text past B.
        var tail = 2 * asz;
        var endB = tail;
        if (t != null)
        {
            var d = tail + gap + along;
            t.Rec.X = bx + tx * d;
            t.Rec.Y = by + ty * d;
            if (!centered)
            {
                Lift(t, gap);
                endB = tail + gap + 2 * along;
            }
            output.Text = t.Rec;
        }
        Seg(output, ax - tx * tail, ay - ty * tail, bx + tx * endB, by + ty * endB);
        Arrow(output, st.ArrowType, ax, ay, tx, ty, asz);
        Arrow(output, st.ArrowType, bx, by, -tx, -ty, asz);
    }

    private static void BuildLinear(DimensionEntity ent, DimStyle st, Sizes sz, string value, DimGeometry output)
    {
        var x1 = ent.X1;
        var y1 = ent.Y1;
        var x2 = ent.X2;
        var y2 = ent.Y2;
        double ux, uy;
        if (ent.DimType == "aligned")
        {
            var l = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
            ux = l > Eps ? (x2 - x1) / l : 1;
            uy = l > Eps ? (y2 - y1) / l : 0;
        }
        else
        {
            ux = Math.Cos(ent.Rot);
            uy = Math.Sin(ent.Rot);
        }
        var lx = ent.Lx;
        var ly = ent.Ly;
        var t1 = (x1 - lx) * ux + (y1 - ly) * uy;
        var t2 = (x2 - lx) * ux + (y2 - ly) * uy;
        var ax = lx + ux * t1;
        var ay = ly + uy * t1;
        var bx = lx + ux * t2;
        var by = ly + uy * t2;
        Extension(output, x1, y1, ax, ay, sz);
        Extension(output, x2, y2, bx, by, sz);
        DimLineEmit(output, ax, ay, bx, by, ux, uy, value, st, sz);
    }

    /// <summary>Arrow at an arc end, its body following the chord back along the arc.</summary>
    private static void ArcArrow(DimGeometry output, DimStyle st, double vx, double vy, double r,
        double tipA, double backA, double size)
    {
        var x = vx + r * Math.Cos(tipA);
        var y = vy + r * Math.Sin(tipA);
        var dx = x - (vx + r * Math.Cos(backA));
        var dy = y - (vy + r * Math.Sin(backA));
        var l = Math.Sqrt(dx * dx + dy * dy);
        if (l < Eps) return;
        dx /= l;
        dy /= l;
        Arrow(output, st.ArrowType, x, y, dx, dy, size);
    }

    private static void BuildAngular(DimensionEntity ent, DimStyle st, Sizes sz, string value, DimGeometry output)
    {
        var vx = ent.X3;
        var vy = ent.Y3;
        var (start, sweep) = AngularSector(ent);
        var end = start + sweep;
        var r = Math.Sqrt((ent.Lx - vx) * (ent.Lx - vx) + (ent.Ly - vy) * (ent.Ly - vy));
        if (!(r > Eps))
        {
            r = Math.Max(Math.Sqrt((ent.X1 - vx) * (ent.X1 - vx) + (ent.Y1 - vy) * (ent.Y1 - vy)),
                Math.Sqrt((ent.X2 - vx) * (ent.X2 - vx) + (ent.Y2 - vy) * (ent.Y2 - vy)));
            if (r == 0) r = 1;
        }
        foreach (var (px, py) in new[] { (ent.X1, ent.Y1), (ent.X2, ent.Y2) })
        {
            var d = Math.Sqrt((px - vx) * (px - vx) + (py - vy) * (py - vy));
            if (d > Eps && r > d) Extension(output, px, py, vx + (px - vx) / d * r, vy + (py - vy) / d * r, sz);
        }
        var (asz, gap) = (sz.Asz, sz.Gap);
        var centered = st.TextPlacement == "centered";
        var am = start + sweep / 2;
        var t = value != ""
            ? TextOnLineOf(value, vx + r * Math.Cos(am), vy + r * Math.Sin(am), -Math.Sin(am), Math.Cos(am), sz, st, Math.Cos(am), Math.Sin(am))
            : null;
        var along = t?.Along ?? 0;
        var need = t != null ? 2 * along + 2 * asz + 2 * gap : 2 * asz;
        if (r * sweep >= need - 1e-9)
        {
            if (centered && t != null)
            {
                var da = (along + gap) / r;
                output.Lines.Add(new DimLine { Pts = ArcPts(vx, vy, r, start, am - da) });
                output.Lines.Add(new DimLine { Pts = ArcPts(vx, vy, r, am + da, end) });
            }
            else output.Lines.Add(new DimLine { Pts = ArcPts(vx, vy, r, start, end) });
            var da2 = Math.Min(asz / r, sweep / 2);
            ArcArrow(output, st, vx, vy, r, start, start + da2, asz);
            ArcArrow(output, st, vx, vy, r, end, end - da2, asz);
            if (t != null)
            {
                if (!centered) Lift(t, gap);
                output.Text = t.Rec;
            }
            return;
        }
        // Too tight: arrows outside on tangent tails, text past the end of the arc
        // nearer the location (the counter-clockwise end on a tie), so that a
        // mirrored dimension draws the mirror image.
        output.Lines.Add(new DimLine { Pts = ArcPts(vx, vy, r, start, end) });
        var tail = 2 * asz;
        var lu = ent.Lx - vx;
        var lv = ent.Ly - vy;
        var off = Norm2Pi(Math.Atan2(lv, lu) - start);
        var k = Math.Sqrt(lu * lu + lv * lv) > Eps && off < sweep / 2 - 1e-9 ? 0 : 1;
        // Each end: its point and the tangent pointing away from the arc.
        var ends = new End[2];
        for (var i = 0; i < 2; i++)
        {
            var a = i == 0 ? start : end;
            var sg = i != 0 ? 1 : -1;
            ends[i] = new End
            {
                A = a,
                X = vx + r * Math.Cos(a),
                Y = vy + r * Math.Sin(a),
                Tx = -Math.Sin(a) * sg,
                Ty = Math.Cos(a) * sg,
                Tail = tail,
            };
        }
        if (value != "")
        {
            var e = ends[k];
            var d = tail + gap;
            var t2 = TextOnLineOf(value, e.X, e.Y, e.Tx, e.Ty, sz, st, Math.Cos(e.A), Math.Sin(e.A));
            t2.Rec.X += e.Tx * (d + t2.Along);
            t2.Rec.Y += e.Ty * (d + t2.Along);
            if (!centered)
            {
                Lift(t2, gap);
                e.Tail = d + 2 * t2.Along;
            }
            output.Text = t2.Rec;
        }
        foreach (var e in ends) Seg(output, e.X, e.Y, e.X + e.Tx * e.Tail, e.Y + e.Ty * e.Tail);
        foreach (var e in ends) Arrow(output, st.ArrowType, e.X, e.Y, -e.Tx, -e.Ty, asz);
    }

    private sealed class End
    {
        public double A, X, Y, Tx, Ty, Tail;
    }

    private static void BuildRadial(DimensionEntity ent, DimStyle st, Sizes sz, string value, bool diameter, DimGeometry output)
    {
        var cx = ent.X1;
        var cy = ent.Y1;
        var r = Math.Sqrt((ent.X2 - cx) * (ent.X2 - cx) + (ent.Y2 - cy) * (ent.Y2 - cy));
        var lx = ent.Lx;
        var ly = ent.Ly;
        var dx = lx - cx;
        var dy = ly - cy;
        var dl = Math.Sqrt(dx * dx + dy * dy);
        if (dl < Eps)
        {
            dx = ent.X2 - cx;
            dy = ent.Y2 - cy;
            dl = r;
        }
        if (dl < Eps)
        {
            dx = 1;
            dy = 0;
            dl = 1;
        }
        var ux = dx / dl;
        var uy = dy / dl;
        if (sz.Cm > 0)
        {
            Seg(output, cx - sz.Cm, cy, cx + sz.Cm, cy);
            Seg(output, cx, cy - sz.Cm, cx, cy + sz.Cm);
        }
        var qx = cx + ux * r;
        var qy = cy + uy * r;
        var outside = Math.Sqrt((lx - cx) * (lx - cx) + (ly - cy) * (ly - cy)) > r + 1e-9;
        var sx = diameter ? cx - ux * r : cx;
        var sy = diameter ? cy - uy * r : cy;
        Seg(output, sx, sy, outside ? lx : qx, outside ? ly : qy);
        Arrow(output, st.ArrowType, qx, qy, ux, uy, sz.Asz);
        if (diameter) Arrow(output, st.ArrowType, sx, sy, -ux, -uy, sz.Asz);
        if (value == "") return;
        var t = TextOnLineOf(value, lx, ly, ux, uy, sz, st);
        if (outside)
        {
            t.Rec.X += ux * (sz.Gap + t.Along);
            t.Rec.Y += uy * (sz.Gap + t.Along);
        }
        else Lift(t, sz.Gap);
        output.Text = t.Rec;
    }

    private static void BuildOrdinate(DimensionEntity ent, DimStyle st, Sizes sz, string value, DimGeometry output)
    {
        var fx = ent.X1;
        var fy = ent.Y1;
        var ex = ent.X2;
        var ey = ent.Y2;
        var alongY = ent.OrdAxis != "y";
        // Work in (a, b) where a runs along the leader and b across it.
        var fa = alongY ? fy : fx;
        var fb = alongY ? fx : fy;
        var ea = alongY ? ey : ex;
        var eb = alongY ? ex : ey;
        var d = ea - fa;
        var sg = d >= 0 ? 1 : -1;
        (double, double) Pt(double a, double b) => alongY ? (b, a) : (a, b);
        var pts = new List<double>();
        var p0 = Pt(fa + sg * sz.Off, fb);
        pts.AddRange([p0.Item1, p0.Item2]);
        if (Math.Abs(eb - fb) > 1e-9)
        {
            var j1 = ea - sg * 2 * sz.Asz;
            var j2 = ea - sg * sz.Asz;
            if (sg * (j1 - (fa + sg * sz.Off)) < 0)
            {
                j1 = fa + d * 0.4;
                j2 = fa + d * 0.6;
            }
            var pj1 = Pt(j1, fb);
            var pj2 = Pt(j2, eb);
            pts.AddRange([pj1.Item1, pj1.Item2, pj2.Item1, pj2.Item2]);
        }
        var pe = Pt(ea, eb);
        pts.AddRange([pe.Item1, pe.Item2]);
        output.Lines.Add(new DimLine { Pts = pts.ToArray() });
        if (value == "") return;
        var (tx, ty) = Pt(sg, 0);
        var t = TextOnLineOf(value, ex, ey, tx, ty, sz, st);
        t.Rec.X += tx * (sz.Gap + t.Along);
        t.Rec.Y += ty * (sz.Gap + t.Along);
        output.Text = t.Rec;
    }

    /// <summary>Geometry of a dimension entity. `style` is a dimension style (defaults fill missing fields).</summary>
    public static DimGeometry BuildDimension(DimensionEntity ent, DimStyle? style, Header? header)
    {
        var st = StyleOf(style);
        var sz = SizesOf(st);
        var output = new DimGeometry();
        var value = DimensionText(ent, st, header);
        switch (ent.DimType)
        {
            case "angular":
                BuildAngular(ent, st, sz, value, output);
                break;
            case "radius":
                BuildRadial(ent, st, sz, value, false, output);
                break;
            case "diameter":
                BuildRadial(ent, st, sz, value, true, output);
                break;
            case "ordinate":
                BuildOrdinate(ent, st, sz, value, output);
                break;
            default:
                BuildLinear(ent, st, sz, value, output);
                break;
        }
        return output;
    }

    /// <summary>
    /// Geometry of a leader: the polyline through Pts, an arrowhead at the first
    /// point along the first segment and, when there is text, a short landing at
    /// the last point with the text beyond it, left-justified when the last
    /// segment runs rightwards and right-justified otherwise. Text height is
    /// ent.H, or the style text height when ent.H is 0.
    /// </summary>
    public static DimGeometry BuildLeader(LeaderEntity ent, DimStyle? style)
    {
        var st = StyleOf(style);
        var sz = SizesOf(st);
        var output = new DimGeometry();
        var p = ent.Pts;
        var n = p.Count >> 1;
        if (n < 2) return output;
        output.Lines.Add(new DimLine { Pts = p.GetRange(0, n * 2).ToArray() });
        var dx = p[0] - p[2];
        var dy = p[1] - p[3];
        var l = Math.Sqrt(dx * dx + dy * dy);
        if (l > Eps) Arrow(output, st.ArrowType, p[0], p[1], dx / l, dy / l, Math.Min(sz.Asz, l));
        if (ent.Text != "")
        {
            var lx = p[n * 2 - 2];
            var ly = p[n * 2 - 1];
            var dir = lx >= p[n * 2 - 4] ? 1 : -1;
            var land = sz.Asz;
            Seg(output, lx, ly, lx + dir * land, ly);
            output.Text = new TextEntity
            {
                X = lx + dir * (land + sz.Gap),
                Y = ly,
                H = ent.H > 0 ? ent.H : sz.Th,
                Rot = 0,
                Value = ent.Text,
                Halign = dir > 0 ? "left" : "right",
                Valign = "middle",
            };
        }
        return output;
    }

    /// <summary>
    /// Bounds [minX, minY, maxX, maxY] of a dimension or leader entity including
    /// its text, or null when it draws nothing.
    /// </summary>
    public static double[]? DimensionBounds(Entity ent, DimStyle? style, Header? header)
    {
        var g = ent is LeaderEntity ld ? BuildLeader(ld, style) : BuildDimension((DimensionEntity)ent, style, header);
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
        double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
        void Grow(double[] pts)
        {
            for (var i = 0; i + 1 < pts.Length; i += 2)
            {
                if (pts[i] < x0) x0 = pts[i];
                if (pts[i] > x1) x1 = pts[i];
                if (pts[i + 1] < y0) y0 = pts[i + 1];
                if (pts[i + 1] > y1) y1 = pts[i + 1];
            }
        }
        foreach (var l in g.Lines) Grow(l.Pts);
        foreach (var f in g.Fills) foreach (var r in f) Grow(r);
        if (g.Text != null)
            Grow(TextLayout.TextBounds(g.Text, new TextStyle { Font = style?.Font ?? "sans" }));
        return x0 == double.PositiveInfinity ? null : [x0, y0, x1, y1];
    }
}
