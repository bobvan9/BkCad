// Ported from reference/everything/src/parametric/tests/cam-client.test.ts (AGPL-3.0-only).
// The CAM worker client with a stand-in worker: errors and shutting down.

using BkCad.Parametric.Cam;

namespace BkCad.Parametric.Tests;

public class CamClientTests
{
    /// <summary>A worker that answers each request with `reply` (or never, when it returns null).</summary>
    private sealed class FakeWorker : ICamWorker
    {
        private readonly Func<CamWorkerRequest, CamWorkerResponse?> reply;
        public Action<CamWorkerResponse>? OnMessage { get; set; }
        public Action<string?>? OnError { get; set; }
        public bool Terminated { get; private set; }

        public FakeWorker(Func<CamWorkerRequest, CamWorkerResponse?> reply) => this.reply = reply;

        public void PostMessage(CamWorkerRequest msg)
        {
            var r = reply(msg);
            if (r == null) return;
            // Like queueMicrotask: the answer arrives after the current call returns.
            ThreadPool.QueueUserWorkItem(_ =>
            {
                if (!Terminated) OnMessage?.Invoke(r);
            });
        }

        public void Terminate() => Terminated = true;
    }

    private static GenerateJob Job() => new();

    [Fact]
    public async Task PassesOnMessagesWrittenForTheUserAndMarksInternalErrors()
    {
        var error = "";
        var user = true;
        var client = new CamClient(() => new FakeWorker(m => new CamWorkerResponse { Id = m.Id, Type = "error", Error = error, User = user }));
        error = "Pick the floor faces of the pockets.";
        var first = await Assert.ThrowsAsync<CamEngineError>(() => client.Generate(Job()));
        Assert.Equal("Pick the floor faces of the pockets.", first.Message);
        Assert.True(first.User);
        error = "Cannot read properties of undefined (reading 'x')";
        user = false;
        var e = await Assert.ThrowsAsync<CamEngineError>(() => client.Generate(Job()));
        Assert.Matches("^The CAM engine ran into a problem", e.Message);
        Assert.Contains("reading 'x'", e.Message);
        Assert.False(e.User);
    }

    [Fact]
    public async Task RejectsRequestsStillWaitingWhenItIsDisposed()
    {
        var worker = new FakeWorker(_ => null);
        var client = new CamClient(() => worker);
        var p = client.Generate(Job());
        client.Dispose();
        await Assert.ThrowsAsync<CamCancelled>(() => p);
        Assert.True(worker.Terminated);
        Assert.False(client.Busy);
    }
}
