// Ported from reference/everything/src/parametric/src/kernel/client.ts (AGPL-3.0-only).
// Main-thread handle to the geometry worker. Builds are coalesced: while one
// runs, only the most recent pending request is kept, so fast edits (dragging
// a value) never queue stale work.
//
// The worker is restarted when it dies (an uncaught error, a message that
// cannot be read, or an aborted OpenCascade module) or when the user asks for
// it after a request stopped answering; requests in flight then reject with a
// KernelRestartError instead of waiting forever.
//
// In the browser the worker is a Web Worker (worker.ts); the desktop host
// supplies an IKernelWorker (for example one that runs the builder on a thread).

using BkCad.Parametric.Formats.Sldprt;

namespace BkCad.Parametric.Kernel;

/// <summary>Rejection of a request whose worker stopped and was replaced.</summary>
public sealed class KernelRestartError : Exception
{
    public KernelRestartError(string message) : base(message) { }
    public string ErrorName => "KernelRestartError";
}

/// <summary>The worker side of the protocol (a Web Worker in the browser).</summary>
public interface IKernelWorker
{
    Action<KernelWorkerResponse>? OnMessage { get; set; }
    /// <summary>An uncaught error in the worker; the message, or null when it gave none.</summary>
    Action<string?>? OnError { get; set; }
    Action? OnMessageError { get; set; }
    void PostMessage(KernelWorkerRequest msg);
    void Terminate();
}

/// <summary>Clock and interval used by the client's watchdog (browser timers by default).</summary>
public interface IKernelTimers
{
    double Now { get; }
    IDisposable SetInterval(int ms, Action tick);
}

public sealed class RealKernelTimers : IKernelTimers
{
    private readonly System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
    public double Now => watch.Elapsed.TotalMilliseconds;

    public IDisposable SetInterval(int ms, Action tick)
    {
        var timer = new System.Threading.Timer(_ => tick(), null, ms, Math.Max(1, ms));
        return new TimerHandle(timer);
    }

    private sealed class TimerHandle : IDisposable
    {
        private System.Threading.Timer? timer;
        public TimerHandle(System.Threading.Timer t) => timer = t;
        public void Dispose()
        {
            timer?.Dispose();
            timer = null;
        }
    }
}

public sealed class KernelClientOptions
{
    public Func<IKernelWorker>? CreateWorker { get; set; }
    /// <summary>A request unanswered this long is reported through OnStall.</summary>
    public double StallMs { get; set; } = 30_000;
    /// <summary>A request unanswered this long restarts the worker on its own.</summary>
    public double HangMs { get; set; } = 10 * 60_000;
    /// <summary>Kernel memory above which an idle worker is replaced (see Recycle).</summary>
    public double RecycleBytes { get; set; } = Math.Pow(2, 30);
    public IKernelTimers? Timers { get; set; }
}

/// <summary>A minimal promise: callbacks run synchronously when the promise settles, like JS microtasks.</summary>
internal sealed class JsPromise<T>
{
    private bool settled;
    private T? value;
    private Exception? error;
    private readonly List<Action<T?, Exception?>> handlers = new();

    public void Resolve(T v) => Settle(v, null);
    public void Reject(Exception e) => Settle(default, e);

    private void Settle(T? v, Exception? e)
    {
        if (settled) return;
        settled = true;
        value = v;
        error = e;
        var hs = handlers.ToList();
        handlers.Clear();
        foreach (var h in hs) h(v, e);
    }

    private void Subscribe(Action<T?, Exception?> h)
    {
        if (settled) h(value, error);
        else handlers.Add(h);
    }

    public JsPromise<TResult> Then<TResult>(Func<T, TResult> onOk, Func<Exception, TResult>? onErr = null)
    {
        var next = new JsPromise<TResult>();
        Subscribe((v, e) =>
        {
            try
            {
                if (e != null)
                {
                    if (onErr != null) next.Resolve(onErr(e));
                    else next.Reject(e);
                }
                else next.Resolve(onOk(v!));
            }
            catch (Exception ex)
            {
                next.Reject(ex);
            }
        });
        return next;
    }

