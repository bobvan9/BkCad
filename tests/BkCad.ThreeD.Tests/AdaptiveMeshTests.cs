using BkCad.ThreeD.Kernel;

namespace BkCad.ThreeD.Tests;

public class AdaptiveMeshTests
{
    [Fact]
    public void MeshToleranceTightensWithQualityAndIsClamped()
    {
        const double diag = 100;
        var t0 = ModelBuilder.MeshTolerance(diag, 0);
        var t1 = ModelBuilder.MeshTolerance(diag, 1);
        var t2 = ModelBuilder.MeshTolerance(diag, 2);
        Assert.True(t0 > t1 && t1 > t2);
        Assert.Equal(t0, ModelBuilder.MeshTolerance(diag, -1));
        Assert.Equal(t2, ModelBuilder.MeshTolerance(diag, 5));
        Assert.Equal(1e-4, ModelBuilder.MeshTolerance(0.01, ModelBuilder.MaxQuality));
    }

    [Fact]
    public void NeedsFinerMeshWhenPixelSizeDropsBelowTolerance()
    {
        const double diag = 100;
        var tol0 = ModelBuilder.MeshTolerance(diag, 0);
        var tol1 = ModelBuilder.MeshTolerance(diag, 1);
        Assert.True(ModelBuilder.NeedsFinerMesh(tol1 * 0.5, diag, 1));
        Assert.False(ModelBuilder.NeedsFinerMesh(tol1, diag, 1));
        Assert.False(ModelBuilder.NeedsFinerMesh(tol1 * 2, diag, 1));
        Assert.False(ModelBuilder.NeedsFinerMesh(tol1 * 0.5, diag, ModelBuilder.MaxQuality));
        Assert.False(ModelBuilder.NeedsFinerMesh(0, diag, 1));
        Assert.False(ModelBuilder.NeedsFinerMesh(tol1 * 0.5, 0, 1));
        // At a pixel size between the level-1 and level-0 tolerances, the coarse
        // mesh asks for refinement where the default level would not.
        var px = (tol0 + tol1) / 2;
        Assert.True(ModelBuilder.NeedsFinerMesh(px, diag, 0));
        Assert.False(ModelBuilder.NeedsFinerMesh(px, diag, 1));
    }
}
