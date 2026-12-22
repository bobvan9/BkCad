// The diagnostic read-out the desktop log carries for a 3D view: what was drawn, which backend
// drew it, why the automatic trial settled where it did, and how long the interactive frames took.

using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Render;

namespace BkCad.ThreeD.Tests;

public class RenderDiagnosticsTests
{
    /// <summary>A flat grid dense enough for the auto trial's triangle floor (2·n² triangles).</summary>
    private static MeshData GridMesh(int n)
    {
        var cols = n + 1;
        var count = cols * cols;
        var pos = new float[count * 3];
        var nrm = new float[count * 3];
        var vf = new float[count];
        for (var v = 0; v <= n; v++)
            for (var u = 0; u <= n; u++)
            {
                var i = v * cols + u;
                pos[i * 3] = u * 2f / n - 1f;
                pos[i * 3 + 1] = v * 2f / n - 1f;
                pos[i * 3 + 2] = 0;
                nrm[i * 3 + 2] = 1;
                vf[i] = 0;
            }
        var idx = new uint[n * n * 6];
        var k = 0;
        for (var v = 0; v < n; v++)
            for (var u = 0; u < n; u++)
            {
                var a = (uint)(v * cols + u);
                var b = a + 1;
                var d = a + (uint)cols;
                idx[k++] = a; idx[k++] = d; idx[k++] = b;
                idx[k++] = b; idx[k++] = d; idx[k++] = d + 1;
            }
        return new MeshData { Positions = pos, Normals = nrm, Indices = idx, VertexFace = vf };
    }

    private static Renderer AutoRenderer(double cssW, double cssH, double dpr, MeshData mesh, int faces, int edges,
        bool partial = false, string? style = null)
    {
        var r = new Renderer(new RenderTheme()) { Backend = BackendMode.Auto };
        r.Camera.SetState(new CameraState(Vec3.Zero, 6, Camera.Views[ViewNames.Front], true));
        r.Resize(cssW, cssH, dpr);
        if (style != null) r.DisplayStyle = style;
        r.SetModel(mesh, faces, edges, partial);
        return r;
    }

    [Fact]
    public void SnapshotReportsGeometryViewAndCpuChoice()
    {
        var mesh = GpuBackendTests.CubeWithEdges();
        var r = new Renderer(new RenderTheme()) { Backend = BackendMode.Cpu };
        r.Resize(640, 480, 1.5);
        r.SetModel(mesh, 6, 12);
        r.Draw();

        var d = r.DiagnosticsSnapshot();
        Assert.Equal(1, d.ModelGeneration);
        Assert.False(d.Partial);
        Assert.Equal(mesh.Indices.Length / 3, d.Triangles);
        Assert.Equal(mesh.Positions.Length / 3, d.Vertices);
        Assert.Equal(6, d.Faces);
        Assert.Equal(12, d.Edges);
        Assert.Equal(DisplayStyles.ShadedEdges, d.Style);
        Assert.True(d.ShowEdges);
        Assert.False(d.Section);
        Assert.False(d.Preview);
        Assert.Equal("forced-cpu", d.Backend);
        Assert.Equal("forced-cpu", d.TrialState);
        Assert.Null(d.GpuFaster);
        Assert.Equal("cpu", d.ActiveBackend);
        Assert.False(d.PumpActive);
        Assert.Equal(960, d.OutputWidth);
        Assert.Equal(720, d.OutputHeight);
        Assert.Equal(960, d.RasterWidth);
        Assert.Equal(720, d.RasterHeight);
        Assert.Equal(1, d.SuperSample);
        Assert.Equal(640, d.CssWidth);
        Assert.Equal(480, d.CssHeight);
        Assert.Equal(1.5, d.Dpr);
        Assert.Equal("not-probed", d.Gpu);

        var line = d.ToLogLine();
        Assert.StartsWith("3D render: model=#1 tris=", line);
        Assert.Contains($"tris={mesh.Indices.Length / 3} verts={mesh.Positions.Length / 3} faces=6 topoEdges=12", line);
        Assert.Contains("style=shadedEdges showEdges=on section=off preview=off partial=off", line);
        Assert.Contains("batches=lines:0,points:0,tri:0,solid:0", line);
        Assert.Contains("backend=forced-cpu trial=forced-cpu verdict=? active=cpu composited=off edgesGpu=off", line);
        Assert.Contains("trialCpu=0.00ms(n=0) trialGpu=0.00ms(n=0)", line);
        Assert.Contains("gpu=[not-probed]", line);
        Assert.Contains("css=640x480 dpr=1.5 scale=1 out=960x720 ss=1 raster=960x720", line);
        Assert.Contains("interactive=off pump=off readbackForced=off", line);

        r.SetModel(mesh, 6, 12);
        Assert.Equal(2, r.DiagnosticsSnapshot().ModelGeneration);
        r.Dispose();
    }

