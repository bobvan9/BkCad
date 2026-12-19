using System.Globalization;
using System.Text;
using BkCad.ThreeD.Formats.Stl;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using OCC.Core.BRepPrimAPI;
using OCC.Core.gp;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.ThreeD.Tests;

public class ScaleTests
{
    private static string BoxStep(double x, double y, double z, double dx, double dy, double dz)
    {
        var shape = new BRepPrimAPI_MakeBox(new gp_Pnt(x, y, z), dx, dy, dz).Shape();
        return Encoding.UTF8.GetString(Occ.WriteStepShape(shape, "Box"));
    }

    private static PartDocument BoxDocument(string step, Vec3? offset = null)
    {
        var doc = Document.NewDocument("Box");
        doc.Features = new() { new ImportFeature { Id = "f1", Name = "f1", Format = "step", Blob = "b", FileName = "x.step", Offset = offset } };
        doc.Blobs["b"] = step;
        return doc;
    }

    private static BuildResult Build(ModelBuilder b, PartDocument doc) =>
        b.Build(new BuildRequest { Features = doc.Features, Blobs = doc.Blobs, Quality = 0 });

    private static Sh Box(double x, double y, double z, double size = 10) =>
        new BRepPrimAPI_MakeBox(new gp_Pnt(x, y, z), size, size, size).Shape();

    private static AssemblyNode Leaf(string id, string name, Sh world) => new()
    {
        Id = id, Name = name, IsAssembly = false, WorldShape = world, LocalShape = world, HasGeometry = true,
    };

    private static AssemblyNode Group(string id, string name, params AssemblyNode[] children)
    {
        var node = new AssemblyNode { Id = id, Name = name, IsAssembly = true };
        node.Children.AddRange(children);
        return node;
    }

    private static AssemblyModel Sample()
    {
        var root = Group("0", "Root",
            Leaf("0/1", "A", Box(0, 0, 0)),
            Group("0/2", "Sub",
                Leaf("0/2/1", "B", Box(100, 0, 0)),
                Leaf("0/2/2", "C", Box(40, 0, 0))));
        return new AssemblyModel(root);
    }

    private readonly record struct P(double X, double Y, double Z);

    private static List<(P A, P B, P C)> CubeTriangles()
    {
        var facets = new List<(P, P, P)>();
        void Quad(P a, P b, P c, P d)
        {
            facets.Add((a, b, c));
            facets.Add((a, c, d));
        }
        Quad(new(0, 0, 0), new(0, 10, 0), new(10, 10, 0), new(10, 0, 0));
        Quad(new(0, 0, 10), new(10, 0, 10), new(10, 10, 10), new(0, 10, 10));
        Quad(new(0, 0, 0), new(10, 0, 0), new(10, 0, 10), new(0, 0, 10));
        Quad(new(0, 10, 0), new(0, 10, 10), new(10, 10, 10), new(10, 10, 0));
        Quad(new(0, 0, 0), new(0, 0, 10), new(0, 10, 10), new(0, 10, 0));
        Quad(new(10, 0, 0), new(10, 10, 0), new(10, 10, 10), new(10, 0, 10));
        return facets;
    }

