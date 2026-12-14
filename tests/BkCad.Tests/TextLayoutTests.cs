// Ported from reference/everything/src/cad/tests/text-layout.test.js.
// Single-line text layout: control codes, measuring, alignment, rotation,
// oblique and width factor, bounds (core/text/layout.js + core/text/font.js).

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Tests;

public class TextLayoutTests
{
    private static double Adv(char ch) => TextFont.Glyphs[TextFont.GlyphIndex(ch)].Advance;

    private static TextEntity T(string value = "HELLO", double x = 0, double y = 0, double h = 2, double rot = 0,
        string halign = "left", string valign = "baseline", double widthFactor = 1, double oblique = 0) =>
        new()
        {
            X = x, Y = y, H = h, Rot = rot, Value = value, Halign = halign, Valign = valign,
            WidthFactor = widthFactor, Oblique = oblique,
        };

    private static double[] StrokeBounds(List<double[]> strokes)
    {
        var b = new[] { double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity };
        foreach (var s in strokes)
            for (var i = 0; i < s.Length; i += 2)
            {
                b[0] = Math.Min(b[0], s[i]);
                b[1] = Math.Min(b[1], s[i + 1]);
                b[2] = Math.Max(b[2], s[i]);
                b[3] = Math.Max(b[3], s[i + 1]);
            }
        return b;
    }

    private static void Close(double a, double b, double eps) =>
        Assert.True(Math.Abs(a - b) <= eps, $"{a} should be {b} (eps {eps})");

    [Fact]
    public void DecodesControlCodes()
    {
        Assert.Equal("45\u00B0", TextLayout.DecodeSpecial("45%%d"));
        Assert.Equal("\u00B10.05", TextLayout.DecodeSpecial("%%p0.05"));
        Assert.Equal("\u230020", TextLayout.DecodeSpecial("%%c20"));
        Assert.Equal("\u230020 \u00B0 \u00B1", TextLayout.DecodeSpecial("%%C20 %%D %%P"));
        Assert.Equal("50%", TextLayout.DecodeSpecial("50%%%"));
        Assert.Equal("\u00B0", TextLayout.DecodeSpecial("%%176"));
    }

    [Fact]
    public void DecodesUnicodeEscapes()
    {
        Assert.Equal("\u00B0", TextLayout.DecodeSpecial("\\U+00B0"));
        Assert.Equal("a\u2300b", TextLayout.DecodeSpecial("a\\u+2300b"));
    }

    [Fact]
    public void DrawsUnderlineOverlineAndStrikeThroughAsLines()
    {
        Assert.Equal("AB C D 50%u", TextLayout.DecodeSpecial("%%uAB%%u %%oC %%kD 50%%%u"));
        var plain = TextLayout.LayoutText(T("AB x CD"), null);
        var t = TextLayout.LayoutText(T("%%uAB%%u x %%oCD"), null);
        Assert.Equal(plain.Strokes.Count + 2, t.Strokes.Count);
        var under = t.Strokes[^2];
        var over = t.Strokes[^1];
        var ab = TextLayout.MeasureText("AB", 2);
        Assert.Equal(4, under.Length);
        Assert.Equal(0, under[0]);
        Close(under[1], -0.3, 1e-6);
        Close(under[2], ab, 1e-6);
        Close(under[3], -0.3, 1e-6);
        Assert.True(over[1] > 2);
        Close(over[2], TextLayout.MeasureText("AB x CD", 2), 1e-6);
    }

    [Fact]
    public void LeavesPlainTextAlone()
    {
        Assert.Equal("50% off", TextLayout.DecodeSpecial("50% off"));
        Assert.Equal("", TextLayout.DecodeSpecial(""));
        Assert.Equal("", TextLayout.DecodeSpecial(null));
    }

    [Fact]
    public void SumsAdvancesScaledByHeightAndWidthFactor()
    {
        Close(TextLayout.MeasureText("AB", 2), 2 * (Adv('A') + Adv('B')), 1e-6);
        Close(TextLayout.MeasureText("AB", 2, 0.5), Adv('A') + Adv('B'), 1e-6);
        Assert.Equal(0, TextLayout.MeasureText("", 2));
    }

    [Fact]
    public void MeasuresDecodedText()
    {
        Close(TextLayout.MeasureText("%%d", 1), Adv('\u00B0'), 1e-6);
    }

    [Fact]
    public void UsesFixedAdvancesForMono()
    {
        Close(TextLayout.MeasureText("iW", 3, 1, "mono"), 2 * 3 * TextFont.MonoAdvance, 1e-6);
    }

    [Fact]
    public void AnchorsBaselineLeftByDefault()
    {
        var w = TextLayout.MeasureText("HELLO", 2);
        var layout = TextLayout.LayoutText(T(x: 10, y: 5), null);
        var box = layout.Box;
        Close(box[0], 10, 1e-6);
        Close(box[1], 5 - 0.6, 1e-6);
        Close(box[4], 10 + w, 1e-6);
        Close(box[5], 7, 1e-6);
        Assert.NotEmpty(layout.Strokes);
        var b = StrokeBounds(layout.Strokes);
        Close(b[1], 5, 5e-5);
        Close(b[3], 7, 5e-5);
    }

