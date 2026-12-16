// System-font glyph fallback: code points the built-in stroke font does not
// cover (Korean in the wing bracket tolerance table, CJK in general) are drawn
// from an installed typeface instead of the fallback box.

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Tests;

public class SystemGlyphTests
{
    /// <summary>String from code points (keeps the source ASCII-only).</summary>
    private static string Ch(params int[] cps) => string.Concat(cps.Select(char.ConvertFromUtf32));

    private static double[] Bounds(List<double[]> strokes)
    {
        var b = new[] { double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity };
        foreach (var s in strokes)
            for (var i = 0; i + 1 < s.Length; i += 2)
            {
                b[0] = Math.Min(b[0], s[i]);
                b[1] = Math.Min(b[1], s[i + 1]);
                b[2] = Math.Max(b[2], s[i]);
                b[3] = Math.Max(b[3], s[i + 1]);
            }
        return b;
    }

    [Fact]
    public void ResolvesHangulAndHanFromSystemTypefaces()
    {
        // 공 (gong, U+ACF5), 차 (cha, U+CC28) from the tolerance table; 中 (U+4E2D).
        foreach (var cp in new[] { 0xACF5, 0xCC28, 0x4E2D })
        {
            var g = SystemGlyphs.Resolve(cp);
            Assert.NotNull(g);
            Assert.Equal(cp, g!.Code);
            Assert.NotEmpty(g.Strokes);
            // Real outlines, not the 5-point box.
            Assert.True(g.Strokes.Sum(s => s.Length) > 10, $"U+{cp:X4}");
            Assert.True(g.Advance > TextFont.Glyphs[TextFont.FallbackGlyph].Advance + 0.2, $"U+{cp:X4}");
            Assert.True(g.Bounds[3] > 0.5 && g.Bounds[3] < 1.6, $"U+{cp:X4}");
            Assert.True(g.Bounds[3] - g.Bounds[1] > 0.5, $"U+{cp:X4}");
        }
    }

    [Fact]
    public void TheBuiltInFontStillWinsForCoveredCharacters()
    {
        var a = TextFont.Glyphs[TextFont.GlyphIndex('A')];
        var layout = TextLayout.LayoutText(new TextEntity { Value = "A", H = 1 }, null);
        Assert.Equal(a.Strokes.Count, layout.Strokes.Count);
        Assert.Equal(a.Strokes[0], layout.Strokes[0]);
        Assert.Equal(a.Advance, layout.Box[2], 9);
    }

    [Fact]
    public void StillFallsBackToTheBoxWhenNoTypefaceCoversACodePoint()
    {
        const int unassigned = 0x10FFFF;
        Assert.Null(SystemGlyphs.Resolve(unassigned));
        var layout = TextLayout.LayoutText(new TextEntity { Value = Ch(unassigned), H = 1 }, null);
        var box = Assert.Single(layout.Strokes);
        Assert.Equal(TextFont.Glyphs[TextFont.FallbackGlyph].Strokes[0], box);
    }

    [Fact]
    public void LayoutDrawsFallbackGlyphsAsOutlinesAndMeasuresTheirAdvance()
    {
        var gong = SystemGlyphs.Resolve(0xACF5);
        Assert.NotNull(gong);
        var layout = TextLayout.LayoutText(new TextEntity { Value = Ch(0xACF5), H = 2 }, null);
        Assert.True(layout.Strokes.Count >= 2);        Assert.All(layout.Strokes, s =>
        {
            Assert.True(s.Length >= 4);
            Assert.All(s, v => Assert.True(double.IsFinite(v)));
        });
        var b = Bounds(layout.Strokes);
        // Scaled by the text height: ink above the baseline, inside a sane band.
        Assert.True(b[3] > 1 && b[3] < 3.2);
        Assert.Equal(gong!.Advance * 2, TextLayout.MeasureText(Ch(0xACF5), 2), 9);
        Assert.Equal(gong.Advance * 2, layout.Box[2], 9);
    }

    [Fact]
    public void MixedTextAddsFallbackAdvancesToStrokeAdvances()
    {
        var text = Ch('2', '5', ' ', 0xC774, 0xD558); // "25 이하"
        var g1 = SystemGlyphs.Resolve(0xC774);
        var g2 = SystemGlyphs.Resolve(0xD558);
        Assert.NotNull(g1);
        Assert.NotNull(g2);
        double Adv(char c) => TextFont.Glyphs[TextFont.GlyphIndex(c)].Advance;
        var expected = (Adv('2') + Adv('5') + Adv(' ') + g1!.Advance + g2!.Advance) * 3;
        Assert.Equal(expected, TextLayout.MeasureText(text, 3), 9);
        var layout = TextLayout.LayoutText(new TextEntity { Value = text, H = 3 }, null);
        Assert.Equal(expected, layout.Box[2], 9);
    }

    [Fact]
    public void MTextWrappingUsesTheAdvanceOfFallbackGlyphs()
    {
        var gong = SystemGlyphs.Resolve(0xACF5);
        Assert.NotNull(gong);
        // Four glyphs of width gong.Advance in a box that fits three, not four.
        var ent = new MTextEntity { Value = Ch(0xACF5, 0xACF5, 0xACF5, 0xACF5), H = 1, Width = 3.5 * gong!.Advance };
        Assert.Equal(2, TextLayout.LayoutMText(ent, null).Lines);
    }
}
