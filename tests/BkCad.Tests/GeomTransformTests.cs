// Ported from reference/everything/src/cad/tests/geom-transform.test.js.
// Affine matrices and entity transforms: arcs under mirroring, circles to
// ellipses, bulges, splines, text frames and hatch patterns
// (core/geom/transform.js).

using System.Globalization;
using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Tests;

public class GeomTransformTests
{
    private static void Close(double a, double b, double eps = 1e-9) =>
        Assert.True(Math.Abs(a - b) <= eps, $"{a} should be {b} (eps {eps})");

    private static void ClosePt(Pt p, Pt q, double eps = 1e-9) => ClosePt(p, q.X, q.Y, eps);

    private static void ClosePt(Pt p, double x, double y, double eps = 1e-9)
    {
        Close(p.X, x, eps);
        Close(p.Y, y, eps);
    }

    private static List<Pt> SortXY(IEnumerable<Pt> pts) => pts.OrderBy(p => p.X).ThenBy(p => p.Y).ToList();

    [Fact]
    public void MatricesComposeAndInvert()
    {
        var m = Matrix2D.Multiply(Matrix2D.Translate(3, 4),
            Matrix2D.Multiply(Matrix2D.Rotate(0.7, 1, 2), Matrix2D.Scale(2.5, -1, 3)));
        var inv = m.Invert()!.Value;
        var p = m.Apply(7, -2);
        ClosePt(inv.Apply(p.X, p.Y), 7, -2);
        Assert.Equal(m, Matrix2D.Multiply(m, Matrix2D.Identity));
        Assert.Null(new Matrix2D(0, 0, 0, 0, 1, 1).Invert());
    }

    [Fact]
    public void RotatesAboutAPointAndMirrorsAcrossALine()
    {
        ClosePt(Matrix2D.Rotate(Math.PI / 2, 1, 1).Apply(2, 1), 1, 2);
        ClosePt(Matrix2D.Mirror(0, 0, 1, 1).Apply(3, 0), 0, 3);
        ClosePt(Matrix2D.Mirror(5, 0, 5, 10).Apply(7, 3), 3, 3);
        ClosePt(Matrix2D.Scale(2, 1, 1).Apply(2, 2), 3, 3);
    }

    [Fact]
    public void TransformEntityDoesNotMutateAndKeepsOtherFields()
    {
        var l = new LineEntity { Id = 7, Layer = "A", Color = 3, X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 };
        var r = (LineEntity)Transform.TransformEntity(l, Matrix2D.Rotate(Math.PI / 2));
        Assert.Equal(1, l.X2);
        Assert.Equal(7, r.Id);
        Assert.Equal("A", r.Layer);
        Assert.Equal(3, r.Color);
        Close(r.X2, 0);
        Close(r.Y2, 1);
    }

    [Fact]
    public void RotatesAndScalesArcs()
    {
        var a = new ArcEntity { Cx = 1, Cy = 0, R = 2, Start = 0, End = Math.PI / 2 };
        var m = Matrix2D.Multiply(Matrix2D.Scale(3), Matrix2D.Rotate(Math.PI / 2));
        var r = (ArcEntity)Transform.TransformEntity(a, m);
        Close(r.R, 6);
        var want = Snaps.Endpoints(a).Select(p => m.Apply(p.X, p.Y)).ToList();
        var got = Snaps.Endpoints(r);
        ClosePt(got[0], want[0]);
        ClosePt(got[1], want[1]);
    }

    [Fact]
    public void MirrorsArcsBySwappingStartAndEnd()
    {
        var a = new ArcEntity { Cx = 5, Cy = 0, R = 2, Start = 0, End = Math.PI / 2 };
        var m = Matrix2D.Mirror(0, 0, 0, 1);
        var r = (ArcEntity)Transform.TransformEntity(a, m);
        Close(r.Cx, -5);
        Close(r.Start, Math.PI / 2);
        Close(r.End, Math.PI);
        var want = SortXY(Snaps.Endpoints(a).Select(p => m.Apply(p.X, p.Y)));
        var got = SortXY(Snaps.Endpoints(r));
        ClosePt(got[0], want[0]);
        ClosePt(got[1], want[1]);
    }

    [Fact]
    public void TurnsCirclesIntoEllipsesUnderNonUniformScale()
    {
        var c = new CircleEntity { Cx = 1, Cy = 1, R = 2 };
        var r = (EllipseEntity)Transform.TransformEntity(c, Matrix2D.Scale(1, 0, 0, 3));
        Close(Math.Sqrt(r.Mx * r.Mx + r.My * r.My), 6);
        Close(r.Ratio, 1.0 / 3);
        Close(r.Cx, 1);
        Close(r.Cy, 3);
        Close(Measure.AreaOf(r), Math.PI * 12);
    }

