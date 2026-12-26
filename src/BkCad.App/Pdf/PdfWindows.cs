// Multiple PDF windows inside the PDF module: every open document keeps its own
// WebView2 page, title and undo state; the tab strip under the title bar switches
// between them, and opening a file adds a window instead of replacing the one on
// screen (the active window is reused only while it is still blank).

using BkCad.App.Chrome;
using BkCad.App.Translate;
using BkCad.Editor;

namespace BkCad.App.Pdf;

internal sealed class PdfWindows : Panel, IWindowTabSource
{
    private readonly List<PdfWorkspace> _windows = new();
    private readonly WindowTabBar _tabs;
    private PdfWorkspace _active;
    private readonly IdleTabCloser<PdfWorkspace> _idleTabs;
    private readonly HashSet<PdfWorkspace> _detaching = new();
    private int _idleTabMinutes = AppStore.LoadIdleTabMinutes(ModuleKind.Pdf);
    private Dictionary<ModuleShortcutAction, HotkeyGesture> _shortcuts =
        AppStore.LoadModuleShortcuts()[ModuleKind.Pdf];
    private ThemeMode _theme = ThemeMode.System;
    private string _lastDir = "";

    /// <summary>The active window's title, modified state or page mode changed, or another window became active.</summary>
    public event Action? Changed;

    public PdfWindows()
    {
        BackColor = ModuleTheme.Ui(ModuleKind.Pdf).BgApp;
        _tabs = new WindowTabBar(this) { Visible = false, AccessibleName = Loc.T("PDF windows"), Module = ModuleKind.Pdf };
        _active = CreateWindow();
        _windows.Add(_active);
        _idleTabs = new IdleTabCloser<PdfWorkspace>(
            () => _idleTabMinutes,
            w => ReferenceEquals(w, _active),
            w => !w.Dirty,
            w => _ = CloseWindowAsync(w));
        _idleTabs.Track(_active);
        _active.Visible = true;
        Controls.Add(_tabs);
        Controls.Add(_active);
        Resize += (_, _) => LayoutChrome();
    }

    /// <summary>The window on screen; its document names the module and answers the title bar.</summary>
    public PdfWorkspace Active => _active;

    /// <summary>Whether any window has unsaved changes.</summary>
    public bool AnyDirty => _windows.Any(w => w.Dirty);

    private PdfWorkspace CreateWindow()
    {
        var w = new PdfWorkspace { Visible = false };
        w.ApplyTheme(_theme);
        w.ApplyShortcuts(_shortcuts);
        w.TitleChanged += (_, _) => OnWindowChanged(w);
        w.ViewingChanged += () => OnWindowChanged(w);
        w.OpenDialogRequested = multi =>
        {
            var items = ShowOpenDialog(multi);
            Distribute(items);
            return new List<object>();
        };
        return w;
    }

    private void OnWindowChanged(PdfWorkspace w)
    {
        _tabs.Invalidate();
        if (ReferenceEquals(w, _active)) Changed?.Invoke();
    }

    private PdfWorkspace AddWindow()
    {
        var w = CreateWindow();
        _windows.Add(w);
        _idleTabs.Track(w);
        Controls.Add(w);
        SwitchTo(w);
        return w;
    }

    /// <summary>Opens an empty PDF window on the tab strip's "+".</summary>
    public void NewWindow() => AddWindow();

    private void SwitchTo(PdfWorkspace target)
    {
        if (ReferenceEquals(target, _active) || !_windows.Contains(target)) return;
        _idleTabs.Touch(_active);
        _active.Visible = false;
        _active = target;
        _idleTabs.Touch(target);
        target.Visible = true;
        RefreshTabs();
        target.Activate();
        Changed?.Invoke();
    }

    /// <summary>Brings the window showing <paramref name="path"/> forward; false when no window has it.</summary>
    public bool ActivatePath(string path)
    {
        foreach (var w in _windows)
        {
            if (!PdfWorkspace.SamePath(w.CurrentPath, path)) continue;
            SwitchTo(w);
            return true;
        }
        return false;
    }

    /// <summary>Switches to the next (+1) or previous (-1) window, as Ctrl+Tab does.</summary>
    public void Cycle(int delta)
    {
        if (_windows.Count < 2) return;
        var index = _windows.IndexOf(_active);
        SwitchTo(_windows[(index + delta + _windows.Count) % _windows.Count]);
    }

    private void RefreshTabs()
    {
        var show = _windows.Count > 1;
        if (_tabs.Visible != show) _tabs.Visible = show;
        _tabs.Invalidate();
        LayoutChrome();
    }

    private void LayoutChrome()
    {
        var s = ChromeStyle.Scale(this);
        var w = ClientSize.Width;
        var h = ClientSize.Height;
        var barH = _tabs.Visible ? (int)MathF.Ceiling(WindowTabBar.HeightCss * s) : 0;
        _tabs.SetBounds(0, 0, w, barH);
        _active.SetBounds(0, barH, w, Math.Max(10, h - barH));
    }

