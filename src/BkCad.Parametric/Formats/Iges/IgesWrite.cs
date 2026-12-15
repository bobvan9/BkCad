// Ported from reference/everything/src/parametric/src/formats/iges/write.ts (AGPL-3.0-only).
// Writes IGES 5.3 files: trimmed NURBS surfaces (144 over 128) bounded by
// curves on the surface (142) that carry both the model-space edge curves
// (110 lines and 126 B-splines) and the same boundary in the surface's
// parameter space. Bodies of an assembly become named, coloured groups (402).

using System.Globalization;
using System.Text;

namespace BkCad.Parametric.Formats.Iges;

/// <summary>A model-space boundary piece: a straight segment or a curve.</summary>
public sealed class EdgeCurve
{
    public double[][]? Line { get; set; }
    public NurbsCurve? Curve { get; set; }
}

public sealed class IgesLoop
{
    /// <summary>Model-space pieces in order, head to tail.</summary>
    public List<EdgeCurve> Model { get; set; } = new();
    /// <summary>The same loop in the surface's (u, v) space, or null to leave it to the reader.</summary>
    public List<NurbsCurve>? Param { get; set; }
}

public sealed class IgesFace
{
    public NurbsSurface Surface { get; set; } = new();
    /// <summary>The outer loop first, then holes.</summary>
    public List<IgesLoop> Loops { get; set; } = new();
}

public sealed class IgesBody
{
    public string? Name { get; set; }
    /// <summary>RGB in 0..1.</summary>
    public double[]? Color { get; set; }
    public List<IgesFace> Faces { get; set; } = new();
}

public sealed class IgesWriteOptions
{
    /// <summary>The model's name, written as the sending product's name.</summary>
    public string Name { get; set; } = "";
    public string FileName { get; set; } = "";
    /// <summary>Distances closer than this are the same point (millimetres).</summary>
    public double Resolution { get; set; }
    public DateTimeOffset? Date { get; set; }
    /// <summary>Put each body in a named group (for assemblies).</summary>
    public bool? Groups { get; set; }
}

/// <summary>A parameter of an entity's record: an integer, a real or a string (already formatted).</summary>
public readonly struct IgesParam
{
    private readonly int kind; // 0 number, 1 string, 2 real
    private readonly double num;
    private readonly string? str;

    private IgesParam(int kind, double num, string? str) { this.kind = kind; this.num = num; this.str = str; }

    public static IgesParam Real(double x) => new(2, x, null);
    public static implicit operator IgesParam(int v) => new(0, v, null);
    public static implicit operator IgesParam(double v) => new(0, v, null);
    public static implicit operator IgesParam(string v) => new(1, 0, v);

    public bool IsZero => kind == 0 && num == 0;

    public string Format() => kind switch
    {
        1 => str!,
        2 => IgesWrite.IgesReal(num),
        _ => Js.IsInteger(num) ? Js.Num(num) : IgesWrite.IgesReal(num),
    };
}

public static class IgesWrite
{
    // ---------- formatting ----------

    /// <summary>An IGES real: always with a decimal point, shortest round-trip digits.</summary>
    public static string IgesReal(double x)
    {
        if (!double.IsFinite(x) || x == 0) return "0.";
        var s = Js.Num(x);
        if (s.Contains('e'))
        {
            var parts = s.Split('e');
            var m = parts[0];
            var e = parts[1];
            s = (m.Contains('.') ? m : m + ".") + "E" + e.Replace("+", "");
        }
        else if (!s.Contains('.')) s += ".";
        return s;
    }

    /// <summary>IGES text is 7-bit: accents are dropped and anything else becomes '_'.</summary>
    public static string AsciiOnly(string s)
    {
        var normalized = s.Normalize(NormalizationForm.FormKD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            var c = (int)ch;
            if (c >= 0x300 && c <= 0x36f) continue;
            sb.Append(c >= 0x20 && c <= 0x7e ? ch : '_');
        }
        return sb.ToString();
    }

    public static string Hollerith(string s)
    {
        var a = AsciiOnly(s);
        return a.Length + "H" + a;
    }

    private static string Pad(string s, int w) => s.PadLeft(w, ' ');
    private static string Pad(int v, int w) => v.ToString(CultureInfo.InvariantCulture).PadLeft(w, ' ');
    private static string Seq(char letter, int n) => letter + n.ToString(CultureInfo.InvariantCulture).PadLeft(7, '0');

