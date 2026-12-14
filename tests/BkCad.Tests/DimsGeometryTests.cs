// Ported from reference/everything/src/cad/tests/dims-geometry.test.js.
// Dimension and leader geometry: measuring, text formatting, linear, aligned,
// angular, radius/diameter and ordinate layouts, arrows and bounds
// (core/dims.js).

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Tests;

public class DimsGeometryTests
{
    private static readonly Header Header = new();

    private static DimensionEntity Dim(
        string dimType = "linear", double x1 = 0, double y1 = 0, double x2 = 100, double y2 = 0,
        double x3 = 0, double y3 = 0, double lx = 50, double ly = 10, double rot = 0,
        string text = "", string ordAxis = "x") =>
        new()
        {
            DimType = dimType, X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, X3 = x3, Y3 = y3,
            Lx = lx, Ly = ly, Rot = rot, Text = text, Style = "Standard", OrdAxis = ordAxis,
        };

    private static void Close(double a, double b, double eps = 1e-9) =>
        Assert.True(Math.Abs(a - b) <= eps, $"{a} should be {b} (eps {eps})");

    private static bool IsVertical(DimLine l) => l.Pts.Length == 4 && Math.Abs(l.Pts[0] - l.Pts[2]) < 1e-9;

    private static bool IsHorizontal(DimLine l) => l.Pts.Length == 4 && Math.Abs(l.Pts[1] - l.Pts[3]) < 1e-9;

    [Fact]
    public void MeasuresEachType()
    {
        Assert.Equal(100, Dims.MeasureDimension(Dim()));
        Close(Dims.MeasureDimension(Dim(x2: 30, y2: 40, rot: Math.PI / 2)), 40);
        Assert.Equal(50, Dims.MeasureDimension(Dim(dimType: "aligned", x2: 30, y2: 40)));
        Assert.Equal(5, Dims.MeasureDimension(Dim(dimType: "radius", x2: 3, y2: 4)));
        Assert.Equal(10, Dims.MeasureDimension(Dim(dimType: "diameter", x2: 3, y2: 4)));
        Assert.Equal(30, Dims.MeasureDimension(Dim(dimType: "ordinate", x1: -30, y1: 12)));
        Assert.Equal(12, Dims.MeasureDimension(Dim(dimType: "ordinate", x1: -30, y1: 12, ordAxis: "y")));
    }

    [Fact]
    public void MeasuresTheAngularSectorHoldingTheLocation()
    {
        var a = Dim(dimType: "angular", x1: 10, y1: 0, x2: 0, y2: 10, lx: 5, ly: 5);
        Close(Dims.MeasureDimension(a), Math.PI / 2, 5e-13);
        var far = Dim(dimType: "angular", x1: 10, y1: 0, x2: 0, y2: 10, lx: -5, ly: -5);
        Close(Dims.MeasureDimension(far), 3 * Math.PI / 2, 5e-13);
        var (start, _) = Dims.AngularSector(far);
        Close(start, Math.PI / 2, 5e-13);
    }

    [Fact]
    public void FormatsWithStylePrecisionAndTrailingZeros()
    {
        Assert.Equal("100.00", Dims.DimensionText(Dim(), new DimStyle { Precision = 2, TrailingZeros = true }, Header));
        Assert.Equal("100", Dims.DimensionText(Dim(), new DimStyle { Precision = 2, TrailingZeros = false }, Header));
        Assert.Equal("12.35", Dims.DimensionText(Dim(x2: 12.345), new DimStyle { Precision = 2 }, Header));
    }

    [Fact]
    public void AppliesPrefixSuffixAndOverrides()
    {
        Assert.Equal("(100)", Dims.DimensionText(Dim(), new DimStyle { Prefix = "(", Suffix = ")" }, Header));
        Assert.Equal("100 TYP", Dims.DimensionText(Dim(text: "<> TYP"), new DimStyle(), Header));
        Assert.Equal("SEE NOTE", Dims.DimensionText(Dim(text: "SEE NOTE"), new DimStyle(), Header));
    }

