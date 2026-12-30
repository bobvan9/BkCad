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
    public void PriorityReminderRulesRoundTripNormalizeAndCompare()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "preferences.json");
        var defaults = new MailPreferences();
        Assert.False(defaults.RemindRecipient);
        Assert.Equal("", defaults.RemindSenders);
        Assert.Equal("", defaults.RemindKeywords);
        Assert.Equal("reply", defaults.RemindEndMode);
        Assert.Equal(10, defaults.RemindReadSeconds);
        var normalizedDefaults = defaults.Normalized();
        Assert.False(normalizedDefaults.RemindSendersEnabled);
        Assert.False(normalizedDefaults.RemindKeywordsEnabled);
        Assert.Equal("", MailPreferences.NormalizeReminderList(null));
        Assert.Equal("", MailPreferences.NormalizeReminderList("  ，; \r\n "));
        Assert.Equal("a@x.com, b@x.com",
            MailPreferences.NormalizeReminderList(" a@x.com，A@X.COM; b@x.com\r\n a@x.com "));

        MailPreferencesStore.Save(new MailPreferences
        {
            RemindRecipient = true,
            RemindSenders = " Alice@Example.com，bob@example.com;\n alice@example.com ",
            RemindKeywords = " Invoice , URGENT\r\ninvoice ",
            RemindEndMode = "read",
            RemindReadSeconds = 25,
        }, path);
        var loaded = MailPreferencesStore.Load(path);
        Assert.True(loaded.RemindRecipient);
        Assert.True(loaded.RemindSendersEnabled);
        Assert.Equal("Alice@Example.com, bob@example.com", loaded.RemindSenders);
        Assert.True(loaded.RemindKeywordsEnabled);
        Assert.Equal("Invoice, URGENT", loaded.RemindKeywords);
        Assert.Equal("read", loaded.RemindEndMode);
        Assert.Equal(25, loaded.RemindReadSeconds);
        Assert.True(loaded.SameAs(new MailPreferences
        {
            RemindRecipient = true,
            RemindSenders = "alice@example.com, BOB@EXAMPLE.COM",
            RemindKeywords = "invoice, urgent",
            RemindEndMode = "read",
            RemindReadSeconds = 25,
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            RemindRecipient = true,
            RemindSendersEnabled = false,
            RemindSenders = loaded.RemindSenders,
            RemindKeywords = loaded.RemindKeywords,
            RemindEndMode = "read",
            RemindReadSeconds = 25,
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            RemindRecipient = false,
            RemindSenders = loaded.RemindSenders,
            RemindKeywords = loaded.RemindKeywords,
            RemindEndMode = "read",
            RemindReadSeconds = 25,
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            RemindRecipient = true,
            RemindSenders = "alice@example.com",
            RemindKeywords = loaded.RemindKeywords,
            RemindEndMode = "read",
            RemindReadSeconds = 25,
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            RemindRecipient = true,
            RemindSenders = loaded.RemindSenders,
            RemindKeywords = "invoice",
            RemindEndMode = "read",
            RemindReadSeconds = 25,
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            RemindRecipient = true,
            RemindSenders = loaded.RemindSenders,
            RemindKeywords = loaded.RemindKeywords,
            RemindEndMode = "reply",
            RemindReadSeconds = 25,
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            RemindRecipient = true,
            RemindSenders = loaded.RemindSenders,
            RemindKeywords = loaded.RemindKeywords,
            RemindEndMode = "read",
            RemindReadSeconds = 30,
        }));

        // Explicit checkbox states persist even when list text is kept.
        MailPreferencesStore.Save(new MailPreferences
        {
            RemindSendersEnabled = false,
            RemindSenders = "kept@example.com",
            RemindKeywordsEnabled = true,
            RemindKeywords = "",
        }, path);
        var explicitFlags = MailPreferencesStore.Load(path);
        Assert.False(explicitFlags.RemindSendersEnabled);
        Assert.Equal("kept@example.com", explicitFlags.RemindSenders);
        Assert.True(explicitFlags.RemindKeywordsEnabled);
        Assert.Equal("", explicitFlags.RemindKeywords);
        Assert.False(explicitFlags.SameAs(new MailPreferences
        {
            RemindSenders = "kept@example.com",
        }));

        var clone = loaded.Clone();
        Assert.True(loaded.SameAs(clone));
        clone.RemindSendersEnabled = false;
        clone.RemindSenders = "changed@example.com";
        clone.RemindKeywordsEnabled = false;
        clone.RemindEndMode = "reply";
        clone.RemindReadSeconds = 99;
        Assert.True(loaded.RemindSendersEnabled);
        Assert.Equal("Alice@Example.com, bob@example.com", loaded.RemindSenders);
        Assert.True(loaded.RemindKeywordsEnabled);
        Assert.Equal("read", loaded.RemindEndMode);
        Assert.Equal(25, loaded.RemindReadSeconds);

        var normalizedInvalid = new MailPreferences
        {
            RemindEndMode = "other", RemindReadSeconds = 0,
        }.Normalized();
        Assert.Equal("reply", normalizedInvalid.RemindEndMode);
        Assert.Equal(10, normalizedInvalid.RemindReadSeconds);
        Assert.Equal("reply", new MailPreferences { RemindEndMode = null! }.Normalized().RemindEndMode);
        Assert.Equal(10, new MailPreferences { RemindReadSeconds = 601 }.Normalized().RemindReadSeconds);
        foreach (var seconds in new[] { 1, 10, 30, 600 })
            Assert.Equal(seconds, new MailPreferences { RemindReadSeconds = seconds }.Normalized().RemindReadSeconds);

        // Preferences files from before reminders existed keep their defaults.
        File.WriteAllText(path, "{\"Density\":\"compact\"}");
        var older = MailPreferencesStore.Load(path);
        Assert.False(older.RemindRecipient);
        Assert.False(older.RemindSendersEnabled);
        Assert.Equal("", older.RemindSenders);
        Assert.False(older.RemindKeywordsEnabled);
        Assert.Equal("", older.RemindKeywords);
        Assert.Equal("reply", older.RemindEndMode);
        Assert.Equal(10, older.RemindReadSeconds);

        // Older files with no enable flags treat non-empty lists as enabled rules.
        File.WriteAllText(path,
            "{\"Density\":\"compact\",\"RemindSenders\":\"legacy@example.com\",\"RemindKeywords\":\"\"}");
        var legacy = MailPreferencesStore.Load(path);
        Assert.True(legacy.RemindSendersEnabled);
        Assert.Equal("legacy@example.com", legacy.RemindSenders);
        Assert.False(legacy.RemindKeywordsEnabled);
        Assert.Equal("", legacy.RemindKeywords);
    }

    [Fact]
    public void RichSignatureRoundTripsAndRejectsInvalidValues()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "preferences.json");
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4 };
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 };
        var gif = "GIF89a1234"u8.ToArray();
        Assert.True(MailPreferences.TryCreateSignatureLogo("Logo.PNG", png, out var name, out var type, out var data, out var error));
        Assert.Equal("Logo.PNG", name);
        Assert.Equal("image/png", type);
        Assert.Equal("", error);
        Assert.True(MailPreferences.TryCreateSignatureLogo("photo.dat", jpeg, out _, out var jpegType, out _, out _));
        Assert.Equal("image/jpeg", jpegType);
        Assert.True(MailPreferences.TryCreateSignatureLogo("", gif, out var gifName, out var gifType, out _, out _));
        Assert.Equal("image/gif", gifType);
        Assert.Equal("logo.gif", gifName);
        Assert.False(MailPreferences.TryCreateSignatureLogo("x.png", "not an image"u8.ToArray(), out _, out _, out _, out var badError));
        Assert.Contains("PNG", badError);
        Assert.False(MailPreferences.TryCreateSignatureLogo("big.png", new byte[MailPreferences.MaxSignatureLogoBytes + 1], out _, out _, out _, out var bigError));
        Assert.Contains("too large", bigError);

        var font = MailPreferences.SignatureFonts[5];
        MailPreferencesStore.Save(new MailPreferences
        {
            Signature = "Ada\nSoftware",
            SignatureFontFamily = font,
            SignatureFontSize = 16,
            SignatureColor = "#C5221F",
            SignatureBold = true,
            SignatureLogoName = name,
            SignatureLogoType = "image/jpeg",
            SignatureLogoData = data,
        }, path);
        var loaded = MailPreferencesStore.Load(path);
        Assert.Equal("Ada\nSoftware", loaded.Signature);
        Assert.Equal(font, loaded.SignatureFontFamily);
        Assert.Equal(16, loaded.SignatureFontSize);
        Assert.Equal("#c5221f", loaded.SignatureColor);
        Assert.True(loaded.SignatureBold);
        Assert.Equal("Logo.PNG", loaded.SignatureLogoName);
        Assert.Equal("image/png", loaded.SignatureLogoType);
        Assert.Equal(data, loaded.SignatureLogoData);
        Assert.True(loaded.SameAs(new MailPreferences
        {
            Signature = "Ada\nSoftware",
            SignatureFontFamily = font,
            SignatureFontSize = 16,
            SignatureColor = "#c5221f",
            SignatureBold = true,
            SignatureLogoName = "Logo.PNG",
            SignatureLogoType = "image/jpeg",
            SignatureLogoData = data,
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            Signature = "Ada\nSoftware", SignatureFontFamily = font, SignatureFontSize = 16,
            SignatureColor = "#1967d2", SignatureBold = true, SignatureLogoName = name,
            SignatureLogoData = data,
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            Signature = "Ada\nSoftware", SignatureFontFamily = font, SignatureFontSize = 16,
            SignatureColor = "#c5221f", SignatureBold = true, SignatureLogoName = "",
        }));

        var invalid = new MailPreferences
        {
            Signature = "Ada",
            SignatureFontFamily = "Comic Sans; background: url(x)",
            SignatureFontSize = 13,
            SignatureColor = "red",
            SignatureLogoName = "bad.png",
            SignatureLogoType = "image/png",
            SignatureLogoData = "not base64",
        }.Normalized();
        Assert.Equal("", invalid.SignatureFontFamily);
        Assert.Equal(0, invalid.SignatureFontSize);
        Assert.Equal("", invalid.SignatureColor);
        Assert.Equal("", invalid.SignatureLogoName);
        Assert.Equal("", invalid.SignatureLogoType);
        Assert.Equal("", invalid.SignatureLogoData);

        // A valid image with whitespace in its stored base64 is canonicalised,
        // and its type comes from the bytes rather than the stored label.
        var spaced = new MailPreferences
        {
            SignatureLogoName = "logo.png",
            SignatureLogoType = "image/jpeg",
            SignatureLogoData = " " + data[..8] + "\n" + data[8..] + " ",
        }.Normalized();
        Assert.Equal("image/png", spaced.SignatureLogoType);
        Assert.Equal(data, spaced.SignatureLogoData);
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
