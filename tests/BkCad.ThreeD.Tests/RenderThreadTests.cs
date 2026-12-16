// S3: the render pump. What has to hold for a frame drawn on another thread is that it is the same
// frame the UI thread would have drawn, that a pick still answers for the camera and batches the host
// just set, that a resize republishes at the requested size, and that stopping the pump leaves the
// renderer usable on the caller's thread. The last two are what the WinForms viewport relies on at
// WM_SIZE and on teardown; the first two are what would silently cost picture quality.

using System.Threading;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Render;

namespace BkCad.ThreeD.Tests;

public class RenderThreadTests
{
    private const int Size = 120;

    /// <summary>The shaded cube, plus one line batch and one point batch, so a pumped frame runs the
    /// rasteriser's overlay passes as well as the face batches.</summary>
    private static MeshData Cube()
    {
        var mesh = GpuShadingTests.Cube();
        mesh.EdgeIds = Array.Empty<float>();
        mesh.EdgePositions = Array.Empty<float>();
        return mesh;
    }

    private static Renderer Setup(BackendMode mode, int ss, GpuTier? tier = null)
    {
        var r = new Renderer(new RenderTheme()) { Backend = mode };
        r.Camera.SetState(new CameraState(Vec3.Zero, 6, Camera.Views[ViewNames.Isometric], true));
        r.Resize(Size, Size, 1);
        r.SuperSample = ss;
        if (tier != null) r.GpuTierOverride = tier;
        var mesh = Cube();
        r.SetModel(mesh, 6, 0);
        r.SetStates(new byte[] { 0, Renderer.STATE_SELECTED }, Array.Empty<byte>());
        r.SetLines("axes", new LineBatch
        {
            Positions = new float[] { -2, 0, 0, 2, 0, 0 },
            Colors = new byte[] { 211, 58, 44, 255, 44, 155, 69, 255 },
            Width = 2, Depth = "always", Order = 5,
        });
        r.SetPoints("here", new PointBatch
        {
            Positions = new float[] { 0, 0, 0 }, Colors = new byte[] { 47, 99, 214, 255 },
            SizeStyle = new float[] { 8, 2 }, Depth = "always", Order = 5,
        });
        r.SetInteractive(false);
        return r;
    }

    private static uint[] Inline(Renderer r)
    {
        r.Draw();
        return r.Pixels.ToArray();
    }

