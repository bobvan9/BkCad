// Ported from reference/everything/src/cad/src/ui/dialogs.js settingsDialog
// (AGPL-3.0-only): theme preference, interaction and display toggles. The
// general variant (theme and language only) is the Options dialog of the PDF
// and PIC workspaces.

using System.Globalization;
using BkCad.App.Translate;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed class SettingsDialog : ShellDialog
{
    private readonly Action<string, object>? _set;
    private readonly Action<ThemeMode> _setTheme;
    private readonly Action<Lang> _setLanguage;
    private readonly RadioButton _system, _light, _dark;
    private readonly RadioButton _langEn, _langZh;
    private readonly HotkeyBox _hotkey;
    private readonly Label? _hotkeyHint;
    private readonly CheckBox? _trackpad, _selPrev, _ucs, _cmd;
    private readonly TextBox? _grip;

    private SettingsDialog(EditorSettings? s, ThemeMode theme, Action<string, object>? set, Action<ThemeMode> setTheme,
        Action<Lang> setLanguage)
        : base("Options", 440)
    {
        _set = set;
        _setTheme = setTheme;
        _setLanguage = setLanguage;

        _system = Dlg.Radio("System", theme == BkCad.App.Chrome.ThemeMode.System);
        _light = Dlg.Radio("Light", theme == BkCad.App.Chrome.ThemeMode.Light);
        _dark = Dlg.Radio("Dark", theme == BkCad.App.Chrome.ThemeMode.Dark);
        var themeRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0, 2, 0, 0) };
        foreach (var rb in new[] { _system, _light, _dark }) themeRow.Controls.Add(rb);
        var hint = Dlg.Label("System follows the device setting.", muted: true);

        _langEn = Dlg.Radio("English", Loc.Current == Lang.En);
        _langZh = Dlg.Radio("简体中文", Loc.Current == Lang.Zh);
        var langRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0, 2, 0, 0) };
        langRow.Controls.Add(_langEn);
        langRow.Controls.Add(_langZh);
        var langHint = Dlg.Label("Takes effect when you click OK.", muted: true);

        _hotkey = new HotkeyBox(ScreenTranslateHotkey.Current) { Margin = new Padding(0), Dock = DockStyle.Top, Height = 24 };
        var resetHotkey = Dlg.SmallButton("Reset");
        resetHotkey.Margin = new Padding(6, 0, 0, 0);
        resetHotkey.Height = 24;
        resetHotkey.Click += (_, _) => _hotkey.Gesture = ScreenTranslateHotkey.Default;
        _hotkey.GestureChanged += (_, _) => ResetHotkeyHint();
        var hotkeyRow = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 3, 0, 3),
        };
        hotkeyRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        hotkeyRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        hotkeyRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        hotkeyRow.Controls.Add(_hotkey, 0, 0);
        hotkeyRow.Controls.Add(resetHotkey, 1, 0);

        Add(Dlg.Section("Theme", themeRow, hint));
        Add(Dlg.Section("Language", langRow, langHint));
        Add(Dlg.Section("Screen translate",
            Dlg.Field("Shortcut", hotkeyRow, "Click the box and press a new key combination.", out _hotkeyHint)));
        if (s != null && set != null)
        {
            _trackpad = Dlg.Check("Two-finger scroll pans (pinch or Ctrl+scroll zooms)", s.TrackpadPan);
            _selPrev = Dlg.Check("Highlight objects under the cursor", s.SelPreview);
            _grip = Dlg.Input(s.GripSize.ToString("0.####", CultureInfo.InvariantCulture), 90);
            _ucs = Dlg.Check("Show the coordinate system icon", s.ShowUcs);
            _cmd = Dlg.Check("Show the command line", s.ShowCmdLine);
            Add(Dlg.Section("Interaction", _trackpad, _selPrev, Dlg.Field("Grip size (px)", _grip)));
            Add(Dlg.Section("Display", _ucs, _cmd));
        }

        Action("Cancel", primary: false);
        Action("OK", primary: true, Apply);
    }

    public static void Show(IWin32Window owner, EditorSettings settings, ThemeMode theme,
        Action<string, object> setSetting, Action<ThemeMode> setTheme, Action<Lang> setLanguage)
    {
        using var dlg = new SettingsDialog(settings, theme, setSetting, setTheme, setLanguage);
        dlg.ShowDialog(owner);
    }

    /// <summary>Theme and language only: the Options dialog of the PDF and PIC workspaces.</summary>
    public static void ShowOptions(IWin32Window owner, ThemeMode theme, Action<ThemeMode> setTheme, Action<Lang> setLanguage)
    {
        using var dlg = new SettingsDialog(null, theme, null, setTheme, setLanguage);
        dlg.ShowDialog(owner);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ScreenTranslateHotkey.BeginEdit();
        if (!ScreenTranslateHotkey.CurrentAvailable) ShowHotkeyConflict();
    }

    private void ShowHotkeyConflict()
    {
        if (_hotkeyHint == null) return;
        _hotkeyHint.Text = Loc.T("This shortcut is already in use by another application. Choose a different one.");
        _hotkeyHint.ForeColor = ThemeManager.Active.Danger;
    }

    private void ResetHotkeyHint()
    {
        if (_hotkeyHint == null) return;
        _hotkeyHint.Text = Loc.T("Click the box and press a new key combination.");
        _hotkeyHint.ForeColor = ThemeManager.Active.FgMuted;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        ScreenTranslateHotkey.EndEdit();
        base.OnFormClosed(e);
    }

    private bool Apply()
    {
        if (!ScreenTranslateHotkey.CommitEdit(_hotkey.Gesture))
        {
            MessageBox.Show(this, Loc.T("This shortcut is already in use by another application. Choose a different one."),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        _setLanguage(_langZh.Checked ? Lang.Zh : Lang.En);
        _setTheme(_system.Checked ? BkCad.App.Chrome.ThemeMode.System : _light.Checked ? BkCad.App.Chrome.ThemeMode.Light : BkCad.App.Chrome.ThemeMode.Dark);
        if (_set == null || _trackpad == null || _selPrev == null || _ucs == null || _cmd == null || _grip == null)
            return true;
        _set("trackpadPan", _trackpad.Checked);
        _set("selPreview", _selPrev.Checked);
        _set("showUcs", _ucs.Checked);
        _set("showCmdLine", _cmd.Checked);
        var grip = double.TryParse(_grip.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v != 0 ? v : 5;
        _set("gripSize", Math.Max(3, Math.Min(12, grip)));
        return true;
    }
}
