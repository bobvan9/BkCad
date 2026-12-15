// Ported from reference/everything/src/parametric/tests/drawing-sources-kernel.test.ts (AGPL-3.0-only).
// Drawing views of assemblies and sheet metal flat patterns on the real OpenCascade kernel:
// projections of placed components (collapsed or exploded, sectioned per component) and the
// flat pattern view's outline, bend lines and edges.

using System.Globalization;
using System.Text.RegularExpressions;
using BkCad.Parametric.Assembly;
using BkCad.Parametric.Drawing;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;
using Placement = BkCad.Parametric.Model.Placement;

namespace BkCad.Parametric.Tests;

public class DrawingSourcesKernelTests
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static string C(params int[] cps) => string.Concat(cps.Select(c => ((char)c).ToString()));

    private static AsmSceneItem SceneItem(string part, Placement pl, string name)
        => new() { Part = part, M = Compose.PlacementMatrix(pl), Name = name, Color = "#888888" };

    private static Placement At(double x, double y, double z) => new() { P = new Vec3(x, y, z), Q = Quat.Identity };

    private static double Width(ProjectionResult r) => r.Bounds![2] - r.Bounds![0];
    private static double Height(ProjectionResult r) => r.Bounds![3] - r.Bounds![1];

    // ---------- assembly drawing projections ----------

    // A 40 x 20 x 10 block with a O8 hole at (10, 10), and a O8 pin 30 long.
    private static AssemblyBuilder Built()
    {
        var a = new AssemblyBuilder();
        a.Build(new List<AsmPartBuild>
        {
            new()
            {
                Key = "block",
                Features = new List<Feature>
                {
                    H.Sketch("S1", new List<SkEntity>(H.Rect(0, 0, 40, 20).Concat(H.Circle(10, 10, 4)))),
                    H.Extrude("E1", "S1", 10),
                },
                Blobs = new(), Quality = 0,
            },
            new()
            {
                Key = "pin",
                Features = new List<Feature> { H.Sketch("S1", H.Circle(0, 0, 4)), H.Extrude("E1", "S1", 30) },
                Blobs = new(), Quality = 0,
            },
        });
        return a;
    }

    private static ProjectionRequest Right() => new() { Id = "r", Dir = new Vec3(1, 0, 0), X = new Vec3(0, 0, -1) };

    [Fact]
    public void ProjectsTheComponentsWhereTheItemsPlaceThemLeavingTheSceneAlone()
    {
        var a = Built();
        a.SetScene(new List<AsmSceneItem> { SceneItem("block", At(0, 0, 0), "block<1>") });
        // Collapsed: the pin in the hole, its end flush with the block's front (z 10), 20 out the back.
        var collapsed = a.ProjectItems(new List<AsmSceneItem>
        {
            SceneItem("block", At(0, 0, 0), "block<1>"), SceneItem("pin", At(10, 10, -20), "pin<1>"),
        }, new List<ProjectionRequest> { Right() });
        H.CloseTo(30, Width(collapsed[0]), 4);
        H.CloseTo(20, Height(collapsed[0]), 4);
        // Exploded: the pin moved 60 along z.
        var exploded = a.ProjectItems(new List<AsmSceneItem>
        {
            SceneItem("block", At(0, 0, 0), "block<1>"), SceneItem("pin", At(10, 10, 40), "pin<1>"),
        }, new List<ProjectionRequest> { Right() });
        H.CloseTo(70, Width(exploded[0]), 4);
        // The scene (what measure and export use) is unchanged.
        Assert.Equal(1, a.SceneSize);
        H.CloseTo(10, Width(a.Project(new List<ProjectionRequest> { Right() })[0]), 4);
    }

    [Fact]
    public void CutsEachComponentOfASectionOnItsOwnAndSaysWhichComponentEachCutOutlineBelongsTo()
    {
        var a = Built();
        var items = new List<AsmSceneItem> { SceneItem("block", At(0, 0, 0), "block<1>"), SceneItem("pin", At(10, 10, -20), "pin<1>") };
        // Horizontal plane through the hole's axis (y = 10), looking up from below.
        var sec = a.ProjectItems(items, new List<ProjectionRequest>
        {
            new() { Id = "s", Dir = new Vec3(0, -1, 0), X = new Vec3(1, 0, 0), Section = new ProjectionSection { P = new Vec3(0, 10, 0), N = new Vec3(0, 1, 0) } },
        })[0];
        Assert.True(sec.Cut!.Count >= 3);
        Assert.Equal(sec.Cut!.Count, sec.CutGroups!.Count);
        Assert.Equal(new HashSet<int> { 0, 1 }, new HashSet<int>(sec.CutGroups));
        // The pin, cut too, runs 20 past the block: 30 deep in all, 40 wide.
        H.CloseTo(40, Width(sec), 4);
        H.CloseTo(30, Height(sec), 4);
        // The pin's cut face is an 8 x 30 rectangle.
        var pinCut = sec.Cut!.Where((_, i) => sec.CutGroups![i] == 1).SelectMany(x => x).ToList();
        var xs = pinCut.Where((_, i) => i % 2 == 0).ToList();
        var ys = pinCut.Where((_, i) => i % 2 == 1).ToList();
        H.CloseTo(8, xs.Max() - xs.Min(), 4);
        H.CloseTo(30, ys.Max() - ys.Min(), 4);
        // Every component's cut is hatched, at its own angle.
        var d = new DrawingDoc
        {
            Sheet = "A4", Landscape = true, Scale = 2, Title = "", DrawnBy = "", Notes = "",
            Views = new()
            {
                new DrawingView { Id = "v1", Kind = "front", X = 80, Y = 60, Hidden = true, Dims = false, Source = "assembly" },
                new DrawingView { Id = "v2", Kind = "front", Type = "section", Parent = "v1", Line = new double[] { -5, -10, 45, -10 }, Label = "A", X = 80, Y = 150, Hidden = false, Dims = false },
            },
        };
        var r = Views.ResolveViews(d);
        var proj = new Dictionary<string, ProjectionResult>();
        foreach (var v in d.Views) proj[v.Id] = a.ProjectItems(items, new List<ProjectionRequest> { Views.ProjectionRequest(r[v.Id], v.Hidden) })[0];
        var s = Sheet.BuildSheet(d, proj, new SheetInfo
        {
            PartName = "A", Material = "", Units = "mm", Date = "", FormatLength = v => v.ToString("F1", Inv),
        });
        var hatches = s.Items.Where(it => it.T == "path" && it.View == "v2" && it.W < 0.3 && Regex.IsMatch(it.D ?? "", "^M[^A-Z]*L[^A-Z]*M")).ToList();
        Assert.Equal(2, hatches.Count);
    }

    // ---------- flat pattern views ----------

    private const double T = 2;

    private static List<SkEntity> Chain((double X, double Y)[] pts)
    {
        var ents = new List<SkEntity>();
        for (var i = 0; i < pts.Length; i++) ents.Add(new SkPoint { Id = $"p{i}", X = pts[i].X, Y = pts[i].Y });
        for (var i = 0; i + 1 < pts.Length; i++) ents.Add(new SkLine { Id = $"l{i}", A = $"p{i}", B = $"p{i + 1}" });
        return ents;
    }

    private static BuildRequest Req(params Feature[] features)
    {
        var list = features.ToList();
        return new BuildRequest { Features = list, UpTo = list.Count, Blobs = new(), Quality = 0 };
    }

    private static DrawingDoc FlatDoc() => new()
    {
        Sheet = "A4", Landscape = true, Scale = 1, Title = "", DrawnBy = "", Notes = "",
        Views = new() { new DrawingView { Id = "v1", Kind = "front", Type = "flat", X = 150, Y = 100, Hidden = false, Dims = true } },
    };

    private static SheetInfo FlatInfo(Func<string, List<EdgeInfo>> edges) => new()
    {
        PartName = "P", Material = "", Units = "mm", Date = "", FormatLength = v => v.ToString("F2", Inv), Edges = edges,
    };

    [Fact]
    public void DrawsTheFlatOutlineAtItsSizeWithABendLineAndEdgesForDimensions()
    {
        var b = new ModelBuilder();
        var f = Model.SheetMetal.NewBaseFlange("B1", "B1", "S1", T, 40);
        var res = b.Build(Req(H.Sketch("S1", Chain(new[] { (0.0, 0.0), (50.0, 0.0), (50.0, 30.0) })), f));
        Assert.True(res.Status.All(s => s.Ok));
        var fp = b.FlatPattern().Pattern!;
        var fs = FlatPatterns.FlatSize(fp);
        double fw = fs.X, fh = fs.Y;
        var pr = Flat.FlatProjectionOf("k", fp);
        H.CloseTo(fw, pr.Bounds![2] - pr.Bounds![0], 4);
        H.CloseTo(fh, pr.Bounds![3] - pr.Bounds![1], 4);
        // One of the flat sizes is the flange's depth; the other the two legs unbent.
        Assert.True(Math.Abs(fw - 40) < 1e-6 || Math.Abs(fh - 40) < 1e-6);
        Assert.True(Math.Max(fw, fh) > 70);
        Assert.True(Math.Max(fw, fh) < 80);
        Assert.Single(pr.Bends!);
        H.CloseTo(90, pr.Bends![0].Angle, 6);
        // The bend line crosses the flat pattern from side to side.
        var bl = pr.Bends![0];
        H.CloseTo(40, double.Hypot(bl.B.X - bl.A.X, bl.B.Y - bl.A.Y), 4);
        // Its edges, seen by a flat view, are where its lines are.
        var edges = Flat.FlatEdges(fp);
        Assert.Equal(fp.Loops.Sum(l => l.Segs.Count), edges.Count);
        var d = FlatDoc();
        var r = Views.ResolveViews(d)["v1"];
        Assert.Equal("flat", r.Source);
        var prims = Views.ViewPrims(r, edges);
        Assert.Equal(4, prims.Count(p => p.Kind == "line"));
        var xs = prims.SelectMany(p => new[] { p.A.X, p.B.X }).ToList();
        var ys = prims.SelectMany(p => new[] { p.A.Y, p.B.Y }).ToList();
        H.CloseTo(pr.Bounds![0], xs.Min(), 6);
        H.CloseTo(pr.Bounds![3], ys.Max(), 6);
        // On the sheet: the outline, the dashed bend line with its note, the overall size and the caption.
        var s = Sheet.BuildSheet(d, new Dictionary<string, ProjectionResult> { ["v1"] = pr }, FlatInfo(_ => edges));
        var svg = Sheet.ToSvg(s.Items, s.W, s.H);
        Assert.Contains(">FLAT PATTERN<", svg);
        Assert.Matches(">UP 90" + C(0xB0) + " R 2[.]00<|>DOWN 90" + C(0xB0) + " R 2[.]00<", svg);
        Assert.Contains($">{fw.ToString("F2", Inv)}<", svg);
        Assert.Contains($">{fh.ToString("F2", Inv)}<", svg);
        Assert.Equal(1, s.Items.Count(it => it.T == "line" && it.Dash?.Length == 2));
        // A detail of it shows the bend line too, cut off at its circle.
        double cx = (bl.A.X + bl.B.X) / 2, cy = (bl.A.Y + bl.B.Y) / 2;
        var dd = new DrawingDoc
        {
            Sheet = "A4", Landscape = true, Scale = 1, Title = "", DrawnBy = "", Notes = "",
            Views = new List<DrawingView>(d.Views)
            {
                new DrawingView { Id = "v2", Kind = "front", Type = "detail", Parent = "v1", Circle = new double[] { cx, cy, 5 }, X = 60, Y = 60, Hidden = false, Dims = false },
            },
        };
        var s2 = Sheet.BuildSheet(dd, new Dictionary<string, ProjectionResult> { ["v1"] = pr, ["v2"] = pr }, FlatInfo(_ => edges));
        var bendLines = s2.Items.Where(it => it.T == "line" && it.Dash?.Length == 2).ToList();
        Assert.Equal(2, bendLines.Count);
        H.CloseTo(2 * 5 * 2, double.Hypot(bendLines[1].X2 - bendLines[1].X1, bendLines[1].Y2 - bendLines[1].Y1), 4);
    }

    [Fact]
    public void SaysOnTheSheetWhatTheFlatPatternLeavesOut()
    {
        var b = new ModelBuilder();
        // An L of sheet with a block added off the sheet: the flat pattern cannot show the block.
        var res = b.Build(Req(
            H.Sketch("S1", Chain(new[] { (0.0, 0.0), (50.0, 0.0), (50.0, 30.0) })),
            Model.SheetMetal.NewBaseFlange("B1", "B1", "S1", T, 40),
            H.Sketch("S2", H.Rect(10, 10, 20, 20), PlaneRef.OfBase(BasePlane.top)),
            H.Extrude("E2", "S2", 5)));
        Assert.True(res.Status.All(s => s.Ok));
        var fp = b.FlatPattern().Pattern!;
        Assert.True(fp.Notes.Count > 0);
        var pr = Flat.FlatProjectionOf("k", fp);
        var d = FlatDoc();
        var info = FlatInfo(_ => Flat.FlatEdges(fp));
        var s = Sheet.BuildSheet(d, new Dictionary<string, ProjectionResult> { ["v1"] = pr }, info);
        var texts = string.Join(((char)10).ToString(), s.Items.Where(it => it.T == "text").Select(it => it.Text));
        Assert.Contains("Material the flat pattern cannot show is left out", texts);
        // A part whose flat pattern shows everything has no such note.
        var plain = Flat.FlatProjectionOf("k", fp);
        plain.Notes = null;
        var s2 = Sheet.BuildSheet(d, new Dictionary<string, ProjectionResult> { ["v1"] = plain }, info);
        Assert.False(s2.Items.Any(it => it.T == "text" && it.Text.Contains("left out")));
    }

    [Fact]
    public void SaysWhyWhenThePartCannotBeFlattened()
    {
        var pr = Flat.FlatProjectionOf("k", null, "Not a sheet metal part");
        Assert.Null(pr.Bounds);
        var d = FlatDoc();
        var s = Sheet.BuildSheet(d, new Dictionary<string, ProjectionResult> { ["v1"] = pr }, FlatInfo(_ => new()));
        var svg = Sheet.ToSvg(s.Items, 297, 210);
        Assert.Contains("FLAT PATTERN: Not a sheet metal part", svg);
    }
}