    public JsPromise<T> Catch(Action<Exception> onErr)
    {
        Subscribe((_, e) =>
        {
            if (e != null)
            {
                try
                {
                    onErr(e);
                }
                catch
                {
                    /* the catch handler's own failure is dropped, as an unhandled rejection */
                }
            }
        });
        return this;
    }

    public JsPromise<T> Finally(Action onDone)
    {
        Subscribe((_, _) =>
        {
            try
            {
                onDone();
            }
            catch
            {
                /* the finally handler's own failure is dropped */
            }
        });
        return this;
    }

    public Task<T> AsTask()
    {
        var tcs = new TaskCompletionSource<T>();
        Subscribe((v, e) =>
        {
            if (e != null) tcs.TrySetException(e);
            else tcs.TrySetResult(v!);
        });
        return tcs.Task;
    }
}

public sealed class KernelClient
{
    private sealed class Pending
    {
        public Action<object?> Resolve { get; set; } = _ => { };
        public Action<Exception> Reject { get; set; } = _ => { };
        public double At { get; set; }
        public string Type { get; set; } = "";
    }

    private sealed class QueuedBuild
    {
        public BuildRequest Req { get; set; } = new();
        public List<Pending> Waiters { get; set; } = new();
    }

    private IKernelWorker worker = null!;
    private int nextId = 1;
    private readonly Dictionary<int, Pending> pending = new();
    private bool building;
    /// <summary>Whether a caller waits on the build in flight (the rebuild of a replacing worker has none).</summary>
    private bool buildAwaited;
    private QueuedBuild? queued;
    /// <summary>Imported file data the current worker already holds, by blob id.</summary>
    private Dictionary<string, string> sentBlobs = new();
    /// <summary>
    /// The body mesh the worker last sent, which a result with meshUnchanged
    /// stands for, even when the caller dropped the result that carried it
    /// (a build of a part replaced meanwhile).
    /// </summary>
    public MeshData? LastMesh { get; private set; }
    private bool started;
    /// <summary>Counts the workers started and resets: after either, the worker has none of the parts an assembly built.</summary>
    public int Generation { get; private set; }
    private bool stalled;
    private IDisposable? watchdog;
    private readonly Func<IKernelWorker> createWorker;
    private readonly double stallMs;
    private readonly double hangMs;
    private readonly double recycleBytes;
    private readonly IKernelTimers timers;
    /// <summary>The last rebuild requested, which a replacing worker builds first.</summary>
    private BuildRequest? lastReq;
    /// <summary>Kernel memory after the current worker's first build: what the part needs.</summary>
    private double baseHeap;
    private bool recycleWanted;
    /// <summary>The parts an open assembly had the worker build, and where it placed them: a replacing worker is given them again.</summary>
    private readonly Dictionary<string, AsmPartBuild> asmParts = new();
    private List<AsmSceneItem>? asmScene;

    public Task Ready { get; }
    /// <summary>Called after the worker was replaced; <c>building</c> tells whether a rebuild someone waits on was cut short.</summary>
    public Action<string, bool> OnRestart { get; set; } = (_, _) => { };
    /// <summary>Called when a request has gone unanswered for a while, and again (false) once it settles.</summary>
    public Action<bool> OnStall { get; set; } = _ => { };

    public KernelClient(KernelClientOptions? opts = null)
    {
        opts ??= new KernelClientOptions();
        createWorker = opts.CreateWorker ?? throw new InvalidOperationException("No geometry worker factory was supplied.");
        stallMs = opts.StallMs;
        // Large imports can legitimately take minutes; the user is offered a
        // restart from stallMs on, so only give up on our own much later.
        hangMs = opts.HangMs;
        recycleBytes = opts.RecycleBytes;
        timers = opts.Timers ?? new RealKernelTimers();
        Spawn();
        Ready = Call<object?>(new KernelWorkerRequest { Type = "init" }).Then(_ =>
        {
            started = true;
            return true;
        }).AsTask();
    }

