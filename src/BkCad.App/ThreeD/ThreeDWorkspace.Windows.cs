// Multiple part windows in the 3D workspace: every opened part (or assembly)
// keeps its own session, camera, selection and panel; the tab strip under the
// ribbon switches between them, and a part opened from an assembly goes back to
// the assembly window instead of replacing it.

using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.ThreeD;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using BkCad.ThreeD.Platform;
using BkCad.ThreeD.Render;

namespace BkCad.App.ThreeD;

internal sealed partial class ThreeDWorkspace : IWindowTabSource
{
    /// <summary>One open part: its document session and the view state kept while it is not shown.</summary>
    private sealed class PartWindow
    {
        public ThreeDSession Session = null!;
        public PartLocation? Location;
        /// <summary>The file this window was opened from; imported files have no part Location.</summary>
        public string? SourcePath;
        public AssemblyModel? Assembly;
        public readonly HashSet<string> HiddenLeaves = new(StringComparer.Ordinal);
        public readonly HashSet<string> Expanded = new(StringComparer.Ordinal);
        /// <summary>The assembly window this part was opened from; null for a stand-alone document.</summary>
        public PartWindow? Parent;
        public string? ParentLeafId;
        public int Revision;
        public int DocumentVersion;
        public (int Version, Task<bool> Task)? QueuedSave;
        public string ShownColor = "";
        public string StatusText = "Ready";
        public string RebuildText = "";
        public string RebuildLast = "";
        public string RebuildTitle = "";
        public int RebuildRequest;
        /// <summary>The document changed and the geometry on screen is not current.</summary>
        public bool Stale;
        public bool FineMesh;
        public bool FineBlocked;
        public bool CoarseFirst;
        public double MeshQuality = double.NaN;
        public PropertyPanel? Panel;
        public CameraState Camera;
        public bool HasCamera;
        public List<CameraState> History = new();
        public string DisplayStyle = DisplayStyles.ShadedEdges;
        public SectionPlane? Section;
        public string? TreeSelectedId;
        public bool TreeSelectionMuted;
        public bool ShowStart;
        public bool ReleasePending;
        public bool Released;
        public Action? StoreWatch;
    }

    private readonly List<PartWindow> _windows = new();
    private PartWindow _active = null!;
    private WindowTabBar? _winBar;
    private readonly IdleTabCloser<PartWindow> _idleTabs;
    private int _idleTabMinutes = AppStore.LoadIdleTabMinutes(ModuleKind.ThreeD);
    private PartWindow? _coarseWaitWin;
    private PartWindow? _buildingWin;
    private ModelBuilder? _buildingComponentSource;
    private readonly List<PartWindow> _pendingReleases = new();
    private readonly HashSet<PartWindow> _detaching = new();

    // The active window's state, so the single-window code paths keep reading and
    // writing these names while every window holds its own copy.
    private ThreeDSession _session => _active.Session;
    private PartLocation? _location { get => _active.Location; set => _active.Location = value; }
    private int _revision { get => _active.Revision; set => _active.Revision = value; }
    private int _documentVersion { get => _active.DocumentVersion; set => _active.DocumentVersion = value; }
    private string _shownColor { get => _active.ShownColor; set => _active.ShownColor = value; }
    private string _statusText { get => _active.StatusText; set => _active.StatusText = value; }
    private string _rebuildText { get => _active.RebuildText; set => _active.RebuildText = value; }
    private string _rebuildLast { get => _active.RebuildLast; set => _active.RebuildLast = value; }
    private string _rebuildTitle { get => _active.RebuildTitle; set => _active.RebuildTitle = value; }
    private int _rebuildRequest { get => _active.RebuildRequest; set => _active.RebuildRequest = value; }
    private bool _fineMesh { get => _active.FineMesh; set => _active.FineMesh = value; }
    private bool _fineBlocked { get => _active.FineBlocked; set => _active.FineBlocked = value; }
    private bool _coarseFirst { get => _active.CoarseFirst; set => _active.CoarseFirst = value; }
    private double _meshQuality { get => _active.MeshQuality; set => _active.MeshQuality = value; }
    private PropertyPanel? _panel { get => _active.Panel; set => _active.Panel = value; }
    private AssemblyModel? _assembly { get => _active.Assembly; set => _active.Assembly = value; }
    private HashSet<string> _hiddenLeaves => _active.HiddenLeaves;
    private HashSet<string> _expanded => _active.Expanded;

