// MTEXT inline formatting: brace groups and \F font switches, with the gdt.shx
// symbol font's character codes drawn as geometric tolerance symbols.

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Tests;

public class MTextFormatTests
{
    private static MTextEntity Mt(string value, double h = 1, double width = 0, string attach = "tl") =>
        new() { X = 0, Y = 0, H = h, Rot = 0, Value = value, Width = width, Attach = attach, LineSpacing = 1 };

    private static string Sym(char ch) => char.ConvertFromUtf32(GdtFont.Base + ch);

    private static List<string> Lines(string value, double width = 0) =>
        TextLayout.MTextLines(Mt(value, width: width), null).Select(l => l.Value).ToList();

    private static double Adv(char ch) => TextFont.Glyphs[TextFont.GlyphIndex(ch)].Advance;

    [Fact]
    public void TurnsTheToleranceTableCellsIntoSignAndStraightness()
    {
        // The cells of the general tolerance table in wing_bracket_right_B620.dwg.
        Assert.Equal(["\u00B10.25"], Lines("{\\Fgdt;`}\\Ftxt;0.25"));
        Assert.Equal([Sym('u')], Lines("{\\Fgdt;u}"));
        // h=2.5 tolerance cells: the plus/minus comes from the built-in font.
        Assert.Equal(["\u00B11.10"], Lines("{\\Fgdt;`}\\Ftxt;1.10"));
    }

    [Fact]
    public void MeasuresTheDecodedText()
    {
        var u = GdtFont.Resolve(GdtFont.Base + 'u');
        Assert.NotNull(u);
        var sym = TextLayout.LayoutMText(Mt(Sym('u'), h: 3.5, attach: "tc"), null);
        Assert.Equal(u!.Advance * 3.5, sym.Box[2] - sym.Box[0], 9);
        Assert.True(sym.Strokes.Count > 0);

        var cell = TextLayout.LayoutMText(Mt("{\\Fgdt;`}\\Ftxt;0.25", h: 2.5, attach: "tc"), null);
        var expect = (Adv('\u00B1') + Adv('0') + Adv('.') + Adv('2') + Adv('5')) * 2.5;
        Assert.Equal(expect, cell.Box[2] - cell.Box[0], 9);
    }

    [Fact]
    public void GdtFontCoversTheSymbolLetters()
    {
        foreach (var ch in "abcdefghijklmnoprtuvwxyz^")
        {
            var code = GdtFont.Encode(ch);
            Assert.NotNull(code);
            var g = GdtFont.Resolve(code!.Value);
            Assert.NotNull(g);
            Assert.NotEmpty(g!.Strokes);
            Assert.True(g.Strokes.Sum(s => s.Length) >= 4, $"{ch}");
            Assert.All(g.Strokes, s => Assert.All(s, v => Assert.True(double.IsFinite(v), $"{ch}")));
            Assert.True(g.Advance > 0.5 && g.Advance < 1.1, $"{ch}: {g.Advance}");
            Assert.True(g.Bounds[0] >= 0 && g.Bounds[2] <= g.Advance, $"{ch}");
            Assert.True(g.Bounds[1] >= 0 && g.Bounds[3] <= 1, $"{ch}");
            Assert.Equal(GdtFont.Base + ch, g.Code);
        }
        // Plus/minus and degree reuse the built-in drafting glyphs; unassigned letters pass through.
        Assert.Equal(0x00B1, GdtFont.Encode('`'));
        Assert.Equal(0x00B0, GdtFont.Encode('~'));
        Assert.Null(GdtFont.Encode('q'));
        Assert.Null(GdtFont.Encode('s'));
        Assert.Null(GdtFont.Encode('A'));
        Assert.Null(GdtFont.Encode('0'));
        Assert.Null(GdtFont.Resolve(GdtFont.Base + 'q'));
        Assert.Null(GdtFont.Resolve(0x41));
    }

    [Fact]
    public void GdtSymbolsDrawInsideTheirCells()
    {
        foreach (var ch in "abcdefghijklmnoprtuvwxyz^")
        {
            var g = GdtFont.Resolve(GdtFont.Encode(ch)!.Value)!;
            var layout = TextLayout.LayoutMText(Mt(Sym(ch), h: 2), null);
            double x0 = double.PositiveInfinity, x1 = double.NegativeInfinity, y0 = double.PositiveInfinity, y1 = double.NegativeInfinity;
            foreach (var s in layout.Strokes)
                for (var i = 0; i + 1 < s.Length; i += 2)
                {
                    x0 = Math.Min(x0, s[i]);
                    x1 = Math.Max(x1, s[i]);
                    y0 = Math.Min(y0, s[i + 1]);
                    y1 = Math.Max(y1, s[i + 1]);
                }
            Assert.True(x0 >= g.Bounds[0] * 2 - 1e-9 && x1 <= g.Bounds[2] * 2 + 1e-9, $"{ch}");
            // A top-attached single line has its baseline at y = -2; map back to glyph units.
            var gy0 = y0 / 2 + 1;
            var gy1 = y1 / 2 + 1;
            Assert.True(gy0 >= g.Bounds[1] - 1e-9 && gy1 <= g.Bounds[3] + 1e-9, $"{ch}");
            // Straightness (u) is a horizontal dash; every other symbol has real height.
            if (ch != 'u') Assert.True(y1 - y0 > 0.8, $"{ch} is too flat");
            else Assert.True(y1 - y0 < 1e-9, "u is a flat dash");
        }
    }

