// Ported from reference/everything/src/parametric/tests/surfaces.test.ts (AGPL-3.0-only).
// Surface modeling on the real OpenCascade kernel: surface bodies (made, changed and
// used by the surface features) and the solid path left as it was for parts without them.

using System.Text;
using System.Text.Json.Nodes;
using BkCad.Parametric.App;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class SurfacesTests
{
    private static SkEntity P(string id, double x, double y) => new SkPoint { Id = id, X = x, Y = y };
    private static SkEntity L(string id, string a, string b, bool construction = false)
        => construction ? new SkLine { Id = id, A = a, B = b, Construction = true } : new SkLine { Id = id, A = a, B = b };
    private static SkEntity Arc(string id, string c, string a, string b) => new SkArc { Id = id, C = c, A = a, B = b };

    /// <summary>An open polyline.</summary>
    private static List<SkEntity> Open(string prefix, (double X, double Y)[] pts)
    {
        var ents = new List<SkEntity>();
        for (var i = 0; i < pts.Length; i++) ents.Add(P($"{prefix}p{i}", pts[i].X, pts[i].Y));
        for (var i = 1; i < pts.Length; i++) ents.Add(L($"{prefix}l{i - 1}", $"{prefix}p{i - 1}", $"{prefix}p{i}"));
        return ents;
    }

    private static T Surf<T>(FeatureType type, string id, Action<T>? extra = null) where T : Feature
    {
        var f = (T)Surfaces.NewSurfaceFeature(type, id, id, 10);
        extra?.Invoke(f);
        return f;
    }

    private static BuildRequest Req(params Feature[] features) => Req((IEnumerable<Feature>)features, null);

    private static BuildRequest Req(IEnumerable<Feature> features, Feature? preview = null)
    {
        var list = features.ToList();
        return new BuildRequest { Features = list, UpTo = list.Count, Blobs = new(), Quality = 0, Preview = preview };
    }

    private static void Ok(BuildResult res)
    {
        var bad = res.Status.Where(s => !s.Ok).ToList();
        Assert.True(bad.Count == 0, string.Join("; ", bad.Select(s => $"{s.Id}: {s.Error}")));
    }

    private static void Fails(FeatureStatus s, string pattern)
    {
        Assert.False(s.Ok, $"{s.Id} should fail");
        Assert.Matches(pattern, s.Error ?? "");
    }

    /// <summary>Surface area of the build's surface bodies (from the face list).</summary>
    private static double SurfaceArea(BuildResult res) => res.Faces.Where(f => f.Body != null).Sum(f => f.Area);

    private static List<FaceInfo> SurfaceFaces(BuildResult res) => res.Faces.Where(f => f.Body != null).ToList();

    private static FaceRef FaceRefOf(BuildResult res, Func<FaceInfo, bool> pred)
    {
        var f = res.Faces.FirstOrDefault(pred) ?? throw new Exception("no such face");
        return new FaceRef { Name = f.Name, Sig = new FaceSig { Type = f.Type, C = f.Center, N = f.Normal, Area = f.Area } };
    }

    private static List<EdgeRef> EdgeRefOf(BuildResult res, Func<EdgeInfo, bool> pred)
        => res.Edges.Where(pred).Select(e => new EdgeRef { Name = e.Name, Sig = new EdgeSig { Type = e.Type, M = e.Mid, Len = e.Length } }).ToList();

    private static bool Near(Vec3 a, double x, double y, double z, double tol = 1e-3)
        => Math.Abs(a.X - x) < tol && Math.Abs(a.Y - y) < tol && Math.Abs(a.Z - z) < tol;

    private static void JsonEq<T>(T a, T b)
    {
        Assert.Equal(ParametricJson.Serialize(a), ParametricJson.Serialize(b));
    }

    private static void SameMesh(MeshData a, MeshData b)
    {
        void Arr<T>(T[] x, T[] y, string name)
        {
            Assert.True(x.Length == y.Length, $"{name} length {x.Length} != {y.Length}");
            for (var i = 0; i < x.Length; i++)
                Assert.True(EqualityComparer<T>.Default.Equals(x[i], y[i]), $"{name}[{i}] {x[i]} != {y[i]}");
        }
        Arr(a.Positions, b.Positions, "positions");
        Arr(a.Normals, b.Normals, "normals");
        Arr(a.Indices, b.Indices, "indices");
        Arr(a.VertexFace, b.VertexFace, "vertexFace");
        Arr(a.EdgePositions, b.EdgePositions, "edgePositions");
        Arr(a.EdgeIds, b.EdgeIds, "edgeIds");
        Arr(a.Vertices, b.Vertices, "vertices");
    }

    private static JsonObject Node(Feature f) => JsonNode.Parse(ParametricJson.Serialize(f))!.AsObject();

    // ---- surface bodies ----

    [Fact]
    public void ExtrudesAnOpenSketchIntoASurfaceBodyBesideNoSolid()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(
            H.Sketch("S1", Open("a", new[] { (0.0, 0.0), (20.0, 0.0), (20.0, 10.0) })),
            Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "F1", f => { f.Sketch = "S1"; f.Depth = 5; })));
        Ok(res);
        Assert.False(b.HasBody);
        var faces = SurfaceFaces(res);
        Assert.Equal(2, faces.Count);
        Assert.Equal(new[] { "F1:side:al0", "F1:side:al1" }, faces.Select(f => f.Name).OrderBy(x => x, StringComparer.Ordinal).ToList());
        H.CloseTo(150, SurfaceArea(res), 6);
        Assert.NotNull(res.Surfaces);
        Assert.Equal(0, res.Surfaces!.Face);
        Assert.Equal(0, res.Surfaces!.Edge);
        Assert.True(Near(res.Bbox!.Min, 0, 0, 0) && Near(res.Bbox!.Max, 20, 10, 5));
        // The shared edge joins the two faces; the others bound one face each.
        var shared = res.Edges.Where(e => e.Faces.Count == 2).ToList();
        Assert.Single(shared);
        Assert.True(res.Edges.All(e => e.Body == "F1"));
        Assert.True(res.Mesh!.Indices.Length > 0);
        var mp = b.MassProperties()!;
        Assert.False(mp.Solid);
        Assert.Equal(0, mp.Volume);
        H.CloseTo(150, mp.SurfaceArea!.Value, 6);
    }

    [Fact]
    public void ExtrudesAClosedSketchIntoAnOpenTubeMidPlaneAndInTwoDirections()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(
            H.Sketch("S1", H.Rect(0, 0, 10, 6)),
            Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "F1", f => { f.Sketch = "S1"; f.Depth = 4; f.End = "midPlane"; })));
        Ok(res);
        Assert.Equal(4, SurfaceFaces(res).Count);
        H.CloseTo(32 * 4, SurfaceArea(res), 6);
        H.CloseTo(-2, res.Bbox!.Min.Z, 6);
        H.CloseTo(2, res.Bbox!.Max.Z, 6);
        res = b.Build(Req(
            H.Sketch("S1", H.Rect(0, 0, 10, 6)),
            Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "F1", f => { f.Sketch = "S1"; f.Depth = 4; f.Dir2 = new SurfaceDir2 { Depth = 1 }; })));
        Ok(res);
        H.CloseTo(-1, res.Bbox!.Min.Z, 6);
        H.CloseTo(4, res.Bbox!.Max.Z, 6);
        H.CloseTo(32 * 5, SurfaceArea(res), 6);
    }

    [Fact]
    public void RevolvesALineIntoACylindricalSurfaceSkippingTheAxis()
    {
        var b = new ModelBuilder();
        var ents = Open("a", new[] { (5.0, 0.0), (5.0, 10.0) });
        ents.Add(P("c0", 0, -5)); ents.Add(P("c1", 0, 15)); ents.Add(L("cl", "c0", "c1", true));
        var res = b.Build(Req(
            H.Sketch("S1", ents),
            Surf<SurfaceRevolveFeature>(FeatureType.surfaceRevolve, "F1", f => { f.Sketch = "S1"; f.Angle = 360; })));
        Ok(res);
        H.CloseTo(2 * Math.PI * 5 * 10, SurfaceArea(res), 3);
        var half = b.Build(Req(
            H.Sketch("S1", Open("a", new[] { (5.0, 0.0), (5.0, 10.0) }).Concat(new[] { P("c0", 0, -5), P("c1", 0, 15), L("cl", "c0", "c1", true) }).ToList()),
            Surf<SurfaceRevolveFeature>(FeatureType.surfaceRevolve, "F1", f => { f.Sketch = "S1"; f.Angle = 180; f.End = "midPlane"; })));
        Ok(half);
        H.CloseTo(Math.PI * 5 * 10, SurfaceArea(half), 3);
        // A line across the centerline says so.
        var across = Open("a", new[] { (-5.0, 0.0), (5.0, 10.0) });
        across.Add(P("c0", 0, -5)); across.Add(P("c1", 0, 15)); across.Add(L("cl", "c0", "c1", true));
        var bad = b.Build(Req(
            H.Sketch("S1", across),
            Surf<SurfaceRevolveFeature>(FeatureType.surfaceRevolve, "F1", f => { f.Sketch = "S1"; f.Angle = 360; })));
        Fails(bad.Status[1], "crosses the axis of revolution");
    }

    [Fact]
    public void LoftsOpenAndClosedProfilesIntoSurfacesAndSweepsAnOpenProfile()
    {
        var b = new ModelBuilder();
        var top = PlaneRef.OfFeature("PL");
        Feature plane = new PlaneFeature { Id = "PL", Name = "PL", Ref = PlaneRef.OfBase(BasePlane.top), Offset = 10, Flip = false };
        // Two parallel lines 10 apart: a flat ruled strip.
        var res = b.Build(Req(
            plane,
            H.Sketch("S1", Open("a", new[] { (0.0, 0.0), (10.0, 0.0) }), PlaneRef.OfBase(BasePlane.top)),
            H.Sketch("S2", Open("b", new[] { (0.0, 0.0), (10.0, 0.0) }), top),
            Surf<SurfaceLoftFeature>(FeatureType.surfaceLoft, "F1", f => f.Profiles = new() { "S1", "S2" })));
        Ok(res);
        H.CloseTo(100, SurfaceArea(res), 4);
        // Circles of radius 5 and 3, 10 apart: a frustum's side.
        res = b.Build(Req(
            new PlaneFeature { Id = "PL", Name = "PL", Ref = PlaneRef.OfBase(BasePlane.top), Offset = 10, Flip = false },
            H.Sketch("S1", H.Circle(0, 0, 5), PlaneRef.OfBase(BasePlane.top)),
            H.Sketch("S2", H.Circle(0, 0, 3), top),
            Surf<SurfaceLoftFeature>(FeatureType.surfaceLoft, "F1", f => { f.Profiles = new() { "S1", "S2" }; f.Ruled = true; })));
        Ok(res);
        H.CloseTo(Math.PI * (5 + 3) * Math.Sqrt(10 * 10 + 2 * 2), SurfaceArea(res), 2);
        // Mixed open and closed profiles cannot be lofted.
        res = b.Build(Req(
            new PlaneFeature { Id = "PL", Name = "PL", Ref = PlaneRef.OfBase(BasePlane.top), Offset = 10, Flip = false },
            H.Sketch("S1", H.Circle(0, 0, 5), PlaneRef.OfBase(BasePlane.top)),
            H.Sketch("S2", Open("b", new[] { (0.0, 0.0), (10.0, 0.0) }), top),
            Surf<SurfaceLoftFeature>(FeatureType.surfaceLoft, "F1", f => f.Profiles = new() { "S1", "S2" })));
        Fails(res.Status[3], "all open or all closed");
        // Hundreds of profiles (a damaged file) are refused at once instead of lofting for minutes.
        res = b.Build(Req(
            new PlaneFeature { Id = "PL", Name = "PL", Ref = PlaneRef.OfBase(BasePlane.top), Offset = 10, Flip = false },
            H.Sketch("S1", H.Circle(0, 0, 5), PlaneRef.OfBase(BasePlane.top)),
            H.Sketch("S2", H.Circle(0, 0, 3), top),
            Surf<SurfaceLoftFeature>(FeatureType.surfaceLoft, "F1", f => f.Profiles = Enumerable.Range(0, 400).Select(i => i % 2 == 0 ? "S1" : "S2").ToList())));
        Fails(res.Status[3], "at most 50 profiles");
        // A 5 mm line swept 20 mm up its own perpendicular.
        res = b.Build(Req(
            H.Sketch("S1", Open("p", new[] { (0.0, 0.0), (5.0, 0.0) }), PlaneRef.OfBase(BasePlane.top)),
            H.Sketch("S2", Open("q", new[] { (0.0, 0.0), (0.0, 20.0) }), PlaneRef.OfBase(BasePlane.front)),
            Surf<SurfaceSweepFeature>(FeatureType.surfaceSweep, "F1", f => { f.Profile = "S1"; f.Path = "S2"; })));
        Ok(res);
        H.CloseTo(100, SurfaceArea(res), 3);
    }

    [Fact]
    public void MakesPlanarSurfacesFromASketchAndFromALoopOfEdges()
    {
        var b = new ModelBuilder();
        var ents = H.Rect(0, 0, 20, 10);
        ents.AddRange(H.Circle(10, 5, 2));
        var res = b.Build(Req(
            H.Sketch("S1", ents),
            Surf<SurfacePlanarFeature>(FeatureType.surfacePlanar, "F1", f => f.Sketch = "S1")));
        Ok(res);
        H.CloseTo(200 - Math.PI * 4, SurfaceArea(res), 4);
        // The top edges of an extruded tube close a loop.
        var tube = new Feature[]
        {
            H.Sketch("S1", H.Rect(0, 0, 10, 6)),
            Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "F1", f => { f.Sketch = "S1"; f.Depth = 4; }),
        };
        res = b.Build(Req(tube));
        var topEdges = EdgeRefOf(res, e => Math.Abs(e.Mid.Z - 4) < 1e-6);
        Assert.Equal(4, topEdges.Count);
        res = b.Build(Req(tube.Concat(new Feature[]
        {
            Surf<SurfacePlanarFeature>(FeatureType.surfacePlanar, "F2", f => { f.Sketch = null; f.Edges = topEdges; }),
        })));
        Ok(res);
        var f2 = SurfaceFaces(res).Where(f => f.Body == "F2").ToList();
        Assert.Single(f2);
        H.CloseTo(60, f2[0].Area, 6);
        // Edges that do not close a loop say so.
        res = b.Build(Req(tube.Concat(new Feature[]
        {
            Surf<SurfacePlanarFeature>(FeatureType.surfacePlanar, "F2", f => { f.Sketch = null; f.Edges = topEdges.Take(2).ToList(); }),
        })));
        Fails(res.Status[2], "closed loop");
    }

    [Fact]
    public void OffsetsFacesOfTheSolidAndCopiesThemAtZeroDistance()
    {
        var b = new ModelBuilder();
        var box = new Feature[] { H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10) };
        var res0 = b.Build(Req(box));
        var top = FaceRefOf(res0, f => f.Name == "E1:cap1");
        var res = b.Build(Req(box.Concat(new Feature[]
        {
            Surf<SurfaceOffsetFeature>(FeatureType.surfaceOffset, "F1", f => { f.Faces = new() { top }; f.Distance = 5; }),
        })));
        Ok(res);
        var off = SurfaceFaces(res);
        Assert.Single(off);
        H.CloseTo(100, off[0].Area, 6);
        H.CloseTo(15, off[0].Center.Z, 6);
        H.CloseTo(1000, b.MassProperties()!.Volume, 6);
        // Flip offsets into the part; zero copies the face.
        res = b.Build(Req(box.Concat(new Feature[]
        {
            Surf<SurfaceOffsetFeature>(FeatureType.surfaceOffset, "F1", f => { f.Faces = new() { top }; f.Distance = 5; f.Flip = true; }),
        })));
        H.CloseTo(5, SurfaceFaces(res)[0].Center.Z, 6);
        res = b.Build(Req(box.Concat(new Feature[]
        {
            Surf<SurfaceOffsetFeature>(FeatureType.surfaceOffset, "F1", f => { f.Faces = new() { top }; f.Distance = 0; }),
        })));
        Ok(res);
        H.CloseTo(10, SurfaceFaces(res)[0].Center.Z, 6);
    }

    [Fact]
    public void RefusesToOffsetACurvedFaceInwardByItsRadiusOrMore()
    {
        var b = new ModelBuilder();
        var cyl = new Feature[] { H.Sketch("S1", H.Circle(0, 0, 5)), H.Extrude("E1", "S1", 10) };
        var side = FaceRefOf(b.Build(Req(cyl)), f => f.Type == "cylinder");
        var res = b.Build(Req(cyl.Concat(new Feature[]
        {
            Surf<SurfaceOffsetFeature>(FeatureType.surfaceOffset, "F1", f => { f.Faces = new() { side }; f.Distance = 4; f.Flip = true; }),
        })));
        Ok(res);
        H.CloseTo(1, SurfaceFaces(res)[0].Radius!.Value, 6);
        // 5 collapses the face onto the axis; 6 and 12 turned it inside out (radius 1 and 7).
        foreach (var distance in new[] { 5.0, 6.0, 12.0 })
        {
            res = b.Build(Req(cyl.Concat(new Feature[]
            {
                Surf<SurfaceOffsetFeature>(FeatureType.surfaceOffset, "F1", f => { f.Faces = new() { side }; f.Distance = distance; f.Flip = true; }),
            })));
            Fails(res.Status[2], "could not be offset");
            Assert.Empty(SurfaceFaces(res));
        }
        // Outward any distance is fine.
        res = b.Build(Req(cyl.Concat(new Feature[]
        {
            Surf<SurfaceOffsetFeature>(FeatureType.surfaceOffset, "F1", f => { f.Faces = new() { side }; f.Distance = 12; }),
        })));
        Ok(res);
        H.CloseTo(17, SurfaceFaces(res)[0].Radius!.Value, 6);
    }

    [Fact]
    public void FillsAClosedBoundaryOfEdges()
    {
        var b = new ModelBuilder();
        var tube = new Feature[]
        {
            H.Sketch("S1", H.Circle(0, 0, 5)),
            Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "F1", f => { f.Sketch = "S1"; f.Depth = 10; }),
        };
        var res = b.Build(Req(tube));
        var rim = EdgeRefOf(res, e => e.Type == "circle" && Math.Abs(e.Mid.Z - 10) < 1e-6);
        Assert.Single(rim);
        res = b.Build(Req(tube.Concat(new Feature[]
        {
            Surf<SurfaceFillFeature>(FeatureType.surfaceFill, "F2", f => f.Edges = rim),
        })));
        Ok(res);
        H.CloseTo(Math.PI * 25, SurfaceFaces(res).First(f => f.Body == "F2").Area, 2);
    }

    // ---- knit, thicken and cut ----

    /// <summary>A 10 × 6 × 4 tube with both ends capped by planar surfaces.</summary>
    private static Feature[] CappedTube(ModelBuilder b)
    {
        var tube = new Feature[]
        {
            H.Sketch("S1", H.Rect(0, 0, 10, 6)),
            Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "F1", f => { f.Sketch = "S1"; f.Depth = 4; }),
        };
        var res = b.Build(Req(tube));
        var bottom = EdgeRefOf(res, e => Math.Abs(e.Mid.Z) < 1e-6);
        var top = EdgeRefOf(res, e => Math.Abs(e.Mid.Z - 4) < 1e-6);
        return tube.Concat(new Feature[]
        {
            Surf<SurfacePlanarFeature>(FeatureType.surfacePlanar, "F2", f => { f.Sketch = null; f.Edges = bottom; }),
            Surf<SurfacePlanarFeature>(FeatureType.surfacePlanar, "F3", f => { f.Sketch = null; f.Edges = top; }),
        }).ToArray();
    }

    [Fact]
    public void KnitsAClosedSetOfSurfacesIntoASolidOfTheRightVolume()
    {
        var b = new ModelBuilder();
        var parts = CappedTube(b);
        var res0 = b.Build(Req(parts));
        FaceRef Pick(string id) => FaceRefOf(res0, f => f.Body == id);
        var res = b.Build(Req(parts.Concat(new Feature[]
        {
            Surf<SurfaceKnitFeature>(FeatureType.surfaceKnit, "K1", f => { f.Faces = new() { Pick("F1"), Pick("F2"), Pick("F3") }; f.Solid = true; }),
        })));
        Ok(res);
        Assert.True(b.HasBody);
        Assert.Empty(b.SurfaceBodies());
        H.CloseTo(240, b.MassProperties()!.Volume, 4);
        Assert.Equal(6, res.Faces.Count);
        // The solid's faces keep the surfaces' names.
        var lineId = ((SketchFeature)parts[0]).Entities.First(e => e.T == "line").Id;
        Assert.Contains("F1:side:" + lineId, res.Faces.Select(f => f.Name));
        // Without a cap the surfaces do not close.
        res = b.Build(Req(parts.Concat(new Feature[]
        {
            Surf<SurfaceKnitFeature>(FeatureType.surfaceKnit, "K1", f => { f.Faces = new() { Pick("F1"), Pick("F2") }; f.Solid = true; }),
        })));
        Fails(res.Status[4], "do not form a closed volume [(]4 open edges[)]");
        // The failed knit leaves the surfaces as they were.
        Assert.Equal(3, b.SurfaceBodies().Count);
        // As a surface: one body of the three.
        res = b.Build(Req(parts.Concat(new Feature[]
        {
            Surf<SurfaceKnitFeature>(FeatureType.surfaceKnit, "K1", f => f.Faces = new() { Pick("F1"), Pick("F2") }),
        })));
        Ok(res);
        Assert.Equal(new[] { "F3", "K1" }, b.SurfaceBodies().Select(x => x.Id).OrderBy(x => x, StringComparer.Ordinal).ToList());
        Assert.Equal(5, SurfaceFaces(res).Count(f => f.Body == "K1"));
        // A tolerance as large as the part sews it into nothing.
        res = b.Build(Req(parts.Concat(new Feature[]
        {
            Surf<SurfaceKnitFeature>(FeatureType.surfaceKnit, "K1", f => { f.Faces = new() { Pick("F1"), Pick("F2") }; f.Tolerance = 1e6; }),
        })));
        Fails(res.Status[4], "Use a smaller knit tolerance");
    }

    [Fact]
    public void KnitsAClosedRevolvedSurfaceIntoASolidAndThickensIt()
    {
        var b = new ModelBuilder();
        var ballEnts = new List<SkEntity> { P("c0", 0, -5), P("c1", 0, 5), P("o", 0, 0), Arc("arc", "o", "c0", "c1"), P("x0", 0, -8), P("x1", 0, 8), L("cl", "x0", "x1", true) };
        var ball = new Feature[]
        {
            H.Sketch("S1", ballEnts),
            Surf<SurfaceRevolveFeature>(FeatureType.surfaceRevolve, "R1", f => { f.Sketch = "S1"; f.Angle = 360; }),
        };
        var face = FaceRefOf(b.Build(Req(ball)), f => f.Body == "R1");
        var res = b.Build(Req(ball.Concat(new Feature[]
        {
            Surf<SurfaceKnitFeature>(FeatureType.surfaceKnit, "K1", f => { f.Faces = new() { face }; f.Solid = true; }),
        })));
        Ok(res);
        Assert.Empty(b.SurfaceBodies());
        H.CloseTo((4.0 / 3) * Math.PI * 125, b.MassProperties()!.Volume, 3);
        // Thickened, it is a hollow ball: out, in or both ways.
        double BallShell(double r0, double r1) => (4.0 / 3) * Math.PI * (Math.Pow(r1, 3) - Math.Pow(r0, 3));
        var sides = new Dictionary<string, double>
        {
            ["front"] = BallShell(5, 6),
            ["back"] = BallShell(4, 5),
            ["both"] = BallShell(4.5, 5.5),
        };
        var got = new List<double>();
        foreach (var side in new[] { "front", "back", "both" })
        {
            Ok(b.Build(Req(ball.Concat(new Feature[]
            {
                Surf<ThickenFeature>(FeatureType.thicken, "T1", f => { f.Faces = new() { face }; f.Thickness = 1; f.Side = side; }),
            }))));
            got.Add(b.MassProperties()!.Volume);
        }
        H.CloseTo(sides["both"], got[2], 3);
        var sorted = new[] { got[0], got[1] }.OrderBy(x => x).ToList();
        H.CloseTo(sides["back"], sorted[0], 3);
        H.CloseTo(sides["front"], sorted[1], 3);
        var bad = b.Build(Req(ball.Concat(new Feature[]
        {
            Surf<ThickenFeature>(FeatureType.thicken, "T1", f => { f.Faces = new() { face }; f.Thickness = 12; f.Side = "both"; }),
        })));
        Fails(bad.Status[2], "could not be thickened");
    }

    [Fact]
    public void ThickensASurfaceIntoASolidOfAreaTimesThicknessEitherSideOrBoth()
    {
        var b = new ModelBuilder();
        var baseParts = new Feature[]
        {
            H.Sketch("S1", H.Rect(0, 0, 20, 10)),
            Surf<SurfacePlanarFeature>(FeatureType.surfacePlanar, "F1", f => f.Sketch = "S1"),
        };
        var res0 = b.Build(Req(baseParts));
        var face = FaceRefOf(res0, f => f.Body == "F1");
        var res = b.Build(Req(baseParts.Concat(new Feature[]
        {
            Surf<ThickenFeature>(FeatureType.thicken, "T1", f => { f.Faces = new() { face }; f.Thickness = 2; }),
        })));
        Ok(res);
        H.CloseTo(400, b.MassProperties()!.Volume, 4);
        Assert.Empty(b.SurfaceBodies());
        H.CloseTo(0, res.Bbox!.Min.Z, 6);
        H.CloseTo(2, res.Bbox!.Max.Z, 6);
        res = b.Build(Req(baseParts.Concat(new Feature[]
        {
            Surf<ThickenFeature>(FeatureType.thicken, "T1", f => { f.Faces = new() { face }; f.Thickness = 2; f.Side = "back"; }),
        })));
        H.CloseTo(-2, res.Bbox!.Min.Z, 6);
        res = b.Build(Req(baseParts.Concat(new Feature[]
        {
            Surf<ThickenFeature>(FeatureType.thicken, "T1", f => { f.Faces = new() { face }; f.Thickness = 2; f.Side = "both"; }),
        })));
        H.CloseTo(-1, res.Bbox!.Min.Z, 6);
        H.CloseTo(1, res.Bbox!.Max.Z, 6);
        H.CloseTo(400, b.MassProperties()!.Volume, 4);
    }

    [Fact]
    public void ThickensALoftedSurfaceAndASurfaceWithSharpEdges()
    {
        var b = new ModelBuilder();
        Feature plane = new PlaneFeature { Id = "PL", Name = "PL", Ref = PlaneRef.OfBase(BasePlane.top), Offset = 20, Flip = false };
        var s2Ents = new List<SkEntity>
        {
            P("b0", 0, 0), P("b1", 15, -5), P("b2", 30, 0),
            new SkSpline { Id = "bs", Pts = new() { "b0", "b1", "b2" } },
        };
        var loft = new Feature[]
        {
            plane,
            H.Sketch("S1", Open("a", new[] { (0.0, 0.0), (30.0, 0.0) }), PlaneRef.OfBase(BasePlane.top)),
            H.Sketch("S2", s2Ents, PlaneRef.OfFeature("PL")),
            Surf<SurfaceLoftFeature>(FeatureType.surfaceLoft, "F1", f => f.Profiles = new() { "S1", "S2" }),
        };
        var res = b.Build(Req(loft));
        Ok(res);
        var area = SurfaceArea(res);
        res = b.Build(Req(loft.Concat(new Feature[]
        {
            Surf<ThickenFeature>(FeatureType.thicken, "T1", f => { f.Faces = new() { FaceRefOf(res, x => x.Body == "F1") }; f.Thickness = 1; }),
        })));
        Ok(res);
        Assert.True(b.MassProperties()!.Volume / area > 0.9);
        Assert.True(b.MassProperties()!.Volume / area < 1.1);
        // An L of two faces at a right angle.
        var ell = new Feature[]
        {
            H.Sketch("S1", Open("a", new[] { (0.0, 0.0), (20.0, 0.0), (20.0, 10.0) })),
            Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "F1", f => { f.Sketch = "S1"; f.Depth = 5; }),
        };
        var lRes = b.Build(Req(ell));
        var lFace = FaceRefOf(lRes, f => f.Body == "F1");
        res = b.Build(Req(ell.Concat(new Feature[]
        {
            Surf<ThickenFeature>(FeatureType.thicken, "T1", f => { f.Faces = new() { lFace }; f.Thickness = 1; }),
        })));
        Ok(res);
        // 150 of slabs, less the 5 they overlap inside the corner or with the 5 of the corner filled outside it.
        Assert.True(new[] { 145.0, 155.0 }.Any(x => Math.Abs(b.MassProperties()!.Volume - x) < 1e-3));
        var front = b.MassProperties()!.Volume;
        Ok(b.Build(Req(ell.Concat(new Feature[]
        {
            Surf<ThickenFeature>(FeatureType.thicken, "T1", f => { f.Faces = new() { lFace }; f.Thickness = 1; f.Side = "back"; }),
        }))));
        H.CloseTo(300 - front, b.MassProperties()!.Volume, 3);
        Ok(b.Build(Req(ell.Concat(new Feature[]
        {
            Surf<ThickenFeature>(FeatureType.thicken, "T1", f => { f.Faces = new() { lFace }; f.Thickness = 1; f.Side = "both"; }),
        }))));
        H.CloseTo(150, b.MassProperties()!.Volume, 3);
        // A closed rectangular tube, outward: 2 × (10 + 6) × 4 walls and the four corners.
        var tube = new Feature[]
        {
            H.Sketch("S1", H.Rect(0, 0, 10, 6)),
            Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "F1", f => { f.Sketch = "S1"; f.Depth = 4; }),
        };
        res = b.Build(Req(tube));
        res = b.Build(Req(tube.Concat(new Feature[]
        {
            Surf<ThickenFeature>(FeatureType.thicken, "T1", f => { f.Faces = new() { FaceRefOf(res, x => x.Body == "F1") }; f.Thickness = 1; }),
        })));
        Ok(res);
        Assert.True(new[] { 128.0 + 16, 128.0 - 16 }.Any(x => Math.Abs(b.MassProperties()!.Volume - x) < 1e-3));
    }

    [Fact]
    public void ThickensStronglyCurvedSurfacesByMoreOrLessThanAreaTimesThickness()
    {
        var b = new ModelBuilder();
        // A dome of radius 5 (a quarter arc revolved about Y).
        var domeEnts = new List<SkEntity> { P("c0", 0, -5), P("c1", 5, 0), P("o", 0, 0), Arc("arc", "o", "c0", "c1"), P("x0", 0, -8), P("x1", 0, 8), L("cl", "x0", "x1", true) };
        var dome = new Feature[]
        {
            H.Sketch("S1", domeEnts),
            Surf<SurfaceRevolveFeature>(FeatureType.surfaceRevolve, "R1", f => { f.Sketch = "S1"; f.Angle = 360; }),
        };
        var face = FaceRefOf(b.Build(Req(dome)), f => f.Body == "R1");
        double Shell(double r0, double r1) => (2.0 / 3) * Math.PI * (Math.Pow(r1, 3) - Math.Pow(r0, 3));
        var res = b.Build(Req(dome.Concat(new Feature[]
        {
            Surf<ThickenFeature>(FeatureType.thicken, "T1", f => { f.Faces = new() { face }; f.Thickness = 7; }),
        })));
        Ok(res);
        H.CloseTo(Shell(5, 12), b.MassProperties()!.Volume, 3);
        res = b.Build(Req(dome.Concat(new Feature[]
        {
            Surf<ThickenFeature>(FeatureType.thicken, "T1", f => { f.Faces = new() { face }; f.Thickness = 4; f.Side = "back"; }),
        })));
        Ok(res);
        H.CloseTo(Shell(1, 5), b.MassProperties()!.Volume, 3);
        // Inward past the centre cannot be thickened.
        res = b.Build(Req(dome.Concat(new Feature[]
        {
            Surf<ThickenFeature>(FeatureType.thicken, "T1", f => { f.Faces = new() { face }; f.Thickness = 6; f.Side = "back"; }),
        })));
        Fails(res.Status[2], "could not be thickened");
        // An open tube of radius 5 thickened 20 outward.
        var tube = new Feature[]
        {
            H.Sketch("S1", H.Circle(0, 0, 5)),
            Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "F1", f => { f.Sketch = "S1"; f.Depth = 10; }),
        };
        var tf = FaceRefOf(b.Build(Req(tube)), f => f.Body == "F1");
        res = b.Build(Req(tube.Concat(new Feature[]
        {
            Surf<ThickenFeature>(FeatureType.thicken, "T1", f => { f.Faces = new() { tf }; f.Thickness = 20; f.Side = "back"; }),
        })));
        Ok(res);
        H.CloseTo(Math.PI * (25 * 25 - 5 * 5) * 10, b.MassProperties()!.Volume, 2);
    }

    [Fact]
    public void CutsWithAThickenedSurface()
    {
        var b = new ModelBuilder();
        var s2 = H.Sketch("S2", H.Rect(5, 5, 15, 15), PlaneRef.OfBase(BasePlane.front));
        var parts = new Feature[]
        {
            H.Sketch("S1", H.Rect(0, 0, 20, 20)), H.Extrude("E1", "S1", 10),
            s2,
            Surf<SurfacePlanarFeature>(FeatureType.surfacePlanar, "F1", f => f.Sketch = "S2"),
        };
        // The surface lies on the bottom of the box and is thickened into it.
        var res0 = b.Build(Req(parts));
        var res = b.Build(Req(parts.Concat(new Feature[]
        {
            Surf<ThickenFeature>(FeatureType.thicken, "T1", f => { f.Faces = new() { FaceRefOf(res0, x => x.Body == "F1") }; f.Thickness = 3; f.Cut = true; }),
        })));
        Ok(res);
        H.CloseTo(4000 - 300, b.MassProperties()!.Volume, 3);
    }

    [Fact]
    public void CutsTheSolidWithASurfaceKeepingTheSideAgainstItsNormalOrTheOther()
    {
        var b = new ModelBuilder();
        Feature PlaneAt(double offset) => new PlaneFeature { Id = "PL", Name = "PL", Ref = PlaneRef.OfBase(BasePlane.front), Offset = offset, Flip = false };
        var parts = new Feature[]
        {
            H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10),
            PlaneAt(3),
            H.Sketch("S2", H.Rect(-5, -5, 15, 15), PlaneRef.OfFeature("PL")),
            Surf<SurfacePlanarFeature>(FeatureType.surfacePlanar, "F1", f => f.Sketch = "S2"),
        };
        var res0 = b.Build(Req(parts));
        var face = FaceRefOf(res0, f => f.Body == "F1");
        var res = b.Build(Req(parts.Concat(new Feature[]
        {
            Surf<SurfaceCutFeature>(FeatureType.surfaceCut, "C1", f => f.Face = face),
        })));
        Ok(res);
        // The surface faces +Z: the material above it goes.
        H.CloseTo(300, b.MassProperties()!.Volume, 4);
        // The surface stays, at the top of what is left.
        H.CloseTo(3, res.Bbox!.Max.Z, 6);
        Assert.Single(b.SurfaceBodies());
        res = b.Build(Req(parts.Concat(new Feature[]
        {
            Surf<SurfaceCutFeature>(FeatureType.surfaceCut, "C1", f => { f.Face = face; f.Flip = true; }),
        })));
        Ok(res);
        H.CloseTo(700, b.MassProperties()!.Volume, 4);
        // The new face is named by the cut.
        Assert.Contains(res.Faces, f => f.Body == null && f.Name.StartsWith("C1:"));
        // A surface that misses the body.
        var farFace = new FaceRef { Name = face.Name, Sig = new FaceSig { Type = face.Sig.Type, C = new Vec3(5, 5, 30), N = face.Sig.N, Area = face.Sig.Area } };
        res = b.Build(Req(new Feature[]
        {
            parts[0], parts[1], PlaneAt(30), parts[3], parts[4],
            Surf<SurfaceCutFeature>(FeatureType.surfaceCut, "C1", f => f.Face = farFace),
        }));
        Fails(res.Status[5], "does not cut the body");
    }

    // ---- trim, extend and delete face ----

    private static Feature[] Square() => new Feature[]
    {
        H.Sketch("S1", H.Rect(0, 0, 20, 20)),
        Surf<SurfacePlanarFeature>(FeatureType.surfacePlanar, "F1", f => f.Sketch = "S1"),
    };

    /// <summary>A plane at x = 5 (the Right plane faces +X).</summary>
    private static PlaneFeature Cutter(double offset = 5) => new() { Id = "PL", Name = "PL", Ref = PlaneRef.OfBase(BasePlane.right), Offset = offset, Flip = false };

    private static TrimTool PlaneTool() => new() { Kind = "plane", Plane = PlaneRef.OfFeature("PL") };

    [Fact]
    public void TrimsWithAPlaneKeepingTheSideOrThePickedPiece()
    {
        var b = new ModelBuilder();
        var square = Square();
        var res0 = b.Build(Req(square.Concat(new Feature[] { Cutter() })));
        var face = FaceRefOf(res0, f => f.Body == "F1");
        var res = b.Build(Req(square.Concat(new Feature[]
        {
            Cutter(),
            Surf<SurfaceTrimFeature>(FeatureType.surfaceTrim, "T1", f => { f.Faces = new() { face }; f.Tool = PlaneTool(); }),
        })));
        Ok(res);
        H.CloseTo(15 * 20, SurfaceArea(res), 4);
        Assert.Equal(new[] { "T1" }, b.SurfaceBodies().Select(x => x.Id).ToList());
        // The trimmed face keeps its name.
        Assert.Equal("F1:p0", SurfaceFaces(res)[0].Name);
        res = b.Build(Req(square.Concat(new Feature[]
        {
            Cutter(),
            Surf<SurfaceTrimFeature>(FeatureType.surfaceTrim, "T1", f => { f.Faces = new() { face }; f.Tool = PlaneTool(); f.Flip = true; }),
        })));
        H.CloseTo(5 * 20, SurfaceArea(res), 4);
        res = b.Build(Req(square.Concat(new Feature[]
        {
            Cutter(),
            Surf<SurfaceTrimFeature>(FeatureType.surfaceTrim, "T1", f => { f.Faces = new() { face }; f.Tool = PlaneTool(); f.Keep = new() { new Vec3(2, 10, 0) }; }),
        })));
        H.CloseTo(5 * 20, SurfaceArea(res), 4);
        // A plane beyond the surface, on the side it keeps: it does not cross the surface, rather than "nothing left on that side".
        res = b.Build(Req(square.Concat(new Feature[]
        {
            Cutter(50),
            Surf<SurfaceTrimFeature>(FeatureType.surfaceTrim, "T1", f => { f.Faces = new() { face }; f.Tool = PlaneTool(); }),
        })));
        Fails(res.Status[3], "does not cross the surface");
    }

    [Fact]
    public void TrimsWithASketchAndWithAnotherSurface()
    {
        var b = new ModelBuilder();
        var square = Square();
        Feature line = H.Sketch("S2", Open("t", new[] { (-5.0, 10.0), (25.0, 10.0) }));
        var res0 = b.Build(Req(square.Concat(new Feature[] { line })));
        var face = FaceRefOf(res0, f => f.Body == "F1");
        var res = b.Build(Req(square.Concat(new Feature[]
        {
            line,
            Surf<SurfaceTrimFeature>(FeatureType.surfaceTrim, "T1", f =>
            {
                f.Faces = new() { face };
                f.Tool = new TrimTool { Kind = "sketch", Sketch = "S2" };
                f.Keep = new() { new Vec3(10, 15, 0) };
            }),
        })));
        Ok(res);
        H.CloseTo(200, SurfaceArea(res), 4);
        H.CloseTo(15, SurfaceFaces(res)[0].Center.Y, 4);
        // A vertical wall surface across the square at y = 5.
        var wall = new Feature[]
        {
            H.Sketch("S3", Open("w", new[] { (-5.0, 5.0), (25.0, 5.0) })),
            Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "W1", f => { f.Sketch = "S3"; f.Depth = 10; f.End = "midPlane"; }),
        };
        var res1 = b.Build(Req(square.Concat(wall)));
        res = b.Build(Req(square.Concat(wall).Concat(new Feature[]
        {
            Surf<SurfaceTrimFeature>(FeatureType.surfaceTrim, "T1", f =>
            {
                f.Faces = new() { FaceRefOf(res1, x => x.Body == "F1") };
                f.Tool = new TrimTool { Kind = "surface", Face = FaceRefOf(res1, x => x.Body == "W1") };
                f.Keep = new() { new Vec3(10, 1, 0) };
            }),
        })));
        Ok(res);
        H.CloseTo(100, SurfaceFaces(res).Where(f => f.Body == "T1").Sum(f => f.Area), 4);
    }

    [Fact]
    public void TrimsAHoleWithACircleSketchKeepingOneSideOrTheOther()
    {
        var b = new ModelBuilder();
        var square = Square();
        Feature hole = H.Sketch("S2", H.Circle(10, 10, 3));
        var face = FaceRefOf(b.Build(Req(square.Concat(new Feature[] { hole }))), f => f.Body == "F1");
        // The square around the hole has the middle of its parameter range in the hole:
        // both pieces were taken for the same side, and both kept (or neither, flipped).
        var areas = new List<double>();
        foreach (var flip in new[] { false, true })
        {
            var res = b.Build(Req(square.Concat(new Feature[]
            {
                hole,
                Surf<SurfaceTrimFeature>(FeatureType.surfaceTrim, "T1", f =>
                {
                    f.Faces = new() { face };
                    f.Tool = new TrimTool { Kind = "sketch", Sketch = "S2" };
                    f.Flip = flip;
                }),
            })));
            Ok(res);
            Assert.Single(SurfaceFaces(res));
            areas.Add(SurfaceArea(res));
        }
        areas.Sort();
        H.CloseTo(Math.PI * 9, areas[0], 3);
        H.CloseTo(400 - Math.PI * 9, areas[1], 3);
    }

    [Fact]
    public void ExtendsASurfacePastAnEdgeTheSameSurfaceOrStraight()
    {
        var b = new ModelBuilder();
        var square = Square();
        var res0 = b.Build(Req(square));
        var right = EdgeRefOf(res0, e => Math.Abs(e.Mid.X - 20) < 1e-6);
        Assert.Single(right);
        var res = b.Build(Req(square.Concat(new Feature[]
        {
            Surf<SurfaceExtendFeature>(FeatureType.surfaceExtend, "X1", f => { f.Edges = right; f.Distance = 5; }),
        })));
        Ok(res);
        H.CloseTo(25 * 20, SurfaceArea(res), 4);
        H.CloseTo(25, res.Bbox!.Max.X, 6);
        res = b.Build(Req(square.Concat(new Feature[]
        {
            Surf<SurfaceExtendFeature>(FeatureType.surfaceExtend, "X1", f => { f.Edges = right; f.Distance = 5; f.Mode = "linear"; }),
        })));
        Ok(res);
        H.CloseTo(25 * 20, SurfaceArea(res), 4);
        H.CloseTo(25, res.Bbox!.Max.X, 6);
    }

    [Fact]
    public void ExtendsAFlatDiscPastItsCircularEdgeAsARingNotARectangle()
    {
        var b = new ModelBuilder();
        var disc = new Feature[]
        {
            H.Sketch("S1", H.Circle(0, 0, 5)),
            Surf<SurfacePlanarFeature>(FeatureType.surfacePlanar, "F1", f => f.Sketch = "S1"),
        };
        var rim = EdgeRefOf(b.Build(Req(disc)), _ => true);
        // Same surface grew one side of the plane's range: a 12 × 10 rectangle.
        var res = b.Build(Req(disc.Concat(new Feature[]
        {
            Surf<SurfaceExtendFeature>(FeatureType.surfaceExtend, "X1", f => { f.Edges = rim; f.Distance = 2; }),
        })));
        Fails(res.Status[2], "Use Linear");
        // Linear made a flat sliver along one direction.
        res = b.Build(Req(disc.Concat(new Feature[]
        {
            Surf<SurfaceExtendFeature>(FeatureType.surfaceExtend, "X1", f => { f.Edges = rim; f.Distance = 2; f.Mode = "linear"; }),
        })));
        Ok(res);
        H.CloseTo(Math.PI * 49, SurfaceArea(res), 2);
        H.CloseTo(-7, res.Bbox!.Min.X, 3);
        H.CloseTo(-7, res.Bbox!.Min.Y, 3);
        Assert.Single(res.Edges.Where(e => e.Faces.Count == 2));
        // A hole's edge grows into the hole, not over the face around it.
        var holedEnts = H.Rect(-10, -10, 10, 10);
        holedEnts.AddRange(H.Circle(0, 0, 4));
        var holed = new Feature[]
        {
            H.Sketch("S1", holedEnts),
            Surf<SurfacePlanarFeature>(FeatureType.surfacePlanar, "F1", f => f.Sketch = "S1"),
        };
        var hole = EdgeRefOf(b.Build(Req(holed)), e => e.Type == "circle");
        res = b.Build(Req(holed.Concat(new Feature[]
        {
            Surf<SurfaceExtendFeature>(FeatureType.surfaceExtend, "X1", f => { f.Edges = hole; f.Distance = 2; f.Mode = "linear"; }),
        })));
        Ok(res);
        H.CloseTo(400 - Math.PI * 4, SurfaceArea(res), 2);
    }

    [Fact]
    public void ExtendsOrOffsetsAnEdgeOrFaceNamedTwiceOnce()
    {
        var b = new ModelBuilder();
        var square = Square();
        var res0 = b.Build(Req(square));
        var right = EdgeRefOf(res0, e => Math.Abs(e.Mid.X - 20) < 1e-6);
        // Twice made two overlapping strips; thousands took minutes.
        var res = b.Build(Req(square.Concat(new Feature[]
        {
            Surf<SurfaceExtendFeature>(FeatureType.surfaceExtend, "X1", f => { f.Edges = Enumerable.Repeat(right[0], 2000).ToList(); f.Distance = 5; f.Mode = "linear"; }),
        })));
        Ok(res);
        var areas = SurfaceFaces(res).Select(f => f.Area).OrderBy(x => x).ToList();
        Assert.Equal(2, areas.Count);
        H.CloseTo(100, areas[0], 4);
        H.CloseTo(400, areas[1], 4);
        var face = FaceRefOf(res0, f => f.Body == "F1");
        res = b.Build(Req(square.Concat(new Feature[]
        {
            Surf<SurfaceOffsetFeature>(FeatureType.surfaceOffset, "O1", f => { f.Faces = new() { face, face }; f.Distance = 2; }),
        })));
        Ok(res);
        Assert.Single(SurfaceFaces(res).Where(f => f.Body == "O1"));
    }

    [Fact]
    public void DeletesFacesOfTheSolidIntoASurfaceBodyOrPatchesTheHole()
    {
        var b = new ModelBuilder();
        var box = new Feature[] { H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10) };
        var res0 = b.Build(Req(box));
        var top = FaceRefOf(res0, f => f.Name == "E1:cap1");
        var res = b.Build(Req(box.Concat(new Feature[]
        {
            Surf<DeleteFaceFeature>(FeatureType.deleteFace, "D1", f => f.Faces = new() { top }),
        })));
        Ok(res);
        Assert.False(b.HasBody);
        Assert.Equal(5, SurfaceFaces(res).Count);
        Assert.Contains("E1:cap0", SurfaceFaces(res).Select(f => f.Name));
        res = b.Build(Req(box.Concat(new Feature[]
        {
            Surf<DeleteFaceFeature>(FeatureType.deleteFace, "D1", f => { f.Faces = new() { top }; f.Mode = "patch"; }),
        })));
        Ok(res);
        H.CloseTo(1000, b.MassProperties()!.Volume, 3);
    }

    // ---- surfaces with the rest of the part ----

    [Fact]
    public void SketchesOnAPlanarSurfaceFaceAndExtrudesFromIt()
    {
        var b = new ModelBuilder();
        Feature plane = new PlaneFeature { Id = "PL", Name = "PL", Ref = PlaneRef.OfBase(BasePlane.front), Offset = 7, Flip = false };
        var parts = new Feature[]
        {
            plane,
            H.Sketch("S1", H.Rect(0, 0, 20, 20), PlaneRef.OfFeature("PL")),
            Surf<SurfacePlanarFeature>(FeatureType.surfacePlanar, "F1", f => f.Sketch = "S1"),
        };
        var res0 = b.Build(Req(parts));
        var face = FaceRefOf(res0, f => f.Body == "F1");
        var res = b.Build(Req(parts.Concat(new Feature[]
        {
            H.Sketch("S2", H.Rect(2, 2, 6, 6), PlaneRef.OfFace(face)),
            H.Extrude("E1", "S2", 3),
        })));
        Ok(res);
        H.CloseTo(48, b.MassProperties()!.Volume, 6);
        H.CloseTo(7, res.Bbox!.Min.Z, 6);
        H.CloseTo(10, res.Bbox!.Max.Z, 6);
    }

    [Fact]
    public void SaysASurfaceFaceOrEdgePickedForASolidFeatureIsOnASurface()
    {
        var b = new ModelBuilder();
        var parts = new Feature[]
        {
            H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10),
            H.Sketch("S2", Open("a", new[] { (20.0, 0.0), (30.0, 0.0), (30.0, 10.0) })),
            Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "F1", f => { f.Sketch = "S2"; f.Depth = 10; }),
        };
        var res0 = b.Build(Req(parts));
        var edges = EdgeRefOf(res0, e => e.Body == "F1" && e.Faces.Count == 2);
        var face = FaceRefOf(res0, f => f.Body == "F1");
        var res = b.Build(Req(parts.Concat(new Feature[]
        {
            new FilletFeature { Id = "FL", Name = "FL", Edges = edges, Faces = new(), Radius = 1 },
        })));
        Fails(res.Status[4], "is on a surface body, not the solid");
        res = b.Build(Req(parts.Concat(new Feature[]
        {
            new ShellFeature { Id = "SH", Name = "SH", Faces = new() { face }, Thickness = 1, Outward = false },
        })));
        Fails(res.Status[4], "is on a surface body, not the solid");
        // Surface features are not seeds of a mirror or a pattern, each said in its own words.
        res = b.Build(Req(parts.Concat(new Feature[]
        {
            new MirrorFeature { Id = "M1", Name = "M1", Seeds = new() { "F1" }, Plane = PlaneRef.OfBase(BasePlane.right) },
        })));
        Fails(res.Status[4], "^F1 cannot be mirrored");
        res = b.Build(Req(parts.Concat(new Feature[]
        {
            new LinearPatternFeature { Id = "P1", Name = "P1", Seeds = new() { "F1" }, Dir1 = new PatternDir { Ref = AxisRef.OfBase("x"), Spacing = 50, Count = 2, Flip = false }, Dir2 = null },
        })));
        Fails(res.Status[4], "^F1 cannot be patterned");
    }

    [Fact]
    public void ExportsSurfaceBodiesToStepAsShellsBesideTheSolid()
    {
        var b = new ModelBuilder();
        b.Build(Req(
            H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10),
            H.Sketch("S2", Open("a", new[] { (0.0, 0.0), (20.0, 5.0) })),
            Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "F1", f => { f.Sketch = "S2"; f.Depth = 30; })));
        var text = Encoding.UTF8.GetString(b.ExportStep("Part"));
        Assert.Matches("MANIFOLD_SOLID_BREP|BREP_WITH_VOIDS", text);
        Assert.Matches("OPEN_SHELL|SHELL_BASED_SURFACE_MODEL", text);
        // Mass properties stay those of the solid.
        var mp = b.MassProperties()!;
        H.CloseTo(1000, mp.Volume, 6);
        H.CloseTo(600, mp.Area, 6);
        H.CloseTo(Math.Sqrt(20 * 20 + 5 * 5) * 30, mp.SurfaceArea!.Value, 4);
    }

    [Fact]
    public void LeavesHiddenSurfaceBodiesOutOfDrawingViews()
    {
        var b = new ModelBuilder();
        b.Build(Req(
            H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10),
            H.Sketch("S2", Open("a", new[] { (20.0, 0.0), (40.0, 0.0) })),
            Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "F1", f => { f.Sketch = "S2"; f.Depth = 10; })));
        var view = new ProjectionRequest { Id = "v", Dir = new Vec3(0, 0, 1), X = new Vec3(1, 0, 0), Hidden = false };
        H.CloseTo(40, b.Project(new List<ProjectionRequest> { view })[0].Bounds![2], 3);
        var hidden = b.Project(new List<ProjectionRequest>
        {
            new() { Id = "v", Dir = new Vec3(0, 0, 1), X = new Vec3(1, 0, 0), Hidden = false, HideSurfaces = new() { "F1" } },
        })[0];
        H.CloseTo(10, hidden.Bounds![2], 3);
        // STEP keeps them.
        Assert.Matches("OPEN_SHELL|SHELL_BASED_SURFACE_MODEL", Encoding.UTF8.GetString(b.ExportStep()));
    }

    [Fact]
    public void MeasuresToASurfaceFaceByItsIndexAfterTheSolidFaces()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(
            H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10),
            H.Sketch("S2", Open("a", new[] { (20.0, 0.0), (20.0, 10.0) })),
            Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "F1", f => { f.Sketch = "S2"; f.Depth = 10; })));
        var si = res.Faces.FindIndex(f => f.Body == "F1");
        var ti = res.Faces.FindIndex(f => f.Name.StartsWith("E1:side:") && Math.Abs(f.Center.X - 10) < 1e-6);
        Assert.Equal(6, si);
        Assert.True(ti >= 0);
        H.CloseTo(10, b.Measure(MeasureTarget.Face(si), MeasureTarget.Face(ti)).Distance, 6);
    }

    [Fact]
    public void BuildsAPartWithoutSurfaceFeaturesExactlyAsBeforeAfterBuildingOneWithThem()
    {
        foreach (var doc in new[] { Examples.BracketExample(), Examples.FlangeExample() })
        {
            var fresh = new ModelBuilder();
            var a = fresh.Build(Req(doc.Features));
            var used = new ModelBuilder();
            used.Build(Req(doc.Features.Concat(new Feature[]
            {
                H.Sketch("SX", Open("z", new[] { (0.0, 0.0), (50.0, 50.0) })),
                Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "FX", f => { f.Sketch = "SX"; f.Depth = 20; }),
            })));
            var b = used.Build(Req(doc.Features));
            Assert.Null(b.Surfaces);
            Assert.Null(a.Surfaces);
            JsonEq(a.Faces, b.Faces);
            JsonEq(a.Edges, b.Edges);
            JsonEq(a.Bbox, b.Bbox);
            JsonEq(a.Status, b.Status);
            SameMesh(a.Mesh!, b.Mesh!);
            Assert.DoesNotContain(a.Faces, f => f.Body != null);
            Assert.Null(used.MassProperties()!.SurfaceArea);
        }
    }

    [Fact]
    public void ShowsTheSameSurfacesAfterAnEditOfTheSolidAsWhenBuiltAfresh()
    {
        Feature[] Parts(int depth) => new Feature[]
        {
            H.Sketch("S1", Open("a", new[] { (0.0, 0.0), (20.0, 5.0), (40.0, 0.0) })),
            Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "F1", f => { f.Sketch = "S1"; f.Depth = 30; }),
            H.Sketch("S2", H.Rect(0, -20, 10, -10, "r")),
            H.Extrude("E1", "S2", depth),
        };
        var used = new ModelBuilder();
        used.Build(Req(Parts(5)));
        var a = used.Build(Req(Parts(8)));
        var b = new ModelBuilder().Build(Req(Parts(8)));
        JsonEq(a.Faces, b.Faces);
        JsonEq(a.Edges, b.Edges);
        JsonEq(a.Bbox, b.Bbox);
        SameMesh(a.Mesh!, b.Mesh!);
    }

    [Fact]
    public void PreviewsASurfaceFeatureOverThePartAndAThickenInPlaceOfIt()
    {
        var b = new ModelBuilder();
        Feature[] baseParts =
        {
            H.Sketch("S1", H.Rect(0, 0, 20, 10)),
            Surf<SurfacePlanarFeature>(FeatureType.surfacePlanar, "F1", f => f.Sketch = "S1"),
        };
        var res = b.Build(Req(new Feature[] { baseParts[0] }, baseParts[1]));
        Assert.Equal("tool", res.PreviewKind);
        Assert.True(res.Preview!.Indices.Length > 0);
        Assert.Null(res.Surfaces);
        res = b.Build(Req(baseParts));
        var face = FaceRefOf(res, f => f.Body == "F1");
        res = b.Build(Req(baseParts, Surf<ThickenFeature>(FeatureType.thicken, "T1", f => { f.Faces = new() { face }; f.Thickness = 2; })));
        Assert.Equal("body", res.PreviewKind);
        Assert.Null(res.PreviewError);
        // A failing preview says why.
        res = b.Build(Req(baseParts, Surf<SurfaceKnitFeature>(FeatureType.surfaceKnit, "K1", f => { f.Faces = new() { face }; f.Solid = true; })));
        Assert.Matches("do not form a closed volume", res.PreviewError ?? "");
    }

    [Fact]
    public void KeepsTheSurfacesOfTheStepBeforeAFailedSurfaceFeature()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(
            H.Sketch("S1", H.Rect(0, 0, 20, 10)),
            Surf<SurfacePlanarFeature>(FeatureType.surfacePlanar, "F1", f => f.Sketch = "S1"),
            Surf<SurfaceOffsetFeature>(FeatureType.surfaceOffset, "O1", f => f.Faces = new()),
            Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "X1", f => { f.Sketch = "S1"; f.Depth = 3; })));
        Assert.False(res.Status[2].Ok);
        Assert.Equal("Select faces to offset", res.Status[2].Error);
        Assert.True(res.Status[3].Ok);
        Assert.Equal(new[] { "F1", "X1" }, b.SurfaceBodies().Select(x => x.Id).ToList());
        // Only surfaces: STEP holds them.
        Assert.Matches("OPEN_SHELL|SHELL_BASED_SURFACE_MODEL|ADVANCED_FACE", Encoding.UTF8.GetString(b.ExportStep()));
        // STL does not, and says why.
        var ex = Assert.ThrowsAny<Exception>(() => b.ExportStl(1));
        Assert.Matches("STL files hold solids only", ex.Message);
    }

    [Fact]
    public void ListsReferencesConsumedSketchesAndValidatesSurfaceFeaturesFromFiles()
    {
        var face = new FaceRef { Name = "F1:p0", Sig = new FaceSig { Type = "plane", C = new Vec3(0, 0, 0), Area = 1 } };
        var t = Surf<ThickenFeature>(FeatureType.thicken, "T1", f => f.Faces = new() { face });
        Assert.Equal(new[] { "F1" }, Features.Dependencies(t).ToList());
        var trim = Surf<SurfaceTrimFeature>(FeatureType.surfaceTrim, "T2", f =>
        {
            f.Faces = new() { face };
            f.Tool = new TrimTool { Kind = "sketch", Sketch = "S9" };
        });
        Assert.Equal(new[] { "S9" }, Features.ConsumedSketches(trim).ToList());
        Assert.Equal(new[] { "F1", "S9" }, Features.Dependencies(trim).OrderBy(x => x, StringComparer.Ordinal).ToList());
        Assert.True(ValidateFeature.ValidFeature(Node(trim)));
        var badKeep = Node(trim);
        badKeep["keep"] = JsonNode.Parse("[[1,2]]");
        Assert.False(ValidateFeature.ValidFeature(badKeep));
        var badFaces = Node(t);
        badFaces["faces"] = JsonNode.Parse("[{}]");
        Assert.False(ValidateFeature.ValidFeature(badFaces));
        var badExtrude = Node(Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "E", f => f.Sketch = "s"));
        badExtrude["end"] = "throughAll";
        Assert.False(ValidateFeature.ValidFeature(badExtrude));
    }

    // ---- surface features in files ----

    /// <summary>One of each surface feature, every field off its default.</summary>
    private static List<Feature> AllSurfaceFeatures()
    {
        var face = new FaceRef { Name = "F1:p0", Sig = new FaceSig { Type = "plane", C = new Vec3(10, 10, 0), Area = 400 } };
        var edge = new EdgeRef { Name = "F1:p0#3", Sig = new EdgeSig { Type = "line", M = new Vec3(20, 10, 0), Len = 20 } };
        return new List<Feature>
        {
            H.Sketch("S1", H.Rect(0, 0, 20, 20, "q")),
            Surf<SurfacePlanarFeature>(FeatureType.surfacePlanar, "F1", f => f.Sketch = "S1"),
            Surf<SurfaceExtrudeFeature>(FeatureType.surfaceExtrude, "F2", f => { f.Sketch = "S1"; f.End = "blind"; f.Depth = "5 + 1"; f.Flip = true; f.Dir2 = new SurfaceDir2 { Depth = 2 }; }),
            Surf<SurfaceRevolveFeature>(FeatureType.surfaceRevolve, "F3", f => { f.Sketch = "S1"; f.Axis = AxisRef.OfBase("y"); f.End = "midPlane"; f.Angle = 90; f.Flip = true; }),
            Surf<SurfaceSweepFeature>(FeatureType.surfaceSweep, "F4", f => { f.Profile = "S1"; f.Path = "S1"; }),
            Surf<SurfaceLoftFeature>(FeatureType.surfaceLoft, "F5", f => { f.Profiles = new() { "S1", "S1" }; f.Ruled = true; }),
            Surf<SurfacePlanarFeature>(FeatureType.surfacePlanar, "F6", f => { f.Sketch = null; f.Edges = new() { edge }; }),
            Surf<SurfaceOffsetFeature>(FeatureType.surfaceOffset, "F7", f => { f.Faces = new() { face }; f.Distance = 0; f.Flip = true; }),
            Surf<SurfaceFillFeature>(FeatureType.surfaceFill, "F8", f => f.Edges = new() { edge }),
            Surf<SurfaceTrimFeature>(FeatureType.surfaceTrim, "F9", f =>
            {
                f.Faces = new() { face };
                f.Tool = new TrimTool { Kind = "plane", Plane = PlaneRef.OfBase(BasePlane.right) };
                f.Keep = new() { new Vec3(1, 2, 3) };
                f.Flip = true;
            }),
            Surf<SurfaceTrimFeature>(FeatureType.surfaceTrim, "F10", f => { f.Faces = new() { face }; f.Tool = new TrimTool { Kind = "surface", Face = face }; }),
            Surf<SurfaceExtendFeature>(FeatureType.surfaceExtend, "F11", f => { f.Edges = new() { edge }; f.Distance = 3; f.Mode = "linear"; }),
            Surf<SurfaceKnitFeature>(FeatureType.surfaceKnit, "F12", f => { f.Faces = new() { face }; f.Tolerance = 0.2; f.Solid = true; }),
            Surf<ThickenFeature>(FeatureType.thicken, "F13", f => { f.Faces = new() { face }; f.Thickness = 1.5; f.Side = "both"; f.Cut = true; }),
            Surf<SurfaceCutFeature>(FeatureType.surfaceCut, "F14", f => { f.Face = face; f.Flip = true; }),
            Surf<DeleteFaceFeature>(FeatureType.deleteFace, "F15", f => { f.Faces = new() { face }; f.Mode = "patch"; }),
        };
    }

    private static string FileWith(IEnumerable<Feature> features)
    {
        var doc = Document.NewDocument("P");
        doc.Features = features.ToList();
        return Document.SerializeDocument(doc);
    }

    private static string FilePatched(string patchJson, int i = 2)
    {
        var fs = AllSurfaceFeatures();
        var doc = Document.NewDocument("P");
        var arr = new JsonArray();
        for (var k = 0; k < fs.Count; k++)
        {
            var o = Node(fs[k]);
            if (k == i)
                foreach (var kv in JsonNode.Parse(patchJson)!.AsObject().ToList())
                    o[kv.Key] = kv.Value?.DeepClone();
            arr.Add(o);
        }
        var node = JsonNode.Parse(Document.SerializeDocument(doc))!.AsObject();
        node["features"] = arr;
        return node.ToJsonString();
    }

    private static void Damaged(string patchJson, int i = 2)
    {
        var ex = Assert.Throws<DocumentException>(() => Document.ParseDocument(FilePatched(patchJson, i)));
        Assert.Matches("damaged", ex.Message);
    }

    [Fact]
    public void SavesAndReopensEverySurfaceFieldAsItWasAndRebuildsTheSame()
    {
        var doc = Document.NewDocument("P");
        doc.Features = AllSurfaceFeatures();
        var back = Document.ParseDocument(Document.SerializeDocument(doc));
        JsonEq(doc.Features, back.Features);
        var a = new ModelBuilder().Build(Req(doc.Features));
        var b = new ModelBuilder().Build(Req(back.Features));
        JsonEq(a.Status, b.Status);
    }

    [Fact]
    public void RejectsDamagedSurfaceFieldsAndBuildsMissingReferencesAsErrors()
    {
        Damaged("{\"type\":\"surfaceWarp\"}");
        // NaN is written as null.
        Damaged("{\"depth\":null}");
        Damaged("{\"distance\":null}", 7);
        Damaged("{\"keep\":[[1,2]]}", 9);
        Damaged("{\"tool\":{\"kind\":\"surface\"}}", 10);
        Damaged("{\"side\":\"inside\"}", 13);
        Damaged("{\"faces\":\"F1:p0\"}", 12);
        // References to surfaces that are not there open, and their features say so.
        var face = new FaceRef { Name = "F1:p0", Sig = new FaceSig { Type = "plane", C = new Vec3(10, 10, 0), Area = 400 } };
        var missingFace = new FaceRef { Name = "F99:p0", Sig = face.Sig.Clone() };
        var fs = new Feature[]
        {
            H.Sketch("S1", H.Rect(0, 0, 20, 20, "q")),
            Surf<ThickenFeature>(FeatureType.thicken, "T1", f => f.Faces = new() { missingFace }),
            Surf<SurfaceKnitFeature>(FeatureType.surfaceKnit, "K1", f => f.Faces = new() { face }),
        };
        var doc = Document.ParseDocument(FileWith(fs));
        var res = new ModelBuilder().Build(Req(doc.Features));
        Fails(res.Status[1], "no longer exists|Select");
        Fails(res.Status[2], "no longer exists");
    }
}
