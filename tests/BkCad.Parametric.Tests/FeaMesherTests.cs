// Ported from reference/everything/src/parametric/tests/fea-mesher.test.ts (AGPL-3.0-only).
// Volume meshing for stress analysis on parts built by the real kernel:
// positive elements, the mesh's volume against the solid's, faces covered by
// boundary triangles of their own, and every example part meshed.

using BkCad.Parametric.App;
using BkCad.Parametric.Fea;
using ModelFea = BkCad.Parametric.Model.Fea;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class FeaMesherTests
{
    private static (SurfaceIndex Surf, Kernel.FeaSurface Fs, List<FaceInfo> Faces) SurfaceOf(List<Feature> features, double tol = 0.01)
    {
        var b = new ModelBuilder();
        var res = b.Build(new BuildRequest { Features = features, UpTo = features.Count, Blobs = new(), Quality = 1 });
        Assert.All(res.Status, s => Assert.True(s.Ok, s.Id + ": " + s.Error));
        var fs = b.FeaSurface(tol);
        return (new SurfaceIndex(fs), fs, res.Faces);
    }

    /// <summary>Every element positive, at its corners and at its quadrature points.</summary>
    private static void ExpectValid(TetMesh m)
    {
        var ne = m.Tets.Length / 10;
        var points = new[] { (0.0, 0.0, 0.0), (1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0), (0.25, 0.25, 0.25) };
        for (var e = 0; e < ne; e++)
        {
            var t = m.Tets;
            Assert.True(Mesher.TetVolume(m.Nodes, t[e * 10], t[e * 10 + 1], t[e * 10 + 2], t[e * 10 + 3]) > 0);
            foreach (var (a, b, c) in points)
                Assert.True(Mesher.QuadJacobian(m.Nodes, t, e, a, b, c) > 0);
        }
    }

    /// <summary>Area of the mesh's boundary triangles on each face.</summary>
    private static Dictionary<int, double> MeshFaceAreas(TetMesh m)
    {
        var output = new Dictionary<int, double>();
        for (var f = 0; f < m.TriFace.Length; f++)
        {
            var face = m.TriFace[f];
            output.TryGetValue(face, out var sum);
            output[face] = sum + Elements.IntegrateTriangle(m.Nodes, m.Tris, f);
        }
        return output;
    }

    private static List<SkEntity> WithHole(double x0, double y0, double x1, double y1, double cx, double cy, double r)
    {
        var ents = H.Rect(x0, y0, x1, y1);
        ents.AddRange(H.Circle(cx, cy, r));
        return ents;
    }

    [Fact]
    public void MeshesABoxExactlyVolumeFacesEdgesAndCorners()
    {
        var (surf, _, faces) = SurfaceOf(new List<Feature> { H.Sketch("s1", H.Rect(0, 0, 200, 20)), H.Extrude("f1", "s1", 10) });
        H.CloseTo(40000, surf.Volume(), 3);
        var m = Mesher.MeshSolid(surf, new MeshOptions { Size = 4 });
        ExpectValid(m);
        H.CloseTo(1, m.Stats.Volume / 40000, 6);
        Assert.Equal(0, m.Stats.Unassigned);
        Assert.Equal(1, m.Stats.Pieces);
        var areas = MeshFaceAreas(m);
        for (var i = 0; i < faces.Count; i++) H.CloseTo(1, areas[i] / faces[i].Area, 4);
        Assert.True(m.Stats.MinQuality > 0.15);
    }

    [Fact]
    public void MeshesAPlateWithAHoleCurvedBoundaryOnTheCylinder()
    {
        var (surf, fs, faces) = SurfaceOf(new List<Feature> { H.Sketch("s1", WithHole(-50, -25, 50, 25, 0, 0, 5)), H.Extrude("f1", "s1", 4) });
        var m = Mesher.MeshSolid(surf, new MeshOptions { Size = 1.5 });
        ExpectValid(m);
        // Quadratic elements follow the hole: the volume is within a few parts in ten thousand of the exact one.
        Assert.True(Math.Abs(m.Stats.Volume / fs.Volume - 1) < 5e-4);
        var areas = MeshFaceAreas(m);
        var hole = faces.FindIndex(f => f.Type == "cylinder");
        H.CloseTo(1, areas[hole] / faces[hole].Area, 2);
        for (var i = 0; i < faces.Count; i++)
            Assert.True(Math.Abs(areas[i] / faces[i].Area - 1) < 0.01, faces[i].Name);
    }

    [Fact]
    public void MeshesTheSamePartTheSameWayEveryTime()
    {
        var (surf, _, _) = SurfaceOf(new List<Feature> { H.Sketch("s1", WithHole(-20, -20, 20, 20, 0, 0, 8)), H.Extrude("f1", "s1", 30) });
        var a = Mesher.MeshSolid(surf, new MeshOptions { Size = 2.5 });
        var b = Mesher.MeshSolid(surf, new MeshOptions { Size = 2.5 });
        Assert.Equal(a.Nodes, b.Nodes);
        Assert.Equal(a.Tets, b.Tets);
        Assert.Equal(a.TriFace, b.TriFace);
    }

    private sealed record Sizes(double Area, double Auto, double Max, double Min)
    {
        public double At(double fineness) => ModelFea.ElementSizeFor(Auto, Max, fineness, Min);
    }

    /// <summary>The sizes the mesh panel offers for a part: automatic, largest, smallest, and the one for a fineness.</summary>
    private static Sizes SizesOf(SurfaceIndex surf, double volume)
    {
        var area = surf.FaceAreas().Sum();
        var auto = Mesher.DefaultElementSize(volume, area, surf.Diag);
        var max = Mesher.MaxElementSize(volume, area, surf.Diag);
        var min = Mesher.MinElementSize(volume, area, surf.Diag);
        return new Sizes(area, auto, max, min);
    }

    [Fact]
    public void MeshesA15mmPlateAtTheDefaultSizeElementsAsThickAsThePlateTheUnknownsEstimated()
    {
        // 200 x 100 x 1.5: the default for its volume alone (2.35 mm) left no mesh in the plate.
        var (surf, fs, _) = SurfaceOf(new List<Feature> { H.Sketch("s1", H.Rect(0, 0, 200, 100)), H.Extrude("f1", "s1", 1.5) });
        var z = SizesOf(surf, fs.Volume);
        var size = z.At(0.5);
        Assert.True(size <= 1.5);
        var m = Mesher.MeshSolid(surf, new MeshOptions { Size = size });
        Assert.True(Math.Abs(m.Stats.Volume / fs.Volume - 1) < 1e-3);
        Assert.Equal(1, m.Stats.Pieces);
        var est = Mesher.EstimateDofs(fs.Volume, size, z.Area);
        Assert.True(Math.Abs(est / (m.Stats.Nodes * 3.0) - 1) < 0.1);
        // Fine stops at what a browser can solve.
        Assert.True(Mesher.EstimateDofs(fs.Volume, z.At(1), z.Area) <= Mesher.MAX_DOFS * 1.001);
    }

    [Fact]
    public void KeepsTheSizesOfCompactPartsAndCapsTheirFineEndAtWhatABrowserCanSolve()
    {
        var (surf, fs, _) = SurfaceOf(new List<Feature> { H.Sketch("s1", H.Rect(0, 0, 50, 50)), H.Extrude("f1", "s1", 50) });
        var z = SizesOf(surf, fs.Volume);
        H.CloseTo(Math.Cbrt(125000.0 / 2300), z.At(0.5), 6);
        H.CloseTo(Math.Cbrt(125000.0 / 2300) / 2, z.At(1), 6);
        // Within 5% of the 960,960 unknowns of that mesh.
        Assert.True(Math.Abs(Mesher.EstimateDofs(fs.Volume, z.At(1), z.Area) / 960960 - 1) < 0.05);
        // A plate with many holes: half the automatic size would be 1.2 million unknowns.
        var ents = H.Rect(0, 0, 200, 100);
        for (var i = 0; i < 40; i++) ents.AddRange(H.Circle(10 + (i % 10) * 20, 12.5 + (i / 10) * 25, 4));
        var big = SurfaceOf(new List<Feature> { H.Sketch("s1", ents), H.Extrude("f1", "s1", 5) });
        var zb = SizesOf(big.Surf, big.Fs.Volume);
        Assert.True(zb.At(1) > zb.Auto / 2);
        H.CloseTo(Mesher.MAX_DOFS, Mesher.EstimateDofs(big.Fs.Volume, zb.At(1), zb.Area), -3);
    }

    [Fact]
    public void MeshesFinerWhereWallsAreThinnerThanTheSizeSet()
    {
        // A thin plate with a thick boss.
        var feats = new List<Feature>
        {
            H.Sketch("s1", H.Rect(0, 0, 200, 100)), H.Extrude("f1", "s1", 1.5),
            H.Sketch("s2", H.Circle(100, 50, 12)), H.Extrude("f2", "s2", 25),
        };
        var (surf, fs, _) = SurfaceOf(feats);
        var z = SizesOf(surf, fs.Volume);
        var size = z.At(0.5);
        Assert.Matches("walls are thinner than the elements", Assert.Throws<MeshError>(() => Mesher.MeshSolid(surf, new MeshOptions { Size = size })).Message);
        var m = Mesher.MeshWalls(surf, new MeshOptions { Size = size, Min = z.Min });
        Assert.True(m.Stats.Size < size);
        Assert.True(m.Stats.Size >= z.Min);
        Assert.True(Math.Abs(m.Stats.Volume / fs.Volume - 1) < 1e-2);
    }

    [Fact]
    public void RefusesAPlateTooThinForAnyMeshABrowserCanSolveInsteadOfMeshingAFractionOfIt()
    {
        // 100 x 100 x 0.5: elements as thin as that would make several million unknowns.
        var (surf, fs, _) = SurfaceOf(new List<Feature> { H.Sketch("s1", H.Rect(0, 0, 100, 100)), H.Extrude("f1", "s1", 0.5) });
        var z = SizesOf(surf, fs.Volume);
        Assert.True(z.At(1) > 0.5);
        Assert.Throws<MeshError>(() => Mesher.MeshSolid(surf, new MeshOptions { Size = z.At(1) }));
        Assert.Matches(@"misses \d+% of the part's volume", Assert.Throws<MeshError>(() => Mesher.MeshSolid(surf, new MeshOptions { Size = z.At(1) })).Message);
        Assert.Matches(
            @"misses \d+% of the part's volume: some of its walls are thinner than the elements\. Elements small enough for those walls would make more unknowns than a browser can solve\.",
            Assert.Throws<MeshError>(() => Mesher.MeshWalls(surf, new MeshOptions { Size = z.At(0.5), Min = z.Min })).Message);
    }

    public static IEnumerable<object[]> ExampleIds() => Examples.EXAMPLES.Select(e => new object[] { e.Id });

    [Theory]
    [MemberData(nameof(ExampleIds))]
    public void MeshesTheExampleAtItsAutomaticSizeCoarseAndFine(string id)
    {
        var ex = Examples.EXAMPLES.First(e => e.Id == id);
        var (surf, fs, faces) = SurfaceOf(ex.Make().Features.ToList());
        var area = surf.FaceAreas().Sum();
        var auto = Mesher.DefaultElementSize(fs.Volume, area, surf.Diag);
        var max = Mesher.MaxElementSize(fs.Volume, area, surf.Diag);
        foreach (var size in new[] { ModelFea.ElementSizeFor(auto, max, 0), ModelFea.ElementSizeFor(auto, max, 0.5), ModelFea.ElementSizeFor(auto, max, 1) })
        {
            var m = Mesher.MeshSolid(surf, new MeshOptions { Size = size });
            ExpectValid(m);
            Assert.Equal(1, m.Stats.Pieces);
            // Coarse meshes may cut a little off small fillets (below the 2% the mesh panel warns about).
            Assert.True(Math.Abs(m.Stats.Volume / fs.Volume - 1) < (size > auto ? 0.02 : 0.004), "volume at " + size);
            // No slivers on the bracket: the edge recovery stops before it squashes elements (it went to 0.008 coarse).
            if (ex.Id == "bracket") Assert.True(m.Stats.MinQuality > 0.04, "quality at " + size);
            // Every face of the part is meshed, the large ones to within a few percent of their area.
            var areas = MeshFaceAreas(m);
            for (var i = 0; i < faces.Count; i++)
            {
                var f = faces[i];
                areas.TryGetValue(i, out var a);
                Assert.True(a > 0, f.Name + " (" + f.Type + ") at " + size);
                if (f.Area > 40 * size * size) Assert.True(Math.Abs(a / f.Area - 1) < (size > auto ? 0.1 : 0.03), f.Name + " at " + size);
            }
        }
    }
}
