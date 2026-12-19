using System.Reflection;
using System.Text;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using OCC.Core.BRepPrimAPI;
using OCC.Core.gp;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.ThreeD.Tests;

public class Step2Tests
{
    private static Sh Box(double x, double y, double z, double size = 10) =>
        new BRepPrimAPI_MakeBox(new gp_Pnt(x, y, z), size, size, size).Shape();

    private static string BoxStep(string name = "Step2Box") =>
        Encoding.UTF8.GetString(Occ.WriteStepShape(Box(0, 0, 0, 10), name));

    private static string FixturePath(string name) =>
        Path.Combine(AppContext.BaseDirectory, "fixtures", "step", name);

    private static ImportFeature Import(string blob = "b1", string? sourcePath = null) => new()
    {
        Id = "f1", Name = "Import1", Format = "step", Blob = blob, FileName = "x.step", SourcePath = sourcePath,
    };

    [Fact]
    public void CanceledReadsAndBuildsThrowOperationCanceled()
    {
        var step = BoxStep();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => ModelBuilder.CheckStep(step, null, null, cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => ModelBuilder.CheckStepShape(step, null, null, cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => ModelBuilder.ReadStepCached(step, null, null, cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => ModelBuilder.CheckStep(null, FixturePath("assembly-two-pins.stp"), null, cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            var req = new BuildRequest { Features = new List<Feature> { Import() }, Blobs = new() { ["b1"] = step }, Quality = 0 };
            new ModelBuilder().Build(req, cts.Token);
        });
        Assert.ThrowsAny<OperationCanceledException>(() => AssemblyModel.Read(FixturePath("assembly-two-pins.stp"), null, null, cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            var assembly = AssemblyModel.Read(FixturePath("assembly-two-pins.stp"))!;
            new ModelBuilder().BuildAssembly(assembly, _ => true, 0, Quat.Identity, Vec3.Zero, "imp", cancel: cts.Token);
        });
    }

    [Fact]
    public void CancelingFromProgressStopsATransfer()
    {
        var fixture = FixturePath("assembly-two-pins.stp");
        using var cts = new CancellationTokenSource();
        var calls = 0;
        Assert.ThrowsAny<OperationCanceledException>(() =>
            AssemblyModel.Read(null, fixture, f =>
            {
                calls++;
                if (f >= 0 && calls >= 1) cts.Cancel();
            }, cts.Token));
        Assert.True(calls >= 1);
    }

    [Fact]
    public void StagedProgressCoversParsingAndTransfer()
    {
        var step = BoxStep();
        var events = new List<(ReadStage Stage, double Fraction)>();
        var shape = ModelBuilder.CheckStepShape(step, null, null, default, (stage, f) =>
        {
            lock (events) events.Add((stage, f));
        });
        Assert.False(shape.IsNull());
        var parsing = events.Where(e => e.Stage == ReadStage.Parsing).ToList();
        var transferring = events.Where(e => e.Stage == ReadStage.Transferring).ToList();
        Assert.NotEmpty(parsing);
        Assert.NotEmpty(transferring);
        Assert.Equal(1, parsing[^1].Fraction);
        Assert.Equal(1, transferring[^1].Fraction);
        for (var i = 1; i < parsing.Count; i++) Assert.True(parsing[i].Fraction >= parsing[i - 1].Fraction);
        for (var i = 1; i < transferring.Count; i++) Assert.True(transferring[i].Fraction >= transferring[i - 1].Fraction);
    }

    [Fact]
    public void SourceBackedStepBuildsAndReportsMissingSource()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bk3d_step2_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "source.step");
            File.WriteAllText(path, BoxStep("SourceBackedBox"), new UTF8Encoding(false));
            var events = new List<(ReadStage Stage, double Fraction)>();
            var shape = ModelBuilder.CheckStepShape(null, path, null, default, (stage, f) =>
            {
                lock (events) events.Add((stage, f));
            });
            Assert.False(shape.IsNull());
            Assert.Contains(events, e => e.Stage == ReadStage.Parsing);
            Assert.Contains(events, e => e.Stage == ReadStage.Transferring);

            var doc = Document.NewDocument("SourceBacked", UnitSystem.MMGS);
            doc.Features.Add(Import(sourcePath: path));
            var builder = new ModelBuilder();
            var res = builder.Build(new BuildRequest { Features = doc.Features, Blobs = new(), Quality = 0 });
            Assert.Single(res.Status);
            Assert.True(res.Status[0].Ok, res.Status[0].Error);
            Assert.Equal(6, res.Faces.Count);
            Assert.NotNull(res.Bbox);
            H.CloseTo(10, res.Bbox!.Max.X, 6);
            H.CloseTo(10, res.Bbox.Max.Z, 6);

            File.Delete(path);
            var missing = new ModelBuilder().Build(new BuildRequest { Features = doc.Features, Blobs = new(), Quality = 0 });
            Assert.Single(missing.Status);
            Assert.False(missing.Status[0].Ok);
            Assert.Contains("source STEP", missing.Status[0].Error ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.Empty(missing.Faces);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void PreparedShapeIsUsedWithoutSourceOrBlob()
    {
        var step = BoxStep("PreparedBox");
        var shape = ModelBuilder.CheckStepShape(step);
        var req = new BuildRequest
        {
            Features = new List<Feature> { Import() },
            Blobs = new(),
            Prepared = new() { ["b1"] = shape },
            Quality = 0,
        };
        var res = new ModelBuilder().Build(req);
        Assert.Single(res.Status);
        Assert.True(res.Status[0].Ok, res.Status[0].Error);
        Assert.Equal(6, res.Faces.Count);
        Assert.NotNull(res.Bbox);
        H.CloseTo(10, res.Bbox!.Max.X, 6);
    }

    [Fact]
    public void AssemblyReadsDirectlyFromSourcePath()
    {
        var fixture = FixturePath("assembly-two-pins.stp");
        Assert.True(AssemblyModel.MayContainAssemblyFile(fixture));
        var events = new List<ReadStage>();
        var assembly = AssemblyModel.Read(null, fixture, null, default, (stage, _) =>
        {
            lock (events) events.Add(stage);
        });
        Assert.NotNull(assembly);
        Assert.NotEmpty(assembly!.Leaves);
        Assert.Contains(ReadStage.Parsing, events);
        Assert.Contains(ReadStage.Transferring, events);

        var dir = Path.Combine(Path.GetTempPath(), "bk3d_step2_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "box.step");
            File.WriteAllText(path, BoxStep(), new UTF8Encoding(false));
            Assert.False(AssemblyModel.MayContainAssemblyFile(path));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void StepCacheCapsEntrySizeAndRetainsSmallShapes()
    {
        var flags = BindingFlags.Static | BindingFlags.NonPublic;
        var cacheField = typeof(ModelBuilder).GetField("StepCache", flags)!;
        var cache = (System.Collections.IDictionary)cacheField.GetValue(null)!;
        var keyMethod = typeof(ModelBuilder).GetMethod("StepCacheKey", flags)!;
        string KeyOf(string text) => (string)keyMethod.Invoke(null, new object?[] { text, null })!;

        var small = BoxStep("CacheSmall" + Guid.NewGuid().ToString("N"));
        var smallKey = KeyOf(small);
        ModelBuilder.CheckStep(small);
        Assert.True(cache.Contains(smallKey));

        var at = small.IndexOf("DATA;", StringComparison.Ordinal);
        var padded = small[..at] + new string(' ', 8_200_000) + small[at..];
        var bigKey = KeyOf(padded);
        Assert.Null(ModelBuilder.CheckStep(padded));
        Assert.False(cache.Contains(bigKey));
    }

    [Fact]
    public void SourcePathSurvivesDocumentSerialization()
    {
        var doc = Document.NewDocument("S", UnitSystem.MMGS);
        doc.Blobs["b1"] = BoxStep();
        doc.Features.Add(Import(sourcePath: @"C:\models\source.step"));
        var back = Document.ParsePart(Document.SerializePart(doc));
        var imp = Assert.IsType<ImportFeature>(Assert.Single(back.Features));
        Assert.Equal(@"C:\models\source.step", imp.SourcePath);
        Assert.True(back.Blobs.ContainsKey("b1"));
    }
}
