// Ported from reference/everything/src/parametric/tests/profiles.test.ts (AGPL-3.0-only).

using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;

namespace BkCad.Parametric.Tests;

public class ProfilesTests
{
    private static Vec2 V(double x, double y) => new(x, y);
    private static double Area(Region r) => r.Outer.Area + r.Holes.Sum(h => h.Area);

    [Fact]
    public void FindsASingleRectangleRegion()
    {
        var p = Profiles.BuildProfiles(H.Rect(0, 0, 10, 5));
        Assert.Single(p.Regions);
        Assert.Equal(50, p.Regions[0].Outer.Area, 9);
        Assert.All(p.Regions[0].Outer.Segs, s => Assert.NotNull(s.Src));
    }

    [Fact]
    public void TreatsNestedLoopsWithEvenOddMaterial()
    {
        var ents = new List<SkEntity>();
        ents.AddRange(H.Rect(-10, -10, 10, 10));
        ents.AddRange(H.Circle(0, 0, 5));
        ents.AddRange(H.Circle(0, 0, 2));
        var p = Profiles.BuildProfiles(ents);
        // Square with a hole, plus the inner disc.
        Assert.Equal(2, p.Regions.Count);
        var total = p.Regions.Sum(Area);
        Assert.Equal(400 - Math.PI * 25 + Math.PI * 4, total, 0);
    }

    [Fact]
    public void KeepsBothHalvesOfARectangleSplitByALine()
    {
        var ents = new List<SkEntity>
        {
            new SkPoint { Id = "a", X = 0, Y = 0 }, new SkPoint { Id = "b", X = 10, Y = 0 }, new SkPoint { Id = "c", X = 10, Y = 4 }, new SkPoint { Id = "d", X = 0, Y = 4 },
            new SkPoint { Id = "m1", X = 5, Y = 0 }, new SkPoint { Id = "m2", X = 5, Y = 4 },
            new SkLine { Id = "l1", A = "a", B = "m1" }, new SkLine { Id = "l2", A = "m1", B = "b" }, new SkLine { Id = "l3", A = "b", B = "c" },
            new SkLine { Id = "l4", A = "c", B = "m2" }, new SkLine { Id = "l5", A = "m2", B = "d" }, new SkLine { Id = "l6", A = "d", B = "a" },
            new SkLine { Id = "mid", A = "m1", B = "m2" },
        };
        var p = Profiles.BuildProfiles(ents);
        Assert.Equal(2, p.Regions.Count);
        Assert.Equal(new[] { 20.0, 20.0 }, p.Regions.Select(r => r.Outer.Area).OrderBy(a => a).ToArray());
    }

    [Fact]
    public void IgnoresConstructionGeometryAndDanglingLines()
    {
        var ents = new List<SkEntity>();
        ents.AddRange(H.Rect(0, 0, 4, 4));
        ents.AddRange(new SkEntity[]
        {
            new SkPoint { Id = "x1", X = 4, Y = 4 }, new SkPoint { Id = "x2", X = 8, Y = 8 }, new SkLine { Id = "tail", A = "x1", B = "x2" },
            new SkPoint { Id = "c1", X = -5, Y = -5 }, new SkPoint { Id = "c2", X = 9, Y = 9 }, new SkLine { Id = "cl", A = "c1", B = "c2", Construction = true },
        });
        var p = Profiles.BuildProfiles(ents);
        Assert.Single(p.Regions);
        Assert.Equal(16, p.Regions[0].Outer.Area, 9);
    }

    [Fact]
    public void ReportsOpenContours()
    {
        var ents = new List<SkEntity> { new SkPoint { Id = "a", X = 0, Y = 0 }, new SkPoint { Id = "b", X = 3, Y = 0 }, new SkLine { Id = "l", A = "a", B = "b" } };
        var p = Profiles.BuildProfiles(ents);
        Assert.Empty(p.Regions);
        Assert.Equal(2, p.OpenEnds.Count);
    }

    [Fact]
    public void BuildsRegionsFromArcsAndLines()
    {
        var ents = new List<SkEntity>
        {
            new SkPoint { Id = "c", X = 0, Y = 0 }, new SkPoint { Id = "a", X = 0, Y = -5 }, new SkPoint { Id = "b", X = 0, Y = 5 },
            new SkArc { Id = "arc", C = "c", A = "a", B = "b" }, new SkLine { Id = "l", A = "b", B = "a" },
        };
        var p = Profiles.BuildProfiles(ents);
        Assert.Single(p.Regions);
        H.CloseTo(Math.PI * 25 / 2, p.Regions[0].Outer.Area, 1);
    }

