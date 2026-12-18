// Ported from reference/everything/src/parametric/src/platform/theme.ts (AGPL-3.0-only),
// with the design tokens of reference/everything/src/parametric/src/styles/tokens.css.
// Light, dark and system themes. The choice is resolved before first paint by the
// host; this module keeps it in sync afterwards and serves the tokens to the
// renderer as linear 0..1 RGB.

using System.Globalization;
using System.Text.RegularExpressions;
using BkCad.Core;

namespace BkCad.ThreeD.Platform;

public static class Theme
{
    private const string KEY = "parametric:theme";

    /// <summary>Whether the system prefers a dark colour scheme (the browser's prefers-color-scheme).</summary>
    public static Func<bool>? SystemPrefersDark { get; set; }

    /// <summary>Fired after a theme change is applied (the 'themechange' event of the browser edition).</summary>
    public static event Action? Changed;

    public static string Choice { get; private set; } = "system";
    public static string Resolved { get; private set; } = "light";

    public static string GetThemeChoice()
    {
        try
        {
            var v = Files.LocalStorage?.GetItem(KEY);
            return v == "light" || v == "dark" ? v : "system";
        }
        catch (Exception err)
        {
            Diagnostics.Report("3D theme: stored theme choice could not be read", err);
            return "system";
        }
    }

    public static string ResolvedTheme(string? choice = null)
    {
        choice ??= GetThemeChoice();
        return choice == "dark" || (choice == "system" && SystemPrefersDark?.Invoke() == true) ? "dark" : "light";
    }

    // Browser toolbar colours, which otherwise follow the system theme, not the choice.
    private static readonly (string Light, string Dark) Toolbar = ("#f7f8fa", "#1f2226");

    public static void ApplyTheme(string? choice = null)
    {
        choice ??= GetThemeChoice();
        var resolved = ResolvedTheme(choice);
        Choice = choice;
        Resolved = resolved;
        Changed?.Invoke();
    }

    public static void SetThemeChoice(string choice)
    {
        try
        {
            if (choice == "system") Files.LocalStorage?.RemoveItem(KEY);
            else Files.LocalStorage?.SetItem(KEY, choice);
        }
        catch (Exception err)
        {
            Diagnostics.Report("3D theme: theme choice could not be stored; applied for this session only", err);
        }
        ApplyTheme(choice);
    }

    /// <summary>The theme preference changed in the system settings (the media query's change event).</summary>
    public static void SystemPreferenceChanged()
    {
        if (GetThemeChoice() == "system") ApplyTheme("system");
    }

    /// <summary>The theme choice made elsewhere applies here too (the storage event).</summary>
    public static void StorageChanged(string? key)
    {
        if (key == KEY || key == null) ApplyTheme();
    }

    private static readonly Regex HexRx = new("^#([0-9a-f]{3}|[0-9a-f]{6})$", RegexOptions.IgnoreCase);
    private static readonly Regex RgbRx = new(@"rgba?\(([^)]+)\)");

    /// <summary>Reads a colour token of the active theme as 0..1 RGB for the renderer.</summary>
    public static double[] CssColor(string name)
    {
        var tokens = Resolved == "dark" ? ThemeTokens.Dark : ThemeTokens.Light;
        return ParseColor(tokens.TryGetValue(name, out var v) ? v : "");
    }

    public static double[] ParseColor(string v)
    {
        var hex = HexRx.Match(v);
        if (hex.Success)
        {
            var h = hex.Groups[1].Value;
            if (h.Length == 3) h = string.Concat(h.Select(c => new string(c, 2)));
            var n = int.Parse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return [((n >> 16) & 255) / 255.0, ((n >> 8) & 255) / 255.0, (n & 255) / 255.0];
        }
        var rgb = RgbRx.Match(v);
        if (rgb.Success)
        {
            var p = rgb.Groups[1].Value.Split([' ', ',', '/'], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ? x : double.NaN)
                .ToArray();
            return [p[0] / 255, p[1] / 255, p[2] / 255];
        }
        return [0.5, 0.5, 0.5];
    }

    public static string ToHex(double[] c)
    {
        static string Channel(double x) =>
            ((int)Math.Round(Math.Max(0, Math.Min(1, x)) * 255)).ToString("x2", CultureInfo.InvariantCulture);
        return "#" + Channel(c[0]) + Channel(c[1]) + Channel(c[2]);
    }
}