    [Fact]
    public void MapsEllipticalArcsExactlyUnderRotationMirrorAndShear()
    {
        var e = new EllipseEntity { Cx = 2, Cy = 1, Mx = 4, My = 1, Ratio = 0.4, Start = 0.3, End = 2.5 };
        foreach (var m in new[] { Matrix2D.Rotate(1.1, 3, -2), Matrix2D.Mirror(0, 0, 1, 2), new Matrix2D(1, 0.3, 0.5, 1.2, 4, -1) })
        {
            var r = (EllipseEntity)Transform.TransformEntity(e, m);
            Assert.True(r.Ratio <= 1);
            var want = SortXY(new[] { Ellipse.Point(e, e.Start), Ellipse.Point(e, e.End) }
                .Select(p => m.Apply(p.X, p.Y)));
            var got = SortXY([Ellipse.Point(r, r.Start), Ellipse.Point(r, r.End)]);
            ClosePt(got[0], want[0]);
            ClosePt(got[1], want[1]);
            // A middle point of the arc maps onto the transformed arc's middle.
            var mid = Ellipse.Point(e, (e.Start + e.End) / 2);
            var mm = m.Apply(mid.X, mid.Y);
            var sw = ((r.End - r.Start) % Vec.TwoPi + Vec.TwoPi) % Vec.TwoPi;
            ClosePt(Ellipse.Point(r, r.Start + sw / 2), mm);
        }
    }

    [Fact]
    public void NegatesPolylineBulgesWhenMirrored()
    {
        var p = new PolylineEntity { Pts = [0, 0, 0, 10, 0, 0, 10, 5, 1, 0, 5, 0], Closed = true, Width = 0 };
        var r = (PolylineEntity)Transform.TransformEntity(p, Matrix2D.Mirror(0, 0, 0, 1));
        Assert.Equal(-1, r.Pts[8]);
        Close(Measure.SignedAreaPolyline(r.Pts), -Measure.SignedAreaPolyline(p.Pts));
        var s = (PolylineEntity)Transform.TransformEntity(p, Matrix2D.Scale(2));
        Close(Measure.AreaOf(s), 4 * Measure.AreaOf(p));
    }

    [Fact]
    public void TransformsSplinesThroughTheirControlPoints()
    {
        var g = Spline.FromFitPoints([0, 0, 2, 3, 5, 1, 8, 4])!;
        var s = new SplineEntity
        {
            Degree = g.Degree, Ctrl = g.Ctrl, Knots = g.Knots, Fit = [0, 0, 2, 3, 5, 1, 8, 4], Closed = false,
        };
        var m = Matrix2D.Rotate(0.5, 1, 1);
        var r = (SplineEntity)Transform.TransformEntity(s, m);
        var p = Spline.Eval(s, 0.37);
        ClosePt(Spline.Eval(r, 0.37), m.Apply(p.X, p.Y));
        ClosePt(new Pt(r.Fit[2], r.Fit[3]), m.Apply(2, 3));
    }

    [Fact]
    public void RotatesAndScalesText()
    {
        var t = new TextEntity
        {
            X = 1, Y = 0, H = 2, Rot = 0.2, Value = "A", Halign = "left", Valign = "baseline", WidthFactor = 1,
        };
        var r = (TextEntity)Transform.TransformEntity(t, Matrix2D.Multiply(Matrix2D.Scale(2), Matrix2D.Rotate(0.5)));
        Close(r.Rot, 0.7);
        Close(r.H, 4);
        Assert.Equal("left", r.Halign);
        Assert.Equal(1, r.WidthFactor);
    }

    [Fact]
    public void KeepsMirroredTextReadable()
    {
        var t = new TextEntity
        {
            X = 10, Y = 0, H = 2, Rot = 0, Value = "AB", Halign = "left", Valign = "baseline", WidthFactor = 1,
        };
        var v = (TextEntity)Transform.TransformEntity(t, Matrix2D.Mirror(0, 0, 0, 1));
        Close(v.X, -10);
        Close(v.Rot, 0);
        Assert.Equal("right", v.Halign);
        Assert.Equal("baseline", v.Valign);
        var h = (TextEntity)Transform.TransformEntity(t, Matrix2D.Mirror(0, 0, 1, 0));
        Close(h.Rot, 0);
        Assert.Equal("left", h.Halign);
        Assert.Equal("top", h.Valign);
        var mt = new MTextEntity { X = 0, Y = 0, H = 1, Rot = 0, Value = "x", Width = 10, Attach = "tl" };
        Assert.Equal("tr", ((MTextEntity)Transform.TransformEntity(mt, Matrix2D.Mirror(0, 0, 0, 1))).Attach);
        Assert.Equal("bl", ((MTextEntity)Transform.TransformEntity(mt, Matrix2D.Mirror(0, 0, 1, 0))).Attach);
    }

