using System.Globalization;
using System.Text;
using BkCad.App.Mail;

namespace BkCad.Mail.Tests;

public sealed class MailRepliedTests : IDisposable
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

    private static DateTimeOffset At(string day, int hour = 12, int minute = 0) =>
        DateTimeOffset.Parse(day + "T00:00:00Z", CultureInfo.InvariantCulture).AddHours(hour).AddMinutes(minute);

    private static byte[] ReplyRaw(string messageId, string? inReplyTo, string? references = null)
    {
        var lines = new List<string>
        {
            "From: Me <me@x.com>",
            "To: Ana <ana@x.com>",
            "Subject: Re: Question",
            "Date: Tue, 15 Sep 2026 10:00:00 +0000",
            $"Message-ID: {messageId}",
        };
        if (!string.IsNullOrEmpty(inReplyTo)) lines.Add($"In-Reply-To: {inReplyTo}");
        if (!string.IsNullOrEmpty(references)) lines.Add($"References: {references}");
        lines.Add("");
        lines.Add("My answer.");
        return Encoding.UTF8.GetBytes(string.Join("\r\n", lines) + "\r\n");
    }

    private static async Task<string> OnlyMessageIdAsync(MailSession session, DateTimeOffset date)
    {
        var day = MailUuid.DayFolder(date.ToUnixTimeMilliseconds());
        var page = await session.ReadDirAsync(Root + "/objects/" + day, null, null, false, null, default);
        var items = (List<Dictionary<string, object?>>)page["items"]!;
        return MailUuid.UuidFromName((string)items.Single()["name"]!);
    }

    [Fact]
    public void ParsesFoldedReplyHeadersCaseInsensitively()
    {
        var raw = string.Join("\r\n", new[]
        {
            "From: a@x.com",
            "message-id: <reply@example>",
            "in-reply-to:",
            " <original@example>",
            "references: <root@example>",
            "\t<original@example>",
            "References: <extra@example>",
            "",
            "In-Reply-To: <body@example>",
            "References: <body@example>",
        });

        var headers = MailReplied.Parse(raw);
        Assert.Equal("reply@example", headers.MessageId);
        Assert.Equal("original@example", headers.TargetId);
    }

    [Fact]
    public void FallsBackToTheLastReferenceAndIgnoresTheBody()
    {
        var raw = "References: <root@example>\r\n <answered@example>\r\n\r\n"
            + "References: <body@example>\r\nIn-Reply-To: <body@example>\r\n";

        var headers = MailReplied.Parse(raw);
        Assert.Equal("", headers.MessageId);
        Assert.Equal("answered@example", headers.TargetId);
    }

    [Fact]
    public void NormalizesEnvelopeKeysAndReadsHeadersFromFiles()
    {
        Assert.Equal("id@example", MailReplied.NormalizeId("  <id@example> "));
        Assert.Equal("id@example", MailReplied.NormalizeId("id@example"));
        Assert.Equal("", MailReplied.NormalizeId(null));
        Assert.Null(MailReplied.Read(Path.Combine(_dir, "missing.eml")));

        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "message.eml");
        File.WriteAllText(file, "Message-ID: <m@example>\r\nIn-Reply-To: <target@example>\r\n\r\nbody");
        Assert.Equal(new MailReplied.Headers("m@example", "target@example"), MailReplied.Read(file));
    }

    [Fact]
    public async Task FindsReceivedMessageAnsweredFromAnotherComputer()
    {
        var s = NewSession();
        var originalDate = At("2026-09-14", 9);
        _backend.Seed("inbox", originalDate, "Question", "<question@example>");
        var otherDate = At("2026-09-15", 10);
        _backend.Seed("inbox", otherDate, "Other", "<other@example>");
        _backend.Seed("sent", At("2026-09-16", 11), "Re: Question", "<reply@example>",
            ReplyRaw("<reply@example>", "<question@example>", "<question@example>"));
        _backend.Seed("sent", At("2026-09-16", 12), "Fwd: Question", "<forward@example>",
            ReplyRaw("<forward@example>", null, null));
        await s.SyncNowAsync();

        var ids = await s.RepliedMessageIdsAsync();
        Assert.Equal(new[] { await OnlyMessageIdAsync(s, originalDate) }, ids);
    }

    [Fact]
    public async Task FallsBackToTheLastReferenceForTheAnsweredMessage()
    {
        var s = NewSession();
        var rootDate = At("2026-09-13", 9);
        _backend.Seed("inbox", rootDate, "Root", "<root@example>");
        var answeredDate = At("2026-09-14", 9);
        _backend.Seed("inbox", answeredDate, "Question", "<question@example>");
        _backend.Seed("sent", At("2026-09-15", 11), "Re: Question", "<reply@example>",
            ReplyRaw("<reply@example>", null, "<root@example>\r\n <question@example>"));
        await s.SyncNowAsync();

        var ids = await s.RepliedMessageIdsAsync();
        Assert.Equal(new[] { await OnlyMessageIdAsync(s, answeredDate) }, ids);
    }

    [Fact]
    public async Task MatchesAnOlderReceivedMessageWhoseIndexEntryHasNoMessageKey()
    {
        _backend.EnvelopeBudget = 1;
        var s = NewSession();
        var oldDate = At("2026-09-01", 9);
        _backend.Seed("inbox", oldDate, "Old question", "<old@example>");
        _backend.Seed("inbox", At("2026-09-02", 9), "Newer mail", "<newer@example>");
        _backend.Seed("sent", At("2026-09-03", 9), "Re: Old question", "<reply@example>",
            ReplyRaw("<reply@example>", "<old@example>"));
        await s.SyncNowAsync();

        var ids = await s.RepliedMessageIdsAsync();
        Assert.Equal(new[] { await OnlyMessageIdAsync(s, oldDate) }, ids);
    }

    [Fact]
    public async Task NoSentRepliesMeansNoRepliedIds()
    {
        var s = NewSession();
        _backend.Seed("inbox", At("2026-09-14", 9), "Question", "<question@example>");
        await s.SyncNowAsync();

        Assert.Empty(await s.RepliedMessageIdsAsync());
    }
}
