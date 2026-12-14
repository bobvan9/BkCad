// Ported from reference/everything/src/cad/tests/geom-intersect.test.js.
// Primitive intersections, polyline self intersections, closest points and
// snap-point generators (core/geom/intersect.js, nearest.js, snaps.js).

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Tests;

public class GeomIntersectTests
{
    private static void Close(double a, double b, double eps = 1e-9) =>
        Assert.True(Math.Abs(a - b) <= eps, $"{a} should be {b} (eps {eps})");

    private static SegPrim Seg(double x1, double y1, double x2, double y2) =>
        new() { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 };

    private static ArcPrim Arc(double cx, double cy, double r, double a0, double a1) =>
        new() { Cx = cx, Cy = cy, R = r, A0 = a0, A1 = a1, Full = a1 - a0 >= Vec.TwoPi };

    private static InfPrim Inf(double x, double y, double dx, double dy, bool ray = false)
    {
        var l = Math.Sqrt(dx * dx + dy * dy);
        return new() { X = x, Y = y, Dx = dx / l, Dy = dy / l, Ray = ray };
    }

    private static List<Hit> SortXY(IEnumerable<Hit> hits) => hits.OrderBy(h => h.X).ThenBy(h => h.Y).ToList();

    private static EllipseEntity Ell0() => new() { Cx = 0, Cy = 0, Mx = 10, My = 0, Ratio = 0.5, Start = 0, End = Vec.TwoPi };

    private static SplineEntity Spline0()
    {
        List<double> fit = [-10, -3, -4, 4, 2, -2, 8, 5, 12, 0];
        var g = Spline.FromFitPoints(fit)!;
        return new() { Degree = g.Degree, Ctrl = g.Ctrl, Knots = g.Knots, Fit = [], Closed = false };
    }

    [Fact]
    public void SegSegCrossingReportsParameters()
    {
        var h = Intersect.IntersectPrims(Seg(0, 0, 10, 10), Seg(0, 10, 10, 0));
        var p = Assert.Single(h);
        Close(p.X, 5);
        Close(p.Y, 5);
        Close(p.Ta, 0.5);
        Close(p.Tb, 0.5);
    }

    [Fact]
    public void SegSegMissParallelAndExtended()
    {
        Assert.Empty(Intersect.IntersectPrims(Seg(0, 0, 1, 1), Seg(0, 10, 10, 0)));
        Assert.Empty(Intersect.IntersectPrims(Seg(0, 0, 10, 0), Seg(0, 1, 10, 1)));
        var h = Intersect.IntersectPrims(Seg(0, 0, 1, 1), Seg(0, 10, 10, 0), new IntersectOpts { ExtA = true });
        Close(Assert.Single(h).Ta, 5);
    }

    [Fact]
    public void SegTouchingAtAnEndPointCounts()
    {
        var h = Intersect.IntersectPrims(Seg(0, 0, 10, 0), Seg(10, 0, 10, 10));
        var p = Assert.Single(h);
        Close(p.Ta, 1);
        Close(p.Tb, 0);
    }

    [Fact]
    public void SegInfAndRayDirection()
    {
        var h = Intersect.IntersectPrims(Seg(-5, 2, 5, 2), Inf(0, 0, 0, 1));
        Close(Assert.Single(h).Tb, 2);
        Assert.Empty(Intersect.IntersectPrims(Seg(-5, -2, 5, -2), Inf(0, 0, 0, 1, true)));
        Assert.Single(Intersect.IntersectPrims(Seg(-5, -2, 5, -2), Inf(0, 0, 0, 1)));
    }

    [Fact]
    public void InfInfCrossing()
    {
        var h = Intersect.IntersectPrims(Inf(0, 0, 1, 0), Inf(3, 3, 0, 1));
        var p = Assert.Single(h);
        Close(p.X, 3);
        Close(p.Y, 0);
        Close(p.Tb, -3);
    }

