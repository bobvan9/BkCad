// Ported from reference/everything/src/cad/tests/hatch-fill.test.js.
// Hatch fill geometry: loops to rings, even-odd polygon grouping, pattern
// line clipping, dashes and dots (core/hatch/fill.js).
//
// The reference's triangulate tests are not ported: the earcut triangulation
// is intentionally absent here (HatchFill.cs: the Skia renderer fills
// polygons directly through path geometry).

using System.Diagnostics;
using BkCad.Core;

namespace BkCad.Tests;

public class HatchFillTests
{
    private static HatchFamily Fam(double angle, double x, double y, double dx, double dy, double[]? dashes = null) =>
        new() { Angle = angle, X = x, Y = y, Dx = dx, Dy = dy, Dashes = dashes ?? [] };

    private static readonly List<HatchFamily> Line45 = [Fam(45, 0, 0, 0, 2)];

    private static double[] Square(double x, double y, double s) => [x, y, x + s, y, x + s, y + s, x, y + s];

    private static double[] CwSquare(double x, double y, double s) => [x, y, x, y + s, x + s, y + s, x + s, y];

    private static List<double> Loop(double[] ring)
    {
        var loop = new List<double>(ring.Length / 2 * 3);
        for (var i = 0; i + 1 < ring.Length; i += 2)
        {
            loop.Add(ring[i]);
            loop.Add(ring[i + 1]);
            loop.Add(0);
        }
        return loop;
    }

    private static double TotalLength(double[] segs)
    {
        double s = 0;
        for (var i = 0; i + 3 < segs.Length; i += 4)
            s += Math.Sqrt(Math.Pow(segs[i + 2] - segs[i], 2) + Math.Pow(segs[i + 3] - segs[i + 1], 2));
        return s;
    }

    private static void Close(double a, double b, double eps) =>
        Assert.True(Math.Abs(a - b) <= eps, $"{a} should be {b} (eps {eps})");

    [Fact]
    public void PassesStraightLoopsThroughAndDropsTheClosingDuplicate()
    {
        var r = HatchFill.LoopsToRings([[0, 0, 0, 10, 0, 0, 10, 10, 0, 0, 0, 0]], 0.01);
        var ring = Assert.Single(r);
        Assert.Equal([0.0, 0, 10, 0, 10, 10], ring);
    }

    [Fact]
    public void TessellatesBulgesWithinTheChordTolerance()
    {
        // Circle of radius 5 from two half-circle bulges.
        List<double> loop = [5, 0, 1, -5, 0, 1];
        const double tol = 0.001;
        var ring = HatchFill.LoopsToRings([loop], tol)[0];
        Assert.True(ring.Length / 2 > 20);
        for (var i = 0; i + 1 < ring.Length; i += 2)
            Close(Math.Sqrt(ring[i] * ring[i] + ring[i + 1] * ring[i + 1]), 5, 5e-10);
        Assert.True(Math.Abs(HatchFill.RingArea(ring)) > Math.PI * 25 - 0.1);
        Assert.True(HatchFill.RingArea(ring) > 0);
        var bounds = HatchFill.HatchBounds([loop]);
        Assert.NotNull(bounds);
        Assert.Equal([-5.0, -5, 5, 5], bounds);
    }

    [Fact]
    public void HandlesClockwiseBulges()
    {
        var ring = HatchFill.LoopsToRings([[5, 0, -1, -5, 0, -1]], 0.01)[0];
        Assert.True(HatchFill.RingArea(ring) < 0);
    }

    [Fact]
    public void GroupsByEvenOddNestingRegardlessOfOrientation()
    {
        var outer = Square(0, 0, 100);
        var hole = Square(10, 10, 80); // same orientation as outer on purpose
        var island = CwSquare(30, 30, 20);
        var other = CwSquare(200, 0, 10);
        var polys = HatchFill.SolidPolygons([island, hole, outer, other]);
        Assert.Equal(3, polys.Count);
        var big = polys.First(p => p[0].Contains(100.0));
        Assert.Equal(2, big.Length);
        Assert.True(HatchFill.RingArea(big[0]) > 0);
        Assert.True(HatchFill.RingArea(big[1]) < 0);
        var isl = polys.First(p => p[0][0] == 30 || p[0].Contains(50.0));
        Assert.Single(isl);
        Close(HatchFill.RingArea(isl[0]), 400, 0.005);
    }

