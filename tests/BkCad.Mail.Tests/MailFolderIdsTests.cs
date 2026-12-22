using System.Globalization;
using BkCad.App.Mail;

namespace BkCad.Mail.Tests;

public sealed class MailFolderIdsTests : IDisposable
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

    private MailSession NewSession()
    {
        var account = new MailAccount
        {
            Email = Email, Name = "Tester", Password = "pw", ImapHost = "imap.x.com", SmtpHost = "smtp.x.com",
        };
        _session = new MailSession(account, _dir, _backend, autoSync: false);
        return _session;
    }

    private static DateTimeOffset At(string day, int hour = 12) =>
        DateTimeOffset.Parse(day + "T00:00:00Z", CultureInfo.InvariantCulture).AddHours(hour);

    private static async Task<string[]> NamesAsync(MailSession session, string dayDir)
    {
        var page = await session.ReadDirAsync(dayDir, null, null, false, null, default);
        var items = (List<Dictionary<string, object?>>)page["items"]!;
        return items.Select(item => (string)item["name"]!).ToArray();
    }

    private static async Task<string> OnlyIdAsync(MailSession session, string boxDir, string day)
    {
        var names = await NamesAsync(session, boxDir + "/" + day);
        return MailUuid.UuidFromName(Assert.Single(names));
    }

    [Fact]
    public async Task ReportsEveryBoxAndCustomFolderAndFollowsMoves()
    {
        var folder = _backend.AddFolder("Work/2026", "2026", 1);
        _backend.AddFolder("Empty", "Empty", 0);
        var s = NewSession();
        const string day = "2026-12-17";
        _backend.Seed("inbox", At(day, 9), "inbox note", "<inbox@x>");
        _backend.Seed("sent", At(day, 10), "sent note", "<sent@x>");
        _backend.Seed("snoozed", At(day, 11), "snoozed note", "<snoozed@x>");
        _backend.Seed("trash", At(day, 12), "trash note", "<trash@x>");
        _backend.Seed(folder.Box, At(day, 13), "work note", "<work@x>");
        await s.SyncNowAsync();

        var inboxId = await OnlyIdAsync(s, Root + "/objects", day);
        var sentId = await OnlyIdAsync(s, Root + "/sent", day);
        var snoozedId = await OnlyIdAsync(s, Root + "/snoozed", day);
        var trashId = await OnlyIdAsync(s, Root + "/trash", day);
        var workId = await OnlyIdAsync(s, Root + "/" + folder.Box, day);

        var map = await s.FolderMessageIdsAsync();
        Assert.Equal(new[] { inboxId }, map["inbox"]);
        Assert.Equal(new[] { sentId }, map["sent"]);
        Assert.Equal(new[] { snoozedId }, map["snoozed"]);
        Assert.Equal(new[] { trashId }, map["trash"]);
        Assert.Equal(new[] { workId }, map[folder.Box]);

        // Moving a message moves its id between the boxes the page reads.
        var inboxName = Assert.Single(await NamesAsync(s, Root + "/objects/" + day));
        var moved = await s.MoveAsync(Root + "/objects/" + day + "/" + inboxName, Root + "/trash", null, default);
        map = await s.FolderMessageIdsAsync();
        Assert.Empty(map["inbox"]);
        Assert.Equal(2, map["trash"].Count);
        Assert.Contains(inboxId, map["trash"]);
        Assert.Contains(trashId, map["trash"]);

        var movedPath = (string)moved["path"]!;
        var movedName = movedPath[(movedPath.LastIndexOf('/') + 1)..];
        var movedToWork = await s.MoveAsync(Root + "/trash/" + day + "/" + movedName, Root + "/" + folder.Box, null, default);
        map = await s.FolderMessageIdsAsync();
        Assert.Equal(new[] { trashId }, map["trash"]);
        Assert.Equal(2, map[folder.Box].Count);
        Assert.Contains(inboxId, map[folder.Box]);
        Assert.Contains(workId, map[folder.Box]);
        Assert.Equal(Root + "/" + folder.Box + "/" + day + "/" + movedName, movedToWork["path"]);
    }

    [Fact]
    public async Task EmptyMailboxHasNoIdsInAnyBox()
    {
        var s = NewSession();
        await s.SyncNowAsync();
        var map = await s.FolderMessageIdsAsync();
        Assert.All(map.Values, ids => Assert.Empty(ids));
    }
}
