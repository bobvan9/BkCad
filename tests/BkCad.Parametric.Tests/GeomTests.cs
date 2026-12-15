// Ported from reference/everything/src/parametric/tests/geom.test.ts (AGPL-3.0-only).

using BkCad.Parametric.Sketch;
using static BkCad.Parametric.Sketch.SketchGeom;

namespace BkCad.Parametric.Tests;

public class GeomTests
{
    private const double Eps = 2.220446049250313e-16;

    [Fact]
    public void KeepsACircleAccurateAroundFarOffsets()
    {
        foreach (var offset in new[] { (0.0, 0.0), (1e6, -2e6), (1e9, 1e9), (1e10, -1e10) })
        {
            foreach (var r in new[] { 5.0, 0.01 })
            {
                var center = new Vec2(offset.Item1 + 0.25, offset.Item2 - 0.75);
                var points = new[]
                {
                    new Vec2(center.X + r, center.Y),
                    new Vec2(center.X - 0.6 * r, center.Y + 0.8 * r),
                    new Vec2(center.X, center.Y - r),
                };
                var tolerance = Math.Max(1e-12, Math.Max(Math.Abs(center.X), Math.Abs(center.Y)) * Eps * 8);
                foreach (var order in new[] { new[] { 0, 1, 2 }, new[] { 0, 2, 1 }, new[] { 1, 0, 2 }, new[] { 1, 2, 0 }, new[] { 2, 0, 1 }, new[] { 2, 1, 0 } })
                {
                    var result = Circumcenter(points[order[0]], points[order[1]], points[order[2]]);
                    Assert.NotNull(result);
                    var c = result!.Value;
                    Assert.True(Math.Abs(c.X - center.X) <= tolerance);
                    Assert.True(Math.Abs(c.Y - center.Y) <= tolerance);
                    foreach (var p in points)
                        Assert.True(Math.Abs(double.Hypot(p.X - c.X, p.Y - c.Y) - r) <= tolerance * 2);
                }
            }
        }
    }

    [Fact]
    public void RejectsRepeatedAndCollinearPoints()
    {
        foreach (var offset in new[] { 0.0, 1e9 })
        {
            var a = new Vec2(offset, offset);
            var b = new Vec2(offset + 1, offset + 2);
            var c = new Vec2(offset + 2, offset + 4);
            Assert.Null(Circumcenter(a, b, c));
            Assert.Null(Circumcenter(a, a, c));
            Assert.Null(Circumcenter(a, b, a));
            Assert.Null(Circumcenter(a, b, b));
        }
    }

    [Fact]
    public void FindsCircleIntersectionsWithALine()
    {
        foreach (var origin in new[] { 0.0, 1e9 })
        {
            foreach (var length in new[] { 10.0, 1e6, 1e9 })
            {
                foreach (var y in new[] { 0.0, 3, 5, 6 })
                {
                    var points = IntersectPrims(
                        new Prim { Kind = "seg", A = new Vec2(origin - length, origin + y), B = new Vec2(origin + length, origin + y) },
                        new Prim { Kind = "circ", C = new Vec2(origin, origin), R = 5 });
                    var xs = y < 5 ? new[] { -Math.Sqrt(25 - y * y), Math.Sqrt(25 - y * y) } : y == 5 ? new[] { 0.0 } : Array.Empty<double>();
                    Assert.Equal(xs.Length, points.Count);
                    for (var i = 0; i < points.Count; i++)
                    {
                        H.CloseTo(origin + xs[i], points[i].X, 7);
                        H.CloseTo(origin + y, points[i].Y, 7);
                    }
                }
            }
        }
    }

