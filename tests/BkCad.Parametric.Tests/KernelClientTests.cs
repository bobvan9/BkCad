// Ported from reference/everything/src/parametric/tests/kernel-client.test.ts (AGPL-3.0-only).
// The main-thread side of the geometry worker protocol, against a fake worker:
// a dead, aborted or hung worker is replaced and nothing waits forever.

using BkCad.Parametric.Kernel;

namespace BkCad.Parametric.Tests;

public class KernelClientTests
{
    private sealed class FakeWorker : IKernelWorker
    {
        public Action<KernelWorkerResponse>? OnMessage { get; set; }
        public Action<string?>? OnError { get; set; }
        public Action? OnMessageError { get; set; }
        public List<KernelWorkerRequest> Sent { get; } = new();
        public bool Terminated { get; private set; }

        public void PostMessage(KernelWorkerRequest msg) => Sent.Add(msg.Clone());
        public void Terminate() => Terminated = true;

        public void Reply(KernelWorkerResponse r) => OnMessage?.Invoke(r);

        /// <summary>Answers every request of a type that has not been answered yet.</summary>
        public void Answer(string type) => Answer(type, true);

        public void Answer(string type, object? result)
        {
            foreach (var m in Sent.Where(m => m.Type == type).ToList()) Reply(new KernelWorkerResponse { Id = m.Id, Ok = true, Result = result });
        }

        public void Crash(string? message = "boom") => OnError?.Invoke(message);
    }

    private sealed class FakeTimers : IKernelTimers
    {
        private sealed class Timer
        {
            public double Next;
            public int Ms;
            public Action Tick = () => { };
            public bool Active = true;
        }

        private readonly List<Timer> timers = new();
        private double now;

        public double Now => now;

        public IDisposable SetInterval(int ms, Action tick)
        {
            var t = new Timer { Next = now + ms, Ms = ms, Tick = tick };
            timers.Add(t);
            return new Disposable(() => t.Active = false);
        }

        public int Count => timers.Count(t => t.Active);

        public void Advance(double ms)
        {
            var end = now + ms;
            while (true)
            {
                var due = timers.Where(t => t.Active && t.Next <= end).OrderBy(t => t.Next).FirstOrDefault();
                if (due == null) break;
                now = due.Next;
                due.Next += due.Ms;
                due.Tick();
            }
            now = end;
        }

        private sealed class Disposable : IDisposable
        {
            private readonly Action a;
            public Disposable(Action a) => this.a = a;
            public void Dispose() => a();
        }
    }

    private sealed class SetupResult
    {
        public required KernelClient Client;
        public required List<FakeWorker> Workers;
        public required List<(string Reason, bool Building)> Restarts;
        public required FakeTimers Timers;
        public FakeWorker Last => Workers[^1];
    }

    private static SetupResult Setup(FakeTimers? timers = null, double stallMs = 30_000, double hangMs = 10 * 60_000, double recycleBytes = 1073741824)
    {
        var workers = new List<FakeWorker>();
        var restarts = new List<(string, bool)>();
        var usedTimers = timers ?? new FakeTimers();
        var client = new KernelClient(new KernelClientOptions
        {
            CreateWorker = () =>
            {
                var w = new FakeWorker();
                workers.Add(w);
                return w;
            },
            StallMs = stallMs,
            HangMs = hangMs,
            RecycleBytes = recycleBytes,
            Timers = usedTimers,
        });
        client.OnRestart = (reason, building) => restarts.Add((reason, building));
        return new SetupResult { Client = client, Workers = workers, Restarts = restarts, Timers = usedTimers };
    }

    private static BuildRequest Req(double upTo) => new() { UpTo = (int)upTo, Quality = 1 };

    private static async Task Flush() => await Task.Yield();

    private static AsmPartBuild Part(string key) => new() { Key = key };

