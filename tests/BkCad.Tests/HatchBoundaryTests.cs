// Ported from reference/everything/src/cad/tests/hatch-boundary.test.js.
// Pick-point boundary detection for hatching: closed regions from separate
// curves, islands, gap closing, bridges and far-from-origin behavior
// (core/hatch/boundary.js).

using System.Diagnostics;
using BkCad.Core;

namespace BkCad.Tests;

public class HatchBoundaryTests
{
    private static BoundaryCurve Seg(double x1, double y1, double x2, double y2) =>
        new() { Pts = [x1, y1, x2, y2], Closed = false };

    private static BoundaryCurve CircleCurve(double cx, double cy, double r, int n = 64)
    {
        var pts = new List<double>();
        for (var i = 0; i < n; i++)
        {
            var a = i / (double)n * Math.PI * 2;
            pts.Add(cx + r * Math.Cos(a));
            pts.Add(cy + r * Math.Sin(a));
        }
        return new BoundaryCurve { Pts = pts, Closed = true };
    }

    private static double[] Box(List<double> ring)
    {
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
        double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
        for (var i = 0; i + 1 < ring.Count; i += 2)
        {
            x0 = Math.Min(x0, ring[i]);
            x1 = Math.Max(x1, ring[i]);
            y0 = Math.Min(y0, ring[i + 1]);
            y1 = Math.Max(y1, ring[i + 1]);
        }
        return [x0, y0, x1, y1];
    }

    private static void Close(double a, double b, double eps) =>
        Assert.True(Math.Abs(a - b) <= eps, $"{a} should be {b} (eps {eps})");

    [Fact]
    public void FindsARectangleMadeOfFourSeparateLines()
    {
        List<BoundaryCurve> curves =
        [
            Seg(0, 0, 10, 0), Seg(10, 0, 10, 5), Seg(10, 5, 0, 5), Seg(0, 5, 0, 0),
        ];
        var r = HatchBoundary.FindBoundary(3, 2, curves)!;
        Assert.Equal(8, r.Outer.Count);
        Close(HatchFill.RingArea(r.Outer), 50, 0.005);
        Assert.Empty(r.Islands);
        var loops = HatchBoundary.ToHatchLoops(r);
        Assert.Single(loops);
        Assert.Equal(12, loops[0].Count);
        Assert.Equal(0, loops[0][2]);
    }

    [Fact]
    public void ReturnsNullForAPointOutside()
    {
        List<BoundaryCurve> curves =
        [
            Seg(0, 0, 10, 0), Seg(10, 0, 10, 5), Seg(10, 5, 0, 5), Seg(0, 5, 0, 0),
        ];
        Assert.Null(HatchBoundary.FindBoundary(20, 2, curves));
        Assert.Null(HatchBoundary.FindBoundary(5, 6, [.. curves, Seg(-5, 8, 15, 8)]));
    }

    [Fact]
    public void ReturnsNullForAnOpenShape()
    {
        List<BoundaryCurve> curves = [Seg(0, 0, 10, 0), Seg(10, 0, 10, 5), Seg(10, 5, 0, 5)];
        Assert.Null(HatchBoundary.FindBoundary(3, 2, curves));
    }

    [Fact]
    public void PicksOneCellOfAGridOfCrossingLines()
    {
        var curves = new List<BoundaryCurve>();
        for (var i = 0; i <= 5; i++)
        {
            curves.Add(Seg(-1, i * 10, 51, i * 10));
            curves.Add(Seg(i * 10, -1, i * 10, 51));
        }
        var r = HatchBoundary.FindBoundary(23, 37, curves)!;
        Assert.Equal([20.0, 30, 30, 40], Box(r.Outer));
        Assert.Equal(8, r.Outer.Count);
        Close(HatchFill.RingArea(r.Outer), 100, 0.005);
    }

