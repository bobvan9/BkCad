// Ported from reference/everything/src/parametric/tests/solver.test.ts (AGPL-3.0-only).

using System.Diagnostics;
using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;

namespace BkCad.Parametric.Tests;

public class SolverTests
{
    private static SkPoint Pt(string id, double x, double y) => new() { Id = id, X = x, Y = y };
    private static SkLine Line(string id, string a, string b, bool? construction = null) => new() { Id = id, A = a, B = b, Construction = construction };

    private static SkConstraint C(string id, string type, params string[] refs) => new() { Id = id, Type = type, Refs = refs.ToList() };

    private static SkConstraint Dim(string id, string type, string[] refs, double value, bool? driven = null, int? sector = null)
        => new() { Id = id, Type = type, Refs = refs.ToList(), Value = value, At = new Vec2(0, 0), Name = id, Driven = driven, Sector = sector };

    private static double Value(SkConstraint d) => d.Value?.Number ?? double.NaN;

    private static SolveOptions Opts(Func<SkConstraint, double>? value = null, Drag? drag = null, bool analyze = true)
        => new() { ValueOf = value ?? Value, Drag = drag, Analyze = analyze };

    private static SolveResult Solve(List<SkEntity> ents, List<SkConstraint> cons, Func<SkConstraint, double>? value = null, Drag? drag = null, bool analyze = true)
        => Solver.SolveSketch(ents, cons, Opts(value, drag, analyze));

    private static SkPoint P(List<SkEntity> ents, string id) => ents.OfType<SkPoint>().First(e => e.Id == id);

    private static List<SkEntity> Rectangle() => new()
    {
        Pt("p1", 0.3, -0.2), Pt("p2", 9, 0.4), Pt("p3", 10.5, 6), Pt("p4", -0.4, 5),
        Line("l1", "p1", "p2"), Line("l2", "p2", "p3"), Line("l3", "p3", "p4"), Line("l4", "p4", "p1"),
    };

    [Fact]
    public void FullyDefinesADimensionedRectangleAnchoredAtTheOrigin()
    {
        var ents = Rectangle();
        var cons = new List<SkConstraint>
        {
            C("c1", "horizontal", "l1"),
            C("c2", "horizontal", "l3"),
            C("c3", "vertical", "l2"),
            C("c4", "vertical", "l4"),
            C("c5", "coincident", "p1", "O"),
            Dim("d1", "distance", new[] { "l1" }, 30),
            Dim("d2", "distance", new[] { "l2" }, 20),
        };
        var res = Solve(ents, cons);
        Assert.True(res.Converged);
        Assert.Equal(SketchStatus.full, res.Status);
        Assert.Equal(0, res.Dof);
        H.CloseTo(0, P(ents, "p1").X, 9);
        H.CloseTo(30, P(ents, "p3").X, 9);
        H.CloseTo(20, P(ents, "p3").Y, 9);
        Assert.Empty(res.FreeEntities);
    }

    [Fact]
    public void ReportsRemainingDegreesOfFreedomWhenUnderDefined()
    {
        var ents = Rectangle();
        var cons = new List<SkConstraint>
        {
            C("c1", "horizontal", "l1"),
            C("c2", "horizontal", "l3"),
            C("c3", "vertical", "l2"),
            C("c4", "vertical", "l4"),
        };
        var res = Solve(ents, cons);
        Assert.Equal(SketchStatus.under, res.Status);
        Assert.Equal(4, res.Dof);
        Assert.Contains("l1", res.FreeEntities);
    }

    [Fact]
    public void FlagsARedundantRelationAsOverDefinedAndBlamesTheLaterOne()
    {
        var ents = Rectangle();
        var cons = new List<SkConstraint>
        {
            C("c1", "horizontal", "l1"),
            C("c2", "horizontal", "l3"),
            C("c3", "vertical", "l2"),
            C("c4", "vertical", "l4"),
            C("c5", "parallel", "l1", "l3"),
        };
        var res = Solve(ents, cons);
        Assert.Equal(SketchStatus.over, res.Status);
        Assert.Contains("c5", res.BadConstraints);
        Assert.DoesNotContain("c1", res.BadConstraints);
    }

