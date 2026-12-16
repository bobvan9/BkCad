// Stroke glyphs for the symbols of AutoCAD's gdt.shx font (geometric dimensioning
// and tolerancing). MTEXT switches to that font with \F codes and types
// lower-case letters or a few punctuation marks for the symbols; Layout maps
// those characters to private-use code points that resolve here, so measuring,
// wrapping and painting handle a symbol like any other glyph.
//
// Glyph space matches TextFont: baseline y = 0, cap height 1, y up.

namespace BkCad.Geometry;

public static class GdtFont
{
    /// <summary>Private-use base of the symbol code points: Base + the gdt.shx character.</summary>
    public const int Base = 0xF0000;
    private const double Sb = 0.1;
    private const double Deg = Math.PI / 180;

    private static readonly Dictionary<char, Glyph> Symbols = new();

    /// <summary>
    /// Code point that draws the symbol for a character typed in the gdt font,
    /// or null when the font has no symbol for it. The plus/minus and degree
    /// codes reuse the built-in drafting glyphs.
    /// </summary>
    public static int? Encode(char ch) => ch switch
    {
        '`' => 0x00B1,
        '~' => 0x00B0,
        _ => Symbols.ContainsKey(ch) ? Base + ch : null,
    };

    /// <summary>Symbol glyph for a code point produced by Encode, or null.</summary>
    public static Glyph? Resolve(int cp)
    {
        if (cp <= Base || cp > Base + 0xFFFF) return null;
        var ch = (char)(cp - Base);
        return Symbols.TryGetValue(ch, out var g) ? g : null;
    }

