// The roaming payload: every user configuration item from the local BkCad
// profile (editor settings, theme, UI language, screenshot hotkey, translate
// hotkey/switch, translate defaults and window hotkey, plot defaults, mail
// accounts with passwords, mail preferences including the attachment folder,
// mail storage folder/limits, the feature-module switches, the tray-tool
// switches, the tray single-click and double-click targets and the module
// shortcuts). Webview profiles, window sessions, recovery files, pending
// folder requests and the update cache stay on the PC.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BkCad.App.Chrome;
using BkCad.App.Mail;
using BkCad.App.Translate;
using BkCad.Editor;

namespace BkCad.App.Roam;

internal sealed class RoamApplyResult
{
    public bool Settings;
    public bool Theme;
    public bool Language;
    public bool Hotkey;
    public bool ScreenshotHotkey;
    public bool Translate;
    public bool TranslateSettings;
    public bool WindowHotkey;
    public bool Plot;
    public bool Mail;
    public bool Modules;
    public bool TrayTools;
    public bool TraySingleClick;
    public bool TrayDoubleClick;
    public bool ModuleShortcuts;

    /// <summary>At least one group could not be written; the caller must not advance its cloud watermark.</summary>
    public bool Failed;

    public bool Any => Settings || Theme || Language || Hotkey || ScreenshotHotkey || Translate || TranslateSettings || WindowHotkey || Plot || Mail || Modules || TrayTools || TraySingleClick || TrayDoubleClick || ModuleShortcuts;
}

internal static class RoamPayload
{
    public const int Schema = 1;

    /// <summary>The current PC's roamable configuration as a JSON object (fixed key order for hashing).</summary>
    public static JsonObject Build()
    {
        var translate = AppStore.LoadTranslateSettings().Normalized();
        return new JsonObject
        {
            ["schema"] = Schema,
            ["settings"] = SettingsJson.ToJson(AppStore.LoadSettings()),
            ["theme"] = AppStore.LoadTheme() switch
            {
                ThemeMode.Light => "light",
                ThemeMode.Dark => "dark",
                _ => "system",
            },
            ["lang"] = Loc.Code(AppStore.LoadLanguage()),
            ["hotkey"] = NormalizeHotkey(AppStore.LoadHotkey()),
            ["screenshotHotkey"] = NormalizeHotkey(AppStore.LoadScreenshotHotkey()),
            ["translate"] = AppStore.LoadTranslateEnabled(),
            ["plot"] = ReadPlot(),
            ["mail"] = BuildMail(),
            ["modules"] = BuildModules(),
            ["trayTools"] = BuildTrayTools(),
            ["traySingleClick"] = TraySingleClick.NormalizeKey(AppStore.LoadTraySingleClick()),
            ["trayDoubleClick"] = TrayDoubleClick.NormalizeKey(AppStore.LoadTrayDoubleClick()),
            ["translateSettings"] = new JsonObject
            {
                ["engine"] = translate.Engine,
                ["target"] = translate.Target,
                ["minFontPt"] = translate.MinFontPt,
            },
            ["translateHotkey"] = NormalizeHotkey(AppStore.LoadWindowHotkey()),
            ["shortcuts"] = BuildModuleShortcuts(),
        };
    }

