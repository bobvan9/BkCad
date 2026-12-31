// The process-wide window manager: one BkCad process owns its main windows
// and the single tray icon. Files opened from outside a window (the launch
// chooser, a file association, a second launch, drag and drop) open as tabs in
// an existing window's workspace (2D drawings, PDF and PIC each keep their
// own multi-window tabs), or bring forward the window already showing the file.
// Only an explicit new window creates another main window.

using BkCad.App.Chrome;
using BkCad.App.Erp;
using BkCad.App.Pdf;
using BkCad.App.Remote;
using BkCad.App.Roam;
using BkCad.App.Translate;
using BkCad.Editor;
using SkiaSharp;

namespace BkCad.App;

internal sealed class AppWindows : IDisposable
{
    private readonly System.Windows.Application _app;
    private readonly Control _marshal;
    private readonly TrayIcon _tray;
    private readonly WireGuardConnectionMonitor _wgMonitor;
    private readonly RemoteAutoNoticeTracker _remoteAutoNotices = new();
    private readonly List<MainForm> _forms = new();
    private readonly Dictionary<MainForm, int> _mailUnreadCounts = new();
    private bool _mailTrayBadgeEnabled = true;
    private MainForm? _lastActive;
    private StartupChooserForm? _chooser;
    private CancellationTokenSource? _wgWatchCts;
    private Task? _wgWatchTask;
    private CancellationTokenSource? _remoteWatchCts;
    private Task? _remoteWatchTask;
    private bool _hintShown;
    private bool _trayOnly;
    private ModuleKind? _pendingWorkspace;
    private SKBitmap? _pendingScreenshot;
    private bool _closingTabs;
    private bool _exiting;
    private bool _updateExit;
    private bool _disposed;

    public AppWindows(System.Windows.Application app)
    {
        _app = app;
        // Language must be applied before the tray menu is built: its labels
        // are read once at construction.
        Loc.Set(AppStore.LoadLanguage());
        // Module and tray-tool switches come first too: the tray icon and the translate
        // shortcut read them when they attach.
        AppModules.Load();
        TrayTools.Load();
        TraySingleClick.Load();
        TrayDoubleClick.Load();
        Current = this;
        // A window-less control that lives as long as the process: the pipe
        // listener and the roaming service marshal onto the UI thread through it.
        _marshal = new Control();
        _ = _marshal.Handle;
        // The background translation service takes over the global shortcuts
        // while the app runs; bind it before the tray window attaches them.
        TranslateBackgroundService.EnsureInitialized();
        TranslateBackgroundService.StartHost();
        _wgMonitor = new WireGuardConnectionMonitor(
            WireGuardTunnelController.Shared,
            ct => WireGuardProvisioner.Shared.TryRunAsync(manual: false, ct));
        _tray = new TrayIcon(ShowLast, ShowMain, CloseAllTabs, ShowWorkspace, ExitAll, WindowList, ActiveModule, MainDiffersFromRecent, ShowSettings);
        AppModules.Changed += OnModulesChanged;
        TranslateAccess.Changed += OnTranslateAccessChanged;
        RoamService.Shared.SessionChanged += OnRoamSessionChanged;
        RoamService.Shared.Applied += OnRoamApplied;
        if (RoamService.Shared.Connected)
        {
            StartWireGuardMonitor();
            StartRemoteWatch();
            _ = AutoProvisionWireGuardAsync();
            _ = AutoProvisionRemoteAsync();
            _ = RefreshTranslateAccessAsync();
        }
        UpdateService.StartAutoUpdater(HasUnsavedWork, ShowUpdateNotice, RequestExitForUpdate);
        LogUploadService.StartAutoUploader();
    }

    /// <summary>The running app's window manager; null in tests that host a window on their own.</summary>
    public static AppWindows? Current { get; private set; }

    public int WindowCount => _forms.Count;

    /// <summary>The app stays alive with no windows after the start page is minimized to the tray.</summary>
    public bool KeepRunning => !_updateExit && (_forms.Count > 0 || _trayOnly);