    private void Spawn()
    {
        var w = createWorker();
        worker = w;
        Generation++;
        sentBlobs.Clear();
        LastMesh = null;
        baseHeap = 0;
        w.OnMessage = r =>
        {
            if (pending.TryGetValue(r.Id, out var p))
            {
                pending.Remove(r.Id);
                if (r.Ok && r.Heap is long heap && heap != 0) NoteHeap(heap);
                if (r.Ok) p.Resolve(r.Result);
                // An aborted kernel restarts the worker: the request was cut short like
                // any other one in flight then, and a rebuild is tried again (an
                // ordinary error said "Rebuild failed" and left the new worker empty).
                else p.Reject(r.Fatal == true ? new KernelRestartError(r.Error ?? "") : new Exception(r.Error ?? ""));
            }
            if (!r.Ok && r.Fatal == true) Restart("the OpenCascade kernel failed");
            CheckStall();
        };
        w.OnError = message => Died(!string.IsNullOrEmpty(message) ? $"of an error ({message})" : "it stopped unexpectedly");
        w.OnMessageError = () => Died("one of its replies could not be read");
    }

    private void Died(string reason)
    {
        // Before it ever started (the WebAssembly module failed to load) a new
        // worker would fail the same way: report it rather than loop.
        if (!started)
        {
            var err = new Exception($"The geometry engine stopped because {reason}");
            foreach (var p in pending.Values.ToList()) p.Reject(err);
            pending.Clear();
            CheckStall();
            return;
        }
        Restart(reason);
    }

    /// <summary>Replaces the worker; requests in flight reject with a KernelRestartError.</summary>
    public void Restart(string reason = "it stopped responding")
    {
        var old = worker;
        old.OnMessage = null;
        old.OnError = null;
        old.OnMessageError = null;
        old.Terminate();
        // The caller of a build cut short tries it again; a build nobody waits on
        // (a replacing worker's first) is not, so the caller must rebuild.
        var wasBuilding = building && buildAwaited;
        var err = new KernelRestartError($"The geometry engine was restarted because {reason}. Try again.");
        var calls = pending.Values.ToList();
        pending.Clear();
        Spawn();
        Call<object?>(new KernelWorkerRequest { Type = "init" }).Catch(_ => { });
        foreach (var p in calls) p.Reject(err);
        CheckStall();
        OnRestart(reason, wasBuilding);
    }

    private JsPromise<T> Call<T>(KernelWorkerRequest msg)
    {
        var id = nextId++;
        msg.Id = id;
        var promise = new JsPromise<T>();
        pending[id] = new Pending
        {
            Resolve = v => promise.Resolve(v is T t ? t : (T)v!),
            Reject = e => promise.Reject(e),
            At = timers.Now,
            Type = msg.Type,
        };
        worker.PostMessage(msg);
        Watch();
        return promise;
    }

    private void Watch()
    {
        if (watchdog != null) return;
        watchdog = timers.SetInterval((int)Math.Min(5000, stallMs / 2), CheckStall);
    }

    /// <summary>Oldest unanswered request's age; reports stalls and restarts a hung worker.</summary>
    private void CheckStall()
    {
        var oldest = double.PositiveInfinity;
        foreach (var p in pending.Values) oldest = Math.Min(oldest, p.At);
        if (double.IsPositiveInfinity(oldest))
        {
            watchdog?.Dispose();
            watchdog = null;
        }
        var age = double.IsPositiveInfinity(oldest) ? 0 : timers.Now - oldest;
        if (started && age >= hangMs)
        {
            Restart("it stopped responding");
            return;
        }
        var stalledNow = started && age >= stallMs;
        if (stalledNow != stalled)
        {
            stalled = stalledNow;
            OnStall(stalled);
        }
    }

    /// <summary>Requests a rebuild; superseded requests resolve with the newer result.</summary>
    public Task<BuildResult> Build(BuildRequest req)
    {
        var outer = new JsPromise<BuildResult>();
        var waiter = new Pending { Resolve = v => outer.Resolve((BuildResult)v!), Reject = e => outer.Reject(e) };
        if (building)
        {
            if (queued != null) queued.Waiters.Add(waiter);
            else queued = new QueuedBuild { Req = req, Waiters = new List<Pending> { waiter } };
            queued.Req = req;
            return outer.AsTask();
        }
        Run(req, new List<Pending> { waiter });
        return outer.AsTask();
    }

