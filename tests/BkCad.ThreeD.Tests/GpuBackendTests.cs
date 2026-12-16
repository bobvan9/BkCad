// The seam half of the GPU backend: the D3D11 face batches have to leave behind the pixel array and
// the depth array the software rasteriser would have produced, because the edge overlay, the lines,
// the points and the pick pass keep running on the CPU against them. So these tests compare whole
// composited frames (GPU faces + CPU overlay against a fully software frame) rather than the shaded
// interior that GpuShadingTests pins down, and they check the depth buffer directly, since a depth
// convention that is off by the 0.5..1 remap still shades a convincing picture.
//
// These use the default theme on purpose. Its background is 0.906, 0.918, 0.933 rather than white,
// and a clear that linearised the colour would be invisible against 1,1,1: the target is UNORM, so
// it must be handed the sRGB value Renderer.Pack stores after encoding.

using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Render;

namespace BkCad.ThreeD.Tests;

public class GpuBackendTests
{
    private const int Size = 150;

    /// <summary>The shaded cube from the shading tests, with the twelve topological edges added so
    /// the CPU overlay has something to draw over the faces.</summary>
    private static MeshData CubeWithEdges()
    {
        var mesh = GpuShadingTests.Cube();
        var seg = new List<float>();
        for (var axis = 0; axis < 3; axis++)
            foreach (var u in new[] { -1f, 1f })
                foreach (var v in new[] { -1f, 1f })
                {
                    // The four edges parallel to this axis, spanning -1..1 along it.
                    var p = new float[3];
                    p[(axis + 1) % 3] = u;
                    p[(axis + 2) % 3] = v;
                    p[axis] = -1;
                    seg.Add(p[0]); seg.Add(p[1]); seg.Add(p[2]);
                    p[axis] = 1;
                    seg.Add(p[0]); seg.Add(p[1]); seg.Add(p[2]);
                }
        mesh.EdgePositions = seg.ToArray();
        mesh.EdgeIds = Enumerable.Repeat(0f, 24).ToArray();
        for (var e = 0; e < 12; e++) { mesh.EdgeIds[e * 2] = e; mesh.EdgeIds[e * 2 + 1] = e; }
        return mesh;
    }

    /// <summary>A sphere whose latitude bands are separate faces: enough of them to stand in for an
    /// assembly, and the only mesh here big enough for the auto selection's cost floor.</summary>
    private static MeshData BandSphere(int segU, int segV, int bands)
    {
        var verts = (segU + 1) * (segV + 1);
        var pos = new float[verts * 3];
        var nrm = new float[verts * 3];
        var face = new float[verts];
        var idx = new uint[segU * segV * 6];
        var vi = 0;
        for (var v = 0; v <= segV; v++)
            for (var u = 0; u <= segU; u++)
            {
                var phi = Math.PI * v / segV;
                var th = 2 * Math.PI * u / segU;
                var nx = (float)(Math.Sin(phi) * Math.Cos(th));
                var ny = (float)(Math.Cos(phi));
                var nz = (float)(Math.Sin(phi) * Math.Sin(th));
                pos[vi * 3] = nx; pos[vi * 3 + 1] = ny; pos[vi * 3 + 2] = nz;
                nrm[vi * 3] = nx; nrm[vi * 3 + 1] = ny; nrm[vi * 3 + 2] = nz;
                face[vi] = Math.Min(bands - 1, v * bands / segV);
                vi++;
            }
        var ii = 0;
        for (var v = 0; v < segV; v++)
            for (var u = 0; u < segU; u++)
            {
                var a = (uint)(v * (segU + 1) + u);
                var b = a + 1;
                var d = a + (uint)(segU + 1);
                idx[ii++] = a; idx[ii++] = d; idx[ii++] = b;
                idx[ii++] = b; idx[ii++] = d; idx[ii++] = d + 1;
            }
        return new MeshData { Positions = pos, Normals = nrm, Indices = idx, VertexFace = face };
    }

    private static Renderer NewRenderer(BackendMode mode, string view, bool ortho, double dist, MeshData mesh,
        int faces, byte[]? faceState = null, GpuTier? tier = null)
    {
        var r = new Renderer(new RenderTheme()) { Backend = mode };
        r.Camera.SetState(new CameraState(Vec3.Zero, dist, Camera.Views[view], ortho));
        r.Resize(Size, Size, 1);
        r.DisplayStyle = DisplayStyles.ShadedEdges;
        r.SetModel(mesh, faces, mesh.EdgeIds.Length / 2);
        if (faceState != null) r.SetStates(faceState, Array.Empty<byte>());
        if (tier != null) r.GpuTierOverride = tier;
        return r;
    }

    private static uint[] Frame(Renderer r) { r.Draw(); return r.Pixels.ToArray(); }

