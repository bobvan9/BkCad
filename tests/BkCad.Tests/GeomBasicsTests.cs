// Ported from reference/everything/src/cad/tests/geom-basics.test.js.
// Angles, bulges, tessellation, bounds, ellipses, splines, measurement and
// primitive decomposition (core/geom/*).

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Tests;

public class GeomBasicsTests
{
    private const double TwoPi = Math.PI * 2;

    private static void Close(double a, double b, double eps = 1e-9) =>
        Assert.True(Math.Abs(a - b) <= eps, $"{a} should be {b} (eps {eps})");

    private static SplineEntity SE(SplineEntity s) => s;

    private static SplineEntity SE(SplineGeom g) => new() { Degree = g.Degree, Ctrl = g.Ctrl, Knots = g.Knots };

    [Fact]
    public void NormalizesAnglesTo0To2Pi()
    {
        Close(Vec.NormAngle(-Math.PI / 2), 1.5 * Math.PI);
        Close(Vec.NormAngle(5 * Math.PI), Math.PI);
        Assert.Equal(0, Vec.NormAngle(TwoPi));
        Assert.True(Vec.NormAngle(-1e-18) < TwoPi);
    }

    [Fact]
    public void ComputesCcwSweepsAndSweepMembership()
    {
        Close(Vec.CcwSweep(0, Math.PI / 2), Math.PI / 2);
        Close(Vec.CcwSweep(Math.PI * 1.5, Math.PI / 2), Math.PI);
        Close(Vec.CcwSweep(1, 1), TwoPi);
        Assert.True(Vec.AngleInSweep(0.1, 6, 1));
        Assert.False(Vec.AngleInSweep(3, 6, 1));
    }

    [Fact]
    public void ConvertsHalfCircleBulgeToArc()
    {
        var a = Bulge.ArcFromBulge(1, 0, -1, 0, 1)!.Value;
        Close(a.Cx, 0);
        Close(a.Cy, 0);
        Close(a.R, 1);
        Assert.True(a.Ccw);
        Close(a.Sweep, Math.PI);
        var m = Bulge.BulgeMidpoint(1, 0, -1, 0, 1);
        Close(m.X, 0);
        Close(m.Y, 1);
    }

    [Fact]
    public void RoundTripsArcAndBulge()
    {
        var b = Bulge.BulgeFromArc(0, Math.PI / 2, true);
        Close(b, Math.Tan(Math.PI / 8));
        var a = Bulge.ArcFromBulge(5, 0, 0, 5, b)!.Value;
        Close(a.Cx, 0);
        Close(a.Cy, 0);
        Close(a.R, 5);
        var bcw = Bulge.BulgeFromArc(Math.PI / 2, 0, false);
        Close(bcw, -Math.Tan(Math.PI / 8));
        var acw = Bulge.ArcFromBulge(0, 5, 5, 0, bcw)!.Value;
        Close(acw.Cx, 0);
        Close(acw.Cy, 0);
        Assert.False(acw.Ccw);
    }

    [Fact]
    public void MeasuresBulgedSegmentLength()
    {
        Close(Bulge.BulgeLength(1, 0, -1, 0, 1), Math.PI);
        Close(Bulge.BulgeLength(0, 0, 3, 4, 0), 5);
        Assert.Null(Bulge.ArcFromBulge(0, 0, 1, 0, 0));
    }

    [Fact]
    public void KeepsChordDeviationWithinTolerance()
    {
        double r = 100, tol = 0.01;
        var piece = Assert.Single(Tessellate.TessellateEntity(new CircleEntity { Cx = 0, Cy = 0, R = r }, tol));
        Assert.True(piece.Closed);
        var n = piece.Pts.Count / 2;
        var step = TwoPi / n;
        Assert.True(r * (1 - Math.Cos(step / 2)) <= tol + 1e-12);
        Assert.True(r * (1 - Math.Cos(TwoPi / (n - 2) / 2)) > tol * 0.5);
    }

    [Fact]
    public void ClampsSegmentCounts()
    {
        Assert.Equal(8, Tessellate.ArcSegments(1, TwoPi, 1000));
        Assert.Equal(4096, Tessellate.ArcSegments(1e9, TwoPi, 1e-9));
        Assert.Equal(1, Tessellate.ArcSegments(0, 1, 1));
    }

