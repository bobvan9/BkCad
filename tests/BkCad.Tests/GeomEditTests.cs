// Ported from reference/everything/src/cad/tests/geom-edit.test.js.
// Offset, trim, extend, break, fillet, chamfer, join and explode
// (core/geom/offset.js, trim.js, break.js, fillet.js, join.js, explode.js).

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Tests;

public class GeomEditTests
{
    private static void Close(double a, double b, double eps = 1e-9) =>
        Assert.True(Math.Abs(a - b) <= eps, $"{a} should be {b} (eps {eps})");

    private static void ClosePt(double x, double y, double px, double py, double eps = 1e-9)
    {
        Close(x, px, eps);
        Close(y, py, eps);
    }

    private static LineEntity Line(double x1, double y1, double x2, double y2, int id = 0) =>
        new() { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Layer = "L1", Color = 2, Id = id };

    private static Prim Vline(double x) => Prims.ToPrims(Line(x, -100, x, 100))[0];

    private static Prim Hline(double y) => Prims.ToPrims(Line(-100, y, 100, y))[0];

    private static PolylineEntity Poly(double[] pts, bool closed) =>
        new() { Pts = [.. pts], Closed = closed, Width = 0 };

    private static PolylineEntity Rect(double w, double h, int id = 0) =>
        new() { Pts = [0, 0, 0, w, 0, 0, w, h, 0, 0, h, 0], Closed = true, Width = 0, Id = id };

    private static Entity One(List<Entity>? r) => Assert.Single(r!);

    [Fact]
    public void OffsetsLinesXlinesAndRaysToThePickedSide()
    {
        var l = (LineEntity)One(Offset.OffsetEntity(Line(0, 0, 10, 0, 4), 2, 5, 5));
        Close(l.X1, 0);
        Close(l.Y1, 2);
        Close(l.X2, 10);
        Close(l.Y2, 2);
        Assert.Equal("L1", l.Layer);
        Assert.Equal(2, l.Color);
        Assert.Equal(0, l.Id);
        var r = (LineEntity)One(Offset.OffsetEntity(Line(0, 0, 10, 0), 2, 5, -5));
        Close(r.Y1, -2);
        var x = (XLineEntity)One(Offset.OffsetEntity(new XLineEntity { X = 0, Y = 0, Dx = 0, Dy = 1 }, 3, 10, 0));
        Close(x.X, 3);
        Assert.Null(Offset.OffsetEntity(Line(0, 0, 10, 0), 2, 20, 0));
    }

    [Fact]
    public void OffsetsCirclesAndArcsRefusingCollapse()
    {
        Assert.Equal(6, ((CircleEntity)One(Offset.OffsetEntity(new CircleEntity { Cx = 0, Cy = 0, R = 5 }, 1, 10, 0))).R);
        Assert.Equal(4, ((CircleEntity)One(Offset.OffsetEntity(new CircleEntity { Cx = 0, Cy = 0, R = 5 }, 1, 1, 0))).R);
        Assert.Null(Offset.OffsetEntity(new CircleEntity { Cx = 0, Cy = 0, R = 5 }, 5, 1, 0));
        var a = (ArcEntity)One(Offset.OffsetEntity(
            new ArcEntity { Cx = 0, Cy = 0, R = 5, Start = 0, End = 1 }, 2, 0, 0));
        Close(a.R, 3);
        Close(a.Start, 0);
        Close(a.End, 1);
    }

    [Fact]
    public void OffsetsAClosedRectangleInwardAndOutward()
    {
        foreach (var poly in new[]
                 {
                     Rect(10, 6), Poly([0, 6, 0, 10, 6, 0, 10, 0, 0, 0, 0, 0], true),
                 })
        {
            var inner = (PolylineEntity)One(Offset.OffsetEntity(poly, 1, 5, 3));
            Assert.True(inner.Closed);
            Assert.Equal(12, inner.Pts.Count);
            Close(Measure.AreaOf(inner), 8 * 4);
            var outer = (PolylineEntity)One(Offset.OffsetEntity(poly, 1, 20, 3));
            Assert.Equal(12, outer.Pts.Count);
            Close(Measure.AreaOf(outer), 12 * 8);
        }
    }

    [Fact]
    public void OffsetsAClosedStadiumWithBulges()
    {
        var st = Poly([0, 0, 0, 10, 0, 1, 10, 10, 0, 0, 10, 1], true);
        Close(Measure.AreaOf(st), 100 + Math.PI * 25);
        var o = (PolylineEntity)One(Offset.OffsetEntity(st, 2, 30, 5));
        Close(Measure.AreaOf(o), 10 * 14 + Math.PI * 49);
        var i = (PolylineEntity)One(Offset.OffsetEntity(st, 2, 5, 5));
        Close(Measure.AreaOf(i), 10 * 6 + Math.PI * 9);
    }

