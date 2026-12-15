// Ported from reference/everything/src/parametric/src/drawing/pdf.ts (AGPL-3.0-only).
// Minimal vector PDF writer for drawing sheets: stroked paths (from SVG path
// data), lines, rectangles and text in the built-in Helvetica font. Sheet
// coordinates are millimetres with y pointing down; PDF uses points with y up.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BkCad.Parametric.Drawing;

public static class Pdf
{
    public const double PT = 72 / 25.4;

    public static readonly char BS = (char)92;

    // WinAnsiEncoding (the built-in fonts' encoding) is Latin-1 except for 0x80-0x9F.
    private static readonly int[] WIN_ANSI_HIGH =
    {
        0x20ac, 0x0081, 0x201a, 0x0192, 0x201e, 0x2026, 0x2020, 0x2021,
        0x02c6, 0x2030, 0x0160, 0x2039, 0x0152, 0x008d, 0x017d, 0x008f,
        0x0090, 0x2018, 0x2019, 0x201c, 0x201d, 0x2022, 0x2013, 0x2014,
        0x02dc, 0x2122, 0x0161, 0x203a, 0x0153, 0x009d, 0x017e, 0x0178,
    };

    // Advance widths (1/1000 em) of the WinAnsiEncoding bytes 0x20-0xFF, from the
    // Helvetica and Helvetica-Bold font metrics (Arial has the same widths). Bytes
    // the encoding leaves unused (and DEL) are drawn as '?', so they have its width.
    private static readonly int[] HELVETICA =
    {
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556, 556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584, 556,
        556, 556, 222, 556, 333, 1000, 556, 556, 333, 1000, 667, 333, 1000, 556, 611, 556, 556, 222, 222, 333, 333, 350, 556, 1000, 333, 1000, 500, 333, 944, 556, 500, 500,
        278, 333, 556, 556, 556, 556, 260, 556, 333, 737, 370, 556, 584, 333, 737, 333, 400, 584, 333, 333, 333, 556, 537, 278, 333, 333, 365, 556, 834, 834, 834, 611,
        667, 667, 667, 667, 667, 667, 1000, 722, 667, 667, 667, 667, 278, 278, 278, 278, 722, 722, 778, 778, 778, 778, 778, 584, 778, 722, 722, 722, 722, 667, 667, 611,
        556, 556, 556, 556, 556, 556, 889, 500, 556, 556, 556, 556, 278, 278, 278, 278, 556, 556, 556, 556, 556, 556, 556, 584, 611, 556, 556, 556, 556, 500, 556, 500,
    };

    private static readonly int[] HELVETICA_BOLD =
    {
        278, 333, 474, 556, 556, 889, 722, 238, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 333, 333, 584, 584, 584, 611,
        975, 722, 722, 722, 722, 667, 611, 778, 722, 278, 556, 722, 611, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 333, 278, 333, 584, 556,
        333, 556, 611, 556, 611, 556, 333, 611, 611, 278, 278, 556, 278, 889, 611, 611, 611, 611, 389, 556, 333, 611, 556, 778, 556, 556, 500, 389, 280, 389, 584, 611,
        556, 611, 278, 556, 500, 1000, 556, 556, 333, 1000, 667, 333, 1000, 611, 611, 611, 611, 278, 278, 500, 500, 350, 556, 1000, 333, 1000, 556, 333, 944, 611, 500, 556,
        278, 333, 556, 556, 556, 556, 280, 556, 333, 737, 370, 556, 584, 333, 737, 333, 400, 584, 333, 333, 333, 611, 556, 278, 333, 333, 365, 556, 834, 834, 834, 611,
        722, 722, 722, 722, 722, 722, 1000, 722, 667, 667, 667, 667, 278, 278, 278, 278, 722, 722, 778, 778, 778, 778, 778, 584, 778, 722, 722, 722, 722, 667, 667, 611,
        556, 556, 556, 556, 556, 556, 889, 556, 556, 556, 556, 556, 278, 278, 278, 278, 611, 611, 611, 611, 611, 611, 611, 584, 611, 611, 611, 611, 611, 556, 611, 556,
    };