    private static AsmSceneItem Item(string p) => new()
    {
        Part = p,
        M = new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0 },
        Name = p,
        Color = "#888888",
    };

    [Fact]
    public async Task RejectsRequestsInFlightAndRestartsWhenTheWorkerDies()
    {
        var s = Setup();
        s.Last.Answer("init");
        await s.Client.Ready;
        var measure = s.Client.Measure(MeasureTarget.Face(0), MeasureTarget.Face(1));
        var build = s.Client.Build(Req(1));
        s.Workers[0].Crash("Out of memory");
        await Assert.ThrowsAsync<KernelRestartError>(() => measure);
        var buildErr = await Assert.ThrowsAsync<KernelRestartError>(() => build);
        Assert.Matches("restarted because of an error [(]Out of memory[)]", buildErr.Message);
        Assert.True(s.Workers[0].Terminated);
        Assert.Equal(2, s.Workers.Count);
        Assert.Equal("init", s.Workers[1].Sent[0].Type);
        Assert.Equal(new (string, bool)[] { ("of an error (Out of memory)", true) }, s.Restarts.ToArray());
        // The new worker serves later requests.
        var mass = s.Client.MassProperties();
        s.Workers[1].Answer("mass", null);
        Assert.Null(await mass);
    }

    [Fact]
    public async Task RestartsAfterAFatalAbortedKernelReply()
    {
        var s = Setup();
        s.Last.Answer("init");
        await s.Client.Ready;
        var exp = s.Client.ExportFile("step");
        var id = s.Workers[0].Sent.First(m => m.Type == "export").Id;
        s.Workers[0].Reply(new KernelWorkerResponse { Id = id, Ok = false, Error = "The geometry kernel failed", Fatal = true });
        var err = await Assert.ThrowsAsync<KernelRestartError>(() => exp);
        Assert.Equal("The geometry kernel failed", err.Message);
        Assert.Equal(2, s.Workers.Count);
        Assert.Equal(new (string, bool)[] { ("the OpenCascade kernel failed", false) }, s.Restarts.ToArray());
    }

    [Fact]
    public async Task DoesNotRestartInALoopWhenTheKernelNeverStarted()
    {
        var s = Setup();
        s.Workers[0].Crash("wasm failed to load");
        var err = await Assert.ThrowsAsync<Exception>(() => s.Client.Ready);
        Assert.Matches("wasm failed to load", err.Message);
        Assert.Single(s.Workers);
        Assert.Empty(s.Restarts);
    }

    [Fact]
    public async Task RunsAQueuedRebuildOnTheNewWorker()
    {
        var s = Setup();
        s.Last.Answer("init");
        await s.Client.Ready;
        var a = s.Client.Build(Req(1));
        var b = s.Client.Build(Req(2));
        s.Workers[0].Crash();
        await Assert.ThrowsAsync<KernelRestartError>(() => a);
        await Flush();
        var sent = s.Workers[1].Sent.Where(m => m.Type == "build").ToList();
        Assert.Equal(new[] { 2 }, sent.Select(m => m.Req!.UpTo).ToArray());
        var second = new BuildResult { Ms = 2 };
        s.Workers[1].Answer("build", second);
        Assert.Same(second, await b);
    }

    [Fact]
    public async Task ReportsARequestThatStopsAnsweringAndGivesUpOnItMuchLater()
    {
        var timers = new FakeTimers();
        var s = Setup(timers, stallMs: 1000, hangMs: 10_000);
        var stalls = new List<bool>();
        s.Client.OnStall = st => stalls.Add(st);
        s.Last.Answer("init");
        await s.Client.Ready;
        // A slow request that does answer: reported, then cleared.
        var slow = s.Client.MassProperties();
        timers.Advance(1500);
        Assert.Equal(new[] { true }, stalls.ToArray());
        s.Workers[0].Answer("mass", null);
        Assert.Null(await slow);
        Assert.Equal(new[] { true, false }, stalls.ToArray());
        // One that never answers: the worker is replaced after hangMs.
        var hung = s.Client.Build(Req(1));
        timers.Advance(9000);
        Assert.Single(s.Workers);
        timers.Advance(1200);
        await Assert.ThrowsAsync<KernelRestartError>(() => hung);
        Assert.Equal(2, s.Workers.Count);
        Assert.Equal(new (string, bool)[] { ("it stopped responding", true) }, s.Restarts.ToArray());
        Assert.Equal(new[] { true, false, true, false }, stalls.ToArray());
    }

    [Fact]
    public async Task RestartsOnRequestAndKeepsNoTimerRunningWhileIdle()
    {
        var timers = new FakeTimers();
        var s = Setup(timers);
        s.Last.Answer("init");
        await s.Client.Ready;
        var m = s.Client.Measure(MeasureTarget.Face(0), MeasureTarget.Face(1));
        s.Client.Restart();
        var err = await Assert.ThrowsAsync<KernelRestartError>(() => m);
        Assert.Equal("The geometry engine was restarted because it stopped responding. Try again.", err.Message);
        s.Workers[1].Answer("init");
        Assert.Equal(0, timers.Count);
    }

    [Fact]
    public async Task ReplacesAWorkerWhoseMemoryGrewFarPastWhatThePartNeedsOnceItIsIdleRebuildingThePartFirst()
    {
        // OpenCascade's booleans leak a little each time and WebAssembly memory never shrinks.
        var s = Setup(recycleBytes: 1000);
        s.Last.Answer("init");
        await s.Client.Ready;
        async Task BuildWithHeap(long heap, int upTo = 1)
        {
            var p = s.Client.Build(Req(upTo));
            var m = s.Last.Sent.Last(x => x.Type == "build");
            s.Last.Reply(new KernelWorkerResponse { Id = m.Id, Ok = true, Result = new BuildResult { Heap = heap } });
            await p;
            await Flush();
        }
        // The first build sets what the part needs: twice that is still fine, even above the limit.
        await BuildWithHeap(800);
        await BuildWithHeap(1600);
        Assert.Single(s.Workers);
        await BuildWithHeap(1700, 7);
        Assert.Equal(2, s.Workers.Count);
        Assert.True(s.Workers[0].Terminated);
        // The new worker builds the last request before anything else, and nobody is told of a restart.
        Assert.Equal(new[] { "init", "build" }, s.Workers[1].Sent.Select(m => m.Type).ToArray());
        Assert.Equal(7, s.Workers[1].Sent[1].Req!.UpTo);
        Assert.Empty(s.Restarts);
        // A part that needs that much memory from the start is not rebuilt over and over.
        s.Workers[1].Answer("init");
        s.Workers[1].Reply(new KernelWorkerResponse { Id = s.Workers[1].Sent[1].Id, Ok = true, Result = new BuildResult { Heap = 1500 } });
        await Flush();
        await BuildWithHeap(2900);
        Assert.Equal(2, s.Workers.Count);
    }

    [Fact]
    public async Task AsksForARebuildWhenTheReplacingWorkerDiesDuringItsOwnFirstBuild()
    {
        // Nobody waits on that build, so nobody would try it again.
        var s = Setup(recycleBytes: 1000);
        s.Last.Answer("init");
        await s.Client.Ready;
        var p = s.Client.Build(Req(1));
        s.Workers[0].Answer("build", new BuildResult { Heap = 500 });
        await p;
        await Flush();
        p = s.Client.Build(Req(2));
        s.Workers[0].Reply(new KernelWorkerResponse
        {
            Id = s.Workers[0].Sent.Last(m => m.Type == "build").Id,
            Ok = true,
            Result = new BuildResult { Heap = 5000 },
        });
        await p;
        await Flush();
        Assert.Equal(2, s.Workers.Count);
        s.Workers[1].Crash();
        Assert.Equal(new (string, bool)[] { ("of an error (boom)", false) }, s.Restarts.ToArray());
    }

    [Fact]
    public async Task WaitsForRequestsInFlightBeforeReplacingTheWorker()
    {
        var s = Setup(recycleBytes: 1000);
        s.Last.Answer("init");
        await s.Client.Ready;
        var p = s.Client.Build(Req(1));
        s.Workers[0].Answer("build", new BuildResult { Heap = 500 });
        await p;
        await Flush();
        var mass = s.Client.MassProperties();
        p = s.Client.Build(Req(2));
        s.Workers[0].Reply(new KernelWorkerResponse
        {
            Id = s.Workers[0].Sent.Last(m => m.Type == "build").Id,
            Ok = true,
            Result = new BuildResult { Heap = 5000 },
        });
        await p;
        await Flush();
        Assert.Single(s.Workers);
        s.Workers[0].Answer("mass", null);
        Assert.Null(await mass);
    }

    [Fact]
    public async Task ReplacesAWorkerAnAssemblyGrewTooBigOnceItIsIdleGivingTheNewOneThePartsAndTheirPlacesFirst()
    {
        var s = Setup(recycleBytes: 1000);
        s.Last.Answer("init");
        await s.Client.Ready;
        async Task Asm(AsmRequest r, long heap)
        {
            var p = s.Client.Assembly<object?>(r);
            var m = s.Last.Sent.Last(x => x.Type == "asm");
            s.Last.Reply(new KernelWorkerResponse { Id = m.Id, Ok = true, Result = true, Heap = heap });
            await p;
            await Flush();
        }
        var generation = s.Client.Generation;
        await Asm(new AsmRequest { Op = "build", Parts = new List<AsmPartBuild> { Part("a"), Part("b"), Part("c") } }, 600);
        await Asm(new AsmRequest { Op = "scene", Items = new List<AsmSceneItem> { Item("a"), Item("b") } }, 600);
        await Asm(new AsmRequest { Op = "drop", Keep = new List<string> { "a", "b" } }, 600);
        await Asm(new AsmRequest { Op = "interference" }, 1100);
        Assert.Single(s.Workers);
        // Not while another request is waiting: once the worker is idle.
        var mass = s.Client.Assembly<AsmMassResult>(new AsmRequest { Op = "mass", Densities = new List<double> { 1, 1 } });
        await Asm(new AsmRequest { Op = "interference" }, 5000);
        Assert.Single(s.Workers);
        var m = s.Workers[0].Sent.Where(x => x.Type == "asm").Last(x => x.Asm!.Op == "mass");
        s.Workers[0].Reply(new KernelWorkerResponse { Id = m.Id, Ok = true, Result = new AsmMassResult { Volume = 1 }, Heap = 5000 });
        Assert.Equal(1, (await mass).Volume);
        await Flush();
        Assert.Equal(2, s.Workers.Count);
        Assert.True(s.Workers[0].Terminated);
        // The new worker builds the parts still used and places them before anything else.
        var sent = s.Workers[1].Sent;
        Assert.Equal(new[] { "init", "asm", "asm" }, sent.Select(x => x.Type).ToArray());
        Assert.Equal("build", sent[1].Asm!.Op);
        Assert.Equal(new[] { "a", "b" }, sent[1].Asm!.Parts!.Select(p => p.Key).ToArray());
        Assert.Equal("scene", sent[2].Asm!.Op);
        Assert.Equal(new[] { "a", "b" }, sent[2].Asm!.Items!.Select(i => i.Part).ToArray());
        // To the assembly it is the same worker: nothing to rebuild, nobody told of a restart.
        Assert.Equal(generation, s.Client.Generation);
        Assert.Empty(s.Restarts);
    }

    [Fact]
    public async Task RebuildsThePartNotTheAssemblyInAWorkerReplacedAfterTheAssemblyClosed()
    {
        var s = Setup(recycleBytes: 1000);
        s.Last.Answer("init");
        await s.Client.Ready;
        var p = s.Client.Assembly<object?>(new AsmRequest { Op = "build", Parts = new List<AsmPartBuild> { Part("a") } });
        s.Last.Reply(new KernelWorkerResponse { Id = s.Last.Sent.First(x => x.Type == "asm").Id, Ok = true, Result = true, Heap = 500 });
        await p;
        await Flush();
        _ = s.Client.Assembly<object?>(new AsmRequest { Op = "drop", Keep = new List<string>() });
        s.Last.Answer("asm", true);
        await Flush();
        var b = s.Client.Build(Req(3));
        s.Last.Reply(new KernelWorkerResponse { Id = s.Last.Sent.Last(x => x.Type == "build").Id, Ok = true, Result = new BuildResult { Heap = 5000 } });
        await b;
        await Flush();
        Assert.Equal(2, s.Workers.Count);
        Assert.Equal(new[] { "init", "build" }, s.Workers[1].Sent.Select(x => x.Type).ToArray());
    }

    [Fact]
    public async Task SendsImportedFileDataToTheWorkerOnceAndOnlyReferencesItAfterwards()
    {
        var s = Setup();
        s.Last.Answer("init");
        await s.Client.Ready;
        var big = string.Concat(Enumerable.Repeat("ISO-10303-21;", 1000));
        async Task BuildWith(Dictionary<string, string> blobs)
        {
            var req = Req(1);
            req.Blobs = new Dictionary<string, string>(blobs);
            var p = s.Client.Build(req);
            s.Last.Answer("build", new BuildResult());
            await p;
            await Flush();
        }
        await BuildWith(new Dictionary<string, string> { ["a"] = big });
        await BuildWith(new Dictionary<string, string> { ["a"] = big });
        // A second import: only the new file goes over.
        await BuildWith(new Dictionary<string, string> { ["a"] = big, ["b"] = "B" });
        // The first one deleted (still undoable), then brought back by undo.
        await BuildWith(new Dictionary<string, string> { ["b"] = "B" });
        await BuildWith(new Dictionary<string, string> { ["a"] = big, ["b"] = "B" });
        // Same id, other content (another part opened).
        await BuildWith(new Dictionary<string, string> { ["a"] = "other", ["b"] = "B" });
        var sent0 = s.Workers[0].Sent.Where(m => m.Type == "build").ToList();
        Assert.Equal(
            new (string, string)[]
            {
                ("a", "a"),
                ("", "a"),
                ("b", "a,b"),
                ("", "b"),
                ("a", "a,b"),
                ("a", "a,b"),
            },
            sent0.Select(m => (string.Join(",", m.Req!.Blobs.Keys), string.Join(",", m.Blobs!))).ToArray());
        // A restarted worker gets everything again.
        s.Workers[0].Crash();
        await BuildWith(new Dictionary<string, string> { ["a"] = "other", ["b"] = "B" });
        var sent1 = s.Workers[1].Sent.Where(m => m.Type == "build").ToList();
        Assert.Single(sent1);
        Assert.Equal(new[] { "a", "b" }, sent1[0].Req!.Blobs.Keys.ToArray());
        Assert.Equal("other", sent1[0].Req!.Blobs["a"]);
        Assert.Equal("B", sent1[0].Req!.Blobs["b"]);
    }

    [Fact]
    public async Task TellsAnAssemblyToBuildItsPartsAgainAfterAResetAsAfterARestart()
    {
        var s = Setup();
        s.Last.Answer("init");
        await s.Client.Ready;
        var g = s.Client.Generation;
        var reset = s.Client.Reset();
        Assert.NotEqual(g, s.Client.Generation);
        s.Last.Answer("reset", true);
        await reset;
    }
}