    [Fact]
    public void DetectsConflictingDimensions()
    {
        var ents = new List<SkEntity> { Pt("a", 0, 0), Pt("b", 10, 0), Line("l", "a", "b") };
        var cons = new List<SkConstraint>
        {
            C("c1", "coincident", "a", "O"),
            C("c2", "horizontal", "l"),
            Dim("d1", "distance", new[] { "l" }, 10),
            Dim("d2", "hdistance", new[] { "a", "b" }, 25),
        };
        var res = Solve(ents, cons);
        Assert.Equal(SketchStatus.over, res.Status);
        Assert.True(res.BadConstraints.Count > 0);
    }

    [Fact]
    public void SolvesTangencyBetweenALineAndACircle()
    {
        var ents = new List<SkEntity>
        {
            Pt("c", 0, 0), new SkCircle { Id = "circ", C = "c", R = 5 },
            Pt("a", -10, 7), Pt("b", 10, 7.5), Line("l", "a", "b"),
        };
        var cons = new List<SkConstraint>
        {
            C("c1", "coincident", "c", "O"),
            C("t", "tangent", "l", "circ"),
            C("h", "horizontal", "l"),
            Dim("r", "radius", new[] { "circ" }, 4),
        };
        var res = Solve(ents, cons);
        Assert.True(res.Converged);
        H.CloseTo(4, Math.Abs(P(ents, "a").Y), 7);
    }

    [Fact]
    public void KeepsArcEndPointsOnTheArcAndHonoursRadius()
    {
        var ents = new List<SkEntity>
        {
            Pt("c", 0, 0), Pt("a", 5, 0), Pt("b", 0, 6),
            new SkArc { Id = "arc", C = "c", A = "a", B = "b" },
        };
        var cons = new List<SkConstraint> { Dim("r", "radius", new[] { "arc" }, 8), C("f", "fix", "c") };
        var res = Solve(ents, cons);
        Assert.True(res.Converged);
        var a = P(ents, "a"); var b = P(ents, "b");
        H.CloseTo(8, double.Hypot(a.X, a.Y), 7);
        H.CloseTo(8, double.Hypot(b.X, b.Y), 7);
    }

    [Fact]
    public void DragsAnUnderDefinedPointWhileKeepingRelations()
    {
        var ents = new List<SkEntity> { Pt("a", 0, 0), Pt("b", 10, 0), Line("l", "a", "b") };
        var cons = new List<SkConstraint> { C("c1", "coincident", "a", "O"), C("h", "horizontal", "l") };
        var res = Solve(ents, cons, drag: Drag.Points(new() { "b" }, new() { new Vec2(20, 3) }));
        Assert.True(res.Converged);
        H.CloseTo(0, P(ents, "b").Y, 7);
        Assert.True(P(ents, "b").X > 10);
    }

    [Fact]
    public void SolvesAnglePerpendicularEqualAndMidpointRelationsTogether()
    {
        var ents = new List<SkEntity>
        {
            Pt("a", 0, 0), Pt("b", 9, 1), Line("l1", "a", "b"),
            Pt("c", 1, 0.5), Pt("d", 2, 8), Line("l2", "c", "d"),
            Pt("m", 4, 1),
        };
        var cons = new List<SkConstraint>
        {
            C("o", "coincident", "a", "O"),
            Dim("ang", "angle", new[] { "l1" }, 30),
            C("pp", "perpendicular", "l1", "l2"),
            C("eq", "equal", "l1", "l2"),
            C("mid", "midpoint", "m", "l1"),
            C("cc", "coincident", "c", "b"),
            Dim("len", "distance", new[] { "l1" }, 10),
        };
        var res = Solve(ents, cons);
        Assert.True(res.Converged);
        var b = P(ents, "b");
        H.CloseTo(30, Math.Atan2(b.Y, b.X) * 180 / Math.PI, 6);
        var d = P(ents, "d");
        H.CloseTo(10, double.Hypot(d.X - b.X, d.Y - b.Y), 6);
        var m = P(ents, "m");
        H.CloseTo(b.X / 2, m.X, 7);
        Assert.Equal(SketchStatus.full, res.Status);
    }

