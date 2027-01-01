using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using BkCad.App.Chrome;
using BkCad.App.Mail;
using BkCad.App.Roam;
using BkCad.App.Translate;
using BkCad.Editor;

// Tests move the process-wide BKCad_DATA variable, so run the suite serially.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace BkCad.Mail.Tests;

public sealed class RoamTests
{
    private const string Api = "https://erp.test";
    private const string Tok1 = "aaaaaaaaaaaaaaaaaaaa.bbbbbbbbbb.cccccccccc";
    private const string Tok2 = "dddddddddddddddddddd.eeeeeeeeee.ffffffffff";

    internal sealed class FakeErpHandler : HttpMessageHandler
    {
        public sealed record Call(string Method, string Path, string? Token, string Body);

        private readonly object _lock = new();
        private readonly List<Call> _calls = new();

        public Func<Call, HttpResponseMessage>? Respond { get; set; }

        public IReadOnlyList<Call> Calls
        {
            get { lock (_lock) return _calls.ToList(); }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var call = new Call(request.Method.Method, request.RequestUri?.AbsolutePath ?? "",
                request.Headers.Authorization?.Parameter, body);
            lock (_lock) _calls.Add(call);
            var respond = Respond;
            return respond == null ? new HttpResponseMessage(HttpStatusCode.NotFound) : respond(call);
        }
    }

    private sealed class DataDirScope : IDisposable
    {
        private readonly string? _old;

        public DataDirScope()
        {
            _old = Environment.GetEnvironmentVariable("BKCad_DATA");
            Dir = NewTempDir();
            Environment.SetEnvironmentVariable("BKCad_DATA", Dir);
        }