/// <summary>The colour tokens of tokens.css, light and dark.</summary>
public static class ThemeTokens
{
    public static readonly IReadOnlyDictionary<string, string> Light = new Dictionary<string, string>
    {
        ["--bg"] = "#eef0f3",
        ["--chrome"] = "#f7f8fa",
        ["--panel"] = "#ffffff",
        ["--panel-2"] = "#f3f5f7",
        ["--border"] = "#d9dde3",
        ["--border-strong"] = "#c3c9d1",
        ["--text"] = "#1c2129",
        ["--text-2"] = "#4f5966",
        ["--text-3"] = "#646e7a",
        ["--hover"] = "#e9edf2",
        ["--active"] = "#dfe5ec",
        ["--accent"] = "#1f63d6",
        ["--accent-hover"] = "#1a56bb",
        ["--accent-text"] = "#ffffff",
        ["--accent-weak"] = "#e3ecfb",
        ["--accent-on-weak"] = "#1f63d6",
        ["--accent-border"] = "#9dbcf0",
        ["--focus"] = "#1f63d6",
        ["--danger"] = "#c4312b",
        ["--danger-weak"] = "#fbe9e8",
        ["--warning"] = "#a35f00",
        ["--warning-weak"] = "#fdf1dc",
        ["--success"] = "#1d7a43",
        ["--success-weak"] = "#e3f4ea",
        ["--viewport"] = "#e7eaee",
        ["--viewport-top"] = "#f3f5f8",
        ["--viewport-bottom"] = "#d3dae3",
        ["--model"] = "#9dabbb",
        ["--edge"] = "#1b1f24",
        ["--wire"] = "#1b1f24",
        ["--hidden-edge"] = "#8b939d",
        ["--selection"] = "#2f7cf6",
        ["--hover-3d"] = "#f29d38",
        ["--preview"] = "#f2c94c",
        ["--preview-cut"] = "#e86a5c",
        ["--cap"] = "#d97c6a",
        ["--plane-fill"] = "rgba(64, 128, 230, 0.10)",
        ["--plane-edge"] = "#6f9be0",
        ["--sketch-under"] = "#2463d1",
        ["--sketch-full"] = "#14181d",
        ["--sketch-over"] = "#d22d2d",
        ["--sketch-construction"] = "#6f8db8",
        ["--sketch-external"] = "#a23bb0",
        ["--sketch-selected"] = "#f0821e",
        ["--sketch-inactive"] = "#5c6b80",
        ["--dimension"] = "#1b1f24",
        ["--dimension-driven"] = "#7d8794",
        ["--axis-x"] = "#c0301f",
        ["--axis-y"] = "#1b7433",
        ["--axis-z"] = "#2a5bd0",
        ["--icon-accent"] = "#9ec0f4",
        ["--icon-accent-2"] = "#c9dbf8",
        ["--icon-soft"] = "#e3e7ec",
        ["--scrim"] = "rgba(18, 22, 28, 0.32)",
        ["--tooltip-bg"] = "#1f242b",
        ["--tooltip-text"] = "#f3f5f7",
    };

    public static readonly IReadOnlyDictionary<string, string> Dark = new Dictionary<string, string>
    {
        ["--bg"] = "#17191d",
        ["--chrome"] = "#1f2226",
        ["--panel"] = "#24272c",
        ["--panel-2"] = "#2a2e34",
        ["--border"] = "#353a41",
        ["--border-strong"] = "#464c55",
        ["--text"] = "#e7e9ec",
        ["--text-2"] = "#b1b8c2",
        ["--text-3"] = "#858e99",
        ["--hover"] = "#2f343b",
        ["--active"] = "#383e46",
        ["--accent"] = "#4d8dff",
        ["--accent-hover"] = "#6aa0ff",
        ["--accent-text"] = "#0b1220",
        ["--accent-weak"] = "#1f3354",
        ["--accent-on-weak"] = "#7fb0ff",
        ["--accent-border"] = "#3c62a3",
        ["--focus"] = "#6aa0ff",
        ["--danger"] = "#ff6b62",
        ["--danger-weak"] = "#3d2221",
        ["--warning"] = "#f0b14a",
        ["--warning-weak"] = "#3b2e17",
        ["--success"] = "#4cc283",
        ["--success-weak"] = "#1b3527",
        ["--viewport"] = "#2b2f35",
        ["--viewport-top"] = "#3a4049",
        ["--viewport-bottom"] = "#1d2126",
        ["--model"] = "#8b97a6",
        // Upstream keeps the edge dark here, which works on its shaded WebGL body but
        // leaves the silhouette of a solid invisible against the near-black viewport;
        // like the light theme, the line colour is the inverse of the surface colour.
        ["--edge"] = "#d3d9e1",
        ["--wire"] = "#d3d9e1",
        ["--hidden-edge"] = "#6e7783",
        ["--selection"] = "#4f95ff",
        ["--hover-3d"] = "#ffaa4d",
        ["--preview"] = "#e8c050",
        ["--preview-cut"] = "#ef7b6d",
        ["--cap"] = "#c46f60",
        ["--plane-fill"] = "rgba(110, 160, 255, 0.10)",
        ["--plane-edge"] = "#6f9be0",
        ["--sketch-under"] = "#6aa4ff",
        ["--sketch-full"] = "#f1f3f6",
        ["--sketch-over"] = "#ff6b62",
        ["--sketch-construction"] = "#8ea6c8",
        ["--sketch-external"] = "#d98ce6",
        ["--sketch-selected"] = "#ffa04a",
        ["--sketch-inactive"] = "#9aa8bb",
        ["--dimension"] = "#e9ecf0",
        ["--dimension-driven"] = "#98a2ae",
        ["--axis-x"] = "#ff6b5e",
        ["--axis-y"] = "#4cc76a",
        ["--axis-z"] = "#6f9bff",
        ["--icon-accent"] = "#3f6fb8",
        ["--icon-accent-2"] = "#2c4c7d",
        ["--icon-soft"] = "#3a4048",
        ["--scrim"] = "rgba(0, 0, 0, 0.5)",
        ["--tooltip-bg"] = "#e9ecf0",
        ["--tooltip-text"] = "#15181c",
    };
}
