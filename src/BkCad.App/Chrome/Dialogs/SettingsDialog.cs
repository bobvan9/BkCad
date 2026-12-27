// Options dialog shared by every workspace: a navigation rail on the left and
// General, Modules, Theme, Translate, 2D, 3D, PDF, PIC, Email and ERP pages on the right.

using System.Globalization;
using BkCad.App.Erp;
using BkCad.App.Mail;
using BkCad.App.Remote;
using BkCad.App.Roam;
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
    Func<bool>? GetAutoStart = null,
    Func<bool, bool>? SetAutoStart = null,
    Func<ErpThemeSettings>? GetErpTheme = null,
    Func<ErpThemeSettings, bool>? SetErpTheme = null,
    Func<IReadOnlyDictionary<ModuleKind, int>, bool>? SaveIdleTabMinutes = null,
    Func<IReadOnlyDictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>>, bool>? SaveModuleShortcuts = null,
    Func<bool>? GetTranslateService = null,
    Func<bool, bool>? SetTranslateService = null,
    Action<StartupWindowSettings>? ApplyStartupWindow = null);

internal sealed class SettingsDialog : ShellDialog
{
    private readonly SettingsDialogActions _actions;
    private readonly RadioButton _system, _light, _dark;
    private readonly RadioButton _langEn, _langZh;
    private readonly CheckBox _autoStart;
    private readonly bool _autoStartInitial;
    private readonly CheckBox _translateService;
    private readonly bool _translateServiceInitial;
    private readonly RadioButton _startupPercent, _startupMaximized, _startupTray;
    private readonly RadioButton _startupApplyNow, _startupApplyNextLaunch;
    private readonly TextBox _startupWidth, _startupHeight;
    private readonly Label _startupSizeLabel;
    private readonly StartupWindowSettings _startupInitial;
    private bool _startupApplyChoiceChanged;
    private StartupWindowSettings? _startupWindowToApply;
    internal StartupWindowSettings? StartupWindowToApply => _startupWindowToApply;
    private readonly Dictionary<AppModule, CheckBox> _modules = new();
    private readonly Dictionary<ModuleKind, TextBox> _idleTabMinutes = new();
    private readonly Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyBox>> _shortcutBoxes = new();
    private readonly Dictionary<ModuleKind, int> _moduleTabIndex = new();
    private readonly TextBox _pdfSaveDirectory;
    private readonly Label? _pdfSaveHint;
    private readonly Dictionary<TrayTool, CheckBox> _trayTools = new();
    private readonly Dictionary<TraySingleClickTarget, RadioButton> _singleClickTargets = new();
    private readonly Dictionary<string, RadioButton> _doubleClickTargets = new();
    private const string DoubleClickMainWindow = "MainWindow";
    private readonly HotkeyBox _shotHotkey, _windowHotkey, _screenshotHotkey;
    private readonly Button _downloadCloud, _uploadCloud;
    private readonly Button _resetShotHotkey, _resetWindowHotkey, _resetScreenshotHotkey;
    private readonly Label? _syncHint;
    private readonly List<Control> _translateGateControls = new();
    private bool _sessionEventsHooked;
    private bool _gateTipVisible;
    private readonly Label? _shotHotkeyHint, _windowHotkeyHint, _screenshotHotkeyHint;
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
    private readonly MailAccountsPanel _mailPanel;
    private readonly MailPreferencesPanel _mailPrefsPanel;
    private readonly CheckBox _erpFollow;
    private readonly ComboBox _erpLight, _erpDark;
    private readonly ErpThemeSettings _erpInitial;
    private readonly SettingsFrame _frame;
    private readonly int _pdfTabIndex;
    private readonly int _mailTabIndex;

    internal SettingsDialogOutcome Outcome { get; private set; }