        public string Dir { get; }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", _old);
            DeleteTempDir(Dir);
        }
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bkcad_roam_tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteTempDir(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static RoamService NewService(FakeErpHandler handler) =>
        new(new RoamClient(new HttpClient(handler), Api));

    private static HttpResponseMessage Json(HttpStatusCode code, string json) => new(code)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Cloud(string updatedAt, JsonObject config) =>
        Json(HttpStatusCode.OK, new JsonObject
        {
            ["updatedAt"] = updatedAt,
            ["config"] = config.DeepClone(),
        }.ToJsonString());

    private static HttpResponseMessage Saved(string updatedAt) =>
        Json(HttpStatusCode.OK, new JsonObject { ["updatedAt"] = updatedAt }.ToJsonString());

    private static void SaveSampleProfile()
    {
        AppStore.SaveSettings(new EditorSettings { Grid = false, Snap = true, Dyn = false, Pickbox = 7, PolarInc = 15 });
        AppStore.SaveTheme(ThemeMode.Dark);
        AppStore.SaveLanguage(Lang.En);
        AppStore.SaveHotkey("Ctrl+Alt+T");
        AppStore.SaveScreenshotHotkey("Alt+X");
        AppStore.SaveTranslateEnabled(false);
        AppStore.SaveTranslateSettings(new TranslateSettings("xfyun", "ja", 14));
        AppStore.SaveWindowHotkey("Ctrl+Shift+Y");
        PlotStore.Save(new PlotState
        {
            Paper = "A4", Orientation = "portrait", AreaMode = "window", Fit = false, PaperMm = 2,
            Units = 50, Center = false, Margins = 5, Monochrome = false, Lineweights = false,
        });
        var book = new MailAccountBook { ActiveEmail = "a@x.com" };
        book.Accounts.Add(new MailAccount
        {
            Email = "a@x.com", Name = "Ada", Username = "login", Password = "pw1",
            ImapHost = "imap.x.com", ImapPort = 143, ImapSecurity = "starttls",
            SmtpHost = "smtp.x.com", SmtpPort = 587, SmtpSecurity = "starttls",
            Icon = "briefcase",
        });
        MailAccountStore.Save(book);
        MailPreferencesStore.Save(new MailPreferences
        {
            Density = "compact",
            UndoSendSeconds = 20,
            Signature = "  Ada\r\nSoftware  \r\n",
            AttachmentFolder = @"E:\CloudAttachments",
        });
        MailStorageSettingsStore.Save(new MailStorageSettings
        {
            Folder = "",
            LimitMb = 2048,
            RecentCount = 300,
            SyncMinutes = 30,
        });
        Assert.True(AppStore.SaveTraySingleClick("main"));
        Assert.True(AppStore.SaveTrayDoubleClick("mail"));
    }

    private static JsonObject BuildPayloadInFreshProfile(Action configure)
    {
        var old = Environment.GetEnvironmentVariable("BKCad_DATA");
        var dir = NewTempDir();
        try
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", dir);
            configure();
            return RoamPayload.Build();
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", old);
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void PayloadBuildsFixedShapeAndHashesStably()
    {
        using var scope = new DataDirScope();
        SaveSampleProfile();

        var payload = RoamPayload.Build();
        Assert.Equal(1, (int)payload["schema"]!);
        Assert.Equal("dark", (string?)payload["theme"]);
        Assert.Equal("en", (string?)payload["lang"]);
        Assert.Equal("Ctrl+Alt+T", (string?)payload["hotkey"]);
        Assert.Equal("Alt+X", (string?)payload["screenshotHotkey"]);
        Assert.False((bool)payload["translate"]!);
        Assert.Equal("xfyun", (string?)payload["translateSettings"]!["engine"]);
        Assert.Equal("ja", (string?)payload["translateSettings"]!["target"]);
        Assert.Equal(14, (int)payload["translateSettings"]!["minFontPt"]!);
        Assert.Equal("Ctrl+Shift+Y", (string?)payload["translateHotkey"]);
        Assert.Equal("A4", (string?)payload["plot"]!["paper"]);
        Assert.Equal("portrait", (string?)payload["plot"]!["orientation"]);
        Assert.Equal("a@x.com", (string?)payload["mail"]!["active"]);
        var accounts = payload["mail"]!["accounts"]!.AsArray();
        Assert.Single(accounts);
        Assert.Equal("pw1", (string?)accounts[0]!["password"]);
        Assert.Equal(143, (int)accounts[0]!["imapPort"]!);
        Assert.Equal("starttls", (string?)accounts[0]!["smtpSecurity"]);
        Assert.Equal("briefcase", (string?)accounts[0]!["icon"]);
        var prefs = payload["mail"]!["preferences"]!;
        Assert.Equal("compact", (string?)prefs["density"]);
        Assert.Null(prefs["conversationView"]);
        Assert.Null(prefs["autoAdvance"]);
        Assert.Equal(20, (int)prefs["undoSend"]!);
        Assert.True((bool)prefs["trayUnreadBadge"]!);
        Assert.Equal("Ada\nSoftware", (string?)prefs["signature"]);
        Assert.Equal(@"E:\CloudAttachments", (string?)prefs["attachmentFolder"]);
        var storage = payload["mail"]!["storage"]!;
        Assert.Equal("", (string?)storage["folder"]);
        Assert.False((bool)storage["keepLocalFolder"]!);
        Assert.Equal(2048, (int)storage["limitMb"]!);
        Assert.Equal(300, (int)storage["recentCount"]!);
        Assert.Equal(30, (int)storage["syncMinutes"]!);
        Assert.Equal("mail", (string?)payload["trayDoubleClick"]);
        Assert.Equal("main", (string?)payload["traySingleClick"]);

        var hash1 = RoamPayload.Hash(payload);
        Assert.Matches("^[0-9A-F]{64}$", hash1);
        Assert.Equal(hash1, RoamPayload.Hash(RoamPayload.Build()));

        AppStore.SaveTheme(ThemeMode.Light);
        Assert.NotEqual(hash1, RoamPayload.Hash(RoamPayload.Build()));
    }

    [Fact]
    public void ApplyRestoresAnotherPcFromPayload()
    {
        using var scope = new DataDirScope();
        SaveSampleProfile();
        var payload = RoamPayload.Build();

        var other = NewTempDir();
        var previous = Environment.GetEnvironmentVariable("BKCad_DATA");
        try
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", other);
            Assert.NotEqual(ThemeMode.Dark, AppStore.LoadTheme());
            Assert.True(AppStore.LoadTranslateEnabled());
            Assert.Equal(TranslateSettings.Default, AppStore.LoadTranslateSettings());
            Assert.Null(AppStore.LoadScreenshotHotkey());
            Assert.Null(AppStore.LoadWindowHotkey());
            Assert.Null(AppStore.LoadTraySingleClick());
            Assert.Null(AppStore.LoadTrayDoubleClick());

            var result = RoamPayload.Apply(payload);
            Assert.True(result.Settings && result.Theme && result.Language && result.Hotkey &&
                        result.ScreenshotHotkey && result.Translate && result.TranslateSettings &&
                        result.WindowHotkey && result.Plot && result.Mail &&
                        result.TraySingleClick && result.TrayDoubleClick);
            Assert.False(result.Failed);

            Assert.Equal(ThemeMode.Dark, AppStore.LoadTheme());
            Assert.Equal("en", Loc.Code(AppStore.LoadLanguage()));
            Assert.Equal("Ctrl+Alt+T", AppStore.LoadHotkey());
            Assert.Equal("Alt+X", AppStore.LoadScreenshotHotkey());
            Assert.False(AppStore.LoadTranslateEnabled());
            Assert.Equal(new TranslateSettings("xfyun", "ja", 14), AppStore.LoadTranslateSettings());
            Assert.Equal("Ctrl+Shift+Y", AppStore.LoadWindowHotkey());
            var settings = AppStore.LoadSettings();
            Assert.False(settings.Grid);
            Assert.True(settings.Snap);
            Assert.False(settings.Dyn);
            Assert.Equal(7, settings.Pickbox);
            Assert.Equal(15, settings.PolarInc);

            var plot = PlotStore.Load();
            Assert.Equal("A4", plot.Paper);
            Assert.Equal("portrait", plot.Orientation);
            Assert.Equal("window", plot.AreaMode);
            Assert.False(plot.Fit);
            Assert.Equal(2, plot.PaperMm);
            Assert.Equal(50, plot.Units);
            Assert.False(plot.Center);
            Assert.Equal(5, plot.Margins);
            Assert.False(plot.Monochrome);
            Assert.False(plot.Lineweights);

            var book = MailAccountStore.Load();
            Assert.Equal("a@x.com", book.ActiveEmail);
            var account = Assert.Single(book.Accounts);
            Assert.Equal("Ada", account.Name);
            Assert.Equal("login", account.Username);
            Assert.Equal("pw1", account.Password);
            Assert.Equal("imap.x.com", account.ImapHost);
            Assert.Equal(143, account.ImapPort);
            Assert.Equal("starttls", account.ImapSecurity);
            Assert.Equal("smtp.x.com", account.SmtpHost);
            Assert.Equal(587, account.SmtpPort);
            Assert.Equal("starttls", account.SmtpSecurity);
            Assert.Equal("briefcase", account.Icon);

            var prefs = MailPreferencesStore.Load();
            Assert.Equal("compact", prefs.Density);
            Assert.Equal(20, prefs.UndoSendSeconds);
            Assert.True(prefs.TrayUnreadBadge);
            Assert.Equal("Ada\nSoftware", prefs.Signature);
            Assert.Equal(@"E:\CloudAttachments", prefs.AttachmentFolder);

            var storage = MailStorageSettingsStore.Load();
            Assert.Equal("", storage.Folder);
            Assert.Equal(2048, storage.LimitMb);
            Assert.Equal(300, storage.RecentCount);
            Assert.Equal(30, storage.SyncMinutes);
            Assert.False(storage.KeepLocalFolder);
            Assert.Null(MailRoamFolderStore.Load());

            Assert.Equal("mail", AppStore.LoadTrayDoubleClick());
            Assert.Equal("main", AppStore.LoadTraySingleClick());

            // The restored profile rebuilds the exact same payload.
            Assert.Equal(RoamPayload.Hash(payload), RoamPayload.Hash(RoamPayload.Build()));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", previous);
            DeleteTempDir(other);
        }
    }

    [Fact]
    public void ApplyNormalizesTranslateSettingsAndWindowHotkey()
    {
        using var scope = new DataDirScope();
        var payload = new JsonObject
        {
            ["schema"] = 1,
            ["translateSettings"] = new JsonObject
            {
                ["engine"] = " ",
                ["target"] = "zz",
                ["minFontPt"] = 999,
            },
            ["translateHotkey"] = "ctrl+shift+w",
        };

        var result = RoamPayload.Apply(payload);

        Assert.True(result.TranslateSettings && result.WindowHotkey);
        Assert.False(result.Failed);
        Assert.Equal(new TranslateSettings("xfyun", "auto", 72), AppStore.LoadTranslateSettings());
        Assert.Equal("Ctrl+Shift+W", AppStore.LoadWindowHotkey());

        var blankHotkey = new JsonObject
        {
            ["schema"] = 1,
            ["translateHotkey"] = "",
        };
        var cleared = RoamPayload.Apply(blankHotkey);
        Assert.True(cleared.WindowHotkey);
        Assert.Null(AppStore.LoadWindowHotkey());
        Assert.False(File.Exists(Path.Combine(scope.Dir, "translate-hotkey.txt")));

        AppStore.SaveWindowHotkey("Alt+Q");
        var invalidHotkey = new JsonObject
        {
            ["schema"] = 1,
            ["translateHotkey"] = "Shift+D",
        };
        var invalid = RoamPayload.Apply(invalidHotkey);
        Assert.True(invalid.WindowHotkey);
        Assert.Null(AppStore.LoadWindowHotkey());

        AppStore.SaveTranslateSettings(new TranslateSettings("bing", "en", 12));
        AppStore.SaveWindowHotkey("Alt+Q");
        AppStore.SaveScreenshotHotkey("Alt+Z");
        var untouched = RoamPayload.Apply(new JsonObject { ["schema"] = 1 });
        Assert.False(untouched.ScreenshotHotkey || untouched.TranslateSettings || untouched.WindowHotkey ||
                     untouched.TraySingleClick || untouched.TrayDoubleClick);
        Assert.Equal(new TranslateSettings("bing", "en", 12), AppStore.LoadTranslateSettings());
        Assert.Equal("Alt+Q", AppStore.LoadWindowHotkey());
        Assert.Equal("Alt+Z", AppStore.LoadScreenshotHotkey());

        var screenshotPayload = new JsonObject
        {
            ["schema"] = 1,
            ["screenshotHotkey"] = "ctrl+alt+x",
        };
        var screenshotApplied = RoamPayload.Apply(screenshotPayload);
        Assert.True(screenshotApplied.ScreenshotHotkey);
        Assert.Equal("Ctrl+Alt+X", AppStore.LoadScreenshotHotkey());

        var blankScreenshot = RoamPayload.Apply(new JsonObject { ["schema"] = 1, ["screenshotHotkey"] = "" });
        Assert.True(blankScreenshot.ScreenshotHotkey);
        Assert.Null(AppStore.LoadScreenshotHotkey());
        Assert.False(File.Exists(Path.Combine(scope.Dir, "screenshot-hotkey.txt")));
    }

    [Fact]
    public void ApplyNormalizesMailPreferencesFromPayload()
    {
        var payload = BuildPayloadInFreshProfile(SaveSampleProfile);
        payload["mail"]!["preferences"] = new JsonObject
        {
            ["density"] = "huge",
            ["conversationView"] = "yes",
            ["autoAdvance"] = true,
            ["undoSend"] = 600,
            ["signature"] = "  Bob\r\n",
        };
        using var scope = new DataDirScope();

        var result = RoamPayload.Apply(payload);

        Assert.True(result.Mail);
        Assert.False(result.Failed);
        var prefs = MailPreferencesStore.Load();
        Assert.Equal("default", prefs.Density);
        Assert.Equal(5, prefs.UndoSendSeconds);
        Assert.Equal("Bob", prefs.Signature);
        Assert.Equal("", prefs.AttachmentFolder);
    }

    [Fact]
    public void AttachmentFolderIsUploadedAndRestored()
    {
        var payload = BuildPayloadInFreshProfile(() =>
        {
            MailPreferencesStore.Save(new MailPreferences
            {
                Density = "compact",
                AttachmentFolder = @"E:\CloudAttachments",
            });
        });
        Assert.Equal(@"E:\CloudAttachments", (string?)payload["mail"]!["preferences"]!["attachmentFolder"]);

        using var scope = new DataDirScope();
        MailPreferencesStore.Save(new MailPreferences
        {
            Density = "default",
            AttachmentFolder = @"D:\LocalAttachments",
        });

        var result = RoamPayload.Apply(payload);

        Assert.True(result.Mail);
        Assert.False(result.Failed);
        var prefs = MailPreferencesStore.Load();
        Assert.Equal("compact", prefs.Density);
        Assert.Equal(@"E:\CloudAttachments", prefs.AttachmentFolder);

        // Older cloud payloads have no attachmentFolder key: the local folder is kept.
        var legacy = payload.DeepClone().AsObject();
        legacy["mail"]!["preferences"]!.AsObject().Remove("attachmentFolder");
        MailPreferencesStore.Save(new MailPreferences { Density = "default", AttachmentFolder = @"D:\LocalAttachments" });
        Assert.True(RoamPayload.Apply(legacy).Mail);
        Assert.Equal(@"D:\LocalAttachments", MailPreferencesStore.Load().AttachmentFolder);
    }

    [Fact]
    public void TrayUnreadBadgeIsUploadedAndRestoredWithLegacyFallback()
    {
        var disabled = BuildPayloadInFreshProfile(() =>
        {
            MailPreferencesStore.Save(new MailPreferences { TrayUnreadBadge = false });
        });
        Assert.False((bool)disabled["mail"]!["preferences"]!["trayUnreadBadge"]!);

        using var scope = new DataDirScope();
        MailPreferencesStore.Save(new MailPreferences { TrayUnreadBadge = true });
        Assert.True(RoamPayload.Apply(disabled).Mail);
        Assert.False(MailPreferencesStore.Load().TrayUnreadBadge);

        var enabled = BuildPayloadInFreshProfile(() =>
        {
            MailPreferencesStore.Save(new MailPreferences { TrayUnreadBadge = true });
        });
        Assert.True((bool)enabled["mail"]!["preferences"]!["trayUnreadBadge"]!);
        MailPreferencesStore.Save(new MailPreferences { TrayUnreadBadge = false });
        Assert.True(RoamPayload.Apply(enabled).Mail);
        Assert.True(MailPreferencesStore.Load().TrayUnreadBadge);

        // Older cloud payloads have no trayUnreadBadge key: the local choice stays.
        var legacy = disabled.DeepClone().AsObject();
        legacy["mail"]!["preferences"]!.AsObject().Remove("trayUnreadBadge");
        MailPreferencesStore.Save(new MailPreferences { TrayUnreadBadge = true });
        Assert.True(RoamPayload.Apply(legacy).Mail);
        Assert.True(MailPreferencesStore.Load().TrayUnreadBadge);
        MailPreferencesStore.Save(new MailPreferences { TrayUnreadBadge = false });
        Assert.True(RoamPayload.Apply(legacy).Mail);
        Assert.False(MailPreferencesStore.Load().TrayUnreadBadge);

        // A malformed cloud value is ignored as well.
        var malformed = disabled.DeepClone().AsObject();
        malformed["mail"]!["preferences"]!["trayUnreadBadge"] = "no";
        MailPreferencesStore.Save(new MailPreferences { TrayUnreadBadge = true });
        Assert.True(RoamPayload.Apply(malformed).Mail);
        Assert.True(MailPreferencesStore.Load().TrayUnreadBadge);
    }

    [Fact]
    public void PriorityReminderPreferencesAreUploadedAndRestoredWithLegacyFallback()
    {
        var payload = BuildPayloadInFreshProfile(() =>
        {
            MailPreferencesStore.Save(new MailPreferences
            {
                RemindRecipientFirst = true,
                RemindRecipientSecond = false,
                RemindRecipientLater = true,
                RemindSubjectKeywords = " Subject One，urgent;\n subject one ",
                RemindBodyKeywords = " Body One , term\r\nbody one ",
                RemindSenderAddressKeywords = " Alice@Example.com，bob@example.com;\n alice@example.com ",
                RemindRecipientAddressKeywords = " Team@Example.com，other@example.com ",
                RemindEndReply = true,
                RemindEndRead = true,
                RemindEndDeleted = true,
                RemindReadSeconds = 25,
                RemindWithinDays = 7,
            });
        });
        var uploaded = payload["mail"]!["preferences"]!;
        Assert.True((bool)uploaded["remindRecipientFirst"]!);
        Assert.False((bool)uploaded["remindRecipientSecond"]!);
        Assert.True((bool)uploaded["remindRecipientLater"]!);
        Assert.Null(uploaded["remindRecipient"]);
        Assert.True((bool)uploaded["remindSubjectKeywordsEnabled"]!);
        Assert.Equal("Subject One, urgent", (string?)uploaded["remindSubjectKeywords"]);
        Assert.True((bool)uploaded["remindBodyKeywordsEnabled"]!);
        Assert.Equal("Body One, term", (string?)uploaded["remindBodyKeywords"]);
        Assert.True((bool)uploaded["remindSenderAddressKeywordsEnabled"]!);
        Assert.Equal("Alice@Example.com, bob@example.com", (string?)uploaded["remindSenderAddressKeywords"]);
        Assert.True((bool)uploaded["remindRecipientAddressKeywordsEnabled"]!);
        Assert.Equal("Team@Example.com, other@example.com", (string?)uploaded["remindRecipientAddressKeywords"]);
        Assert.True((bool)uploaded["remindEndReply"]!);
        Assert.True((bool)uploaded["remindEndRead"]!);
        Assert.True((bool)uploaded["remindEndDeleted"]!);
        Assert.Equal("reply", (string?)uploaded["remindEndMode"]);
        Assert.Equal(25, (int?)uploaded["remindReadSeconds"]);
        Assert.Equal(7, (int?)uploaded["remindWithinDays"]);
        Assert.Null(uploaded["remindSenders"]);
        Assert.Null(uploaded["remindKeywords"]);

        using var scope = new DataDirScope();
        MailPreferencesStore.Save(new MailPreferences
        {
            RemindRecipientFirst = false,
            RemindRecipientSecond = true,
            RemindRecipientLater = false,
            RemindSubjectKeywordsEnabled = false,
            RemindSubjectKeywords = "local subject",
            RemindBodyKeywordsEnabled = false,
            RemindBodyKeywords = "local body",
            RemindSenderAddressKeywordsEnabled = false,
            RemindSenderAddressKeywords = "local@example.com",
            RemindRecipientAddressKeywordsEnabled = false,
            RemindRecipientAddressKeywords = "local-recipient@example.com",
            RemindWithinDays = 3,
        });
        var result = RoamPayload.Apply(payload);
        Assert.True(result.Mail);
        Assert.False(result.Failed);
        var prefs = MailPreferencesStore.Load();
        Assert.True(prefs.RemindRecipientFirst);
        Assert.False(prefs.RemindRecipientSecond);
        Assert.True(prefs.RemindRecipientLater);
        Assert.True(prefs.RemindSubjectKeywordsEnabled);
        Assert.Equal("Subject One, urgent", prefs.RemindSubjectKeywords);
        Assert.True(prefs.RemindBodyKeywordsEnabled);
        Assert.Equal("Body One, term", prefs.RemindBodyKeywords);
        Assert.True(prefs.RemindSenderAddressKeywordsEnabled);
        Assert.Equal("Alice@Example.com, bob@example.com", prefs.RemindSenderAddressKeywords);
        Assert.True(prefs.RemindRecipientAddressKeywordsEnabled);
        Assert.Equal("Team@Example.com, other@example.com", prefs.RemindRecipientAddressKeywords);
        Assert.True(prefs.RemindEndReply);
        Assert.True(prefs.RemindEndRead);
        Assert.True(prefs.RemindEndDeleted);
        Assert.Equal(25, prefs.RemindReadSeconds);
        Assert.Equal(7, prefs.RemindWithinDays);

        // Explicitly unchecked rules survive a round trip with their list text.
        var disabledPayload = BuildPayloadInFreshProfile(() =>
        {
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
            });
        });
        var disabledUploaded = disabledPayload["mail"]!["preferences"]!;
        Assert.False((bool)disabledUploaded["remindSubjectKeywordsEnabled"]!);
        Assert.Equal("kept subject", (string?)disabledUploaded["remindSubjectKeywords"]);
        Assert.True((bool)disabledUploaded["remindBodyKeywordsEnabled"]!);
        Assert.False((bool)disabledUploaded["remindSenderAddressKeywordsEnabled"]!);
        Assert.Equal("kept@example.com", (string?)disabledUploaded["remindSenderAddressKeywords"]);
        Assert.True((bool)disabledUploaded["remindRecipientAddressKeywordsEnabled"]!);
        Assert.True(RoamPayload.Apply(disabledPayload).Mail);
        var restoredDisabled = MailPreferencesStore.Load();
        Assert.False(restoredDisabled.RemindSubjectKeywordsEnabled);
        Assert.Equal("kept subject", restoredDisabled.RemindSubjectKeywords);
        Assert.True(restoredDisabled.RemindBodyKeywordsEnabled);
        Assert.Equal("", restoredDisabled.RemindBodyKeywords);
        Assert.False(restoredDisabled.RemindSenderAddressKeywordsEnabled);
        Assert.Equal("kept@example.com", restoredDisabled.RemindSenderAddressKeywords);
        Assert.True(restoredDisabled.RemindRecipientAddressKeywordsEnabled);
        Assert.Equal("", restoredDisabled.RemindRecipientAddressKeywords);

