// S3: the render pump. A frame costs 2 to 13 ms, and while it ran on the UI thread every one of
// those milliseconds was inside WM_PAINT, with pointer input and the hover pick queued behind it.
// The pump draws on its own thread and publishes the finished buffer; the host's paint path only
// copies that, so the UI thread pays 0.2 ms per frame instead of the frame.
//
// The gate is what makes this safe. Everything that touches the raster buffers, the batch
// dictionaries or the shared raster state runs inside it, so a draw and a pick can never overlap
// (they share the raster state) and a host cannot swap a batch out from under a frame in flight.
// The price is that a state change or a pick waits for the current frame, which is shorter than
// what the same call cost inline.
//
// OnFrame, OnCamera and RenderRequested fire on whichever thread produced the frame, so a host
// that owns a UI thread has to marshal them back to it, as the desktop viewport does.

using System.Runtime.InteropServices;

namespace BkCad.ThreeD.Render;

public sealed partial class Renderer
{
    private static readonly bool PumpEnabled = Environment.GetEnvironmentVariable("BKCAD_THREAD") != "0";

    /// <summary>While the camera is animating the pump redraws on a cadence; otherwise it waits to be
    /// woken, because a settled view has no frame to produce.</summary>
    private const int PumpPeriodMs = 16;
    /// <summary>How long a host waits for the pump's first frame at a new size: a WM_SIZE is followed
    /// immediately by a WM_PAINT, and stretching the old buffer across it is a visible flash.</summary>
    private const int PumpResizeWaitMs = 250;

    private readonly object _gate = new();
    private readonly object _pubLock = new();
    private Camera _cam = new();
    private readonly FrameSlot[] _slots = { new(), new(), new() };
    private Thread? _pump;
    private ManualResetEvent? _wake;
    private ManualResetEvent? _published;
    private volatile bool _stopping;
    private FrameRef? _frame;
    private int _slot, _pubW, _pubH;
    private int _next = -1;
    private bool _awaitPublish;
    private volatile bool _warmGpu;

    public void RequestGpuWarmup()
    {
        if (_pump is null || Backend == BackendMode.Cpu || Lost) return;
        _warmGpu = true;
        WakePump();
    }

    private sealed class FrameSlot
    {
        public uint[] Px = Array.Empty<uint>();
    }

    private sealed record FrameRef(FrameSlot Buf, int W, int H);

    /// <summary>Whether a pump thread owns the frames. A host that paints from <see cref="Pixels"/>
    /// has to keep driving <see cref="Frame"/> itself while this is false.</summary>
    public bool PumpActive => _pump is not null;

    /// <summary>Size of the newest published frame, which is what a host blits.</summary>
    public int PublishedWidth => _pump is null ? _outW : Volatile.Read(ref _pubW);
    public int PublishedHeight => _pump is null ? _outH : Volatile.Read(ref _pubH);

    /// <summary>
    /// Draws frames on a dedicated thread until the renderer is disposed or <see cref="StopPump"/> is
    /// called. The D3D11 immediate context belongs to the thread that renders with it, so a device
    /// made on the caller's thread is released here and rebuilt by the pump: that costs one device
    /// creation and moves the whole frame pipeline off the UI thread, which is the point.
    /// </summary>
    public void StartPump()
    {
        if (!PumpEnabled) return;
        lock (_gate)
        {
            if (_pump is not null || _stopping) return;
            ReleaseGpu();
            _gpuThread = -1;
            // The host may have drawn its last frame on its own thread, leaving nothing dirty, and it
            // still has to get one frame out of the pump to paint.
            Dirty = true;
            _wake = new ManualResetEvent(false);
            _published = new ManualResetEvent(false);
            _stopping = false;
            PumpFault = null;
            var t = new Thread(PumpLoop) { IsBackground = true, Name = "BkCad.Render" };
            _pump = t;
            t.Start();
        }
    }

    /// <summary>Stops the pump and lets it release what it owns on its own thread. Idempotent.</summary>
    public void StopPump()
    {
        Thread? t;
        lock (_gate)
        {
            t = _pump;
            if (t is null) return;
            _pump = null;
            _stopping = true;
        }
        _wake?.Set();
        if (t != Thread.CurrentThread) t.Join(10_000);
        _wake?.Dispose();
        _wake = null;
        _published?.Dispose();
        _published = null;
        _stopping = false;
    }

    private void PumpLoop()
    {
        var wake = _wake;
        if (wake is null) return;
        while (!_stopping)
        {
            var due = Dirty || Camera.Animating;
            QuietWait(wake, due ? PumpPeriodMs : Timeout.Infinite);
            if (_stopping) break;
            lock (_gate)
            {
                // Reset inside the gate, after the wake that got us here: a request that arrives
                // during the frame leaves both the event and Dirty set, so the next loop runs at once.
                wake.Reset();
                if (!Lost)
                {
                    try
                    {
                        if (_warmGpu)
                        {
                            _warmGpu = false;
                            if (_gpu is null && _gpuFaster is null && Backend != BackendMode.Cpu && _gpuThread < 0)
                            {
                                _gpuThread = Environment.CurrentManagedThreadId;
                                EnsureGpu();
                            }
                        }
                        Frame(Now());
                    }
                    catch (Exception e)
                    {
                        // An unhandled exception on this thread would take the process down instead of
                        // the dialog the UI thread's draw produced. Stop drawing, keep the last frame
                        // on screen, and let the host report it: PumpFault is what the tests assert on.
                        Lost = true;
                        PumpFault = e;
                    }
                }
            }
        }
        // The pump is the thread that made the device, so it releases it too.
        lock (_gate)
        {
            ReleaseGpu();
            _pool?.Dispose();
            _pool = null;
        }
    }

