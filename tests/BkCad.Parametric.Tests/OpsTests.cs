// Ported from reference/everything/src/parametric/tests/ops.test.ts (AGPL-3.0-only).

using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;
using static BkCad.Parametric.Sketch.SketchGeom;

namespace BkCad.Parametric.Tests;

public class OpsTests
{
    private static Vec2 V(double x, double y) => new(x, y);
    private static double Round6(double v) => Js.Round(v * 1e6) / 1e6;
    private static double Value(SkConstraint d) => d.Value?.Number ?? double.NaN;

    private static SolveOptions Opts(Func<SkConstraint, double>? value = null, Drag? drag = null)
        => new() { ValueOf = value ?? Value, Drag = drag };

    private static SolveResult Solve(SketchFeature s, Func<SkConstraint, double>? value = null, Drag? drag = null)
        => Solver.SolveSketch(s.Entities, s.Constraints, Opts(value, drag));

    private static SketchFeature Sk(IEnumerable<SkEntity> entities) => H.Sketch("S", entities.ToList());
    private static SketchFeature Sk(params SkEntity[] entities) => H.Sketch("S", entities.ToList());

    private static SkPoint Pt(string id, double x, double y, bool? construction = null) => new() { Id = id, X = x, Y = y, Construction = construction };
    private static SkLine Ln(string id, string a, string b, bool? construction = null) => new() { Id = id, A = a, B = b, Construction = construction };
    private static SkCircle Ci(string id, string c, double r, bool? construction = null) => new() { Id = id, C = c, R = r, Construction = construction };
    private static SkArc Ar(string id, string c, string a, string b, bool? construction = null) => new() { Id = id, C = c, A = a, B = b, Construction = construction };
    private static SkSpline Sp(string id, params string[] pts) => new() { Id = id, Pts = pts.ToList() };

    private static SkConstraint K(string id, string type, params string[] refs) => new() { Id = id, Type = type, Refs = refs.ToList() };
    private static SkConstraint D(string id, string type, string[] refs, Param value, double ax, double ay, string? name = null)
        => new() { Id = id, Type = type, Refs = refs.ToList(), Value = value, At = V(ax, ay), Name = name };

    private static List<SkEntity> CloneEntities(List<SkEntity> entities) => ParametricJson.Deserialize<List<SkEntity>>(ParametricJson.Serialize(entities));
    private static List<SkConstraint> CloneConstraints(List<SkConstraint> constraints) => ParametricJson.Deserialize<List<SkConstraint>>(ParametricJson.Serialize(constraints));
    private static string Snapshot(SketchFeature s) => ParametricJson.Serialize(s.Entities) + "\n" + ParametricJson.Serialize(s.Constraints);

