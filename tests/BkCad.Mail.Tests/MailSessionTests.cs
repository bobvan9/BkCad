using System.Globalization;
using System.Text;
using System.Text.Json;
using BkCad.App.Mail;

namespace BkCad.Mail.Tests;

public sealed class MailSessionTests : IDisposable
{
    private const string Email = "u@x.com";
    private const string Root = "/u@x.com/.mail";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bkcad_mail_tests", Guid.NewGuid().ToString("N"));
    private readonly FakeMailBackend _backend = new();
    private MailSession? _session;

    public void Dispose()
    {
        try { _session?.DisposeAsync().AsTask().Wait(2000); } catch (Exception) { }
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private MailSession NewSession(Func<byte[], CancellationToken, Task>? send = null,
        int batchSize = MailSession.SyncBatchSize, TimeSpan? batchPause = null,
        Action<string, int, bool>? boxSynced = null)
    {
        var account = new MailAccount
        {
            Email = Email, Name = "Tester", Password = "pw", ImapHost = "imap.x.com", SmtpHost = "smtp.x.com",
        };
        _session = new MailSession(account, _dir, _backend, send,
            batchSize: batchSize, batchPause: batchPause, boxSynced: boxSynced);
        return _session;
    }

    private static DateTimeOffset At(string day, int hour = 12, int minute = 0) =>
        DateTimeOffset.Parse(day + "T00:00:00Z", CultureInfo.InvariantCulture).AddHours(hour).AddMinutes(minute);

    private static List<Dictionary<string, object?>> Items(Dictionary<string, object?> page) =>
        (List<Dictionary<string, object?>>)page["items"]!;

    private static string[] Names(Dictionary<string, object?> page) =>
        Items(page).Select(i => (string)i["name"]!).ToArray();

    private static byte[] Data(Dictionary<string, object?> read) =>
        Convert.FromBase64String((string)read["data"]!);

    private static string SynthName(DateTimeOffset at, string key, uint uid, string subject) =>
        MailUuid.MailFilename(MailUuid.Synth(at.ToUnixTimeMilliseconds(), key, uid), subject);

    [Fact]
    public async Task ListsDaysNewestFirstThenMessagesNewestFirst()
    {
        var s = NewSession();
        _backend.Seed("inbox", At("2026-12-16"), "old", "<1@x>");
        _backend.Seed("inbox", At("2026-12-17", 9), "a", "<2@x>");
        _backend.Seed("inbox", At("2026-12-17", 10), "b", "<3@x>");

        var page = await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-17", "2026-12-16" }, Names(page));
        Assert.Null(page["cursor"]);
        var day = Items(page)[0];
        Assert.Equal(true, day["is_dir"]);
        Assert.Equal(0L, day["size"]);
        Assert.Equal(Root + "/objects/2026-12-17", day["path"]);

        var files = await s.ReadDirAsync(Root + "/objects/2026-12-17", null, null, false, null, default);
        var name10 = SynthName(At("2026-12-17", 10), "<3@x>", 3, "b");
        var name9 = SynthName(At("2026-12-17", 9), "<2@x>", 2, "a");
        Assert.Equal(new[] { name10, name9 }, Names(files));
        var item = Items(files)[0];
        Assert.Equal(false, item["is_dir"]);
        Assert.Equal(Root + "/objects/2026-12-17/" + name10, item["path"]);
        Assert.Equal((long)FakeMailBackend.BuildRaw("b", "<3@x>").Length, item["size"]);

        var stat = await s.StatAsync(Root + "/objects/2026-12-17/" + name10, default);
        Assert.Equal(name10, stat["name"]);
        Assert.Equal(false, stat["is_dir"]);
    }

    [Fact]
    public async Task RecursiveListingIsGloballySortedAndPaged()
    {
        var s = NewSession();
        _backend.Seed("inbox", At("2026-12-16"), "old", "<1@x>");
        _backend.Seed("inbox", At("2026-12-17", 9), "a", "<2@x>");
        _backend.Seed("inbox", At("2026-12-17", 10), "b", "<3@x>");

        var name10 = SynthName(At("2026-12-17", 10), "<3@x>", 3, "b");
        var name9 = SynthName(At("2026-12-17", 9), "<2@x>", 2, "a");
        var nameOld = SynthName(At("2026-12-16"), "<1@x>", 1, "old");
        var expected = new[] { "2026-12-17", "2026-12-16", name10, name9, nameOld };

        var full = await s.ReadDirAsync(Root + "/objects", null, 100, true, 2, default);
        Assert.Equal(expected, Names(full));
        Assert.Null(full["cursor"]);
        Assert.Equal(true, Items(full)[0]["is_dir"]);
        Assert.Equal(false, Items(full)[2]["is_dir"]);
        Assert.Equal(Root + "/objects/2026-12-16", Items(full)[1]["path"]);

        var collected = new List<string>();
        string? cursor = null;
        var cursors = new List<string?>();
        do
        {
            var page = await s.ReadDirAsync(Root + "/objects", cursor, 2, true, 2, default);
            collected.AddRange(Names(page));
            cursor = (string?)page["cursor"];
            cursors.Add(cursor);
        } while (cursor != null);
        Assert.Equal(expected, collected);
        Assert.Equal(new string?[] { "2", "4", null }, cursors);

        var shallow = await s.ReadDirAsync(Root + "/objects", null, 100, true, 1, default);
        Assert.Equal(new[] { "2026-12-17", "2026-12-16" }, Names(shallow));
    }

    [Fact]
    public async Task MissingFolderIsEmptyAndCanBeCreated()
    {
        var s = NewSession();
        var page = await s.ReadDirAsync(Root + "/archive", null, null, false, null, default);
        Assert.Empty(Items(page));
        Assert.Null(page["cursor"]);

        var dir = await s.MkdirAsync(Root + "/archive", default);
        Assert.Equal("archive", dir["name"]);
        Assert.Equal(Root + "/archive", dir["path"]);
        Assert.Equal(true, dir["is_dir"]);
        Assert.Contains("archive", _backend.EnsureCalls);

        var again = await s.ReadDirAsync(Root + "/archive", null, null, false, null, default);
        Assert.Empty(Items(again));
    }

    [Fact]
    public async Task PathsAreScopedToTheAccountAndRejectBadShapes()
    {
        var s = NewSession();
        async Task<MailBackendException> Fails(Func<Task> run)
        {
            var ex = await Assert.ThrowsAsync<MailBackendException>(run);
            Assert.Equal("not_found", ex.Code);
            return ex;
        }
        await Fails(() => s.ReadDirAsync("/other@x.com/.mail/objects", null, null, false, null, default));
        await Fails(() => s.ReadDirAsync(Root + "/unknown", null, null, false, null, default));
        await Fails(() => s.ReadDirAsync(Root + "/objects/2026-13-01", null, null, false, null, default));
        await Fails(() => s.ReadDirAsync(Root + "/objects/2026-12-17/msg.eml", null, null, false, null, default));
        await Fails(() => s.ReadDirAsync(Root + "/objects/2026-12-17/a/b", null, null, false, null, default));
        await Fails(() => s.StatAsync("/other@x.com/.mail", default));
        await Fails(() => s.MkdirAsync(Root + "/objects/2026-12-17/x", default));
        await Fails(() => s.DeleteAsync(Root + "/objects", default));

        var root = await s.StatAsync(Root, default);
        Assert.Equal(".mail", root["name"]);
        Assert.Equal(Root, root["path"]);
        Assert.Equal(true, root["is_dir"]);
        Assert.Contains("inbox", _backend.SyncCalls);

        var box = await s.StatAsync((Root + "/objects").Replace('/', '\\'), default);
        Assert.Equal("objects", box["name"]);
        Assert.Equal(Root + "/objects", box["path"]);
    }

    [Fact]
    public async Task IncrementalSyncAddsAndRemoves()
    {
        var s = NewSession();
        var uidA = _backend.Seed("inbox", At("2026-12-16"), "a", "<a@x>");
        var first = await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-16" }, Names(first));

        _backend.Seed("inbox", At("2026-12-18"), "c", "<c@x>");
        var day18 = await s.StatAsync(Root + "/objects/2026-12-18", default);
        Assert.Equal("2026-12-18", day18["name"]);

        _backend.Boxes["inbox"].Messages.RemoveAll(m => m.Uid == uidA);
        _backend.Seed("inbox", At("2026-12-19"), "d", "<d@x>");
        var day19 = await s.StatAsync(Root + "/objects/2026-12-19", default);
        Assert.Equal("2026-12-19", day19["name"]);

        var after = await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-19", "2026-12-18" }, Names(after));
    }

    [Fact]
    public async Task SyncFailureIsReportedAndRetried()
    {
        var s = NewSession();
        _backend.Seed("inbox", At("2026-12-17"), "a", "<a@x>");
        _backend.SyncError = new MailBackendException("The mail server could not be reached.");
        var ex = await Assert.ThrowsAsync<MailBackendException>(
            () => s.ReadDirAsync(Root + "/objects", null, null, false, null, default));
        Assert.Null(ex.Code);
        Assert.Equal("The mail server could not be reached.", ex.Message);

        _backend.SyncError = null;
        var page = await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-17" }, Names(page));
    }

    [Fact]
    public async Task SyncIsThrottledWithinTheWindow()
    {
        var s = NewSession();
        _backend.Seed("inbox", At("2026-12-17"), "a", "<a@x>");
        await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        await s.StatAsync(Root + "/objects", default);
        Assert.Equal(1, _backend.SyncCalls.Count(c => c == "inbox"));
    }

    [Fact]
    public async Task ReadsMessageSlicesFromTheServer()
    {
        var s = NewSession();
        var raw = FakeMailBackend.BuildRaw("hello", "<h@x>");
        var at = At("2026-12-17");
        var uid = _backend.Seed("inbox", at, "hello", "<h@x>", raw);
        await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        var name = SynthName(at, "<h@x>", uid, "hello");
        var path = Root + "/objects/2026-12-17/" + name;

        var full = await s.ReadAsync(path, 0, 100000, default);
        Assert.Equal((long)raw.Length, full["size"]);
        Assert.Equal(raw, Data(full));

        var slice = await s.ReadAsync(path, 5, 10, default);
        Assert.Equal(raw[5..15], Data(slice));
        Assert.Equal((long)raw.Length, slice["size"]);
        Assert.Contains(("inbox", uid, 5L, 10), _backend.ReadCalls);

        var tail = await s.ReadAsync(path, raw.Length - 3, 50, default);
        Assert.Equal(raw[^3..], Data(tail));
        var beyond = await s.ReadAsync(path, raw.Length + 10, 50, default);
        Assert.Empty(Data(beyond));
        var zero = await s.ReadAsync(path, 0, 0, default);
        Assert.Empty(Data(zero));

        var missing = await Assert.ThrowsAsync<MailBackendException>(
            () => s.ReadAsync(Root + "/objects/2026-12-17/nope", 0, 10, default));
        Assert.Equal("not_found", missing.Code);
    }

    [Fact]
    public async Task WrittenSentCopyIsCachedListedAndReadLocally()
    {
        var s = NewSession();
        var ms = At("2026-12-18", 8).ToUnixTimeMilliseconds();
        var id = MailUuid.Format(ms, Encoding.UTF8.GetBytes("0123456789"));
        var name = MailUuid.MailFilename(id, "Hi there");
        var path = Root + "/sent/2026-12-18/" + name;
        var raw = FakeMailBackend.BuildRaw("Hi there", "<sent1@x>");

        var written = await s.WriteFileAsync(path, raw, true, default);
        Assert.Equal(name, written["name"]);
        Assert.Equal(path, written["path"]);
        Assert.Equal(false, written["is_dir"]);
        Assert.Equal((long)raw.Length, written["size"]);
        Assert.Single(_backend.AppendCalls);
        Assert.Equal("sent", _backend.AppendCalls[0].Box);
        Assert.Equal("sent1@x", _backend.AppendCalls[0].Key);
        Assert.Equal(raw, _backend.AppendedRaw[0]);

        var dir = await s.ReadDirAsync(Root + "/sent/2026-12-18", null, null, false, null, default);
        Assert.Equal(new[] { name }, Names(dir));

        var read = await s.ReadAsync(path, 0, 1000, default);
        Assert.Equal((long)raw.Length, read["size"]);
        Assert.Equal(raw, Data(read));
        var slice = await s.ReadAsync(path, 4, 6, default);
        Assert.Equal(raw[4..10], Data(slice));
        Assert.Empty(_backend.ReadCalls);

        // Writing the same path again replaces the copy.
        var raw2 = FakeMailBackend.BuildRaw("Hi there", "<sent1@x>")[..^3];
        var rewritten = await s.WriteFileAsync(path, raw2, true, default);
        Assert.Equal((long)raw2.Length, rewritten["size"]);
        Assert.Equal(2, _backend.AppendCalls.Count);
        var dir2 = await s.ReadDirAsync(Root + "/sent/2026-12-18", null, null, false, null, default);
        Assert.Equal(new[] { name }, Names(dir2));
        Assert.Equal(raw2, Data(await s.ReadAsync(path, 0, 1000, default)));
    }

    [Fact]
    public async Task ResetAdoptsAPendingSentCopyByMessageKey()
    {
        var s = NewSession();
        _backend.ReturnUidOnAppend = false;
        var ms = At("2026-12-18", 9).ToUnixTimeMilliseconds();
        var id = MailUuid.Format(ms, Encoding.UTF8.GetBytes("abcdefghij"));
        var name = MailUuid.MailFilename(id, "report");
        var path = Root + "/sent/2026-12-18/" + name;
        var raw = FakeMailBackend.BuildRaw("report", "<r1@x>");
        await s.WriteFileAsync(path, raw, true, default);

        // The server bumps UIDVALIDITY; the next sync is a reset that lists the appended copy.
        _backend.Boxes["sent"].UidValidity = 2;
        await Assert.ThrowsAsync<MailBackendException>(() => s.StatAsync(Root + "/sent/2026-12-17", default));

        var dir = await s.ReadDirAsync(Root + "/sent/2026-12-18", null, null, false, null, default);
        Assert.Equal(new[] { name }, Names(dir));

        // The entry adopted the server UID, so it is a server message: it can be
        // moved, but never deleted.
        var refused = await Assert.ThrowsAsync<MailBackendException>(() => s.DeleteAsync(path, default));
        Assert.Equal("server_delete_forbidden", refused.Code);
        Assert.Single(_backend.Boxes["sent"].Messages);
    }

    [Fact]
    public async Task MovesBetweenBoxesAndRenamesLocally()
    {
        var s = NewSession();
        var at = At("2026-12-17", 10);
        var uid = _backend.Seed("inbox", at, "move me", "<m@x>");
        await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        var name = SynthName(at, "<m@x>", uid, "move me");
        var path = Root + "/objects/2026-12-17/" + name;

        var moved = await s.MoveAsync(path, Root + "/archive", null, default);
        Assert.Equal(Root + "/archive/2026-12-17/" + name, moved["path"]);
        Assert.Single(_backend.MoveCalls);
        Assert.Equal(("inbox", uid, "archive"), _backend.MoveCalls[0]);
        Assert.Empty(Items(await s.ReadDirAsync(Root + "/objects", null, null, false, null, default)));

        var archived = await s.ReadDirAsync(Root + "/archive", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-17" }, Names(archived));
        var day = await s.ReadDirAsync(Root + "/archive/2026-12-17", null, null, false, null, default);
        Assert.Equal(new[] { name }, Names(day));

        // Renaming inside the same box is a local index change only.
        var movedPath = Root + "/archive/2026-12-17/" + name;
        var renamed = await s.MoveAsync(movedPath, Root + "/archive/2026-12-17", "renamed.eml", default);
        Assert.Equal("renamed.eml", renamed["name"]);
        Assert.Equal(Root + "/archive/2026-12-17/renamed.eml", renamed["path"]);
        Assert.Single(_backend.MoveCalls);
        var day2 = await s.ReadDirAsync(Root + "/archive/2026-12-17", null, null, false, null, default);
        Assert.Equal(new[] { "renamed.eml" }, Names(day2));
    }

    [Fact]
    public async Task MovingAPendingCopyToAnotherBoxAppendsItsBytes()
    {
        var s = NewSession();
        _backend.ReturnUidOnAppend = false;
        var ms = At("2026-12-18", 10).ToUnixTimeMilliseconds();
        var id = MailUuid.Format(ms, Encoding.UTF8.GetBytes("klmnopqrst"));
        var name = MailUuid.MailFilename(id, "pending");
        var path = Root + "/sent/2026-12-18/" + name;
        var raw = FakeMailBackend.BuildRaw("pending", "<p@x>");
        await s.WriteFileAsync(path, raw, true, default);

        _backend.ReturnUidOnAppend = true;
        var moved = await s.MoveAsync(path, Root + "/archive", null, default);
        Assert.Equal(Root + "/archive/2026-12-18/" + name, moved["path"]);
        Assert.Equal(2, _backend.AppendCalls.Count);
        Assert.Equal("archive", _backend.AppendCalls[1].Box);
        Assert.Equal("p@x", _backend.AppendCalls[1].Key);
        Assert.Equal(raw, _backend.AppendedRaw[1]);
        Assert.Empty(_backend.MoveCalls);

        // The appended copy now carries a server UID, so deleting it is refused.
        var refused = await Assert.ThrowsAsync<MailBackendException>(
            () => s.DeleteAsync(Root + "/archive/2026-12-18/" + name, default));
        Assert.Equal("server_delete_forbidden", refused.Code);
        Assert.Single(_backend.Boxes["archive"].Messages);
    }

    [Fact]
    public async Task DeleteRefusesServerMessagesAndKeepsThemListed()
    {
        var s = NewSession();
        var at = At("2026-12-17");
        var uid = _backend.Seed("inbox", at, "bye", "<b@x>");
        await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        var name = SynthName(at, "<b@x>", uid, "bye");
        var path = Root + "/objects/2026-12-17/" + name;

        var ex = await Assert.ThrowsAsync<MailBackendException>(() => s.DeleteAsync(path, default));
        Assert.Equal("server_delete_forbidden", ex.Code);
        Assert.Equal("BkCad never deletes messages from the mail server. Move the message to Trash instead.", ex.Message);
        var day = await s.ReadDirAsync(Root + "/objects/2026-12-17", null, null, false, null, default);
        Assert.Equal(new[] { name }, Names(day));
        Assert.Equal(uid, _backend.Boxes["inbox"].Messages[0].Uid);

        // A message already gone from the server is refused the same way.
        _backend.Boxes["inbox"].Messages.Clear();
        var again = await Assert.ThrowsAsync<MailBackendException>(() => s.DeleteAsync(path, default));
        Assert.Equal("server_delete_forbidden", again.Code);
    }

    [Fact]
    public async Task DeleteStillRemovesAPendingLocalCopy()
    {
        var s = NewSession();
        _backend.ReturnUidOnAppend = false;
        var ms = At("2026-12-18", 11).ToUnixTimeMilliseconds();
        var id = MailUuid.Format(ms, Encoding.UTF8.GetBytes("uvwxyzabcd"));
        var name = MailUuid.MailFilename(id, "pending");
        var path = Root + "/sent/2026-12-18/" + name;
        await s.WriteFileAsync(path, FakeMailBackend.BuildRaw("pending", "<p@x>"), true, default);
        Assert.Single(Items(await s.ReadDirAsync(Root + "/sent/2026-12-18", null, null, false, null, default)));

        Assert.True(await s.DeleteAsync(path, default));
        Assert.Empty(Items(await s.ReadDirAsync(Root + "/sent/2026-12-18", null, null, false, null, default)));
    }

    [Fact]
    public void CustomFolderIdsRoundTripAndRejectBogus()
    {
        var path = "工作/客户 A/2026+Q4/项目_x";
        var id = MailFolderIds.ForPath(path);
        Assert.StartsWith("f-", id);
        Assert.DoesNotContain("=", id);
        Assert.DoesNotContain("/", id);
        Assert.DoesNotContain("+", id);
        Assert.Equal(path, MailFolderIds.PathOf(id));
        Assert.True(MailFolderIds.IsCustom(id));
        Assert.Null(MailFolderIds.PathOf(null));
        Assert.Null(MailFolderIds.PathOf(""));
        Assert.Null(MailFolderIds.PathOf("f-"));
        Assert.Null(MailFolderIds.PathOf("f-***"));
        Assert.Null(MailFolderIds.PathOf("objects"));
        Assert.False(MailFolderIds.IsCustom("sent"));
    }

    [Fact]
    public async Task CustomFoldersAreListedAndAcceptMoves()
    {
        var s = NewSession();
        var folder = _backend.AddFolder("Work/2026", "2026", 1);
        var at = At("2026-12-17");
        var uid = _backend.Seed("inbox", at, "report", "<r1@x>");
        await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        var name = SynthName(at, "<r1@x>", uid, "report");

        var listed = await s.ListFoldersAsync(default);
        Assert.Equal(new[] { folder }, listed);

        // The app makes the day folder before moving; the server folder it
        // already owns is resolved by its path rather than created anew.
        var made = await s.MkdirAsync(Root + "/" + folder.Box + "/2026-12-17", default);
        Assert.Equal(Root + "/" + folder.Box + "/2026-12-17", made["path"]);
        Assert.Equal("Work/2026", await _backend.EnsureFolderAsync(folder.Box, default));

        // The opaque box id resolves to the server folder for listing and moving.
        var moved = await s.MoveAsync(Root + "/objects/2026-12-17/" + name, Root + "/" + folder.Box, null, default);
        Assert.Equal(Root + "/" + folder.Box + "/2026-12-17/" + name, moved["path"]);
        Assert.Equal(("inbox", uid, folder.Box), _backend.MoveCalls[0]);
        var days = await s.ReadDirAsync(Root + "/" + folder.Box, null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-17" }, Names(days));
        var day = await s.ReadDirAsync(Root + "/" + folder.Box + "/2026-12-17", null, null, false, null, default);
        Assert.Equal(new[] { name }, Names(day));

        // And back out to a built-in box.
        var back = await s.MoveAsync(Root + "/" + folder.Box + "/2026-12-17/" + name, Root + "/archive", null, default);
        Assert.Equal(Root + "/archive/2026-12-17/" + name, back["path"]);
        Assert.Equal(folder.Box, _backend.MoveCalls[1].From);
        Assert.Equal("archive", _backend.MoveCalls[1].To);

        // A custom id that names no server folder is empty, and cannot be created.
        var unknown = MailFolderIds.ForPath("Ghost");
        var missing = await s.ReadDirAsync(Root + "/" + unknown, null, null, false, null, default);
        Assert.Empty(Items(missing));
        var noCreate = await Assert.ThrowsAsync<MailBackendException>(() => s.MkdirAsync(Root + "/" + unknown, default));
        Assert.Equal("The folder cannot be created.", noCreate.Message);

        // Raw server paths are not virtual folders.
        await Assert.ThrowsAsync<MailBackendException>(() => s.ReadDirAsync(Root + "/Work", null, null, false, null, default));
    }

    [Fact]
    public async Task SendForwardsBytesAndWrapsFailures()
    {
        byte[]? sent = null;
        var s = NewSession((b, _) =>
        {
            sent = b;
            return Task.CompletedTask;
        });
        var raw = FakeMailBackend.BuildRaw("out", "<o@x>");
        await s.SendAsync(raw, default);
        Assert.Equal(raw, sent);

        var failing = NewSession((_, _) => Task.FromException(new InvalidOperationException("server said no")));
        var ex = await Assert.ThrowsAsync<MailBackendException>(() => failing.SendAsync(raw, default));
        Assert.Equal("server said no", ex.Message);
        Assert.Null(ex.Code);

        var refused = NewSession((_, _) => Task.FromException(new MailBackendException("refused", "invalid_message")));
        var ex2 = await Assert.ThrowsAsync<MailBackendException>(() => refused.SendAsync(raw, default));
        Assert.Equal("refused", ex2.Message);
        Assert.Equal("invalid_message", ex2.Code);
    }

    [Fact]
    public void KvStoreThroughSession()
    {
        var s = NewSession();
        using var doc = JsonDocument.Parse("{\"until\":\"2026-12-20\"}");
        s.KvSet("snooze:1", doc.RootElement.Clone());
        using var flag = JsonDocument.Parse("true");
        s.KvSet("star:abc", flag.RootElement.Clone());

        var got = s.KvGet("snooze:1");
        Assert.Equal("2026-12-20", got!.Value.GetProperty("until").GetString());

        var listed = (Dictionary<string, object?>)s.KvList("snooze:", true, null, null);
        var items = (List<Dictionary<string, object?>>)listed["items"]!;
        Assert.Single(items);
        Assert.Equal("snooze:1", items[0]["key"]);

        s.KvDel("star:abc");
        Assert.Null(s.KvGet("star:abc"));
    }

    [Fact]
    public async Task IndexPersistsAcrossSessions()
    {
        var s = NewSession();
        _backend.Seed("inbox", At("2026-12-17"), "persist", "<p@x>");
        await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        await s.DisposeAsync();

        var backend2 = new FakeMailBackend();
        _session = new MailSession(new MailAccount { Email = Email }, _dir, backend2);
        var day = await _session.ReadDirAsync(Root + "/objects/2026-12-17", null, null, false, null, default);
        Assert.Single(Items(day));
        Assert.Empty(backend2.SyncCalls);
    }

    [Fact]
    public void RecentWindowKeepsTheNewestUids()
    {
        Assert.Equal(new uint[] { 3, 4, 5 }, MailRecentWindow.Pick(new uint[] { 5, 1, 3, 2, 4 }, 3).OrderBy(u => u).ToArray());
        Assert.Equal(new uint[] { 1, 2, 3 }, MailRecentWindow.Pick(new uint[] { 1, 2, 3 }, 10).OrderBy(u => u).ToArray());
        Assert.Equal(new uint[] { 10 }, MailRecentWindow.Pick(new uint[] { 10, 2 }, 1).OrderBy(u => u).ToArray());
    }

    [Fact]
    public async Task OnlyTheNewestMessagesOfAFolderAreRead()
    {
        var s = NewSession();
        _backend.RecentLimit = 3;
        _backend.Seed("inbox", At("2026-12-15"), "m1", "<1@x>");
        _backend.Seed("inbox", At("2026-12-16"), "m2", "<2@x>");
        _backend.Seed("inbox", At("2026-12-17"), "m3", "<3@x>");
        _backend.Seed("inbox", At("2026-12-18"), "m4", "<4@x>");
        _backend.Seed("inbox", At("2026-12-19"), "m5", "<5@x>");

        var first = await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-19", "2026-12-18", "2026-12-17" }, Names(first));

        // New mail shifts the window: the oldest listed message drops out.
        _backend.Seed("inbox", At("2026-12-20"), "m6", "<6@x>");
        var day20 = await s.StatAsync(Root + "/objects/2026-12-20", default);
        Assert.Equal("2026-12-20", day20["name"]);
        var shifted = await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-20", "2026-12-19", "2026-12-18" }, Names(shifted));
        Assert.Empty(Items(await s.ReadDirAsync(Root + "/objects/2026-12-17", null, null, false, null, default)));

        // A lower limit trims the list on the next sync.
        _backend.RecentLimit = 1;
        await Assert.ThrowsAsync<MailBackendException>(() => s.StatAsync(Root + "/objects/2026-01-01", default));
        var trimmed = await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-20" }, Names(trimmed));

        // A higher limit brings the older messages back.
        _backend.RecentLimit = 5;
        _backend.Seed("inbox", At("2026-12-21"), "m7", "<7@x>");
        var day21 = await s.StatAsync(Root + "/objects/2026-12-21", default);
        Assert.Equal("2026-12-21", day21["name"]);
        var widened = await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-21", "2026-12-20", "2026-12-19", "2026-12-18", "2026-12-17" }, Names(widened));
    }

    [Fact]
    public async Task LargeSyncListsOlderMessagesByNameAndDateOnly()
    {
        var s = NewSession();
        _backend.EnvelopeBudget = 2;
        _backend.Seed("inbox", At("2026-12-17", 11), "newest", "<n1@x>");
        _backend.Seed("inbox", At("2026-12-15"), "oldest", "<o1@x>");
        _backend.Seed("inbox", At("2026-12-16"), "middle", "<m@x>");
        _backend.Seed("inbox", At("2026-12-17", 12), "latest", "<n2@x>");

        var days = await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-17", "2026-12-16", "2026-12-15" }, Names(days));
        // The two newest carry an envelope whatever their UID order ...
        var day17 = await s.ReadDirAsync(Root + "/objects/2026-12-17", null, null, false, null, default);
        Assert.Equal(new[]
        {
            SynthName(At("2026-12-17", 12), "<n2@x>", 4, "latest"),
            SynthName(At("2026-12-17", 11), "<n1@x>", 1, "newest"),
        }, Names(day17));
        // ... and the rest are listed by date and size alone, with no subject in the name.
        var oldName = SynthName(At("2026-12-16"), "", 3, "");
        Assert.EndsWith("--", oldName);
        var day16 = await s.ReadDirAsync(Root + "/objects/2026-12-16", null, null, false, null, default);
        Assert.Equal(new[] { oldName }, Names(day16));

        // The message itself reads from the server, moves and deletes by its UID.
        var raw = FakeMailBackend.BuildRaw("middle", "<m@x>");
        var path = Root + "/objects/2026-12-16/" + oldName;
        var read = await s.ReadAsync(path, 0, 100000, default);
        Assert.Equal((long)raw.Length, read["size"]);
        Assert.Equal(raw, Data(read));
        Assert.Contains(("inbox", 3u, 0L, raw.Length), _backend.ReadCalls);

        await s.MoveAsync(path, Root + "/archive", null, default);
        Assert.Equal(("inbox", 3u, "archive"), _backend.MoveCalls[0]);
        var archived = await s.ReadDirAsync(Root + "/archive/2026-12-16", null, null, false, null, default);
        Assert.Equal(new[] { oldName }, Names(archived));

        // Mail arriving later is a small delta and gets its envelope; the old names stand.
        _backend.Seed("inbox", At("2026-12-18"), "fresh", "<f@x>");
        var fresh = await s.StatAsync(Root + "/objects/2026-12-18", default);
        Assert.Equal("2026-12-18", fresh["name"]);
        var day18 = await s.ReadDirAsync(Root + "/objects/2026-12-18", null, null, false, null, default);
        Assert.Equal(new[] { SynthName(At("2026-12-18"), "<f@x>", 5, "fresh") }, Names(day18));
        var day15 = await s.ReadDirAsync(Root + "/objects/2026-12-15", null, null, false, null, default);
        Assert.Equal(new[] { SynthName(At("2026-12-15"), "", 2, "") }, Names(day15));
    }

    [Fact]
    public async Task ResetKeepsTheNamesOfEntriesSyncedWithoutEnvelopes()
    {
        var s = NewSession();
        _backend.Seed("inbox", At("2026-12-15"), "old one", "<o1@x>");
        _backend.Seed("inbox", At("2026-12-16"), "old two", "<o2@x>");
        _backend.Seed("inbox", At("2026-12-17"), "newest", "<n@x>");
        await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        var named = SynthName(At("2026-12-16"), "<o2@x>", 2, "old two");
        var before = Names(await s.ReadDirAsync(Root + "/objects/2026-12-16", null, null, false, null, default));
        Assert.Equal(new[] { named }, before);

        // UIDVALIDITY moves and the re-sync brings the old messages without
        // envelopes; the names the app already holds stay as they were.
        _backend.EnvelopeBudget = 1;
        _backend.Boxes["inbox"].UidValidity = 2;
        await Assert.ThrowsAsync<MailBackendException>(
            () => s.StatAsync(Root + "/objects/2026-01-01", default));
        var after = Names(await s.ReadDirAsync(Root + "/objects/2026-12-16", null, null, false, null, default));
        Assert.Equal(new[] { named }, after);
        var day15 = await s.ReadDirAsync(Root + "/objects/2026-12-15", null, null, false, null, default);
        Assert.Equal(new[] { SynthName(At("2026-12-15"), "<o1@x>", 1, "old one") }, Names(day15));
    }

    [Fact]
    public async Task SyncListsTheNewestTenFirstThenPacesTheRest()
    {
        var batches = new List<(int Added, bool More)>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var s = NewSession(batchPause: TimeSpan.FromMilliseconds(5),
            boxSynced: (box, added, more) =>
            {
                lock (batches)
                {
                    batches.Add((added, more));
                    if (!more) done.TrySetResult();
                }
            });
        for (var i = 1; i <= 35; i++)
            _backend.Seed("inbox", At("2026-12-17", 0, i), "m" + i, $"<{i}@x>");

        var days = await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-17" }, Names(days));
        var first = await s.ReadDirAsync(Root + "/objects/2026-12-17", null, null, false, null, default);
        Assert.Equal(10, Items(first).Count);
        Assert.Equal(SynthName(At("2026-12-17", 0, 35), "<35@x>", 35, "m35"), Names(first)[0]);
        Assert.Equal(SynthName(At("2026-12-17", 0, 26), "<26@x>", 26, "m26"), Names(first)[9]);
        Assert.Single(_backend.SyncCalls);

        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        lock (batches) Assert.Equal(new[] { (10, true), (10, true), (5, false) }, batches.ToArray());
        var all = await s.ReadDirAsync(Root + "/objects/2026-12-17", null, null, false, null, default);
        Assert.Equal(35, Items(all).Count);
        Assert.Equal(4, _backend.SyncCalls.Count);
    }

    [Fact]
    public async Task PacedBatchesWaitBetweenFetches()
    {
        var added = new List<int>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var s = NewSession(batchPause: TimeSpan.FromMilliseconds(300),
            boxSynced: (box, count, more) =>
            {
                lock (added) added.Add(count);
                if (!more) done.TrySetResult();
            });
        for (var i = 1; i <= 25; i++)
            _backend.Seed("inbox", At("2026-12-17", 0, i), "m" + i, $"<{i}@x>");

        await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Single(_backend.SyncCalls);
        await Task.Delay(50);
        Assert.Single(_backend.SyncCalls);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        lock (added) Assert.Equal(new[] { 10, 5 }, added.ToArray());
        Assert.Equal(3, _backend.SyncCalls.Count);
    }

    [Fact]
    public async Task RepairsLatin1GbkSubjectsOnLoadAndFromTheBackend()
    {
        var old = At("2026-07-14", 12);
        _backend.Seed("inbox", old, "²úÆ·¼ìÑéÍ³¼Æ±í", "<old@x>");
        _backend.Seed("inbox", At("2026-07-15", 12), "²úÆ·¼ìÑéÍ³¼Æ±í", "<new@x>");
        var id = MailUuid.Synth(old.ToUnixTimeMilliseconds(), "<old@x>", 1);
        var legacy = MailUuid.MailFilename(id, "²úÆ·¼ìÑéÍ³¼Æ±í");
        Directory.CreateDirectory(_dir);
        var json = "{\"Boxes\":{\"inbox\":{\"Folder\":\"INBOX\",\"UidValidity\":1,\"Entries\":[" +
            "{\"Id\":\"" + id + "\",\"Name\":\"" + legacy + "\",\"Day\":\"2026-07-14\"," +
            "\"Ts\":" + old.ToUnixTimeMilliseconds() + ",\"Key\":\"<old@x>\",\"Uid\":1,\"Size\":10," +
            "\"Modified\":" + old.ToUnixTimeSeconds() + "}]}}}";
        File.WriteAllText(Path.Combine(_dir, "index.json"), json);

        var s = NewSession();
        var stored = File.ReadAllText(Path.Combine(_dir, "index.json"));
        Assert.DoesNotContain(legacy[(id.Length + 2)..], stored);
        var day = await s.ReadDirAsync(Root + "/objects/2026-07-14", null, null, false, null, default);
        Assert.Equal(new[] { MailUuid.MailFilename(id, "产品检验统计表") }, Names(day));

        // A message synced afterwards is repaired as its entry is named.
        var fresh = await s.StatAsync(Root + "/objects/2026-07-15", default);
        Assert.Equal("2026-07-15", fresh["name"]);
        var day15 = await s.ReadDirAsync(Root + "/objects/2026-07-15", null, null, false, null, default);
        Assert.Equal(new[] { SynthName(At("2026-07-15", 12), "<new@x>", 2, "产品检验统计表") }, Names(day15));
    }

    [Fact]
    public async Task DisposeStopsPacedReading()
    {
        var s = NewSession(batchPause: TimeSpan.FromMilliseconds(200));
        for (var i = 1; i <= 30; i++)
            _backend.Seed("inbox", At("2026-12-17", 0, i), "m" + i, $"<{i}@x>");

        await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Single(_backend.SyncCalls);
        await s.DisposeAsync();
        Assert.True(_backend.Disposed);
        await Task.Delay(350);
        Assert.Single(_backend.SyncCalls);
    }
}
