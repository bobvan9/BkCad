// Ported from reference/everything/src/parametric/tests/assembly-kernel.test.ts (AGPL-3.0-only).
// Assemblies on the real OpenCascade kernel: parts built per component,
// placed copies combined, interference, mass, STEP and STL.

using System.Text;
using System.Text.RegularExpressions;
using BkCad.Parametric;
using BkCad.Parametric.Assembly;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;
using OCC.Core.BRepGProp;
using OCC.Core.GProp;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.Parametric.Tests;

public class AssemblyKernelTests
{
    private static string Text(byte[] data) => Encoding.UTF8.GetString(data);

    private static double Volume(Sh shape)
    {
        var p = new GProp_GProps();
        BRepGProp.VolumeProperties(shape, p, 1e-9, true, false);
        return Math.Abs(p.Mass());
    }

    private static List<Feature> Box() => new() { H.Sketch("S1", H.Rect(0, 0, 20, 10)), H.Extrude("E1", "S1", 10) };

    private static List<Feature> Pin() => new() { H.Sketch("S1", H.Circle(0, 0, 3)), H.Extrude("E1", "S1", 30) };

    private static Placement At((double X, double Y, double Z) p, Quat? q = null) => new() { P = new Vec3(p.X, p.Y, p.Z), Q = q ?? Quat.Identity };

    private static AsmSceneItem Item(string part, Placement pl, string name, bool hidden = false) => new()
    {
        Part = part, M = Compose.PlacementMatrix(pl), Name = name, Color = "#888888", Hidden = hidden ? true : null,
    };

    private static Dictionary<string, AsmPartResult> Built(AssemblyBuilder a)
    {
        var res = a.Build(new List<AsmPartBuild>
        {
            new() { Key = "box", Features = Box(), Blobs = new(), Quality = 0 },
            new() { Key = "pin", Features = Pin(), Blobs = new(), Quality = 0 },
        });
        return res.ToDictionary(r => r.Key);
    }

    private static List<Feature> SheetFeatures()
    {
        var sheet = new List<Feature>
        {
            H.Sketch("S2", new List<SkEntity>
            {
                new SkPoint { Id = "q0", X = -5, Y = 20 }, new SkPoint { Id = "q1", X = 25, Y = 20 }, new SkLine { Id = "ql", A = "q0", B = "q1" },
            }),
        };
        var sf = (SurfaceExtrudeFeature)Surfaces.NewSurfaceFeature(FeatureType.surfaceExtrude, "F1", "F1", 10);
        sf.Sketch = "S2";
        sf.Depth = 30;
        sheet.Add(sf);
        return sheet;
    }

    private sealed class FailingAssembly : AssemblyBuilder
    {
        protected override Sh SharedSolid(Sh a, Sh b) => throw new Exception("boolean failed");
    }

    [Fact]
    public void BuildsEachPartOnceAndReportsItsFaces()
    {
        var a = new AssemblyBuilder();
        var parts = Built(a);
        Assert.Equal(6, parts["box"].Faces.Count);
        Assert.True(parts["box"].Mesh!.Indices.Length > 0);
        Assert.True(parts["pin"].Faces.Any(f => f.Type == "cylinder"));
        Assert.True(parts["box"].Status.All(s => s.Ok));
    }

    [Fact]
    public void CombinesPlacedComponentsVolumeCentreOfMassAndProjections()
    {
        var a = new AssemblyBuilder();
        Built(a);
        // Two boxes side by side and a pin standing clear of them.
        a.SetScene(new List<AsmSceneItem>
        {
            Item("box", At((0, 0, 0)), "box<1>"), Item("box", At((30, 0, 0)), "box<2>"),
            Item("pin", At((100, 0, 0), Vec.QAxisAngle(new Vec3(1, 0, 0), Math.PI / 2)), "pin<1>"),
        });
        var mp = a.MassProperties()!;
        H.CloseTo(2 * 2000 + Math.PI * 9 * 30, mp.Volume, 0);
        var m = a.Mass(new double[] { 7800, 7800, 2700 })!;
        H.CloseTo((4000 * 7800 + Math.PI * 9 * 30 * 2700) * 1e-9, m.Mass, 6);
        Assert.Empty(m.Open);
        // The rotated pin points along -y (its 30 mm length from z turned about x).
        var combined = a.Combined()!;
        var solids = Occ.SubShapes(combined, TopoKind.solid);
        Assert.Equal(3, solids.Count);
        var proj = a.Project(new List<ProjectionRequest> { new() { Id = "front", Dir = new Vec3(0, 0, 1), X = new Vec3(1, 0, 0), Hidden = false } });
        Assert.True(proj[0].Visible.Count > 0);
        // Measuring between faces of different components (indices in scene order).
        var right = 6 + 0; // first face of box<2>
        var d = a.Measure(MeasureTarget.Face(right), MeasureTarget.Face(0));
        Assert.True(d.Distance >= 0);
    }

