// Ported from reference/everything/src/parametric/src/model/flat-pattern.ts (AGPL-3.0-only).

using System.Globalization;
using System.Text.RegularExpressions;

namespace BkCad.Parametric.Model;

public abstract class FlatSeg
{
    public abstract string K { get; }
}

public sealed class FlatLineSeg : FlatSeg
{
    public Vec2 A { get; set; }
    public Vec2 B { get; set; }
    public override string K => "line";
}

/// <summary>Counter-clockwise from A0 to A1 (radians).</summary>
public sealed class FlatArcSeg : FlatSeg
{
    public Vec2 C { get; set; }
    public double R { get; set; }
    public double A0 { get; set; }
    public double A1 { get; set; }
    public override string K => "arc";
}

public sealed class FlatCircleSeg : FlatSeg
{
    public Vec2 C { get; set; }
    public double R { get; set; }
    public override string K => "circle";
}

public sealed class FlatLoop
{
    /// <summary>The outline of a region (else a hole or cut inside it).</summary>
    public bool Outer { get; set; }
    public List<FlatSeg> Segs { get; set; } = new();
}

public sealed class FlatBend
{
    /// <summary>Bend centre line, from a to b.</summary>
    public Vec2 A { get; set; }
    public Vec2 B { get; set; }
    /// <summary>Bends toward the viewer of the flat pattern (its top face).</summary>
    public bool Up { get; set; }
    public double Angle { get; set; }
    /// <summary>Inner radius.</summary>
    public double Radius { get; set; }
    /// <summary>Flat length of the bend region (bend allowance).</summary>
    public double Allowance { get; set; }
    /// <summary>Feature that made the bend.</summary>
    public string Feature { get; set; } = "";
}

public sealed class FlatPattern
{
    public List<FlatLoop> Loops { get; set; } = new();
    public List<FlatBend> Bends { get; set; } = new();
    public double Thickness { get; set; }
    /// <summary>Bounding box of the outline.</summary>
    public Vec2 Min { get; set; }
    public Vec2 Max { get; set; }
    /// <summary>Things the flat pattern leaves out or cannot show exactly.</summary>
    public List<string> Notes { get; set; } = new();
    /// <summary>Where the flat pattern is shown in the model (flat x, y, thickness to world).</summary>
    public Frame Placement { get; set; } = Frame.Default;
}

public sealed class DxfEntity
{
    public string Type { get; set; } = "";
    public string Layer { get; set; } = "";
    public Dictionary<int, List<string>> Values { get; set; } = new();
}

public static class FlatPatterns
{
    /// <summary>A bend note as drawings and the PropertyManager show it, e.g. "UP 90° R 1".</summary>
    public static string BendNote(FlatBend b, Func<double, string>? fmt = null)
    {
        fmt ??= v => TrimNum(v);
        return $"{(b.Up ? "UP" : "DOWN")} {TrimNum(b.Angle)}° R {fmt(b.Radius)}";
    }

    public static string TrimNum(double v, int digits = 3)
    {
        var s = v.ToString("F" + digits, CultureInfo.InvariantCulture);
        return s.Contains('.') ? Regex.Replace(s, @"\.?0+$", "") : s;
    }

    /// <summary>Overall size of the flat pattern (width along x, height along y).</summary>
    public static Vec2 FlatSize(FlatPattern f) => new(f.Max.X - f.Min.X, f.Max.Y - f.Min.Y);

    private static double Deg(double r) => (r * 180) / Math.PI;

    private static string Num(double v)
    {
        var s = (Math.Abs(v) < 5e-10 ? 0 : v).ToString("F9", CultureInfo.InvariantCulture);
        var t = Regex.Replace(s, @"\.?0+$", "");
        return t.Length == 0 ? "0" : t;
    }

