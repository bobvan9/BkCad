using BkCad.App.Mail;

namespace BkCad.Mail.Tests;

public sealed class MailWorkspaceLinksTests
{
    [Theory]
    [InlineData("https://mail.qq.com/cgi-bin/ftnExs_download?sid=abc", "https://mail.qq.com/cgi-bin/ftnExs_download?sid=abc")]
    [InlineData("http://example.com/download", "http://example.com/download")]
    [InlineData("HTTPS://Example.COM/Path", "https://example.com/Path")]
    public void BrowserUrlKeepsWebLinks(string raw, string expected)
        => Assert.Equal(expected, MailWorkspace.BrowserUrl(raw));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("mailto:someone@example.com")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows/system.ini")]
    [InlineData("/relative/path")]
    [InlineData("not a url")]
    public void BrowserUrlRejectsEverythingElse(string? raw)
        => Assert.Null(MailWorkspace.BrowserUrl(raw));

    [Fact]
    public void ParseMailtoReadsRecipientsAndPrefill()
    {
        var draft = MailWorkspace.ParseMailto(
            "mailto:ana@example.com,bob@example.com?cc=carol@example.com&subject=Hello%20World&body=Line%201%0ALine%202");
        Assert.NotNull(draft);
        Assert.Equal("ana@example.com,bob@example.com", draft.To);
        Assert.Equal("carol@example.com", draft.Cc);
        Assert.Equal("Hello World", draft.Subject);
        Assert.Equal("Line 1\nLine 2", draft.Body);
    }

    [Fact]
    public void ParseMailtoMergesRepeatedAndEncodedFields()
    {
        var draft = MailWorkspace.ParseMailto(
            "MAILTO:ana@example.com?to=bob@example.com&to=carol@example.com&cc=dave@example.com&cc=erin@example.com&subject=A%26B%3DC&body=100%25");
        Assert.NotNull(draft);
        Assert.Equal("ana@example.com, bob@example.com, carol@example.com", draft.To);
        Assert.Equal("dave@example.com, erin@example.com", draft.Cc);
        Assert.Equal("A&B=C", draft.Subject);
        Assert.Equal("100%", draft.Body);
    }

    [Fact]
    public void ParseMailtoDecodesEncodedRecipientValuesAndFlattensSubject()
    {
        var draft = MailWorkspace.ParseMailto(
            "mailto:?to=Jane%20Doe%20%3Cjane%40example.com%3E&subject=Hello%0D%0AWorld&body=Hi%20there");
        Assert.NotNull(draft);
        Assert.Equal("Jane Doe <jane@example.com>", draft.To);
        Assert.Equal("Hello World", draft.Subject);
        Assert.Equal("Hi there", draft.Body);
    }

    [Fact]
    public void ParseMailtoKeepsEmptyMailtoAndIgnoresBcc()
    {
        var empty = MailWorkspace.ParseMailto("mailto:");
        Assert.NotNull(empty);
        Assert.Equal("", empty.To);
        Assert.Equal("", empty.Cc);
        Assert.Equal("", empty.Subject);
        Assert.Equal("", empty.Body);

        var hidden = MailWorkspace.ParseMailto("mailto:ana@example.com?bcc=hidden@example.com&subject=Hi");
        Assert.NotNull(hidden);
        Assert.Equal("ana@example.com", hidden.To);
        Assert.Equal("", hidden.Cc);
        Assert.Equal("", hidden.Body);
        Assert.Equal("Hi", hidden.Subject);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://example.com")]
    [InlineData("javascript:alert(1)")]
    [InlineData("mailto")]
    public void ParseMailtoRejectsEverythingElse(string? raw)
        => Assert.Null(MailWorkspace.ParseMailto(raw));
}
