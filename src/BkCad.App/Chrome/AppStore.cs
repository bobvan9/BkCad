// Ported from reference/everything/src/cad/src/app.js, the SETTINGS_KEY,
// THEME_KEY and DOCK_KEY records (AGPL-3.0-only), kept as small files under
// the app data directory. BkCad_DATA overrides the directory (used by the
// smoke harness so it never touches the real profile).

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BkCad.App.Erp;
using BkCad.App.Translate;
using BkCad.Editor;

namespace BkCad.App.Chrome;

/// <summary>The dock state of the reference's DOCK_KEY record.</summary>
public sealed class DockState
{
    public List<string> Open = new();
    public string? Active;
    public int Width;
}

internal enum StartupWindowMode
{
    Percent,
    Maximized,
    MinimizedToTray,
}

internal sealed record StartupWindowSettings(StartupWindowMode Mode, double WidthPercent, double HeightPercent)
{
    public const double DefaultWidthPercent = 75;
    public const double DefaultHeightPercent = 87.5;
    public const double MinPercent = 10;
    public const double MaxPercent = 100;

    public static StartupWindowSettings Default => new(StartupWindowMode.Percent, DefaultWidthPercent, DefaultHeightPercent);

    public StartupWindowSettings Normalized() => new(
        Enum.IsDefined(Mode) ? Mode : StartupWindowMode.Percent,
        NormalizePercent(WidthPercent, DefaultWidthPercent),
        NormalizePercent(HeightPercent, DefaultHeightPercent));

    private static double NormalizePercent(double value, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, MinPercent, MaxPercent) : fallback;
}

internal static class AppStore
{
    public static string Dir =>
        Environment.GetEnvironmentVariable("BKCad_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BkCad");

    public static EditorSettings LoadSettings()
    {
        var s = new EditorSettings();
        if (!TryReadText("settings.json", out var text)) return s;
        try
        {
            if (JsonNode.Parse(text) is JsonObject saved) SettingsJson.Apply(saved, s);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            AppLog.Warn("AppStore: settings.json is damaged; defaults used.", ex);
        }
        return s;
    }

    /// <summary>Saves the settings; returns false (already logged) when the profile folder could not be written.</summary>
    public static bool SaveSettings(EditorSettings s)
    {
        var saved = Write("settings.json", SettingsJson.ToJson(s).ToJsonString());
        return saved;
    }