    [Fact]
    public void WeighsHiddenComponentsButLeavesThemOutOfMeasuringInterferenceAndExport()
    {
        var a = new AssemblyBuilder();
        Built(a);
        // A hidden box first: the shown pin's faces are numbered from 0, as the graphics area lists them.
        a.SetScene(new List<AsmSceneItem> { Item("box", At((0, 0, 0)), "box<1>", hidden: true), Item("pin", At((5, 5, -10)), "pin<1>") });
        var m = a.Mass(new double[] { 7800, 2700 })!;
        H.CloseTo(2000 + Math.PI * 9 * 30, m.Volume, 0);
        H.CloseTo((2000 * 7800 + Math.PI * 9 * 30 * 2700) * 1e-9, m.Mass, 6);
        H.CloseTo(2000 + Math.PI * 9 * 30, a.MassProperties()!.Volume, 0);
        Assert.Empty(a.Interference());
        Assert.Equal(1, Occ.SubShapes(a.Combined()!, TopoKind.solid).Count);
        // Face 0 is the pin's (about 20 mm below the point; the hidden box is 30 mm or more away).
        var d = a.Measure(MeasureTarget.Face(0), MeasureTarget.Vertex(new Vec3(5, 5, 40)));
        Assert.True(d.Distance < 25);
    }

    [Fact]
    public void FindsInterferingComponentsAndTheVolumeTheyShare()
    {
        var a = new AssemblyBuilder();
        Built(a);
        // box<2> overlaps box<1> by 5 mm in x (5 × 10 × 10); the pin passes through box<1> (r 3, 10 mm deep).
        a.SetScene(new List<AsmSceneItem>
        {
            Item("box", At((0, 0, 0)), "box<1>"), Item("box", At((15, 0, 0)), "box<2>"),
            Item("pin", At((5, 5, -10)), "pin<1>"), Item("box", At((0, 40, 0)), "box<3>"),
        });
        var pairs = a.Interference();
        InterferencePair Find(int x, int y) => pairs.First(p => p.A == x && p.B == y);
        H.CloseTo(500, Find(0, 1).Volume, 3);
        H.CloseTo(Math.PI * 9 * 10, Find(0, 2).Volume, 1);
        Assert.True(Find(0, 1).Mesh!.Indices.Length > 0);
        // Touching without overlapping is not interference.
        Assert.False(pairs.Any(p => p.A == 3 || p.B == 3));
        Assert.Equal(2, pairs.Count);
        a.SetScene(new List<AsmSceneItem> { Item("box", At((0, 0, 0)), "box<1>"), Item("box", At((20, 0, 0)), "box<2>") });
        Assert.Empty(a.Interference());
    }

    [Fact]
    public void ChecksOnlyPairsInDifferentGroupsAndLeavesOutMeshesWhenAsked()
    {
        var a = new AssemblyBuilder();
        Built(a);
        a.SetScene(new List<AsmSceneItem> { Item("box", At((0, 0, 0)), "box<1>"), Item("box", At((15, 0, 0)), "box<2>"), Item("pin", At((5, 5, -10)), "pin<1>") });
        var pairs = a.Interference(new AsmInterferenceOptions { Mesh = false, Groups = new() { 0, 0, 1 } });
        Assert.Equal(new[] { (0, 2) }, pairs.Select(p => (p.A, p.B)).ToArray());
        H.CloseTo(Math.PI * 9 * 10, pairs[0].Volume, 1);
        Assert.Null(pairs[0].Mesh);
    }