    private void Run(BuildRequest req, List<Pending> waiters)
    {
        building = true;
        buildAwaited = waiters.Count > 0;
        lastReq = req;
        // Imported files can be tens of MB: send each one to the worker once
        // rather than copying all of them with every rebuild.
        var fresh = new Dictionary<string, string>();
        var ids = req.Blobs.Keys.ToList();
        foreach (var k in ids)
            if (!(sentBlobs.TryGetValue(k, out var prev) && prev == req.Blobs[k])) fresh[k] = req.Blobs[k];
        sentBlobs = new Dictionary<string, string>();
        foreach (var k in ids) sentBlobs[k] = req.Blobs[k];
        var sendReq = new BuildRequest
        {
            Features = req.Features,
            UpTo = req.UpTo,
            Blobs = fresh,
            Quality = req.Quality,
            Invalid = req.Invalid,
            Preview = req.Preview,
        };
        Call<BuildResult>(new KernelWorkerRequest { Type = "build", Req = sendReq, Blobs = ids })
            .Then(res =>
            {
                if (res.MeshUnchanged != true) LastMesh = res.Mesh;
                if (res.Heap is long heap && heap != 0) NoteHeap(heap);
                foreach (var w in waiters) w.Resolve(res);
                return true;
            }, e =>
            {
                foreach (var w in waiters) w.Reject(e);
                return false;
            })
            .Finally(() =>
            {
                building = false;
                var q = queued;
                queued = null;
                if (q != null) Run(q.Req, q.Waiters);
                else if (recycleWanted) Recycle();
            });
    }

    /// <summary>Notes the kernel memory after a request: far past what the first request needed, the idle worker is replaced.</summary>
    private void NoteHeap(long heap)
    {
        if (baseHeap == 0) baseHeap = heap;
        if (heap > Math.Max(recycleBytes, 2 * baseHeap)) recycleWanted = true;
    }

    /// <summary>
    /// Replaces a worker whose kernel memory has grown far past what the part
    /// needs, while nothing waits on it. OpenCascade's booleans leak a little
    /// memory every time and WebAssembly memory never shrinks, so a long session
    /// grew the tab by gigabytes until the browser killed it or the kernel ran
    /// out. The new worker builds the last request first, so whatever is asked
    /// next finds the part as it was.
    /// </summary>
    private void Recycle()
    {
        recycleWanted = false;
        var asm = asmParts.Count > 0;
        if (pending.Count > 0 || building || (!asm && lastReq == null)) return;
        var old = worker;
        old.OnMessage = null;
        old.OnError = null;
        old.OnMessageError = null;
        old.Terminate();
        Spawn();
        Call<object?>(new KernelWorkerRequest { Type = "init" }).Catch(_ => { });
        if (!asm)
        {
            Run(lastReq!, new List<Pending>());
            return;
        }
        // An open assembly: the new worker builds its parts and places them again
        // before anything else, so to the assembly it is the worker it had (a
        // worker that dies doing so is restarted, and the assembly rebuilt).
        Generation--;
        Call<object?>(new KernelWorkerRequest { Type = "asm", Asm = new AsmRequest { Op = "build", Parts = asmParts.Values.ToList() } }).Catch(_ => { });
        if (asmScene != null) Call<object?>(new KernelWorkerRequest { Type = "asm", Asm = new AsmRequest { Op = "scene", Items = asmScene } }).Catch(_ => { });
    }

    public bool Busy => building;

    /// <summary>Drops all cached rebuild steps.</summary>
    public Task Reset()
    {
        // The worker forgets the parts an assembly built, as a new worker would.
        Generation++;
        return Call<object?>(new KernelWorkerRequest { Type = "reset" }).Then(_ => true).AsTask();
    }

