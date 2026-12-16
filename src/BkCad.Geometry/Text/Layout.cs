// Ported from reference/everything/src/cad/src/core/text/layout.js (AGPL-3.0-only).
//
// Text layout: turns 'text' and 'mtext' entities into world-space stroke
// polylines using the single-stroke font in Font.cs.
//
// Local text space has the alignment point at the origin, x along the
// baseline and y up. The local frame is then rotated by `rot` about the
// alignment point. Glyph point (gx, gy) of a glyph whose pen position is p
// (glyph units) lands at local (h * wf * (p + gx) + h * tan(oblique) * gy, h * gy).
//
// A text box spans the advance width horizontally and DESCENDER * h .. h
// vertically, so it contains every glyph's ink.

using System.Text;
using System.Text.RegularExpressions;
using BkCad.Core;

namespace BkCad.Geometry;

public sealed class TextLayoutResult
{
    public List<double[]> Strokes = new();
    /// <summary>Flat 4 corners (bottom-left, bottom-right, top-right, top-left).</summary>
    public double[] Box = new double[8];
}

public sealed class MTextLayoutResult
{
    public List<double[]> Strokes = new();
    public double[] Box = new double[8];
    public int Lines;
}

/// <summary>One line of an mtext as single-line text placement.</summary>
public readonly record struct MTextLine(string Value, double X, double Y, string Halign);

public static class TextLayout
{
    /// <summary>Baseline-to-baseline distance of mtext lines, in text heights.</summary>
    public const double LinePitch = 5.0 / 3;

    private static readonly Dictionary<char, string> Special = new()
    {
        ['d'] = "\u00B0", ['p'] = "\u00B1", ['c'] = "\u2300",
        ['%'] = "%", ['u'] = "", ['o'] = "", ['k'] = "",
    };

    private static readonly Regex SpecialRe = new(
        @"%%(?:([dDpPcC%uUoOkK])|(\d{3}))|\\[uU]\+([0-9a-fA-F]{4})", RegexOptions.Compiled);

    /// <summary>Heights (glyph units) of the underline, overline and strike-through lines.</summary>
    private static readonly Dictionary<char, double> DecorY = new() { ['u'] = -0.15, ['o'] = 1.12, ['k'] = 0.45 };

    /// <summary>
    /// Decode drafting control codes: %%d degree, %%p plus-minus, %%c diameter,
    /// %%% percent, %%nnn decimal character code, and \U+XXXX escapes. The
    /// underline, overline and strike-through toggles %%u, %%o and %%k are removed.
    /// </summary>
    public static string DecodeSpecial(string? str)
    {
        if (str == null) return "";
        if (!str.Contains("%%") && !str.Contains('\\')) return str;
        return SpecialRe.Replace(str, m =>
        {
            if (m.Groups[1].Success) return Special[char.ToLowerInvariant(m.Groups[1].Value[0])];
            if (m.Groups[2].Success) return ((char)int.Parse(m.Groups[2].Value)).ToString();
            return char.ConvertFromUtf32(Convert.ToInt32(m.Groups[3].Value, 16));
        });
    }

    /// <summary>Code point at index i of s, joining surrogate pairs.</summary>
    private static int CodeAt(string s, int i)
    {
        var c = s[i];
        if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            return char.ConvertToUtf32(c, s[i + 1]);
        return c;
    }

    /// <summary>Glyph for a code point: the built-in stroke font, then a gdt symbol, then a system typeface, then the box.</summary>
    private static Glyph GlyphAt(int cp)
    {
        var g = TextFont.GlyphIndex(cp);
        if (g != TextFont.FallbackGlyph) return TextFont.Glyphs[g];
        if (GdtFont.Resolve(cp) is { } gdt) return gdt;
        return SystemGlyphs.Resolve(cp) ?? TextFont.Glyphs[TextFont.FallbackGlyph];
    }