    [Fact]
    public void GivesConicalFacesOfAChamferedShaftAnAxisForMates()
    {
        var a = new AssemblyBuilder();
        var shaft = new List<Feature> { H.Sketch("S1", H.Circle(5, 7, 4)), H.Extrude("E1", "S1", 30) };
        var plain = a.Build(new List<AsmPartBuild> { new() { Key = "p", Features = shaft, Blobs = new(), Quality = 0 } })[0];
        var top = plain.Faces.First(f => f.Name == "E1:cap1");
        var chamfer = new ChamferFeature
        {
            Id = "C", Name = "C", Edges = new(),
            Faces = new() { new FaceRef { Name = top.Name, Sig = new FaceSig { Type = top.Type, C = top.Center, N = top.Normal, Area = top.Area } } },
            Mode = "distance", Distance = 1, Distance2 = 1, Angle = 45, Flip = false,
        };
        var res = a.Build(new List<AsmPartBuild> { new() { Key = "c", Features = shaft.Concat(new Feature[] { chamfer }).ToList(), Blobs = new(), Quality = 0 } })[0];
        var i = res.Faces.FindIndex(f => f.Type == "cone");
        Assert.True(i >= 0);
        Assert.True(res.Cones.ContainsKey(i));
        var ax = res.Cones[i];
        // Along z, through the shaft's centre (5, 7).
        H.CloseTo(1, Math.Abs(ax.D.Z), 9);
        H.CloseTo(5, ax.P.X, 6);
        H.CloseTo(7, ax.P.Y, 6);
        // A concentric mate on it: the cone's axis on a cylinder's.
        var g = new PartGeometry
        {
            Mesh = res.Mesh, Faces = res.Faces, Edges = res.Edges, Bbox = res.Bbox,
            Cones = res.Cones.ToDictionary(kv => kv.Key, kv => new ConeAxis { P = kv.Value.P, D = kv.Value.D }),
        };
        var cone = Compose.FaceGeo(g, i)!;
        Assert.Equal("axis", cone.Kind);
        Assert.Equal("cone", ((AxisGeo)cone).Surface);
        Assert.Null(AssemblySolver.MateProblem("concentric", cone, new AxisGeo { P = new Vec3(0, 0, 0), D = new Vec3(0, 0, 1), R = 4, Surface = "cylinder" }));
    }

    [Fact]
    public void ReportsAPairWhoseOverlapCannotBeComputedAsNotCheckedNeverAsClear()
    {
        var a = new FailingAssembly();
        Built(a);
        a.SetScene(new List<AsmSceneItem> { Item("box", At((0, 0, 0)), "box<1>"), Item("box", At((15, 0, 0)), "box<2>") });
        var pairs = a.Interference();
        Assert.Single(pairs);
        Assert.Equal(0, pairs[0].A);
        Assert.Equal(1, pairs[0].B);
        Assert.Equal(0, pairs[0].Volume);
        Assert.Null(pairs[0].Mesh);
        Assert.True(pairs[0].Failed);
    }

    [Fact]
    public void MeasuresDrawsAndExportsTheSurfaceBodiesOfAPartButWeighsAndChecksInterferenceOfSolidsOnly()
    {
        var a = new AssemblyBuilder();
        // A 20 × 10 × 10 box with a 30 × 30 open surface sheet (an extruded line) above it.
        var withSheet = a.Build(new List<AsmPartBuild>
        {
            new() { Key = "sheet", Features = Box().Concat(SheetFeatures()).ToList(), Blobs = new(), Quality = 0 },
        })[0];
        Built(a);
        Assert.True(withSheet.Status.All(s => s.Ok));
        var solidFaces = withSheet.Faces.Count(f => string.IsNullOrEmpty(f.Body));
        Assert.True(withSheet.Faces.Count > solidFaces);
        // The sheet part first, then a box: the box's faces are numbered after the sheet's.
        a.SetScene(new List<AsmSceneItem> { Item("sheet", At((0, 0, 0)), "plate<1>"), Item("box", At((100, 0, 0)), "box<1>") });
        var boxFace = withSheet.Faces.Count; // the first face of box<1>
        Assert.True(a.Measure(MeasureTarget.Face(boxFace), MeasureTarget.Vertex(new Vec3(100, 5, 5))).Distance < 10.01);
        // The sheet itself can be measured (it is 20 above the box's base sketch plane, along y).
        var sheetFace = withSheet.Faces.FindIndex(f => !string.IsNullOrEmpty(f.Body));
        H.CloseTo(10, a.Measure(MeasureTarget.Face(sheetFace), MeasureTarget.Vertex(new Vec3(10, 30, 15))).Distance, 4);
        // STEP: the sheet goes in as a shell beside the solids.
        var step = Text(a.ExportStep());
        Assert.Matches("SHELL_BASED_SURFACE_MODEL|OPEN_SHELL", step);
        // Mass: solids only.
        H.CloseTo(4000, a.Mass(new double[] { 1000, 1000 })!.Volume, 0);
        // Drawings: the front view reaches up to the sheet (y = 20).
        var front = a.Project(new List<ProjectionRequest> { new() { Id = "f", Dir = new Vec3(0, 0, 1), X = new Vec3(1, 0, 0), Hidden = false } })[0];
        Assert.True(front.Bounds![3] - front.Bounds[1] > 19);
        // Interference: the box overlapping only the sheet is not an interference of solids.
        a.SetScene(new List<AsmSceneItem> { Item("sheet", At((0, 0, 0)), "plate<1>"), Item("box", At((0, 15, 0)), "box<2>") });
        Assert.Empty(a.Interference());
    }

