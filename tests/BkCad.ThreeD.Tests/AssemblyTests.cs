using System.Text;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using OCC.Core.BRepPrimAPI;
using OCC.Core.gp;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.ThreeD.Tests;

public class AssemblyTests
{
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

    [Fact]
    public void DiskMeshesSurviveReopenAndRecoverFromCorruption()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var step = StepFixture("assembly-two-pins.stp");
            BuildResult Open(string source, double quality, out ModelBuilder builder)
            {
                var model = AssemblyModel.Read(source, meshCacheDirectory: folder.FullName)!;
                builder = new ModelBuilder();
                return builder.BuildAssembly(model, _ => true, quality, Quat.Identity, Vec3.Zero, "f1");
            }

            var cold = Open(step, 1, out var original);
            var path = Assert.Single(folder.GetFiles("*.bkmesh")).FullName;
            var stamp = DateTime.UtcNow.AddDays(-1);
            File.SetLastWriteTimeUtc(path, stamp);
            stamp = File.GetLastWriteTimeUtc(path);
            AssemblyModel.DisplayPreview? preview = null;
            var parsed = false;
            var reopened = AssemblyModel.Read(step, meshCacheDirectory: folder.FullName,
                stagedProgress: (stage, amount) => parsed |= amount > 0,
                onPreview: p => { Assert.False(parsed); preview = p; })!;
            Assert.NotNull(preview);
            Assert.Equal(cold.Mesh!.Positions, preview.Mesh.Positions);
            Assert.Equal(cold.Mesh.Indices, preview.Mesh.Indices);
            Assert.Equal(cold.Mesh.VertexFace, preview.Mesh.VertexFace);
            Assert.Equal(cold.Mesh.EdgeIds, preview.Mesh.EdgeIds);
            Assert.Equal(cold.Mesh.EdgePositions, preview.Mesh.EdgePositions);
            Assert.Equal(cold.Faces.Count * 4, preview.Colors.Length);
            Assert.Equal(cold.Edges.Count, preview.EdgeCount);
            var restored = new ModelBuilder();
            var hot = restored.BuildAssembly(reopened, _ => true, 1, Quat.Identity, Vec3.Zero, "f1");
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
            Assert.Equal(cold.Mesh!.Positions, hot.Mesh!.Positions);
            Assert.Equal(cold.Mesh.Indices, hot.Mesh.Indices);
            Assert.Equal(cold.Mesh.EdgeIds, hot.Mesh.EdgeIds);
            Assert.Equal(cold.Faces.Select(f => f.Name), hot.Faces.Select(f => f.Name));
            Assert.Equal(original.MassProperties()!.Volume, restored.MassProperties()!.Volume, 6);

            var bytes = File.ReadAllBytes(path);
            bytes[^1] ^= 1;
            File.WriteAllBytes(path, bytes);
            Assert.Null(StepMeshCache.Read(path, 2, default));
            var repaired = Open(step, 1, out _);
            Assert.Equal(cold.Mesh.Positions, repaired.Mesh!.Positions);
            Assert.NotEqual(bytes, File.ReadAllBytes(path));
            Open(step, 0, out _);
            Open(step + "\n", 1, out _);
            Assert.Equal(3, folder.GetFiles("*.bkmesh").Length);
            Assert.Empty(folder.GetFiles("*.tmp"));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void CombinesVisibleComponentsIntoOneBody()
    {
        var assembly = Sample();
        Assert.Equal(3, assembly.Leaves.Count);
        var b = new ModelBuilder();
        var res = b.BuildAssembly(assembly, _ => true, 0, Quat.Identity, Vec3.Zero, "f1");
        Assert.Single(res.Status);
        Assert.True(res.Status[0].Ok);
        Assert.Equal("f1", res.Status[0].Id);
        Assert.NotNull(res.Bbox);
        Assert.Equal(0, res.Bbox!.Min.X, 6);
        Assert.Equal(110, res.Bbox.Max.X, 6);
        Assert.Equal(18, res.Faces.Count);
        Assert.Equal(36, res.Edges.Count);
        Assert.NotNull(res.Mesh);
        Assert.True(res.Mesh!.Positions.Length > 0);
        Assert.True(res.Mesh.VertexFace.All(f => f >= 0 && f < res.Faces.Count));
        Assert.True(res.Mesh.EdgeIds.All(id => id >= 0 && id < res.Edges.Count));
        H.CloseTo(3000, b.MassProperties()!.Volume, 6);
    }