    /// <summary>Opens the first window, or the chooser first when the launch named no file.</summary>
    public void Start(string[] args)
    {
        var startup = Program.ResolveStartup(args);
        if (startup != null)
        {
            if (ModuleOf(startup.Kind) is { } module && !AppModules.IsEnabled(module))
            {
                NotifyModuleOff(module);
                return;
            }
            OpenWindow(startup);
            return;
        }
        if (StartsInTray(AppStore.LoadStartupWindow()))
        {
            HandleStartupChoice(new StartupChoice(StartupKind.Minimize));
            return;
        }
        HandleStartupChoice(PickStartup());
    }

    internal static bool StartsInTray(StartupWindowSettings settings) =>
        settings.Normalized().Mode == StartupWindowMode.MinimizedToTray;

    /// <summary>Called on the pipe listener thread when a later launch handed its command line over.</summary>
    public void OnSecondLaunch(string[] args)
    {
        AppLog.Info($"Second launch: {AppLog.FormatArgs(args)}");
        try
        {
            _marshal.BeginInvoke(() => Dispatch(args));
        }
        catch (InvalidOperationException)
        {
            // The window manager is shutting down: drop the launch.
        }
    }

    // On the UI thread.
    private void Dispatch(string[] args)
    {
        var startup = Program.ResolveStartup(args);
        if (startup != null && ModuleOf(startup.Kind) is { } off && !AppModules.IsEnabled(off))
        {
            NotifyModuleOff(off, _lastActive);
            return;
        }
        if (_chooser is { IsDisposed: false } chooser)
        {
            if (startup != null) chooser.Accept(startup);
            else chooser.BringUp();
            return;
        }
        if (startup != null)
        {
            OpenFromShell(startup);
            return;
        }
        ShowLast();
    }

    /// <summary>Opens a file handed in from outside a window; false when its type is not supported.</summary>
    public bool OpenFileFromShell(string path)
    {
        if (Program.ClassifyPath(path) is not { } kind) return false;
        OpenFromShell(new StartupChoice(kind, path));
        return true;
    }

    /// <summary>
    /// Opens a captured screenshot as an editable, unsaved picture in the PIC workspace
    /// and brings that window forward. Takes ownership of <paramref name="image"/>.
    /// </summary>
    public bool OpenScreenshot(SKBitmap image)
    {
        if (!AppModules.IsEnabled(AppModule.Pic))
        {
            AppLog.Warn("Screenshot: the PIC module is turned off; the capture stays on the clipboard.");
            image.Dispose();
            return false;
        }
        if (_chooser is { IsDisposed: false } chooser)
        {
            _pendingScreenshot = image;
            chooser.Dismiss();
            return true;
        }
        return OpenScreenshotInWorkspace(image);
    }

    private bool OpenScreenshotInWorkspace(SKBitmap image)
    {
        try
        {
            var target = _forms.FirstOrDefault(f => !f.IsDisposed && f.ActiveModule == ModuleKind.Pic)
                         ?? (_lastActive is { IsDisposed: false } active ? active : null)
                         ?? _forms.LastOrDefault(f => !f.IsDisposed)
                         ?? OpenWindow(new StartupChoice(StartupKind.NewPaint));
            target.RestoreFromTray();
            if (target.OpenScreenshotImage(image)) return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Screenshot: opening the capture in PIC failed.", ex);
        }
        image.Dispose();
        return false;
    }

    private void OpenFromShell(StartupChoice startup)
    {
        if (ModuleOf(startup.Kind) is { } module && !AppModules.IsEnabled(module))
        {
            NotifyModuleOff(module, _lastActive);
            return;
        }
        if (startup.Path is { Length: > 0 } path)
        {
            if (startup.Kind == StartupKind.OpenDimension && DimensionWindow.ActivatePath(path)) return;
            foreach (var form in _forms.ToArray())
            {
                if (!form.ActivateIfOpen(path)) continue;
                form.RestoreFromTray();
                return;
            }
            if (ShellTarget(startup.Kind) is { } target)
            {
                target.RestoreFromTray();
                if (target.OpenFromShell(startup)) return;
            }
        }
        OpenWindow(startup);
    }

