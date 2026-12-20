// S4: the tail of a GPU frame, which is the supersampling filter and the interactive smoothing run as
// pixel shaders over the device's own target. What has to hold is that a frame finished that way is the
// frame the rasteriser's Downsample and Fxaa passes would have produced, that a frame needing one of
// the software overlay passes still composes the old way against a read-back depth, and that a frame
// written straight into a publish slot reaches a host whole.
//
// The reference is therefore the same backend with its readback forced: that is the frame this one
// replaced, faces and edge overlay included. Against a fully software picture the two differ by the
// overlay placement S2's own budgets allow, which is not this pass' business, so that comparison is
// only checked for not getting worse.

using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Render;

namespace BkCad.ThreeD.Tests;

public class GpuResolveTests
{
    private const int Size = 140;

    /// <summary>Idle frames take the supersampling path, gesture frames the smoothing one; the factor is
    /// applied after the mode so the effective one is the factor asked for.</summary>
    private static Renderer Setup(BackendMode mode, int ss, GpuTier? tier = null)
    {
        var r = new Renderer(new RenderTheme()) { Backend = mode };
        r.Camera.SetState(new CameraState(Vec3.Zero, 6, Camera.Views[ViewNames.Isometric], false));
        r.Resize(Size, Size, 1);
        var mesh = GpuBackendTests.CubeWithEdges();
        r.SetModel(mesh, 6, mesh.EdgeIds.Length / 2);
        r.FxaaInteractive = true;
        r.SuperSample = ss;
        if (tier != null) r.GpuTierOverride = tier;
        return r;
    }

    private static Renderer SetupInteractive(GpuTier? tier = null)
    {
        var r = Setup(BackendMode.Gpu, 1, tier);
        r.SetInteractive(true);
        return r;
    }

    /// <summary>The frame as it looked before the tail moved to the device: the GPU raster read back and
    /// finished by the rasteriser's own passes.</summary>
    private static uint[] Tail(int ss, GpuTier? tier, bool interactive = false)
    {
        var r = interactive ? SetupInteractive(tier) : Setup(BackendMode.Gpu, ss, tier);
        r.GpuReadbackForced = true;
        var px = Frame(r);
        r.Dispose();
        return px;
    }

    private static uint[] Frame(Renderer r) { r.Draw(); return r.Pixels.ToArray(); }

    private static GpuTier Tier(string s) => s == "hardware" ? GpuTier.Hardware : GpuTier.Warp;

    /// <summary>Per-pixel channel distance, with the outer ring left out because the two fill rules
    /// hand a boundary pixel to whichever triangle the sampler lands on.</summary>
    private static (int worst, int over, int count, string at) Compare(uint[] a, uint[] b)
    {
        var worst = 0; var over = 0; var n = 0; var at = "";
        for (var y = 1; y < Size - 1; y++)
            for (var x = 1; x < Size - 1; x++)
            {
                var i = y * Size + x;
                n++;
                var d = Math.Max(Math.Abs((int)((a[i] >> 16) & 255) - (int)((b[i] >> 16) & 255)),
                        Math.Max(Math.Abs((int)((a[i] >> 8) & 255) - (int)((b[i] >> 8) & 255)),
                                 Math.Abs((int)(a[i] & 255) - (int)(b[i] & 255))));
                if (d > 1) over++;
                if (d > worst) { worst = d; at = $"{x},{y}: {a[i]:X8} vs {b[i]:X8}"; }
            }
        return (worst, over, n, at);
    }

    [Theory]
    [InlineData("warp")]
    [InlineData("hardware")]
    public void ASupersampledFrameResolvesOnTheDevice(string tier)
    {
        var want = Tail(2, Tier(tier));
        var r = Setup(BackendMode.Gpu, 2, Tier(tier));
        var got = Frame(r);
        Assert.True(r.GpuComposited, "the frame came back through the rasteriser");
        // The filter is the CPU's box over the same raster, so the only expected cost is the rounding
        // of the average: integer (sum + n/2) / n rounds half up, a float sum rounds half to even.
        var (worst, over, n, at) = Compare(want, got);
        Assert.True(over == 0, $"{over} of {n} pixels differ by more than one step, worst {worst} at {at}");
        // That it averaged rather than copied: a supersampled frame has coverage the 1x one cannot.
        var flat = Frame(Setup(BackendMode.Gpu, 1, Tier(tier)));
        Assert.True(got.Where((p, i) => p != flat[i]).Count() > 20,
            "the supersampled frame is the unsupersampled one, so nothing was filtered");
        // Against the fully software picture the edge overlay's own placement accounts for every large
        // difference; the device's tail must not add to that.
        var cpu = Frame(Setup(BackendMode.Cpu, 2, Tier(tier)));
        Assert.True(Compare(cpu, got).over <= Compare(cpu, want).over,
            $"the composited tail moved further from the software frame: {Compare(cpu, got).over} vs {Compare(cpu, want).over}");
        r.Dispose();
    }

    [Theory]
    [InlineData("warp")]
    [InlineData("hardware")]
    public void AGestureFrameSmoothsOnTheDevice(string tier)
    {
        var want = Tail(1, Tier(tier), interactive: true);
        var r = SetupInteractive(Tier(tier));
        var got = Frame(r);
        Assert.True(r.GpuComposited, "the gesture frame came back through the rasteriser");
        // FXAA's decision of whether an edge is an edge runs on the same numbers here, so the only
        // difference allowed is the sampler's fixed-point blend weights, which land inside one step.
        var (worst, over, n, at) = Compare(want, got);
        Assert.True(over == 0, $"{over} of {n} smoothed pixels differ by more than one step, worst {worst} at {at}");
        r.FxaaInteractive = false;
        var raw = Frame(r);
        Assert.True(got.Where((p, i) => p != raw[i]).Count() > 20, "the smoothing changed nothing");
        r.Dispose();
    }

