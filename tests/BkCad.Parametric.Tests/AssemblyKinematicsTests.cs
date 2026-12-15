// Ported from reference/everything/src/parametric/tests/assembly-kinematics.test.ts (AGPL-3.0-only).

using BkCad.Parametric.Assembly;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class AssemblyKinematicsTests
{
    private static readonly Vec3 Z = new(0, 0, 1), Y3 = new(0, 1, 0), X3 = new(1, 0, 0);

    private static PlaneGeo Plane(Vec3 o, Vec3 n) => new() { O = o, N = n };
    private static AxisGeo Axis(Vec3 p, Vec3? d = null, double r = 2) => new() { P = p, D = d ?? Z, R = r, Surface = "cylinder" };
    private static LineGeo Line(Vec3 p, Vec3 d) => new() { P = p, D = d };
    private static SolverBody Body(string id, bool @fixed, Vec3? p = null, Quat? q = null) => new() { Id = id, Fixed = @fixed, Placement = new Placement { P = p ?? Vec3.Zero, Q = q ?? Quat.Identity }, Center = Vec3.Zero };
    private static SolverEntity E(string? body, Geo geo) => new(body, geo);

    private static int n;

    private static SolverMate Mate(string type, SolverEntity a, SolverEntity b, bool aligned = true, double value = 0, bool flip = false, Placement? rel = null, SolverEntity? a2 = null, SolverEntity? b2 = null, bool? aligned2 = null, SolverLimit? limit = null, double? value2 = null, string? by = null, bool? reverse = null, string? id = null) => new()
    {
        Id = id ?? $"m{++n}", Type = type, A = a, B = b, Aligned = aligned, Value = value, Flip = flip, Rel = rel,
        A2 = a2, B2 = b2, Aligned2 = aligned2, Limit = limit, Value2 = value2, By = by, Reverse = reverse,
    };

    private static SolverMate Edit(SolverMate x, string? id = null, double? value = null, double? value2 = null, SolverLimit? limit = null, SolverEntity? a = null, SolverEntity? b = null, SolverEntity? a2 = null, SolverEntity? b2 = null, bool? reverse = null) => new()
    {
        Id = id ?? x.Id, Type = x.Type, A = a ?? x.A, B = b ?? x.B, Aligned = x.Aligned, Value = value ?? x.Value, Flip = x.Flip, Rel = x.Rel,
        A2 = a2 ?? x.A2, B2 = b2 ?? x.B2, Aligned2 = x.Aligned2, Limit = limit ?? x.Limit, Value2 = value2 ?? x.Value2, By = x.By, Reverse = reverse ?? x.Reverse,
    };

    /// <summary>A hinge between a's axis at pa and b's at pb (both along z), their z = 0 faces touching.</summary>
    private static SolverMate Hinge(string a, Vec3 pa, string b, Vec3 pb, Placement? rel = null, SolverLimit? limit = null) =>
        Mate("hinge", E(a, Axis(pa)), E(b, Axis(pb)), rel: rel, a2: E(a, Plane(Vec3.Zero, Z)), b2: E(b, Plane(Vec3.Zero, new Vec3(0, 0, -1))), aligned2: false, limit: limit);

    private static double Deg(double r) => (r * 180) / Math.PI;

    private static double AngleZ(Quat q)
    {
        var r = Vec.QRotate(q, new Vec3(1, 0, 0));
        return Math.Atan2(r.Y, r.X);
    }

    private static MotorInput Rotary(string bodyId, Geo entity, double speed, Func<double, double>? at = null) => new()
    {
        Id = "motor", Name = "RotaryMotor1", Kind = "rotary", Body = bodyId, Entity = new SolverEntity(bodyId, entity),
        At = at ?? Motion.ProfileOf("rotary", new ProfileValues { Profile = "constant", Speed = speed }, 1),
    };

    private static double JsRound(double x) => Math.Floor(x + 0.5);

    private static readonly Placement At0 = new() { P = Vec3.Zero, Q = Quat.Identity };

    // ---- limit mates ----

    private static readonly PlaneGeo TOP = Plane(new Vec3(0, 5, 0), new Vec3(0, 1, 0)), BOTTOM = Plane(new Vec3(0, -5, 0), new Vec3(0, -1, 0));

    private static MateSolver BlockOnSlide(SolverLimit limit, double y = 40)
    {
        var bodies = new[] { Body("base", true), Body("blk", false, new Vec3(3, y, 1)) };
        // Kept upright and sliding along y only (two faces), with the distance between the limits.
        var mates = new[]
        {
            Mate("coincident", E("base", Plane(new Vec3(5, 0, 0), new Vec3(1, 0, 0))), E("blk", Plane(new Vec3(5, 0, 0), new Vec3(1, 0, 0)))),
            Mate("coincident", E("base", Plane(new Vec3(0, 0, 5), Z)), E("blk", Plane(new Vec3(0, 0, 5), Z))),
            Mate("distance", E("base", TOP), E("blk", BOTTOM), aligned: false, limit: limit, value: 10),
        };
        return new MateSolver(bodies, mates);
    }

    private static double Gap(IReadOnlyDictionary<string, Placement> pl) => ((PlaneGeo)AssemblySolver.PlaceGeo(BOTTOM, pl["blk"])).O.Y - 5;

    [Fact]
    public void ADistanceLimitLetsTheComponentMoveBetweenItsValuesAndStopsADragAtThem()
    {
        var s = BlockOnSlide(new SolverLimit(5, 20));
        var r = s.Analyze();
        // Moved in to the largest distance, still free to slide: one degree of freedom.
        H.CloseTo(20, Gap(r.Placements), 4);
        Assert.Equal("under", r.Status);
        Assert.Equal(1, r.Dof);
        Assert.Equal(0, r.Defined.Count);
        // Inside the range it stays where it is put.
        var inside = BlockOnSlide(new SolverLimit(5, 20), 22).Solve();
        H.CloseTo(12, Gap(inside.Placements), 9);
        // Dragged far down, it stops at the smallest distance.
        var down = s.Solve(new SolveOptions { Drag = new MoveDragGoal { Body = "blk", Local = Vec3.Zero, Target = new Vec3(0, -100, 0) } }, s.Mates, r.Placements);
        Assert.True(down.Ok);
        H.CloseTo(5, Gap(down.Placements), 4);
        var up = s.Solve(new SolveOptions { Drag = new MoveDragGoal { Body = "blk", Local = Vec3.Zero, Target = new Vec3(0, 300, 0) } }, s.Mates, r.Placements);
        H.CloseTo(20, Gap(up.Placements), 4);
    }

    [Fact]
    public void ALimitThatCannotBeMetWithTheOtherMatesConflictsOneUpsideDownIsAMateError()
    {
        var @base = BlockOnSlide(new SolverLimit(5, 20));
        var over = new MateSolver(@base.Bodies, @base.Mates.Concat(new[] { Mate("distance", E("base", TOP), E("blk", BOTTOM), aligned: false, value: 30) }).ToList()).Analyze();
        Assert.Equal("over", over.Status);
        Assert.Equal(1, over.Conflicts.Count);
        var bad = BlockOnSlide(new SolverLimit(20, 5)).Analyze();
        Assert.Equal("error", bad.Status);
        Assert.Matches("smallest", bad.Invalid.Values.First());
    }

    [Fact]
    public void ALimitWhoseSmallestAndLargestValuesAreEqualHoldsTheComponentThere()
    {
        var r = BlockOnSlide(new SolverLimit(12, 12)).Analyze();
        Assert.Equal("full", r.Status);
        Assert.Equal(0, r.Dof);
        Assert.True(r.Defined.Contains("blk"));
        H.CloseTo(12, Gap(r.Placements), 6);
        var start = new Placement { P = Vec3.Zero, Q = Quat.Identity };
        var held = new MateSolver(new[] { Body("base", true), Body("lid", false) }, new[]
        {
            Mate("hinge", E("base", Axis(Vec3.Zero)), E("lid", Axis(Vec3.Zero)), a2: E("base", Plane(Vec3.Zero, Z)), b2: E("lid", Plane(Vec3.Zero, new Vec3(0, 0, -1))), aligned2: false, rel: start, limit: new SolverLimit(20, 20)),
        }).Analyze();
        Assert.Equal(0, held.Dof);
        H.CloseTo(20, Deg(AngleZ(held.Placements["lid"].Q)), 4);
    }

    [Fact]
    public void AnAngleLimitStopsALidTurningOnItsHinge()
    {
        var lidTop = Plane(new Vec3(20, 1, 0), new Vec3(0, 1, 0));
        var mates = new[]
        {
            Mate("concentric", E("base", Axis(Vec3.Zero)), E("lid", Axis(Vec3.Zero))),
            Mate("coincident", E("base", Plane(Vec3.Zero, Z)), E("lid", Plane(Vec3.Zero, Z))),
            Mate("angle", E("base", Plane(Vec3.Zero, new Vec3(0, 1, 0))), E("lid", lidTop), limit: new SolverLimit(0, 60), value: 0),
        };
        var s = new MateSolver(new[] { Body("base", true), Body("lid", false) }, mates);
        var r = s.Analyze();
        Assert.Equal(1, r.Dof);
        // Dragging the lid's end straight up: it turns until 60°, then stops.
        var pl = r.Placements;
        for (var k = 1; k <= 8; k++)
            pl = s.Solve(new SolveOptions { Drag = new MoveDragGoal { Body = "lid", Local = new Vec3(40, 0, 0), Target = new Vec3(0, 10 * k, 0) } }, s.Mates, pl).Placements;
        H.CloseTo(60, Deg(AngleZ(pl["lid"].Q)), 3);
    }

    // ---- mechanical mates ----

    [Fact]
    public void AHingeIsConcentricAndCoincidentInOneWithAngleLimitsFromWhereItWasAdded()
    {
        var lid = Body("lid", false, new Vec3(5, 3, 7), Vec.QAxisAngle(Vec.Normalize(new Vec3(1, 2, 0)), 0.3));
        var free = new MateSolver(new[] { Body("base", true), lid }, new[] { Hinge("base", Vec3.Zero, "lid", Vec3.Zero) }).Analyze();
        Assert.Equal(1, free.Dof);
        var p = free.Placements["lid"];
        Assert.True(Vec.Len(AssemblySolver.ApplyPlacement(p, Vec3.Zero)) < 1e-6);
        H.CloseTo(1, Vec.Dot(Vec.QRotate(p.Q, Z), Z), 8);
        // With limits of -30° to 45° measured from the lid where it is now.
        var start = new Placement { P = Vec3.Zero, Q = Quat.Identity };
        var limited = Hinge("base", Vec3.Zero, "lid", Vec3.Zero, rel: AssemblySolver.RelativePlacement(start, start), limit: new SolverLimit(-30, 45));
        var s = new MateSolver(new[] { Body("base", true), Body("lid", false) }, new[] { limited });
        Assert.Equal(1, s.Analyze().Dof);
        var pl = new Dictionary<string, Placement> { ["base"] = start, ["lid"] = start };
        for (var k = 1; k <= 12; k++)
            pl = s.Solve(new SolveOptions { Drag = new RotateDragGoal { Body = "lid", Q = Vec.QAxisAngle(Z, (k * 10 * Math.PI) / 180) } }, s.Mates, pl).Placements;
        H.CloseTo(45, Deg(AngleZ(pl["lid"].Q)), 3);
        H.CloseTo(45, AssemblySolver.MateMeasure(limited, pl)!.Value.Value, 3);
        for (var k = 1; k <= 12; k++)
            pl = s.Solve(new SolveOptions { Drag = new RotateDragGoal { Body = "lid", Q = Vec.QAxisAngle(Z, ((45 - k * 10) * Math.PI) / 180) } }, s.Mates, pl).Placements;
        H.CloseTo(-30, Deg(AngleZ(pl["lid"].Q)), 3);
        // Faces on the wrong components are refused.
        var crossed = Edit(limited, a2: limited.B2, b2: limited.A2);
        Assert.Matches("component of the round entity", new MateSolver(new[] { Body("base", true), Body("lid", false) }, new[] { crossed }).Analyze().Invalid[crossed.Id]);
    }

    [Fact]
    public void HingeLimitsPast180DegreesStopAtTheirEndsNotAt180()
    {
        var start = new Placement { P = Vec3.Zero, Q = Quat.Identity };
        var door = Hinge("base", Vec3.Zero, "lid", Vec3.Zero, rel: AssemblySolver.RelativePlacement(start, start), limit: new SolverLimit(0, 270));
        var bodies = new[] { Body("base", true), Body("lid", false) };
        MotionResult Run(double speed) => Motion.ComputeMotion(new MotionSetup
        {
            Bodies = bodies, Mates = new[] { door },
            Motors = new[] { new MotorInput { Id = "mo", Name = "RotaryMotor1", Kind = "rotary", On = door, At = Motion.ProfileOf("rotary", new ProfileValues { Profile = "constant", Speed = speed }, 4) } },
            Duration = 4, Fps = 10, Scale = 100,
        });
        var open = Run(90);
        Assert.Equal("limit", open.Stop?.Kind);
        H.CloseTo(3.1, open.Stop!.Time, 6);
        H.CloseTo(270, Motion.DegreesAbout(Motion.TurnPath(open, "lid"), Z)[^1], 4);
        H.CloseTo(270, Motion.MateSeries(open, door)!.Value.Values[^1], 4);
        // Kept at one angle, it cannot turn: the study stops at that limit.
        var shut0 = Edit(door, limit: new SolverLimit(0, 0));
        var stuck = Motion.ComputeMotion(new MotionSetup
        {
            Bodies = bodies, Mates = new[] { shut0 },
            Motors = new[] { new MotorInput { Id = "mo", Name = "RotaryMotor1", Kind = "rotary", On = shut0, At = Motion.ProfileOf("rotary", new ProfileValues { Profile = "constant", Speed = 90 }, 4) } },
            Duration = 4, Fps = 10, Scale = 100,
        });
        Assert.Equal("limit", stuck.Stop?.Kind);
        Assert.Equal(door.Id, stuck.Stop?.Mate);
        // The other way it is at its end already.
        var shut = Run(-90);
        Assert.Equal("limit", shut.Stop?.Kind);
        Assert.Single(shut.Frames);
        // Dragged round past 180°, it stops at 270°.
        var s = new MateSolver(bodies, new[] { door });
        var pl = new Dictionary<string, Placement> { ["base"] = start, ["lid"] = start };
        for (var k = 1; k <= 32; k++)
            pl = s.Solve(new SolveOptions { Drag = new RotateDragGoal { Body = "lid", Q = Vec.QAxisAngle(Z, (k * 10 * Math.PI) / 180) } }, s.Mates, pl).Placements;
        H.CloseTo(-90, AssemblySolver.MateMeasure(door, pl)!.Value.Value, 3);
    }

    /// <summary>Two gears on hinges, 30 mm apart: A (pitch Ø20) at the origin, B (Ø40) beside it.</summary>
    private static MateSolver Gears(bool? reverse = null)
    {
        var bodies = new[] { Body("g", true), Body("A", false), Body("B", false, new Vec3(30, 0, 0)) };
        var mates = new[]
        {
            Hinge("g", Vec3.Zero, "A", Vec3.Zero),
            Hinge("g", new Vec3(30, 0, 0), "B", Vec3.Zero),
            Mate("gear", E("A", Axis(Vec3.Zero)), E("B", Axis(Vec3.Zero, new Vec3(0, 0, -1))), value: 20, value2: 40, reverse: reverse),
        };
        return new MateSolver(bodies, mates);
    }

    [Fact]
    public void AGearMateCouplesTwoTurnsByTheRatioTheOtherWayRoundPast180()
    {
        var s = Gears();
        var r = s.Analyze();
        Assert.Equal("under", r.Status);
        Assert.Equal(1, r.Dof);
        // Turning A by 30° steps to 390° (dragged round): B turns half as far the other way, also past 180°.
        var pl = r.Placements;
        var a = 0.0; var b = 0.0;
        for (var k = 1; k <= 13; k++)
        {
            var next = s.Solve(new SolveOptions { Drag = new RotateDragGoal { Body = "A", Q = Vec.QAxisAngle(Z, (k * 30 * Math.PI) / 180) } }, s.Mates, pl);
            Assert.True(next.Ok);
            a += AssemblySolver.TurnAbout(next.Placements["A"].Q, pl["A"].Q, Z);
            b += AssemblySolver.TurnAbout(next.Placements["B"].Q, pl["B"].Q, Z);
            pl = next.Placements;
        }
        H.CloseTo(390, Deg(a), 2);
        H.CloseTo(-195, Deg(b), 2);
        // B's orientation is that turn, not one wrapped to ±180°.
        H.CloseTo(1, Vec.Dot(Vec.QRotate(pl["B"].Q, new Vec3(1, 0, 0)), new Vec3(Math.Cos(b), Math.Sin(b), 0)), 6);
        // Reversed (an internal gear): the same way round.
        var rev = Gears(reverse: true);
        var turned = rev.Solve(new SolveOptions { Drag = new RotateDragGoal { Body = "A", Q = Vec.QAxisAngle(Z, 0.5) } }, rev.Mates);
        H.CloseTo(0.25, AssemblySolver.TurnAbout(turned.Placements["B"].Q, Quat.Identity, Z), 5);
    }

    [Fact]
    public void AGearMateContradictingTheMatesBeforeItIsOverDefinedARepeatedOrConsistentOneIsNot()
    {
        var s = Gears();
        var h1 = s.Mates[0]; var h2 = s.Mates[1]; var g1 = s.Mates[2];
        var other = Edit(g1, id: "g2", value2: 60);
        var r = new MateSolver(s.Bodies, new[] { h1, h2, g1, other }).Analyze();
        Assert.Equal("over", r.Status);
        Assert.Equal(new[] { "g2" }, r.Conflicts.ToArray());
        Assert.Equal(1, r.Dof);
        Assert.Equal("under", new MateSolver(s.Bodies, new[] { h1, h2, g1, Edit(g1, id: "g3") }).Analyze().Status);
        // Three external gears in a ring cannot turn; with an internal one (reversed) they can.
        var C = Body("C", false, new Vec3(15, 26, 0));
        SolverMate[] Ring(bool reverse) => new[]
        {
            h1, h2, Hinge("g", new Vec3(15, 26, 0), "C", Vec3.Zero), Edit(g1, value2: 20),
            Mate("gear", E("B", Axis(Vec3.Zero)), E("C", Axis(Vec3.Zero)), value: 20, value2: 20),
            Mate("gear", E("C", Axis(Vec3.Zero)), E("A", Axis(Vec3.Zero)), value: 20, value2: 20, reverse: reverse, id: "last"),
        };
        var bodies = new List<SolverBody>(s.Bodies) { C };
        var odd = new MateSolver(bodies, Ring(false)).Analyze();
        Assert.Equal(new[] { "last" }, odd.Conflicts.ToArray());
        var even = new MateSolver(bodies, Ring(true)).Analyze();
        Assert.Equal("under", even.Status);
        Assert.Equal(1, even.Dof);
        // A gear meshing with a fixed one just holds it.
        var held = new MateSolver(s.Bodies, new[] { h1, h2, Mate("gear", E("A", Axis(Vec3.Zero)), E("g", Axis(new Vec3(30, 0, 0))), value: 20, value2: 40) }).Analyze();
        Assert.Equal(0, held.Conflicts.Count);
        Assert.True(held.Defined.Contains("A"));
    }

    [Fact]
    public void BevelGearsSquareAxesKeepTheirSenseAsTheAxesTiltALittleEitherWay()
    {
        var g = Mate("gear", E("A", Axis(Vec3.Zero)), E("B", Axis(Vec3.Zero, X3)), value: 20, value2: 20);
        var s = new MateSolver(new[] { Body("A", false), Body("B", false, new Vec3(20, 0, 10)) }, new[] { g });
        var start = s.Bodies.ToDictionary(b => b.Id, b => b.Placement);
        // A turned 0.01 about z, B 0.01 about x and tilted a hair about y one way or the other.
        Dictionary<string, Placement> At(double tilt)
        {
            var m = new Dictionary<string, Placement>(start);
            m["A"] = new Placement { P = Vec3.Zero, Q = Vec.QAxisAngle(Z, 0.01) };
            m["B"] = new Placement { P = new Vec3(20, 0, 10), Q = Vec.QMul(Vec.QAxisAngle(Y3, tilt), Vec.QAxisAngle(X3, 0.01)) };
            return m;
        }
        var r1 = s.MateResidual(g, At(1e-7), 100, start)![0];
        var r2 = s.MateResidual(g, At(-1e-7), 100, start)![0];
        Assert.True(Math.Abs(r1 - r2) < 1e-6);
    }

    [Fact]
    public void DraggingOneGearByAToothTurnsTheOther()
    {
        var s = Gears();
        var pl = s.Analyze().Placements;
        // Grab A's rim at (10, 0) and pull it up: A turns, and B with it.
        for (var k = 1; k <= 6; k++)
            pl = s.Solve(new SolveOptions { Drag = new MoveDragGoal { Body = "A", Local = new Vec3(10, 0, 0), Target = new Vec3(10, 3 * k, 0) } }, s.Mates, pl).Placements;
        var ta = AngleZ(pl["A"].Q); var tb = AngleZ(pl["B"].Q);
        Assert.True(ta > 0.5);
        H.CloseTo(-ta / 2, tb, 5);
    }

    [Fact]
    public void AGearPairKeepsItsRatioOverAFullTurnOfAMotor()
    {
        var s = Gears();
        var res = Motion.ComputeMotion(new MotionSetup { Bodies = s.Bodies, Mates = s.Mates, Motors = new[] { Rotary("A", Axis(Vec3.Zero), 360) }, Duration = 1.5, Fps = 40, Scale = 100 });
        Assert.Null(res.Stop);
        Assert.Equal(61, res.Frames.Count);
        var a = Motion.DegreesAbout(Motion.TurnPath(res, "A"), Z); var b = Motion.DegreesAbout(Motion.TurnPath(res, "B"), Z);
        H.CloseTo(540, a[60], 4);
        for (var i = 0; i < a.Length; i++) H.CloseTo(-a[i] / 2, b[i], 4);
        // Angular velocity from the frames: 360°/s and −180°/s.
        var w = Motion.Derivatives(res.Times, b).D1;
        H.CloseTo(-180, w[30], 3);
    }

    [Fact]
    public void AMotorOrAGearItDrivesTurningMoreThanHalfATurnAFrameIsFollowedInSmallerSteps()
    {
        // 1000 rpm at 30 frames a second: 200° a frame.
        var s = Gears();
        var fast = Motion.ComputeMotion(new MotionSetup
        {
            Bodies = s.Bodies, Mates = s.Mates,
            Motors = new[] { Rotary("A", Axis(Vec3.Zero), 1000, Motion.ProfileOf("rotary", new ProfileValues { Profile = "constant", Speed = 1000, Rpm = true }, 1)) },
            Duration = 0.5, Fps = 30, Scale = 100,
        });
        Assert.Null(fast.Stop);
        H.CloseTo(0.5, fast.Times[^1], 12);
        for (var i = 1; i < fast.Times.Count; i++) Assert.True(fast.Times[i] > fast.Times[i - 1]);
        H.CloseTo(3000, Motion.DegreesAbout(Motion.TurnPath(fast, "A"), Z)[^1], 3);
        H.CloseTo(-1500, Motion.DegreesAbout(Motion.TurnPath(fast, "B"), Z)[^1], 3);
        // A slow motor on the large gear: the small one turns 240° a frame.
        var big = new MateSolver(s.Bodies, new[] { s.Mates[0], s.Mates[1], Edit(s.Mates[2], value: 40, value2: 10) });
        var res = Motion.ComputeMotion(new MotionSetup { Bodies = big.Bodies, Mates = big.Mates, Motors = new[] { Rotary("A", Axis(Vec3.Zero), 1800) }, Duration = 0.5, Fps = 30, Scale = 100 });
        Assert.Null(res.Stop);
        H.CloseTo(-3600, Motion.DegreesAbout(Motion.TurnPath(res, "B"), Z)[^1], 3);
    }

    /// <summary>A pinion (Ø20) on a hinge at the origin, its rack below it sliding along x.</summary>
    private static MateSolver RackAndPinion(string? by = null, double value = 20, bool? reverse = null)
    {
        var bodies = new[] { Body("g", true), Body("P", false), Body("R", false, new Vec3(0, -10, 0)) };
        var mates = new[]
        {
            Hinge("g", Vec3.Zero, "P", Vec3.Zero),
            Mate("coincident", E("g", Plane(new Vec3(0, -10, 0), new Vec3(0, 1, 0))), E("R", Plane(Vec3.Zero, new Vec3(0, 1, 0)))),
            Mate("coincident", E("g", Plane(Vec3.Zero, Z)), E("R", Plane(Vec3.Zero, Z))),
            Mate("rackPinion", E("P", Axis(Vec3.Zero)), E("R", Line(Vec3.Zero, new Vec3(1, 0, 0))), value: value, by: by, reverse: reverse),
        };
        return new MateSolver(bodies, mates);
    }

    [Fact]
    public void RackAndPinionTurningThePinionMovesTheRackAndDraggingTheRackTurnsThePinion()
    {
        var s = RackAndPinion();
        Assert.Equal(1, s.Analyze().Dof);
        var res = Motion.ComputeMotion(new MotionSetup { Bodies = s.Bodies, Mates = s.Mates, Motors = new[] { Rotary("P", Axis(Vec3.Zero), 90) }, Duration = 1, Fps = 20, Scale = 100 });
        Assert.Null(res.Stop);
        // A quarter turn moves the rack by a quarter of the pitch circle, the way the pinion's bottom moves.
        H.CloseTo((Math.PI / 2) * 10, res.Frames[20].Get("R")!.P.X, 5);
        // Dragged 10π mm along: the pinion turns half a turn (past 90°, in steps as a pointer moves).
        var pl = s.Analyze().Placements;
        for (var k = 1; k <= 10; k++)
            pl = s.Solve(new SolveOptions { Drag = new MoveDragGoal { Body = "R", Local = Vec3.Zero, Target = new Vec3(k * Math.PI, -10, 0) } }, s.Mates, pl).Placements;
        H.CloseTo(10 * Math.PI, pl["R"].P.X, 3);
        H.CloseTo(180, Math.Abs(Deg(AngleZ(pl["P"].Q))), 2);
        // Pulled 50 mm in one pointer move (more than half a turn of the pinion): the rack follows, the pinion turns 5 rad with it.
        foreach (var dx in new[] { 50.0, 80.0 })
        {
            var one = s.Solve(new SolveOptions { Drag = new MoveDragGoal { Body = "R", Local = Vec3.Zero, Target = new Vec3(dx, -10, 0) } }, s.Mates, s.Analyze().Placements);
            Assert.True(one.Ok);
            H.CloseTo(dx, one.Placements["R"].P.X, 3);
            var t = dx / 10;
            H.CloseTo(1, Vec.Dot(Vec.QRotate(one.Placements["P"].Q, new Vec3(1, 0, 0)), new Vec3(Math.Cos(t), Math.Sin(t), 0)), 6);
        }
        // A mate's new value moving the rack 50 or 100 mm at once: the pinion turns with it (not a conflict).
        foreach (var v in new[] { 50.0, 100.0 })
        {
            var to = Mate("distance", E("g", Plane(Vec3.Zero, new Vec3(1, 0, 0))), E("R", Plane(Vec3.Zero, new Vec3(1, 0, 0))), value: v);
            var r = new MateSolver(s.Bodies, s.Mates.Concat(new[] { to }).ToList()).Analyze();
            Assert.Equal("full", r.Status);
            H.CloseTo(v, r.Placements["R"].P.X, 6);
            H.CloseTo(1, Vec.Dot(Vec.QRotate(r.Placements["P"].Q, new Vec3(1, 0, 0)), new Vec3(Math.Cos(v / 10), Math.Sin(v / 10), 0)), 6);
        }
        // A rack along the pinion's axis is refused.
        var along = Edit(s.Mates[3], b: E("R", Line(Vec3.Zero, new Vec3(0, 0, 1))));
        var bad = new MateSolver(s.Bodies, new[] { s.Mates[0], s.Mates[1], s.Mates[2], along }).Analyze();
        Assert.Equal("error", bad.Status);
        Assert.Matches("across the pinion's axis", bad.Invalid[along.Id]);
        // Along the axis where it was put, across it where the other mates put it: told where they end up
        // (so the assembly opened again, solved where it was saved, says the same).
        var turnedR = Body("R", false, new Vec3(0, -10, 0), Vec.QAxisAngle(new Vec3(0, 1, 0), -Math.PI / 2));
        var squared = new[] { s.Mates[0], s.Mates[1], Mate("parallel", E("g", Plane(Vec3.Zero, Z)), E("R", Plane(Vec3.Zero, Z))), s.Mates[3] };
        var first = new MateSolver(new[] { s.Bodies[0], s.Bodies[1], turnedR }, squared).Analyze();
        Assert.Equal(0, first.Invalid.Count);
        var reopened = new MateSolver(new[] { s.Bodies[0], s.Bodies[1], turnedR.WithPlacement(first.Placements["R"]) }, squared).Analyze();
        Assert.Equal((first.Status, first.Dof), (reopened.Status, reopened.Dof));
        // By travel per turn, and reversed.
        var per = RackAndPinion(by: "revolution", value: 50, reverse: true);
        var r2 = Motion.ComputeMotion(new MotionSetup { Bodies = per.Bodies, Mates = per.Mates, Motors = new[] { Rotary("P", Axis(Vec3.Zero), 360) }, Duration = 1, Fps = 30, Scale = 100 });
        H.CloseTo(-50, r2.Frames[30].Get("R")!.P.X, 4);
    }

    [Fact]
    public void AScrewTurnsANutAlongItsAxisByThePitchPerTurnRightOrLeftHand()
    {
        MotionResult Run(bool reverse)
        {
            var mates = new[] { Mate("screw", E("g", Axis(Vec3.Zero)), E("N", Axis(Vec3.Zero)), value: 2, reverse: reverse) };
            var s = new MateSolver(new[] { Body("g", true), Body("N", false, new Vec3(0, 0, 5)) }, mates);
            Assert.Equal(1, s.Analyze().Dof);
            return Motion.ComputeMotion(new MotionSetup { Bodies = s.Bodies, Mates = mates, Motors = new[] { Rotary("N", Axis(Vec3.Zero), 360) }, Duration = 3, Fps = 24, Scale = 50 });
        }
        var right = Run(false);
        Assert.Null(right.Stop);
        H.CloseTo(11, right.Frames[72].Get("N")!.P.Z, 4);
        H.CloseTo(-1, Run(true).Frames[72].Get("N")!.P.Z, 4);
    }

    [Fact]
    public void AWidthMateCentresATabInAGroove()
    {
        var groove = new[] { Plane(new Vec3(-10, 0, 0), new Vec3(1, 0, 0)), Plane(new Vec3(10, 0, 0), new Vec3(-1, 0, 0)) };
        var tab = new[] { Plane(new Vec3(-3, 0, 0), new Vec3(-1, 0, 0)), Plane(new Vec3(3, 0, 0), new Vec3(1, 0, 0)) };
        var m = Mate("width", E("g", groove[0]), E("T", tab[0]), a2: E("g", groove[1]), b2: E("T", tab[1]));
        var s = new MateSolver(new[] { Body("g", true), Body("T", false, new Vec3(6, 2, 1), Vec.QAxisAngle(Y3, 0.2)) }, new[] { m });
        var r = s.Analyze();
        Assert.Equal(3, r.Dof);
        var t = r.Placements["T"];
        H.CloseTo(0, t.P.X, 6);
        H.CloseTo(1, Math.Abs(Vec.QRotate(t.Q, new Vec3(1, 0, 0)).X), 8);
        var skew = Edit(m, a2: E("g", Plane(new Vec3(10, 0, 0), Vec.Normalize(new Vec3(-1, 1, 0)))));
        Assert.Matches("parallel", new MateSolver(s.Bodies, new[] { skew }).Analyze().Invalid[skew.Id]);
    }

    [Fact]
    public void ASlotMateKeepsAPinOnTheSlotBetweenItsEnds()
    {
        var m = Mate("slot", E("g", Axis(Vec3.Zero, Z, 3)), E("pin", Axis(Vec3.Zero, Z, 3)), a2: E("g", Axis(new Vec3(30, 0, 0), Z, 3)));
        var s = new MateSolver(new[] { Body("g", true), Body("pin", false, new Vec3(10, 5, 3), Vec.QAxisAngle(new Vec3(1, 0, 0), 0.2)) }, new[] { m });
        var r = s.Analyze();
        Assert.Equal(3, r.Dof);
        var p = r.Placements["pin"];
        H.CloseTo(0, p.P.Y, 6);
        H.CloseTo(1, Vec.Dot(Vec.QRotate(p.Q, Z), Z), 8);
        H.CloseTo(p.P.X, AssemblySolver.MateMeasure(m, r.Placements)!.Value.Value, 6);
        // Dragged past the end, it stops there.
        var pl = r.Placements;
        for (var k = 1; k <= 5; k++)
            pl = s.Solve(new SolveOptions { Drag = new MoveDragGoal { Body = "pin", Local = Vec3.Zero, Target = new Vec3(10 + 10 * k, 0, p.P.Z) } }, s.Mates, pl).Placements;
        H.CloseTo(30, pl["pin"].P.X, 4);
        var same = Edit(m, a2: E("g", Axis(new Vec3(0, 0, 9), Z, 3)));
        Assert.Matches("same axis", new MateSolver(s.Bodies, new[] { same }).Analyze().Invalid[same.Id]);
    }

    [Fact]
    public void MatesOfMoreThanTwoComponentsLinkThemForDragging()
    {
        var m = Mate("width", E("a", Plane(Vec3.Zero, new Vec3(1, 0, 0))), E("b", Plane(Vec3.Zero, new Vec3(1, 0, 0))), a2: E("c", Plane(new Vec3(1, 0, 0), new Vec3(1, 0, 0))), b2: E("b", Plane(new Vec3(1, 0, 0), new Vec3(1, 0, 0))));
        Assert.Equal(new[] { "a", "b", "c" }, AssemblySolver.MateBodies(m).ToArray());
        var bodies = new[] { Body("a", false), Body("b", false), Body("c", false), Body("d", false) };
        Assert.Equal(new[] { m.Id }, MateSolver.MatesMoving("c", bodies, new[] { m }).Select(x => x.Id).ToArray());
    }

    // ---- motion studies ----

    private const double CR = 20, CL = 60;

    /// <summary>A crank (r), rod (l) and slider on x, the crank at θ0 (degrees).</summary>
    private static (SolverBody[] Bodies, SolverMate[] Mates) CrankSlider(double theta0, params SolverMate[] extraMates)
    {
        var th = (theta0 * Math.PI) / 180;
        var pin = new Vec3(CR * Math.Cos(th), CR * Math.Sin(th), 0);
        var phi = Math.Asin((-CR * Math.Sin(th)) / CL);
        var x = pin.X + CL * Math.Cos(phi);
        var bodies = new[] { Body("g", true), Body("crank", false, Vec3.Zero, Vec.QAxisAngle(Z, th)), Body("rod", false, pin, Vec.QAxisAngle(Z, phi)), Body("slider", false, new Vec3(x, 0, 0)) };
        var mates = new List<SolverMate>
        {
            Hinge("g", Vec3.Zero, "crank", Vec3.Zero),
            Hinge("crank", new Vec3(CR, 0, 0), "rod", Vec3.Zero),
            Hinge("rod", new Vec3(CL, 0, 0), "slider", Vec3.Zero),
            Mate("coincident", E("g", Plane(Vec3.Zero, new Vec3(0, 1, 0))), E("slider", Plane(Vec3.Zero, new Vec3(0, 1, 0)))),
        };
        mates.AddRange(extraMates);
        return (bodies, mates.ToArray());
    }

    private static double Slide(double theta)
    {
        var t = (theta * Math.PI) / 180;
        return CR * Math.Cos(t) + Math.Sqrt(CL * CL - CR * CR * Math.Pow(Math.Sin(t), 2));
    }

    [Fact]
    public void ACrankSliderHasOneDegreeOfFreedomAndItsSliderFollowsTheClosedFormPosition()
    {
        var cs = CrankSlider(30);
        Assert.Equal(1, new MateSolver(cs.Bodies, cs.Mates).Analyze().Dof);
        var res = Motion.ComputeMotion(new MotionSetup { Bodies = cs.Bodies, Mates = cs.Mates, Motors = new[] { Rotary("crank", Axis(Vec3.Zero), 90) }, Duration = 4, Fps = 25, Scale = 200 });
        Assert.Null(res.Stop);
        Assert.Equal(101, res.Times.Count);
        for (var i = 0; i < res.Frames.Count; i++) H.CloseTo(Slide(30 + 90 * res.Times[i]), res.Frames[i].Get("slider")!.P.X, 4);
        // Velocity and acceleration of the slider from the frames, against the derivatives of the formula.
        var path = Motion.PointPath(res, "slider", Vec3.Zero);
        var (d1, d2) = Motion.VectorDerivatives(res.Times, path);
        var h = 1e-4;
        double X(double t) => Slide(30 + 90 * t);
        double V(double t) => (X(t + h) - X(t - h)) / (2 * h);
        double A(double t) => (X(t + h) - 2 * X(t) + X(t - h)) / (h * h);
        H.CloseTo(V(2), d1[50].X, 0);
        H.CloseTo(1, d2[50].X / A(2), 1);
        // A crank angle reading past a full turn: 30° + 360°.
        H.CloseTo(360, Motion.DegreesAbout(Motion.TurnPath(res, "crank"), Z)[100], 3);
    }

    [Fact]
    public void StopsAtALimitAndSaysWhich()
    {
        // The slider kept beyond 45 mm from the crank's axis: the crank turning down toward 180° pushes it there.
        var limit = Mate("distance", E("g", Plane(Vec3.Zero, new Vec3(1, 0, 0))), E("slider", Plane(Vec3.Zero, new Vec3(1, 0, 0))), limit: new SolverLimit(45, 100), value: 60);
        var cs = CrankSlider(30, limit);
        var res = Motion.ComputeMotion(new MotionSetup
        {
            Bodies = cs.Bodies, Mates = cs.Mates, Motors = new[] { Rotary("crank", Axis(Vec3.Zero), 90) }, Duration = 4, Fps = 25, Scale = 200,
            Names = new Dictionary<string, string> { [limit.Id] = "LimitDistance1" },
        });
        Assert.Equal("limit", res.Stop?.Kind);
        Assert.Equal(limit.Id, res.Stop?.Mate);
        Assert.Matches("LimitDistance1 reached its limit", res.Stop!.Message);
        var last = res.Frames[^1].Get("slider")!.P.X;
        Assert.True(last > 45 - 1e-6);
        Assert.True(last < 47);
    }

    [Fact]
    public void ReportsAMechanismThatLocksUp()
    {
        // The crank also held at its angle by an angle mate: the motor cannot turn it.
        var held = Mate("angle", E("g", Plane(Vec3.Zero, new Vec3(0, 1, 0))), E("crank", Plane(Vec3.Zero, new Vec3(0, 1, 0))), value: 30);
        var cs = CrankSlider(30, held);
        var res = Motion.ComputeMotion(new MotionSetup { Bodies = cs.Bodies, Mates = cs.Mates, Motors = new[] { Rotary("crank", Axis(Vec3.Zero), 90) }, Duration = 1, Fps = 10, Scale = 200 });
        Assert.Equal("locked", res.Stop?.Kind);
        H.CloseTo(0.1, res.Stop!.Time, 6);
        Assert.Single(res.Frames);
    }

    [Fact]
    public void DrivesADistanceMateByARampAndTheCrankFollows()
    {
        var drive = Mate("distance", E("g", Plane(Vec3.Zero, new Vec3(1, 0, 0))), E("slider", Plane(Vec3.Zero, new Vec3(1, 0, 0))), value: Slide(30));
        var cs = CrankSlider(30, drive);
        Assert.Equal(0, new MateSolver(cs.Bodies, cs.Mates).Analyze().Dof);
        var motor = new MotorInput { Id = "mo", Name = "MateDriver1", Kind = "mate", Mate = drive.Id, At = Motion.ProfileOf("mate", new ProfileValues { Profile = "ramp", From = Slide(30), To = 50 }, 2) };
        var run = new MotionRun(new MotionSetup { Bodies = cs.Bodies, Mates = cs.Mates, Motors = new[] { motor }, Duration = 2, Fps = 10, Scale = 200 });
        var steps = 0;
        while (run.Step()) steps++;
        Assert.Equal(19, steps);
        Assert.True(run.Done);
        var res = run.Result;
        Assert.Null(res.Stop);
        for (var i = 0; i < res.Frames.Count; i++) H.CloseTo(Slide(30) + ((50 - Slide(30)) * res.Times[i]) / 2, res.Frames[i].Get("slider")!.P.X, 5);
        // The crank's angle where the slider is at 50 mm: r cos θ + √(l² − r² sin² θ) = 50.
        var th = AngleZ(res.Frames[20].Get("crank")!.Q);
        H.CloseTo(50, Slide(Deg(th)), 4);
        // The mate's measure as a result: its distance.
        H.CloseTo(50, Motion.MateSeries(res, drive)!.Value.Values[20], 5);
    }

    [Fact]
    public void AMateDriverStopsWhereItWouldTakeADistanceBelowZeroOrAnAngleOutside0To180()
    {
        // A block sliding along y on the ground, 10 from it, driven toward it at 3 mm/s for 5 s.
        var slideMates = new[]
        {
            Mate("coincident", E("g", Plane(new Vec3(5, 0, 0), new Vec3(1, 0, 0))), E("b", Plane(new Vec3(5, 0, 0), new Vec3(1, 0, 0)))),
            Mate("coincident", E("g", Plane(new Vec3(0, 0, 5), Z)), E("b", Plane(new Vec3(0, 0, 5), Z))),
        };
        var gap = Mate("distance", E("g", Plane(Vec3.Zero, new Vec3(0, 1, 0))), E("b", Plane(Vec3.Zero, new Vec3(0, 1, 0))), value: 10);
        var bodies = new[] { Body("g", true), Body("b", false, new Vec3(0, 10, 0)) };
        var driver = new MotorInput { Id = "mo", Name = "MateDriver1", Kind = "mate", Mate = gap.Id, At = Motion.ProfileOf("mate", new ProfileValues { Profile = "constant", Speed = -3 }, 5, 10) };
        var res = Motion.ComputeMotion(new MotionSetup { Bodies = bodies, Mates = slideMates.Concat(new[] { gap }).ToList(), Motors = new[] { driver }, Duration = 5, Fps = 10, Scale = 100, Names = new Dictionary<string, string> { [gap.Id] = "Distance1" } });
        Assert.Equal("limit", res.Stop?.Kind);
        Assert.Equal(gap.Id, res.Stop?.Mate);
        H.CloseTo(10 / 3.0, res.Stop!.Time, 3);
        Assert.Matches("MateDriver1 takes Distance1 below zero .* at 3[.]333[0-9]? s", res.Stop.Message);
        // It ends touching (no frame past it), the last frame where the distance reaches zero.
        H.CloseTo(10 / 3.0, res.Times[^1], 6);
        foreach (var f in res.Frames) Assert.True(f.Get("b")!.P.Y > -1e-6);
        H.CloseTo(0, res.Frames[^1].Get("b")!.P.Y, 5);
        // An angle swung past 180°: stopped there.
        var hingeMates = new[]
        {
            Mate("concentric", E("g", Axis(Vec3.Zero)), E("b", Axis(Vec3.Zero))),
            Mate("coincident", E("g", Plane(Vec3.Zero, Z)), E("b", Plane(Vec3.Zero, Z))),
        };
        var ang = Mate("angle", E("g", Plane(Vec3.Zero, new Vec3(0, 1, 0))), E("b", Plane(Vec3.Zero, new Vec3(0, 1, 0))), value: 150);
        var swing = new MotorInput { Id = "mo", Name = "MateDriver1", Kind = "mate", Mate = ang.Id, At = Motion.ProfileOf("mate", new ProfileValues { Profile = "oscillate", Amplitude = 60, Frequency = 0.25 }, 2, 150) };
        var r2 = Motion.ComputeMotion(new MotionSetup
        {
            Bodies = new[] { Body("g", true), Body("b", false, Vec3.Zero, Vec.QAxisAngle(Z, (150 * Math.PI) / 180)) },
            Mates = hingeMates.Concat(new[] { ang }).ToList(), Motors = new[] { swing }, Duration = 2, Fps = 20, Scale = 100,
        });
        Assert.Equal("limit", r2.Stop?.Kind);
        Assert.Matches("past 180" + (char)0xB0, r2.Stop!.Message);
        H.CloseTo(Math.Asin(0.5) / (2 * Math.PI * 0.25), r2.Stop.Time, 3);
    }

    [Fact]
    public void ProfilesConstantSpeedOscillationRampReversed()
    {
        H.CloseTo(Math.PI, Motion.ProfileOf("rotary", new ProfileValues { Profile = "constant", Speed = 90 }, 1)(2), 12);
        H.CloseTo(Math.PI, Motion.ProfileOf("rotary", new ProfileValues { Profile = "constant", Speed = 60, Rpm = true }, 1)(0.5), 9);
        H.CloseTo(-10, Motion.ProfileOf("linear", new ProfileValues { Profile = "oscillate", Amplitude = 10, Frequency = 0.25, Reverse = true }, 1)(1), 12);
        Assert.Equal(30.0, Motion.ProfileOf("mate", new ProfileValues { Profile = "constant", Speed = 5 }, 1, 20)(2));
        Assert.Equal(15.0, Motion.ProfileOf("mate", new ProfileValues { Profile = "ramp", From = 10, To = 30 }, 4)(1));
        Assert.Equal(30.0, Motion.ProfileOf("mate", new ProfileValues { Profile = "ramp", From = 10, To = 30 }, 4)(9));
    }

    [Fact]
    public void ALinearMotorMovesAComponentAlongADirection()
    {
        var mates = new[]
        {
            Mate("coincident", E("g", Plane(Vec3.Zero, new Vec3(0, 1, 0))), E("s", Plane(Vec3.Zero, new Vec3(0, 1, 0)))),
            Mate("coincident", E("g", Plane(Vec3.Zero, Z)), E("s", Plane(Vec3.Zero, Z))),
        };
        var motor = new MotorInput
        {
            Id = "mo", Name = "LinearMotor1", Kind = "linear", Body = "s",
            Entity = new SolverEntity("s", Line(Vec3.Zero, new Vec3(1, 0, 0))),
            At = Motion.ProfileOf("linear", new ProfileValues { Profile = "oscillate", Amplitude = 10, Frequency = 0.5 }, 2),
        };
        var res = Motion.ComputeMotion(new MotionSetup { Bodies = new[] { Body("g", true), Body("s", false) }, Mates = mates, Motors = new[] { motor }, Duration = 2, Fps = 20, Scale = 100 });
        for (var i = 0; i < res.Frames.Count; i++) H.CloseTo(10 * Math.Sin(Math.PI * res.Times[i]), res.Frames[i].Get("s")!.P.X, 6);
    }

    [Fact]
    public void FramesKeepOnlyTheComponentsThatMove()
    {
        var cs = CrankSlider(30);
        // 500 components the mechanism does not touch, one of them turned and floating.
        var idle = Enumerable.Range(0, 500).Select(i => Body($"idle{i}", i > 0, new Vec3(i, 50, 0), i == 1 ? Vec.QAxisAngle(Z, 0.5) : Quat.Identity)).ToArray();
        var res = Motion.ComputeMotion(new MotionSetup { Bodies = cs.Bodies.Concat(idle).ToList(), Mates = cs.Mates, Motors = new[] { Rotary("crank", Axis(Vec3.Zero), 90) }, Duration = 4, Fps = 25, Scale = 200 });
        Assert.Null(res.Stop);
        Assert.Equal(101, res.Frames.Count);
        Assert.True(res.Frames[50].Count < 10);
        // The others read where they are.
        Assert.True(res.Frames[50].ContainsKey("idle1"));
        Assert.Equal(idle[1].Placement.P, res.Frames[50].Get("idle1")!.P);
        Assert.Equal(idle[1].Placement.Q, res.Frames[50].Get("idle1")!.Q);
        var idlePath = Motion.PointPath(res, "idle1", new Vec3(1, 0, 0));
        Assert.Equal(idlePath[0], idlePath[100]);
        Assert.Equal(0.0, Motion.DegreesAbout(Motion.TurnPath(res, "idle1"), Z)[100]);
        for (var i = 0; i < res.Frames.Count; i++) H.CloseTo(Slide(30 + 90 * res.Times[i]), res.Frames[i].Get("slider")!.P.X, 4);
        var gap = Mate("distance", E("idle1", Plane(Vec3.Zero, new Vec3(1, 0, 0))), E("slider", Plane(Vec3.Zero, new Vec3(1, 0, 0))), value: 0);
        var series = Motion.MateSeries(res, gap)!.Value.Values;
        H.CloseTo(Slide(390) - Slide(30), series[100] - series[0], 4);
    }

    [Fact]
    public void SpreadsInterferenceChecksOverTheTimeAndGroupsComponentsThatMovedTogether()
    {
        // Frames 0.1 s apart, then (a fast stretch) 0.025 s apart.
        var times = new[] { 0, 0.1, 0.2, 0.225, 0.25, 0.275, 0.3, 0.325, 0.35, 0.375, 0.4 };
        Assert.Equal(new[] { 0, 1, 2, 6, 10 }, Motion.FramesSpread(times, 5));
        Assert.Equal(11, Motion.FramesSpread(times, 50).Length);
        // As many as asked for, each a frame of its own (frames 0.1 s apart where 0.05 s would be wanted).
        var picks = Motion.FramesSpread(new[] { 0, 0.1, 0.2, 0.3, 0.325, 0.35, 0.375, 0.4 }, 7);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 7 }, picks);
        Assert.Equal(new[] { 0 }, Motion.FramesSpread(new[] { 0.0 }, 40));
        Placement At(Vec3 p, Quat? q = null) => new() { P = p, Q = q ?? Quat.Identity };
        var turn = Vec.QAxisAngle(Z, 0.7);
        var from = new[] { At(Vec3.Zero), At(new Vec3(10, 0, 0)), At(new Vec3(0, 5, 0)), At(new Vec3(3, 3, 3)), At(new Vec3(1, 2, 3)) };
        // 0 and 1 still; 2 and 3 turned together about z; 4 moved.
        Placement Rot(Placement p) => new() { P = Vec.QRotate(turn, p.P), Q = turn };
        var g = Motion.SameMotionGroups(from, new[] { from[0], from[1], Rot(from[2]), Rot(from[3]), At(new Vec3(1, 2, 4)) });
        Assert.Equal(g[0], g[1]);
        Assert.Equal(g[2], g[3]);
        Assert.Equal(3, new HashSet<int> { g[0], g[2], g[4] }.Count);
    }

    [Fact]
    public void DifferentiatesSamplesAndWritesCsv()
    {
        var t = new[] { 0, 0.1, 0.2, 0.3, 0.4 };
        var (d1, d2) = Motion.Derivatives(t, t.Select(x => x * x).ToArray());
        H.CloseTo(0.4, d1[2], 12);
        H.CloseTo(2, d2[2], 9);
        H.CloseTo(2, d2[0], 9);
        // At the first and last samples too: the velocity of t² there, and of a harmonic motion's acceleration (zero at its middle position).
        H.CloseTo(0, d1[0], 12);
        H.CloseTo(0.8, d1[4], 12);
        var ts = Enumerable.Range(0, 31).Select(i => i / 30.0).ToArray();
        var x = ts.Select(s => 10 * Math.Sin(2 * Math.PI * s)).ToArray();
        var (h1, h2) = Motion.Derivatives(ts, x);
        var peak = 10 * Math.Pow(2 * Math.PI, 2);
        Assert.True(Math.Abs(h2[0]) < 0.02 * peak);
        Assert.True(Math.Abs(h2[30]) < 0.02 * peak);
        H.CloseTo(1, h1[0] / (20 * Math.PI), 1);
        // Frames not evenly spaced (a study took smaller steps between 0.5 s and 0.8 s): the slope where the steps change is as good as elsewhere.
        var tu = new List<double>();
        for (var k = 0; k <= 20; k++)
        {
            if (k > 5 && k <= 8) for (var j = 1; j < 4; j++) tu.Add((k - 1 + j / 4.0) / 10);
            tu.Add(k / 10.0);
        }
        double F(double s) => 400 * Math.Sin(2 * Math.PI * s);
        double Df(double s) => 800 * Math.PI * Math.Cos(2 * Math.PI * s);
        var even = Enumerable.Range(0, 21).Select(k => k / 10.0).ToArray();
        var de = Motion.Derivatives(even, even.Select(F).ToArray()).D1;
        var worstEven = even.Select((s, i) => Math.Abs(de[i] - Df(s))).Max();
        var du = Motion.Derivatives(tu, tu.Select(F).ToArray()).D1;
        for (var i = 0; i < tu.Count; i++) Assert.True(Math.Abs(du[i] - Df(tu[i])) <= worstEven + 1e-9);
        Assert.Equal(new[] { 2.0, 2.0 }, Motion.Derivatives(new[] { 0.0, 0.5 }, new[] { 1.0, 2.0 }).D1);
        var q = ((char)34).ToString();
        var nl = ((char)10).ToString();
        Assert.Equal("Time (s)," + q + "X, mm" + q + nl + "0,1" + nl + "0.5,2.25", Motion.ResultsCsv(new[] { new CsvColumn("Time (s)", new[] { 0.0, 0.5 }), new CsvColumn("X, mm", new[] { 1.0, 2.25 }) }));
        var single = new MotionResult
        {
            Times = new List<double> { 0 },
            Frames = new List<MotionFrame> { new(new Dictionary<string, Placement> { ["a"] = new Placement { P = new Vec3(1, 2, 3), Q = Quat.Identity } }) },
            Stop = null,
            Duration = 1,
        };
        var pt = Motion.PointPath(single, "a", new Vec3(1, 0, 0))[0];
        Assert.Equal(0.0, Vec.Len(Vec.Sub(pt, new Vec3(2, 2, 3))));
    }

    // ---- slider, cam and universal joint mates ----

    private static SolverMate SliderMate(SolverBody b, bool aligned = true, SolverLimit? limit = null) =>
        Mate("slider", E("g", Line(Vec3.Zero, X3)), E(b.Id, Line(Vec3.Zero, X3)), aligned: aligned, rel: AssemblySolver.RelativePlacement(At0, b.Placement), limit: limit);

    [Fact]
    public void ASliderOnStraightEdgesLeavesOneMoveAlongThemNoTurnAndStopsAtItsTravelLimits()
    {
        var blk = Body("blk", false, new Vec3(5, 3, -2));
        var s = new MateSolver(new[] { Body("g", true), blk }, new[] { SliderMate(blk, limit: new SolverLimit(-10, 20)) });
        var r = s.Analyze();
        Assert.Equal("under", r.Status);
        Assert.Equal(1, r.Dof);
        var p = r.Placements["blk"];
        Assert.True(Math.Sqrt(p.P.Y * p.P.Y + p.P.Z * p.P.Z) < 1e-6);
        H.CloseTo(1, p.Q.W, 9);
        // Dragged up and along: it only slides, and stops 20 mm from where it was added.
        var pl = r.Placements;
        for (var k = 1; k <= 8; k++)
            pl = s.Solve(new SolveOptions { Drag = new MoveDragGoal { Body = "blk", Local = Vec3.Zero, Target = new Vec3(5 + 5 * k, 30, 0) } }, s.Mates, pl).Placements;
        H.CloseTo(25, pl["blk"].P.X, 4);
        H.CloseTo(0, pl["blk"].P.Y, 6);
        H.CloseTo(20, AssemblySolver.MateMeasure(s.Mates[0], pl)!.Value.Value, 4);
        // A turn about the edge is held too.
        var turned = s.Solve(new SolveOptions { Drag = new RotateDragGoal { Body = "blk", Q = Vec.QAxisAngle(X3, 0.8) } }, s.Mates, pl);
        H.CloseTo(1, turned.Placements["blk"].Q.W, 6);
    }

    [Fact]
    public void ASliderOnStraightEdgesSetToTheOtherAlignmentTurnsTheComponentOverAndLeavesOneFreedom()
    {
        var blk = Body("blk", false, new Vec3(3, 4, 5));
        var m = SliderMate(blk, aligned: false);
        var r = new MateSolver(new[] { Body("g", true), blk }, new[] { m }).Analyze();
        Assert.Equal(1, r.Dof);
        var q = r.Placements["blk"].Q;
        H.CloseTo(-1, Vec.QRotate(q, X3).X, 6);
        H.CloseTo(1, Vec.QRotate(q, Z).Z, 6);
        var again = new MateSolver(new[] { Body("g", true), blk.WithPlacement(r.Placements["blk"]) }, new[] { m }).Analyze();
        Assert.Equal(1, again.Dof);
        var q2 = again.Placements["blk"].Q;
        Assert.True(Enumerable.Range(0, 4).Select(i => Math.Abs(q2[i] - q[i]) < 1e-6 || Math.Abs(q2[i] + q[i]) < 1e-6).All(b => b));
    }

    [Fact]
    public void ASliderOnTwoFacesOfEachComponentSlidesAlongTheLineWhereTheyMeet()
    {
        var m = Mate("slider", E("g", Plane(Vec3.Zero, Y3)), E("blk", Plane(Vec3.Zero, new Vec3(0, -1, 0))), a2: E("g", Plane(Vec3.Zero, Z)), b2: E("blk", Plane(Vec3.Zero, new Vec3(0, 0, -1))), aligned: false, aligned2: false, rel: At0);
        var r = new MateSolver(new[] { Body("g", true), Body("blk", false, new Vec3(7, 4, 3), Vec.QAxisAngle(Vec.Normalize(new Vec3(1, 1, 1)), 0.2)) }, new[] { m }).Analyze();
        Assert.Equal(1, r.Dof);
        var p = r.Placements["blk"];
        Assert.True(Math.Sqrt(p.P.Y * p.P.Y + p.P.Z * p.P.Z) < 1e-6);
        var bad = Edit(m, a2: E("g", Plane(new Vec3(0, 5, 0), Y3)));
        Assert.Matches("must not be parallel", new MateSolver(new[] { Body("g", true), Body("blk", false) }, new[] { bad }).Analyze().Invalid[bad.Id]);
    }

    [Fact]
    public void MotorsOnASliderAndOnAHingeDriveThemDirectly()
    {
        var blk = Body("blk", false);
        var sl = SliderMate(blk);
        var lin = new MotorInput { Id = "mo", Name = "LinearMotor1", Kind = "linear", On = sl, At = Motion.ProfileOf("linear", new ProfileValues { Profile = "constant", Speed = 4 }, 3) };
        var res = Motion.ComputeMotion(new MotionSetup { Bodies = new[] { Body("g", true), blk }, Mates = new[] { sl }, Motors = new[] { lin }, Duration = 3, Fps = 10, Scale = 100 });
        Assert.Null(res.Stop);
        for (var i = 0; i < res.Frames.Count; i++) H.CloseTo(4 * res.Times[i], res.Frames[i].Get("blk")!.P.X, 6);
        // A hinge whose second component is fixed: the first turns, the other way.
        var h = Hinge("arm", Vec3.Zero, "g", Vec3.Zero);
        var rot = new MotorInput { Id = "mo", Name = "RotaryMotor1", Kind = "rotary", On = h, At = Motion.ProfileOf("rotary", new ProfileValues { Profile = "constant", Speed = 90 }, 1) };
        var r2 = Motion.ComputeMotion(new MotionSetup { Bodies = new[] { Body("g", true), Body("arm", false) }, Mates = new[] { h }, Motors = new[] { rot }, Duration = 1, Fps = 20, Scale = 100 });
        Assert.Null(r2.Stop);
        H.CloseTo(-90, Motion.DegreesAbout(Motion.TurnPath(r2, "arm"), Z)[20], 5);
    }

    private const double Ecc = 6, CamR = 20;

    /// <summary>A cam turning on a hinge about z at the origin; a follower sliding along y on the line x = 0.</summary>
    private static MotionSetup CamRig(Geo profile, Geo follower, double y0)
    {
        var fol = Body("fol", false, new Vec3(0, y0, 0));
        var mates = new[]
        {
            Hinge("g", Vec3.Zero, "cam", Vec3.Zero),
            Mate("slider", E("g", Line(Vec3.Zero, Y3)), E("fol", Line(Vec3.Zero, Y3)), rel: AssemblySolver.RelativePlacement(At0, fol.Placement)),
            Mate("cam", E("cam", profile), E("fol", follower)),
        };
        var drive = new MotorInput { Id = "mo", Name = "RotaryMotor1", Kind = "rotary", On = mates[0], At = Motion.ProfileOf("rotary", new ProfileValues { Profile = "constant", Speed = 90 }, 4) };
        return new MotionSetup { Bodies = new[] { Body("g", true), Body("cam", false), fol }, Mates = mates, Motors = new[] { drive } };
    }

    /// <summary>An eccentric: a round face of radius R whose axis is e from the turning axis (its low side up at first).</summary>
    private static ProfileGeo Eccentric() => AssemblySolver.CamProfile(Z, new[] { new ProfileArc { C = new Vec3(0, -Ecc, 0), R = CamR } }, Array.Empty<Vec3>());

    [Fact]
    public void AnEccentricCamLiftsAFlatFollowerByE1MinusCosThetaOverATurn()
    {
        var eccentric = Eccentric();
        Assert.NotNull(eccentric.Circle);
        var rig = CamRig(eccentric, Plane(Vec3.Zero, new Vec3(0, -1, 0)), CamR - Ecc);
        Assert.Equal(1, new MateSolver(rig.Bodies, rig.Mates).Analyze().Dof);
        var res = Motion.ComputeMotion(rig with { Duration = 4, Fps = 60, Scale = 100 });
        Assert.Null(res.Stop);
        var theta = Motion.DegreesAbout(Motion.TurnPath(res, "cam"), Z).Select(d => (d * Math.PI) / 180).ToArray();
        H.CloseTo(2 * Math.PI, theta[240], 6);
        for (var i = 0; i < res.Frames.Count; i++) H.CloseTo(Ecc * (1 - Math.Cos(theta[i])), res.Frames[i].Get("fol")!.P.Y - (CamR - Ecc), 7);
    }

    [Fact]
    public void RollerAndKnifeEdgeFollowersOnAnEccentricMatchTheClosedForm()
    {
        const double rho = 5;
        double Lift(double th, double rr)
        {
            var cx = Ecc * Math.Sin(th); var cy = -Ecc * Math.Cos(th);
            return cy + Math.Sqrt(rr * rr - cx * cx);
        }
        foreach (var (follower, rr) in new (Geo, double)[] { (Axis(Vec3.Zero, Z, rho), CamR + rho), (new PointGeo { P = Vec3.Zero }, CamR) })
        {
            var rig = CamRig(Eccentric(), follower, rr - Ecc);
            var res = Motion.ComputeMotion(rig with { Duration = 4, Fps = 60, Scale = 100 });
            Assert.Null(res.Stop);
            var theta = Motion.DegreesAbout(Motion.TurnPath(res, "cam"), Z).Select(d => (d * Math.PI) / 180).ToArray();
            for (var i = 0; i < res.Frames.Count; i++) H.CloseTo(Lift(theta[i], rr), res.Frames[i].Get("fol")!.P.Y, 7);
        }
    }

    [Fact]
    public void ALobedCamArcsAndCornersLiftsAFlatFollowerToItsNoseAHollowProfileIsRefused()
    {
        // A base circle of 20 and a nose of 5 at 25 above the axis, joined by tangent lines (touching both at 90° ± 53.13°).
        Vec3 P(double rr, double deg, Vec3? c = null)
        {
            var cc = c ?? Vec3.Zero;
            var a = (deg * Math.PI) / 180;
            return new Vec3(cc.X + rr * Math.Cos(a), cc.Y + rr * Math.Sin(a), 0);
        }
        var t = (Math.Acos(0.6) * 180) / Math.PI;
        var nose = new Vec3(0, 25, 0);
        var lobed = AssemblySolver.CamProfile(Z, new[]
        {
            new ProfileArc { C = Vec3.Zero, R = 20, Ends = new[] { P(20, 90 + t), P(20, 90 - t), P(20, 270) } },
            new ProfileArc { C = nose, R = 5, Ends = new[] { P(5, 90 - t, nose), P(5, 90 + t, nose), P(5, 90, nose) } },
        }, Array.Empty<Vec3>());
        Assert.True(lobed.Concave < 1e-9);
        var rig = CamRig(lobed, Plane(Vec3.Zero, new Vec3(0, -1, 0)), 30);
        var res = Motion.ComputeMotion(rig with { Duration = 2, Fps = 60, Scale = 100 });
        Assert.Null(res.Stop);
        H.CloseTo(30, res.Frames[0].Get("fol")!.P.Y, 6);
        // Half a turn: the base circle under the follower.
        H.CloseTo(20, res.Frames[120].Get("fol")!.P.Y, 7);
        // A notch: corners of a square with one side dented in.
        var notched = AssemblySolver.CamProfile(Z, Array.Empty<ProfileArc>(), new[] { new Vec3(-10, -10, 0), new Vec3(10, -10, 0), new Vec3(10, 10, 0), new Vec3(0, 4, 0), new Vec3(-10, 10, 0) });
        H.CloseTo(6, notched.Concave, 9);
        var bad = new MateSolver(rig.Bodies, new[] { rig.Mates[0], rig.Mates[1], Mate("cam", E("cam", notched), E("fol", Plane(Vec3.Zero, new Vec3(0, -1, 0)))) }).Analyze();
        Assert.Matches("hollow 6 mm deep", bad.Invalid.Values.First());
    }

    /// <summary>Two shafts on hinges, meeting at the origin: a along z, b at β to it in the xz plane.</summary>
    private static (SolverBody[] Bodies, SolverMate[] Mates, Vec3 Db, double B) UJoint(double betaDeg)
    {
        var b = (betaDeg * Math.PI) / 180;
        var db = new Vec3(Math.Sin(b), 0, Math.Cos(b));
        var qb = Vec.QAxisAngle(Y3, b);
        var bodies = new[] { Body("g", true), Body("A", false), Body("B", false, Vec3.Zero, qb) };
        var mates = new[]
        {
            Hinge("g", Vec3.Zero, "A", Vec3.Zero),
            Mate("hinge", E("g", new AxisGeo { P = Vec3.Zero, D = db, R = 2, Surface = "cylinder" }), E("B", Axis(Vec3.Zero)), a2: E("g", Plane(Vec3.Zero, db)), b2: E("B", Plane(Vec3.Zero, new Vec3(0, 0, -1))), aligned2: false),
            Mate("universal", E("A", Axis(Vec3.Zero)), E("B", Axis(Vec3.Zero)), rel: AssemblySolver.RelativePlacement(At0, new Placement { P = Vec3.Zero, Q = qb })),
        };
        return (bodies, mates, db, b);
    }

    [Fact]
    public void AUniversalJointTurnsItsOutputByAtanTanPhiOverCosBetaOverAFullTurnWithThatVelocityRatio()
    {
        var u = UJoint(30);
        Assert.Equal(1, new MateSolver(u.Bodies, u.Mates).Analyze().Dof);
        var motor = new MotorInput { Id = "mo", Name = "RotaryMotor1", Kind = "rotary", On = u.Mates[0], At = Motion.ProfileOf("rotary", new ProfileValues { Profile = "constant", Speed = 90 }, 4) };
        var res = Motion.ComputeMotion(new MotionSetup { Bodies = u.Bodies, Mates = u.Mates, Motors = new[] { motor }, Duration = 4, Fps = 90, Scale = 100 });
        Assert.Null(res.Stop);
        var phi = Motion.DegreesAbout(Motion.TurnPath(res, "A"), Z).Select(d => (d * Math.PI) / 180).ToArray();
        var output = Motion.DegreesAbout(Motion.TurnPath(res, "B"), u.Db).Select(d => (d * Math.PI) / 180).ToArray();
        // The closed form, unwrapped past ±90° and ±180°.
        var prev = 0.0; var acc = 0.0;
        var expected = phi.Select(f =>
        {
            var a = Math.Atan2(Math.Sin(f), Math.Cos(u.B) * Math.Cos(f));
            var d = a - prev;
            d -= 2 * Math.PI * JsRound(d / (2 * Math.PI));
            acc += d; prev = a;
            return acc;
        }).ToArray();
        H.CloseTo(2 * Math.PI, phi[360], 6);
        for (var i = 0; i < output.Length; i++) H.CloseTo(expected[i], output[i], 6);
        H.CloseTo(2 * Math.PI, output[360], 6);
        // Velocity ratio from the frames against cos β / (cos²β cos²φ + sin²φ).
        var w1 = Motion.Derivatives(res.Times, phi).D1; var w2 = Motion.Derivatives(res.Times, output).D1;
        foreach (var i in new[] { 0, 45, 90, 135, 200, 300 })
        {
            var f = phi[i]; var k = Math.Cos(u.B) / (Math.Pow(Math.Cos(u.B), 2) * Math.Pow(Math.Cos(f), 2) + Math.Pow(Math.Sin(f), 2));
            H.CloseTo(k, w2[i] / w1[i], 2);
        }
    }

    [Fact]
    public void AUniversalJointWithStraightShaftsTurns1To1AndCanHoldItsJointPoint()
    {
        var u = UJoint(0);
        var motor = new MotorInput { Id = "mo", Name = "RotaryMotor1", Kind = "rotary", On = u.Mates[0], At = Motion.ProfileOf("rotary", new ProfileValues { Profile = "constant", Speed = 120 }, 3) };
        var res = Motion.ComputeMotion(new MotionSetup { Bodies = u.Bodies, Mates = u.Mates, Motors = new[] { motor }, Duration = 3, Fps = 30, Scale = 100 });
        var a = Motion.DegreesAbout(Motion.TurnPath(res, "A"), Z); var b = Motion.DegreesAbout(Motion.TurnPath(res, "B"), Z);
        for (var i = 0; i < a.Length; i++) H.CloseTo(a[i], b[i], 6);
        H.CloseTo(360, a[90], 5);
        // Free shafts with a joint point 10 along a's axis: b's axis passes through it.
        var joint = Mate("universal", E("A", Axis(Vec3.Zero)), E("B", Axis(Vec3.Zero)), rel: AssemblySolver.RelativePlacement(At0, new Placement { P = new Vec3(3, 4, 30), Q = Vec.QAxisAngle(Y3, 0.4) }), by: "point", value: 10);
        var r = new MateSolver(new[] { Body("A", true), Body("B", false, new Vec3(3, 4, 30), Vec.QAxisAngle(Y3, 0.4)) }, new[] { joint }).Analyze();
        Assert.Equal(3, r.Dof);
        var pb = r.Placements["B"];
        var db = Vec.QRotate(pb.Q, Z);
        var off = Vec.Sub(new Vec3(0, 0, 10), pb.P);
        Assert.True(Vec.Len(new Vec3(off.Y * db.Z - off.Z * db.Y, off.Z * db.X - off.X * db.Z, off.X * db.Y - off.Y * db.X)) < 1e-6);
    }

    [Fact]
    public void AUniversalJointBetweenShaftsAt90DegreesIsRefusedOneAt89DegreesWorks()
    {
        var square = UJoint(90);
        var r = new MateSolver(square.Bodies, square.Mates).Analyze();
        Assert.Equal("error", r.Status);
        Assert.Matches("90" + (char)0xB0, r.Invalid[square.Mates[2].Id]);
        var steep = UJoint(89);
        var s = new MateSolver(steep.Bodies, steep.Mates).Analyze();
        Assert.Equal(0, s.Invalid.Count);
        Assert.Equal(1, s.Dof);
    }

    // ---- cam profiles from part faces ----

    private static FaceRef Ref(string name) => new() { Name = name, Sig = new FaceSig { Type = "x", C = Vec3.Zero, Area = 1 } };

    private static PartGeometry Lobed()
    {
        Vec3 DegR(double rr, double a, Vec3? c = null, double z = 0)
        {
            var cc = c ?? Vec3.Zero;
            return new Vec3(cc.X + rr * Math.Cos((a * Math.PI) / 180), cc.Y + rr * Math.Sin((a * Math.PI) / 180), z);
        }
        FaceInfo Cyl(string name, Vec3 c, double rr) => new() { Name = name, Type = "cylinder", Center = c, Area = 1, Axis = new AxisInfo { P = c, D = Z }, Radius = rr, Feature = "E1" };
        FaceInfo Flat(string name, Vec3 n, Vec3 c) => new() { Name = name, Type = "plane", Center = c, Area = 1, Normal = n, Feature = "E1" };
        EdgeInfo Arc(string name, int face, Vec3 c, double rr, double a0, double a1, double am) => new()
        {
            Name = name, Type = "circle", A = DegR(rr, a0, c), B = DegR(rr, a1, c), Mid = DegR(rr, am, c),
            Length = (rr * Math.Abs(a1 - a0) * Math.PI) / 180, Faces = new List<int> { face }, Center = c, Axis = Z, Radius = rr,
        };
        EdgeInfo Seg(string name, int face, Vec3 a, Vec3 b) => new()
        {
            Name = name, Type = "line", A = a, B = b, Mid = new Vec3((a.X + b.X) / 2, (a.Y + b.Y) / 2, 0), Length = Vec.Len(Vec.Sub(b, a)),
            Faces = new List<int> { face }, Dir = Vec.Normalize(Vec.Sub(b, a)),
        };
        // A lobed cam: base circle 20, nose 5 at 25, two flanks tangent to both.
        var t = (Math.Acos(0.6) * 180) / Math.PI;
        var nose = new Vec3(0, 25, 0);
        var faces = new List<FaceInfo>
        {
            Cyl("base", Vec3.Zero, 20), Cyl("nose", nose, 5),
            Flat("right", Vec.Normalize(DegR(1, 90 - t)), DegR(20, 90 - t)),
            Flat("left", Vec.Normalize(DegR(1, 90 + t)), DegR(20, 90 + t)),
        };
        var edges = new List<EdgeInfo>
        {
            Arc("e0", 0, Vec3.Zero, 20, 90 + t, 90 - t + 360, 270), Arc("e1", 1, nose, 5, 90 - t, 90 + t, 90),
            Seg("e2", 2, DegR(20, 90 - t), DegR(5, 90 - t, nose)), Seg("e3", 3, DegR(20, 90 + t), DegR(5, 90 + t, nose)),
        };
        // Where the sides meet, along the axis (base and right flank, right flank and nose, ...).
        var sides = new[] { (F: 0, G: 2, P: DegR(20, 90 - t)), (F: 2, G: 1, P: DegR(5, 90 - t, nose)), (F: 1, G: 3, P: DegR(5, 90 + t, nose)), (F: 3, G: 0, P: DegR(20, 90 + t)) };
        for (var k = 0; k < sides.Length; k++)
        {
            var s = Seg($"s{k}", sides[k].F, sides[k].P, new Vec3(sides[k].P.X, sides[k].P.Y, 10));
            s.Faces = new List<int> { sides[k].F, sides[k].G };
            edges.Add(s);
        }
        return new PartGeometry { Mesh = null, Bbox = null, Cones = new Dictionary<int, ConeAxis>(), Faces = faces, Edges = edges };
    }

    [Fact]
    public void ReadsArcsFromRoundFacesAndTheirEdgesCornersFromFlatFacesAndAnEccentricAsACircle()
    {
        var lobed = Lobed();
        var p = Compose.CamProfileOf(lobed, new[] { "base", "nose", "right", "left" }.Select(Ref).ToList(), "Cam<1>");
        Assert.IsType<ProfileGeo>(p);
        var prof = (ProfileGeo)p;
        Assert.Null(prof.Circle);
        Assert.True(prof.Concave < 1e-9);
        var up = AssemblySolver.ProfileSupport(prof, new Vec2(Vec.Dot(Y3, prof.U), Vec.Dot(Y3, prof.V)));
        var down = AssemblySolver.ProfileSupport(prof, new Vec2(-Vec.Dot(Y3, prof.U), -Vec.Dot(Y3, prof.V)));
        H.CloseTo(30, up, 9);
        H.CloseTo(20, down, 9);
        // Just the base face, whole: a circle.
        Vec3 DegR(double rr, double a, Vec3? c = null, double z = 0)
        {
            var cc = c ?? Vec3.Zero;
            return new Vec3(cc.X + rr * Math.Cos((a * Math.PI) / 180), cc.Y + rr * Math.Sin((a * Math.PI) / 180), z);
        }
        var wholeGeom = new PartGeometry
        {
            Faces = new List<FaceInfo> { new() { Name = "base", Type = "cylinder", Center = new Vec3(5, 0, 0), Area = 1, Axis = new AxisInfo { P = new Vec3(5, 0, 0), D = Z }, Radius = 20, Feature = "E1" } },
            Edges = new List<EdgeInfo>
            {
                new()
                {
                    Name = "e", Type = "circle", A = DegR(20, 0, new Vec3(5, 0, 0)), B = DegR(20, 0, new Vec3(5, 0, 0)), Mid = DegR(20, 180, new Vec3(5, 0, 0)),
                    Length = (20 * 360 * Math.PI) / 180, Faces = new List<int> { 0 }, Center = new Vec3(5, 0, 0), Axis = Z, Radius = 20,
                },
            },
        };
        var whole = Compose.CamProfileOf(wholeGeom, new[] { Ref("base") }, "Cam<1>");
        Assert.IsType<ProfileGeo>(whole);
        Assert.Equal(20.0, ((ProfileGeo)whole).Circle!.R);
        // An end face (across the axis) is not part of a profile.
        var withEnd = Lobed();
        withEnd.Faces.Add(new FaceInfo { Name = "end", Type = "plane", Center = new Vec3(0, 0, 10), Area = 1, Normal = Z, Feature = "E1" });
        var endResult = Compose.CamProfileOf(withEnd, new[] { Ref("base"), Ref("end") }, "Cam<1>");
        Assert.IsType<string>(endResult);
        Assert.Matches("one direction", (string)endResult);
    }

    [Fact]
    public void RefusesAProfileThatDoesNotGoAllTheWayRound()
    {
        var lobed = Lobed();
        foreach (var some in new[] { new[] { "base", "nose" }, new[] { "right", "left" }, new[] { "base", "nose", "right" } })
        {
            var res = Compose.CamProfileOf(lobed, some.Select(Ref).ToList(), "Cam<1>");
            Assert.IsType<string>(res);
            Assert.Matches("all the way round", (string)res);
        }
        Assert.IsType<ProfileGeo>(Compose.CamProfileOf(lobed, new[] { "left", "nose", "base", "right" }.Select(Ref).ToList(), "Cam<1>"));
    }
}