    [Fact]
    public void MarksRadiusDiameterAndAngles()
    {
        Assert.Equal("R5", Dims.DimensionText(Dim(dimType: "radius", x2: 5), new DimStyle(), Header));
        Assert.Equal(Dims.DiameterSign + "10", Dims.DimensionText(Dim(dimType: "diameter", x2: 5), new DimStyle(), Header));
        // A style prefix takes the place of the symbol (AutoCAD's DIMPOST).
        Assert.Equal("MAX R5",
            Dims.DimensionText(Dim(dimType: "radius", x2: 5), new DimStyle { Prefix = "MAX R" }, Header));
        Assert.Equal("%%c10",
            Dims.DimensionText(Dim(dimType: "diameter", x2: 5), new DimStyle { Prefix = "%%c" }, Header));
        var a = Dim(dimType: "angular", x1: 10, y1: 0, x2: 0, y2: 10, lx: 5, ly: 5);
        Assert.Equal("90\u00B0", Dims.DimensionText(a, new DimStyle(), Header));
        Assert.Equal("90.0\u00B0",
            Dims.DimensionText(a, new DimStyle { Precision = 1, TrailingZeros = true }, Header));
        Assert.Equal("90\u00B00'",
            Dims.DimensionText(a, new DimStyle { Precision = 2 }, new Header { AngularFormat = "dms" }));
    }

    [Fact]
    public void FollowsTheHeaderLinearFormat()
    {
        var arch = new Header { Units = "in", LinearFormat = "architectural" };
        Assert.Equal("3'-4 1/2\"", Dims.DimensionText(Dim(x2: 40.5), new DimStyle { Precision = 4 }, arch));
    }

    [Fact]
    public void DrawsTheDimensionLineThroughTheLocation()
    {
        var g = Dims.BuildDimension(Dim(), new DimStyle { Precision = 2, TrailingZeros = true }, Header);
        var line = g.Lines.First(l => IsHorizontal(l) && Math.Abs(l.Pts[1] - 10) < 1e-9);
        Close(Math.Min(line.Pts[0], line.Pts[2]), 0);
        Close(Math.Max(line.Pts[0], line.Pts[2]), 100);
    }

    [Fact]
    public void DrawsVerticalExtensionLinesWithOffsetAndExtension()
    {
        var g = Dims.BuildDimension(Dim(), new DimStyle(), Header);
        var ext = g.Lines.Where(IsVertical).ToList();
        Assert.Equal(2, ext.Count);
        Assert.Equal([0.0, 100], ext.Select(l => l.Pts[0]).OrderBy(v => v).ToArray());
        foreach (var l in ext)
        {
            Close(Math.Min(l.Pts[1], l.Pts[3]), 0.625);
            Close(Math.Max(l.Pts[1], l.Pts[3]), 11.25);
        }
    }

    [Fact]
    public void PutsArrowsOnTheExtensionLinesPointingOutward()
    {
        var g = Dims.BuildDimension(Dim(), new DimStyle(), Header);
        Assert.Equal(2, g.Fills.Count);
        var tips = g.Fills.Select(f => new[] { f[0][0], f[0][1] }).OrderBy(t => t[0]).ToList();
        Assert.Equal([0.0, 10], tips[0]);
        Assert.Equal([100.0, 10], tips[1]);
        // The left arrow body lies to the right of its tip (pointing outward).
        var left = g.Fills.First(f => f[0][0] == 0)[0];
        Assert.True(left[2] > 0);
        Close(left[2], 2.5);
    }

    [Fact]
    public void CentersTheTextAboveTheLine()
    {
        var g = Dims.BuildDimension(Dim(), new DimStyle { Precision = 2, TrailingZeros = true }, Header);
        var t = g.Text!;
        Assert.Equal("100.00", t.Value);
        Close(t.X, 50);
        Close(t.Y, 10 + 0.625 + 1.25);
        Assert.Equal(0, t.Rot);
        Assert.Equal(2.5, t.H);
        Assert.Equal("center", t.Halign);
        Assert.Equal("middle", t.Valign);
    }

    [Fact]
    public void BreaksTheLineAroundCenteredText()
    {
        var c = Dims.BuildDimension(Dim(), new DimStyle { TextPlacement = "centered" }, Header);
        Close(c.Text!.Y, 10);
        Assert.Equal(2, c.Lines.Count(l => IsHorizontal(l) && Math.Abs(l.Pts[1] - 10) < 1e-9));
    }

