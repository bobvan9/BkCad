// Ported from reference/everything/src/cad/tests/text-font.test.js.
// Stroke-font coverage and metrics: printable ASCII, drafting symbols,
// accented Latin, the fallback box, control characters, em-box bounds,
// vertical metrics and the mono cell (core/text/font.js).
//
// The reference's "packs into typed arrays" test is JS-specific (typed-array
// storage); the C# port stores plain glyph objects and has no equivalent.

using BkCad.Geometry;

namespace BkCad.Tests;

public class TextFontTests
{
    private static readonly int[] Ascii = Enumerable.Range(32, 95).ToArray();

    private static void Close(double a, double b, double eps) =>
        Assert.True(Math.Abs(a - b) <= eps, $"{a} should be {b} (eps {eps})");

    private static double Top(int cp) =>
        TextFont.GlyphStrokes(cp).SelectMany(s => s.Where((_, i) => (i & 1) == 1)).Max();

    private static int Glyph(int cp) => TextFont.GlyphIndex(cp);

    [Fact]
    public void HasAGlyphForEveryPrintableAsciiCharacter()
    {
        foreach (var c in Ascii) Assert.True(TextFont.HasGlyph(c), ((char)c).ToString());
    }

    [Fact]
    public void HasTheDraftingSymbols()
    {
        Assert.True(TextFont.HasGlyph(0x00b0));
        Assert.True(TextFont.HasGlyph(0x00b1));
        Assert.True(TextFont.HasGlyph(0x2300));
    }

    [Fact]
    public void DrawsAccentedLatinLettersAndCommonSymbols()
    {
        const string text = "ÀÉÎÕÜÅÇØßÆŒàéîõüåçøæœĄČĐĘĞŁŃŐŘŚŞŠŢŰŽąčđęğłńőřśşšţűžȘșȚț";
        const string symbols = "µΩΔΣπ€£¥¢©®™«»·¹÷¡¿–—…•‘’“”−";
        foreach (var ch in text + symbols) Assert.True(TextFont.HasGlyph(ch), ch.ToString());
        // Marks sit clear above the letter, and i loses its dot under one.
        Assert.True(Top('é') > Top('e') + 0.05);
        Assert.True(Top('É') > 1.05);
        Assert.True(Top('É') < 1.3);
        Assert.Equal(2, TextFont.GlyphStrokes(0xed).Count);
        // Typographic quotes and dashes reuse the ASCII glyphs.
        Assert.Equal(Glyph(39), Glyph(0x2019));
        Assert.Equal(Glyph(34), Glyph(0x201c));
        Assert.Equal(Glyph(45), Glyph(0x2212));
    }

    [Fact]
    public void FallsBackToTheBoxForUnknownCharacters()
    {
        Assert.Equal(TextFont.FallbackGlyph, Glyph(0x4e2d));
        Assert.Equal(TextFont.FallbackGlyph, Glyph(127));
        Assert.Single(TextFont.GlyphStrokes(0x4e2d));
    }

    [Fact]
    public void MapsControlCharactersToTheSpace()
    {
        Assert.Equal(TextFont.SpaceGlyph, Glyph(9));
        Assert.Equal(TextFont.SpaceGlyph, Glyph(10));
    }

    [Fact]
    public void GivesDistinctGlyphsToDistinctCharacters()
    {
        var seen = new HashSet<int>(Ascii.Select(Glyph));
        Assert.Equal(Ascii.Length, seen.Count);
    }

    [Fact]
    public void HasPositiveAdvancesAndFiniteCoordinates()
    {
        foreach (var g in TextFont.Glyphs) Assert.True(g.Advance > 0);
        foreach (var v in TextFont.Glyphs.SelectMany(g => g.Bounds)) Assert.True(double.IsFinite(v));
    }

    [Fact]
    public void KeepsStrokesWithinTheEmBoxAndNearTheAdvance()
    {
        foreach (var c in Ascii.Append(0xb0).Append(0xb1).Append(0x2300))
        {
            var g = Glyph(c);
            var b = TextFont.Glyphs[g].Bounds;
            var ch = ((char)c).ToString();
            Assert.True(b[1] >= TextFont.Descender - 1e-4, ch);
            Assert.True(b[3] <= 1 + 1e-4, ch);
            Assert.True(b[0] >= -0.1, ch);
            Assert.True(b[2] <= TextFont.Glyphs[g].Advance + 0.05, ch);
        }
    }

    [Fact]
    public void DrawsInkForEveryNonSpaceCharacterWithPolylinesOfTwoPlusPoints()
    {
        foreach (var c in Ascii)
        {
            var strokes = TextFont.GlyphStrokes(c);
            if (c == 32)
            {
                Assert.Empty(strokes);
                continue;
            }
            Assert.True(strokes.Count > 0, ((char)c).ToString());
            foreach (var s in strokes) Assert.True(s.Length >= 4);
        }
    }

    [Fact]
    public void UsesTheExpectedVerticalMetrics()
    {
        double TopOf(char ch) => TextFont.Glyphs[Glyph(ch)].Bounds[3];
        double BottomOf(char ch) => TextFont.Glyphs[Glyph(ch)].Bounds[1];
        Close(TopOf('H'), 1, 5e-5);
        Close(BottomOf('H'), 0, 5e-5);
        Close(TopOf('x'), 0.7, 5e-5);
        Close(BottomOf('p'), -0.3, 5e-5);
        Close(TopOf('O'), 1, 5e-5);
    }

    [Fact]
    public void BuildsCurvesFromManyPoints()
    {
        var o = TextFont.GlyphStrokes(79);
        var stroke = Assert.Single(o);
        Assert.True(stroke.Length / 2 >= 32);
        // Closed loop: last point repeats the first.
        Close(stroke[0], stroke[^2], 5e-5);
        Close(stroke[1], stroke[^1], 5e-5);
    }

    [Fact]
    public void HasTabularDigits()
    {
        var a = TextFont.Glyphs[Glyph(48)].Advance;
        for (var c = 49; c <= 57; c++) Assert.Equal(a, TextFont.Glyphs[Glyph(c)].Advance);
    }

    [Fact]
    public void FitsEveryGlyphIntoTheMonoCell()
    {
        Assert.Equal(TextFont.MonoAdvance, TextFont.GlyphAdvance(Glyph(87), "mono"));
        Assert.Equal(TextFont.MonoAdvance, TextFont.GlyphAdvance(Glyph(105), "mono"));
        foreach (var g in TextFont.Glyphs)
        {
            var x0 = g.Bounds[0] * g.MonoScale + g.MonoShift;
            var x1 = g.Bounds[2] * g.MonoScale + g.MonoShift;
            Assert.True(x0 >= -0.05);
            Assert.True(x1 <= TextFont.MonoAdvance + 0.05);
        }
    }
}
