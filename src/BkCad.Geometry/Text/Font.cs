// Ported from reference/everything/src/cad/src/core/text/font.js (AGPL-3.0-only).
//
// Single-stroke (centerline) vector font for drafting text.
// Glyph space: the baseline is y = 0, cap height is 1, x-height is 0.7 and
// descenders reach -0.3. Text of height h is drawn by scaling glyph space
// by h. Every glyph is a list of open polylines; closed shapes repeat their
// first point. The reference packs everything into typed arrays; here the
// same data lives in plain glyph objects.

namespace BkCad.Geometry;

/// <summary>A single glyph: strokes in glyph units (x includes the left side bearing).</summary>
public sealed class Glyph
{
    public int Code;
    public double Advance;
    /// <summary>Ink bounds [minX, minY, maxX, maxY].</summary>
    public double[] Bounds = new double[4];
    public List<double[]> Strokes = new();
    /// <summary>For the 'mono' variant: x maps to x * MonoScale + MonoShift inside the cell.</summary>
    public double MonoScale = 1;
    public double MonoShift;
}

public static class TextFont
{
    public const double CapHeight = 1;
    public const double XHeight = 0.7;
    public const double Descender = -0.3;
    /// <summary>Fixed advance of the 'mono' variant.</summary>
    public const double MonoAdvance = 0.86;

    private const double Sb = 0.12;
    private const double Deg = Math.PI / 180;

    // Build-time helpers. Angles are in degrees, counter-clockwise from +X;
    // an arc runs from a0 to a1 in whichever direction the sign of (a1 - a0) gives.

    /// <summary>Points along an elliptical arc; 3 to 8 segments per quarter turn by size.</summary>
    private static double[] Arc(double cx, double cy, double rx, double ry, double a0, double a1)
    {
        var sweep = a1 - a0;
        var q = Math.Max(3, Math.Min(8, Math.Round(Math.Max(rx, ry) * 40)));
        var n = Math.Max(2, Math.Ceiling(Math.Abs(sweep) / 90 * q));
        var output = new List<double>();
        for (var i = 0; i <= n; i++)
        {
            var t = (a0 + sweep * i / n) * Deg;
            output.Add(cx + rx * Math.Cos(t));
            output.Add(cy + ry * Math.Sin(t));
        }
        return output.ToArray();
    }

    /// <summary>Closed ellipse starting at the top.</summary>
    private static double[] Ellipse(double cx, double cy, double rx, double ry) => Arc(cx, cy, rx, ry, 90, 450);

    /// <summary>A small closed ring used for dots (i, j, punctuation).</summary>
    private static double[] Dot(double x, double y) => Arc(x, y, 0.04, 0.04, 90, 450);

    /// <summary>Concatenate flat point lists into one polyline, dropping repeated joints.</summary>
    private static double[] Cat(params double[][] parts)
    {
        var output = new List<double>();
        foreach (var p in parts)
            for (var i = 0; i < p.Length; i += 2)
            {
                var n = output.Count;
                if (n > 0 && Math.Abs(output[n - 2] - p[i]) < 1e-9 && Math.Abs(output[n - 1] - p[i + 1]) < 1e-9) continue;
                output.Add(p[i]);
                output.Add(p[i + 1]);
            }
        return output.ToArray();
    }

    /// <summary>Mirror strokes left to right within a body of width w.</summary>
    private static double[][] Mirror(double[][] strokes, double w)
    {
        var output = new double[strokes.Length][];
        for (var k = 0; k < strokes.Length; k++)
        {
            var s = strokes[k];
            var t = new double[s.Length];
            for (var i = 0; i < s.Length; i++) t[i] = (i & 1) == 1 ? s[i] : w - s[i];
            output[k] = t;
        }
        return output;
    }

    /// <summary>Scale then translate strokes.</summary>
    private static double[][] Xform(double[][] strokes, double k, double dx, double dy)
    {
        var output = new double[strokes.Length][];
        for (var j = 0; j < strokes.Length; j++)
        {
            var s = strokes[j];
            var t = new double[s.Length];
            for (var i = 0; i < s.Length; i++) t[i] = (i & 1) == 1 ? s[i] * k + dy : s[i] * k + dx;
            output[j] = t;
        }
        return output;
    }

    private sealed class Def
    {
        public int Cp;
        public double Width;
        public List<double[]> Strokes = new();
        public double Lsb = Sb;
        public double Rsb = Sb;
    }

    private static readonly List<Def> Defs = new();

    private static void Def_(int cp, double width, List<double[]> strokes, double lsb = Sb, double rsb = Sb) =>
        Defs.Add(new Def { Cp = cp, Width = width, Strokes = strokes, Lsb = lsb, Rsb = rsb });