        // Pre-split cloud payloads map senders to sender addresses and keywords to subject and body.
        var legacyRules = payload.DeepClone().AsObject();
        var legacyPrefs = legacyRules["mail"]!["preferences"]!.AsObject();
        foreach (var key in new[]
        {
            "remindRecipientFirst", "remindRecipientSecond", "remindRecipientLater",
            "remindSubjectKeywordsEnabled", "remindSubjectKeywords",
            "remindBodyKeywordsEnabled", "remindBodyKeywords",
            "remindSenderAddressKeywordsEnabled", "remindSenderAddressKeywords",
            "remindRecipientAddressKeywordsEnabled", "remindRecipientAddressKeywords",
        }) legacyPrefs.Remove(key);
        legacyPrefs["remindRecipient"] = true;
        legacyPrefs["remindSendersEnabled"] = false;
        legacyPrefs["remindSenders"] = " legacy@example.com；legacy@example.com; second@example.com ";
        legacyPrefs["remindKeywordsEnabled"] = true;
        legacyPrefs["remindKeywords"] = " alpha\nbeta ";
        MailPreferencesStore.Save(new MailPreferences
        {
            RemindRecipientAddressKeywordsEnabled = false,
            RemindRecipientAddressKeywords = "keep@example.com",
        });
        Assert.True(RoamPayload.Apply(legacyRules).Mail);
        var migrated = MailPreferencesStore.Load();
        Assert.True(migrated.RemindRecipientFirst);
        Assert.True(migrated.RemindRecipientSecond);
        Assert.True(migrated.RemindRecipientLater);
        Assert.False(migrated.RemindSenderAddressKeywordsEnabled);
        Assert.Equal("legacy@example.com, second@example.com", migrated.RemindSenderAddressKeywords);
        Assert.True(migrated.RemindSubjectKeywordsEnabled);
        Assert.Equal("alpha, beta", migrated.RemindSubjectKeywords);
        Assert.True(migrated.RemindBodyKeywordsEnabled);
        Assert.Equal("alpha, beta", migrated.RemindBodyKeywords);
        Assert.False(migrated.RemindRecipientAddressKeywordsEnabled);
        Assert.Equal("keep@example.com", migrated.RemindRecipientAddressKeywords);

        // Pre-split payloads without enable flags infer them from the lists.
        legacyPrefs.Remove("remindSendersEnabled");
        legacyPrefs.Remove("remindKeywordsEnabled");
        MailPreferencesStore.Save(new MailPreferences
        {
            RemindSenderAddressKeywordsEnabled = false,
            RemindSenderAddressKeywords = "local@example.com",
            RemindSubjectKeywordsEnabled = false,
            RemindSubjectKeywords = "local subject",
            RemindBodyKeywordsEnabled = false,
            RemindBodyKeywords = "local body",
        });
        Assert.True(RoamPayload.Apply(legacyRules).Mail);
        var inferred = MailPreferencesStore.Load();
        Assert.True(inferred.RemindSenderAddressKeywordsEnabled);
        Assert.Equal("legacy@example.com, second@example.com", inferred.RemindSenderAddressKeywords);
        Assert.True(inferred.RemindSubjectKeywordsEnabled);
        Assert.Equal("alpha, beta", inferred.RemindSubjectKeywords);
        Assert.True(inferred.RemindBodyKeywordsEnabled);
        Assert.Equal("alpha, beta", inferred.RemindBodyKeywords);