    [Fact]
    public void PicksRegionsBySamplePoint()
    {
        var ents = new List<SkEntity>();
        ents.AddRange(H.Rect(-10, -10, 10, 10));
        ents.AddRange(H.Circle(0, 0, 5));
        var p = Profiles.BuildProfiles(ents, new List<Vec2> { V(0, 0) });
        Assert.Single(p.Regions);
        H.CloseTo(Math.PI * 25, p.Regions[0].Outer.Area, 0);
        Assert.True(Profiles.InRegion(V(0, 0), p.Regions[0]));
    }

    public static IEnumerable<object[]> CrossingCases()
    {
        yield return new object[] { "two circles", H.Circle(0, 0, 10, "A"), new[] { V(12, 0), V(-12, 0), V(0, 12), V(0, -12), V(-8, 0), V(8, 0) }, 5.0, 10.0 };
        yield return new object[] { "a circle over a rectangle", H.Rect(-20, -10, 20, 10, "r"), new[] { V(20, 0), V(-20, 0), V(0, 10), V(0, -10) }, 5.0, 10.0 };
    }

    [Theory]
    [MemberData(nameof(CrossingCases))]
    public void TreatsContoursThatCrossTheSameWhereverTheyCross(string _, List<SkEntity> baseEnts, Vec2[] centres, double r, double _r)
    {
        foreach (var c in centres)
        {
            var ents = new List<SkEntity>(baseEnts);
            ents.AddRange(H.Circle(c.X, c.Y, r, "B"));
            var p = Profiles.BuildProfiles(ents);
            Assert.True(p.Crossing);
            // Never a hole crossing its outer boundary; each contour is a region of its own.
            Assert.Equal(2, p.Regions.Count);
            Assert.All(p.Regions, g => Assert.Empty(g.Holes));
        }
    }

    [Fact]
    public void KeepsHolesThatOnlyTouchTheirOutlineAndDoesNotCallThatCrossing()
    {
        var sets = new List<List<SkEntity>>();
        var a = new List<SkEntity>(); a.AddRange(H.Circle(0, 0, 1000, "A")); a.AddRange(H.Circle(999, 0, 1, "B")); sets.Add(a);
        var b = new List<SkEntity>(); b.AddRange(H.Rect(-20, -10, 20, 10, "r")); b.AddRange(H.Circle(0, 5, 5, "B")); sets.Add(b);
        foreach (var ents in sets)
        {
            var p = Profiles.BuildProfiles(ents);
            Assert.False(p.Crossing);
            Assert.Single(p.Regions);
            Assert.Single(p.Regions[0].Holes);
        }
        // Faces sharing an edge (a rectangle split by a line) do not cross either.
        var splitEnts = new List<SkEntity>();
        splitEnts.AddRange(H.Rect(0, 0, 10, 10, "s"));
        splitEnts.AddRange(new SkEntity[] { new SkPoint { Id = "m0", X = 5, Y = 0 }, new SkPoint { Id = "m1", X = 5, Y = 10 }, new SkLine { Id = "m", A = "m0", B = "m1" } });
        var split = Profiles.BuildProfiles(splitEnts);
        Assert.False(split.Crossing);
    }

    private static SkPoint P(string id, double x, double y) => new() { Id = id, X = x, Y = y };
    private static SkLine L(string id, string a, string b) => new() { Id = id, A = a, B = b };

    [Fact]
    public void ClosesAContourWhoseEndsLieOnAnotherCurve()
    {
        // A U standing on a longer line: its ends were pruned as open.
        var u = Profiles.BuildProfiles(new List<SkEntity>
        {
            P("a", 0, 0), P("b", 30, 0), L("base", "a", "b"),
            P("u1", 5, 0), P("u2", 5, 10), P("u3", 15, 10), P("u4", 15, 0),
            L("l1", "u1", "u2"), L("l2", "u2", "u3"), L("l3", "u3", "u4"),
        });
        Assert.Single(u.Regions);
        Assert.Equal(100, u.Regions[0].Outer.Area, 9);
        Assert.Equal(new[] { "base", "l1", "l2", "l3" }, u.Regions[0].Outer.Segs.Select(s => s.Src).OrderBy(s => s).ToArray());
        // The base's tails beyond the U stay open.
        Assert.Equal(2, u.OpenEnds.Count);
        // On an arc: a semicircle closed by a line longer than its chord.
        var d = Profiles.BuildProfiles(new List<SkEntity>
        {
            P("c", 0, 0), P("e0", 5, 0), P("e1", -5, 0), new SkArc { Id = "arc", C = "c", A = "e0", B = "e1" },
            P("l0", -10, 0), P("l1", 10, 0), L("chord", "l0", "l1"),
        });
        Assert.Single(d.Regions);
        H.CloseTo(Math.PI * 25 / 2, d.Regions[0].Outer.Area, 1);
        // A dangling line ending on an edge does not split the edge.
        var tailEnts = new List<SkEntity>();
        tailEnts.AddRange(H.Rect(0, 0, 20, 20, "t"));
        tailEnts.AddRange(new SkEntity[] { P("t1", 10, 0), P("t2", 10, -5), L("tl", "t1", "t2") });
        var tail = Profiles.BuildProfiles(tailEnts);
        Assert.Single(tail.Regions);
        Assert.Equal(4, tail.Regions[0].Outer.Segs.Count);
    }

