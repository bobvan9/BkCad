// Ported from reference/everything/src/cad/tests/grips.test.js (AGPL-3.0-only).
//
// Grip listing and grip edits for every entity type, the per-entity stretch
// rules behind the STRETCH command, and elliptical arc grip stability.

using BkCad.Core;
using BkCad.Editor;
using BkCad.Editor.Commands;
using BkCad.Geometry;
using Xunit;

namespace BkCad.Tests;

public class GripsTests
{
    private static void Close(double expected, double actual, double eps = 0.005) =>
        Assert.True(Math.Abs(expected - actual) <= eps, $"Expected {expected}, got {actual}");

    private static List<(double X, double Y)> Pts(List<Grip> g) => g.Select(p => (p.X, p.Y)).ToList();

    private static EllipseEntity Arc() =>
        new() { Cx = 0, Cy = 0, Mx = 10, My = 0, Ratio = 0.5, Start = 0, End = Math.PI / 2 };

    [Fact]
    public void ListsLineEndsAndMidpoint()
    {
        var g = GripOps.GripsOf(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        Assert.Equal(new List<(double, double)> { (0, 0), (5, 0), (10, 0) }, Pts(g));
    }

    [Fact]
    public void KeepsTheKnotsOfAControlPointSplineWhenAControlPointMoves()
    {
        var knots = new List<double> { 0, 0, 0, 0, 0.05, 0.1, 1, 1, 1, 1 };
        var ctrl = new List<double> { 0, 0, 1, 2, 2, 0, 3, 2, 10, 0, 20, 5 };
        var s = new SplineEntity { Degree = 3, Ctrl = ctrl, Knots = knots, Fit = new List<double>(), Closed = false };
        var moved = (SplineEntity)GripOps.ApplyGrip(s, 0, 0.01, 0);
        Assert.Equal(knots, moved.Knots);
        var want = new List<double>(ctrl);
        want[0] = 0.01;
        Assert.Equal(want, moved.Ctrl);
        // Far from the grip (past the span it influences) the curve does not move.
        foreach (var u in new[] { 0.2, 0.5, 0.9 })
        {
            var a = Spline.Eval(s, u);
            var b = Spline.Eval(moved, u);
            Assert.True(Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)) < 1e-12);
        }
    }

    [Fact]
    public void KeepsAFitPointSplineWhenAGripWouldMakeAllFitPointsCoincide()
    {
        var fit = new List<double> { 0, 0, 10, 0 };
        var geom = Spline.FromFitPoints(fit)!;
        var s = new SplineEntity { Degree = geom.Degree, Ctrl = geom.Ctrl, Knots = geom.Knots, Fit = fit, Closed = false };
        Assert.Same(s, GripOps.ApplyGrip(s, 1, 0, 0));
        var moved = (SplineEntity)GripOps.ApplyGrip(s, 1, 10, 5);
        Assert.Equal(new List<double> { 0, 0, 10, 5 }, moved.Fit);
        Assert.Equal(new List<double> { 10, 5 }, moved.Ctrl.Skip(moved.Ctrl.Count - 2).ToList());
    }

    [Fact]
    public void KeepsTheEndTangentsOfAFitPointSplineWhenAFitPointMoves()
    {
        var fit = new List<double> { 80, 0, 83, 5, 87, 2, 90, 8, 95, 3 };
        var freeGeom = Spline.FromFitPoints(fit)!;
        var free = new SplineEntity
        {
            Degree = freeGeom.Degree, Ctrl = freeGeom.Ctrl, Knots = freeGeom.Knots,
            Fit = new List<double>(fit), Closed = false,
        };
        // Built with DXF end tangents (groups 12/13): up at the start, diagonal at the end.
        var tanGeom = Spline.FromFitPoints(fit, false, [0, 1], [1, 1])!;
        var tan = new SplineEntity
        {
            Degree = tanGeom.Degree, Ctrl = tanGeom.Ctrl, Knots = tanGeom.Knots,
            Fit = new List<double>(fit), Closed = false,
        };
        // A grip dropped where it was leaves both curves as they were.
        var same = (SplineEntity)GripOps.ApplyGrip(tan, 2, 87, 2);
        for (var i = 0; i < tan.Ctrl.Count; i++) Close(tan.Ctrl[i], same.Ctrl[i], 5e-10);
        var sameFree = (SplineEntity)GripOps.ApplyGrip(free, 2, 87, 2);
        for (var i = 0; i < free.Ctrl.Count; i++) Close(free.Ctrl[i], sameFree.Ctrl[i], 5e-10);
        // Moving a fit point keeps the tangent directions; a curve without them stays free.
        var moved = (SplineEntity)GripOps.ApplyGrip(tan, 2, 87, 4);
        var c = moved.Ctrl;
        Close(80, c[2], 5e-10);
        Assert.True(c[3] > 0);
        var n = c.Count;
        Close(c[n - 2] - c[n - 4], c[n - 1] - c[n - 3], 5e-10);
        var refGeom = Spline.FromFitPoints(moved.Fit)!;
        var movedFree = (SplineEntity)GripOps.ApplyGrip(free, 2, 87, 4);
        for (var i = 0; i < movedFree.Ctrl.Count; i++) Close(refGeom.Ctrl[i], movedFree.Ctrl[i], 5e-10);
        var st = (SplineEntity)CmdModify.StretchEntity(tan, (x, y) => x > 86 && x < 88 && y > 1 && y < 3, 0, 2);
        Close(80, st.Ctrl[2], 5e-10);
    }

    [Fact]
    public void StretchesLineEndsAndMovesWithTheMidpoint()
    {
        var l = new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 };
        var a = (LineEntity)GripOps.ApplyGrip(l, 2, 20, 5);
        Assert.Equal((0.0, 0.0, 20.0, 5.0), (a.X1, a.Y1, a.X2, a.Y2));
        var b = (LineEntity)GripOps.ApplyGrip(l, 1, 5, 3);
        Assert.Equal((0.0, 3.0, 10.0, 3.0), (b.X1, b.Y1, b.X2, b.Y2));
    }

    [Fact]
    public void MovesCirclesByTheCentreAndResizesByQuadrants()
    {
        var c = new CircleEntity { Cx = 0, Cy = 0, R = 5 };
        Assert.Equal(5, GripOps.GripsOf(c).Count);
        var moved = (CircleEntity)GripOps.ApplyGrip(c, 0, 3, 4);
        Assert.Equal((3.0, 4.0, 5.0), (moved.Cx, moved.Cy, moved.R));
        Close(8, ((CircleEntity)GripOps.ApplyGrip(c, 1, 0, 8)).R);
    }

    [Fact]
    public void KeepsArcsPassingThroughTheirMiddleGripWhenAnEndMoves()
    {
        var a = new ArcEntity { Cx = 0, Cy = 0, R = 10, Start = 0, End = Math.PI };
        var mid = GripOps.GripsOf(a)[1];
        var b = (ArcEntity)GripOps.ApplyGrip(a, 2, -10, -2);
        Close(b.R, Math.Sqrt((mid.X - b.Cx) * (mid.X - b.Cx) + (mid.Y - b.Cy) * (mid.Y - b.Cy)), 5e-7);
        Close(b.R, Math.Sqrt((-10 - b.Cx) * (-10 - b.Cx) + (-2 - b.Cy) * (-2 - b.Cy)), 5e-7);
    }

    [Fact]
    public void MovesPolylineVerticesAndStraightSegments()
    {
        var p = new PolylineEntity
        {
            Pts = new List<double> { 0, 0, 0, 10, 0, 0, 10, 10, 0 }, Closed = false, Width = 0,
        };
        var g = GripOps.GripsOf(p);
        Assert.Equal(5, g.Count);
        var v = (PolylineEntity)GripOps.ApplyGrip(p, 1, 12, 1);
        Assert.Equal(new List<double> { 12, 1 }, v.Pts.GetRange(3, 2));
        // Segment grip 3 is the midpoint of the first segment: both ends move.
        var moved = (PolylineEntity)GripOps.ApplyGrip(p, 3, 5, 2);
        Assert.Equal(new List<double> { 0, 2 }, moved.Pts.GetRange(0, 2));
        Assert.Equal(new List<double> { 10, 2 }, moved.Pts.GetRange(3, 2));
    }

    [Fact]
    public void BendsAnArcSegmentThroughADraggedMidpoint()
    {
        var p = new PolylineEntity { Pts = new List<double> { 0, 0, 1, 10, 0, 0 }, Closed = false, Width = 0 };
        var g = GripOps.GripsOf(p);
        var segGrip = g.FindIndex(x => x.Kind == "seg");
        // A bulge of 1 is a half circle below the chord (to the right of travel).
        Close(-5, g[segGrip].Y);
        var flat = (PolylineEntity)GripOps.ApplyGrip(p, segGrip, 5, -2);
        Assert.True(flat.Pts[2] > 0);
        Assert.True(flat.Pts[2] < 1);
        var flipped = (PolylineEntity)GripOps.ApplyGrip(p, segGrip, 5, 3);
        Assert.True(flipped.Pts[2] < 0);
    }

    [Fact]
    public void EditsDimensionDefinitionPointsAndTextLocation()
    {
        var d = new DimensionEntity
        {
            DimType = "linear", X1 = 0, Y1 = 0, X2 = 10, Y2 = 0, Lx = 5, Ly = -5, Rot = 0,
        };
        var moved = (DimensionEntity)GripOps.ApplyGrip(d, 2, 5, -9);
        Assert.Equal((5.0, -9.0), (moved.Lx, moved.Ly));
    }

    [Fact]
    public void StretchEntityMovesOnlyTheVerticesInsideTheWindow()
    {
        var l = new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 };
        var ls = (LineEntity)CmdModify.StretchEntity(l, (x, _) => x > 5, 3, 0);
        Assert.Equal((0.0, 13.0), (ls.X1, ls.X2));
        var p = new PolylineEntity
        {
            Pts = new List<double> { 0, 0, 0, 10, 0, 0, 10, 5, 0 }, Closed = false, Width = 0,
        };
        var ps = (PolylineEntity)CmdModify.StretchEntity(p, (x, _) => x > 5, 0, 2);
        Assert.Equal(new List<double> { 0, 0, 0, 10, 2, 0, 10, 7, 0 }, ps.Pts);
    }

    [Fact]
    public void StretchEntityMovesSinglePointObjectsWholeWhenTheirPointIsInside()
    {
        var c = new CircleEntity { Cx = 8, Cy = 0, R = 1 };
        var cs = (CircleEntity)CmdModify.StretchEntity(c, (x, _) => x > 5, 1, 1);
        Assert.Equal((9.0, 1.0), (cs.Cx, cs.Cy));
        var c2 = new CircleEntity { Cx = 2, Cy = 0, R = 1 };
        Assert.Same(c2, CmdModify.StretchEntity(c2, (x, _) => x > 5, 1, 1));
    }

    [Fact]
    public void HasStartAndEndGripsOnTheArcEndsAndAFullEllipseHasNone()
    {
        var g = GripOps.GripsOf(Arc());
        Assert.Equal(7, g.Count);
        Close(10, g[5].X);
        Close(0, g[5].Y);
        Close(0, g[6].X);
        Close(5, g[6].Y);
        var full = new EllipseEntity { Cx = 0, Cy = 0, Mx = 10, My = 0, Ratio = 0.5, Start = 0, End = Math.PI * 2 };
        Assert.Equal(5, GripOps.GripsOf(full).Count);
    }

    [Fact]
    public void MovesAnEllipticalArcEndAlongTheEllipse()
    {
        var e = (EllipseEntity)GripOps.ApplyGrip(Arc(), 6, -10, 0);
        Assert.Equal(0.0, e.Start);
        Close(Math.PI, e.End);
        var s = (EllipseEntity)GripOps.ApplyGrip(Arc(), 5, 0, -5);
        Close(3 * Math.PI / 2, s.Start);
        Assert.Equal(Math.PI / 2, s.End);
    }

    [Fact]
    public void DoesNotCloseTheArcWhenAnEndIsDroppedOnTheOtherEnd()
    {
        var arc = Arc();
        Assert.Same(arc, GripOps.ApplyGrip(arc, 5, 0, 5));
    }

    [Fact]
    public void KeepsAnEllipticalArcInPlaceWhenEitherMajorGripIsDraggedInsideTheMinorRadius()
    {
        foreach (var rot in new[] { 0, 0.7 })
        {
            var ux = Math.Cos(rot);
            var uy = Math.Sin(rot);
            var e = new EllipseEntity
            {
                Cx = 1, Cy = 2, Mx = 10 * ux, My = 10 * uy, Ratio = 0.5, Start = 0.4, End = 2.2,
            };
            // Minor radius 5: a major radius of 5.01 keeps the axes, 4.99 swaps them.
            // The arc must not jump between the two.
            foreach (var (i, s) in new[] { (1, 1.0), (2, -1.0) })
            {
                var before = (EllipseEntity)GripOps.ApplyGrip(e, i, e.Cx + s * ux * 5.01, e.Cy + s * uy * 5.01);
                var after = (EllipseEntity)GripOps.ApplyGrip(e, i, e.Cx + s * ux * 4.99, e.Cy + s * uy * 4.99);
                Close(4.99 / 5, after.Ratio, 5e-10);
                foreach (var k in new Func<EllipseEntity, double>[] { x => x.Start, x => x.End })
                {
                    var a = Ellipse.Point(before, k(before));
                    var b = Ellipse.Point(after, k(after));
                    Assert.True(Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)) < 0.05);
                }
            }
        }
    }
}