        // Older cloud payloads have no reminder keys: the local rules stay.
        var legacy = payload.DeepClone().AsObject();
        var legacyLocalSettings = legacy["mail"]!["preferences"]!.AsObject();
        foreach (var key in new[]
        {
            "remindRecipient", "remindRecipientFirst", "remindRecipientSecond", "remindRecipientLater",
            "remindSubjectKeywordsEnabled", "remindSubjectKeywords",
            "remindBodyKeywordsEnabled", "remindBodyKeywords",
            "remindSenderAddressKeywordsEnabled", "remindSenderAddressKeywords",
            "remindRecipientAddressKeywordsEnabled", "remindRecipientAddressKeywords",
            "remindEndReply", "remindEndRead", "remindEndDeleted",
            "remindEndMode", "remindReadSeconds", "remindWithinDays",
        }) legacyLocalSettings.Remove(key);
        MailPreferencesStore.Save(new MailPreferences
        {
            RemindRecipientFirst = true,
            RemindRecipientSecond = false,
            RemindRecipientLater = true,
            RemindSubjectKeywordsEnabled = false,
            RemindSubjectKeywords = "old subject",
            RemindBodyKeywordsEnabled = true,
            RemindBodyKeywords = "old body",
            RemindSenderAddressKeywordsEnabled = false,
            RemindSenderAddressKeywords = "old@example.com",
            RemindRecipientAddressKeywordsEnabled = false,
            RemindRecipientAddressKeywords = "old-recipient@example.com",
            RemindEndReply = false,
            RemindEndRead = true,
            RemindEndDeleted = false,
            RemindReadSeconds = 30,
            RemindWithinDays = 7,
        });
        Assert.True(RoamPayload.Apply(legacy).Mail);
        var kept = MailPreferencesStore.Load();
        Assert.True(kept.RemindRecipientFirst);
        Assert.False(kept.RemindRecipientSecond);
        Assert.True(kept.RemindRecipientLater);
        Assert.False(kept.RemindSubjectKeywordsEnabled);
        Assert.Equal("old subject", kept.RemindSubjectKeywords);
        Assert.True(kept.RemindBodyKeywordsEnabled);
        Assert.Equal("old body", kept.RemindBodyKeywords);
        Assert.False(kept.RemindSenderAddressKeywordsEnabled);
        Assert.Equal("old@example.com", kept.RemindSenderAddressKeywords);
        Assert.False(kept.RemindRecipientAddressKeywordsEnabled);
        Assert.Equal("old-recipient@example.com", kept.RemindRecipientAddressKeywords);
        Assert.False(kept.RemindEndReply);
        Assert.True(kept.RemindEndRead);
        Assert.False(kept.RemindEndDeleted);
        Assert.Equal(30, kept.RemindReadSeconds);
        Assert.Equal(7, kept.RemindWithinDays);

        // Legacy single-mode cloud payloads migrate to the matching checkbox;
        // Deleted keeps the local choice because older payloads never stored it.
        var legacyReadMode = payload.DeepClone().AsObject();
        var legacyReadPrefs = legacyReadMode["mail"]!["preferences"]!.AsObject();
        legacyReadPrefs.Remove("remindEndReply");
        legacyReadPrefs.Remove("remindEndRead");
        legacyReadPrefs.Remove("remindEndDeleted");
        legacyReadPrefs["remindEndMode"] = "read";
        MailPreferencesStore.Save(new MailPreferences
        {
            RemindEndReply = true,
            RemindEndRead = false,
            RemindEndDeleted = false,
        });
        Assert.True(RoamPayload.Apply(legacyReadMode).Mail);
        var migratedRead = MailPreferencesStore.Load();
        Assert.False(migratedRead.RemindEndReply);
        Assert.True(migratedRead.RemindEndRead);
        Assert.False(migratedRead.RemindEndDeleted);

        var legacyReplyMode = payload.DeepClone().AsObject();
        var legacyReplyPrefs = legacyReplyMode["mail"]!["preferences"]!.AsObject();
        legacyReplyPrefs.Remove("remindEndReply");
        legacyReplyPrefs.Remove("remindEndRead");
        legacyReplyPrefs.Remove("remindEndDeleted");
        legacyReplyPrefs["remindEndMode"] = "reply";
        MailPreferencesStore.Save(new MailPreferences
        {
            RemindEndReply = false,
            RemindEndRead = true,
            RemindEndDeleted = true,
        });
        Assert.True(RoamPayload.Apply(legacyReplyMode).Mail);
        var migratedReply = MailPreferencesStore.Load();
        Assert.True(migratedReply.RemindEndReply);
        Assert.False(migratedReply.RemindEndRead);
        Assert.True(migratedReply.RemindEndDeleted);

        // Payload lists are normalized on the way in too.
        var messy = payload.DeepClone().AsObject();
        var settings = messy["mail"]!["preferences"]!.AsObject();
        settings["remindSubjectKeywords"] = " subject one；SUBJECT ONE; subject two ";
        settings["remindBodyKeywords"] = " body one\nbody two ";
        settings["remindSenderAddressKeywords"] = " x@example.com；X@example.com; y@example.com ";
        settings["remindRecipientAddressKeywords"] = " recipient@example.com；RECIPIENT@example.com; second@example.com ";
        foreach (var key in new[] { "remindEndReply", "remindEndRead", "remindEndDeleted" })
            settings.Remove(key);
        settings["remindEndMode"] = "bogus";
        settings["remindReadSeconds"] = 0;
        settings["remindWithinDays"] = 14;
        MailPreferencesStore.Save(new MailPreferences
        {
            RemindRecipientFirst = false,
            RemindRecipientSecond = true,
            RemindRecipientLater = false,
        });
        Assert.True(RoamPayload.Apply(messy).Mail);
        var normalized = MailPreferencesStore.Load();
        Assert.True(normalized.RemindRecipientFirst);
        Assert.False(normalized.RemindRecipientSecond);
        Assert.True(normalized.RemindRecipientLater);
        Assert.Equal("subject one, subject two", normalized.RemindSubjectKeywords);
        Assert.Equal("body one, body two", normalized.RemindBodyKeywords);
        Assert.Equal("x@example.com, y@example.com", normalized.RemindSenderAddressKeywords);
        Assert.Equal("recipient@example.com, second@example.com", normalized.RemindRecipientAddressKeywords);
        Assert.True(normalized.RemindEndReply);
        Assert.False(normalized.RemindEndRead);
        Assert.True(normalized.RemindEndDeleted);
        Assert.Equal(10, normalized.RemindReadSeconds);
        Assert.Equal(30, normalized.RemindWithinDays);

        // New checkbox values win over the old mode field, and all-false
        // payloads are normalized back to the defaults.
        var explicitOverridesLegacy = payload.DeepClone().AsObject();
        var explicitSettings = explicitOverridesLegacy["mail"]!["preferences"]!.AsObject();
        explicitSettings["remindEndReply"] = true;
        explicitSettings["remindEndRead"] = true;
        explicitSettings["remindEndDeleted"] = false;
        explicitSettings["remindEndMode"] = "read";
        Assert.True(RoamPayload.Apply(explicitOverridesLegacy).Mail);
        var explicitPrefs = MailPreferencesStore.Load();
        Assert.True(explicitPrefs.RemindEndReply);
        Assert.True(explicitPrefs.RemindEndRead);
        Assert.False(explicitPrefs.RemindEndDeleted);

