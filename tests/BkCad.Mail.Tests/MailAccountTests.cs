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
        Assert.Equal(new MailServerSpec("imap.qiye.aliyun.com", 993, "ssl"), MailServerGuess.GuessImap("u@corp.example"));
        Assert.Equal(new MailServerSpec("smtp.qiye.aliyun.com", 465, "ssl"), MailServerGuess.GuessSmtp("u@corp.example"));
        Assert.Equal(new MailServerSpec("imap.qiye.aliyun.com", 993, "ssl"), MailServerGuess.GuessImap(""));
        Assert.Equal(new MailServerSpec("smtp.qiye.aliyun.com", 465, "ssl"), MailServerGuess.GuessSmtp(null));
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
    public void BookNormalizeDropsDuplicatesAndFixesActive()
    {
        var book = new MailAccountBook();
        book.Accounts.Add(new MailAccount { Email = " a@x.com ", ImapPort = 0 });
        book.Accounts.Add(new MailAccount { Email = "A@X.COM" });
        book.Accounts.Add(new MailAccount { Email = "  " });
        book.Accounts.Add(new MailAccount
        {
            Email = "b@x.com", ImapPort = 143, ImapSecurity = "STARTTLS", SmtpPort = 0, SmtpSecurity = "bogus",
        });
        book.ActiveEmail = "missing@x.com";
        book.Normalize();
        Assert.Equal(2, book.Accounts.Count);
        Assert.Equal("a@x.com", book.Accounts[0].Email);
        Assert.Equal(993, book.Accounts[0].ImapPort);
        Assert.Equal("a@x.com", book.ActiveEmail);
        Assert.Equal("a@x.com", book.Active!.Email);
        Assert.Equal("b@x.com", book.Accounts[1].Email);
        Assert.Equal("starttls", book.Accounts[1].ImapSecurity);
        Assert.Equal(465, book.Accounts[1].SmtpPort);
        Assert.Equal("ssl", book.Accounts[1].SmtpSecurity);

        book.ActiveEmail = "B@X.COM";
        book.Normalize();
        Assert.Equal("b@x.com", book.ActiveEmail);
        Assert.Equal("b@x.com", book.Active!.Email);

        var empty = new MailAccountBook { ActiveEmail = "gone" };
        empty.Normalize();
        Assert.Equal("", empty.ActiveEmail);
        Assert.Null(empty.Active);
    }

    [Fact]
    public void StoreProtectsPasswordsAndRoundTripsBook()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bkcad_mail_tests", Guid.NewGuid().ToString("N"));
        var old = Environment.GetEnvironmentVariable("BKCad_DATA");
        try
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", dir);
            var initial = MailAccountStore.Load();
            Assert.Empty(initial.Accounts);
            Assert.Null(initial.Active);
            var book = new MailAccountBook { ActiveEmail = " u@x.com " };
            book.Accounts.Add(new MailAccount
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
            });
            book.Accounts.Add(new MailAccount
            {
                Email = "second@y.com",
                Name = "Bob",
                Password = "other-pass",
                ImapHost = "imap.y.com",
                SmtpHost = "smtp.y.com",
            });
            MailAccountStore.Save(book);
            var raw = File.ReadAllText(MailAccountStore.FilePath);
            Assert.DoesNotContain("s3cret-pass", raw);
            Assert.DoesNotContain("other-pass", raw);

            var loaded = MailAccountStore.Load();
            Assert.Equal(2, loaded.Accounts.Count);
            Assert.Equal("u@x.com", loaded.ActiveEmail);
            var first = loaded.Active;
            Assert.NotNull(first);
            Assert.Equal("u@x.com", first!.Email);
            Assert.Equal("Ada", first.Name);
            Assert.Equal("s3cret-pass", first.Password);
            Assert.Equal("imap.x.com", first.ImapHost);
            Assert.Equal("ssl", first.ImapSecurity);
            Assert.Equal("smtp.x.com", first.SmtpHost);
            Assert.Equal(587, first.SmtpPort);
            Assert.Equal("starttls", first.SmtpSecurity);

            var second = loaded.Find("SECOND@Y.COM");
            Assert.NotNull(second);
            Assert.Equal("Bob", second!.Name);
            Assert.Equal("other-pass", second.Password);
            Assert.Equal(993, second.ImapPort);

            File.WriteAllText(MailAccountStore.FilePath, "{broken");
            var ex = Assert.Throws<MailAccountStoreException>(() => MailAccountStore.Load());
            Assert.Contains("could not be read", ex.Message);
            var backups = Directory.GetFiles(MailAccountStore.Dir, "accounts.json.damaged-*");
            Assert.Single(backups);
            Assert.Equal("{broken", File.ReadAllText(backups[0]));
            Assert.Equal("{broken", File.ReadAllText(MailAccountStore.FilePath));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", old);
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void LegacySingleAccountFileMigratesIntoBook()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bkcad_mail_tests", Guid.NewGuid().ToString("N"));
        var old = Environment.GetEnvironmentVariable("BKCad_DATA");
        try
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", dir);
            Directory.CreateDirectory(MailAccountStore.Dir);
            File.WriteAllText(MailAccountStore.LegacyFilePath,
                "{\"Email\":\"old@x.com\",\"Name\":\"Old\",\"Username\":\"\",\"Password\":\"\"," +
                "\"ImapHost\":\"imap.old.com\",\"ImapPort\":993,\"ImapSecurity\":\"ssl\"," +
                "\"SmtpHost\":\"smtp.old.com\",\"SmtpPort\":587,\"SmtpSecurity\":\"starttls\"}");
            Assert.False(File.Exists(MailAccountStore.FilePath));

            var book = MailAccountStore.Load();
            Assert.Single(book.Accounts);
            Assert.Equal("old@x.com", book.ActiveEmail);
            Assert.Equal("old@x.com", book.Active!.Email);
            Assert.Equal("Old", book.Active.Name);
            Assert.Equal("imap.old.com", book.Active.ImapHost);
            Assert.Equal(587, book.Active.SmtpPort);
            Assert.True(File.Exists(MailAccountStore.FilePath));
            Assert.False(File.Exists(MailAccountStore.LegacyFilePath));

            var again = MailAccountStore.Load();
            Assert.Single(again.Accounts);
            Assert.Equal("old@x.com", again.ActiveEmail);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", old);
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
