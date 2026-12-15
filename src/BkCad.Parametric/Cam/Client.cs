// Ported from reference/everything/src/parametric/src/cam/client.ts and
// worker.ts (AGPL-3.0-only).
// The interface side of the CAM worker. Requests run one at a time in
// order; cancelling stops the worker (a computation in progress cannot be
// interrupted otherwise) and starts a new one, which is given the mesh again.
//
// In the browser the worker is a Web Worker; the desktop host supplies an
// ICamWorker (CamWorkerHost runs worker.ts's logic in process, or on a thread).

using System.Text.Json;
using System.Text.Json.Serialization;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Cam;

public abstract class CamWorkerRequest
{
    public int Id { get; set; }
    /// <summary>mesh | generate | simulate</summary>
    public string Type { get; set; } = "";
}

public sealed class CamMeshRequest : CamWorkerRequest
{
    public CamMeshRequest() { Type = "mesh"; }
    public string Key { get; set; } = "";
    public float[] Tris { get; set; } = Array.Empty<float>();
}

public sealed class CamGenerateRequest : CamWorkerRequest
{
    public CamGenerateRequest() { Type = "generate"; }
    public GenerateJob Job { get; set; } = new();
}

public sealed class CamSimulateRequest : CamWorkerRequest
{
    public CamSimulateRequest() { Type = "simulate"; }
    public CamSetup Setup { get; set; } = new();
    public SimulateJob Job { get; set; } = new();
}

public sealed class CamWorkerResponse
{
    public int Id { get; set; }
    /// <summary>progress | done | error</summary>
    public string Type { get; set; } = "";
    public double Value { get; set; }
    public object? Result { get; set; }
    public string Error { get; set; } = "";
    public bool User { get; set; }
}

/// <summary>The worker side of the CAM protocol (a Web Worker in the browser).</summary>
public interface ICamWorker
{
    Action<CamWorkerResponse>? OnMessage { get; set; }
    /// <summary>An uncaught error in the worker; the message, or null when it gave none.</summary>
    Action<string?>? OnError { get; set; }
    void PostMessage(CamWorkerRequest msg);
    void Terminate();
}

public sealed class CamCancelled : Exception
{
    public CamCancelled() : base("Cancelled") { }
}

/// <summary>An error from the worker; `User`: its message is written for the user (else an internal failure).</summary>
public sealed class CamEngineError : Exception
{
    public bool User { get; }

    public CamEngineError(string message, bool user) : base(user ? message : $"The CAM engine ran into a problem ({message})")
    {
        User = user;
    }
}

public sealed class CamClient
{
    private sealed class Pending
    {
        public Action<object?> Resolve { get; set; } = _ => { };
        public Action<Exception> Reject { get; set; } = _ => { };
        public Action<double>? Progress { get; set; }
    }

    private ICamWorker? worker;
    private int nextId = 1;
    private readonly Dictionary<int, Pending> pending = new();
    private (string Key, float[] Tris)? mesh;
    private string? sentKey;
    private readonly Func<ICamWorker> create;

    public CamClient(Func<ICamWorker>? create = null)
    {
        this.create = create ?? (() => new CamWorkerHost());
    }

    /// <summary>The part's triangles (model coordinates); sent to the worker before the next request.</summary>
    public void SetMesh(string key, float[] tris)
    {
        mesh = (key, tris);
    }

    public string? MeshKey => mesh?.Key;

    private ICamWorker Ensure()
    {
        if (worker != null) return worker;
        var w = create();
        w.OnMessage = r =>
        {
            if (!pending.TryGetValue(r.Id, out var p)) return;
            if (r.Type == "progress") { p.Progress?.Invoke(r.Value); return; }
            pending.Remove(r.Id);
            if (r.Type == "done") p.Resolve(r.Result);
            else p.Reject(new CamEngineError(r.Error, r.User));
        };
        w.OnError = message => Fail(new Exception($"The CAM engine stopped{(string.IsNullOrEmpty(message) ? "" : $" ({message})")}"));
        worker = w;
        sentKey = null;
        return w;
    }