    /// <summary>The WinAnsiEncoding byte a character is written as: '?' (0x3F) when it has none.</summary>
    public static int WinAnsi(int u)
    {
        var b = (u >= 0x20 && u < 0x7f) || (u >= 0xa0 && u <= 0xff) ? u : 0x80 + Array.IndexOf(WIN_ANSI_HIGH, u);
        // Not encodable, DEL, or one of the encoding's unused bytes (whose table entry is itself).
        if (b == 0x80 - 1) return 0x3f;
        if (b == 0x7f || (b >= 0x80 && b < 0xa0 && WIN_ANSI_HIGH[b - 0x80] < 0xa0)) return 0x3f;
        return b;
    }

    /// <summary>Iterates code points of a string as iterating a JS string does.</summary>
    public static IEnumerable<int> CodePoints(string str)
    {
        for (var i = 0; i < str.Length; i++)
        {
            var c = str[i];
            if (char.IsHighSurrogate(c) && i + 1 < str.Length && char.IsLowSurrogate(str[i + 1]))
            {
                yield return char.ConvertToUtf32(c, str[i + 1]);
                i++;
            }
            else yield return c;
        }
    }

    public static string WinAnsiChar(int u) => char.ConvertFromUtf32(u);

    /// <summary>Width of a line of Helvetica text in the units of `size`, as the PDF draws it.</summary>
    public static double TextWidth(string str, double size, bool bold = false)
    {
        var table = bold ? HELVETICA_BOLD : HELVETICA;
        double w = 0;
        foreach (var u in CodePoints(str)) w += table[WinAnsi(u) - 0x20];
        return (w / 1000) * size;
    }

    /// <summary>Text as the body of a PDF literal string in WinAnsiEncoding, ASCII only (octal escapes).</summary>
    public static string PdfString(string str)
    {
        var sb = new StringBuilder();
        foreach (var u in CodePoints(str))
        {
            var b = WinAnsi(u);
            if (b == 0x28 || b == 0x29 || b == 0x5c) { sb.Append(BS); sb.Append(WinAnsiChar(u)); }
            else if (b < 0x80) sb.Append((char)b);
            else { sb.Append(BS); sb.Append(Convert.ToString(b, 8)); }
        }
        return sb.ToString();
    }

    /// <summary>A PDF text string (document information) in UTF-16BE, so any character survives.</summary>
    public static string PdfTextString(string str)
    {
        var sb = new StringBuilder("FEFF");
        foreach (var c in str) sb.Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
        return "<" + sb + ">";
    }
}

public sealed class Seg
{
    public string Op = ""; // "M" | "L" | "C" | "Z"
    public double[]? P; // [x, y]
    public double[]? C1;
    public double[]? C2;
}

public static class SvgPath
{
    public const string TokenPattern = """[a-zA-Z]|-?(?:[0-9]+[.]?[0-9]*|[.][0-9]+)(?:e[-+]?[0-9]+)?""";
    private static readonly Regex TokRe = new(TokenPattern, RegexOptions.Compiled);

    private static readonly Regex LetterRe = new("^[a-zA-Z]$", RegexOptions.Compiled);

    public static bool IsLetter(string t) => LetterRe.IsMatch(t);