    /// <summary>The window whose workspace a file from outside goes into: one already
    /// showing that kind of workspace, otherwise the active (or last) window.</summary>
    private MainForm? ShellTarget(StartupKind kind)
    {
        var preferred = kind switch
        {
            StartupKind.OpenPdf or StartupKind.OpenDimension => _forms.LastOrDefault(f => f.PdfMode),
            StartupKind.OpenPaint => _forms.LastOrDefault(f => f.PaintMode),
            StartupKind.Open2D => _forms.LastOrDefault(f =>
                !f.PdfMode && !f.PaintMode && !f.MailMode && !f.ErpMode && !f.RemoteMode),
            _ => null,
        };
        return preferred ?? _lastActive ?? _forms.LastOrDefault();
    }

    private static AppModule? ModuleOf(StartupKind kind) => Program.ModuleOf(kind);

    /// <summary>Says why a file or workspace did not open: its module is switched off.</summary>
    internal static void NotifyModuleOff(AppModule module, IWin32Window? owner = null)
    {
        var text = Loc.F("The {0} module is turned off in Options > Modules.", Loc.T(AppModules.Label(module)));
        if (owner != null) MessageBox.Show(owner, text, "BkCad", MessageBoxButtons.OK, MessageBoxIcon.Information);
        else MessageBox.Show(text, "BkCad", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>Shows the launch chooser and opens what it picks in a new window.</summary>
    public void NewWindow()
    {
        if (_chooser is { IsDisposed: false } chooser)
        {
            chooser.BringUp();
            return;
        }
        if (PickStartup() is { Kind: not StartupKind.Minimize } choice) OpenWindow(choice);
    }

    public MainForm OpenWindow(StartupChoice choice)
    {
        _trayOnly = false;
        AppLog.Info(choice.Path is { Length: > 0 } path ? $"Open window: {choice.Kind} {path}" : $"Open window: {choice.Kind}");
        var form = new MainForm(choice) { WindowColorIndex = NextWindowColorIndex() };
        if (_lastActive is { Visible: true } anchor)
        {
            var step = anchor.LogicalToDeviceUnits(30);
            var wa = Screen.FromControl(anchor).WorkingArea;
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(
                (int)Math.Max(wa.Left, Math.Min(anchor.Left + step, wa.Right - form.Width)),
                (int)Math.Max(wa.Top, Math.Min(anchor.Top + step, wa.Bottom - form.Height)));
        }
        form.FormClosed += (_, _) => Forget(form);
        form.Activated += (_, _) => _lastActive = form;
        _forms.Add(form);
        _lastActive = form;
        form.Show();
        RefreshWindowColors();
        return form;
    }

    /// <summary>
    /// Creates a new empty window as the destination for a tab dragged out of another
    /// window, or for a module moved out of it. It starts at <paramref name="screenPoint"/>
    /// (screen DIPs) when the tab or module was dropped somewhere, or cascades from
    /// <paramref name="relativeTo"/> for a menu action. A <paramref name="workspace"/>
    /// opens the window directly in that workspace.
    /// </summary>
    internal MainForm OpenDetachedWindow(Point? screenPoint = null, Form? relativeTo = null, ModuleKind? workspace = null, string? initialErpUrl = null)
    {
        _trayOnly = false;
        AppLog.Info(workspace is { } kind ? $"Open window: detached {kind} module" : "Open window: detached tab");
        var form = new MainForm(detached: true, workspace, initialErpUrl) { WindowColorIndex = NextWindowColorIndex() };
        form.StartPosition = FormStartPosition.Manual;
        if (screenPoint is { } drop)
        {
            var wa = Screen.FromPoint(drop).WorkingArea;
            form.Location = new Point(
                (int)Math.Max(wa.Left, Math.Min(drop.X - 100, wa.Right - form.Width)),
                (int)Math.Max(wa.Top, Math.Min(drop.Y - 20, wa.Bottom - form.Height)));
        }
        else if ((relativeTo ?? _lastActive) is { Visible: true } anchor)
        {
            var step = anchor.LogicalToDeviceUnits(30);
            var wa = Screen.FromControl(anchor).WorkingArea;
            form.Location = new Point(
                (int)Math.Max(wa.Left, Math.Min(anchor.Left + step, wa.Right - form.Width)),
                (int)Math.Max(wa.Top, Math.Min(anchor.Top + step, wa.Bottom - form.Height)));
        }
        form.FormClosed += (_, _) => Forget(form);
        form.Activated += (_, _) => _lastActive = form;
        _forms.Add(form);
        _lastActive = form;
        form.Show();
        RefreshWindowColors();
        return form;
    }

    private int NextWindowColorIndex()
    {
        var used = _forms.Select(f => f.WindowColorIndex).ToHashSet();
        for (var i = 0; i < WindowColors.Count; i++)
            if (!used.Contains(i)) return i;
        return _forms.Count % WindowColors.Count;
    }

    private void RefreshWindowColors()
    {
        foreach (var form in _forms.ToArray()) form.RefreshTitleChrome();
    }

    private void Forget(MainForm form)
    {
        _forms.Remove(form);
        if (_mailUnreadCounts.Remove(form)) RefreshTrayUnreadBadge();
        AppLog.Info($"Window closed ({_forms.Count} left).");
        if (ReferenceEquals(_lastActive, form)) _lastActive = _forms.LastOrDefault();
        RefreshWindowColors();
        if (_forms.Count == 0) ExitThread();
    }

    /// <summary>Updates one window's unread Inbox count for the tray badge.</summary>
    internal void UpdateMailTrayUnread(MainForm form, int count)
    {
        count = Math.Clamp(count, 0, 99_999);
        RunOnUi(() =>
        {
            if (_disposed) return;
            if (count == 0)
            {
                if (!_mailUnreadCounts.Remove(form)) return;
            }
            else if (_mailUnreadCounts.TryGetValue(form, out var existing) && existing == count)
            {
                return;
            }
            else
            {
                _mailUnreadCounts[form] = count;
            }
            RefreshTrayUnreadBadge();
        });
    }

    /// <summary>Turns the tray unread badge on or off without discarding the current counts.</summary>
    internal void SetMailTrayBadgeEnabled(bool enabled)
    {
        RunOnUi(() =>
        {
            if (_disposed || _mailTrayBadgeEnabled == enabled) return;
            _mailTrayBadgeEnabled = enabled;
            RefreshTrayUnreadBadge();
        });
    }

    private void RefreshTrayUnreadBadge()
    {
        if (_disposed) return;
        var max = 0;
        if (_mailTrayBadgeEnabled)
        {
            foreach (var count in _mailUnreadCounts.Values)
                if (count > max) max = count;
        }
        _tray.SetUnreadCount(max);
    }

    private void ExitThread() => _app.Shutdown();

    private StartupChoice? PickStartup()
    {
        using var chooser = new StartupChooserForm();
        _chooser = chooser;
        StartupChoice? picked;
        try
        {
            picked = chooser.ShowDialog() == DialogResult.OK ? chooser.Choice : null;
        }
        finally
        {
            _chooser = null;
        }
        if (_pendingScreenshot is { } screenshot)
        {
            _pendingScreenshot = null;
            OpenScreenshotInWorkspace(screenshot);
            return null;
        }
        if (_pendingWorkspace is { } pending)
        {
            _pendingWorkspace = null;
            if (picked == null) OpenWorkspace(pending);
        }
        return picked;
    }

    private void HandleStartupChoice(StartupChoice? choice)
    {
        if (choice == null) return;
        if (choice.Kind == StartupKind.Minimize)
        {
            _trayOnly = true;
            AppLog.Info("Started minimized to the tray.");
            ShowTrayHintOnce();
            return;
        }
        OpenWindow(choice);
    }

    private void ShowLast()
    {
        if (_chooser is { IsDisposed: false } chooser)
        {
            chooser.BringUp();
            return;
        }
        var target = _lastActive is { IsDisposed: false } active
            ? active
            : _forms.LastOrDefault(f => !f.IsDisposed);
        if (target != null)
        {
            target.RestoreFromTray();
            return;
        }
        HandleStartupChoice(PickStartup());
    }

    private void ShowMain()
    {
        if (_chooser is { IsDisposed: false } chooser)
        {
            chooser.BringUp();
            return;
        }
        var target = _forms.FirstOrDefault(f => !f.IsDisposed);
        if (target != null)
        {
            target.RestoreFromTray();
            return;
        }
        HandleStartupChoice(PickStartup());
    }

    private void ShowSettings()
    {
        if (_chooser is { IsDisposed: false } chooser)
        {
            chooser.BringUp();
            chooser.OpenSettings();
            return;
        }
        var target = _lastActive is { IsDisposed: false } active
            ? active
            : _forms.LastOrDefault(f => !f.IsDisposed);
        if (target != null)
        {
            target.RestoreFromTray();
            target.ShowSettingsDialog();
            return;
        }
        StandaloneSettings.Show(null, static () => { });
    }

    private bool MainDiffersFromRecent()
    {
        if (_chooser is { IsDisposed: false }) return false;
        var main = _forms.FirstOrDefault(f => !f.IsDisposed);
        if (main == null) return false;
        var recent = _lastActive is { IsDisposed: false } active
            ? active
            : _forms.LastOrDefault(f => !f.IsDisposed);
        return !ReferenceEquals(main, recent);
    }

    /// <summary>Closes every document tab of every window (2D, PDF and PIC), prompting for unsaved changes.</summary>
    private async void CloseAllTabs()
    {
        if (_closingTabs) return;
        _closingTabs = true;
        AppLog.Info("Close all tabs requested.");
        try
        {
            foreach (var form in _forms.ToArray())
            {
                if (form.IsDisposed) continue;
                if (!await form.CloseAllTabsAsync()) return;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Close all tabs failed.", ex);
        }
        finally
        {
            _closingTabs = false;
        }
    }

    /// <summary>
    /// Closes every main window except <paramref name="keep"/> (asked about unsaved documents
    /// first), then hands the closed windows' drawing buffers back to the runtime now instead
    /// of waiting for the next natural collection.
    /// </summary>
    public async void CloseOtherWindows(MainForm keep)
    {
        if (_closingTabs) return;
        var others = _forms.Where(f => !f.IsDisposed && !ReferenceEquals(f, keep)).ToArray();
        if (others.Length == 0) return;
        _closingTabs = true;
        AppLog.Info($"Close all other windows requested ({others.Length}).");
        try
        {
            foreach (var form in others)
                if (!await form.ConfirmCloseAsync()) return;
            foreach (var form in others)
                if (!form.IsDisposed) form.CloseForExit();
            if (!keep.IsDisposed)
            {
                keep.RestoreFromTray();
                RefreshWindowColors();
            }
            _lastActive = keep.IsDisposed ? _forms.LastOrDefault() : keep;
            // The closed windows' canvases and document caches are unreachable now:
            // collect them here rather than leaving that memory to pile up.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        }
        catch (Exception ex)
        {
            AppLog.Error("Close all other windows failed.", ex);
        }
        finally
        {
            _closingTabs = false;
        }
    }

    private IReadOnlyList<(string Label, Action Run)> WindowList() =>
        _forms.Where(f => !f.IsDisposed).Select(f => (f.Text, (Action)f.RestoreFromTray)).ToList();

    private ModuleKind? ActiveModule() =>
        (_lastActive ?? _forms.LastOrDefault(f => !f.IsDisposed))?.ActiveModule;

    /// <summary>Brings up the window already showing the workspace, or switches the active window to it.</summary>
    private void ShowWorkspace(ModuleKind kind)
    {
        if (WorkspaceModule(kind) is { } module && !AppModules.IsEnabled(module)) return;
        if (kind == ModuleKind.Remote && !RemoteComponent.IsInstalled)
        {
            var text = Loc.T("The remote component is not installed.");
            var owner = _lastActive ?? _forms.LastOrDefault(f => !f.IsDisposed);
            if (owner != null) MessageBox.Show(owner, text, "BkCad", MessageBoxButtons.OK, MessageBoxIcon.Information);
            else MessageBox.Show(text, "BkCad", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_chooser is { IsDisposed: false } chooser)
        {
            _pendingWorkspace = kind;
            chooser.Dismiss();
            return;
        }
        OpenWorkspace(kind);
    }

    private void OpenWorkspace(ModuleKind kind)
    {
        var target = _forms.FirstOrDefault(f => !f.IsDisposed && f.ActiveModule == kind)
                     ?? _lastActive ?? _forms.LastOrDefault(f => !f.IsDisposed)
                     ?? OpenWindow(new StartupChoice(StartupKind.New2D));
        target.RestoreFromTray();
        target.EnterWorkspace(kind);
    }

    private static AppModule? WorkspaceModule(ModuleKind kind) => kind switch
    {
        ModuleKind.Erp => AppModule.Erp,
        ModuleKind.Pdf => AppModule.Pdf,
        ModuleKind.Pic => AppModule.Pic,
        ModuleKind.Mail => AppModule.Mail,
        ModuleKind.Remote => AppModule.Remote,
        _ => null,
    };

    /// <summary>The balloon note shown once per run when the first window hides.</summary>
    public void ShowTrayHintOnce()
    {
        if (_hintShown) return;
        _hintShown = true;
        _tray.ShowHint();
    }

    /// <summary>Switches the UI language for every window and the tray menu.</summary>
    public void SetLanguage(Lang lang)
    {
        AppStore.SaveLanguage(lang);
        if (lang == Loc.Current) { _tray.ApplyLanguage(); return; }
        Loc.Set(lang);
        _tray.ApplyLanguage();
        foreach (var form in _forms.ToArray()) form.RefreshLanguage();
    }

    /// <summary>Asks every window and exits when none objects; one "no" leaves them all open.</summary>
    public async void ExitAll()
    {
        if (_exiting) return;
        _exiting = true;
        AppLog.Info("Exit requested.");
        try
        {
            var forms = _forms.ToArray();
            if (forms.Length == 0)
            {
                if (!await DimensionWindow.ConfirmAllForExitAsync()) return;
                DimensionWindow.CloseAllForExit();
                if (_chooser is { IsDisposed: false } chooser) chooser.Close();
                ExitThread();
                return;
            }
            foreach (var form in forms)
                if (!await form.ConfirmCloseAsync()) return;
            foreach (var form in forms) form.CloseForExit();
            DimensionWindow.CloseAllForExit();
        }
        finally
        {
            _exiting = false;
        }
    }

    /// <summary>Runs an action on the UI thread (called from roaming worker threads).</summary>
    private bool HasUnsavedWork()
    {
        var unsaved = false;
        RunOnUi(() => unsaved = _forms.Any(f => !f.IsDisposed && f.HasUnsavedWork));
        return unsaved;
    }

    /// <summary>Shows the countdown notice before an automatic update installs; blocks until it finishes.</summary>
    private bool ShowUpdateNotice(string version)
    {
        var shown = false;
        void Show()
        {
            if (_disposed || _updateExit) return;
            Form? owner = null;
            if (_chooser is { IsDisposed: false, Visible: true } chooser) owner = chooser;
            else if (_lastActive is { IsDisposed: false, Visible: true } active) owner = active;
            else owner = _forms.LastOrDefault(f => !f.IsDisposed && f.Visible);
            AppLog.Info($"Showing update notice for BkCad {version}.");
            using var dialog = UpdateNoticeDialog.For(version);
            if (owner != null) dialog.ShowDialog(owner);
            else dialog.ShowDialog();
            shown = dialog.ResultValue == "ok";
        }
        try
        {
            if (_marshal.InvokeRequired) _marshal.Invoke((Action)Show);
            else Show();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            AppLog.Warn("The update notice could not be shown.", ex);
        }
        return shown;
    }

    /// <summary>Closes the app cleanly after the update notice and installer launch.</summary>
    private void RequestExitForUpdate()
    {
        try
        {
            if (_marshal.InvokeRequired) _marshal.BeginInvoke((Action)ExitForUpdateOnUi);
            else ExitForUpdateOnUi();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            AppLog.Warn("Could not close BkCad for the update.", ex);
        }
    }

    private void ExitForUpdateOnUi()
    {
        if (_disposed || _updateExit) return;
        _exiting = true;
        _updateExit = true;
        _trayOnly = false;
        AppLog.Info("Exiting for the installer; BkCad will start again after installation.");
        var forms = _forms.ToArray();
        foreach (var form in forms)
        {
            if (!form.IsDisposed) form.CloseForExit();
        }
        DimensionWindow.CloseAllForExit();
        if (_chooser is { IsDisposed: false } chooser) chooser.Dismiss();
        if (forms.Length == 0)
        {
            try { _app.Dispatcher.BeginInvoke(new Action(ExitThread)); }
            catch (InvalidOperationException) { }
        }
    }

    private void RunOnUi(Action action)
    {
        try
        {
            if (_marshal.InvokeRequired) _marshal.Invoke(action);
            else action();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            // The window manager is shutting down.
        }
    }

    private MainForm? RoamTarget() => _lastActive ?? _forms.LastOrDefault();

    private void OnRoamSessionChanged(bool active, string username)
    {
        _remoteAutoNotices.Reset();
        RunOnUi(() =>
        {
            TranslateBackgroundService.SyncSession();
            TranslateAccess.Reset();
            ScreenTranslator.Load();
            if (!active) OnlineTranslateWindow.CloseOpen();
            foreach (var form in _forms.ToArray()) form.OnErpSessionChanged();
            var text = active
                ? Loc.F("Signed in to ERP as {0}.", username)
                : Loc.T("Signed out of ERP.");
            RoamTarget()?.NotifyRoam(text);
            if (active) StartWireGuardMonitor();
            else StopWireGuardMonitor();
            if (active) StartRemoteWatch();
            else StopRemoteWatch();
        });
        if (active)
        {
            _ = AutoProvisionWireGuardAsync();
            _ = AutoProvisionRemoteAsync();
            _ = RefreshTranslateAccessAsync();
        }
    }

    private async Task AutoProvisionRemoteAsync()
    {
        if (!RemoteComponent.IsInstalled) return;
        RemoteProvisionResult? result;
        try
        {
            result = await RemoteHostProvisioner.Shared.TryEnsureRegisteredAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Remote: automatic provisioning failed.", ex);
            return;
        }
        NotifyAutoRemoteResult(result);
    }

    private void NotifyAutoRemoteResult(RemoteProvisionResult? result)
    {
        if (_disposed || !_remoteAutoNotices.ShouldNotify(result)) return;
        string message = result!.Message;
        RunOnUi(() =>
        {
            RoamTarget()?.NotifyRoam(message);
            RoamTarget()?.RefreshRemoteWorkspace();
        });
    }

    private static readonly TimeSpan RemoteHeartbeatInterval = TimeSpan.FromSeconds(45);

    private void StartRemoteWatch()
    {
        if (_disposed || _remoteWatchTask is { IsCompleted: false }) return;
        if (!RemoteComponent.IsInstalled) return;
        var cts = new CancellationTokenSource();
        _remoteWatchCts = cts;
        _remoteWatchTask = RunRemoteWatchAsync(cts.Token);
    }

    private void StopRemoteWatch()
    {
        CancellationTokenSource? cts = _remoteWatchCts;
        _remoteWatchCts = null;
        _remoteWatchTask = null;
        if (cts is null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        cts.Dispose();
    }

    private async Task RunRemoteWatchAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(RemoteHeartbeatInterval, ct).ConfigureAwait(false);
                if (_disposed) return;
                var provisioner = RemoteHostProvisioner.Shared;
                if (provisioner.LastResult is not { Status: RemoteProvisionStatus.Registered })
                {
                    var provisioned = await provisioner.TryEnsureRegisteredAsync(ct).ConfigureAwait(false);
                    NotifyAutoRemoteResult(provisioned);
                    continue;
                }
                var outcome = await provisioner.HeartbeatAsync(ct).ConfigureAwait(false);
                if (outcome != RemoteHeartbeatOutcome.RegistrationLost) continue;
                _remoteAutoNotices.Reset();
                var recovered = await provisioner.TryEnsureRegisteredAsync(ct).ConfigureAwait(false);
                NotifyAutoRemoteResult(recovered);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            AppLog.Warn("Remote: host heartbeat stopped.", ex);
        }
    }

    private async Task AutoProvisionWireGuardAsync()
    {
        if (!RemoteComponent.TunnelInstalled) return;
        WireGuardProvisionResult? result;
        try
        {
            result = await WireGuardProvisioner.Shared.TryRunAsync(manual: false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("WireGuard: automatic provisioning failed.", ex);
            return;
        }
        if (result is not null) _wgMonitor.Observe(result);
        if (result is not { AutoNotify: true } || _disposed) return;
        RunOnUi(() => RoamTarget()?.NotifyRoam(result.Message));
    }

    /// <summary>Manual provisioning/reconnect keeps the connection monitor aligned with the new result.</summary>
    internal void ObserveManualWireGuardProvision(WireGuardProvisionResult? result)
    {
        if (result is null) return;
        _wgMonitor.Resume();
        _wgMonitor.Observe(result);
    }

    /// <summary>An explicit disconnect pauses auto-repair until a manual fetch or reconnect.</summary>
    internal void SetWireGuardManualPause(bool paused)
    {
        if (paused) _wgMonitor.Pause();
        else _wgMonitor.Resume();
    }

    private void StartWireGuardMonitor()
    {
        if (_disposed || _wgWatchTask is { IsCompleted: false }) return;
        if (!RemoteComponent.TunnelInstalled) return;
        var cts = new CancellationTokenSource();
        _wgWatchCts = cts;
        _wgWatchTask = RunWireGuardMonitorAsync(cts.Token);
    }

    private void StopWireGuardMonitor()
    {
        CancellationTokenSource? cts = _wgWatchCts;
        _wgWatchCts = null;
        _wgWatchTask = null;
        if (cts is null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        cts.Dispose();
    }

    private async Task RunWireGuardMonitorAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(WireGuardConnectionMonitor.DefaultProbeInterval, ct).ConfigureAwait(false);
                WireGuardProvisionResult? result = await _wgMonitor.TickAsync(DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
                if (result is not { AutoNotify: true } || _disposed) continue;
                RunOnUi(() => RoamTarget()?.NotifyRoam(result.Message));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            AppLog.Warn("WireGuard: connection monitor stopped.", ex);
        }
    }

    private void OnRoamApplied(RoamApplyResult applied) => RunOnUi(() => ApplyRoamedConfig(applied));

    private void ApplyRoamedConfig(RoamApplyResult applied)
    {
        if (!applied.Any) return;
        if (applied.Modules) AppModules.Load();
        if (applied.TrayTools) TrayTools.Load();
        if (applied.TraySingleClick) TraySingleClick.Load();
        if (applied.TrayDoubleClick) TrayDoubleClick.Load();
        if (applied.Language)
        {
            var lang = AppStore.LoadLanguage();
            if (lang != Loc.Current) SetLanguage(lang);
        }
        if (applied.Theme)
        {
            var mode = AppStore.LoadTheme();
            foreach (var form in _forms.ToArray()) form.ApplyThemePreference(mode);
        }
        foreach (var form in _forms.ToArray()) form.ReloadRoamedConfig(applied);
        if (applied.Mail) RoamTarget()?.ResolveRoamedMailStorage();
        if (applied.Hotkey) ScreenTranslateHotkey.Reload();
        if (applied.WindowHotkey) TranslateWindowHotkey.Reload();
        if (applied.ScreenshotHotkey) ScreenshotHotkey.Reload();
        if (applied.Hotkey || applied.Translate || applied.WindowHotkey) ScreenTranslator.Load();
        if (applied.TranslateSettings || applied.Translate) OnlineTranslateWindow.ReloadSettings();
        if (TranslateAccess.IsBlocked) DisableTranslationFeatures();
    }

    private void OnModulesChanged()
    {
        // The translate shortcut follows the translate module switch.
        ScreenTranslator.Load();
    }

    private void OnTranslateAccessChanged()
    {
        try
        {
            _marshal.BeginInvoke(ApplyTranslateAccess);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            // The window manager is shutting down.
        }
    }

    private void ApplyTranslateAccess()
    {
        if (_disposed || !TranslateAccess.IsBlocked) return;
        DisableTranslationFeatures();
    }

    private async Task RefreshTranslateAccessAsync()
    {
        try
        {
            await TranslateAccess.RefreshAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Translate: startup access check failed.", ex);
        }
    }

    private void DisableTranslationFeatures()
    {
        ScreenTranslator.DisableForAccount();
        TrayTools.SetEnabled(TrayTool.OnlineTranslate, false);
        OnlineTranslateWindow.CloseOpen();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var pendingScreenshot = _pendingScreenshot;
        _pendingScreenshot = null;
        pendingScreenshot?.Dispose();
        UpdateService.StopAutoUpdater();
        LogUploadService.StopAutoUploader();
        StopWireGuardMonitor();
        StopRemoteWatch();
        AppModules.Changed -= OnModulesChanged;
        TranslateAccess.Changed -= OnTranslateAccessChanged;
        RoamService.Shared.SessionChanged -= OnRoamSessionChanged;
        RoamService.Shared.Applied -= OnRoamApplied;
        if (ReferenceEquals(Current, this)) Current = null;
        _tray.Dispose();
        TranslateBackgroundService.HostStopped(forUpdate: _updateExit);
        _marshal.Dispose();
    }
}