    [Fact]
    public void CountsACurveDrawnTwiceOnce()
    {
        // Two rectangles sharing a side, and a rectangle drawn over itself.
        var cases = new List<(List<SkEntity> Ents, double[] Areas)>();
        var c1 = new List<SkEntity>(); c1.AddRange(H.Rect(0, 0, 10, 10)); c1.AddRange(H.Rect(10, 0, 20, 10));
        cases.Add((c1, new[] { 100.0, 100.0 }));
        var c2 = new List<SkEntity>(); c2.AddRange(H.Rect(0, 0, 10, 10)); c2.AddRange(H.Rect(0, 0, 10, 10));
        cases.Add((c2, new[] { 100.0 }));
        foreach (var (ents, areas) in cases)
        {
            var p = Profiles.BuildProfiles(ents);
            var found = p.Regions.Select(r => r.Outer.Area).OrderBy(a => a).ToArray();
            Assert.Equal(areas.Length, found.Length);
            for (var i = 0; i < areas.Length; i++) Assert.Equal(areas[i], found[i], 9);
            Assert.Empty(p.OpenEnds);
        }
    }

    [Fact]
    public void TellsLinesThatLieOverEachOtherInPartFromLinesThatOnlyMeet()
    {
        // A square in the corner of a larger one, untrimmed: no faces can be found.
        var corner = new List<SkEntity>(); corner.AddRange(H.Rect(0, 0, 20, 20)); corner.AddRange(H.Rect(0, 0, 5, 5));
        Assert.Empty(Profiles.BuildProfiles(corner).Regions);
        Assert.True(Profiles.HasOverlappingLines(corner));
        var two = new List<SkEntity>(); two.AddRange(H.Rect(0, 0, 10, 10)); two.AddRange(H.Rect(10, 0, 20, 10));
        Assert.True(Profiles.HasOverlappingLines(two));
        // End to end along one line, or crossing: no overlap.
        var noOverlap = new List<SkEntity>(); noOverlap.AddRange(H.Rect(0, 0, 10, 10));
        noOverlap.AddRange(H.Rect(10, 0, 20, 10, "x").Where(e => e.Id != "xl3"));
        Assert.False(Profiles.HasOverlappingLines(noOverlap));
        var cross = H.Polygon(new[] { (0.0, 0.0), (10, 0), (10, 10), (0, 10) });
        cross.AddRange(H.Polygon(new[] { (5.0, -5.0), (15, 5), (5, 15) }));
        Assert.False(Profiles.HasOverlappingLines(cross));
    }

    [Fact]
    public void TellsHolesThatMayTouchTheirOutlineOrEachOtherFromHolesWellInside()
    {
        bool Touch(List<SkEntity> ents) => Profiles.HolesMayTouch(Profiles.BuildProfiles(ents).Regions[0]);
        var a = new List<SkEntity>(); a.AddRange(H.Rect(0, 0, 20, 20)); a.AddRange(H.Circle(10, 3, 3));
        Assert.True(Touch(a));
        var b = new List<SkEntity>(); b.AddRange(H.Rect(-20, -10, 20, 10)); b.AddRange(H.Circle(-3, 0, 3)); b.AddRange(H.Circle(3, 0, 3));
        Assert.True(Touch(b));
        var c = new List<SkEntity>(); c.AddRange(H.Rect(0, 0, 20, 20)); c.AddRange(H.Circle(10, 10, 3)); c.AddRange(H.Circle(3, 3, 1));
        Assert.False(Touch(c));
        Assert.False(Touch(H.Rect(0, 0, 20, 20)));
    }

    [Fact]
    public void HandlesAClosedPolygonWithManySides()
    {
        var pts = Enumerable.Range(0, 12).Select(i => (Math.Cos(i / 12.0 * 2 * Math.PI) * 10, Math.Sin(i / 12.0 * 2 * Math.PI) * 10)).ToArray();
        var p = Profiles.BuildProfiles(H.Polygon(pts));
        Assert.Single(p.Regions);
        Assert.Equal(300, p.Regions[0].Outer.Area, 6);
    }

