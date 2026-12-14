// Ported from reference/everything/src/cad/tests/geom-review3.test.js.
// Second geometry review round: numerical robustness far from the origin
// (length, closest points, offsets, trim/extend/break, fillets, near-tangent
// intersections), exact endpoint behaviour on curves, mirrored text metrics,
// dedupe ordering and open-polyline offset feature absorption.

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Tests;

public class GeomReview3Tests
{
    private const double TwoPi = Vec.TwoPi;

    private static void Close(double a, double b, double eps) =>
        Assert.True(Math.Abs(a - b) <= eps, $"{a} should be {b} (eps {eps})");

    private static double Len(Entity e) => Measure.LengthOf(e) ?? double.NaN;

    private static double Hyp(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);

    private static Pt MakeSplinePt(Entity e, double f)
    {
        var pr = (PlPrim)Prims.ToPrims(e)[0];
        return Intersect.CurveAt(e, pr.Us[0] + (pr.Us[^1] - pr.Us[0]) * f).P;
    }

    private static bool Touches(List<Pt> hits, Pt p) =>
        hits.Any(h => Hyp(h.X - p.X, h.Y - p.Y) < 1e-9);

    private static double Joins(Entity arc, Entity e)
    {
        var best = double.PositiveInfinity;
        foreach (var p in Snaps.Endpoints(arc))
            foreach (var q in Snaps.Endpoints(e))
                best = Math.Min(best, Hyp(p.X - q.X, p.Y - q.Y));
        return best;
    }

    private static double[] InkBox(TextEntity t, Matrix2D? m = null)
    {
        var b = new[] { double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity };
        foreach (var s in TextLayout.LayoutText(t, null).Strokes)
        {
            for (var i = 0; i < s.Length; i += 2)
            {
                double x = s[i], y = s[i + 1];
                if (m != null)
                {
                    var q = m.Value.Apply(x, y);
                    x = q.X;
                    y = q.Y;
                }
                b[0] = Math.Min(b[0], x);
                b[1] = Math.Min(b[1], y);
                b[2] = Math.Max(b[2], x);
                b[3] = Math.Max(b[3], y);
            }
        }
        return b;
    }

    private static PolylineEntity MakePoly(params double[] pts) => new() { Pts = [.. pts], Closed = false, Width = 0 };

    private static double[] Flat(IReadOnlyList<double> pts) =>
        pts.Select(v => Math.Round(v * 1e9) / 1e9 + 0.0).ToArray();

    [Fact]
    public void SplineLengthFarFromTheOriginConvergesAtOnce()
    {
        double[] fit = [-8.5, 9, -1.8, 10.3, -5.2, 1.2, -4.1, 10.6, -8.5, 9];
        var g = Spline.FromFitPoints(fit)!;
        var near = new SplineEntity { Degree = g.Degree, Ctrl = [.. g.Ctrl], Knots = [.. g.Knots], Closed = false };
        var far = new SplineEntity
        {
            Degree = g.Degree, Ctrl = g.Ctrl.Select(v => v + 1e7).ToList(), Knots = [.. g.Knots], Closed = false,
        };
        Close(Len(far), Len(near), 5e-7);
    }

    private static double BruteClosest(EllipseEntity e, double x, double y)
    {
        var best = double.PositiveInfinity;
        for (var k = 0; k < 20000; k++)
        {
            var p = Ellipse.Point(e, k / 20000.0 * TwoPi);
            best = Math.Min(best, Hyp(p.X - x, p.Y - y));
        }
        return best;
    }

    [Fact]
    public void ClosestPointIsRightForAPointARoundingErrorOffTheAxisOfARotatedEllipse()
    {
        var e = new EllipseEntity
        {
            Cx = -1.8050881731323898, Cy = -2.0307034626603127, Mx = -7.096561359405618, My = 0.7733397822080502,
            Ratio = 0.25435960572212934, Start = 0, End = TwoPi,
        };
        const double x = -7.533585683359837;
        const double y = -1.4064468977442446;
        Close(Nearest.ClosestPoint(e, x, y)!.D, BruteClosest(e, x, y), 5e-7);
    }

    [Fact]
    public void ClosestPointIsRightForTinyOffsetsFromTheAxisAndFromTheCentre()
    {
        var e = new EllipseEntity { Cx = 3, Cy = -2, Mx = 4, My = 3, Ratio = 0.4, Start = 0, End = TwoPi };
        var axes = Ellipse.Axes(e);
        foreach (var u in new[] { 0.0, 1e-16, 0.2 * axes.A, -0.5 * axes.A, 0.83 * axes.A, 0.9 * axes.A })
        {
            foreach (var v in new[] { 1e-17, -1e-16, 1e-14, -1e-12, 1e-9, 1e-6 })
            {
                var x = e.Cx + u * axes.Ux - v * axes.Uy;
                var y = e.Cy + u * axes.Uy + v * axes.Ux;
                var c = Nearest.ClosestPoint(e, x, y)!;
                Assert.True(double.IsFinite(c.D));
                Close(c.D, BruteClosest(e, x, y), 5e-7);
            }
        }
    }

