// Design tokens ported from reference/everything/src/cad/src/styles/tokens.css
// (AGPL-3.0-only). The app follows the OS theme until the user picks one.

using Microsoft.Win32;

namespace BkCad.App.Chrome;

public enum ThemeMode
{
    System,
    Light,
    Dark,
}

public sealed class UiTheme
{
    public bool IsDark;
    public Color BgApp;
    public Color BgChrome;
    public Color BgPanel;
    public Color BgInput;
    public Color BgHover;
    public Color BgActive;
    public Color BgPressed;
    public Color BgElev;
    public Color BgCanvas;
    public Color Border;
    public Color BorderStrong;
    public Color Fg;
    public Color FgMuted;
    public Color FgFaint;
    public Color Accent;
    public Color AccentStrong;
    public Color AccentFg;
    public Color AccentText;
    public Color AccentSoft;
    public Color Danger;
    public Color Warning;
    public Color Success;
    public Color Focus;
    public Color Scrim;
    public Color TooltipBg;
    public Color TooltipFg;
    public Color CmdBg;

    public static Color Hex(string hex, int alpha = 255)
    {
        var v = Convert.ToInt32(hex.TrimStart('#'), 16);
        return Color.FromArgb(alpha, (v >> 16) & 0xff, (v >> 8) & 0xff, v & 0xff);
    }

    internal UiTheme ShallowCopy() => (UiTheme)MemberwiseClone();

    public static readonly UiTheme Light = new()
    {
        IsDark = false,
        BgApp = Hex("#eef0f3"),
        BgChrome = Hex("#f8f9fa"),
        BgPanel = Hex("#ffffff"),
        BgInput = Hex("#ffffff"),
        BgHover = Hex("#e6e9ee"),
        BgActive = Hex("#dbe3f0"),
        BgPressed = Hex("#d4dbe6"),
        BgElev = Hex("#ffffff"),
        BgCanvas = Hex("#ffffff"),
        Border = Hex("#d5dae1"),
        BorderStrong = Hex("#8a929e"),
        Fg = Hex("#1c222b"),
        FgMuted = Hex("#5b6574"),
        FgFaint = Hex("#646d7b"),
        Accent = Hex("#1f6feb"),
        AccentStrong = Hex("#1f6feb"),
        AccentFg = Hex("#ffffff"),
        AccentText = Hex("#1659c7"),
        AccentSoft = Color.FromArgb(31, 31, 111, 235),
        Danger = Hex("#c93636"),
        Warning = Hex("#b26b00"),
        Success = Hex("#1e7f45"),
        Focus = Hex("#1f6feb"),
        Scrim = Color.FromArgb(92, 20, 24, 31),
        TooltipBg = Hex("#1f2530"),
        TooltipFg = Hex("#f2f4f7"),
        CmdBg = Color.FromArgb(240, 255, 255, 255),
    };

    public static readonly UiTheme DarkTheme = new()
    {
        IsDark = true,
        BgApp = Hex("#1a1e25"),
        BgChrome = Hex("#242a33"),
        BgPanel = Hex("#20252d"),
        BgInput = Hex("#191d23"),
        BgHover = Hex("#2e3540"),
        BgActive = Hex("#2d3b52"),
        BgPressed = Hex("#36445c"),
        BgElev = Hex("#272d37"),
        BgCanvas = Hex("#1f242c"),
        Border = Hex("#353d49"),
        BorderStrong = Hex("#6b7584"),
        Fg = Hex("#e5e9ef"),
        FgMuted = Hex("#a1aab8"),
        FgFaint = Hex("#8f99a8"),
        Accent = Hex("#4d8dff"),
        AccentStrong = Hex("#2f6bd8"),
        AccentFg = Hex("#ffffff"),
        AccentText = Hex("#7aa9ff"),
        AccentSoft = Color.FromArgb(41, 77, 141, 255),
        Danger = Hex("#ff6b6b"),
        Warning = Hex("#f0a740"),
        Success = Hex("#4cc382"),
        Focus = Hex("#6aa1ff"),
        Scrim = Color.FromArgb(128, 0, 0, 0),
        TooltipBg = Hex("#e8ecf2"),
        TooltipFg = Hex("#161a20"),
        CmdBg = Color.FromArgb(242, 36, 42, 51),
    };
}

public static class ThemeManager
{
    public static ThemeMode Mode { get; private set; } = ThemeMode.System;
    public static UiTheme Active { get; private set; } = Resolve();

    public static event Action? Changed;

    /// <summary>System palette follows the Windows "app mode" setting.</summary>
    public static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v) return v == 0;
        }
        catch (Exception ex)
        {
            AppLog.Warn("System theme preference could not be read; light theme used.", ex);
        }
        return false;
    }

    private static UiTheme Resolve() =>
        Mode switch
        {
            ThemeMode.Light => UiTheme.Light,
            ThemeMode.Dark => UiTheme.DarkTheme,
            _ => SystemPrefersDark() ? UiTheme.DarkTheme : UiTheme.Light,
        };

    public static void Set(ThemeMode mode)
    {
        Mode = mode;
        var next = Resolve();
        if (ReferenceEquals(next, Active)) return;
        Active = next;
        Changed?.Invoke();
    }

    public static void Reload()
    {
        var next = Resolve();
        if (ReferenceEquals(next, Active)) return;
        Active = next;
        Changed?.Invoke();
    }
}