    [Fact]
    public void SquareWithAHoleWithAnIslandInsideGivesTwoPolygons()
    {
        var polys = HatchFill.SolidPolygons([Square(0, 0, 100), Square(10, 10, 80), Square(30, 30, 20)]);
        Assert.Equal(2, polys.Count);
    }

    [Fact]
    public void FillsASquareWith45DegreeLinesInsideIt()
    {
        List<double[]> sq = [Square(0, 0, 100)];
        var r = HatchFill.PatternSegments(sq, Line45, 1, 0);
        Assert.False(r.Truncated);
        Assert.Empty(r.Dots);
        foreach (var v in r.Segs)
        {
            Assert.True(v >= -1e-9);
            Assert.True(v <= 100 + 1e-9);
        }
        var len = TotalLength(r.Segs);
        Assert.True(Math.Abs(len - 10000.0 / 2) / 5000 < 0.02);
        // Each segment is a chord at 45 degrees.
        for (var i = 0; i + 3 < r.Segs.Length; i += 4)
            Assert.True(Math.Abs(r.Segs[i + 2] - r.Segs[i] - (r.Segs[i + 3] - r.Segs[i + 1])) < 1e-9);
    }

    [Fact]
    public void ScaleAndRotationApplyToSpacing()
    {
        List<double[]> sq = [Square(0, 0, 100)];
        var r = HatchFill.PatternSegments(sq, Line45, 2, Math.PI / 4);
        // Lines now at 90 degrees, 4 apart: x = 0, 4, ..., 100 minus the boundary-collinear ones.
        var len = TotalLength(r.Segs);
        Assert.True(Math.Abs(len - 10000.0 / 4) / 2500 < 0.05);
        for (var i = 0; i + 3 < r.Segs.Length; i += 4) Close(r.Segs[i], r.Segs[i + 2], 5e-10);
    }

    [Fact]
    public void RespectsHolesWithTheEvenOddRule()
    {
        List<double[]> rings = [Square(0, 0, 100), Square(25, 25, 50)];
        var r = HatchFill.PatternSegments(rings, Line45, 1, 0);
        var len = TotalLength(r.Segs);
        Assert.True(Math.Abs(len - 7500.0 / 2) / 3750 < 0.02);
        for (var i = 0; i + 3 < r.Segs.Length; i += 4)
        {
            var mx = (r.Segs[i] + r.Segs[i + 2]) / 2;
            var my = (r.Segs[i + 1] + r.Segs[i + 3]) / 2;
            Assert.Equal(0, HatchFill.PointInRing(mx, my, rings[1]));
        }
    }

    [Fact]
    public void ClipsDashesAndKeepsThePhaseContinuousAlongEachLine()
    {
        List<HatchFamily> pat = [Fam(0, 0, 0.5, 0, 1, [3, -2])];
        var r = HatchFill.PatternSegments([Square(0.5, 0, 9)], pat, 1, 0);
        // Rows y = 0.5 .. 8.5; per row dashes [0.5,3], [5,8] clipped by x in [0.5, 9.5].
        var rows = new Dictionary<double, List<double[]>>();
        for (var i = 0; i + 3 < r.Segs.Length; i += 4)
        {
            var y = r.Segs[i + 1];
            if (!rows.TryGetValue(y, out var list)) rows[y] = list = new List<double[]>();
            list.Add([Math.Round(r.Segs[i], 9), Math.Round(r.Segs[i + 2], 9)]);
        }
        Assert.Equal(9, rows.Count);
        foreach (var list in rows.Values)
        {
            list.Sort((a, b) => a[0].CompareTo(b[0]));
            Assert.Equal(2, list.Count);
            Assert.Equal(0.5, list[0][0]);
            Assert.Equal(3, list[0][1]);
            Assert.Equal(5, list[1][0]);
            Assert.Equal(8, list[1][1]);
        }
    }