    [Fact]
    public void ReportsProgressAndPublishesPartialResultsWhileBuilding()
    {
        var assembly = Sample();
        var progress = new List<(int Done, int Total, string Name)>();
        var partials = new List<BuildResult>();
        var res = new ModelBuilder().BuildAssembly(assembly, _ => true, 0, Quat.Identity, Vec3.Zero, "f1",
            (done, total, name) =>
            {
                progress.Add((done, total, name));
                // Let the partial throttle (about a second) elapse before the second component.
                if (done == 2) Thread.Sleep(950);
            },
            p => partials.Add(p));

        Assert.Equal(new[] { (1, 3, "A"), (2, 3, "B"), (3, 3, "C") }, progress);
        Assert.Equal(2, partials.Count);
        Assert.Equal(6, partials[0].Faces.Count);
        Assert.Equal(12, partials[0].Edges.Count);
        Assert.Equal(12, partials[1].Faces.Count);
        Assert.Equal(24, partials[1].Edges.Count);
        foreach (var p in partials)
        {
            Assert.Empty(p.Status);
            Assert.NotNull(p.Mesh);
            Assert.NotNull(p.Bbox);
            Assert.True(p.Mesh!.VertexFace.All(f => f >= 0 && f < p.Faces.Count));
            Assert.True(p.Mesh.EdgeIds.All(id => id >= 0 && id < p.Edges.Count));
            Assert.True(p.Mesh.Indices.All(i => i < p.Mesh.Positions.Length / 3));
        }
        H.CloseTo(10, partials[0].Bbox!.Max.X, 6);
        H.CloseTo(110, partials[1].Bbox!.Max.X, 6);
        Assert.Equal(18, res.Faces.Count);
        Assert.Equal(36, res.Edges.Count);
        H.CloseTo(0, res.Bbox!.Min.X, 6);
        H.CloseTo(110, res.Bbox.Max.X, 6);
    }

    [Fact]
    public void ProgressReportsOnlyVisibleComponents()
    {
        var assembly = Sample();
        var progress = new List<(int Done, int Total, string Name)>();
        var partials = new List<BuildResult>();
        new ModelBuilder().BuildAssembly(assembly, leaf => leaf.Id != "0/2/1", 0, Quat.Identity, Vec3.Zero, "f1",
            (done, total, name) => progress.Add((done, total, name)),
            p => partials.Add(p));
        Assert.Equal(new[] { (1, 2, "A"), (2, 2, "C") }, progress);

        progress.Clear();
        partials.Clear();
        new ModelBuilder().BuildAssembly(assembly, _ => false, 0, Quat.Identity, Vec3.Zero, "f1",
            (done, total, name) => progress.Add((done, total, name)),
            p => partials.Add(p));
        Assert.Empty(progress);
        Assert.Empty(partials);
    }

    [Fact]
    public void HidingComponentsRebuildsFromVisibleLeavesOnly()
    {
        var assembly = Sample();
        var b = new ModelBuilder();
        var all = b.BuildAssembly(assembly, _ => true, 0, Quat.Identity, Vec3.Zero, "f1");
        Assert.Equal(110, all.Bbox!.Max.X, 6);

        var withoutB = b.BuildAssembly(assembly, leaf => leaf.Id != "0/2/1", 0, Quat.Identity, Vec3.Zero, "f1");
        Assert.Equal(0, withoutB.Bbox!.Min.X, 6);
        Assert.Equal(50, withoutB.Bbox.Max.X, 6);
        Assert.Equal(12, withoutB.Faces.Count);
        Assert.Equal(24, withoutB.Edges.Count);
        Assert.True(withoutB.Mesh!.VertexFace.All(f => f >= 0 && f < withoutB.Faces.Count));
        H.CloseTo(2000, b.MassProperties()!.Volume, 6);

        var allAgain = b.BuildAssembly(assembly, _ => true, 0, Quat.Identity, Vec3.Zero, "f1");
        Assert.Equal(110, allAgain.Bbox!.Max.X, 6);
        Assert.Equal(18, allAgain.Faces.Count);
        H.CloseTo(3000, b.MassProperties()!.Volume, 6);

        var none = b.BuildAssembly(assembly, _ => false, 0, Quat.Identity, Vec3.Zero, "f1");
        Assert.Null(none.Mesh);
        Assert.Null(none.Bbox);
        Assert.Empty(none.Faces);
        Assert.Empty(none.Edges);
        Assert.Single(none.Status);
    }