    [Fact]
    public void FontSwitchIsScopedToItsBraceGroup()
    {
        // Inside the outer gdt group, the inner \Ftxt group restores the normal font for 'u',
        // then the closing brace returns to the gdt font.
        var lines = Lines("{\\Fgdt;a{\\Ftxt;u}u}");
        Assert.Equal([Sym('a') + "u" + Sym('u')], lines);
        // Characters outside the group are unaffected by a \F inside it.
        Assert.Equal(["x" + Sym('c') + "y"], Lines("x{\\Fgdt;c}y"));
        // \Ftxt; at the top level turns the gdt font back off.
        Assert.Equal([Sym('b') + "u"], Lines("{\\Fgdt;b}\\Ftxt;u"));
        // Digits and capitals are not symbol codes, even in the gdt font.
        Assert.Equal([Sym('n') + "0.25 A"], Lines("{\\Fgdt;n}0.25 A"));
    }

    [Fact]
    public void FontNamesMayCarrySuffixesFlagsAndPaths()
    {
        Assert.Equal([Sym('e')], Lines("{\\Fgdt.shx;e}"));
        Assert.Equal([Sym('e')], Lines("{\\Fgdt|b0|i0;e}"));
        Assert.Equal([Sym('e')], Lines("{\\FGDT;e}"));
        Assert.Equal(["e"], Lines("{\\FArial|b0|i0|c0|p34;e}"));
        Assert.Equal(["e"], Lines("{\\Ftxt.shx;e}"));
    }

    [Fact]
    public void DropsParameterizedCodesAndKeepsText()
    {
        Assert.Equal(["abc"], Lines("\\H2.5;abc"));
        Assert.Equal(["big"], Lines("{\\H3x;\\W0.8;\\Q15;\\C1;\\T1.5;big}"));
        Assert.Equal(["1/2"], Lines("\\S1/2;"));
        Assert.Equal(["+0.1/-0.2"], Lines("\\S+0.1^-0.2;"));
        Assert.Equal(["a b"], Lines("a\\~b"));
        Assert.Equal(["plain"], Lines("{\\Lplain}"));
        Assert.Equal(["{x}"], Lines("\\{x\\}"));
        Assert.Equal(["a\\b"], Lines("a\\\\b"));
    }

    [Fact]
    public void LeavesUnknownEscapesAndPathsLiteral()
    {
        Assert.Equal(["See C:\\Projects\\Plans"], Lines("See C:\\Projects\\Plans"));
        Assert.Equal(1, TextLayout.LayoutMText(Mt("See C:\\Projects\\Plans"), null).Lines);
        Assert.Equal(["a\u00B1b"], Lines("a\\U+00B1b"));
        // Unbalanced closing brace is ignored; an unclosed group runs to the end.
        Assert.Equal(["ab"], Lines("ab}"));
        Assert.Equal([Sym('u') + "0"], Lines("{\\Fgdt;u0"));
    }

    [Fact]
    public void WrappingCountsTheSymbolAdvance()
    {
        var u = GdtFont.Resolve(GdtFont.Base + 'u')!.Advance;
        var text = "a" + Sym('u') + "a";
        // A line that fits "a" plus the symbol, but not the final "a".
        Assert.Equal(["a" + Sym('u'), "a"], Lines(text, Adv('a') + u + 0.01));
        // All three fit when the symbol's advance is counted.
        Assert.Equal([text], Lines(text, 2 * Adv('a') + u + 0.01));
    }

    [Fact]
    public void ExplodedLinesKeepRenderingTheSymbols()
    {
        // MTextLines values feed TEXT entities when an mtext is exploded; the
        // symbol code points measure and draw the same in both layouts.
        var line = TextLayout.MTextLines(Mt("{\\Fgdt;u}", h: 2.5, attach: "tc"), null)[0];
        var text = new TextEntity { X = line.X, Y = line.Y, H = 2.5, Value = line.Value, Halign = line.Halign };
        var a = TextLayout.LayoutMText(Mt("{\\Fgdt;u}", h: 2.5, attach: "tc"), null).Box;
        var b = TextLayout.LayoutText(text, null).Box;
        Assert.Equal((a[0] + a[2]) / 2, (b[0] + b[2]) / 2, 9);
        Assert.Equal(a[2] - a[0], b[2] - b[0], 9);
    }
}