    private static void Def_(char ch, double width, List<double[]> strokes, double lsb = Sb, double rsb = Sb) =>
        Def_((int)ch, width, strokes, lsb, rsb);

    // Shared shapes.
    private static readonly double[] Bowl = Ellipse(0.27, 0.35, 0.27, 0.35);
    private static readonly double[] Arch = Cat(Arc(0.26, 0.44, 0.26, 0.26, 180, 0), [0.52, 0]);
    private static readonly double[] PBowl = Cat([0, 1, 0.34, 1], Arc(0.34, 0.74, 0.26, 0.26, 90, -90), [0, 0.48]);
    private static readonly double[] CommaTail = [0.08, 0.04, 0, -0.15];
    private static readonly double[][] Brace =
    [
        Cat(
            Arc(0.3, 0.88, 0.12, 0.12, 90, 180),
            Arc(0, 0.52, 0.18, 0.12, 0, -90),
            Arc(0, 0.28, 0.18, 0.12, 90, 0),
            Arc(0.3, -0.08, 0.12, 0.12, 180, 270)),
    ];
    private static readonly double[][] Paren = [Arc(0.32, 0.4, 0.32, 0.66, 115, 245)];
    private static readonly double ParenW = 0.32 - 0.32 * Math.Cos(115 * Deg);
    private static readonly double[][] Less = [[0.55, 0.85, 0, 0.5, 0.55, 0.15]];

    private static readonly double[][][] Digits =
    [
        [Ellipse(0.28, 0.5, 0.28, 0.5)],
        [[0.1, 0.82, 0.3, 1, 0.3, 0]],
        [Cat(Arc(0.28, 0.72, 0.27, 0.28, 160, -40), [0, 0, 0.56, 0])],
        [Cat(Arc(0.27, 0.76, 0.25, 0.24, 150, -90), Arc(0.28, 0.26, 0.28, 0.26, 90, -150)), [0.14, 0.52, 0.27, 0.52]],
        [[0.42, 0, 0.42, 1, 0, 0.3, 0.56, 0.3]],
        [Cat([0.5, 1, 0.07, 1], Arc(0.28, 0.33, 0.28, 0.33, 155, -150))],
        [Cat(Arc(0.28, 0.5, 0.28, 0.5, 55, 180), Arc(0.28, 0.32, 0.28, 0.32, 180, 540))],
        [[0, 1, 0.56, 1, 0.18, 0]],
        [Ellipse(0.28, 0.76, 0.24, 0.24), Ellipse(0.28, 0.26, 0.28, 0.26)],
        [Cat(Arc(0.28, 0.5, 0.28, 0.5, 235, 360), Arc(0.28, 0.68, 0.28, 0.32, 0, 360))],
    ];

    public static readonly int FallbackGlyph;
    public static readonly int SpaceGlyph;
    public static readonly Glyph[] Glyphs;

    private static readonly int[] Ascii = new int[128];
    private static readonly Dictionary<int, int> Extra = new();