    private sealed class Entry
    {
        public int Type;
        public int Form;
        public IgesParam[] Params = Array.Empty<IgesParam>();
        public string Status = "00000000";
        public int Color;
        public string Label = "";
    }

    /// <summary>Collects entities and writes the five sections of an IGES file.</summary>
    public sealed class IgesWriter
    {
        private readonly List<Entry> entries = new();
        private double maxCoord;

        /// <summary>Adds an entity; returns its directory entry pointer.</summary>
        public int Add(int type, IgesParam[] @params, int form = 0, string status = "00000000", int color = 0, string label = "")
        {
            entries.Add(new Entry { Type = type, Form = form, Params = @params, Status = status, Color = color, Label = label });
            return entries.Count * 2 - 1;
        }

        /// <summary>Sets one entity's status (after it is known to be grouped).</summary>
        public void SetStatus(int de, string status) => entries[(de - 1) / 2].Status = status;

        public void Note(double[] p)
        {
            foreach (var x in p) maxCoord = Math.Max(maxCoord, Math.Abs(x));
        }

        public string ToString(IgesWriteOptions o)
        {
            var lines = new List<string>();
            // Start section.
            var start = new[] { "Parametric IGES export: trimmed NURBS surfaces." };
            for (var i = 0; i < start.Length; i++)
            {
                var s = AsciiOnly(start[i]);
                if (s.Length > 72) s = s.Substring(0, 72);
                lines.Add(s.PadRight(72) + Seq('S', i + 1));
            }
            // Global section.
            var d = o.Date ?? DateTimeOffset.UtcNow;
            string Two(int n) => n.ToString(CultureInfo.InvariantCulture).PadLeft(2, '0');
            var u = d.UtcDateTime;
            var stamp = u.Year.ToString(CultureInfo.InvariantCulture) + Two(u.Month) + Two(u.Day) + "." + Two(u.Hour) + Two(u.Minute) + Two(u.Second);
            var global = new IgesParam[]
            {
                "1H,", "1H;", Hollerith(o.Name), Hollerith(o.FileName), Hollerith("Parametric"), Hollerith("Parametric IGES 1.0"),
                32, 308, 15, 308, 15, Hollerith(o.Name), IgesParam.Real(1), 2, Hollerith("MM"), 1, IgesParam.Real(0.01), Hollerith(stamp),
                IgesParam.Real(o.Resolution), IgesParam.Real(maxCoord != 0 ? maxCoord : 1), "", "", 11, 0, Hollerith(stamp),
            };
            var g = Pack(global, 72);
            for (var i = 0; i < g.Count; i++) lines.Add(g[i].PadRight(72) + Seq('G', i + 1));
            // Parameter data first, to know each entity's pointer and line count.
            var pd = new List<string>();
            var ptr = new List<int>();
            var count = new List<int>();
            for (var i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                var de = i * 2 + 1;
                var body = Pack(new[] { new IgesParam[] { e.Type } }.SelectMany(x => x).Concat(e.Params).ToArray(), 64);
                ptr.Add(pd.Count + 1);
                count.Add(body.Count);
                foreach (var s in body)
                {
                    var lineNo = pd.Count + 1;
                    pd.Add(s.PadRight(64) + " " + Pad(de, 7) + Seq('P', lineNo));
                }
            }
            var dir = new List<string>();
            for (var i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                var n = i * 2 + 1;
                dir.Add(Pad(e.Type, 8) + Pad(ptr[i], 8) + Pad(0, 8) + Pad(0, 8) + Pad(0, 8) + Pad(0, 8) + Pad(0, 8) + Pad(0, 8) + e.Status + Seq('D', n));
                var lbl = AsciiOnly(e.Label);
                if (lbl.Length > 8) lbl = lbl.Substring(0, 8);
                dir.Add(Pad(e.Type, 8) + Pad(0, 8) + Pad(e.Color, 8) + Pad(count[i], 8) + Pad(e.Form, 8) + new string(' ', 16) + Pad(lbl, 8) + Pad(0, 8) + Seq('D', n + 1));
            }
            lines.AddRange(dir);
            lines.AddRange(pd);
            lines.Add((Seq('S', start.Length) + Seq('G', g.Count) + Seq('D', dir.Count) + Seq('P', pd.Count)).PadRight(72) + Seq('T', 1));
            return string.Join("\n", lines) + "\n";
        }

