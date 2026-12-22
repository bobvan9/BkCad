using System.Collections;
using System.Reflection;
using System.Text;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using OCC.Core.BRepPrimAPI;
using OCC.Core.gp;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.ThreeD.Tests;

public class CloseReleaseTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static Sh Box(double size = 10) => new BRepPrimAPI_MakeBox(new gp_Pnt(0, 0, 0), size, size, size).Shape();

    private static string BoxStep(string name) => Encoding.UTF8.GetString(Occ.WriteStepShape(Box(), name));

    private static ImportFeature Import(string blob = "b1", string? sourcePath = null, string format = "step") => new()
    {
        Id = "f1", Name = "Import1", Format = format, Blob = blob, FileName = "x.step", SourcePath = sourcePath,
    };

    private static object? Field(object target, string name) =>
        target.GetType().GetField(name, Flags)!.GetValue(target);

    private static void WaitUntil(Func<bool> condition, string message)
    {
        var end = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= end) throw new TimeoutException(message);
            Thread.Sleep(10);
        }
    }

    [Fact]
    public void ResetDropsBuildStateAndShapeCaches()
    {
        var step = BoxStep("Reset" + Guid.NewGuid().ToString("N"));
        var builder = new ModelBuilder();
        var res = builder.Build(new BuildRequest
        {
            Features = new List<Feature> { Import() },
            Blobs = new Dictionary<string, string> { ["b1"] = step },
            Quality = 0,
        });
        Assert.True(res.Status[0].Ok, res.Status[0].Error);
        Assert.NotNull(builder.Current.Body);
        Assert.NotEmpty(builder.Current.Faces);
        Assert.True(builder.ImportCacheSize > 0);
        Assert.NotEmpty((ICollection)Field(builder, "steps")!);

        builder.Reset();

        Assert.Null(builder.Current.Body);
        Assert.Empty(builder.Current.Faces);
        Assert.Null(builder.Current.Edges);
        Assert.Null(builder.Current.MeshBody);
        Assert.Equal(0, builder.ImportCacheSize);
        Assert.Empty((ICollection)Field(builder, "steps")!);
        Assert.Empty((IDictionary)Field(builder, "boxes")!);
        Assert.Empty((IDictionary)Field(builder, "volumes")!);
        Assert.Empty((IDictionary)Field(builder, "meshImports")!);
        Assert.Empty((IDictionary)Field(builder, "importVersions")!);
        Assert.Equal(0, (int)Field(builder, "importSerial")!);
        Assert.Null(Field(builder, "meshKey"));
        Assert.Null(Field(builder, "meshCache"));
        Assert.Null(Field(builder, "warning"));
    }

    [Fact]
    public void ReleaseReadCacheForgetsClosedDocumentImports()
    {
        var stepCache = (IDictionary)typeof(ModelBuilder).GetField("StepCache", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        var stepOrder = (IEnumerable<string>)typeof(ModelBuilder).GetField("StepOrder", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        var brepCache = (IDictionary)typeof(ModelBuilder).GetField("BrepCache", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        var stepKey = typeof(ModelBuilder).GetMethod("StepCacheKey", BindingFlags.Static | BindingFlags.NonPublic)!;
        string KeyOf(string? text, string? path) => (string)stepKey.Invoke(null, new object?[] { text, path })!;

        var text = BoxStep("ReleaseEmbedded" + Guid.NewGuid().ToString("N"));
        var textKey = KeyOf(text, null);
        Assert.Null(ModelBuilder.CheckStep(text));
        Assert.True(stepCache.Contains(textKey));
        var embedded = Document.NewDocument("Embedded", UnitSystem.MMGS);
        embedded.Blobs["b1"] = text;
        embedded.Features.Add(Import());
        ModelBuilder.ReleaseReadCache(embedded);
        WaitUntil(() => !stepCache.Contains(textKey), "embedded STEP cache entry was not released");
        Assert.DoesNotContain(textKey, stepOrder);

        var dir = Path.Combine(Path.GetTempPath(), "bk3d_release_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "source.step");
            File.WriteAllText(path, BoxStep("ReleaseSource" + Guid.NewGuid().ToString("N")), new UTF8Encoding(false));
            var sourceKey = KeyOf(null, path);
            Assert.Null(ModelBuilder.CheckStep(null, path));
            Assert.True(stepCache.Contains(sourceKey));
            var source = Document.NewDocument("Source", UnitSystem.MMGS);
            source.Features.Add(Import(blob: "", sourcePath: path));
            ModelBuilder.ReleaseReadCache(source);
            WaitUntil(() => !stepCache.Contains(sourceKey), "source STEP cache entry was not released");
            Assert.DoesNotContain(sourceKey, stepOrder);

            var brep = Occ.WriteBrep(Box(12));
            Assert.Null(ModelBuilder.CheckBrep(brep));
            var brepKey = ModelBuilder.HashString(brep) + ":" + brep.Length;
            Assert.True(brepCache.Contains(brepKey));
            var stored = Document.NewDocument("Brep", UnitSystem.MMGS);
            stored.Blobs["b1"] = brep;
            stored.Features.Add(Import(format: "brep"));
            ModelBuilder.ReleaseReadCache(stored);
            WaitUntil(() => !brepCache.Contains(brepKey), "BREP cache entry was not released");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
