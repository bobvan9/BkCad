// Ported from reference/everything/src/parametric/tests/inference.test.ts (AGPL-3.0-only).
// Sketch snapping: points and the origin, exact spline distances, direction snaps
// landing on curves and alignment guides.

using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;

namespace BkCad.Parametric.Tests;

public class InferenceTests
{
    private static SnapOptions Opt(double tol, Vec2? from = null, HashSet<string>? exclude = null)
        => new() { Tol = tol, From = from, Exclude = exclude };

    [Fact]
    public void SnapsToAPointAtTheOriginRatherThanTheOriginSoAChainStartedThereClosesOnIt()
    {
        foreach (var at in new[] { 0.0, 1e-13 })
        {
            var sk = H.Sketch("S", new List<SkEntity>
            {
                new SkPoint { Id = "p1", X = at, Y = -at },
                new SkPoint { Id = "p2", X = 20, Y = 5 },
            });
            var s = Inference.SnapPoint(sk, new Vec2(0.05, -0.04), Opt(1));
            Assert.Equal(SnapKind.Point, s.Kind);
            Assert.Equal("p1", s.PointId);
        }
        // Without one (or with it excluded) the origin itself is the snap.
        var sk2 = H.Sketch("S", new List<SkEntity> { new SkPoint { Id = "p1", X = 0, Y = 0 } });
        var s2 = Inference.SnapPoint(sk2, new Vec2(0.05, -0.04), Opt(1, exclude: new HashSet<string> { "p1" }));
        Assert.Equal(SnapKind.Origin, s2.Kind);
        Assert.Equal("O", s2.PointId);
        var s3 = Inference.SnapPoint(H.Sketch("S", new List<SkEntity>()), new Vec2(0.05, -0.04), Opt(1));
        Assert.Equal(SnapKind.Origin, s3.Kind);
        // A point merely near the origin does not take over from it.
        var s4 = Inference.SnapPoint(H.Sketch("S", new List<SkEntity> { new SkPoint { Id = "p1", X = 0.3, Y = 0 } }), new Vec2(-0.05, 0), Opt(1));
        Assert.Equal(SnapKind.Origin, s4.Kind);
    }

    [Fact]
    public void MeasuresNearbySplinesExactlyWhileSkippingFarOnes()
    {
        var ents = new List<SkEntity>();
        var ids = new List<string>();
        for (var i = 0; i < 8; i++)
        {
            ents.Add(new SkPoint { Id = $"s{i}", X = i * 10, Y = Math.Sin(i) * 6 });
            ids.Add($"s{i}");
        }
        var sp = new SkSpline { Id = "sp", Pts = ids };
        ents.Add(sp);
        var ix = new SketchIndex(ents);
        var poly = SketchGeom.Tessellate(ix, sp, 0.005);
        var samples = new[] { new Vec2(33.3, 1.7), new Vec2(0, 0), new Vec2(71, -4), new Vec2(12, 9), new Vec2(-5, 2) };
        foreach (var p in samples)
        {
            var want = double.PositiveInfinity;
            for (var i = 0; i + 1 < poly.Length; i++) want = Math.Min(want, SketchGeom.ClosestOnSegment(p, poly[i], poly[i + 1]).D);
            H.CloseTo(want, SketchGeom.DistanceToCurve(ix, sp, p).D, 12);
            H.CloseTo(want, SketchGeom.DistanceToCurve(ix, sp, p, want + 1e-9).D, 12);
        }
        // Farther than asked about: not measured.
        Assert.Equal(double.PositiveInfinity, SketchGeom.DistanceToCurve(ix, sp, new Vec2(35, 80), 1).D);
        // Snapping onto a spline still finds it.
        var near = poly.First(q => Math.Abs(q.X - 33.3) < 0.5);
        var s = Inference.SnapPoint(H.Sketch("S", ents), new Vec2(33.3, near.Y + 0.1), Opt(1));
        Assert.Equal(SnapKind.On, s.Kind);
        Assert.Equal("sp", s.CurveId);
    }

    [Fact]
    public void EndsAHorizontalOrVerticalSnapExactlyWhereItsGuideCrossesANearbyCurve()
    {
        var sk = H.Sketch("S", new List<SkEntity>
        {
            new SkPoint { Id = "c", X = 20, Y = -20 }, new SkPoint { Id = "d", X = 20, Y = 20 },
            new SkLine { Id = "V", A = "c", B = "d" },
            new SkPoint { Id = "o", X = 40, Y = 0 },
            new SkCircle { Id = "C", C = "o", R = 8 },
        });
        // A cursor just past the vertical line: the end used to stay where the cursor was, off the line.
        var s = Inference.SnapPoint(sk, new Vec2(20.6, 5.2), Opt(1, from: new Vec2(-10, 5)));
        Assert.Equal(new Vec2(20, 5), s.P);
        Assert.Equal(new Vec2(20.6, 5.2), s.Raw);
        Assert.Equal(SnapKind.H, s.Kind);
        Assert.Equal("V", s.CurveId);
        Assert.Null(s.Guide);
        var s2 = Inference.SnapPoint(sk, new Vec2(48.3, 3.1), Opt(1.5, from: new Vec2(36, 3)));
        Assert.Equal(SnapKind.H, s2.Kind);
        Assert.Equal("C", s2.CurveId);
        H.CloseTo(40 + Math.Sqrt(55), s2.P.X, 12);
        Assert.Equal(3, s2.P.Y);
        // Vertical too; and away from any curve the snap is only a direction.
        var s3 = Inference.SnapPoint(sk, new Vec2(40.2, 8.4), Opt(1, from: new Vec2(40, -2)));
        Assert.Equal(new Vec2(40, 8), s3.P);
        Assert.Equal(SnapKind.V, s3.Kind);
        Assert.Equal("C", s3.CurveId);
        var s4 = Inference.SnapPoint(sk, new Vec2(5, 5.1), Opt(1, from: new Vec2(-10, 5)));
        Assert.Equal(new Vec2(5, 5), s4.P);
        Assert.Equal(new Vec2(5, 5.1), s4.Raw);
        Assert.Equal(SnapKind.H, s4.Kind);
        Assert.Null(s4.Guide);
    }
}