    [Fact]
    public void ReadsVerticalDimensionsFromTheLeft()
    {
        var v = Dims.BuildDimension(Dim(x2: 0, y2: 100, lx: -10, ly: 50, rot: Math.PI / 2), new DimStyle(), Header);
        Close(v.Text!.Rot, Math.PI / 2);
        Assert.True(v.Text.X < -10);
        Assert.Equal(2, v.Lines.Count(IsHorizontal));
        var h = Dims.BuildDimension(Dim(x2: 0, y2: 100, lx: -10, ly: 50, rot: Math.PI / 2),
            new DimStyle { TextAlign = "horizontal" }, Header);
        Assert.Equal(0, h.Text!.Rot);
    }

    [Fact]
    public void KeepsTextUprightWhenThePointsRunRightToLeft()
    {
        var r = Dims.BuildDimension(Dim(x1: 100, x2: 0, ly: -10), new DimStyle(), Header);
        Close(r.Text!.Rot, 0);
        Assert.True(r.Text.Y > -10);
    }

    [Fact]
    public void MovesArrowsAndTextOutsideWhenTheyDoNotFit()
    {
        var t = Dims.BuildDimension(Dim(x2: 3, lx: 1.5), new DimStyle(), Header);
        // Left arrow points right (body to the left of the tip at x = 0).
        var left = t.Fills.Select(f => f[0]).First(r => r[0] == 0);
        Assert.True(left[2] < 0);
        Assert.True(t.Text!.X > 3);
        var line = t.Lines.First(l => IsHorizontal(l) && Math.Abs(l.Pts[1] - 10) < 1e-9);
        Assert.True(Math.Min(line.Pts[0], line.Pts[2]) < 0);
        Assert.True(Math.Max(line.Pts[0], line.Pts[2]) > 3);
    }

    [Fact]
    public void ScalesSizes()
    {
        var s = Dims.BuildDimension(Dim(), new DimStyle { Scale = 2 }, Header);
        Assert.Equal(5, s.Text!.H);
        var f = s.Fills.First(r => r[0][0] == 0)[0];
        Close(f[2], 5);
    }

    [Fact]
    public void AlignedDimensionRunsParallelToTheOrigins()
    {
        var ent = Dim(dimType: "aligned", x2: 30, y2: 40, lx: 15 - 8, ly: 20 + 6);
        var g = Dims.BuildDimension(ent, new DimStyle(), Header);
        Assert.Equal("50", g.Text!.Value);
        Close(g.Text.Rot, Math.Atan2(40, 30));
        var tips = g.Fills.Select(f => new[] { f[0][0], f[0][1] }).ToList();
        Close(tips[0][0], -8);
        Close(tips[0][1], 6);
        Close(tips[1][0], 22);
        Close(tips[1][1], 46);
        // Extension lines are perpendicular to the origins line.
        foreach (var l in g.Lines.Take(2))
        {
            var dx = l.Pts[2] - l.Pts[0];
            var dy = l.Pts[3] - l.Pts[1];
            Close(dx * 30 + dy * 40, 0);
        }
    }

    private static readonly DimensionEntity Angular =
        Dim(dimType: "angular", x1: 10, y1: 0, x2: 0, y2: 10, x3: 0, y3: 0, lx: 20, ly: 20);

    [Fact]
    public void AngularDrawsAnArcAtTheLocationRadius()
    {
        var g = Dims.BuildDimension(Angular, new DimStyle(), Header);
        var r = Math.Sqrt(800);
        var arc = g.Lines.First(l => l.Pts.Length > 4);
        for (var i = 0; i + 1 < arc.Pts.Length; i += 2)
            Close(Math.Sqrt(arc.Pts[i] * arc.Pts[i] + arc.Pts[i + 1] * arc.Pts[i + 1]), r);
        Close(arc.Pts[0], r);
        Close(arc.Pts[^1], r);
    }

    [Fact]
    public void AngularExtendsTheRaysToTheArc()
    {
        var g = Dims.BuildDimension(Angular, new DimStyle(), Header);
        var ext = g.Lines.Where(l => l.Pts.Length == 4).ToList();
        Assert.Equal(2, ext.Count);
        Assert.Contains(ext, l => IsHorizontal(l) && Math.Max(l.Pts[0], l.Pts[2]) > Math.Sqrt(800));
        Assert.Contains(ext, l => IsVertical(l));
    }