    /// <summary>Hidden-line projections of the current body for drawing views.</summary>
    public Task<List<ProjectionResult>> Project(List<ProjectionRequest> views) =>
        Call<List<ProjectionResult>>(new KernelWorkerRequest { Type = "project", Views = views }).AsTask();

    public Task<MassProperties?> MassProperties() =>
        Call<MassProperties?>(new KernelWorkerRequest { Type = "mass" }).AsTask();

    /// <summary>Structural member volumes after later cuts, for the cut list (on demand: a boolean per member cut).</summary>
    public Task<WeldVolumes> WeldVolumes() =>
        Call<WeldVolumes>(new KernelWorkerRequest { Type = "weldVolumes" }).AsTask();

    /// <summary>The flat pattern of the sheet metal part as last built.</summary>
    public Task<FlatPatternResult> FlatPattern(int quality = 1) =>
        Call<FlatPatternResult>(new KernelWorkerRequest { Type = "flatPattern", Quality = quality }).AsTask();

    public Task<MeasureResult> Measure(MeasureTarget a, MeasureTarget b) =>
        Call<MeasureResult>(new KernelWorkerRequest { Type = "measure", A = a, B = b }).AsTask();

    /// <summary><c>name</c> is the part's name, written into a STEP or IGES file as its product's name.</summary>
    public Task<byte[]> ExportFile(string format, int quality = 1, string? name = null) =>
        Call<byte[]>(new KernelWorkerRequest { Type = "export", Format = format, Quality = quality, Name = name }).AsTask();

    /// <summary>The solid's boundary for the stress analysis mesher (see ModelBuilder.feaSurface).</summary>
    public Task<FeaSurface> FeaSurface(double tolerance) =>
        Call<FeaSurface>(new KernelWorkerRequest { Type = "feaSurface", Tolerance = tolerance }).AsTask();

    public Task<string> ExportBrep() =>
        Call<string>(new KernelWorkerRequest { Type = "export", Format = "brep", Quality = 1 }).AsTask();

    /// <summary>Converts a SolidWorks part file to STEP text. Rejects with a readable message.</summary>
    public Task<SolidWorksImport> ConvertSolidWorks(byte[] data, string name) =>
        Call<SolidWorksImport>(new KernelWorkerRequest { Type = "convertSolidWorks", Data = data, Name = name }).AsTask();

    /// <summary>Converts an IGES file to STEP text. Rejects with a readable message.</summary>
    public Task<IgesImport> ConvertIges(string text, string name) =>
        Call<IgesImport>(new KernelWorkerRequest { Type = "convertIges", Text = text, Name = name }).AsTask();

    /// <summary>Returns null when the STEP text imports cleanly, else an error message.</summary>
    public Task<string?> CheckImport(string text) =>
        Call<string?>(new KernelWorkerRequest { Type = "checkImport", Format = "step", Text = text }).AsTask();

    /// <summary>Assembly requests: building parts, placing components, interference, mass (see AssemblyBuilder).</summary>
    public Task<T> Assembly<T>(AsmRequest req)
    {
        if (req.Op == "build" && req.Parts != null)
        {
            foreach (var p in req.Parts) asmParts[p.Key] = p;
        }
        else if (req.Op == "scene") asmScene = req.Items;
        else if (req.Op == "drop")
        {
            var keep = new HashSet<string>(req.Keep ?? new List<string>());
            foreach (var k in asmParts.Keys.ToList())
                if (!keep.Contains(k)) asmParts.Remove(k);
            // Dropping every part closes the assembly.
            if (keep.Count == 0) asmScene = null;
        }
        // Assembly requests grow the kernel's memory too (interference, placed solids): once
        // nothing else is waiting, a worker grown too big is replaced as after a part build.
        return Call<T>(new KernelWorkerRequest { Type = "asm", Asm = req })
            .Finally(() =>
            {
                if (recycleWanted && !building && pending.Count == 0) Recycle();
            }).AsTask();
    }

    /// <summary>Development builds: makes the worker fail on purpose (tests of recovery).</summary>
    public Task DebugFail(string mode) =>
        Call<object?>(new KernelWorkerRequest { Type = "debugFail", Mode = mode }).Then(_ => true).AsTask();
}