    [Fact]
    public void KeepsAShapeThatAConflictingRelationCannotBeAddedToAndBlamesOnlyThatRelation()
    {
        var ents = new List<SkEntity>
        {
            Pt("p1", 0, 0), Pt("p2", 20, 0), Pt("p3", 20, 10), Pt("p4", 0, 10),
            Line("l1", "p1", "p2"), Line("l2", "p2", "p3"), Line("l3", "p3", "p4"), Line("l4", "p4", "p1"),
            Pt("q1", 40, 0), Pt("q2", 45, 0), Line("m", "q1", "q2"),
        };
        var cons = new List<SkConstraint>
        {
            C("h1", "horizontal", "l1"), C("h2", "horizontal", "l3"),
            C("v1", "vertical", "l2"), C("v2", "vertical", "l4"),
            C("o", "coincident", "p1", "O"),
            Dim("w", "distance", new[] { "l1" }, 20), Dim("h", "distance", new[] { "l2" }, 10),
            C("eq", "equal", "l1", "l2"),
            Dim("m", "distance", new[] { "m" }, 8),
        };
        var res = Solve(ents, cons);
        Assert.Equal(SketchStatus.over, res.Status);
        Assert.Equal(new[] { "eq" }, res.Conflicting);
        double[] Corners() => new[] { "p1", "p2", "p3", "p4" }.SelectMany(id => { var p = P(ents, id); return new[] { p.X, p.Y }; }).ToArray();
        Assert.Equal(new[] { 0.0, 0, 20, 0, 20, 10, 0, 10 }, Corners());
        H.CloseTo(8, double.Hypot(P(ents, "q2").X - P(ents, "q1").X, P(ents, "q2").Y - P(ents, "q1").Y), 9);
        var drag = Solve(ents, cons, drag: Drag.Points(new() { "p3" }, new() { new Vec2(25, 14) }), analyze: false);
        Assert.Equal(new[] { "eq" }, drag.Conflicting);
        Assert.Equal(new[] { 0.0, 0, 20, 0, 20, 10, 0, 10 }, Corners());
    }

    [Fact]
    public void SolvesAConflictingAngleDirectlyInsteadOfSteppingTowardsIt()
    {
        var ents = new List<SkEntity>
        {
            Pt("a", 0, 0), Pt("b", 10, 0), Line("l1", "a", "b"),
            Pt("c", 0, 0), Pt("d", 0, 8), Line("l2", "c", "d"),
        };
        var cons = new List<SkConstraint>
        {
            C("f", "fix", "l1"),
            C("cc", "coincident", "c", "a"),
            C("pp", "perpendicular", "l1", "l2"),
            Dim("ang", "angle", new[] { "l1", "l2" }, 30),
        };
        var sys = new SketchSystem(ents, cons, Opts());
        var res = sys.Run();
        Assert.Equal(SketchStatus.over, res.Status);
        Assert.True(res.Conflicting.Count > 0);
        // One failed step, then the direct solve: not all sixteen steps.
        Assert.True(sys.SolveAllCalls < 5);
    }