    [Theory]
    [InlineData("warp")]
    [InlineData("hardware")]
    public void GestureKeepsTopmostLinesAndPointsWithoutDepthReadback(string tier)
    {
        var r = SetupInteractive(Tier(tier));
        var plain = Frame(r);
        r.SetLines("axis", new LineBatch
        {
            Positions = new float[] { -2, 0, 0, 2, 0, 0 },
            Colors = new byte[] { 211, 58, 44, 255 }, Width = 2, Depth = "always",
        });
        var lines = Frame(r);
        Assert.True(r.GpuComposited);
        Assert.True(Compare(plain, lines).over > 20);
        var point = new PointBatch
        {
            Positions = new float[] { 0, 0, 0 }, Colors = new byte[] { 0, 255, 0, 255 },
            SizeStyle = new float[] { 12, 2 }, Depth = "always",
        };
        r.SetPoints("origin", point);
        var both = Frame(r);
        Assert.True(r.GpuComposited);
        Assert.True(Compare(lines, both).over > 5);
        point.Depth = "test";
        r.SetPoints("origin", point);
        r.Draw();
        Assert.False(r.GpuComposited);
        r.Dispose();
    }
    [Fact]
    public void AGestureFrameKeepsItsFullOutputSizeOnTheGpu()
    {
        // The rasterizer shrinks a gesture frame on a large viewport; the GPU pass draws it at the full
        // output size, so the host no longer stretches a reduced frame while the part turns.
        var r = new Renderer(new RenderTheme()) { Backend = BackendMode.Gpu, GpuTierOverride = GpuTier.Warp };
        r.Camera.SetState(new CameraState(Vec3.Zero, 6, Camera.Views[ViewNames.Isometric], false));
        var mesh = GpuBackendTests.CubeWithEdges();
        r.SetModel(mesh, 6, mesh.EdgeIds.Length / 2);
        r.FxaaInteractive = true;
        r.SuperSample = 2;
        r.SetInteractive(true);
        r.Resize(1000, 800, 2); // 2000 × 1600 = 3.2 MP, above the rasterizer's 2 MP gesture budget
        Assert.Equal(2000, r.Width);
        Assert.Equal(1600, r.Height);
        Assert.Equal(2000 * 1600, r.Pixels.Length);
        Assert.True(r.GpuComposited, "the gesture frame came back through the rasterizer");
        r.Dispose();
    }

    [Theory]
    [InlineData("warp")]
    [InlineData("hardware")]
    public void AFrameTheRasteriserMustFinishStillReadsBack(string tier)
    {
        // The overlay batches are the reason the depth comes back at all: they depth-test against the
        // faces the device rasterised, so a frame that has one cannot be composited without them.
        var r = Setup(BackendMode.Gpu, 2, Tier(tier));
        var plain = Frame(r);
        Assert.True(r.GpuComposited, "the batch-free frame was not composited, so this proves nothing");
        r.SetLines("axis", new LineBatch
        {
            Positions = new float[] { -2, 0, 0, 2, 0, 0 },
            Colors = new byte[] { 211, 58, 44, 255, 44, 155, 69, 255 },
            Width = 2, Depth = "always", Order = 5,
        });
        r.Draw();
        Assert.False(r.GpuComposited, "the batch was ignored and the frame was composited without it");
        Assert.True(Compare(plain, r.Pixels.ToArray()).over > 20, "the line batch drew nothing over the faces");
        Assert.Contains(r.DepthBuffer.ToArray(), v => v < 1f);
        r.Dispose();
    }

    [Fact]
    public void ASectionedFrameStillCompositesOnTheRasteriser()
    {
        // The cut face is a parity count over the mesh, not a shading pass, so it needs the colour and
        // depth arrays the composited frame keeps in the device.
        var r = Setup(BackendMode.Gpu, 2);
        var plain = Frame(r);
        r.Section = new SectionPlane(new Vec3(0, 0, 1), 0.3);
        r.Draw();
        Assert.False(r.GpuComposited, "the cut frame was composited, so the cap had nowhere to draw");
        Assert.True(Compare(plain, r.Pixels.ToArray()).over > 20, "the section plane changed nothing");
        Assert.True(r.Pixels.ToArray().SequenceEqual(Frame(r)), "a repeated sectioned frame is not stable");
        Assert.Contains(r.DepthBuffer.ToArray(), v => v < 1f);
        r.Dispose();
    }

    [Fact]
    public void ACompositedFrameReachesTheHostThroughTheSlots()
    {
        // The frame is drawn into the slot it will be published from, so no pixel is copied on the way
        // to the host. Five frames is more slots than there are, which is what makes an alias that
        // outlives its turn show up here as a wrong blit rather than as a flicker on someone's machine.
        var want = Tail(2, GpuTier.Warp);
        var r = Setup(BackendMode.Gpu, 2, GpuTier.Warp);
        r.StartPump();
        var px = new uint[Size * Size];
        for (var i = 0; i < 5; i++)
        {
            r.RequestRender();
            Assert.True(r.WaitForPublishedFrame(8000), $"no frame {i}");
            Assert.True(r.CopyPublished(px, Size), $"nothing to blit at frame {i}");
            Assert.True(Compare(want, px).over == 0,
                $"pumped frame {i} is not the frame this state draws: worst {Compare(want, px).worst}");
        }
        Assert.Null(r.PumpFault);
        r.Dispose();
    }
}
