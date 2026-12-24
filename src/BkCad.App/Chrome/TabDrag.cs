// Dragging a tab out of its strip: capture the pointer on a tab body, turn
// into a drag past a small threshold, and detach the tab when released outside
// the strip. Clicking and middle-clicking keep their normal behaviour.

namespace BkCad.App.Chrome;

internal sealed class TabDragGesture : IDisposable
{
    private const float Threshold = 8f;
    private readonly Control _owner;
    private int _tab = -1;
    private Point _downScreen;
    private bool _armed;
    private bool _dragging;
    private Cursor? _savedCursor;

    public TabDragGesture(Control owner) => _owner = owner;

    public bool Armed => _armed;
    public bool Dragging => _dragging;
    /// <summary>The tab being dragged, or -1 when no drag is in progress.</summary>
    public int DragTab => _dragging ? _tab : -1;

    /// <summary>Start watching a left press on a tab body (not its close button).</summary>
    public void Press(int tab, Point screenPoint)
    {
        Discard();
        _tab = tab;
        _downScreen = screenPoint;
        _armed = true;
        _dragging = false;
        _owner.Capture = true;
    }

    /// <summary>Track pointer movement; true once the pointer has moved past the drag threshold.</summary>
    public bool Move(Point screenPoint)
    {
        if (!_armed) return false;
        if (_dragging) return true;
        var dx = screenPoint.X - _downScreen.X;
        var dy = screenPoint.Y - _downScreen.Y;
        if (dx * dx + dy * dy < Threshold * Threshold) return false;
        _dragging = true;
        Tooltips.Hide();
        _savedCursor = _owner.Cursor;
        _owner.Cursor = Cursors.SizeAll;
        _owner.Invalidate();
        return true;
    }

    /// <summary>Reset after a completed gesture, returning whether it had become a drag.</summary>
    public bool End(out int tab)
    {
        tab = _dragging ? _tab : -1;
        var dragged = _dragging;
        Release();
        return dragged;
    }

    /// <summary>Cancel an unfinished gesture, restoring the cursor and capture.</summary>
    public void Cancel()
    {
        if (!_armed && !_dragging) return;
        var dragged = _dragging;
        Release();
        if (dragged) _owner.Invalidate();
    }

    private void Discard()
    {
        _armed = false;
        _dragging = false;
        _tab = -1;
    }

    private void Release()
    {
        var dragged = _dragging;
        Discard();
        if (dragged)
        {
            _owner.Cursor = _savedCursor ?? Cursors.Default;
            _savedCursor = null;
            _owner.Invalidate();
        }
        if (_owner.Capture) _owner.Capture = false;
    }

    public void Dispose() => Cancel();
}
