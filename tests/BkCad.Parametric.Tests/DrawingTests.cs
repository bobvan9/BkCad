// Ported from reference/everything/src/parametric/tests/kernel.test.ts and drawing-kernel.test.ts (AGPL-3.0-only).
// Hidden-line projection and section views of drawings.

using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class DrawingTests
{
    private static BuildRequest Req(params Feature[] features) => new()
    {
        Features = features.ToList(),
        UpTo = features.Length,
        Blobs = new(),
        Quality = 0,
    };

    [Fact]
    public void ProjectsDrawingViewsWithVisibleAndHiddenLines()
    {
        var b = new ModelBuilder();
        // 40 x 20 plate, 10 thick, with a hole through it.
        var ents = new List<SkEntity>();
        ents.AddRange(H.Rect(0, 0, 40, 20));
        ents.AddRange(H.Circle(20, 10, 4));
        b.Build(Req(H.Sketch("S1", ents), H.Extrude("E1", "S1", 10)));
        var views = b.Project(new List<ProjectionRequest>
        {
            new() { Id = "front", Dir = new Vec3(0, 0, 1), X = new Vec3(1, 0, 0) },
            new() { Id = "top", Dir = new Vec3(0, 1, 0), X = new Vec3(1, 0, 0) },
        });
        var front = views[0];
        var top = views[1];
        H.CloseTo(40, front.Bounds![2] - front.Bounds[0], 3);
        H.CloseTo(20, front.Bounds[3] - front.Bounds[1], 3);
        Assert.True(front.Visible.Count > 0);
        // From the top the hole is hidden: two hidden lines.
        H.CloseTo(10, top.Bounds![3] - top.Bounds[1], 3);
        Assert.True(top.Hidden.Count > 0);
        // A view drawn without hidden lines is projected without them.
        var bare = b.Project(new List<ProjectionRequest>
        {
            new() { Id = "top", Dir = new Vec3(0, 1, 0), X = new Vec3(1, 0, 0), Hidden = false },
        })[0];
        Assert.Empty(bare.Hidden);
        Assert.Equal(top.Visible, bare.Visible);
    }

    [Fact]
    public void ProjectsViewsWithoutHiddenLinesOfABallWithArcsDrawnExactly()
    {
        var b = new ModelBuilder();
        // A half disc revolved about its straight side: a ball of radius 10.
        var half = new List<SkEntity>
        {
            new SkPoint { Id = "c", X = 0, Y = 0 }, new SkPoint { Id = "a", X = 0, Y = -10 }, new SkPoint { Id = "b", X = 0, Y = 10 },
            new SkArc { Id = "arc", C = "c", A = "a", B = "b" }, new SkLine { Id = "ab", A = "b", B = "a" },
            new SkPoint { Id = "p1", X = 0, Y = -20 }, new SkPoint { Id = "p2", X = 0, Y = 20 }, new SkLine { Id = "ax", A = "p1", B = "p2", Construction = true },
        };
        Assert.All(b.Build(Req(H.Sketch("S1", half), H.Revolve("R1", "S1"))).Status, s => Assert.True(s.Ok));
        // Every view failed when one had no hidden lines at all.
        var views = b.Project(new List<ProjectionRequest>
        {
            new() { Id = "front", Dir = new Vec3(0, 0, 1), X = new Vec3(1, 0, 0) },
            new() { Id = "iso", Dir = Vec.Normalize(new Vec3(1, 1, 1)), X = Vec.Normalize(new Vec3(1, 0, -1)) },
        });
        foreach (var v in views)
        {
            Assert.Empty(v.Hidden);
            Assert.Matches("A10 10 ", string.Concat(v.Visible));
            for (var i = 0; i < 4; i++) H.CloseTo(i < 2 ? -10 : 10, v.Bounds![i], 6);
        }
    }

    [Fact]
    public void DrawsTheWholeOutlineOfARingInEveryViewAlsoWhereItRunsAlongTheSeam()
    {
        var b = new ModelBuilder();
        // A ring: a circle of radius 5, 20 from the Y axis, revolved about it. Its seam (where the circle
        // was) lies along the outline seen from the front and back, which lost its right (left) half.
        var ring = new List<SkEntity>
        {
            new SkPoint { Id = "c", X = 20, Y = 0 }, new SkCircle { Id = "cc", C = "c", R = 5 },
            new SkPoint { Id = "p1", X = 0, Y = -10 }, new SkPoint { Id = "p2", X = 0, Y = 10 }, new SkLine { Id = "ax", A = "p1", B = "p2", Construction = true },
        };
        Assert.All(b.Build(Req(H.Sketch("S1", ring), H.Revolve("R1", "S1"))).Status, s => Assert.True(s.Ok));
        double[] side = { -25, -5, 25, 5 };
        double[] plan = { -25, -25, 25, 25 };
        var views = new (string Id, Vec3 Dir, Vec3 X, double[] Want)[]
        {
            ("front", new Vec3(0, 0, 1), new Vec3(1, 0, 0), side),
            ("back", new Vec3(0, 0, -1), new Vec3(-1, 0, 0), side),
            ("right", new Vec3(1, 0, 0), new Vec3(0, 0, -1), side),
            ("left", new Vec3(-1, 0, 0), new Vec3(0, 0, 1), side),
            ("top", new Vec3(0, 1, 0), new Vec3(1, 0, 0), plan),
            ("bottom", new Vec3(0, -1, 0), new Vec3(1, 0, 0), plan),
        };
        foreach (var (id, dir, x, want) in views)
        {
            var v = b.Project(new List<ProjectionRequest> { new() { Id = id, Dir = dir, X = x } })[0];
            for (var i = 0; i < 4; i++)
                Assert.True(Math.Abs(v.Bounds![i] - want[i]) < 1e-6, $"{id} bound {i}");
        }
    }

    private static BuildRequest PlateReq()
    {
        var ents = new List<SkEntity>();
        ents.AddRange(H.Rect(-20, -10, 20, 10));
        ents.AddRange(H.Circle(0, 0, 5));
        return Req(H.Sketch("S1", ents), H.Extrude("E1", "S1", 6));
    }

    [Fact]
    public void CutsAHoledPlateThroughTheHoleInASectionView()
    {
        var b = new ModelBuilder();
        b.Build(PlateReq());
        // Horizontal cut through the hole's centre: the half y <= 0 is kept, seen from above.
        var sec = b.Project(new List<ProjectionRequest>
        {
            new()
            {
                Id = "v2", Dir = new Vec3(0, 1, 0), X = new Vec3(1, 0, 0),
                Section = new ProjectionSection { P = new Vec3(0, 0, 0), N = new Vec3(0, -1, 0) },
            },
        })[0];
        // Cut faces: rectangles either side of the hole, in the view's coordinates.
        Assert.True(sec.Cut!.Count >= 8);
        var xs = sec.Cut!.SelectMany(pl => pl.Where((_, i) => i % 2 == 0)).ToList();
        H.CloseTo(-20, xs.Min(), 6);
        H.CloseTo(20, xs.Max(), 6);
        // No outline crosses the hole.
        foreach (var pl in sec.Cut!)
        {
            for (var i = 0; i + 3 < pl.Length; i += 2)
            {
                var x1 = pl[i];
                var x2 = pl[i + 2];
                Assert.True(Math.Min(x1, x2) >= 5 - 1e-6 || Math.Max(x1, x2) <= -5 + 1e-6);
            }
        }
        // The section's projection is half the plate seen from above: 40 wide, 6 deep.
        H.CloseTo(40, sec.Bounds![2] - sec.Bounds[0], 4);
        H.CloseTo(6, sec.Bounds[3] - sec.Bounds[1], 4);
    }

    [Fact]
    public void CutsAVerticalSectionThroughTheHoleAcrossTheThickness()
    {
        var b = new ModelBuilder();
        b.Build(PlateReq());
        // Vertical line through the hole, its normal pointing right; seen from the right.
        var sec = b.Project(new List<ProjectionRequest>
        {
            new()
            {
                Id = "v2", Dir = new Vec3(1, 0, 0), X = new Vec3(0, 0, -1),
                Section = new ProjectionSection { P = new Vec3(0, 0, 0), N = new Vec3(1, 0, 0) },
            },
        })[0];
        var ys = sec.Cut!.SelectMany(pl => pl.Where((_, i) => i % 2 == 1)).ToList();
        H.CloseTo(-10, ys.Min(), 6);
        H.CloseTo(10, ys.Max(), 6);
    }

    [Fact]
    public void ASectionThatMissesThePartIsEmptyNotAnError()
    {
        var b = new ModelBuilder();
        b.Build(PlateReq());
        var res = b.Project(new List<ProjectionRequest>
        {
            new()
            {
                Id = "s", Dir = new Vec3(0, 1, 0), X = new Vec3(1, 0, 0),
                Section = new ProjectionSection { P = new Vec3(0, 50, 0), N = new Vec3(0, 1, 0) },
            },
        })[0];
        Assert.Null(res.Bounds);
        Assert.Empty(res.Cut!);
    }
}
