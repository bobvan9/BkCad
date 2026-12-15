// Ported from reference/everything/src/parametric/tests/external.test.ts (AGPL-3.0-only).
// Geometry projected from the model ("external geometry"): projection,
// relinking after model changes, the solver holding it fixed, and the kernel
// moving dependent sketch geometry when an earlier feature changes.

using System.Text.Json.Nodes;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;

namespace BkCad.Parametric.Tests;

public class ExternalTests
{
    private static readonly Frame Front = Planes.BASE_FRAMES[BasePlane.front];

    private static Vec3 V(double x, double y, double z) => new(x, y, z);
    private static Vec2 V2(double x, double y) => new(x, y);

    private static NamedModelEdge Edge(string name, Vec3 a, Vec3 b) => new()
    {
        Name = name, Type = "line", A = a, B = b,
        Mid = new Vec3((a.X + b.X) / 2, (a.Y + b.Y) / 2, (a.Z + b.Z) / 2),
        Length = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y) + (b.Z - a.Z) * (b.Z - a.Z)),
    };

    private static BuildRequest Req(params Feature[] features) => new()
    {
        Features = features.ToList(),
        UpTo = features.Length,
        Blobs = new(),
        Quality = 0,
    };

    private static NamedModelEdge Named(EdgeInfo e) => new()
    {
        Name = e.Name, Type = e.Type, A = e.A, B = e.B, Mid = e.Mid,
        Center = e.Center, Axis = e.Axis, Radius = e.Radius, Length = e.Length,
    };

    private static bool Valid(SketchFeature sk) => ValidateSketch.ValidSketch(JsonNode.Parse(ParametricJson.Serialize<Feature>(sk)));

    private static List<Feature> CloneFeatures(List<Feature> features)
        => ParametricJson.Deserialize<List<Feature>>(ParametricJson.Serialize(features));

    [Fact]
    public void ProjectsLinesEndOnLinesCirclesAndArcsParallelToTheSketchAndNothingElse()
    {
        var line = External.ProjectEdge(Front, Edge("e", V(0, 0, 5), V(10, 0, 5)))!;
        Assert.Equal("line", line.T);
        Assert.Equal(V2(0, 0), line.A);
        Assert.Equal(V2(10, 0), line.B);

        var endOn = External.ProjectEdge(Front, Edge("e", V(3, 4, 0), V(3, 4, 10)))!;
        Assert.Equal("point", endOn.T);
        Assert.Equal(V2(3, 4), endOn.P);

        var circle = External.ProjectEdge(Front, new ModelEdge
        {
            Type = "circle", A = V(5, 0, 2), B = V(5, 0, 2), Mid = V(-5, 0, 2),
            Center = V(0, 0, 2), Axis = V(0, 0, 1), Radius = 5,
        })!;
        Assert.Equal("circle", circle.T);
        Assert.Equal(V2(0, 0), circle.C);
        Assert.Equal(5, circle.R);

        // A clockwise arc is stored counter-clockwise.
        var arc = External.ProjectEdge(Front, new ModelEdge
        {
            Type = "circle", A = V(0, 5, 0), B = V(5, 0, 0), Mid = V(3.5355, 3.5355, 0),
            Center = V(0, 0, 0), Axis = V(0, 0, -1), Radius = 5,
        })!;
        Assert.Equal("arc", arc.T);
        Assert.Equal(V2(0, 0), arc.C);
        Assert.Equal(V2(5, 0), arc.A);
        Assert.Equal(V2(0, 5), arc.B);

        Assert.Null(External.ProjectEdge(Front, new ModelEdge
        {
            Type = "circle", A = V(5, 0, 0), B = V(5, 0, 0), Mid = V(-5, 0, 0),
            Center = V(0, 0, 0), Axis = V(1, 0, 0), Radius = 5,
        }));
        Assert.Null(External.ProjectEdge(Front, new ModelEdge { Type = "bspline", A = V(0, 0, 0), B = V(1, 1, 0), Mid = V(0.5, 0.7, 0) }));
    }

    [Fact]
    public void SharesEndPointsReusesProjectedEdgesAndNeverTakesOverDrawnPoints()
    {
        var sk = H.Sketch("S", new() { new SkPoint { Id = "mine", X = 10, Y = 0 } });
        var newId = OpsIds.IdFactory(sk);
        var a = External.ProjectEdgeInto(sk, Front, Edge("E1:a|E1:b", V(0, 0, 0), V(10, 0, 0)), newId)!;
        var b = External.ProjectEdgeInto(sk, Front, Edge("E1:b|E1:c", V(10, 0, 0), V(10, 10, 0)), newId)!;
        var la = (SkLine)sk.Entities.First(e => e.Id == a);
        var lb = (SkLine)sk.Entities.First(e => e.Id == b);
        Assert.Equal(lb.A, la.B);
        Assert.NotEqual("mine", la.B);
        Assert.Equal(a, External.ProjectEdgeInto(sk, Front, Edge("E1:a|E1:b", V(0, 0, 0), V(10, 0, 0)), newId));
        Assert.True(new HashSet<string> { la.A, la.B, lb.B }.SetEquals(External.ExternalPointIds(sk.Entities)));
        Assert.True(External.IsExternal(sk, la.A));
        Assert.False(External.IsExternal(sk, "mine"));
        Assert.True(Valid(sk));
    }

    [Fact]
    public void TurnsAnEdgeProjectedForAConstraintIntoRealGeometryWhenItIsConverted()
    {
        var sk = H.Sketch("S", new());
        var newId = OpsIds.IdFactory(sk);
        var edge = Edge("E1:a|E1:b", V(0, 0, 0), V(10, 0, 0));
        var reference = External.ProjectEdgeInto(sk, Front, edge, newId, constructionOpt: true)!;
        Assert.True(sk.Entities.First(e => e.Id == reference).Construction == true);
        // A later constraint keeps it as it is; Convert Entities makes it solid.
        Assert.Equal(reference, External.ProjectEdgeInto(sk, Front, edge, newId, constructionOpt: true));
        Assert.True(sk.Entities.First(e => e.Id == reference).Construction == true);
        Assert.Equal(reference, External.ProjectEdgeInto(sk, Front, edge, newId));
        Assert.Null(sk.Entities.First(e => e.Id == reference).Construction);
        Assert.Equal(reference, External.ProjectEdgeInto(sk, Front, edge, newId, constructionOpt: true));
        Assert.Null(sk.Entities.First(e => e.Id == reference).Construction);
        Assert.Single(sk.Entities, e => e.T == "line");
    }

    [Fact]
    public void ProjectsAVertexAsAPointFoundAgainFromTheEdgesThatMeetThere()
    {
        var edges = new List<NamedModelEdge>
        {
            Edge("A", V(0, 0, 0), V(10, 0, 0)),
            Edge("B", V(10, 0, 0), V(10, 10, 0)),
            Edge("C", V(10, 10, 0), V(0, 10, 0)),
        };
        Assert.Equal(new[] { "A", "B" }, External.EdgesAtVertex(edges, V(10, 0, 0)).Select(x => x.Edge.Name).OrderBy(x => x, StringComparer.Ordinal));
        var sk = H.Sketch("S", new());
        var id = External.ProjectVertexInto(sk, Front, V(10, 0, 0.00001), edges, OpsIds.IdFactory(sk))!;
        var p = (SkPoint)sk.Entities.First(e => e.Id == id);
        Assert.Equal("point", p.T);
        Assert.Equal(10, p.X);
        Assert.Equal(0, p.Y);
        Assert.Equal("vertex", p.Ext!.Kind);
        Assert.Equal(V(10, 0, 0), p.Ext.P);
        Assert.Null(External.ProjectVertexInto(sk, Front, V(50, 50, 0), edges, OpsIds.IdFactory(sk)));
        // The model grows: edge A gets longer and B moves with its end.
        var moved = new Dictionary<string, ModelEdge>
        {
            ["A"] = Edge("A", V(0, 0, 0), V(20, 0, 0)),
            ["B"] = Edge("B", V(20, 10, 0), V(20, 0, 0)),
        };
        var res = External.ResolveExternal(sk, Front, r => moved.TryGetValue(r.Name, out var m) ? m : null);
        Assert.True(res.Moved);
        Assert.Empty(res.Lost);
        Assert.Equal(20, p.X);
        Assert.Equal(0, p.Y);
        res = External.ResolveExternal(sk, Front, _ => null);
        Assert.False(res.Moved);
        Assert.Equal(new[] { id }, res.Lost);
        Assert.Equal(20, p.X);
        Assert.Equal(0, p.Y);
    }

    [Fact]
    public void KeepsAProjectedLinePointingTheSameWayWhenTheKernelListsItsEndsTheOtherWayRound()
    {
        var sk = H.Sketch("S", new());
        var id = External.ProjectEdgeInto(sk, Front, Edge("L", V(0, 0, 0), V(10, 0, 0)), OpsIds.IdFactory(sk))!;
        var l = (SkLine)sk.Entities.First(e => e.Id == id);
        External.ResolveExternal(sk, Front, _ => Edge("L", V(12, 0, 0), V(0, 0, 0)));
        var pts = sk.Entities.OfType<SkPoint>().ToDictionary(e => e.Id, e => new[] { e.X, e.Y });
        Assert.Equal(new[] { 0.0, 0 }, pts[l.A]);
        Assert.Equal(new[] { 12.0, 0 }, pts[l.B]);
        // A line seen end-on can no longer drive a line: it is lost, not collapsed.
        Assert.Equal(new[] { id }, External.ResolveExternal(sk, Front, _ => Edge("L", V(0, 0, 0), V(0, 0, 10))).Lost);
    }

    [Fact]
    public void HoldsProjectedGeometryFixedWhileTheRestOfTheSketchSolvesAroundIt()
    {
        var sk = H.Sketch("S", new() { new SkPoint { Id = "q", X = 4, Y = 3 } });
        var newId = OpsIds.IdFactory(sk);
        var l = External.ProjectEdgeInto(sk, Front, Edge("L", V(0, 0, 0), V(10, 0, 0)), newId)!;
        sk.Constraints.Add(new SkConstraint { Id = "r1", Type = "coincident", Refs = new() { "q", l } });
        var res = Solver.SolveSketch(sk.Entities, sk.Constraints, new SolveOptions { ValueOf = _ => 0 });
        Assert.True(res.Converged);
        var q = (SkPoint)sk.Entities.First(e => e.Id == "q");
        H.CloseTo(0, q.Y, 9);
        var line0 = sk.Entities.OfType<SkPoint>().Where(e => e.Id != "q").ToList();
        Assert.Equal(new[] { 0.0, 0, 10, 0 }, line0.SelectMany(p => new[] { p.X, p.Y }).ToArray());
        // Only the point's position along the line is still free.
        Assert.Equal(1, res.Dof);
        // Unlinked geometry is fixed by an ordinary relation instead.
        Assert.Equal(1, External.UnlinkExternal(sk, new() { l }, newId));
        Assert.False(sk.Entities.Any(e => e.Ext is not null));
        var last = sk.Constraints[^1];
        Assert.Equal("fix", last.Type);
        Assert.Equal(new[] { l }, last.Refs);
        Assert.Equal(1, Solver.SolveSketch(sk.Entities, sk.Constraints, new SolveOptions { ValueOf = _ => 0 }).Dof);
    }

    [Fact]
    public void LeavesProjectedGeometryToItsModelEdgeNoTrimExtendOrSketchFillet()
    {
        var sk = H.Sketch("S", new()
        {
            new SkPoint { Id = "u1", X = 5, Y = -5 },
            new SkPoint { Id = "u2", X = 5, Y = 5 },
            new SkLine { Id = "u", A = "u1", B = "u2" },
        });
        var newId = OpsIds.IdFactory(sk);
        var l = External.ProjectEdgeInto(sk, Front, Edge("L", V(0, 0, 0), V(10, 0, 0)), newId)!;
        var m = External.ProjectEdgeInto(sk, Front, Edge("M", V(10, 0, 0), V(10, 10, 0)), newId)!;
        var before = ParametricJson.Serialize(sk);
        Assert.False(SketchOps.TrimAt(sk, l, V2(8, 0), newId));
        Assert.False(SketchOps.ExtendAt(sk, l, V2(9, 0), newId));
        var corner = ((SkLine)sk.Entities.First(e => e.Id == l)).B;
        Assert.Equal(RelationKinds.PROJECTED_LOCKED, SketchOps.FilletCorner(sk, corner, 2, newId));
        Assert.Equal(before, ParametricJson.Serialize(sk));
        _ = m;
        // Drawn geometry is still trimmed where it crosses projected geometry.
        Assert.True(SketchOps.TrimAt(sk, "u", V2(5, 3), newId));
    }

    [Fact]
    public void MakesClosedProfilesFromAProjectedOutline()
    {
        var sk = H.Sketch("S", new());
        var newId = OpsIds.IdFactory(sk);
        var c = new[] { V(0, 0, 0), V(10, 0, 0), V(10, 5, 0), V(0, 5, 0) };
        for (var i = 0; i < c.Length; i++) External.ProjectEdgeInto(sk, Front, Edge($"e{i}", c[i], c[(i + 1) % c.Length]), newId);
        Assert.Single(Profiles.BuildProfiles(sk.Entities).Regions);
    }

    [Fact]
    public void RejectsMalformedLinksAndRecordsTheFeaturesASketchProjectsFrom()
    {
        var baseSk = H.Sketch("S2", new()
        {
            new SkPoint
            {
                Id = "p", X = 0, Y = 0,
                Ext = ExtRef.OfEdge(new EdgeRef { Name = "E1:cap1|E1:side:l3", Sig = new EdgeSig { Type = "line", M = V(0, 0, 0), Len = 1 } }),
            },
        });
        Assert.True(Valid(baseSk));
        Assert.Equal(new[] { "E1" }, Features.Dependencies(baseSk));
        var vertexRef = H.Sketch("S2", new()
        {
            new SkPoint { Id = "p", X = 0, Y = 0, Ext = ExtRef.OfVertex(new(), V(0, 0, 0)) },
        });
        Assert.False(Valid(vertexRef));
        var splineRef = H.Sketch("S2", new()
        {
            new SkSpline
            {
                Id = "s", Pts = new() { "a", "b" },
                Ext = ExtRef.OfEdge(new EdgeRef { Name = "x", Sig = new EdgeSig { Type = "line", M = V(0, 0, 0), Len = 1 } }),
            },
        });
        Assert.False(Valid(splineRef));
    }

    // ---- linked geometry in the kernel ----

    /// <summary>A box from the front plane, and a second sketch on its top face projecting one edge with a circle on its end.</summary>
    private static (ModelBuilder B, List<Feature> Features, Frame Fr) Setup()
    {
        var b = new ModelBuilder();
        var box = new List<Feature> { H.Sketch("S1", H.Rect(0, 0, 30, 20, "r")), H.Extrude("E1", "S1", 10) };
        var first = b.Build(Req(box.ToArray()));
        var top = first.Faces.First(f => f.Name == "E1:cap1");
        var fr = top.Frame!.Value;
        var edge = first.Edges.First(e =>
            Math.Abs(e.A.Z - 10) < 1e-6 && Math.Abs(e.B.Z - 10) < 1e-6 && Math.Abs(e.A.Y - 20) < 1e-6 && Math.Abs(e.B.Y - 20) < 1e-6);
        var s2 = H.Sketch("S2", new(), PlaneRef.OfFace(new FaceRef
        {
            Name = top.Name,
            Sig = new FaceSig { Type = top.Type, C = top.Center, N = top.Normal, Area = top.Area },
        }));
        var newId = OpsIds.IdFactory(s2);
        var l = External.ProjectEdgeInto(s2, fr, Named(edge), newId, constructionOpt: true)!;
        var ln = (SkLine)s2.Entities.First(e => e.Id == l);
        // A circle centred on the end of the edge at x = 30, held there by a coincident relation.
        var end = new[] { ln.A, ln.B }.First(id =>
        {
            var p = (SkPoint)s2.Entities.First(e => e.Id == id);
            return Math.Abs(fr.O.X + p.X * fr.X.X + p.Y * fr.Y.X - 30) < 1e-6;
        });
        var pe = (SkPoint)s2.Entities.First(e => e.Id == end);
        s2.Entities.Add(new SkPoint { Id = "cc", X = pe.X + 1, Y = pe.Y + 1 });
        s2.Entities.Add(new SkCircle { Id = "circ", C = "cc", R = 3 });
        s2.Constraints.Add(new SkConstraint { Id = "k", Type = "coincident", Refs = new() { "cc", end } });
        s2.Constraints.Add(new SkConstraint { Id = "d", Type = "diameter", Refs = new() { "circ" }, Value = 6, At = V2(0, 0), Name = "D1" });
        Solver.SolveSketch(s2.Entities, s2.Constraints, new SolveOptions { ValueOf = d => d.Value?.Number ?? 0 });
        var features = new List<Feature>(box) { s2, H.Extrude("E2", "S2", 5) };
        (features[3] as ExtrudeFeature)!.Flip = false;
        return (b, features, fr);
    }

    private static double[] CircleCentre(BuildResult res, Frame fr)
    {
        var c = (SkPoint)res.Sketches!["S2"].Entities.First(e => e.Id == "cc");
        return new[]
        {
            fr.O.X + c.X * fr.X.X + c.Y * fr.Y.X,
            fr.O.Y + c.X * fr.X.Y + c.Y * fr.Y.Y,
        };
    }

    [Fact]
    public void MovesProjectedGeometryAndWhatIsConstrainedToItWhenAnEarlierFeatureChanges()
    {
        var (b, features, fr) = Setup();
        var res = b.Build(Req(features.ToArray()));
        Assert.True(res.Status.All(s => s.Ok && string.IsNullOrEmpty(s.Warning)));
        H.CloseTo(30, CircleCentre(res, fr)[0], 6);
        // Widen the box from 30 to 45: the stored sketch still has the old geometry.
        var wider = CloneFeatures(features);
        var s1 = (SketchFeature)wider[0];
        foreach (var p in s1.Entities.OfType<SkPoint>()) if (p.X == 30) p.X = 45;
        var res2 = b.Build(Req(wider.ToArray()));
        Assert.True(res2.Status.All(s => s.Ok && string.IsNullOrEmpty(s.Warning)));
        H.CloseTo(45, CircleCentre(res2, fr)[0], 6);
        H.CloseTo(20, CircleCentre(res2, fr)[1], 6);
        // The boss on the circle moved with it: its centre of mass is at x = 45 now.
        var boss = res2.Faces.Where(f => f.Feature == "E2" && f.Type == "cylinder").ToList();
        Assert.True(boss.Count > 0);
        H.CloseTo(45, boss[0].Axis!.P.X, 4);
    }

    [Fact]
    public void KeepsProjectedGeometryInPlaceWithAWarningWhenItsEdgeIsGone()
    {
        var (b, features, _) = Setup();
        // A different first sketch: a circle has no straight edges to find.
        var changed = CloneFeatures(features);
        ((SketchFeature)changed[0]).Entities = new()
        {
            new SkPoint { Id = "cp", X = 15, Y = 10 },
            new SkCircle { Id = "ci", C = "cp", R = 8 },
        };
        var res = b.Build(Req(changed.ToArray()));
        var s2 = res.Status.First(s => s.Id == "S2");
        Assert.True(s2.Ok);
        Assert.Matches("lost its model edge", s2.Warning!);
        Assert.Single(res.Sketches!["S2"].Lost);
    }

    [Fact]
    public void SolvesALinkedSketchWhoseDimensionsAreExpressionsWithTheirEvaluatedValues()
    {
        var (_, features, _) = Setup();
        var doc = Document.NewDocument("Linked");
        doc.Features = CloneFeatures(features);
        doc.Variables = new() { new Variable { Id = "v", Name = "Dia", Expr = "8" } };
        var s2 = (SketchFeature)doc.Features.First(f => f.Id == "S2");
        s2.Constraints.First(c => c.Id == "d").Value = "=Dia";
        var resolved = new DocStore(doc).Resolve();
        var r2 = (SketchFeature)resolved.Features.First(f => f.Id == "S2");
        Assert.Equal(8, r2.Constraints.First(c => c.Id == "d").Value!.Value.Number);
        Assert.Empty(resolved.Errors);
        var b = new ModelBuilder();
        var res = b.Build(Req(resolved.Features.ToArray()));
        Assert.True(res.Status.All(s => s.Ok));
        var circ = (SkCircle)res.Sketches!["S2"].Entities.First(e => e.Id == "circ");
        H.CloseTo(4, circ.R, 9);
    }
}
