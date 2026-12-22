using System.Text;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using OCC.Core.BRepPrimAPI;
using OCC.Core.gp;
using OCC.Core.TopoDS;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.ThreeD.Tests;

public class RepairTests
{
    private static Sh OpenBoxShell(int drop)
    {
        var box = new BRepPrimAPI_MakeBox(new gp_Pnt(0, 0, 0), 10, 10, 10).Shape();
        var faces = Occ.SubShapes(box, TopoKind.face);
        var builder = new TopoDS_Builder();
        var shell = new TopoDS_Shell();
        builder.MakeShell(shell);
        for (var i = 0; i < faces.Count; i++)
            if (i != drop)
                builder.Add(shell, faces[i]);
        return shell;
    }

    private static (ModelBuilder Builder, BuildResult Result) BuildStep(Sh shape)
    {
        var step = Encoding.UTF8.GetString(Occ.WriteStepShape(shape, "OpenBox"));
        var b = new ModelBuilder();
        var res = b.Build(new BuildRequest
        {
            Features = new List<Feature> { new ImportFeature { Id = "i", Name = "i", Format = "step", Blob = "b", FileName = "open.step" } },
            Blobs = new() { ["b"] = step },
            Quality = 0,
        });
        Assert.True(res.Status[0].Ok, res.Status[0].Error);
        return (b, res);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void ClosesAMissingPlanarFaceInAnImportedStepShell(int drop)
    {
        var (b, res) = BuildStep(OpenBoxShell(drop));
        var mp = b.MassProperties()!;
        Assert.True(mp.Solid);
        H.CloseTo(1000, mp.Volume, 5);
        H.CloseTo(600, mp.Area, 5);
        Assert.Equal(6, res.Faces.Count);
    }

    [Fact]
    public void ClosesAMissingPlanarFaceInAConvertedIgesShell()
    {
        var iges = Iges.Export(new List<IgesExportItem> { new() { Shape = OpenBoxShell(0), Name = "Open" } }, "Open");
        var import = Iges.Import(Encoding.UTF8.GetString(iges), "Open");
        Assert.Equal(0, import.Sheets);
        Assert.Equal(1, import.Solids);
        Assert.Equal(6, import.Faces);
        var b = new ModelBuilder();
        var res = b.Build(new BuildRequest
        {
            Features = new List<Feature> { new ImportFeature { Id = "i", Name = "i", Format = "step", Blob = "b", FileName = "open.igs" } },
            Blobs = new() { ["b"] = import.Step },
            Quality = 0,
        });
        Assert.True(res.Status[0].Ok, res.Status[0].Error);
        var mp = b.MassProperties()!;
        Assert.True(mp.Solid);
        H.CloseTo(1000, mp.Volume, 5);
        Assert.Equal(6, res.Faces.Count);
    }

    [Fact]
    public void LeavesALonePlanarFaceAsASurface()
    {
        var box = new BRepPrimAPI_MakeBox(new gp_Pnt(0, 0, 0), 10, 10, 10).Shape();
        var face = Occ.SubShapes(box, TopoKind.face)[0];
        var step = Encoding.UTF8.GetString(Occ.WriteStepShape(face, "Face"));
        var shape = Occ.Repair(Occ.ReadStep(step));
        Assert.False(shape.Changed);
        Assert.Empty(Occ.SubShapes(shape.Shape, TopoKind.solid));
        H.CloseTo(100, Occ.FaceProps(face).Area, 5);
    }
}