    [Fact]
    public void OffsetsAClosedPolylineAt1e6By001OnEitherSide()
    {
        const double O = 1e6;
        double[] pts = [5.36, -1.4, 0, 2.84, -2.97, 0, -3.92, -8.91, 0, -4.55, -8.75, -0.16, -7.37, 2.05, 0, 5.13, 2.19, 0];
        var far = new PolylineEntity
        {
            Pts = pts.Select((v, i) => i % 3 == 2 ? v : v + O).ToList(), Closed = true, Width = 0,
        };
        foreach (var (sx, sy, sign) in new[] { (O - 8.2, O + 3.8, 1), (O, O, -1) })
        {
            var r = Offset.OffsetEntity(far, 0.01, sx, sy)!;
            var pl = Assert.IsType<PolylineEntity>(Assert.Single(r));
            Assert.True(pl.Closed);
            var grown = Measure.AreaOf(pl) - Measure.AreaOf(far);
            Assert.True(grown * sign > 0);
            Close(Math.Abs(grown), 0.01 * Len(far), 0.005);
            for (var i = 0; i < pl.Pts.Count; i += 3)
                Assert.True(Nearest.ClosestPoint(far, pl.Pts[i], pl.Pts[i + 1])!.D > 0.0099);
        }
    }

    [Fact]
    public void OffsetsAFullEllipseAndAClosedSplineAt1e7By0001()
    {
        const double O = 1e7;
        var ell = new EllipseEntity { Cx = O + 2, Cy = O - 3, Mx = 6, My = 2, Ratio = 0.5, Start = 0, End = TwoPi };
        var fit = new double[] { 6, 0, 0, 5, -7, 1, -4, -6, 3, -5 }.Select(v => v + O).ToList();
        var g = Spline.FromFitPoints(fit, true)!;
        var spl = new SplineEntity { Degree = g.Degree, Ctrl = g.Ctrl, Knots = g.Knots, Fit = fit, Closed = true };
        foreach (var e in new Entity[] { ell, spl })
        {
            foreach (var (sx, sy) in new[] { (O, O), (O + 40, O + 40) })
            {
                var r = Offset.OffsetEntity(e, 0.001, sx, sy)!;
                var pl = Assert.IsType<PolylineEntity>(Assert.Single(r));
                Assert.True(pl.Closed);
                Close(Len(pl), Len(e), 0.05);
            }
        }
    }

    [Theory]
    [InlineData("baseline")]
    [InlineData("bottom")]
    [InlineData("middle")]
    [InlineData("top")]
    public void PutsValignTextWhereItsMirrorImageIsAndBackAgain(string valign)
    {
        var m = Matrix2D.Mirror(0, 5, 1, 5.3);
        var t = new TextEntity
        {
            X = 3, Y = 2, H = 2, Rot = 0.7, Value = "H", Halign = "left", Valign = valign, WidthFactor = 1, Oblique = 0,
        };
        var once = Assert.IsType<TextEntity>(Transform.TransformEntity(t, m));
        var want = InkBox(t, m);
        var got = InkBox(once);
        for (var i = 0; i < 4; i++) Close(got[i], want[i], 5e-10);
        var twice = Assert.IsType<TextEntity>(Transform.TransformEntity(once, m));
        var orig = InkBox(t);
        var back = InkBox(twice);
        for (var i = 0; i < 4; i++) Close(back[i], orig[i], 5e-10);
    }

    [Fact]
    public void TrimmingALongPolylineCutsAtTheTwoCrossingsNextToThePickAndNowhereElse()
    {
        var pts = new List<double>();
        for (var i = 0; i <= 2000; i++)
        {
            pts.Add(i);
            pts.Add(i % 2);
            pts.Add(i % 5 == 0 ? 0.3 : 0);
        }
        var poly = new PolylineEntity { Pts = pts, Closed = false, Width = 0 };
        var cutters = new List<Prim>();
        // Crossing cutters every 100 units, and many more that only come close.
        for (var x = 50.5; x < 2000; x += 100)
            cutters.Add(new SegPrim { X1 = x, Y1 = -3, X2 = x, Y2 = 3 });
        for (var x = 0.5; x < 2000; x += 1)
            cutters.Add(new SegPrim { X1 = x, Y1 = 2.5, X2 = x + 0.4, Y2 = 9 });
        cutters.Add(new ArcPrim { Cx = 1000, Cy = 500, R = 100, A0 = 0, A1 = TwoPi, Full = true });
        var r = Trim.TrimEntity(poly, cutters, 1000.2, 0.5)!;
        Assert.Equal(2, r.Add.Count);
        var a = Assert.IsType<PolylineEntity>(r.Add[0]);
        var b = Assert.IsType<PolylineEntity>(r.Add[1]);
        Assert.Equal(0, a.Pts[0]);
        Close(a.Pts[^3], 950.5, 5e-10);
        Close(b.Pts[0], 1050.5, 5e-10);
        Assert.Equal(2000, b.Pts[^3]);
        Assert.True(Len(a) + Len(b) < Len(poly));
    }