    /// <summary>Stable SHA-256 (upper-case hex) of the payload's canonical JSON text.</summary>
    public static string Hash(JsonNode payload) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload.ToJsonString())));

    /// <summary>Writes the payload into the local profile; returns which groups changed.</summary>
    public static RoamApplyResult Apply(JsonObject payload)
    {
        var result = new RoamApplyResult();
        if (payload["schema"] is JsonValue sv && sv.TryGetValue<int>(out var schema) && schema > Schema)
            return result;
        var failed = false;

        if (payload["settings"] is JsonObject settings)
        {
            var s = new EditorSettings();
            SettingsJson.Apply(settings, s);
            result.Settings = AppStore.SaveSettings(s);
            if (!result.Settings) failed = true;
        }

        if (ReadString(payload, "theme") is { } theme && theme is "light" or "dark" or "system")
        {
            result.Theme = AppStore.SaveTheme(theme switch
            {
                "light" => ThemeMode.Light,
                "dark" => ThemeMode.Dark,
                _ => ThemeMode.System,
            });
            if (!result.Theme) failed = true;
        }

        if (ReadString(payload, "lang") is { } lang && lang is "zh" or "en")
        {
            result.Language = AppStore.SaveLanguage(lang == "zh" ? Lang.Zh : Lang.En);
            if (!result.Language) failed = true;
        }

        if (payload.ContainsKey("hotkey"))
        {
            var hotkey = ReadString(payload, "hotkey");
            if (!string.IsNullOrEmpty(hotkey) && HotkeyGesture.TryParse(hotkey, out var gesture))
                result.Hotkey = AppStore.SaveHotkey(gesture.Format());
            else
                result.Hotkey = Delete("hotkey.txt");
            if (!result.Hotkey) failed = true;
        }

        if (payload.ContainsKey("screenshotHotkey"))
        {
            var hotkey = ReadString(payload, "screenshotHotkey");
            if (!string.IsNullOrEmpty(hotkey) && HotkeyGesture.TryParse(hotkey, out var gesture))
                result.ScreenshotHotkey = AppStore.SaveScreenshotHotkey(gesture.Format());
            else
                result.ScreenshotHotkey = Delete("screenshot-hotkey.txt");
            if (!result.ScreenshotHotkey) failed = true;
        }

        if (payload["translate"] is JsonValue tv && tv.TryGetValue<bool>(out var translate))
        {
            result.Translate = AppStore.SaveTranslateEnabled(translate);
            if (!result.Translate) failed = true;
        }

        if (payload["translateSettings"] is JsonObject translateSettings)
        {
            var fallback = TranslateSettings.Default;
            var target = ReadString(translateSettings, "target");
            var next = new TranslateSettings(
                ReadString(translateSettings, "engine") ?? fallback.Engine,
                string.IsNullOrWhiteSpace(target) ? fallback.Target : target,
                ReadInt(translateSettings, "minFontPt", fallback.MinFontPt)).Normalized();
            result.TranslateSettings = AppStore.SaveTranslateSettings(next);
            if (!result.TranslateSettings) failed = true;
        }

        if (payload.ContainsKey("translateHotkey"))
        {
            var hotkey = ReadString(payload, "translateHotkey");
            if (!string.IsNullOrEmpty(hotkey) && HotkeyGesture.TryParse(hotkey, out var gesture))
                result.WindowHotkey = AppStore.SaveWindowHotkey(gesture.Format());
            else
                result.WindowHotkey = Delete("translate-hotkey.txt");
            if (!result.WindowHotkey) failed = true;
        }

        if (payload.ContainsKey("plot"))
        {
            result.Plot = payload["plot"] is JsonObject plot ? Write("plot.json", plot.ToJsonString()) : Delete("plot.json");
            if (!result.Plot) failed = true;
        }

        if (payload["mail"] is JsonObject mail)
        {
            MailAccountBook? existing = null;
            try
            {
                existing = MailAccountStore.Load();
            }
            catch (MailAccountStoreException ex)
            {
                AppLog.Error("Roam: the local mailbox account file is unreadable; cloud mail settings were not applied.", ex);
                failed = true;
            }
            if (existing != null)
            {
                var book = new MailAccountBook { ActiveEmail = ReadString(mail, "active") ?? "" };
                if (mail["accounts"] is JsonArray accounts)
                {
                    foreach (var node in accounts)
                    {
                        if (node is not JsonObject a) continue;
                        var email = ReadString(a, "email") ?? "";
                        // Older payloads have no password: keep the password already stored here for the same address.
                        var hasPassword = a.ContainsKey("password");
                        book.Accounts.Add(new MailAccount
                        {
                            Email = email,
                            Name = ReadString(a, "name") ?? "",
                            Username = ReadString(a, "username") ?? "",
                            Password = hasPassword ? ReadString(a, "password") ?? "" : existing.Find(email)?.Password ?? "",
                            ImapHost = ReadString(a, "imapHost") ?? "",
                            ImapPort = ReadInt(a, "imapPort", 993),
                            ImapSecurity = ReadString(a, "imapSecurity") ?? "ssl",
                            SmtpHost = ReadString(a, "smtpHost") ?? "",
                            SmtpPort = ReadInt(a, "smtpPort", 465),
                            SmtpSecurity = ReadString(a, "smtpSecurity") ?? "ssl",
                            Icon = ReadString(a, "icon") ?? "",
                        });
                    }
                }
                try
                {
                    MailAccountStore.Save(book);
                    result.Mail = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
                {
                    AppLog.Error("Roam: could not save the mailbox accounts.", ex);
                    failed = true;
                }
            }
        }

        if (payload["mail"] is JsonObject mailGroup && mailGroup["preferences"] is JsonObject prefs)
        {
            var localPreferences = MailPreferencesStore.Load();
            var p = new MailPreferences
            {
                Density = ReadString(prefs, "density") ?? "default",
                UndoSendSeconds = ReadInt(prefs, "undoSend", MailPreferences.DefaultUndoSendSeconds),
                TrayUnreadBadge = ReadBoolOrNull(prefs, "trayUnreadBadge") ?? localPreferences.TrayUnreadBadge,
                Signature = ReadString(prefs, "signature") ?? "",
                AttachmentFolder = prefs.ContainsKey("attachmentFolder")
                    ? ReadString(prefs, "attachmentFolder") ?? ""
                    : localPreferences.AttachmentFolder,
                RemindRecipientFirst = CloudRecipientRule(prefs,
                    "remindRecipientFirst", localPreferences.RemindRecipientFirst),
                RemindRecipientSecond = CloudRecipientRule(prefs,
                    "remindRecipientSecond", localPreferences.RemindRecipientSecond),
                RemindRecipientLater = CloudRecipientRule(prefs,
                    "remindRecipientLater", localPreferences.RemindRecipientLater),
                RemindSubjectKeywordsEnabled = CloudReminderEnabled(prefs,
                    "remindSubjectKeywordsEnabled", "remindSubjectKeywords",
                    "remindKeywordsEnabled", "remindKeywords", localPreferences.RemindSubjectKeywordsEnabled),
                RemindSubjectKeywords = CloudReminderText(prefs,
                    "remindSubjectKeywords", "remindKeywords", localPreferences.RemindSubjectKeywords),
                RemindBodyKeywordsEnabled = CloudReminderEnabled(prefs,
                    "remindBodyKeywordsEnabled", "remindBodyKeywords",
                    "remindKeywordsEnabled", "remindKeywords", localPreferences.RemindBodyKeywordsEnabled),
                RemindBodyKeywords = CloudReminderText(prefs,
                    "remindBodyKeywords", "remindKeywords", localPreferences.RemindBodyKeywords),
                RemindSenderAddressKeywordsEnabled = CloudReminderEnabled(prefs,
                    "remindSenderAddressKeywordsEnabled", "remindSenderAddressKeywords",
                    "remindSendersEnabled", "remindSenders", localPreferences.RemindSenderAddressKeywordsEnabled),
                RemindSenderAddressKeywords = CloudReminderText(prefs,
                    "remindSenderAddressKeywords", "remindSenders", localPreferences.RemindSenderAddressKeywords),
                RemindRecipientAddressKeywordsEnabled = CloudReminderEnabled(prefs,
                    "remindRecipientAddressKeywordsEnabled", "remindRecipientAddressKeywords",
                    null, null, localPreferences.RemindRecipientAddressKeywordsEnabled),
                RemindRecipientAddressKeywords = CloudReminderText(prefs,
                    "remindRecipientAddressKeywords", null, localPreferences.RemindRecipientAddressKeywords),
                RemindEndReply = CloudReminderEndReply(prefs, localPreferences),
                RemindEndRead = CloudReminderEndRead(prefs, localPreferences),
                RemindEndDeleted = ReadBoolOrNull(prefs, "remindEndDeleted")
                    ?? localPreferences.RemindEndDeleted,
                RemindReadSeconds = prefs.ContainsKey("remindReadSeconds")
                    ? ReadInt(prefs, "remindReadSeconds", MailPreferences.DefaultRemindReadSeconds)
                    : localPreferences.RemindReadSeconds,
                RemindWithinDays = prefs.ContainsKey("remindWithinDays")
                    ? ReadInt(prefs, "remindWithinDays", MailPreferences.DefaultRemindWithinDays)
                    : localPreferences.RemindWithinDays,
            };
            if (prefs["signatureFormat"] is JsonObject format)
            {
                p.SignatureFontFamily = ReadString(format, "fontFamily") ?? "";
                p.SignatureFontSize = ReadInt(format, "fontSize", 0);
                p.SignatureColor = ReadString(format, "color") ?? "";
                p.SignatureBold = format["bold"] is JsonValue boldValue &&
                                  boldValue.TryGetValue<bool>(out var bold) && bold;
                if (format["logo"] is JsonObject logo)
                {
                    p.SignatureLogoName = ReadString(logo, "name") ?? "";
                    p.SignatureLogoType = ReadString(logo, "type") ?? "";
                    p.SignatureLogoData = ReadString(logo, "data") ?? "";
                }
            }
            else
            {
                p.SignatureFontFamily = localPreferences.SignatureFontFamily;
                p.SignatureFontSize = localPreferences.SignatureFontSize;
                p.SignatureColor = localPreferences.SignatureColor;
                p.SignatureBold = localPreferences.SignatureBold;
                p.SignatureLogoName = localPreferences.SignatureLogoName;
                p.SignatureLogoType = localPreferences.SignatureLogoType;
                p.SignatureLogoData = localPreferences.SignatureLogoData;
            }
            p = p.Normalized();
            try
            {
                MailPreferencesStore.Save(p);
                result.Mail = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Error("Roam: could not save the mail preferences.", ex);
                failed = true;
            }
        }

        if (payload["mail"] is JsonObject mailStorageGroup && mailStorageGroup["storage"] is JsonObject storage)
        {
            // Size/reading limits are written at once. The folder path cannot be
            // switched from here: it has to be checked on this PC (it may live on
            // a drive that does not exist here) and confirmed by the user when it
            // differs from the folder already in use, so it is handed to the mail
            // workspace as a pending request.
            try
            {
                var local = MailStorageSettingsStore.Load();
                var next = local.Clone();
                next.LimitMb = Math.Max(0, ReadInt(storage, "limitMb", local.LimitMb));
                next.RecentCount = ReadInt(storage, "recentCount", local.RecentCount);
                next.SyncMinutes = ReadInt(storage, "syncMinutes", local.SyncMinutes);
                next = next.Normalized();
                if (!local.Normalized().SameAs(next)) MailStorageSettingsStore.Save(next);
                result.Mail = true;

                if (ReadString(storage, "folder") is { } roamedFolder &&
                    !local.KeepLocalFolder && !SameStorageFolder(local.Folder, roamedFolder))
                {
                    if (!MailRoamFolderStore.Save(new MailRoamFolderRequest { Folder = roamedFolder }))
                        failed = true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Error("Roam: could not save the mail storage settings.", ex);
                failed = true;
            }
        }

        if (payload["shortcuts"] is JsonObject shortcuts)
        {
            result.ModuleShortcuts = AppStore.SaveModuleShortcuts(ModuleShortcuts.ParsePayload(shortcuts));
            if (!result.ModuleShortcuts) failed = true;
        }

        if (payload["modules"] is JsonArray modules)
        {
            var keys = new List<string>();
            foreach (var node in modules)
                if (node is JsonValue mv && mv.TryGetValue<string>(out var key) && key != null) keys.Add(key);
            result.Modules = AppStore.SaveDisabledModules(AppModules.Normalize(keys));
            if (!result.Modules) failed = true;
        }

        if (payload["trayTools"] is JsonArray trayTools)
        {
            var keys = new List<string>();
            foreach (var node in trayTools)
                if (node is JsonValue tv2 && tv2.TryGetValue<string>(out var key) && key != null) keys.Add(key);
            result.TrayTools = AppStore.SaveDisabledTrayTools(TrayTools.Normalize(keys));
            if (!result.TrayTools) failed = true;
        }

        if (payload.ContainsKey("traySingleClick"))
        {
            var key = TraySingleClick.NormalizeKey(ReadString(payload, "traySingleClick"));
            result.TraySingleClick = AppStore.SaveTraySingleClick(key);
            if (!result.TraySingleClick) failed = true;
        }

        if (payload.ContainsKey("trayDoubleClick"))
        {
            var key = TrayDoubleClick.NormalizeKey(ReadString(payload, "trayDoubleClick"));
            result.TrayDoubleClick = AppStore.SaveTrayDoubleClick(key);
            if (!result.TrayDoubleClick) failed = true;
        }

        result.Failed = failed;
        return result;
    }

    private static bool SameStorageFolder(string? local, string? roamed)
    {
        var a = (local ?? "").Trim();
        var b = (roamed ?? "").Trim();
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        if (!MailFolderPreparation.TryLayout(new MailStorageSettings { Folder = a }, out var la)) return false;
        if (!MailFolderPreparation.TryLayout(new MailStorageSettings { Folder = b }, out var lb)) return false;
        return la.SameAs(lb);
    }

    private static JsonNode? ReadPlot()
    {
        try
        {
            var path = Path.Combine(AppStore.Dir, "plot.json");
            if (!File.Exists(path)) return null;
            return JsonNode.Parse(File.ReadAllText(path)) is JsonObject plot ? plot : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Warn("Roam: local plot settings could not be read for the cloud payload.", ex);
            return null;
        }
    }

    private static JsonArray BuildModules()
    {
        var arr = new JsonArray();
        foreach (var key in AppModules.Normalize(AppStore.LoadDisabledModules())) arr.Add(key);
        return arr;
    }

    private static JsonArray BuildTrayTools()
    {
        var arr = new JsonArray();
        foreach (var key in TrayTools.Normalize(AppStore.LoadDisabledTrayTools())) arr.Add(key);
        return arr;
    }

    private static JsonObject BuildModuleShortcuts()
    {
        var shortcuts = AppStore.LoadModuleShortcuts();
        var root = new JsonObject();
        foreach (var module in ModuleShortcuts.ConfigurableModules)
        {
            shortcuts.TryGetValue(module, out var source);
            var normalized = ModuleShortcuts.Normalize(module, source);
            var group = new JsonObject();
            foreach (var action in ModuleShortcuts.ActionsFor(module))
                group[ModuleShortcuts.ActionKey(action)] = normalized[action].Format();
            root[ModuleShortcuts.ModuleKey(module)] = group;
        }
        return root;
    }

    private static JsonObject BuildMail()
    {
        var book = MailAccountStore.Load();
        var accounts = new JsonArray();
        foreach (var account in book.Accounts)
        {
            accounts.Add(new JsonObject
            {
                ["email"] = account.Email,
                ["name"] = account.Name,
                ["username"] = account.Username,
                ["password"] = account.Password,
                ["imapHost"] = account.ImapHost,
                ["imapPort"] = account.ImapPort,
                ["imapSecurity"] = account.ImapSecurity,
                ["smtpHost"] = account.SmtpHost,
                ["smtpPort"] = account.SmtpPort,
                ["smtpSecurity"] = account.SmtpSecurity,
                ["icon"] = account.Icon,
            });
        }
        var prefs = MailPreferencesStore.Load();
        var storageSettings = MailStorageSettingsStore.Load();
        return new JsonObject
        {
            ["active"] = book.ActiveEmail,
            ["accounts"] = accounts,
            ["preferences"] = new JsonObject
            {
                ["density"] = prefs.Density,
                ["undoSend"] = prefs.UndoSendSeconds,
                ["trayUnreadBadge"] = prefs.TrayUnreadBadge,
                ["signature"] = prefs.Signature,
                ["attachmentFolder"] = prefs.AttachmentFolder,
                ["remindRecipientFirst"] = prefs.RemindRecipientFirst,
                ["remindRecipientSecond"] = prefs.RemindRecipientSecond,
                ["remindRecipientLater"] = prefs.RemindRecipientLater,
                ["remindSubjectKeywordsEnabled"] = prefs.RemindSubjectKeywordsEnabled == true,
                ["remindSubjectKeywords"] = prefs.RemindSubjectKeywords,
                ["remindBodyKeywordsEnabled"] = prefs.RemindBodyKeywordsEnabled == true,
                ["remindBodyKeywords"] = prefs.RemindBodyKeywords,
                ["remindSenderAddressKeywordsEnabled"] = prefs.RemindSenderAddressKeywordsEnabled == true,
                ["remindSenderAddressKeywords"] = prefs.RemindSenderAddressKeywords,
                ["remindRecipientAddressKeywordsEnabled"] = prefs.RemindRecipientAddressKeywordsEnabled == true,
                ["remindRecipientAddressKeywords"] = prefs.RemindRecipientAddressKeywords,
                ["remindEndReply"] = prefs.RemindEndReply,
                ["remindEndRead"] = prefs.RemindEndRead,
                ["remindEndDeleted"] = prefs.RemindEndDeleted,
                ["remindEndMode"] = prefs.RemindEndRead && !prefs.RemindEndReply ? "read" : "reply",
                ["remindReadSeconds"] = prefs.RemindReadSeconds,
                ["remindWithinDays"] = prefs.RemindWithinDays,
                ["signatureFormat"] = new JsonObject
                {
                    ["fontFamily"] = prefs.SignatureFontFamily,
                    ["fontSize"] = prefs.SignatureFontSize,
                    ["color"] = prefs.SignatureColor,
                    ["bold"] = prefs.SignatureBold,
                    ["logo"] = prefs.SignatureLogoData.Length == 0
                        ? null
                        : new JsonObject
                        {
                            ["name"] = prefs.SignatureLogoName,
                            ["type"] = prefs.SignatureLogoType,
                            ["data"] = prefs.SignatureLogoData,
                        },
                },
            },
            ["storage"] = new JsonObject
            {
                ["folder"] = storageSettings.Folder,
                ["keepLocalFolder"] = storageSettings.KeepLocalFolder,
                ["limitMb"] = storageSettings.LimitMb,
                ["recentCount"] = storageSettings.RecentCount,
                ["syncMinutes"] = storageSettings.SyncMinutes,
            },
        };
    }

    private static string? ReadString(JsonObject o, string name) =>
        o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool? ReadBoolOrNull(JsonObject o, string name) =>
        o[name] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    private static bool CloudReminderEndReply(JsonObject prefs, MailPreferences local)
    {
        if (ReadBoolOrNull(prefs, "remindEndReply") is { } reply) return reply;
        if (ReadBoolOrNull(prefs, "remindEndRead") is not null) return false;
        return ReadString(prefs, "remindEndMode") switch
        {
            "read" => false,
            "reply" => true,
            _ => local.RemindEndReply,
        };
    }

    private static bool CloudReminderEndRead(JsonObject prefs, MailPreferences local)
    {
        if (ReadBoolOrNull(prefs, "remindEndRead") is { } read) return read;
        if (ReadBoolOrNull(prefs, "remindEndReply") is not null) return false;
        return ReadString(prefs, "remindEndMode") switch
        {
            "read" => true,
            "reply" => false,
            _ => local.RemindEndRead,
        };
    }

    private static bool CloudRecipientRule(JsonObject prefs, string key, bool local) =>
        ReadBoolOrNull(prefs, key)
        ?? ReadBoolOrNull(prefs, "remindRecipient")
        ?? local;

    private static string CloudReminderText(JsonObject prefs, string key, string? legacyKey, string local)
    {
        if (prefs.ContainsKey(key)) return ReadString(prefs, key) ?? "";
        if (legacyKey != null && prefs.ContainsKey(legacyKey)) return ReadString(prefs, legacyKey) ?? "";
        return local;
    }

    private static bool? CloudReminderEnabled(JsonObject prefs, string enabledKey, string valueKey,
        string? legacyEnabledKey, string? legacyValueKey, bool? local)
    {
        if (ReadBoolOrNull(prefs, enabledKey) is { } enabled) return enabled;
        if (prefs.ContainsKey(valueKey)) return null;
        if (legacyValueKey != null && prefs.ContainsKey(legacyValueKey))
            return legacyEnabledKey == null ? null : ReadBoolOrNull(prefs, legacyEnabledKey);
        if (legacyEnabledKey != null && ReadBoolOrNull(prefs, legacyEnabledKey) is { } legacyEnabled)
            return legacyEnabled;
        return local;
    }

    private static string? NormalizeHotkey(string? text) =>
        HotkeyGesture.TryParse(text, out var gesture) ? gesture.Format() : null;

    private static int ReadInt(JsonObject o, string name, int fallback)
    {
        if (o[name] is not JsonValue v) return fallback;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<double>(out var d) && double.IsFinite(d))
            return (int)Math.Round(Math.Clamp(d, int.MinValue, int.MaxValue));
        return fallback;
    }

    private static bool Write(string name, string text)
    {
        var temp = Path.Combine(AppStore.Dir, name + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            Directory.CreateDirectory(AppStore.Dir);
            File.WriteAllText(temp, text, Encoding.UTF8);
            File.Move(temp, Path.Combine(AppStore.Dir, name), overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error($"Roam: could not write {name}.", ex);
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Roam: could not delete temporary file {temp}.", cleanup);
            }
            return false;
        }
    }

    private static bool Delete(string name)
    {
        try
        {
            var path = Path.Combine(AppStore.Dir, name);
            if (File.Exists(path)) File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error($"Roam: could not delete {name}.", ex);
            return false;
        }
    }
}
