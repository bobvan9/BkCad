// Ported from reference/everything/src/cad/tests/geom-robust.test.js.
// Degenerate and edge-case entities of every type go through the whole
// geometry surface without throwing, and coordinates stay accurate far from
// the origin (core/geom/index.js and the modules it re-exports).

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Tests;

public class GeomRobustTests
{
    private const double TwoPi = Vec.TwoPi;

    private static void Close(double a, double b, double eps) =>
        Assert.True(Math.Abs(a - b) <= eps, $"{a} should be {b} (eps {eps})");

    /// <summary>Degenerate and edge-case entities of every type.</summary>
    private static IEnumerable<(string Name, Func<Entity> Make)> Degenerate() =>
    [
        ("line", () => new LineEntity { X1 = 1, Y1 = 1, X2 = 1, Y2 = 1 }),
        ("xline", () => new XLineEntity()),
        ("ray", () => new RayEntity()),
        ("circle", () => new CircleEntity { Cx = 0, Cy = 0, R = 0 }),
        ("arc r0", () => new ArcEntity { Cx = 0, Cy = 0, R = 0, Start = 0, End = 1 }),
        ("arc zero sweep", () => new ArcEntity { Cx = 0, Cy = 0, R = 1, Start = 1, End = 1 }),
        ("ellipse empty", () => new EllipseEntity { Cx = 0, Cy = 0, Mx = 0, My = 0, Ratio = 0.5, Start = 0, End = TwoPi }),
        ("ellipse flat", () => new EllipseEntity { Cx = 0, Cy = 0, Mx = 1, My = 0, Ratio = 1e-15, Start = 0, End = TwoPi }),
        ("polyline empty", () => new PolylineEntity { Pts = [], Closed = false, Width = 0 }),
        ("polyline one vertex", () => new PolylineEntity { Pts = [1, 1, 0], Closed = true, Width = 0 }),
        ("polyline repeated vertex", () => new PolylineEntity { Pts = [1, 1, 0, 1, 1, 5, 1, 1, 0], Closed = true, Width = 0 }),
        ("spline empty", () => new SplineEntity { Degree = 3, Ctrl = [], Knots = [], Fit = [], Closed = false }),
        ("spline one ctrl", () => new SplineEntity { Degree = 3, Ctrl = [2, 2], Knots = [], Fit = [], Closed = false }),
        ("spline short", () => new SplineEntity { Degree = 3, Ctrl = [0, 0, 1, 1], Knots = [0, 1], Fit = [], Closed = false }),
        ("point", () => new PointEntity { X = 0, Y = 0 }),
        ("text empty", () => new TextEntity { X = 0, Y = 0, H = 1, Rot = 0, Value = "" }),
        ("mtext empty", () => new MTextEntity { X = 0, Y = 0, H = 1, Rot = 0, Value = "", Width = 0, Attach = "tl" }),
        ("dimension zero", () => new DimensionEntity { DimType = "linear", X1 = 0, Y1 = 0, X2 = 0, Y2 = 0, Lx = 0, Ly = 0, Rot = 0 }),
        ("leader one point", () => new LeaderEntity { Pts = [0, 0], Text = "", H = 1 }),
        ("hatch empty loops", () => new HatchEntity { Loops = [[], [0, 0, 0]], Pattern = "SOLID", Scale = 1, Angle = 0 }),
        ("insert zero scale", () => new InsertEntity { Name = "B", X = 0, Y = 0, Sx = 0, Sy = 0, Rot = 0 }),
    ];

