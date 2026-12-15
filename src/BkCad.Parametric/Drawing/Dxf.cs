// Ported from reference/everything/src/parametric/src/drawing/dxf.ts (AGPL-3.0-only).
// DXF export of a drawing sheet (AutoCAD R12 ASCII, millimetres, y up): lines, true arcs
// and circles, text and filled arrowheads, on layers by line kind, so the sheet opens in
// any 2D CAD program.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BkCad.Parametric.Drawing;

public sealed class CircleArcResult
{
    public Vec2 C { get; set; }
    public double R { get; set; }
    public double A0 { get; set; }
    public double Sweep { get; set; }
}

public static class Dxf
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Regex TokenRe = new(SvgPath.TokenPattern, RegexOptions.Compiled);
    private static readonly Regex CurveRe = new("[CcSsQqTt]", RegexOptions.Compiled);

    /// <summary>Layer of an item by its line weight and pattern.</summary>
    private static string LayerOf(Item it)
    {
        if (it.T == "text") return "TEXT";
        if (it.T == "rect") return "BORDER";
        if (it.T == "tri") return "DIM";
        var dash = it.Dash;
        var w = it.T == "path" || it.T == "line" || it.T == "circle" ? it.W : 0.25;
        if (dash != null && dash.Length >= 4) return "CENTER";
        if (dash != null) return "HIDDEN";
        return w >= 0.3 ? "VISIBLE" : "THIN";
    }

    private static readonly (string Name, int Color, string Lt)[] LAYERS =
    {
        ("VISIBLE", 7, "CONTINUOUS"), ("HIDDEN", 8, "DASHED"), ("CENTER", 4, "CENTER"), ("THIN", 7, "CONTINUOUS"),
        ("DIM", 7, "CONTINUOUS"), ("TEXT", 7, "CONTINUOUS"), ("BORDER", 7, "CONTINUOUS"),
    };

    /// <summary>Text in the DXF's code page: diameter, degree and plus-minus as their control codes, an ellipsis as three dots, else ASCII.</summary>
    public static string DxfText(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            if (ch == (char)0x00D8 || ch == (char)0x2300) sb.Append("%%c");
            else if (ch == (char)0x00B0) sb.Append("%%d");
            else if (ch == (char)0x00B1) sb.Append("%%p");
            else if (ch == (char)0x2026) sb.Append("...");
            else if (ch < 0x20 || ch > 0x7e) sb.Append('?');
            else sb.Append(ch);
        }
        return sb.ToString();
    }

    private static string N(double v)
    {
        if (Math.Abs(v) < 1e-10) return "0";
        var d = double.Parse(v.ToString("F6", Inv), NumberStyles.Float, Inv);
        return d == 0 ? "0" : d.ToString(Inv);
    }

    private static string Num(double v) => v.ToString(Inv);

    public static string ToDxf(List<Item> items, double w, double h)
    {
        var output = new List<string>();
        void G(int code, string value) { output.Add(code.ToString(Inv)); output.Add(value); }
        void Gd(int code, double value) { output.Add(code.ToString(Inv)); output.Add(N(value)); }
        double Y(double y) => h - y;
        void Head(string type, string layer, string? color = null)
        {
            G(0, type);
            G(8, layer);
            if (color != null) G(62, "1");
        }
        void Line(Vec2 a, Vec2 b, string layer, string? color = null)
        {
            if (Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)) < 1e-9) return;
            Head("LINE", layer, color);
            Gd(10, a.X); Gd(20, Y(a.Y)); Gd(30, 0); Gd(11, b.X); Gd(21, Y(b.Y)); Gd(31, 0);
        }
        void Poly(List<Vec2> pts, string layer, string? color = null)
        {
            for (var i = 0; i + 1 < pts.Count; i++) Line(pts[i], pts[i + 1], layer, color);
        }
        // A circular arc from the sheet (y down): centre, radius, start angle, signed sweep (radians, y down).
        void Arc(Vec2 c, double r, double a0, double sweep, string layer, string? color = null)
        {
            if (Math.Abs(sweep) >= 2 * Math.PI - 1e-9)
            {
                Head("CIRCLE", layer, color);
                Gd(10, c.X); Gd(20, Y(c.Y)); Gd(30, 0); Gd(40, r);
                return;
            }
            // y flips: angles change sign, and DXF arcs run counterclockwise.
            var s = -(sweep > 0 ? a0 + sweep : a0);
            var e = -(sweep > 0 ? a0 : a0 + sweep);
            double Deg(double x) => ((((x * 180) / Math.PI) % 360) + 360) % 360;
            Head("ARC", layer, color);
            Gd(10, c.X); Gd(20, Y(c.Y)); Gd(30, 0); Gd(40, r); Gd(50, Deg(s)); Gd(51, Deg(e));
        }

        output.AddRange(new[]
        {
            "0", "SECTION", "2", "HEADER", "9", "$ACADVER", "1", "AC1009", "9", "$INSBASE", "10", "0", "20", "0", "30", "0",
            "9", "$EXTMIN", "10", "0", "20", "0", "30", "0", "9", "$EXTMAX", "10", N(w), "20", N(h), "30", "0", "9", "$MEASUREMENT", "70", "1", "0", "ENDSEC",
        });
        output.AddRange(new[] { "0", "SECTION", "2", "TABLES" });
        output.AddRange(new[] { "0", "TABLE", "2", "LTYPE", "70", "3" });
        void Ltype(string name, string desc, double[] pattern)
        {
            output.AddRange(new[]
            {
                "0", "LTYPE", "2", name, "70", "0", "3", desc, "72", "65", "73", pattern.Length.ToString(Inv),
                "40", N(pattern.Sum(x => Math.Abs(x))),
            });
            foreach (var p in pattern) output.AddRange(new[] { "49", N(p) });
        }
        Ltype("CONTINUOUS", "Solid line", Array.Empty<double>());
        Ltype("DASHED", "__ __ __", new[] { 1.6, -0.8 });
        Ltype("CENTER", "____ _ ____", new[] { 6.0, -1.2, 1, -1.2 });
        output.AddRange(new[] { "0", "ENDTAB" });
        output.AddRange(new[] { "0", "TABLE", "2", "LAYER", "70", LAYERS.Length.ToString(Inv) });
        foreach (var (name, color, lt) in LAYERS) output.AddRange(new[] { "0", "LAYER", "2", name, "70", "0", "62", color.ToString(Inv), "6", lt });
        output.AddRange(new[] { "0", "ENDTAB", "0", "ENDSEC" });
        output.AddRange(new[] { "0", "SECTION", "2", "ENTITIES" });

        foreach (var it in items)
        {
            var layer = LayerOf(it);
            var color = it.Color;
            switch (it.T)
            {
                case "line":
                    Line(new Vec2(it.X1, it.Y1), new Vec2(it.X2, it.Y2), layer, color);
                    break;
                case "rect":
                    Poly(new List<Vec2>
                    {
                        new(it.X, it.Y), new(it.X + it.W, it.Y), new(it.X + it.W, it.Y + it.H), new(it.X, it.Y + it.H), new(it.X, it.Y),
                    }, layer);
                    break;
                case "circle":
                    Arc(new Vec2(it.Cx, it.Cy), it.R, 0, 2 * Math.PI, layer, color);
                    break;
                case "tri":
                    Head("SOLID", layer, color);
                    Gd(10, it.A![0]); Gd(20, Y(it.A[1])); Gd(30, 0); Gd(11, it.B![0]); Gd(21, Y(it.B[1])); Gd(31, 0);
                    Gd(12, it.C![0]); Gd(22, Y(it.C[1])); Gd(32, 0); Gd(13, it.C[0]); Gd(23, Y(it.C[1])); Gd(33, 0);
                    break;
                case "text":
                {
                    var just = it.Anchor == "middle" ? 1 : it.Anchor == "end" ? 2 : 0;
                    Head("TEXT", layer, color);
                    Gd(10, it.X); Gd(20, Y(it.Y)); Gd(30, 0); Gd(40, it.Size * 0.72); G(1, DxfText(it.Text));
                    if (it.Rotate is double rot && rot != 0) Gd(50, -rot);
                    if (it.Bold == true) G(7, "STANDARD");
                    if (just != 0)
                    {
                        G(72, just.ToString(Inv)); Gd(11, it.X); Gd(21, Y(it.Y)); Gd(31, 0);
                    }
                    break;
                }
                case "path":
                    PathEntities(it, layer, color, Line, Arc, Poly);
                    break;
            }
        }
        output.AddRange(new[] { "0", "ENDSEC", "0", "EOF" });
        return string.Join("\n", output) + "\n";
    }

    /// <summary>A path's lines and circular arcs as DXF lines and arcs; curves and elliptical arcs as short lines.</summary>
    private static void PathEntities(
        Item it,
        string layer,
        string? color,
        Action<Vec2, Vec2, string, string?> line,
        Action<Vec2, double, double, double, string, string?> arc,
        Action<List<Vec2>, string, string?> poly)
    {
        var d = it.D;
        var tx = it.Tx;
        var ty = it.Ty;
        var s = it.S;
        if (CurveRe.IsMatch(d))
        {
            foreach (var pl in Views.FlattenPath(d, tx, ty, s, 0.01)) poly(pl, layer, color);
            return;
        }
        Vec2 T(Vec2 p) => new(p.X * s + tx, p.Y * s + ty);
        var toks = SvgPath.Tokens(d);
        var i = 0;
        var cmd = "";
        var cur = new Vec2(0, 0);
        var start = new Vec2(0, 0);
        double NextNum() => SvgPath.Num(toks[i++]);
        while (i < toks.Count)
        {
            if (SvgPath.IsLetter(toks[i])) cmd = toks[i++];
            else if (cmd.Length == 0) { i++; continue; }
            var rel = cmd == cmd.ToLowerInvariant();
            var C = cmd.ToUpperInvariant();
            var o = rel ? cur : new Vec2(0, 0);
            if (C == "M") { cur = new Vec2(o.X + NextNum(), o.Y + NextNum()); start = cur; cmd = rel ? "l" : "L"; }
            else if (C == "L") { var p = new Vec2(o.X + NextNum(), o.Y + NextNum()); line(T(cur), T(p), layer, color); cur = p; }
            else if (C == "H") { var p = new Vec2((rel ? cur.X : 0) + NextNum(), cur.Y); line(T(cur), T(p), layer, color); cur = p; }
            else if (C == "V") { var p = new Vec2(cur.X, (rel ? cur.Y : 0) + NextNum()); line(T(cur), T(p), layer, color); cur = p; }
            else if (C == "Z") { line(T(cur), T(start), layer, color); cur = start; }
            else if (C == "A")
            {
                var rx = NextNum();
                var ry = NextNum();
                var rot = NextNum();
                var large = NextNum();
                var sweep = NextNum();
                var p = new Vec2(o.X + NextNum(), o.Y + NextNum());
                var c = Math.Abs(rx - ry) < 1e-9 * (1 + rx) ? CircleArc(cur, p, rx, large != 0, sweep != 0) : null;
                if (c != null) arc(T(c.C), c.R * s, c.A0, c.Sweep, layer, color);
                else
                {
                    // An ellipse: as lines along its curve.
                    var segs = SvgPath.ParseSvgPath($"M{Num(cur.X)} {Num(cur.Y)}A{Num(rx)} {Num(ry)} {Num(rot)} {Num(large)} {Num(sweep)} {Num(p.X)} {Num(p.Y)}");
                    var sb = new StringBuilder();
                    foreach (var q in segs)
                    {
                        if (q.P == null) continue;
                        sb.Append(q.Op);
                        if (q.C1 != null) sb.Append($"{Num(q.C1[0])} {Num(q.C1[1])} {Num(q.C2![0])} {Num(q.C2[1])} ");
                        sb.Append($"{Num(q.P[0])} {Num(q.P[1])}");
                    }
                    foreach (var pl in Views.FlattenPath(sb.ToString(), tx, ty, s, 0.01)) poly(pl, layer, color);
                }
                cur = p;
            }
            else i++;
        }
    }

    /// <summary>Centre, radius, start angle and signed sweep of an SVG circular arc (y down).</summary>
    public static CircleArcResult? CircleArc(Vec2 a, Vec2 b, double r, bool large, bool sweep)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var dd = Math.Sqrt(dx * dx + dy * dy);
        if (dd < 1e-12 || r <= 0) return null;
        r = Math.Max(r, dd / 2);
        var h = Math.Sqrt(Math.Max(0, r * r - (dd * dd) / 4));
        var mx = (a.X + b.X) / 2;
        var my = (a.Y + b.Y) / 2;
        // SVG: with the sweep flag the arc turns toward positive angles (clockwise on paper, y down).
        var sgn = large == sweep ? -1 : 1;
        var c = new Vec2(mx - (sgn * h * dy) / dd, my + (sgn * h * dx) / dd);
        var a0 = Math.Atan2(a.Y - c.Y, a.X - c.X);
        var a1 = Math.Atan2(b.Y - c.Y, b.X - c.X) - a0;
        if (sweep && a1 < 0) a1 += 2 * Math.PI;
        if (!sweep && a1 > 0) a1 -= 2 * Math.PI;
        return new CircleArcResult { C = c, R = r, A0 = a0, Sweep = a1 };
    }
}
