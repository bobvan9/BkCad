using System.Text;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using OCC.Core.BRepPrimAPI;
using OCC.Core.gp;

namespace BkCad.ThreeD.Tests;

public class RotateZTests
{
    private static string BoxStep(double x, double y, double z, double dx, double dy, double dz)
    {
        var shape = new BRepPrimAPI_MakeBox(new gp_Pnt(x, y, z), dx, dy, dz).Shape();
        return Encoding.UTF8.GetString(Occ.WriteStepShape(shape, "Box"));
    }

    private static PartDocument BoxDocument(string step)
    {
        var doc = Document.NewDocument("Box");
        doc.Features = new() { new ImportFeature { Id = "f1", Name = "f1", Format = "step", Blob = "b", FileName = "x.step" } };
        doc.Blobs["b"] = step;
        return doc;
    }

    private static BuildResult Build(ModelBuilder b, PartDocument doc) =>
        b.Build(new BuildRequest { Features = doc.Features, Blobs = doc.Blobs, Quality = 0 });

    [Fact]
    public void RotationAboutZTurnsCounterclockwiseSeenFromPlusZ()
    {
        var plus = PartTransform.RotationAboutZ(90);
        var v = Vec.QRotate(plus, new Vec3(1, 0, 0));
        H.CloseTo(0, v.X, 9);
        H.CloseTo(1, v.Y, 9);
        H.CloseTo(0, v.Z, 9);

        var minus = PartTransform.RotationAboutZ(-90);
        var w = Vec.QRotate(minus, new Vec3(1, 0, 0));
        H.CloseTo(0, w.X, 9);
        H.CloseTo(-1, w.Y, 9);
        H.CloseTo(0, w.Z, 9);

        Assert.True(PartTransform.IsIdentity(PartTransform.RotationAboutZ(0)));
        Assert.True(PartTransform.IsIdentity(PartTransform.RotationAboutZ(360)));
        Assert.False(PartTransform.IsIdentity(plus));
    }

    [Fact]
    public void RotatesTheWholePartAboutTheZAxisThroughItsCenter()
    {
        var doc = BoxDocument(BoxStep(10, 20, 30, 20, 40, 60));
        var b = new ModelBuilder();
        var before = Build(b, doc);
        Assert.True(before.Status[0].Ok);
        var bb = before.Bbox!;
        var pivot = new Vec3((bb.Min.X + bb.Max.X) / 2, (bb.Min.Y + bb.Max.Y) / 2, (bb.Min.Z + bb.Max.Z) / 2);
        PartTransform.RotatePart(doc, PartTransform.RotationAboutZ(90), pivot);

        var after = Build(b, doc);
        Assert.True(after.Status[0].Ok);
        Assert.Equal(0, after.Bbox!.Min.X, 5);
        Assert.Equal(40, after.Bbox!.Max.X, 5);
        Assert.Equal(30, after.Bbox!.Min.Y, 5);
        Assert.Equal(50, after.Bbox!.Max.Y, 5);
        Assert.Equal(30, after.Bbox!.Min.Z, 5);
        Assert.Equal(90, after.Bbox!.Max.Z, 5);
        Assert.Contains(after.Faces, f => f.Type == "plane" && f.Normal is Vec3 n
            && Math.Abs(n.X) < 1e-6 && Math.Abs(Math.Abs(n.Y) - 1) < 1e-6);
    }

    [Fact]
    public void FullTurnCompositionRestoresTheIdentityTransform()
    {
        var doc = BoxDocument(BoxStep(0, 0, 0, 10, 20, 30));
        var f = (ImportFeature)doc.Features[0];
        PartTransform.RotatePart(doc, PartTransform.RotationAboutZ(45), Vec3.Zero);
        Assert.NotNull(f.Rotation);
        PartTransform.RotatePart(doc, PartTransform.RotationAboutZ(315), Vec3.Zero);
        Assert.Null(f.Rotation);
        Assert.Null(f.Offset);
    }
}
