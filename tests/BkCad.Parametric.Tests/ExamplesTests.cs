// Ported from reference/everything/src/parametric/tests/examples.test.ts (AGPL-3.0-only).

using BkCad.Parametric.App;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;

namespace BkCad.Parametric.Tests;

public class ExamplesTests
{
    public static IEnumerable<object[]> ExampleNames() => Examples.EXAMPLES.Select(e => new object[] { e.Name });

    [Theory]
    [MemberData(nameof(ExampleNames))]
    public void ExampleRebuildsWithoutErrors(string name)
    {
        var example = Examples.EXAMPLES.First(e => e.Name == name);
        var original = example.Make();
        var doc = Document.ParseDocument(Document.SerializeDocument(original));
        Assert.Equal(Document.SerializeDocument(original), Document.SerializeDocument(doc));
        foreach (var f in doc.Features)
        {
            if (f is not SketchFeature sk) continue;
            var res = Solver.SolveSketch(sk.Entities, sk.Constraints, new SolveOptions { ValueOf = d => d.Value?.Number ?? double.NaN });
            Assert.True(res.Converged, $"{sk.Name} solves");
            Assert.NotEqual(SketchStatus.over, res.Status);
        }
        var b = new ModelBuilder();
        var r = b.Build(new BuildRequest { Features = doc.Features.ToList(), UpTo = doc.Features.Count, Blobs = new(), Quality = 0 });
        Assert.Empty(r.Status.Where(s => !s.Ok));
        Assert.True(b.MassProperties()!.Volume > 0);
    }
}