    private static List<SkEntity> SplineLoop(bool clockwise)
    {
        var ids = new List<string> { "a", "b", "c", "d", "a" };
        if (clockwise) ids.Reverse();
        return new List<SkEntity>
        {
            new SkPoint { Id = "a", X = -5, Y = -5 },
            new SkPoint { Id = "b", X = 5, Y = -5 },
            new SkPoint { Id = "c", X = 5, Y = 5 },
            new SkPoint { Id = "d", X = -5, Y = 5 },
            new SkSpline { Id = "s", Pts = ids },
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KeepsAnInnerCircleAsAHoleRegardlessOfSplineDirection(bool clockwise)
    {
        var ents = SplineLoop(clockwise);
        ents.AddRange(H.Circle(0, 0, 2));
        var p = Profiles.BuildProfiles(ents);
        Assert.Single(p.Regions);
        Assert.True(p.Regions[0].Outer.Area > 100);
        Assert.Single(p.Regions[0].Holes);
        Assert.False(Profiles.InRegion(V(0, 0), p.Regions[0]));
        Assert.True(Profiles.InRegion(V(3, 0), p.Regions[0]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KeepsASplineInsideARectangleAsAHole(bool clockwise)
    {
        var ents = new List<SkEntity>();
        ents.AddRange(H.Rect(-10, -10, 10, 10));
        ents.AddRange(SplineLoop(clockwise));
        var p = Profiles.BuildProfiles(ents);
        Assert.Single(p.Regions);
        Assert.Single(p.Regions[0].Holes);
        Assert.True(p.Regions[0].Holes[0].Area < -100);
        Assert.False(Profiles.InRegion(V(0, 0), p.Regions[0]));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.0)]
    [InlineData(1.1)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    [InlineData(5.0)]
    public void PreservesAClosedProfileTranslatedFarFromTheSketchOrigin(double side)
    {
        var p = Profiles.BuildProfiles(H.Rect(100_000_000, 100_000_000, 100_000_000 + side, 100_000_000 + side));
        Assert.Single(p.Regions);
        Assert.Equal(side * side, p.Regions[0].Outer.Area, 6);
    }

    [Fact]
    public void KeepsNestedMaterialAndHolesWhenTheEntireProfileIsTranslated()
    {
        foreach (var origin in new[] { 0.0, -100_000_000, 100_000_000 })
        {
            var ents = new List<SkEntity>();
            ents.AddRange(H.Rect(origin, origin, origin + 5, origin + 5));
            ents.AddRange(H.Rect(origin + 2, origin + 2, origin + 2.5, origin + 2.5));
            var p = Profiles.BuildProfiles(ents);
            Assert.Single(p.Regions);
            Assert.Single(p.Regions[0].Holes);
            Assert.Equal(24.75, Area(p.Regions[0]), 8);
        }
    }

    [Fact]
    public void PrunesALongCentreOutChainAttachedToAClosedProfile()
    {
        const int count = 6000;
        var entities = new List<SkEntity>(H.Rect(-2, -2, -1, -1, "box"));
        for (var i = 0; i <= count; i++) entities.Add(new SkPoint { Id = $"p{i}", X = i, Y = 0 });
        var order = Enumerable.Range(0, count).OrderBy(i => Math.Abs(i - count / 2.0)).ToList();
        foreach (var i in order) entities.Add(new SkLine { Id = $"l{i}", A = $"p{i}", B = $"p{i + 1}" });
        entities.Add(new SkLine { Id = "attachment", A = "boxp2", B = "p0" });
        var p = Profiles.BuildProfiles(entities);
        Assert.Single(p.Regions);
        Assert.Equal(1, p.Regions[0].Outer.Area);
        Assert.Equal(count + 1, p.OpenEnds.Count);
        Assert.Equal(count + 1, p.OpenEnds.Select(pt => $"{pt.X},{pt.Y}").Distinct().Count());
    }

    [Theory]
    [InlineData(0.5e-6)]
    [InlineData(5e-6)]
    public void WeldsOnlyEndpointsWithinToleranceAcrossSpatialCells(double gap)
    {
        var entities = new List<SkEntity>();
        // Enough unrelated vertices to exercise the spatial index. The whole
        // sketch remains under 100 mm wide, so its merge tolerance is 1e-6 mm.
        for (var i = 0; i < 40; i++)
        {
            entities.Add(new SkPoint { Id = $"a{i}", X = -50 + i, Y = -10 });
            entities.Add(new SkPoint { Id = $"b{i}", X = -50 + i, Y = -9 });
            entities.Add(new SkLine { Id = $"l{i}", A = $"a{i}", B = $"b{i}" });
        }
        entities.AddRange(H.Rect(-0.1e-6, 0, 2, 2, "box"));
        // Beyond the corner: a point on the bottom edge would close the box as a T junction.
        entities.Add(new SkPoint { Id = "close", X = -0.1e-6 - gap, Y = 0 });
        var closing = entities.OfType<SkLine>().Single(e => e.Id == "boxl3");
        closing.B = "close";
        var p = Profiles.BuildProfiles(entities);
        Assert.Equal(gap < 1e-6 ? 1 : 0, p.Regions.Count);
    }
}