    [Fact]
    public void EvaluatesEachDrivingDimensionOncePerSolveDraggingIncluded()
    {
        var ents = Rectangle();
        var cons = new List<SkConstraint>
        {
            C("c1", "horizontal", "l1"),
            C("c3", "vertical", "l2"),
            Dim("d1", "distance", new[] { "l1" }, 30),
            Dim("d2", "distance", new[] { "l2" }, 20),
            Dim("d3", "distance", new[] { "l3" }, 25, driven: true),
        };
        var calls = new Dictionary<string, int>();
        double Counted(SkConstraint d)
        {
            calls[d.Id] = calls.GetValueOrDefault(d.Id) + 1;
            return Value(d);
        }
        Solve(ents, cons, Counted);
        Assert.Equal(new[] { "d1", "d2" }, calls.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(new[] { 1, 1 }, new[] { "d1", "d2" }.Select(k => calls[k]));
        calls.Clear();
        Solve(ents, cons, Counted, Drag.Points(new() { "p3" }, new() { new Vec2(50, 40) }), analyze: false);
        Assert.Equal(new[] { "d1", "d2" }, calls.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(new[] { 1, 1 }, new[] { "d1", "d2" }.Select(k => calls[k]));
        H.CloseTo(30, double.Hypot(P(ents, "p2").X - P(ents, "p1").X, P(ents, "p2").Y - P(ents, "p1").Y), 6);
    }

    [Fact]
    public void ReportsADimensionWhoseValueDoesNotResolveAsAConflictAndSolvesTheRest()
    {
        var ents = Rectangle();
        var cons = new List<SkConstraint>
        {
            C("c1", "horizontal", "l1"),
            C("c2", "horizontal", "l3"),
            C("c3", "vertical", "l2"),
            C("c4", "vertical", "l4"),
            Dim("d1", "distance", new[] { "l1" }, 30),
            Dim("d2", "distance", new[] { "l2" }, double.NaN),
        };
        var res = Solve(ents, cons);
        Assert.Equal(SketchStatus.over, res.Status);
        Assert.Equal(new[] { "d2" }, res.Conflicting);
        H.CloseTo(30, P(ents, "p2").X - P(ents, "p1").X, 6);
        H.CloseTo(P(ents, "p2").Y, P(ents, "p1").Y, 9);
        Assert.True(ents.OfType<SkPoint>().All(p => double.IsFinite(p.X) && double.IsFinite(p.Y)));
    }

    [Theory]
    [InlineData(90.0, 0)]
    [InlineData(150.0, 0)]
    [InlineData(180.0, 0)]
    [InlineData(5.0, 0)]
    [InlineData(170.0, 1)]
    public void TurnsAFreeLineToAMuchLargerAngleWithoutStretchingIt(double v, int sector)
    {
        var ents = new List<SkEntity>
        {
            Pt("a", 0, 0), Pt("b", 10, 0), Line("l1", "a", "b"),
            Pt("c", 0, 0), Pt("d", 8, 5), Line("l2", "c", "d"),
        };
        var cons = new List<SkConstraint>
        {
            C("f", "fix", "l1"),
            C("cc", "coincident", "c", "a"),
            Dim("ang", "angle", new[] { "l1", "l2" }, v, sector: sector),
        };
        var before = double.Hypot(8, 5);
        var res = Solve(ents, cons);
        Assert.True(res.Converged);
        Assert.Equal(SketchStatus.under, res.Status);
        var d = P(ents, "d");
        Assert.True(double.Hypot(d.X, d.Y) / before > 0.9);
        Assert.True(double.Hypot(d.X, d.Y) / before < 1.25);
        var ang = Math.Abs(Math.Atan2(d.Y, d.X)) * 180 / Math.PI;
        H.CloseTo(v, sector != 0 ? 180 - ang : ang, 6);
    }

    [Fact]
    public void EnforcesSymmetryAboutACenterline()
    {
        var ents = new List<SkEntity>
        {
            Pt("a", 0, -10), Pt("b", 0, 10), Line("axis", "a", "b", construction: true),
            Pt("p", -3, 2), Pt("q", 5, 4),
        };
        var cons = new List<SkConstraint>
        {
            C("v", "vertical", "axis"),
            C("o", "coincident", "a", "O"),
            C("s", "symmetric", "p", "q", "axis"),
        };
        var res = Solve(ents, cons);
        Assert.True(res.Converged);
        var p = P(ents, "p"); var q = P(ents, "q");
        H.CloseTo(-q.X, p.X, 7);
        H.CloseTo(q.Y, p.Y, 7);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MakesTwoLinesSymmetricEndToNearerEnd(bool sameWay)
    {
        var ents = new List<SkEntity>
        {
            Pt("a", 0, -20), Pt("b", 0, 20), Line("axis", "a", "b", construction: true),
            Pt("p0", -10, 0), Pt("p1", -5, 5), Line("l1", "p0", "p1"),
            Pt("q0", sameWay ? 5 : 10.5, sameWay ? 5 : 0.3),
            Pt("q1", sameWay ? 10.5 : 5, sameWay ? 0.3 : 5),
            Line("l2", "q0", "q1"),
        };
        var cons = new List<SkConstraint>
        {
            C("v", "vertical", "axis"),
            C("o", "coincident", "a", "O"),
            C("s", "symmetric", "l1", "l2", "axis"),
        };
        var res = Solve(ents, cons);
        Assert.True(res.Converged);
        Assert.Empty(res.BadConstraints);
        var near = sameWay ? "q0" : "q1";
        var far = sameWay ? "q1" : "q0";
        H.CloseTo(-P(ents, "p0").X, P(ents, far).X, 7);
        H.CloseTo(-P(ents, "p1").X, P(ents, near).X, 7);
        Assert.True(P(ents, far).X > 9);
        Assert.True(P(ents, near).X < 6);
    }

    [Fact]
    public void KeepsTheGeometryWhenADimensionValueOverflowsTheSolver()
    {
        var ents = new List<SkEntity> { Pt("a", -15, -9), Pt("b", 15, -3), Line("l", "a", "b") };
        var res = Solve(ents, new List<SkConstraint> { Dim("d", "hdistance", new[] { "l" }, 1e300) });
        Assert.Equal(SketchStatus.over, res.Status);
        Assert.Equal(new[] { -15.0, -9, 15, -3 }, new[] { P(ents, "a").X, P(ents, "a").Y, P(ents, "b").X, P(ents, "b").Y });
    }

    [Fact]
    public void KeepsAPointCoincidentWithASplineOnTheSpline()
    {
        var ents = new List<SkEntity>
        {
            Pt("s0", 0, 0), Pt("s1", 10, 6), Pt("s2", 20, -2), Pt("s3", 30, 4),
            new SkSpline { Id = "sp", Pts = new() { "s0", "s1", "s2", "s3" } },
            Pt("q", 14, 3),
        };
        var cons = new List<SkConstraint>
        {
            C("f", "fix", "s0", "s1", "s2", "s3"),
            C("c", "coincident", "q", "sp"),
        };
        double OnSpline()
        {
            var ix = new SketchIndex(ents);
            return SketchGeom.DistanceToCurve(ix, ents[4], new Vec2(P(ents, "q").X, P(ents, "q").Y)).D;
        }
        var res = Solve(ents, cons);
        Assert.True(res.Converged);
        Assert.Equal(1, res.Dof);
        Assert.Empty(res.BadConstraints);
        Assert.True(OnSpline() < 1e-3);
        // Moving a spline point drags the coincident point along with the curve.
        cons.RemoveAt(0);
        var s1 = P(ents, "s1");
        res = Solve(ents, cons, drag: Drag.Points(new() { "s1" }, new() { new Vec2(s1.X, s1.Y + 8) }));
        Assert.True(res.Converged);
        H.CloseTo(14, P(ents, "s1").Y, 6);
        Assert.True(OnSpline() < 1e-3);
        var pts = new[] { "s0", "s1", "s2", "s3" }.Select(id => new Vec2(P(ents, id).X, P(ents, id).Y)).ToList();
        Assert.True(Math.Abs(SketchSystem.SplineSignedDist(new Vec2(P(ents, "q").X, P(ents, "q").Y), pts)) < 1e-9);
    }

    [Fact]
    public void MeasuresASignedDistanceToASplineThatIsSmoothPastItsEnds()
    {
        var pts = new List<Vec2> { new(0, 0), new(10, 0) };
        H.CloseTo(2, SketchSystem.SplineSignedDist(new Vec2(5, 2), pts), 9);
        H.CloseTo(-3, SketchSystem.SplineSignedDist(new Vec2(5, -3), pts), 9);
        H.CloseTo(1, SketchSystem.SplineSignedDist(new Vec2(15, 1), pts), 9);
    }

    [Fact]
    public void SolvesALargeChainedSketchQuickly()
    {
        var ents = new List<SkEntity>();
        var cons = new List<SkConstraint>();
        const int N = 120;
        for (var i = 0; i <= N; i++) ents.Add(Pt($"p{i}", i * 1.1, (i % 2) * 0.3));
        for (var i = 0; i < N; i++)
        {
            ents.Add(Line($"l{i}", $"p{i}", $"p{i + 1}"));
            cons.Add(C($"h{i}", "horizontal", $"l{i}"));
            cons.Add(Dim($"d{i}", "distance", new[] { $"l{i}" }, 2));
        }
        cons.Add(C("o", "coincident", "p0", "O"));
        var sw = Stopwatch.StartNew();
        var res = Solve(ents, cons);
        var ms = sw.Elapsed.TotalMilliseconds;
        Assert.True(res.Converged);
        Assert.Equal(SketchStatus.full, res.Status);
        H.CloseTo(2 * N, P(ents, $"p{N}").X, 6);
        Assert.True(ms < 1500);
    }

    [Fact]
    public void OrdersAClusterSoTheFactorisationStaysNarrow()
    {
        var ents = new List<SkEntity>();
        var cons = new List<SkConstraint>();
        const int N = 600;
        for (var i = 0; i < N; i++) ents.Add(Pt($"p{i}", 40 * Math.Cos((i / (double)N) * 2 * Math.PI), 40 * Math.Sin((i / (double)N) * 2 * Math.PI)));
        for (var i = 0; i < N; i++) ents.Add(Line($"l{i}", $"p{i}", $"p{(i + 1) % N}"));
        for (var i = 0; i < N; i += 2) cons.Add(C($"e{i}", "equal", $"l{i}", $"l{i + 1}"));
        for (var i = 0; i < N; i += 4) cons.Add(C($"h{i}", "horizontal", $"l{i}"));
        cons.Reverse();
        var sys = new SketchSystem(ents, cons, Opts());
        var clusters = sys.Clusters();
        Assert.Single(clusters);
        var eqs = clusters[0].Eqs;
        var seen = new Dictionary<int, int>();
        var envelope = 0;
        for (var i = 0; i < eqs.Count; i++)
        {
            var first = i;
            foreach (var v in eqs[i].Vars) if (seen.TryGetValue(v, out var s) && s < first) first = s;
            foreach (var v in eqs[i].Vars) if (!seen.ContainsKey(v)) seen[v] = i;
            envelope += i - first;
        }
        Assert.True(envelope < 10 * eqs.Count);
        var res = Solve(ents, cons, drag: Drag.Points(new() { "p1" }, new() { new Vec2(41, 3) }), analyze: false);
        Assert.True(res.Converged);
    }

    [Fact]
    public void AnalysesSeparateShapesEachOnTheirOwnWithTheSameVerdicts()
    {
        (List<SkEntity> Ents, List<SkConstraint> Cons) Shape(int k, List<SkConstraint>? extra = null)
        {
            var ents = Rectangle().Select(e => e switch
            {
                SkPoint p => (SkEntity)new SkPoint { Id = $"{p.Id}_{k}", X = p.X + 40 * k, Y = p.Y },
                SkLine l => new SkLine { Id = $"{l.Id}_{k}", A = $"{l.A}_{k}", B = $"{l.B}_{k}" },
                _ => e,
            }).ToList();
            var cons = new List<SkConstraint>
            {
                C($"h1_{k}", "horizontal", $"l1_{k}"), C($"h2_{k}", "horizontal", $"l3_{k}"),
                C($"v1_{k}", "vertical", $"l2_{k}"), C($"v2_{k}", "vertical", $"l4_{k}"),
            };
            if (extra != null) cons.AddRange(extra);
            return (ents, cons);
        }
        var a = Shape(0, new List<SkConstraint> { C("fix0", "fix", "p1_0"), Dim("w0", "distance", new[] { "l1_0" }, 30), Dim("t0", "distance", new[] { "l2_0" }, 20) });
        var b = Shape(1, new List<SkConstraint> { Dim("w1", "distance", new[] { "l1_1" }, 30), Dim("w1b", "distance", new[] { "l3_1" }, 30) });
        var c = Shape(2);
        var ents = a.Ents.Concat(b.Ents).Concat(c.Ents).Append(Pt("q", 200, 5)).ToList();
        var cons = a.Cons.Concat(b.Cons).Concat(c.Cons).Concat(new[]
        {
            C("fixq", "fix", "q"),
            Dim("qq", "distance", new[] { "q", "p1_0" }, double.Hypot(200, 5)),
        }).ToList();
        var res = Solve(ents, cons);
        Assert.Equal(new[] { "qq", "w1b" }, res.BadConstraints.OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(3 + 4, res.Dof);
        Assert.False(new[] { "l1_0", "l2_0", "l3_0", "l4_0", "q" }.Any(id => res.FreeEntities.Contains(id)));
        Assert.True(new[] { "l1_1", "l2_1", "l1_2", "p3_2" }.All(id => res.FreeEntities.Contains(id)));
        var many = new List<SkEntity>();
        var manyCons = new List<SkConstraint>();
        for (var k = 0; k < 1200; k++)
        {
            var s = Shape(k, new List<SkConstraint> { Dim($"w{k}", "distance", new[] { $"l1_{k}" }, 30) });
            many.AddRange(s.Ents);
            manyCons.AddRange(s.Cons);
        }
        var sw = Stopwatch.StartNew();
        var big = Solve(many, manyCons);
        var ms = sw.Elapsed.TotalMilliseconds;
        Assert.Equal(1200 * 3, big.Dof);
        Assert.True(ms < 4000);
    }

    [Fact]
    public void KeepsMemoryForALargeConnectedClusterInProportionToItsSize()
    {
        var ents = new List<SkEntity>();
        var cons = new List<SkConstraint>();
        const int N = 1000;
        for (var i = 0; i <= N; i++) ents.Add(Pt($"p{i}", i * 1.1, (i % 2) * 0.3));
        for (var i = 0; i < N; i++)
        {
            ents.Add(Line($"l{i}", $"p{i}", $"p{i + 1}"));
            cons.Add(C($"h{i}", "horizontal", $"l{i}"));
            cons.Add(Dim($"d{i}", "distance", new[] { $"l{i}" }, 2));
        }
        var largest = 0;
        SketchSystem.AllocObserver = n => largest = Math.Max(largest, n);
        SolveResult res;
        try
        {
            res = Solve(ents, cons, drag: Drag.Points(new() { $"p{N}" }, new() { new Vec2(3000, 5) }), analyze: false);
        }
        finally
        {
            SketchSystem.AllocObserver = null;
        }
        Assert.True(res.Converged);
        H.CloseTo(2 * N, P(ents, $"p{N}").X - P(ents, "p0").X, 6);
        Assert.True(largest < 50 * 2 * N);
    }

    [Fact]
    public void AnalysesALongDimensionedChainWithoutFillingTheReducedRows()
    {
        var ents = new List<SkEntity>();
        var cons = new List<SkConstraint>();
        const int N = 600;
        for (var i = 0; i <= N; i++) ents.Add(Pt($"p{i}", i * 2, 0));
        for (var i = 0; i < N; i++)
        {
            ents.Add(Line($"l{i}", $"p{i}", $"p{i + 1}"));
            cons.Add(C($"h{i}", "horizontal", $"l{i}"));
            cons.Add(Dim($"d{i}", "distance", new[] { $"l{i}" }, 2));
        }
        cons.Add(C("twice", "horizontal", "p0", $"p{N}"));
        var total = 0;
        SketchSystem.AllocObserver = n => total += n;
        SolveResult res;
        try
        {
            res = Solve(ents, cons);
        }
        finally
        {
            SketchSystem.AllocObserver = null;
        }
        // The horizontal chain already holds the end points level.
        Assert.Equal(new[] { "twice" }, res.BadConstraints);
        Assert.Equal(2, res.Dof);
        Assert.Equal(ents.Count, res.FreeEntities.Count);
        Assert.True(total < 20 * 2 * N);
    }

    [Fact]
    public void SolvesOneLongConnectedChainWithoutADenseFactorization()
    {
        var ents = new List<SkEntity>();
        var cons = new List<SkConstraint>();
        const int N = 400;
        for (var i = 0; i <= N; i++) ents.Add(Pt($"p{i}", i * 1.1, (i % 2) * 0.3));
        for (var i = 0; i < N; i++)
        {
            ents.Add(Line($"l{i}", $"p{i}", $"p{i + 1}"));
            cons.Add(C($"h{i}", i % 2 != 0 ? "horizontal" : "vertical", $"l{i}"));
            cons.Add(Dim($"d{i}", "distance", new[] { $"l{i}" }, 2));
        }
        cons.Add(C("o", "coincident", "p0", "O"));
        var sw = Stopwatch.StartNew();
        var res = Solve(ents, cons);
        var ms = sw.Elapsed.TotalMilliseconds;
        Assert.Equal(SketchStatus.full, res.Status);
        H.CloseTo(N, P(ents, $"p{N}").X, 6);
        H.CloseTo(N, P(ents, $"p{N}").Y, 6);
        Assert.True(ms < 1500);
    }
}