    /// <summary>The exception that stopped the pump, if it stopped. The view keeps the last frame.</summary>
    internal Exception? PumpFault { get; private set; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint ms);

    /// <summary>Waits on the kernel event rather than WaitHandle.WaitOne: on an STA thread that pumps
    /// window messages, which would re-enter the paint path (the same reason BandPool waits quietly).</summary>
    private static void QuietWait(ManualResetEvent? e, int ms)
    {
        if (e is null) return;
        var h = e.SafeWaitHandle.DangerousGetHandle();
        WaitForSingleObject(h, ms < 0 ? uint.MaxValue : (uint)ms);
        GC.KeepAlive(e);
    }

    private void WakePump() => _wake?.Set();

    // ---- publishing ----

    /// <summary>
    /// Points the output buffer at the slot this frame will be published into, so publishing records a
    /// reference instead of copying a finished image: at 3200x1800 that copy is a fifth of the frame.
    /// Called with the gate held, before anything is written. The host blits only the newest published
    /// slot, and the one picked here is the one published two frames ago, so it is never in use.
    /// </summary>
    private void BeginSlot()
    {
        var n = _outW * _outH;
        if (n <= 0) { _next = -1; return; }
        var i = (_slot + 1) % _slots.Length;
        var s = _slots[i];
        if (s.Px.Length != n) s.Px = new uint[n];
        _outPixels = s.Px;
        _next = i;
    }

    /// <summary>
    /// Swaps the frame's slot in as the paint source. No pixel moves: <see cref="BeginSlot"/> drew the
    /// frame into this array, and it is the array the host reads next. The copy is the fallback for a
    /// frame that was drawn before the slot was chosen, which is a re-entrant resize inside a frame.
    /// </summary>
    private void Publish()
    {
        var n = _outW * _outH;
        if (n <= 0 || _next < 0) return;
        var s = _slots[_next];
        if (!ReferenceEquals(s.Px, _outPixels))
        {
            if (s.Px.Length != n) s.Px = new uint[n];
            Array.Copy(_outPixels, 0, s.Px, 0, n);
        }
        _slot = _next;
        lock (_pubLock)
        {
            _frame = new FrameRef(s, _outW, _outH);
            Volatile.Write(ref _pubW, _outW);
            Volatile.Write(ref _pubH, _outH);
        }
        _published?.Set();
    }

    /// <summary>
    /// Copies the newest published frame into a BGRA surface, <paramref name="stride"/> uints per row
    /// (pass the renderer's width for a packed one). Without a pump this reads the live output buffer,
    /// so a host has one paint path either way. False when nothing is published yet or the surface is
    /// too small for the published size, which is the host's cue to reallocate and repaint.
    /// </summary>
    public bool CopyPublished(Span<uint> dst, int stride)
    {
        if (_pump is null)
        {
            if (_outPixels.Length < _outW * _outH) return false;
            return CopyInto(dst, _outPixels, _outW, _outH, stride);
        }
        lock (_pubLock)
        {
            var f = _frame;
            return f != null && CopyInto(dst, f.Buf.Px, f.W, f.H, stride);
        }
    }

    private static bool CopyInto(Span<uint> dst, uint[] src, int w, int h, int stride)
    {
        if (dst.Length < (h - 1) * stride + w) return false;
        if (stride == w)
        {
            src.AsSpan(0, w * h).CopyTo(dst);
            return true;
        }
        for (var y = 0; y < h; y++) src.AsSpan(y * w, w).CopyTo(dst.Slice(y * stride, w));
        return true;
    }

    /// <summary>
    /// Blocks until the pump has published a frame newer than the one standing now, which is how a
    /// host (an export, a test) waits for the frame it just asked for. False when no pump is running
    /// or nothing arrived in time. Only ever waits on the publish event, never on the gate, so it
    /// cannot keep the pump from producing the frame it is looking for.
    /// </summary>
    public bool WaitForPublishedFrame(int timeoutMs = 2000)
    {
        var e = _published;
        if (_pump is null || e is null) return false;
        FrameRef? seen;
        lock (_pubLock) seen = _frame;
        var until = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < until)
        {
            QuietWait(e, 20);
            FrameRef? now;
            lock (_pubLock) now = _frame;
            if (!ReferenceEquals(now, seen)) return true;
        }
        return false;
    }

    // ---- sizing ----

    /// <summary>Applies a size or scale change, then waits for the pump's frame at the new size, so a
    /// resize repaints what the host asked for instead of stretching the previous frame.</summary>
    private void ApplySize()
    {
        lock (_gate)
        {
            _awaitPublish = false;
            ApplyRenderSize();
            if (_awaitPublish)
            {
                _awaitPublish = false;
                _published?.Reset();
                WakePump();
            }
        }
        if (_pump is not null) QuietWait(_published, PumpResizeWaitMs);
    }

    // ---- frame camera ----

    /// <summary>
    /// Copies the host's camera into the one a frame draws with. The host mutates <see cref="Camera"/>
    /// from its own thread between frames; the pump promotes it at the frame boundary, so every frame
    /// is drawn from one consistent state and a change made during a frame lands on the next. Every
    /// value here is a double or a struct, so a torn read costs a wrong-looking frame, not a crash.
    /// </summary>
    private void PromoteFrame()
    {
        var c = Camera;
        var f = _cam;
        f.Target = c.Target;
        f.Distance = c.Distance;
        f.Rot = c.Rot;
        f.Ortho = c.Ortho;
        f.Fov = c.Fov;
        f.Width = c.Width;
        f.Height = c.Height;
        f.SceneRadius = c.SceneRadius;
        f.SceneBounds = c.SceneBounds;
    }
}