    /// <summary>
    /// The flat pattern as an ASCII DXF (AutoCAD R12, which every cutting
    /// program reads): the outline on layer OUTLINE, holes and cuts on CUTS, bend
    /// centre lines on BEND_UP or BEND_DOWN (dashed) and the bend notes on
    /// BEND_NOTES.
    /// </summary>
    public static string FlatPatternDxf(FlatPattern f, bool notes = true)
    {
        var output = new List<string>();
        void GS(int code, string v) { output.Add(code.ToString(CultureInfo.InvariantCulture)); output.Add(v); }
        void GN(int code, double v) { output.Add(code.ToString(CultureInfo.InvariantCulture)); output.Add(Num(v)); }
        var layers = new (string Name, int Color, string Lt)[]
        {
            ("OUTLINE", 7, "CONTINUOUS"), ("CUTS", 1, "CONTINUOUS"), ("BEND_UP", 3, "DASHED"), ("BEND_DOWN", 5, "DASHED"), ("BEND_NOTES", 2, "CONTINUOUS"),
        };
        GS(0, "SECTION"); GS(2, "HEADER");
        GS(9, "$ACADVER"); GS(1, "AC1009");
        GS(9, "$INSUNITS"); GN(70, 4);
        GS(9, "$EXTMIN"); GN(10, f.Min.X); GN(20, f.Min.Y); GN(30, 0);
        GS(9, "$EXTMAX"); GN(10, f.Max.X); GN(20, f.Max.Y); GN(30, 0);
        GS(0, "ENDSEC");
        GS(0, "SECTION"); GS(2, "TABLES");
        GS(0, "TABLE"); GS(2, "LTYPE"); GN(70, 2);
        GS(0, "LTYPE"); GS(2, "CONTINUOUS"); GN(70, 0); GS(3, "Solid line"); GN(72, 65); GN(73, 0); GN(40, 0);
        GS(0, "LTYPE"); GS(2, "DASHED"); GN(70, 0); GS(3, "__ __ __"); GN(72, 65); GN(73, 2); GN(40, 6); GN(49, 4); GN(49, -2);
        GS(0, "ENDTAB");
        GS(0, "TABLE"); GS(2, "LAYER"); GN(70, layers.Length);
        foreach (var (name, color, lt) in layers) { GS(0, "LAYER"); GS(2, name); GN(70, 0); GN(62, color); GS(6, lt); }
        GS(0, "ENDTAB");
        GS(0, "ENDSEC");
        GS(0, "SECTION"); GS(2, "ENTITIES");
        foreach (var loop in f.Loops)
        {
            var layer = loop.Outer ? "OUTLINE" : "CUTS";
            foreach (var s in loop.Segs)
            {
                if (s is FlatLineSeg l) { GS(0, "LINE"); GS(8, layer); GN(10, l.A.X); GN(20, l.A.Y); GN(30, 0); GN(11, l.B.X); GN(21, l.B.Y); GN(31, 0); }
                else if (s is FlatCircleSeg c) { GS(0, "CIRCLE"); GS(8, layer); GN(10, c.C.X); GN(20, c.C.Y); GN(30, 0); GN(40, c.R); }
                else if (s is FlatArcSeg a) { GS(0, "ARC"); GS(8, layer); GN(10, a.C.X); GN(20, a.C.Y); GN(30, 0); GN(40, a.R); GN(50, Deg(a.A0)); GN(51, Deg(a.A1)); }
            }
        }
        foreach (var b in f.Bends)
        {
            var layer = b.Up ? "BEND_UP" : "BEND_DOWN";
            GS(0, "LINE"); GS(8, layer); GS(6, "DASHED"); GN(10, b.A.X); GN(20, b.A.Y); GN(30, 0); GN(11, b.B.X); GN(21, b.B.Y); GN(31, 0);
            if (notes)
            {
                var h = Math.Max(f.Thickness, 1.5);
                var ang = Deg(Math.Atan2(b.B.Y - b.A.Y, b.B.X - b.A.X));
                // Upright text along the line, beside its middle.
                var upright = ang > 90 || ang <= -90 ? ang + 180 : ang;
                var t = (upright * Math.PI) / 180;
                var mx = (b.A.X + b.B.X) / 2 - Math.Sin(t) * h * 0.4;
                var my = (b.A.Y + b.B.Y) / 2 + Math.Cos(t) * h * 0.4;
                GS(0, "TEXT"); GS(8, "BEND_NOTES"); GN(10, mx); GN(20, my); GN(30, 0); GN(40, h); GS(1, BendNote(b).Replace("°", "%%d")); GN(50, upright); GN(72, 1); GN(11, mx); GN(21, my); GN(31, 0);
            }
        }
        GS(0, "ENDSEC");
        GS(0, "EOF");
        return string.Join("\n", output) + "\n";
    }

    /// <summary>Entities of a DXF file as code/value pairs per entity (for checks).</summary>
    public static List<DxfEntity> ParseDxfEntities(string text)
    {
        var lines = Regex.Split(text, "\r?\n");
        var output = new List<DxfEntity>();
        var inEntities = false;
        DxfEntity? cur = null;
        for (var i = 0; i + 1 < lines.Length; i += 2)
        {
            var codeText = lines[i].Trim();
            var value = lines[i + 1].Trim();
            if (!double.TryParse(codeText, NumberStyles.Float, CultureInfo.InvariantCulture, out var codeD) || !Js.IsInteger(codeD))
                throw new InvalidOperationException($"Bad group code at line {i + 1}");
            var code = (int)codeD;
            if (code == 2 && value == "ENTITIES") { inEntities = true; continue; }
            if (code == 0)
            {
                if (cur is not null) output.Add(cur);
                cur = null;
                if (value == "ENDSEC") { inEntities = false; continue; }
                if (inEntities) cur = new DxfEntity { Type = value, Layer = "" };
                continue;
            }
            if (cur is null) continue;
            if (code == 8) cur.Layer = value;
            if (cur.Values.TryGetValue(code, out var list)) list.Add(value);
            else cur.Values[code] = new List<string> { value };
        }
        return output;
    }
}