    [Fact]
    public void SplitsInwardOffsetsOfClosedPolylinesWhereANeckCollapses()
    {
        // Two 10 x 10 squares joined by a 2-high neck.
        var db = Poly([
            0, 0, 0, 10, 0, 0, 10, 4, 0, 20, 4, 0, 20, 0, 0, 30, 0, 0,
            30, 10, 0, 20, 10, 0, 20, 6, 0, 10, 6, 0, 10, 10, 0, 0, 10, 0,
        ], true);
        db.Layer = "L1";
        Close(Measure.AreaOf(One(Offset.OffsetEntity(db, 0.5, 5, 5))), 173);
        foreach (var (d, side) in new[] { (1.0, 8.0), (1.5, 7.0), (3.0, 4.0) })
        {
            var r = Offset.OffsetEntity(db, d, 5, 5)!;
            Assert.Equal(2, r.Count);
            foreach (var e in r)
            {
                var p = (PolylineEntity)e;
                Assert.True(p.Closed);
                Assert.Equal("L1", p.Layer);
                Assert.Equal(12, p.Pts.Count);
                Close(Measure.AreaOf(p), side * side);
            }
        }
        Assert.Null(Offset.OffsetEntity(db, 6, 5, 5));
        // An L whose arms are thinner than twice the distance leaves nothing.
        var l = Poly([0, 0, 0, 10, 0, 0, 10, 2, 0, 2, 2, 0, 2, 10, 0, 0, 10, 0], true);
        Assert.Null(Offset.OffsetEntity(l, 1.5, 1, 1));
        Close(Measure.AreaOf(One(Offset.OffsetEntity(l, 0.5, 1, 1))), 17);
        // Outward offsets close a narrow gap.
        var c = Poly([0, 0, 0, 10, 0, 0, 10, 1, 0, 1, 1, 0, 1, 9, 0, 10, 9, 0, 10, 10, 0, 0, 10, 0], true);
        var o = (PolylineEntity)One(Offset.OffsetEntity(c, 4, -5, 5));
        Assert.Equal(12, o.Pts.Count);
        Close(Measure.AreaOf(o), 18 * 18);
    }

    [Fact]
    public void DropsOffsetLoopsThatEndUpOutsideTheShape()
    {
        // Collapsing inward offset whose raw corners overshoot far outside.
        var p = Poly([
            7.119, 0, 0, 6.424, 2.661, -0.265, 5.419, 5.419, 0, 2.141, 5.17, 0, 0, 9.795, -0.154, -1.494,
            3.608, 0, -6.145, 6.145, 0, -7.271, 3.012, -0.004, -5.106, 0, 0, -2.866, -1.187, 0, -3.483,
            -3.483, 0, -2.88, -6.954, 0, 0, -7.483, 0, 1.22, -2.946, -0.263, 5.373, -5.373, 0, 8.483,
            -3.514, 0,
        ], true);
        var o = One(Offset.OffsetEntity(p, 3, 0, 0));
        var ring = Tessellate.TessellateEntity(o, 1e-4)[0].Pts;
        for (var i = 0; i + 1 < ring.Count; i += 2)
            Assert.True(Nearest.DistanceTo(p, ring[i], ring[i + 1]) > 3 - 1e-9);
        Close(Measure.AreaOf(o), 6.9085, 1e-4);
    }

    [Fact]
    public void OffsetsHeavilyCollapsingClosedPolylinesIntoValidLoops()
    {
        // Fuzz-derived shapes whose offsets crossed themselves or came closer than
        // the distance when collapsed segments were joined to far neighbours.
        double[] inward =
        [
            7.48, 0, -0.36, 2.31, 1.94, 0, 1.58, 8.95, 0.21, -2.61, 4.53, 0, -8.79, 3.2, 0, -2.9, -1.05,
            0, -2.22, -3.84, 0, 1.04, -5.9, -0.26, 6.35, -5.33, 0,
        ];
        double[] outward =
        [
            5.91, 0, -0.06, 2.97, 1.91, 0.38, 3.7, 8.11, 0, -1.35, 9.37, 0, -4.95, 5.71, 0, -8.33, 2.45,
            -0.31, -9.42, -2.77, 0, -5.68, -6.56, 0.37, -0.87, -6.02, 0, 3.12, -6.84, 0.38, 3.83, -2.46,
            -0.35,
        ];
        foreach (var (pts, sx) in new[] { (inward, 0.0), (outward, 50.0) })
        {
            var p = Poly(pts, true);
            var o = Offset.OffsetEntity(p, 3, sx, 0);
            Assert.NotNull(o);
            foreach (var e in o!)
            {
                Assert.Empty(Intersect.SelfIntersections((PolylineEntity)e));
                var ring = Tessellate.TessellateEntity(e, 1e-4)[0].Pts;
                for (var i = 0; i + 1 < ring.Count; i += 2)
                    Assert.True(Nearest.DistanceTo(p, ring[i], ring[i + 1]) > 3 - 1e-6);
            }
        }
    }

    [Fact]
    public void LinksConcaveCornersOfOpenOffsetsThatJustMissInsteadOfLoopingRound()
    {
        var o = (PolylineEntity)One(Offset.OffsetEntity(Poly([
            0, 0, 0, 0.69, 1.13, 0, 0.55, 3.25, 0, -4.54, 5.39, 0, -6.56, 4.34, 0, -7.74, 3.15, -0.27,
            -7.17, 1.87, 0.46, -8.82, 0.18, 0, -9.25, -1.03, 0,
        ], false), 2, 0.356, 0.557));
        Assert.Empty(Intersect.SelfIntersections(o));
        // No join sweeps more than half a turn.
        for (var i = 2; i < o.Pts.Count; i += 3) Assert.True(Math.Abs(o.Pts[i]) < 1);
    }