    private float WindowBarHeightCss => _windows.Count > 1 ? WindowTabBar.HeightCss : 0f;

    private PartWindow CreateWindow()
    {
        var win = new PartWindow { Session = new ThreeDSession() };
        win.Session.Settings = _settings;
        win.StoreWatch = win.Session.Store.On(reason => OnWindowStoreChange(win, reason));
        return win;
    }

    private void OnWindowStoreChange(PartWindow win, string reason)
    {
        if (!ReferenceEquals(win, _active))
        {
            if (reason == "load")
            {
                win.DocumentVersion++;
                CancelReadRequests();
                CancelBuildRequest();
                win.ShownColor = ColorKeyOf(win.Session.Store.Doc);
            }
            if (reason != "saved") win.Revision++;
            win.Stale = true;
            RefreshWindowBar();
            return;
        }
        OnStoreChange(reason);
    }

    private static bool SameFile(string? a, string? b)
    {
        if (a == null || b == null) return false;
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }

    private PartWindow? FindFileWindow(string? path)
    {
        if (path == null) return null;
        foreach (var w in _windows)
            if ((w.Location is { IsFile: true } loc && SameFile(loc.Path, path)) || SameFile(w.SourcePath, path)) return w;
        return null;
    }

    private PartWindow? FindPartWindow(PartWindow parent, string leafId)
    {
        foreach (var w in _windows)
            if (!ReferenceEquals(w, parent) && ReferenceEquals(w.Parent, parent) && w.ParentLeafId == leafId) return w;
        return null;
    }

    /// <summary>An awaited step was overtaken: the window was closed or loaded with another document.</summary>
    private bool Changed(PartWindow win, int docVersion) =>
        docVersion != win.DocumentVersion || !_windows.Contains(win);

    private PartWindow? ParentWindow => _active.Parent is { } p && _windows.Contains(p) ? p : null;

    /// <summary>Brings the window holding <paramref name="path"/> forward; false when no window has it.</summary>
    internal bool ActivatePath(string path)
    {
        if (FindFileWindow(path) is not { } w) return false;
        SwitchTo(w);
        return true;
    }

    private void SwitchTo(PartWindow target, bool cancelPending = true)
    {
        if (ReferenceEquals(target, _active) || !_windows.Contains(target)) return;
        if (cancelPending) CancelReadRequests();
        CancelBuildRequest();
        _idleTabs.Touch(_active);
        SaveWindowView(_active);
        _active = target;
        _idleTabs.Touch(target);
        RestoreWindow(target);
    }

    private void SaveWindowView(PartWindow w)
    {
        var cam = _viewport.Camera;
        cam.StopAnimation();
        w.Camera = cam.State();
        w.HasCamera = true;
        w.History = _viewport.SaveHistory();
        w.DisplayStyle = _viewport.Renderer.DisplayStyle;
        w.Section = _viewport.Renderer.Section;
        w.ShowStart = _start.Visible;
        if (w.Assembly != null && _tree != null)
        {
            w.TreeSelectedId = _tree.SelectedId;
            w.TreeSelectionMuted = _treeHighlightMuted;
        }
        w.StatusText = _statusText;
    }