    static TextFont()
    {
        // Uncovered ASCII code points must fall back to the box, not to glyph 0.
        Array.Fill(Ascii, -1);

        // Space and punctuation.
        Def_(' ', 0.26, []);
        Def_('!', 0, [new double[] { 0, 1, 0, 0.28 }, Dot(0, 0.04)]);
        Def_('"', 0.18, [new double[] { 0, 1, 0, 0.75 }, new double[] { 0.18, 1, 0.18, 0.75 }]);
        Def_('#', 0.68,
        [
            new double[] { 0.18, 0.05, 0.28, 0.95 },
            new double[] { 0.4, 0.05, 0.5, 0.95 },
            new double[] { 0, 0.33, 0.62, 0.33 },
            new double[] { 0.06, 0.67, 0.68, 0.67 },
        ]);
        Def_('$', 0.58,
        [
            Cat(Arc(0.29, 0.67, 0.26, 0.18, 25, 270), Arc(0.29, 0.32, 0.29, 0.17, 90, -155)),
            new double[] { 0.29, 1, 0.29, 0 },
        ]);
        Def_('%', 0.66, [Ellipse(0.14, 0.8, 0.14, 0.17), Ellipse(0.52, 0.2, 0.14, 0.17), new double[] { 0.62, 1, 0.04, 0 }]);
        Def_('&', 0.66,
        [
            Cat(new double[] { 0.66, 0 }, Arc(0.27, 0.8, 0.17, 0.2, 225, -45), Arc(0.27, 0.24, 0.26, 0.24, 135, 370), new double[] { 0.6, 0.42 }),
        ]);
        Def_('\'', 0, [new double[] { 0, 1, 0, 0.75 }]);
        Def_('(', ParenW, Paren.ToList());
        Def_(')', ParenW, Mirror(Paren, ParenW).ToList());
        Def_('*', 0.5,
        [
            new double[] { 0.25, 0.95, 0.25, 0.45 },
            new double[] { 0.0335, 0.825, 0.4665, 0.575 },
            new double[] { 0.0335, 0.575, 0.4665, 0.825 },
        ]);
        Def_('+', 0.6, [new double[] { 0.3, 0.2, 0.3, 0.8 }, new double[] { 0, 0.5, 0.6, 0.5 }]);
        Def_(',', 0.08, [Dot(0.04, 0.04), CommaTail]);
        Def_('-', 0.4, [new double[] { 0, 0.45, 0.4, 0.45 }]);
        Def_('.', 0.08, [Dot(0.04, 0.04)]);
        Def_('/', 0.45, [new double[] { 0, 0, 0.45, 1 }]);
        for (var d = 0; d <= 9; d++) Def_('0' + d, 0.56, [.. Digits[d]]);
        Def_(':', 0.08, [Dot(0.04, 0.5), Dot(0.04, 0.04)]);
        Def_(';', 0.08, [Dot(0.04, 0.5), Dot(0.04, 0.04), CommaTail]);
        Def_('<', 0.55, [.. Less]);
        Def_('=', 0.6, [new double[] { 0, 0.36, 0.6, 0.36 }, new double[] { 0, 0.64, 0.6, 0.64 }]);
        Def_('>', 0.55, Mirror(Less, 0.55).ToList());
        Def_('?', 0.54, [Cat(Arc(0.27, 0.74, 0.27, 0.26, 160, -30), new double[] { 0.27, 0.42, 0.27, 0.28 }), Dot(0.27, 0.04)]);
        Def_('@', 0.9,
        [
            Ellipse(0.42, 0.45, 0.17, 0.2),
            Cat(new double[] { 0.59, 0.65, 0.59, 0.36 }, Arc(0.7415, 0.36, 0.1515, 0.12, 180, 360), Arc(0.45, 0.45, 0.45, 0.5, -10.37, 290)),
        ]);

        // Capitals.
        Def_('A', 0.7, [new double[] { 0, 0, 0.35, 1, 0.7, 0 }, new double[] { 0.105, 0.3, 0.595, 0.3 }]);
        Def_('B', 0.615,
        [
            new double[] { 0, 0, 0, 1 },
            Cat(new double[] { 0, 1, 0.32, 1 }, Arc(0.32, 0.765, 0.235, 0.235, 90, -90), new double[] { 0, 0.53 }),
            Cat(new double[] { 0, 0.53, 0.35, 0.53 }, Arc(0.35, 0.265, 0.265, 0.265, 90, -90), new double[] { 0, 0 }),
        ]);
        Def_('C', 0.65, [Arc(0.36, 0.5, 0.36, 0.5, 42, 318)]);
        Def_('D', 0.65, [Cat(new double[] { 0, 0, 0, 1, 0.3, 1 }, Arc(0.3, 0.5, 0.35, 0.5, 90, -90), new double[] { 0, 0 })]);
        Def_('E', 0.56, [new double[] { 0.56, 1, 0, 1, 0, 0, 0.56, 0 }, new double[] { 0, 0.52, 0.46, 0.52 }]);
        Def_('F', 0.56, [new double[] { 0.56, 1, 0, 1, 0, 0 }, new double[] { 0, 0.52, 0.46, 0.52 }]);
        Def_('G', 0.72, [Cat(Arc(0.36, 0.5, 0.36, 0.5, 42, 360), new double[] { 0.42, 0.5 })]);
        Def_('H', 0.62, [new double[] { 0, 0, 0, 1 }, new double[] { 0.62, 0, 0.62, 1 }, new double[] { 0, 0.52, 0.62, 0.52 }]);
        Def_('I', 0, [new double[] { 0, 0, 0, 1 }]);
        Def_('J', 0.46, [Cat(new double[] { 0.46, 1 }, Arc(0.23, 0.25, 0.23, 0.25, 0, -180))]);
        Def_('K', 0.62, [new double[] { 0, 0, 0, 1 }, new double[] { 0.6, 1, 0, 0.38 }, new double[] { 0.2, 0.587, 0.62, 0 }]);
        Def_('L', 0.54, [new double[] { 0, 1, 0, 0, 0.54, 0 }]);
        Def_('M', 0.76, [new double[] { 0, 0, 0, 1, 0.38, 0.22, 0.76, 1, 0.76, 0 }]);
        Def_('N', 0.62, [new double[] { 0, 0, 0, 1, 0.62, 0, 0.62, 1 }]);
        Def_('O', 0.74, [Ellipse(0.37, 0.5, 0.37, 0.5)]);
        Def_('P', 0.6, [new double[] { 0, 0, 0, 1 }, PBowl]);
        Def_('Q', 0.76, [Ellipse(0.37, 0.5, 0.37, 0.5), new double[] { 0.44, 0.22, 0.76, -0.06 }]);
        Def_('R', 0.62, [new double[] { 0, 0, 0, 1 }, PBowl, new double[] { 0.3, 0.48, 0.62, 0 }]);
        Def_('S', 0.62, [Cat(Arc(0.31, 0.75, 0.28, 0.25, 25, 270), Arc(0.31, 0.25, 0.31, 0.25, 90, -155))]);
        Def_('T', 0.64, [new double[] { 0, 1, 0.64, 1 }, new double[] { 0.32, 1, 0.32, 0 }]);
        Def_('U', 0.62, [Cat(new double[] { 0, 1 }, Arc(0.31, 0.31, 0.31, 0.31, 180, 360), new double[] { 0.62, 1 })]);
        Def_('V', 0.66, [new double[] { 0, 1, 0.33, 0, 0.66, 1 }]);
        Def_('W', 0.9, [new double[] { 0, 1, 0.22, 0, 0.45, 0.78, 0.68, 0, 0.9, 1 }]);
        Def_('X', 0.62, [new double[] { 0, 1, 0.62, 0 }, new double[] { 0, 0, 0.62, 1 }]);
        Def_('Y', 0.64, [new double[] { 0, 1, 0.32, 0.5, 0.64, 1 }, new double[] { 0.32, 0.5, 0.32, 0 }]);
        Def_('Z', 0.6, [new double[] { 0, 1, 0.6, 1, 0, 0, 0.6, 0 }]);

        Def_('[', 0.2, [new double[] { 0.2, 1, 0, 1, 0, -0.2, 0.2, -0.2 }]);
        Def_('\\', 0.45, [new double[] { 0, 1, 0.45, 0 }]);
        Def_(']', 0.2, [new double[] { 0, 1, 0.2, 1, 0.2, -0.2, 0, -0.2 }]);
        Def_('^', 0.5, [new double[] { 0, 0.7, 0.25, 1, 0.5, 0.7 }]);
        Def_('_', 0.6, [new double[] { 0, -0.15, 0.6, -0.15 }], 0.05, 0.05);
        Def_('`', 0.12, [new double[] { 0, 1, 0.12, 0.85 }]);

        // Lowercase.
        Def_('a', 0.54, [Bowl, new double[] { 0.54, 0.7, 0.54, 0 }]);
        Def_('b', 0.54, [new double[] { 0, 1, 0, 0 }, Bowl]);
        Def_('c', 0.5, [Arc(0.27, 0.35, 0.27, 0.35, 40, 320)]);
        Def_('d', 0.54, [Bowl, new double[] { 0.54, 1, 0.54, 0 }]);
        Def_('e', 0.54, [Cat(new double[] { 0, 0.35 }, Arc(0.27, 0.35, 0.27, 0.35, 0, 320))]);
        Def_('f', 0.44, [Cat(new double[] { 0.14, 0 }, Arc(0.32, 0.82, 0.18, 0.18, 180, 60)), new double[] { 0, 0.7, 0.36, 0.7 }]);
        Def_('g', 0.54, [Bowl, Cat(new double[] { 0.54, 0.7 }, Arc(0.27, -0.1, 0.27, 0.2, 0, -155))]);
        Def_('h', 0.52, [new double[] { 0, 1, 0, 0 }, Arch]);
        Def_('i', 0, [new double[] { 0, 0.7, 0, 0 }, Dot(0, 0.92)]);
        Def_('j', 0.2, [Cat(new double[] { 0.2, 0.7 }, Arc(0.05, -0.15, 0.15, 0.15, 0, -160)), Dot(0.2, 0.92)], 0.06);
        Def_('k', 0.52, [new double[] { 0, 1, 0, 0 }, new double[] { 0.5, 0.7, 0, 0.24 }, new double[] { 0.17, 0.396, 0.52, 0 }]);
        Def_('l', 0, [new double[] { 0, 1, 0, 0 }]);
        Def_('m', 0.8,
        [
            new double[] { 0, 0.7, 0, 0 },
            Cat(Arc(0.2, 0.5, 0.2, 0.2, 180, 0), new double[] { 0.4, 0 }),
            Cat(Arc(0.6, 0.5, 0.2, 0.2, 180, 0), new double[] { 0.8, 0 }),
        ]);
        Def_('n', 0.52, [new double[] { 0, 0.7, 0, 0 }, Arch]);
        Def_('o', 0.54, [Bowl]);
        Def_('p', 0.54, [new double[] { 0, 0.7, 0, -0.3 }, Bowl]);
        Def_('q', 0.54, [Bowl, new double[] { 0.54, 0.7, 0.54, -0.3 }]);
        Def_('r', 0.42, [new double[] { 0, 0.7, 0, 0 }, Arc(0.28, 0.42, 0.28, 0.28, 180, 60)]);
        Def_('s', 0.5, [Cat(Arc(0.25, 0.53, 0.23, 0.17, 25, 270), Arc(0.25, 0.18, 0.25, 0.18, 90, -155))]);
        Def_('t', 0.4, [Cat(new double[] { 0.14, 0.92 }, Arc(0.32, 0.15, 0.18, 0.15, 180, 290)), new double[] { 0, 0.7, 0.36, 0.7 }]);
        Def_('u', 0.52, [Cat(new double[] { 0, 0.7 }, Arc(0.26, 0.26, 0.26, 0.26, 180, 360)), new double[] { 0.52, 0.7, 0.52, 0 }]);
        Def_('v', 0.56, [new double[] { 0, 0.7, 0.28, 0, 0.56, 0.7 }]);
        Def_('w', 0.76, [new double[] { 0, 0.7, 0.18, 0, 0.38, 0.55, 0.58, 0, 0.76, 0.7 }]);
        Def_('x', 0.52, [new double[] { 0, 0.7, 0.52, 0 }, new double[] { 0, 0, 0.52, 0.7 }]);
        Def_('y', 0.56, [new double[] { 0, 0.7, 0.28, 0 }, new double[] { 0.56, 0.7, 0.16, -0.3 }]);
        Def_('z', 0.5, [new double[] { 0, 0.7, 0.5, 0.7, 0, 0, 0.5, 0 }]);

        Def_('{', 0.3, [.. Brace]);
        Def_('|', 0, [new double[] { 0, 1, 0, -0.2 }]);
        Def_('}', 0.3, Mirror(Brace, 0.3).ToList());
        Def_('~', 0.6, [Cat(Arc(0.15, 0.5, 0.15, 0.1, 180, 0), Arc(0.45, 0.5, 0.15, 0.1, 180, 360))]);

        // Drafting symbols and a few extras.
        Def_(0x00b0, 0.26, [Ellipse(0.13, 0.86, 0.13, 0.13)]);
        Def_(0x00b1, 0.6, [new double[] { 0.3, 0.3, 0.3, 0.9 }, new double[] { 0, 0.6, 0.6, 0.6 }, new double[] { 0, 0.1, 0.6, 0.1 }]);
        Def_(0x2300, 0.76, [Ellipse(0.38, 0.5, 0.34, 0.34), new double[] { 0, 0.05, 0.76, 0.95 }]);
        Def_(0x00b2, 0.31, [.. Xform(Digits[2], 0.55, 0, 0.45)], 0.08, 0.08);
        Def_(0x00b3, 0.31, [.. Xform(Digits[3], 0.55, 0, 0.45)], 0.08, 0.08);
        Def_(0x00d7, 0.5, [new double[] { 0, 0.25, 0.5, 0.75 }, new double[] { 0, 0.75, 0.5, 0.25 }]);

        // Latin letters with diacritics: the base letter plus a mark drawn
        // above it (clear of its ink) or below the baseline. i and j lose
        // their dot.
        var marks = new Dictionary<int, Func<double, double, List<double[]>>>
        {
            [0x300] = (c, y) => [new double[] { c - 0.09, y + 0.17, c + 0.05, y }],
            [0x301] = (c, y) => [new double[] { c - 0.05, y, c + 0.09, y + 0.17 }],
            [0x302] = (c, y) => [new double[] { c - 0.13, y, c, y + 0.15, c + 0.13, y }],
            [0x303] = (c, y) =>
            [
                Cat(Arc(c - 0.07, y + 0.07, 0.07, 0.06, 180, 0), Arc(c + 0.07, y + 0.07, 0.07, 0.06, 180, 360)),
            ],
            [0x304] = (c, y) => [new double[] { c - 0.14, y + 0.07, c + 0.14, y + 0.07 }],
            [0x306] = (c, y) => [Arc(c, y + 0.15, 0.12, 0.13, 180, 360)],
            [0x307] = (c, y) => [Dot(c, y + 0.07)],
            [0x308] = (c, y) => [Dot(c - 0.1, y + 0.07), Dot(c + 0.1, y + 0.07)],
            [0x30a] = (c, y) => [Ellipse(c, y + 0.09, 0.08, 0.08)],
            [0x30b] = (c, y) =>
            [
                new double[] { c - 0.11, y, c - 0.01, y + 0.17 },
                new double[] { c + 0.03, y, c + 0.13, y + 0.17 },
            ],
            [0x30c] = (c, y) => [new double[] { c - 0.13, y + 0.15, c, y, c + 0.13, y + 0.15 }],
        };
        var marksBelow = new Dictionary<int, Func<double, double, List<double[]>>>
        {
            [0x326] = (c, _) => [new double[] { c + 0.03, -0.07, c - 0.03, -0.2 }],
            [0x327] = (c, _) => [new double[] { c, 0, c, -0.07, c + 0.08, -0.12, c + 0.03, -0.2, c - 0.06, -0.2 }],
            [0x328] = (c, w) => [new double[] { w, 0, w - 0.08, -0.08, w - 0.06, -0.17, w + 0.04, -0.2 }],
        };
        {
            var byCp = Defs.ToDictionary(d => d.Cp);
            void Add(int cp)
            {
                var s = char.ConvertFromUtf32(cp).Normalize(System.Text.NormalizationForm.FormD);
                var baseCp = s.Length > 0 ? s[0] : '\0';
                var markCp = s.Length > 1 ? s[1] : '\0';
                var more = s.Length > 2;
                if (baseCp == '\0' || more || !byCp.TryGetValue(baseCp, out var d) || baseCp > 0x7a) return;
                if (!marks.ContainsKey(markCp) && !marksBelow.ContainsKey(markCp)) return;
                var strokes = baseCp is 'i' or 'j' ? d.Strokes.Take(1).ToList() : new List<double[]>(d.Strokes);
                double top = 0, bottom = 0;
                foreach (var st in strokes)
                    for (var k = 1; k < st.Length; k += 2)
                    {
                        top = Math.Max(top, st[k]);
                        bottom = Math.Min(bottom, st[k]);
                    }
                var c = d.Width / 2;
                List<double[]> extra;
                if (marks.TryGetValue(markCp, out var markFn)) extra = markFn(c, top + 0.08);
                else if (bottom < -0.01) return;
                else extra = marksBelow[markCp](c, d.Width);
                Def_(cp, d.Width, [.. strokes, .. extra], d.Lsb, d.Rsb);
            }
            for (var cp = 0xc0; cp <= 0x17f; cp++) Add(cp);
            for (var cp = 0x218; cp <= 0x21b; cp++) Add(cp);
        }

        // Letters without a decomposition, Greek letters used in engineering,
        // and common symbols and punctuation.
        double[] ETail(double x) => Cat(new double[] { x, 0.35, x + 0.54, 0.35 }, Arc(x + 0.27, 0.35, 0.27, 0.35, 0, 320));
        double[] COpen(double x) => Arc(x + 0.36, 0.5, 0.36, 0.5, 90, 270);
        Def_(0x131, 0, [new double[] { 0, 0.7, 0, 0 }]);
        Def_(0xdf, 0.54,
        [
            Cat(
                new double[] { 0, 0, 0, 0.76 },
                Arc(0.21, 0.76, 0.21, 0.24, 180, 0),
                new double[] { 0.16, 0.52 },
                Arc(0.26, 0.26, 0.28, 0.26, 90, -140)),
        ]);
        Def_(0xc6, 1,
        [
            new double[] { 0, 0, 0.5, 1, 1, 1 },
            new double[] { 0.5, 1, 0.5, 0, 1, 0 },
            new double[] { 0.5, 0.52, 0.92, 0.52 },
            new double[] { 0.2, 0.4, 0.5, 0.4 },
        ]);
        Def_(0xe6, 1.08, [Bowl, new double[] { 0.54, 0.7, 0.54, 0 }, ETail(0.54)]);
        Def_(0x152, 1.1,
        [
            Cat(new double[] { 0.62, 1, 0.36, 1 }, COpen(0), new double[] { 0.62, 0 }),
            new double[] { 1.1, 1, 0.62, 1, 0.62, 0, 1.1, 0 },
            new double[] { 0.62, 0.52, 1.02, 0.52 },
        ]);
        Def_(0x153, 1.08, [Bowl, ETail(0.54)]);
        Def_(0xd8, 0.74, [Ellipse(0.37, 0.5, 0.37, 0.5), new double[] { 0.04, 0, 0.7, 1 }]);
        Def_(0xf8, 0.54, [Bowl, new double[] { 0.02, 0, 0.52, 0.7 }]);
        Def_(0x141, 0.54, [new double[] { 0, 1, 0, 0, 0.54, 0 }, new double[] { -0.08, 0.4, 0.16, 0.58 }]);
        Def_(0x142, 0, [new double[] { 0, 1, 0, 0 }, new double[] { -0.1, 0.42, 0.1, 0.62 }]);
        Def_(0x110, 0.65,
        [
            Cat(new double[] { 0, 0, 0, 1, 0.3, 1 }, Arc(0.3, 0.5, 0.35, 0.5, 90, -90), new double[] { 0, 0 }),
            new double[] { -0.08, 0.5, 0.2, 0.5 },
        ]);
        Def_(0x111, 0.6, [Bowl, new double[] { 0.54, 1, 0.54, 0 }, new double[] { 0.38, 0.86, 0.66, 0.86 }]);
        Def_(0xb5, 0.52, [new double[] { 0, 0.7, 0, -0.3 }, Arc(0.26, 0.26, 0.26, 0.26, 180, 360), new double[] { 0.52, 0.7, 0.52, 0 }]);
        Def_(0x394, 0.7, [new double[] { 0, 0, 0.35, 1, 0.7, 0, 0, 0 }]);
        Def_(0x3a3, 0.58, [new double[] { 0.58, 1, 0, 1, 0.3, 0.5, 0, 0, 0.58, 0 }]);
        Def_(0x3a9, 0.72, [Cat(new double[] { 0, 0, 0.24, 0 }, Arc(0.36, 0.56, 0.36, 0.44, 238, -58), new double[] { 0.48, 0, 0.72, 0 })]);
        Def_(0x3c0, 0.56, [new double[] { 0, 0.7, 0.56, 0.7 }, new double[] { 0.14, 0.7, 0.14, 0 }, new double[] { 0.42, 0.7, 0.42, 0 }]);
        Def_(0x20ac, 0.66, [Arc(0.4, 0.5, 0.34, 0.5, 42, 318), new double[] { 0, 0.6, 0.5, 0.6 }, new double[] { 0, 0.4, 0.46, 0.4 }]);
        Def_(0xa3, 0.58,
        [
            Cat(Arc(0.37, 0.78, 0.2, 0.22, 10, 180), new double[] { 0.17, 0.25, 0.05, 0, 0.58, 0 }),
            new double[] { 0, 0.48, 0.42, 0.48 },
        ]);
        Def_(0xa5, 0.64,
        [
            new double[] { 0, 1, 0.32, 0.5, 0.64, 1 },
            new double[] { 0.32, 0.5, 0.32, 0 },
            new double[] { 0.1, 0.38, 0.54, 0.38 },
            new double[] { 0.1, 0.2, 0.54, 0.2 },
        ]);
        Def_(0xa2, 0.5, [Arc(0.27, 0.35, 0.27, 0.35, 40, 320), new double[] { 0.27, 0.82, 0.27, -0.12 }]);
        Def_(0xa9, 0.9, [Ellipse(0.45, 0.5, 0.45, 0.5), Arc(0.47, 0.5, 0.2, 0.24, 42, 318)]);
        Def_(0xae, 0.9,
        [
            Ellipse(0.45, 0.5, 0.45, 0.5),
            new double[] { 0.32, 0.24, 0.32, 0.76 },
            Cat(new double[] { 0.32, 0.76, 0.48, 0.76 }, Arc(0.48, 0.64, 0.12, 0.12, 90, -90), new double[] { 0.32, 0.52 }),
            new double[] { 0.46, 0.52, 0.6, 0.24 },
        ]);
        Def_(0x2122, 0.7,
        [
            new double[] { 0, 1, 0.3, 1 },
            new double[] { 0.15, 1, 0.15, 0.6 },
            new double[] { 0.4, 0.6, 0.4, 1, 0.55, 0.75, 0.7, 1, 0.7, 0.6 },
        ]);
        double[][] guillemet =
        [
            [0.22, 0.6, 0, 0.35, 0.22, 0.1],
            [0.48, 0.6, 0.26, 0.35, 0.48, 0.1],
        ];
        Def_(0xab, 0.48, [.. guillemet]);
        Def_(0xbb, 0.48, Mirror(guillemet, 0.48).ToList());
        Def_(0xb7, 0.08, [Dot(0.04, 0.45)]);
        Def_(0xb9, 0.31, [.. Xform(Digits[1], 0.55, 0, 0.45)], 0.08, 0.08);
        Def_(0xf7, 0.6, [new double[] { 0, 0.5, 0.6, 0.5 }, Dot(0.3, 0.75), Dot(0.3, 0.25)]);
        Def_(0xa1, 0, [Dot(0, 0.66), new double[] { 0, 0.42, 0, -0.3 }]);
        // Inverted '?' turned about the middle of the x-height.
        var question = Defs.First(d => d.Cp == 0x3f).Strokes;
        Def_(0xbf, 0.54, question.Select(st =>
        {
            var t = new double[st.Length];
            for (var i = 0; i < st.Length; i++) t[i] = (i & 1) == 1 ? 0.7 - st[i] : 0.54 - st[i];
            return t;
        }).ToList());
        Def_(0x2013, 0.5, [new double[] { 0, 0.45, 0.5, 0.45 }]);
        Def_(0x2014, 0.9, [new double[] { 0, 0.45, 0.9, 0.45 }]);
        Def_(0x2026, 0.56, [Dot(0.04, 0.04), Dot(0.28, 0.04), Dot(0.52, 0.04)]);
        Def_(0x2022, 0.2, [Ellipse(0.1, 0.45, 0.1, 0.1)]);

        // Fallback box for characters the font does not cover.
        Def_(-1, 0.6, [new double[] { 0, 0, 0.6, 0, 0.6, 1, 0, 1, 0, 0 }]);

        // Aliases: code points drawn with another glyph.
        (int From, int To)[] aliases =
        [
            (0x00a0, 0x20), (0x2205, 0x2300), (0x2009, 0x20), (0x202f, 0x20),
            (0x2010, 0x2d), (0x2011, 0x2d), (0x2212, 0x2d),
            (0x2018, 0x27), (0x2019, 0x27), (0x201a, 0x2c), (0x2032, 0x27),
            (0x201c, 0x22), (0x201d, 0x22), (0x2033, 0x22),
            (0x3bc, 0xb5), (0x2126, 0x3a9), (0x2206, 0x394), (0xd0, 0x110),
        ];

        // Packing.
        var count = Defs.Count;
        Glyphs = new Glyph[count];
        for (var g = 0; g < count; g++)
        {
            var d = Defs[g];
            var glyph = new Glyph { Code = d.Cp, Advance = d.Lsb + d.Width + d.Rsb };
            double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
            double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
            foreach (var s in d.Strokes)
            {
                var t = new double[s.Length];
                for (var i = 0; i < s.Length; i += 2)
                {
                    var x = s[i] + d.Lsb;
                    var y = s[i + 1];
                    t[i] = x;
                    t[i + 1] = y;
                    if (x < x0) x0 = x;
                    if (x > x1) x1 = x;
                    if (y < y0) y0 = y;
                    if (y > y1) y1 = y;
                }
                glyph.Strokes.Add(t);
            }
            if (double.IsPositiveInfinity(x0)) { x0 = 0; y0 = 0; x1 = 0; y1 = 0; }
            glyph.Bounds = [x0, y0, x1, y1];
            // Narrow glyphs whose ink would crowd the fixed cell, then center them.
            var room = MonoAdvance - 2 * Sb;
            var scale = x1 - x0 > room ? room / (x1 - x0) : 1;
            glyph.MonoScale = scale;
            glyph.MonoShift = (MonoAdvance - glyph.Advance * scale) / 2;
            Glyphs[g] = glyph;
            if (d.Cp >= 0 && d.Cp < 128) Ascii[d.Cp] = g;
            else if (d.Cp >= 0) Extra[d.Cp] = g;
        }
        FallbackGlyph = count - 1;
        SpaceGlyph = Ascii[32];
        for (var i = 0; i < 32; i++) Ascii[i] = SpaceGlyph;
        foreach (var (from, to) in aliases) Extra[from] = to < 128 ? Ascii[to] : Extra[to];
    }

    /// <summary>Glyph index for a code point; control characters map to the space, unknown ones to the box.</summary>
    public static int GlyphIndex(int cp)
    {
        if (cp < 128 && cp >= 0)
        {
            var g = Ascii[cp];
            return g < 0 ? FallbackGlyph : g;
        }
        return Extra.TryGetValue(cp, out var e) ? e : FallbackGlyph;
    }

    /// <summary>True when the font draws this code point with its own glyph.</summary>
    public static bool HasGlyph(int cp) => GlyphIndex(cp) != FallbackGlyph;

    /// <summary>Advance width of glyph g in glyph units for font 'sans' or 'mono'.</summary>
    public static double GlyphAdvance(int g, string font = "sans") =>
        font == "mono" ? MonoAdvance : Glyphs[g].Advance;

    /// <summary>Strokes of a code point in glyph units (proportional placement).</summary>
    public static List<double[]> GlyphStrokes(int cp) => Glyphs[GlyphIndex(cp)].Strokes;
}