    [Fact]
    public void OffsetsOpenPolylinesWithTangentArcsKeepingAConstantDistance()
    {
        var b = Math.Tan(Math.PI / 8);
        var p = Poly([0, 0, 0, 10, 0, b, 15, 5, 0, 15, 20, 0], false);
        var o = (PolylineEntity)One(Offset.OffsetEntity(p, 1.5, 5, 5));
        Assert.False(o.Closed);
        var pts = Tessellate.TessellateEntity(o, 1e-4)[0].Pts;
        for (var i = 0; i + 1 < pts.Count; i += 2) Close(Nearest.DistanceTo(p, pts[i], pts[i + 1]), 1.5);
        Close(o.Pts[0], 0);
        Close(o.Pts[1], 1.5);
        var arc = Bulge.ArcFromBulge(o.Pts[3], o.Pts[4], o.Pts[6], o.Pts[7], o.Pts[5])!.Value;
        Close(arc.R, 3.5);
    }

    [Fact]
    public void MitersOuterCornersAndTrimsInnerCornersOfOpenPolylines()
    {
        var p = Poly([0, 0, 0, 10, 0, 0, 10, 10, 0], false);
        var inner = (PolylineEntity)One(Offset.OffsetEntity(p, 1, 5, 5));
        double[] want = [0, 1, 0, 9, 1, 0, 9, 10, 0];
        Assert.Equal(9, inner.Pts.Count);
        for (var i = 0; i < want.Length; i++) Close(inner.Pts[i], want[i]);
        var outer = (PolylineEntity)One(Offset.OffsetEntity(p, 1, 5, -5));
        double[] want2 = [0, -1, 0, 11, -1, 0, 11, 10, 0];
        Assert.Equal(9, outer.Pts.Count);
        for (var i = 0; i < want2.Length; i++) Close(outer.Pts[i], want2[i]);
    }

    [Fact]
    public void DropsCollapsedArcSegmentsAndJoinsTheNeighbours()
    {
        // A small CCW arc that collapses when offset 2 to the left.
        var p = Poly([0, 0, 0, 10, 0, Math.Tan(Math.PI / 8), 11, 1, 0, 11, 10, 0], false);
        var o = (PolylineEntity)One(Offset.OffsetEntity(p, 2, 5, 5));
        for (var i = 2; i < o.Pts.Count; i += 3) Assert.Equal(0, o.Pts[i]);
        Close(o.Pts[3], 9);
        Close(o.Pts[4], 2);
    }

    [Fact]
    public void GivesAFiniteBulgeWhenOneArcSurvivesCollapseRemoval()
    {
        var r = Offset.OffsetPolylinePts(
            [5.145, 0, 0.346, -2.7526, 4.7677, -0.7423, -2.2468, -3.8916, 0], true, -5)!.Value;
        Assert.Equal(6, r.Pts.Count);
        Assert.All(r.Pts, v => Assert.True(double.IsFinite(v)));
    }

    [Fact]
    public void RemovesManyCollapsingSegmentsOfADenseWavyOutline()
    {
        var pts = new List<double>();
        const int n = 4000;
        for (var i = 0; i < n; i++)
        {
            var a = i / (double)n * Vec.TwoPi;
            var r = 100 + 5 * Math.Sin(a * 40);
            pts.Add(r * Math.Cos(a));
            pts.Add(r * Math.Sin(a));
            pts.Add(0);
        }
        var o = (PolylineEntity)One(Offset.OffsetEntity(new PolylineEntity { Pts = pts, Closed = true }, 3, 0, 0));
        Assert.True(o.Closed);
        for (var i = 0; i < o.Pts.Count; i += 3)
            Assert.True(Math.Sqrt(o.Pts[i] * o.Pts[i] + o.Pts[i + 1] * o.Pts[i + 1]) < 105 - 3 + 1e-6);
    }

    private static SplineEntity SplineOf(List<double> fit, List<double> ctrl, List<double> knots, bool closed) =>
        new() { Degree = 3, Ctrl = ctrl, Knots = knots, Fit = fit, Closed = closed };

    [Fact]
    public void MeasuresDistancesToASplineOnItsConcaveSideOnTheCurve()
    {
        List<double> fit = [0, 0, 5, 3, 10, 0];
        var g = Spline.FromFitPoints(fit)!;
        var s = SplineOf([], g.Ctrl, g.Knots, false);
        var o = (PolylineEntity)One(Offset.OffsetEntity(s, 0.5, 5, 0));
        for (var i = 0; i < o.Pts.Count; i += 3)
            Close(Nearest.DistanceTo(s, o.Pts[i], o.Pts[i + 1]), 0.5);
    }