    [Fact]
    public void IntersectsLongLinesInEitherOrder()
    {
        foreach (var (ux, uy) in new[] { (0.0, 1.0), (0.6, 0.8) })
        {
            foreach (var distance in new[] { 0.0, 3, 6 })
            {
                var center = new Vec2(-uy * distance, ux * distance);
                var a = new Vec2(center.X - ux * 1e9, center.Y - uy * 1e9);
                var b = new Vec2(center.X + ux * 1e9, center.Y + uy * 1e9);
                var circle = new Prim { Kind = "circ", C = new Vec2(0, 0), R = 5 };
                foreach (var reverse in new[] { false, true })
                    foreach (var circleFirst in new[] { false, true })
                    {
                        var line = new Prim { Kind = "seg", A = reverse ? b : a, B = reverse ? a : b };
                        var points = circleFirst ? IntersectPrims(circle, line) : IntersectPrims(line, circle);
                        Assert.Equal(distance < 5 ? 2 : 0, points.Count);
                        foreach (var point in points)
                        {
                            H.CloseTo(5, double.Hypot(point.X, point.Y), 6);
                            H.CloseTo(distance, -uy * point.X + ux * point.Y, 6);
                        }
                        if (points.Count == 2)
                            H.CloseTo(2 * Math.Sqrt(25 - distance * distance), double.Hypot(points[1].X - points[0].X, points[1].Y - points[0].Y), 6);
                    }
            }
        }
    }

    [Fact]
    public void ClipsSegmentsAndArcsWhileExtendingOnlyTheFirstPrimitive()
    {
        var circle = new Prim { Kind = "circ", C = new Vec2(0, 0), R = 5 };
        var arc = new Prim { Kind = "circ", C = circle.C, R = circle.R, Start = 0, Sweep = Math.PI / 2 };
        var shortSeg = new Prim { Kind = "seg", A = new Vec2(0, 3), B = new Vec2(2, 3) };
        var longSeg = new Prim { Kind = "seg", A = new Vec2(-1e9, 3), B = new Vec2(1e9, 3) };
        Assert.Equal(new List<Vec2>(), IntersectPrims(shortSeg, circle));
        Assert.Equal(new List<Vec2> { new(-4, 3), new(4, 3) }, IntersectPrims(shortSeg, circle, true));
        Assert.Equal(new List<Vec2>(), IntersectPrims(circle, shortSeg, true));
        Assert.Equal(new List<Vec2> { new(4, 3) }, IntersectPrims(longSeg, arc));
        Assert.Equal(new List<Vec2> { new(4, 3) }, IntersectPrims(longSeg, arc, true));
        Assert.Equal(new List<Vec2> { new(-4, 3), new(4, 3) }, IntersectPrims(arc, longSeg, true));
        Assert.Equal(new List<Vec2>(), IntersectPrims(new Prim { Kind = "seg", A = new Vec2(0, 0), B = new Vec2(0, 0) }, circle, true));
    }

    [Fact]
    public void FindsTheSameSmallCircleCutsAgainstLargeRadiusInEitherOrder()
    {
        foreach (var radius in new[] { 10.0, 1e6, 1e9 })
        {
            var small = new Prim { Kind = "circ", C = new Vec2(0, 0), R = 5 };
            var large = new Prim { Kind = "circ", C = new Vec2(radius, 0), R = radius };
            var x = 25 / (2 * radius);
            var y = Math.Sqrt(25 - x * x);
            foreach (var (p, q) in new[] { (small, large), (large, small) })
            {
                var points = IntersectPrims(p, q).OrderBy(a => a.Y).ToList();
                Assert.Equal(2, points.Count);
                foreach (var point in points) H.CloseTo(x, point.X, 7);
                H.CloseTo(-y, points[0].Y, 7);
                H.CloseTo(y, points[1].Y, 7);
            }
        }
    }

