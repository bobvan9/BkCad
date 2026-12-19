using BkCad.App.Chrome;
using BkCad.App.Mail;

namespace BkCad.Mail.Tests;

public sealed class MailPreferencesTests
{
    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bkcad_mail_tests", Guid.NewGuid().ToString("N"));
        public TempDir() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch (Exception) { }
        }
    }

    [Fact]
    public void DefaultsRoundTripAndNormalize()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "preferences.json");
        var missing = MailPreferencesStore.Load(path);
        Assert.Equal("default", missing.Density);
        Assert.Equal(5, missing.UndoSendSeconds);
        Assert.Equal("", missing.Signature);
        Assert.Equal("", missing.AttachmentFolder);

        MailPreferencesStore.Save(new MailPreferences
        {
            Density = "compact",
            UndoSendSeconds = 0,
            Signature = "  Ada\r\nSoftware\r--  \r\n",
            AttachmentFolder = @"  D:\Mail\Attachments  ",
        }, path);
        var loaded = MailPreferencesStore.Load(path);
        Assert.Equal("compact", loaded.Density);
        Assert.Equal(0, loaded.UndoSendSeconds);
        Assert.Equal("Ada\nSoftware\n--", loaded.Signature);
        Assert.Equal(@"D:\Mail\Attachments", loaded.AttachmentFolder);
        Assert.True(loaded.SameAs(new MailPreferences
        {
            Density = "compact",
            UndoSendSeconds = 0,
            Signature = "Ada\nSoftware\n--   ",
            AttachmentFolder = @"d:\mail\attachments",
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            Density = "compact", UndoSendSeconds = 0, Signature = "Ada\nSoftware\n--",
            AttachmentFolder = @"D:\Other",
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            Density = "default", UndoSendSeconds = 0, Signature = "Ada\nSoftware\n--",
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            Density = "compact", UndoSendSeconds = 5, Signature = "Ada\nSoftware\n--",
        }));

        var invalid = new MailPreferences
        {
            Density = "tiny", UndoSendSeconds = 600, Signature = "   ",
        }.Normalized();
        Assert.Equal("default", invalid.Density);
        Assert.Equal(5, invalid.UndoSendSeconds);
        Assert.Equal("", invalid.Signature);
        foreach (var seconds in new[] { 0, 5, 10, 20, 30 })
            Assert.Equal(seconds, new MailPreferences { UndoSendSeconds = seconds }.Normalized().UndoSendSeconds);
    }

    [Fact]
    public void OlderAndDamagedFilesFallBackToDefaults()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "preferences.json");

        // Preferences saved by an older version may still carry retired
        // conversation-view keys; loading ignores them.
        File.WriteAllText(path, "{\"Density\":\"compact\",\"ConversationView\":false,\"AutoAdvance\":true}");
        var older = MailPreferencesStore.Load(path);
        Assert.Equal("compact", older.Density);
        Assert.Equal(5, older.UndoSendSeconds);
        Assert.Equal("", older.Signature);

        File.WriteAllText(path, "{not json");
        var broken = MailPreferencesStore.Load(path);
        Assert.True(broken.SameAs(new MailPreferences()));

        Assert.EndsWith(Path.Combine("mail", "preferences.json"), MailPreferencesStore.FilePath);
        Assert.StartsWith(Path.GetFullPath(AppStore.Dir), MailPreferencesStore.FilePath);
    }
}
