using System.Text;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using OCC.Core.BRepBuilderAPI;
using OCC.Core.BRepPrimAPI;
using OCC.Core.gp;

namespace BkCad.ThreeD.Tests;

public class AlignToXyTests
{
    private static string BoxStep(double x, double y, double z, double dx, double dy, double dz)
    {
        var shape = new BRepPrimAPI_MakeBox(new gp_Pnt(x, y, z), dx, dy, dz).Shape();
        return Encoding.UTF8.GetString(Occ.WriteStepShape(shape, "Box"));
    }

    private static BuildResult Build(ModelBuilder b, PartDocument doc) =>
        b.Build(new BuildRequest { Features = doc.Features, Blobs = doc.Blobs, Quality = 0 });

    private static ImportFeature Import(string id, string blob) => new()
    {
        Id = id, Name = id, Format = "step", Blob = blob, FileName = "x.step",
    };

    private static PartDocument BoxDocument(string step)
    {
        var doc = Document.NewDocument("Box");
        doc.Features = new() { Import("f1", "b") };
        doc.Blobs["b"] = step;
        return doc;
    }

    [Fact]
    public void RotatesAnImportedBodyByItsRotationAndOffset()
    {
        var doc = BoxDocument(BoxStep(0, 0, 0, 20, 40, 60));
        var b = new ModelBuilder();
        var f = (ImportFeature)doc.Features[0];
        f.Rotation = Vec.QNormalize(Vec.QAxisAngle(new Vec3(1, 0, 0), Math.PI / 2));
        f.Offset = new Vec3(100, 0, 0);
        var res = Build(b, doc);
        Assert.True(res.Status[0].Ok);
        Assert.Equal(100, res.Bbox!.Min.X, 6);
        Assert.Equal(120, res.Bbox!.Max.X, 6);
        Assert.Equal(-60, res.Bbox!.Min.Y, 6);
        Assert.Equal(0, res.Bbox!.Max.Y, 6);
        Assert.Equal(0, res.Bbox!.Min.Z, 6);
        Assert.Equal(40, res.Bbox!.Max.Z, 6);

        // Moving the same cached import back rebuilds from the untransformed shape.
        f.Rotation = null;
        f.Offset = null;
        var back = Build(b, doc);
        Assert.True(back.Status[0].Ok);
        Assert.Equal(0, back.Bbox!.Min.X, 6);
        Assert.Equal(20, back.Bbox!.Max.X, 6);
        Assert.Equal(40, back.Bbox!.Max.Y, 6);
        Assert.Equal(60, back.Bbox!.Max.Z, 6);
    }

    [Fact]
    public void AlignNormalToXyTurnsNormalsTowardZAndLeavesParallelOnesAlone()
    {
        Assert.True(PartTransform.IsIdentity(PartTransform.AlignNormalToXy(new Vec3(0, 0, 1))));
        Assert.True(PartTransform.IsIdentity(PartTransform.AlignNormalToXy(new Vec3(0, 0, -1))));
        Assert.True(PartTransform.IsIdentity(PartTransform.AlignNormalToXy(Vec3.Zero)));
        foreach (var raw in new[] { new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(1, 1, 1), new Vec3(-2, 3, -0.5) })
        {
            var n = Vec.Normalize(raw);
            var r = PartTransform.AlignNormalToXy(raw);
            Assert.False(PartTransform.IsIdentity(r));
            var a = Vec.QRotate(r, n);
            H.CloseTo(0, a.X, 6);
            H.CloseTo(0, a.Y, 6);
            H.CloseTo(1, Math.Abs(a.Z), 6);
        }
    }

    [Fact]
    public void AlignsTheSelectedFaceToTheXyPlaneAroundThePartCenter()
    {
        var doc = BoxDocument(BoxStep(10, 20, 30, 20, 40, 60));
        var b = new ModelBuilder();
        var before = Build(b, doc);
        Assert.True(before.Status[0].Ok);
        var face = before.Faces.Single(x => x.Type == "plane" && x.Normal is Vec3 n && Math.Abs(n.X - 1) < 1e-6);
        var box = before.Bbox!;
        var pivot = new Vec3((box.Min.X + box.Max.X) / 2, (box.Min.Y + box.Max.Y) / 2, (box.Min.Z + box.Max.Z) / 2);
        var rotation = PartTransform.AlignNormalToXy(face.Normal!.Value);
        Assert.False(PartTransform.IsIdentity(rotation));

        PartTransform.RotatePart(doc, rotation, pivot);
        var after = Build(b, doc);
        Assert.True(after.Status[0].Ok);
        Assert.Equal(-10, after.Bbox!.Min.X, 5);
        Assert.Equal(50, after.Bbox!.Max.X, 5);
        Assert.Equal(20, after.Bbox!.Min.Y, 5);
        Assert.Equal(60, after.Bbox!.Max.Y, 5);
        Assert.Equal(50, after.Bbox!.Min.Z, 5);
        Assert.Equal(70, after.Bbox!.Max.Z, 5);
        Assert.Contains(after.Faces, x => x.Type == "plane" && x.Normal is Vec3 nn && Math.Abs(nn.Z - 1) < 1e-6
            && Math.Abs(x.Area - 2400) < 1e-3);
    }