    private void RestoreWindow(PartWindow w)
    {
        _statusTimer.Stop();
        _confirmHot = 0;
        _confirmDown = 0;
        _splitDrag = false;
        _hudHot = null;
        _hudDown = null;
        _toastHot = null;
        _toastDown = null;
        _hoverTag = "";
        w.Session.Settings = _settings;
        _viewport.SetSession(w.Session);
        var r = _viewport.Renderer;
        r.DisplayStyle = w.DisplayStyle;
        r.Section = w.Section;
        if (w.HasCamera)
        {
            var cam = _viewport.Camera;
            cam.StopAnimation();
            cam.SetState(w.Camera);
        }
        _viewport.RestoreHistory(w.History);
        if (_panel != null)
        {
            _panel.OnFilterChange = () => _viewport.RehoverSoon();
            ShowPmHost();
        }
        else
        {
            _pm.Unmount();
            LayoutTree();
        }
        if (_tree != null && _assembly != null)
        {
            _syncingTreeSelection = true;
            try
            {
                _tree.SetSelection(w.TreeSelectedId);
            }
            finally
            {
                _syncingTreeSelection = false;
            }
            _treeHighlightMuted = w.TreeSelectionMuted;
        }
        else
        {
            _treeHighlightMuted = false;
        }
        if (w.ShowStart) ShowStartCard(); else HideStartCard();
        if (w.Stale)
        {
            RebuildNow();
        }
        else
        {
            _viewport.SetLoading(false);
            _viewport.SyncModel();
        }
        _commands?.NotifyChanged();
        RefreshWindowBar();
        SyncChrome();
        ArrangeChildren();
        Invalidate();
        if (!w.ShowStart && !_pm.ContainsFocus) FocusViewport();
    }

    private void ShowStartCard()
    {
        if (_start == null) return;
        _active.ShowStart = true;
        _start.ShowCard();
    }

    private void HideStartCard()
    {
        if (_start == null) return;
        _active.ShowStart = false;
        _start.HideCard();
    }

    /// <summary>The window a newly opened document goes into: the active window while it is
    /// still empty (the start screen), otherwise a new window.</summary>
    private PartWindow CommitOpenTarget()
    {
        if (_active.Location == null && _active.Session.Store.Doc.Features.Count == 0 && !_active.Session.Dirty && _active.Panel == null)
        {
            HideStartCard();
            return _active;
        }
        var win = CreateWindow();
        _windows.Add(win);
        _idleTabs.Track(win);
        SwitchTo(win, cancelPending: false);
        return win;
    }

    /// <summary>Opens an empty part window on the start screen (the tab strip's "+").</summary>
    private void NewWindow()
    {
        if (!_activated) return;
        var win = CreateWindow();
        win.ShowStart = true;
        _windows.Add(win);
        _idleTabs.Track(win);
        SwitchTo(win);
        NewDocument("Part1");
        ShowStartCard();
        RefreshWindowBar();
        ArrangeChildren();
        Invalidate();
    }

    private void CloseWindow(PartWindow w)
    {
        if (!_windows.Contains(w)) return;
        if (ReferenceEquals(w, _active))
        {
            CancelReadRequests();
            CancelBuildRequest();
            ExitModes();
            if (_windows.Count == 1)
            {
                ResetToStartScreen();
                return;
            }
            var index = _windows.IndexOf(w);
            var next = _windows[index + 1 < _windows.Count ? index + 1 : index - 1];
            _windows.Remove(w);
            _idleTabs.Forget(w);
            DetachChildren(w);
            SwitchTo(next);
            ReleaseWindow(w);
        }
        else
        {
            DisposePanel(w);
            _windows.Remove(w);
            _idleTabs.Forget(w);
            DetachChildren(w);
            ReleaseWindow(w);
        }
        RefreshWindowBar();
        LayoutTree();
        _commands?.NotifyChanged();
        SyncChrome();
        Invalidate();
    }

    private void CloseOtherWindows(PartWindow keep)
    {
        foreach (var w in _windows.ToList())
            if (!ReferenceEquals(w, keep)) CloseWindow(w);
    }

