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
}