    public static double Num(string t) => double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture);

    public static List<string> Tokens(string d) => TokRe.Matches(d).Select(m => m.Value).ToList();

    /// <summary>Parses SVG path data into absolute move/line/cubic/close segments.</summary>
    public static List<Seg> ParseSvgPath(string d)
    {
        var toks = Tokens(d);
        var output = new List<Seg>();
        var i = 0;
        var cmd = "";
        double cx = 0, cy = 0, sx = 0, sy = 0;
        double[]? lastC = null, lastQ = null;
        double NextNum() => Num(toks[i++]);
        bool IsNum() => i < toks.Count && !IsLetter(toks[i]);
        while (i < toks.Count)
        {
            if (IsLetter(toks[i])) cmd = toks[i++];
            else if (cmd.Length == 0) { i++; continue; }
            var rel = cmd == cmd.ToLowerInvariant();
            var C = cmd.ToUpperInvariant();
            var ox = rel ? cx : 0.0;
            var oy = rel ? cy : 0.0;
            switch (C)
            {
                case "M":
                {
                    cx = ox + NextNum(); cy = oy + NextNum();
                    sx = cx; sy = cy;
                    output.Add(new Seg { Op = "M", P = new[] { cx, cy } });
                    cmd = rel ? "l" : "L";
                    lastC = lastQ = null;
                    break;
                }
                case "L":
                    cx = ox + NextNum(); cy = oy + NextNum();
                    output.Add(new Seg { Op = "L", P = new[] { cx, cy } });
                    lastC = lastQ = null;
                    break;
                case "H":
                    cx = ox + NextNum();
                    output.Add(new Seg { Op = "L", P = new[] { cx, cy } });
                    lastC = lastQ = null;
                    break;
                case "V":
                    cy = oy + NextNum();
                    output.Add(new Seg { Op = "L", P = new[] { cx, cy } });
                    lastC = lastQ = null;
                    break;
                case "C":
                {
                    var c1 = new[] { ox + NextNum(), oy + NextNum() };
                    var c2 = new[] { ox + NextNum(), oy + NextNum() };
                    cx = ox + NextNum(); cy = oy + NextNum();
                    output.Add(new Seg { Op = "C", C1 = c1, C2 = c2, P = new[] { cx, cy } });
                    lastC = c2; lastQ = null;
                    break;
                }
                case "S":
                {
                    var c1 = lastC != null ? new[] { 2 * cx - lastC[0], 2 * cy - lastC[1] } : new[] { cx, cy };
                    var c2 = new[] { ox + NextNum(), oy + NextNum() };
                    cx = ox + NextNum(); cy = oy + NextNum();
                    output.Add(new Seg { Op = "C", C1 = c1, C2 = c2, P = new[] { cx, cy } });
                    lastC = c2; lastQ = null;
                    break;
                }
                case "Q":
                case "T":
                {
                    var q = C == "Q" ? new[] { ox + NextNum(), oy + NextNum() }
                        : lastQ != null ? new[] { 2 * cx - lastQ[0], 2 * cy - lastQ[1] } : new[] { cx, cy };
                    var x = ox + NextNum();
                    var y = oy + NextNum();
                    output.Add(new Seg
                    {
                        Op = "C",
                        C1 = new[] { cx + (2.0 / 3) * (q[0] - cx), cy + (2.0 / 3) * (q[1] - cy) },
                        C2 = new[] { x + (2.0 / 3) * (q[0] - x), y + (2.0 / 3) * (q[1] - y) },
                        P = new[] { x, y },
                    });
                    cx = x; cy = y; lastQ = q; lastC = null;
                    break;
                }
                case "A":
                {
                    var rx = NextNum();
                    var ry = NextNum();
                    var rot = NextNum();
                    var large = NextNum();
                    var sweep = NextNum();
                    var x = ox + NextNum();
                    var y = oy + NextNum();
                    output.AddRange(ArcToCubics(cx, cy, rx, ry, rot, large != 0, sweep != 0, x, y));
                    cx = x; cy = y; lastC = lastQ = null;
                    break;
                }
                case "Z":
                    output.Add(new Seg { Op = "Z" });
                    cx = sx; cy = sy; lastC = lastQ = null;
                    break;
                default:
                    i++;
                    break;
            }
            // Numbers that follow repeat the current command (handled by the loop);
            // a stray token after Z is skipped.
            if (C == "Z" && IsNum()) i++;
        }
        return output;
    }

    /// <summary>SVG elliptical arc to cubic Bezier segments (W3C endpoint parameterisation).</summary>
    public static List<Seg> ArcToCubics(double x1, double y1, double rx, double ry, double rotDeg, bool large, bool sweep, double x2, double y2)
    {
        if (rx == 0 || ry == 0 || (x1 == x2 && y1 == y2)) return new List<Seg> { new() { Op = "L", P = new[] { x2, y2 } } };
        rx = Math.Abs(rx); ry = Math.Abs(ry);
        var phi = (rotDeg * Math.PI) / 180;
        var cos = Math.Cos(phi);
        var sin = Math.Sin(phi);
        var dx = (x1 - x2) / 2;
        var dy = (y1 - y2) / 2;
        var x1p = cos * dx + sin * dy;
        var y1p = -sin * dx + cos * dy;
        var lambda = (x1p * x1p) / (rx * rx) + (y1p * y1p) / (ry * ry);
        if (lambda > 1) { rx *= Math.Sqrt(lambda); ry *= Math.Sqrt(lambda); }
        var num = rx * rx * ry * ry - rx * rx * y1p * y1p - ry * ry * x1p * x1p;
        var den = rx * rx * y1p * y1p + ry * ry * x1p * x1p;
        var coef = Math.Sqrt(Math.Max(0, num / den));
        if (large == sweep) coef = -coef;
        var cxp = (coef * rx * y1p) / ry;
        var cyp = (-coef * ry * x1p) / rx;
        var cx = cos * cxp - sin * cyp + (x1 + x2) / 2;
        var cy = sin * cxp + cos * cyp + (y1 + y2) / 2;
        double Ang(double ux, double uy, double vx, double vy) => Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy);
        var t1 = Ang(1, 0, (x1p - cxp) / rx, (y1p - cyp) / ry);
        var dt = Ang((x1p - cxp) / rx, (y1p - cyp) / ry, (-x1p - cxp) / rx, (-y1p - cyp) / ry);
        if (!sweep && dt > 0) dt -= 2 * Math.PI;
        if (sweep && dt < 0) dt += 2 * Math.PI;
        var n = Math.Max(1, Math.Ceiling(Math.Abs(dt) / (Math.PI / 2)));
        var step = dt / n;
        var k = (4.0 / 3) * Math.Tan(step / 4);
        double[] Pt(double t) => new[]
        {
            cx + rx * Math.Cos(t) * cos - ry * Math.Sin(t) * sin,
            cy + rx * Math.Cos(t) * sin + ry * Math.Sin(t) * cos,
        };
        double[] Der(double t) => new[]
        {
            -rx * Math.Sin(t) * cos - ry * Math.Cos(t) * sin,
            -rx * Math.Sin(t) * sin + ry * Math.Cos(t) * cos,
        };
        var output = new List<Seg>();
        for (var i = 0; i < n; i++)
        {
            var a = t1 + i * step;
            var b = a + step;
            var p0 = Pt(a);
            var p3 = Pt(b);
            var d0 = Der(a);
            var d3 = Der(b);
            output.Add(new Seg
            {
                Op = "C",
                C1 = new[] { p0[0] + k * d0[0], p0[1] + k * d0[1] },
                C2 = new[] { p3[0] - k * d3[0], p3[1] - k * d3[1] },
                P = i == n - 1 ? new[] { x2, y2 } : p3,
            });
        }
        return output;
    }
}