    /// <summary>Closes every part window; the last one returns to the start screen.</summary>
    public void CloseAllWindows()
    {
        if (!_activated) return;
        foreach (var w in _windows.ToArray())
        {
            if (!_windows.Contains(w)) continue;
            if (_windows.Count == 1 && _start.Visible) break;
            CloseWindow(w);
        }
    }

    private void DetachChildren(PartWindow w)
    {
        foreach (var other in _windows)
        {
            if (!ReferenceEquals(other.Parent, w)) continue;
            other.Parent = null;
            other.ParentLeafId = null;
            other.Session.Component = null;
        }
    }

    /// <summary>Closes the last window's part: a fresh window shows the start screen and the old one is released.</summary>
    private void ResetToStartScreen()
    {
        var old = _active;
        CancelReadRequests();
        CancelBuildRequest();
        ExitModes();
        var fresh = CreateWindow();
        _windows.Remove(old);
        _idleTabs.Forget(old);
        DetachChildren(old);
        _windows.Add(fresh);
        _active = fresh;
        _idleTabs.Track(fresh);
        _viewport.SetSession(fresh.Session);
        NewDocument("Part1");
        ReleaseWindow(old);
        _statusTimer.Stop();
        _statusText = DefaultStatus();
        ShowStartCard();
        RefreshWindowBar();
        LayoutTree();
        SyncChrome();
        Invalidate();
    }

    /// <summary>Drops a closed window's document, geometry and cached shapes. A background build of the
    /// window (or a child build still reading its builder) releases it when that build finishes.</summary>
    private void ReleaseWindow(PartWindow w)
    {
        if (w.Released) return;
        ReleaseWorkingDirectory(w);
        if (ReferenceEquals(w, _buildingWin) || ReferenceEquals(w.Session.Builder, _buildingComponentSource))
        {
            if (!w.ReleasePending)
            {
                w.ReleasePending = true;
                _pendingReleases.Add(w);
            }
            return;
        }
        w.Released = true;
        w.ReleasePending = false;
        _pendingReleases.Remove(w);
        if (ReferenceEquals(_coarseWaitWin, w))
        {
            _coarseWaitWin = null;
            _coarseWait.Stop();
        }
        DisposePanel(w);
        _tree?.ForgetModel(w.Assembly);
        w.Parent = null;
        w.ParentLeafId = null;
        w.Location = null;
        w.SourcePath = null;
        w.Assembly = null;
        w.HiddenLeaves.Clear();
        w.Expanded.Clear();
        w.TreeSelectedId = null;
        w.TreeSelectionMuted = false;
        w.Camera = null!;
        w.HasCamera = false;
        w.History.Clear();
        w.Section = null;
        w.Panel = null;
        w.QueuedSave = null;
        w.Stale = false;
        w.ShowStart = false;
        w.StoreWatch?.Invoke();
        w.StoreWatch = null;
        w.Session.Release();
    }

    private void FlushPendingReleases()
    {
        if (_pendingReleases.Count == 0) return;
        foreach (var w in _pendingReleases.ToList())
            if (!w.Released) ReleaseWindow(w);
    }