    private static string StripDates(string s) => Regex.Replace(s, "[0-9]{4}-[0-9][0-9]-[0-9][0-9]T[0-9:]+", "");

    [Fact]
    public void ExportsAStepFileWithEachComponentAsANamedSolidAndLeavesPartExportAsItWas()
    {
        var part = new ModelBuilder();
        part.Build(new BuildRequest { Features = Box(), UpTo = 2, Blobs = new(), Quality = 0 });
        var before = StripDates(Text(part.ExportStep("Block")));
        var a = new AssemblyBuilder();
        Built(a);
        a.SetScene(new List<AsmSceneItem>
        {
            Item("box", At((0, 0, 0)), "bracket<1>"), Item("box", At((40, 0, 0), Vec.QAxisAngle(new Vec3(0, 0, 1), 0.5)), "bracket<2>"),
            Item("pin", At((0, 0, 20)), "pin<1>"),
        });
        var data = a.ExportStep();
        var text = Text(data);
        Assert.Contains("bracket<1>", text);
        Assert.Contains("bracket<2>", text);
        Assert.Contains("pin<1>", text);
        // Read back: three solids with the components' total volume.
        var read = Occ.ReadStep(text);
        var solids = Occ.SubShapes(read, TopoKind.solid);
        Assert.Equal(3, solids.Count);
        H.CloseTo(4000 + Math.PI * 9 * 30, solids.Sum(Volume), 0);
        // A part exported afterwards is written exactly as before.
        var after = StripDates(Text(part.ExportStep("Block")));
        Assert.Equal(before, after);
        var stl = a.ExportStl(1);
        var tris = BitConverter.ToUInt32(stl, 80);
        Assert.True(tris > 24);
        Assert.Equal(84L + (long)tris * 50L, (long)stl.Length);
    }

    [Fact]
    public void AStepExportReadBackHasEachComponentWhereItWasPlacedUnderItsOwnName()
    {
        var a = new AssemblyBuilder();
        Built(a);
        // The box (20 × 10 × 10 from the origin) moved, and turned a quarter about z.
        a.SetScene(new List<AsmSceneItem>
        {
            Item("box", At((100, 0, 0)), "bracket<1>"), Item("box", At((0, 50, 0), Vec.QAxisAngle(new Vec3(0, 0, 1), Math.PI / 2)), "bracket<2>"),
        });
        var data = a.ExportStep();
        var text = Text(data);
        Assert.Equal(1, Regex.Matches(text, "PRODUCT[(]'bracket<1>'").Count);
        Assert.Equal(1, Regex.Matches(text, "PRODUCT[(]'bracket<2>'").Count);
        var read = Occ.ReadStep(text);
        var boxes = Occ.SubShapes(read, TopoKind.solid).Select(x => Occ.Bbox(x)!.Value).OrderByDescending(b => b.Min.X).ToArray();
        void Near(Vec3 v, double[] w)
        {
            H.CloseTo(w[0], v.X, 3);
            H.CloseTo(w[1], v.Y, 3);
            H.CloseTo(w[2], v.Z, 3);
        }
        Near(boxes[0].Min, new double[] { 100, 0, 0 });
        Near(boxes[0].Max, new double[] { 120, 10, 10 });
        // Turned: x from -10 to 0, y from 50 to 70.
        Near(boxes[1].Min, new double[] { -10, 50, 0 });
        Near(boxes[1].Max, new double[] { 0, 70, 10 });
    }
}