    [Fact]
    public void TrimsClosedEllipseAndSplineOffsetsBeyondTheCurveRadius()
    {
        var e = new EllipseEntity { Cx = 0, Cy = 0, Mx = 10, My = 0, Ratio = 0.3, Start = 0, End = Vec.TwoPi };
        // Wider than the minor semi-axis: nothing is left inside.
        Assert.Null(Offset.OffsetEntity(e, 4, 0, 0));
        List<double> fit = [0, 0, 5, 1, 10, 0, 10, 10, 5, 9, 0, 10];
        var g = Spline.FromFitPoints(fit, true)!;
        var s = SplineOf(fit, g.Ctrl, g.Knots, true);
        foreach (var (src, d, sx, sy) in new (Entity, double, double, double)[] { (e, 2, 0, 0), (s, 2, 5, 5) })
        {
            var o = (PolylineEntity)One(Offset.OffsetEntity(src, d, sx, sy));
            Assert.True(o.Closed);
            Assert.Empty(Intersect.SelfIntersections(o));
            for (var i = 0; i < o.Pts.Count; i += 3)
                Assert.True(Nearest.DistanceTo(src, o.Pts[i], o.Pts[i + 1]) > d - 1e-6);
        }
    }

    [Fact]
    public void OffsetsEllipsesAndSplinesAsPolylinesWithinTolerance()
    {
        var e = new EllipseEntity { Cx = 0, Cy = 0, Mx = 10, My = 0, Ratio = 0.5, Start = 0, End = Vec.TwoPi };
        var o = (PolylineEntity)One(Offset.OffsetEntity(e, 1, 0, 20));
        Assert.True(o.Closed);
        for (var i = 0; i < o.Pts.Count; i += 3)
            Close(Nearest.DistanceTo(e, o.Pts[i], o.Pts[i + 1]), 1, 1e-6);
        List<double> fit = [0, 0, 5, 3, 10, 0];
        var g = Spline.FromFitPoints(fit)!;
        var s = SplineOf([], g.Ctrl, g.Knots, false);
        var os = (PolylineEntity)One(Offset.OffsetEntity(s, 0.5, 5, 10));
        for (var i = 0; i < os.Pts.Count; i += 3)
            Close(Nearest.DistanceTo(s, os.Pts[i], os.Pts[i + 1]), 0.5, 1e-6);
    }

    [Fact]
    public void RemovesTheMiddleOfALineBetweenTwoCutters()
    {
        var r = Trim.TrimEntity(Line(0, 0, 10, 0, 9), [Vline(3), Vline(7)], 5, 0.1)!;
        Assert.True(r.Remove);
        Assert.Equal(2, r.Add.Count);
        var a0 = (LineEntity)r.Add[0];
        var a1 = (LineEntity)r.Add[1];
        Close(a0.X1, 0);
        Close(a0.Y1, 0);
        Assert.Equal("L1", a0.Layer);
        Close(a0.X2, 3);
        Close(a1.X1, 7);
        Assert.Equal(10, a1.X2);
        Assert.Equal(0, a0.Id);
    }

    [Fact]
    public void TrimRemovesAnEndPieceAndIgnoresNonCrossingCutters()
    {
        var r = Trim.TrimEntity(Line(0, 0, 10, 0), [Vline(3), Vline(7)], 1, 0)!;
        Assert.Single(r.Add);
        Close(((LineEntity)r.Add[0]).X1, 3);
        Assert.Null(Trim.TrimEntity(Line(0, 0, 10, 0), [Vline(30)], 1, 0));
        // A cutter through an end point does not count.
        Assert.Null(Trim.TrimEntity(Line(0, 0, 10, 0), [Vline(10)], 5, 0));
    }

    [Fact]
    public void TrimTurnsACircleIntoAnArc()
    {
        var c = new CircleEntity { Cx = 0, Cy = 0, R = 5, Layer = "0" };
        var r = Trim.TrimEntity(c, [Vline(0)], 5, 0)!;
        var a = Assert.IsType<ArcEntity>(Assert.Single(r.Add));
        Close(a.Start, Math.PI / 2);
        Close(a.End, 3 * Math.PI / 2);
        Assert.Null(Trim.TrimEntity(c, [Hline(5)], 5, 0));
    }

    [Fact]
    public void TrimTrimsArcs()
    {
        var a = new ArcEntity { Cx = 0, Cy = 0, R = 5, Start = 0, End = Math.PI };
        var r = Trim.TrimEntity(a, [Vline(0)], 4, 3)!;
        var p = (ArcEntity)Assert.Single(r.Add);
        Close(p.Start, Math.PI / 2);
        Close(p.End, Math.PI);
    }

    [Fact]
    public void TrimTurnsXlinesIntoRaysAndRaysIntoLines()
    {
        var x = new XLineEntity { X = 0, Y = 0, Dx = 1, Dy = 0 };
        var r = Trim.TrimEntity(x, [Vline(5)], 10, 0)!;
        var ray = (RayEntity)Assert.Single(r.Add);
        Close(ray.Dx, -1);
        Close(ray.Dy, 0);
        Close(ray.X, 5);
        var r2 = Trim.TrimEntity(x, [Vline(-5), Vline(5)], 0, 0)!;
        Assert.Equal(2, r2.Add.Count);
        Assert.All(r2.Add, e => Assert.IsType<RayEntity>(e));
        var rayIn = new RayEntity { X = 0, Y = 0, Dx = 1, Dy = 0 };
        var r3 = Trim.TrimEntity(rayIn, [Vline(5)], 10, 0)!;
        var line = (LineEntity)Assert.Single(r3.Add);
        Close(line.X1, 0);
        Close(line.Y1, 0);
        Close(line.X2, 5);
    }

