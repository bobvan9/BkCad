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
        int recentLimit = MailStorageSettings.DefaultRecentCount,
        TimeSpan? syncInterval = null, bool autoSync = false,
        Action<string, int>? boxSynced = null,
        Action<IReadOnlyList<MailFolderInfo>>? foldersChanged = null,
        Action? syncCompleted = null)
    {
        var account = new MailAccount
        {
            Email = Email, Name = "Tester", Password = "pw", ImapHost = "imap.x.com", SmtpHost = "smtp.x.com",
        };
        _session = new MailSession(account, _dir, _backend, send,
            recentLimit: recentLimit, syncInterval: syncInterval, autoSync: autoSync,
            boxSynced: boxSynced, foldersChanged: foldersChanged, syncCompleted: syncCompleted);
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
        await s.SyncNowAsync();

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
        await s.SyncNowAsync();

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
        var page = await s.ReadDirAsync(Root + "/trash", null, null, false, null, default);
        Assert.Empty(Items(page));
        Assert.Null(page["cursor"]);

        var dir = await s.MkdirAsync(Root + "/trash", default);
        Assert.Equal("trash", dir["name"]);
        Assert.Equal(Root + "/trash", dir["path"]);
        Assert.Equal(true, dir["is_dir"]);
        Assert.Contains("trash", _backend.EnsureCalls);

        var again = await s.ReadDirAsync(Root + "/trash", null, null, false, null, default);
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

        await s.SyncNowAsync();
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
        await s.SyncNowAsync();
        var first = await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-16" }, Names(first));

        _backend.Seed("inbox", At("2026-12-18"), "c", "<c@x>");
        await s.SyncNowAsync();
        var day18 = await s.StatAsync(Root + "/objects/2026-12-18", default);
        Assert.Equal("2026-12-18", day18["name"]);

        _backend.Boxes["inbox"].Messages.RemoveAll(m => m.Uid == uidA);
        _backend.Seed("inbox", At("2026-12-19"), "d", "<d@x>");
        await s.SyncNowAsync();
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
        var ex = await Assert.ThrowsAsync<MailBackendException>(() => s.SyncNowAsync());
        Assert.Null(ex.Code);
        Assert.Equal("The mail server could not be reached.", ex.Message);

        _backend.SyncError = null;
        await s.SyncNowAsync();
        var page = await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-17" }, Names(page));
    }

    [Fact]
    public async Task LocalReadsNeverTouchTheBackend()
    {
        var s = NewSession();
        var at = At("2026-12-17");
        var uid = _backend.Seed("inbox", at, "local", "<l@x>");
        await s.SyncNowAsync();
        _backend.SyncCalls.Clear();
        _backend.DownloadCalls.Clear();
        _backend.FolderListCalls = 0;
        var name = SynthName(at, "<l@x>", uid, "local");
        var path = Root + "/objects/2026-12-17/" + name;

        Assert.Equal(new[] { "2026-12-17" }, Names(
            await s.ReadDirAsync(Root + "/objects", null, null, false, null, default)));
        Assert.Equal(name, (await s.StatAsync(path, default))["name"]);
        Assert.Equal(FakeMailBackend.BuildRaw("local", "<l@x>"),
            Data(await s.ReadAsync(path, 0, 100000, default)));
        Assert.Empty(await s.ListFoldersAsync(default));

        Assert.Empty(_backend.SyncCalls);
        Assert.Empty(_backend.DownloadCalls);
        Assert.Equal(0, _backend.FolderListCalls);
    }

    [Fact]
    public async Task ReadsMessageSlicesFromTheLocalCache()
    {
        var s = NewSession();
        var raw = FakeMailBackend.BuildRaw("hello", "<h@x>");
        var at = At("2026-12-17");
        var uid = _backend.Seed("inbox", at, "hello", "<h@x>", raw);
        await s.SyncNowAsync();
        var name = SynthName(at, "<h@x>", uid, "hello");
        var path = Root + "/objects/2026-12-17/" + name;

        var full = await s.ReadAsync(path, 0, 100000, default);
        Assert.Equal((long)raw.Length, full["size"]);
        Assert.Equal(raw, Data(full));
        Assert.Equal(("inbox", uid), Assert.Single(_backend.DownloadCalls));

        var slice = await s.ReadAsync(path, 5, 10, default);
        Assert.Equal(raw[5..15], Data(slice));
        Assert.Equal((long)raw.Length, slice["size"]);
        Assert.Single(_backend.DownloadCalls);

        var tail = await s.ReadAsync(path, raw.Length - 3, 50, default);
        Assert.Equal(raw[^3..], Data(tail));
        Assert.Single(_backend.DownloadCalls);
        var beyond = await s.ReadAsync(path, raw.Length + 10, 50, default);
        Assert.Empty(Data(beyond));
        var zero = await s.ReadAsync(path, 0, 0, default);
        Assert.Empty(Data(zero));

        var missing = await Assert.ThrowsAsync<MailBackendException>(
            () => s.ReadAsync(Root + "/objects/2026-12-17/nope", 0, 10, default));
        Assert.Equal("not_found", missing.Code);
        Assert.Single(_backend.DownloadCalls);
    }

    [Fact]
    public async Task MissingLocalCopyIsNotFoundAndRefetchedByNextSync()
    {
        var s = NewSession();
        var raw = FakeMailBackend.BuildRaw("cached", "<c@x>");
        var at = At("2026-12-17");
        var uid = _backend.Seed("inbox", at, "cached", "<c@x>", raw);
        await s.SyncNowAsync();
        var name = SynthName(at, "<c@x>", uid, "cached");
        var path = Root + "/objects/2026-12-17/" + name;
        var cache = Path.Combine(_dir, "cache", MailUuid.UuidFromName(name) + ".eml");
        Assert.True(File.Exists(cache));

        File.Delete(cache);
        var ex = await Assert.ThrowsAsync<MailBackendException>(
            () => s.ReadAsync(path, 0, 100000, default));
        Assert.Equal("not_found", ex.Code);
        await Assert.ThrowsAsync<MailBackendException>(() => s.StatAsync(path, default));
        var reads = _backend.DownloadCalls.Count;

        await s.SyncNowAsync();
        Assert.Equal(reads + 1, _backend.DownloadCalls.Count);
        Assert.True(File.Exists(cache));
        Assert.Equal(raw, Data(await s.ReadAsync(path, 0, 100000, default)));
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
        Assert.Empty(_backend.DownloadCalls);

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
        await s.SyncNowAsync();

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
        await s.SyncNowAsync();
        var name = SynthName(at, "<m@x>", uid, "move me");
        var path = Root + "/objects/2026-12-17/" + name;

        var moved = await s.MoveAsync(path, Root + "/trash", null, default);
        Assert.Equal(Root + "/trash/2026-12-17/" + name, moved["path"]);
        Assert.Single(_backend.MoveCalls);
        Assert.Equal(("inbox", uid, "trash"), _backend.MoveCalls[0]);
        Assert.Empty(Items(await s.ReadDirAsync(Root + "/objects", null, null, false, null, default)));

        var trashed = await s.ReadDirAsync(Root + "/trash", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-17" }, Names(trashed));
        var day = await s.ReadDirAsync(Root + "/trash/2026-12-17", null, null, false, null, default);
        Assert.Equal(new[] { name }, Names(day));

        // Renaming inside the same box is a local index change only.
        var movedPath = Root + "/trash/2026-12-17/" + name;
        var renamed = await s.MoveAsync(movedPath, Root + "/trash/2026-12-17", "renamed.eml", default);
        Assert.Equal("renamed.eml", renamed["name"]);
        Assert.Equal(Root + "/trash/2026-12-17/renamed.eml", renamed["path"]);
        Assert.Single(_backend.MoveCalls);
        var day2 = await s.ReadDirAsync(Root + "/trash/2026-12-17", null, null, false, null, default);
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
        var moved = await s.MoveAsync(path, Root + "/trash", null, default);
        Assert.Equal(Root + "/trash/2026-12-18/" + name, moved["path"]);
        Assert.Equal(2, _backend.AppendCalls.Count);
        Assert.Equal("trash", _backend.AppendCalls[1].Box);
        Assert.Equal("p@x", _backend.AppendCalls[1].Key);
        Assert.Equal(raw, _backend.AppendedRaw[1]);
        Assert.Empty(_backend.MoveCalls);

        // The appended copy now carries a server UID, so deleting it is refused.
        var refused = await Assert.ThrowsAsync<MailBackendException>(
            () => s.DeleteAsync(Root + "/trash/2026-12-18/" + name, default));
        Assert.Equal("server_delete_forbidden", refused.Code);
        Assert.Single(_backend.Boxes["trash"].Messages);
    }

    [Fact]
    public async Task DeleteRefusesServerMessagesAndKeepsThemListed()
    {
        var s = NewSession();
        var at = At("2026-12-17");
        var uid = _backend.Seed("inbox", at, "bye", "<b@x>");
        await s.SyncNowAsync();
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
        await s.SyncNowAsync();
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
        var back = await s.MoveAsync(Root + "/" + folder.Box + "/2026-12-17/" + name, Root + "/trash", null, default);
        Assert.Equal(Root + "/trash/2026-12-17/" + name, back["path"]);
        Assert.Equal(folder.Box, _backend.MoveCalls[1].From);
        Assert.Equal("trash", _backend.MoveCalls[1].To);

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
        await s.SyncNowAsync();
        await s.DisposeAsync();

        var backend2 = new FakeMailBackend();
        _session = new MailSession(new MailAccount { Email = Email }, _dir, backend2, autoSync: false);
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
    public async Task FirstSyncDownloadsNewestAndLaterSyncsAccumulateLocally()
    {
        var s = NewSession();
        _backend.RecentLimit = 3;
        _backend.Seed("inbox", At("2026-12-15"), "m1", "<1@x>");
        _backend.Seed("inbox", At("2026-12-16"), "m2", "<2@x>");
        _backend.Seed("inbox", At("2026-12-17"), "m3", "<3@x>");
        _backend.Seed("inbox", At("2026-12-18"), "m4", "<4@x>");
        _backend.Seed("inbox", At("2026-12-19"), "m5", "<5@x>");

        await s.SyncNowAsync();
        Assert.Equal(3, _backend.DownloadCalls.Count);
        var first = await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-19", "2026-12-18", "2026-12-17" }, Names(first));

        // New mail is downloaded on the next sync and the older local copies stay put.
        _backend.Seed("inbox", At("2026-12-20"), "m6", "<6@x>");
        await s.SyncNowAsync();
        Assert.Equal(4, _backend.DownloadCalls.Count);
        Assert.Equal(("inbox", 6u), _backend.DownloadCalls[^1]);
        var grown = await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-20", "2026-12-19", "2026-12-18", "2026-12-17" }, Names(grown));

        // Changing the initial-download limit does not trim messages already saved locally.
        _backend.RecentLimit = 1;
        _backend.Seed("inbox", At("2026-12-21"), "m7", "<7@x>");
        await s.SyncNowAsync();
        Assert.Equal(5, _backend.DownloadCalls.Count);
        var kept = await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-21", "2026-12-20", "2026-12-19", "2026-12-18", "2026-12-17" }, Names(kept));
        Assert.Equal(new[] { 3u, 4u, 5u, 6u, 7u }, _backend.DownloadCalls.Select(d => d.Uid).OrderBy(u => u).ToArray());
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
        await s.SyncNowAsync();
        Assert.Equal(4, _backend.DownloadCalls.Count);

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

        // The message itself reads from the local copy, and moves and deletes by its UID.
        var raw = FakeMailBackend.BuildRaw("middle", "<m@x>");
        var path = Root + "/objects/2026-12-16/" + oldName;
        var read = await s.ReadAsync(path, 0, 100000, default);
        Assert.Equal((long)raw.Length, read["size"]);
        Assert.Equal(raw, Data(read));
        Assert.Equal(4, _backend.DownloadCalls.Count);

        await s.MoveAsync(path, Root + "/trash", null, default);
        Assert.Equal(("inbox", 3u, "trash"), _backend.MoveCalls[0]);
        var trashed = await s.ReadDirAsync(Root + "/trash/2026-12-16", null, null, false, null, default);
        Assert.Equal(new[] { oldName }, Names(trashed));

        // Mail arriving later is a small delta and gets its envelope; the old names stand.
        _backend.Seed("inbox", At("2026-12-18"), "fresh", "<f@x>");
        await s.SyncNowAsync();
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
        await s.SyncNowAsync();
        var named = SynthName(At("2026-12-16"), "<o2@x>", 2, "old two");
        var before = Names(await s.ReadDirAsync(Root + "/objects/2026-12-16", null, null, false, null, default));
        Assert.Equal(new[] { named }, before);

        // UIDVALIDITY moves and the re-sync brings the old messages without
        // envelopes; the names and local copies the app already holds stay as they were.
        _backend.EnvelopeBudget = 1;
        _backend.Boxes["inbox"].UidValidity = 2;
        var downloadsBefore = _backend.DownloadCalls.Count;
        await s.SyncNowAsync();
        Assert.Equal(downloadsBefore, _backend.DownloadCalls.Count);
        var after = Names(await s.ReadDirAsync(Root + "/objects/2026-12-16", null, null, false, null, default));
        Assert.Equal(new[] { named }, after);
        var day15 = await s.ReadDirAsync(Root + "/objects/2026-12-15", null, null, false, null, default);
        Assert.Equal(new[] { SynthName(At("2026-12-15"), "<o1@x>", 1, "old one") }, Names(day15));
    }

    [Fact]
    public async Task BackgroundSyncRunsImmediatelyAndAgainAtTheInterval()
    {
        _backend.Seed("inbox", At("2026-12-17"), "first", "<1@x>");
        var cycles = 0;
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var s = NewSession(syncInterval: TimeSpan.FromMilliseconds(80), autoSync: true,
            syncCompleted: () =>
            {
                if (Interlocked.Increment(ref cycles) >= 2) reached.TrySetResult();
            });
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(_backend.SyncCalls.Count(c => c == "inbox") >= 2);

        _backend.Seed("inbox", At("2026-12-18"), "second", "<2@x>");
        var deadline = DateTime.UtcNow.AddSeconds(5);
        var names = Array.Empty<string>();
        while (DateTime.UtcNow < deadline)
        {
            var page = await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
            names = Names(page);
            if (names.Contains("2026-12-18")) break;
            await Task.Delay(30);
        }
        Assert.Contains("2026-12-18", names);

        await s.DisposeAsync();
        Assert.True(_backend.Disposed);
        var calls = _backend.SyncCalls.Count;
        await Task.Delay(250);
        Assert.Equal(calls, _backend.SyncCalls.Count);
    }

    [Fact]
    public async Task SyncCallbacksReportNewMailAndCompletion()
    {
        var synced = new List<(string Box, int Added)>();
        var completed = 0;
        var s = NewSession(
            boxSynced: (box, added) => { lock (synced) synced.Add((box, added)); },
            syncCompleted: () => Interlocked.Increment(ref completed));
        _backend.Seed("inbox", At("2026-12-17"), "a", "<a@x>");
        _backend.Seed("inbox", At("2026-12-17", 13), "b", "<b@x>");

        await s.SyncNowAsync();
        lock (synced) Assert.Equal(new[] { ("inbox", 2) }, synced.ToArray());
        Assert.Equal(1, completed);

        // Nothing changed on the server: a sync completes quietly without reporting new mail.
        await s.SyncNowAsync();
        lock (synced) Assert.Single(synced);
        Assert.Equal(2, completed);

        _backend.Seed("inbox", At("2026-12-18"), "c", "<c@x>");
        await s.SyncNowAsync();
        lock (synced) Assert.Equal(new[] { ("inbox", 2), ("inbox", 1) }, synced.ToArray());
        Assert.Equal(3, completed);

        // A failed sync still reports completion so the caller can refresh.
        _backend.SyncError = new MailBackendException("offline");
        await Assert.ThrowsAsync<MailBackendException>(() => s.SyncNowAsync());
        Assert.Equal(4, completed);
    }

    [Fact]
    public async Task CustomFoldersRefreshPersistAndAreDroppedWhenRemovedOnTheServer()
    {
        var changes = new List<IReadOnlyList<MailFolderInfo>>();
        var s = NewSession(foldersChanged: folders => changes.Add(folders.ToList()));
        var work = _backend.AddFolder("Work", "Work");
        var nested = _backend.AddFolder("Work/2026", "2026", 1);
        _backend.Seed(work.Box, At("2026-12-18"), "filed", "<w@x>");
        await s.SyncNowAsync();

        Assert.Contains(_backend.DownloadCalls, d => d.Box == work.Box);
        var folders = await s.ListFoldersAsync(default);
        Assert.Equal(new[] { work.Box, nested.Box }, folders.Select(f => f.Box).ToArray());
        var name = SynthName(At("2026-12-18"), "<w@x>", 1, "filed");
        var listed = await s.ReadDirAsync(Root + "/" + work.Box + "/2026-12-18", null, null, false, null, default);
        Assert.Equal(new[] { name }, Names(listed));
        Assert.Single(changes);

        // Unchanged folder lists do not notify again.
        await s.SyncNowAsync();
        Assert.Single(changes);

        // Removing a folder on the server drops it and its local messages.
        var cache = Path.Combine(_dir, "cache", MailUuid.UuidFromName(name) + ".eml");
        Assert.True(File.Exists(cache));
        _backend.Folders.RemoveAll(f => f.Box == nested.Box);
        await s.SyncNowAsync();
        Assert.Equal(work.Box, Assert.Single(await s.ListFoldersAsync(default)).Box);
        Assert.Equal(2, changes.Count);
        Assert.Equal(work.Box, Assert.Single(changes[1]).Box);

        await s.DisposeAsync();
        var backend2 = new FakeMailBackend();
        backend2.AddFolder("Work", "Work");
        _session = new MailSession(new MailAccount
        {
            Email = Email, Name = "Tester", Password = "pw", ImapHost = "imap.x.com", SmtpHost = "smtp.x.com",
        }, _dir, backend2, autoSync: false);
        var local = await _session.ListFoldersAsync(default);
        Assert.Equal(work.Box, Assert.Single(local).Box);
        Assert.Empty(backend2.SyncCalls);
    }

    [Fact]
    public async Task FolderListFailureKeepsPersistedCustomFoldersAndStillSyncsMail()
    {
        var s = NewSession();
        var work = _backend.AddFolder("Work", "Work");
        await s.SyncNowAsync();
        _backend.FoldersError = new MailBackendException("The folder list could not be read.");
        _backend.Seed("inbox", At("2026-12-18"), "still synced", "<s@x>");

        var ex = await Assert.ThrowsAsync<MailBackendException>(() => s.SyncNowAsync());
        Assert.Equal("The folder list could not be read.", ex.Message);
        var folders = await s.ListFoldersAsync(default);
        Assert.Equal(work.Box, Assert.Single(folders).Box);
        var names = Names(await s.ReadDirAsync(Root + "/objects", null, null, false, null, default));
        Assert.Equal(new[] { "2026-12-18" }, names);

        _backend.FoldersError = null;
        await s.SyncNowAsync();
        Assert.Equal(work.Box, Assert.Single(await s.ListFoldersAsync(default)).Box);
    }

    [Fact]
    public async Task FailedDownloadLeavesNoTraceAndNextSyncRetries()
    {
        var s = NewSession();
        var at = At("2026-12-17");
        var uid = _backend.Seed("inbox", at, "later", "<l@x>");
        _backend.DownloadError = new MailBackendException("download failed");

        var ex = await Assert.ThrowsAsync<MailBackendException>(() => s.SyncNowAsync());
        Assert.Equal("download failed", ex.Message);
        Assert.Empty(Names(await s.ReadDirAsync(Root + "/objects", null, null, false, null, default)));
        var staging = Path.Combine(_dir, "staging");
        Assert.True(!Directory.Exists(staging) || Directory.GetFiles(staging).Length == 0);
        var indexPath = Path.Combine(_dir, "index.json");
        if (File.Exists(indexPath))
            Assert.DoesNotContain(MailUuid.Synth(at.ToUnixTimeMilliseconds(), "<l@x>", uid), File.ReadAllText(indexPath));
        Assert.Single(_backend.DownloadCalls);

        _backend.DownloadError = null;
        await s.SyncNowAsync();
        Assert.Equal(2, _backend.DownloadCalls.Count);
        var name = SynthName(at, "<l@x>", uid, "later");
        Assert.Equal(new[] { name }, Names(
            await s.ReadDirAsync(Root + "/objects/2026-12-17", null, null, false, null, default)));
        Assert.True(File.Exists(Path.Combine(_dir, "cache", MailUuid.UuidFromName(name) + ".eml")));
    }

    [Fact]
    public async Task MessagesVanishingBeforeDownloadAreSkippedAndNotRetried()
    {
        var s = NewSession();
        _backend.Seed("inbox", At("2026-12-17"), "gone", "<g@x>");
        _backend.DownloadError = MailBackendException.NotFound("The message is no longer on the mail server.");

        await s.SyncNowAsync();
        Assert.Empty(Names(await s.ReadDirAsync(Root + "/objects", null, null, false, null, default)));
        var downloads = _backend.DownloadCalls.Count;
        _backend.DownloadError = null;

        _backend.Seed("inbox", At("2026-12-18"), "fresh", "<f@x>");
        await s.SyncNowAsync();
        Assert.Equal(downloads + 1, _backend.DownloadCalls.Count);
        var fresh = await s.ReadDirAsync(Root + "/objects", null, null, false, null, default);
        Assert.Equal(new[] { "2026-12-18" }, Names(fresh));
    }

    [Fact]
    public async Task MissingServerFolderClearsLocalMessages()
    {
        var s = NewSession();
        var uid = _backend.Seed("inbox", At("2026-12-17"), "a", "<a@x>");
        await s.SyncNowAsync();
        var name = SynthName(At("2026-12-17"), "<a@x>", uid, "a");
        var cache = Path.Combine(_dir, "cache", MailUuid.UuidFromName(name) + ".eml");
        Assert.True(File.Exists(cache));

        _backend.Boxes.Remove("inbox");
        await s.SyncNowAsync();
        Assert.Empty(Names(await s.ReadDirAsync(Root + "/objects", null, null, false, null, default)));
        Assert.False(File.Exists(cache));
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
        Directory.CreateDirectory(Path.Combine(_dir, "cache"));
        File.WriteAllBytes(Path.Combine(_dir, "cache", id + ".eml"), new byte[] { 1, 2, 3 });

        var s = NewSession();
        var stored = File.ReadAllText(Path.Combine(_dir, "index.json"));
        Assert.DoesNotContain(legacy[(id.Length + 2)..], stored);
        var day = await s.ReadDirAsync(Root + "/objects/2026-07-14", null, null, false, null, default);
        Assert.Equal(new[] { MailUuid.MailFilename(id, "产品检验统计表") }, Names(day));

        // A message synced afterwards is repaired as its entry is named.
        await s.SyncNowAsync();
        var fresh = await s.StatAsync(Root + "/objects/2026-07-15", default);
        Assert.Equal("2026-07-15", fresh["name"]);
        var day15 = await s.ReadDirAsync(Root + "/objects/2026-07-15", null, null, false, null, default);
        Assert.Equal(new[] { SynthName(At("2026-07-15", 12), "<new@x>", 2, "产品检验统计表") }, Names(day15));
    }

    [Fact]
    public async Task DisposeStopsBackgroundSyncAndRejectsLaterSyncs()
    {
        _backend.Seed("inbox", At("2026-12-17"), "m", "<m@x>");
        var s = NewSession(syncInterval: TimeSpan.FromMilliseconds(40), autoSync: true);
        await Task.Delay(120);
        await s.DisposeAsync();
        Assert.True(_backend.Disposed);
        var calls = _backend.SyncCalls.Count;
        await Task.Delay(200);
        Assert.Equal(calls, _backend.SyncCalls.Count);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => s.SyncNowAsync());
    }

    [Fact]
    public async Task ReadViewServesSlimMessageAndRebuildsWhenTheCacheChanges()
    {
        var s = NewSession();
        var at = At("2026-12-22", 9);
        var uid = _backend.Seed("inbox", at, SlimMailFixture.Subject, SlimMailFixture.MessageId, SlimMailFixture.Raw);
        await s.SyncNowAsync();
        var name = SynthName(at, SlimMailFixture.MessageId, uid, SlimMailFixture.Subject);
        var path = Root + "/objects/2026-12-22/" + name;

        var view = await s.ReadViewAsync(path, 0, 4 * 1024 * 1024, default);
        var full = Data(view);
        Assert.Equal((long)full.Length, view["size"]);
        Assert.True(full.Length < 40_000, $"view length {full.Length}");
        var text = Encoding.ASCII.GetString(full);
        Assert.Contains("X-BkCad-Part: 3", text);
        Assert.DoesNotContain(Convert.ToBase64String(SlimMailFixture.BigPng)[..48], text);

        var head = await s.ReadViewAsync(path, 10, 25, default);
        Assert.Equal(full[10..35], Data(head));
        Assert.Equal((long)full.Length, head["size"]);
        var tail = await s.ReadViewAsync(path, full.Length - 5, 100, default);
        Assert.Equal(full[^5..], Data(tail));
        var beyond = await s.ReadViewAsync(path, full.Length + 9, 100, default);
        Assert.Empty(Data(beyond));
        Assert.Equal((long)full.Length, beyond["size"]);
        var zero = await s.ReadViewAsync(path, 0, 0, default);
        Assert.Empty(Data(zero));

        var rawHead = await s.ReadAsync(path, 0, 100, default);
        Assert.Equal((long)SlimMailFixture.Raw.Length, rawHead["size"]);
        Assert.Equal(SlimMailFixture.Raw[..100], Data(rawHead));

        var cache = Path.Combine(_dir, "cache", MailUuid.UuidFromName(name) + ".eml");
        Assert.Equal(cache, s.MessageFilePath(path));
        var changed = FakeMailBackend.BuildRaw("changed", SlimMailFixture.MessageId);
        File.WriteAllBytes(cache, changed);
        var rebuilt = Encoding.ASCII.GetString(Data(await s.ReadViewAsync(path, 0, 64 * 1024, default)));
        Assert.Contains("Subject: changed", rebuilt);
        Assert.DoesNotContain("X-BkCad-Part", rebuilt);

        var missing = await Assert.ThrowsAsync<MailBackendException>(
            () => s.ReadViewAsync(Root + "/objects/2026-12-22/nope", 0, 10, default));
        Assert.Equal("not_found", missing.Code);
    }

    [Fact]
    public async Task AttachmentPartTokensPageThroughDecodedBytesAndExpire()
    {
        var s = NewSession();
        var at = At("2026-12-22", 9);
        var uid = _backend.Seed("inbox", at, SlimMailFixture.Subject, SlimMailFixture.MessageId, SlimMailFixture.Raw);
        await s.SyncNowAsync();
        var name = SynthName(at, SlimMailFixture.MessageId, uid, SlimMailFixture.Subject);
        var path = Root + "/objects/2026-12-22/" + name;

        var opened = await s.OpenPartAsync(path, 3, default);
        var token = (string)opened["token"]!;
        Assert.Equal((long)SlimMailFixture.BigPng.Length, opened["size"]);

        var head = s.ReadPart(token, 0, 1000);
        Assert.Equal(SlimMailFixture.BigPng[..1000], Data(head));
        Assert.Equal((long)SlimMailFixture.BigPng.Length, head["size"]);
        var middle = s.ReadPart(token, 100_000, 4096);
        Assert.Equal(SlimMailFixture.BigPng[100_000..104_096], Data(middle));
        var tail = s.ReadPart(token, SlimMailFixture.BigPng.Length - 10, 100);
        Assert.Equal(SlimMailFixture.BigPng[^10..], Data(tail));
        var beyond = s.ReadPart(token, SlimMailFixture.BigPng.Length + 5, 10);
        Assert.Empty(Data(beyond));
        var zero = s.ReadPart(token, 0, 0);
        Assert.Empty(Data(zero));

        s.ClosePart(token);
        var closed = Assert.Throws<MailBackendException>(() => s.ReadPart(token, 0, 10));
        Assert.Equal("not_found", closed.Code);

        var nestedOpen = await s.OpenPartAsync(path, 6, default);
        var nestedView = s.ReadPart((string)nestedOpen["token"]!, 0, 100_000);
        var nested = Data(nestedView);
        Assert.Equal((long)nested.Length, nestedOpen["size"]);
        Assert.Contains("Inner message", Encoding.ASCII.GetString(nested));

        var tokens = new List<string>();
        for (var i = 0; i < 9; i++)
            tokens.Add((string)(await s.OpenPartAsync(path, 0, default))["token"]!);
        var evicted = Assert.Throws<MailBackendException>(() => s.ReadPart(tokens[0], 0, 10));
        Assert.Equal("not_found", evicted.Code);
        Assert.NotEmpty(Data(s.ReadPart(tokens[8], 0, 10)));

        var missing = await Assert.ThrowsAsync<MailBackendException>(
            () => s.OpenPartAsync(Root + "/objects/2026-12-22/nope", 0, default));
        Assert.Equal("not_found", missing.Code);
    }

    [Fact]
    public async Task SendMarksTheAnsweredMessageOnTheServer()
    {
        var s = NewSession((raw, ct) => Task.CompletedTask);
        _backend.Seed("inbox", At("2026-12-17"), "question", "<q@x>");
        await s.SyncNowAsync();

        var raw = Encoding.UTF8.GetBytes(
            "From: u@x.com\r\nTo: a@x.com\r\nSubject: Re\r\nMessage-ID: <r@x>\r\nIn-Reply-To: <q@x>\r\n\r\nbody\r\n");
        await s.SendAsync(raw, default);

        // The answered state is written to the server, which is what makes the
        // replied marker follow the account to another computer.
        Assert.True(_backend.Boxes["inbox"].Messages[0].Answered);
        var flags = await s.FlaggedIdsAsync();
        Assert.True(flags.TryGetValue("inbox", out var box));
        Assert.Single(box!["answered"]);
    }

    [Fact]
    public async Task ReadsAndWritesTheStarredFlagOnTheServer()
    {
        var s = NewSession();
        var uid = _backend.Seed("inbox", At("2026-12-17"), "star me", "<s@x>");
        await s.SyncNowAsync();
        var id = (await s.FolderMessageIdsAsync())["inbox"][0];

        await s.SetFlagAsync(id, MailFlag.Starred, true, default);
        Assert.True(_backend.Boxes["inbox"].Messages[0].Starred);
        var flags = await s.FlaggedIdsAsync();
        Assert.Equal(new[] { id }, flags["inbox"]["starred"]);

        await s.SetFlagAsync(id, MailFlag.Starred, false, default);
        Assert.False(_backend.Boxes["inbox"].Messages[0].Starred);
    }
}