    [Fact]
    public void AngularLabels90DegreesAtTheMiddleOfTheArc()
    {
        var g = Dims.BuildDimension(Angular, new DimStyle(), Header);
        Assert.Equal("90\u00B0", g.Text!.Value);
        Close(Math.Atan2(g.Text.Y, g.Text.X), Math.PI / 4);
        Assert.True(Math.Sqrt(g.Text.X * g.Text.X + g.Text.Y * g.Text.Y) > Math.Sqrt(800));
        Assert.Equal(2, g.Fills.Count);
    }

    [Fact]
    public void AngularSkipsExtensionLinesWhenTheArcCrossesTheRays()
    {
        var inner = Dims.BuildDimension(Dim(dimType: "angular", x1: 10, y1: 0, x2: 0, y2: 10, lx: 6, ly: 6),
            new DimStyle(), Header);
        var l = Assert.Single(inner.Lines);
        Assert.True(l.Pts.Length > 4);
    }

    [Fact]
    public void AngularPutsArrowsOnTailsOutsideATightArc()
    {
        var tight = Dims.BuildDimension(Dim(dimType: "angular", x1: 10, y1: 0, x2: 0, y2: 10, lx: 2, ly: 2),
            new DimStyle(), Header);
        Assert.Equal(2, tight.Lines.Count(l => l.Pts.Length == 4));
        Assert.Equal(2, tight.Fills.Count);
        Assert.True(Math.Atan2(tight.Text!.Y, tight.Text.X) > Math.PI / 2);
    }

    [Fact]
    public void AngularPutsTightTextPastTheEndNearerTheLocation()
    {
        // Vertex (0, 0), rays at 0 and 30 degrees, location near the 0 degree ray.
        var x2 = 10 * Math.Cos(Math.PI / 6);
        var a = Dim(dimType: "angular", x1: 10, y1: 0, x2: x2, y2: 5, lx: 3, ly: 0.4);
        var t = Dims.BuildDimension(a, new DimStyle(), Header).Text!;
        Assert.True(t.Y < 0);
        // Mirrored across the y axis: the text is mirrored too.
        var m = Dim(dimType: "angular", x1: -10, y1: 0, x2: -x2, y2: 5, lx: -3, ly: 0.4);
        var tm = Dims.BuildDimension(m, new DimStyle(), Header).Text!;
        Close(tm.X, -t.X);
        Close(tm.Y, t.Y);
    }

    [Fact]
    public void DrawsARadiusWithArrowOnTheCurve()
    {
        var g = Dims.BuildDimension(Dim(dimType: "radius", x2: 5, y2: 0, lx: 3, ly: 0), new DimStyle(), Header);
        Assert.Equal("R5", g.Text!.Value);
        Assert.Single(g.Fills);
        Close(g.Fills[0][0][0], 5);
        Close(g.Fills[0][0][1], 0);
        // Center mark: two short lines crossing at the centre.
        var marks = g.Lines.Count(l =>
            Math.Abs((l.Pts[0] + l.Pts[2]) / 2) < 1e-9 && Math.Abs((l.Pts[1] + l.Pts[3]) / 2) < 1e-9);
        Assert.True(marks >= 2);
    }

    [Fact]
    public void RadiusRunsOutToAnOutsideLocation()
    {
        var g = Dims.BuildDimension(Dim(dimType: "radius", x2: 5, y2: 0, lx: 0, ly: 12), new DimStyle(), Header);
        Assert.Contains(g.Lines, l => l.Pts[3] == 12);
        Close(g.Fills[0][0][1], 5);
        Assert.True(g.Text!.Y > 12);
    }

    [Fact]
    public void DrawsADiameterAcrossTheCentre()
    {
        var g = Dims.BuildDimension(Dim(dimType: "diameter", x2: 5, y2: 0, lx: 2, ly: 0),
            new DimStyle { CenterMark = 0 }, Header);
        Assert.Equal(Dims.DiameterSign + "10", g.Text!.Value);
        Assert.Equal(2, g.Fills.Count);
        var l = Assert.Single(g.Lines);
        Assert.Equal([-5.0, 0, 5, 0], l.Pts);
    }