    [Fact]
    public void TessellatesArcsEllipsesAndBulgedPolylines()
    {
        var arc = Tessellate.TessellateEntity(new ArcEntity { Cx = 0, Cy = 0, R = 10, Start = 0, End = Math.PI / 2 }, 0.001)[0];
        Close(arc.Pts[0], 10);
        Close(arc.Pts[^1], 10);
        var el = Tessellate.TessellateEntity(new EllipseEntity
        {
            Cx = 0, Cy = 0, Mx = 10, My = 0, Ratio = 0.5, Start = 0, End = TwoPi,
        }, 0.01)[0];
        Assert.True(el.Closed);
        for (var i = 0; i < el.Pts.Count; i += 2)
            Close(Math.Pow(el.Pts[i] / 10, 2) + Math.Pow(el.Pts[i + 1] / 5, 2), 1, 1e-9);
        var pl = Tessellate.TessellateEntity(new PolylineEntity { Pts = [0, 0, 1, 10, 0, 0], Closed = false }, 0.01)[0];
        Assert.True(pl.Pts.Count > 8);
        Close(pl.Pts[^2], 10);
        for (var i = 0; i < pl.Pts.Count; i += 2)
            Close(Math.Sqrt(Math.Pow(pl.Pts[i] - 5, 2) + Math.Pow(pl.Pts[i + 1], 2)), 5, 1e-9);
        Assert.Empty(Tessellate.TessellateEntity(new TextEntity { X = 0, Y = 0 }, 1));
    }

    [Fact]
    public void BoundsIncludeQuadrantCrossingsOfArcs()
    {
        var b = Bounds.EntityBounds(new ArcEntity { Cx = 0, Cy = 0, R = 2, Start = Math.PI / 4, End = 3 * Math.PI / 4 })!.Value;
        Close(b.MinX, -Math.Sqrt(2));
        Close(b.MaxX, Math.Sqrt(2));
        Close(b.MinY, Math.Sqrt(2));
        Close(b.MaxY, 2);
        var w = Bounds.EntityBounds(new ArcEntity { Cx = 0, Cy = 0, R = 1, Start = 7 * Math.PI / 4, End = Math.PI / 4 })!.Value;
        Close(w.MaxX, 1);
        Close(w.MinX, Math.Sqrt(0.5));
    }

    [Fact]
    public void BoundsRotatedEllipsesExactly()
    {
        double a = 10, bb = 5, th = Math.PI / 6;
        var e = new EllipseEntity
        {
            Cx = 1, Cy = 2, Mx = a * Math.Cos(th), My = a * Math.Sin(th),
            Ratio = bb / a, Start = 0, End = TwoPi,
        };
        var box = Bounds.EntityBounds(e)!.Value;
        var hx = Math.Sqrt(Math.Pow(a * Math.Cos(th), 2) + Math.Pow(bb * Math.Sin(th), 2));
        var hy = Math.Sqrt(Math.Pow(a * Math.Sin(th), 2) + Math.Pow(bb * Math.Cos(th), 2));
        Close(box.MinX, 1 - hx);
        Close(box.MaxX, 1 + hx);
        Close(box.MinY, 2 - hy);
        Close(box.MaxY, 2 + hy);
    }

    [Fact]
    public void BoundsPolylinesWithBulgesSplinesAndNulls()
    {
        var b = Bounds.EntityBounds(new PolylineEntity { Pts = [0, 0, 1, 10, 0, 0], Closed = false })!.Value;
        Close(b.MinY, -5);
        Close(b.MaxY, 0);
        var s = Spline.FromControlPoints([0, 0, 5, 10, 10, 0], 2)!;
        var sb = Bounds.EntityBounds(new SplineEntity
        {
            Degree = s.Degree, Ctrl = s.Ctrl, Knots = s.Knots, Fit = [], Closed = false,
        })!.Value;
        Close(sb.MaxY, 5, 1e-9);
        Assert.Null(Bounds.EntityBounds(new XLineEntity { X = 0, Y = 0, Dx = 1, Dy = 0 }));
        Assert.Null(Bounds.EntityBounds(new TextEntity { X = 0, Y = 0 }));
    }

    [Fact]
    public void MapsEllipsePointsAndParameters()
    {
        var e = new EllipseEntity { Cx = 0, Cy = 0, Mx = 0, My = 4, Ratio = 0.5, Start = 0, End = TwoPi };
        var p = Ellipse.Point(e, Math.PI / 2);
        Close(p.X, -2);
        Close(p.Y, 0);
        Close(Ellipse.ParamOf(e, p.X, p.Y), Math.PI / 2);
    }

    [Fact]
    public void FindsClosestEllipseParameter()
    {
        var e = new EllipseEntity { Cx = 0, Cy = 0, Mx = 10, My = 0, Ratio = 0.5, Start = 0, End = TwoPi };
        var t = Ellipse.ClosestParam(e, 20, 0);
        Close(Vec.NormAngle(t), 0);
        var t2 = Ellipse.ClosestParam(e, 3, 20);
        var p = Ellipse.Point(e, t2);
        // The connecting vector is normal to the ellipse.
        var dx = -10 * Math.Sin(t2);
        var dy = 5 * Math.Cos(t2);
        Close((p.X - 3) * dx + (p.Y - 20) * dy, 0, 1e-8);
    }