    private static uint[] Published(Renderer r)
    {
        var px = new uint[r.PublishedWidth * r.PublishedHeight];
        Assert.True(r.CopyPublished(px, r.PublishedWidth), "no published frame");
        return px;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void APumpedFrameIsTheFrameThisThreadWouldDraw(int ss)
    {
        var one = Setup(BackendMode.Cpu, ss);
        var want = Inline(one);
        one.Dispose();

        var two = Setup(BackendMode.Cpu, ss);
        int frameThread = 0;
        var drew = new ManualResetEventSlim(false);
        var ui = Environment.CurrentManagedThreadId;
        two.OnFrame = () => { Volatile.Write(ref frameThread, Environment.CurrentManagedThreadId); drew.Set(); };
        two.StartPump();
        Assert.True(two.WaitForPublishedFrame(5000), "the pump published nothing");
        var got = Published(two);
        Assert.Null(two.PumpFault);
        Assert.Equal(want.Length, got.Length);
        Assert.Equal(want, got);
        // The contract a host has to honour: the frame lands on the pump's thread, so the repaint,
        // the workspace callbacks and the view's timers have to be posted back to its own. The publish
        // lands a few instructions before the callback, so the callback is waited for rather than
        // assumed to have run by the time a frame is on screen.
        Assert.True(drew.Wait(5000), "the frame callback never ran");
        Assert.NotEqual(0, frameThread);
        Assert.NotEqual(ui, frameThread);
        two.Dispose();
    }

    [Fact]
    public void APickAnswersForTheCameraSetWhileFramesAreFlowing()
    {
        var want = new List<PickHit?>();
        var reference = Setup(BackendMode.Cpu, 1);
        foreach (var d in new[] { 6.0, 5.2, 4.4, 7.1, 6.0 })
        {
            reference.Camera.SetState(new CameraState(Vec3.Zero, d, Camera.Views[ViewNames.Isometric], true));
            want.Add(reference.Pick(Size / 2.0, Size / 2.0));
        }
        reference.Dispose();
        Assert.Contains(want, h => h != null);

        var r = Setup(BackendMode.Cpu, 1);
        r.StartPump();
        var got = new List<PickHit?>();
        foreach (var d in new[] { 6.0, 5.2, 4.4, 7.1, 6.0 })
        {
            // Nothing is awaited here: the pick has to serialise with whatever frame is in flight and
            // still read the camera it was handed, which is what the gate is for.
            r.Camera.SetState(new CameraState(Vec3.Zero, d, Camera.Views[ViewNames.Isometric], true));
            r.SetStates(new byte[] { (byte)(d < 6 ? 1 : 0) }, Array.Empty<byte>());
            got.Add(r.Pick(Size / 2.0, Size / 2.0));
        }
        Assert.Null(r.PumpFault);
        Assert.Equal(want, got);
        r.Dispose();
    }

    [Fact]
    public void ResizingWhilePumpingRepublishesAtTheRequestedSize()
    {
        var r = Setup(BackendMode.Cpu, 1);
        r.StartPump();
        Assert.True(r.WaitForPublishedFrame(5000));
        Assert.Equal(Size, r.PublishedWidth);
        // WM_SIZE is followed straight by WM_PAINT, so Resize has to leave a frame of the new size
        // behind rather than let the paint stretch the old one across the new client rect.
        r.Resize(80, 60, 1);
        Assert.Equal(80, r.PublishedWidth);
        Assert.Equal(60, r.PublishedHeight);
        Assert.True(r.CopyPublished(new uint[80 * 60], 80));
        Assert.Null(r.PumpFault);
        r.Dispose();
    }

    [Fact]
    public void ThePumpRunsTheGpuPassItCreated()
    {
        // The immediate context belongs to the thread that renders with it, so the pump has to be the
        // one that makes the device: if the UI thread's pre-pump frame pinned it, every pumped frame
        // would quietly fall back to the rasteriser.
        var r = Setup(BackendMode.Gpu, 1, GpuTier.Warp);
        r.Resize(300, 300, 1);
        Inline(r);
        r.StartPump();
        Assert.True(r.WaitForPublishedFrame(8000), "the pump published nothing");
        r.RequestRender();
        Assert.True(r.WaitForPublishedFrame(8000), "the pump published no second frame");
        Assert.Equal("gpu", r.ActiveBackend);
        Assert.Null(r.PumpFault);
        var px = Published(r);
        Assert.Contains(px, v => v != 0);
        r.Dispose();
    }

    [Fact]
    public void StoppingThePumpLeavesTheRendererUsableOnTheCallersThread()
    {
        var want = Inline(Setup(BackendMode.Cpu, 1));
        var r = Setup(BackendMode.Cpu, 1);
        r.StartPump();
        Assert.True(r.WaitForPublishedFrame(5000));
        r.StopPump();
        Assert.False(r.PumpActive);
        Assert.Equal(want, Inline(r));
        // A paint that arrives during teardown still has the last frame to blit.
        Assert.True(r.CopyPublished(new uint[Size * Size], Size));
        r.Dispose();
        r.Dispose();
    }

    [Fact]
    public void ConcurrentHostCallsNeverStallThePump()
    {
        // The shape of a real gesture: input mutating state and sizing while frames arrive, and the
        // paint path reading them. A lock held across a wait, or two locks taken in the other order,
        // shows up here as a timeout rather than as a hang in the app.
        var r = Setup(BackendMode.Cpu, 2);
        r.StartPump();
        Assert.True(r.WaitForPublishedFrame(5000));
        var frames = 0;
        var until = Environment.TickCount64 + 1500;
        var churn = new Thread(() =>
        {
            var k = 0;
            while (Environment.TickCount64 < until)
            {
                r.SetStates(new byte[] { (byte)(k & 1) }, Array.Empty<byte>());
                r.SetLines("axes", new LineBatch
                {
                    Positions = new float[] { -2, 0, 0, 2, k % 3, 0 },
                    Colors = new byte[] { 211, 58, 44, 255, 44, 155, 69, 255 },
                    Width = 2, Depth = "always", Order = 5,
                });
                if (k % 20 == 0) r.SuperSample = k % 40 == 0 ? 2 : 1;
                if (k % 7 == 0) r.Resize(80 + k % 60, 60 + k % 40, 1);
                r.Camera.SetState(new CameraState(new Vec3(k % 5 * 0.1, 0, 0), 6,
                    Camera.Views[ViewNames.Isometric], k % 2 == 0));
                k++;
            }
        }) { IsBackground = true };
        churn.Start();
        var px = new uint[256 * 256];
        while (Environment.TickCount64 < until)
        {
            if (r.WaitForPublishedFrame(1000))
            {
                var w = r.PublishedWidth;
                if (w * r.PublishedHeight <= px.Length && r.CopyPublished(px.AsSpan(), w)) frames++;
            }
            // A pick has to serialise with the frame in flight and still answer.
            r.Pick(40.0, 30.0);
        }
        churn.Join(5000);
        Assert.False(churn.IsAlive);
        Assert.True(frames > 10, $"only {frames} frames arrived while the host was mutating state");
        Assert.Null(r.PumpFault);
        r.Dispose();
    }
}