    [Fact]
    public void TrimSplitsAnOpenPolyline()
    {
        var p = Poly([0, 0, 0, 10, 0, 0, 10, 10, 0, 20, 10, 0], false);
        p.Width = 0.5;
        var r = Trim.TrimEntity(p, [Vline(5), Hline(5)], 10, 2)!;
        Assert.Equal(2, r.Add.Count);
        var a0 = (PolylineEntity)r.Add[0];
        Assert.Equal([0.0, 0, 0, 5, 0, 0], a0.Pts);
        var b = ((PolylineEntity)r.Add[1]).Pts;
        Close(b[0], 10);
        Close(b[1], 5);
        Assert.Equal([10.0, 10, 0, 20, 10, 0], b.Skip(3).ToArray());
        Assert.Equal(0.5, ((PolylineEntity)r.Add[1]).Width);
    }

    [Fact]
    public void TrimOpensAClosedPolyline()
    {
        var r = Trim.TrimEntity(Rect(10, 10), [Vline(5)], 10, 5)!;
        var q = (PolylineEntity)Assert.Single(r.Add);
        Assert.False(q.Closed);
        Close(Measure.LengthOf(q)!.Value, 20);
        Assert.Equal(4 * 3, q.Pts.Count);
    }

    [Fact]
    public void TrimTrimsPolylineArcSegmentsOnTheCircle()
    {
        var p = Poly([0, 0, 1, 10, 0, 0], false);
        var r = Trim.TrimEntity(p, [Vline(5)], 9, -3)!;
        var q = (PolylineEntity)Assert.Single(r.Add);
        var arc = Bulge.ArcFromBulge(q.Pts[0], q.Pts[1], q.Pts[3], q.Pts[4], q.Pts[2])!.Value;
        Close(arc.Cx, 5);
        Close(arc.Cy, 0);
        Close(arc.R, 5);
        ClosePt(q.Pts[3], q.Pts[4], 5, -5);
    }

    [Fact]
    public void TrimTrimsAFullEllipseIntoAnEllipticalArc()
    {
        var e = new EllipseEntity { Cx = 0, Cy = 0, Mx = 10, My = 0, Ratio = 0.5, Start = 0, End = Vec.TwoPi };
        var r = Trim.TrimEntity(e, [Vline(0)], 10, 0)!;
        var a = (EllipseEntity)Assert.Single(r.Add);
        Close(a.Start, Math.PI / 2);
        Close(a.End, 3 * Math.PI / 2);
    }

    [Fact]
    public void TrimTrimsSplinesAtTheExactIntersection()
    {
        List<double> fit = [0, 0, 5, 4, 10, 0, 15, 4];
        var g = Spline.FromFitPoints(fit)!;
        var s = SplineOf([], g.Ctrl, g.Knots, false);
        var r = Trim.TrimEntity(s, [Vline(7)], 2, 2)!;
        var q = Assert.IsType<SplineEntity>(Assert.Single(r.Add));
        var (u0, _) = Spline.Domain(q);
        var p = Spline.Eval(q, u0);
        Close(p.X, 7);
        Assert.True(Nearest.ClosestPoint(s, p.X, p.Y)!.D < 1e-9);
    }

    [Fact]
    public void TrimKeepsTheSamePieceOfAClosedSplineOnEitherSideOfItsSeam()
    {
        var fit = new List<double>();
        for (var i = 0; i < 8; i++)
        {
            fit.Add(10 * Math.Cos(i * Math.PI / 4));
            fit.Add(10 * Math.Sin(i * Math.PI / 4));
        }
        var g = Spline.FromFitPoints(fit, true)!;
        var s = SplineOf(fit, g.Ctrl, g.Knots, true);
        // The seam is at (10, 0): one pick is before it, the other after the last cut.
        var a = (SplineEntity)Trim.TrimEntity(s, [Vline(5)], 9.66, 2.59)!.Add[0];
        var b = (SplineEntity)Trim.TrimEntity(s, [Vline(5)], 9.66, -2.59)!.Add[0];
        Close(Measure.LengthOf(b)!.Value, Measure.LengthOf(a)!.Value, 1e-6);
        var (_, d1) = Spline.Domain(b);
        var end = Spline.Eval(b, d1);
        Close(end.X, 5);
        Assert.True(end.Y < 0);
        Close(Measure.LengthOf(a)!.Value, 20 * Math.PI * 2 / 3, 0.1);
    }

    [Fact]
    public void ExtendsTheNearerEndOfALine()
    {
        List<Prim> b = [.. Prims.ToPrims(Line(10, -5, 10, 5)), .. Prims.ToPrims(Line(-3, -5, -3, 5))];
        var e = (LineEntity)Trim.ExtendEntity(Line(0, 0, 5, 0, 3), b, 4, 0)!;
        Assert.Equal(3, e.Id);
        Close(e.X2, 10);
        Assert.Equal(0, e.X1);
        var s = (LineEntity)Trim.ExtendEntity(Line(0, 0, 5, 0), b, 1, 0)!;
        Close(s.X1, -3);
        Assert.Null(Trim.ExtendEntity(Line(0, 0, 5, 0), [.. Prims.ToPrims(Line(20, 5, 30, 5))], 4, 0));
    }