        var allFalsePayload = payload.DeepClone().AsObject();
        var allFalseSettings = allFalsePayload["mail"]!["preferences"]!.AsObject();
        allFalseSettings["remindEndReply"] = false;
        allFalseSettings["remindEndRead"] = false;
        allFalseSettings["remindEndDeleted"] = false;
        Assert.True(RoamPayload.Apply(allFalsePayload).Mail);
        var allFalseRestored = MailPreferencesStore.Load();
        Assert.True(allFalseRestored.RemindEndReply);
        Assert.False(allFalseRestored.RemindEndRead);
        Assert.True(allFalseRestored.RemindEndDeleted);
    }

    [Fact]
    public void RichSignatureIsUploadedAndRestoredWithLegacyFallback()
    {
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 5, 6, 7 };
        Assert.True(MailPreferences.TryCreateSignatureLogo("logo.png", png, out var logoName, out var logoType, out var logoData, out _));
        var font = MailPreferences.SignatureFonts[0];
        var payload = BuildPayloadInFreshProfile(() =>
        {
            MailPreferencesStore.Save(new MailPreferences
            {
                Signature = "Bob",
                SignatureFontFamily = font,
                SignatureFontSize = 18,
                SignatureColor = "#137333",
                SignatureBold = true,
                SignatureLogoName = logoName,
                SignatureLogoType = logoType,
                SignatureLogoData = logoData,
            });
        });
        var uploaded = payload["mail"]!["preferences"]!["signatureFormat"]!.AsObject();
        Assert.Equal(font, (string?)uploaded["fontFamily"]);
        Assert.Equal(18, (int?)uploaded["fontSize"]);
        Assert.Equal("#137333", (string?)uploaded["color"]);
        Assert.Equal(true, (bool?)uploaded["bold"]);
        Assert.Equal(logoType, (string?)uploaded["logo"]!["type"]);
        Assert.Equal(logoData, (string?)uploaded["logo"]!["data"]);

        using var scope = new DataDirScope();
        MailPreferencesStore.Save(new MailPreferences { Signature = "Local" });
        var result = RoamPayload.Apply(payload);
        Assert.True(result.Mail);
        Assert.False(result.Failed);
        var prefs = MailPreferencesStore.Load();
        Assert.Equal("Bob", prefs.Signature);
        Assert.Equal(font, prefs.SignatureFontFamily);
        Assert.Equal(18, prefs.SignatureFontSize);
        Assert.Equal("#137333", prefs.SignatureColor);
        Assert.True(prefs.SignatureBold);
        Assert.Equal(logoName, prefs.SignatureLogoName);
        Assert.Equal(logoType, prefs.SignatureLogoType);
        Assert.Equal(logoData, prefs.SignatureLogoData);

        // Older cloud payloads have no signatureFormat: local styling and logo stay.
        var legacy = payload.DeepClone().AsObject();
        legacy["mail"]!["preferences"]!.AsObject().Remove("signatureFormat");
        MailPreferencesStore.Save(new MailPreferences
        {
            Signature = "Old",
            SignatureFontFamily = font,
            SignatureFontSize = 14,
            SignatureColor = "#1967d2",
            SignatureLogoName = logoName,
            SignatureLogoType = logoType,
            SignatureLogoData = logoData,
        });
        Assert.True(RoamPayload.Apply(legacy).Mail);
        var kept = MailPreferencesStore.Load();
        Assert.Equal("Bob", kept.Signature);
        Assert.Equal(font, kept.SignatureFontFamily);
        Assert.Equal(14, kept.SignatureFontSize);
        Assert.Equal("#1967d2", kept.SignatureColor);
        Assert.Equal(logoData, kept.SignatureLogoData);
    }

    [Fact]
    public void ApplyRestoresCloudMailboxPasswordAndClearsWhenEmpty()
    {
        var payload = BuildPayloadInFreshProfile(SaveSampleProfile);
        using var scope = new DataDirScope();
        var local = new MailAccountBook { ActiveEmail = "a@x.com" };
        local.Accounts.Add(new MailAccount
        {
            Email = "a@x.com", Name = "Old", Password = "local-secret", ImapHost = "imap.x.com",
        });
        MailAccountStore.Save(local);

        var result = RoamPayload.Apply(payload);

        Assert.True(result.Mail);
        Assert.False(result.Failed);
        var account = Assert.Single(MailAccountStore.Load().Accounts);
        Assert.Equal("Ada", account.Name);
        Assert.Equal("pw1", account.Password);
        Assert.Equal("pw1", (string?)payload["mail"]!["accounts"]![0]!["password"]);

        var cleared = payload.DeepClone().AsObject();
        cleared["mail"]!["accounts"]![0]!["password"] = "";
        Assert.True(RoamPayload.Apply(cleared).Mail);
        Assert.Equal("", Assert.Single(MailAccountStore.Load().Accounts).Password);
    }

    [Fact]
    public void LegacyPayloadWithoutPasswordKeepsLocalMailboxPassword()
    {
        var payload = BuildPayloadInFreshProfile(SaveSampleProfile);
        payload["mail"]!["accounts"]![0]!.AsObject().Remove("password");
        Assert.Null(payload["mail"]!["accounts"]![0]!["password"]);

        using var scope = new DataDirScope();
        var local = new MailAccountBook { ActiveEmail = "a@x.com" };
        local.Accounts.Add(new MailAccount
        {
            Email = "a@x.com", Name = "Old", Password = "local-secret", ImapHost = "imap.x.com",
        });
        MailAccountStore.Save(local);

        var result = RoamPayload.Apply(payload);

        Assert.True(result.Mail);
        Assert.False(result.Failed);
        var account = Assert.Single(MailAccountStore.Load().Accounts);
        Assert.Equal("Ada", account.Name);
        Assert.Equal("local-secret", account.Password);
    }

    [Fact]
    public void TraySingleClickUploadsAndRestores()
    {
        var unset = BuildPayloadInFreshProfile(() => { });
        Assert.True(unset.ContainsKey("traySingleClick"));
        Assert.Equal("recent", (string?)unset["traySingleClick"]);

        var payload = BuildPayloadInFreshProfile(() => Assert.True(AppStore.SaveTraySingleClick("erp")));
        Assert.Equal("erp", (string?)payload["traySingleClick"]);

        using var scope = new DataDirScope();
        Assert.True(AppStore.SaveTraySingleClick("pic"));
        Assert.True(RoamPayload.Apply(unset).TraySingleClick);
        Assert.Equal("recent", AppStore.LoadTraySingleClick());
        Assert.Equal("recent", (string?)RoamPayload.Build()["traySingleClick"]);

        var result = RoamPayload.Apply(payload);
        Assert.True(result.TraySingleClick);
        Assert.False(result.Failed);
        Assert.Equal("erp", AppStore.LoadTraySingleClick());
        Assert.Equal("erp", (string?)RoamPayload.Build()["traySingleClick"]);

        var invalid = payload.DeepClone().AsObject();
        invalid["traySingleClick"] = "nope";
        Assert.True(RoamPayload.Apply(invalid).TraySingleClick);
        Assert.Equal("recent", AppStore.LoadTraySingleClick());

        var upper = payload.DeepClone().AsObject();
        upper["traySingleClick"] = "PDF";
        Assert.True(RoamPayload.Apply(upper).TraySingleClick);
        Assert.Equal("pdf", AppStore.LoadTraySingleClick());

        // Older payloads without the key leave this PC's choice alone.
        Assert.True(AppStore.SaveTraySingleClick("main"));
        var minimal = new JsonObject { ["schema"] = 1 };
        Assert.False(RoamPayload.Apply(minimal).TraySingleClick);
        Assert.Equal("main", AppStore.LoadTraySingleClick());
    }

    [Fact]
    public void TrayDoubleClickUploadsAndRestores()
    {
        var unset = BuildPayloadInFreshProfile(() => { });
        Assert.True(unset.ContainsKey("trayDoubleClick"));
        Assert.Null(unset["trayDoubleClick"]);

        var payload = BuildPayloadInFreshProfile(() => Assert.True(AppStore.SaveTrayDoubleClick("erp")));
        Assert.Equal("erp", (string?)payload["trayDoubleClick"]);

        using var scope = new DataDirScope();
        Assert.True(AppStore.SaveTrayDoubleClick("pic"));
        Assert.True(RoamPayload.Apply(unset).TrayDoubleClick);
        Assert.Null(AppStore.LoadTrayDoubleClick());
        Assert.Null(RoamPayload.Build()["trayDoubleClick"]);

        var result = RoamPayload.Apply(payload);
        Assert.True(result.TrayDoubleClick);
        Assert.False(result.Failed);
        Assert.Equal("erp", AppStore.LoadTrayDoubleClick());
        Assert.Equal("erp", (string?)RoamPayload.Build()["trayDoubleClick"]);

        var invalid = payload.DeepClone().AsObject();
        invalid["trayDoubleClick"] = "nope";
        Assert.True(RoamPayload.Apply(invalid).TrayDoubleClick);
        Assert.Null(AppStore.LoadTrayDoubleClick());

        var upper = payload.DeepClone().AsObject();
        upper["trayDoubleClick"] = "PDF";
        Assert.True(RoamPayload.Apply(upper).TrayDoubleClick);
        Assert.Equal("pdf", AppStore.LoadTrayDoubleClick());
    }

    [Fact]
    public void StorageFolderRoamsAsPendingRequest()
    {
        var payload = BuildPayloadInFreshProfile(() =>
        {
            MailStorageSettingsStore.Save(new MailStorageSettings
            {
                Folder = @"E:\MailStore",
                LimitMb = 512,
                RecentCount = 50,
            });
        });
        using var scope = new DataDirScope();
        MailStorageSettingsStore.Save(new MailStorageSettings { Folder = "", LimitMb = 10240, RecentCount = 100 });

        var result = RoamPayload.Apply(payload);

        Assert.True(result.Mail);
        Assert.False(result.Failed);
        var stored = MailStorageSettingsStore.Load();
        Assert.Equal("", stored.Folder);
        Assert.Equal(512, stored.LimitMb);
        Assert.Equal(50, stored.RecentCount);
        Assert.False(stored.KeepLocalFolder);
        var pending = MailRoamFolderStore.Load();
        Assert.NotNull(pending);
        Assert.Equal(@"E:\MailStore", pending!.Folder);
        Assert.Equal(@"E:\MailStore", MailRoamFolderStore.Take()!.Folder);
        Assert.Null(MailRoamFolderStore.Load());
    }

    [Fact]
    public void StorageSyncMinutesRoamsAndFallsBackWhenAbsent()
    {
        var payload = BuildPayloadInFreshProfile(() =>
        {
            MailStorageSettingsStore.Save(new MailStorageSettings
            {
                Folder = "",
                LimitMb = 512,
                RecentCount = 50,
                SyncMinutes = 45,
            });
        });
        Assert.Equal(45, (int)payload["mail"]!["storage"]!["syncMinutes"]!);
        using var scope = new DataDirScope();
        Assert.True(RoamPayload.Apply(payload).Mail);
        Assert.Equal(45, MailStorageSettingsStore.Load().SyncMinutes);

        // Older clients that never heard of the sync interval leave this PC's value alone.
        var absent = payload.DeepClone().AsObject();
        absent["mail"]!["storage"]!.AsObject().Remove("syncMinutes");
        MailStorageSettingsStore.Save(new MailStorageSettings
        {
            Folder = "", LimitMb = 512, RecentCount = 50, SyncMinutes = 20,
        });
        Assert.True(RoamPayload.Apply(absent).Mail);
        Assert.Equal(20, MailStorageSettingsStore.Load().SyncMinutes);

        var invalid = payload.DeepClone().AsObject();
        invalid["mail"]!["storage"]!["syncMinutes"] = 0;
        Assert.True(RoamPayload.Apply(invalid).Mail);
        Assert.Equal(15, MailStorageSettingsStore.Load().SyncMinutes);

        var huge = payload.DeepClone().AsObject();
        huge["mail"]!["storage"]!["syncMinutes"] = 5000;
        Assert.True(RoamPayload.Apply(huge).Mail);
        Assert.Equal(1440, MailStorageSettingsStore.Load().SyncMinutes);
    }

    [Fact]
    public void ApplyWithKeepLocalFolderIgnoresTheCloudFolder()
    {
        var payload = BuildPayloadInFreshProfile(() =>
        {
            MailStorageSettingsStore.Save(new MailStorageSettings
            {
                Folder = @"E:\MailStore",
                LimitMb = 512,
                RecentCount = 50,
            });
        });
        using var scope = new DataDirScope();
        MailStorageSettingsStore.Save(new MailStorageSettings
        {
            Folder = @"D:\LocalMail",
            LimitMb = 100,
            RecentCount = 20,
            KeepLocalFolder = true,
        });

        var result = RoamPayload.Apply(payload);

        Assert.True(result.Mail);
        Assert.False(result.Failed);
        var stored = MailStorageSettingsStore.Load();
        Assert.Equal(@"D:\LocalMail", stored.Folder);
        Assert.True(stored.KeepLocalFolder);
        Assert.Equal(512, stored.LimitMb);
        Assert.Equal(50, stored.RecentCount);
        Assert.Null(MailRoamFolderStore.Load());
    }

    [Fact]
    public void KeepLocalFolderIsUploadedAndLocalProtectionStillApplies()
    {
        var payload = BuildPayloadInFreshProfile(() =>
        {
            MailStorageSettingsStore.Save(new MailStorageSettings
            {
                Folder = @"E:\MailStore",
                LimitMb = 256,
                RecentCount = 20,
                KeepLocalFolder = true,
            });
        });
        var storage = payload["mail"]!["storage"]!.AsObject();
        Assert.Equal(@"E:\MailStore", (string?)storage["folder"]);
        Assert.True((bool)storage["keepLocalFolder"]!);
        Assert.Equal(256, (int)storage["limitMb"]!);
        Assert.Equal(20, (int)storage["recentCount"]!);

        using var scope = new DataDirScope();
        MailStorageSettingsStore.Save(new MailStorageSettings { Folder = @"D:\Here" });

        var result = RoamPayload.Apply(payload);

        Assert.True(result.Mail);
        Assert.False(result.Failed);
        var stored = MailStorageSettingsStore.Load();
        Assert.Equal(@"D:\Here", stored.Folder);
        Assert.False(stored.KeepLocalFolder);
        Assert.Equal(256, stored.LimitMb);
        Assert.Equal(20, stored.RecentCount);
        Assert.Equal(@"E:\MailStore", MailRoamFolderStore.Load()!.Folder);
    }

    [Fact]
    public void SameStorageFolderDoesNotQueueAPendingRequest()
    {
        var payload = BuildPayloadInFreshProfile(() =>
        {
            MailStorageSettingsStore.Save(new MailStorageSettings { Folder = @"d:\MailData", LimitMb = 1024 });
        });
        using var scope = new DataDirScope();
        MailStorageSettingsStore.Save(new MailStorageSettings { Folder = @"D:\MailData\", LimitMb = 10240 });

        var result = RoamPayload.Apply(payload);

        Assert.True(result.Mail);
        Assert.False(result.Failed);
        Assert.Null(MailRoamFolderStore.Load());
        var stored = MailStorageSettingsStore.Load();
        Assert.Equal(@"D:\MailData\", stored.Folder);
        Assert.Equal(1024, stored.LimitMb);
    }

    [Fact]
    public async Task DownloadWithNewStorageFolderQueuesPendingRequest()
    {
        using var scope = new DataDirScope();
        AppStore.SaveTheme(ThemeMode.Light);
        var cloud = BuildPayloadInFreshProfile(() =>
        {
            AppStore.SaveTheme(ThemeMode.Dark);
            MailStorageSettingsStore.Save(new MailStorageSettings
            {
                Folder = @"E:\MailStore",
                LimitMb = 512,
                RecentCount = 50,
            });
        });
        var handler = new FakeErpHandler
        {
            Respond = c => c.Method == "GET" ? Cloud("t1", cloud) : Saved("nope"),
        };
        var service = NewService(handler);
        var appliedResults = new List<RoamApplyResult>();
        service.Applied += r => appliedResults.Add(r);

        await service.HandleErpSessionAsync("alice", Tok1);
        Assert.Empty(handler.Calls);
        Assert.Equal(RoamManualResult.Ok, await service.DownloadNowAsync());

        Assert.Equal(ThemeMode.Dark, AppStore.LoadTheme());
        Assert.True(Assert.Single(appliedResults).Mail);
        var stored = MailStorageSettingsStore.Load();
        Assert.Equal("", stored.Folder);
        Assert.Equal(512, stored.LimitMb);
        Assert.Equal(@"E:\MailStore", MailRoamFolderStore.Load()!.Folder);
        Assert.All(handler.Calls, c => Assert.Equal("GET", c.Method));
        Assert.Equal("t1", RoamStateStore.Load().ServerUpdatedAt);
        Assert.Equal(RoamPayload.Hash(RoamPayload.Build()), RoamStateStore.Load().LastHash);
    }

    [Fact]
    public void ApplyReportsWriteFailures()
    {
        var payload = BuildPayloadInFreshProfile(SaveSampleProfile);
        using var scope = new DataDirScope();
        // Make every AppStore write fail by turning one target file into a directory.
        Directory.CreateDirectory(Path.Combine(scope.Dir, "theme.txt"));

        var result = RoamPayload.Apply(payload);

        Assert.True(result.Failed);
        Assert.False(result.Theme);
        Assert.NotEqual(ThemeMode.Dark, AppStore.LoadTheme());
    }

    [Fact]
    public async Task FailedPullDoesNotAdvanceWatermark()
    {
        using var scope = new DataDirScope();
        AppStore.SaveTheme(ThemeMode.Light);
        var local = RoamPayload.Build();
        RoamStateStore.Save(new RoamState
        {
            Username = "alice", Token = Tok1, ServerUpdatedAt = "t1", LastHash = RoamPayload.Hash(local),
        });
        var cloud = BuildPayloadInFreshProfile(() =>
        {
            AppStore.SaveTheme(ThemeMode.Dark);
            AppStore.SaveLanguage(Lang.Zh);
        });
        // Replace the theme file with a directory so the cloud theme cannot be written.
        File.Delete(Path.Combine(scope.Dir, "theme.txt"));
        Directory.CreateDirectory(Path.Combine(scope.Dir, "theme.txt"));
        var handler = new FakeErpHandler { Respond = _ => Cloud("t2", cloud) };
        var service = NewService(handler);
        var appliedResults = new List<RoamApplyResult>();
        service.Applied += r => appliedResults.Add(r);

        Assert.Equal(RoamManualResult.Failed, await service.DownloadNowAsync());

        var state = RoamStateStore.Load();
        Assert.Equal("t1", state.ServerUpdatedAt);
        Assert.Equal(RoamPayload.Hash(local), state.LastHash);
        var applied = Assert.Single(appliedResults);
        Assert.True(applied.Failed);
        Assert.True(applied.Language);
        Assert.False(applied.Theme);
    }

    [Fact]
    public void ApplyIgnoresNewerSchemaAndHandlesMissingGroups()
    {
        using var scope = new DataDirScope();
        AppStore.SaveTheme(ThemeMode.Light);
        var future = new JsonObject { ["schema"] = 99, ["theme"] = "dark" };
        var result = RoamPayload.Apply(future);
        Assert.False(result.Any);
        Assert.Equal(ThemeMode.Light, AppStore.LoadTheme());

        AppStore.SaveHotkey("Ctrl+Alt+T");
        PlotStore.Save(new PlotState { Paper = "A4" });
        var minimal = new JsonObject { ["schema"] = 1, ["hotkey"] = null, ["plot"] = null };
        var applied = RoamPayload.Apply(minimal);
        Assert.True(applied.Hotkey);
        Assert.True(applied.Plot);
        Assert.False(applied.Settings || applied.Theme || applied.Language || applied.Translate || applied.Mail ||
                     applied.Modules || applied.TrayTools || applied.TraySingleClick || applied.TrayDoubleClick);
        Assert.Null(AppStore.LoadHotkey());
        Assert.False(File.Exists(Path.Combine(scope.Dir, "plot.json")));
    }

    [Fact]
    public void StateStoreProtectsTokenAndRoundTrips()
    {
        using var scope = new DataDirScope();
        RoamStateStore.Save(new RoamState
        {
            Username = "alice",
            Token = Tok1,
            ServerUpdatedAt = "2026-12-18T01:02:03.0000000Z",
            LastHash = "ABCDEF",
        });
        var raw = File.ReadAllText(RoamStateStore.FilePath);
        Assert.DoesNotContain(Tok1, raw);

        var loaded = RoamStateStore.Load();
        Assert.Equal("alice", loaded.Username);
        Assert.Equal(Tok1, loaded.Token);
        Assert.Equal("2026-12-18T01:02:03.0000000Z", loaded.ServerUpdatedAt);
        Assert.Equal("ABCDEF", loaded.LastHash);

        File.WriteAllText(RoamStateStore.FilePath, "{broken");
        var broken = RoamStateStore.Load();
        Assert.Equal("", broken.Username);
        Assert.Equal("", broken.Token);
    }

    [Fact]
    public async Task SessionValidationRejectsBadCredentials()
    {
        Assert.True(RoamService.IsValidUsername("alice"));
        Assert.True(RoamService.IsValidUsername("a.b-c_1"));
        Assert.False(RoamService.IsValidUsername(""));
        Assert.False(RoamService.IsValidUsername("Alice"));
        Assert.False(RoamService.IsValidUsername("../x"));
        Assert.True(RoamService.IsValidToken(Tok1));
        Assert.False(RoamService.IsValidToken("short.a.b"));
        Assert.False(RoamService.IsValidToken("no-dots-at-all"));
        Assert.False(RoamService.IsValidToken(Tok1.Replace(".", "")));
        Assert.False(RoamService.IsValidToken(Tok1 + " "));

        using var scope = new DataDirScope();
        var handler = new FakeErpHandler();
        var service = NewService(handler);
        await service.HandleErpSessionAsync("Bad User", Tok1);
        await service.HandleErpSessionAsync("alice", "not-a-jwt");
        Assert.False(service.Connected);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task SignInStoresTheSessionWithoutTouchingTheCloudOrLocalConfig()
    {
        using var scope = new DataDirScope();
        AppStore.SaveTheme(ThemeMode.Light);
        AppStore.SaveHotkey("Ctrl+Alt+T");
        var cloud = BuildPayloadInFreshProfile(() =>
        {
            SaveSampleProfile();
            AppStore.SaveTheme(ThemeMode.Dark);
        });
        var handler = new FakeErpHandler
        {
            Respond = c => c.Method == "GET" ? Cloud("t1", cloud) : Saved("should-not-save"),
        };
        var service = NewService(handler);
        var sessions = new List<(bool On, string User)>();
        service.SessionChanged += (on, user) => sessions.Add((on, user));
        var appliedResults = new List<RoamApplyResult>();
        service.Applied += r => appliedResults.Add(r);

        await service.HandleErpSessionAsync("Alice", Tok1);

        Assert.True(service.Connected);
        Assert.Equal("alice", service.Username);
        Assert.Equal(Tok1, service.AccessToken);
        Assert.Equal((true, "alice"), Assert.Single(sessions));
        Assert.Empty(appliedResults);
        Assert.Empty(handler.Calls);
        Assert.Equal(ThemeMode.Light, AppStore.LoadTheme());
        Assert.Equal("Ctrl+Alt+T", AppStore.LoadHotkey());
        Assert.Null(AppStore.LoadWindowHotkey());
        var saved = RoamStateStore.Load();
        Assert.Equal("alice", saved.Username);
        Assert.Equal(Tok1, saved.Token);
        Assert.Equal("", saved.ServerUpdatedAt);
        Assert.Equal("", saved.LastHash);
    }

    [Fact]
    public async Task LocalSavesAndNewerCloudCopyNeverSyncAutomatically()
    {
        using var scope = new DataDirScope();
        AppStore.SaveTheme(ThemeMode.Light);
        var local = RoamPayload.Build();
        RoamStateStore.Save(new RoamState
        {
            Username = "alice", Token = Tok1, ServerUpdatedAt = "t1", LastHash = RoamPayload.Hash(local),
        });
        var cloud = BuildPayloadInFreshProfile(() =>
        {
            AppStore.SaveTheme(ThemeMode.System);
            AppStore.SaveHotkey("Ctrl+Alt+K");
        });
        var handler = new FakeErpHandler
        {
            Respond = c => c.Method == "GET" ? Cloud("t2", cloud) : Saved("t9"),
        };
        var service = NewService(handler);
        var appliedResults = new List<RoamApplyResult>();
        service.Applied += r => appliedResults.Add(r);
        await service.HandleErpSessionAsync("alice", Tok1);
        Assert.Empty(handler.Calls);

        AppStore.SaveTheme(ThemeMode.Dark);
        AppStore.SaveHotkey("Ctrl+Alt+Z");
        AppStore.SaveSettings(new EditorSettings { Grid = false, Pickbox = 9 });
        AppStore.SaveLanguage(Lang.Zh);
        AppStore.SaveTranslateEnabled(false);
        AppStore.SaveTranslateSettings(new TranslateSettings("xfyun", "ja", 14));
        AppStore.SaveWindowHotkey("Ctrl+Shift+Y");
        AppStore.SaveDisabledModules(new[] { "pdf" });
        AppStore.SaveDisabledTrayTools(new[] { "calculator" });
        AppStore.SaveTraySingleClick("erp");
        AppStore.SaveTrayDoubleClick("erp");
        PlotStore.Save(new PlotState { Paper = "A4" });
        var book = new MailAccountBook { ActiveEmail = "a@x.com" };
        book.Accounts.Add(new MailAccount { Email = "a@x.com", Password = "secret", ImapHost = "imap.x.com" });
        MailAccountStore.Save(book);
        MailPreferencesStore.Save(new MailPreferences { Density = "compact", Signature = "sig" });
        MailStorageSettingsStore.Save(new MailStorageSettings { LimitMb = 512 });

        // Wait past the old debounce window; nothing may leave the PC or be overwritten from the cloud.
        await Task.Delay(2100);

        Assert.Empty(handler.Calls);
        Assert.Empty(appliedResults);
        Assert.Equal(ThemeMode.Dark, AppStore.LoadTheme());
        Assert.Equal("Ctrl+Alt+Z", AppStore.LoadHotkey());
        Assert.False(AppStore.LoadSettings().Grid);
        Assert.Equal(9, AppStore.LoadSettings().Pickbox);
        Assert.Equal("zh", Loc.Code(AppStore.LoadLanguage()));
        Assert.False(AppStore.LoadTranslateEnabled());
        Assert.Equal(new TranslateSettings("xfyun", "ja", 14), AppStore.LoadTranslateSettings());
        Assert.Equal("Ctrl+Shift+Y", AppStore.LoadWindowHotkey());
        Assert.Equal(new[] { "pdf" }, AppStore.LoadDisabledModules());
        Assert.Equal(new[] { "calculator" }, AppStore.LoadDisabledTrayTools());
        Assert.Equal("erp", AppStore.LoadTrayDoubleClick());
        Assert.Equal("erp", AppStore.LoadTraySingleClick());
        Assert.Equal("A4", PlotStore.Load().Paper);
        Assert.Equal("secret", Assert.Single(MailAccountStore.Load().Accounts).Password);
        Assert.Equal("compact", MailPreferencesStore.Load().Density);
        Assert.Equal(512, MailStorageSettingsStore.Load().LimitMb);
        Assert.Equal("t1", RoamStateStore.Load().ServerUpdatedAt);
    }

    [Fact]
    public async Task UnauthorizedRefreshesTokenAndRetries()
    {
        using var scope = new DataDirScope();
        var local = RoamPayload.Build();
        RoamStateStore.Save(new RoamState
        {
            Username = "alice", Token = Tok1, ServerUpdatedAt = "t1", LastHash = RoamPayload.Hash(local),
        });
        var handler = new FakeErpHandler
        {
            Respond = c =>
            {
                if (c.Path == "/User/Post/RefreshToken")
                    return c.Token == Tok1
                        ? Json(HttpStatusCode.OK, $"{{\"accessToken\":\"{Tok2}\",\"username\":\"alice\"}}")
                        : Json(HttpStatusCode.Unauthorized, "{}");
                if (c.Path == "/BkCad/Get/Config")
                    return c.Token == Tok2 ? Cloud("t1", local) : Json(HttpStatusCode.Unauthorized, "{}");
                return Json(HttpStatusCode.BadRequest, "{}");
            },
        };
        var service = NewService(handler);

        Assert.Equal(RoamManualResult.Ok, await service.DownloadNowAsync());
        Assert.Equal(3, handler.Calls.Count);
        Assert.Equal(Tok1, handler.Calls[0].Token);
        Assert.Equal("/User/Post/RefreshToken", handler.Calls[1].Path);
        Assert.Equal(Tok1, handler.Calls[1].Token);
        Assert.Equal("/BkCad/Get/Config", handler.Calls[2].Path);
        Assert.Equal(Tok2, handler.Calls[2].Token);
        Assert.True(service.Connected);
        Assert.Equal(Tok2, RoamStateStore.Load().Token);
    }

    [Fact]
    public async Task RejectedRefreshClearsTheSession()
    {
        using var scope = new DataDirScope();
        var local = RoamPayload.Build();
        RoamStateStore.Save(new RoamState
        {
            Username = "alice", Token = Tok1, ServerUpdatedAt = "t1", LastHash = RoamPayload.Hash(local),
        });
        var handler = new FakeErpHandler
        {
            Respond = c => c.Path == "/User/Post/RefreshToken"
                ? Json(HttpStatusCode.BadRequest, "{}")
                : Json(HttpStatusCode.Unauthorized, "{}"),
        };
        var service = NewService(handler);
        var sessions = new List<(bool On, string User)>();
        service.SessionChanged += (on, user) => sessions.Add((on, user));

        Assert.Equal(RoamManualResult.Failed, await service.DownloadNowAsync());
        Assert.False(service.Connected);
        Assert.Equal((false, "alice"), Assert.Single(sessions));
        var saved = RoamStateStore.Load();
        Assert.Equal("alice", saved.Username);
        Assert.Equal("", saved.Token);
    }

    [Fact]
    public async Task AccessTokenAndRenewReturnTheSessionToken()
    {
        using var scope = new DataDirScope();
        RoamStateStore.Save(new RoamState { Username = "alice", Token = Tok1, ServerUpdatedAt = "t1", LastHash = "H" });
        var handler = new FakeErpHandler
        {
            Respond = c => c.Path == "/User/Post/RefreshToken" && c.Token == Tok1
                ? Json(HttpStatusCode.OK, $"{{\"accessToken\":\"{Tok2}\",\"username\":\"alice\"}}")
                : Json(HttpStatusCode.Unauthorized, "{}"),
        };
        var service = NewService(handler);

        Assert.Equal(Tok1, service.AccessToken);
        Assert.Equal(Tok2, await service.RenewAccessTokenAsync(Tok1));
        Assert.Equal(Tok2, service.AccessToken);
        Assert.Equal(Tok2, RoamStateStore.Load().Token);
        Assert.Single(handler.Calls);

        // A caller still holding the rejected token gets the token another caller already renewed.
        Assert.Equal(Tok2, await service.RenewAccessTokenAsync(Tok1));
        Assert.Single(handler.Calls);
    }

    [Fact]
    public async Task AccessTokenIsNullWithoutSessionAndRenewRejectedClearsIt()
    {
        using var scope = new DataDirScope();
        var handler = new FakeErpHandler();
        var service = NewService(handler);
        Assert.Null(service.AccessToken);
        Assert.Null(await service.RenewAccessTokenAsync(Tok1));
        Assert.Empty(handler.Calls);

        RoamStateStore.Save(new RoamState { Username = "alice", Token = Tok1, ServerUpdatedAt = "t1", LastHash = "H" });
        var sessionService = NewService(handler);
        Assert.Equal(Tok1, sessionService.AccessToken);
        handler.Respond = c => Json(HttpStatusCode.BadRequest, "{}");
        Assert.Null(await sessionService.RenewAccessTokenAsync(Tok1));
        Assert.Null(sessionService.AccessToken);
        Assert.False(sessionService.Connected);
        Assert.Equal("", RoamStateStore.Load().Token);
    }

    [Fact]
    public async Task SignOutClearsOnlyTheToken()
    {
        using var scope = new DataDirScope();
        RoamStateStore.Save(new RoamState
        {
            Username = "alice", Token = Tok1, ServerUpdatedAt = "t1", LastHash = "H",
        });
        var handler = new FakeErpHandler();
        var service = NewService(handler);
        var sessions = new List<(bool On, string User)>();
        service.SessionChanged += (on, user) => sessions.Add((on, user));

        await service.HandleErpSessionClearedAsync();
        await service.HandleErpSessionClearedAsync();

        Assert.False(service.Connected);
        Assert.Equal((false, "alice"), Assert.Single(sessions));
        var saved = RoamStateStore.Load();
        Assert.Equal("alice", saved.Username);
        Assert.Equal("", saved.Token);
        Assert.Equal("t1", saved.ServerUpdatedAt);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task ManualUploadAndDownload()
    {
        using var scope = new DataDirScope();
        var handler = new FakeErpHandler();
        var service = NewService(handler);
        Assert.Equal(RoamManualResult.NotConnected, await service.UploadNowAsync());
        Assert.Equal(RoamManualResult.NotConnected, await service.DownloadNowAsync());
        Assert.Empty(handler.Calls);

        handler.Respond = c => c.Method == "GET" ? Json(HttpStatusCode.NotFound, "{}") : Saved("t1");
        await service.HandleErpSessionAsync("alice", Tok1);
        Assert.Empty(handler.Calls);
        Assert.Equal(RoamManualResult.NoCloudConfig, await service.DownloadNowAsync());

        AppStore.SaveTheme(ThemeMode.Dark);
        Assert.Equal(RoamManualResult.Ok, await service.UploadNowAsync());
        var upload = handler.Calls[^1];
        Assert.Equal("POST", upload.Method);
        Assert.Contains("\"theme\":\"dark\"", upload.Body);

        var cloud = BuildPayloadInFreshProfile(() =>
        {
            AppStore.SaveTheme(ThemeMode.Light);
            AppStore.SaveHotkey("Ctrl+Alt+M");
        });
        handler.Respond = c => Cloud("t6", cloud);
        var appliedResults = new List<RoamApplyResult>();
        service.Applied += r => appliedResults.Add(r);
        Assert.Equal(RoamManualResult.Ok, await service.DownloadNowAsync());
        Assert.Equal(ThemeMode.Light, AppStore.LoadTheme());
        Assert.Equal("Ctrl+Alt+M", AppStore.LoadHotkey());
        Assert.Single(appliedResults);
        Assert.Equal("t6", RoamStateStore.Load().ServerUpdatedAt);
    }

    [Fact]
    public async Task NonRememberedSessionLivesOnlyInMemoryAcrossRoamOperations()
    {
        using var scope = new DataDirScope();
        var handler = new FakeErpHandler();
        var service = NewService(handler);
        var sessions = new List<(bool On, string User)>();
        service.SessionChanged += (on, user) => sessions.Add((on, user));

        await service.HandleErpSessionAsync("Alice", Tok1, remember: false,
            profileJson: "{\"id\":7,\"username\":\"Alice\"}");

        Assert.True(service.Connected);
        Assert.False(service.RememberMe);
        Assert.Equal((true, "alice"), Assert.Single(sessions));
        Assert.False(File.Exists(RoamStateStore.FilePath));
        var host = service.HostSession();
        Assert.NotNull(host);
        Assert.Equal("alice", host!.Username);
        Assert.Equal(Tok1, host.AccessToken);
        Assert.False(host.Remember);
        Assert.Equal(7, JsonNode.Parse(host.ProfileJson)!["id"]!.GetValue<int>());
        Assert.False(NewService(handler).Connected);

        // Download and upload update the memory watermark only.
        var local = RoamPayload.Build();
        handler.Respond = c => c.Method == "GET" ? Cloud("t1", local) : Saved("t1");
        Assert.Equal(RoamManualResult.Ok, await service.DownloadNowAsync());
        Assert.Equal(RoamManualResult.Ok, await service.UploadNowAsync());
        Assert.False(File.Exists(RoamStateStore.FilePath));
        Assert.Equal("", RoamStateStore.Load().ServerUpdatedAt);

        // Renewing keeps the refreshed token in memory only.
        handler.Respond = c => c.Path == "/User/Post/RefreshToken"
            ? Json(HttpStatusCode.OK, $"{{\"accessToken\":\"{Tok2}\",\"username\":\"alice\"}}")
            : Json(HttpStatusCode.BadRequest, "{}");
        Assert.Equal(Tok2, await service.RenewAccessTokenAsync(Tok1));
        Assert.Equal(Tok2, service.AccessToken);
        Assert.Equal(Tok2, service.HostSession()!.AccessToken);
        Assert.False(File.Exists(RoamStateStore.FilePath));
        Assert.False(NewService(handler).Connected);

        // Expiry ends the session without leaving anything on disk.
        handler.Respond = _ => Json(HttpStatusCode.BadRequest, "{}");
        Assert.Null(await service.RenewAccessTokenAsync(Tok2));
        Assert.False(service.Connected);
        Assert.Null(service.HostSession());
        Assert.False(File.Exists(RoamStateStore.FilePath));
        Assert.Equal((false, "alice"), sessions[^1]);
    }

    [Fact]
    public async Task SigningInWithoutRememberRemovesAStaleRememberedSession()
    {
        using var scope = new DataDirScope();
        RoamStateStore.Save(new RoamState
        {
            Username = "alice", Token = Tok1, ServerUpdatedAt = "t1", LastHash = "H",
        });
        var handler = new FakeErpHandler();
        var service = NewService(handler);
        Assert.True(service.Connected);
        Assert.True(service.RememberMe);
        Assert.True(File.Exists(RoamStateStore.FilePath));

        await service.HandleErpSessionAsync("alice", Tok2, remember: false);

        Assert.True(service.Connected);
        Assert.False(service.RememberMe);
        Assert.Equal(Tok2, service.AccessToken);
        Assert.False(File.Exists(RoamStateStore.FilePath));
        Assert.False(NewService(handler).Connected);

        await service.HandleErpSessionClearedAsync();
        Assert.False(service.Connected);
        Assert.Null(service.HostSession());
        Assert.False(File.Exists(RoamStateStore.FilePath));
    }

    [Fact]
    public async Task RememberedSessionStillPersistsAcrossRestart()
    {
        using var scope = new DataDirScope();
        var handler = new FakeErpHandler();
        var service = NewService(handler);

        await service.HandleErpSessionAsync("alice", Tok1, remember: true, profileJson: "{\"id\":7}");

        Assert.True(File.Exists(RoamStateStore.FilePath));
        var restarted = NewService(handler);
        Assert.True(restarted.Connected);
        Assert.True(restarted.RememberMe);
        Assert.Equal("alice", restarted.Username);
        Assert.Equal(Tok1, restarted.AccessToken);
    }

    [Fact]
    public async Task SigningOutRevokesTheTokenAtTheServerAndClearsThisPc()
    {
        using var scope = new DataDirScope();
        var handler = new FakeErpHandler
        {
            Respond = c => c.Path == "/User/Post/Logout" ? Json(HttpStatusCode.OK, "{\"ok\":true}") : Json(HttpStatusCode.NotFound, "{}"),
        };
        var service = NewService(handler);
        var sessions = new List<(bool On, string User)>();
        service.SessionChanged += (on, user) => sessions.Add((on, user));
        await service.HandleErpSessionAsync("alice", Tok1, remember: true, profileJson: "{\"id\":7}");
        sessions.Clear();

        await service.SignOutAsync();

        var call = Assert.Single(handler.Calls);
        Assert.Equal("POST", call.Method);
        Assert.Equal("/User/Post/Logout", call.Path);
        Assert.Equal(Tok1, call.Token);
        Assert.False(service.Connected);
        Assert.Equal("", service.Username);
        Assert.False(service.RememberMe);
        Assert.False(File.Exists(RoamStateStore.FilePath));
        Assert.Equal((false, "alice"), Assert.Single(sessions));
        // The next launch starts signed out.
        Assert.False(NewService(handler).Connected);
    }

    [Fact]
    public async Task SigningOutClearsThisPcEvenWhenTheServerCannotBeReached()
    {
        using var scope = new DataDirScope();
        var handler = new FakeErpHandler
        {
            Respond = _ => throw new HttpRequestException("offline"),
        };
        var service = NewService(handler);
        await service.HandleErpSessionAsync("alice", Tok1, remember: true);

        await service.SignOutAsync();

        Assert.False(service.Connected);
        Assert.False(service.RememberMe);
        Assert.False(File.Exists(RoamStateStore.FilePath));
    }
}