    private static double[] Arc(double cx, double cy, double rx, double ry, double a0, double a1)
    {
        var sweep = a1 - a0;
        var n = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / 12));
        var output = new double[(n + 1) * 2];
        for (var i = 0; i <= n; i++)
        {
            var t = (a0 + sweep * i / n) * Deg;
            output[i * 2] = cx + rx * Math.Cos(t);
            output[i * 2 + 1] = cy + ry * Math.Sin(t);
        }
        return output;
    }

    private static double[] Ellipse(double cx, double cy, double rx, double ry) => Arc(cx, cy, rx, ry, 90, 450);

    private static double[] Cat(params double[][] parts)
    {
        var output = new List<double>();
        foreach (var p in parts)
            for (var i = 0; i + 1 < p.Length; i += 2)
            {
                var n = output.Count;
                if (n > 0 && Math.Abs(output[n - 2] - p[i]) < 1e-9 && Math.Abs(output[n - 1] - p[i + 1]) < 1e-9) continue;
                output.Add(p[i]);
                output.Add(p[i + 1]);
            }
        return output.ToArray();
    }

    // Shaft from (bx, by) to the tip (tx, ty) and its two head barbs.
    private static double[][] Arrow(double bx, double by, double tx, double ty, double wing = 0.2, double spread = 22)
    {
        var vx = bx - tx;
        var vy = by - ty;
        var l = Math.Sqrt(vx * vx + vy * vy);
        vx /= l;
        vy /= l;
        var c = Math.Cos(spread * Deg);
        var s = Math.Sin(spread * Deg);
        return
        [
            [bx, by, tx, ty],
            [tx, ty, tx + wing * (vx * c - vy * s), ty + wing * (vx * s + vy * c)],
            [tx, ty, tx + wing * (vx * c + vy * s), ty + wing * (-vx * s + vy * c)],
        ];
    }

    // Two parallel lines slanting up to the right, tangent to the circle at (cx, cy).
    private static double[][] SlantTangents(double cx, double cy, double r, double gap, double half)
    {
        double tx = 0.335, ty = 0.942;
        var l = Math.Sqrt(tx * tx + ty * ty);
        tx /= l;
        ty /= l;
        double d = r + gap;
        double[] Line(double sign)
        {
            var ox = cx + ty * d * sign;
            var oy = cy - tx * d * sign;
            return [ox - tx * half, oy - ty * half, ox + tx * half, oy + ty * half];
        }
        return [Line(1), Line(-1)];
    }

    private static void Def(char ch, params double[][] strokes)
    {
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
        double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
        foreach (var s in strokes)
            for (var i = 0; i + 1 < s.Length; i += 2)
            {
                if (s[i] < x0) x0 = s[i];
                if (s[i] > x1) x1 = s[i];
                if (s[i + 1] < y0) y0 = s[i + 1];
                if (s[i + 1] > y1) y1 = s[i + 1];
            }
        var dx = Sb - x0;
        var moved = new List<double[]>(strokes.Length);
        foreach (var s in strokes)
        {
            var t = new double[s.Length];
            for (var i = 0; i < s.Length; i += 2)
            {
                t[i] = s[i] + dx;
                t[i + 1] = s[i + 1];
            }
            moved.Add(t);
        }
        var glyph = new Glyph
        {
            Code = Base + ch,
            Advance = x1 - x0 + 2 * Sb,
            Bounds = [x0 + dx, y0, x1 + dx, y1],
            Strokes = moved,
        };
        var room = TextFont.MonoAdvance - 2 * 0.12;
        var scale = x1 - x0 > room ? room / (x1 - x0) : 1;
        glyph.MonoScale = scale;
        glyph.MonoShift = (TextFont.MonoAdvance - glyph.Advance * scale) / 2;
        Symbols[ch] = glyph;
    }

    static GdtFont()
    {
        // a angularity, b perpendicularity, c flatness
        Def('a', [[0, 0.12, 0.46, 0.12], [0, 0.12, 0.38, 0.88]]);
        Def('b', [[0.21, 0.12, 0.21, 0.88], [0, 0.12, 0.42, 0.12]]);
        Def('c', [[0, 0.14, 0.40, 0.14, 0.56, 0.86, 0.16, 0.86, 0, 0.14]]);
        // d profile of a surface: a dome closed by its base line
        Def('d', [Cat(Arc(0.30, 0.10, 0.30, 0.72, 0, 180), [0, 0.10, 0.60, 0.10])]);
        // e circularity, f parallelism
        Def('e', [Ellipse(0.32, 0.50, 0.32, 0.32)]);
        Def('f', [[0.02, 0.10, 0.24, 0.90], [0.28, 0.10, 0.50, 0.90]]);
        // g cylindricity: a circle between two slanted tangent lines
        Def('g', [Ellipse(0.36, 0.50, 0.20, 0.20), .. SlantTangents(0.36, 0.50, 0.20, 0.05, 0.32)]);
        // h circular runout: one arrow
        Def('h', Arrow(0.06, 0.12, 0.50, 0.82));
        // i symmetry: three horizontal lines, the middle one longer
        Def('i', [[0, 0.50, 0.56, 0.50], [0.10, 0.82, 0.46, 0.82], [0.10, 0.18, 0.46, 0.18]]);
        // j position: circle with crosshair
        Def('j', [Ellipse(0.32, 0.50, 0.26, 0.26), [0, 0.50, 0.64, 0.50], [0.32, 0.18, 0.32, 0.82]]);
        // k profile of a line: open arc
        Def('k', [Arc(0.34, 0.20, 0.34, 0.62, 0, 180)]);
        // l least material condition (L in a circle), m maximum material condition (M in a circle)
        Def('l', [Ellipse(0.36, 0.50, 0.36, 0.36), [0.26, 0.66, 0.26, 0.34, 0.46, 0.34]]);
        Def('m', [Ellipse(0.38, 0.50, 0.38, 0.36), [0.22, 0.34, 0.22, 0.66, 0.38, 0.44, 0.54, 0.66, 0.54, 0.34]]);
        // n diameter
        Def('n', [Ellipse(0.31, 0.50, 0.25, 0.25), [0, 0.12, 0.62, 0.88]]);
        // o square
        Def('o', [[0, 0.16, 0.52, 0.16, 0.52, 0.84, 0, 0.84, 0, 0.16]]);
        // p projected tolerance (P in a circle)
        Def('p', [Ellipse(0.36, 0.50, 0.36, 0.36),
            Cat([0.26, 0.34, 0.26, 0.66, 0.38, 0.66], Arc(0.38, 0.585, 0.10, 0.075, 90, -90), [0.26, 0.51])]);
        // r concentricity: two circles
        Def('r', [Ellipse(0.34, 0.50, 0.34, 0.34), Ellipse(0.34, 0.50, 0.14, 0.14)]);
        // t total runout: two arrows from a shared base line
        Def('t', [[0, 0.14, 0.26, 0.14], .. Arrow(0, 0.14, 0.34, 0.74), .. Arrow(0.26, 0.14, 0.60, 0.74)]);
        // u straightness
        Def('u', [[0, 0.50, 0.52, 0.50]]);
        // v counterbore, w countersink
        Def('v', [[0, 0.74, 0, 0.14, 0.44, 0.14, 0.44, 0.74]]);
        Def('w', [[0, 0.74, 0.22, 0.14, 0.44, 0.74]]);
        // x depth
        Def('x', [[0, 0.86, 0.44, 0.86], [0.22, 0.86, 0.22, 0.14], [0.07, 0.36, 0.22, 0.14, 0.37, 0.36]]);
        // y taper, z slope
        Def('y', [[0, 0.14, 0.58, 0.50, 0, 0.86, 0, 0.14]]);
        Def('z', [[0, 0.14, 0.56, 0.14, 0.56, 0.56, 0, 0.14]]);
        // ^ arc length
        Def('^', [Arc(0.30, 0.20, 0.30, 0.58, 0, 180)]);
    }
}