    [Fact]
    public void DegenerateInputsNeverThrow()
    {
        var cutters = Prims.ToPrims(new LineEntity { X1 = -10, Y1 = 0.5, X2 = 10, Y2 = 0.5 });
        foreach (var (name, make) in Degenerate())
        {
            try
            {
                var e = make();
                Prims.ToPrims(e);
                Tessellate.TessellateEntity(e, 0.01);
                Bounds.EntityBounds(e);
                Nearest.ClosestPoint(e, 3, 4);
                Nearest.DistanceTo(e, 3, 4);
                Snaps.Endpoints(e);
                Snaps.Midpoints(e);
                Snaps.Centers(e);
                Snaps.Quadrants(e);
                Snaps.Nodes(e);
                Snaps.PerpendicularFrom(e, 3, 4);
                Snaps.TangentsFrom(e, 3, 4);
                Snaps.GeometricCenter(e);
                Transform.TransformEntity(e, Matrix2D.Mirror(0, 0, 1, 1));
                Transform.TransformEntity(e, Matrix2D.Scale(0));
                Transform.TransformEntity(e, Matrix2D.Scale(2, 0, 0, 3));
                Offset.OffsetEntity(e, 1, 3, 4);
                Trim.TrimEntity(e, cutters, 0, 0);
                Trim.ExtendEntity(e, cutters, 0, 0);
                Break.BreakEntity(e, 0, 0, 1, 1);
                Break.BreakAtPoint(e, 0, 0);
                Measure.LengthOf(e);
                Measure.AreaOf(e);
                Explode.ExplodeEntity(e);
                Join.JoinEntities([e, e], 0);
                foreach (var p in Prims.ToPrims(e))
                    foreach (var q in cutters)
                        Intersect.IntersectPrims(p, q);
                Intersect.IntersectEntities(e, e);
            }
            catch (Exception ex)
            {
                throw new Xunit.Sdk.XunitException($"{name}: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    [Fact]
    public void HandlesEmptyInputAndCoincidentGeometry()
    {
        var empty = Join.JoinEntities([], 0);
        Assert.Empty(empty.Result);
        Assert.Empty(empty.ConsumedIds);
        var c = new CircleEntity { Cx = 0, Cy = 0, R = 1 };
        Assert.Empty(Intersect.IntersectEntities(c, c));
        var l = new LineEntity { X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 };
        Assert.Empty(Intersect.IntersectEntities(l, l));
        Assert.Null(Fillet.Run(l, new Pt(0, 0), l, new Pt(1, 0), 1));
    }

    [Fact]
    public void StaysAccurateFarFromTheOrigin()
    {
        const double o = 1e7;
        var h = Intersect.IntersectPrims(
            new SegPrim { X1 = o, Y1 = o, X2 = o + 10, Y2 = o + 10 },
            new ArcPrim { Cx = o, Cy = o, R = 5, A0 = 0, A1 = Vec.TwoPi, Full = true });
        Assert.Single(h);
        var d = Math.Sqrt((h[0].X - o) * (h[0].X - o) + (h[0].Y - o) * (h[0].Y - o));
        Assert.True(Math.Abs(d - 5) < 1e-8);
        var rect = new PolylineEntity
        {
            Pts = [o, o, 0, o + 10, o, 0, o + 10, o + 6, 0, o, o + 6, 0], Closed = true, Width = 0,
        };
        Assert.True(Math.Abs(Measure.AreaOf(rect) - 60) < 1e-6);
        var inner = Assert.Single(Offset.OffsetEntity(rect, 1, o + 5, o + 3)!);
        Assert.True(Math.Abs(Measure.AreaOf(inner) - 32) < 1e-6);
    }

    [Fact]
    public void KeepsDistinctHitsOnSmallCurvesFarFromTheOrigin()
    {
        const double o = 5e6;
        var circle = new CircleEntity { Cx = o, Cy = o, R = 0.4 };
        var line = new LineEntity { X1 = o - 2, Y1 = o, X2 = o + 2, Y2 = o };
        Assert.Equal(2, Intersect.IntersectEntities(circle, line).Count);
        Assert.Equal(2, Intersect.IntersectPrims(Prims.ToPrims(circle)[0], Prims.ToPrims(line)[0]).Count);
        var ell = new EllipseEntity { Cx = o, Cy = o, Mx = 0.5, My = 0, Ratio = 0.5, Start = 0, End = TwoPi };
        Assert.Equal(2, Intersect.IntersectEntities(ell, line).Count);
        // Trimming between the two hits keeps both outer pieces.
        var r = Trim.TrimEntity(line, Prims.ToPrims(circle), o, o)!;
        Assert.True(r.Add.Count == 2);
        Close(((LineEntity)r.Add[0]).X2, o - 0.4, 5e-7);
        Close(((LineEntity)r.Add[1]).X1, o + 0.4, 5e-7);
    }
}