    [Fact]
    public void LineCircleTwoPointsTangentMiss()
    {
        var c = Arc(0, 0, 5, 0, Vec.TwoPi);
        var two = SortXY(Intersect.IntersectPrims(Seg(-10, 3, 10, 3), c));
        Assert.Equal(2, two.Count);
        Close(two[0].X, -4);
        Close(two[1].X, 4);
        var tan = Intersect.IntersectPrims(Seg(-10, 5, 10, 5), c);
        var tp = Assert.Single(tan);
        Close(tp.X, 0);
        Close(tp.Y, 5);
        Assert.Empty(Intersect.IntersectPrims(Seg(-10, 6, 10, 6), c));
        // Segment too short to reach the circle.
        Assert.Empty(Intersect.IntersectPrims(Seg(-1, 0, 1, 0), c));
        Assert.Equal(2, Intersect.IntersectPrims(Seg(-1, 0, 1, 0), c, new IntersectOpts { ExtA = true }).Count);
    }

    [Fact]
    public void LineArcRespectsTheSweepAndReportsAngles()
    {
        var a = Arc(0, 0, 5, 0, Math.PI);
        Assert.Equal(2, Intersect.IntersectPrims(Seg(-10, 3, 10, 3), a).Count);
        Assert.Empty(Intersect.IntersectPrims(Seg(-10, -3, 10, -3), a));
        Assert.Equal(2, Intersect.IntersectPrims(Seg(-10, -3, 10, -3), a, new IntersectOpts { ExtB = true }).Count);
        var v = Intersect.IntersectPrims(a, Seg(0, 0, 0, 10));
        var p = Assert.Single(v);
        Close(p.Ta, Math.PI / 2);
        Close(p.Tb, 0.5);
    }

    [Fact]
    public void ArcWrappingThroughAngleZero()
    {
        var a = Arc(0, 0, 1, 7 * Math.PI / 4, 9 * Math.PI / 4);
        var h = Intersect.IntersectPrims(Inf(0, 0, 1, 0), a);
        var p = Assert.Single(h);
        Close(p.X, 1);
        Close(p.Tb, Vec.TwoPi);
    }

    [Fact]
    public void CircleCircleTwoTangentsAndNone()
    {
        var c1 = Arc(0, 0, 5, 0, Vec.TwoPi);
        var two = SortXY(Intersect.IntersectPrims(c1, Arc(8, 0, 5, 0, Vec.TwoPi)));
        Assert.Equal(2, two.Count);
        Close(two[0].X, 4);
        Close(two[0].Y, -3);
        Close(Assert.Single(Intersect.IntersectPrims(c1, Arc(10, 0, 5, 0, Vec.TwoPi))).X, 5);
        Close(Assert.Single(Intersect.IntersectPrims(c1, Arc(2, 0, 3, 0, Vec.TwoPi))).X, 5);
        Assert.Empty(Intersect.IntersectPrims(c1, Arc(20, 0, 5, 0, Vec.TwoPi)));
        Assert.Empty(Intersect.IntersectPrims(c1, Arc(0, 0, 3, 0, Vec.TwoPi)));
        Assert.Empty(Intersect.IntersectPrims(c1, Arc(0, 0, 5, 0, Vec.TwoPi)));
    }

    [Fact]
    public void ArcArcSweepFiltering()
    {
        var h = Intersect.IntersectPrims(Arc(0, 0, 5, 0, Math.PI), Arc(8, 0, 5, 0, Vec.TwoPi));
        Close(Assert.Single(h).Y, 3);
    }

    [Fact]
    public void LineEllipseIsRefinedOntoTheExactCurve()
    {
        var el = Ell0();
        var pl = Assert.IsType<PlPrim>(Assert.Single(Prims.ToPrims(el)));
        var h = SortXY(Intersect.IntersectPrims(Seg(-20, 3, 20, 3), pl));
        Assert.Equal(2, h.Count);
        var x = 10 * Math.Sqrt(1 - 0.6 * 0.6);
        Close(h[0].X, -x);
        Close(h[1].X, x);
        Close(h[1].Y, 3, 1e-12);
        var p = Ellipse.Point(el, h[1].Tb);
        Close(p.X, h[1].X);
    }