    [Fact]
    public void TreatsPlanarBSplineFacesAsPlanesAndAlignsThem()
    {
        var box = new BRepPrimAPI_MakeBox(new gp_Pnt(10, 20, 30), 20, 40, 60).Shape();
        var nurbs = new BRepBuilderAPI_NurbsConvert(box, true).Shape();
        var doc = BoxDocument(Encoding.UTF8.GetString(Occ.WriteStepShape(nurbs, "Box")));
        var b = new ModelBuilder();
        var before = Build(b, doc);
        Assert.True(before.Status[0].Ok);
        Assert.DoesNotContain(before.Faces, f => f.Type == "plane");
        Assert.Contains(before.Faces, f => f.Type == "bspline");
        Assert.All(before.Faces, f => Assert.NotNull(f.Normal));

        var face = before.Faces.Single(f => f.Normal is Vec3 n && n.X > 1 - 1e-6);
        H.CloseTo(2400, face.Area, 3);
        var bb = before.Bbox!;
        var pivot = new Vec3((bb.Min.X + bb.Max.X) / 2, (bb.Min.Y + bb.Max.Y) / 2, (bb.Min.Z + bb.Max.Z) / 2);
        var rotation = PartTransform.AlignNormalToXy(face.Normal!.Value);
        Assert.False(PartTransform.IsIdentity(rotation));
        PartTransform.RotatePart(doc, rotation, pivot);

        var after = Build(b, doc);
        Assert.True(after.Status[0].Ok);
        Assert.Contains(after.Faces, x => x.Normal is Vec3 nn
            && Math.Abs(Math.Abs(nn.Z) - 1) < 1e-6 && Math.Abs(x.Area - 2400) < 1e-3);
        Assert.DoesNotContain(after.Faces, x => x.Type == "plane");
    }

    [Fact]
    public void ComposesAWorldRotationAfterTheExistingTransform()
    {
        var r1 = Vec.QNormalize(Vec.QAxisAngle(new Vec3(0, 0, 1), Math.PI / 2));
        var r2 = Vec.QNormalize(Vec.QAxisAngle(new Vec3(1, 0, 0), Math.PI / 2));
        var f = new ImportFeature { Rotation = r1, Offset = new Vec3(10, 20, 30) };
        PartTransform.RotateAround(f, r2, Vec3.Zero);
        Assert.NotNull(f.Rotation);
        Assert.NotNull(f.Offset);
        var v = new Vec3(1, 2, 3);
        var expected = Vec.QRotate(r2, Vec.QRotate(r1, v));
        var actual = Vec.QRotate(f.Rotation!.Value, v);
        H.CloseTo(expected.X, actual.X, 9);
        H.CloseTo(expected.Y, actual.Y, 9);
        H.CloseTo(expected.Z, actual.Z, 9);
        var expT = Vec.QRotate(r2, new Vec3(10, 20, 30));
        H.CloseTo(expT.X, f.Offset!.Value.X, 9);
        H.CloseTo(expT.Y, f.Offset!.Value.Y, 9);
        H.CloseTo(expT.Z, f.Offset!.Value.Z, 9);
    }

    [Fact]
    public void RoundTripsTheRotationAndDropsInvalidValues()
    {
        var doc = Document.NewDocument("Rotated");
        var rot = Vec.QNormalize(Vec.QAxisAngle(new Vec3(0, 0, 1), Math.PI / 3));
        var imp = Import("f1", "b1");
        imp.Rotation = rot;
        imp.Offset = new Vec3(1, 2, 3);
        doc.Features = new() { imp };
        doc.Blobs["b1"] = "ISO-10303-21; data";
        var text = Document.SerializeDocument(doc);
        Assert.Contains("\"rotation\"", text);
        var back = Document.ParseDocument(text);
        var b = Assert.IsType<ImportFeature>(Assert.Single(back.Features));
        Assert.NotNull(b.Rotation);
        H.CloseTo(rot.X, b.Rotation!.Value.X, 9);
        H.CloseTo(rot.Y, b.Rotation.Value.Y, 9);
        H.CloseTo(rot.Z, b.Rotation.Value.Z, 9);
        H.CloseTo(rot.W, b.Rotation.Value.W, 9);
        Assert.Equal(new Vec3(1, 2, 3), b.Offset);

        static string Raw(string rotation) =>
            "{\"format\":\"parametric-part\",\"version\":1,\"features\":[{\"id\":\"f1\",\"name\":\"f1\",\"type\":\"import\",\"format\":\"step\",\"blob\":\"b1\",\"fileName\":\"x.step\",\"rotation\":" + rotation + "}]}";
        static ImportFeature ImportOf(string rotation) =>
            Assert.IsType<ImportFeature>(Document.ParseDocument(Raw(rotation)).Features[0]);
        Assert.Null(ImportOf("[1,2,3]").Rotation);
        Assert.Null(ImportOf("[\"x\",0,0,1]").Rotation);
        Assert.Null(ImportOf("[0,0,0,0]").Rotation);
        Assert.Null(ImportOf("[0,0,0,1]").Rotation);
        Assert.Null(ImportOf("[0,0,0,-1]").Rotation);
        var q = ImportOf("[0,0,2,2]").Rotation;
        Assert.NotNull(q);
        H.CloseTo(Math.Sqrt(0.5), q!.Value.Z, 9);
        H.CloseTo(Math.Sqrt(0.5), q.Value.W, 9);
        var flipped = ImportOf("[0,0,-2,-2]").Rotation;
        Assert.NotNull(flipped);
        Assert.True(flipped!.Value.W > 0);
    }
}