    [Fact]
    public void ExtendsArcs()
    {
        var a = new ArcEntity { Cx = 0, Cy = 0, R = 5, Start = 0, End = Math.PI / 2 };
        var r = (ArcEntity)Trim.ExtendEntity(a, [Hline(-3)], 5, 0.5)!;
        Close(r.Start, Vec.NormAngle(Math.Asin(-3.0 / 5)));
        Close(r.End, Math.PI / 2);
        var r2 = (ArcEntity)Trim.ExtendEntity(a, [Vline(-4)], 0.5, 5)!;
        Close(r2.End, Math.PI - Math.Acos(4.0 / 5));
    }

    [Fact]
    public void ExtendsRaysAndOpenPolylines()
    {
        var ray = (RayEntity)Trim.ExtendEntity(new RayEntity { X = 0, Y = 0, Dx = 1, Dy = 0 }, [Vline(-4)], 1, 0)!;
        Close(ray.X, -4);
        var p = Poly([0, 0, 0, 5, 0, 0, 5, 5, 0], false);
        var e = (PolylineEntity)Trim.ExtendEntity(p, [Hline(9)], 5, 4)!;
        Close(e.Pts[7], 9);
        // Last segment is a quarter arc (CCW) around (0, 5) from (5, 5) to (0, 10).
        var pa = Poly([5, 0, 0, 5, 5, Math.Tan(Math.PI / 8), 0, 10, 0], false);
        var ea = (PolylineEntity)Trim.ExtendEntity(pa, [Vline(-3)], 0.1, 10)!;
        ClosePt(ea.Pts[6], ea.Pts[7], -3, 9);
        var arc = Bulge.ArcFromBulge(ea.Pts[3], ea.Pts[4], ea.Pts[6], ea.Pts[7], ea.Pts[5])!.Value;
        Close(arc.Cx, 0);
        Close(arc.Cy, 5);
        Close(arc.R, 5);
    }

    [Fact]
    public void BreaksLinesAndCircles()
    {
        var r = Break.BreakEntity(Line(0, 0, 10, 0), 7, 0, 3, 0)!;
        Assert.Equal(2, r.Count);
        Close(((LineEntity)r[0]).X2, 3);
        Close(((LineEntity)r[1]).X1, 7);
        var c = Break.BreakEntity(new CircleEntity { Cx = 0, Cy = 0, R = 5 }, 5, 0, 0, 5)!;
        var arc = (ArcEntity)Assert.Single(c);
        Close(arc.Start, Math.PI / 2);
        Close(Vec.NormAngle(arc.End), 0);
    }

    [Fact]
    public void BreaksAtAPoint()
    {
        var r = Break.BreakAtPoint(Line(0, 0, 10, 0), 4, 1)!;
        Assert.Equal(2, r.Count);
        Close(((LineEntity)r[0]).X2, 4);
        Close(((LineEntity)r[1]).X1, 4);
        var p = Break.BreakAtPoint(Poly([0, 0, 0, 10, 0, 0, 10, 10, 0], false), 10, 5)!;
        Assert.Equal(2, p.Count);
        Assert.Equal([10.0, 5, 0, 10, 10, 0], ((PolylineEntity)p[1]).Pts);
        Assert.Null(Break.BreakAtPoint(new CircleEntity { Cx = 0, Cy = 0, R = 1 }, 1, 0));
        var cl = Break.BreakAtPoint(Rect(10, 10), 5, 0)!;
        Close(Measure.LengthOf(Assert.Single(cl))!.Value, 40);
    }

    private static LineEntity L1(double x1, double y1, double x2, double y2, int id = 0) => Line(x1, y1, x2, y2, id);

    [Fact]
    public void FilletsTwoLinesWithATangentArc()
    {
        var r = Fillet.Run(L1(0, 0, 10, 0, 1), new Pt(5, 0), L1(12, 2, 12, 10, 2), new Pt(12, 5), 2)!;
        var arc = (ArcEntity)r.Arc!;
        Close(arc.R, 2);
        Close(arc.Cx, 10);
        Close(arc.Cy, 2);
        Close(Vec.NormAngle(arc.End - arc.Start), Math.PI / 2);
        var ends = Snaps.Endpoints(arc);
        // Arc ends are the tangent points, which are line ends.
        ClosePt(ends[0].X, ends[0].Y, 10, 0);
        ClosePt(ends[1].X, ends[1].Y, 12, 2);
        var e1 = (LineEntity)r.E1!;
        var e2 = (LineEntity)r.E2!;
        Assert.Equal(1, e1.Id);
        Close(e1.X2, 10);
        Close(e2.Y1, 2);
    }

