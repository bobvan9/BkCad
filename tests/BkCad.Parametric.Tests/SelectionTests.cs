// Ported from reference/everything/src/parametric/tests/selection.test.ts (AGPL-3.0-only).
// Selection: revalidation of picked vertices after a rebuild, and face plane references.

using BkCad.Parametric.App;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class SelectionTests
{
    private static EdgeInfo Edge(Vec3 a, Vec3 b) => new()
    {
        Name = "e", Type = "line", A = a, B = b,
        Mid = new Vec3((a.X + b.X) / 2, (a.Y + b.Y) / 2, (a.Z + b.Z) / 2), Length = 1, Faces = new(),
    };

    private static FaceInfo Face(Vec3 normal) => new() { Name = "f", Type = "plane", Center = new Vec3(0, 0, 0), Area = 1, Feature = "e", Normal = normal };

    [Fact]
    public void DropsSelectedAndHoveredVerticesThatARebuildMovedOrRemoved()
    {
        var s = new Selection();
        // 29.999999523 is how single-precision mesh data gives back 30.
        s.Set(new List<SelItem> { SelItem.Vertex(new Vec3(60, 8, 29.999999523162842)), SelItem.Vertex(new Vec3(0, 0, 0)) });
        s.SetHover(SelItem.Vertex(new Vec3(60, 8, 30)));
        var emitted = 0;
        s.On(_ => emitted++);
        s.Revalidate(new List<FaceInfo>(), new List<EdgeInfo> { Edge(new Vec3(0, 0, 0), new Vec3(60, 8, 30)) });
        Assert.Equal(2, s.Items.Count);
        Assert.Equal(0, emitted);
        // The plate got thinner: the corner at y = 8 is gone.
        s.Revalidate(new List<FaceInfo>(), new List<EdgeInfo> { Edge(new Vec3(0, 0, 0), new Vec3(60, 5, 30)) });
        Assert.Single(s.Items);
        Assert.Equal(SelKinds.Vertex, s.Items[0].Kind);
        Assert.Equal(new Vec3(0, 0, 0), s.Items[0].P);
        Assert.Null(s.Hover);
        Assert.Equal(1, emitted);
    }

    [Fact]
    public void FacePlaneReferencesKeepTheDirectionTheFaceFrameTakesItsXAxisFromWhenTheFaceIsPicked()
    {
        var r1 = SelItem.FacePlaneRef(Face(new Vec3(0, 0, 1)));
        Assert.Equal("face", r1.Kind);
        Assert.Equal("f", r1.Face!.Name);
        Assert.Equal(new Vec3(1, 0, 0), r1.X!.Value);
        Assert.Equal(new Vec3(0, 0, -1), SelItem.FacePlaneRef(Face(new Vec3(0.99, 0.141, 0))).X!.Value);
        Assert.Equal(new Vec3(0, 0, 1), SelItem.FacePlaneRef(Face(new Vec3(-1, 0, 0))).X!.Value);
    }
}