    private static void ReleaseWorkingDirectory(PartWindow w)
    {
        var dirs = new List<string>();
        void AddFile(string? path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(dir)) dirs.Add(dir);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            {
            }
        }
        if (w.Location is { IsFile: true } loc) AddFile(loc.Path);
        AddFile(w.SourcePath);
        foreach (var f in w.Session.Store.Doc.Features.OfType<ImportFeature>()) AddFile(f.SourcePath);
        if (dirs.Count == 0) return;
        try
        {
            var cwd = Environment.CurrentDirectory;
            foreach (var dir in dirs)
            {
                if (!IsSameOrUnder(cwd, dir)) continue;
                var baseDir = AppContext.BaseDirectory;
                if (IsSameOrUnder(baseDir, dir)) baseDir = Path.GetTempPath();
                try { Environment.CurrentDirectory = baseDir; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
        }
    }

    private static bool IsSameOrUnder(string path, string root)
    {
        try
        {
            var p = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(p, r, StringComparison.OrdinalIgnoreCase)) return true;
            return p.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private void DisposePanel(PartWindow w)
    {
        var p = w.Panel;
        if (p == null) return;
        w.Panel = null;
        if (ReferenceEquals(w, _active))
        {
            _confirmHot = 0;
            _confirmDown = 0;
        }
        _closingPanel = true;
        try
        {
            p.Cancel();
            p.Dispose();
        }
        finally
        {
            _closingPanel = false;
        }
        if (ReferenceEquals(w, _active)) _pm.Unmount();
    }

    private void RefreshWindowBar()
    {
        if (_winBar == null) return;
        var show = _activated && _windows.Count > 1;
        if (_winBar.Visible != show)
        {
            _winBar.Visible = show;
            ArrangeChildren();
        }
        _winBar.Invalidate();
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
                var icon = ThreeDIcon(w.Assembly != null || w.Parent != null ? "assembly" : "part");
                tabs[i] = new WindowTabInfo(w.Session.DocName, icon, w.Session.Dirty, ReferenceEquals(w, _active));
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
        if (index >= 0 && index < _windows.Count) CloseWindow(_windows[index]);
    }

    void IWindowTabSource.NewWindowTab() => NewWindow();

    void IWindowTabSource.CloseOtherWindowTabs(int index)
    {
        if (index >= 0 && index < _windows.Count) CloseOtherWindows(_windows[index]);
    }

    void IWindowTabSource.CloseAllWindowTabs() => CloseAllWindows();

    void IWindowTabSource.DetachWindowTab(int index, Point? screenPoint)
    {
        if (index < 0 || index >= _windows.Count) return;
        var w = _windows[index];
        if (_detaching.Contains(w)) return;
        _ = DetachWindowAsync(w, screenPoint);
    }

    private async Task DetachWindowAsync(PartWindow w, Point? screenPoint)
    {
        if (!_windows.Contains(w) || w.Released) return;
        _detaching.Add(w);
        MainForm? target = null;
        try
        {
            if (AppWindows.Current is not { } windows) return;
            while (_windows.Contains(w) && !w.Released && _rebuildBusy &&
                   (ReferenceEquals(w, _active) || ReferenceEquals(w, _buildingWin) ||
                    ReferenceEquals(w.Session.Builder, _buildingComponentSource)))
            {
                _buildRequest?.Cancel();
                var idle = _rebuildIdle;
                if (idle == null) break;
                await idle.Task;
            }
            if (!_windows.Contains(w) || w.Released) return;
            try
            {
                target = windows.OpenDetachedWindow(screenPoint, _host);
            }
            catch (Exception ex)
            {
                AppLog.Error("Could not open a new window for the detached 3D window.", ex);
                _host.Toast("Could not open a new window.");
                return;
            }
            target.SetThreeDMode(true);
            if (!target.ThreeDMode || !_windows.Contains(w) || w.Released)
            {
                target.CloseDetachedSilently();
                ResumeDetachedSource(w);
                return;
            }
            if (_rebuildBusy &&
                (ReferenceEquals(w, _active) || ReferenceEquals(w, _buildingWin) ||
                 ReferenceEquals(w.Session.Builder, _buildingComponentSource)))
            {
                target.CloseDetachedSilently();
                ResumeDetachedSource(w);
                return;
            }
            var wasActive = ReferenceEquals(w, _active);
            if (wasActive)
            {
                CancelReadRequests();
                CancelBuildRequest();
                SaveWindowView(w);
                if (_panel != null)
                {
                    _confirmHot = 0;
                    _confirmDown = 0;
                    _panel.ReleaseOverlay();
                    _pm.Unmount();
                }
            }
            DetachChildren(w);
            w.Parent = null;
            w.ParentLeafId = null;
            w.Session.Component = null;
            w.StoreWatch?.Invoke();
            w.StoreWatch = null;
            var i = _windows.IndexOf(w);
            _windows.RemoveAt(i);
            _idleTabs.Forget(w);
            if (ReferenceEquals(_coarseWaitWin, w))
            {
                _coarseWaitWin = null;
                _coarseWait.Stop();
            }
            if (_windows.Count > 0)
            {
                if (wasActive)
                {
                    _active = _windows[Math.Min(i, _windows.Count - 1)];
                    _idleTabs.Touch(_active);
                    RestoreWindow(_active);
                }
                RefreshWindowBar();
                LayoutTree();
                _commands?.NotifyChanged();
                SyncChrome();
                Invalidate();
            }
            else
            {
                var fresh = CreateWindow();
                _windows.Add(fresh);
                _active = fresh;
                _idleTabs.Track(fresh);
                _viewport.SetSession(fresh.Session);
                _viewport.Renderer.DisplayStyle = fresh.DisplayStyle;
                _viewport.Renderer.Section = fresh.Section;
                NewDocument("Part1");
                _statusTimer.Stop();
                _statusText = DefaultStatus();
                ShowStartCard();
                RefreshWindowBar();
                LayoutTree();
                SyncChrome();
                Invalidate();
            }
            target.ThreeDWorkspace.AdoptDetachedWindow(w);
            AppLog.Info($"Detached 3D window: {w.Session.DocName}");
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not detach the 3D window.", ex);
            _host.Toast("Could not detach the window.");
            if (target is { IsDisposed: false } && !target.IsDisposed) target.CloseDetachedSilently();
            ResumeDetachedSource(w);
        }
        finally
        {
            _detaching.Remove(w);
        }
    }

    private void ResumeDetachedSource(PartWindow w)
    {
        if (!_windows.Contains(w) || w.Released || !w.Stale || _rebuildBusy) return;
        if (ReferenceEquals(w, _active)) RebuildNow();
    }

    /// <summary>Takes a part window from another app window, replacing this one's empty start window.</summary>
    private void AdoptDetachedWindow(PartWindow moved)
    {
        var old = _active;
        CancelReadRequests();
        CancelBuildRequest();
        if (_windows.Count == 1 && ReferenceEquals(_windows[0], old))
        {
            _windows.RemoveAt(0);
            _idleTabs.Forget(old);
            DetachChildren(old);
            ReleaseWindow(old);
        }
        _windows.Add(moved);
        _idleTabs.Track(moved);
        moved.StoreWatch?.Invoke();
        moved.StoreWatch = moved.Session.Store.On(reason => OnWindowStoreChange(moved, reason));
        moved.Panel?.Rebind(this);
        moved.CoarseFirst = false;
        _active = moved;
        _idleTabs.Touch(moved);
        RestoreWindow(moved);
    }

    internal void SetIdleTabMinutes(int minutes) => _idleTabMinutes = AppStore.NormalizeIdleTabMinutes(minutes);

    internal void CheckIdleTabs(DateTime now) => _idleTabs.Check(now);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelReadRequests();
            CancelBuildRequest();
            _commands.Changed -= OnCommandsChanged;
            Loc.Changed -= OnLanguageChanged;
            _activated = false;
            _idleTabs.Dispose();
            _toastTimer.Stop();
            _toastTimer.Dispose();
            _coarseWait.Stop();
            _coarseWait.Dispose();
            _rebuildClock.Stop();
            _rebuildClock.Dispose();
            _statusTimer.Stop();
            _statusTimer.Dispose();
            foreach (var w in _windows.ToList())
            {
                DisposePanel(w);
                ReleaseWindow(w);
            }
            _windows.Clear();
            FlushPendingReleases();
        }
        base.Dispose(disposing);
    }
}