    [Fact]
    public void CentersAndRightAligns()
    {
        var w = TextLayout.MeasureText("HELLO", 2);
        var c = TextLayout.LayoutText(T(halign: "center"), null).Box;
        Close((c[0] + c[2]) / 2, 0, 1e-6);
        Close(c[2] - c[0], w, 1e-6);
        var r = TextLayout.LayoutText(T(halign: "right"), null).Box;
        Close(r[2], 0, 1e-6);
        Close(r[0], -w, 1e-6);
    }

    [Fact]
    public void AlignsVertically()
    {
        Close(TextLayout.LayoutText(T(valign: "top"), null).Box[5], 0, 1e-6);
        var m = TextLayout.LayoutText(T(valign: "middle"), null).Box;
        Close(m[5], 1, 1e-6);
        Close(m[1], -1 - 0.6, 1e-6);
        Close(TextLayout.LayoutText(T(valign: "bottom"), null).Box[1], 0, 1e-6);
        // Middle-center ink is centred on the point for capitals.
        var b = StrokeBounds(TextLayout.LayoutText(T(halign: "center", valign: "middle"), null).Strokes);
        Close((b[1] + b[3]) / 2, 0, 5e-5);
    }

    [Fact]
    public void RotatesAboutTheAlignmentPoint()
    {
        var w = TextLayout.MeasureText("HELLO", 2);
        var layout = TextLayout.LayoutText(T(x: 1, y: 1, rot: Math.PI / 2), null);
        var box = layout.Box;
        // Baseline runs up the +Y axis; the cap line is to the left.
        Close(box[0], 1 + 0.6, 1e-6);
        Close(box[1], 1, 1e-6);
        Close(box[2], 1 + 0.6, 1e-6);
        Close(box[3], 1 + w, 1e-6);
        Close(box[4], 1 - 2, 1e-6);
        var b = StrokeBounds(layout.Strokes);
        Close(b[0], -1, 5e-5);
        Close(b[2], 1, 5e-5);
    }

    [Fact]
    public void KeepsStrokesInsideTheBox()
    {
        foreach (var value in new[] { "Hello, World!", "gjpqy|[]{}", "%%c12.5 %%p0.1 45%%d" })
        {
            var layout = TextLayout.LayoutText(T(value, x: 3, y: -2), null);
            var box = layout.Box;
            var b = StrokeBounds(layout.Strokes);
            Assert.True(b[0] >= box[0] - 1e-6);
            Assert.True(b[1] >= box[1] - 1e-6);
            Assert.True(b[2] <= box[4] + 1e-6);
            Assert.True(b[3] <= box[5] + 1e-6);
        }
    }

    [Fact]
    public void SlantsGlyphsWithTheObliqueAngle()
    {
        var straight = StrokeBounds(TextLayout.LayoutText(T("I"), null).Strokes);
        var slanted = TextLayout.LayoutText(T("I", oblique: Math.PI / 12), null).Strokes;
        var s = slanted[0];
        // The stem goes from baseline to cap height; its top moves right by h * tan(15 deg).
        var topX = s[1] > s[3] ? s[0] : s[2];
        Close(topX - straight[0], 2 * Math.Tan(Math.PI / 12), 5e-6);
    }

    [Fact]
    public void LimitsTheSlantTo85Degrees()
    {
        foreach (var oblique in new[] { Math.PI / 2, -Math.PI / 2, 89.9 * Math.PI / 180 })
        {
            var b = TextLayout.TextBounds(T("I", oblique: oblique), null);
            Assert.True(b.All(double.IsFinite));
            Assert.True(Math.Max(Math.Abs(b[0]), Math.Abs(b[2])) < 2 * Math.Tan(85.1 * Math.PI / 180) + 2);
        }
        // Angles inside the limit are unchanged.
        var ok = TextLayout.LayoutText(T("I", oblique: 80 * Math.PI / 180), null).Strokes[0];
        Close(Math.Abs(ok[0] - ok[2]), 2 * Math.Tan(80 * Math.PI / 180), 5e-6);
    }

    [Fact]
    public void AppliesTheWidthFactor()
    {
        var a = StrokeBounds(TextLayout.LayoutText(T("W"), null).Strokes);
        var b = StrokeBounds(TextLayout.LayoutText(T("W", widthFactor: 0.5), null).Strokes);
        Close(b[2] - b[0], (a[2] - a[0]) / 2, 5e-6);
        Close(b[3] - b[1], a[3] - a[1], 5e-6);
    }

    [Fact]
    public void TakesTheFontFromTheStyle()
    {
        var box = TextLayout.LayoutText(T("ii"), new TextStyle { Font = "mono" }).Box;
        Close(box[2] - box[0], 2 * 2 * TextFont.MonoAdvance, 1e-6);
    }

    [Fact]
    public void ReturnsNoStrokesForEmptyText()
    {
        Assert.Empty(TextLayout.LayoutText(T(""), null).Strokes);
    }

    [Fact]
    public void TextBoundsMatchTheLayoutBox()
    {
        var ent = T(x: 4, y: 2, rot: 0.3, halign: "center", valign: "middle");
        var box = TextLayout.LayoutText(ent, null).Box;
        var b = TextLayout.TextBounds(ent, null);
        double[] xs = [box[0], box[2], box[4], box[6]];
        double[] ys = [box[1], box[3], box[5], box[7]];
        Assert.Equal([xs.Min(), ys.Min(), xs.Max(), ys.Max()], b);
        var s = StrokeBounds(TextLayout.LayoutText(ent, null).Strokes);
        Assert.True(s[0] >= b[0] - 1e-6);
        Assert.True(s[3] <= b[3] + 1e-6);
    }
}