public sealed class StrokeStyle
{
    public double Width { get; set; }
    public double[]? Dash { get; set; }
    public double? Gray { get; set; }
    /// <summary>Colour (0-1 each), in place of gray.</summary>
    public double[]? Rgb { get; set; }
}

public sealed class TextOpts
{
    public bool? Bold { get; set; }
    public string? Anchor { get; set; }
    public double? Rotate { get; set; }
    public double[]? Rgb { get; set; }
}

/// <summary>A single-page vector PDF.</summary>
public sealed class PdfPage
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly List<string> ops = new();

    public double WidthMm { get; }
    public double HeightMm { get; }

    public PdfPage(double widthMm, double heightMm)
    {
        WidthMm = widthMm;
        HeightMm = heightMm;
    }

    private static string F(double v, int digits) => v.ToString("F" + digits, Inv);

    private string X(double v) => F(v * Pdf.PT, 3);
    private string Y(double v) => F((HeightMm - v) * Pdf.PT, 3);

    private void Style(StrokeStyle s)
    {
        ops.Add($"{F(s.Width * Pdf.PT, 3)} w");
        ops.Add($"[{string.Join(" ", (s.Dash ?? Array.Empty<double>()).Select(d => F(d * Pdf.PT, 2)))}] 0 d");
        ops.Add(s.Rgb != null ? $"{string.Join(" ", s.Rgb.Select(c => F(c, 3)))} RG" : $"{F(s.Gray ?? 0, 3)} G");
        ops.Add("1 J 1 j");
    }

    /// <summary>Strokes SVG path data transformed by sheet = (x * s + tx, y * s + ty).</summary>
    public void Path(string d, double tx, double ty, double s, StrokeStyle style)
    {
        var segs = SvgPath.ParseSvgPath(d);
        if (segs.Count == 0) return;
        Style(style);
        string Xs(double v) => X(v * s + tx);
        string Ys(double v) => Y(v * s + ty);
        foreach (var g in segs)
        {
            if (g.Op == "M") ops.Add($"{Xs(g.P![0])} {Ys(g.P[1])} m");
            else if (g.Op == "L") ops.Add($"{Xs(g.P![0])} {Ys(g.P[1])} l");
            else if (g.Op == "C") ops.Add($"{Xs(g.C1![0])} {Ys(g.C1[1])} {Xs(g.C2![0])} {Ys(g.C2[1])} {Xs(g.P![0])} {Ys(g.P[1])} c");
            else ops.Add("h");
        }
        ops.Add("S");
    }

    public void Line(double x1, double y1, double x2, double y2, StrokeStyle style)
    {
        Style(style);
        ops.Add($"{X(x1)} {Y(y1)} m {X(x2)} {Y(y2)} l S");
    }

    public void Rect(double x, double y, double w, double h, StrokeStyle style)
    {
        Style(style);
        ops.Add($"{X(x)} {Y(y + h)} {F(w * Pdf.PT, 3)} {F(h * Pdf.PT, 3)} re S");
    }

    /// <summary>Filled triangle (arrowheads).</summary>
    public void Triangle(double[] a, double[] b, double[] c, double[]? rgb = null)
    {
        ops.Add(rgb != null ? $"{string.Join(" ", rgb.Select(v => F(v, 3)))} rg" : "0 g");
        ops.Add($"{X(a[0])} {Y(a[1])} m {X(b[0])} {Y(b[1])} l {X(c[0])} {Y(c[1])} l h f");
    }

    /// <summary>Text with its baseline at (x, y); anchor start, middle or end.</summary>
    public void Text(string str, double x, double y, double sizeMm, TextOpts? opts = null)
    {
        opts ??= new TextOpts();
        var size = sizeMm * Pdf.PT;
        var w = Pdf.TextWidth(str, sizeMm, opts.Bold ?? false);
        var dx = opts.Anchor == "middle" ? -w / 2 : opts.Anchor == "end" ? -w : 0;
        var esc = Pdf.PdfString(str);
        var font = opts.Bold == true ? "/F2" : "/F1";
        var fill = opts.Rgb != null ? $"{string.Join(" ", opts.Rgb.Select(v => F(v, 3)))} rg" : "0 g";
        if (opts.Rotate is double rot && rot != 0)
        {
            var r = (rot * Math.PI) / 180;
            var c = Math.Cos(r);
            var s = Math.Sin(r);
            var px = x + dx * c;
            var py = y - dx * s;
            ops.Add(fill);
            ops.Add("BT");
            ops.Add($"{font} {F(size, 2)} Tf");
            ops.Add($"{F(c, 4)} {F(s, 4)} {F(-s, 4)} {F(c, 4)} {X(px)} {Y(py)} Tm");
            ops.Add($"({esc}) Tj");
            ops.Add("ET");
        }
        else
        {
            ops.Add(fill);
            ops.Add("BT");
            ops.Add($"{font} {F(size, 2)} Tf");
            ops.Add($"{X(x + dx)} {Y(y)} Td");
            ops.Add($"({esc}) Tj");
            ops.Add("ET");
        }
    }

    /// <summary>Serialises the document.</summary>
    public byte[] Build(string title = "Drawing")
    {
        var content = string.Join("\n", ops);
        var objs = new List<string>();
        objs.Add("<< /Type /Catalog /Pages 2 0 R >>");
        objs.Add("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        objs.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {F(WidthMm * Pdf.PT, 2)} {F(HeightMm * Pdf.PT, 2)}] /Resources << /Font << /F1 4 0 R /F2 5 0 R >> >> /Contents 6 0 R >>");
        objs.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        objs.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        objs.Add($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        objs.Add($"<< /Title {Pdf.PdfTextString(title)} /Producer (Parametric) >>");
        var output = "%PDF-1.4\n";
        var offsets = new List<int>();
        for (var i = 0; i < objs.Count; i++)
        {
            offsets.Add(output.Length);
            output += $"{i + 1} 0 obj\n{objs[i]}\nendobj\n";
        }
        var xref = output.Length;
        output += $"xref\n0 {objs.Count + 1}\n0000000000 65535 f \n";
        foreach (var off in offsets) output += $"{off.ToString(Inv).PadLeft(10, '0')} 00000 n \n";
        output += $"trailer\n<< /Size {objs.Count + 1} /Root 1 0 R /Info {objs.Count} 0 R >>\nstartxref\n{xref}\n%%EOF\n";
        return Encoding.UTF8.GetBytes(output);
    }
}