    [Fact]
    public void ReturnsAnInnerCircleAsAnIsland()
    {
        List<BoundaryCurve> curves =
        [
            new() { Pts = [0, 0, 100, 0, 100, 60, 0, 60], Closed = true },
            CircleCurve(50, 30, 10),
        ];
        var r = HatchBoundary.FindBoundary(10, 10, curves)!;
        Close(HatchFill.RingArea(r.Outer), 6000, 0.005);
        Assert.Single(r.Islands);
        Assert.True(HatchFill.RingArea(r.Islands[0]) < 0);
        Assert.True(Math.Abs(HatchFill.RingArea(r.Islands[0])) > 300);
        Assert.Equal(2, HatchBoundary.ToHatchLoops(r).Count);
        // Inside the circle the circle itself is the boundary.
        var c = HatchBoundary.FindBoundary(50, 30, curves)!;
        Assert.Empty(c.Islands);
        Assert.True(Math.Abs(HatchFill.RingArea(c.Outer)) < Math.PI * 100);
    }

    [Fact]
    public void OnlyReturnsDirectChildIslands()
    {
        List<BoundaryCurve> curves =
        [
            new() { Pts = [0, 0, 100, 0, 100, 100, 0, 100], Closed = true },
            CircleCurve(50, 50, 30),
            CircleCurve(50, 50, 10),
        ];
        var r = HatchBoundary.FindBoundary(5, 5, curves)!;
        Assert.Single(r.Islands);
        Close(Box(r.Islands[0])[0], 20, 0.005);
        var mid = HatchBoundary.FindBoundary(50, 25, curves)!;
        Close(Box(mid.Outer)[0], 20, 0.005);
        Assert.Single(mid.Islands);
    }

    [Fact]
    public void IgnoresDanglingOvershootsAndStrayLines()
    {
        List<BoundaryCurve> curves =
        [
            Seg(-3, 0, 12, 0),
            Seg(10, -4, 10, 8),
            Seg(13, 5, -2, 5),
            Seg(0, 7, 0, -2),
            Seg(5, 5, 5, 9), // stray spur outside
            Seg(2, 1, 4, 3), // loose line inside
        ];
        var r = HatchBoundary.FindBoundary(7, 2, curves)!;
        Assert.Equal([0.0, 0, 10, 5], Box(r.Outer));
        Assert.Equal(8, r.Outer.Count);
        Assert.Empty(r.Islands);
    }

    [Fact]
    public void HandlesTJunctionsAndCollinearOverlappingSegments()
    {
        List<BoundaryCurve> curves =
        [
            Seg(0, 0, 6, 0),
            Seg(4, 0, 10, 0), // overlaps the first
            Seg(10, 0, 10, 10),
            Seg(10, 10, 0, 10),
            Seg(0, 10, 0, 0),
            Seg(5, 0, 5, 10), // T at both ends, splits the square
        ];
        var r = HatchBoundary.FindBoundary(7, 5, curves)!;
        Assert.Equal([5.0, 0, 10, 10], Box(r.Outer));
        Close(HatchFill.RingArea(r.Outer), 50, 0.005);
    }

    [Fact]
    public void ClosesSmallGapsWithGapTol()
    {
        List<BoundaryCurve> curves =
        [
            Seg(0, 0, 10, 0), Seg(10, 0.05, 10, 5), Seg(10, 5, 0, 5), Seg(0, 5, 0, 0.04),
        ];
        Assert.Null(HatchBoundary.FindBoundary(3, 2, curves));
        var r = HatchBoundary.FindBoundary(3, 2, curves, new BoundaryOpts { GapTol = 0.1 })!;
        Assert.True(Math.Abs(HatchFill.RingArea(r.Outer) - 50) < 0.5);
    }

    [Fact]
    public void RemovesBridgesSoAnAttachedInnerLoopBecomesAnIsland()
    {
        List<BoundaryCurve> curves =
        [
            new() { Pts = [0, 0, 20, 0, 20, 20, 0, 20], Closed = true },
            new() { Pts = [8, 8, 12, 8, 12, 12, 8, 12], Closed = true },
            Seg(0, 10, 8, 10), // connects the inner square to the outer one
        ];
        var r = HatchBoundary.FindBoundary(3, 3, curves)!;
        Close(HatchFill.RingArea(r.Outer), 400, 0.005);
        Assert.Single(r.Islands);
        Close(Math.Abs(HatchFill.RingArea(r.Islands[0])), 16, 0.005);
    }

