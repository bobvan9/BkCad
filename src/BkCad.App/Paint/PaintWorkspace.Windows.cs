// Multiple picture windows inside the PIC module: every open picture keeps its own
// history, tool state and canvas view; the tab strip between the ribbon and the
// canvas switches between them, and opening or creating a picture adds a window
// instead of replacing the one on screen (the active window is reused only while
// it is still empty).

using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.Imaging;
using SkiaSharp;
using ImageFormat = BkCad.Imaging.ImageFormat;

namespace BkCad.App.Paint;

internal sealed partial class PaintWorkspace : IWindowTabSource
{
    /// <summary>The canvas framing kept while a window is not shown.</summary>
    internal readonly record struct CanvasView(float Zoom, SKPoint Offset, bool FitMode, int Rotation = 0);

    /// <summary>Pasted pictures waiting for the user to move/resize them before they are applied.</summary>
    private sealed class PasteSession
    {
        public readonly List<ImageAnnotation> Blocks = new();
        public Guid? SelectedId;
        public bool DiscardDocumentOnCancel;
        private bool _disposed;

        public void DisposeImages()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var block in Blocks) block.Image.Dispose();
            Blocks.Clear();
        }
    }

    /// <summary>One open picture: its document and the editing state kept while it is not shown.</summary>
    private sealed class PictureWindow
    {
        public PaintHistory? History;
        public PaintState? SavedState;
        public string? Path;
        public ImageFormat? Format;
        public string Title = "";
        public int NextNumber = 1;
        public PaintTool Tool = PaintTool.Pen;
        public SKColor Color = DefaultColor;
        public float StrokeWidth = 3f;
        public bool FillShapes;
        public bool Viewing;
        public CanvasView View;
        public bool HasView;
        public Guid? ActivePasteId;
        public Guid? ActiveTextId;
        public PasteSession? Paste;
        public bool Dirty => History != null && (!ReferenceEquals(History.Current, SavedState) ||
                                                (Paste is { Blocks.Count: > 0 }));
    }

    private readonly List<PictureWindow> _windows = new();
    private PictureWindow _active = null!;
    private WindowTabBar _tabs = null!;
    private readonly IdleTabCloser<PictureWindow> _idleTabs;
    private int _idleTabMinutes = AppStore.LoadIdleTabMinutes(ModuleKind.Pic);
    private bool _notifiedViewing;

    // The active window's state, so the single-window code paths keep reading and
    // writing these names while every window holds its own copy.
    private PaintHistory? _history { get => _active.History; set => _active.History = value; }
    private PaintState? _savedState { get => _active.SavedState; set => _active.SavedState = value; }
    private string? _path { get => _active.Path; set => _active.Path = value; }
    private ImageFormat? _format { get => _active.Format; set => _active.Format = value; }
    private string _title { get => _active.Title; set => _active.Title = value; }
    private int _nextNumber { get => _active.NextNumber; set => _active.NextNumber = value; }
    private PaintTool _tool { get => _active.Tool; set => _active.Tool = value; }
    private SKColor _color { get => _active.Color; set => _active.Color = value; }
    private float _strokeWidth { get => _active.StrokeWidth; set => _active.StrokeWidth = value; }
    private bool _fillShapes { get => _active.FillShapes; set => _active.FillShapes = value; }
    private bool _viewing { get => _active.Viewing; set => _active.Viewing = value; }
    private PasteSession? _paste { get => _active.Paste; set => _active.Paste = value; }
    private Guid? _activeTextId { get => _active.ActiveTextId; set => _active.ActiveTextId = value; }

    /// <summary>Whether any window has unsaved changes.</summary>
    public bool AnyDirty => _windows.Any(w => w.Dirty);

    private static PictureWindow CreateWindow() => new() { Title = Loc.T("Untitled.png") };

    private static bool SamePath(string? a, string? b)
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

    private PictureWindow? FindFileWindow(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        foreach (var w in _windows)
            if (SamePath(w.Path, path)) return w;
        return null;
    }

    /// <summary>Brings the window showing <paramref name="path"/> forward; false when no window has it.</summary>
    public bool ActivatePath(string path)
    {
        if (FindFileWindow(path) is not { } w) return false;
        SwitchTo(w);
        return true;
    }

    /// <summary>Opens an empty picture window on the start screen (the tab strip's "+").</summary>
    private PictureWindow AddWindow()
    {
        var win = CreateWindow();
        _windows.Add(win);
        _idleTabs.Track(win);
        SwitchTo(win);
        return win;
    }

    private void SwitchTo(PictureWindow target)
    {
        if (ReferenceEquals(target, _active) || !_windows.Contains(target)) return;
        _idleTabs.Touch(_active);
        SaveWindowView(_active);
        _active = target;
        _idleTabs.Touch(target);
        RestoreWindow(target);
    }

    /// <summary>Switches to the next (+1) or previous (-1) window, as Ctrl+Tab does.</summary>
    public void Cycle(int delta)
    {
        if (_windows.Count < 2) return;
        var index = _windows.IndexOf(_active);
        SwitchTo(_windows[(index + delta + _windows.Count) % _windows.Count]);
    }

    private void SaveWindowView(PictureWindow w)
    {
        if (w.History == null) return;
        w.View = _canvas.SaveView();
        w.HasView = true;
    }

    private void RestoreWindow(PictureWindow w)
    {
        _pointerText = "";
        _canvas.OnDocumentSwitched(w.HasView ? w.View : null);
        RefreshTabs();
        RefreshStatus();
        NotifyTitle();
        NotifyViewingIfChanged();
        if (Visible) _canvas.Focus();
    }

    private void RefreshTabs()
    {
        var show = _windows.Count > 1;
        if (_tabs.Visible != show) _tabs.Visible = show;
        _tabs.Invalidate();
        LayoutChrome();
    }

    private void NotifyViewingIfChanged()
    {
        if (_notifiedViewing == _viewing) return;
        _notifiedViewing = _viewing;
        ViewingChanged?.Invoke();
    }

    private void RemoveWindow(PictureWindow w)
    {
        var index = _windows.IndexOf(w);
        if (index < 0 || _windows.Count <= 1) return;
        w.Paste?.DisposeImages();
        w.Paste = null;
        _windows.RemoveAt(index);
        _idleTabs.Forget(w);
        if (ReferenceEquals(w, _active))
        {
            _active = _windows[Math.Min(index, _windows.Count - 1)];
            RestoreWindow(_active);
            return;
        }
        RefreshTabs();
    }

    // Closes one window after asking about unsaved changes; the others stay, and the last
    // window returns to its empty start screen. False when the user cancelled.
    private bool CloseWindow(PictureWindow w)
    {
        if (!_windows.Contains(w)) return true;
        if (w.History == null)
        {
            if (_windows.Count > 1) RemoveWindow(w);
            return true;
        }
        var previous = _active;
        if (w.Dirty)
        {
            if (!ReferenceEquals(w, _active)) SwitchTo(w);
            var r = MessageBox.Show(FindForm(), Loc.T("The picture has unsaved changes. Save before closing?"),
                Loc.T("Close picture"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button1);
            if (r == DialogResult.Cancel || (r == DialogResult.Yes && !Save()))
            {
                if (!ReferenceEquals(previous, w) && _windows.Contains(previous)) SwitchTo(previous);
                return false;
            }
        }
        if (_windows.Count == 1)
        {
            ClearDocument();
            return true;
        }
        RemoveWindow(w);
        if (!ReferenceEquals(previous, w) && _windows.Contains(previous) && !ReferenceEquals(previous, _active))
            SwitchTo(previous);
        return true;
    }

    /// <summary>Asks about the active window's unsaved changes and closes it.</summary>
    public void CloseActiveWindow() => CloseWindow(_active);

    private void CloseOtherWindows(PictureWindow keep)
    {
        foreach (var w in _windows.ToArray())
            if (!ReferenceEquals(w, keep) && _windows.Contains(w) && !CloseWindow(w)) return;
    }

    /// <summary>Closes every picture window after asking about unsaved changes; the last returns to its empty start screen.</summary>
    public bool CloseAllWindows()
    {
        foreach (var w in _windows.ToArray())
        {
            if (!_windows.Contains(w)) continue;
            if (!CloseWindow(w)) return false;
        }
        return true;
    }

    /// <summary>Asks about each window with unsaved changes before the app window closes.</summary>
    public bool ConfirmAllForClose()
    {
        foreach (var w in _windows.ToArray())
        {
            if (!w.Dirty) continue;
            if (!ReferenceEquals(w, _active)) SwitchTo(w);
            var r = MessageBox.Show(FindForm(), Loc.T("The picture has unsaved changes. Save before closing?"),
                Loc.T("Close BkCad"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button1);
            if (r == DialogResult.Cancel) return false;
            if (r == DialogResult.Yes && !Save()) return false;
        }
        return true;
    }

    // The last window returns to the start screen and forgets its picture.
    private void ClearDocument()
    {
        if (_windows.Count != 1 || _history == null) return;
        _viewing = false;
        _canvas.CancelDraft();
        _history = null;
        _savedState = null;
        _path = null;
        _format = null;
        _title = Loc.T("Untitled.png");
        _nextNumber = 1;
        _pointerText = "";
        _active.Paste?.DisposeImages();
        _active.Paste = null;
        _active.ActivePasteId = null;
        _active.ActiveTextId = null;
        RefreshTabs();
        RefreshStatus();
        NotifyTitle();
        NotifyViewingIfChanged();
        _canvas.Invalidate();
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
                tabs[i] = new WindowTabInfo(w.Title, "image", w.Dirty, ReferenceEquals(w, _active));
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

    void IWindowTabSource.NewWindowTab() => AddWindow();

    void IWindowTabSource.CloseOtherWindowTabs(int index)
    {
        if (index >= 0 && index < _windows.Count) CloseOtherWindows(_windows[index]);
    }

    void IWindowTabSource.CloseAllWindowTabs() => CloseAllWindows();

    void IWindowTabSource.DetachWindowTab(int index, Point? screenPoint)
    {
        if (index < 0 || index >= _windows.Count) return;
        if (AppWindows.Current is not { } windows) return;
        var owner = FindForm() as MainForm;
        var w = _windows[index];
        MainForm target;
        try
        {
            target = windows.OpenDetachedWindow(screenPoint, owner);
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not open a new window for the detached picture.", ex);
            owner?.Toast("Could not open a new window.");
            return;
        }
        target.SetPaintMode(true);
        if (!target.PaintMode)
        {
            target.CloseDetachedSilently();
            return;
        }
        var wasActive = ReferenceEquals(w, _active);
        if (wasActive) SaveWindowView(w);
        var i = _windows.IndexOf(w);
        _windows.RemoveAt(i);
        _idleTabs.Forget(w);
        if (_windows.Count > 0)
        {
            if (wasActive)
            {
                _active = _windows[Math.Min(i, _windows.Count - 1)];
                _idleTabs.Touch(_active);
                RestoreWindow(_active);
            }
            else
            {
                RefreshTabs();
            }
        }
        else
        {
            var fresh = CreateWindow();
            _windows.Add(fresh);
            _idleTabs.Track(fresh);
            _active = fresh;
            _idleTabs.Touch(fresh);
            RestoreWindow(fresh);
        }
        target.PaintWorkspace.AdoptDetachedWindow(w);
        AppLog.Info($"Detached picture: {w.Title}");
    }

    /// <summary>Takes a picture window from another app window, replacing this one's empty start window.</summary>
    private void AdoptDetachedWindow(PictureWindow moved)
    {
        var old = _active;
        if (_windows.Count == 1 && old.History == null && ReferenceEquals(_windows[0], old))
        {
            old.Paste?.DisposeImages();
            old.Paste = null;
            _windows.RemoveAt(0);
            _idleTabs.Forget(old);
        }
        _windows.Add(moved);
        _idleTabs.Track(moved);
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
            foreach (var w in _windows)
            {
                w.Paste?.DisposeImages();
                w.Paste = null;
            }
            _idleTabs.Dispose();
        }
        base.Dispose(disposing);
    }
}