    private static void AssertPoints(Vec2[]? actual, params Vec2[] expected)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Length, actual!.Length);
        for (var i = 0; i < expected.Length; i++) Assert.Equal(expected[i], actual[i]);
    }

    private static string PointsSnapshot(string json)
    {
        var restored = ParametricJson.Deserialize<List<SkEntity>>(json);
        return string.Join("|", restored.Select(e => e is SkPoint p ? $"[{Js.Round(p.X * 1e6)},{Js.Round(p.Y * 1e6)}]" : e.Id));
    }

    private static SketchFeature OnFixedLine()
    {
        var s = Sk(Pt("a", 0, 0), Pt("b", 0, 10), Ln("l1", "a", "b"), Pt("p8", 0, 3));
        s.Constraints.Add(K("f", "fix", "l1"));
        s.Constraints.Add(K("co", "coincident", "p8", "l1"));
        return s;
    }

    private static SketchFeature SplineSketch() => Sk(
        Pt("a", 20, 30), Pt("b", 40, 30), Pt("c", 60, 30),
        Sp("sp", "a", "b", "c"), Sp("sp2", "a", "c"),
        Ln("l", "a", "c"), Ci("circle", "a", 5),
        Pt("d", 20, 50), Ar("arc", "a", "b", "d"));

    // ---- relations ----

    [Fact]
    public void OffersRelationsThatFitTheSelection()
    {
        var s = Sk(H.Rect(0, 0, 10, 5, "r").Concat(new SkEntity[] { Pt("c0", 2, 2), Ci("circ", "c0", 1) }));
        Assert.Equal(new[] { "horizontal", "vertical", "fix" }, RelationKinds.AvailableRelations(s, new() { "rl0" }));
        Assert.Contains("perpendicular", RelationKinds.AvailableRelations(s, new() { "rl0", "rl1" }));
        Assert.Contains("tangent", RelationKinds.AvailableRelations(s, new() { "rl0", "circ" }));
        Assert.Equal(new[] { "coincident", "midpoint", "fix" }, RelationKinds.AvailableRelations(s, new() { "rp0", "rl1" }));
        Assert.Empty(RelationKinds.AvailableRelations(s, new() { "O" }));
    }

    [Fact]
    public void OffersNothingThatTiesACurveToItsOwnEndPointOrCentre()
    {
        var s = Sk(H.Rect(0, 0, 10, 5, "r").Concat(new SkEntity[]
        {
            Pt("c0", 2, 2), Ci("circ", "c0", 1),
            Pt("ac", 20, 0), Pt("aa", 25, 0), Pt("ab", 20, 5), Ar("arc", "ac", "aa", "ab"),
        }));
        Assert.Equal(new[] { "fix" }, RelationKinds.AvailableRelations(s, new() { "rp1", "rl1" }));
        Assert.Equal(new[] { "fix" }, RelationKinds.AvailableRelations(s, new() { "rl0", "rp1" }));
        Assert.Equal(new[] { "fix" }, RelationKinds.AvailableRelations(s, new() { "c0", "circ" }));
        Assert.Equal(new[] { "fix" }, RelationKinds.AvailableRelations(s, new() { "ac", "arc" }));
        Assert.Equal(new[] { "fix" }, RelationKinds.AvailableRelations(s, new() { "aa", "arc" }));
        Assert.Equal(new[] { "coincident", "concentric", "fix" }, RelationKinds.AvailableRelations(s, new() { "rp0", "circ" }));
        Assert.Equal(new[] { "coincident", "concentric", "fix" }, RelationKinds.AvailableRelations(s, new() { "c0", "arc" }));
        Assert.Equal(new[] { "fix" }, RelationKinds.AvailableRelations(s, new() { "rp0", "rp1", "rl0" }));
        Assert.Equal(new[] { "horizontal", "vertical", "fix" }, RelationKinds.AvailableRelations(s, new() { "rp0", "rp1" }));
        Assert.Equal(new[] { "horizontal", "vertical", "fix" }, RelationKinds.AvailableRelations(s, new() { "ac", "ab" }));
        Assert.Equal(new[] { "horizontal", "vertical", "coincident", "fix" }, RelationKinds.AvailableRelations(s, new() { "rp0", "rp2" }));
        Assert.Contains("symmetric", RelationKinds.AvailableRelations(s, new() { "rp0", "rp2", "rl0" }));
    }

    [Theory]
    [InlineData("axis", "l1", "l2")]
    [InlineData("l1", "axis", "l2")]
    [InlineData("l1", "l2", "axis")]
    [InlineData("axis", "p", "q")]
    [InlineData("p", "axis", "q")]
    public void MakesTheSelectionSymmetricAboutTheCenterlineWhateverTheSelectionOrder(string a, string b, string c)
    {
        var s = Sk(
            Pt("a", 0, -20), Pt("b", 0, 20), Ln("axis", "a", "b", construction: true),
            Pt("p0", -10, 0), Pt("p1", -5, 5), Ln("l1", "p0", "p1"),
            Pt("q0", 10, 0), Pt("q1", 5, 5), Ln("l2", "q0", "q1"),
            Pt("p", -3, 9), Pt("q", 3, 9));
        var ids = new List<string> { a, b, c };
        Assert.Contains("symmetric", RelationKinds.AvailableRelations(s, ids));
        var rels = RelationKinds.MakeRelations(s, "symmetric", ids, OpsIds.IdFactory(s));
        var rel = rels[0];
        Assert.Equal("axis", rel.Refs[2]);
        Assert.Equal(ids.OrderBy(x => x, StringComparer.Ordinal), rel.Refs.OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void OffersAPointOnASplineWhichTheSolverKeepsThere()
    {
        var s = Sk(
            Pt("s0", 0, 0), Pt("s1", 10, 6), Pt("s2", 20, 0),
            Sp("sp", "s0", "s1", "s2"), Pt("q", 9, 2));
        Assert.Equal(new[] { "coincident", "fix" }, RelationKinds.AvailableRelations(s, new() { "q", "sp" }));
        Assert.Equal(new[] { "fix" }, RelationKinds.AvailableRelations(s, new() { "s1", "sp" }));
        s.Constraints.AddRange(RelationKinds.MakeRelations(s, "coincident", new() { "q", "sp" }, OpsIds.IdFactory(s)));
        Assert.Empty(Solve(s).BadConstraints);
        var ix = new SketchIndex(s.Entities);
        Assert.True(SketchGeom.DistanceToCurve(ix, ix.Get("sp")!, ix.Pt("q")).D < 1e-3);
    }

    [Fact]
    public void CreatesOneHorizontalRelationPerLineAndSolvesThem()
    {
        var s = Sk(Pt("a", 0, 0), Pt("b", 5, 1), Ln("l1", "a", "b"),
            Pt("c", 0, 3), Pt("d", 5, 2), Ln("l2", "c", "d"));
        var rels = RelationKinds.MakeRelations(s, "horizontal", new() { "l1", "l2" }, OpsIds.IdFactory(s));
        Assert.Equal(2, rels.Count);
        s.Constraints.AddRange(rels);
        Solve(s);
        var ix = new SketchIndex(s.Entities);
        H.CloseTo(ix.Pt("a").Y, ix.Pt("b").Y, 9);
        Assert.Single(RelationKinds.RelationsOf(s, new() { "l1" }));
    }

    [Fact]
    public void ReplacesAPointOnLineCoincidentWithTheMidpointThatIncludesIt()
    {
        var s = OnFixedLine();
        Assert.Equal(1, Solve(s).Dof);
        var res = SketchOps.AddRelations(s, RelationKinds.MakeRelations(s, "midpoint", new() { "p8", "l1" }, OpsIds.IdFactory(s)));
        Assert.Equal(new[] { "co" }, res.Replaced.Select(r => r.C.Id));
        Assert.Equal(new[] { "fix", "midpoint" }, s.Constraints.Select(c => c.Type));
        var st = Solve(s);
        Assert.Equal(SketchStatus.full, st.Status);
        H.CloseTo(5, new SketchIndex(s.Entities).Pt("p8").Y, 9);
    }

    [Fact]
    public void LeavesOutACoincidentThatAnExistingMidpointAlreadyHoldsAndADuplicate()
    {
        var s = OnFixedLine();
        SketchOps.AddRelations(s, RelationKinds.MakeRelations(s, "midpoint", new() { "l1", "p8" }, OpsIds.IdFactory(s)));
        var again = SketchOps.AddRelations(s, RelationKinds.MakeRelations(s, "coincident", new() { "l1", "p8" }, OpsIds.IdFactory(s)));
        Assert.Empty(again.Added);
        Assert.Equal("midpoint", again.Skipped[0].By.Type);
        Assert.Empty(SketchOps.AddRelations(s, RelationKinds.MakeRelations(s, "midpoint", new() { "p8", "l1" }, OpsIds.IdFactory(s))).Added);
        Assert.Equal(SketchStatus.full, Solve(s).Status);
    }

    [Fact]
    public void ReplacesParallelWithCollinearAndHorizontalPointsWithCoincident()
    {
        var s = Sk(Pt("a", 0, 0), Pt("b", 5, 0), Ln("l1", "a", "b"),
            Pt("c", 6, 1), Pt("d", 9, 1), Ln("l2", "c", "d"));
        s.Constraints.Add(K("par", "parallel", "l1", "l2"));
        s.Constraints.Add(K("hz", "horizontal", "b", "c"));
        SketchOps.AddRelations(s, RelationKinds.MakeRelations(s, "collinear", new() { "l2", "l1" }, OpsIds.IdFactory(s)));
        SketchOps.AddRelations(s, RelationKinds.MakeRelations(s, "coincident", new() { "b", "c" }, OpsIds.IdFactory(s)));
        Assert.Equal(new[] { "coincident", "collinear" }, s.Constraints.Select(c => c.Type).OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void ReportsARedundantRelationApartFromAConflictingOne()
    {
        var s = OnFixedLine();
        s.Constraints.Add(K("mid", "midpoint", "p8", "l1"));
        var st = Solve(s);
        Assert.Equal(SketchStatus.over, st.Status);
        Assert.Single(st.BadConstraints);
        Assert.Empty(st.Conflicting);
    }

    // ---- deletion ----

    [Fact]
    public void RemovesCurvesWithTheirOrphanPointsAndDependentRelations()
    {
        var s = Sk(H.Rect(0, 0, 10, 5, "r"));
        s.Constraints.Add(K("h", "horizontal", "rl0"));
        OpsIds.DeleteItems(s, new[] { "rl0" });
        Assert.DoesNotContain(s.Entities, e => e.Id == "rl0");
        Assert.Contains(s.Entities, e => e.Id == "rp0");
        Assert.Empty(s.Constraints);
        OpsIds.DeleteItems(s, new[] { "rp0" });
        Assert.DoesNotContain(s.Entities, e => e is SkLine l && (l.A == "rp0" || l.B == "rp0"));
    }

    // ---- dimensions ----

    [Fact]
    public void ExplainsAZeroDistanceInsteadOfAddingItAsAnOverDefiningDimension()
    {
        var s = Sk(H.Rect(0, 0, 10, 5, "r").Concat(new SkEntity[]
        {
            Pt("on", 4, 0), Pt("off", 4, 2),
            Pt("q0", 12, 0), Pt("q1", 15, 0), Ln("col", "q0", "q1"),
            Pt("twin", 4, 2), Pt("cc", 4, 2), Ci("circ", "cc", 1),
        }));
        string? Reason(string[] ids) => SketchOps.ZeroDimensionReason(s, SketchOps.SmartDimension(s, ids.ToList(), V(5, -5))!);
        Assert.Matches("end of the line", Reason(new[] { "rl0", "rp0" })!);
        Assert.Matches("Coincident", Reason(new[] { "rl0", "on" })!);
        Assert.Matches("Collinear", Reason(new[] { "rl0", "col" })!);
        Assert.Matches("same place", Reason(new[] { "off", "twin" })!);
        Assert.Matches("Concentric", Reason(new[] { "off", "circ" })!);
        Assert.Null(Reason(new[] { "rl0", "off" }));
        Assert.Null(Reason(new[] { "rl0" }));
        Assert.Null(Reason(new[] { "rl0", "rl1" }));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("O")]
    [InlineData("l")]
    [InlineData("circle")]
    [InlineData("arc")]
    [InlineData("sp2")]
    public void RejectsUnsupportedSplineDimensionsPairedWithEitherOrder(string other)
    {
        var s = SplineSketch();
        foreach (var ids in new[] { new List<string> { "sp", other }, new List<string> { other, "sp" } })
            Assert.Null(SketchOps.SmartDimension(s, ids, V(80, 50)));
    }

    [Fact]
    public void StillDimensionsThePointsOfASpline()
    {
        var s = SplineSketch();
        var d = SketchOps.SmartDimension(s, new() { "a", "b" }, V(30, 50));
        Assert.NotNull(d);
        Assert.Equal("hdistance", d!.Type);
        Assert.Equal(new[] { "a", "b" }, d.Refs);
        H.CloseTo(20, d.Value, 9);
        Assert.Null(SketchOps.SmartDimension(s, new() { "sp" }, V(80, 50)));
    }

    [Fact]
    public void ChoosesHorizontalVerticalOrAlignedByLabelPlacement()
    {
        var s = Sk(Pt("a", 0, 0), Pt("b", 10, 5), Ln("l", "a", "b"));
        Assert.Equal("hdistance", SketchOps.SmartDimension(s, new() { "l" }, V(5, 20))?.Type);
        Assert.Equal("vdistance", SketchOps.SmartDimension(s, new() { "l" }, V(20, 2))?.Type);
        var aligned = SketchOps.SmartDimension(s, new() { "l" }, V(5, 2));
        Assert.Equal("distance", aligned?.Type);
        H.CloseTo(double.Hypot(10, 5), aligned!.Value, 9);
    }

    [Fact]
    public void MeasuresAnglesBetweenLinesAndDiametersOfCircles()
    {
        var s = Sk(
            Pt("a", 0, 0), Pt("b", 10, 0), Ln("l1", "a", "b"),
            Pt("c", 0, 0), Pt("d", 5, 5), Ln("l2", "c", "d"),
            Pt("cc", 20, 0), Ci("circ", "cc", 3));
        var ang = SketchOps.SmartDimension(s, new() { "l1", "l2" }, V(4, 1))!;
        Assert.Equal("angle", ang.Type);
        H.CloseTo(45, ang.Value, 9);
        var dia = SketchOps.SmartDimension(s, new() { "circ" }, V(25, 3))!;
        Assert.Equal("diameter", dia.Type);
        H.CloseTo(6, dia.Value, 9);
        H.CloseTo(20, SketchOps.MeasureDimension(s, new DimSpec { Type = "distance", Refs = new() { "circ", "a" } }), 9);
    }

    // ---- editing tools ----

    [Theory]
    [InlineData("line")]
    [InlineData("arc")]
    public void SplittingASlotByTrimmingMovesTheFarTangencyToTheNewPiece(string piece)
    {
        var s = Sk(
            Pt("ca", 10, 5), Pt("cb", 30, 5),
            Pt("p1", 10, 8), Pt("p2", 10, 2), Pt("q1", 30, 8), Pt("q2", 30, 2),
            Ln("l1", "p1", "q1"), Ln("l2", "q2", "p2"),
            Ar("arcB", "cb", "q2", "q1"), Ar("arcA", "ca", "p1", "p2"));
        s.Constraints.AddRange(new[]
        {
            K("t1", "tangent", "l1", "arcA"), K("t2", "tangent", "l1", "arcB"),
            K("t3", "tangent", "l2", "arcA"), K("t4", "tangent", "l2", "arcB"),
            K("eq", "equal", "arcA", "arcB"),
        });
        void Cut(string id, (double X, double Y) a, (double X, double Y) b) =>
            s.Entities.AddRange(new SkEntity[] { Pt($"{id}a", a.X, a.Y), Pt($"{id}b", b.X, b.Y), Ln(id, $"{id}a", $"{id}b") });
        if (piece == "line") { Cut("k1", (15, 0), (15, 12)); Cut("k2", (25, 0), (25, 12)); }
        else { Cut("k1", (0, 6), (8, 6)); Cut("k2", (0, 4), (8, 4)); }
        var before = Solver.SolveSketch(CloneEntities(s.Entities), s.Constraints, Opts());
        Assert.Empty(before.BadConstraints);
        var id = piece == "line" ? "l1" : "arcA";
        Assert.True(SketchOps.TrimAt(s, id, piece == "line" ? V(20, 8) : V(7, 5), OpsIds.IdFactory(s)));
        var copy = s.Entities.First(e => (e.T == "line" || e.T == "arc") && e.Id != id && !new[] { "l1", "l2", "arcA", "arcB", "k1", "k2" }.Contains(e.Id));
        var far = piece == "line" ? "t2" : "t3";
        Assert.Contains(copy.Id, s.Constraints.First(c => c.Id == far).Refs);
        Assert.Contains(id, s.Constraints.First(c => c.Id == "t1").Refs);
        var after = Solve(s);
        Assert.Empty(after.BadConstraints);
        Assert.Equal(SketchStatus.under, after.Status);
    }

    [Fact]
    public void TrimsALineBetweenTwoCrossingLines()
    {
        var s = Sk(
            Pt("a", 0, 0), Pt("b", 10, 0), Ln("h", "a", "b"),
            Pt("c", 3, -2), Pt("d", 3, 2), Ln("v1", "c", "d"),
            Pt("e", 7, -2), Pt("f", 7, 2), Ln("v2", "e", "f"));
        Assert.True(SketchOps.TrimAt(s, "h", V(5, 0), OpsIds.IdFactory(s)));
        var lines = s.Entities.OfType<SkLine>().Where(l => l.Id != "v1" && l.Id != "v2").ToList();
        Assert.Equal(2, lines.Count);
        var ix = new SketchIndex(s.Entities);
        var lengths = lines.Select(l => Math.Abs(ix.Pt(l.B).X - ix.Pt(l.A).X)).OrderBy(x => x).ToArray();
        H.CloseTo(3, lengths[0], 9);
        H.CloseTo(3, lengths[1], 9);
    }

    [Fact]
    public void TrimsACircleBetweenLinesThatEndWhereTheyTouchIt()
    {
        foreach (var (r, ang) in new[] { (3.1, 1.1), (10.0, 0.0), (12.7, 2.2), (0.37, 0.7) })
        {
            var cx = 1.234; var cy = -5.678;
            var nx = Math.Cos(ang); var ny = Math.Sin(ang);
            var tx = -ny; var ty = nx;
            var px = cx + r * nx; var py = cy + r * ny;
            var qx = cx - r * nx; var qy = cy - r * ny;
            var s = Sk(
                Pt("c", cx, cy), Ci("C", "c", r),
                Pt("a1", px + 20 * tx, py + 20 * ty), Pt("a2", px, py), Ln("L1", "a1", "a2"),
                Pt("b1", qx, qy), Pt("b2", qx + 20 * tx, qy + 20 * ty), Ln("L2", "b1", "b2"));
            Assert.True(SketchOps.TrimAt(s, "C", V(cx - r * tx, cy - r * ty), OpsIds.IdFactory(s)));
            var arc = s.Entities.First(e => e.Id == "C");
            Assert.Equal("arc", arc.T);
            var ix = new SketchIndex(s.Entities);
            H.CloseTo(Math.PI, SketchGeom.ArcAngles(ix, (SkArc)arc).Sweep, 6);
        }
    }

    [Fact]
    public void StopsATrimAtSketchPointsLyingOnACircleOrArcAsOnALine()
    {
        var s = Sk(Pt("o", 0, 0), Ci("C", "o", 10), Pt("q1", 10, 0), Pt("q2", 0, 10));
        s.Constraints.Add(K("k1", "coincident", "q1", "C"));
        s.Constraints.Add(K("k2", "coincident", "q2", "C"));
        Assert.True(SketchOps.TrimAt(s, "C", V(7.07, 7.07), OpsIds.IdFactory(s)));
        var arc = (SkArc)s.Entities.First(e => e.Id == "C");
        var ix = new SketchIndex(s.Entities);
        H.CloseTo(1.5 * Math.PI, SketchGeom.ArcAngles(ix, arc).Sweep, 9);
        s.Entities.Add(Pt("q3", -10, 0));
        Assert.True(SketchOps.TrimAt(s, "C", V(0, -10), OpsIds.IdFactory(s)));
        var left = s.Entities.Where(e => e.T == "arc").ToList();
        Assert.Single(left);
        H.CloseTo(Math.PI / 2, SketchGeom.ArcAngles(new SketchIndex(s.Entities), (SkArc)left[0]).Sweep, 9);
    }

    [Fact]
    public void KeepsACurveTrimmedAtASketchPointEndingOnThatPoint()
    {
        var s = Sk(
            Pt("a", 0, 0), Pt("b", 10, 0), Ln("l", "a", "b"),
            Pt("q", 4, 0),
            Pt("o", 30, 0), Ci("C", "o", 5),
            Pt("q1", 35, 0), Pt("q2", 25, 0));
        s.Constraints.AddRange(new[]
        {
            K("k", "coincident", "q", "l"),
            K("k1", "coincident", "q1", "C"),
            K("k2", "coincident", "q2", "C"),
        });
        Assert.True(SketchOps.TrimAt(s, "l", V(8, 0), OpsIds.IdFactory(s)));
        Assert.True(SketchOps.TrimAt(s, "C", V(30, 5), OpsIds.IdFactory(s)));
        Assert.Equal(new[] { "l", "C" }, s.Entities.Where(e => e.T != "point").Select(e => e.Id));
        string[] Ends(string id)
        {
            var e = s.Entities.First(x => x.Id == id);
            return e is SkLine ln ? new[] { ln.A, ln.B } : new[] { ((SkArc)e).A, ((SkArc)e).B };
        }
        bool Tied(string p) => s.Constraints.Any(c => c.Type == "coincident" && c.Refs.Contains(p) && c.Refs.Any(r => Ends("l").Contains(r) || Ends("C").Contains(r)));
        Assert.True(new[] { "q", "q1", "q2" }.All(Tied));
        Assert.DoesNotContain(s.Constraints, c => new[] { "k", "k1", "k2" }.Contains(c.Id));
        var r = Solver.SolveSketch(s.Entities, s.Constraints, Opts(drag: Drag.Points(new() { "q", "q1" }, new() { V(5, 1), V(30, 5) })));
        Assert.Empty(r.BadConstraints);
        var ix = new SketchIndex(s.Entities);
        H.CloseTo(5, ix.Pt(Ends("l")[1]).X, 6);
        H.CloseTo(1, ix.Pt(Ends("l")[1]).Y, 6);
        Assert.True(Vec.Dist2(ix.Pt(Ends("C")[0]), V(30, 5)) < 1e-6 || Vec.Dist2(ix.Pt(Ends("C")[1]), V(30, 5)) < 1e-6);
    }

    [Fact]
    public void TrimsALineAcrossAHoleFromOneSideToTheOtherNotToTheHoleCentreOnIt()
    {
        var s = Sk(
            Pt("a", -10, 0), Pt("b", 10, 0), Ln("h", "a", "b"),
            Pt("o", 0, 0), Ci("C", "o", 3));
        s.Constraints.Add(K("m", "midpoint", "o", "h"));
        AssertPoints(SketchOps.TrimPreview(s, "h", V(1, 0)), V(-3, 0), V(3, 0));
        Assert.True(SketchOps.TrimAt(s, "h", V(1, 0), OpsIds.IdFactory(s)));
        var ix = new SketchIndex(s.Entities);
        var spans = s.Entities.OfType<SkLine>().Select(l =>
            new[] { ix.Pt(l.A).X, ix.Pt(l.B).X }.OrderBy(v => v).Select(v => Math.Round(v * 1e9) / 1e9).ToArray()).ToList();
        Assert.Equal(2, spans.Count);
        Assert.Equal(new[] { -10.0, -3.0 }, spans[0]);
        Assert.Equal(new[] { 3.0, 10.0 }, spans[1]);
        var t = Sk(
            Pt("a", -10, 0), Pt("b", 10, 0), Ln("h", "a", "b"),
            Pt("o", 0, 0), Ci("C", "o", 3),
            Pt("up", 0, 2), Ln("radius", "o", "up"));
        AssertPoints(SketchOps.TrimPreview(t, "h", V(1, 0)), V(0, 0), V(3, 0));
    }

    [Fact]
    public void PreviewsExactlyThePieceATrimRemoves()
    {
        List<SkEntity> Ents() => new()
        {
            Pt("a", 0, 0), Pt("b", 10, 0), Ln("h", "a", "b"),
            Pt("c", 3, -6), Pt("d", 3, 6), Ln("v1", "c", "d"),
            Pt("e", 7, -6), Pt("f", 7, 6), Ln("v2", "e", "f"),
            Pt("o", 20, 0), Ci("circ", "o", 4),
            Pt("g", 22, -6), Pt("i", 22, 6), Ln("v3", "g", "i"),
            Pt("j", 18, -6), Pt("k", 18, 6), Ln("v4", "j", "k"),
            Pt("lone", 40, 0), Pt("p2", 50, 0), Ln("away", "lone", "p2"),
        };
        var s = Sk(Ents());
        void Close(Vec2[]? got, params (double X, double Y)[] want)
        {
            Assert.NotNull(got);
            Assert.Equal(want.Length, got!.Length);
            for (var i = 0; i < want.Length; i++)
            {
                H.CloseTo(want[i].X, got[i].X, 9);
                H.CloseTo(want[i].Y, got[i].Y, 9);
            }
        }
        Close(SketchOps.TrimPreview(s, "h", V(5, 0)), (3, 0), (7, 0));
        Close(SketchOps.TrimPreview(s, "h", V(9.5, 0)), (7, 0), (10, 0));
        Close(SketchOps.TrimPreview(s, "away", V(45, 0)), (40, 0), (50, 0));
        Assert.Null(SketchOps.TrimPreview(s, "h", V(3, 0)));
        var arc = SketchOps.TrimPreview(s, "circ", V(24, 0));
        Assert.NotNull(arc);
        foreach (var p in arc!)
        {
            H.CloseTo(4, double.Hypot(p.X - 20, p.Y), 9);
            Assert.True(p.X > 22 - 1e-9);
        }
        H.CloseTo(24, arc!.Max(p => p.X), 1);
        Assert.True(SketchOps.TrimAt(s, "circ", V(24, 0), OpsIds.IdFactory(s)));
        var ix = new SketchIndex(s.Entities);
        var left = (SkArc)ix.Get("circ")!;
        H.CloseTo(arc[^1].X, ix.Pt(left.A).X, 9);
        H.CloseTo(arc[^1].Y, ix.Pt(left.A).Y, 9);
        H.CloseTo(arc[0].X, ix.Pt(left.B).X, 9);
        H.CloseTo(arc[0].Y, ix.Pt(left.B).Y, 9);
        var part = SketchOps.TrimPreview(s, "circ", V(16, 0));
        Assert.NotNull(part);
        foreach (var p in part!)
        {
            H.CloseTo(4, double.Hypot(p.X - 20, p.Y), 9);
            Assert.True(p.X < 18 + 1e-9);
        }
        H.CloseTo(16, part!.Min(p => p.X), 1);
    }

    [Theory]
    [InlineData(10.0)]
    [InlineData(1e6)]
    [InlineData(1e9)]
    public void TrimsOneUnitFromEitherEndOfALineOfLength(double length)
    {
        foreach (var atStart in new[] { false, true })
            foreach (var reverse in new[] { false, true })
            {
                var x = atStart ? 1 : length - 1;
                var s = Sk(
                    Pt("a", 0, 0), Pt("b", length, 0),
                    Ln("h", reverse ? "b" : "a", reverse ? "a" : "b"),
                    Pt("c", x, -2), Pt("d", x, 2), Ln("v", "c", "d"));
                Assert.True(SketchOps.TrimAt(s, "h", V(atStart ? 0.5 : length - 0.5, 0), OpsIds.IdFactory(s)));
                var line = s.Entities.First(e => e.Id == "h");
                Assert.Equal("line", line.T);
                var l = (SkLine)line;
                var ix = new SketchIndex(s.Entities);
                var xs = new[] { ix.Pt(l.A).X, ix.Pt(l.B).X }.OrderBy(v => v).ToArray();
                H.CloseTo(atStart ? 1 : 0, xs[0], 6);
                H.CloseTo(atStart ? length : length - 1, xs[1], 6);
                Assert.Equal(SketchStatus.under, Solve(s).Status);
            }
    }

    [Theory]
    [InlineData(10.0)]
    [InlineData(1e6)]
    [InlineData(1e9)]
    public void TrimsNearEitherEndOfAnArcOfRadius(double radius)
    {
        foreach (var atStart in new[] { false, true })
        {
            var s = Sk(
                Pt("o", 0, 0),
                Pt("a", radius, 0), Pt("b", 0, radius),
                Ar("arc", "o", "a", "b"),
                Pt("c", atStart ? radius - 2 : 1, atStart ? 1 : radius - 2),
                Pt("d", atStart ? radius + 2 : 1, atStart ? 1 : radius + 2),
                Ln("l", "c", "d"));
            var angle = atStart ? 0.5 / radius : Math.PI / 2 - 0.5 / radius;
            Assert.True(SketchOps.TrimAt(s, "arc", V(radius * Math.Cos(angle), radius * Math.Sin(angle)), OpsIds.IdFactory(s)));
            var arcEnt = s.Entities.First(e => e.Id == "arc");
            Assert.Equal("arc", arcEnt.T);
            var arc = (SkArc)arcEnt;
            var ix = new SketchIndex(s.Entities);
            var end = ix.Pt(atStart ? arc.A : arc.B);
            H.CloseTo(1, atStart ? end.Y : end.X, 6);
            H.CloseTo(Math.Sqrt(radius * radius - 1), atStart ? end.X : end.Y, 6);
            Assert.Equal(atStart ? "b" : "a", atStart ? arc.B : arc.A);
            Assert.Equal(SketchStatus.under, Solve(s).Status);
        }
    }

    [Fact]
    public void RetainsAValidNearEndCutOnAVeryShortLine()
    {
        var s = Sk(
            Pt("a", 0, 0), Pt("b", 1e-4, 0),
            Ln("h", "a", "b"),
            Pt("c", 1e-8, -1), Pt("d", 1e-8, 1),
            Ln("v", "c", "d"));
        Assert.True(SketchOps.TrimAt(s, "h", V(0, 0), OpsIds.IdFactory(s)));
        var line = s.Entities.First(e => e.Id == "h");
        Assert.Equal("line", line.T);
        H.CloseTo(1e-8, new SketchIndex(s.Entities).Pt(((SkLine)line).A).X, 12);
    }

    [Theory]
    [InlineData(10.0)]
    [InlineData(1e9)]
    public void IgnoresEndpointAndOutOfSegmentCutsOnALineOfLength(double length)
    {
        var ents = new List<SkEntity>
        {
            Pt("a", 0, 0), Pt("b", length, 0), Ln("h", "a", "b"),
        };
        var xs = new[] { -0.1, 0.0, length, length + 0.1 };
        for (var i = 0; i < xs.Length; i++)
            ents.AddRange(new SkEntity[] { Pt($"a{i}", xs[i], -1), Pt($"b{i}", xs[i], 1), Ln($"l{i}", $"a{i}", $"b{i}") });
        var s = Sk(ents);
        Assert.True(SketchOps.TrimAt(s, "h", V(length / 2, 0), OpsIds.IdFactory(s)));
        Assert.DoesNotContain(s.Entities, e => e.Id == "h");
        Assert.Equal(4, s.Entities.Count(e => e.T == "line"));
    }

    [Theory]
    [InlineData(10.0)]
    [InlineData(1e9)]
    public void DoesNotDeleteASplineWhenPartialTrimmingIsUnsupported(double length)
    {
        var s = Sk(
            Pt("a", 0, 0), Pt("b", length, 0),
            Sp("spline", "a", "b"),
            Pt("c", 1, -1), Pt("d", 1, 1),
            Ln("v", "c", "d"));
        var before = Snapshot(s);
        Assert.False(SketchOps.TrimAt(s, "spline", V(0.5, 0), OpsIds.IdFactory(s)));
        Assert.Equal(before, Snapshot(s));
    }

    [Theory]
    [InlineData("line")]
    [InlineData("arc")]
    [InlineData("circle")]
    public void LeavesACurveUnchangedWhenTrimClicksExactlyOnAnInteriorCut(string type)
    {
        var entities = new List<SkEntity>
        {
            Pt("o", 0, 0),
            Pt("a", 5, 0), Pt("b", -5, 0),
            Pt("c", 0, -10), Pt("d", 0, 10),
            Ln("cut", "c", "d"),
        };
        if (type == "line") entities.Add(Ln("target", "a", "b"));
        else if (type == "arc") entities.Add(Ar("target", "o", "a", "b"));
        else entities.Add(Ci("target", "o", 5));
        var s = Sk(entities);
        var before = Snapshot(s);
        Assert.False(SketchOps.TrimAt(s, "target", V(0, type == "line" ? 0 : 5), OpsIds.IdFactory(s)));
        Assert.Equal(before, Snapshot(s));
    }

    [Fact]
    public void DoesNotTrimAcrossAnExactClickedCutBetweenTwoOtherCuts()
    {
        var ents = new List<SkEntity>
        {
            Pt("a", 0, 0), Pt("b", 10, 0),
            Ln("h", "a", "b"),
        };
        var xs = new[] { 3.0, 5.0, 7.0 };
        for (var i = 0; i < xs.Length; i++)
            ents.AddRange(new SkEntity[] { Pt($"a{i}", xs[i], -2), Pt($"b{i}", xs[i], 2), Ln($"l{i}", $"a{i}", $"b{i}") });
        var s = Sk(ents);
        var before = Snapshot(s);
        Assert.False(SketchOps.TrimAt(s, "h", V(5, 0), OpsIds.IdFactory(s)));
        Assert.Equal(before, Snapshot(s));
    }

    [Theory]
    [InlineData(-1e-6)]
    [InlineData(1e-6)]
    public void StillTrimsTheClickedSideJustFromAnIntersection(double offset)
    {
        var s = Sk(
            Pt("a", -5, 0), Pt("b", 5, 0),
            Ln("h", "a", "b"),
            Pt("c", 0, -10), Pt("d", 0, 10),
            Ln("cut", "c", "d"));
        Assert.True(SketchOps.TrimAt(s, "h", V(offset, 0), OpsIds.IdFactory(s)));
        var line = s.Entities.First(e => e.Id == "h");
        Assert.Equal("line", line.T);
        var l = (SkLine)line;
        var ix = new SketchIndex(s.Entities);
        Assert.Equal(offset < 0 ? 0 : -5, ix.Pt(l.A).X);
        Assert.Equal(offset < 0 ? 5 : 0, ix.Pt(l.B).X);
    }

    [Fact]
    public void KeepsBothPiecesOfALineSplitByTrimmingOnOneLine()
    {
        var s = Sk(
            Pt("a", 0, 0), Pt("b", 10, 0), Ln("h", "a", "b"),
            Pt("c", 3, -2), Pt("d", 3, 2), Ln("v1", "c", "d"),
            Pt("e", 7, -2), Pt("f", 7, 2), Ln("v2", "e", "f"));
        s.Constraints.Add(K("hz", "horizontal", "h"));
        s.Constraints.Add(K("o", "coincident", "a", "O"));
        var before = Solve(s).Dof;
        Assert.True(SketchOps.TrimAt(s, "h", V(5, 0), OpsIds.IdFactory(s)));
        var res = Solver.SolveSketch(s.Entities, s.Constraints, Opts(drag: Drag.Points(new() { "b" }, new() { V(12, 4) })));
        Assert.True(res.Converged);
        H.CloseTo(0, new SketchIndex(s.Entities).Pt("b").Y, 6);
        Assert.Equal(before, Solve(s).Dof);
    }

    [Fact]
    public void KeepsBothPiecesOfASplitArcOnOneCircle()
    {
        var s = Sk(
            Pt("o", 0, 0), Pt("pa", 5, 0), Pt("pb", -5, 0),
            Ar("arc", "o", "pa", "pb"),
            Pt("c", -1, -8), Pt("d", -1, 8), Ln("v1", "c", "d"),
            Pt("e", 1, -8), Pt("f", 1, 8), Ln("v2", "e", "f"));
        Assert.True(SketchOps.TrimAt(s, "arc", V(0, 5), OpsIds.IdFactory(s)));
        var res = Solver.SolveSketch(s.Entities, s.Constraints, Opts(drag: Drag.Points(new() { "pb" }, new() { V(-8, 0) })));
        Assert.True(res.Converged);
        var ix = new SketchIndex(s.Entities);
        var arcs = s.Entities.OfType<SkArc>().ToList();
        Assert.Equal(2, arcs.Count);
        H.CloseTo(SketchGeom.ArcRadius(ix, arcs[1]), SketchGeom.ArcRadius(ix, arcs[0]), 6);
    }

    [Fact]
    public void KeepsATrimmedLineTrimmedAndItsNewEndOnTheCuttingLine()
    {
        var s = Sk(
            Pt("a", 0, 0), Pt("b", 10, 0), Ln("h", "a", "b"),
            Pt("c", 3, -2), Pt("d", 3, 2), Ln("v", "c", "d"));
        s.Constraints.Add(D("len", "distance", new[] { "h" }, 10, 5, -3, "D1"));
        Assert.True(SketchOps.TrimAt(s, "h", V(8, 0), OpsIds.IdFactory(s)));
        Assert.DoesNotContain(s.Constraints, c => c.Id == "len");
        Solve(s);
        var h = (SkLine)s.Entities.First(e => e.Id == "h");
        var p = new SketchIndex(s.Entities).Pt(h.B);
        H.CloseTo(3, p.X, 9);
        H.CloseTo(0, p.Y, 9);
        var res = Solver.SolveSketch(s.Entities, s.Constraints, Opts(drag: Drag.Points(new() { "c", "d" }, new() { V(5, -2), V(5, 2) })));
        Assert.True(res.Converged);
        H.CloseTo(5, new SketchIndex(s.Entities).Pt(h.B).X, 6);
    }

    [Theory]
    [InlineData("one tangent")]
    [InlineData("split tangent")]
    [InlineData("two tangent curves")]
    public void CountsARepeatedCircleIntersectionOnce(string cutters)
    {
        var entities = new List<SkEntity>
        {
            Pt("o", 0, 0), Ci("circ", "o", 5),
            Pt("a", 5, -10), Pt("b", 5, 0),
            Pt("d", 5, 10), Ln("l", "a", "b"),
        };
        if (cutters == "split tangent") entities.Add(Ln("l2", "b", "d"));
        if (cutters == "two tangent curves") entities.AddRange(new SkEntity[] { Pt("o2", 10, 0), Ci("circ2", "o2", 5) });
        var s = Sk(entities);
        Assert.True(SketchOps.TrimAt(s, "circ", V(-5, 0), OpsIds.IdFactory(s)));
        Assert.DoesNotContain(s.Entities, e => e.Id == "circ");
        Assert.DoesNotContain(s.Entities, e => e.T == "arc");
        Assert.Equal("line", s.Entities.First(e => e.Id == "l").T);
    }

    [Fact]
    public void MergesRoundoffSizedDuplicateCircleCutsAcrossTheAngleSeam()
    {
        var ents = new List<SkEntity> { Pt("o", 0, 0), Ci("circ", "o", 5) };
        foreach (var (y, i) in new[] { (-4e-15, 0), (4e-15, 1) })
            ents.AddRange(new SkEntity[] { Pt($"a{i}", 4, y), Pt($"b{i}", 6, y), Ln($"l{i}", $"a{i}", $"b{i}") });
        var s = Sk(ents);
        Assert.True(SketchOps.TrimAt(s, "circ", V(-5, 0), OpsIds.IdFactory(s)));
        Assert.DoesNotContain(s.Entities, e => e.Id == "circ");
    }

    [Fact]
    public void RetainsTheCorrectArcWhenBothDistinctCircleCutsAreReportedTwice()
    {
        var s = Sk(
            Pt("o", 0, 0), Ci("circ", "o", 5),
            Pt("a", -10, 0), Pt("b", 10, 0),
            Ln("l1", "a", "b"), Ln("l2", "b", "a"));
        Assert.True(SketchOps.TrimAt(s, "circ", V(0, 5), OpsIds.IdFactory(s)));
        var arc = s.Entities.First(e => e.Id == "circ");
        Assert.Equal("arc", arc.T);
        var ix = new SketchIndex(s.Entities);
        H.CloseTo(-5, ix.Pt(((SkArc)arc).A).X, 9);
        H.CloseTo(5, ix.Pt(((SkArc)arc).B).X, 9);
        Assert.Equal(2, s.Constraints.Count(c => c.Type == "coincident"));
        Assert.Equal(SketchStatus.under, Solve(s).Status);
    }

    [Fact]
    public void RetainsDistinctCutsOnATinyCircle()
    {
        var radius = 1e-8;
        var s = Sk(
            Pt("o", 0, 0), Ci("circ", "o", radius),
            Pt("a", -2 * radius, 0), Pt("b", 2 * radius, 0),
            Ln("l", "a", "b"));
        Assert.True(SketchOps.TrimAt(s, "circ", V(0, radius), OpsIds.IdFactory(s)));
        var arc = s.Entities.First(e => e.Id == "circ");
        Assert.Equal("arc", arc.T);
        var ix = new SketchIndex(s.Entities);
        H.CloseTo(-radius, ix.Pt(((SkArc)arc).A).X, 15);
        H.CloseTo(radius, ix.Pt(((SkArc)arc).B).X, 15);
    }

    [Fact]
    public void RetainsCloseButPhysicallyDistinctCutsOnALargeCircle()
    {
        var radius = 1e9;
        var ents = new List<SkEntity> { Pt("o", 0, 0), Ci("circ", "o", radius) };
        foreach (var (y, i) in new[] { (-0.1, 0), (0.1, 1) })
            ents.AddRange(new SkEntity[] { Pt($"a{i}", radius - 1, y), Pt($"b{i}", radius + 1, y), Ln($"l{i}", $"a{i}", $"b{i}") });
        var s = Sk(ents);
        Assert.True(SketchOps.TrimAt(s, "circ", V(radius, 0), OpsIds.IdFactory(s)));
        var arc = s.Entities.First(e => e.Id == "circ");
        Assert.Equal("arc", arc.T);
        var ix = new SketchIndex(s.Entities);
        H.CloseTo(0.1, ix.Pt(((SkArc)arc).A).Y, 6);
        H.CloseTo(-0.1, ix.Pt(((SkArc)arc).B).Y, 6);
        Assert.Equal(2, s.Constraints.Count(c => c.Type == "coincident"));
    }

    [Theory]
    [InlineData(10.0)]
    [InlineData(1e9)]
    public void TrimsACircleIntoAnArcWhoseEndsStayOnACuttingLine(double length)
    {
        var s = Sk(
            Pt("o", 0, 0), Ci("circ", "o", 5),
            Pt("c", -length, 3), Pt("d", length, 3), Ln("l", "c", "d"));
        Assert.True(SketchOps.TrimAt(s, "circ", V(0, 5), OpsIds.IdFactory(s)));
        var arc = s.Entities.First(e => e.Id == "circ");
        Assert.Equal("arc", arc.T);
        Assert.Equal(2, s.Constraints.Count(c => c.Type == "coincident" && c.Refs[1] == "l"));
        Assert.Equal(SketchStatus.under, Solve(s).Status);
        var ix = new SketchIndex(s.Entities);
        var ends = new[] { ix.Pt(((SkArc)arc).A), ix.Pt(((SkArc)arc).B) }.OrderBy(p => p.X).ToArray();
        H.CloseTo(-4, ends[0].X, 6);
        H.CloseTo(4, ends[1].X, 6);
        foreach (var point in ends) H.CloseTo(3, point.Y, 6);
    }

    [Theory]
    [InlineData("small")]
    [InlineData("large")]
    public void TrimsTheCircleAtBothIntersectionsWhenRadiiDifferGreatly(string target)
    {
        var s = Sk(
            Pt("o", 0, 0), Ci("small", "o", 5),
            Pt("p", 1e9, 0), Ci("large", "p", 1e9));
        Assert.True(SketchOps.TrimAt(s, target, V(target == "small" ? 5 : 0, 0), OpsIds.IdFactory(s)));
        var arc = s.Entities.First(e => e.Id == target);
        Assert.Equal("arc", arc.T);
        var ix = new SketchIndex(s.Entities);
        var ends = new[] { ix.Pt(((SkArc)arc).A), ix.Pt(((SkArc)arc).B) }.OrderBy(p => p.Y).ToArray();
        foreach (var point in ends) H.CloseTo(0, point.X, 6);
        H.CloseTo(-5, ends[0].Y, 6);
        H.CloseTo(5, ends[1].Y, 6);
        Assert.Equal(2, s.Constraints.Count(c => c.Type == "coincident" && c.Refs[1] == (target == "small" ? "large" : "small")));
        Assert.Equal(SketchStatus.under, Solve(s).Status);
    }

    [Theory]
    [InlineData(9.0)]
    [InlineData(1e6 + 9)]
    [InlineData(1e9)]
    public void ExtendsALineToTheNextCurveAtX(double x)
    {
        var s = Sk(
            Pt("a", 0, 0), Pt("b", 4, 0), Ln("h", "a", "b"),
            Pt("c", x, -5), Pt("d", x, 5), Ln("v", "c", "d"));
        s.Constraints.Add(D("len", "hdistance", new[] { "h" }, 4, 2, -3, "D1"));
        Assert.True(SketchOps.ExtendAt(s, "h", V(3.9, 0)));
        H.CloseTo(x, new SketchIndex(s.Entities).Pt("b").X, 9);
        Assert.Empty(s.Constraints);
    }

    [Theory]
    [InlineData(-0.0005)]
    [InlineData(0.0005)]
    public void OnlyExtendsForwardPastAnIntersectionFromTheEndpoint(double offset)
    {
        var ents = new List<SkEntity> { Pt("a", 0, 0), Pt("b", 4, 0), Ln("h", "a", "b") };
        var xs = new[] { 4 + offset, 9.0 };
        for (var i = 0; i < xs.Length; i++)
            ents.AddRange(new SkEntity[] { Pt($"c{i}", xs[i], -5), Pt($"d{i}", xs[i], 5), Ln($"v{i}", $"c{i}", $"d{i}") });
        var s = Sk(ents);
        Assert.True(SketchOps.ExtendAt(s, "h", V(3.9, 0), OpsIds.IdFactory(s)));
        H.CloseTo(offset > 0 ? 4 + offset : 9, new SketchIndex(s.Entities).Pt("b").X, 9);
        var c = Assert.Single(s.Constraints);
        Assert.Equal("coincident", c.Type);
        Assert.Equal(new[] { "b", offset > 0 ? "v0" : "v1" }, c.Refs);
    }

    [Fact]
    public void LeavesALineAndItsLengthDimensionUnchangedIfEveryTargetIsBehindItsEnd()
    {
        var s = Sk(
            Pt("a", 0, 0), Pt("b", 4, 0), Ln("h", "a", "b"),
            Pt("c", 3.9995, -5), Pt("d", 3.9995, 5), Ln("v", "c", "d"));
        s.Constraints.Add(D("len", "hdistance", new[] { "h" }, 4, 2, -3, "D1"));
        var before = Snapshot(s);
        Assert.False(SketchOps.ExtendAt(s, "h", V(3.9, 0), OpsIds.IdFactory(s)));
        Assert.Equal(before, Snapshot(s));
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(1.0)]
    public void ExtendsToTheNearerSideOfADistantCircleInDirection(double direction)
    {
        foreach (var reverse in new[] { false, true })
        {
            var s = Sk(
                Pt("a", 0, 0), Pt("b", direction * 4, 0),
                Ln("h", reverse ? "b" : "a", reverse ? "a" : "b"),
                Pt("o", direction * 1e9, 0), Ci("circ", "o", 5));
            Assert.True(SketchOps.ExtendAt(s, "h", V(direction * 3.9, 0), OpsIds.IdFactory(s)));
            var ix = new SketchIndex(s.Entities);
            H.CloseTo(direction * (1e9 - 5), ix.Pt("b").X, 6);
            Assert.Equal(V(0, 0), ix.Pt("a"));
            var c = Assert.Single(s.Constraints);
            Assert.Equal("coincident", c.Type);
            Assert.Equal(new[] { "b", "circ" }, c.Refs);
        }
    }

    [Fact]
    public void KeepsTargetSegmentsAndArcsBoundedWhenExtendingTheSelectedLine()
    {
        var s = Sk(
            Pt("a", 0, 0), Pt("b", 4, 0), Ln("h", "a", "b"),
            Pt("c", 6, 1), Pt("d", 6, 2), Ln("miss", "c", "d"),
            Ci("behind", "a", 3.9995),
            Pt("o", 10, 0), Pt("aa", 10, -5), Pt("ab", 10, 5),
            Ar("arc", "o", "aa", "ab"));
        Assert.True(SketchOps.ExtendAt(s, "h", V(3.9, 0), OpsIds.IdFactory(s)));
        Assert.Equal(V(15, 0), new SketchIndex(s.Entities).Pt("b"));
        var c = Assert.Single(s.Constraints);
        Assert.Equal("coincident", c.Type);
        Assert.Equal(new[] { "b", "arc" }, c.Refs);
        Assert.True(Solve(s).Converged);
    }

    [Theory]
    [InlineData(1.0, 1.0)]
    [InlineData(0.0, 1.0)]
    public void ExtendsATranslatedLineFarInDirection(double dx, double dy)
    {
        var origin = 1e9;
        var x = origin + dx * 1e9; var y = origin + dy * 1e9;
        var s = Sk(
            Pt("a", origin, origin), Pt("b", origin + 4 * dx, origin + 4 * dy),
            Ln("h", "a", "b"),
            Pt("c", x - dy * 10, y + dx * 10), Pt("d", x + dy * 10, y - dx * 10),
            Ln("v", "c", "d"));
        Assert.True(SketchOps.ExtendAt(s, "h", V(origin + 3.9 * dx, origin + 3.9 * dy), OpsIds.IdFactory(s)));
        var ix = new SketchIndex(s.Entities);
        Assert.Equal(V(x, y), ix.Pt("b"));
        Assert.Equal(V(origin, origin), ix.Pt("a"));
    }

    [Fact]
    public void DoesNotExtendACollapsedLine()
    {
        var s = Sk(
            Pt("a", 4, 0), Pt("b", 4, 0), Ln("h", "a", "b"),
            Pt("c", 9, -5), Pt("d", 9, 5), Ln("v", "c", "d"));
        var before = Snapshot(s);
        Assert.False(SketchOps.ExtendAt(s, "h", V(4, 0), OpsIds.IdFactory(s)));
        Assert.Equal(before, Snapshot(s));
    }

    [Fact]
    public void KeepsAnExtendedLineEndOnTheCurveItReached()
    {
        var s = Sk(
            Pt("a", 0, 0), Pt("b", 4, 0), Ln("h", "a", "b"),
            Pt("c", 9, -5), Pt("d", 9, 5), Ln("v", "c", "d"));
        s.Constraints.Add(K("hz", "horizontal", "h"));
        s.Constraints.Add(K("o", "coincident", "a", "O"));
        var ep = SketchOps.ExtendPreview(s, "h", V(3.9, 0));
        Assert.NotNull(ep);
        Assert.Equal(V(4, 0), ep!.Value.From);
        Assert.Equal(V(9, 0), ep.Value.To);
        Assert.Null(SketchOps.ExtendPreview(s, "h", V(0.1, 0)));
        Assert.True(SketchOps.ExtendAt(s, "h", V(3.9, 0), OpsIds.IdFactory(s)));
        var res = Solver.SolveSketch(s.Entities, s.Constraints, Opts(drag: Drag.Points(new() { "c", "d" }, new() { V(12, -5), V(12, 5) })));
        Assert.True(res.Converged);
        H.CloseTo(12, new SketchIndex(s.Entities).Pt("b").X, 6);
    }

    [Fact]
    public void LetsGoOfTheCurveAnExtendedEndLayOnInsteadOfDraggingItAlong()
    {
        var s = Sk(
            Pt("a", 0, 0), Pt("b", 5, 0), Ln("h", "a", "b"),
            Pt("w1a", 5, -5), Pt("w1b", 5, 5), Ln("w1", "w1a", "w1b"),
            Pt("w2a", 10, -5), Pt("w2b", 10, 5), Ln("w2", "w2a", "w2b"));
        s.Constraints.AddRange(new[]
        {
            K("k", "coincident", "b", "w1"), K("v1", "vertical", "w1"), K("v2", "vertical", "w2"),
            K("hz", "horizontal", "h"), K("oc", "coincident", "a", "O"),
        });
        Assert.True(SketchOps.ExtendAt(s, "h", V(4.9, 0), OpsIds.IdFactory(s)));
        Assert.DoesNotContain(s.Constraints, c => c.Id == "k");
        var res = Solve(s);
        Assert.Empty(res.BadConstraints);
        var ix = new SketchIndex(s.Entities);
        Assert.Equal(new[] { 5.0, 10.0, 10.0 }, new[] { ix.Pt("w1a").X, ix.Pt("w2a").X, ix.Pt("b").X });
    }

    [Fact]
    public void ExtendsARectangleSideFromItsCornerWithoutSlantingTheSideThatSharesIt()
    {
        var s = Sk(H.Rect(0, 0, 10, 5, "r").Concat(new SkEntity[]
        {
            Pt("w1", 20, -10), Pt("w2", 20, 10), Ln("w", "w1", "w2"),
            Pt("q1", 2, 8), Pt("q2", 6, 8), Ln("q", "q1", "q2"),
            Pt("z1", 6, 8), Pt("z2", 6, 12), Ln("z", "z1", "z2"),
        }));
        s.Constraints.AddRange(new[]
        {
            K("h1", "horizontal", "rl0"), K("h2", "horizontal", "rl2"),
            K("v1", "vertical", "rl1"), K("v2", "vertical", "rl3"),
            K("o", "coincident", "rp0", "O"), K("vw", "vertical", "w"),
            K("j", "coincident", "q2", "z1"), K("hq", "horizontal", "q"), K("vz", "vertical", "z"),
        });
        Assert.True(SketchOps.ExtendAt(s, "rl0", V(9.9, 0), OpsIds.IdFactory(s)));
        Assert.True(SketchOps.ExtendAt(s, "q", V(5.9, 8), OpsIds.IdFactory(s)));
        var res = Solve(s);
        Assert.Empty(res.BadConstraints);
        var ix = new SketchIndex(s.Entities);
        var l = (SkLine)s.Entities.First(e => e.Id == "rl0");
        Assert.Equal("rp0", l.A);
        Assert.Equal(V(20, 0), ix.Pt(l.B));
        Assert.Equal(new[] { V(10, 0), V(10, 5) }, new[] { ix.Pt("rp1"), ix.Pt("rp2") });
        Assert.Equal(V(20, 8), ix.Pt("q2"));
        Assert.Equal(new[] { V(6, 8), V(6, 12) }, new[] { ix.Pt("z1"), ix.Pt("z2") });
    }

    [Fact]
    public void KeepsALineExtendedOrTrimmedAtASplineOnTheSpline()
    {
        SkEntity[] Spline() => new SkEntity[] { Pt("s0", 9, -6), Pt("s1", 10, 0), Pt("s2", 9, 6), Sp("sp", "s0", "s1", "s2") };
        double OnSpline(SketchFeature s, string p)
        {
            var ix = new SketchIndex(s.Entities);
            return SketchGeom.DistanceToCurve(ix, ix.Get("sp")!, ix.Pt(p)).D;
        }
        var ext = Sk(new SkEntity[] { Pt("a", 0, 0), Pt("b", 4, 0), Ln("h", "a", "b") }.Concat(Spline()));
        ext.Constraints.Add(K("hz", "horizontal", "h"));
        ext.Constraints.Add(K("o", "coincident", "a", "O"));
        Assert.True(SketchOps.ExtendAt(ext, "h", V(3.9, 0), OpsIds.IdFactory(ext)));
        Assert.Contains(ext.Constraints, c => c.Type == "coincident" && string.Join(",", c.Refs) == "b,sp");
        var res = Solver.SolveSketch(ext.Entities, ext.Constraints, Opts(drag: Drag.Points(new() { "s1" }, new() { V(14, 0) })));
        Assert.True(res.Converged);
        Assert.True(new SketchIndex(ext.Entities).Pt("b").X > 12);
        Assert.True(OnSpline(ext, "b") < 1e-3);

        var tr = Sk(new SkEntity[] { Pt("a", 0, 0), Pt("b", 20, 0), Ln("h", "a", "b") }.Concat(Spline()));
        Assert.True(SketchOps.TrimAt(tr, "h", V(15, 0), OpsIds.IdFactory(tr)));
        var end = tr.Constraints.First(c => c.Type == "coincident" && c.Refs[1] == "sp").Refs[0];
        res = Solver.SolveSketch(tr.Entities, tr.Constraints, Opts(drag: Drag.Points(new() { "s1" }, new() { V(13, 0) })));
        Assert.True(res.Converged);
        Assert.True(OnSpline(tr, end) < 1e-3);
    }

    [Fact]
    public void FilletsARectangleCornerTangentially()
    {
        var s = Sk(H.Rect(0, 0, 20, 10, "r"));
        Assert.Null(SketchOps.FilletCorner(s, "rp1", 3, OpsIds.IdFactory(s)));
        Assert.DoesNotContain(s.Entities, e => e.Id == "rp1");
        var arc = s.Entities.FirstOrDefault(e => e.T == "arc");
        Assert.NotNull(arc);
        var ix = new SketchIndex(s.Entities);
        H.CloseTo(3, SketchGeom.ArcRadius(ix, (SkArc)arc!), 9);
        var res = Solve(s);
        Assert.True(res.Converged);
        var err = SketchOps.FilletCorner(s, "rp0", 50, OpsIds.IdFactory(s));
        Assert.NotNull(err);
        Assert.Matches("too large", err);
    }

    [Theory]
    [InlineData("line-arc")]
    [InlineData("arc-arc")]
    public void FilletsACornerWhereCurvesMeetTangentToBoth(string kind)
    {
        var s = kind == "line-arc" ? Sk(
            Pt("a", -10, 0), Pt("k", 0, 0), Ln("L", "a", "k"),
            Pt("c", 3, -4), Pt("e", 8, -4), Ar("A", "c", "e", "k"))
          : Sk(
            Pt("c1", -5, 0), Pt("s1", -5, -5), Pt("k", 0, 0), Ar("L", "c1", "s1", "k"),
            Pt("c", 3, -4), Pt("e", 8, -4), Ar("A", "c", "e", "k"));
        s.Constraints.Add(D("R", "radius", new[] { "A" }, 5, 0, 0, "D1"));
        Assert.NotNull(SketchOps.FilletPreview(s, "k", 1));
        Assert.Null(SketchOps.FilletCorner(s, "k", 1, OpsIds.IdFactory(s)));
        var ix = new SketchIndex(s.Entities);
        var fillet = (SkArc)s.Entities.First(e => e.T == "arc" && !new[] { "L", "A" }.Contains(e.Id));
        H.CloseTo(1, SketchGeom.ArcRadius(ix, fillet), 9);
        var inside = kind == "line-arc" ? new[] { -0.2, 0.6 } : new[] { 0.8, -0.4 };
        Assert.True(ix.Pt(fillet.C).X * inside[0] + ix.Pt(fillet.C).Y * inside[1] > 0);
        SkEntity At(string id) => s.Entities.First(e => e.Id == id);
        foreach (var id in new[] { "L", "A" })
        {
            var e = At(id);
            var (ea, eb) = e is SkLine ll ? (ll.A, ll.B) : (((SkArc)e).A, ((SkArc)e).B);
            var end = new[] { ea, eb }.First(p => p == fillet.A || p == fillet.B);
            var p = ix.Pt(end); var f = ix.Pt(fillet.C);
            if (e.T == "line")
            {
                var l = (SkLine)e;
                var d = new[] { ix.Pt(l.B).X - ix.Pt(l.A).X, ix.Pt(l.B).Y - ix.Pt(l.A).Y };
                H.CloseTo(0, (p.X - f.X) * d[0] + (p.Y - f.Y) * d[1], 9);
            }
            else
            {
                var c = ix.Pt(((SkArc)e).C);
                H.CloseTo(0, (p.X - c.X) * (f.Y - c.Y) - (p.Y - c.Y) * (f.X - c.X), 9);
            }
        }
        H.CloseTo(5, SketchGeom.ArcRadius(ix, (SkArc)At("A")), 9);
        var before = ParametricJson.Serialize(s.Entities);
        var res = Solve(s);
        Assert.Empty(res.BadConstraints);
        Assert.Equal(PointsSnapshot(before), PointsSnapshot(ParametricJson.Serialize(s.Entities)));
        var err = SketchOps.FilletCorner(Sk(CloneEntities(s.Entities)), "k", 1, OpsIds.IdFactory(s));
        Assert.NotNull(err);
        Assert.Matches("exactly two", err);
    }

    [Fact]
    public void RoundsALineAndAnArcOnlyUpToWhereTheyCrossAgain()
    {
        var s = Sk(
            Pt("f", -3.1046642053640845, -8.288687752898703), Pt("k", 0, 0), Ln("L", "f", "k"),
            Pt("c", 4.593259813354362, -3.7191238499832937), Pt("e", 4.763516663993176, -9.626824801224924),
            Ar("A", "c", "k", "e"));
        var err = SketchOps.FilletCorner(s, "k", 0.3, OpsIds.IdFactory(s));
        Assert.NotNull(err);
        Assert.Matches("too large", err);
    }

    [Fact]
    public void RefusesAFilletTooLargeForALineAndAnArc()
    {
        var s = Sk(
            Pt("a", -10, 0), Pt("k", 0, 0), Ln("L", "a", "k"),
            Pt("c", 3, -4), Pt("e", 8, -4), Ar("A", "c", "e", "k"));
        var err = SketchOps.FilletCorner(s, "k", 200, OpsIds.IdFactory(s));
        Assert.NotNull(err);
        Assert.Matches("too large", err);
        Assert.Equal(6, s.Entities.Count);
    }

    [Theory]
    [InlineData("circle")]
    [InlineData("spline")]
    [InlineData("arc")]
    public void KeepsAFilletVirtualCornerSharedWithAnotherCurveAtTheLineIntersection(string other)
    {
        var ents = new List<SkEntity>
        {
            Pt("corner", 0, 0), Pt("a", 10, 0), Pt("b", 0, 10),
            Ln("h", "corner", "a"), Ln("v", "b", "corner"),
        };
        if (other == "circle") ents.Add(Ci("circle", "corner", 2));
        else if (other == "spline") { ents.Add(Pt("c", -5, -5)); ents.Add(Sp("spline", "corner", "c")); }
        else { ents.Add(Pt("o", -5, 0)); ents.Add(Pt("c", -5, 5)); ents.Add(Ar("arc", "o", "corner", "c")); }
        var s = Sk(ents);
        s.Constraints.Add(K("hz", "horizontal", "h"));
        s.Constraints.Add(K("vt", "vertical", "v"));
        Assert.Null(SketchOps.FilletCorner(s, "corner", 1, OpsIds.IdFactory(s)));
        var result = Solver.SolveSketch(s.Entities, s.Constraints, Opts(drag: Drag.Points(new() { "corner" }, new() { V(3, 4) })));
        Assert.True(result.Converged);
        var ix = new SketchIndex(s.Entities);
        var h = (SkLine)ix.Get("h")!; var v = (SkLine)ix.Get("v")!;
        H.CloseTo(3, ix.Pt("corner").X, 6);
        H.CloseTo(4, ix.Pt("corner").Y, 6);
        H.CloseTo(ix.Pt("corner").Y, ix.Pt(h.A).Y, 6);
        H.CloseTo(ix.Pt("corner").X, ix.Pt(v.A).X, 6);
        var shared = ix.Get(other)!;
        var sharedPt = shared is SkCircle sc ? sc.C : shared is SkSpline ss ? ss.Pts[0] : ((SkArc)shared).A;
        Assert.Equal("corner", sharedPt);
        Assert.True(ix.Get("corner")!.Construction != true);
        Assert.Equal(new[] { "corner,h", "corner,v" },
            s.Constraints.Where(c => c.Type == "coincident").Select(c => string.Join(",", c.Refs)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PreservesConstructionFilletsForSourceFlags(bool first, bool second)
    {
        var s = Sk(
            Pt("corner", 0, 0), Pt("a", 10, 0), Pt("b", 0, 10),
            Ln("h", "corner", "a", first),
            Ln("v", "b", "corner", second),
            Pt("c", 1, 0), Pt("d", 0, 1), Ln("chord", "c", "d"));
        Assert.Equal(!first && !second ? 1 : 0, Profiles.BuildProfiles(s.Entities).Regions.Count);
        Assert.Null(SketchOps.FilletCorner(s, "corner", 1, OpsIds.IdFactory(s)));
        Assert.Equal(first && second ? 0 : 1, Profiles.BuildProfiles(s.Entities).Regions.Count);
        var arcE = s.Entities.FirstOrDefault(e => e.T == "arc");
        Assert.Equal(first && second, arcE?.Construction == true);
        Assert.Equal(first, s.Entities.First(e => e.Id == "h").Construction == true);
        Assert.Equal(second, s.Entities.First(e => e.Id == "v").Construction == true);
        Assert.True(Solve(s).Converged);
    }

    [Fact]
    public void PreviewsTheArcACornerFilletMakesAndNothingWhereItCannot()
    {
        var s = Sk(H.Rect(0, 0, 20, 10, "f"));
        var arc = SketchOps.FilletPreview(s, "fp2", 3);
        Assert.NotNull(arc);
        foreach (var p in arc!) H.CloseTo(3, double.Hypot(p.X - 17, p.Y - 7), 9);
        var ends = new[] { arc![0], arc[^1] }
            .Select(p => new[] { Round6(p.X), Round6(p.Y) })
            .OrderBy(p => p[0]).ThenBy(p => p[1])
            .Select(p => $"{p[0]},{p[1]}").ToArray();
        Assert.Equal(new[] { "17,10", "20,7" }, ends);
        Assert.Null(SketchOps.FilletPreview(s, "fp2", 30));
        Assert.Null(SketchOps.FilletCorner(s, "fp2", 3, OpsIds.IdFactory(s)));
        var made = (SkArc)s.Entities.First(e => e.T == "arc");
        var ix = new SketchIndex(s.Entities);
        H.CloseTo(Math.PI / 2, SketchGeom.ArcAngles(ix, made).Sweep, 9);
    }

    [Fact]
    public void KeepsADimensionedRectangleInShapeWhenACornerIsFilleted()
    {
        var s = Sk(H.Rect(0, 0, 50, 30, "r"));
        s.Constraints.AddRange(new[]
        {
            K("h0", "horizontal", "rl0"), K("h2", "horizontal", "rl2"),
            K("v1", "vertical", "rl1"), K("v3", "vertical", "rl3"),
            K("o", "coincident", "rp0", "O"),
            D("d1", "distance", new[] { "rl0" }, 50, 25, -5, "D1"),
            D("d2", "vdistance", new[] { "rl1" }, 30, 55, 15, "D2"),
        });
        Assert.Null(SketchOps.FilletCorner(s, "rp2", 5, OpsIds.IdFactory(s)));
        Assert.Null(SketchOps.FilletCorner(s, "rp0", 4, OpsIds.IdFactory(s)));
        var res = Solve(s);
        Assert.Equal(SketchStatus.under, res.Status);
        var ix = new SketchIndex(s.Entities);
        H.CloseTo(50, ix.Pt("rp2").X, 9);
        H.CloseTo(30, ix.Pt("rp2").Y, 9);
        H.CloseTo(0, ix.Pt("rp0").X, 9);
        H.CloseTo(0, ix.Pt("rp0").Y, 9);
        H.CloseTo(50, SketchOps.MeasureDimension(s, s.Constraints.First(c => c.Id == "d1")), 9);
        var arcs = s.Entities.OfType<SkArc>().Select(a => SketchGeom.ArcRadius(ix, a)).OrderBy(v => v).ToArray();
        Assert.Equal(2, arcs.Length);
        H.CloseTo(4, arcs[0], 9);
        H.CloseTo(5, arcs[1], 9);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NeverFoldsAFilletBackOverItsLinesWhenADimensionShrinks(bool radiusDim)
    {
        var s = Sk(H.Rect(0, 0, 20, 10, "r"));
        s.Constraints.AddRange(new[]
        {
            K("h0", "horizontal", "rl0"), K("h2", "horizontal", "rl2"),
            K("v1", "vertical", "rl1"), K("v3", "vertical", "rl3"),
            K("o", "coincident", "rp0", "O"),
            D("d1", "distance", new[] { "rl0" }, 20, 10, -5, "D1"),
            D("d2", "distance", new[] { "rl1" }, 10, 25, 5, "D2"),
        });
        foreach (var p in new[] { "rp0", "rp1", "rp2", "rp3" })
            Assert.Null(SketchOps.FilletCorner(s, p, 3, OpsIds.IdFactory(s)));
        if (radiusDim)
            foreach (var a in s.Entities.OfType<SkArc>().ToList())
                s.Constraints.Add(new SkConstraint { Id = $"R{a.Id}", Type = "radius", Refs = new() { a.Id }, Value = 3, At = V(0, 0), Name = $"R{a.Id}" });
        var width = s.Constraints.First(c => c.Id == "d1");
        double[] Bottom() { var ix = new SketchIndex(s.Entities); var l = (SkLine)ix.Get("rl0")!; return new[] { ix.Pt(l.A).X, ix.Pt(l.B).X }; }
        width.Value = 8;
        var res = Solve(s);
        Assert.True(res.Converged);
        Assert.Empty(res.Conflicting);
        var b1 = Bottom();
        var x0 = b1[0]; var x1 = b1[1];
        Assert.True(x1 - x0 > 0);
        Assert.True(x1 <= 8 + 1e-6);
        H.CloseTo(8, SketchOps.MeasureDimension(s, width), 6);
        width.Value = radiusDim ? 4 : 1;
        res = Solve(s);
        Assert.False(res.Converged);
        Assert.Equal(SketchStatus.over, res.Status);
        Assert.Contains("d1", res.Conflicting);
        var b2 = Bottom();
        H.CloseTo(x0, b2[0], 6);
        H.CloseTo(x1, b2[1], 6);
    }

    [Theory]
    [InlineData(1.0, false)]
    [InlineData(1e6, false)]
    [InlineData(1.0, true)]
    [InlineData(1e6, true)]
    public void JoinsLineArcOffsetsAtDistance(double distance, bool reverse)
    {
        var s = Sk(
            Pt("c", 0, 0), Pt("a", 1, 0), Pt("b", 0, 1),
            Ln("line", "c", "a"), Ar("arc", "c", "a", "b"));
        var original = CloneEntities(s.Entities);
        var created = SketchOps.OffsetCurves(s, reverse ? new() { "arc", "line" } : new() { "line", "arc" }, reverse ? distance : -distance, OpsIds.IdFactory(s));
        Assert.Equal(2, created.Count);
        var ix = new SketchIndex(s.Entities);
        var line = created.Select(id => ix.Get(id)).First(e => e?.T == "line")!;
        var arc = created.Select(id => ix.Get(id)).First(e => e?.T == "arc")!;
        var l = (SkLine)line; var a2 = (SkArc)arc;
        Assert.True(l.A == a2.A || l.B == a2.A);
        H.CloseTo(Math.Sqrt(1 + 2 * distance), ix.Pt(a2.A).X, 6);
        H.CloseTo(-distance, ix.Pt(a2.A).Y, 6);
        H.CloseTo(1 + distance, SketchGeom.ArcRadius(ix, a2), 6);
        var origIds = original.Select(o => o.Id).ToHashSet();
        Assert.Equal(ParametricJson.Serialize(original), ParametricJson.Serialize(s.Entities.Where(e => origIds.Contains(e.Id)).ToList()));
        Assert.True(Solve(s).Converged);
    }

    [Theory]
    [InlineData("semicircle", -0.01)]
    [InlineData("semicircle", 0.0)]
    [InlineData("semicircle", 0.5)]
    [InlineData("lens", -0.01)]
    [InlineData("lens", 0.0)]
    [InlineData("lens", 0.5)]
    public void HandlesInwardOffsetAtItsCollapseDistancePlusExcess(string shape, double excess)
    {
        var s = shape == "semicircle" ? Sk(
            Pt("c", 0, 0), Pt("a", 5, 0), Pt("b", -5, 0),
            Ar("arc", "c", "a", "b"), Ln("line", "b", "a"))
          : Sk(
            Pt("c", 3, 0), Pt("d", -3, 0), Pt("a", 0, 4), Pt("b", 0, -4),
            Ar("arc", "c", "a", "b"), Ar("arc2", "d", "b", "a"));
        var original = Snapshot(s);
        var ids = s.Entities.Where(e => e.T != "point").Select(e => e.Id).ToList();
        var distance = (shape == "semicircle" ? 2.5 : 2) + excess;
        var made = SketchOps.OffsetCurves(s, ids, -distance, OpsIds.IdFactory(s));
        if (excess >= 0)
        {
            Assert.Empty(made);
            Assert.Equal(original, Snapshot(s));
        }
        else
        {
            Assert.Equal(2, made.Count);
            var ix = new SketchIndex(s.Entities);
            var curves = made.Select(id => ix.Get(id)).Where(e => e?.T == "line" || e?.T == "arc").ToList();
            var pts = new HashSet<string>();
            foreach (var e in curves!)
            {
                if (e is SkLine l) { pts.Add(l.A); pts.Add(l.B); }
                else if (e is SkArc a) { pts.Add(a.A); pts.Add(a.B); }
            }
            Assert.Equal(2, pts.Count);
            Assert.Single(Profiles.BuildProfiles(s.Entities.Where(e => e.T == "point" || made.Contains(e.Id)).ToList()).Regions);
            Assert.True(Solve(s).Converged);
        }
    }

    [Fact]
    public void KeepsAValidIndependentChainWhenAnotherSelectedChainCannotBeOffset()
    {
        var s = Sk(
            Pt("c", 0, 0), Pt("a", 5, 0), Pt("b", -5, 0),
            Ar("arc", "c", "a", "b"), Ln("line", "b", "a"),
            Pt("u", 20, 0), Pt("v", 30, 0),
            Ln("independent", "u", "v"));
        var original = CloneEntities(s.Entities);
        var made = SketchOps.OffsetCurves(s, new() { "arc", "line", "independent" }, -3, OpsIds.IdFactory(s));
        Assert.Single(made);
        var ix = new SketchIndex(s.Entities);
        var line = (SkLine)ix.Get(made[0])!;
        Assert.Equal(V(20, -3), ix.Pt(line.A));
        Assert.Equal(V(30, -3), ix.Pt(line.B));
        Assert.Equal(original.Count + 3, s.Entities.Count);
        Assert.Equal(ParametricJson.Serialize(original), ParametricJson.Serialize(s.Entities.Take(original.Count).ToList()));
        var c = Assert.Single(s.Constraints);
        Assert.Equal("parallel", c.Type);
        Assert.Equal(new[] { "independent", line.Id }, c.Refs);
    }

    [Fact]
    public void PreservesFullCircleArcsWhenOffsetting()
    {
        var s = Sk(
            Pt("c", 0, 0), Pt("a", 5, 0),
            Ar("arc", "c", "a", "a"));
        var made = SketchOps.OffsetCurves(s, new() { "arc" }, -1, OpsIds.IdFactory(s));
        Assert.Single(made);
        var ix = new SketchIndex(s.Entities);
        var arc = ix.Get(made[0])!;
        Assert.Equal("arc", arc.T);
        var a = (SkArc)arc;
        Assert.Equal(a.A, a.B);
        H.CloseTo(6, SketchGeom.ArcRadius(ix, a), 9);
        H.CloseTo(2 * Math.PI, SketchGeom.ArcAngles(ix, a).Sweep, 9);
    }

    [Fact]
    public void KeepsAnOffsetChainJoinedAcrossCollinearSegments()
    {
        var s = Sk(
            Pt("a", 0, 0), Pt("b", 5, 0), Pt("c", 10, 0),
            Ln("l1", "a", "b"), Ln("l2", "b", "c"));
        var made = SketchOps.OffsetCurves(s, new() { "l1", "l2" }, 2, OpsIds.IdFactory(s));
        Assert.Equal(2, made.Count);
        var ix = new SketchIndex(s.Entities);
        var lines = made.Select(id => (SkLine)ix.Get(id)!).ToList();
        Assert.Equal(lines[0].B, lines[1].A);
        Assert.Equal(V(5, 2), ix.Pt(lines[0].B));
    }

    [Theory]
    [InlineData("trim")]
    [InlineData("extend")]
    public void LeavesAnEqualSidedPolygonAsItWas(string op)
    {
        var s = Sk(Pt("c", 0, 0), Ci("circ", "c", 20, construction: true));
        for (var i = 0; i < 6; i++) s.Entities.Add(Pt($"v{i}", 20 * Math.Cos(i * Math.PI / 3), 20 * Math.Sin(i * Math.PI / 3)));
        for (var i = 0; i < 6; i++) s.Entities.Add(Ln($"l{i}", $"v{i}", $"v{(i + 1) % 6}"));
        for (var i = 0; i < 6; i++) s.Constraints.Add(K($"k{i}", "coincident", $"v{i}", "circ"));
        s.Constraints.Add(K("eq", "equal", Enumerable.Range(0, 6).Select(i => $"l{i}").ToArray()));
        s.Entities.Add(Pt("q0", 15, op == "trim" ? -5 : 2));
        s.Entities.Add(Pt("q1", 15, op == "trim" ? 30 : 6));
        s.Entities.Add(Ln("m", "q0", "q1"));
        if (op == "extend")
        {
            s.Entities.Add(Pt("n0", 40, 0));
            s.Entities.Add(Pt("n1", 40, 4));
            s.Entities.Add(Ln("n", "n0", "n1"));
            s.Constraints.Add(K("eqm", "equal", "m", "n"));
        }
        Solver.SolveSketch(s.Entities, s.Constraints, Opts());
        string[] Corners()
        {
            var ids = new List<string> { "v1", "v2", "v3", "v4", "v5" };
            if (op == "extend") { ids.Add("n0"); ids.Add("n1"); }
            var ix = new SketchIndex(s.Entities);
            return ids.Select(id => { var p = ix.Pt(id); return $"{Round6(p.X)},{Round6(p.Y)}"; }).ToArray();
        }
        var before = Corners();
        Assert.True(op == "trim"
            ? SketchOps.TrimAt(s, "l0", V(18, 3.5), OpsIds.IdFactory(s))
            : SketchOps.ExtendAt(s, "m", V(15, 5.5), OpsIds.IdFactory(s)));
        var res = Solve(s);
        Assert.Empty(res.BadConstraints);
        Assert.Equal(before, Corners());
        Assert.Equal(op == "trim" ? new[] { "l1", "l2", "l3", "l4", "l5" } : new[] { "l0", "l1", "l2", "l3", "l4", "l5" },
            s.Constraints.First(c => c.Id == "eq").Refs);
        Assert.DoesNotContain(s.Constraints, c => c.Id == "eqm");
    }

    [Fact]
    public void FilletsACornerThatAConstructionDiagonalAlsoEndsAtKeepingTheDiagonalOnTheVirtualSharp()
    {
        var s = Sk(H.Rect(0, 0, 40, 30, "r").Concat(new SkEntity[]
        {
            Pt("c", 20, 15),
            Ln("d1", "rp0", "rp2", construction: true), Ln("d2", "rp1", "rp3", construction: true),
        }));
        s.Constraints.Add(K("m", "midpoint", "c", "d1"));
        Assert.Null(SketchOps.FilletCorner(s, "rp1", 4, OpsIds.IdFactory(s)));
        var d2 = (SkLine)s.Entities.First(e => e.Id == "d2");
        Assert.Equal("rp1", d2.A);
        Assert.Equal("rp3", d2.B);
        Assert.Single(s.Entities.Where(e => e.T == "arc"));
        Assert.Empty(Solve(s).BadConstraints);
    }

    [Theory]
    [InlineData("polygon")]
    [InlineData("square")]
    public void FilletingCornersKeepsTheShapeItsEqualRelationHolds(string shape)
    {
        var s = Sk();
        var n = shape == "polygon" ? 6 : 4;
        if (shape == "polygon")
        {
            s.Entities.Add(Pt("c", 0, 0));
            s.Entities.Add(Ci("circ", "c", 20, construction: true));
            for (var i = 0; i < n; i++) s.Entities.Add(Pt($"v{i}", 20 * Math.Cos(i * 2 * Math.PI / n), 20 * Math.Sin(i * 2 * Math.PI / n)));
            for (var i = 0; i < n; i++) s.Constraints.Add(K($"k{i}", "coincident", $"v{i}", "circ"));
        }
        else
        {
            var sq = new[] { (0.0, 0.0), (30.0, 0.0), (30.0, 30.0), (0.0, 30.0) };
            for (var i = 0; i < sq.Length; i++) s.Entities.Add(Pt($"v{i}", sq[i].Item1, sq[i].Item2));
            s.Constraints.AddRange(new[] { K("h0", "horizontal", "l0"), K("h2", "horizontal", "l2"), K("v1", "vertical", "l1"), K("v3", "vertical", "l3") });
        }
        for (var i = 0; i < n; i++) s.Entities.Add(Ln($"l{i}", $"v{i}", $"v{(i + 1) % n}"));
        s.Constraints.Add(K("eq", "equal", shape == "polygon" ? new[] { "l0", "l1", "l2", "l3", "l4", "l5" } : new[] { "l0", "l1" }));
        s.Entities.Add(Pt("m", 0, 0));
        s.Constraints.Add(K("mid", "midpoint", "m", "l1"));
        Assert.Empty(Solve(s).BadConstraints);
        Vec2 At(string id) => new SketchIndex(s.Entities).Pt(id);
        string[] Corners()
        {
            var ix = new SketchIndex(s.Entities);
            return Enumerable.Range(0, n).Select(i => { var p = ix.Pt($"v{i}"); return $"{Round6(p.X)},{Round6(p.Y)}"; }).ToArray();
        }
        var before = Corners();
        var mid = At("m");
        foreach (var corner in shape == "polygon" ? new[] { "v0", "v3" } : new[] { "v0", "v1", "v2", "v3" })
        {
            Assert.Null(SketchOps.FilletCorner(s, corner, 3, OpsIds.IdFactory(s)));
            var res = Solve(s);
            Assert.Empty(res.BadConstraints);
            Assert.True(res.Converged);
        }
        var after = Corners();
        var ix2 = new SketchIndex(s.Entities);
        for (var i = 0; i < n; i++)
            if (!double.IsNaN(ix2.Pt($"v{i}").X)) Assert.Equal(before[i], after[i]);
        Assert.True(Enumerable.Range(0, n).Count(i => !double.IsNaN(ix2.Pt($"v{i}").X)) >= n - 1);
        H.CloseTo(mid.X, At("m").X, 6);
        H.CloseTo(mid.Y, At("m").Y, 6);
    }

    [Fact]
    public void OffsetsTheOutlineOfABoxSelectedCenterRectangleNotItsConstructionDiagonals()
    {
        var s = Sk(H.Rect(0, 0, 40, 30, "r").Concat(new SkEntity[]
        {
            Pt("c", 20, 15),
            Ln("d1", "rp0", "rp2", construction: true), Ln("d2", "rp1", "rp3", construction: true),
        }));
        s.Constraints.Add(K("m", "midpoint", "c", "d1"));
        var all = s.Entities.Where(e => e.T != "point").Select(e => e.Id).ToList();
        var made = SketchOps.OffsetCurves(s, all, 2, OpsIds.IdFactory(s));
        Assert.Equal(4, made.Count);
        Assert.True(made.All(id => ((SkLine)s.Entities.First(e => e.Id == id)).Construction != true));
        var diagonal = SketchOps.OffsetCurves(s, new() { "d1" }, 2, OpsIds.IdFactory(s));
        var d = (SkLine)s.Entities.First(e => e.Id == diagonal[0]);
        Assert.Equal("line", d.T);
        Assert.True(d.Construction == true);
    }

    [Theory]
    [InlineData("filleted rectangle")]
    [InlineData("slot")]
    public void OffsetsAShapeWithoutOverDefiningItKeepingTheCornersTangent(string shape)
    {
        var s = Sk(H.Rect(0, 0, 40, 30, "r"));
        s.Constraints.AddRange(new[]
        {
            K("hrl0", "horizontal", "rl0"), K("hrl2", "horizontal", "rl2"),
            K("vrl1", "vertical", "rl1"), K("vrl3", "vertical", "rl3"),
        });
        if (shape == "filleted rectangle")
        {
            foreach (var corner in new[] { "rp0", "rp1", "rp2", "rp3" })
                Assert.Null(SketchOps.FilletCorner(s, corner, 5, OpsIds.IdFactory(s)));
        }
        else
        {
            Assert.Null(SketchOps.FilletCorner(s, "rp1", 14.999, OpsIds.IdFactory(s)));
            Assert.Null(SketchOps.FilletCorner(s, "rp2", 14.999, OpsIds.IdFactory(s)));
            Assert.Null(SketchOps.FilletCorner(s, "rp3", 14.999, OpsIds.IdFactory(s)));
            Assert.Null(SketchOps.FilletCorner(s, "rp0", 14.999, OpsIds.IdFactory(s)));
        }
        var before = Solve(s);
        Assert.Empty(before.BadConstraints);
        var ids = s.Entities.Where(e => e.T != "point").Select(e => e.Id).ToList();
        var made = SketchOps.OffsetCurves(s, ids, 3, OpsIds.IdFactory(s));
        Assert.Equal(8, made.Count);
        var after = Solve(s);
        Assert.Empty(after.BadConstraints);
        Assert.Equal(SketchStatus.under, after.Status);
        Assert.Equal(before.Dof + 1, after.Dof);
        Assert.Equal(8, s.Constraints.Count(c => c.Type == "tangent" && c.Refs.All(r => made.Contains(r))));
    }

    [Fact]
    public void OffsetsAClosedRectangleOutward()
    {
        var s = Sk(H.Rect(0, 0, 10, 10, "r"));
        var created = SketchOps.OffsetCurves(s, new() { "rl0", "rl1", "rl2", "rl3" }, 2, OpsIds.IdFactory(s));
        Assert.Equal(4, created.Count);
        var ix = new SketchIndex(s.Entities);
        var xs = created.SelectMany(id => { var l = (SkLine)ix.Get(id)!; return new[] { ix.Pt(l.A).X, ix.Pt(l.B).X }; }).ToList();
        H.CloseTo(-2, xs.Min(), 9);
        H.CloseTo(12, xs.Max(), 9);
    }

    [Theory]
    [InlineData(0.0, false)]
    [InlineData(1e9, false)]
    [InlineData(1e10, false)]
    [InlineData(0.0, true)]
    [InlineData(1e9, true)]
    [InlineData(1e10, true)]
    public void KeepsOffsetDirectionAtOrigin(double origin, bool clockwise)
    {
        foreach (var distance in new[] { -1.0, 1.0 })
        {
            var s = Sk(H.Rect(origin, origin, origin + 10, origin + 6, "r"));
            if (clockwise)
                foreach (var e in s.Entities)
                    if (e is SkLine l) { var t = l.A; l.A = l.B; l.B = t; }
            var created = SketchOps.OffsetCurves(s, new() { "rl0", "rl1", "rl2", "rl3" }, distance, OpsIds.IdFactory(s));
            Assert.Equal(4, created.Count);
            var ix = new SketchIndex(s.Entities);
            var points = created.SelectMany(id => { var l = (SkLine)ix.Get(id)!; return new[] { ix.Pt(l.A), ix.Pt(l.B) }; }).ToList();
            Assert.Equal(-distance, points.Min(p => p.X) - origin);
            Assert.Equal(10 + distance, points.Max(p => p.X) - origin);
            Assert.Equal(-distance, points.Min(p => p.Y) - origin);
            Assert.Equal(6 + distance, points.Max(p => p.Y) - origin);
        }
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1e9)]
    public void KeepsMixedArcLineOffsetDirectionAtOrigin(double origin)
    {
        foreach (var distance in new[] { -1.0, 1.0 })
        {
            var s = Sk(
                Pt("c", origin, origin),
                Pt("a", origin + 5, origin), Pt("b", origin - 5, origin),
                Ar("arc", "c", "a", "b"), Ln("line", "b", "a"));
            var created = SketchOps.OffsetCurves(s, new() { "arc", "line" }, distance, OpsIds.IdFactory(s));
            Assert.Equal(2, created.Count);
            var ix = new SketchIndex(s.Entities);
            var arc = ix.Get(created[0])!;
            Assert.Equal("arc", arc.T);
            var a = (SkArc)arc;
            H.CloseTo(5 + distance, SketchGeom.ArcRadius(ix, a), 5);
            H.CloseTo(-distance, ix.Pt(a.A).Y - origin, 5);
            H.CloseTo(-distance, ix.Pt(a.B).Y - origin, 5);
        }
    }

    [Fact]
    public void OffsetsALoopWhoseLinesPointInMixedDirectionsJoiningEveryCorner()
    {
        var s = Sk(
            Pt("a", 0, 0), Pt("b", 10, 0), Pt("c", 10, 6), Pt("d", 0, 6),
            Ln("l1", "a", "b"), Ln("l2", "c", "b"), Ln("l3", "c", "d"), Ln("l4", "a", "d"));
        var created = SketchOps.OffsetCurves(s, new() { "l1", "l2", "l3", "l4" }, -1, OpsIds.IdFactory(s));
        var ix = new SketchIndex(s.Entities);
        var pts = created.SelectMany(id => { var l = (SkLine)ix.Get(id)!; return new[] { l.A, l.B }; }).ToList();
        Assert.Equal(4, pts.Distinct().Count());
        var xs = pts.Select(p => ix.Pt(p).X).ToList();
        var ys = pts.Select(p => ix.Pt(p).Y).ToList();
        H.CloseTo(1, xs.Min(), 9);
        H.CloseTo(9, xs.Max(), 9);
        H.CloseTo(1, ys.Min(), 9);
        H.CloseTo(5, ys.Max(), 9);
    }

    [Fact]
    public void RefusesAnInwardOffsetLargerThanTheLoopInsteadOfTurningItInsideOut()
    {
        var s = Sk(H.Rect(0, 0, 20, 10, "r"));
        var n = s.Entities.Count;
        Assert.Empty(SketchOps.OffsetCurves(s, new() { "rl0", "rl1", "rl2", "rl3" }, -6, OpsIds.IdFactory(s)));
        Assert.Equal(n, s.Entities.Count);
        Assert.Equal(4, SketchOps.OffsetCurves(s, new() { "rl0", "rl1", "rl2", "rl3" }, -4, OpsIds.IdFactory(s)).Count);
        var r = Sk(H.Rect(0, 0, 20, 10, "r"));
        foreach (var p in new[] { "rp0", "rp1", "rp2", "rp3" }) SketchOps.FilletCorner(r, p, 4, OpsIds.IdFactory(r));
        var ids = r.Entities.Where(e => e.T == "line" || e.T == "arc").Select(e => e.Id).ToList();
        Assert.Equal(8, SketchOps.OffsetCurves(r, ids, -3, OpsIds.IdFactory(r)).Count);
    }

    [Fact]
    public void OffsetsARoundedRectangleOutwardGrowingItsCornerArcs()
    {
        var s = Sk(H.Rect(0, 0, 20, 10, "r"));
        foreach (var p in new[] { "rp0", "rp1", "rp2", "rp3" }) SketchOps.FilletCorner(s, p, 2, OpsIds.IdFactory(s));
        var ids = s.Entities.Where(e => e.T == "line" || e.T == "arc").Select(e => e.Id).ToList();
        var created = SketchOps.OffsetCurves(s, ids, 1, OpsIds.IdFactory(s));
        Assert.Equal(8, created.Count);
        var ix = new SketchIndex(s.Entities);
        foreach (var id in created)
        {
            var e = ix.Get(id)!;
            if (e is SkArc arc) H.CloseTo(3, SketchGeom.ArcRadius(ix, arc), 9);
        }
        Assert.True(Solve(s).Converged);
    }

    [Fact]
    public void MirrorsABoxSelectionAboutItsCenterlineNotACenterRectangleDiagonalOrAFilletConstructionLine()
    {
        var s = Sk(H.Rect(-30, -5, -10, 5, "r").Concat(new SkEntity[]
        {
            Ln("d1", "rp0", "rp2", construction: true), Ln("d2", "rp1", "rp3", construction: true),
            Pt("a", 0, -20), Pt("b", 0, 20), Ln("axis", "a", "b", construction: true),
        }));
        var box = s.Entities.Where(e => e.T == "line").Select(e => e.Id).ToList();
        var pick = SketchOps.PickMirrorAxis(s, box);
        Assert.NotNull(pick);
        Assert.Equal("axis", pick!.Axis);
        Assert.Null(pick.Error);
        pick = SketchOps.PickMirrorAxis(s, new() { "rl0", "d1", "rl1" });
        Assert.Equal("d1", pick!.Axis);
        pick = SketchOps.PickMirrorAxis(s, new() { "rl0", "rl1", "rl2" });
        Assert.Equal("rl2", pick!.Axis);
        Assert.Null(SketchOps.PickMirrorAxis(s, new() { "rp0" }));
        s.Constraints.Add(K("eq", "equal", "rl0", "rl2"));
        SketchOps.FilletCorner(s, "rp1", 2, OpsIds.IdFactory(s));
        var box2 = s.Entities.Where(e => e.T == "line" || e.T == "arc").Select(e => e.Id).ToList();
        Assert.True(s.Entities.Count(e => e.T == "line" && e.Construction == true) > 3);
        pick = SketchOps.PickMirrorAxis(s, box2);
        Assert.Equal("axis", pick!.Axis);
        pick = SketchOps.PickMirrorAxis(s, new() { "rl0", "rl1", "rl2", "rl3", "d1", "d2" });
        Assert.NotNull(pick!.Error);
        s.Entities.Add(Pt("h0", 5, 0));
        s.Entities.Add(Pt("h1", 9, 0));
        s.Entities.Add(Ln("h", "h0", "h1", construction: true));
        pick = SketchOps.PickMirrorAxis(s, box2.Append("h").ToList());
        Assert.NotNull(pick!.Error);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(Math.PI / 4)]
    public void KeepsASharedEndpointOnItsMovingMirrorAxisAtAngle(double angle)
    {
        var s = Sk(
            Pt("a", 0, -10), Pt("b", 0, 10), Ln("axis", "a", "b", construction: true),
            Pt("p", 0, 0), Pt("q", 6, 4), Ln("line", "p", "q"));
        Vec2 Rotate(double x, double y) => new(x * Math.Cos(angle) - y * Math.Sin(angle), x * Math.Sin(angle) + y * Math.Cos(angle));
        foreach (var e in s.Entities)
            if (e is SkPoint p) { var r = Rotate(p.X, p.Y); p.X = r.X; p.Y = r.Y; }
        var created = SketchOps.MirrorEntities(s, new() { "line" }, "axis", OpsIds.IdFactory(s));
        Assert.Single(created);
        var result = Solver.SolveSketch(s.Entities, s.Constraints, Opts(drag: Drag.Points(new() { "a", "b" }, new() { Rotate(2, -10), Rotate(2, 10) })));
        Assert.True(result.Converged);
        Assert.Empty(result.BadConstraints);
        var ix = new SketchIndex(s.Entities);
        var mirrored = (SkLine)ix.Get(created[0])!;
        Assert.Equal("p", mirrored.A);
        double Across(string id) => ix.Pt(id).X * Math.Cos(angle) + ix.Pt(id).Y * Math.Sin(angle);
        double Along(string id) => -ix.Pt(id).X * Math.Sin(angle) + ix.Pt(id).Y * Math.Cos(angle);
        H.CloseTo(2, Across("a"), 6);
        H.CloseTo(2, Across("b"), 6);
        H.CloseTo(2, Across("p"), 6);
        H.CloseTo(4, Across("q") + Across(mirrored.B), 6);
        H.CloseTo(Along(mirrored.B), Along("q"), 6);
    }

    [Theory]
    [InlineData("endpoint")]
    [InlineData("coincident")]
    [InlineData("midpoint")]
    [InlineData("chain")]
    [InlineData("aligned")]
    [InlineData("fixed")]
    [InlineData("dimension")]
    [InlineData("repeat")]
    public void AvoidsRedundantMirrorAxisRelationsForPoints(string kind)
    {
        var s = Sk(
            Pt("a", 4, -10), Pt("b", 4, 10), Ln("axis", "a", "b", construction: true),
            Pt("p", 4, 0), Pt("q", 6, 4), Ln("line", kind == "endpoint" ? "a" : "p", "q"));
        if (kind == "coincident") s.Constraints.Add(K("on", "coincident", "axis", "p"));
        if (kind == "midpoint") s.Constraints.Add(K("mid", "midpoint", "p", "axis"));
        if (kind == "chain")
        {
            s.Entities.Add(Pt("r", 4, 0));
            s.Constraints.Add(K("on", "coincident", "r", "axis"));
            s.Constraints.Add(K("pair", "coincident", "p", "r"));
        }
        if (kind == "aligned")
        {
            s.Constraints.Add(K("v", "vertical", "axis"));
            s.Constraints.Add(K("v2", "vertical", "a", "p"));
        }
        if (kind == "fixed")
        {
            s.Constraints.Add(K("f", "fix", "axis"));
            s.Constraints.Add(K("f2", "fix", "p"));
        }
        if (kind == "dimension")
        {
            s.Constraints.Add(K("v", "vertical", "axis"));
            foreach (var p in new[] { "a", "p" })
                s.Constraints.Add(D($"d{p}", "hdistance", new[] { "O", p }, "Width", 2, -3, $"D{p}"));
        }
        if (kind == "repeat") SketchOps.MirrorEntities(s, new() { "line" }, "axis", OpsIds.IdFactory(s));
        var before = CloneConstraints(s.Constraints);
        var points = CloneEntities(s.Entities);
        var created = SketchOps.MirrorEntities(s, new() { "line" }, "axis", OpsIds.IdFactory(s));
        Assert.Single(created);
        Assert.Equal(ParametricJson.Serialize(points), ParametricJson.Serialize(s.Entities.Take(points.Count).ToList()));
        Assert.Equal(ParametricJson.Serialize(before), ParametricJson.Serialize(s.Constraints.Take(before.Count).ToList()));
        Assert.Equal(new[] { "symmetric" }, s.Constraints.Skip(before.Count).Select(c => c.Type));
        var result = Solver.SolveSketch(s.Entities, s.Constraints, new SolveOptions { ValueOf = _ => 4 });
        Assert.True(result.Converged);
        Assert.Empty(result.BadConstraints);
    }

    [Fact]
    public void MirrorsEntitiesAboutACenterlineWithSymmetricRelations()
    {
        var s = Sk(
            Pt("a", 0, -10), Pt("b", 0, 10), Ln("axis", "a", "b", construction: true),
            Pt("p", 3, 1), Pt("q", 6, 4), Ln("l", "p", "q"));
        var created = SketchOps.MirrorEntities(s, new() { "l" }, "axis", OpsIds.IdFactory(s));
        Assert.Single(created);
        var ix = new SketchIndex(s.Entities);
        var m = (SkLine)ix.Get(created[0])!;
        Assert.Equal(V(-3, 1), ix.Pt(m.A));
        Assert.Equal(2, s.Constraints.Count(c => c.Type == "symmetric"));
        Assert.True(Solve(s).Converged);
    }

    [Fact]
    public void RejectsAMirrorAxisCollapsedByCoincidenceWithoutChangingTheSketch()
    {
        var s = Sk(
            Pt("a", 0, -10), Pt("b", 0, 10), Ln("axis", "a", "b", construction: true),
            Pt("p", 3, 1), Pt("q", 6, 4), Ln("line", "p", "q"));
        s.Constraints.Add(K("collapse", "coincident", "a", "b"));
        Assert.True(Solve(s).Converged);
        var before = Snapshot(s);
        Assert.Empty(SketchOps.MirrorEntities(s, new() { "line" }, "axis", OpsIds.IdFactory(s)));
        Assert.Equal(before, Snapshot(s));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1e-10)]
    [InlineData(1e-9)]
    [InlineData(1e-6)]
    public void HandlesAMirrorAxisOfLengthWithoutSilentlyDuplicatingItsSource(double length)
    {
        var s = Sk(
            Pt("a", 0, 0), Pt("b", 0, length), Ln("axis", "a", "b"),
            Pt("p", 3, 1), Pt("q", 6, 4), Ln("line", "p", "q"));
        var before = Snapshot(s);
        var made = SketchOps.MirrorEntities(s, new() { "line" }, "axis", OpsIds.IdFactory(s));
        if (length < 1e-9)
        {
            Assert.Empty(made);
            Assert.Equal(before, Snapshot(s));
        }
        else
        {
            Assert.Single(made);
            var ix = new SketchIndex(s.Entities);
            var line = (SkLine)ix.Get(made[0])!;
            Assert.Equal(V(-3, 1), ix.Pt(line.A));
            Assert.Equal(V(-6, 4), ix.Pt(line.B));
        }
    }

    [Theory]
    [InlineData("arc")]
    [InlineData("arc ending on the axis")]
    [InlineData("filleted corner")]
    [InlineData("slot")]
    public void MirrorsAShapeWithoutOverDefiningTheCopyAndTheCopyFollowsTheSource(string shape)
    {
        var s = Sk(Pt("a", 0, -10), Pt("b", 0, 30), Ln("axis", "a", "b", construction: true));
        s.Constraints.Add(K("fixAxis", "fix", "axis"));
        List<string> ids;
        if (shape == "arc")
        {
            s.Entities.AddRange(new SkEntity[] { Pt("c", 20, 10), Pt("p", 30, 10), Pt("q", 20, 20), Ar("arc", "c", "p", "q") });
            ids = new() { "arc" };
        }
        else if (shape == "arc ending on the axis")
        {
            s.Entities.AddRange(new SkEntity[] { Pt("c", 10, 10), Pt("p", 10, 0), Pt("q", 0, 10), Ar("arc", "c", "p", "q") });
            ids = new() { "arc" };
        }
        else if (shape == "filleted corner")
        {
            s.Entities.AddRange(new SkEntity[] { Pt("k", 30, 0), Pt("h0", 5, 0), Pt("v0", 30, 20), Ln("h", "h0", "k"), Ln("v", "k", "v0") });
            s.Constraints.Add(K("hh", "horizontal", "h"));
            s.Constraints.Add(K("vv", "vertical", "v"));
            Assert.Null(SketchOps.FilletCorner(s, "k", 4, OpsIds.IdFactory(s)));
            ids = new() { "h", "v", s.Entities.First(e => e.T == "arc").Id };
        }
        else
        {
            s.Entities.AddRange(new SkEntity[]
            {
                Pt("ca", 10, 5), Pt("cb", 30, 5),
                Pt("p1", 10, 8), Pt("p2", 10, 2), Pt("q1", 30, 8), Pt("q2", 30, 2),
                Ln("l1", "p1", "q1"), Ln("l2", "q2", "p2"),
                Ar("arcB", "cb", "q2", "q1"), Ar("arcA", "ca", "p1", "p2"),
                Ln("slotAxis", "ca", "cb", construction: true),
            });
            s.Constraints.AddRange(new[]
            {
                K("t1", "tangent", "l1", "arcA"), K("t2", "tangent", "l1", "arcB"),
                K("t3", "tangent", "l2", "arcA"), K("t4", "tangent", "l2", "arcB"),
                K("eq", "equal", "arcA", "arcB"), K("hz", "horizontal", "slotAxis"),
            });
            ids = new() { "l1", "l2", "arcA", "arcB", "slotAxis" };
        }
        var before = Solve(s);
        Assert.Equal(SketchStatus.under, before.Status);
        var made = SketchOps.MirrorEntities(s, ids, "axis", OpsIds.IdFactory(s));
        var after = Solve(s);
        Assert.Empty(after.BadConstraints);
        Assert.Equal(SketchStatus.under, after.Status);
        Assert.Equal(before.Dof - (shape == "arc ending on the axis" ? 1 : 0), after.Dof);
        var src = (SkArc)s.Entities.First(e => e.T == "arc" && !made.Contains(e.Id));
        var start = new SketchIndex(s.Entities).Pt(src.A);
        var moved = Solver.SolveSketch(s.Entities, s.Constraints, Opts(drag: Drag.Points(new() { src.A }, new() { V(start.X + 2, start.Y + 1) })));
        Assert.True(moved.Converged);
        var ix = new SketchIndex(s.Entities);
        foreach (var id in made)
        {
            var copy = ix.Get(id)!;
            var orig = ix.Get(ids[made.IndexOf(id)])!;
            if (copy.T != "arc" || orig.T != "arc") continue;
            var ca = (SkArc)copy; var oa = (SkArc)orig;
            var c = ix.Pt(oa.C); var mc = ix.Pt(ca.C);
            H.CloseTo(-c.X, mc.X, 6);
            H.CloseTo(c.Y, mc.Y, 6);
            H.CloseTo(SketchGeom.ArcRadius(ix, oa), SketchGeom.ArcRadius(ix, ca), 6);
            H.CloseTo(-ix.Pt(oa.B).X, ix.Pt(ca.A).X, 6);
        }
    }

    [Fact]
    public void KeepsSharedCircleCentersAndRepeatedSplinePointsOnTheMirrorAxis()
    {
        var s = Sk(
            Pt("a", 0, -10), Pt("b", 0, 10), Ln("axis", "a", "b", construction: true),
            Pt("p", 0, 0), Pt("q", 6, 4),
            Ci("circle", "p", 3), Sp("spline", "p", "q", "p"));
        SketchOps.MirrorEntities(s, new() { "circle", "spline" }, "axis", OpsIds.IdFactory(s));
        Assert.Single(s.Constraints.Where(c => c.Type == "coincident"));
        var result = Solver.SolveSketch(s.Entities, s.Constraints, Opts(drag: Drag.Points(new() { "a", "b" }, new() { V(2, -10), V(2, 10) })));
        Assert.True(result.Converged);
        Assert.Empty(result.BadConstraints);
        H.CloseTo(2, new SketchIndex(s.Entities).Pt("p").X, 6);
        var circles = s.Entities.OfType<SkCircle>().ToList();
        Assert.Equal(new[] { "p", "p" }, circles.Select(c => c.C));
        Assert.All(circles, c => H.CloseTo(3, c.R, 9));
        var splines = s.Entities.OfType<SkSpline>().ToList();
        Assert.Equal(new[] { "p,p", "p,p" }, splines.Select(sp => $"{sp.Pts[0]},{sp.Pts[2]}"));
    }
}
