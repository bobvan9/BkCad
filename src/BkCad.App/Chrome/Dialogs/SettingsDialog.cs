// Tabbed Options dialog shared by every workspace: General, Theme, 2D, 3D
// and Email pages, each owning one group of settings.

using System.Globalization;
using BkCad.App.Mail;
using BkCad.Editor;
using BkCad.ThreeD.Model;
using ThreeDSettings = BkCad.ThreeD.App.Settings;

namespace BkCad.App.Chrome;

/// <summary>What the Options dialog asked the shell to do after it closed.</summary>
internal enum SettingsDialogOutcome
{
    None,
    SyncCloud,
    UploadCloud,
}

/// <summary>The shell callbacks and 3D/mail snapshots the Options dialog edits.</summary>
internal sealed record SettingsDialogActions(
    Action<string, object> SetSetting,
    Action<ThemeMode> SetTheme,
    Action<Lang> SetLanguage,
    Func<ThreeDSettings> GetThreeD,
    Action<ThreeDSettings> SetThreeD,
    Action<IWin32Window> OpenDrafting,
    MailAccountBook MailBook,
    MailStorageSettings MailStorage,
    MailPreferences MailPreferences,
    Action<MailAccountsDialogResult> ApplyMail,
    Action<MailPreferences> ApplyMailPreferences);

internal sealed class SettingsDialog : ShellDialog
{
    private readonly SettingsDialogActions _actions;
    private readonly RadioButton _system, _light, _dark;
    private readonly RadioButton _langEn, _langZh;
    private readonly Dictionary<AppModule, CheckBox> _modules = new();
    private readonly Dictionary<TrayTool, CheckBox> _trayTools = new();
    private readonly CheckBox? _trackpad, _selPrev, _ucs, _cmd;
    private readonly TextBox? _grip;
    private readonly ComboBox? _units, _quality;
    private readonly CheckBox? _zoom;
    private readonly MailAccountsPanel _mailPanel;
    private readonly MailPreferencesPanel _mailPrefsPanel;
    private readonly TabStrip _tabs;
    private readonly int _mailTabIndex;

    internal SettingsDialogOutcome Outcome { get; private set; }