    [Fact]
    public void MirrorsInsertsAsANegativeXScale()
    {
        var b = new InsertEntity { Name = "B", X = 3, Y = 1, Sx = 1, Sy = 2, Rot = 0 };
        var r = (InsertEntity)Transform.TransformEntity(b, Matrix2D.Mirror(0, 0, 0, 1));
        Close(r.X, -3);
        Close(r.Sx, -1);
        Close(r.Sy, 2);
        Close(Math.Cos(r.Rot), 1);
        var r2 = (InsertEntity)Transform.TransformEntity(b, Matrix2D.Mirror(0, 0, 1, 0));
        // Mirror across X: equals a 180 degree rotation with negative X scale.
        Close(r2.Sx, -1);
        Close(r2.Sy, 2);
        Close(Math.Cos(r2.Rot), -1);
        var rr = (InsertEntity)Transform.TransformEntity(b, Matrix2D.Rotate(Math.PI / 2));
        Close(rr.Rot, Math.PI / 2);
        Close(rr.Sx, 1);
    }

    [Fact]
    public void TransformsDimensionsLeadersHatchesXlinesAndPoints()
    {
        var m = Matrix2D.Rotate(Math.PI / 2);
        var d = (DimensionEntity)Transform.TransformEntity(
            new DimensionEntity { DimType = "linear", X1 = 1, Y1 = 0, X2 = 2, Y2 = 0, Lx = 0, Ly = 1, Rot = 0 }, m);
        ClosePt(new Pt(d.X1, d.Y1), 0, 1);
        Close(d.Rot, Math.PI / 2);
        var le = (LeaderEntity)Transform.TransformEntity(
            new LeaderEntity { Pts = [1, 0, 2, 0], H = 2 }, Matrix2D.Scale(2));
        Assert.Equal([2.0, 0, 4, 0], le.Pts);
        Close(le.H, 4);
        var hh = (HatchEntity)Transform.TransformEntity(
            new HatchEntity { Loops = [new List<double> { 0, 0, 0.5, 1, 0, 0, 1, 1, 0 }], Pattern = "X", Scale = 1, Angle = 0 },
            Matrix2D.Mirror(0, 0, 0, 1));
        Assert.Equal(-0.5, hh.Loops[0][2]);
        Close(hh.Angle, Math.PI);
        var x = (XLineEntity)Transform.TransformEntity(new XLineEntity { X = 1, Y = 0, Dx = 1, Dy = 0 }, m);
        Close(x.Dx, 0);
        Close(x.Dy, 1);
        var p = (PointEntity)Transform.TransformEntity(new PointEntity { X = 1, Y = 0 }, m);
        ClosePt(new Pt(p.X, p.Y), 0, 1);
    }

    [Fact]
    public void MirrorsHatchPatternsIntoTheMirrorImageOfTheirLines()
    {
        static List<double> Sq() => [-10, -10, 0, 10, -10, 0, 10, 10, 0, -10, 10, 0];
        static double[] Segs(HatchEntity e)
        {
            var ring = new List<double>();
            for (var i = 0; i < e.Loops[0].Count; i += 3)
            {
                ring.Add(e.Loops[0][i]);
                ring.Add(e.Loops[0][i + 1]);
            }
            var pat = HatchPattern.HatchPatternOf(e);
            return HatchFill.PatternSegments([ring.ToArray()], pat?.Families, e.Scale, e.Angle).Segs;
        }
        static string P(double x, double y) =>
            x.ToString("F3", CultureInfo.InvariantCulture) + "," + y.ToString("F3", CultureInfo.InvariantCulture);
        static string Key(double x1, double y1, double x2, double y2)
        {
            var a = P(x1, y1);
            var b = P(x2, y2);
            return string.CompareOrdinal(a, b) <= 0 ? a + "|" + b : b + "|" + a;
        }
        foreach (var pattern in new[] { "LINES", "STEEL", "HERRINGBONE", "PEBBLES" })
        {
            var h = new HatchEntity { Loops = [Sq()], Pattern = pattern, Scale = 1.3, Angle = 0.3 };
            var m = Matrix2D.Mirror(0, 0, 1, 1);
            var t = (HatchEntity)Transform.TransformEntity(h, m);
            Assert.True(t.Mirror);
            Assert.False(((HatchEntity)Transform.TransformEntity(t, m)).Mirror);
            var a = Segs(h);
            var want = new HashSet<string>();
            for (var i = 0; i + 3 < a.Length; i += 4)
            {
                var p = m.Apply(a[i], a[i + 1]);
                var q = m.Apply(a[i + 2], a[i + 3]);
                want.Add(Key(p.X, p.Y, q.X, q.Y));
            }
            var b = Segs(t);
            var got = new HashSet<string>();
            for (var i = 0; i + 3 < b.Length; i += 4) got.Add(Key(b[i], b[i + 1], b[i + 2], b[i + 3]));
            Assert.True(got.SetEquals(want),
                $"{pattern}: want {want.Count} got {got.Count}, missing {want.Except(got).Count()}, extra {got.Except(want).Count()}");
        }
    }
}