    [Fact]
    public void ShiftsDashPhaseBetweenLinesByDxAndEmitsDots()
    {
        List<HatchFamily> pat = [Fam(0, 0, 0.5, 1, 1, [0, -4])];
        var r = HatchFill.PatternSegments([Square(0, 0, 10)], pat, 1, 0);
        Assert.Empty(r.Segs);
        for (var i = 0; i + 1 < r.Dots.Length; i += 2)
        {
            var k = Math.Round(r.Dots[i + 1] - 0.5);
            var phase = (r.Dots[i] - k) % 4;
            phase = (phase + 4) % 4;
            Assert.True(Math.Min(phase, 4 - phase) < 1e-9);
        }
        Assert.True(r.Dots.Length / 2 > 20);
    }

    [Fact]
    public void SetsTruncatedWhenTheCapIsHit()
    {
        List<double[]> sq = [Square(0, 0, 100)];
        var r = HatchFill.PatternSegments(sq, Line45, 0.01, 0, 1000);
        Assert.True(r.Truncated);
        Assert.True(r.Segs.Length / 4 <= 1000);
        var ok = HatchFill.PatternSegments(sq, Line45, 1, 0, 1000);
        Assert.False(ok.Truncated);
    }

    [Fact]
    public void BailsOutEarlyOnAbsurdlyDenseLineFamilies()
    {
        var t0 = Stopwatch.GetTimestamp();
        var r = HatchFill.PatternSegments([Square(0, 0, 1e6)], Line45, 1e-6, 0);
        Assert.True(r.Truncated);
        Assert.True(Stopwatch.GetElapsedTime(t0).TotalMilliseconds < 2000);
    }

    [Fact]
    public void SolidAndUnknownPatternsProduceNothing()
    {
        List<double[]> sq = [Square(0, 0, 100)];
        Assert.Empty(HatchFill.PatternSegments(sq, HatchPattern.Get("SOLID")!.Families, 1, 0).Segs);
        Assert.Empty(HatchFill.PatternSegments(sq, HatchPattern.Get("NOPE")?.Families, 1, 0).Segs);
    }

    [Fact]
    public void IsFastOnABoundaryWithManyVertices()
    {
        const int n = 20000;
        var ring = new double[n * 2];
        for (var i = 0; i < n; i++)
        {
            var a = i / (double)n * Math.PI * 2;
            var r = 500 + 20 * Math.Sin(a * 50);
            ring[i * 2] = r * Math.Cos(a);
            ring[i * 2 + 1] = r * Math.Sin(a);
        }
        var t0 = Stopwatch.GetTimestamp();
        var res = HatchFill.PatternSegments([ring], HatchPattern.Get("CROSS")!.Families, 1, 0);
        Assert.True(Stopwatch.GetElapsedTime(t0).TotalMilliseconds < 3000);
        Assert.False(res.Truncated);
        Assert.True(res.Segs.Length > 0);
    }

    [Fact]
    public void DrawsNothingOutsideRectanglesWhoseSidesLieOnPatternLines()
    {
        static List<double> Rect(double x0, double y0, double x1, double y1) =>
            [x0, y0, 0, x1, y0, 0, x1, y1, 0, x0, y1, 0];
        (double X0, double Y0, double X1, double Y1, string Pat, double Ang)[] cases =
        [
            (10, 10, 50, 40, "GRID", 0),
            (0, 10, 60, 70, "GRID", 0),
            (0, 10, 60, 70, "LINES", Math.PI / 4),
            (100, 100, 300, 250, "GRID", 0),
        ];
        foreach (var c in cases)
        {
            var rings = HatchFill.LoopsToRings([Rect(c.X0, c.Y0, c.X1, c.Y1)]);
            var s = HatchFill.PatternSegments(rings, HatchPattern.Get(c.Pat)!.Families, 1, c.Ang).Segs;
            Assert.True(s.Length > 0);
            for (var i = 0; i + 1 < s.Length; i += 2)
            {
                Assert.True(s[i] >= c.X0 - 1e-9);
                Assert.True(s[i] <= c.X1 + 1e-9);
                Assert.True(s[i + 1] >= c.Y0 - 1e-9);
                Assert.True(s[i + 1] <= c.Y1 + 1e-9);
            }
        }
    }
}
