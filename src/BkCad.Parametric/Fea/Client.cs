// Ported from reference/everything/src/parametric/src/fea/client.ts and worker.ts (AGPL-3.0-only).
// The interface side of the stress analysis worker, and the worker itself:
// requests run one at a time; cancelling stops the worker (a computation in
// progress cannot be interrupted otherwise) and the next request starts a new
// one, which meshes again. The worker keeps the last mesh, so a study changed
// without changing the part or the mesh size is solved again without meshing.

namespace BkCad.Parametric.Fea;

public sealed class FeaWorkerRequest
{
    public int Id { get; set; }
    /// <summary>"mesh" or "solve".</summary>
    public string Type { get; set; } = "";
    // mesh
    public FeaSurfaceData? Surface { get; set; }
    public double Size { get; set; }
    /// <summary>The smallest element size to go down to where the walls are thinner than Size.</summary>
    public double? Min { get; set; }
    // solve
    public StaticInput? Input { get; set; }
    /// <summary>The arrays moved to the worker rather than copied.</summary>
    public object[]? Transfer { get; set; }
}

public sealed class FeaWorkerResponse
{
    public int Id { get; set; }
    /// <summary>"ready", "progress", "done" or "error".</summary>
    public string Type { get; set; } = "";
    public string Stage { get; set; } = "";
    public double Value { get; set; }
    public object? Result { get; set; }
    public string Error { get; set; } = "";
    public bool User { get; set; }
    /// <summary>The arrays moved back from the worker rather than copied.</summary>
    public object[]? Transfer { get; set; }
}

public interface IFeaWorker
{
    Action<FeaWorkerResponse>? OnMessage { get; set; }
    Action<string?>? OnError { get; set; }
    void PostMessage(FeaWorkerRequest request);
    void Terminate();
}

public sealed class FeaCancelled : Exception
{
    public FeaCancelled() : base("Cancelled") { }
}

/// <summary>An error from the worker; `User`: its message is written for the user (else an internal failure).</summary>
public sealed class FeaEngineError : Exception
{
    public bool User { get; }
    public FeaEngineError(string message, bool user) : base(user ? message : $"The analysis ran into a problem ({message})")
    {
        User = user;
    }
}

public sealed class FeaClient : IDisposable
{
    private sealed class Pending
    {
        public Action<object?> Resolve = null!;
        public Action<Exception> Reject = null!;
        public Action<string, double>? Progress;
    }

    private readonly Func<IFeaWorker> _create;
    private IFeaWorker? _worker;
    private int _nextId = 1;
    private readonly Dictionary<int, Pending> _pending = new();
    /// <summary>Whether the worker holds a mesh (a new worker has none).</summary>
    public bool Meshed { get; private set; }

    public FeaClient(Func<IFeaWorker>? create = null)
    {
        _create = create ?? (() => new FeaWorkerHost());
    }

    private IFeaWorker Ensure()
    {
        if (_worker != null) return _worker;
        var w = _create();
        var started = false;
        w.OnMessage = r =>
        {
            started = true;
            if (r.Type == "ready") return;
            if (!_pending.TryGetValue(r.Id, out var p)) return;
            if (r.Type == "progress") { p.Progress?.Invoke(r.Stage, r.Value); return; }
            _pending.Remove(r.Id);
            if (r.Type == "done") p.Resolve(r.Result);
            else p.Reject(new FeaEngineError(r.Error, r.User));
        };
        w.OnError = msg =>
        {
            // A worker that never started could not load its code (offline, or the app was updated): not the part's fault.
            var detail = string.IsNullOrEmpty(msg) ? "" : $" ({msg})";
            Fail(new Exception(started
                ? $"The analysis stopped{detail}. The part may be too large for this mesh size: try a coarser mesh."
                : $"The analysis could not start{detail}. Check the connection and reload the page."));
        };
        _worker = w;
        Meshed = false;
        return w;
    }

    private async Task<T> Send<T>(FeaWorkerRequest request, Action<string, double>? progress = null, object[]? transfer = null)
    {
        var w = Ensure();
        var id = _nextId++;
        request.Id = id;
        request.Transfer = transfer ?? Array.Empty<object>();
        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = new Pending
        {
            Resolve = v => tcs.TrySetResult(v),
            Reject = e => tcs.TrySetException(e),
            Progress = progress,
        };
        w.PostMessage(request);
        return (T)(await tcs.Task)!;
    }