    [Fact]
    public void SnapshotReportsWhyTheAutoTrialWasSkipped()
    {
        var cube = GpuBackendTests.CubeWithEdges();
        var small = AutoRenderer(700, 500, 1, cube, 6, 12);
        small.Draw();
        Assert.Equal("skipped-small-model", small.DiagnosticsSnapshot().TrialState);
        small.Dispose();

        var grid = GridMesh(64);
        Assert.True(grid.Indices.Length / 3 >= 8_000);
        var tinyView = AutoRenderer(150, 150, 1, grid, 1, 0);
        tinyView.Draw();
        Assert.Equal("skipped-small-view", tinyView.DiagnosticsSnapshot().TrialState);
        tinyView.Dispose();

        var partial = AutoRenderer(700, 500, 1, grid, 1, 0, partial: true);
        partial.Draw();
        Assert.Equal("skipped-partial", partial.DiagnosticsSnapshot().TrialState);
        partial.Dispose();

        var wire = AutoRenderer(700, 500, 1, grid, 1, 0, style: DisplayStyles.Wireframe);
        wire.Draw();
        Assert.Equal("skipped-style", wire.DiagnosticsSnapshot().TrialState);
        wire.Dispose();
    }

    [Fact]
    public void SnapshotShowsPendingTrialBeforeEnoughIdleFrames()
    {
        var grid = GridMesh(64);
        var r = AutoRenderer(700, 500, 1, grid, 1, 0);
        r.Draw();

        var d = r.DiagnosticsSnapshot();
        Assert.Equal("pending", d.TrialState);
        Assert.Null(d.GpuFaster);
        Assert.Equal(0, d.TrialStage);
        Assert.Equal(1, d.TrialFrames);
        Assert.Equal(0, d.CpuTrialSamples);
        Assert.Equal("cpu", d.ActiveBackend);
        Assert.Contains("trial=pending(cpu-stage frame=1) verdict=? active=cpu", d.ToLogLine());
        r.Dispose();
    }

    [Fact]
    public void AutoTrialReportsSamplesVerdictAndAdapter()
    {
        if (GpuDevice.TryCreate(8, 8, GpuTier.Warp) is null) return;
        var grid = GridMesh(64);
        var r = AutoRenderer(700, 500, 1, grid, 1, 0);
        for (var i = 0; i < 10; i++) r.Draw();

        var d = r.DiagnosticsSnapshot();
        Assert.NotNull(d.GpuFaster);
        Assert.Equal(3, d.CpuTrialSamples);
        Assert.Equal(1, d.TrialStage);
        Assert.Equal(4, d.TrialFrames);
        var line = d.ToLogLine();
        Assert.Contains("trialCpu=", line);
        Assert.Contains("ms(n=3)", line);
        if (d.TrialState == "gpu-unavailable")
        {
            Assert.Equal(0, d.GpuTrialSamples);
            Assert.False(d.GpuFaster);
            Assert.StartsWith("unavailable (", d.Gpu);
            Assert.Contains("trial=gpu-unavailable verdict=cpu active=cpu", line);
        }
        else
        {
            Assert.Equal(3, d.GpuTrialSamples);
            Assert.Equal(d.GpuFaster == true ? "gpu" : "cpu", d.TrialState);
            Assert.Equal(d.TrialState, d.ActiveBackend);
            Assert.Contains("D3D", d.Gpu);
            Assert.Contains("ms(n=3) trialGpu=", line);
            Assert.Contains($"verdict={(d.GpuFaster == true ? "gpu" : "cpu")} active={d.TrialState}", line);
            Assert.Contains($"trial={d.TrialState}", line);
            Assert.Contains("gpu=[", line);
        }
        r.Dispose();
    }

