using System.Text;
using System.Text.Json.Nodes;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using OCC.Core.BRepPrimAPI;
using OCC.Core.gp;

namespace BkCad.ThreeD.Tests;

public class ImportOffsetTests
{
    private static string BoxStep(double x, double y, double z, double dx, double dy, double dz)
    {
        var shape = new BRepPrimAPI_MakeBox(new gp_Pnt(x, y, z), dx, dy, dz).Shape();
        return Encoding.UTF8.GetString(Occ.WriteStepShape(shape, "Box"));
    }

    private static BuildResult Build(ModelBuilder b, List<Feature> features, Dictionary<string, string> blobs) =>
        b.Build(new BuildRequest { Features = features, Blobs = blobs, Quality = 0 });

    private static ImportFeature Import(string id, string blob, Vec3? offset = null) => new()
    {
        Id = id, Name = id, Format = "step", Blob = blob, FileName = "x.step", Offset = offset,
    };

    [Fact]
    public void TranslatesAnImportedBodyByItsOffset()
    {
        var step = BoxStep(10, 20, 30, 20, 40, 60);
        var blobs = new Dictionary<string, string> { ["b"] = step };
        var b = new ModelBuilder();
        var f = Import("i", "b");

        var before = Build(b, new List<Feature> { f }, blobs);
        Assert.True(before.Status[0].Ok);
        Assert.Equal(10, before.Bbox!.Min.X, 6);
        Assert.Equal(30, before.Bbox!.Max.X, 6);
        Assert.Equal(90, before.Bbox!.Max.Z, 6);
        var volume = b.MassProperties()!.Volume;

        f.Offset = new Vec3(-20, -40, -60);
        var after = Build(b, new List<Feature> { f }, blobs);
        Assert.True(after.Status[0].Ok);
        Assert.Equal(-10, after.Bbox!.Min.X, 6);
        Assert.Equal(10, after.Bbox!.Max.X, 6);
        Assert.Equal(-20, after.Bbox!.Min.Y, 6);
        Assert.Equal(20, after.Bbox!.Max.Y, 6);
        Assert.Equal(-30, after.Bbox!.Min.Z, 6);
        Assert.Equal(30, after.Bbox!.Max.Z, 6);
        H.CloseTo(volume, b.MassProperties()!.Volume, 6);

        // Moving the same cached import again rebuilds from the untranslated shape.
        f.Offset = null;
        var back = Build(b, new List<Feature> { f }, blobs);
        Assert.True(back.Status[0].Ok);
        Assert.Equal(10, back.Bbox!.Min.X, 6);
        Assert.Equal(90, back.Bbox!.Max.Z, 6);
    }

    [Fact]
    public void ShiftsTheWholePartWhenEveryImportIsMoved()
    {
        var blobs = new Dictionary<string, string>
        {
            ["a"] = BoxStep(10, 10, 10, 20, 20, 20),
            ["b"] = BoxStep(30, 10, 10, 20, 20, 20),
        };
        var a = Import("a1", "a");
        var b = Import("b1", "b");
        var features = new List<Feature> { a, b };
        var builder = new ModelBuilder();
        var first = Build(builder, features, blobs);
        Assert.All(first.Status, s => Assert.True(s.Ok));
        Assert.Equal(10, first.Bbox!.Min.X, 6);
        Assert.Equal(50, first.Bbox!.Max.X, 6);
        Assert.Equal(10, first.Bbox!.Min.Y, 6);
        Assert.Equal(30, first.Bbox!.Max.Y, 6);
        Assert.Equal(10, first.Bbox!.Min.Z, 6);
        Assert.Equal(30, first.Bbox!.Max.Z, 6);

        var delta = new Vec3(
            -(first.Bbox.Min.X + first.Bbox.Max.X) / 2,
            -(first.Bbox.Min.Y + first.Bbox.Max.Y) / 2,
            -(first.Bbox.Min.Z + first.Bbox.Max.Z) / 2);
        foreach (var imp in features.OfType<ImportFeature>())
            imp.Offset = (imp.Offset ?? Vec3.Zero) + delta;
        var centered = Build(builder, features, blobs);
        Assert.All(centered.Status, s => Assert.True(s.Ok));
        Assert.Equal(-20, centered.Bbox!.Min.X, 6);
        Assert.Equal(20, centered.Bbox!.Max.X, 6);
        Assert.Equal(-10, centered.Bbox!.Min.Y, 6);
        Assert.Equal(10, centered.Bbox!.Max.Y, 6);
        Assert.Equal(-10, centered.Bbox!.Min.Z, 6);
        Assert.Equal(10, centered.Bbox!.Max.Z, 6);
    }

    [Fact]
    public void RoundTripsTheOffsetAndDropsInvalidValues()
    {
        var doc = Document.NewDocument("Moved");
        doc.Features = new() { Import("f1", "b1", new Vec3(1.5, -2, 3)) };
        doc.Blobs["b1"] = "ISO-10303-21; data";
        var back = Document.ParseDocument(Document.SerializeDocument(doc));
        var imp = Assert.IsType<ImportFeature>(Assert.Single(back.Features));
        Assert.Equal(new Vec3(1.5, -2, 3), imp.Offset);

        static string Raw(string offset) =>
            "{\"format\":\"parametric-part\",\"version\":1,\"features\":[{\"id\":\"f1\",\"name\":\"f1\",\"type\":\"import\",\"format\":\"step\",\"blob\":\"b1\",\"fileName\":\"x.step\",\"offset\":" + offset + "}]}";
        Assert.Null(Assert.IsType<ImportFeature>(Document.ParseDocument(Raw("[1,2]")).Features[0]).Offset);
        Assert.Null(Assert.IsType<ImportFeature>(Document.ParseDocument(Raw("[\"x\",2,3]")).Features[0]).Offset);
        Assert.Null(Assert.IsType<ImportFeature>(Document.ParseDocument(Raw("[0,0,0]")).Features[0]).Offset);
    }
}