    /// <summary>Channel distance per pixel, ignoring the outer ring where the two fill rules differ.</summary>
    private static (int worst, int bad, int checkedPixels, string at) Compare(uint[] a, uint[] b)
    {
        static int Ch(uint p, int shift) => (int)((p >> shift) & 255);
        var worst = 0; var bad = 0; var n = 0; var at = "";
        for (var y = 2; y < Size - 2; y++)
            for (var x = 2; x < Size - 2; x++)
            {
                var i = y * Size + x;
                var d = Math.Max(Math.Abs(Ch(a[i], 16) - Ch(b[i], 16)),
                    Math.Max(Math.Abs(Ch(a[i], 8) - Ch(b[i], 8)), Math.Abs(Ch(a[i], 0) - Ch(b[i], 0))));
                n++;
                if (d > 16) bad++;
                if (d > worst) { worst = d; at = $"{x},{y}: {a[i]:X8} vs {b[i]:X8}"; }
            }
        return (worst, bad, n, at);
    }

    [Theory]
    [InlineData("warp", ViewNames.Front, true, 6)]
    [InlineData("hardware", ViewNames.Front, true, 6)]
    [InlineData("warp", ViewNames.Isometric, false, 6)]
    [InlineData("hardware", ViewNames.Trimetric, false, 7)]
    public void GpuFacesUnderCpuEdgesMatchTheSoftwareFrame(string tier, string view, bool ortho, double dist)
    {
        var cpu = NewRenderer(BackendMode.Cpu, view, ortho, dist, CubeWithEdges(), 6);
        var gpu = NewRenderer(BackendMode.Gpu, view, ortho, dist, CubeWithEdges(), 6, tier: Tier(tier));
        var a = Frame(cpu);
        var b = Frame(gpu);
        Assert.Equal("gpu", gpu.ActiveBackend);
        var (worst, bad, n, at) = Compare(a, b);
        // Measured: the composited frames are identical in the ortho and warp cases, and differ on 2
        // of 21316 pixels in the hardware perspective one, both on the cube's silhouette. There the
        // two fill rules hand the pixel to a different face, and the edge overlay's depth test follows,
        // so one line pixel appears or disappears — a full line-to-face step, but only ever on the
        // ring. The count is what constrains that; the corner check is the background byte, which a
        // linearised clear would shift.
        Assert.True(b[0] == a[0], $"the clear colour differs: {a[0]:X8} against {b[0]:X8}");
        Assert.True(bad <= 6, $"{bad} of {n} pixels differ by more than 16 steps, worst {worst} at {at}");
    }

    [Theory]
    [InlineData("warp", ViewNames.Isometric, false, 6)]
    [InlineData("hardware", ViewNames.Front, true, 6)]
    [InlineData("warp", ViewNames.Trimetric, false, 7)]
    public void GpuDepthIsTheRasterisersDepth(string tier, string view, bool ortho, double dist)
    {
        var cpu = NewRenderer(BackendMode.Cpu, view, ortho, dist, CubeWithEdges(), 6);
        var gpu = NewRenderer(BackendMode.Gpu, view, ortho, dist, CubeWithEdges(), 6, tier: Tier(tier));
        cpu.ShowEdges = false; gpu.ShowEdges = false;
        cpu.Draw(); gpu.Draw();
        var a = cpu.DepthBuffer;
        var b = gpu.DepthBuffer;
        Assert.Equal(a.Length, b.Length);
        var far = 0; var diff = 0; var worst = 0f; var interior = 0;
        for (var y = 1; y < Size - 1; y++)
            for (var x = 1; x < Size - 1; x++)
            {
                var i = y * Size + x;
                if (a[i] >= 1f && b[i] >= 1f) { far++; continue; }
                // A pixel counts only when it sits on one face in both buffers: the silhouette is
                // where the two fill rules disagree, and there the difference is which face won, not
                // the number the winner stored. On the front ortho case that jump is the cube's whole
                // depth, because the far side is the fallback the moment the near side stops covering.
                if (!Flat(a, i) || !Flat(b, i)) continue;
                interior++;
                var d = Math.Abs(a[i] - b[i]);
                if (d > worst) worst = d;
                if (d > 2e-4) diff++;
            }
        Assert.True(far > 0, "nothing was left uncovered, so the clear cannot be seen");
        Assert.True(interior > 1000, $"only {interior} comparable pixels");
        // 2e-4 is the edge overlay's own bias (Renderer.EdgeBias), so anything smaller than that
        // cannot change which segments survive.
        Assert.True(diff == 0, $"{diff} of {interior} interior depth values differ, worst {worst:E2}");
        Assert.True(worst <= 2e-4, $"worst depth difference {worst:E2}");
    }