    private Task<T> Send<T>(CamWorkerRequest payload, Action<double>? progress = null)
    {
        var w = Ensure();
        if (payload.Type != "mesh" && mesh != null && sentKey != mesh.Value.Key)
        {
            // A copy: the client keeps the mesh for a replacing worker.
            var id = nextId++;
            pending[id] = new Pending { Resolve = _ => { }, Reject = _ => { } };
            w.PostMessage(new CamMeshRequest { Id = id, Key = mesh.Value.Key, Tris = (float[])mesh.Value.Tris.Clone() });
            sentKey = mesh.Value.Key;
        }
        var reqId = nextId++;
        var tcs = new TaskCompletionSource<T>();
        pending[reqId] = new Pending
        {
            Resolve = v =>
            {
                if (v is T t) tcs.TrySetResult(t);
                else tcs.TrySetException(new InvalidCastException("Unexpected CAM worker result."));
            },
            Reject = e => tcs.TrySetException(e),
            Progress = progress,
        };
        payload.Id = reqId;
        w.PostMessage(payload);
        return tcs.Task;
    }

    public Task<Toolpath> Generate(GenerateJob job, Action<double>? progress = null) =>
        Send<Toolpath>(new CamGenerateRequest { Job = job }, progress);

    public Task<SimResult> Simulate(CamSetup setup, SimulateJob job, Action<double>? progress = null) =>
        Send<SimResult>(new CamSimulateRequest { Setup = setup, Job = job }, progress);

    /// <summary>Stops whatever is running or queued (their tasks fault with CamCancelled).</summary>
    public void Cancel()
    {
        if (pending.Count == 0) return;
        Fail(new CamCancelled());
    }

    private void Fail(Exception e)
    {
        worker?.Terminate();
        worker = null;
        sentKey = null;
        var all = pending.Values.ToList();
        pending.Clear();
        foreach (var p in all) p.Reject(e);
    }

    public bool Busy => pending.Count > 0;

    /// <summary>Stops the worker; requests still waiting reject with CamCancelled.</summary>
    public void Dispose()
    {
        Fail(new CamCancelled());
    }
}

/// <summary>The CAM worker's logic in process (worker.ts): keeps the part's mesh and its placement in each setup.</summary>
public sealed class CamWorkerHost : ICamWorker
{
    private static readonly JsonSerializerOptions KEY_OPTIONS = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public Action<CamWorkerResponse>? OnMessage { get; set; }
    public Action<string?>? OnError { get; set; }

    private float[]? tris;
    private readonly Dictionary<string, CamPart?> parts = new();
    private bool terminated;

    private static string PlacementKey(CamSetup s) => JsonSerializer.Serialize(new object[] { s.Axis, s.Rotation, s.Origin, s.Stock }, KEY_OPTIONS);

    private CamPart PartFor(CamSetup setup)
    {
        if (tris == null) throw new CamError("The part has no geometry to machine.");
        var key = PlacementKey(setup);
        if (!parts.ContainsKey(key))
        {
            if (parts.Count > 8) parts.Clear();
            parts[key] = Engine.PlacePart(setup, tris);
        }
        var p = parts[key];
        if (p == null) throw new CamError("The part has no geometry to machine.");
        return p;
    }

    public void PostMessage(CamWorkerRequest msg)
    {
        if (terminated) return;
        void Progress(double value) => OnMessage?.Invoke(new CamWorkerResponse { Id = msg.Id, Type = "progress", Value = value });
        try
        {
            if (msg is CamMeshRequest mesh)
            {
                tris = mesh.Tris;
                parts.Clear();
                OnMessage?.Invoke(new CamWorkerResponse { Id = msg.Id, Type = "done", Result = null });
                return;
            }
            if (msg is CamGenerateRequest gen)
            {
                var tp = Engine.GenerateFor(PartFor(gen.Job.Setup), gen.Job, Progress);
                OnMessage?.Invoke(new CamWorkerResponse { Id = msg.Id, Type = "done", Result = tp });
                return;
            }
            if (msg is CamSimulateRequest sim)
            {
                var res = Engine.SimulateFor(PartFor(sim.Setup), sim.Job, Progress);
                OnMessage?.Invoke(new CamWorkerResponse { Id = msg.Id, Type = "done", Result = res });
                return;
            }
        }
        catch (Exception e)
        {
            OnMessage?.Invoke(new CamWorkerResponse { Id = msg.Id, Type = "error", Error = e.Message, User = e is CamError });
        }
    }

    public void Terminate()
    {
        terminated = true;
    }
}