    /// <summary>True when an MTEXT \F font name selects AutoCAD's gdt.shx symbol font.</summary>
    private static bool IsGdtFont(string name)
    {
        var n = name.Trim().ToLowerInvariant();
        var cut = Math.Max(n.LastIndexOf('/'), n.LastIndexOf('\\'));
        if (cut >= 0) n = n[(cut + 1)..];
        if (n.EndsWith(".shx") || n.EndsWith(".ttf") || n.EndsWith(".otf")) n = n[..^4];
        return n == "gdt";
    }

    /// <summary>Append a character, turning gdt font codes into their symbol glyphs.</summary>
    private static void AppendText(StringBuilder sb, char ch, bool gdt)
    {
        if (gdt && GdtFont.Encode(ch) is { } code)
        {
            sb.Append(char.ConvertFromUtf32(code));
            return;
        }
        sb.Append(ch);
    }

    /// <summary>
    /// Apply MTEXT inline formatting: brace groups, \F font switches (characters
    /// typed in the gdt font become symbol code points), escaped braces and
    /// backslashes, and parameterized codes (\H, \W, \C, \S, ...) that change
    /// appearance only. A backslash that starts no known code stays literal, as
    /// in a file path.
    /// </summary>
    private static string DecodeMTextFormat(string raw)
    {
        if (!raw.Contains('{') && !raw.Contains('}') && !raw.Contains('\\')) return raw;
        var sb = new StringBuilder(raw.Length);
        var outer = new Stack<bool>();
        var gdt = false;
        for (var i = 0; i < raw.Length;)
        {
            var ch = raw[i];
            if (ch == '{')
            {
                outer.Push(gdt);
                i++;
                continue;
            }
            if (ch == '}')
            {
                if (outer.Count > 0) gdt = outer.Pop();
                i++;
                continue;
            }
            if (ch != '\\')
            {
                AppendText(sb, ch, gdt);
                i++;
                continue;
            }
            if (i + 1 >= raw.Length) break;
            var code = raw[i + 1];
            switch (code)
            {
                case '\\':
                case '{':
                case '}':
                    sb.Append(code);
                    i += 2;
                    break;
                case '~':
                    sb.Append(' ');
                    i += 2;
                    break;
                case 'l':
                case 'L':
                case 'o':
                case 'O':
                case 'k':
                case 'K':
                    // Underline, overline and strike-through toggles.
                    i += 2;
                    break;
                case 'F':
                {
                    var end = raw.IndexOf(';', i + 2);
                    if (end < 0)
                    {
                        sb.Append('\\');
                        i++;
                        break;
                    }
                    // A font name can carry style flags: \FArial|b0|i0|c0|p34;
                    var name = raw[(i + 2)..end];
                    var bar = name.IndexOf('|');
                    if (bar >= 0) name = name[..bar];
                    gdt = IsGdtFont(name);
                    i = end + 1;
                    break;
                }
                case 'f':
                case 'H':
                case 'W':
                case 'Q':
                case 'C':
                case 'c':
                case 'T':
                case 'A':
                case 'p':
                {
                    // Font family, height, width factor, oblique, colour, tracking,
                    // alignment, paragraph: none change the glyphs.
                    var end = raw.IndexOf(';', i + 2);
                    if (end < 0)
                    {
                        sb.Append('\\');
                        i++;
                        break;
                    }
                    i = end + 1;
                    break;
                }
                case 'S':
                {
                    // Stacked text: \S1/2; or \S+0.1^-0.2; — keep the parts, joined by a slash.
                    var end = raw.IndexOf(';', i + 2);
                    if (end < 0)
                    {
                        sb.Append('\\');
                        i++;
                        break;
                    }
                    for (var j = i + 2; j < end; j++)
                        AppendText(sb, raw[j] is '^' or '#' ? '/' : raw[j], gdt);
                    i = end + 1;
                    break;
                }
                case 'U':
                case 'u':
                    // \U+XXXX stays for DecodeSpecial.
                    sb.Append('\\').Append(code);
                    i += 2;
                    break;
                default:
                    sb.Append('\\');
                    i++;
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>Decode an MTEXT value: inline formatting first, then drafting control codes.</summary>
    private static string DecodeMText(string? raw)
    {
        var s = DecodeMTextFormat(raw ?? "");
        if (s.Contains('\r')) s = s.Replace("\r\n", "\n").Replace('\r', '\n');
        return DecodeSpecial(s);
    }

    /// <summary>Sum of advances of a decoded string in glyph units.</summary>
    private static double AdvanceUnits(string s, bool mono)
    {
        double w = 0;
        for (var i = 0; i < s.Length; i++)
        {
            var cp = CodeAt(s, i);
            if (cp > 0xffff) i++;
            w += mono ? TextFont.MonoAdvance : GlyphAt(cp).Advance;
        }
        return w;
    }

    /// <summary>Width of a text string in world units.</summary>
    public static double MeasureText(string value, double h, double widthFactor = 1, string font = "sans") =>
        AdvanceUnits(DecodeSpecial(value), font == "mono") * h * widthFactor;

    /// <summary>Slant limit: obliquing angles are limited to ±85 degrees, as in AutoCAD.</summary>
    private static readonly double MaxTan = Math.Tan(85 * Math.PI / 180);

    private static double Slant(double a)
    {
        var t = Math.Tan(a);
        return double.IsFinite(t) ? Math.Clamp(t, -MaxTan, MaxTan) : 0;
    }

    private sealed class Params
    {
        public required double H;
        public required double Wf;
        public required double Tan;
        public required bool Mono;
        public required double Rot;
    }

    /// <summary>Resolve font, width factor and oblique from the entity, then the style.</summary>
    private static Params ParamsOf(double h0, double rot, double widthFactor, double oblique, TextStyle? style)
    {
        var font = style?.Font ?? "sans";
        return new Params
        {
            H = h0 > 0 ? h0 : 1,
            Wf = widthFactor > 0 ? widthFactor : style is { WidthFactor: > 0 } ? style.WidthFactor : 1,
            Tan = Slant(oblique != 0 ? oblique : style?.Oblique ?? 0),
            Mono = font == "mono",
            Rot = rot,
        };
    }

    /// <summary>
    /// Append the strokes of decoded string s. A glyph-space point (u, v), where u
    /// includes the pen position, maps to (a*u + c*v + e, b*u + d*v + f).
    /// </summary>
    private static void Emit(string s, bool mono, double a, double b, double c, double d, double e, double f, List<double[]> output)
    {
        double pen = 0;
        for (var i = 0; i < s.Length; i++)
        {
            var cp = CodeAt(s, i);
            if (cp > 0xffff) i++;
            var glyph = GlyphAt(cp);
            double sc = 1, sh = pen;
            if (mono)
            {
                sc = glyph.MonoScale;
                sh = pen + glyph.MonoShift;
            }
            foreach (var stroke in glyph.Strokes)
            {
                var pts = new double[stroke.Length];
                for (var j = 0; j + 1 < stroke.Length; j += 2)
                {
                    var u = stroke[j] * sc + sh;
                    var v = stroke[j + 1];
                    pts[j] = a * u + c * v + e;
                    pts[j + 1] = b * u + d * v + f;
                }
                output.Add(pts);
            }
            pen += mono ? TextFont.MonoAdvance : glyph.Advance;
        }
    }

    /// <summary>Corners of local rectangle [x0, x1] x [y0, y1] rotated by (cs, sn) about (x, y), shear-free.</summary>
    private static double[] RectCorners(double x, double y, double cs, double sn, double x0, double y0, double x1, double y1) =>
    [
        x + cs * x0 - sn * y0,
        y + sn * x0 + cs * y0,
        x + cs * x1 - sn * y0,
        y + sn * x1 + cs * y0,
        x + cs * x1 - sn * y1,
        y + sn * x1 + cs * y1,
        x + cs * x0 - sn * y1,
        y + sn * x0 + cs * y1,
    ];

    /// <summary>
    /// Underline, overline and strike-through runs of a raw text value as
    /// (kind, from, to) in glyph units along the decoded string, or null.
    /// </summary>
    private static List<(char Kind, double From, double To)>? DecorRuns(string raw, bool mono)
    {
        if (!raw.Contains("%%")) return null;
        var open = new Dictionary<char, double>();
        var runs = new List<(char Kind, double From, double To)>();
        double pen = 0;
        var last = 0;
        foreach (Match m in SpecialRe.Matches(raw))
        {
            pen += AdvanceUnits(raw[last..m.Index], mono);
            last = m.Index + m.Length;
            char? k = m.Groups[1].Success ? char.ToLowerInvariant(m.Groups[1].Value[0]) : null;
            if (k is { } kk && DecorY.ContainsKey(kk))
            {
                if (!open.TryGetValue(kk, out var from)) open[kk] = pen;
                else
                {
                    if (pen > from) runs.Add((kk, from, pen));
                    open.Remove(kk);
                }
            }
            else pen += AdvanceUnits(DecodeSpecial(m.Value), mono);
        }
        pen += AdvanceUnits(raw[last..], mono);
        foreach (var (k, from) in open) if (pen > from) runs.Add((k, from, pen));
        return runs.Count > 0 ? runs : null;
    }

    private sealed class TextFrame
    {
        public required string Str;
        public required Params P;
        public required double A, B, C, D, E, F;
        public required double[] Box;
    }

    /// <summary>Alignment, transform and box of a single-line text entity.</summary>
    private static TextFrame FrameOf(TextEntity ent, TextStyle? style)
    {
        var p = ParamsOf(ent.H, ent.Rot, ent.WidthFactor, ent.Oblique, style);
        var str = DecodeSpecial(ent.Value);
        var (h, wf, tan) = (p.H, p.Wf, p.Tan);
        var units = AdvanceUnits(str, p.Mono);
        var w = units * h * wf;
        var ax = ent.Halign switch { "center" => w / 2, "right" => w, _ => 0 };
        var va = ent.Valign;
        var ay = va switch
        {
            "bottom" => TextFont.Descender * h,
            "middle" => h / 2,
            "top" => h,
            _ => 0,
        };
        var cs = Math.Cos(p.Rot);
        var sn = Math.Sin(p.Rot);
        var x = ent.X;
        var y = ent.Y;
        var a = cs * h * wf;
        var b = sn * h * wf;
        var c = (cs * tan - sn) * h;
        var d = (sn * tan + cs) * h;
        var e = x - cs * ax + sn * ay;
        var f = y - sn * ax - cs * ay;
        // Box: advance width by descender..cap height, sheared like the glyphs.
        var box = new double[8];
        (double U, double V)[] corners = [(0, TextFont.Descender), (units, TextFont.Descender), (units, 1), (0, 1)];
        for (var i = 0; i < 4; i++)
        {
            box[i * 2] = a * corners[i].U + c * corners[i].V + e;
            box[i * 2 + 1] = b * corners[i].U + d * corners[i].V + f;
        }
        return new TextFrame { Str = str, P = p, A = a, B = b, C = c, D = d, E = e, F = f, Box = box };
    }

    /// <summary>
    /// Lay out a 'text' entity. `style` is an optional text style supplying
    /// font, and widthFactor/oblique when the entity has none.
    /// </summary>
    public static TextLayoutResult LayoutText(TextEntity ent, TextStyle? style)
    {
        var fr = FrameOf(ent, style);
        var strokes = new List<double[]>();
        Emit(fr.Str, fr.P.Mono, fr.A, fr.B, fr.C, fr.D, fr.E, fr.F, strokes);
        foreach (var (k, u0, u1) in DecorRuns(ent.Value ?? "", fr.P.Mono) ?? [])
        {
            var v = DecorY[k];
            strokes.Add([fr.A * u0 + fr.C * v + fr.E, fr.B * u0 + fr.D * v + fr.F,
                         fr.A * u1 + fr.C * v + fr.E, fr.B * u1 + fr.D * v + fr.F]);
        }
        return new TextLayoutResult { Strokes = strokes, Box = fr.Box };
    }

    /// <summary>
    /// Split decoded mtext into lines. Paragraphs break at '\n'; with limit > 0
    /// (glyph units) words wrap at spaces and overlong words break between
    /// characters.
    /// </summary>
    private static (List<string> Texts, List<double> Widths) WrapLines(string str, double limit, bool mono)
    {
        var texts = new List<string>();
        var widths = new List<double>();
        var spaceW = mono ? TextFont.MonoAdvance : TextFont.Glyphs[TextFont.SpaceGlyph].Advance;
        const double eps = 1e-9;
        foreach (var para in str.Split('\n'))
        {
            if (!(limit > 0))
            {
                texts.Add(para);
                widths.Add(AdvanceUnits(para, mono));
                continue;
            }
            string? line = null;
            double lw = 0;
            foreach (var rawWord in para.Split(' '))
            {
                var word = rawWord;
                var ww = AdvanceUnits(word, mono);
                if (line != null)
                {
                    if (lw + spaceW + ww <= limit + eps)
                    {
                        line += " " + word;
                        lw += spaceW + ww;
                        continue;
                    }
                    // Spaces at a break belong to neither line: one that does not fit
                    // does not start a new line, and the line ends without them.
                    if (word.Length == 0) continue;
                    var trimmed = line.TrimEnd(' ');
                    texts.Add(trimmed);
                    widths.Add(lw - (line.Length - trimmed.Length) * spaceW);
                }
                if (ww > limit + eps)
                {
                    // Break the word: fill each line with as many characters as fit (at least one).
                    var piece = "";
                    double pw = 0;
                    foreach (var rune in word.EnumerateRunes())
                    {
                        var cw = mono ? TextFont.MonoAdvance : GlyphAt(rune.Value).Advance;
                        if (piece.Length > 0 && pw + cw > limit + eps)
                        {
                            texts.Add(piece);
                            widths.Add(pw);
                            piece = "";
                            pw = 0;
                        }
                        piece += rune.ToString();
                        pw += cw;
                    }
                    word = piece;
                    ww = pw;
                }
                line = word;
                lw = ww;
            }
            texts.Add(line ?? "");
            widths.Add(lw);
        }
        return (texts, widths);
    }

    private static readonly Dictionary<char, double> AttachX = new() { ['l'] = 0, ['c'] = 0.5, ['r'] = 1 };
    private static readonly Dictionary<char, double> AttachY = new() { ['t'] = 0, ['m'] = 0.5, ['b'] = 1 };

    private sealed class MTextFrame
    {
        public required Params P;
        public required List<string> Texts;
        public required List<double> Widths;
        public required int N;
        public required double Pitch;
        public required double FrameW;
        public required double Fx;
        public required double Left;
        public required double Top;
        public required double Cs;
        public required double Sn;
        public required double X;
        public required double Y;
        public required double[] Box;
    }

    /// <summary>Lines, line placement and box of an mtext entity.</summary>
    private static MTextFrame MTextFrameOf(MTextEntity ent, TextStyle? style)
    {
        var p = ParamsOf(ent.H, ent.Rot, 0, 0, style);
        var (h, wf) = (p.H, p.Wf);
        // Paragraph breaks are '\n' in the model (readers turn MTEXT's \P into
        // it); a backslash left in the value is a real one, as in C:\Projects.
        var str = DecodeMText(ent.Value);
        var width = ent.Width > 0 ? ent.Width : 0;
        var (texts, widths) = WrapLines(str, width / (h * wf), p.Mono);
        var n = texts.Count;
        var pitch = LinePitch * h * (ent.LineSpacing > 0 ? ent.LineSpacing : 1);
        var boxH = (n - 1) * pitch + h * (1 - TextFont.Descender);
        double maxW = 0;
        foreach (var w in widths) if (w > maxW) maxW = w;
        maxW *= h * wf;
        var frameW = Math.Max(width, maxW);
        var at = string.IsNullOrEmpty(ent.Attach) ? "tl" : ent.Attach;
        var fx = AttachX.GetValueOrDefault(at[^1]);
        var fy = AttachY.GetValueOrDefault(at[0]);
        var left = -fx * frameW;
        var top = fy * boxH;
        var cs = Math.Cos(p.Rot);
        var sn = Math.Sin(p.Rot);
        var x = ent.X;
        var y = ent.Y;
        var box = RectCorners(x, y, cs, sn, left, top - boxH, left + frameW, top);
        return new MTextFrame
        {
            P = p, Texts = texts, Widths = widths, N = n, Pitch = pitch, FrameW = frameW,
            Fx = fx, Left = left, Top = top, Cs = cs, Sn = sn, X = x, Y = y, Box = box,
        };
    }

    /// <summary>
    /// Lay out an 'mtext' entity: word wrap at `width` (0 = none), paragraphs at
    /// '\n', placement by `Attach` and line pitch LINE_PITCH * h * lineSpacing.
    /// </summary>
    public static MTextLayoutResult LayoutMText(MTextEntity ent, TextStyle? style)
    {
        var fr = MTextFrameOf(ent, style);
        var (h, wf, tan) = (fr.P.H, fr.P.Wf, fr.P.Tan);
        var strokes = new List<double[]>();
        var a = fr.Cs * h * wf;
        var b = fr.Sn * h * wf;
        var c = (fr.Cs * tan - fr.Sn) * h;
        var d = (fr.Sn * tan + fr.Cs) * h;
        for (var i = 0; i < fr.N; i++)
        {
            var lx = fr.Left + fr.Fx * (fr.FrameW - fr.Widths[i] * h * wf);
            var ly = fr.Top - h - i * fr.Pitch;
            Emit(fr.Texts[i], fr.P.Mono, a, b, c, d, fr.X + fr.Cs * lx - fr.Sn * ly, fr.Y + fr.Sn * lx + fr.Cs * ly, strokes);
        }
        return new MTextLayoutResult { Strokes = strokes, Box = fr.Box, Lines = fr.N };
    }

    /// <summary>
    /// Each line of an 'mtext' entity as single-line text placement:
    /// (value, x, y, halign), (x, y) being the alignment point on the line's
    /// baseline. Laying these out as 'text' reproduces LayoutMText's strokes.
    /// </summary>
    public static List<MTextLine> MTextLines(MTextEntity ent, TextStyle? style)
    {
        var fr = MTextFrameOf(ent, style);
        var halign = fr.Fx == 0.5 ? "center" : fr.Fx == 1 ? "right" : "left";
        var lx = fr.Left + fr.Fx * fr.FrameW;
        var output = new List<MTextLine>(fr.N);
        for (var i = 0; i < fr.N; i++)
        {
            var ly = fr.Top - fr.P.H - i * fr.Pitch;
            output.Add(new MTextLine(fr.Texts[i], fr.X + fr.Cs * lx - fr.Sn * ly, fr.Y + fr.Sn * lx + fr.Cs * ly, halign));
        }
        return output;
    }

    /// <summary>Axis-aligned [minX, minY, maxX, maxY] of a flat point list.</summary>
    private static double[] Extent(double[] pts)
    {
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
        double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
        for (var i = 0; i + 1 < pts.Length; i += 2)
        {
            var px = pts[i];
            var py = pts[i + 1];
            if (px < x0) x0 = px;
            if (px > x1) x1 = px;
            if (py < y0) y0 = py;
            if (py > y1) y1 = py;
        }
        return [x0, y0, x1, y1];
    }

    /// <summary>
    /// Quick bounds [minX, minY, maxX, maxY] of a 'text' or 'mtext' entity from
    /// its box, without building strokes.
    /// </summary>
    public static double[] TextBounds(Entity ent, TextStyle? style) => ent switch
    {
        MTextEntity mt => Extent(MTextFrameOf(mt, style).Box),
        TextEntity t => Extent(FrameOf(t, style).Box),
        _ => throw new ArgumentException("TextBounds expects a text or mtext entity", nameof(ent)),
    };
}