    [Fact]
    public void InteractionStatsCoverTheGestureAndResetAfterTaking()
    {
        var mesh = GpuBackendTests.CubeWithEdges();
        var r = new Renderer(new RenderTheme()) { Backend = BackendMode.Auto };
        r.Camera.SetState(new CameraState(Vec3.Zero, 6, Camera.Views[ViewNames.Front], true));
        r.Resize(1000, 800, 2); // 3.2 MP above the software gesture budget
        r.SetModel(mesh, 6, 12);
        r.SetInteractive(true);
        r.TakeInteractionDiagnostics();
        r.Draw();
        r.Draw();
        r.Draw();

        var s = r.TakeInteractionDiagnostics();
        Assert.NotNull(s);
        Assert.Equal(3, s.Frames);
        Assert.Equal(0, s.GpuFrames);
        Assert.Equal(3, s.CpuFrames);
        Assert.Equal(0, s.CompositedFrames);
        Assert.True(s.MeanMs > 0);
        Assert.True(s.MedianMs > 0);
        Assert.True(s.P95Ms >= s.MedianMs);
        Assert.True(s.MaxMs >= s.P95Ms);
        Assert.True(s.MinScale is > 0.79 and < 0.80, $"scale {s.MinScale}");
        Assert.Equal(s.MinScale, s.MaxScale);
        Assert.Equal(1, s.SuperSample);
        Assert.Equal(s.OutputWidth, s.RasterWidth);
        Assert.Equal(s.OutputHeight, s.RasterHeight);
        Assert.Equal(1581, s.OutputWidth);
        Assert.Equal(1265, s.OutputHeight);
        Assert.Equal(mesh.Indices.Length / 3, s.Triangles);
        Assert.Equal("skipped-small-model", s.TrialState);
        Assert.Equal("auto", s.Backend);
        var line = s.ToLogLine();
        Assert.StartsWith("3D interaction: frames=3 mean=", line);
        Assert.Contains("gpuFrames=0 composited=0 cpuFrames=3", line);
        Assert.Contains("tris=", line);
        Assert.Contains("style=shadedEdges showEdges=on section=off preview=off", line);
        Assert.Contains("batches=lines:0,points:0,tri:0,solid:0", line);
        Assert.Contains("backend=auto trial=skipped-small-model", line);
        Assert.Contains("css=1000x800 dpr=2 scale=0.79", line);
        Assert.Contains("out=1581x1265 ss=1 raster=1581x1265", line);
        Assert.Contains("pump=off", line);

        Assert.Null(r.TakeInteractionDiagnostics());
        r.SetInteractive(false);
        r.Draw();
        Assert.Null(r.TakeInteractionDiagnostics());

        r.SetInteractive(true);
        r.TakeInteractionDiagnostics();
        r.Draw();
        r.SetModel(mesh, 6, 12);
        Assert.Null(r.TakeInteractionDiagnostics());
        r.Dispose();
    }

    [Fact]
    public void GpuInteractiveFramesCountAsGpuAndComposited()
    {
        if (GpuDevice.TryCreate(8, 8, GpuTier.Warp) is null) return;
        var r = new Renderer(new RenderTheme()) { Backend = BackendMode.Gpu, GpuTierOverride = GpuTier.Warp };
        r.Camera.SetState(new CameraState(Vec3.Zero, 6, Camera.Views[ViewNames.Front], true));
        r.Resize(160, 160, 1);
        r.SetModel(GpuBackendTests.CubeWithEdges(), 6, 12);
        r.SetInteractive(true);
        r.TakeInteractionDiagnostics();
        r.Draw();

        var s = r.TakeInteractionDiagnostics();
        Assert.NotNull(s);
        Assert.Equal(1, s.Frames);
        Assert.Equal(1, s.GpuFrames);
        Assert.Equal(1, s.CompositedFrames);
        Assert.Equal(0, s.CpuFrames);
        Assert.Equal(1, s.MinScale);
        Assert.Equal(1, s.MaxScale);
        Assert.Equal("forced-gpu", s.TrialState);
        Assert.Contains("gpuFrames=1 composited=1 cpuFrames=0", s.ToLogLine());
        r.Dispose();
    }

    [Fact]
    public void AdapterInfoNamesTheTierAndFeatureLevel()
    {
        using var gpu = GpuDevice.TryCreate(16, 16, GpuTier.Warp);
        if (gpu is null) return;
        Assert.Contains("warp", gpu.AdapterInfo);
        Assert.Contains("D3D", gpu.AdapterInfo);
        Assert.Contains("VRAM", gpu.AdapterInfo);
        Assert.Contains("PCI", gpu.AdapterInfo);
    }
}
