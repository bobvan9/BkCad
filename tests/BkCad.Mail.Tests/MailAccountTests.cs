using BkCad.App.Mail;

namespace BkCad.Mail.Tests;

public sealed class MailAccountTests
{
    [Fact]
    public void DomainAndKnownProviders()
    {
        Assert.Equal("qq.com", MailServerGuess.Domain("  user@QQ.com  ").ToLowerInvariant());
        Assert.Equal("", MailServerGuess.Domain("nope"));
        Assert.Equal("", MailServerGuess.Domain("trailing@"));
        Assert.Equal("sub.corp.example", MailServerGuess.Domain("user@sub.corp.example."));
        Assert.Equal(new MailServerSpec("imap.qq.com", 993, "ssl"), MailServerGuess.GuessImap("u@qq.com"));
        Assert.Equal(new MailServerSpec("imap.qq.com", 993, "ssl"), MailServerGuess.GuessImap("u@foxmail.com"));
        Assert.Equal(new MailServerSpec("smtp.office365.com", 587, "starttls"), MailServerGuess.GuessSmtp("u@outlook.com"));
        Assert.Equal("imap.mail.me.com", MailServerGuess.GuessImap("u@icloud.com").Host);
        Assert.Equal(new MailServerSpec("smtp.mail.me.com", 587, "starttls"), MailServerGuess.GuessSmtp("u@me.com"));
        Assert.Equal(new MailServerSpec("imap.corp.example", 993, "ssl"), MailServerGuess.GuessImap("u@corp.example"));
        Assert.Equal(new MailServerSpec("smtp.corp.example", 465, "ssl"), MailServerGuess.GuessSmtp("u@corp.example"));
        Assert.Equal("imap.example.com", MailServerGuess.GuessImap("").Host);
        Assert.Equal("smtp.example.com", MailServerGuess.GuessSmtp(null).Host);
    }

    [Fact]
    public void DefaultsAndNormalization()
    {
        Assert.Equal(993, MailServerGuess.DefaultImapPort("ssl"));
        Assert.Equal(143, MailServerGuess.DefaultImapPort("starttls"));
        Assert.Equal(143, MailServerGuess.DefaultImapPort("none"));
        Assert.Equal(465, MailServerGuess.DefaultSmtpPort("ssl"));
        Assert.Equal(587, MailServerGuess.DefaultSmtpPort("starttls"));
        Assert.Equal(25, MailServerGuess.DefaultSmtpPort("none"));
        Assert.Equal("ssl", MailAccountStore.NormalizeSecurity(null));
        Assert.Equal("ssl", MailAccountStore.NormalizeSecurity("bogus"));
        Assert.Equal("starttls", MailAccountStore.NormalizeSecurity("starttls"));
        Assert.Equal("none", MailAccountStore.NormalizeSecurity("none"));
    }

    [Fact]
    public void EffectiveUsernameAndDisplayNameFallBack()
    {
        var a = new MailAccount { Email = "u@x.com" };
        Assert.Equal("u@x.com", a.EffectiveUsername);
        Assert.Equal("u@x.com", a.DisplayName);
        a.Username = "login";
        a.Name = "Ada";
        Assert.Equal("login", a.EffectiveUsername);
        Assert.Equal("Ada", a.DisplayName);
        var b = a.Clone();
        Assert.NotSame(a, b);
        Assert.Equal("Ada", b.Name);
        Assert.Equal("login", b.Username);
    }

    [Fact]
    public void StoreProtectsPasswordAndRoundTrips()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bkcad_mail_tests", Guid.NewGuid().ToString("N"));
        var old = Environment.GetEnvironmentVariable("BKCad_DATA");
        try
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", dir);
            Assert.Null(MailAccountStore.Load());
            var a = new MailAccount
            {
                Email = " u@x.com ",
                Name = "Ada",
                Username = "",
                Password = "s3cret-pass",
                ImapHost = " imap.x.com ",
                ImapPort = 993,
                ImapSecurity = "weird",
                SmtpHost = "smtp.x.com",
                SmtpPort = 587,
                SmtpSecurity = "starttls",
            };
            MailAccountStore.Save(a);
            var raw = File.ReadAllText(MailAccountStore.FilePath);
            Assert.DoesNotContain("s3cret-pass", raw);

            var loaded = MailAccountStore.Load();
            Assert.NotNull(loaded);
            Assert.Equal("u@x.com", loaded!.Email);
            Assert.Equal("Ada", loaded.Name);
            Assert.Equal("s3cret-pass", loaded.Password);
            Assert.Equal("imap.x.com", loaded.ImapHost);
            Assert.Equal("ssl", loaded.ImapSecurity);
            Assert.Equal("smtp.x.com", loaded.SmtpHost);
            Assert.Equal(587, loaded.SmtpPort);
            Assert.Equal("starttls", loaded.SmtpSecurity);

            File.WriteAllText(MailAccountStore.FilePath, "{broken");
            Assert.Null(MailAccountStore.Load());
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", old);
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
