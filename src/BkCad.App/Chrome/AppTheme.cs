// Theme tokens shared by the Chrome dialogs and popup menus.

using System.Globalization;
using System.Text.RegularExpressions;

namespace BkCad.App.Chrome;

internal static class AppTheme
{
    private static readonly Regex HexRx = new("^#([0-9a-f]{3}|[0-9a-f]{6})$", RegexOptions.IgnoreCase);
    private static readonly Regex RgbRx = new(@"rgba?\(([^)]+)\)");

    private static readonly IReadOnlyDictionary<string, string> Light = new Dictionary<string, string>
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

    private static readonly IReadOnlyDictionary<string, string> Dark = new Dictionary<string, string>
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

    private static double[] Parse(string v)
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
            if (p.Length >= 3) return [p[0] / 255, p[1] / 255, p[2] / 255];
        }
        return [0.5, 0.5, 0.5];
    }

    public static Color Color(string token, int alpha = 255)
    {
        var tokens = ThemeManager.Active.IsDark ? Dark : Light;
        var c = Parse(tokens.TryGetValue(token, out var value) ? value : "");
        static int Ch(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return System.Drawing.Color.FromArgb(alpha, Ch(c[0]), Ch(c[1]), Ch(c[2]));
    }

    public static void SyncChoice(ThemeMode mode)
    {
    }

    private static UiTheme? ui;
    private static bool uiDark;

    public static UiTheme Ui()
    {
        var dark = ThemeManager.Active.IsDark;
        if (ui != null && uiDark == dark) return ui;
        ui = new UiTheme
        {
            IsDark = dark,
            BgApp = Color("--bg"),
            BgChrome = Color("--chrome"),
            BgPanel = Color("--panel"),
            BgElev = Color("--panel"),
            BgInput = Color("--panel"),
            CmdBg = Color("--panel"),
            BgHover = Color("--hover"),
            BgActive = Color("--active"),
            BgPressed = Color("--active"),
            BgCanvas = Color("--viewport"),
            Border = Color("--border"),
            BorderStrong = Color("--border-strong"),
            Fg = Color("--text"),
            FgMuted = Color("--text-2"),
            FgFaint = Color("--text-3"),
            Accent = Color("--accent"),
            AccentStrong = Color("--accent-hover"),
            AccentFg = Color("--accent-text"),
            AccentText = Color("--accent-on-weak"),
            AccentSoft = Color("--accent-weak"),
            Danger = Color("--danger"),
            Warning = Color("--warning"),
            Success = Color("--success"),
            Focus = Color("--focus"),
            Scrim = Color("--scrim", dark ? 128 : 82),
            TooltipBg = Color("--tooltip-bg"),
            TooltipFg = Color("--tooltip-text"),
        };
        uiDark = dark;
        return ui;
    }
}
