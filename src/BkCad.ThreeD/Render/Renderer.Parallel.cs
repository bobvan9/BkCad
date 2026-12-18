using System.ComponentModel;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace BkCad.ThreeD.Render;

// Row-band parallel software rasterisation. The frame is split into horizontal
// bands; one worker renderer per band replays the same pass list restricted to
// its rows. Every pixel runs the same operations in the same order as the
// single-threaded path, so the output is bit-identical.
public sealed partial class Renderer
{
    private const int ParallelMinPixels = 150_000;

    private static readonly bool ParallelEnabled = Environment.GetEnvironmentVariable("BKCAD_PARALLEL") != "0";
    private static readonly int BandCount = ReadBandCount();

    private static int ReadBandCount()
    {
        var n = Environment.ProcessorCount;
        var env = Environment.GetEnvironmentVariable("BKCAD_BANDS");
        if (int.TryParse(env, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v > 0) n = v;
        return Math.Max(1, n);
    }

    internal static bool ParallelDefault => ParallelEnabled && BandCount > 1;

    private BandPool? _pool;
    private int _drawing;
    internal bool AllowParallel = true;

    private double ScreenY(ClipPoint c) => (1 - (c.Y / c.W * 0.5 + 0.5)) * _height;

    private bool BandMissTri(ClipPoint a, ClipPoint b, ClipPoint c)
    {
        if (!_bandActive) return false;
        if (a.W <= 1e-9 || b.W <= 1e-9 || c.W <= 1e-9) return true;
        var ya = ScreenY(a);
        var yb = ScreenY(b);
        var yc = ScreenY(c);
        var lo = Math.Min(ya, Math.Min(yb, yc));
        var hi = Math.Max(ya, Math.Max(yb, yc));
        return hi + 2 < _bandY0 || lo - 2 > _bandY1;
    }

    private bool TryDrawParallel()
    {
        // The GPU already rasterised the faces, so only the overlay is left and it is not banded.
        if (_facesOnGpu) return false;
        if (!AllowParallel || !ParallelEnabled || BandCount < 2) return false;
        if (_height < 16 || _width * _height < ParallelMinPixels) return false;
        _pool ??= new BandPool(this, BandCount - 1);
        return _pool.Run(this);
    }

    private void CopyFrameState(Renderer src, int y0, int y1)
    {
        // The frame camera by reference, not the live one: every pass a band replays has to read the
        // same promoted snapshot the owner's band does, or a parallel frame is not a serial one.
        _cam = src._cam;
        Theme = src.Theme;
        DisplayStyle = src.DisplayStyle;
        ModelColor = src.ModelColor;
        Section = src.Section;
        ShowEdges = src.ShowEdges;
        PreviewCut = src.PreviewCut;
        Dpr = src.Dpr;
        _ss = src._ss;
        _width = src._width;
        _height = src._height;
        _pixels = src._pixels;
        _depth = src._depth;
        _stencil = src._stencil;
        _ghostDepth = src._ghostDepth;
        _ghostMask = src._ghostMask;
        _modelMesh = src._modelMesh;
        _previewMesh = src._previewMesh;
        _previewKind = src._previewKind;
        _faceStateData = src._faceStateData;
        _edgeStateData = src._edgeStateData;
        _faceColorData = src._faceColorData;
        _fxaaInteractive = src._fxaaInteractive;
        _fxaaPixels = src._fxaaPixels;
        _lines = src._lines;
        _points = src._points;
        _tris = src._tris;
        _solids = src._solids;
        _boxes = src._boxes;
        _bandActive = true;
        _bandY0 = y0;
        _bandY1 = y1;
    }

    private sealed class BandPool : IDisposable
    {
        private const uint WaitObject0 = 0;
        private const uint WaitTimeout = 0x102;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        private readonly Renderer[] _workers;
        private readonly Thread[] _threads;
        private readonly AutoResetEvent[] _go;
        private readonly AutoResetEvent[] _done;
        private readonly Exception?[] _errors;
        private volatile bool _stop;

        public BandPool(Renderer owner, int workerCount)
        {
            _workers = new Renderer[workerCount];
            _threads = new Thread[workerCount];
            _go = new AutoResetEvent[workerCount];
            _done = new AutoResetEvent[workerCount];
            _errors = new Exception?[workerCount];
            for (var i = 0; i < workerCount; i++)
            {
                _workers[i] = new Renderer(owner.Theme) { _isWorker = true };
                _go[i] = new AutoResetEvent(false);
                _done[i] = new AutoResetEvent(false);
                var idx = i;
                var t = new Thread(() => Loop(idx)) { IsBackground = true, Name = "BkCad.Raster." + (i + 1) };
                _threads[i] = t;
                t.Start();
            }
        }

        private void Loop(int i)
        {
            while (true)
            {
                _go[i].WaitOne();
                if (_stop) return;
                try
                {
                    _errors[i] = null;
                    _workers[i].DrawSoftware();
                }
                catch (Exception e)
                {
                    _errors[i] = e;
                }
                finally
                {
                    _done[i].Set();
                }
            }
        }

        // Waits on the kernel event directly: WaitHandle.WaitOne on an STA thread
        // pumps window messages, which would re-enter Draw() while bands are in flight.
        private static bool WaitQuiet(AutoResetEvent e, uint timeoutMs)
        {
            var h = e.SafeWaitHandle.DangerousGetHandle();
            var r = WaitForSingleObject(h, timeoutMs);
            GC.KeepAlive(e);
            if (r == WaitObject0) return true;
            if (r == WaitTimeout) return false;
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        public bool Run(Renderer owner)
        {
            var h = owner._height;
            var bands = Math.Min(_workers.Length + 1, h / 8);
            if (bands < 2) return false;
            var used = bands - 1;
            int Boundary(int k) => k * h / bands;
            for (var i = 0; i < used; i++)
                _workers[i].CopyFrameState(owner, Boundary(i + 1), Boundary(i + 2));
            for (var i = 0; i < used; i++)
                _go[i].Set();
            Exception? error = null;
            owner._bandActive = true;
            owner._bandY0 = 0;
            owner._bandY1 = Boundary(1);
            try
            {
                owner.DrawSoftware();
            }
            catch (Exception e)
            {
                error = e;
            }
            finally
            {
                owner._bandActive = false;
                owner._bandY0 = 0;
                owner._bandY1 = int.MaxValue;
            }
            for (var i = 0; i < used; i++)
            {
                if (!WaitQuiet(_done[i], 10_000))
                    throw new TimeoutException($"Band worker {i} did not finish within 10 s.");
                error ??= _errors[i];
            }
            if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
            return true;
        }

        public void Dispose()
        {
            _stop = true;
            foreach (var e in _go) e.Set();
            foreach (var t in _threads) t.Join(2000);
            foreach (var e in _go) e.Dispose();
            foreach (var e in _done) e.Dispose();
        }
    }
}