    private SettingsDialog(EditorSettings s, ThemeMode theme, SettingsDialogActions actions)
        : base("Options", 580)
    {
        _actions = actions;
        var savedShortcuts = AppStore.LoadModuleShortcuts();
        var t = ThemeManager.Active;
        BackColor = t.BgApp;
        ForeColor = t.Fg;

        // General: language, startup, feature modules, tray behavior and cloud sync.
        _langEn = Dlg.Radio("English", Loc.Current == Lang.En);
        _langZh = Dlg.Radio("简体中文", Loc.Current == Lang.Zh);
        var langRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0) };
        langRow.Controls.Add(_langEn);
        langRow.Controls.Add(_langZh);
        var langHint = SettingsUi.Hint("Takes effect when you click OK.", SettingsUi.CardInnerWidth);

        var autoStartInitial = actions.GetAutoStart?.Invoke() ?? AutoStart.IsEnabled();
        _autoStart = Dlg.Check("Start with Windows", autoStartInitial);
        _autoStartInitial = autoStartInitial;
        var autoStartHint = SettingsUi.Hint("Launch BkCad automatically when you sign in to Windows.", SettingsUi.CardInnerWidth, 20);
        var translateServiceInitial = actions.GetTranslateService?.Invoke() ?? AppStore.LoadTranslateServiceEnabled();
        _translateService = Dlg.Check("Run translation as a background service", translateServiceInitial);
        _translateServiceInitial = translateServiceInitial;
        var translateServiceHint = SettingsUi.Hint("Keep translation shortcuts working in the background after BkCad exits.", SettingsUi.CardInnerWidth, 20);

        _startupInitial = AppStore.LoadStartupWindow().Normalized();
        var physical = Screen.PrimaryPhysicalSize();
        var resolutionLabel = Dlg.Label(Loc.F("Screen resolution: {0} × {1}", physical.Width, physical.Height));
        resolutionLabel.Margin = new Padding(0, 0, 0, 4);
        _startupPercent = Dlg.Radio("By screen percentage", _startupInitial.Mode == StartupWindowMode.Percent);
        _startupMaximized = Dlg.Radio("Maximized", _startupInitial.Mode == StartupWindowMode.Maximized);
        _startupTray = Dlg.Radio("Minimized to the tray", _startupInitial.Mode == StartupWindowMode.MinimizedToTray);
        var startupModeRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            WrapContents = true,
            Margin = new Padding(0, 2, 0, 4),
        };
        startupModeRow.Controls.Add(_startupPercent);
        startupModeRow.Controls.Add(_startupMaximized);
        startupModeRow.Controls.Add(_startupTray);
        _startupWidth = Dlg.Input(FormatPercent(_startupInitial.WidthPercent), 110);
        _startupWidth.Margin = new Padding(0, 2, 12, 2);
        _startupHeight = Dlg.Input(FormatPercent(_startupInitial.HeightPercent), 110);
        _startupHeight.Margin = new Padding(0, 2, 0, 2);
        var widthCaption = Dlg.Label("Width", muted: true);
        widthCaption.Margin = new Padding(0, 6, 8, 0);
        var heightCaption = Dlg.Label("Height", muted: true);
        heightCaption.Margin = new Padding(0, 6, 8, 0);
        var startupPercentRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            WrapContents = false,
            Margin = new Padding(0),
        };
        startupPercentRow.Controls.Add(widthCaption);
        startupPercentRow.Controls.Add(_startupWidth);
        startupPercentRow.Controls.Add(heightCaption);
        startupPercentRow.Controls.Add(_startupHeight);
        var startupPercentField = SettingsUi.Field("Percentage (%)", startupPercentRow, null, out _);
        _startupSizeLabel = Dlg.Label("", muted: true);
        _startupSizeLabel.Margin = new Padding(0, 2, 0, 2);
        _startupApplyNow = Dlg.Radio("Apply now (adjust the current window)", true);
        _startupApplyNextLaunch = Dlg.Radio("On next app launch (keep the current window unchanged)", false);
        var startupApplyLabel = Dlg.Label("When to apply", muted: true);
        startupApplyLabel.Margin = new Padding(0, 0, 0, 2);
        var startupApplyRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 2),
        };
        startupApplyRow.Controls.Add(_startupApplyNow);
        startupApplyRow.Controls.Add(_startupApplyNextLaunch);
        _startupApplyNow.CheckedChanged += (_, _) => _startupApplyChoiceChanged = true;
        _startupApplyNextLaunch.CheckedChanged += (_, _) => _startupApplyChoiceChanged = true;
        var startupWindowHint = SettingsUi.Hint(
            "Used when BkCad opens its main window. Minimized to the tray applies only when no file is opened; files opened from Explorer or the command line still open a window. The BK2D editor follows the same percentage. If the percentage is smaller than the minimum window size, the window opens at the minimum size instead.",
            SettingsUi.CardInnerWidth);
        _startupPercent.CheckedChanged += (_, _) => UpdateStartupWindowControls();
        _startupMaximized.CheckedChanged += (_, _) => UpdateStartupWindowControls();
        _startupTray.CheckedChanged += (_, _) => UpdateStartupWindowControls();
        _startupWidth.TextChanged += (_, _) => UpdateStartupWindowPreview();
        _startupHeight.TextChanged += (_, _) => UpdateStartupWindowPreview();
        UpdateStartupWindowControls();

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
        var moduleHint = SettingsUi.Hint("Turned-off modules are hidden from the workspace switch, the start page, the tray menu and file opening.", SettingsUi.CardInnerWidth);
        _translateOn = Dlg.Check("Enable screen translate", ScreenTranslator.EnabledByUser);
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
        var toolHint = SettingsUi.Hint("Turned-off tools are hidden from the tray menu; the start page keeps its buttons and still opens them.", SettingsUi.CardInnerWidth);
        _screenshotHotkey = NewHotkeyBox(ScreenshotHotkey.Current, ScreenshotHotkey.Default);
        _resetScreenshotHotkey = NewHotkeyResetButton(_screenshotHotkey, ScreenshotHotkey.Default);
        _screenshotHotkey.GestureChanged += (_, _) => ResetHotkeyHint(_screenshotHotkeyHint);
        var singleTargetGrid = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 2, 0, 0),
        };
        for (var c = 0; c < 3; c++) singleTargetGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        singleTargetGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        singleTargetGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        singleTargetGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var singleTargetIndex = 0;
        var singleClickTarget = TraySingleClick.ResolveTarget();
        foreach (var target in TraySingleClick.All)
        {
            if (TraySingleClick.WorkspaceOf(target) == ModuleKind.Remote && !RemoteComponent.IsInstalled) continue;
            var available = TraySingleClick.IsAvailable(target);
            var radio = Dlg.Radio(TraySingleClick.Label(target), available && target == singleClickTarget);
            radio.Enabled = available;
            radio.Margin = new Padding(0, 2, 8, 2);
            _singleClickTargets[target] = radio;
            singleTargetGrid.Controls.Add(radio, singleTargetIndex % 3, singleTargetIndex / 3);
            singleTargetIndex++;
        }
        var singleClickHint = SettingsUi.Hint("Choose what a single click opens: the most recent window, the main window, or a workspace.", SettingsUi.CardInnerWidth);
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
        var doubleClickTarget = TrayDoubleClick.Target is { } configured && TrayDoubleClick.IsAvailable(configured)
            ? configured
            : (ModuleKind?)null;
        var mainRadio = Dlg.Radio("Main window", doubleClickTarget == null);
        mainRadio.Margin = new Padding(0, 2, 8, 2);
        _doubleClickTargets[DoubleClickMainWindow] = mainRadio;
        targetGrid.Controls.Add(mainRadio, targetIndex % 3, targetIndex / 3);
        targetIndex++;
        foreach (var kind in TrayDoubleClick.All)
        {
            if (kind == ModuleKind.Remote && !RemoteComponent.IsInstalled) continue;
            var available = TrayDoubleClick.IsAvailable(kind);
            var radio = Dlg.Radio(TrayDoubleClick.Label(kind), available && doubleClickTarget == kind);
            radio.Enabled = available;
            radio.Margin = new Padding(0, 2, 8, 2);
            _doubleClickTargets[kind.ToString()] = radio;
            targetGrid.Controls.Add(radio, targetIndex % 3, targetIndex / 3);
            targetIndex++;
        }
        foreach (var (module, moduleCheck) in _modules)
        {
            moduleCheck.CheckedChanged += (_, _) => SyncDoubleClickTargets(module);
            moduleCheck.CheckedChanged += (_, _) => SyncSingleClickTargets(module);
        }
        var doubleClickHint = SettingsUi.Hint("Choose what a double click opens: the main window or a workspace.", SettingsUi.CardInnerWidth);
        _downloadCloud = Dlg.SmallButton("Download cloud settings");
        _downloadCloud.Click += (_, _) =>
        {
            if (!ErpSessionUi.Connected) return;
            Outcome = SettingsDialogOutcome.DownloadCloud;
            DialogResult = DialogResult.Cancel;
        };
        _uploadCloud = Dlg.SmallButton("Upload local settings to cloud");
        _uploadCloud.Click += (_, _) =>
        {
            if (!ErpSessionUi.Connected) return;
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
            Margin = new Padding(0),
        };
        syncRow.Controls.Add(_downloadCloud);
        syncRow.Controls.Add(_uploadCloud);
        _syncHint = SettingsUi.Hint(CloudSyncHint, SettingsUi.CardInnerWidth);
        var pageGeneral = SettingsUi.Page(
            SettingsUi.PageHeader("General", "Language, startup and cloud configuration."),
            SettingsUi.Card("Language", langRow, langHint),
            SettingsUi.Card("Startup", _autoStart, autoStartHint, _translateService, translateServiceHint),
            SettingsUi.Card("Startup window", resolutionLabel, startupModeRow, startupPercentField, _startupSizeLabel,
                SettingsUi.Divider(8, 8), startupApplyLabel, startupApplyRow, startupWindowHint),
            SettingsUi.Card("Cloud configuration", syncRow, _syncHint));
        var pageModules = SettingsUi.Page(
            SettingsUi.PageHeader("Modules", "Modules, tray menu and tray click behavior."),
            SettingsUi.Card("Modules", moduleGrid, moduleHint),
            SettingsUi.Card("Tray menu", toolGrid, toolHint),
            SettingsUi.Card("Single-click tray icon opens", singleTargetGrid, singleClickHint),
            SettingsUi.Card("Double-click tray icon opens", targetGrid, doubleClickHint));

        // Theme.
        _system = Dlg.Radio("System", theme == BkCad.App.Chrome.ThemeMode.System);
        _light = Dlg.Radio("Light", theme == BkCad.App.Chrome.ThemeMode.Light);
        _dark = Dlg.Radio("Dark", theme == BkCad.App.Chrome.ThemeMode.Dark);
        var themeRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0) };
        foreach (var rb in new[] { _system, _light, _dark }) themeRow.Controls.Add(rb);
        var themeHint = SettingsUi.Hint("System follows the device setting.", SettingsUi.CardInnerWidth);
        var pageTheme = SettingsUi.Page(
            SettingsUi.PageHeader("Theme", "Choose how the application window looks."),
            SettingsUi.Card("Theme", themeRow, themeHint));

        // Translate: defaults, engines and the two global shortcuts.
        var translate = AppStore.LoadTranslateSettings().Normalized();
        var targetChoices = new List<ComboOption> { new(TranslateProtocol.AutoTarget, TranslateProtocol.AutoTargetKey) };
        foreach (var language in TranslateProtocol.Languages)
            targetChoices.Add(new ComboOption(language.Code, language.Name));
        _translateTarget = Dlg.Combo(targetChoices, translate.Target);
        _translateEngine = Dlg.Combo(Array.Empty<ComboOption>(), null);
        FillEngineChoices(translate.Engine);
        _translateFont = Dlg.Input(translate.MinFontPt.ToString(CultureInfo.InvariantCulture), 120);

        _shotHotkey = NewHotkeyBox(ScreenTranslateHotkey.Current, ScreenTranslateHotkey.Default);
        _resetShotHotkey = NewHotkeyResetButton(_shotHotkey, ScreenTranslateHotkey.Default);
        _shotHotkey.GestureChanged += (_, _) => ResetHotkeyHint(_shotHotkeyHint);
        _windowHotkey = NewHotkeyBox(TranslateWindowHotkey.Current, TranslateWindowHotkey.Default);
        _resetWindowHotkey = NewHotkeyResetButton(_windowHotkey, TranslateWindowHotkey.Default);
        _windowHotkey.GestureChanged += (_, _) => ResetHotkeyHint(_windowHotkeyHint);
        var pageTranslate = SettingsUi.Page(
            SettingsUi.PageHeader("Translate", "Screen translation defaults and global shortcuts."),
            SettingsUi.Card("Translation defaults",
                SettingsUi.Field("Default target language", _translateTarget,
                    "Auto translates Chinese into English and other languages into Chinese.", out _),
                SettingsUi.Field("Default engine", _translateEngine, EngineHintKey, out _translateEngineHint),
                SettingsUi.Field("Minimum font size (pt)", _translateFont,
                    "Overlay text grows to fill the selected area and shrinks to this size before scrolling.", out _, fill: false)),
            SettingsUi.Card("Global shortcuts",
                SettingsUi.Field("Screenshot translate shortcut", HotkeyRow(_shotHotkey, _resetShotHotkey),
                    "Click the box and press a new key combination.", out _shotHotkeyHint),
                SettingsUi.Field("Translation window shortcut", HotkeyRow(_windowHotkey, _resetWindowHotkey),
                    "Click the box and press a new key combination.", out _windowHotkeyHint),
                SettingsUi.Hint("Both shortcuts need Ctrl, Alt or Win and are reserved for translation while the feature is on.", SettingsUi.CardInnerWidth)));

        // 2D: editor interaction and display settings.
        _trackpad = Dlg.Check("Two-finger scroll pans (pinch or Ctrl+scroll zooms)", s.TrackpadPan);
        _selPrev = Dlg.Check("Highlight objects under the cursor", s.SelPreview);
        _grip = Dlg.Input(s.GripSize.ToString("0.####", CultureInfo.InvariantCulture), 120);
        _ucs = Dlg.Check("Show the coordinate system icon", s.ShowUcs);
        _cmd = Dlg.Check("Show the command line", s.ShowCmdLine);
        var openDrafting = Dlg.SmallButton("Drafting settings...");
        openDrafting.Click += (_, _) => _actions.OpenDrafting(this);
        var draftingRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, WrapContents = false, Margin = new Padding(0) };
        draftingRow.Controls.Add(openDrafting);
        var draftingHint = SettingsUi.Hint("Object snap, snap and grid, polar tracking and dynamic input.", SettingsUi.CardInnerWidth);
        var page2D = SettingsUi.Page(
            SettingsUi.PageHeader("2D", "Drawing editor interaction and display."),
            SettingsUi.Card("Interaction",
                _trackpad,
                _selPrev,
                SettingsUi.Field("Grip size (px)", _grip, null, out _, fill: false)),
            SettingsUi.Card("Display", _ucs, _cmd),
            SettingsUi.Card("Drafting aids", draftingRow, draftingHint),
            ModuleShortcutsCard(ModuleKind.TwoD, savedShortcuts),
            IdleTabsCard(ModuleKind.TwoD));

        // 3D: default units, image quality and zoom direction.
        var threeD = actions.GetThreeD();
        _units = Dlg.Combo(
            Units.UNIT_SYSTEMS.Values.Select(u => new ComboOption(u.Id.ToString(), u.Label)),
            threeD.DefaultUnits);
        _quality = Dlg.Combo(new[]
        {
            new ComboOption(0, "Fast (coarse tessellation)"),
            new ComboOption(1, "Normal"),
            new ComboOption(2, "Fine (smooth curves)"),
        }, threeD.Quality);
        _zoom = Dlg.Check("Reverse mouse wheel zoom direction", threeD.InvertZoom);
        var page3D = SettingsUi.Page(
            SettingsUi.PageHeader("3D", "Default units, image quality and zoom direction."),
            SettingsUi.Card("Display",
                SettingsUi.Field("Default units", _units, null, out _),
                SettingsUi.Field("Image quality", _quality, null, out _),
                _zoom),
            ModuleShortcutsCard(ModuleKind.ThreeD, savedShortcuts),
            IdleTabsCard(ModuleKind.ThreeD));

        // PDF: save folder for documents without a local file, plus tab lifetime.
        _pdfSaveDirectory = Dlg.Input(AppStore.LoadPdfSaveDirectory());
        var browsePdfFolder = Dlg.SmallButton("Browse...");
        browsePdfFolder.Margin = new Padding(6, 3, 0, 3);
        browsePdfFolder.Click += (_, _) => PickPdfSaveDirectory();
        var pdfFolderRow = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        pdfFolderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pdfFolderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pdfFolderRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _pdfSaveDirectory.Dock = DockStyle.Fill;
        pdfFolderRow.Controls.Add(_pdfSaveDirectory, 0, 0);
        pdfFolderRow.Controls.Add(browsePdfFolder, 1, 0);
        var pdfSaveField = SettingsUi.Field("Default save folder", pdfFolderRow,
            PdfSaveDirectoryHint, out var pdfSaveHint);
        _pdfSaveHint = pdfSaveHint;
        _pdfSaveDirectory.TextChanged += (_, _) => ResetPdfSaveHint();
        var pagePdf = SettingsUi.Page(
            SettingsUi.PageHeader("PDF", "PDF save folder, tabs and windows."),
            SettingsUi.Card("Save location", pdfSaveField),
            ModuleShortcutsCard(ModuleKind.Pdf, savedShortcuts),
            IdleTabsCard(ModuleKind.Pdf));
        var pagePic = SettingsUi.Page(
            SettingsUi.PageHeader("PIC", "Picture tabs, windows and screenshot shortcut."),
            SettingsUi.Card("Screenshot",
                SettingsUi.Field("Screenshot shortcut", HotkeyRow(_screenshotHotkey, _resetScreenshotHotkey),
                    "Capture an area, copy it to the clipboard and open it for editing in PIC. Click the box and press a new key combination.",
                    out _screenshotHotkeyHint)),
            ModuleShortcutsCard(ModuleKind.Pic, savedShortcuts),
            IdleTabsCard(ModuleKind.Pic));

        // Email: mailbox accounts and local storage beside the display and writing preferences.
        _mailPanel = new MailAccountsPanel(actions.MailBook, actions.MailStorage, SettingsUi.MailCardInnerWidth, cards: true);
        _mailPrefsPanel = new MailPreferencesPanel(actions.MailPreferences, SettingsUi.MailCardInnerWidth, cards: true);
        var mailColumns = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        mailColumns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        mailColumns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        mailColumns.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _mailPanel.Margin = new Padding(0, 0, 6, 0);
        _mailPrefsPanel.Margin = new Padding(6, 0, 0, 0);
        mailColumns.Controls.Add(_mailPanel, 0, 0);
        mailColumns.Controls.Add(_mailPrefsPanel, 1, 0);
        var pageEmail = SettingsUi.Page(
            SettingsUi.PageHeader("Email", "Mailbox accounts, local storage and writing preferences."),
            SettingsUi.NoticeCard("shield", "Server mail is never deleted",
                "BkCad never deletes messages on the mail server. Moving a message to Trash only moves it into the server's Trash folder; to remove mail for good, empty Trash in your mail provider's own app or web page."),
            mailColumns,
            ModuleShortcutsCard(ModuleKind.Mail, savedShortcuts));

        // ERP: mirror BkCad's light/dark appearance with an ERP theme.
        _erpInitial = (actions.GetErpTheme?.Invoke() ?? ErpThemeStore.Load()).Normalized();
        var erpThemeChoices = ErpThemes.All
            .Select(t => new ComboOption(t, ErpThemes.Label(t)))
            .ToList();
        _erpFollow = Dlg.Check("Follow the BkCad theme", _erpInitial.FollowAppTheme);
        _erpLight = Dlg.Combo(erpThemeChoices, _erpInitial.LightTheme);
        _erpDark = Dlg.Combo(erpThemeChoices, _erpInitial.DarkTheme);
        _erpFollow.CheckedChanged += (_, _) => SyncErpCombos();
        SyncErpCombos();
        var erpHint = SettingsUi.Hint(
            "When BkCad switches between light and dark, the ERP workspace applies the matching ERP theme. By default light mode uses Minimal grey and dark mode uses Starry black; choose any ERP theme above to change that. Turn off the checkbox to keep the theme picked inside ERP.",
            SettingsUi.CardInnerWidth);
        var pageErp = SettingsUi.Page(
            SettingsUi.PageHeader("ERP", "Match the ERP system theme to the BkCad window."),
            SettingsUi.Card("Theme sync",
                _erpFollow,
                SettingsUi.Field("Light mode theme", _erpLight, null, out _),
                SettingsUi.Field("Dark mode theme", _erpDark, null, out _),
                erpHint),
            ModuleShortcutsCard(ModuleKind.Erp, savedShortcuts));

        var workHeight = Screen.PrimaryScreen?.WorkingArea.Height ?? 900;
        var frameHeight = Math.Clamp(workHeight - 190, 420, 680);
        _frame = new SettingsFrame(SettingsUi.FrameWidth, frameHeight);
        _frame.AddPage("General", "sliders", pageGeneral);
        _frame.AddPage("Modules", "grid-3x3", pageModules);
        _frame.AddPage("Theme", "palette", pageTheme);
        _frame.AddPage("Translate", "languages", pageTranslate);
        _moduleTabIndex[ModuleKind.TwoD] = _frame.TabCount;
        _frame.AddPage("2D", "ruler", page2D);
        _moduleTabIndex[ModuleKind.ThreeD] = _frame.TabCount;
        _frame.AddPage("3D", "layers", page3D);
        _pdfTabIndex = _frame.TabCount;
        _moduleTabIndex[ModuleKind.Pdf] = _pdfTabIndex;
        _frame.AddPage("PDF", "file-text", pagePdf);
        _moduleTabIndex[ModuleKind.Pic] = _frame.TabCount;
        _frame.AddPage("PIC", "image", pagePic);
        _mailTabIndex = _frame.TabCount;
        _moduleTabIndex[ModuleKind.Mail] = _mailTabIndex;
        _frame.AddPage("Email", "mail", pageEmail);
        _moduleTabIndex[ModuleKind.Erp] = _frame.TabCount;
        _frame.AddPage("ERP", "globe", pageErp);
        Add(_frame);
        _translateGateControls.AddRange(new Control[]
        {
            _translateOn, _onlineTranslateOn, _translateTarget, _translateEngine, _translateFont,
            _shotHotkey, _windowHotkey, _resetShotHotkey, _resetWindowHotkey,
        });
        MouseMove += OnGateMouseMove;
        MouseLeave += OnGateMouseLeave;
        ApplySessionState();

        Action("Cancel", primary: false);
        Action("OK", primary: true, Apply);
    }

    private void SyncErpCombos()
    {
        _erpLight.Enabled = _erpFollow.Checked;
        _erpDark.Enabled = _erpFollow.Checked;
    }

    private void SyncSingleClickTargets(AppModule module)
    {
        if (!_modules.TryGetValue(module, out var moduleCheck)) return;
        foreach (var (target, radio) in _singleClickTargets)
        {
            if (TraySingleClick.ModuleOf(target) != module) continue;
            var enabled = moduleCheck.Checked &&
                          (target != TraySingleClickTarget.Remote || RemoteComponent.IsInstalled);
            radio.Enabled = enabled;
            if (!enabled && radio.Checked &&
                _singleClickTargets.TryGetValue(TraySingleClickTarget.RecentWindow, out var recent))
                recent.Checked = true;
        }
    }

    private void SyncDoubleClickTargets(AppModule module)
    {
        if (!_modules.TryGetValue(module, out var moduleCheck)) return;
        foreach (var (key, radio) in _doubleClickTargets)
        {
            if (!Enum.TryParse<ModuleKind>(key, out var target) || TrayDoubleClick.ModuleOf(target) != module) continue;
            var enabled = moduleCheck.Checked && (target != ModuleKind.Remote || RemoteComponent.IsInstalled);
            radio.Enabled = enabled;
            if (!enabled && radio.Checked &&
                _doubleClickTargets.TryGetValue(DoubleClickMainWindow, out var main))
                main.Checked = true;
        }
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

    public static SettingsDialogOutcome Show(IWin32Window? owner, EditorSettings settings, ThemeMode theme, SettingsDialogActions actions)
    {
        using var dlg = new SettingsDialog(settings, theme, actions);
        if (owner == null) dlg.StartPosition = FormStartPosition.CenterScreen;
        dlg.ShowDialog(owner);
        if (dlg.StartupWindowToApply is { } startupWindow)
            actions.ApplyStartupWindow?.Invoke(startupWindow);
        return dlg.Outcome;
    }

    private const string CloudSyncHint =
        "Download replaces this computer's settings with the cloud copy; upload overwrites the cloud copy. Settings are only uploaded or downloaded when you click these buttons.";

    private const string PdfSaveDirectoryHint =
        "A PDF opened from this computer saves beside its original file. A PDF opened from an online address or not yet saved uses this folder. Defaults to the Desktop.";

    private const string EngineHintKey =
        "Engines are assigned to your account by the server. Only the engines enabled for this account are listed.";

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (!_sessionEventsHooked)
        {
            RoamService.Shared.SessionChanged += OnRoamSessionChanged;
            _sessionEventsHooked = true;
        }
        ScreenshotHotkey.BeginEdit();
        ScreenTranslateHotkey.BeginEdit();
        TranslateWindowHotkey.BeginEdit();
        ApplySessionState();
        if (!ScreenshotHotkey.CurrentAvailable) ShowHotkeyConflict(_screenshotHotkeyHint);
        if (ErpSessionUi.Connected)
        {
            if (!ScreenTranslateHotkey.CurrentAvailable) ShowHotkeyConflict(_shotHotkeyHint);
            if (!TranslateWindowHotkey.CurrentAvailable) ShowHotkeyConflict(_windowHotkeyHint);
            _ = RefreshAccessAsync();
        }
    }

    private void OnRoamSessionChanged(bool connected, string username)
    {
        if (IsDisposed) return;
        try
        {
            if (InvokeRequired)
            {
                BeginInvoke((Action)HandleSessionChanged);
                return;
            }
        }
        catch (InvalidOperationException)
        {
            return;
        }
        HandleSessionChanged();
    }

    private void HandleSessionChanged()
    {
        if (IsDisposed) return;
        ApplySessionState();
        if (ErpSessionUi.Connected) _ = RefreshAccessAsync();
    }

    private void ApplySessionState()
    {
        if (IsDisposed) return;
        var connected = ErpSessionUi.Connected;
        HideGateTip();
        foreach (var control in _translateGateControls) control.Enabled = connected;
        _downloadCloud.Enabled = connected;
        _uploadCloud.Enabled = connected;
        if (_syncHint != null)
        {
            _syncHint.Text = connected ? Loc.T(CloudSyncHint) : ErpSessionUi.RoamHint;
            _syncHint.ForeColor = ThemeManager.Active.FgMuted;
        }
        if (connected)
        {
            ResetEngineHint();
            FillEngineChoices(AppStore.LoadTranslateSettings().Normalized().Engine);
        }
        else
        {
            SetEngineHint(ErpSessionUi.TranslationHint, error: false);
        }
    }

    private void OnGateMouseMove(object? sender, MouseEventArgs e)
    {
        if (IsDisposed || ErpSessionUi.Connected)
        {
            HideGateTip();
            return;
        }
        var screen = PointToScreen(e.Location);
        var hit = GateControlAt(screen);
        if (hit == null)
        {
            HideGateTip();
            return;
        }
        ShowGateTip(hit, screen);
    }

    private void OnGateMouseLeave(object? sender, EventArgs e) => HideGateTip();

    private void HideGateTip()
    {
        if (!_gateTipVisible) return;
        _gateTipVisible = false;
        Tooltips.Hide();
    }

    private Control? GateControlAt(Point screenPoint)
    {
        foreach (var control in _translateGateControls)
            if (Hits(control, screenPoint)) return control;
        if (Hits(_downloadCloud, screenPoint)) return _downloadCloud;
        if (Hits(_uploadCloud, screenPoint)) return _uploadCloud;
        return null;

        // Disabled WPF controls never receive pointer events; hit-test their screen rectangles from the form.
        static bool Hits(Control control, Point screenPoint) =>
            control.Enabled is false && control.Visible && control.IsVisible &&
            control.RectangleToScreen(control.ClientRectangle).Contains(screenPoint);
    }

    private void ShowGateTip(Control control, Point screenPoint)
    {
        if (IsDisposed || ErpSessionUi.Connected)
        {
            HideGateTip();
            return;
        }
        var title = _translateGateControls.Contains(control)
            ? control switch
            {
                Button or CheckBox => control.Text,
                HotkeyBox => Loc.T("Shortcut"),
                _ => Loc.T("Translation"),
            }
            : control.Text;
        var hint = _translateGateControls.Contains(control) ? ErpSessionUi.TranslationHint : ErpSessionUi.RoamHint;
        _gateTipVisible = true;
        Tooltips.Hover(this, new TipSpec(title, hint), screenPoint);
    }

    private async Task RefreshAccessAsync()
    {
        if (!ErpSessionUi.Connected) return;
        try
        {
            var result = await TranslateAccess.RefreshAsync();
            if (IsDisposed || !ErpSessionUi.Connected) return;
            ApplyAccessResult(result);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Options: translation access check failed.", ex);
        }
    }

    private void ApplyAccessResult(TranslateAccessResult result)
    {
        if (!ErpSessionUi.Connected) return;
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
        if (!ErpSessionUi.Connected) return;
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

    private static void ShowHotkeyConflict(Label? hint, string? owner = null)
    {
        if (hint == null) return;
        hint.Text = owner == null
            ? Loc.T("This shortcut is already in use by another application. Choose a different one.")
            : Loc.F("This shortcut is already in use by {0}. Choose a different one.", owner);
        hint.ForeColor = ThemeManager.Active.Danger;
    }

    private static void ResetHotkeyHint(Label? hint)
    {
        if (hint == null) return;
        hint.Text = Loc.T("Click the box and press a new key combination.");
        hint.ForeColor = ThemeManager.Active.FgMuted;
    }

    private void ShowShortcutInUse(HotkeyGesture gesture, Label? hint)
    {
        var owner = HotkeyConflictDialog.Show(this, gesture);
        ShowHotkeyConflict(hint, owner?.Label);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (_sessionEventsHooked)
        {
            RoamService.Shared.SessionChanged -= OnRoamSessionChanged;
            _sessionEventsHooked = false;
        }
        ScreenshotHotkey.EndEdit();
        ScreenTranslateHotkey.EndEdit();
        TranslateWindowHotkey.EndEdit();
        HideGateTip();
        base.OnFormClosed(e);
    }

    private static int ReadMinFontPt(string text)
    {
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            return TranslateSettings.DefaultMinFontPt;
        return Math.Clamp(value, TranslateSettings.MinFontPtLimit, TranslateSettings.MaxFontPtLimit);
    }

    private void PickPdfSaveDirectory()
    {
        var initial = _pdfSaveDirectory.Text.Trim();
        if (initial.Length > 0)
        {
            if (AppStore.TryNormalizePdfSaveDirectory(initial, out var normalized)) initial = normalized;
            else initial = "";
        }
        if (initial.Length == 0 || !Directory.Exists(initial))
        {
            var desktop = AppStore.DefaultPdfSaveDirectory;
            initial = Directory.Exists(desktop) ? desktop : AppStore.Dir;
        }
        using var folder = new FolderBrowserDialog
        {
            Description = Loc.T("Choose the default folder for saving PDFs"),
            UseDescriptionForTitle = true,
            SelectedPath = initial,
        };
        if (folder.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(folder.SelectedPath))
        {
            _pdfSaveDirectory.Text = folder.SelectedPath;
            ResetPdfSaveHint();
        }
    }

    private void ResetPdfSaveHint()
    {
        if (_pdfSaveHint == null) return;
        _pdfSaveHint.Text = Loc.T(PdfSaveDirectoryHint);
        _pdfSaveHint.ForeColor = ThemeManager.Active.FgMuted;
    }

    private void ShowPdfSaveError(string error)
    {
        if (_pdfSaveHint != null)
        {
            _pdfSaveHint.Text = error;
            _pdfSaveHint.ForeColor = ThemeManager.Active.Danger;
        }
        _frame.Select(_pdfTabIndex);
    }

    private SettingsCard ModuleShortcutsCard(
        ModuleKind module,
        IReadOnlyDictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>> saved)
    {
        var boxes = new Dictionary<ModuleShortcutAction, HotkeyBox>();
        _shortcutBoxes[module] = boxes;
        var rows = new List<Control>();
        saved.TryGetValue(module, out var current);
        foreach (var action in ModuleShortcuts.ActionsFor(module))
        {
            var fallback = ModuleShortcuts.Default(module, action);
            var gesture = current != null && current.TryGetValue(action, out var configured) && configured.IsValid
                ? configured
                : fallback;
            var box = NewHotkeyBox(gesture, fallback);
            boxes[action] = box;
            rows.Add(SettingsUi.Field(ModuleShortcuts.Label(action), HotkeyRow(box, NewHotkeyResetButton(box, fallback)),
                null, out _));
        }
        rows.Add(SettingsUi.Hint(
            "Click the box and press a new key combination. Reset restores the default; shortcuts in one module must be different.",
            SettingsUi.CardInnerWidth));
        return SettingsUi.Card("Shortcuts", rows.ToArray());
    }

    private SettingsCard IdleTabsCard(ModuleKind module)
    {
        var minutes = AppStore.LoadIdleTabMinutes(module);
        var box = Dlg.Input(minutes.ToString(CultureInfo.InvariantCulture), 120);
        _idleTabMinutes[module] = box;
        return SettingsUi.Card("Tabs",
            SettingsUi.Field("Auto-close inactive tabs (minutes)", box,
                "Tabs that have not been active for this many minutes close automatically to save memory. Set 0 to keep them open; tabs with unsaved changes are never closed automatically.",
                out _, fill: false));
    }

    private static int ReadIdleTabMinutes(string text)
    {
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes))
            return AppStore.DefaultIdleTabMinutes;
        return AppStore.NormalizeIdleTabMinutes(minutes);
    }

    private static string FormatPercent(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static bool TryParseStartupPercent(string text, out double percent) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out percent) &&
        double.IsFinite(percent) &&
        percent >= StartupWindowSettings.MinPercent &&
        percent <= StartupWindowSettings.MaxPercent;

    private void UpdateStartupWindowControls()
    {
        var editPercent = _startupPercent.Checked;
        _startupWidth.Enabled = editPercent;
        _startupHeight.Enabled = editPercent;
        UpdateStartupWindowPreview();
    }

    private void UpdateStartupWindowPreview()
    {
        if (_startupMaximized.Checked)
        {
            _startupSizeLabel.Text = Loc.T("Starts maximized.");
            return;
        }
        if (_startupTray.Checked)
        {
            _startupSizeLabel.Text = Loc.T("Starts minimized to the tray.");
            return;
        }
        if (!TryParseStartupPercent(_startupWidth.Text, out var widthPercent) ||
            !TryParseStartupPercent(_startupHeight.Text, out var heightPercent))
        {
            _startupSizeLabel.Text = Loc.T("Enter a width and height percentage between 10 and 100.");
            return;
        }
        var physical = Screen.PrimaryPhysicalSize();
        _startupSizeLabel.Text = Loc.F(
            "Startup size: {0} × {1}",
            (int)Math.Round(physical.Width * widthPercent / 100.0),
            (int)Math.Round(physical.Height * heightPercent / 100.0));
    }

    private bool Apply()
    {
        _startupWindowToApply = null;
        var startupWidth = _startupInitial.WidthPercent;
        var startupHeight = _startupInitial.HeightPercent;
        if (_startupPercent.Checked)
        {
            if (!TryParseStartupPercent(_startupWidth.Text, out startupWidth) ||
                !TryParseStartupPercent(_startupHeight.Text, out startupHeight))
            {
                MessageBox.Show(this, Loc.T("Enter a width and height percentage between 10 and 100."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _frame.Select(0);
                _startupWidth.Focus();
                return false;
            }
        }
        else
        {
            if (TryParseStartupPercent(_startupWidth.Text, out var validWidth)) startupWidth = validWidth;
            if (TryParseStartupPercent(_startupHeight.Text, out var validHeight)) startupHeight = validHeight;
        }
        var startupMode = _startupMaximized.Checked ? StartupWindowMode.Maximized
            : _startupTray.Checked ? StartupWindowMode.MinimizedToTray
            : StartupWindowMode.Percent;
        var startupWindow = new StartupWindowSettings(startupMode, startupWidth, startupHeight).Normalized();

        var shortcuts = new Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>>();
        foreach (var (module, boxes) in _shortcutBoxes)
        {
            var moduleShortcuts = new Dictionary<ModuleShortcutAction, HotkeyGesture>();
            var seen = new HashSet<HotkeyGesture>();
            foreach (var (action, box) in boxes)
            {
                var gesture = box.Gesture;
                if (!gesture.IsValid)
                {
                    MessageBox.Show(this, Loc.T("A shortcut needs Ctrl, Alt or Win plus another key."),
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    if (_moduleTabIndex.TryGetValue(module, out var invalidTab)) _frame.Select(invalidTab);
                    return false;
                }
                if (!seen.Add(gesture))
                {
                    MessageBox.Show(this, Loc.T("Shortcuts in the same module must be different."),
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    if (_moduleTabIndex.TryGetValue(module, out var duplicateTab)) _frame.Select(duplicateTab);
                    return false;
                }
                moduleShortcuts[action] = gesture;
            }
            shortcuts[module] = moduleShortcuts;
        }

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
                _frame.Select(_mailTabIndex);
                return false;
            }
            if (_mailPanel.HasChanges(result)) mail = result;
            else _mailPanel.ClearError();
        }
        var mailPrefsResult = _mailPrefsPanel.TryRead(out var mailPrefsError);
        if (mailPrefsResult == null)
        {
            _mailPrefsPanel.ShowError(mailPrefsError);
            _frame.Select(_mailTabIndex);
            return false;
        }
        var mailPrefs = _mailPrefsPanel.HasChanges(mailPrefsResult) ? mailPrefsResult : null;
        if (mailPrefs == null) _mailPrefsPanel.ClearError();

        if (!AppStore.TryNormalizePdfSaveDirectory(_pdfSaveDirectory.Text, out var pdfSaveDirectory))
        {
            ShowPdfSaveError(Loc.F("The PDF save folder cannot be used. {0}",
                Loc.T("The folder path is not valid.")));
            return false;
        }
        if (!string.Equals(pdfSaveDirectory, AppStore.DefaultPdfSaveDirectory, StringComparison.OrdinalIgnoreCase) &&
            !LocalFolder.TryPrepare(pdfSaveDirectory, out pdfSaveDirectory, out var pdfFolderError))
        {
            ShowPdfSaveError(Loc.F("The PDF save folder cannot be used. {0}", pdfFolderError));
            return false;
        }

        var connected = ErpSessionUi.Connected;
        var screenshotGesture = _screenshotHotkey.Gesture;
        var shotGesture = _shotHotkey.Gesture;
        var windowGesture = _windowHotkey.Gesture;
        if (!screenshotGesture.IsValid || (connected && (!shotGesture.IsValid || !windowGesture.IsValid)))
        {
            MessageBox.Show(this, Loc.T("A shortcut needs Ctrl, Alt or Win plus another key."),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (screenshotGesture == shotGesture || screenshotGesture == windowGesture ||
            (connected && shotGesture == windowGesture))
        {
            MessageBox.Show(this, Loc.T("The shortcuts must be different."),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (connected && (_translateOn.Checked || _onlineTranslateOn.Checked) && TranslateAccess.IsBlocked)
        {
            NotifyTranslate(TranslateAccess.DisabledMessage);
            return false;
        }
        var oldScreenshot = ScreenshotHotkey.Current;
        if (!ScreenshotHotkey.CommitEdit(screenshotGesture))
        {
            ShowShortcutInUse(screenshotGesture, _screenshotHotkeyHint);
            return false;
        }
        if (connected)
        {
            var wasEnabled = ScreenTranslator.Enabled;
            var enable = _translateOn.Checked;
            var oldShot = ScreenTranslateHotkey.Current;
            if (enable != wasEnabled) ScreenTranslator.SetEnabled(enable);
            if (!ScreenTranslateHotkey.CommitEdit(shotGesture))
            {
                if (screenshotGesture != oldScreenshot) ScreenshotHotkey.CommitEdit(oldScreenshot);
                if (enable != wasEnabled) ScreenTranslator.SetEnabled(wasEnabled);
                ShowShortcutInUse(shotGesture, _shotHotkeyHint);
                return false;
            }
            if (!TranslateWindowHotkey.CommitEdit(windowGesture))
            {
                if (screenshotGesture != oldScreenshot) ScreenshotHotkey.CommitEdit(oldScreenshot);
                if (shotGesture != oldShot) ScreenTranslateHotkey.CommitEdit(oldShot);
                if (enable != wasEnabled) ScreenTranslator.SetEnabled(wasEnabled);
                ShowShortcutInUse(windowGesture, _windowHotkeyHint);
                return false;
            }
            var translateSettings = new TranslateSettings(
                Dlg.SelectedValue<string>(_translateEngine) ?? "",
                Dlg.SelectedValue<string>(_translateTarget) ?? TranslateProtocol.AutoTarget,
                ReadMinFontPt(_translateFont.Text)).Normalized();
            AppStore.SaveTranslateSettings(translateSettings);
            OnlineTranslateWindow.ReloadSettings();
        }
        if (_autoStart.Checked != _autoStartInitial)
        {
            var setAutoStart = _actions.SetAutoStart ?? AutoStart.SetEnabled;
            if (!setAutoStart(_autoStart.Checked))
            {
                MessageBox.Show(this, Loc.T("Could not change the Windows startup setting."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }
        if (_translateService.Checked != _translateServiceInitial)
        {
            var setTranslateService = _actions.SetTranslateService ?? TranslateBackgroundService.SetEnabled;
            if (!setTranslateService(_translateService.Checked))
            {
                MessageBox.Show(this, Loc.T("Could not change the background translation service setting."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }
        if (startupWindow != _startupInitial)
        {
            if (!AppStore.SaveStartupWindow(startupWindow))
            {
                MessageBox.Show(this, Loc.T("Could not save the startup window setting."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _frame.Select(0);
                return false;
            }
        }

        var disabledTrayTools = _trayTools.Where(kv => !kv.Value.Checked).Select(kv => kv.Key).ToList();
        TrayTools.Save(disabledTrayTools);
        var disabledModules = _modules.Where(kv => !kv.Value.Checked).Select(kv => kv.Key).ToList();
        AppModules.Save(disabledModules);
        var singleClick = TraySingleClickTarget.RecentWindow;
        foreach (var (target, radio) in _singleClickTargets)
        {
            if (!radio.Checked) continue;
            singleClick = target;
            break;
        }
        if (TraySingleClick.ModuleOf(singleClick) is { } singleModule && disabledModules.Contains(singleModule))
            singleClick = TraySingleClickTarget.RecentWindow;
        if (singleClick == TraySingleClickTarget.Remote && !RemoteComponent.IsInstalled)
            singleClick = TraySingleClickTarget.RecentWindow;
        TraySingleClick.Save(singleClick);
        ModuleKind? doubleClick = null;
        foreach (var (key, radio) in _doubleClickTargets)
        {
            if (!radio.Checked) continue;
            if (Enum.TryParse<ModuleKind>(key, out var kind)) doubleClick = kind;
            break;
        }
        if (doubleClick is { } chosen && TrayDoubleClick.ModuleOf(chosen) is { } chosenModule &&
            disabledModules.Contains(chosenModule))
            doubleClick = null;
        TrayDoubleClick.Save(doubleClick);

        var erpTheme = new ErpThemeSettings(
            _erpFollow.Checked,
            (ErpTheme?)Dlg.SelectedValue<ErpTheme>(_erpLight) ?? _erpInitial.LightTheme,
            (ErpTheme?)Dlg.SelectedValue<ErpTheme>(_erpDark) ?? _erpInitial.DarkTheme).Normalized();
        if (erpTheme != _erpInitial)
        {
            var setErpTheme = _actions.SetErpTheme ?? ErpThemeStore.Save;
            if (!setErpTheme(erpTheme))
            {
                MessageBox.Show(this, Loc.T("Could not save the ERP theme settings."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        if (!AppStore.SavePdfSaveDirectory(pdfSaveDirectory))
        {
            ShowPdfSaveError(Loc.T("Could not save the PDF save folder."));
            return false;
        }

        if (_idleTabMinutes.Count > 0)
        {
            var minutes = new Dictionary<ModuleKind, int>();
            foreach (var (module, input) in _idleTabMinutes) minutes[module] = ReadIdleTabMinutes(input.Text);
            var saveIdleTabs = _actions.SaveIdleTabMinutes ?? AppStore.SaveIdleTabMinutes;
            if (!saveIdleTabs(minutes))
            {
                MessageBox.Show(this, Loc.T("Could not save the tab settings."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        if (_shortcutBoxes.Count > 0)
        {
            var saveShortcuts = _actions.SaveModuleShortcuts ?? AppStore.SaveModuleShortcuts;
            if (!saveShortcuts(shortcuts))
            {
                MessageBox.Show(this, Loc.T("Could not save the shortcut settings."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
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
        if (_startupApplyNow.Checked && (startupWindow != _startupInitial || _startupApplyChoiceChanged))
            _startupWindowToApply = startupWindow;
        return true;
    }
}