        /// <summary>
        /// Splits a record into lines of at most `width` characters. Parameters are
        /// never split across lines, except strings longer than a line.
        /// </summary>
        private static List<string> Pack(IgesParam[] @params, int width)
        {
            var output = new List<string>();
            var cur = "";
            for (var i = 0; i < @params.Length; i++)
            {
                var tok = @params[i].Format() + (i == @params.Length - 1 ? ";" : ",");
                if (cur.Length + tok.Length <= width) { cur += tok; continue; }
                if (cur.Length > 0) output.Add(cur);
                cur = "";
                while (tok.Length > width) { output.Add(tok.Substring(0, width)); tok = tok.Substring(width); }
                cur = tok;
            }
            if (cur.Length > 0) output.Add(cur);
            return output;
        }
    }

    // ---------- entities ----------

    private const string DEP = "00010000"; // physically dependent geometry
    private const string DEP_PARAM = "00010500"; // physically dependent, in a parameter space

    private static bool ClosedCurve(NurbsCurve c)
    {
        var (a, b) = Nurbs.CurveDomain(c);
        var p0 = c.Poles[0];
        var p1 = c.Poles[c.Poles.Length - 1];
        return a < b && Nurbs.Distance(p0, p1) < 1e-9 * (1 + Math.Abs(p0[0]) + Math.Abs(p0[1]));
    }

    /// <summary>126: a rational B-spline curve; 2D curves are written in the z = 0 plane.</summary>
    private static int BsplineCurve(IgesWriter w, NurbsCurve curve, string status)
    {
        var c = Nurbs.SimplifyCurve(curve);
        int n = c.Poles.Length, p = c.Degree;
        var planar = c.Poles[0].Length == 2;
        var prms = new List<IgesParam> { n - 1, p, planar ? 1 : 0, ClosedCurve(c) ? 1 : 0, c.Weights != null ? 0 : 1, 0 };
        foreach (var k in c.Knots) prms.Add(IgesParam.Real(k));
        for (var i = 0; i < n; i++) prms.Add(IgesParam.Real(c.Weights != null ? c.Weights[i] : 1));
        foreach (var q in c.Poles)
        {
            if (!planar) w.Note(q);
            prms.Add(IgesParam.Real(q[0]));
            prms.Add(IgesParam.Real(q[1]));
            prms.Add(IgesParam.Real(planar ? 0 : q[2]));
        }
        var (t0, t1) = Nurbs.CurveDomain(c);
        prms.Add(IgesParam.Real(t0));
        prms.Add(IgesParam.Real(t1));
        prms.Add(IgesParam.Real(0));
        prms.Add(IgesParam.Real(0));
        prms.Add(IgesParam.Real(planar ? 1 : 0));
        return w.Add(126, prms.ToArray(), status: status);
    }

    private static int LineEntity(IgesWriter w, double[] a, double[] b)
    {
        w.Note(a);
        w.Note(b);
        return w.Add(110, new IgesParam[]
        {
            IgesParam.Real(a[0]), IgesParam.Real(a[1]), IgesParam.Real(a[2]),
            IgesParam.Real(b[0]), IgesParam.Real(b[1]), IgesParam.Real(b[2]),
        }, status: DEP);
    }