    private SettingsDialog(EditorSettings s, ThemeMode theme, SettingsDialogActions actions)
        : base("Options", 580)
    {
        _actions = actions;

        // General: language and the feature-module switches.
        _langEn = Dlg.Radio("English", Loc.Current == Lang.En);
        _langZh = Dlg.Radio("简体中文", Loc.Current == Lang.Zh);
        var langRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0, 2, 0, 0) };
        langRow.Controls.Add(_langEn);
        langRow.Controls.Add(_langZh);
        var langHint = Dlg.Label("Takes effect when you click OK.", muted: true);
        var moduleGrid = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 2, 0, 0),
        };
        for (var c = 0; c < 3; c++) moduleGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        moduleGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        moduleGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var moduleIndex = 0;
        foreach (var module in AppModules.All)
        {
            var check = Dlg.Check(AppModules.Label(module), AppModules.IsEnabled(module));
            check.Margin = new Padding(0, 2, 8, 2);
            _modules[module] = check;
            moduleGrid.Controls.Add(check, moduleIndex % 3, moduleIndex / 3);
            moduleIndex++;
        }
        var moduleHint = Dlg.Label("Turned-off modules are hidden from the workspace switch, the start page, the tray menu and file opening.", muted: true);
        var toolGrid = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 2, 0, 0),
        };
        for (var c = 0; c < 3; c++) toolGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        toolGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var toolCells = new List<(TrayTool Tool, CheckBox Box)>
        {
            (TrayTool.Screenshot, Dlg.Check("Screenshot", TrayTools.IsEnabled(TrayTool.Screenshot))),
            (TrayTool.Notepad, Dlg.Check("Notepad", TrayTools.IsEnabled(TrayTool.Notepad))),
            (TrayTool.Calculator, Dlg.Check("Calculator", TrayTools.IsEnabled(TrayTool.Calculator))),
        };
        for (var i = 0; i < toolCells.Count; i++)
        {
            var (tool, check) = toolCells[i];
            check.Margin = new Padding(0, 2, 8, 2);
            _trayTools[tool] = check;
            toolGrid.Controls.Add(check, i % 3, i / 3);
        }
        var toolHint = Dlg.Label("Turned-off tools are hidden from the tray menu; the start page keeps its buttons and still opens them.", muted: true);
        var syncCloud = Dlg.SmallButton("Sync cloud settings");
        syncCloud.Click += (_, _) =>
        {
            Outcome = SettingsDialogOutcome.SyncCloud;
            DialogResult = DialogResult.Cancel;
        };
        var uploadCloud = Dlg.SmallButton("Upload local settings to cloud");
        uploadCloud.Click += (_, _) =>
        {
            if (!Apply()) return;
            Outcome = SettingsDialogOutcome.UploadCloud;
            DialogResult = DialogResult.Cancel;
        };
        var syncRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            WrapContents = false,
            Margin = new Padding(0, 2, 0, 0),
        };
        syncRow.Controls.Add(syncCloud);
        syncRow.Controls.Add(uploadCloud);
        var syncHint = Dlg.Label("Sync replaces this computer's settings with the cloud copy; upload overwrites the cloud copy.", muted: true);
        syncHint.MaximumSize = new Size(540, 0);
        var pageGeneral = Page(
            Section("Language", langRow, langHint),
            Section("Modules", moduleGrid, moduleHint),
            Section("Tray menu", toolGrid, toolHint),
            Section("Cloud sync", syncRow, syncHint));

        // Theme.
        _system = Dlg.Radio("System", theme == BkCad.App.Chrome.ThemeMode.System);
        _light = Dlg.Radio("Light", theme == BkCad.App.Chrome.ThemeMode.Light);
        _dark = Dlg.Radio("Dark", theme == BkCad.App.Chrome.ThemeMode.Dark);
        var themeRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0, 2, 0, 0) };
        foreach (var rb in new[] { _system, _light, _dark }) themeRow.Controls.Add(rb);
        var themeHint = Dlg.Label("System follows the device setting.", muted: true);
        var pageTheme = Page(Section("Theme", themeRow, themeHint));

        // 2D: editor interaction and display settings.
        _trackpad = Dlg.Check("Two-finger scroll pans (pinch or Ctrl+scroll zooms)", s.TrackpadPan);
        _selPrev = Dlg.Check("Highlight objects under the cursor", s.SelPreview);
        _grip = Dlg.Input(s.GripSize.ToString("0.####", CultureInfo.InvariantCulture), 90);
        _ucs = Dlg.Check("Show the coordinate system icon", s.ShowUcs);
        _cmd = Dlg.Check("Show the command line", s.ShowCmdLine);
        var openDrafting = Dlg.SmallButton("Drafting settings...");
        openDrafting.Click += (_, _) => _actions.OpenDrafting(this);
        var draftingRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, WrapContents = false, Margin = new Padding(0, 2, 0, 0) };
        draftingRow.Controls.Add(openDrafting);
        var draftingHint = Dlg.Label("Object snap, snap and grid, polar tracking and dynamic input.", muted: true);
        var page2D = Page(
            Section("Interaction", _trackpad, _selPrev, Dlg.Field("Grip size (px)", _grip)),
            Section("Display", _ucs, _cmd),
            Section("Drafting aids", draftingRow, draftingHint));

        // 3D: default units, image quality and zoom direction.
        var threeD = actions.GetThreeD();
        _units = Dlg.Combo(
            Units.UNIT_SYSTEMS.Values.Select(u => new ComboOption(u.Id.ToString(), u.Label)),
            threeD.DefaultUnits, 260);
        _quality = Dlg.Combo(new[]
        {
            new ComboOption(0, "Fast (coarse tessellation)"),
            new ComboOption(1, "Normal"),
            new ComboOption(2, "Fine (smooth curves)"),
        }, threeD.Quality, 260);
        _zoom = Dlg.Check("Reverse mouse wheel zoom direction", threeD.InvertZoom);
        var page3D = Page(Section("Display",
            Dlg.Field("Default units", _units),
            Dlg.Field("Image quality", _quality),
            _zoom));

        // Email: mailbox accounts and local storage beside the display and writing preferences.
        const int emailHintWidth = 208;
        _mailPanel = new MailAccountsPanel(actions.MailBook, actions.MailStorage, emailHintWidth);
        _mailPrefsPanel = new MailPreferencesPanel(actions.MailPreferences, emailHintWidth);
        var mailColumns = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
            Width = 780,
        };
        mailColumns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        mailColumns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        mailColumns.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _mailPanel.Margin = new Padding(0, 0, 10, 0);
        _mailPrefsPanel.Margin = new Padding(10, 0, 0, 0);
        mailColumns.Controls.Add(_mailPanel, 0, 0);
        mailColumns.Controls.Add(_mailPrefsPanel, 1, 0);
        var pageEmail = Page(BuildMailDeletionNotice(), mailColumns);

        _tabs = new TabStrip();
        _tabs.AddTab("General", pageGeneral);
        _tabs.AddTab("Theme", pageTheme);
        _tabs.AddTab("2D", page2D);
        _tabs.AddTab("3D", page3D);
        _mailTabIndex = _tabs.TabCount;
        _tabs.AddTab("Email", pageEmail);
        Add(_tabs);

        Action("Cancel", primary: false);
        Action("OK", primary: true, Apply);
    }

    private static TableLayoutPanel Section(string title, params Control[] children)
    {
        var section = Dlg.Section(title, children);
        section.Margin = new Padding(0, 0, 0, 8);
        return section;
    }

    /// <summary>The standing rule for mail: nothing is ever deleted on the server.</summary>
    private static Control BuildMailDeletionNotice()
    {
        var t = ThemeManager.Active;
        var back = t.IsDark ? Color.FromArgb(0x3b, 0x31, 0x1d) : Color.FromArgb(0xff, 0xf5, 0xd9);
        var accent = t.IsDark ? Color.FromArgb(0xd9, 0xa4, 0x41) : Color.FromArgb(0xc9, 0x86, 0x12);
        var titleColor = t.IsDark ? Color.FromArgb(0xff, 0xd9, 0x8e) : Color.FromArgb(0x7a, 0x4a, 0x00);
        var panel = new MailNoticePanel(back, accent)
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Padding = new Padding(16, 10, 14, 11),
            Margin = new Padding(0, 0, 0, 10),
        };
        var layout = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
            BackColor = back,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var title = new Label
        {
            Text = Loc.T("Server mail is never deleted"),
            AutoSize = true,
            Font = Dlg.Font(bold: true, pt: 10f),
            ForeColor = titleColor,
            BackColor = back,
            Margin = new Padding(0, 0, 0, 3),
        };
        var body = new Label
        {
            Text = Loc.T("BkCad never deletes messages on the mail server. Moving a message to Trash only moves it into the server's Trash folder; to remove mail for good, empty Trash in your mail provider's own app or web page."),
            AutoSize = true,
            MaximumSize = new Size(736, 0),
            Font = Dlg.Font(),
            ForeColor = t.Fg,
            BackColor = back,
            Margin = new Padding(0),
        };
        layout.Controls.Add(title, 0, 0);
        layout.Controls.Add(body, 0, 1);
        panel.Controls.Add(layout);
        return panel;
    }

    private sealed class MailNoticePanel : Panel
    {
        private readonly Color _accent;

        public MailNoticePanel(Color back, Color accent)
        {
            _accent = accent;
            BackColor = back;
        }

        protected override void OnAfterPaint(UiGraphics g, PaintEventArgs args)
        {
            var w = (float)ActualWidth;
            var h = (float)ActualHeight;
            if (w <= 0 || h <= 0) return;
            ChromeStyle.Fill(g, new RectangleF(0, 0, 4, h), 2, _accent);
            ChromeStyle.Stroke(g, RectangleF.Inflate(new RectangleF(0, 0, w, h), -0.5f, -0.5f), 8, _accent, 1f);
        }
    }

    private static TableLayoutPanel Page(params Control[] children)
    {
        var page = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 0,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var child in children)
        {
            child.Dock = DockStyle.Top;
            page.RowCount++;
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.Controls.Add(child, 0, page.RowCount - 1);
        }
        return page;
    }

    public static SettingsDialogOutcome Show(IWin32Window owner, EditorSettings settings, ThemeMode theme, SettingsDialogActions actions)
    {
        using var dlg = new SettingsDialog(settings, theme, actions);
        dlg.ShowDialog(owner);
        return dlg.Outcome;
    }

    private bool Apply()
    {
        ThreeDSettings? threeD = null;
        if (_units != null && _quality != null && _zoom != null)
        {
            var current = _actions.GetThreeD();
            threeD = current with
            {
                DefaultUnits = Dlg.SelectedValue<string>(_units) ?? current.DefaultUnits,
                Quality = _quality.SelectedItem is ComboOption q && q.Value is int quality ? quality : current.Quality,
                InvertZoom = _zoom.Checked,
            };
        }

        MailAccountsDialogResult? mail = null;
        {
            var result = _mailPanel.TryRead(out var error);
            if (result == null)
            {
                _mailPrefsPanel.ClearError();
                _mailPanel.ShowError(error);
                _tabs.Select(_mailTabIndex);
                return false;
            }
            if (_mailPanel.HasChanges(result)) mail = result;
            else _mailPanel.ClearError();
        }
        var mailPrefsResult = _mailPrefsPanel.TryRead(out var mailPrefsError);
        if (mailPrefsResult == null)
        {
            _mailPrefsPanel.ShowError(mailPrefsError);
            _tabs.Select(_mailTabIndex);
            return false;
        }
        var mailPrefs = _mailPrefsPanel.HasChanges(mailPrefsResult) ? mailPrefsResult : null;
        if (mailPrefs == null) _mailPrefsPanel.ClearError();

        var disabledTrayTools = _trayTools.Where(kv => !kv.Value.Checked).Select(kv => kv.Key).ToList();
        TrayTools.Save(disabledTrayTools);
        var disabledModules = _modules.Where(kv => !kv.Value.Checked).Select(kv => kv.Key).ToList();
        AppModules.Save(disabledModules);

        _actions.SetLanguage(_langZh.Checked ? Lang.Zh : Lang.En);
        _actions.SetTheme(_system.Checked ? BkCad.App.Chrome.ThemeMode.System : _light.Checked ? BkCad.App.Chrome.ThemeMode.Light : BkCad.App.Chrome.ThemeMode.Dark);
        if (_trackpad != null && _selPrev != null && _ucs != null && _cmd != null && _grip != null)
        {
            _actions.SetSetting("trackpadPan", _trackpad.Checked);
            _actions.SetSetting("selPreview", _selPrev.Checked);
            _actions.SetSetting("showUcs", _ucs.Checked);
            _actions.SetSetting("showCmdLine", _cmd.Checked);
            var grip = double.TryParse(_grip.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v != 0 ? v : 5;
            _actions.SetSetting("gripSize", Math.Max(3, Math.Min(12, grip)));
        }
        if (threeD != null) _actions.SetThreeD(threeD);
        if (mailPrefs != null) _actions.ApplyMailPreferences(mailPrefs);
        if (mail != null) _actions.ApplyMail(mail);
        return true;
    }
}
