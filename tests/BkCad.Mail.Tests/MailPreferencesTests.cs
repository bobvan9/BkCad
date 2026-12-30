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
        Assert.True(missing.TrayUnreadBadge);
        Assert.Equal("", missing.Signature);
        Assert.Equal("", missing.AttachmentFolder);

        MailPreferencesStore.Save(new MailPreferences
        {
            Density = "compact",
            UndoSendSeconds = 0,
            TrayUnreadBadge = false,
            Signature = "  Ada\r\nSoftware\r--  \r\n",
            AttachmentFolder = @"  D:\Mail\Attachments  ",
        }, path);
        var loaded = MailPreferencesStore.Load(path);
        Assert.Equal("compact", loaded.Density);
        Assert.Equal(0, loaded.UndoSendSeconds);
        Assert.False(loaded.TrayUnreadBadge);
        Assert.Equal("Ada\nSoftware\n--", loaded.Signature);
        Assert.Equal(@"D:\Mail\Attachments", loaded.AttachmentFolder);
        Assert.True(loaded.SameAs(new MailPreferences
        {
            Density = "compact",
            UndoSendSeconds = 0,
            TrayUnreadBadge = false,
            Signature = "Ada\nSoftware\n--   ",
            AttachmentFolder = @"d:\mail\attachments",
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            Density = "compact", UndoSendSeconds = 0, TrayUnreadBadge = false,
            Signature = "Ada\nSoftware\n--", AttachmentFolder = @"D:\Other",
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            Density = "compact", UndoSendSeconds = 0, TrayUnreadBadge = true,
            Signature = "Ada\nSoftware\n--", AttachmentFolder = @"D:\Mail\Attachments",
        }));
        var badgeClone = loaded.Clone();
        badgeClone.TrayUnreadBadge = true;
        Assert.False(loaded.SameAs(badgeClone));
        Assert.False(loaded.TrayUnreadBadge);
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
        Assert.False(defaults.RemindRecipientFirst);
        Assert.False(defaults.RemindRecipientSecond);
        Assert.False(defaults.RemindRecipientLater);
        Assert.Equal("", defaults.RemindSubjectKeywords);
        Assert.Equal("", defaults.RemindBodyKeywords);
        Assert.Equal("", defaults.RemindSenderAddressKeywords);
        Assert.Equal("", defaults.RemindRecipientAddressKeywords);
        Assert.True(defaults.RemindEndReply);
        Assert.False(defaults.RemindEndRead);
        Assert.True(defaults.RemindEndDeleted);
        Assert.Equal(10, defaults.RemindReadSeconds);
        Assert.Equal(30, defaults.RemindWithinDays);
        var normalizedDefaults = defaults.Normalized();
        Assert.Equal(30, normalizedDefaults.RemindWithinDays);
        Assert.False(normalizedDefaults.RemindSubjectKeywordsEnabled);
        Assert.False(normalizedDefaults.RemindBodyKeywordsEnabled);
        Assert.False(normalizedDefaults.RemindSenderAddressKeywordsEnabled);
        Assert.False(normalizedDefaults.RemindRecipientAddressKeywordsEnabled);
        Assert.Equal("", MailPreferences.NormalizeReminderList(null));
        Assert.Equal("", MailPreferences.NormalizeReminderList("  ，; \r\n "));
        Assert.Equal("a@x.com, b@x.com",
            MailPreferences.NormalizeReminderList(" a@x.com，A@X.COM; b@x.com\r\n a@x.com "));

        MailPreferencesStore.Save(new MailPreferences
        {
            RemindRecipientFirst = true,
            RemindRecipientSecond = false,
            RemindRecipientLater = true,
            RemindSubjectKeywords = " Subject One，urgent;\n subject one ",
            RemindBodyKeywords = " Body One , term\r\nbody one ",
            RemindSenderAddressKeywords = " Alice@Example.com，bob@example.com;\n alice@example.com ",
            RemindRecipientAddressKeywords = " Team@Example.com , other@example.com ",
            RemindEndReply = true,
            RemindEndRead = true,
            RemindEndDeleted = false,
            RemindReadSeconds = 25,
        }, path);
        var loaded = MailPreferencesStore.Load(path);
        Assert.True(loaded.RemindRecipientFirst);
        Assert.False(loaded.RemindRecipientSecond);
        Assert.True(loaded.RemindRecipientLater);
        Assert.True(loaded.RemindRecipientFirst);
        Assert.False(loaded.RemindRecipientSecond);
        Assert.True(loaded.RemindRecipientLater);
        Assert.True(loaded.RemindSubjectKeywordsEnabled);
        Assert.Equal("Subject One, urgent", loaded.RemindSubjectKeywords);
        Assert.True(loaded.RemindBodyKeywordsEnabled);
        Assert.Equal("Body One, term", loaded.RemindBodyKeywords);
        Assert.True(loaded.RemindSenderAddressKeywordsEnabled);
        Assert.Equal("Alice@Example.com, bob@example.com", loaded.RemindSenderAddressKeywords);
        Assert.True(loaded.RemindRecipientAddressKeywordsEnabled);
        Assert.Equal("Team@Example.com, other@example.com", loaded.RemindRecipientAddressKeywords);
        Assert.True(loaded.RemindEndReply);
        Assert.True(loaded.RemindEndRead);
        Assert.False(loaded.RemindEndDeleted);
        Assert.Equal(25, loaded.RemindReadSeconds);
        Assert.True(loaded.SameAs(new MailPreferences
        {
            RemindRecipientFirst = true,
            RemindRecipientSecond = false,
            RemindRecipientLater = true,
            RemindSubjectKeywords = "subject one, URGENT",
            RemindBodyKeywords = "body one, term",
            RemindSenderAddressKeywords = "alice@example.com, BOB@EXAMPLE.COM",
            RemindRecipientAddressKeywords = "team@example.com, other@example.com",
            RemindEndReply = true,
            RemindEndRead = true,
            RemindEndDeleted = false,
            RemindReadSeconds = 25,
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            RemindRecipientFirst = true,
            RemindRecipientSecond = false,
            RemindRecipientLater = true,
            RemindSubjectKeywordsEnabled = false,
            RemindSubjectKeywords = loaded.RemindSubjectKeywords,
            RemindBodyKeywords = loaded.RemindBodyKeywords,
            RemindSenderAddressKeywords = loaded.RemindSenderAddressKeywords,
            RemindRecipientAddressKeywords = loaded.RemindRecipientAddressKeywords,
            RemindEndReply = true,
            RemindEndRead = true,
            RemindEndDeleted = false,
            RemindReadSeconds = 25,
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            RemindRecipientFirst = true,
            RemindRecipientSecond = true,
            RemindRecipientLater = true,
            RemindSubjectKeywords = loaded.RemindSubjectKeywords,
            RemindBodyKeywords = loaded.RemindBodyKeywords,
            RemindSenderAddressKeywords = loaded.RemindSenderAddressKeywords,
            RemindRecipientAddressKeywords = loaded.RemindRecipientAddressKeywords,
            RemindEndReply = true,
            RemindEndRead = true,
            RemindEndDeleted = false,
            RemindReadSeconds = 25,
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            RemindRecipientFirst = true,
            RemindRecipientSecond = false,
            RemindRecipientLater = true,
            RemindSubjectKeywords = "other subject",
            RemindBodyKeywords = loaded.RemindBodyKeywords,
            RemindSenderAddressKeywords = loaded.RemindSenderAddressKeywords,
            RemindRecipientAddressKeywords = loaded.RemindRecipientAddressKeywords,
            RemindEndReply = true,
            RemindEndRead = true,
            RemindEndDeleted = false,
            RemindReadSeconds = 25,
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            RemindRecipientFirst = true,
            RemindRecipientSecond = false,
            RemindRecipientLater = true,
            RemindSubjectKeywords = loaded.RemindSubjectKeywords,
            RemindBodyKeywords = "other body",
            RemindSenderAddressKeywords = loaded.RemindSenderAddressKeywords,
            RemindRecipientAddressKeywords = loaded.RemindRecipientAddressKeywords,
            RemindEndReply = true,
            RemindEndRead = true,
            RemindEndDeleted = false,
            RemindReadSeconds = 25,
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            RemindRecipientFirst = true,
            RemindRecipientSecond = false,
            RemindRecipientLater = true,
            RemindSubjectKeywords = loaded.RemindSubjectKeywords,
            RemindBodyKeywords = loaded.RemindBodyKeywords,
            RemindSenderAddressKeywords = "other@example.com",
            RemindRecipientAddressKeywords = loaded.RemindRecipientAddressKeywords,
            RemindEndReply = true,
            RemindEndRead = true,
            RemindEndDeleted = false,
            RemindReadSeconds = 25,
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            RemindRecipientFirst = true,
            RemindRecipientSecond = false,
            RemindRecipientLater = true,
            RemindSubjectKeywords = loaded.RemindSubjectKeywords,
            RemindBodyKeywords = loaded.RemindBodyKeywords,
            RemindSenderAddressKeywords = loaded.RemindSenderAddressKeywords,
            RemindRecipientAddressKeywords = "other@example.com",
            RemindEndReply = true,
            RemindEndRead = true,
            RemindEndDeleted = false,
            RemindReadSeconds = 25,
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            RemindRecipientFirst = true,
            RemindRecipientSecond = false,
            RemindRecipientLater = true,
            RemindSubjectKeywords = loaded.RemindSubjectKeywords,
            RemindBodyKeywords = loaded.RemindBodyKeywords,
            RemindSenderAddressKeywords = loaded.RemindSenderAddressKeywords,
            RemindRecipientAddressKeywords = loaded.RemindRecipientAddressKeywords,
            RemindEndReply = true,
            RemindEndRead = false,
            RemindEndDeleted = false,
            RemindReadSeconds = 25,
        }));
        Assert.False(loaded.SameAs(new MailPreferences
        {
            RemindRecipientFirst = true,
            RemindRecipientSecond = false,
            RemindRecipientLater = true,
            RemindSubjectKeywords = loaded.RemindSubjectKeywords,
            RemindBodyKeywords = loaded.RemindBodyKeywords,
            RemindSenderAddressKeywords = loaded.RemindSenderAddressKeywords,
            RemindRecipientAddressKeywords = loaded.RemindRecipientAddressKeywords,
            RemindEndReply = true,
            RemindEndRead = true,
            RemindEndDeleted = false,
            RemindReadSeconds = 30,
        }));

        // Explicit checkbox states persist even when list text is kept or empty.
        MailPreferencesStore.Save(new MailPreferences
        {
            RemindSubjectKeywordsEnabled = false,
            RemindSubjectKeywords = "kept subject",
            RemindBodyKeywordsEnabled = true,
            RemindBodyKeywords = "",
            RemindSenderAddressKeywordsEnabled = false,
            RemindSenderAddressKeywords = "kept@example.com",
            RemindRecipientAddressKeywordsEnabled = true,
            RemindRecipientAddressKeywords = "",
        }, path);
        var explicitFlags = MailPreferencesStore.Load(path);
        Assert.False(explicitFlags.RemindSubjectKeywordsEnabled);
        Assert.Equal("kept subject", explicitFlags.RemindSubjectKeywords);
        Assert.True(explicitFlags.RemindBodyKeywordsEnabled);
        Assert.Equal("", explicitFlags.RemindBodyKeywords);
        Assert.False(explicitFlags.RemindSenderAddressKeywordsEnabled);
        Assert.Equal("kept@example.com", explicitFlags.RemindSenderAddressKeywords);
        Assert.True(explicitFlags.RemindRecipientAddressKeywordsEnabled);
        Assert.Equal("", explicitFlags.RemindRecipientAddressKeywords);
        Assert.False(explicitFlags.SameAs(new MailPreferences
        {
            RemindSubjectKeywords = "kept subject",
            RemindBodyKeywords = "",
            RemindSenderAddressKeywords = "kept@example.com",
            RemindRecipientAddressKeywords = "",
        }));

        var clone = loaded.Clone();
        Assert.True(loaded.SameAs(clone));
        clone.RemindRecipientFirst = false;
        clone.RemindRecipientSecond = true;
        clone.RemindRecipientLater = false;
        clone.RemindSubjectKeywordsEnabled = false;
        clone.RemindSubjectKeywords = "changed subject";
        clone.RemindBodyKeywordsEnabled = false;
        clone.RemindBodyKeywords = "changed body";
        clone.RemindSenderAddressKeywordsEnabled = false;
        clone.RemindSenderAddressKeywords = "changed@example.com";
        clone.RemindRecipientAddressKeywordsEnabled = false;
        clone.RemindRecipientAddressKeywords = "changed@example.com";
        clone.RemindEndReply = false;
        clone.RemindEndRead = false;
        clone.RemindEndDeleted = true;
        clone.RemindReadSeconds = 99;
        Assert.True(loaded.RemindSubjectKeywordsEnabled);
        Assert.Equal("Subject One, urgent", loaded.RemindSubjectKeywords);
        Assert.True(loaded.RemindBodyKeywordsEnabled);
        Assert.Equal("Body One, term", loaded.RemindBodyKeywords);
        Assert.True(loaded.RemindSenderAddressKeywordsEnabled);
        Assert.Equal("Alice@Example.com, bob@example.com", loaded.RemindSenderAddressKeywords);
        Assert.True(loaded.RemindRecipientAddressKeywordsEnabled);
        Assert.Equal("Team@Example.com, other@example.com", loaded.RemindRecipientAddressKeywords);
        Assert.True(loaded.RemindEndReply);
        Assert.True(loaded.RemindEndRead);
        Assert.False(loaded.RemindEndDeleted);
        Assert.Equal(25, loaded.RemindReadSeconds);

        var normalizedInvalid = new MailPreferences
        {
            RemindEndReply = false,
            RemindEndRead = false,
            RemindEndDeleted = false,
            RemindReadSeconds = 0,
        }.Normalized();
        Assert.True(normalizedInvalid.RemindEndReply);
        Assert.False(normalizedInvalid.RemindEndRead);
        Assert.True(normalizedInvalid.RemindEndDeleted);
        Assert.Equal(10, normalizedInvalid.RemindReadSeconds);
        Assert.True(new MailPreferences().Normalized().RemindEndReply);
        Assert.False(new MailPreferences().Normalized().RemindEndRead);
        Assert.True(new MailPreferences().Normalized().RemindEndDeleted);
        var combined = new MailPreferences
        {
            RemindEndReply = true, RemindEndRead = true, RemindEndDeleted = false,
        }.Normalized();
        Assert.True(combined.RemindEndReply);
        Assert.True(combined.RemindEndRead);
        Assert.False(combined.RemindEndDeleted);
        var readOnly = new MailPreferences
        {
            RemindEndReply = false, RemindEndRead = true, RemindEndDeleted = false,
        }.Normalized();
        Assert.False(readOnly.RemindEndReply);
        Assert.True(readOnly.RemindEndRead);
        Assert.False(readOnly.RemindEndDeleted);
        Assert.Equal(10, new MailPreferences { RemindReadSeconds = 601 }.Normalized().RemindReadSeconds);
        foreach (var seconds in new[] { 1, 10, 30, 600 })
            Assert.Equal(seconds, new MailPreferences { RemindReadSeconds = seconds }.Normalized().RemindReadSeconds);

        var withinClone = loaded.Clone();
        Assert.Equal(30, withinClone.RemindWithinDays);
        withinClone.RemindWithinDays = 3;
        Assert.Equal(30, loaded.RemindWithinDays);
        Assert.False(loaded.SameAs(withinClone));
        foreach (var days in new[] { 3, 7, 14, 0, 31 })
        {
            var normalizedWithin = new MailPreferences { RemindWithinDays = days }.Normalized();
            Assert.Equal(days is 3 or 7 ? days : 30, normalizedWithin.RemindWithinDays);
        }
        foreach (var days in new[] { 30, 7, 3 })
        {
            MailPreferencesStore.Save(new MailPreferences { RemindWithinDays = days }, path);
            Assert.Equal(days, MailPreferencesStore.Load(path).RemindWithinDays);
        }

        // Preferences files from before reminders existed keep their defaults.
        File.WriteAllText(path, "{\"Density\":\"compact\"}");
        var older = MailPreferencesStore.Load(path);
        Assert.False(older.RemindRecipientFirst);
        Assert.False(older.RemindRecipientSecond);
        Assert.False(older.RemindRecipientLater);
        Assert.False(older.RemindSubjectKeywordsEnabled);
        Assert.Equal("", older.RemindSubjectKeywords);
        Assert.False(older.RemindBodyKeywordsEnabled);
        Assert.Equal("", older.RemindBodyKeywords);
        Assert.False(older.RemindSenderAddressKeywordsEnabled);
        Assert.Equal("", older.RemindSenderAddressKeywords);
        Assert.False(older.RemindRecipientAddressKeywordsEnabled);
        Assert.Equal("", older.RemindRecipientAddressKeywords);
        Assert.True(older.RemindEndReply);
        Assert.False(older.RemindEndRead);
        Assert.True(older.RemindEndDeleted);
        Assert.Equal(10, older.RemindReadSeconds);
        Assert.Equal(30, older.RemindWithinDays);

        // Older single-choice ending modes migrate to the matching checkbox.
        File.WriteAllText(path,
            "{\"Density\":\"compact\",\"RemindEndMode\":\"read\",\"RemindReadSeconds\":25}");
        var legacyRead = MailPreferencesStore.Load(path);
        Assert.False(legacyRead.RemindEndReply);
        Assert.True(legacyRead.RemindEndRead);
        Assert.True(legacyRead.RemindEndDeleted);
        Assert.Equal(25, legacyRead.RemindReadSeconds);
        File.WriteAllText(path,
            "{\"Density\":\"compact\",\"RemindEndMode\":\"reply\",\"RemindReadSeconds\":20}");
        var legacyReply = MailPreferencesStore.Load(path);
        Assert.True(legacyReply.RemindEndReply);
        Assert.False(legacyReply.RemindEndRead);
        Assert.True(legacyReply.RemindEndDeleted);
        Assert.Equal(20, legacyReply.RemindReadSeconds);

        // Explicit checkbox settings take precedence over the old mode field.
        File.WriteAllText(path,
            "{\"Density\":\"compact\",\"RemindEndMode\":\"read\",\"RemindEndReply\":true,\"RemindEndRead\":true,\"RemindEndDeleted\":false}");
        var explicitEndHandling = MailPreferencesStore.Load(path);
        Assert.True(explicitEndHandling.RemindEndReply);
        Assert.True(explicitEndHandling.RemindEndRead);
        Assert.False(explicitEndHandling.RemindEndDeleted);
        File.WriteAllText(path,
            "{\"Density\":\"compact\",\"RemindEndReply\":false,\"RemindEndRead\":false,\"RemindEndDeleted\":false}");
        var clearedEndHandling = MailPreferencesStore.Load(path);
        Assert.True(clearedEndHandling.RemindEndReply);
        Assert.False(clearedEndHandling.RemindEndRead);
        Assert.True(clearedEndHandling.RemindEndDeleted);

        // Pre-split files map senders to sender addresses and keywords to both subject and body.
        File.WriteAllText(path,
            "{\"Density\":\"compact\",\"RemindSenders\":\"legacy@example.com\",\"RemindKeywords\":\"invoice\"}");
        var legacy = MailPreferencesStore.Load(path);
        Assert.True(legacy.RemindSenderAddressKeywordsEnabled);
        Assert.Equal("legacy@example.com", legacy.RemindSenderAddressKeywords);
        Assert.True(legacy.RemindSubjectKeywordsEnabled);
        Assert.Equal("invoice", legacy.RemindSubjectKeywords);
        Assert.True(legacy.RemindBodyKeywordsEnabled);
        Assert.Equal("invoice", legacy.RemindBodyKeywords);
        Assert.False(legacy.RemindRecipientAddressKeywordsEnabled);
        Assert.Equal("", legacy.RemindRecipientAddressKeywords);
        Assert.False(legacy.RemindRecipientFirst);
        Assert.False(legacy.RemindRecipientSecond);
        Assert.False(legacy.RemindRecipientLater);

        // A pre-split recipient flag maps to all three recipient positions, but
        // explicit split flags take precedence over it.
        File.WriteAllText(path, "{\"Density\":\"compact\",\"RemindRecipient\":true}");
        var legacyRecipient = MailPreferencesStore.Load(path);
        Assert.True(legacyRecipient.RemindRecipientFirst);
        Assert.True(legacyRecipient.RemindRecipientSecond);
        Assert.True(legacyRecipient.RemindRecipientLater);
        File.WriteAllText(path,
            "{\"Density\":\"compact\",\"RemindRecipient\":true,\"RemindRecipientFirst\":false,\"RemindRecipientSecond\":true,\"RemindRecipientLater\":false}");
        var splitOverridesLegacy = MailPreferencesStore.Load(path);
        Assert.False(splitOverridesLegacy.RemindRecipientFirst);
        Assert.True(splitOverridesLegacy.RemindRecipientSecond);
        Assert.False(splitOverridesLegacy.RemindRecipientLater);

        // Explicit pre-split enable flags travel with the migrated lists.
        File.WriteAllText(path,
            "{\"Density\":\"compact\",\"RemindSendersEnabled\":false,\"RemindSenders\":\"legacy@example.com\",\"RemindKeywordsEnabled\":true,\"RemindKeywords\":\"\"}");
        var legacyFlags = MailPreferencesStore.Load(path);
        Assert.False(legacyFlags.RemindSenderAddressKeywordsEnabled);
        Assert.Equal("legacy@example.com", legacyFlags.RemindSenderAddressKeywords);
        Assert.True(legacyFlags.RemindSubjectKeywordsEnabled);
        Assert.Equal("", legacyFlags.RemindSubjectKeywords);
        Assert.True(legacyFlags.RemindBodyKeywordsEnabled);
        Assert.Equal("", legacyFlags.RemindBodyKeywords);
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
        Assert.True(older.TrayUnreadBadge);
        Assert.Equal("", older.Signature);

        File.WriteAllText(path, "{not json");
        var broken = MailPreferencesStore.Load(path);
        Assert.True(broken.SameAs(new MailPreferences()));

        Assert.EndsWith(Path.Combine("mail", "preferences.json"), MailPreferencesStore.FilePath);
        Assert.StartsWith(Path.GetFullPath(AppStore.Dir), MailPreferencesStore.FilePath);
    }
}