    public static ThemeMode LoadTheme()
    {
        if (!TryReadText("theme.txt", out var text)) return ThemeMode.System;
        return text.Trim() switch
        {
            "light" => ThemeMode.Light,
            "dark" => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
    }

    public static bool SaveTheme(ThemeMode mode)
    {
        var saved = Write("theme.txt", mode switch
        {
            ThemeMode.Light => "light",
            ThemeMode.Dark => "dark",
            _ => "system",
        });
        return saved;
    }

    public static Lang LoadLanguage()
    {
        // Follow the system UI language until the user picks one.
        if (!TryReadText("lang.txt", out var text))
            return System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh"
                ? Lang.Zh
                : Lang.En;
        return Loc.FromCode(text.Trim());
    }

    public static bool SaveLanguage(Lang lang)
    {
        var saved = Write("lang.txt", Loc.Code(lang));
        return saved;
    }

    public static string? LoadHotkey() => TryReadText("hotkey.txt", out var text) ? text.Trim() : null;

    public static bool SaveHotkey(string gesture)
    {
        var saved = Write("hotkey.txt", gesture);
        return saved;
    }

    public static string? LoadScreenshotHotkey() =>
        TryReadText("screenshot-hotkey.txt", out var text) ? text.Trim() : null;

    public static bool SaveScreenshotHotkey(string gesture)
    {
        var saved = Write("screenshot-hotkey.txt", gesture);
        return saved;
    }

    public static bool LoadTranslateEnabled() =>
        !TryReadText("translate.txt", out var text) ||
        !string.Equals(text.Trim(), "off", StringComparison.OrdinalIgnoreCase);

    public static bool SaveTranslateEnabled(bool enabled)
    {
        var saved = Write("translate.txt", enabled ? "on" : "off");
        return saved;
    }

    public static string? LoadWindowHotkey() =>
        TryReadText("translate-hotkey.txt", out var text) ? text.Trim() : null;

    public static bool HasSavedTranslateServiceSetting() =>
        File.Exists(Path.Combine(Dir, "translate-service.txt"));

    public static bool LoadTranslateServiceEnabled() =>
        !TryReadText("translate-service.txt", out var text) ||
        !string.Equals(text.Trim(), "off", StringComparison.OrdinalIgnoreCase);

    public static bool SaveTranslateServiceEnabled(bool enabled)
    {
        var saved = Write("translate-service.txt", enabled ? "on" : "off");
        return saved;
    }

    public static bool SaveWindowHotkey(string gesture)
    {
        var saved = Write("translate-hotkey.txt", gesture);
        return saved;
    }

    public static TranslateSettings LoadTranslateSettings()
    {
        var s = TranslateSettings.Default;
        if (!TryReadText("translate-settings.json", out var text)) return s;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject saved) return s;
            var engine = saved["engine"] is JsonValue ev && ev.TryGetValue<string>(out var engineText)
                ? engineText
                : s.Engine;
            var target = saved["target"] is JsonValue tv && tv.TryGetValue<string>(out var targetText)
                ? targetText
                : s.Target;
            var fontPt = s.MinFontPt;
            if (saved["minFontPt"] is JsonValue fv)
            {
                if (fv.TryGetValue<int>(out var i)) fontPt = i;
                else if (fv.TryGetValue<double>(out var d) && double.IsFinite(d))
                    fontPt = (int)Math.Round(Math.Clamp(d, int.MinValue, int.MaxValue));
            }
            return new TranslateSettings(engine, target, fontPt).Normalized();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            AppLog.Warn("AppStore: translate-settings.json is damaged; defaults used.", ex);
            return s;
        }
    }

    public static bool SaveTranslateSettings(TranslateSettings settings)
    {
        var normalized = settings.Normalized();
        var json = new JsonObject
        {
            ["engine"] = normalized.Engine,
            ["target"] = normalized.Target,
            ["minFontPt"] = normalized.MinFontPt,
        };
        var saved = Write("translate-settings.json", json.ToJsonString());
        return saved;
    }

    /// <summary>The ERP theme mirror settings; missing or damaged falls back to the defaults.</summary>
    public static ErpThemeSettings LoadErpTheme()
    {
        var fallback = ErpThemeSettings.Default;
        if (!TryReadText("erp-theme.json", out var text)) return fallback;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject saved) return fallback;
            var follow = saved["followAppTheme"] is JsonValue f && f.TryGetValue<bool>(out var b)
                ? b
                : fallback.FollowAppTheme;
            var light = ReadErpTheme(saved["lightTheme"]) ?? fallback.LightTheme;
            var dark = ReadErpTheme(saved["darkTheme"]) ?? fallback.DarkTheme;
            return new ErpThemeSettings(follow, light, dark).Normalized();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            AppLog.Warn("AppStore: erp-theme.json is damaged; defaults used.", ex);
            return fallback;
        }
    }

    public static bool SaveErpTheme(ErpThemeSettings settings)
    {
        var normalized = settings.Normalized();
        var json = new JsonObject
        {
            ["followAppTheme"] = normalized.FollowAppTheme,
            ["lightTheme"] = (int)normalized.LightTheme,
            ["darkTheme"] = (int)normalized.DarkTheme,
        };
        return Write("erp-theme.json", json.ToJsonString());
    }

    private static ErpTheme? ReadErpTheme(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue<int>(out var number) &&
            Enum.IsDefined(typeof(ErpTheme), number))
            return (ErpTheme)number;
        return null;
    }

    /// <summary>The turned-off feature modules (empty when every module is on).</summary>
    public static List<string> LoadDisabledModules()
    {
        var keys = new List<string>();
        // Missing or damaged: every module is on.
        if (!TryReadText("modules.json", out var text)) return keys;
        try
        {
            if (JsonNode.Parse(text) is JsonArray arr)
                foreach (var n in arr)
                    if (n is JsonValue v && v.TryGetValue<string>(out var key) && key != null) keys.Add(key);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            AppLog.Warn("AppStore: modules.json is damaged; every module is on.", ex);
        }
        return keys;
    }

    public static bool SaveDisabledModules(IEnumerable<string> keys)
    {
        var arr = new JsonArray();
        foreach (var key in keys) arr.Add(key);
        var saved = Write("modules.json", arr.ToJsonString());
        return saved;
    }

    /// <summary>The turned-off tray tools (empty when every tool is shown).</summary>
    public static List<string> LoadDisabledTrayTools() => LoadStringArray("traytools.json", "AppStore: traytools.json is damaged; every tray tool stays on.");

    public static bool SaveDisabledTrayTools(IEnumerable<string> keys)
    {
        var arr = new JsonArray();
        foreach (var key in keys) arr.Add(key);
        var saved = Write("traytools.json", arr.ToJsonString());
        return saved;
    }

    /// <summary>The window or workspace that opens on a tray-icon single click, or null for the default.</summary>
    public static string? LoadTraySingleClick()
    {
        if (!TryReadText("tray-single-click.txt", out var text)) return null;
        var key = text.Trim().ToLowerInvariant();
        return key.Length == 0 ? null : key;
    }

    public static bool SaveTraySingleClick(string? key) =>
        Write("tray-single-click.txt", (key ?? "").Trim().ToLowerInvariant());

    /// <summary>The workspace that opens on a tray-icon double-click, or null for the default.</summary>
    public static string? LoadTrayDoubleClick()
    {
        if (!TryReadText("tray-double-click.txt", out var text)) return null;
        var key = text.Trim().ToLowerInvariant();
        return key.Length == 0 ? null : key;
    }

    public static bool SaveTrayDoubleClick(string? key) =>
        Write("tray-double-click.txt", (key ?? "").Trim().ToLowerInvariant());

    /// <summary>The main-window startup size; missing or damaged falls back to the default proportions.</summary>
    public static StartupWindowSettings LoadStartupWindow()
    {
        var fallback = StartupWindowSettings.Default;
        if (!TryReadText("startup-window.json", out var text)) return fallback;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject saved) return fallback;
            var mode = fallback.Mode;
            if (saved["mode"] is JsonValue mv && mv.TryGetValue<string>(out var modeText))
            {
                mode = modeText switch
                {
                    "percent" => StartupWindowMode.Percent,
                    "maximized" => StartupWindowMode.Maximized,
                    "minimizedToTray" => StartupWindowMode.MinimizedToTray,
                    _ => mode,
                };
            }
            var width = ReadFiniteDouble(saved["widthPercent"]) ?? fallback.WidthPercent;
            var height = ReadFiniteDouble(saved["heightPercent"]) ?? fallback.HeightPercent;
            return new StartupWindowSettings(mode, width, height).Normalized();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            AppLog.Warn("AppStore: startup-window.json is damaged; defaults used.", ex);
            return fallback;
        }
    }

    public static bool SaveStartupWindow(StartupWindowSettings settings)
    {
        var normalized = settings.Normalized();
        var json = new JsonObject
        {
            ["mode"] = normalized.Mode switch
            {
                StartupWindowMode.Maximized => "maximized",
                StartupWindowMode.MinimizedToTray => "minimizedToTray",
                _ => "percent",
            },
            ["widthPercent"] = normalized.WidthPercent,
            ["heightPercent"] = normalized.HeightPercent,
        };
        return Write("startup-window.json", json.ToJsonString());
    }

    private static double? ReadFiniteDouble(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.TryGetValue<double>(out var number) && double.IsFinite(number)) return number;
        if (value.TryGetValue<int>(out var integer)) return integer;
        return null;
    }

    private static List<string> LoadStringArray(string name, string damagedMessage)
    {
        var keys = new List<string>();
        // Missing or damaged: the defaults apply.
        if (!TryReadText(name, out var text)) return keys;
        try
        {
            if (JsonNode.Parse(text) is JsonArray arr)
                foreach (var n in arr)
                    if (n is JsonValue v && v.TryGetValue<string>(out var key) && key != null) keys.Add(key);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            AppLog.Warn(damagedMessage, ex);
        }
        return keys;
    }

    public static DockState LoadDock()
    {
        var s = new DockState();
        // Missing or damaged: defaults.
        if (!TryReadText("dock.json", out var text)) return s;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject saved) return s;
            if (saved["open"] is JsonArray arr)
                foreach (var n in arr)
                    if (n is JsonValue v && v.TryGetValue<string>(out var id) && id != null) s.Open.Add(id);
            if (saved["active"] is JsonValue av && av.TryGetValue<string>(out var active)) s.Active = active;
            if (saved["width"] is JsonValue wv && wv.TryGetValue<double>(out var w) && double.IsFinite(w))
                s.Width = (int)Math.Round(w);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            AppLog.Warn("AppStore: dock.json is damaged; defaults used.", ex);
        }
        return s;
    }

    public static bool SaveDock(DockState s)
    {
        var o = new JsonObject();
        var arr = new JsonArray();
        foreach (var id in s.Open) arr.Add(id);
        o["open"] = arr;
        o["active"] = s.Active;
        o["width"] = s.Width;
        return Write("dock.json", o.ToJsonString());
    }

    public const int DefaultIdleTabMinutes = 30;
    public const int MaxIdleTabMinutes = 7 * 24 * 60;

    /// <summary>The default PDF save folder when the user has not picked one: the Desktop.</summary>
    public static string DefaultPdfSaveDirectory
    {
        get
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!string.IsNullOrWhiteSpace(desktop)) return desktop;
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(profile)) return Path.Combine(profile, "Desktop");
            return Dir;
        }
    }

    /// <summary>Expands and resolves a PDF save folder; empty means the default Desktop folder.</summary>
    public static bool TryNormalizePdfSaveDirectory(string? folder, out string normalized)
    {
        normalized = "";
        var trimmed = (folder ?? "").Trim();
        if (trimmed.Length == 0)
        {
            normalized = DefaultPdfSaveDirectory;
            return true;
        }
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(trimmed);
            if (!Path.IsPathFullyQualified(expanded))
            {
                AppLog.Warn($"AppStore: PDF save folder '{trimmed}' is not a full path.");
                return false;
            }
            normalized = Path.GetFullPath(expanded);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            AppLog.Warn($"AppStore: PDF save folder '{trimmed}' is not valid.", ex);
            return false;
        }
    }

    public static string LoadPdfSaveDirectory()
    {
        if (!TryReadText("pdf-save-dir.txt", out var text)) return DefaultPdfSaveDirectory;
        if (TryNormalizePdfSaveDirectory(text, out var directory)) return directory;
        AppLog.Warn("AppStore: pdf-save-dir.txt is not valid; the Desktop is used.");
        return DefaultPdfSaveDirectory;
    }

    public static bool SavePdfSaveDirectory(string? folder)
    {
        if (!TryNormalizePdfSaveDirectory(folder, out var normalized)) return false;
        return Write("pdf-save-dir.txt", normalized);
    }

    public static int NormalizeIdleTabMinutes(int minutes) =>
        minutes <= 0 ? 0 : Math.Min(minutes, MaxIdleTabMinutes);

    public static int LoadIdleTabMinutes(ModuleKind module)
    {
        if (!TryReadText("idle-tabs.json", out var text)) return DefaultIdleTabMinutes;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject saved) return DefaultIdleTabMinutes;
            return ReadIdleTabMinutes(saved[IdleTabKey(module)]) ?? DefaultIdleTabMinutes;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            AppLog.Warn("AppStore: idle-tabs.json is damaged; defaults used.", ex);
            return DefaultIdleTabMinutes;
        }
    }

    public static bool SaveIdleTabMinutes(IReadOnlyDictionary<ModuleKind, int> minutes)
    {
        var saved = new JsonObject();
        foreach (var module in new[] { ModuleKind.TwoD, ModuleKind.Pdf, ModuleKind.Pic, ModuleKind.ThreeD })
            if (minutes.TryGetValue(module, out var value))
                saved[IdleTabKey(module)] = NormalizeIdleTabMinutes(value);
        return Write("idle-tabs.json", saved.ToJsonString());
    }

    public static Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>> LoadModuleShortcuts()
    {
        if (!TryReadText("shortcuts.json", out var text)) return ModuleShortcuts.CreateDefaults();
        try
        {
            if (JsonNode.Parse(text) is JsonObject saved) return ModuleShortcuts.ParsePayload(saved);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            AppLog.Warn("AppStore: shortcuts.json is damaged; defaults used.", ex);
        }
        return ModuleShortcuts.CreateDefaults();
    }

    public static bool SaveModuleShortcuts(
        IReadOnlyDictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>> shortcuts)
    {
        var saved = new JsonObject();
        foreach (var module in ModuleShortcuts.ConfigurableModules)
        {
            shortcuts.TryGetValue(module, out var source);
            var normalized = ModuleShortcuts.Normalize(module, source);
            var group = new JsonObject();
            foreach (var action in ModuleShortcuts.ActionsFor(module))
                group[ModuleShortcuts.ActionKey(action)] = normalized[action].Format();
            saved[ModuleShortcuts.ModuleKey(module)] = group;
        }
        return Write("shortcuts.json", saved.ToJsonString());
    }

    private static string IdleTabKey(ModuleKind module) => module switch
    {
        ModuleKind.TwoD => "2d",
        ModuleKind.Pdf => "pdf",
        ModuleKind.Pic => "pic",
        ModuleKind.ThreeD => "3d",
        _ => module.ToString(),
    };

    private static int? ReadIdleTabMinutes(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.TryGetValue<int>(out var minutes)) return NormalizeIdleTabMinutes(minutes);
        if (value.TryGetValue<double>(out var number) && double.IsFinite(number))
            return NormalizeIdleTabMinutes((int)Math.Round(Math.Clamp(number, 0, MaxIdleTabMinutes)));
        return null;
    }

    private static bool TryReadText(string name, out string text)
    {
        text = "";
        try
        {
            text = File.ReadAllText(Path.Combine(Dir, name));
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"AppStore: could not read {name}; defaults used.", ex);
            return false;
        }
    }

    private static bool Write(string name, string text)
    {
        var temp = Path.Combine(Dir, name + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(temp, text, Encoding.UTF8);
            File.Move(temp, Path.Combine(Dir, name), overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error($"AppStore: could not save {name}.", ex);
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"AppStore: temporary file for {name} could not be removed.", cleanup);
            }
            return false;
        }
    }
}
