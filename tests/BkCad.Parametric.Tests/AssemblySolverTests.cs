// Ported from reference/everything/src/parametric/tests/assembly-solver.test.ts (AGPL-3.0-only).

using BkCad.Parametric.Assembly;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class AssemblySolverTests
{
    // A 10 mm cube centred on its origin: its six faces and a hole along y.
    private static PlaneGeo Face(Vec3 n) => new() { O = Vec.Scale(n, 5), N = n };
    private static readonly PlaneGeo TOP = Face(new Vec3(0, 1, 0)), BOTTOM = Face(new Vec3(0, -1, 0)), RIGHT = Face(new Vec3(1, 0, 0)), FRONT = Face(new Vec3(0, 0, 1)), BACK = Face(new Vec3(0, 0, -1));
    private static readonly AxisGeo HOLE = new() { P = Vec3.Zero, D = new Vec3(0, 1, 0), R = 2, Surface = "cylinder" };

    private static readonly Quat Tilted = Vec.QAxisAngle(Vec.Normalize(new Vec3(1, 2, 3)), 0.6);

    private static SolverBody Body(string id, bool @fixed, Vec3 p = default, Quat? q = null) =>
        new() { Id = id, Fixed = @fixed, Placement = new Placement { P = p, Q = q ?? Quat.Identity } };

    private static int n;

    private static SolverEntity E(string? body, Geo geo) => new(body, geo);

    private static SolverMate Mate(string type, SolverEntity a, SolverEntity b, bool aligned = false, double value = 0, bool flip = false, Placement? rel = null, SolverEntity? a2 = null, SolverEntity? b2 = null, bool? aligned2 = null, SolverLimit? limit = null, double? value2 = null, string? by = null, bool? reverse = null) => new()
    {
        Id = $"m{++n}", Type = type, A = a, B = b, Aligned = aligned, Value = value, Flip = flip, Rel = rel,
        A2 = a2, B2 = b2, Aligned2 = aligned2, Limit = limit, Value2 = value2, By = by, Reverse = reverse,
    };

    private static Geo World(IReadOnlyDictionary<string, Placement> pl, string id, Geo g) => AssemblySolver.PlaceGeo(g, pl[id]);

    [Fact]
    public void CoincidentPlanesPutTheFacesTogetherFacingEachOtherLeavingThreeDegreesOfFreedom()
    {
        var s = new MateSolver(new[] { Body("base", true), Body("blk", false, new Vec3(30, 40, -7), Tilted) }, new[] { Mate("coincident", E("base", TOP), E("blk", BOTTOM)) });
        var r = s.Analyze();
        Assert.Equal("under", r.Status);
        Assert.Equal(3, r.Dof);
        var bottom = (PlaneGeo)World(r.Placements, "blk", BOTTOM);
        H.CloseTo(5, bottom.O.Y, 6);
        H.CloseTo(1, Vec.Dot(bottom.N, new Vec3(0, -1, 0)), 8);
        Assert.Equal(0, r.Defined.Count);
    }

    [Fact]
    public void ThreePairsOfCoincidentFacesFullyDefineABlock()
    {
        var s = new MateSolver(new[] { Body("base", true), Body("blk", false, new Vec3(12, 9, 3), Tilted) }, new[]
        {
            Mate("coincident", E("base", TOP), E("blk", BOTTOM)),
            Mate("coincident", E("base", RIGHT), E("blk", RIGHT), aligned: true),
            Mate("coincident", E("base", FRONT), E("blk", FRONT), aligned: true),
        });
        var r = s.Analyze();
        Assert.Equal("full", r.Status);
        Assert.Equal(0, r.Dof);
        Assert.True(r.Defined.Contains("blk"));
        var p = r.Placements["blk"];
        H.CloseTo(0, p.P.X, 6);
        H.CloseTo(10, p.P.Y, 6);
        H.CloseTo(0, p.P.Z, 6);
    }

    [Fact]
    public void ReportsTheLaterOfTwoConflictingMatesAndKeepsTheFirst()
    {
        var s = new MateSolver(new[] { Body("base", true), Body("blk", false, new Vec3(0, 20, 0)) }, new[]
        {
            Mate("coincident", E("base", TOP), E("blk", BOTTOM)),
            Mate("distance", E("base", TOP), E("blk", BOTTOM), value: 5),
        });
        var r = s.Analyze();
        Assert.Equal("over", r.Status);
        Assert.Equal(new[] { s.Mates[1].Id }, r.Conflicts.ToArray());
        H.CloseTo(5, ((PlaneGeo)World(r.Placements, "blk", BOTTOM)).O.Y, 6);
    }

    [Fact]
    public void AMateThatCannotBeFormedIsAnErrorNotAConflict()
    {
        var s = new MateSolver(new[] { Body("base", true), Body("blk", false, new Vec3(0, 20, 0)) }, new[]
        {
            Mate("coincident", E("base", TOP), E("blk", BOTTOM)),
            Mate("coincident", E("blk", TOP), E("blk", BOTTOM)),
        });
        var r = s.Analyze();
        Assert.Equal("error", r.Status);
        Assert.Equal(0, r.Conflicts.Count);
        Assert.True(r.Invalid.ContainsKey(s.Mates[1].Id));
        Assert.Equal(3, r.Dof);
    }

    [Fact]
    public void CountsDegreesOfFreedomRightAtA0Or180AngleAndAtAZeroDistance()
    {
        foreach (var (value, aligned) in new[] { (0.0, true), (180.0, true), (0.0, false), (180.0, false) })
        {
            var r = new MateSolver(new[] { Body("base", true), Body("blk", false, new Vec3(12, 9, 3), Tilted) }, new[] { Mate("angle", E("base", TOP), E("blk", TOP), value: value, aligned: aligned) }).Analyze();
            Assert.Equal("under", r.Status);
            // As a parallel mate: two turns are fixed.
            Assert.Equal(4, r.Dof);
            var nn = ((PlaneGeo)World(r.Placements, "blk", TOP)).N;
            H.CloseTo((value == 0) == aligned ? 1 : -1, Vec.Dot(nn, new Vec3(0, 1, 0)), 8);
        }
        Assert.Equal(5, new MateSolver(new[] { Body("base", true), Body("blk", false, new Vec3(12, 9, 3), Tilted) }, new[] { Mate("angle", E("base", TOP), E("blk", TOP), value: 45, aligned: true) }).Analyze().Dof);
        // Circular edges at zero distance: centres together, three moves fixed.
        var rim = new AxisGeo { P = new Vec3(0, 5, 0), D = new Vec3(0, 1, 0), R = 2, Surface = "circle" };
        var z = new MateSolver(new[] { Body("base", true), Body("blk", false, new Vec3(12, 9, 3), Tilted) }, new[] { Mate("distance", E("base", rim), E("blk", rim), value: 0) }).Analyze();
        Assert.Equal(3, z.Dof);
        Assert.True(Vec.Len(Vec.Sub(((AxisGeo)World(z.Placements, "blk", rim)).P, new Vec3(0, 5, 0))) < 1e-6);
        // Parallel axes at zero distance: one line, sliding and turning left.
        var zl = new MateSolver(new[] { Body("base", true), Body("pin", false, new Vec3(5, 3, 2), Tilted) }, new[] { Mate("distance", E("base", HOLE), E("pin", new AxisGeo { P = HOLE.P, D = HOLE.D, R = HOLE.R, Surface = "cone" }), value: 0, aligned: true) }).Analyze();
        Assert.Equal(2, zl.Dof);
    }

    [Fact]
    public void DistanceKeepsParallelFacesApartByTheValueOnTheSideTheyStartOn()
    {
        var s = new MateSolver(new[] { Body("base", true), Body("blk", false, new Vec3(3, 40, 1), Vec.QAxisAngle(new Vec3(0, 0, 1), 0.2)) }, new[] { Mate("distance", E("base", TOP), E("blk", BOTTOM), value: 12) });
        var r = s.Solve();
        Assert.True(r.Ok);
        H.CloseTo(17, ((PlaneGeo)World(r.Placements, "blk", BOTTOM)).O.Y, 6);
        var flipped = new MateSolver(s.Bodies, new[] { Mate("distance", E("base", TOP), E("blk", BOTTOM), value: 12, flip: true) }).Solve();
        H.CloseTo(-7, ((PlaneGeo)World(flipped.Placements, "blk", BOTTOM)).O.Y, 6);
    }

    [Fact]
    public void ConcentricAlignsAxesAndLeavesSlidingAndTurningFree()
    {
        var pin = new AxisGeo { P = Vec3.Zero, D = new Vec3(0, 0, 1), R = 2, Surface = "cylinder" };
        var s = new MateSolver(new[] { Body("base", true), Body("pin", false, new Vec3(5, 3, 2), Tilted) }, new[] { Mate("concentric", E("base", HOLE), E("pin", pin), aligned: true) });
        var r = s.Analyze();
        Assert.Equal(2, r.Dof);
        var a = (AxisGeo)World(r.Placements, "pin", pin);
        H.CloseTo(1, Math.Abs(Vec.Dot(a.D, new Vec3(0, 1, 0))), 8);
        H.CloseTo(0, Vec.Len(Vec.Cross(a.P, new Vec3(0, 1, 0))), 6);
    }

    [Fact]
    public void ParallelPerpendicularAndAngleMatesSetDirections()
    {
        var start = Body("blk", false, new Vec3(20, 0, 0), Tilted);
        var par = new MateSolver(new[] { Body("base", true), start }, new[] { Mate("parallel", E("base", TOP), E("blk", TOP), aligned: true) }).Analyze();
        H.CloseTo(1, Vec.Dot(((PlaneGeo)World(par.Placements, "blk", TOP)).N, new Vec3(0, 1, 0)), 8);
        Assert.Equal(4, par.Dof);
        var perp = new MateSolver(new[] { Body("base", true), start }, new[] { Mate("perpendicular", E("base", TOP), E("blk", TOP)) }).Analyze();
        H.CloseTo(0, Vec.Dot(((PlaneGeo)World(perp.Placements, "blk", TOP)).N, new Vec3(0, 1, 0)), 8);
        Assert.Equal(5, perp.Dof);
        var ang = new MateSolver(new[] { Body("base", true), start }, new[] { Mate("angle", E("base", TOP), E("blk", TOP), value: 30, aligned: true) }).Solve();
        H.CloseTo(Math.Cos(Math.PI / 6), Vec.Dot(((PlaneGeo)World(ang.Placements, "blk", TOP)).N, new Vec3(0, 1, 0)), 8);
    }

    [Fact]
    public void TangentPutsACylinderAgainstAPlane()
    {
        var roller = new AxisGeo { P = Vec3.Zero, D = new Vec3(1, 0, 0), R = 4, Surface = "cylinder" };
        var s = new MateSolver(new[] { Body("base", true), Body("roll", false, new Vec3(0, 30, 0), Vec.QAxisAngle(new Vec3(0, 1, 0), 0.3)) }, new[] { Mate("tangent", E("base", TOP), E("roll", roller)) });
        var r = s.Solve();
        Assert.True(r.Ok);
        var a = (AxisGeo)World(r.Placements, "roll", roller);
        H.CloseTo(9, a.P.Y, 6);
        H.CloseTo(0, a.D.Y, 8);
    }

    [Fact]
    public void LockKeepsTwoComponentsWhereTheyWereRelativeToEachOther()
    {
        var a = Body("a", false, new Vec3(1, 2, 3), Tilted);
        var b = Body("b", false, new Vec3(10, 0, 0));
        var rel = AssemblySolver.RelativePlacement(a.Placement, b.Placement);
        var s = new MateSolver(new[] { Body("base", true), a, b }, new[]
        {
            Mate("coincident", E("base", TOP), E("a", BOTTOM)),
            Mate("lock", E("a", new BodyGeo()), E("b", new BodyGeo()), rel: rel),
        });
        var r = s.Analyze();
        Assert.Equal(3, r.Dof);
        var after = AssemblySolver.RelativePlacement(r.Placements["a"], r.Placements["b"]);
        Assert.True(Vec.Len(Vec.Sub(after.P, rel.P)) < 1e-6);
    }

    [Fact]
    public void MatesToAnAssemblyPlane()
    {
        var s = new MateSolver(new[] { Body("blk", false, new Vec3(4, 4, 4)) }, new[] { Mate("coincident", E(null, new PlaneGeo { O = Vec3.Zero, N = new Vec3(0, 0, 1) }), E("blk", BACK)) });
        var r = s.Solve();
        Assert.True(r.Ok);
        H.CloseTo(0, ((PlaneGeo)World(r.Placements, "blk", BACK)).O.Z, 6);
    }

    [Fact]
    public void TurnsAFaceThatFacesTheWrongWayForItsAlignment()
    {
        var s = new MateSolver(new[] { Body("base", true), Body("blk", false, new Vec3(0, 20, 0)) }, new[] { Mate("coincident", E("base", TOP), E("blk", TOP)) });
        var r = s.Solve();
        Assert.True(r.Ok);
        H.CloseTo(1, Vec.Dot(((PlaneGeo)World(r.Placements, "blk", TOP)).N, new Vec3(0, -1, 0)), 6);
    }

    [Fact]
    public void DraggingALidOnAHingeTurnsItAboutTheHinge()
    {
        // Base fixed; the lid's hinge axis (along z through its left edge) concentric with the base's pin.
        var pin = new AxisGeo { P = Vec3.Zero, D = new Vec3(0, 0, 1), R = 1, Surface = "cylinder" };
        var lidHinge = new AxisGeo { P = new Vec3(-20, 0, 0), D = new Vec3(0, 0, 1), R = 1, Surface = "cylinder" };
        var lidSide = new PlaneGeo { O = new Vec3(0, 0, 5), N = new Vec3(0, 0, 1) };
        var baseSide = new PlaneGeo { O = new Vec3(0, 0, 5), N = new Vec3(0, 0, 1) };
        var lid = Body("lid", false, new Vec3(20, 0, 0));
        var mates = new[] { Mate("concentric", E("base", pin), E("lid", lidHinge), aligned: true), Mate("coincident", E("base", baseSide), E("lid", lidSide), aligned: true) };
        var s = new MateSolver(new[] { Body("base", true), lid }, mates);
        Assert.Equal(1, s.Analyze().Dof);
        // Grab the lid's far end (40 mm from the hinge) and drag it straight up.
        var r = s.Solve(new SolveOptions { Drag = new MoveDragGoal { Body = "lid", Local = new Vec3(20, 0, 0), Target = new Vec3(20, 30, 0) } });
        Assert.True(r.Ok);
        var tip = AssemblySolver.ApplyPlacement(r.Placements["lid"], new Vec3(20, 0, 0));
        // Still 40 mm from the hinge, and turned up toward the cursor.
        H.CloseTo(40, Vec.Len(tip), 4);
        Assert.True(tip.Y > 20);
        var hinge = AssemblySolver.ApplyPlacement(r.Placements["lid"], new Vec3(-20, 0, 0));
        Assert.True(Vec.Len(hinge) < 1e-6);
    }

    [Fact]
    public void AFreeDragFollowsTheCursorFixedComponentsNeverMove()
    {
        var s = new MateSolver(new[] { Body("base", true), Body("blk", false) }, Array.Empty<SolverMate>());
        var r = s.Solve(new SolveOptions { Drag = new MoveDragGoal { Body = "blk", Local = Vec3.Zero, Target = new Vec3(5, 6, 7) } });
        var p = r.Placements["blk"].P;
        H.CloseTo(5, p.X, 3);
        H.CloseTo(6, p.Y, 3);
        var f = new MateSolver(new[] { Body("base", true) }, Array.Empty<SolverMate>()).Solve(new SolveOptions { Drag = new MoveDragGoal { Body = "base", Local = Vec3.Zero, Target = new Vec3(5, 6, 7) } });
        Assert.Equal(new Vec3(0, 0, 0), f.Placements["base"].P);
    }

    [Fact]
    public void ADragSlidesAComponentWithoutTurningItWhenItsMatesLetItSlide()
    {
        static double Turn(Quat q) => 2 * Math.Acos(Math.Min(1, Math.Abs(q.W)));
        // Free, grabbed off its centre: carried exactly, not turned.
        var free = new MateSolver(new[] { Body("base", true), new SolverBody { Id = "blk", Fixed = false, Placement = new Placement { P = new Vec3(40, 0, 0), Q = Quat.Identity }, Center = Vec3.Zero } }, Array.Empty<SolverMate>());
        var r = free.Solve(new SolveOptions { MaxIter = 25, Drag = new MoveDragGoal { Body = "blk", Local = new Vec3(5, 5, 5), Target = new Vec3(100, 80, -60) } });
        Assert.Equal(Quat.Identity, r.Placements["blk"].Q);
        var placed = AssemblySolver.ApplyPlacement(r.Placements["blk"], new Vec3(5, 5, 5));
        H.CloseTo(100, placed.X, 9);
        H.CloseTo(80, placed.Y, 9);
        H.CloseTo(-60, placed.Z, 9);
        // On a face (coincident), grabbed at a corner and dragged across in steps as the pointer
        // moves: it slides on the face to the cursor and barely turns (it turned 9° before).
        var onTop = Mate("coincident", E("base", TOP), E("blk", BOTTOM));
        var pl = new Placement { P = new Vec3(0, 10, 0), Q = Quat.Identity };
        for (var k = 1; k <= 10; k++)
        {
            var s = new MateSolver(new[] { Body("base", true), new SolverBody { Id = "blk", Fixed = false, Placement = pl, Center = Vec3.Zero } }, new[] { onTop });
            var res = s.Solve(new SolveOptions { MaxIter = 25, Drag = new MoveDragGoal { Body = "blk", Local = new Vec3(20, 5, 0), Target = new Vec3(0, 15, 8 * k) } });
            Assert.True(res.Ok);
            pl = res.Placements["blk"];
        }
        var tip = AssemblySolver.ApplyPlacement(pl, new Vec3(20, 5, 0));
        Assert.True(Math.Sqrt(tip.X * tip.X + (tip.Z - 80) * (tip.Z - 80)) < 1e-3);
        Assert.True(Turn(pl.Q) < 0.01);
    }

    [Fact]
    public void RotatingTowardAnOrientationRespectsMates()
    {
        var s = new MateSolver(new[] { Body("base", true), Body("blk", false, new Vec3(0, 10, 0)) }, new[] { Mate("coincident", E("base", TOP), E("blk", BOTTOM)) });
        var r = s.Solve(new SolveOptions { Drag = new RotateDragGoal { Body = "blk", Q = Vec.QAxisAngle(Vec.Normalize(new Vec3(1, 1, 0)), 0.5) } });
        Assert.True(r.Ok);
        // Only the turn about the face normal is allowed.
        H.CloseTo(1, Vec.Dot(Vec.QRotate(r.Placements["blk"].Q, new Vec3(0, -1, 0)), new Vec3(0, -1, 0)), 6);
    }

    [Fact]
    public void SuggestsTheMatesThatFitTwoEntitiesAndTakesSettingsFromWhereTheyAre()
    {
        Assert.Equal("concentric", AssemblySolver.FittingMates(HOLE, new AxisGeo { P = Vec3.Zero, D = new Vec3(0, 1, 0), R = 2, Surface = "cylinder" })[0]);
        Assert.Contains("coincident", AssemblySolver.FittingMates(TOP, BOTTOM));
        Assert.DoesNotContain("concentric", AssemblySolver.FittingMates(TOP, BOTTOM));
        Assert.Equal("tangent", AssemblySolver.FittingMates(TOP, new AxisGeo { P = Vec3.Zero, D = new Vec3(1, 0, 0), R = 3, Surface = "cylinder" })[0]);
        var st = AssemblySolver.InitialMateSettings("distance", TOP, AssemblySolver.PlaceGeo(BOTTOM, new Placement { P = new Vec3(0, 20, 0), Q = Quat.Identity }));
        H.CloseTo(10, st.Value, 9);
        Assert.False(st.Flip);
        Assert.False(st.Aligned);
    }

    [Fact]
    public void ComputesMatrixRank()
    {
        Assert.Equal(2, AssemblyLinalg.MatrixRank(new[] { new double[] { 1, 0, 0 }, new double[] { 0, 1, 0 }, new double[] { 1, 1, 0 } }, 3));
        Assert.Equal(1, AssemblyLinalg.MatrixRank(new[] { new double[] { 1, 2 }, new double[] { 2, 4 } }, 2));
        Assert.Equal(0, AssemblyLinalg.MatrixRank(Array.Empty<double[]>(), 3));
    }

    [Fact]
    public void TellsFullyDefinedComponentsFromThoseThatMoveWithAnUnderDefinedOne()
    {
        SolverMate[] Full(string a, string b) => new[]
        {
            Mate("coincident", E(a, TOP), E(b, BOTTOM)),
            Mate("coincident", E(a, RIGHT), E(b, RIGHT), aligned: true),
            Mate("coincident", E(a, FRONT), E(b, FRONT), aligned: true),
        };
        // c1 is fixed to the base; c3 is fixed to c2, which slides on c1; c4 turns on a pin.
        var bodies = new[] { Body("base", true), Body("c1", false, new Vec3(20, 3, 1), Tilted), Body("c2", false, new Vec3(40, 3, 1), Tilted), Body("c3", false, new Vec3(60, 3, 1), Tilted), Body("c4", false, new Vec3(80, 1, 1), Tilted) };
        var mates = Full("base", "c1")
            .Concat(new[] { Mate("coincident", E("c1", TOP), E("c2", BOTTOM)) })
            .Concat(Full("c2", "c3"))
            .Concat(new[] { Mate("concentric", E("base", HOLE), E("c4", HOLE), aligned: true), Mate("coincident", E("base", TOP), E("c4", BOTTOM)) })
            .ToList();
        var r = new MateSolver(bodies, mates).Analyze();
        Assert.Equal(new[] { "c1" }, r.Defined.ToArray());
        Assert.Equal(3 + 1, r.Dof);
    }

    [Fact]
    public void ADragSolvesOnlyTheMatesOfTheComponentsLinkedToTheDraggedOne()
    {
        var bodies = new[] { Body("base", true), Body("a", false), Body("b", false), Body("c", false), Body("d", false) };
        var ab = Mate("coincident", E("a", TOP), E("b", BOTTOM));
        var bc = Mate("coincident", E("b", TOP), E("c", BOTTOM));
        var baseA = Mate("coincident", E("base", TOP), E("a", BOTTOM));
        var baseD = Mate("coincident", E("base", TOP), E("d", BOTTOM));
        var planeC = Mate("coincident", E(null, FRONT), E("c", FRONT));
        var all = new[] { ab, bc, baseA, baseD, planeC };
        // The base and the assembly planes do not move, so they do not link a to d.
        Assert.Equal(new[] { ab, bc, baseA, planeC }.Select(m => m.Id).ToArray(), MateSolver.MatesMoving("a", bodies, all).Select(m => m.Id).ToArray());
        Assert.Equal(new[] { baseD.Id }, MateSolver.MatesMoving("d", bodies, all).Select(m => m.Id).ToArray());
        // A fixed component in a chain does not link either.
        var fixedB = bodies.Select(x => x.Id == "b" ? new SolverBody { Id = x.Id, Fixed = true, Placement = x.Placement, Center = x.Center } : x).ToList();
        Assert.Equal(new[] { ab, baseA }.Select(m => m.Id).ToArray(), MateSolver.MatesMoving("a", fixedB, all).Select(m => m.Id).ToArray());
    }

    [Fact]
    public void AnalysesHundredsOfComponentsMostOfThemFreeGroupByGroup()
    {
        var bodies = new List<SolverBody> { Body("base", true) };
        var mates = new List<SolverMate>();
        for (var i = 0; i < 400; i++) bodies.Add(Body($"c{i}", false, new Vec3(i * 13, 0, 0)));
        // c0 on the base fully, c1 slides on c0; the other 398 are free.
        mates.Add(Mate("coincident", E("base", TOP), E("c0", BOTTOM)));
        mates.Add(Mate("coincident", E("base", RIGHT), E("c0", RIGHT), aligned: true));
        mates.Add(Mate("coincident", E("base", FRONT), E("c0", FRONT), aligned: true));
        mates.Add(Mate("coincident", E("c0", TOP), E("c1", BOTTOM)));
        var r = new MateSolver(bodies, mates).Analyze(new SolveOptions { Scale = 5000 });
        Assert.Equal(398 * 6 + 3, r.Dof);
        Assert.Equal(new[] { "c0" }, r.Defined.ToArray());
    }

    [Fact]
    public void AnalysesAnAssemblyOfFiftyComponents()
    {
        var bodies = new List<SolverBody> { Body("c0", true) };
        var mates = new List<SolverMate>();
        for (var i = 1; i < 50; i++)
        {
            bodies.Add(Body($"c{i}", false, new Vec3(i * 13 + 1, i * 3, 2), Tilted));
            mates.Add(Mate("coincident", E($"c{i - 1}", TOP), E($"c{i}", BOTTOM)));
            mates.Add(Mate("coincident", E($"c{i - 1}", RIGHT), E($"c{i}", RIGHT), aligned: true));
            if (i % 10 != 0) mates.Add(Mate("coincident", E($"c{i - 1}", FRONT), E($"c{i}", FRONT), aligned: true));
        }
        var r = new MateSolver(bodies, mates).Analyze(new SolveOptions { Scale = 500 });
        Assert.Equal("under", r.Status);
        Assert.Equal(4, r.Dof);
        // Every tenth component slides, and those after it with it.
        Assert.Equal(bodies.Skip(1).Take(9).Select(b => b.Id).ToArray(), r.Defined.ToArray());
    }
}