    /// <summary>True for a covered pixel whose four neighbours hold nearly the same depth, i.e. a
    /// pixel in the middle of one face rather than on a silhouette or a shared edge.</summary>
    private static bool Flat(float[] d, int i) =>
        d[i] < 1f
        && Math.Abs(d[i - 1] - d[i]) < 8e-4 && Math.Abs(d[i + 1] - d[i]) < 8e-4
        && Math.Abs(d[i - Size] - d[i]) < 8e-4 && Math.Abs(d[i + Size] - d[i]) < 8e-4;

    /// <summary>A hidden face must neither shade nor occlude: the CPU skips it, so the GPU has to
    /// discard it, or the window it used to open onto a neighbour shows a colour instead.</summary>
    [Theory]
    [InlineData("warp")]
    [InlineData("hardware")]
    public void HiddenFacesAreDiscardedTheWayTheCpuSkipsThem(string tier)
    {
        var states = new byte[] { Renderer.STATE_HIDDEN, Renderer.STATE_HIDDEN, 0, 0, 0, 0 };
        var cpu = NewRenderer(BackendMode.Cpu, ViewNames.Isometric, false, 6, CubeWithEdges(), 6, states);
        var gpu = NewRenderer(BackendMode.Gpu, ViewNames.Isometric, false, 6, CubeWithEdges(), 6, states, Tier(tier));
        cpu.ShowEdges = false; gpu.ShowEdges = false;
        var a = Frame(cpu);
        var b = Frame(gpu);
        var (worst, bad, n, at) = Compare(a, b);
        // A corner is background in both, and it is the one place a linearised clear shows up.
        Assert.True(b[0] == a[0], $"the clear colour differs: {a[0]:X8} against {b[0]:X8}");
        Assert.True(a.Count(p => p == a[0]) > 400, "the cube filled the frame, so nothing was discarded");
        Assert.True(b.Count(p => p == a[0]) > 400, "the hidden faces are still drawn on the GPU");
        Assert.True(bad <= Math.Max(2, n / 200),
            $"{bad} of {n} pixels differ by more than 16 steps, worst {worst} at {at}");
    }

    [Fact]
    public void AutoSelectionSettlesAndTheFrameStaysCorrect()
    {
        if (GpuDevice.TryCreate(8, 8) is null) return;
        var mesh = BandSphere(120, 60, 6);
        Assert.True(mesh.Indices.Length / 3 > 8_000, "the fixture is below the cost floor");
        var auto = new Renderer(new RenderTheme()) { Backend = BackendMode.Auto };
        auto.Camera.SetState(new CameraState(Vec3.Zero, 6, Camera.Views[ViewNames.Isometric], false));
        auto.Resize(700, 500, 1);
        auto.DisplayStyle = DisplayStyles.ShadedEdges;
        auto.SetModel(mesh, 6, 0);
        var cpu = new Renderer(new RenderTheme()) { Backend = BackendMode.Cpu };
        cpu.Camera.SetState(new CameraState(Vec3.Zero, 6, Camera.Views[ViewNames.Isometric], false));
        cpu.Resize(700, 500, 1);
        cpu.DisplayStyle = DisplayStyles.ShadedEdges;
        cpu.SetModel(mesh, 6, 0);

        for (var i = 0; i < 10; i++) auto.Draw();
        Assert.NotNull(auto.GpuFaster);
        Assert.Equal(auto.GpuFaster == true ? "gpu" : "cpu", auto.ActiveBackend);

        cpu.Draw();
        var a = cpu.Pixels.ToArray();
        var b = auto.Pixels.ToArray();
        var (worst, bad, n) = CompareAt(a, b, 700, 500);
        Assert.True(bad <= Math.Max(2, n / 200), $"{bad} of {n} pixels differ by more than 16, worst {worst}");
    }

    private static (int worst, int bad, int n) CompareAt(uint[] a, uint[] b, int w, int h)
    {
        static int Ch(uint p, int shift) => (int)((p >> shift) & 255);
        var worst = 0; var bad = 0; var n = 0;
        for (var y = 2; y < h - 2; y++)
            for (var x = 2; x < w - 2; x++)
            {
                var i = y * w + x;
                var d = Math.Max(Math.Abs(Ch(a[i], 16) - Ch(b[i], 16)),
                    Math.Max(Math.Abs(Ch(a[i], 8) - Ch(b[i], 8)), Math.Abs(Ch(a[i], 0) - Ch(b[i], 0))));
                n++;
                if (d > 16) bad++;
                if (d > worst) worst = d;
            }
        return (worst, bad, n);
    }

    private static GpuTier Tier(string s) => s == "hardware" ? GpuTier.Hardware : GpuTier.Warp;
}