    /// <summary>Shows and focuses the active window, starting its PDF app on first use.</summary>
    public void Activate()
    {
        LayoutChrome();
        _active.Activate();
    }

    /// <summary>Opens a file in a window of its own; a file already open comes forward instead.</summary>
    public void OpenPath(string path)
    {
        foreach (var w in _windows)
        {
            if (!PdfWorkspace.SamePath(w.CurrentPath, path)) continue;
            SwitchTo(w);
            return;
        }
        var target = _active.IsBlank ? _active : AddWindow();
        target.OpenPath(path);
    }

    /// <summary>The module's Open dialog, as its Open button shows it: PDFs open in windows of their own.</summary>
    public void OpenFromDialog(bool multi) => Distribute(ShowOpenDialog(multi));

    private List<Dictionary<string, object>> ShowOpenDialog(bool multi) =>
        PdfWorkspace.PickOpenFiles(FindForm(), multi, ref _lastDir);

    // Each PDF picked opens in its own window; pictures together become one new PDF.
    private void Distribute(IReadOnlyList<Dictionary<string, object>> items)
    {
        var pictures = new List<Dictionary<string, object>>();
        foreach (var item in items)
        {
            var name = item.TryGetValue("name", out var n) && n is string s ? s : "";
            if (name.EndsWith(".bk2d", StringComparison.OrdinalIgnoreCase))
            {
                if (item.TryGetValue("path", out var dimensionPath) && dimensionPath is string path && path.Length > 0)
                    DimensionWindow.OpenFile(FindForm(), path);
                continue;
            }
            if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                pictures.Add(item);
                continue;
            }
            if (item.TryGetValue("path", out var v) && v is string pdfPath && pdfPath.Length > 0) OpenPath(pdfPath);
        }
        if (pictures.Count == 0) return;
        var target = _active.IsBlank ? _active : AddWindow();
        target.OpenItems(pictures);
    }

    /// <summary>Asks about the active window's unsaved changes and closes it, or blanks the last window.</summary>
    public Task<bool> CloseActiveAsync() => CloseWindowAsync(_active);

    /// <summary>Asks about one window's unsaved changes and closes it; the last window returns to blank.</summary>
    public async Task<bool> CloseWindowAsync(PdfWorkspace w)
    {
        if (!_windows.Contains(w)) return false;
        if (w.Dirty)
        {
            var r = MessageBox.Show(FindForm(), Loc.T("The PDF has unsaved changes. Save before closing?"),
                Loc.T("Close PDF"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button1);
            if (r == DialogResult.Cancel) return false;
            if (r == DialogResult.Yes && !await w.SaveAsync()) return false;
        }
        RemoveWindow(w);
        return true;
    }

    public async Task CloseOthersAsync(PdfWorkspace keep)
    {
        foreach (var w in _windows.ToArray())
        {
            if (ReferenceEquals(w, keep) || !_windows.Contains(w)) continue;
            if (!await CloseWindowAsync(w)) return;
        }
    }

    /// <summary>Closes every PDF window after asking about unsaved changes; the last returns to blank. False when cancelled.</summary>
    public async Task<bool> CloseAllAsync()
    {
        foreach (var w in _windows.ToArray())
        {
            if (!_windows.Contains(w)) continue;
            if (!await CloseWindowAsync(w)) return false;
        }
        return true;
    }

    private void RemoveWindow(PdfWorkspace w)
    {
        var index = _windows.IndexOf(w);
        if (index < 0) return;
        if (_windows.Count == 1)
        {
            // The last window stays and returns to its blank document.
            w.RequestClose();
            Changed?.Invoke();
            return;
        }
        if (ReferenceEquals(w, _active))
        {
            var next = _windows[index + 1 < _windows.Count ? index + 1 : index - 1];
            _windows.RemoveAt(index);
            DropWindow(w);
            SwitchTo(next);
            return;
        }
        _windows.RemoveAt(index);
        DropWindow(w);
        RefreshTabs();
    }

    private void DropWindow(PdfWorkspace w)
    {
        _idleTabs.Forget(w);
        w.Visible = false;
        Controls.Remove(w);
        w.Dispose();
    }

    /// <summary>Replaces this module's blank window with a document transferred from another app window.</summary>
    internal async Task AdoptTransferAsync(string token)
    {
        await _active.ImportTransferAsync(token);
        _active.Visible = true;
        RefreshTabs();
        LayoutChrome();
        _active.Activate();
        Changed?.Invoke();
    }

    private async Task DetachWindowAsync(PdfWorkspace w, Point? screenPoint)
    {
        if (!_detaching.Add(w)) return;
        var owner = FindForm() as MainForm;
        string? token = null;
        MainForm? target = null;
        try
        {
            token = await w.ExportTransferAsync();
            if (IsDisposed || !_windows.Contains(w))
            {
                PdfTransfers.Release(token);
                token = null;
                return;
            }
            if (AppWindows.Current is not { } windows)
                throw new InvalidOperationException(Loc.T("No application window is available."));
            target = windows.OpenDetachedWindow(screenPoint, owner);
            target.SetPdfMode(true);
            if (!target.PdfMode)
            {
                target.CloseDetachedSilently();
                target = null;
                PdfTransfers.Release(token);
                token = null;
                return;
            }
            await target.PdfWindows.AdoptTransferAsync(token);
            token = null;
            if (IsDisposed || !_windows.Contains(w)) return;
            RemoveDetachedWindow(w);
            AppLog.Info($"Detached PDF: {w.Title}");
        }
        catch (Exception ex)
        {
            if (token != null) PdfTransfers.Release(token);
            AppLog.Error("Could not move the PDF to a new window.", ex);
            try { target?.CloseDetachedSilently(); }
            catch (Exception closeEx)
            {
                AppLog.Warn("Detached PDF window could not be closed after a failed transfer.", closeEx);
            }
            owner?.Toast(Loc.T("Could not open the PDF in a new window."));
        }
        finally
        {
            _detaching.Remove(w);
        }
    }

    private void RemoveDetachedWindow(PdfWorkspace w)
    {
        var index = _windows.IndexOf(w);
        if (index < 0) return;
        if (_windows.Count == 1)
        {
            var fresh = CreateWindow();
            _windows[0] = fresh;
            _active = fresh;
            DropWindow(w);
            Controls.Add(fresh);
            _idleTabs.Track(fresh);
            _idleTabs.Touch(fresh);
            fresh.Visible = true;
            RefreshTabs();
            LayoutChrome();
            fresh.Activate();
            Changed?.Invoke();
            return;
        }
        if (ReferenceEquals(w, _active))
        {
            var next = _windows[index + 1 < _windows.Count ? index + 1 : index - 1];
            _windows.RemoveAt(index);
            DropWindow(w);
            SwitchTo(next);
            return;
        }
        _windows.RemoveAt(index);
        DropWindow(w);
        RefreshTabs();
    }

    internal void SetIdleTabMinutes(int minutes) => _idleTabMinutes = AppStore.NormalizeIdleTabMinutes(minutes);

    internal void CheckIdleTabs(DateTime now) => _idleTabs.Check(now);

    protected override void Dispose(bool disposing)
    {
        if (disposing) _idleTabs.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>Asks about each window with unsaved changes before the app window closes.</summary>
    public async Task<bool> ConfirmAllForCloseAsync()
    {
        foreach (var w in _windows.ToArray())
        {
            if (!w.Dirty) continue;
            var r = MessageBox.Show(FindForm(), Loc.T("The PDF has unsaved changes. Save before closing?"),
                Loc.T("Close BkCad"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button1);
            if (r == DialogResult.Cancel) return false;
            if (r == DialogResult.Yes && !await w.SaveAsync()) return false;
        }
        return true;
    }

    public void ApplyTheme(ThemeMode mode)
    {
        _theme = mode;
        BackColor = ModuleTheme.Ui(ModuleKind.Pdf).BgApp;
        foreach (var w in _windows) w.ApplyTheme(mode);
        _tabs.Invalidate();
    }

    internal void ApplyShortcuts(IReadOnlyDictionary<ModuleShortcutAction, HotkeyGesture> shortcuts)
    {
        _shortcuts = ModuleShortcuts.Normalize(ModuleKind.Pdf, shortcuts);
        foreach (var w in _windows) w.ApplyShortcuts(_shortcuts);
    }

    public void OnLanguageChanged()
    {
        _tabs.AccessibleName = Loc.T("PDF windows");
        _tabs.Invalidate();
        foreach (var w in _windows) w.Invalidate();
    }

    // ---- what the shared tab strip shows and does ----

    IReadOnlyList<WindowTabInfo> IWindowTabSource.WindowTabs
    {
        get
        {
            var tabs = new WindowTabInfo[_windows.Count];
            for (var i = 0; i < tabs.Length; i++)
            {
                var w = _windows[i];
                tabs[i] = new WindowTabInfo(w.Title, "file-text", w.Dirty, ReferenceEquals(w, _active));
            }
            return tabs;
        }
    }

    void IWindowTabSource.ActivateWindowTab(int index)
    {
        if (index >= 0 && index < _windows.Count) SwitchTo(_windows[index]);
    }

    void IWindowTabSource.CloseWindowTab(int index)
    {
        if (index >= 0 && index < _windows.Count) _ = CloseWindowAsync(_windows[index]);
    }

    void IWindowTabSource.NewWindowTab() => NewWindow();

    void IWindowTabSource.CloseOtherWindowTabs(int index)
    {
        if (index >= 0 && index < _windows.Count) _ = CloseOthersAsync(_windows[index]);
    }

    void IWindowTabSource.CloseAllWindowTabs() => _ = CloseAllAsync();

    void IWindowTabSource.DetachWindowTab(int index, Point? screenPoint)
    {
        if (index < 0 || index >= _windows.Count) return;
        _ = DetachWindowAsync(_windows[index], screenPoint);
    }
}
