// Tabbed Options dialog shared by every workspace: General, Theme, Translate,
// 2D, 3D and Email pages, each owning one group of settings.

using System.Globalization;
using BkCad.App.Mail;
using BkCad.App.Remote;
using BkCad.App.Translate;
using BkCad.Editor;
using BkCad.ThreeD.Model;
using ThreeDSettings = BkCad.ThreeD.App.Settings;

namespace BkCad.App.Chrome;

/// <summary>What the Options dialog asked the shell to do after it closed.</summary>
internal enum SettingsDialogOutcome
{
    None,
    DownloadCloud,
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
    Action<MailPreferences> ApplyMailPreferences,
    Func<bool>? GetRemoteHideOwn = null,
    Action<bool>? ApplyRemoteHideOwn = null);

internal sealed class SettingsDialog : ShellDialog
{
    private readonly SettingsDialogActions _actions;
    private readonly RadioButton _system, _light, _dark;
    private readonly RadioButton _langEn, _langZh;
    private readonly Dictionary<AppModule, CheckBox> _modules = new();
    private readonly Dictionary<TrayTool, CheckBox> _trayTools = new();
    private readonly Dictionary<ModuleKind, CheckBox> _doubleClickTargets = new();
    private bool _syncingDoubleClick;
    private readonly HotkeyBox _shotHotkey, _windowHotkey;
    private readonly Label? _shotHotkeyHint, _windowHotkeyHint;
    private readonly ComboBox _translateTarget, _translateEngine;
    private readonly TextBox _translateFont;
    private readonly CheckBox _translateOn;
    private readonly CheckBox _onlineTranslateOn;
    private readonly Label? _translateEngineHint;
    private bool _suppressAccessCheck;
    private Action<string>? _translateNotice;
    private readonly CheckBox? _trackpad, _selPrev, _ucs, _cmd;
    private readonly TextBox? _grip;
    private readonly ComboBox? _units, _quality;
    private readonly CheckBox? _zoom;
    private readonly CheckBox? _remoteHideOwn;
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
            RowCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 2, 0, 0),
        };
        for (var c = 0; c < 3; c++) moduleGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        moduleGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        moduleGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        moduleGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var moduleIndex = 0;
        foreach (var module in AppModules.All)
        {
            if (module == AppModule.Remote && !RemoteComponent.IsInstalled) continue;
            var check = Dlg.Check(AppModules.Label(module), AppModules.IsEnabled(module));
            check.Margin = new Padding(0, 2, 8, 2);
            _modules[module] = check;
            moduleGrid.Controls.Add(check, moduleIndex % 3, moduleIndex / 3);
            moduleIndex++;
        }
        var moduleHint = Dlg.Label("Turned-off modules are hidden from the workspace switch, the start page, the tray menu and file opening.", muted: true);
        _translateOn = Dlg.Check("Enable screen translate", ScreenTranslator.Enabled);
        _onlineTranslateOn = Dlg.Check("Online translation", TrayTools.IsEnabled(TrayTool.OnlineTranslate));
        var toolGrid = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 2, 0, 0),
        };
        for (var c = 0; c < 3; c++) toolGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        toolGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        toolGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var toolCells = new List<(TrayTool? Tool, CheckBox Box)>
        {
            (TrayTool.Screenshot, Dlg.Check("Screenshot", TrayTools.IsEnabled(TrayTool.Screenshot))),
            (null, _translateOn),
            (TrayTool.OnlineTranslate, _onlineTranslateOn),
            (TrayTool.Notepad, Dlg.Check("Notepad", TrayTools.IsEnabled(TrayTool.Notepad))),
            (TrayTool.Calculator, Dlg.Check("Calculator", TrayTools.IsEnabled(TrayTool.Calculator))),
        };
        for (var i = 0; i < toolCells.Count; i++)
        {
            var (tool, check) = toolCells[i];
            check.Margin = new Padding(0, 2, 8, 2);
            if (tool is { } key) _trayTools[key] = check;
            toolGrid.Controls.Add(check, i % 3, i / 3);
        }
        _translateOn.CheckedChanged += (_, _) => OnTranslateToolToggled(_translateOn);
        _onlineTranslateOn.CheckedChanged += (_, _) => OnTranslateToolToggled(_onlineTranslateOn);
        var toolHint = Dlg.Label("Turned-off tools are hidden from the tray menu; the start page keeps its buttons and still opens them.", muted: true);
        var targetGrid = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 2, 0, 0),
        };
        for (var c = 0; c < 3; c++) targetGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        targetGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        targetGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        targetGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var targetIndex = 0;
        foreach (var kind in TrayDoubleClick.All)
        {
            if (kind == ModuleKind.Remote && !RemoteComponent.IsInstalled) continue;
            var available = TrayDoubleClick.IsAvailable(kind);
            var check = Dlg.Check(TrayDoubleClick.Label(kind), available && TrayDoubleClick.Target == kind);
            check.Enabled = available;
            check.Margin = new Padding(0, 2, 8, 2);
            _doubleClickTargets[kind] = check;
            check.CheckedChanged += (_, _) => OnDoubleClickTargetToggled(check);
            targetGrid.Controls.Add(check, targetIndex % 3, targetIndex / 3);
            targetIndex++;
        }
        foreach (var (module, moduleCheck) in _modules)
            moduleCheck.CheckedChanged += (_, _) => SyncDoubleClickTargets(module);
        var doubleClickHint = Dlg.Label("Choose one workspace to open on double-click; leave all unchecked to show the main window.", muted: true);
        var downloadCloud = Dlg.SmallButton("Download cloud settings");
        downloadCloud.Click += (_, _) =>
        {
            Outcome = SettingsDialogOutcome.DownloadCloud;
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
        syncRow.Controls.Add(downloadCloud);
        syncRow.Controls.Add(uploadCloud);
        var syncHint = Dlg.Label("Download replaces this computer's settings with the cloud copy; upload overwrites the cloud copy. Settings are only uploaded or downloaded when you click these buttons.", muted: true);
        syncHint.MaximumSize = new Size(540, 0);
        var generalSections = new List<Control>
        {
            Section("Language", langRow, langHint),
            Section("Modules", moduleGrid, moduleHint),
            Section("Tray menu", toolGrid, toolHint),
            Section("Double-click tray icon opens", targetGrid, doubleClickHint),
            Section("Cloud configuration", syncRow, syncHint),
        };
        if (RemoteComponent.IsInstalled)
        {
            _remoteHideOwn = Dlg.Check("Hide my hosts from other users",
                actions.GetRemoteHideOwn?.Invoke() ?? AppStore.LoadRemoteHideOwn() ?? false);
            generalSections.Add(Section("Remote assistance", _remoteHideOwn,
                Dlg.Label("Other ERP users cannot see your hosts. You always see your own hosts.", muted: true)));
        }
        var pageGeneral = Page(generalSections.ToArray());

        // Theme.
        _system = Dlg.Radio("System", theme == BkCad.App.Chrome.ThemeMode.System);
        _light = Dlg.Radio("Light", theme == BkCad.App.Chrome.ThemeMode.Light);
        _dark = Dlg.Radio("Dark", theme == BkCad.App.Chrome.ThemeMode.Dark);
        var themeRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0, 2, 0, 0) };
        foreach (var rb in new[] { _system, _light, _dark }) themeRow.Controls.Add(rb);
        var themeHint = Dlg.Label("System follows the device setting.", muted: true);
        var pageTheme = Page(Section("Theme", themeRow, themeHint));

        // Translate: defaults, engines and the two global shortcuts.
        var translate = AppStore.LoadTranslateSettings().Normalized();
        var targetChoices = new List<ComboOption> { new(TranslateProtocol.AutoTarget, TranslateProtocol.AutoTargetKey) };
        foreach (var language in TranslateProtocol.Languages)
            targetChoices.Add(new ComboOption(language.Code, language.Name));
        _translateTarget = Dlg.Combo(targetChoices, translate.Target, 260);
        _translateEngine = Dlg.Combo(Array.Empty<ComboOption>(), null, 260);
        FillEngineChoices(translate.Engine);
        _translateFont = Dlg.Input(translate.MinFontPt.ToString(CultureInfo.InvariantCulture), 90);

        _shotHotkey = NewHotkeyBox(ScreenTranslateHotkey.Current, ScreenTranslateHotkey.Default);
        var resetShot = NewHotkeyResetButton(_shotHotkey, ScreenTranslateHotkey.Default);
        _shotHotkey.GestureChanged += (_, _) => ResetHotkeyHint(_shotHotkeyHint);
        _windowHotkey = NewHotkeyBox(TranslateWindowHotkey.Current, TranslateWindowHotkey.Default);
        var resetWindow = NewHotkeyResetButton(_windowHotkey, TranslateWindowHotkey.Default);
        _windowHotkey.GestureChanged += (_, _) => ResetHotkeyHint(_windowHotkeyHint);
        var pageTranslate = Page(
            Section("Translation defaults",
                Dlg.Field("Default target language", _translateTarget,
                    "Auto translates Chinese into English and other languages into Chinese.", out var targetHint),
                Dlg.Field("Default engine", _translateEngine, EngineHintKey, out _translateEngineHint),
                Dlg.Field("Minimum font size (pt)", _translateFont,
                    "Overlay text grows to fill the selected area and shrinks to this size before scrolling.", out var fontHint)),
            Section("Global shortcuts",
                Dlg.Field("Screenshot shortcut", HotkeyRow(_shotHotkey, resetShot),
                    "Click the box and press a new key combination.", out _shotHotkeyHint),
                Dlg.Field("Translation window shortcut", HotkeyRow(_windowHotkey, resetWindow),
                    "Click the box and press a new key combination.", out _windowHotkeyHint),
                WrapHint("Both shortcuts need Ctrl, Alt or Win and are reserved for translation while the feature is on.", 360)));
        foreach (var hint in new[] { targetHint, _translateEngineHint, fontHint })
            if (hint != null) LimitHint(hint, 360);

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
        _tabs.AddTab("Translate", pageTranslate);
        _tabs.AddTab("2D", page2D);
        _tabs.AddTab("3D", page3D);
        _mailTabIndex = _tabs.TabCount;
        _tabs.AddTab("Email", pageEmail);
        Add(_tabs);

        Action("Cancel", primary: false);
        Action("OK", primary: true, Apply);
    }

    private void OnDoubleClickTargetToggled(CheckBox changed)
    {
        if (_syncingDoubleClick || !changed.Checked) return;
        _syncingDoubleClick = true;
        foreach (var box in _doubleClickTargets.Values)
            if (!ReferenceEquals(box, changed) && box.Checked) box.Checked = false;
        _syncingDoubleClick = false;
    }

    private void SyncDoubleClickTargets(AppModule module)
    {
        if (!_modules.TryGetValue(module, out var moduleCheck)) return;
        foreach (var (kind, box) in _doubleClickTargets)
        {
            if (TrayDoubleClick.ModuleOf(kind) != module) continue;
            var enabled = moduleCheck.Checked && (kind != ModuleKind.Remote || RemoteComponent.IsInstalled);
            if (!enabled && box.Checked)
            {
                _syncingDoubleClick = true;
                box.Checked = false;
                _syncingDoubleClick = false;
            }
            box.Enabled = enabled;
        }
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

    private static Label WrapHint(string text, int width)
    {
        var label = Dlg.Label(text, muted: true);
        label.MaximumSize = new Size(width, 0);
        return label;
    }

    private static void LimitHint(Label? label, int width)
    {
        if (label != null) label.MaximumSize = new Size(width, 0);
    }

    private static HotkeyBox NewHotkeyBox(HotkeyGesture current, HotkeyGesture fallback) =>
        new(current, fallback) { Margin = new Padding(0), Dock = DockStyle.Top, Height = 24 };

    private static Button NewHotkeyResetButton(HotkeyBox box, HotkeyGesture fallback)
    {
        var button = Dlg.SmallButton("Reset");
        button.Margin = new Padding(6, 0, 0, 0);
        button.Height = 24;
        button.Click += (_, _) => box.Gesture = fallback;
        return button;
    }

    private static TableLayoutPanel HotkeyRow(Control box, Control reset)
    {
        var row = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 3, 0, 3),
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        row.Controls.Add(box, 0, 0);
        row.Controls.Add(reset, 1, 0);
        return row;
    }

    public static SettingsDialogOutcome Show(IWin32Window owner, EditorSettings settings, ThemeMode theme, SettingsDialogActions actions)
    {
        using var dlg = new SettingsDialog(settings, theme, actions);
        dlg.ShowDialog(owner);
        return dlg.Outcome;
    }

    private const string EngineHintKey =
        "Engines are assigned to your account by the server. Only the engines enabled for this account are listed.";

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ScreenTranslateHotkey.BeginEdit();
        TranslateWindowHotkey.BeginEdit();
        if (!ScreenTranslateHotkey.CurrentAvailable) ShowHotkeyConflict(_shotHotkeyHint);
        if (!TranslateWindowHotkey.CurrentAvailable) ShowHotkeyConflict(_windowHotkeyHint);
        _ = RefreshAccessAsync();
    }

    private async Task RefreshAccessAsync()
    {
        try
        {
            var result = await TranslateAccess.RefreshAsync();
            if (IsDisposed) return;
            ApplyAccessResult(result);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Options: translation access check failed.", ex);
        }
    }

    private void ApplyAccessResult(TranslateAccessResult result)
    {
        if (result.State == TranslateAccessState.Disabled)
        {
            _suppressAccessCheck = true;
            try
            {
                _translateOn.Checked = false;
                _onlineTranslateOn.Checked = false;
            }
            finally
            {
                _suppressAccessCheck = false;
            }
            SetEngineHint(result.Message.Length > 0 ? result.Message : TranslateAccess.DisabledMessage, error: true);
        }
        else if (result.State == TranslateAccessState.Enabled)
        {
            if (TranslateAccess.AvailableEngines.Count == 0)
                SetEngineHint(Loc.T("No translation engine is assigned to this account. Contact your administrator."), error: true);
            else
                ResetEngineHint();
        }
        if (result.State != TranslateAccessState.Unknown)
            FillEngineChoices(AppStore.LoadTranslateSettings().Normalized().Engine);
    }

    private static List<ComboOption> BuildEngineChoices(string? preferred)
    {
        var available = TranslateAccess.AvailableEngines;
        if (available.Count > 0)
            return available.Select(e =>
            {
                var label = TranslateEngines.NameOf(e.Id, e.Name);
                if (label.Length == 0) label = e.Id;
                return new ComboOption(e.Id, label);
            }).ToList();
        if (TranslateAccess.IsBlocked || TranslateAccess.Payload != null)
            return [new ComboOption("", "No translation engine available")];
        var normalized = TranslateAccess.NormalizeEngineId(preferred);
        if (normalized.Length > 0)
        {
            var known = TranslateEngines.NameOf(normalized);
            return [new ComboOption(normalized, known.Length > 0 ? known : normalized)];
        }
        return [new ComboOption("", "Automatic (first enabled engine)")];
    }

    private void FillEngineChoices(string? preferred)
    {
        var current = Dlg.SelectedValue<string>(_translateEngine) ?? preferred ?? "";
        var choices = BuildEngineChoices(current);
        _translateEngine.BeginUpdate();
        try
        {
            _translateEngine.Items.Clear();
            foreach (var choice in choices) _translateEngine.Items.Add(choice);
            ComboOption? match = null;
            if (TranslateAccess.AvailableEngines.Count > 0)
            {
                var resolved = TranslateAccess.ResolveEngine(current);
                match = choices.FirstOrDefault(c =>
                    string.Equals(c.Value as string, resolved, StringComparison.OrdinalIgnoreCase));
            }
            match ??= choices.FirstOrDefault(c =>
                string.Equals(c.Value as string, current, StringComparison.OrdinalIgnoreCase));
            _translateEngine.SelectedItem = match ?? choices.FirstOrDefault();
        }
        finally
        {
            _translateEngine.EndUpdate();
        }
    }

    private void OnTranslateToolToggled(CheckBox box)
    {
        if (_suppressAccessCheck || !box.Checked) return;
        TranslateAccessResult result;
        UseWaitCursor = true;
        Cursor = Cursors.Wait;
        try
        {
            result = TranslateAccess.RefreshSync(timeout: TranslateAccess.RequestTimeout);
        }
        finally
        {
            UseWaitCursor = false;
            Cursor = Cursors.Default;
        }
        if (result.State == TranslateAccessState.Enabled)
        {
            if (TranslateAccess.AvailableEngines.Count == 0)
                SetEngineHint(Loc.T("No translation engine is assigned to this account. Contact your administrator."), error: true);
            else
                ResetEngineHint();
            FillEngineChoices(AppStore.LoadTranslateSettings().Normalized().Engine);
            return;
        }
        _suppressAccessCheck = true;
        try
        {
            box.Checked = false;
        }
        finally
        {
            _suppressAccessCheck = false;
        }
        var message = result.Message.Length > 0 ? result.Message : TranslateAccess.DisabledMessage;
        SetEngineHint(message, error: true);
        FillEngineChoices(AppStore.LoadTranslateSettings().Normalized().Engine);
        NotifyTranslate(message);
    }

    private void SetEngineHint(string text, bool error)
    {
        if (_translateEngineHint == null) return;
        _translateEngineHint.Text = text;
        _translateEngineHint.ForeColor = error ? ThemeManager.Active.Danger : ThemeManager.Active.FgMuted;
    }

    private void ResetEngineHint() => SetEngineHint(Loc.T(EngineHintKey), error: false);

    private void NotifyTranslate(string message)
    {
        if (_translateNotice != null)
        {
            _translateNotice(message);
            return;
        }
        MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static void ShowHotkeyConflict(Label? hint)
    {
        if (hint == null) return;
        hint.Text = Loc.T("This shortcut is already in use by another application. Choose a different one.");
        hint.ForeColor = ThemeManager.Active.Danger;
    }

    private static void ResetHotkeyHint(Label? hint)
    {
        if (hint == null) return;
        hint.Text = Loc.T("Click the box and press a new key combination.");
        hint.ForeColor = ThemeManager.Active.FgMuted;
    }

    private void ShowShortcutInUse() =>
        MessageBox.Show(this, Loc.T("This shortcut is already in use by another application. Choose a different one."),
            Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        ScreenTranslateHotkey.EndEdit();
        TranslateWindowHotkey.EndEdit();
        base.OnFormClosed(e);
    }

    private static int ReadMinFontPt(string text)
    {
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            return TranslateSettings.DefaultMinFontPt;
        return Math.Clamp(value, TranslateSettings.MinFontPtLimit, TranslateSettings.MaxFontPtLimit);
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

        var shotGesture = _shotHotkey.Gesture;
        var windowGesture = _windowHotkey.Gesture;
        if (!shotGesture.IsValid || !windowGesture.IsValid)
        {
            MessageBox.Show(this, Loc.T("A shortcut needs Ctrl, Alt or Win plus another key."),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (shotGesture == windowGesture)
        {
            MessageBox.Show(this, Loc.T("The two shortcuts must be different."),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        var wasEnabled = ScreenTranslator.Enabled;
        var enable = _translateOn.Checked;
        if ((enable || _onlineTranslateOn.Checked) && TranslateAccess.IsBlocked)
        {
            NotifyTranslate(TranslateAccess.DisabledMessage);
            return false;
        }
        var oldShot = ScreenTranslateHotkey.Current;
        if (enable != wasEnabled) ScreenTranslator.SetEnabled(enable);
        if (!ScreenTranslateHotkey.CommitEdit(shotGesture))
        {
            if (enable != wasEnabled) ScreenTranslator.SetEnabled(wasEnabled);
            ShowShortcutInUse();
            return false;
        }
        if (!TranslateWindowHotkey.CommitEdit(windowGesture))
        {
            if (shotGesture != oldShot) ScreenTranslateHotkey.CommitEdit(oldShot);
            if (enable != wasEnabled) ScreenTranslator.SetEnabled(wasEnabled);
            ShowShortcutInUse();
            return false;
        }
        var translateSettings = new TranslateSettings(
            Dlg.SelectedValue<string>(_translateEngine) ?? "",
            Dlg.SelectedValue<string>(_translateTarget) ?? TranslateProtocol.AutoTarget,
            ReadMinFontPt(_translateFont.Text)).Normalized();
        AppStore.SaveTranslateSettings(translateSettings);
        OnlineTranslateWindow.ReloadSettings();

        var disabledTrayTools = _trayTools.Where(kv => !kv.Value.Checked).Select(kv => kv.Key).ToList();
        TrayTools.Save(disabledTrayTools);
        var disabledModules = _modules.Where(kv => !kv.Value.Checked).Select(kv => kv.Key).ToList();
        AppModules.Save(disabledModules);
        ModuleKind? doubleClick = null;
        foreach (var (kind, box) in _doubleClickTargets)
        {
            if (!box.Checked) continue;
            doubleClick = kind;
            break;
        }
        if (doubleClick is { } chosen && TrayDoubleClick.ModuleOf(chosen) is { } chosenModule &&
            disabledModules.Contains(chosenModule))
            doubleClick = null;
        TrayDoubleClick.Save(doubleClick);
        if (_remoteHideOwn != null)
        {
            var hide = _remoteHideOwn.Checked;
            var saved = _actions.GetRemoteHideOwn?.Invoke() ?? AppStore.LoadRemoteHideOwn() ?? false;
            if (hide != saved)
            {
                if (_actions.ApplyRemoteHideOwn != null) _actions.ApplyRemoteHideOwn(hide);
                else AppStore.SaveRemoteHideOwn(hide);
            }
        }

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