    /// <summary>
    /// Meshes the surface in the worker, finer down to `min` where its walls need it (the stats give the size
    /// used); its arrays are moved there (they are empty here afterwards).
    /// </summary>
    public async Task<FeaMeshInfo> Mesh(FeaSurfaceData surface, double size, Action<string, double>? progress = null, double? min = null)
    {
        Meshed = false;
        var info = await Send<FeaMeshInfo>(
            new FeaWorkerRequest { Type = "mesh", Surface = surface, Size = size, Min = min ?? size },
            progress,
            new object[] { surface.Positions, surface.Indices, surface.TriFace });
        Meshed = true;
        return info;
    }

    public Task<FeaSolution> Solve(StaticInput input, Action<string, double>? progress = null)
        => Send<FeaSolution>(new FeaWorkerRequest { Type = "solve", Input = input }, progress);

    /// <summary>Stops whatever is running (its promise rejects with FeaCancelled); the mesh goes with the worker.</summary>
    public void Cancel()
    {
        if (_pending.Count == 0) return;
        Fail(new FeaCancelled());
    }

    private void Fail(Exception e)
    {
        _worker?.Terminate();
        _worker = null;
        Meshed = false;
        var all = _pending.Values.ToList();
        _pending.Clear();
        foreach (var p in all) p.Reject(e);
    }

    public bool Busy => _pending.Count > 0;

    public void Dispose() => Fail(new FeaCancelled());
}

/// <summary>
/// The stress analysis worker run in this process: meshes the part and solves
/// studies away from the interface. It keeps the last mesh, so a study changed
/// without changing the part or the mesh size is solved again without meshing.
/// </summary>
public sealed class FeaWorkerHost : IFeaWorker
{
    private TetMesh? _mesh;
    private int[]? _viewMap;
    private Action<FeaWorkerResponse>? _onMessage;
    private bool _announced;
    private bool _terminated;
    private readonly object _gate = new();

    public Action<FeaWorkerResponse>? OnMessage
    {
        get => _onMessage;
        set
        {
            _onMessage = value;
            if (value != null && !_announced)
            {
                _announced = true;
                Emit(new FeaWorkerResponse { Id = 0, Type = "ready" });
            }
        }
    }

    public Action<string?>? OnError { get; set; }

    private void Emit(FeaWorkerResponse response)
    {
        lock (_gate)
        {
            if (_terminated) return;
            _onMessage?.Invoke(response);
        }
    }

    public void PostMessage(FeaWorkerRequest msg)
    {
        Task.Run(() => Handle(msg));
    }

    private void Handle(FeaWorkerRequest msg)
    {
        var id = msg.Id;
        void Progress(string stage, double value) => Emit(new FeaWorkerResponse { Id = id, Type = "progress", Stage = stage, Value = value });
        try
        {
            if (msg.Type == "mesh")
            {
                _mesh = null;
                var surf = new SurfaceIndex(msg.Surface!);
                var size = msg.Size;
                _mesh = Mesher.MeshWalls(surf, new MeshOptions { Size = size, Min = msg.Min ?? size, Progress = Progress });
                var v = Results.MeshView(_mesh);
                _viewMap = v.Map;
                var info = v.Info;
                Emit(new FeaWorkerResponse
                {
                    Id = id, Type = "done", Result = info,
                    Transfer = new object[] { info.Nodes, info.Tris, info.TriFace, info.Lines },
                });
                return;
            }
            if (_mesh == null || _viewMap == null) throw new StudyError("Mesh the part first.");
            var res = StaticSolver.SolveStatic(_mesh, msg.Input!, Progress);
            var sol = Results.SolutionOf(_mesh, _viewMap, res, msg.Input!);
            Emit(new FeaWorkerResponse
            {
                Id = id, Type = "done", Result = sol,
                Transfer = sol.Fields.Cast<object>().ToArray(),
            });
        }
        catch (Exception e)
        {
            var user = e is StudyError || e is MeshError;
            Emit(new FeaWorkerResponse { Id = id, Type = "error", Error = e.Message, User = user });
        }
    }

    public void Terminate()
    {
        lock (_gate) { _terminated = true; }
    }
}