    [Fact]
    public void InterpolatesFitPoints()
    {
        var fit = new List<double> { 0, 0, 3, 4, 7, 2, 10, 8, 14, 3 };
        var s = SE(Spline.FromFitPoints(fit)!);
        Assert.Equal(3, s.Degree);
        Assert.Equal(s.Ctrl.Count / 2 + 4, s.Knots.Count);
        // Fit point k is reached at its chord-length parameter.
        double total = 0;
        var d = new List<double> { 0 };
        for (var i = 2; i < fit.Count; i += 2)
        {
            total += Math.Sqrt(Math.Pow(fit[i] - fit[i - 2], 2) + Math.Pow(fit[i + 1] - fit[i - 1], 2));
            d.Add(total);
        }
        for (var k = 0; k < fit.Count / 2; k++)
        {
            var p = Spline.Eval(s, d[k] / total);
            Close(p.X, fit[2 * k], 1e-9);
            Close(p.Y, fit[2 * k + 1], 1e-9);
        }
    }

    [Fact]
    public void HandlesTwoAndThreeFitPoints()
    {
        var s2 = SE(Spline.FromFitPoints([0, 0, 10, 0])!);
        Assert.Equal(8, s2.Ctrl.Count);
        Close(Spline.Eval(s2, 0.5).X, 5);
        Close(Spline.Eval(s2, 0.5).Y, 0);
        var s3 = SE(Spline.FromFitPoints([0, 0, 5, 5, 10, 0])!);
        var m = Spline.Eval(s3, 0.5);
        Close(m.X, 5, 1e-9);
        Close(m.Y, 5, 1e-9);
        Assert.Null(Spline.FromFitPoints([1, 1, 1, 1]));
    }

    [Fact]
    public void BuildsFitPointSplinesWithZeroEndCurvature()
    {
        var s = SE(Spline.FromFitPoints([0, 0, 5, 3, 10, 0, 12, 6])!);
        var x0 = s.Ctrl[0]; var y0 = s.Ctrl[1];
        var x1 = s.Ctrl[2]; var y1 = s.Ctrl[3];
        var x2 = s.Ctrl[4]; var y2 = s.Ctrl[5];
        Close((x1 - x0) * (y2 - y1) - (y1 - y0) * (x2 - x1), 0, 1e-9);
    }

    [Fact]
    public void BuildsClosedInterpolatingSplines()
    {
        var s = SE(Spline.FromFitPoints([0, 0, 10, 0, 10, 10, 0, 10], true)!);
        var a = Spline.Eval(s, 0);
        var b = Spline.Eval(s, 1);
        Close(a.X, b.X);
        Close(a.Y, b.Y);
    }

    [Fact]
    public void TessellatesAndSplitsSplines()
    {
        var s = SE(Spline.FromControlPoints([0, 0, 0, 10, 10, 10, 10, 0], 3)!);
        var pts = Spline.Tessellate(s, 0.001);
        Close(pts[0], 0);
        Close(pts[^2], 10);
        var (l, r) = Spline.Split(s, 0.3);
        var p = Spline.Eval(s, 0.3);
        var le = Spline.Eval(SE(l!), 0.3);
        var rs = Spline.Eval(SE(r!), 0.3);
        Close(le.X, p.X);
        Close(rs.Y, p.Y);
        var q = Spline.Eval(s, 0.6);
        var q2 = Spline.Eval(SE(r!), 0.6);
        Close(q.X, q2.X);
        Close(q.Y, q2.Y);
        var mid = Spline.Sub(s, 0.2, 0.8)!;
        Close(Spline.Eval(SE(mid), 0.5).X, Spline.Eval(s, 0.5).X);
    }

    [Fact]
    public void ComputesAreaOfRectangleWithHalfCircleBulge()
    {
        var pts = new List<double> { 0, 0, 0, 10, 0, 0, 10, 5, 1, 0, 5, 0 };
        var poly = new PolylineEntity { Pts = pts, Closed = true };
        Close(Measure.AreaOf(poly), 50 + Math.PI * 25 / 2, 1e-9);
        Close(Measure.SignedAreaPolyline(pts, true), 50 + Math.PI * 25 / 2, 1e-9);
        Close(Measure.LengthOf(poly)!.Value, 10 + 5 + 5 + Math.PI * 5, 1e-9);
        // Clockwise order gives a negative signed area.
        Close(Measure.SignedAreaPolyline(Poly.Reverse(pts, true), true), -(50 + Math.PI * 25 / 2), 1e-9);
    }

