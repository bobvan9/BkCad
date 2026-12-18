// Ported from reference/everything/src/cad/src/app.js, the SETTINGS_KEY,
// THEME_KEY and DOCK_KEY records (AGPL-3.0-only), kept as small files under
// the app data directory. BkCad_DATA overrides the directory (used by the
// smoke harness so it never touches the real profile).

using System.Text;
using System.Text.Json.Nodes;
using BkCad.App.Roam;
using BkCad.Editor;

namespace BkCad.App.Chrome;

/// <summary>The dock state of the reference's DOCK_KEY record.</summary>
public sealed class DockState
{
    public List<string> Open = new();
    public string? Active;
    public int Width;
}

internal static class AppStore
{
    public static string Dir =>
        Environment.GetEnvironmentVariable("BKCad_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BkCad");

    public static EditorSettings LoadSettings()
    {
        var s = new EditorSettings();
        try
        {
            var path = Path.Combine(Dir, "settings.json");
            if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject saved) SettingsJson.Apply(saved, s);
        }
        catch
        {
            // Missing or damaged: defaults.
        }
        return s;
    }

    public static void SaveSettings(EditorSettings s)
    {
        Write("settings.json", SettingsJson.ToJson(s).ToJsonString());
        RoamService.Shared.NotifyLocalChanged();
    }

    public static ThemeMode LoadTheme()
    {
        try
        {
            return File.ReadAllText(Path.Combine(Dir, "theme.txt")).Trim() switch
            {
                "light" => ThemeMode.Light,
                "dark" => ThemeMode.Dark,
                _ => ThemeMode.System,
            };
        }
        catch
        {
            return ThemeMode.System;
        }
    }

    public static void SaveTheme(ThemeMode mode)
    {
        Write("theme.txt", mode switch
        {
            ThemeMode.Light => "light",
            ThemeMode.Dark => "dark",
            _ => "system",
        });
        RoamService.Shared.NotifyLocalChanged();
    }

    public static Lang LoadLanguage()
    {
        try
        {
            return Loc.FromCode(File.ReadAllText(Path.Combine(Dir, "lang.txt")).Trim());
        }
        catch
        {
            // Follow the system UI language until the user picks one.
            return System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh"
                ? Lang.Zh
                : Lang.En;
        }
    }

    public static void SaveLanguage(Lang lang)
    {
        Write("lang.txt", Loc.Code(lang));
        RoamService.Shared.NotifyLocalChanged();
    }

    public static string? LoadHotkey()
    {
        try
        {
            return File.ReadAllText(Path.Combine(Dir, "hotkey.txt")).Trim();
        }
        catch
        {
            return null;
        }
    }

    public static void SaveHotkey(string gesture)
    {
        Write("hotkey.txt", gesture);
        RoamService.Shared.NotifyLocalChanged();
    }

    public static bool LoadTranslateEnabled()
    {
        try
        {
            return !string.Equals(File.ReadAllText(Path.Combine(Dir, "translate.txt")).Trim(), "off", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    public static void SaveTranslateEnabled(bool enabled)
    {
        Write("translate.txt", enabled ? "on" : "off");
        RoamService.Shared.NotifyLocalChanged();
    }

    public static DockState LoadDock()
    {
        var s = new DockState();
        try
        {
            var path = Path.Combine(Dir, "dock.json");
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject saved) return s;
            if (saved["open"] is JsonArray arr)
                foreach (var n in arr)
                    if (n is JsonValue v && v.TryGetValue<string>(out var id) && id != null) s.Open.Add(id);
            if (saved["active"] is JsonValue av && av.TryGetValue<string>(out var active)) s.Active = active;
            if (saved["width"] is JsonValue wv && wv.TryGetValue<double>(out var w) && double.IsFinite(w))
                s.Width = (int)Math.Round(w);
        }
        catch
        {
            // Missing or damaged: defaults.
        }
        return s;
    }

    public static void SaveDock(DockState s)
    {
        var o = new JsonObject();
        var arr = new JsonArray();
        foreach (var id in s.Open) arr.Add(id);
        o["open"] = arr;
        o["active"] = s.Active;
        o["width"] = s.Width;
        Write("dock.json", o.ToJsonString());
    }

    private static void Write(string name, string text)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(Path.Combine(Dir, name), text, Encoding.UTF8);
        }
        catch
        {
            // Storage failures are ignored in the reference too.
        }
    }
}
