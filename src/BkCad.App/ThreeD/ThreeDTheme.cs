// The renderer theme of the parametric workspace, read from the parametric
// tokens of the active theme (app.ts readTheme).

using BkCad.App.Chrome;
using BkCad.ThreeD.Platform;
using BkCad.ThreeD.Render;

namespace BkCad.App.ThreeD;

internal static class ThreeDTheme
{
    /// <summary>Keeps the parametric theme module in step with the app's theme choice.</summary>
    public static void SyncChoice(ThemeMode mode)
    {
        Theme.SystemPrefersDark = ThemeManager.SystemPrefersDark;
        var choice = mode == ThemeMode.Light ? "light" : mode == ThemeMode.Dark ? "dark" : "system";
        Theme.ApplyTheme(choice);
    }

    /// <summary>A design token of the active theme as a GDI+ colour (sRGB).</summary>
    public static System.Drawing.Color Color(string token, int alpha = 255)
    {
        var c = Theme.CssColor(token);
        static int Ch(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return System.Drawing.Color.FromArgb(alpha, Ch(c[0]), Ch(c[1]), Ch(c[2]));
    }

    public static RenderTheme Build() => new()
    {
        Background = Theme.CssColor("--viewport"),
        BackgroundTop = Theme.CssColor("--viewport-top"),
        BackgroundBottom = Theme.CssColor("--viewport-bottom"),
        Model = Theme.CssColor("--model"),
        Edge = Theme.CssColor("--edge"),
        Wire = Theme.CssColor("--wire"),
        HiddenEdge = Theme.CssColor("--hidden-edge"),
        Selection = Theme.CssColor("--selection"),
        Hover = Theme.CssColor("--hover-3d"),
        Preview = Theme.CssColor("--preview"),
        PreviewCut = Theme.CssColor("--preview-cut"),
        Cap = Theme.CssColor("--cap"),
    };

    private static UiTheme? ui;
    private static string uiKey = "";

    /// <summary>The active parametric palette as an app palette, for the shared popup menus.</summary>
    public static UiTheme Ui()
    {
        var key = Theme.Choice + "/" + Theme.Resolved;
        if (ui != null && uiKey == key) return ui;
        var dark = Theme.Resolved == "dark";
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
        uiKey = key;
        return ui;
    }
}
