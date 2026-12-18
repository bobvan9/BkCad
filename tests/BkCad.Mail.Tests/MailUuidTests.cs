using BkCad.App.Mail;

namespace BkCad.Mail.Tests;

public sealed class MailUuidTests
{
    [Fact]
    public void FormatLaysOutUuidV7()
    {
        var rnd = new byte[10];
        for (var i = 0; i < rnd.Length; i++) rnd[i] = 0xFF;
        var uuid = MailUuid.Format(0x0190ABCD1234, rnd);
        Assert.Equal(36, uuid.Length);
        Assert.Equal('-', uuid[8]);
        Assert.Equal('-', uuid[13]);
        Assert.Equal('-', uuid[18]);
        Assert.Equal('-', uuid[23]);
        Assert.Equal("0190abcd-1234-7fff-bfff-ffffffffffff", uuid);
        Assert.Equal(0x0190ABCD1234, MailUuid.MsFromUuid(uuid));
    }

    [Fact]
    public void SynthIsStableAndDependsOnAllInputs()
    {
        var a = MailUuid.Synth(1700000000000, "<m@x>", 7);
        var b = MailUuid.Synth(1700000000000, "<m@x>", 7);
        Assert.Equal(a, b);
        Assert.NotEqual(a, MailUuid.Synth(1700000000000, "<m@x>", 8));
        Assert.NotEqual(a, MailUuid.Synth(1700000000001, "<m@x>", 7));
        Assert.NotEqual(a, MailUuid.Synth(1700000000000, "<n@x>", 7));
        Assert.Equal(1700000000000, MailUuid.MsFromUuid(a));
    }

    [Fact]
    public void DayFolderIsUtcDate()
    {
        Assert.Equal("1970-01-01", MailUuid.DayFolder(0));
        Assert.Equal("2023-11-14", MailUuid.DayFolder(1700000000000));
        Assert.Equal("1970-01-01", MailUuid.DayFolder(-5));
        Assert.Equal("9999-12-31", MailUuid.DayFolder(long.MaxValue));
    }

    [Fact]
    public void MailFilenameCarriesBase64UrlSubject()
    {
        var id = MailUuid.Synth(1700000000000, "<m@x>", 3);
        var name = MailUuid.MailFilename(id, "Q4 report: a/b?c");
        Assert.StartsWith(id + "--", name);
        var encoded = name[(id.Length + 2)..];
        Assert.DoesNotContain('+', encoded);
        Assert.DoesNotContain('/', encoded);
        Assert.DoesNotContain('=', encoded);
        Assert.Equal(id, MailUuid.UuidFromName(name));
        Assert.Equal("plain", MailUuid.UuidFromName("plain"));
        Assert.EndsWith("--", MailUuid.MailFilename(id, ""));
    }

    [Fact]
    public void SubjectFromNameReadsTheBase64Tail()
    {
        var id = MailUuid.Synth(1700000000000, "<m@x>", 3);
        var name = MailUuid.MailFilename(id, "产品 A/B?");
        Assert.Equal("产品 A/B?", MailUuid.SubjectFromName(name));
        Assert.Equal("", MailUuid.SubjectFromName(MailUuid.MailFilename(id, "")));
        Assert.Null(MailUuid.SubjectFromName("plain"));
    }

    [Fact]
    public void MessageKeyTrims()
    {
        Assert.Equal("<id@x>", MailUuid.MessageKey("  <id@x> "));
        Assert.Equal("", MailUuid.MessageKey(null));
    }
}