    /// <summary>128: a rational B-spline surface.</summary>
    private static int BsplineSurface(IgesWriter w, NurbsSurface surface)
    {
        var s = Nurbs.SimplifySurface(surface);
        int nu = s.Poles.Length, nv = s.Poles[0].Length;
        var closedU = true;
        for (var j = 0; j < nv; j++) if (!(Nurbs.Distance(s.Poles[0][j], s.Poles[nu - 1][j]) < 1e-9)) { closedU = false; break; }
        var closedV = true;
        foreach (var row in s.Poles) if (!(Nurbs.Distance(row[0], row[nv - 1]) < 1e-9)) { closedV = false; break; }
        var prms = new List<IgesParam> { nu - 1, nv - 1, s.DegU, s.DegV, closedU ? 1 : 0, closedV ? 1 : 0, s.Weights != null ? 0 : 1, 0, 0 };
        foreach (var k in s.KnotsU) prms.Add(IgesParam.Real(k));
        foreach (var k in s.KnotsV) prms.Add(IgesParam.Real(k));
        // Weights and poles with U varying fastest.
        for (var j = 0; j < nv; j++) for (var i = 0; i < nu; i++) prms.Add(IgesParam.Real(s.Weights != null ? s.Weights[i][j] : 1));
        for (var j = 0; j < nv; j++)
        {
            for (var i = 0; i < nu; i++)
            {
                var q = s.Poles[i][j];
                w.Note(q);
                prms.Add(IgesParam.Real(q[0]));
                prms.Add(IgesParam.Real(q[1]));
                prms.Add(IgesParam.Real(q[2]));
            }
        }
        var (u0, u1, v0, v1) = Nurbs.SurfaceDomain(s);
        prms.Add(IgesParam.Real(u0));
        prms.Add(IgesParam.Real(u1));
        prms.Add(IgesParam.Real(v0));
        prms.Add(IgesParam.Real(v1));
        return w.Add(128, prms.ToArray(), status: DEP);
    }

    /// <summary>One curve, or a 102 composite of several.</summary>
    private static int Composite(IgesWriter w, List<int> des, string status)
    {
        if (des.Count == 1) return des[0];
        return w.Add(102, new[] { des.Count }.Concat(des).Select(v => (IgesParam)v).ToArray(), status: status);
    }

    private static int TrimmedFace(IgesWriter w, IgesFace f, string status, int color)
    {
        var srf = BsplineSurface(w, f.Surface);
        var bounds = new List<int>();
        foreach (var loop in f.Loops)
        {
            var model = Composite(w, loop.Model.Select(e => e.Line != null ? LineEntity(w, e.Line[0], e.Line[1]) : BsplineCurve(w, e.Curve!, DEP)).ToList(), DEP);
            var param = loop.Param != null && loop.Param.Count > 0 ? Composite(w, loop.Param.Select(c => BsplineCurve(w, c, DEP_PARAM)).ToList(), DEP_PARAM) : 0;
            // Created by projection (1); both representations are equally good (3), else the model curve (2).
            bounds.Add(w.Add(142, new IgesParam[] { 1, srf, param, model, param != 0 ? 3 : 2 }, status: DEP_PARAM));
        }
        return w.Add(144, new IgesParam[] { srf, 1, bounds.Count - 1, bounds[0] }.Concat(bounds.Skip(1).Select(b => (IgesParam)b)).ToArray(), status: status, color: color);
    }

    /// <summary>The IGES text of bodies made of trimmed faces.</summary>
    public static string WriteIges(IReadOnlyList<IgesBody> bodies, IgesWriteOptions o)
    {
        var w = new IgesWriter();
        var colors = new Dictionary<string, int>();
        int ColorOf(double[]? rgb)
        {
            if (rgb == null) return 0;
            var key = string.Join(",", rgb.Select(x => Js.Num(Js.Round(x * 1000))));
            if (!colors.TryGetValue(key, out var de))
            {
                de = w.Add(314, rgb.Select(x => IgesParam.Real(Js.Round(Math.Min(1, Math.Max(0, x)) * 10000) / 100)).ToArray(), status: "00000200");
                colors[key] = de;
            }
            return -de;
        }
        foreach (var b in bodies)
        {
            if (b.Faces.Count == 0) continue;
            var color = ColorOf(b.Color);
            var faces = b.Faces.Where(f => f.Loops.Count > 0 && f.Loops[0].Model.Count > 0)
                .Select(f => TrimmedFace(w, f, o.Groups == true ? "00020000" : "00000000", color)).ToList();
            if (o.Groups == true && faces.Count > 0)
            {
                var props = new List<IgesParam>();
                if (!string.IsNullOrEmpty(b.Name)) props.AddRange(new IgesParam[] { 0, 1, w.Add(406, new IgesParam[] { 1, Hollerith(b.Name!) }, form: 15, status: "00010000") });
                w.Add(402, new IgesParam[] { faces.Count }.Concat(faces.Select(f => (IgesParam)f)).Concat(props).ToArray(), form: 7, color: color, label: b.Name ?? "");
            }
        }
        return w.ToString(o);
    }
}