    [Fact]
    public void AppliesRotationAndOffsetToEveryComponent()
    {
        var assembly = new AssemblyModel(Group("0", "Root", Leaf("0/1", "A", Box(0, 0, 0))));
        var q = new Quat(0, 0, Math.Sin(Math.PI / 4), Math.Cos(Math.PI / 4));
        var res = new ModelBuilder().BuildAssembly(assembly, _ => true, 0, q, new Vec3(5, 0, 0), "");
        Assert.Equal(-5, res.Bbox!.Min.X, 5);
        Assert.Equal(5, res.Bbox.Max.X, 5);
        Assert.Equal(0, res.Bbox.Min.Y, 5);
        Assert.Equal(10, res.Bbox.Max.Y, 5);
        Assert.Equal(0, res.Bbox.Min.Z, 5);
        Assert.Equal(10, res.Bbox.Max.Z, 5);
        Assert.Empty(res.Status);
    }

    [Fact]
    public void TransformOrQualityChangeRebuildsTheLeafCache()
    {
        var assembly = new AssemblyModel(Group("0", "Root", Leaf("0/1", "A", Box(0, 0, 0))));
        var b = new ModelBuilder();
        var first = b.BuildAssembly(assembly, _ => true, 0, Quat.Identity, Vec3.Zero, "f1");
        Assert.Equal(0, first.Bbox!.Min.X, 6);

        var shifted = b.BuildAssembly(assembly, _ => true, 0.5, Quat.Identity, new Vec3(20, 0, 0), "f1");
        Assert.Equal(20, shifted.Bbox!.Min.X, 6);
        Assert.Equal(30, shifted.Bbox.Max.X, 6);
        H.CloseTo(1000, b.MassProperties()!.Volume, 6);

        b.Reset();
        var afterReset = b.BuildAssembly(assembly, _ => true, 0, Quat.Identity, Vec3.Zero, "f1");
        Assert.Equal(0, afterReset.Bbox!.Min.X, 6);
    }

