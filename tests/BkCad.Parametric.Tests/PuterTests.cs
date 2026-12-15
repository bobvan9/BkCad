// Ported from reference/everything/src/parametric/tests/puter.test.ts (AGPL-3.0-only).
// Puter platform gateway: KV write ordering per key, session changes, SDK load
// timeout and the storage error explanations.

using System.Text.Json.Nodes;
using BkCad.Parametric.Model;
using BkCad.Parametric.Platform;

namespace BkCad.Parametric.Tests;

[Collection("Puter")]
public class PuterTests : IDisposable
{
    // afterEach(() => setPuterForTests(null))
    public void Dispose() => Puter.SetPuterForTests(null);

    private sealed class Gate
    {
        private readonly TaskCompletionSource tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Promise => tcs.Task;
        public void Release() => tcs.SetResult();
    }

    // The SDK resolves set() once written; these tests exercise caller ordering.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KeepsSameKeyWritesOrderedWhenTheFirstWriteFails(bool fails)
    {
        var pending = new Gate();
        var calls = new List<object?>();
        object? stored = null;
        Puter.SetPuterForTests(new PuterSDK
        {
            Env = "app",
            Fs = new PuterFS(),
            Kv = new PuterKV
            {
                Set = async (_key, value) =>
                {
                    calls.Add(value);
                    if (calls.Count == 1)
                    {
                        await pending.Promise;
                        if (fails) throw new Exception("Offline");
                    }
                    stored = value;
                    return true;
                },
            },
        });
        var first = Puter.KvSet("settings", "first");
        var second = Puter.KvSet("settings", "second");
        Assert.Equal(new object?[] { "first" }, calls);
        pending.Release();
        Assert.Equal(!fails, await first);
        Assert.True(await second);
        Assert.Equal(new object?[] { "first", "second" }, calls);
        Assert.Equal("second", stored);
    }

    [Fact]
    public async Task SnapshotsQueuedValuesAndAllowsUnrelatedKeysToWriteIndependently()
    {
        var pending = new Gate();
        var calls = new List<(string Key, object? Value)>();
        Puter.SetPuterForTests(new PuterSDK
        {
            Env = "app",
            Fs = new PuterFS(),
            Kv = new PuterKV
            {
                Set = async (key, value) =>
                {
                    calls.Add((key, value));
                    if (calls.Count == 1) await pending.Promise;
                    return true;
                },
            },
        });
        var first = Puter.KvSet("settings", new JsonObject { ["units"] = "IPS" });
        var value = new JsonObject { ["units"] = "MKS" };
        var second = Puter.KvSet("settings", value);
        value["units"] = "CGS";
        Assert.True(await Puter.KvSet("other", 7));
        Assert.Equal(new[] { "settings", "other" }, calls.Select(c => c.Key).ToArray());
        Assert.Equal("IPS", JsonUtil.Str(((JsonNode)calls[0].Value!)["units"]));
        Assert.Equal(7, calls[1].Value);
        pending.Release();
        await Task.WhenAll(first, second);
        Assert.Equal("settings", calls[2].Key);
        Assert.Equal("MKS", JsonUtil.Str(((JsonNode)calls[2].Value!)["units"]));
    }

    [Theory]
    [InlineData("sign out")]
    [InlineData("sign in")]
    public async Task DoesNotSendQueuedOldPreferencesAfterTheSessionChanges(string action)
    {
        var pending = new Gate();
        var user = "A";
        var signedIn = true;
        var calls = new List<(string User, object? Value)>();
        Puter.SetPuterForTests(new PuterSDK
        {
            Env = "web",
            Fs = new PuterFS(),
            Auth = new PuterAuth
            {
                IsSignedIn = () => signedIn,
                SignIn = _ =>
                {
                    signedIn = true;
                    user = "B";
                    return Task.FromResult<object?>(null);
                },
                SignOut = () =>
                {
                    signedIn = false;
                    return Task.CompletedTask;
                },
            },
            Kv = new PuterKV
            {
                Set = async (_key, value) =>
                {
                    calls.Add((user, value));
                    if (calls.Count == 1) await pending.Promise;
                    return true;
                },
            },
        });
        var first = Puter.KvSet("settings", "first");
        var stale = Puter.KvSet("settings", "stale");
        if (action == "sign out") await Puter.SignOut();
        await Puter.SignIn();
        var latest = Puter.KvSet("settings", "new");
        pending.Release();
        Assert.Equal(new[] { true, false, true }, await Task.WhenAll(first, stale, latest));
        Assert.Equal(new (string, object?)[] { ("A", "first"), ("B", "new") }, calls.ToArray());
    }

    [Fact]
    public async Task DoesNotRetainSignedOutWritesForALaterSignIn()
    {
        var signedIn = false;
        var calls = new List<object?>();
        Puter.SetPuterForTests(new PuterSDK
        {
            Env = "web",
            Fs = new PuterFS(),
            Auth = new PuterAuth
            {
                IsSignedIn = () => signedIn,
                SignIn = _ =>
                {
                    signedIn = true;
                    return Task.FromResult<object?>(null);
                },
            },
            Kv = new PuterKV
            {
                Set = (_key, value) =>
                {
                    calls.Add(value);
                    return Task.FromResult(true);
                },
            },
        });
        Assert.False(await Puter.KvSet("settings", "offline"));
        await Puter.SignIn();
        Assert.True(await Puter.KvSet("settings", "online"));
        Assert.Equal(new object?[] { "online" }, calls);
    }

    [Fact]
    public async Task StopsWaitingForTheSdkOnceItsScriptFailedToLoad()
    {
        var previous = Puter.IsPuterLoadFailed;
        Puter.IsPuterLoadFailed = () => true;
        try
        {
            var started = Puter.NowMs();
            Assert.Null(await Puter.LoadPuter(60_000));
            // Not the full wait: the deadline is a minute away.
            Assert.True(Puter.NowMs() - started < 30_000);
        }
        finally
        {
            Puter.IsPuterLoadFailed = previous;
        }
    }

    [Fact]
    public void ExplainsTheErrorsTheSdkRejectsWithWhenPuterCannotBeReached()
    {
        const string reach = "Puter could not be reached. Check your connection and try again.";
        // A request that got no answer: the SDK rejects with its XMLHttpRequest.
        Assert.Equal(reach, Puter.StorageError(new PuterError { ReadyState = 4, Status = 0 }));
        Assert.Equal(reach, Puter.StorageError(new PuterNetworkError("Failed to fetch")));
        Assert.Matches("took too long", Puter.StorageError(new PuterError("Request timed out.") { Code = "request_timeout" }));
        Assert.Matches("session has ended", Puter.StorageError(new PuterError("Unauthorized") { Status = 401 }));
        // Error bodies keep their own messages.
        Assert.Equal("An entry named `a` already exists",
            Puter.StorageError(new PuterError("An entry named `a` already exists") { Code = "item_with_same_name_exists" }));
    }
}