    private static byte[] TextStl(IEnumerable<(P A, P B, P C)> tris, string name = "test")
    {
        var sb = new StringBuilder();
        static string F(double v) => v.ToString("G9", CultureInfo.InvariantCulture);
        sb.Append("solid ").Append(name).Append("\r\n");
        foreach (var (a, b, c) in tris)
        {
            sb.Append("  facet normal 0 0 1\r\n    outer loop\r\n");
            foreach (var p in new[] { a, b, c })
                sb.Append("      vertex ").Append(F(p.X)).Append(' ').Append(F(p.Y)).Append(' ').Append(F(p.Z)).Append("\r\n");
            sb.Append("    endloop\r\n  endfacet\r\n");
        }
        sb.Append("endsolid ").Append(name).Append("\r\n");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    [Fact]
    public void ScaleHelpersHandleIdentityInvalidAndOverflow()
    {
        Assert.Equal(1, PartTransform.ScaleOf(null));
        var f = new ImportFeature();
        Assert.Equal(1, PartTransform.ScaleOf(f));
        foreach (var bad in new[] { 0, -2, double.NaN, double.PositiveInfinity })
        {
            f.Scale = bad;
            Assert.Equal(1, PartTransform.ScaleOf(f));
        }
        f.Scale = 2.5;
        Assert.Equal(2.5, PartTransform.ScaleOf(f));

        Assert.True(PartTransform.IsUnitScale(1));
        Assert.True(PartTransform.IsUnitScale(1 + 1e-13));
        Assert.False(PartTransform.IsUnitScale(1 + 1e-9));

        var empty = Document.NewDocument("Empty");
        Assert.False(PartTransform.CanScale(empty, 2));
        Assert.False(PartTransform.ScalePart(empty, 2));
        var doc = BoxDocument("ISO-10303-21; data");
        foreach (var bad in new[] { 0, -1, double.NaN, double.PositiveInfinity, double.NegativeInfinity, 1, 1 + 1e-13 })
            Assert.False(PartTransform.CanScale(doc, bad));
        Assert.True(PartTransform.CanScale(doc, 25.4));

        var imp = (ImportFeature)doc.Features[0];
        imp.Scale = 1e300;
        Assert.False(PartTransform.CanScale(doc, 1e10));
        Assert.False(PartTransform.ScalePart(doc, 1e10));
        Assert.Equal(1e300, imp.Scale);
    }

    [Fact]
    public void ScalesThePartAndItsOffsetAboutTheOrigin()
    {
        var doc = BoxDocument(BoxStep(10, 20, 30, 20, 40, 60), new Vec3(1, 2, 3));
        var b = new ModelBuilder();
        var before = Build(b, doc);
        Assert.True(before.Status[0].Ok);
        Assert.Equal(11, before.Bbox!.Min.X, 6);
        Assert.Equal(31, before.Bbox.Max.X, 6);
        Assert.Equal(22, before.Bbox.Min.Y, 6);
        Assert.Equal(62, before.Bbox.Max.Y, 6);
        Assert.Equal(33, before.Bbox.Min.Z, 6);
        Assert.Equal(93, before.Bbox.Max.Z, 6);
        H.CloseTo(48000, b.MassProperties()!.Volume, 6);

        Assert.True(PartTransform.ScalePart(doc, PartTransform.InchToMillimetre));
        var f = (ImportFeature)doc.Features[0];
        Assert.Equal(PartTransform.InchToMillimetre, f.Scale!.Value, 12);
        H.CloseTo(25.4, f.Offset!.Value.X, 9);
        H.CloseTo(50.8, f.Offset.Value.Y, 9);
        H.CloseTo(76.2, f.Offset.Value.Z, 9);

        var after = Build(b, doc);
        Assert.True(after.Status[0].Ok);
        Assert.Equal(279.4, after.Bbox!.Min.X, 5);
        Assert.Equal(787.4, after.Bbox.Max.X, 5);
        Assert.Equal(558.8, after.Bbox.Min.Y, 5);
        Assert.Equal(1574.8, after.Bbox.Max.Y, 5);
        Assert.Equal(838.2, after.Bbox.Min.Z, 5);
        Assert.Equal(2362.2, after.Bbox.Max.Z, 5);
        var expected = 48000 * Math.Pow(25.4, 3);
        Assert.True(Math.Abs(b.MassProperties()!.Volume - expected) <= expected * 1e-6);
    }

    [Fact]
    public void InchAndMillimetreConversionsUndoEachOther()
    {
        var doc = BoxDocument(BoxStep(0, 0, 0, 10, 20, 30));
        var b = new ModelBuilder();
        Assert.True(Build(b, doc).Status[0].Ok);

        Assert.True(PartTransform.ScalePart(doc, PartTransform.InchToMillimetre));
        var big = Build(b, doc);
        Assert.True(big.Status[0].Ok);
        Assert.Equal(254, big.Bbox!.Max.X, 5);
        Assert.Equal(508, big.Bbox.Max.Y, 5);
        Assert.Equal(762, big.Bbox.Max.Z, 5);

        Assert.True(PartTransform.ScalePart(doc, 1 / PartTransform.InchToMillimetre));
        var f = (ImportFeature)doc.Features[0];
        Assert.Null(f.Scale);
        Assert.True(f.Offset == null || Vec.Len(f.Offset.Value) < 1e-9);
        var back = Build(b, doc);
        Assert.True(back.Status[0].Ok);
        Assert.Equal(10, back.Bbox!.Max.X, 5);
        Assert.Equal(20, back.Bbox.Max.Y, 5);
        Assert.Equal(30, back.Bbox.Max.Z, 5);
        H.CloseTo(6000, b.MassProperties()!.Volume, 5);
    }

    [Fact]
    public void AppliesScaleBeforeRotationAndOffset()
    {
        var doc = BoxDocument(BoxStep(0, 0, 0, 10, 10, 10));
        var f = (ImportFeature)doc.Features[0];
        f.Scale = 2;
        f.Rotation = PartTransform.RotationAboutZ(90);
        f.Offset = new Vec3(5, 0, 0);
        var res = Build(new ModelBuilder(), doc);
        Assert.True(res.Status[0].Ok);
        Assert.Equal(-15, res.Bbox!.Min.X, 5);
        Assert.Equal(5, res.Bbox.Max.X, 5);
        Assert.Equal(0, res.Bbox.Min.Y, 5);
        Assert.Equal(20, res.Bbox.Max.Y, 5);
        Assert.Equal(0, res.Bbox.Min.Z, 5);
        Assert.Equal(20, res.Bbox.Max.Z, 5);
    }

    [Fact]
    public void ScalesByCustomRatiosUpAndDown()
    {
        var grow = BoxDocument(BoxStep(0, 0, 0, 10, 20, 30));
        var b = new ModelBuilder();
        Assert.True(PartTransform.ScalePart(grow, 1.5));
        var big = Build(b, grow);
        Assert.True(big.Status[0].Ok);
        Assert.Equal(15, big.Bbox!.Max.X, 5);
        Assert.Equal(30, big.Bbox.Max.Y, 5);
        Assert.Equal(45, big.Bbox.Max.Z, 5);
        H.CloseTo(1.5, ((ImportFeature)grow.Features[0]).Scale!.Value, 12);

        // A second ratio multiplies the current scale.
        Assert.True(PartTransform.ScalePart(grow, 1.5));
        var bigger = Build(b, grow);
        Assert.Equal(22.5, bigger.Bbox!.Max.X, 5);
        Assert.Equal(67.5, bigger.Bbox.Max.Z, 5);
        H.CloseTo(2.25, ((ImportFeature)grow.Features[0]).Scale!.Value, 12);

        var shrink = BoxDocument(BoxStep(0, 0, 0, 10, 20, 30));
        Assert.True(PartTransform.ScalePart(shrink, 0.25));
        var small = Build(new ModelBuilder(), shrink);
        Assert.True(small.Status[0].Ok);
        Assert.Equal(2.5, small.Bbox!.Max.X, 5);
        Assert.Equal(5, small.Bbox.Max.Y, 5);
        Assert.Equal(7.5, small.Bbox.Max.Z, 5);
    }

    [Fact]
    public void RoundTripsTheScaleAndDropsInvalidValues()
    {
        var doc = Document.NewDocument("Scaled");
        doc.Features = new()
        {
            new ImportFeature
            {
                Id = "f1", Name = "f1", Format = "step", Blob = "b1", FileName = "x.step",
                Scale = PartTransform.InchToMillimetre,
            },
        };
        doc.Blobs["b1"] = "ISO-10303-21; data";
        var text = Document.SerializeDocument(doc);
        Assert.Contains("\"scale\":25.4", text);
        var back = Document.ParseDocument(text);
        var got = Assert.IsType<ImportFeature>(Assert.Single(back.Features));
        Assert.Equal(PartTransform.InchToMillimetre, got.Scale!.Value, 12);

        static string Raw(string scale) =>
            "{\"format\":\"parametric-part\",\"version\":1,\"features\":[{\"id\":\"f1\",\"name\":\"f1\",\"type\":\"import\",\"format\":\"step\",\"blob\":\"b1\",\"fileName\":\"x.step\",\"scale\":" + scale + "}]}";
        static ImportFeature ImportOf(string scale) =>
            Assert.IsType<ImportFeature>(Document.ParseDocument(Raw(scale)).Features[0]);
        Assert.Null(ImportOf("0").Scale);
        Assert.Null(ImportOf("-2").Scale);
        Assert.Null(ImportOf("1").Scale);
        Assert.Null(ImportOf("1.0000000000001").Scale);
        Assert.Null(ImportOf("\"2\"").Scale);
        Assert.Null(ImportOf("null").Scale);
        Assert.Null(ImportOf("[2]").Scale);
        Assert.Null(ImportOf("true").Scale);
        Assert.Equal(2.5, ImportOf("2.5").Scale!.Value, 12);
        Assert.Equal(25.4, ImportOf("25.4").Scale!.Value, 12);
    }

    [Fact]
    public void ScaleIsUndoneAndRedoneWithTheDocumentStore()
    {
        var st = new DocStore(BoxDocument(BoxStep(0, 0, 0, 10, 20, 30)));
        st.Change("Magnify", d => PartTransform.ScalePart(d, 25.4));
        Assert.Equal(25.4, ((ImportFeature)st.Doc.Features[0]).Scale!.Value, 12);
        st.Undo();
        Assert.Null(((ImportFeature)st.Doc.Features[0]).Scale);
        Assert.Null(((ImportFeature)st.Doc.Features[0]).Offset);
        st.Redo();
        Assert.Equal(25.4, ((ImportFeature)st.Doc.Features[0]).Scale!.Value, 12);
    }

    [Fact]
    public void ScalesImportedStlMeshes()
    {
        var import = Stl.Import(TextStl(CubeTriangles()));
        var feature = new ImportFeature
        {
            Id = "i", Name = "i", Format = "stl", Blob = "b", FileName = "x.stl",
            Scale = PartTransform.InchToMillimetre,
        };
        var b = new ModelBuilder();
        var req = new BuildRequest
        {
            Features = new List<Feature> { feature },
            Blobs = new() { ["b"] = import.Mesh },
            Quality = 0,
        };
        var res = b.Build(req);
        Assert.True(res.Status[0].Ok, res.Status[0].Error);
        Assert.Equal(0, res.Bbox!.Min.X, 4);
        Assert.Equal(254, res.Bbox.Max.X, 4);
        Assert.Equal(0, res.Bbox.Min.Y, 4);
        Assert.Equal(254, res.Bbox.Max.Y, 4);
        Assert.Equal(0, res.Bbox.Min.Z, 4);
        Assert.Equal(254, res.Bbox.Max.Z, 4);
        var expected = 1000 * Math.Pow(25.4, 3);
        Assert.True(Math.Abs(b.MassProperties()!.Volume - expected) <= expected * 1e-6);

        // Changing the scale and offset transforms the cached unscaled mesh again.
        feature.Scale = 2;
        feature.Offset = new Vec3(-4, 0, 0);
        var mixed = b.Build(req);
        Assert.True(mixed.Status[0].Ok, mixed.Status[0].Error);
        Assert.Equal(-4, mixed.Bbox!.Min.X, 4);
        Assert.Equal(16, mixed.Bbox.Max.X, 4);
        Assert.Equal(0, mixed.Bbox.Min.Y, 4);
        Assert.Equal(20, mixed.Bbox.Max.Y, 4);
        H.CloseTo(8000, b.MassProperties()!.Volume, 4);

        feature.Scale = null;
        feature.Offset = null;
        var back = b.Build(req);
        Assert.True(back.Status[0].Ok, back.Status[0].Error);
        Assert.Equal(0, back.Bbox!.Min.X, 5);
        Assert.Equal(10, back.Bbox.Max.X, 5);
        H.CloseTo(1000, b.MassProperties()!.Volume, 6);
    }

    [Fact]
    public void ScalesAssemblyComponentsAndInvalidatesThePlacementCache()
    {
        var assembly = Sample();
        var b = new ModelBuilder();
        var first = b.BuildAssembly(assembly, _ => true, 0, Quat.Identity, Vec3.Zero, 2, "f1");
        Assert.True(first.Status[0].Ok);
        Assert.Equal(0, first.Bbox!.Min.X, 5);
        Assert.Equal(220, first.Bbox.Max.X, 5);
        Assert.Equal(0, first.Bbox.Min.Y, 5);
        Assert.Equal(20, first.Bbox.Max.Y, 5);
        Assert.Equal(0, first.Bbox.Min.Z, 5);
        Assert.Equal(20, first.Bbox.Max.Z, 5);
        Assert.Equal(18, first.Faces.Count);
        Assert.Equal(36, first.Edges.Count);
        Assert.True(first.Mesh!.VertexFace.All(f => f >= 0 && f < first.Faces.Count));
        H.CloseTo(24000, b.MassProperties()!.Volume, 3);
        var scaledDesc = b.CurrentShapes().Faces[0].Desc;

        var same = b.BuildAssembly(assembly, _ => true, 0, Quat.Identity, Vec3.Zero, 2, "f1");
        Assert.Equal(220, same.Bbox!.Max.X, 5);
        Assert.Same(scaledDesc, b.CurrentShapes().Faces[0].Desc);

        var plain = b.BuildAssembly(assembly, _ => true, 0, Quat.Identity, Vec3.Zero, "f1");
        Assert.Equal(110, plain.Bbox!.Max.X, 5);
        Assert.Equal(10, plain.Bbox.Max.Y, 5);
        Assert.Equal(10, plain.Bbox.Max.Z, 5);
        H.CloseTo(3000, b.MassProperties()!.Volume, 3);
        Assert.NotSame(scaledDesc, b.CurrentShapes().Faces[0].Desc);
        var plainDesc = b.CurrentShapes().Faces[0].Desc;
        b.BuildAssembly(assembly, _ => true, 0, Quat.Identity, Vec3.Zero, 1.0, "f1");
        Assert.Same(plainDesc, b.CurrentShapes().Faces[0].Desc);
    }

    [Fact]
    public void ScalesAssemblyAboutOriginBeforeRotationAndOffset()
    {
        var assembly = new AssemblyModel(Group("0", "Root", Leaf("0/1", "A", Box(0, 0, 0))));
        var b = new ModelBuilder();
        var q = PartTransform.RotationAboutZ(90);
        var res = b.BuildAssembly(assembly, _ => true, 0, q, new Vec3(5, 0, 0), 2, "");
        Assert.True(res.Status.Count == 0 || res.Status[0].Ok);
        Assert.Equal(-15, res.Bbox!.Min.X, 5);
        Assert.Equal(5, res.Bbox.Max.X, 5);
        Assert.Equal(0, res.Bbox.Min.Y, 5);
        Assert.Equal(20, res.Bbox.Max.Y, 5);
        Assert.Equal(0, res.Bbox.Min.Z, 5);
        Assert.Equal(20, res.Bbox.Max.Z, 5);
        H.CloseTo(8000, b.MassProperties()!.Volume, 3);
    }

    [Fact]
    public void ComponentReuseRequiresTheSameScale()
    {
        var assembly = Sample();
        var b = new ModelBuilder();
        var leaf = assembly.Leaves.Single(l => l.Name == "B");
        const double s = PartTransform.InchToMillimetre;
        var feature = new ImportFeature { Id = "imp", Name = "Import", Format = "step", Blob = "b1", FileName = "B.step", Scale = s };
        var req = new BuildRequest
        {
            Features = new List<Feature> { feature },
            Blobs = new Dictionary<string, string> { ["b1"] = "not a step" },
            Quality = 1,
        };
        b.BuildAssembly(assembly, _ => true, 1, Quat.Identity, Vec3.Zero, s, "f1");

        var partBuilder = new ModelBuilder();
        Assert.False(partBuilder.AdoptComponent(b, assembly, leaf.Id, Quat.Identity, Vec3.Zero, 1));
        Assert.False(partBuilder.AdoptComponent(b, assembly, leaf.Id, Quat.Identity, Vec3.Zero, s * 2));
        Assert.True(partBuilder.AdoptComponent(b, assembly, leaf.Id, Quat.Identity, Vec3.Zero, s));

        Assert.Null(partBuilder.BuildComponent(assembly, leaf.Id, Quat.Identity, Vec3.Zero, req));
        Assert.Null(partBuilder.BuildComponent(assembly, leaf.Id, Quat.Identity, Vec3.Zero, 1, req));
        Assert.Null(partBuilder.BuildComponent(assembly, leaf.Id, Quat.Identity, Vec3.Zero, s * 2, req));
        var unscaled = new ImportFeature { Id = "imp", Name = "Import", Format = "step", Blob = "b2", FileName = "B.step" };
        var badReq = new BuildRequest
        {
            Features = new List<Feature> { unscaled },
            Blobs = new Dictionary<string, string> { ["b2"] = "not a step" },
            Quality = 1,
        };
        Assert.Null(partBuilder.BuildComponent(assembly, leaf.Id, Quat.Identity, Vec3.Zero, s, badReq));

        var part = partBuilder.BuildComponent(assembly, leaf.Id, Quat.Identity, Vec3.Zero, s, req);
        Assert.NotNull(part);
        Assert.Equal(6, part!.Faces.Count);
        Assert.Equal(12, part.Edges.Count);
        Assert.Equal(2540, part.Bbox!.Min.X, 4);
        Assert.Equal(2794, part.Bbox.Max.X, 4);
        Assert.Equal(0, part.Bbox.Min.Y, 4);
        Assert.Equal(254, part.Bbox.Max.Y, 4);
        Assert.Equal(0, part.Bbox.Min.Z, 4);
        Assert.Equal(254, part.Bbox.Max.Z, 4);
        var expected = 1000 * Math.Pow(s, 3);
        Assert.True(Math.Abs(partBuilder.MassProperties()!.Volume - expected) <= expected * 1e-6);

        var again = partBuilder.Build(req);
        Assert.Same(part.Mesh, again.Mesh);
        Assert.Equal(2794, again.Bbox!.Max.X, 4);
    }
}