    [Fact]
    public void FilletsCrossingLinesKeepingThePickedQuadrant()
    {
        var r = Fillet.Run(L1(-10, 0, 10, 0), new Pt(5, 0), L1(0, -10, 0, 10), new Pt(0, 5), 1)!;
        var e1 = (LineEntity)r.E1!;
        var e2 = (LineEntity)r.E2!;
        var arc = (ArcEntity)r.Arc!;
        Close(e1.X1, 1);
        Assert.Equal(10, e1.X2);
        Close(e2.Y1, 1);
        Close(arc.Cx, 1);
        Close(arc.Cy, 1);
        // Tangency: the centre is at distance r from both lines.
        Close(Math.Abs(arc.Cy), arc.R);
        Close(Math.Abs(arc.Cx), arc.R);
        // Oblique lines: tangent points are feet of the centre.
        var o = Fillet.Run(L1(0, 0, 10, 0), new Pt(8, 0), L1(0, 0, 10, 6), new Pt(8, 4.8), 1.5)!;
        var cx = ((ArcEntity)o.Arc!).Cx;
        var cy = ((ArcEntity)o.Arc!).Cy;
        Close(Nearest.DistanceTo(L1(0, 0, 10, 6), cx, cy), 1.5);
        Close(cy, 1.5);
        foreach (var p in Snaps.Endpoints(o.Arc!))
            Assert.True(Math.Min(Nearest.DistanceTo(o.E1!, p.X, p.Y), Nearest.DistanceTo(o.E2!, p.X, p.Y)) < 1e-9);
    }

    [Fact]
    public void FilletMakesASharpCornerWithRadiusZero()
    {
        var r = Fillet.Run(L1(0, 0, 5, 0), new Pt(1, 0), L1(10, 2, 10, 8), new Pt(10, 5), 0)!;
        Assert.Null(r.Arc);
        var e1 = (LineEntity)r.E1!;
        var e2 = (LineEntity)r.E2!;
        Close(e1.X2, 10);
        Close(e2.Y1, 0);
        Assert.Equal(8, e2.Y2);
    }

    [Fact]
    public void FilletJoinsParallelLinesWithAHalfCircle()
    {
        var r = Fillet.Run(L1(0, 0, 10, 0), new Pt(9, 0), L1(0, 4, 6, 4), new Pt(3, 4), 1)!;
        var arc = (ArcEntity)r.Arc!;
        Close(arc.R, 2);
        Close(arc.Cx, 10);
        Close(arc.Cy, 2);
        Close(Vec.NormAngle(arc.End - arc.Start), Math.PI);
        Close(((LineEntity)r.E2!).X2, 10);
    }

    [Fact]
    public void FilletsALineAndAnArc()
    {
        var l = L1(-10, 0, 10, 0);
        var a = new ArcEntity { Cx = 0, Cy = 5, R = 3, Start = Math.PI, End = Math.PI / 2 };
        var r = Fillet.Run(l, new Pt(5, 0), a, new Pt(3, 5), 1.5)!;
        var arc = (ArcEntity)r.Arc!;
        Close(arc.Cy, 1.5);
        Close(Math.Sqrt(arc.Cx * arc.Cx + (arc.Cy - 5) * (arc.Cy - 5)), 4.5);
        Assert.True(arc.Cx > 0);
        Close(((LineEntity)r.E1!).X1, arc.Cx);
        Close(((ArcEntity)r.E2!).Start, Vec.NormAngle(Math.Atan2(arc.Cy - 5, arc.Cx)));
    }

    [Fact]
    public void ChamfersTwoLines()
    {
        var r = Fillet.RunChamfer(L1(0, 0, 10, 0), new Pt(5, 0), L1(0, 0, 0, 10), new Pt(0, 5), 2, 3)!;
        Close(((LineEntity)r.E1!).X1, 2);
        Close(((LineEntity)r.E2!).Y1, 3);
        var line = (LineEntity)r.Line!;
        ClosePt(line.X1, line.Y1, 2, 0);
        ClosePt(line.X2, line.Y2, 0, 3);
    }

    [Fact]
    public void FilletsAndChamfersPolylines()
    {
        var f = Fillet.RunPolyline(Rect(10, 6, 5), 1)!;
        Assert.Equal(5, f.Id);
        Assert.Equal(8 * 3, f.Pts.Count);
        Close(Measure.AreaOf(f), 60 - 4 + Math.PI);
        Close(Measure.LengthOf(f)!.Value, 32 - 8 + 2 * Math.PI);
        Assert.Null(Fillet.RunPolyline(Rect(10, 6), 4));
        var c = Fillet.RunChamferPolyline(Rect(10, 6), 1)!;
        Close(Measure.AreaOf(c), 58);
    }

    [Fact]
    public void JoinsMergesCollinearOverlappingLines()
    {
        var r = Join.JoinEntities(
            [Line(0, 0, 5, 0, 1), Line(10, 0, 5, 0, 2), Line(3, 0, 7, 0, 3), Line(0, 1, 5, 1, 4)], 0);
        var line = Assert.IsType<LineEntity>(Assert.Single(r.Result));
        Close(line.X1, 0);
        Close(line.Y1, 0);
        Close(line.X2, 10);
        Close(line.Y2, 0);
        Assert.Equal("L1", line.Layer);
        Assert.Equal([1, 2, 3], r.ConsumedIds.OrderBy(v => v).ToArray());
    }

