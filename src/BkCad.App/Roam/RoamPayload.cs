// The roaming payload: the parts of the local BkCad profile that travel
// between PCs (editor settings, theme, UI language, translate hotkey/switch,
// plot defaults and mail accounts). Webview profiles, window sessions,
// recovery files, 3D local storage and the update cache stay on the PC.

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
    public bool Translate;
    public bool Plot;
    public bool Mail;

    public bool Any => Settings || Theme || Language || Hotkey || Translate || Plot || Mail;
}

internal static class RoamPayload
{
    public const int Schema = 1;

    /// <summary>The current PC's roamable configuration as a JSON object (fixed key order for hashing).</summary>
    public static JsonObject Build() => new()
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
        ["translate"] = AppStore.LoadTranslateEnabled(),
        ["plot"] = ReadPlot(),
        ["mail"] = BuildMail(),
    };

    /// <summary>Stable SHA-256 (upper-case hex) of the payload's canonical JSON text.</summary>
    public static string Hash(JsonNode payload) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload.ToJsonString())));

    /// <summary>Writes the payload into the local profile; returns which groups changed.</summary>
    public static RoamApplyResult Apply(JsonObject payload)
    {
        var result = new RoamApplyResult();
        if (payload["schema"] is JsonValue sv && sv.TryGetValue<int>(out var schema) && schema > Schema)
            return result;

        if (payload["settings"] is JsonObject settings)
        {
            var s = new EditorSettings();
            SettingsJson.Apply(settings, s);
            AppStore.SaveSettings(s);
            result.Settings = true;
        }

        if (ReadString(payload, "theme") is { } theme && theme is "light" or "dark" or "system")
        {
            AppStore.SaveTheme(theme switch
            {
                "light" => ThemeMode.Light,
                "dark" => ThemeMode.Dark,
                _ => ThemeMode.System,
            });
            result.Theme = true;
        }

        if (ReadString(payload, "lang") is { } lang && lang is "zh" or "en")
        {
            AppStore.SaveLanguage(lang == "zh" ? Lang.Zh : Lang.En);
            result.Language = true;
        }

        if (payload.ContainsKey("hotkey"))
        {
            var hotkey = ReadString(payload, "hotkey");
            if (!string.IsNullOrEmpty(hotkey) && HotkeyGesture.TryParse(hotkey, out var gesture))
                AppStore.SaveHotkey(gesture.Format());
            else
                Delete("hotkey.txt");
            result.Hotkey = true;
        }

        if (payload["translate"] is JsonValue tv && tv.TryGetValue<bool>(out var translate))
        {
            AppStore.SaveTranslateEnabled(translate);
            result.Translate = true;
        }

        if (payload.ContainsKey("plot"))
        {
            if (payload["plot"] is JsonObject plot) Write("plot.json", plot.ToJsonString());
            else Delete("plot.json");
            result.Plot = true;
        }

        if (payload["mail"] is JsonObject mail)
        {
            var book = new MailAccountBook { ActiveEmail = ReadString(mail, "active") ?? "" };
            if (mail["accounts"] is JsonArray accounts)
            {
                foreach (var node in accounts)
                {
                    if (node is not JsonObject a) continue;
                    book.Accounts.Add(new MailAccount
                    {
                        Email = ReadString(a, "email") ?? "",
                        Name = ReadString(a, "name") ?? "",
                        Username = ReadString(a, "username") ?? "",
                        Password = ReadString(a, "password") ?? "",
                        ImapHost = ReadString(a, "imapHost") ?? "",
                        ImapPort = ReadInt(a, "imapPort", 993),
                        ImapSecurity = ReadString(a, "imapSecurity") ?? "ssl",
                        SmtpHost = ReadString(a, "smtpHost") ?? "",
                        SmtpPort = ReadInt(a, "smtpPort", 465),
                        SmtpSecurity = ReadString(a, "smtpSecurity") ?? "ssl",
                    });
                }
            }
            try { MailAccountStore.Save(book); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { }
            result.Mail = true;
        }

        return result;
    }

    private static string? NormalizeHotkey(string? text) =>
        HotkeyGesture.TryParse(text, out var gesture) ? gesture.Format() : null;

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
            return null;
        }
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
            });
        }
        return new JsonObject
        {
            ["active"] = book.ActiveEmail,
            ["accounts"] = accounts,
        };
    }

    private static string? ReadString(JsonObject o, string name) =>
        o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static int ReadInt(JsonObject o, string name, int fallback)
    {
        if (o[name] is not JsonValue v) return fallback;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<double>(out var d) && double.IsFinite(d))
            return (int)Math.Round(Math.Clamp(d, int.MinValue, int.MaxValue));
        return fallback;
    }

    private static void Write(string name, string text)
    {
        try
        {
            Directory.CreateDirectory(AppStore.Dir);
            File.WriteAllText(Path.Combine(AppStore.Dir, name), text, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void Delete(string name)
    {
        try
        {
            var path = Path.Combine(AppStore.Dir, name);
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
