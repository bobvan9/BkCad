// Ported from reference/everything/src/parametric/tests/fea-client.test.ts (AGPL-3.0-only).
// The stress analysis worker's interface side and the worker itself (run in
// this process with a stand-in for the worker scope): progress, results,
// errors written for the user or not, Cancel, a worker that dies, the arrays
// that are moved rather than copied.

using BkCad.Parametric.Fea;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class FeaClientTests
{
    /// <summary>A worker that runs the worker host in this process (asynchronously, like a real one).</summary>
    private sealed class LocalWorker : IFeaWorker
    {
        private readonly FeaWorkerHost _host = new();
        private bool _wired;
        public Action<FeaWorkerResponse>? OnMessage { get; set; }
        public Action<string?>? OnError { get; set; }
        public bool Terminated { get; private set; }
        public List<(FeaWorkerRequest Msg, object[] Transfer)> Posted { get; } = new();
        public List<(FeaWorkerResponse Msg, object[]? Transfer)> Replies { get; } = new();

        public void PostMessage(FeaWorkerRequest msg)
        {
            Posted.Add((msg, msg.Transfer ?? Array.Empty<object>()));
            Task.Run(() =>
            {
                if (Terminated) return;
                if (!_wired)
                {
                    _wired = true;
                    _host.OnMessage = m =>
                    {
                        Replies.Add((m, m.Transfer));
                        if (!Terminated) OnMessage?.Invoke(m);
                    };
                }
                _host.PostMessage(msg);
            });
        }

        public void Terminate()
        {
            Terminated = true;
            _host.Terminate();
        }
    }

    /// <summary>A worker that never answers.</summary>
    private sealed class SilentWorker : IFeaWorker
    {
        public Action<FeaWorkerResponse>? OnMessage { get; set; }
        public Action<string?>? OnError { get; set; }
        public bool Terminated { get; private set; }
        public void PostMessage(FeaWorkerRequest msg) { }
        public void Terminate() => Terminated = true;
    }

    private static (FeaSurfaceData Surface, List<FaceInfo> Faces) BarSurface()
    {
        var b = new ModelBuilder();
        var res = b.Build(new BuildRequest
        {
            Features = new List<Feature> { H.Sketch("s1", H.Rect(0, 0, 60, 10)), H.Extrude("f1", "s1", 10) },
            UpTo = 2, Blobs = new(), Quality = 1,
        });
        var fs = b.FeaSurface(0.05);
        return (FeaSurfaceData.From(fs), res.Faces);
    }

    [Fact]
    public async Task MeshesAndSolvesWithProgressMovingTheLargeArraysBothWays()
    {
        var workers = new List<LocalWorker>();
        var client = new FeaClient(() => { var w = new LocalWorker(); workers.Add(w); return w; });
        var (surface, faces) = BarSurface();
        var stages = new HashSet<string>();
        var info = await client.Mesh(surface, 4, (s, v) => stages.Add(s));
        Assert.True(client.Meshed);
        Assert.True(info.Stats.Elements > 0);
        Assert.Contains("Filling", stages);
        // The surface went to the worker (moved, not copied), and the mesh came back the same way.
        var sent = workers[0].Posted[0];
        Assert.Contains(surface.Positions, sent.Transfer);
        Assert.Contains(surface.Indices, sent.Transfer);
        Assert.Contains(info.Nodes, workers[0].Replies[^1].Transfer!);
        var fixedFace = faces.FindIndex(f => f.Normal is { } n0 && n0.X == -1);
        var tip = faces.FindIndex(f => f.Normal is { } n1 && n1.X == 1);
        var solving = new List<double>();
        var sol = await client.Solve(new StaticInput
        {
            E = 200000, Nu = 0.3, Density = 7.85e-9,
            Fixtures = new() { new FixtureInput { Kind = "fixed", Faces = new() { fixedFace } } },
            Loads = new() { new LoadInput { Kind = "force", Faces = new() { tip }, Total = 100, Dir = new Vec3(0, -1, 0) } },
        }, (s, v) => { if (s == "Solving") solving.Add(v); });
        Assert.Equal(6, sol.Fields.Length);
        Assert.True(sol.Summary.MaxDisplacement.Value > 0);
        Assert.Equal<object>(sol.Fields.Cast<object>(), workers[0].Replies[^1].Transfer!);
        Assert.True(solving.All(v => v >= 0 && v <= 1));
        Assert.Single(workers);
        client.Dispose();
        Assert.True(workers[0].Terminated);
    }

    [Fact]
    public async Task PassesOnTheMessagesWrittenForTheUserAndWrapsInternalFailures()
    {
        var client = new FeaClient(() => new LocalWorker());
        // An empty surface: a mesh error for the user.
        var e2 = await Assert.ThrowsAsync<FeaEngineError>(() => client.Mesh(new FeaSurfaceData(), 1));
        Assert.True(e2.User);
        Assert.Matches("no solid to mesh", e2.Message);
        Assert.False(client.Meshed);
        // Solving without a mesh (the failed one replaced the last): a study error, as it is.
        var e1 = await Assert.ThrowsAsync<FeaEngineError>(() => client.Solve(new StaticInput { E = 1, Nu = 0.3, Density = 0 }));
        Assert.True(e1.User);
        Assert.Equal("Mesh the part first.", e1.Message);
        // Damaged input (triangles naming vertices that are not there): an internal failure, said as one.
        var e3 = await Assert.ThrowsAsync<FeaEngineError>(() => client.Mesh(
            new FeaSurfaceData { Positions = new[] { 0.0, 0, 0 }, Indices = new[] { 0, 5, 9 }, TriFace = new[] { 0 } }, 1));
        Assert.Matches("^The analysis ran into a problem|no solid", e3.Message);
        client.Dispose();
    }

    [Fact]
    public async Task CancelsAtOnceTheRequestRejectsTheWorkerIsStoppedAndTheNextRequestStartsANewOne()
    {
        var workers = new List<SilentWorker>();
        var client = new FeaClient(() => { var w = new SilentWorker(); workers.Add(w); return w; });
        var p = client.Mesh(new FeaSurfaceData { Positions = new double[9], Indices = new int[3], TriFace = new int[1] }, 1);
        var q = client.Solve(new StaticInput { E = 1, Nu = 0.3, Density = 0 });
        Assert.True(client.Busy);
        client.Cancel();
        await Assert.ThrowsAsync<FeaCancelled>(() => p);
        await Assert.ThrowsAsync<FeaCancelled>(() => q);
        Assert.True(workers[0].Terminated);
        Assert.False(client.Busy);
        Assert.False(client.Meshed);
        // Cancel with nothing running leaves the worker alone.
        var r = client.Solve(new StaticInput { E = 1, Nu = 0.3, Density = 0 });
        Assert.Equal(2, workers.Count);
        client.Cancel();
        await Assert.ThrowsAsync<FeaCancelled>(() => r);
        client.Cancel();
        Assert.Equal(2, workers.Count);
    }

    [Fact]
    public void TheWorkerSaysWhenItsCodeHasLoaded()
    {
        var first = new List<FeaWorkerResponse>();
        var host = new FeaWorkerHost();
        host.OnMessage = m => first.Add(m);
        Assert.Single(first);
        Assert.Equal(0, first[0].Id);
        Assert.Equal("ready", first[0].Type);
    }

    [Fact]
    public async Task AWorkerThatCannotLoadItsCodeSaysSoNotThatThePartIsTooLarge()
    {
        var workers = new List<SilentWorker>();
        var client = new FeaClient(() => { var w = new SilentWorker(); workers.Add(w); return w; });
        var p = client.Mesh(new FeaSurfaceData { Positions = new double[9], Indices = new int[3], TriFace = new int[1] }, 1);
        workers[0].OnError!(null);
        var e = await Assert.ThrowsAsync<Exception>(() => p);
        Assert.Matches("could not start.*reload the page", e.Message);
        Assert.DoesNotMatch("coarser mesh", e.Message);
        Assert.False(client.Busy);
    }

    [Fact]
    public async Task AWorkerThatDiesFailsItsRequestsWithAdviceInsteadOfHanging()
    {
        var workers = new List<SilentWorker>();
        var client = new FeaClient(() => { var w = new SilentWorker(); workers.Add(w); return w; });
        var p = client.Solve(new StaticInput { E = 1, Nu = 0.3, Density = 0 });
        workers[0].OnMessage!(new FeaWorkerResponse { Id = 0, Type = "ready" });
        workers[0].OnError!("Uncaught RangeError: Array buffer allocation failed");
        var e = await Assert.ThrowsAsync<Exception>(() => p);
        Assert.Matches("Array buffer allocation failed.*coarser mesh", e.Message);
        Assert.True(workers[0].Terminated);
        Assert.False(client.Busy);
    }
}