    [Fact]
    public void TrimmingStillFindsCuttersThatOnlyTouchTheObjectWithAnEnd()
    {
        var line = new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 };
        var touch = new List<Prim>
        {
            new SegPrim { X1 = 4, Y1 = 0, X2 = 4, Y2 = 5 },
            new SegPrim { X1 = 7, Y1 = -5, X2 = 7, Y2 = 0 },
        };
        var r = Trim.TrimEntity(line, touch, 5, 0)!;
        Assert.Equal(2, r.Add.Count);
        var a = Assert.IsType<LineEntity>(r.Add[0]);
        var b = Assert.IsType<LineEntity>(r.Add[1]);
        Assert.Equal(0, a.X1);
        Assert.Equal(4, a.X2);
        Assert.Equal(7, b.X1);
        Assert.Equal(10, b.X2);
    }

    private static EllipseEntity EndEllipse() =>
        new() { Cx = 2, Cy = 1, Mx = 5, My = 2, Ratio = 0.5, Start = 0, End = TwoPi };

    private static SplineEntity EndSpline()
    {
        double[] fit = [6, 0, 0, 5, -7, 1, -4, -6, 3, -5];
        var g = Spline.FromFitPoints(fit)!;
        return new SplineEntity { Degree = g.Degree, Ctrl = g.Ctrl, Knots = g.Knots, Fit = [.. fit], Closed = false };
    }

    [Fact]
    public void IntersectsALineThatReachesTheCurveFromEitherSideAtAnyAngle()
    {
        foreach (var e in new Entity[] { EndEllipse(), EndSpline() })
        {
            for (var k = 1; k < 40; k++)
            {
                var p = MakeSplinePt(e, k / 40.0);
                for (var a = 0; a < 12; a++)
                {
                    var ang = 0.26 + a * Math.PI / 6;
                    var line = new LineEntity
                    {
                        X1 = p.X + 3 * Math.Cos(ang), Y1 = p.Y + 3 * Math.Sin(ang), X2 = p.X, Y2 = p.Y,
                    };
                    Assert.True(Touches(Intersect.IntersectEntities(e, line), p));
                    Assert.True(Touches(Intersect.IntersectEntities(line, e), p));
                }
            }
        }
    }

    [Fact]
    public void IntersectsARayAnArcAndASplineThatStartOnTheCurve()
    {
        foreach (var e in new Entity[] { EndEllipse(), EndSpline() })
        {
            for (var k = 1; k < 20; k++)
            {
                var p = MakeSplinePt(e, k / 20.0);
                var ang = k * 0.7;
                var ray = new RayEntity { X = p.X, Y = p.Y, Dx = Math.Cos(ang), Dy = Math.Sin(ang) };
                Assert.True(Touches(Intersect.IntersectEntities(e, ray), p));
                var arc = new ArcEntity
                {
                    Cx = p.X - 2 * Math.Cos(ang), Cy = p.Y - 2 * Math.Sin(ang), R = 2, Start = ang, End = ang + 1,
                };
                Assert.True(Touches(Intersect.IntersectEntities(e, arc), p));
                var other = Spline.FromFitPoints(
                [
                    p.X, p.Y, p.X + 3 * Math.Cos(ang), p.Y + 3 * Math.Sin(ang), p.X + 5, p.Y + 4,
                ])!;
                var spline = new SplineEntity { Degree = other.Degree, Ctrl = other.Ctrl, Knots = other.Knots, Closed = false };
                Assert.True(Touches(Intersect.IntersectEntities(e, spline), p));
            }
        }
    }

    [Fact]
    public void DoesNotReportAnEndThatStopsShortOfTheCurve()
    {
        var ell = EndEllipse();
        for (var k = 1; k < 20; k++)
        {
            var p = MakeSplinePt(ell, k / 20.0);
            var d = Ellipse.Deriv(ell, k / 20.0 * TwoPi);
            var l = Hyp(d.X, d.Y);
            // outward normal of a counter-clockwise ellipse
            var nx = d.Y / l;
            var ny = -d.X / l;
            var line = new LineEntity
            {
                X1 = p.X + 3 * nx, Y1 = p.Y + 3 * ny, X2 = p.X + 1e-6 * nx, Y2 = p.Y + 1e-6 * ny,
            };
            Assert.Empty(Intersect.IntersectEntities(ell, line));
        }
    }

    [Fact]
    public void TrimsAnEllipseWithLinesDrawnToItsQuadrantPoints()
    {
        var e = new EllipseEntity { Cx = 0, Cy = 0, Mx = 5, My = 0, Ratio = 0.5, Start = 0, End = TwoPi };
        var cutters = new List<Prim>
        {
            new SegPrim { X1 = 9, Y1 = 0, X2 = 5, Y2 = 0 },
            new SegPrim { X1 = -8, Y1 = 0, X2 = -5, Y2 = 0 },
        };
        var r = Trim.TrimEntity(e, cutters, 0, 2.5)!;
        var piece = Assert.Single(r.Add);
        Close(Len(piece), Len(e) / 2, 5e-7);
        Assert.True(Nearest.ClosestPoint(piece, 0, 2.5)!.D > 4);
    }

    [Fact]
    public void FilletWithARadiusLargerThanTheArcConnectsToBothObjects()
    {
        var arc = new ArcEntity { Id = 1, Cx = -0.889, Cy = -3.328, R = 1.558, Start = 4.712, End = 5.82 };
        var line = new LineEntity { Id = 2, X1 = -3.2085, Y1 = -4.638, X2 = -7.1035, Y2 = 2.6063 };
        var f = Fillet.Run(arc, new Pt(0.5045, -4.0241), line, new Pt(-3.2085, -4.638), 2.712)!;
        var fa = Assert.IsType<ArcEntity>(f.Arc);
        Assert.Equal(2.712, fa.R);
        Assert.True(Joins(fa, f.E1!) < 1e-9);
        Assert.True(Joins(fa, f.E2!) < 1e-9);
        // The trimmed arc stays on its circle.
        var e1 = Assert.IsType<ArcEntity>(f.E1);
        Assert.Equal(arc.Cx, e1.Cx);
        Assert.Equal(arc.Cy, e1.Cy);
        Assert.Equal(arc.R, e1.R);
        var d = Hyp(fa.Cx - arc.Cx, fa.Cy - arc.Cy);
        Assert.True(Math.Min(Math.Abs(d - (2.712 + arc.R)), Math.Abs(d - (2.712 - arc.R))) < 1e-9);
    }

    [Fact]
    public void FilletBetweenArcsFarFromTheOriginIsTangentAt1e7AsItIsAtTheOrigin()
    {
        var cases = new (ArcEntity A, ArcEntity B, Pt P, Pt Q, double R)[]
        {
            (
                new ArcEntity
                {
                    Id = 1, Cx = -0.9744994714856148, Cy = 5.044312972575426, R = 3.2799135139212012,
                    Start = Math.PI, End = 0.32848821761849883,
                },
                new ArcEntity
                {
                    Id = 2, Cx = 2.618550803512335, Cy = 7.053303934633732, R = 2.694235497387126,
                    Start = 3.7493623148700013, End = 0.7603756401489169,
                },
                new Pt(-2.999839536845684, 2.4644233863800764), new Pt(4.570732343941927, 8.91015399619937),
                2.355914626829326
            ),
            (
                new ArcEntity
                {
                    Id = 1, Cx = 1.0530510060489178, Cy = 1.5029311403632164, R = 2.308310674270615,
                    Start = 0.33096613020493276, End = 4.71238898038469,
                },
                new ArcEntity
                {
                    Id = 2, Cx = 2.6262276768684387, Cy = 1.4009270034730434, R = 4.477566105313599,
                    Start = 0, End = Math.PI,
                },
                new Pt(2.179095845669508, 3.517955008894205), new Pt(4.3397180419415236, 5.537658683955669), 0.3
            ),
        };
        const double O = 1e7;
        foreach (var (a, b, p, q, r) in cases)
        {
            var A = new ArcEntity { Id = a.Id, Cx = a.Cx + O, Cy = a.Cy + O, R = a.R, Start = a.Start, End = a.End };
            var B = new ArcEntity { Id = b.Id, Cx = b.Cx + O, Cy = b.Cy + O, R = b.R, Start = b.Start, End = b.End };
            var f = Fillet.Run(A, new Pt(p.X + O, p.Y + O), B, new Pt(q.X + O, q.Y + O), r);
            var near = Fillet.Run(a, p, b, q, r);
            Assert.Equal(f != null, near != null);
            if (f == null) continue;
            var fa = Assert.IsType<ArcEntity>(f.Arc);
            foreach (var e in new[] { A, B })
            {
                var d = Hyp(fa.Cx - e.Cx, fa.Cy - e.Cy);
                Assert.True(Math.Min(Math.Abs(d - (e.R + r)), Math.Abs(d - Math.Abs(e.R - r))) < 1e-7);
            }
            // The arcs keep their circles exactly.
            var e1 = Assert.IsType<ArcEntity>(f.E1);
            var e2 = Assert.IsType<ArcEntity>(f.E2);
            Assert.Equal(A.Cx, e1.Cx);
            Assert.Equal(A.Cy, e1.Cy);
            Assert.Equal(A.R, e1.R);
            Assert.Equal(B.Cx, e2.Cx);
            Assert.Equal(B.Cy, e2.Cy);
            Assert.Equal(B.R, e2.R);
            Assert.Equal(1, e1.Id);
            var na = Assert.IsType<ArcEntity>(near!.Arc);
            Close(fa.Cx - O, na.Cx, 5e-6);
            Close(fa.Cy - O, na.Cy, 5e-6);
        }
    }

    [Fact]
    public void FilletLeavesTheUntouchedEndOfAFilletedLineExactlyWhereItWas()
    {
        const double O = 1e7;
        var line = new LineEntity { Id = 1, X1 = O + 0.1, Y1 = O + 0.2, X2 = O + 10.3, Y2 = O + 0.2 };
        var arc = new ArcEntity { Id = 2, Cx = O + 10.3, Cy = O + 5.2, R = 5, Start = 4.2, End = 1 };
        var f = Fillet.Run(line, new Pt(O + 1, O + 0.2), arc, new Pt(O + 15.3, O + 5.2), 1)!;
        var e1 = Assert.IsType<LineEntity>(f.E1);
        Assert.Equal(line.X1, e1.X1);
        Assert.Equal(line.Y1, e1.Y1);
        Assert.NotEqual(line.X2, e1.X2);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1e6)]
    [InlineData(1e7)]
    public void NearTangentLineFindsBothCrossingsWhereItCuts0005IntoACircle(double o)
    {
        var c = new CircleEntity { Cx = o, Cy = o, R = 5 };
        var l = new LineEntity { X1 = o - 10, Y1 = o + 4.995, X2 = o + 10, Y2 = o + 4.995 };
        var xs = Intersect.IntersectEntities(c, l).Select(p => p.X - o).OrderBy(v => v).ToList();
        var h = Math.Sqrt(25 - 4.995 * 4.995);
        Assert.Equal(2, xs.Count);
        Close(xs[0], -h, 5e-6);
        Close(xs[1], h, 5e-6);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1e6)]
    [InlineData(1e7)]
    public void NearTangentCirclesFindBothCrossingsWhereTheyOverlapBy0005(double o)
    {
        var a = new CircleEntity { Cx = o, Cy = o, R = 5 };
        var b = new CircleEntity { Cx = o + 9.995, Cy = o, R = 5 };
        var ys = Intersect.IntersectEntities(a, b).Select(p => p.Y - o).OrderBy(v => v).ToList();
        var h = Math.Sqrt(25 - 9.995 / 2 * (9.995 / 2));
        Assert.Equal(2, ys.Count);
        Close(ys[0], -h, 5e-6);
        Close(ys[1], h, 5e-6);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1e6)]
    [InlineData(1e7)]
    public void TangentLineAndTangentCirclesStillGiveOnePoint(double o)
    {
        var c = new CircleEntity { Cx = o + 3, Cy = o - 2, R = 5 };
        var t = Snaps.TangentsFrom(c, o + 20, o + 9)[0];
        var l = new LineEntity { X1 = o + 20, Y1 = o + 9, X2 = 2 * t.X - (o + 20), Y2 = 2 * t.Y - (o + 9) };
        Assert.Single(Intersect.IntersectEntities(c, l));
        var outer = new CircleEntity { Cx = o + 3 + 7, Cy = o - 2, R = 2 };
        var inner = new CircleEntity { Cx = o + 3 + 4.99, Cy = o - 2, R = 0.01 };
        Assert.Single(Intersect.IntersectEntities(c, outer));
        Assert.Single(Intersect.IntersectEntities(c, inner));
    }

    [Fact]
    public void TrimsBetweenTwoCuttingEdges0005ApartFarFromTheOrigin()
    {
        const double O = 1e7;
        double At(double v) => v + O;
        var line = new LineEntity { X1 = At(5), Y1 = At(-3), X2 = At(5), Y2 = At(3) };
        var cutters = Prims.ToPrims(new PolylineEntity
        {
            Pts = [At(0), At(0), 0, At(10), At(0), 0, At(10), At(0.005), 0, At(0), At(0.005), 0], Closed = false, Width = 0,
        });
        var r = Trim.TrimEntity(line, cutters, At(5), At(0.0025))!;
        Assert.Equal(2, r.Add.Count);
        var a = Assert.IsType<LineEntity>(r.Add[0]);
        var b = Assert.IsType<LineEntity>(r.Add[1]);
        Assert.Equal(line.Y1, a.Y1);
        Close(a.Y2 - O, 0, 5e-8);
        Close(b.Y1 - O, 0.005, 5e-8);
        Assert.Equal(line.Y2, b.Y2);
        Assert.Equal(line.X2, b.X2);
    }

    [Fact]
    public void ExtendsALineAcrossAGapOf0005FarFromTheOrigin()
    {
        const double O = 1e7;
        double At(double v) => v + O;
        var line = new LineEntity { Id = 7, X1 = At(0), Y1 = At(1), X2 = At(4.995), Y2 = At(1) };
        var boundary = Prims.ToPrims(new LineEntity { X1 = At(5), Y1 = At(-2), X2 = At(5), Y2 = At(4) });
        var r = Assert.IsType<LineEntity>(Trim.ExtendEntity(line, boundary, At(4.9), At(1)));
        Assert.Equal(7, r.Id);
        Close(r.X2 - O, 5, 5e-8);
        Assert.Equal(line.X1, r.X1);
        Assert.Equal(line.Y1, r.Y1);
    }

    [Fact]
    public void BreaksALine0004FromItsEndAndKeepsArcAnglesUntouched()
    {
        const double O = 1e7;
        double At(double v) => v + O;
        var line = new LineEntity { X1 = At(0), Y1 = At(0), X2 = At(10), Y2 = At(0) };
        var parts = Break.BreakAtPoint(line, At(9.996), At(0))!;
        Assert.Equal(2, parts.Count);
        var p1 = Assert.IsType<LineEntity>(parts[1]);
        Close(p1.X1 - O, 9.996, 5e-8);
        Assert.Equal(line.X2, p1.X2);
        var arc = new ArcEntity { Cx = At(3), Cy = At(4), R = 5, Start = 0.3, End = 2.9 };
        var broken = Break.BreakAtPoint(arc, At(3), At(9))!;
        var a = Assert.IsType<ArcEntity>(broken[0]);
        var b = Assert.IsType<ArcEntity>(broken[1]);
        Assert.Equal(0.3, a.Start);
        Assert.Equal(2.9, b.End);
        Assert.Equal(arc.Cx, a.Cx);
        Assert.Equal(arc.Cy, a.Cy);
        Assert.Equal(5, a.R);
    }

    [Fact]
    public void FilletOfAnArcPickedAtItsStartPointKeepsThePickedEnd()
    {
        // Many centres and start angles: for some of them the start point's angle
        // rounds to just below the start angle.
        for (var i = 0; i < 1000; i++)
        {
            var start = i * 0.37 % 6.2;
            double r = 1 + i % 7;
            var cx = i % 11 - 5;
            var cy = i % 13 - 6;
            var arc = new ArcEntity { Id = 1, Cx = cx, Cy = cy, R = r, Start = start, End = start + 2 };
            // A line crossing the arc in the middle of its sweep.
            var a = start + 1;
            var line = new LineEntity
            {
                Id = 2,
                X1 = cx + 0.5 * r * Math.Cos(a), Y1 = cy + 0.5 * r * Math.Sin(a),
                X2 = cx + 2 * r * Math.Cos(a), Y2 = cy + 2 * r * Math.Sin(a),
            };
            var p1 = new Pt(cx + r * Math.Cos(start), cy + r * Math.Sin(start));
            var f = Fillet.Run(arc, p1, line, new Pt(line.X2, line.Y2), 0)!;
            Assert.True(Nearest.ClosestPoint(f.E1!, p1.X, p1.Y)!.D < 1e-9);
            Close(Len(f.E1!), r, 5e-7);
        }
    }

    [Fact]
    public void StretchingAnArcThatSpansAFullTurnGivesAWholeEllipseNotAnEmptyArc()
    {
        for (var i = 0; i < 60; i++)
        {
            var a = i * 0.37 % 6.2;
            var arc = new ArcEntity { Cx = 3, Cy = -2, R = 4, Start = a, End = a };
            Close(Len(arc), 8 * Math.PI, 5e-10);
            var m = Matrix2D.Multiply(Matrix2D.Rotate(i * 0.11 % 3), Matrix2D.Scale(1.5, 0, 0, -3));
            var e = Assert.IsType<EllipseEntity>(Transform.TransformEntity(arc, m));
            Assert.True(Ellipse.IsFull(e));
            var circle = Transform.TransformEntity(new CircleEntity { Cx = 3, Cy = -2, R = 4 }, m);
            Close(Len(e), Len(circle), 5e-10);
            var b = Bounds.EntityBounds(e)!.Value;
            var bc = Bounds.EntityBounds(circle)!.Value;
            Close(b.MinX, bc.MinX, 5e-10);
            Close(b.MinY, bc.MinY, 5e-10);
            Close(b.MaxX, bc.MaxX, 5e-10);
            Close(b.MaxY, bc.MaxY, 5e-10);
        }
    }

    private static List<Pt> PlainDedupe(List<Pt> pts, double tol)
    {
        // The plain rule: keep a point unless an already kept one is within tol.
        var output = new List<Pt>();
        foreach (var p in pts)
            if (!output.Any(q => Hyp(p.X - q.X, p.Y - q.Y) <= tol))
                output.Add(p);
        return output;
    }

    [Fact]
    public void DedupeKeepsExactlyThePointsThePlainRuleKeepsInTheSameOrder()
    {
        var seed = 7u;
        double Rnd()
        {
            seed = unchecked(seed * 1664525u + 1013904223u);
            return seed / 4294967296.0;
        }
        foreach (var (tol, off, spread) in new[] { (1e-3, 0.0, 1.0), (0.5, 1e6, 20.0), (1e-9, 0.0, 1e-6), (2.0, -300, 1e4) })
        {
            var pts = new List<Pt>();
            for (var i = 0; i < 600; i++)
            {
                var basePt = i % 3 != 0 && pts.Count > 0
                    ? pts[(int)Math.Floor(Rnd() * pts.Count)]
                    : new Pt(off + (Rnd() - 0.5) * spread, off + (Rnd() - 0.5) * spread);
                var d = new[] { 0.0, tol * 0.999, tol * 1.001, tol * 2.2 * Rnd() }[i % 4];
                var ang = Rnd() * 7;
                pts.Add(new Pt(basePt.X + d * Math.Cos(ang), basePt.Y + d * Math.Sin(ang)));
            }
            var got = Vec.DedupePoints(pts, tol);
            var want = PlainDedupe(pts, tol);
            Assert.Equal(want.Count, got.Count);
            for (var i = 0; i < want.Count; i++) Assert.Equal(want[i], got[i]);
        }
    }

    [Fact]
    public void GivesEveryArcCentreOfAPolylineWithThousandsOfArcs()
    {
        var pts = new List<double>();
        for (var i = 0; i < 3000; i++)
        {
            pts.Add(100 * Math.Cos(i / 3000.0 * TwoPi));
            pts.Add(100 * Math.Sin(i / 3000.0 * TwoPi));
            pts.Add(0.6);
        }
        var cloud = new PolylineEntity { Pts = pts, Closed = true, Width = 0 };
        Assert.Equal(3000, Snaps.Centers(cloud).Count);
        Assert.Equal(3000, Snaps.PerpendicularFrom(cloud, 3, 4).Count);
    }

    private const double SmallO = 1e7;

    private static LineEntity SmallLineA() =>
        new() { Id = 1, X1 = SmallO, Y1 = SmallO, X2 = SmallO + 0.008, Y2 = SmallO };

    private static LineEntity SmallLineB() =>
        new() { Id = 2, X1 = SmallO + 0.008, Y1 = SmallO, X2 = SmallO + 0.008, Y2 = SmallO + 0.008 };

    private static readonly Pt SmallPa = new(SmallO + 0.001, SmallO);
    private static readonly Pt SmallPb = new(SmallO + 0.008, SmallO + 0.007);

    [Fact]
    public void ChamfersTwo8mmLinesBy3mmInsteadOfDeletingThem()
    {
        var c = Fillet.RunChamfer(SmallLineA(), SmallPa, SmallLineB(), SmallPb, 0.003)!;
        Assert.NotNull(c.E1);
        Assert.NotNull(c.E2);
        Assert.NotNull(c.Line);
        Close(Len(c.E1!), 0.005, 5e-8);
        Close(Len(c.E2!), 0.005, 5e-8);
        Close(Len(c.Line!), 0.003 * Math.Sqrt(2), 5e-8);
        Assert.Equal(SmallLineA().X1, ((LineEntity)c.E1!).X1);
        Assert.Equal(SmallLineB().Y2, ((LineEntity)c.E2!).Y2);
    }

    [Fact]
    public void FilletsThemWithA3mmRadius()
    {
        var f = Fillet.Run(SmallLineA(), SmallPa, SmallLineB(), SmallPb, 0.003)!;
        Assert.NotNull(f.E1);
        Assert.NotNull(f.E2);
        Assert.NotNull(f.Arc);
        var fa = Assert.IsType<ArcEntity>(f.Arc);
        Assert.Equal(0.003, fa.R);
        Close(Len(f.E1!), 0.005, 5e-8);
        Close(fa.Cx - SmallO, 0.005, 5e-8);
        Close(fa.Cy - SmallO, 0.003, 5e-8);
    }

    [Fact]
    public void JoinsParallelLines5mmApartWithAHalfCircle()
    {
        var p = new LineEntity { Id = 1, X1 = SmallO, Y1 = SmallO, X2 = SmallO + 1, Y2 = SmallO };
        var q = new LineEntity { Id = 2, X1 = SmallO, Y1 = SmallO + 0.005, X2 = SmallO + 1, Y2 = SmallO + 0.005 };
        var f = Fillet.Run(p, new Pt(SmallO + 1, SmallO), q, new Pt(SmallO + 1, SmallO + 0.005), 0.1)!;
        var fa = Assert.IsType<ArcEntity>(f.Arc);
        Close(fa.R, 0.0025, 5e-10);
        Close(Len(fa), Math.PI * 0.0025, 5e-8);
    }

    [Fact]
    public void OffsetsAbsorbANotchOrAStepBackInsteadOfCrossingThemselves()
    {
        // A 1 x 0.5 bump on a straight run, offset by 2 to the other side.
        var notch = MakePoly(0, 0, 0, 10, 0, 0, 10, 0.5, 0, 11, 0.5, 0, 11, 0, 0, 20, 0, 0);
        var r = Assert.IsType<PolylineEntity>(Assert.Single(Offset.OffsetEntity(notch, 2, 5, -50)!));
        Assert.Equal(new[] { 0.0, -2, 0, 20, -2, 0 }, Flat(r.Pts));
        // Towards the bump it keeps its shape.
        var up = Assert.IsType<PolylineEntity>(Assert.Single(Offset.OffsetEntity(notch, 0.2, 5, 50)!));
        Assert.Equal(18, up.Pts.Count);
        Assert.Empty(Intersect.SelfIntersections(up));
        var zig = MakePoly(0, 0, 0, 3, 0, 0, 3, 1, 0, 6, 1, 0, 6, 0, 0, 10, 0, 0);
        Assert.Equal(
            new[] { 0.0, -2, 0, 10, -2, 0 },
            Flat(Assert.IsType<PolylineEntity>(Assert.Single(Offset.OffsetEntity(zig, 2, 5, -50)!)).Pts));
    }

    [Fact]
    public void OffsetsKeepEveryPartAtTheFullDistanceAndLeaveOffsetsThatDoNotCrossAlone()
    {
        // A deep narrow slot with an arc at its bottom: the far side cannot enter it.
        var slot = MakePoly(0, 0, 0, 10, 0, 0, 10, -8, 1, 11, -8, 0, 11, 0, 0, 20, 0, 0);
        const double d = 1.5;
        var pieces = Offset.OffsetEntity(slot, d, 5, -50)!;
        foreach (var ent in pieces)
        {
            var pl = Assert.IsType<PolylineEntity>(ent);
            Assert.Empty(Intersect.SelfIntersections(pl));
            for (var u = 0.1; u < pl.Pts.Count / 3.0 - 1; u += 0.23)
            {
                var q = Poly.PointAt(pl.Pts, false, u);
                Assert.True(Nearest.DistanceTo(slot, q.X, q.Y) > d * (1 - 1e-6));
            }
        }
        var plain = MakePoly(0, 0, 0, 10, 0, 0.3, 20, 5, 0, 30, 5, 0);
        var po = Assert.IsType<PolylineEntity>(Assert.Single(Offset.OffsetEntity(plain, 1, 5, -50)!));
        Assert.Equal<double>(Offset.OffsetPolylinePts(plain.Pts, false, -1)!.Value.Pts, po.Pts);
        // A path that crosses itself keeps its crossing.
        var eight = MakePoly(0, 0, 0, 10, 10, 0, 10, 0, 0, 0, 10, 0);
        var o = Assert.IsType<PolylineEntity>(Assert.Single(Offset.OffsetEntity(eight, 0.5, 5, -50)!));
        var dp = Offset.OffsetPolylinePts(eight.Pts, false, o.Pts[1] < 0 ? -0.5 : 0.5)!.Value;
        Assert.Equal<double>(dp.Pts, o.Pts);
    }
}