    [Fact]
    public void OrdinateLeadsFromTheFeatureWithAJog()
    {
        var g = Dims.BuildDimension(Dim(dimType: "ordinate", x1: 30, y1: 10, x2: 35, y2: 40, ordAxis: "x"),
            new DimStyle(), Header);
        Assert.Equal("30", g.Text!.Value);
        var l = g.Lines[0];
        Assert.Equal(30, l.Pts[0]);
        Close(l.Pts[1], 10.625);
        Assert.Equal([35.0, 40], l.Pts[^2..]);
        Assert.Equal(8, l.Pts.Length);
        Close(g.Text.Rot, Math.PI / 2);
        Assert.True(g.Text.Y > 40);
    }

    [Fact]
    public void OrdinateMeasuresYDatumsAlongX()
    {
        var g = Dims.BuildDimension(Dim(dimType: "ordinate", x1: 10, y1: 25, x2: -20, y2: 25, ordAxis: "y"),
            new DimStyle(), Header);
        Assert.Equal("25", g.Text!.Value);
        Assert.Equal(4, g.Lines[0].Pts.Length);
        Assert.True(g.Text.X < -20);
        Assert.Equal(0, g.Text.Rot);
    }

    [Fact]
    public void DrawsEachArrowType()
    {
        (int[] FillsLines, string Type)[] cases =
        [
            ([2, 3], "closed"), ([0, 5], "open"), ([0, 5], "tick"), ([2, 3], "dot"), ([0, 3], "none"),
        ];
        foreach (var (want, type) in cases)
        {
            var g = Dims.BuildDimension(Dim(), new DimStyle { ArrowType = type }, Header);
            Assert.Equal(want, new[] { g.Fills.Count, g.Lines.Count });
        }
    }

    [Fact]
    public void LeaderDrawsArrowLandingAndText()
    {
        var g = Dims.BuildLeader(new LeaderEntity { Pts = [0, 0, 10, 10, 20, 10], Text = "NOTE", H = 0 }, new DimStyle());
        Assert.Equal([0.0, 0, 10, 10, 20, 10], g.Lines[0].Pts);
        Assert.Single(g.Fills);
        var tri = g.Fills[0][0];
        Assert.Equal([0.0, 0], new[] { tri[0], tri[1] });
        // Body sits up the first segment.
        Assert.True(tri[2] > 0);
        Assert.True(tri[3] > 0);
        Assert.Equal([20.0, 10, 22.5, 10], g.Lines[1].Pts);
        var t = g.Text!;
        Assert.Equal(23.125, t.X);
        Assert.Equal(10, t.Y);
        Assert.Equal(2.5, t.H);
        Assert.Equal("left", t.Halign);
        Assert.Equal("middle", t.Valign);
        Assert.Equal("NOTE", t.Value);
    }

    [Fact]
    public void LeaderRightJustifiesTextWhenTheLeaderRunsLeft()
    {
        var g = Dims.BuildLeader(new LeaderEntity { Pts = [0, 0, -10, 5], Text = "A", H = 3 }, new DimStyle());
        Assert.Equal("right", g.Text!.Halign);
        Close(g.Text.X, -13.125);
        Assert.Equal(3, g.Text.H);
    }

    [Fact]
    public void LeaderOmitsTextAndLandingWhenEmpty()
    {
        var g = Dims.BuildLeader(new LeaderEntity { Pts = [0, 0, 10, 0], Text = "" }, new DimStyle());
        Assert.Single(g.Lines);
        Assert.Null(g.Text);
    }

    [Fact]
    public void DimensionBoundsCoverLinesArrowsAndText()
    {
        var b = Dims.DimensionBounds(Dim(), new DimStyle(), Header)!;
        Assert.True(b[0] <= 0);
        Assert.True(b[2] >= 100);
        Close(b[1], 0.625);
        // Text centre sits gap + h/2 above the line; its cap line is h/2 higher.
        Close(b[3], 10 + 0.625 + 2.5);
    }

    [Fact]
    public void DimensionBoundsHandleLeaders()
    {
        var b = Dims.DimensionBounds(
            new LeaderEntity { Pts = [0, 0, 10, 10], Text = "X", H = 2 }, new DimStyle(), Header)!;
        Assert.True(b[0] <= 0);
        Assert.True(b[2] > 10 + 2.5);
    }
}