    [Fact]
    public void FindsCentroidOfClosedPolylineWithBulge()
    {
        // Full circle as two half-circle bulges.
        var c = Measure.CentroidPolyline([1, 2, 1, -1, 2, 1])!.Value;
        Close(c.X, 0, 1e-12);
        Close(c.Y, 2, 1e-12);
        Close(c.Area, Math.PI, 1e-12);
        var sq = Measure.CentroidPolyline([0, 0, 0, 4, 0, 0, 4, 2, 0, 0, 2, 0])!.Value;
        Close(sq.X, 2);
        Close(sq.Y, 1);
    }

    [Fact]
    public void MeasuresLengthsAndAreasOfCurves()
    {
        Close(Measure.LengthOf(new CircleEntity { Cx = 0, Cy = 0, R = 2 })!.Value, 4 * Math.PI);
        Close(Measure.LengthOf(new ArcEntity { Cx = 0, Cy = 0, R = 2, Start = 0, End = Math.PI })!.Value, 2 * Math.PI);
        Close(Measure.LengthOf(new EllipseEntity { Cx = 0, Cy = 0, Mx = 3, My = 0, Ratio = 1, Start = 0, End = TwoPi })!.Value,
            6 * Math.PI, 1e-9);
        // Known value for a = 2, b = 1 (perimeter 9.688448220547676).
        Close(Measure.LengthOf(new EllipseEntity { Cx = 0, Cy = 0, Mx = 2, My = 0, Ratio = 0.5, Start = 0, End = TwoPi })!.Value,
            9.688448220547676, 1e-9);
        Close(Measure.AreaOf(new EllipseEntity { Cx = 0, Cy = 0, Mx = 2, My = 0, Ratio = 0.5, Start = 0, End = TwoPi }),
            2 * Math.PI);
        var g = Spline.FromControlPoints([0, 0, 10, 0], 1)!;
        Close(Measure.LengthOf(new SplineEntity { Degree = g.Degree, Ctrl = g.Ctrl, Knots = g.Knots, Fit = [], Closed = false })!.Value, 10);
        var hatch = new HatchEntity
        {
            Loops =
            [
                [0, 0, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0],
                [2, 2, 0, 4, 2, 0, 4, 4, 0, 2, 4, 0],
            ],
        };
        Close(Measure.AreaOf(hatch), 96);
        // Circles and donuts become two-vertex loops of half-circle bulges.
        Close(Measure.AreaOf(new HatchEntity { Loops = [[10, 0, 1, -10, 0, 1]] }), 100 * Math.PI, 1e-9);
        var holed = new HatchEntity
        {
            Loops =
            [
                [-20, -20, 0, 20, -20, 0, 20, 20, 0, -20, 20, 0],
                [10, 0, 1, -10, 0, 1],
            ],
        };
        Close(Measure.AreaOf(holed), 1600 - 100 * Math.PI, 1e-9);
    }

    [Fact]
    public void TestsPointsInPolygons()
    {
        var sq = new List<double> { 0, 0, 4, 0, 4, 4, 0, 4 };
        Assert.True(Measure.PointInPolygon(2, 2, sq));
        Assert.False(Measure.PointInPolygon(5, 2, sq));
    }

    [Fact]
    public void DecomposesPolylinesWithSegmentIndices()
    {
        var prims = Prims.ToPrims(new PolylineEntity { Pts = [0, 0, 0, 10, 0, -1, 10, 10, 0], Closed = true });
        Assert.IsType<SegPrim>(prims[0]);
        Assert.IsType<ArcPrim>(prims[1]);
        Assert.IsType<SegPrim>(prims[2]);
        Assert.Equal([0, 1, 2], prims.Select(p => p.Seg!.Value));
        Assert.True(prims[1].Rev);
        var arc = Assert.IsType<ArcPrim>(prims[1]);
        Assert.True(arc.A1 > arc.A0);
        Assert.Empty(Prims.ToPrims(new TextEntity()));
        var circle = Assert.IsType<ArcPrim>(Prims.ToPrims(new CircleEntity { Cx = 0, Cy = 0, R = 1 })[0]);
        Assert.Equal(0, circle.A0);
        Close(circle.A1, TwoPi);
        Assert.True(circle.Full);
    }

    [Fact]
    public void ExtractsSubPolylinesWithPartialBulges()
    {
        var pts = new List<double> { 0, 0, 1, 10, 0, 0, 10, 10, 0 };
        var sub = Poly.SubPolyline(pts, false, 0.5, 1.5);
        Assert.Equal(9, sub.Count);
        Close(sub[0], 5);
        Close(sub[1], -5);
        Close(sub[2], Math.Tan(Math.PI / 8));
        Close(sub[6], 10);
        Close(sub[7], 5);
    }
}