    private static string StepFixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "step", name));

    [Fact]
    public void QualityChangeOnlyMeshesTheComponentsAgain()
    {
        var assembly = Sample();
        var b = new ModelBuilder();
        var coarse = b.BuildAssembly(assembly, _ => true, 0, Quat.Identity, Vec3.Zero, "f1");
        var before = b.CurrentShapes().Faces[0].Desc;
        var fine = b.BuildAssembly(assembly, _ => true, 1, Quat.Identity, Vec3.Zero, "f1");
        var after = b.CurrentShapes().Faces[0].Desc;
        Assert.Same(before, after);
        Assert.Equal(18, fine.Faces.Count);
        Assert.Equal(36, fine.Edges.Count);
        Assert.True(fine.Mesh!.ChordTolerance < coarse.Mesh!.ChordTolerance);
        Assert.True(fine.Mesh.VertexFace.All(f => f >= 0 && f < fine.Faces.Count));
        Assert.True(fine.Mesh.EdgeIds.All(id => id >= 0 && id < fine.Edges.Count));
    }

    [Fact]
    public void ComponentOfTheAssemblyBuildOpensAsAStandAlonePart()
    {
        var assembly = Sample();
        var b = new ModelBuilder();
        b.BuildAssembly(assembly, _ => true, 1, Quat.Identity, Vec3.Zero, "f1");
        var leaf = assembly.Leaves.Single(l => l.Name == "B");
        var assmFace = b.CurrentShapes().Faces[0].Desc;
        var feature = new ImportFeature { Id = "imp", Name = "Import", Format = "step", Blob = "b1", FileName = "B.step" };
        // The blob is not a STEP file: the component must come from the assembly build, not the file.
        var req = new BuildRequest
        {
            Features = new List<Feature> { feature },
            Blobs = new Dictionary<string, string> { ["b1"] = "not a step" },
            Quality = 1,
        };
        var part = b.BuildComponent(assembly, leaf.Id, Quat.Identity, Vec3.Zero, req);
        Assert.NotNull(part);
        Assert.Equal(6, part!.Faces.Count);
        Assert.Equal(Enumerable.Range(0, 6).Select(k => $"imp:i{k}"), part.Faces.Select(f => f.Name));
        Assert.All(part.Faces, f => Assert.Equal("imp", f.Feature));
        Assert.Equal(12, part.Edges.Count);
        Assert.All(part.Edges, e => Assert.DoesNotContain(":0/2/1:", e.Name));
        Assert.All(part.Edges, e => Assert.All(e.Name.Split('|'), n => n.Split('#')[0].StartsWith("imp:i")));
        Assert.True(part.Mesh!.VertexFace.All(f => f >= 0 && f < part.Faces.Count));
        Assert.True(part.Mesh.EdgeIds.All(id => id >= 0 && id < part.Edges.Count));
        Assert.Equal(100, part.Bbox!.Min.X, 6);
        Assert.Equal(110, part.Bbox.Max.X, 6);
        H.CloseTo(1000, b.MassProperties()!.Volume, 6);

        // Rebuilding the part from its document takes the same step: the file is never read
        // and the mesh built for the assembly is reused.
        var again = b.Build(req);
        Assert.Same(part.Mesh, again.Mesh);
        Assert.Equal(part.Faces.Select(f => f.Name), again.Faces.Select(f => f.Name));
        Assert.Equal(part.Edges.Select(e => e.Name), again.Edges.Select(e => e.Name));
        H.CloseTo(1000, b.MassProperties()!.Volume, 6);

        // Another quality meshes the same named part again.
        var fine = b.Build(new BuildRequest { Features = req.Features, Blobs = req.Blobs, Quality = ModelBuilder.MaxQuality });
        Assert.NotSame(part.Mesh, fine.Mesh);
        Assert.Equal(part.Faces.Select(f => f.Name), fine.Faces.Select(f => f.Name));
        Assert.Equal(part.Edges.Select(e => e.Name), fine.Edges.Select(e => e.Name));
        Assert.True(fine.Mesh!.ChordTolerance < part.Mesh.ChordTolerance);

        // Opening a component does not touch the assembly build: back at its quality, the
        // assembly still has its named components.
        var back = b.BuildAssembly(assembly, _ => true, 1, Quat.Identity, Vec3.Zero, "f1");
        Assert.Equal(18, back.Faces.Count);
        Assert.Same(assmFace, b.CurrentShapes().Faces[0].Desc);
    }

    [Fact]
    public void ComponentReuseNeedsTheComponentBuiltAtTheSamePlacement()
    {
        var assembly = Sample();
        var b = new ModelBuilder();
        var feature = new ImportFeature { Id = "imp", Name = "Import", Format = "step", Blob = "b1", FileName = "A.step" };
        var req = new BuildRequest
        {
            Features = new List<Feature> { feature },
            Blobs = new Dictionary<string, string> { ["b1"] = "not a step" },
            Quality = 0,
        };
        Assert.Null(b.BuildComponent(assembly, "0/1", Quat.Identity, Vec3.Zero, req));

        b.BuildAssembly(assembly, leaf => leaf.Id != "0/2/1", 0, Quat.Identity, Vec3.Zero, "f1");
        Assert.Null(b.BuildComponent(assembly, "0/2/1", Quat.Identity, Vec3.Zero, req));
        var q = new Quat(0, 0, Math.Sin(Math.PI / 4), Math.Cos(Math.PI / 4));
        Assert.Null(b.BuildComponent(assembly, "0/1", q, Vec3.Zero, req));
        Assert.Null(b.BuildComponent(assembly, "0/1", Quat.Identity, new Vec3(1, 0, 0), req));
        Assert.NotNull(b.BuildComponent(assembly, "0/1", Quat.Identity, Vec3.Zero, req));

        b.Reset();
        Assert.Null(b.BuildComponent(assembly, "0/1", Quat.Identity, Vec3.Zero, req));
    }

    [Fact]
    public void ComponentOpenedInItsOwnWindowTakesOverTheAssemblyBuild()
    {
        var assembly = Sample();
        var b = new ModelBuilder();
        b.BuildAssembly(assembly, _ => true, 1, Quat.Identity, Vec3.Zero, "f1");
        var leaf = assembly.Leaves.Single(l => l.Name == "B");
        var feature = new ImportFeature { Id = "imp", Name = "Import", Format = "step", Blob = "b1", FileName = "B.step" };
        var req = new BuildRequest
        {
            Features = new List<Feature> { feature },
            Blobs = new Dictionary<string, string> { ["b1"] = "not a step" },
            Quality = 1,
        };

        // A part window has its own builder: it must be told whose assembly build to take over.
        var partBuilder = new ModelBuilder();
        Assert.Null(partBuilder.BuildComponent(assembly, leaf.Id, Quat.Identity, Vec3.Zero, req));
        Assert.False(partBuilder.AdoptComponent(new ModelBuilder(), assembly, leaf.Id, Quat.Identity, Vec3.Zero));
        var q = new Quat(0, 0, Math.Sin(Math.PI / 4), Math.Cos(Math.PI / 4));
        Assert.False(partBuilder.AdoptComponent(b, assembly, leaf.Id, q, Vec3.Zero));
        Assert.False(partBuilder.AdoptComponent(b, Sample(), leaf.Id, Quat.Identity, Vec3.Zero));
        Assert.False(partBuilder.AdoptComponent(b, assembly, "0/9", Quat.Identity, Vec3.Zero));
        Assert.Null(partBuilder.BuildComponent(assembly, leaf.Id, Quat.Identity, Vec3.Zero, req));

        Assert.True(partBuilder.AdoptComponent(b, assembly, leaf.Id, Quat.Identity, Vec3.Zero));
        var part = partBuilder.BuildComponent(assembly, leaf.Id, Quat.Identity, Vec3.Zero, req);
        Assert.NotNull(part);
        Assert.Equal(6, part!.Faces.Count);
        Assert.Equal(12, part.Edges.Count);
        Assert.Equal(100, part.Bbox!.Min.X, 6);
        Assert.Equal(110, part.Bbox.Max.X, 6);
        H.CloseTo(1000, partBuilder.MassProperties()!.Volume, 6);

        // The part's later builds reuse its mesh without touching the assembly builder.
        var again = partBuilder.Build(req);
        Assert.Same(part.Mesh, again.Mesh);
        H.CloseTo(1000, partBuilder.MassProperties()!.Volume, 6);

        var back = b.BuildAssembly(assembly, _ => true, 1, Quat.Identity, Vec3.Zero, "f1");
        Assert.Equal(18, back.Faces.Count);
        Assert.Equal(36, back.Edges.Count);
        H.CloseTo(3000, b.MassProperties()!.Volume, 6);

        // A second part window can take over the same assembly build again.
        var otherBuilder = new ModelBuilder();
        var otherLeaf = assembly.Leaves.Single(l => l.Name == "C");
        Assert.True(otherBuilder.AdoptComponent(b, assembly, otherLeaf.Id, Quat.Identity, Vec3.Zero));
        var otherFeature = new ImportFeature { Id = "imp", Name = "Import", Format = "step", Blob = "b2", FileName = "C.step" };
        var otherReq = new BuildRequest
        {
            Features = new List<Feature> { otherFeature },
            Blobs = new Dictionary<string, string> { ["b2"] = "not a step" },
            Quality = 1,
        };
        var other = otherBuilder.BuildComponent(assembly, otherLeaf.Id, Quat.Identity, Vec3.Zero, otherReq);
        Assert.NotNull(other);
        Assert.Equal(6, other!.Faces.Count);
        Assert.Equal(40, other.Bbox!.Min.X, 6);
        Assert.Equal(50, other.Bbox.Max.X, 6);
        H.CloseTo(1000, otherBuilder.MassProperties()!.Volume, 6);
    }

    [Fact]
    public void SubAssemblyPlacedShapeCoversItsLeaves()
    {
        var assembly = Sample();
        var root = assembly.Root;
        var sub = root.Children.Single(n => n.Name == "Sub");
        Assert.True(root.HasAnyGeometry);
        Assert.True(sub.HasAnyGeometry);
        var shape = sub.PlacedShape();
        Assert.NotNull(shape);
        var box = Occ.Bbox(shape!)!.Value;
        H.CloseTo(40, box.Min.X, 6);
        H.CloseTo(110, box.Max.X, 6);
        H.CloseTo(0, box.Min.Y, 6);
        H.CloseTo(10, box.Max.Y, 6);
        H.CloseTo(0, box.Min.Z, 6);
        H.CloseTo(10, box.Max.Z, 6);
        Assert.Equal(12, Occ.SubShapes(shape!, TopoKind.face).Count);

        var leaf = root.Children.Single(n => n.Name == "A");
        Assert.Same(leaf.WorldShape, leaf.PlacedShape());
        var empty = Group("0/9", "Empty");
        Assert.False(empty.HasAnyGeometry);
        Assert.Null(empty.PlacedShape());
    }

    [Fact]
    public void SubAssemblyOfTheAssemblyBuildOpensAsAStandAlonePart()
    {
        var assembly = Sample();
        var b = new ModelBuilder();
        b.BuildAssembly(assembly, _ => true, 1, Quat.Identity, Vec3.Zero, "f1");
        var sub = assembly.Root.Children.Single(n => n.Name == "Sub");
        var leafIds = sub.LeafNodes().Where(l => l.HasGeometry).Select(l => l.Id).ToList();
        Assert.Equal(new[] { "0/2/1", "0/2/2" }, leafIds);
        var feature = new ImportFeature { Id = "imp", Name = "Import", Format = "step", Blob = "b1", FileName = "Sub.step" };
        // The blob is not a STEP file: the sub-assembly must come from the assembly build, not the file.
        var req = new BuildRequest
        {
            Features = new List<Feature> { feature },
            Blobs = new Dictionary<string, string> { ["b1"] = "not a step" },
            Quality = 1,
        };

        // A part window has its own builder: it adopts every leaf of the sub-assembly at once.
        var partBuilder = new ModelBuilder();
        Assert.False(partBuilder.AdoptComponent(b, assembly, new[] { "0/2/1", "0/9" }, Quat.Identity, Vec3.Zero));
        Assert.Null(partBuilder.BuildComponent(assembly, leafIds, Quat.Identity, Vec3.Zero, req));
        Assert.True(partBuilder.AdoptComponent(b, assembly, leafIds, Quat.Identity, Vec3.Zero));
        var part = partBuilder.BuildComponent(assembly, leafIds, Quat.Identity, Vec3.Zero, req);
        Assert.NotNull(part);
        Assert.Equal(12, part!.Faces.Count);
        Assert.Equal(Enumerable.Range(0, 12).Select(k => $"imp:i{k}"), part.Faces.Select(f => f.Name));
        Assert.All(part.Faces, f => Assert.Equal("imp", f.Feature));
        Assert.Equal(24, part.Edges.Count);
        Assert.All(part.Edges, e => Assert.DoesNotContain(":0/2/1:", e.Name));
        Assert.All(part.Edges, e => Assert.DoesNotContain(":0/2/2:", e.Name));
        Assert.All(part.Edges, e => Assert.All(e.Name.Split('|'), n => n.Split('#')[0].StartsWith("imp:i")));
        Assert.All(part.Edges, e => Assert.All(e.Faces, f => Assert.InRange(f, 0, part.Faces.Count - 1)));
        Assert.True(part.Mesh!.VertexFace.All(f => f >= 0 && f < part.Faces.Count));
        Assert.True(part.Mesh.EdgeIds.All(id => id >= 0 && id < part.Edges.Count));
        Assert.True(part.Mesh.Indices.All(i => i < part.Mesh.Positions.Length / 3));
        Assert.Equal(40, part.Bbox!.Min.X, 6);
        Assert.Equal(110, part.Bbox.Max.X, 6);
        Assert.Equal(0, part.Bbox.Min.Y, 6);
        Assert.Equal(10, part.Bbox.Max.Y, 6);
        H.CloseTo(2000, partBuilder.MassProperties()!.Volume, 6);

        // Rebuilding the part from its document takes the same step and keeps the combined mesh.
        var again = partBuilder.Build(req);
        Assert.Same(part.Mesh, again.Mesh);
        Assert.Equal(part.Faces.Select(f => f.Name), again.Faces.Select(f => f.Name));
        Assert.Equal(part.Edges.Select(e => e.Name), again.Edges.Select(e => e.Name));
        H.CloseTo(2000, partBuilder.MassProperties()!.Volume, 6);

        // Another quality meshes the same named faces again.
        var fine = partBuilder.Build(new BuildRequest { Features = req.Features, Blobs = req.Blobs, Quality = ModelBuilder.MaxQuality });
        Assert.NotSame(part.Mesh, fine.Mesh);
        Assert.Equal(part.Faces.Select(f => f.Name), fine.Faces.Select(f => f.Name));
        Assert.Equal(part.Edges.Select(e => e.Name), fine.Edges.Select(e => e.Name));
        Assert.True(fine.Mesh!.VertexFace.All(f => f >= 0 && f < fine.Faces.Count));
        Assert.True(fine.Mesh.EdgeIds.All(id => id >= 0 && id < fine.Edges.Count));
        H.CloseTo(2000, partBuilder.MassProperties()!.Volume, 6);

        // A leaf that was never built (hidden in the assembly) blocks the adoption of the whole set.
        var partial = new ModelBuilder();
        partial.BuildAssembly(assembly, leaf => leaf.Id != "0/2/1", 1, Quat.Identity, Vec3.Zero, "f1");
        var fresh = new ModelBuilder();
        Assert.False(fresh.AdoptComponent(partial, assembly, leafIds, Quat.Identity, Vec3.Zero));
        Assert.Null(fresh.BuildComponent(assembly, leafIds, Quat.Identity, Vec3.Zero, req));

        // The STEP file OpenComponentAsync writes for the sub-assembly is a valid fallback document.
        var subShape = sub.PlacedShape()!;
        var step = Encoding.UTF8.GetString(Occ.WriteStepShape(subShape, "Sub"));
        var fromFile = new ModelBuilder();
        var built = fromFile.Build(new BuildRequest
        {
            Features = new List<Feature> { feature },
            Blobs = new Dictionary<string, string> { ["b1"] = step },
            Quality = 0,
        });
        Assert.True(built.Status[0].Ok, built.Status[0].Error);
        H.CloseTo(2000, fromFile.MassProperties()!.Volume, 6);
        Assert.Equal(40, built.Bbox!.Min.X, 6);
        Assert.Equal(110, built.Bbox.Max.X, 6);
    }

    [Fact]
    public void ReadsTheProductStructureOfAStepAssembly()
    {
        var step = StepFixture("assembly-two-pins.stp");
        Assert.True(AssemblyModel.MayContainAssembly(step));
        var model = AssemblyModel.Read(step);
        Assert.NotNull(model);
        Assert.True(model!.IsAssembly);
        Assert.Equal("TopAssembly", model.RootName);
        Assert.Equal(2, model.Root.Children.Count);

        var plate = model.Root.Children.Single(n => !n.IsAssembly);
        Assert.Equal("Plate", plate.Name);
        var block = model.Root.Children.Single(n => n.IsAssembly);
        Assert.Equal("PinBlock", block.Name);
        Assert.Equal(2, block.Children.Count);
        Assert.All(block.Children, n => Assert.False(n.IsAssembly));
        Assert.All(block.Children, n => Assert.Equal("Pin", n.Name));
        Assert.Equal(model.Root, plate.Parent);
        Assert.All(block.Children, n => Assert.Same(block, n.Parent));
        Assert.Equal(3, model.Leaves.Count);

        var plateBox = Occ.Bbox(plate.WorldShape!)!.Value;
        H.CloseTo(0, plateBox.Min.X, 6);
        H.CloseTo(20, plateBox.Max.X, 6);
        H.CloseTo(0, plateBox.Min.Y, 6);
        H.CloseTo(10, plateBox.Max.Y, 6);
        H.CloseTo(5, plateBox.Max.Z, 6);

        var pins = block.Children.OrderBy(n => Occ.Bbox(n.WorldShape!)!.Value.Min.X).ToList();
        var low = Occ.Bbox(pins[0].WorldShape!)!.Value;
        H.CloseTo(10, low.Min.X, 6);
        H.CloseTo(14, low.Max.X, 6);
        H.CloseTo(30, low.Min.Y, 6);
        H.CloseTo(34, low.Max.Y, 6);
        H.CloseTo(8, low.Max.Z, 6);
        var high = Occ.Bbox(pins[1].WorldShape!)!.Value;
        H.CloseTo(40, high.Min.X, 6);
        H.CloseTo(44, high.Max.X, 6);
        H.CloseTo(30, high.Min.Y, 6);
        H.CloseTo(34, high.Max.Y, 6);

        var local = Occ.Bbox(pins[0].LocalShape!)!.Value;
        H.CloseTo(0, local.Min.X, 6);
        H.CloseTo(4, local.Max.X, 6);
        H.CloseTo(0, local.Min.Y, 6);
        H.CloseTo(0, local.Min.Z, 6);
    }

    [Fact]
    public void StepReadsReportProgressFromZeroToOne()
    {
        var assembly = new List<double>();
        Assert.NotNull(AssemblyModel.Read(StepFixture("assembly-two-pins.stp"), progress: assembly.Add));
        Assert.NotEmpty(assembly);
        Assert.Equal(0, assembly[0]);
        Assert.Equal(1, assembly[^1]);
        for (var i = 1; i < assembly.Count; i++) Assert.True(assembly[i] > assembly[i - 1]);

        var step = Encoding.UTF8.GetString(Occ.WriteStepShape(Box(1, 2, 3, 4), "ProgressBox"));
        var part = new List<double>();
        Assert.Null(ModelBuilder.CheckStep(step, null, part.Add));
        Assert.NotEmpty(part);
        Assert.Equal(1, part[^1]);
        for (var i = 1; i < part.Count; i++) Assert.True(part[i] > part[i - 1]);
    }

    [Fact]
    public void BuildsAndFiltersAParsedStepAssembly()
    {
        var model = AssemblyModel.Read(StepFixture("assembly-two-pins.stp"))!;
        var b = new ModelBuilder();
        var all = b.BuildAssembly(model, _ => true, 0, Quat.Identity, Vec3.Zero, "imp");
        Assert.Equal(18, all.Faces.Count);
        Assert.Equal(36, all.Edges.Count);
        var box = all.Bbox!;
        H.CloseTo(0, box.Min.X, 6);
        H.CloseTo(44, box.Max.X, 6);
        H.CloseTo(0, box.Min.Y, 6);
        H.CloseTo(34, box.Max.Y, 6);
        H.CloseTo(0, box.Min.Z, 6);
        H.CloseTo(8, box.Max.Z, 6);
        H.CloseTo(1256, b.MassProperties()!.Volume, 6);
        Assert.True(all.Mesh!.VertexFace.All(f => f >= 0 && f < all.Faces.Count));

        var hideLast = model.Leaves.OrderBy(l => Occ.Bbox(l.WorldShape!)!.Value.Min.X).Last();
        var partial = b.BuildAssembly(model, leaf => leaf != hideLast, 0, Quat.Identity, Vec3.Zero, "imp");
        Assert.Equal(12, partial.Faces.Count);
        H.CloseTo(20, partial.Bbox!.Max.X, 6);
        H.CloseTo(34, partial.Bbox.Max.Y, 6);
        H.CloseTo(1128, b.MassProperties()!.Volume, 6);

        var rotated = b.BuildAssembly(model, _ => true, 0, new Quat(1, 0, 0, 0), new Vec3(0, 0, 50), "imp");
        H.CloseTo(42, rotated.Bbox!.Min.Z, 6);
        H.CloseTo(50, rotated.Bbox.Max.Z, 6);
        H.CloseTo(-34, rotated.Bbox.Min.Y, 6);
        H.CloseTo(0, rotated.Bbox.Max.Y, 6);
        H.CloseTo(0, rotated.Bbox.Min.X, 6);
        H.CloseTo(44, rotated.Bbox.Max.X, 6);
        H.CloseTo(1256, b.MassProperties()!.Volume, 6);
    }

    [Fact]
    public void LeafFaceColorsBecomeFaceColorsInOrder()
    {
        static AssemblyNode LeafWithColors(byte[]? colors) => new()
        {
            Id = "0/1", Name = "A", IsAssembly = false, WorldShape = Box(0, 0, 0), LocalShape = Box(0, 0, 0),
            HasGeometry = true, FaceColors = colors,
        };
        // Six box faces in local order: the first red, the fourth green, the rest alpha 0 (no colour).
        var colors = new byte[]
        {
            255, 0, 0, 255, 0, 0, 0, 0, 0, 0, 0, 0,
            0, 255, 0, 255, 0, 0, 0, 0, 0, 0, 0, 0,
        };
        var assembly = new AssemblyModel(Group("0", "Root", LeafWithColors(colors)));
        var res = new ModelBuilder().BuildAssembly(assembly, _ => true, 0, Quat.Identity, Vec3.Zero, "f1");
        Assert.Equal(6, res.Faces.Count);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, res.Faces[0].Color);
        Assert.Null(res.Faces[1].Color);
        Assert.Null(res.Faces[2].Color);
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, res.Faces[3].Color);
        Assert.Null(res.Faces[4].Color);
        Assert.Null(res.Faces[5].Color);

        var plain = new AssemblyModel(Group("0", "Root", LeafWithColors(null)));
        var none = new ModelBuilder().BuildAssembly(plain, _ => true, 0, Quat.Identity, Vec3.Zero, "f1");
        Assert.All(none.Faces, f => Assert.Null(f.Color));
    }

    [Fact]
    public void SinglePartStepIsNotAnAssembly()
    {
        var step = Encoding.UTF8.GetString(Occ.WriteStepShape(Box(0, 0, 0), "SingleBox"));
        Assert.False(AssemblyModel.MayContainAssembly(step));
        Assert.Null(AssemblyModel.Read(step));
        Assert.Null(AssemblyModel.Read(""));
    }
}