    [Fact]
    public void DistinguishesCrossingTangentNestedAndSeparatedCircles()
    {
        foreach (var radius in new[] { 10.0, 1e9 })
        {
            foreach (var gap in new[] { -6.0, -5, -4.999, -3, 3, 4.999, 5, 6 })
            {
                var d = radius + gap;
                var small = new Prim { Kind = "circ", C = new Vec2(0, 0), R = 5 };
                var large = new Prim { Kind = "circ", C = new Vec2(0, d), R = radius };
                var count = Math.Abs(gap) > 5 ? 0 : Math.Abs(gap) == 5 ? 1 : 2;
                foreach (var (p, q) in new[] { (small, large), (large, small) })
                {
                    var points = IntersectPrims(p, q);
                    Assert.Equal(count, points.Count);
                    foreach (var point in points)
                    {
                        H.CloseTo(5, double.Hypot(point.X, point.Y), 6);
                        H.CloseTo(radius, double.Hypot(point.X, point.Y - d), 6);
                    }
                }
            }
        }
    }

    [Fact]
    public void RetainsIntersectionsBetweenNearbyLargeCircles()
    {
        foreach (var origin in new[] { 0.0, 1e9 })
        {
            foreach (var extraRadius in new[] { 0.0, 1.0 })
            {
                const double radius = 1e9, d = 3;
                var p = new Prim { Kind = "circ", C = new Vec2(origin, origin), R = radius };
                var q = new Prim { Kind = "circ", C = new Vec2(origin + d, origin), R = radius + extraRadius };
                // Analytic x from expanding (x - 3)^2 + y^2 = (radius + extraRadius)^2.
                var x = (9 - 2 * radius * extraRadius - extraRadius * extraRadius) / 6;
                var y = Math.Sqrt((radius - x) * (radius + x));
                foreach (var (first, second) in new[] { (p, q), (q, p) })
                {
                    var points = IntersectPrims(first, second).OrderBy(a => a.Y).ToList();
                    Assert.Equal(2, points.Count);
                    foreach (var point in points) H.CloseTo(origin + x, point.X, 6);
                    H.CloseTo(origin - y, points[0].Y, 6);
                    H.CloseTo(origin + y, points[1].Y, 6);
                }
            }
        }
    }

    [Fact]
    public void RespectsArcLimitsWhenTheSmallerCircleAnchorsTheIntersections()
    {
        var small = new Prim { Kind = "circ", C = new Vec2(0, 0), R = 5 };
        var large = new Prim { Kind = "circ", C = new Vec2(1e9, 0), R = 1e9 };
        var smallArc = new Prim { Kind = "circ", C = small.C, R = small.R, Start = 0, Sweep = Math.PI / 2 };
        var largeArc = new Prim { Kind = "circ", C = large.C, R = large.R, Start = Math.PI / 2, Sweep = Math.PI / 2 };
        foreach (var (first, second) in new[] { (smallArc, large), (largeArc, small) })
        {
            Assert.Single(IntersectPrims(first, second));
            Assert.True(IntersectPrims(first, second)[0].Y > 0);
            Assert.Equal(2, IntersectPrims(first, second, true).Count);
            Assert.Single(IntersectPrims(second, first, true));
        }
        Assert.Empty(IntersectPrims(small, small));
        Assert.Empty(IntersectPrims(small, new Prim { Kind = "circ", C = small.C, R = 10 }));
    }

    [Fact]
    public void RunsAClosedSplineSmoothlyThroughItsStartAndEnd()
    {
        var loop = new List<Vec2> { new(0, 0), new(10, -2), new(12, 8), new(3, 10), new(0, 0) };
        var bz = SplineBeziers(loop);
        var last = bz[^1];
        var first = bz[0];
        // Leaving the start along the end's tangent (it made a corner there).
        var outX = first[1].X - first[0].X;
        var outY = first[1].Y - first[0].Y;
        var intoX = last[3].X - last[2].X;
        var intoY = last[3].Y - last[2].Y;
        H.CloseTo(0, outX * intoY - outY * intoX, 9);
        Assert.True(outX * intoX + outY * intoY > 0);
        // An open spline keeps its free ends.
        var open = SplineBeziers(loop.Take(4).ToList());
        Assert.NotEqual(first[1], open[0][1]);
    }
}
