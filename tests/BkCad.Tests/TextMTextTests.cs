// Ported from reference/everything/src/cad/tests/text-mtext.test.js.
// MText layout: paragraph splitting, word and character wrapping, line pitch,
// attachment placement, rotation and bounds (core/text/layout.js).

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Tests;

public class TextMTextTests
{
    private static MTextEntity Mt(string value = "", double x = 0, double y = 0, double h = 1, double rot = 0,
        double width = 0, string attach = "tl", double lineSpacing = 1) =>
        new()
        {
            X = x, Y = y, H = h, Rot = rot, Value = value, Width = width, Attach = attach,
            LineSpacing = lineSpacing,
        };

    private static void Close(double a, double b, double eps = 1e-6) =>
        Assert.True(Math.Abs(a - b) <= eps, $"{a} should be {b}");

    [Fact]
    public void SplitsParagraphsAtNewlines()
    {
        Assert.Equal(3, TextLayout.LayoutMText(Mt("one\ntwo\nthree"), null).Lines);
        Assert.Equal(1, TextLayout.LayoutMText(Mt("one"), null).Lines);
        // A backslash in the value is a real one (as in a path), not a break.
        Assert.Equal(1, TextLayout.LayoutMText(Mt(@"See C:\Projects\Plans"), null).Lines);
    }

    [Fact]
    public void WrapsWordsAtTheWidth()
    {
        var w = TextLayout.MeasureText("aaa bbb", 1) + 0.01;
        Assert.Equal(2, TextLayout.LayoutMText(Mt("aaa bbb ccc", width: w), null).Lines);
        Assert.Equal(3, TextLayout.LayoutMText(Mt("aaa bbb ccc ddd eee", width: w), null).Lines);
        Assert.Equal(1, TextLayout.LayoutMText(Mt("aaa bbb ccc"), null).Lines);
        var narrow = TextLayout.MeasureText("aaa", 1) + 0.01;
        Assert.Equal(3, TextLayout.LayoutMText(Mt("aaa bbb ccc", width: narrow), null).Lines);
    }

    [Fact]
    public void DropsSpacesAtAWrapInsteadOfStartingALineWithThem()
    {
        var w = TextLayout.MeasureText("Verify on site.", 1) + 0.01;
        List<string> Lines(string value) => TextLayout.MTextLines(Mt(value, width: w), null).Select(l => l.Value).ToList();
        Assert.Equal(["Verify on site.", "All dimensions", "in mm."], Lines("Verify on site.  All dimensions in mm."));
        // A trailing space that does not fit adds no empty line, so bottom-attached text stays put.
        var exact = TextLayout.MeasureText("GENERAL NOTES", 1) + 0.01;
        var a = TextLayout.LayoutMText(Mt("GENERAL NOTES ", width: exact, attach: "bl"), null);
        var b = TextLayout.LayoutMText(Mt("GENERAL NOTES", width: exact, attach: "bl"), null);
        Assert.Equal(1, a.Lines);
        Assert.Equal(b.Box, a.Box);
    }

    [Fact]
    public void BreaksOverlongWords()
    {
        var w = TextLayout.MeasureText("WWW", 1) + 0.01;
        Assert.Equal(4, TextLayout.LayoutMText(Mt("WWWWWWWWWW", width: w), null).Lines);
    }

    [Fact]
    public void WrapsEachParagraphSeparately()
    {
        var w = TextLayout.MeasureText("aaa", 1) + 0.01;
        Assert.Equal(3, TextLayout.LayoutMText(Mt("aaa bbb\nccc", width: w), null).Lines);
    }

    [Fact]
    public void SizesTheBoxFromLinePitchAndHeight()
    {
        var box = TextLayout.LayoutMText(Mt("one\ntwo", h: 2, lineSpacing: 1.5), null).Box;
        Close(box[5] - box[1], TextLayout.LinePitch * 2 * 1.5 + 2 * 1.3);
        Assert.True(Math.Abs(TextLayout.LinePitch - 1.6667) <= 5e-5);
    }

    [Fact]
    public void PlacesTheBoxByTheAttachmentPoint()
    {
        double[] BoxAt(string attach) => TextLayout.LayoutMText(Mt("Hello\nWorld", x: 10, y: 20, width: 30, attach: attach), null).Box;
        var tl = BoxAt("tl");
        Close(tl[6], 10);
        Close(tl[7], 20);
        Close(tl[2] - tl[0], 30);
        var br = BoxAt("br");
        Close(br[2], 10);
        Close(br[3], 20);
        var mc = BoxAt("mc");
        Close((mc[0] + mc[4]) / 2, 10);
        Close((mc[1] + mc[5]) / 2, 20);
    }

    [Fact]
    public void PutsTheFirstCapLineAtTheTopForTopAttachment()
    {
        var strokes = TextLayout.LayoutMText(Mt("H", h: 2), null).Strokes;
        double top = double.NegativeInfinity, bottom = double.PositiveInfinity;
        foreach (var s in strokes)
            for (var i = 1; i < s.Length; i += 2)
            {
                top = Math.Max(top, s[i]);
                bottom = Math.Min(bottom, s[i]);
            }
        Close(top, 0, 1e-4);
        Close(bottom, -2, 1e-4);
    }

    [Fact]
    public void AlignsLinesWithinTheFrame()
    {
        var strokes = TextLayout.LayoutMText(Mt("I\nIIIIII", attach: "tr"), null).Strokes;
        double maxX = double.NegativeInfinity;
        foreach (var s in strokes)
            for (var i = 0; i < s.Length; i += 2)
                maxX = Math.Max(maxX, s[i]);
        Assert.True(maxX <= 1e-9);
        Assert.True(maxX > -0.2);
    }

    [Fact]
    public void RotatesTheFrame()
    {
        var box = TextLayout.LayoutMText(Mt("AB", width: 10, rot: Math.PI / 2), null).Box;
        // Top-left corner stays at the insertion point; the top edge runs up +Y.
        Close(box[6], 0);
        Close(box[7], 0);
        Close(box[5], 10);
        Close(box[0], 1.3);
    }

    [Fact]
    public void HasBoundsWithoutStrokes()
    {
        var ent = Mt("one two three four", x: 1, y: 1, width: 5, attach: "mc");
        var box = TextLayout.LayoutMText(ent, null).Box;
        var b = TextLayout.TextBounds(ent, null);
        Close(b[0], Math.Min(box[0], box[6]));
        Close(b[3], Math.Max(box[5], box[7]));
    }
}