    [Fact]
    public void CircleEllipseAndEllipseEllipse()
    {
        var el = Ell0();
        var pl = Assert.IsType<PlPrim>(Assert.Single(Prims.ToPrims(el)));
        var h = Intersect.IntersectPrims(Arc(0, 0, 7, 0, Vec.TwoPi), pl);
        Assert.Equal(4, h.Count);
        foreach (var p in h)
        {
            Close(Math.Sqrt(p.X * p.X + p.Y * p.Y), 7);
            Close(p.X / 10 * (p.X / 10) + p.Y / 5 * (p.Y / 5), 1);
        }
        var el2 = new EllipseEntity { Cx = 0, Cy = 0, Mx = 0, My = 10, Ratio = 0.5, Start = 0, End = Vec.TwoPi };
        var pl2 = Assert.IsType<PlPrim>(Assert.Single(Prims.ToPrims(el2)));
        var ee = Intersect.IntersectPrims(pl, pl2);
        Assert.Equal(4, ee.Count);
        foreach (var p in ee)
        {
            Close(p.X / 10 * (p.X / 10) + p.Y / 5 * (p.Y / 5), 1);
            Close(p.X / 5 * (p.X / 5) + p.Y / 10 * (p.Y / 10), 1);
        }
    }

    [Fact]
    public void LineSpline()
    {
        var spline = Spline0();
        var pl = Assert.IsType<PlPrim>(Assert.Single(Prims.ToPrims(spline)));
        var h = Intersect.IntersectPrims(Inf(0, 0, 1, 0), pl);
        Assert.True(h.Count >= 3);
        foreach (var p in h) Close(p.Y, 0);
    }

    [Fact]
    public void NoIntersectionWithDistantCurves()
    {
        var pl = Assert.IsType<PlPrim>(Assert.Single(Prims.ToPrims(Ell0())));
        Assert.Empty(Intersect.IntersectPrims(Seg(100, 100, 200, 200), pl));
        Assert.Empty(Intersect.IntersectPrims(Arc(100, 0, 1, 0, Vec.TwoPi), pl));
    }

    [Fact]
    public void IntersectsPolylinesWithBulgesAndLines()
    {
        var poly = new PolylineEntity { Pts = [0, 0, 0, 10, 0, 1, 10, 10, 0], Closed = false };
        var line = new LineEntity { X1 = 2, Y1 = -2, X2 = 20, Y2 = 7 };
        // Crosses the bottom edge and the half circle on the right.
        Assert.Equal(2, Intersect.IntersectEntities(poly, line).Count);
    }

    [Fact]
    public void FindsPolylineSelfIntersections()
    {
        var bow = new PolylineEntity { Pts = [0, 0, 0, 10, 10, 0, 10, 0, 0, 0, 10, 0], Closed = false };
        var s = Intersect.SelfIntersections(bow);
        var p = Assert.Single(s);
        Close(p.X, 5);
        Close(p.Y, 5);
    }

    [Fact]
    public void ReportsNeighbouringSegmentsThatCrossAwayFromTheirSharedVertex()
    {
        // A line, then an arc, both curling back across the previous segment.
        var hook = new PolylineEntity { Pts = [0, 0, -2, 10, 0, 0, 5, 20, 0], Closed = false };
        Assert.Single(Intersect.SelfIntersections(hook));
        var arcs = new PolylineEntity { Pts = [0, 0, 1, 10, 0, -3, 4, 2, 0], Closed = false };
        var s = Intersect.SelfIntersections(arcs);
        var p = Assert.Single(s);
        Assert.Equal((0, 1), (p.I, p.J));
        // Shared vertices alone are not crossings, also across zero-length segments.
        var lens = new PolylineEntity { Pts = [0, 0, 0.5, 10, 0, 0.5, 0, 0, 0], Closed = true };
        Assert.Empty(Intersect.SelfIntersections(lens));
        var square = new PolylineEntity { Pts = [0, 0, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0], Closed = true };
        Assert.Empty(Intersect.SelfIntersections(square));
    }