    [Fact]
    public void CopesWithManyCrossingSegmentsQuickly()
    {
        var curves = new List<BoundaryCurve>();
        var n = 300;
        for (var i = 0; i <= n; i++)
        {
            curves.Add(Seg(-1, i, n + 1, i + 0.001 * (i % 3)));
            curves.Add(Seg(i, -1, i + 0.001 * (i % 5), n + 1));
        }
        var t0 = Stopwatch.GetTimestamp();
        var r = HatchBoundary.FindBoundary(150.5, 150.5, curves)!;
        Assert.True(Stopwatch.GetElapsedTime(t0).TotalMilliseconds < 8000);
        Assert.True(Math.Abs(HatchFill.RingArea(r.Outer)) > 0.9);
        Assert.True(Math.Abs(HatchFill.RingArea(r.Outer)) < 1.1);
    }

    [Fact]
    public void KeepsAFourMillimetreIslandFarFromTheOrigin()
    {
        const double O = 1e7;
        static BoundaryCurve Sq(double x, double y, double s) => new()
        {
            Pts = [O + x, O + y, O + x + s, O + y, O + x + s, O + y + s, O + x, O + y + s],
            Closed = true,
        };
        List<BoundaryCurve> curves = [Sq(0, 0, 10), Sq(5, 5, 0.004)];
        var inside = HatchBoundary.FindBoundary(O + 5.002, O + 5.002, curves)!;
        Close(HatchFill.RingArea(inside.Outer), 1.6e-5, 5e-10);
        var around = HatchBoundary.FindBoundary(O + 2, O + 2, curves)!;
        Close(HatchFill.RingArea(around.Outer), 100, 0.005);
        Assert.Single(around.Islands);
        // the corners come back exactly
        Assert.Equal([O, O, O + 10, O + 10], Box(around.Outer));
    }

    [Fact]
    public void DoesNotCloseAFourMillimetreGapInTheOutlineFarFromTheOrigin()
    {
        const double O = 1e7;
        static BoundaryCurve Sq(double x, double y, double s) => new()
        {
            Pts = [O + x, O + y, O + x + s, O + y, O + x + s, O + y + s, O + x, O + y + s],
            Closed = true,
        };
        var open = new BoundaryCurve
        {
            Pts = [O, O, O + 10, O, O + 10, O + 10, O, O + 10, O, O + 0.004],
            Closed = false,
        };
        var r = HatchBoundary.FindBoundary(O + 5, O + 5, [open, Sq(-5, -5, 20)])!;
        Close(HatchFill.RingArea(r.Outer), 400, 0.005);
        Assert.Null(HatchBoundary.FindBoundary(O + 5, O + 5, [open]));
    }

    [Fact]
    public void JoinsEndsThatDifferByLessThanTheToleranceOnEverySideOfThePickPoint()
    {
        // Corners sit in all four quadrants around the pick point (negative and
        // positive grid cells) and each pair of ends is off by a fraction of tol.
        const double e = 4e-9;
        List<BoundaryCurve> curves =
        [
            Seg(-50, -30, 50 + e, -30 - e),
            Seg(50, -30, 50 - e, 30 + e),
            Seg(50, 30, -50 - e, 30 - e),
            Seg(-50, 30, -50 + e, -30 + e),
        ];
        var r = HatchBoundary.FindBoundary(0.25, -0.5, curves, new BoundaryOpts { Tol = 1e-8 })!;
        Assert.Equal(8, r.Outer.Count);
        Close(HatchFill.RingArea(r.Outer), 6000, 5e-6);
        // ends farther apart than the tolerance stay open
        Assert.Null(HatchBoundary.FindBoundary(0.25, -0.5, curves, new BoundaryOpts { Tol = 1e-9 }));
    }
}