    [Fact]
    public void JoinsMergesArcsIntoArcsAndFullCircles()
    {
        static ArcEntity A(int id, double s, double e) => new() { Id = id, Cx = 1, Cy = 1, R = 2, Start = s, End = e };
        var r = Join.JoinEntities([A(1, 0, 1), A(2, 1, 2)], 0);
        var arc = (ArcEntity)Assert.Single(r.Result);
        Close(arc.Start, 0);
        Close(arc.End, 2);
        var c = Join.JoinEntities([A(1, 0, Math.PI), A(2, Math.PI, Vec.TwoPi)], 0);
        Assert.IsType<CircleEntity>(Assert.Single(c.Result));
        var w = Join.JoinEntities([A(1, 5, 1), A(2, 1, 2)], 0);
        var wa = (ArcEntity)Assert.Single(w.Result);
        Close(wa.Start, 5);
        Close(wa.End, 2);
    }

    [Fact]
    public void JoinsChainsLinesArcsAndPolylinesIntoAPolyline()
    {
        List<Entity> ents =
        [
            Line(0, 0, 10, 0, 1),
            Line(10, 10, 10, 0, 2),
            new ArcEntity { Id = 3, Cx = 5, Cy = 10, R = 5, Start = 0, End = Math.PI },
            Line(0, 10, 0, 0, 4),
        ];
        var r = Join.JoinEntities(ents, 0);
        var p = Assert.IsType<PolylineEntity>(Assert.Single(r.Result));
        Assert.True(p.Closed);
        Assert.Equal("L1", p.Layer);
        Close(Measure.AreaOf(p), 100 + Math.PI * 25 / 2);
        Assert.Equal([1, 2, 3, 4], r.ConsumedIds.OrderBy(v => v).ToArray());
        var open = Join.JoinEntities(
            [Poly([0, 0, 0, 5, 0, 0], false), Line(5, 0, 5, 5, 9)], 0);
        var op = (PolylineEntity)Assert.Single(open.Result);
        Assert.Equal([0.0, 0, 0, 5, 0, 0, 5, 5, 0], op.Pts);
        Assert.False(op.Closed);
    }

    [Fact]
    public void JoinsLeavesUnconnectedEntitiesAlone()
    {
        var r = Join.JoinEntities([Line(0, 0, 1, 0, 1), Line(5, 5, 6, 6, 2)], 0);
        Assert.Empty(r.Result);
        Assert.Empty(r.ConsumedIds);
    }

    [Fact]
    public void JoinsDefaultsToAToleranceRelativeToTheSelectionSize()
    {
        const double o = 2e6;
        var a = Line(o, o, o + 10, o, 1);
        var far = Join.JoinEntities([a, Line(o + 10.5, o, o + 10.5, o + 10, 2)], 0);
        Assert.Empty(far.Result);
        var near = Join.JoinEntities([a, Line(o + 10, o, o + 10, o + 10, 2)], 0);
        Assert.IsType<PolylineEntity>(Assert.Single(near.Result));
        var b = Line(0, 0, 1e-4, 0, 1);
        var tiny = Join.JoinEntities([b, Line(1.001e-4, 0, 1e-4, 1e-4, 2)], 0);
        Assert.Empty(tiny.Result);
    }

    [Fact]
    public void ExplodesPolylinesIntoLinesAndArcs()
    {
        var p = new PolylineEntity { Pts = [0, 0, 0, 10, 0, -1, 10, 10, 0], Closed = true, Width = 1, Layer = "X" };
        var parts = Explode.ExplodePolyline(p);
        Assert.Equal(3, parts.Count);
        Assert.IsType<LineEntity>(parts[0]);
        var a = Assert.IsType<ArcEntity>(parts[1]);
        Assert.IsType<LineEntity>(parts[2]);
        Assert.Equal("X", parts[0].Layer);
        Close(a.Cx, 10);
        Close(a.Cy, 5);
        // Clockwise bulge: the CCW arc runs from the end vertex to the start vertex.
        ClosePt(a.Cx + a.R * Math.Cos(a.Start), a.Cy + a.R * Math.Sin(a.Start), 10, 10);
        Close(Vec.NormAngle(a.End - a.Start), Math.PI);
        Assert.Null(Explode.ExplodeEntity(Line(0, 0, 1, 1)));
        Assert.Equal(3, Explode.ExplodeEntity(p)!.Count);
    }

    [Fact]
    public void EllipseArcTrimsKeepExactEndpoints()
    {
        var e = new EllipseEntity { Cx = 0, Cy = 0, Mx = 6, My = 6, Ratio = 0.3, Start = 0, End = Vec.TwoPi };
        // Pick on the upper-left flank, between the two cutters.
        var pick = Ellipse.Point(e, 1.28);
        var r = Trim.TrimEntity(e, [Vline(1), Vline(-1)], pick.X, pick.Y)!;
        var a = Assert.IsType<EllipseEntity>(Assert.Single(r.Add));
        Close(Ellipse.Point(a, a.Start).X, -1);
        Close(Ellipse.Point(a, a.End).X, 1);
    }
}