    [Fact]
    public void ClosestPointHandlesLinesRaysAndXlines()
    {
        var c = Nearest.ClosestPoint(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 }, 5, 3)!;
        Close(c.X, 5);
        Close(c.D, 3);
        var r = Nearest.ClosestPoint(new RayEntity { X = 0, Y = 0, Dx = 1, Dy = 0 }, -5, 3)!;
        Close(r.X, 0);
        var x = Nearest.ClosestPoint(new XLineEntity { X = 0, Y = 0, Dx = 1, Dy = 0 }, -5, 3)!;
        Close(x.X, -5);
    }

    [Fact]
    public void ClosestPointOnArcsOutsideTheSweepGoesToAnEnd()
    {
        var a = new ArcEntity { Cx = 0, Cy = 0, R = 5, Start = 0, End = Math.PI / 2 };
        var c = Nearest.ClosestPoint(a, -1, -10)!;
        Close(c.X, 5);
        Close(c.Y, 0);
        Close(Nearest.DistanceTo(new CircleEntity { Cx = 0, Cy = 0, R = 5 }, 0, 9), 4);
    }

    [Fact]
    public void ClosestPointHandlesBulgedPolylinesEllipsesAndSplines()
    {
        var poly = new PolylineEntity { Pts = [0, 0, 1, 10, 0, 0], Closed = false };
        var c = Nearest.ClosestPoint(poly, 5, -20)!;
        Close(c.X, 5);
        Close(c.Y, -5);
        var e = Nearest.ClosestPoint(Ell0(), 0, 20)!;
        Close(e.X, 0);
        Close(e.Y, 5);
        var spline = Spline0();
        var s = Nearest.ClosestPoint(spline, 2, 10)!;
        // The foot is normal to the curve: compare with brute force sampling.
        var best = double.PositiveInfinity;
        var pl = Assert.IsType<PlPrim>(Assert.Single(Prims.ToPrims(spline))).Pts;
        for (var i = 0; i + 1 < pl.Count; i += 2)
            best = Math.Min(best, Math.Sqrt((pl[i] - 2) * (pl[i] - 2) + (pl[i + 1] - 10) * (pl[i + 1] - 10)));
        Assert.True(s.D <= best + 1e-12);
        Assert.Null(Nearest.ClosestPoint(new TextEntity { X = 0, Y = 0, Value = "x" }, 0, 0));
    }

    private static void SamePt(Pt p, double x, double y, double eps = 1e-9)
    {
        Close(p.X, x, eps);
        Close(p.Y, y, eps);
    }

    [Fact]
    public void SnapEndpointsAndMidpoints()
    {
        var e = Snaps.Endpoints(new LineEntity { X1 = 0, Y1 = 0, X2 = 4, Y2 = 0 });
        Assert.Equal(2, e.Count);
        SamePt(e[0], 0, 0);
        SamePt(e[1], 4, 0);
        var poly = new PolylineEntity { Pts = [0, 0, 0, 10, 0, 1, 10, 10, 0], Closed = false };
        Assert.Equal(3, Snaps.Endpoints(poly).Count);
        var m = Snaps.Midpoints(poly);
        Assert.Equal(2, m.Count);
        Close(m[1].X, 15);
        Close(m[1].Y, 5);
        var am = Snaps.Midpoints(new ArcEntity { Cx = 0, Cy = 0, R = 2, Start = 0, End = Math.PI });
        Close(am[0].X, 0);
        Close(am[0].Y, 2);
    }

    [Fact]
    public void SnapCentersQuadrantsAndNodes()
    {
        var poly = new PolylineEntity { Pts = [0, 0, 0, 10, 0, 1, 10, 10, 0], Closed = false };
        var c = Snaps.Centers(poly);
        Close(Assert.Single(c).X, 10);
        Close(c[0].Y, 5);
        Assert.Equal(4, Snaps.Quadrants(new CircleEntity { Cx = 0, Cy = 0, R = 1 }).Count);
        var q = Snaps.Quadrants(new ArcEntity { Cx = 0, Cy = 0, R = 1, Start = -0.1, End = Math.PI / 2 + 0.1 });
        Assert.Equal(2, q.Count);
        Assert.Equal(4, Snaps.Quadrants(Ell0()).Count);
        var n = Snaps.Nodes(new PointEntity { X = 3, Y = 4 });
        SamePt(Assert.Single(n), 3, 4);
    }

    [Fact]
    public void PerpendicularFeetLieOnTheEntity()
    {
        var f = Snaps.PerpendicularFrom(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 }, 3, 5);
        SamePt(Assert.Single(f), 3, 0);
        Assert.Empty(Snaps.PerpendicularFrom(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 }, 13, 5));
        Assert.Equal(2, Snaps.PerpendicularFrom(new CircleEntity { Cx = 0, Cy = 0, R = 5 }, 10, 0).Count);
        Assert.Single(Snaps.PerpendicularFrom(new ArcEntity { Cx = 0, Cy = 0, R = 5, Start = -1, End = 1 }, 10, 0));
        Assert.True(Snaps.PerpendicularFrom(Ell0(), 3, 20).Count >= 2);
        // Both feet on a small circle survive far from the origin.
        const double o = 5e6;
        Assert.Equal(2, Snaps.PerpendicularFrom(new CircleEntity { Cx = o, Cy = o, R = 0.4 }, o + 2, o + 0.1).Count);
        var pl = new PolylineEntity { Pts = [o, o, 0, o + 1, o, 0, o + 1, o + 1, 0], Closed = false };
        Assert.Equal(2, Snaps.PerpendicularFrom(pl, o + 0.5, o + 0.5).Count);
    }

    [Fact]
    public void TangentPointsFromABasePoint()
    {
        var t = Snaps.TangentsFrom(new CircleEntity { Cx = 0, Cy = 0, R = 5 }, 10, 0)
            .OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        Assert.Equal(2, t.Count);
        Close(t[0].X, 2.5);
        Close(Math.Abs(t[0].Y), 5 * Math.Sqrt(3) / 2);
        Assert.Empty(Snaps.TangentsFrom(new CircleEntity { Cx = 0, Cy = 0, R = 5 }, 1, 0));
        var te = Snaps.TangentsFrom(Ell0(), 20, 0);
        Assert.Equal(2, te.Count);
        foreach (var p in te)
        {
            // Tangency: the line from the base point is perpendicular to the normal.
            var nx = p.X / 100;
            var ny = p.Y / 25;
            Close((p.X - 20) * nx + p.Y * ny, 0);
        }
    }

    [Fact]
    public void GeometricCenterOfAClosedPolyline()
    {
        var g = Snaps.GeometricCenter(new PolylineEntity { Pts = [0, 0, 0, 4, 0, 0, 4, 2, 0, 0, 2, 0], Closed = true })!.Value;
        Close(g.X, 2);
        Close(g.Y, 1);
        Assert.Null(Snaps.GeometricCenter(new LineEntity { X1 = 0, Y1 = 0, X2 = 1, Y2 = 1 }));
    }

    [Fact]
    public void GeometricCenterOfTwoVertexClosedPolylines()
    {
        var g = Snaps.GeometricCenter(new PolylineEntity { Pts = [8, 7, 1, 2, 7, 1], Closed = true, Width = 1 })!.Value;
        Close(g.X, 5);
        Close(g.Y, 7);
        // Two straight vertices enclose nothing.
        Assert.Null(Snaps.GeometricCenter(new PolylineEntity { Pts = [0, 0, 0, 4, 0, 0], Closed = true }));
    }
}
