namespace BkCad.Imaging;

/// <summary>Undo/redo stack of whole-document states. Bitmaps are shared between states until an operation replaces them.</summary>
public sealed class PaintHistory
{
    private readonly record struct Entry(PaintState Before, PaintState After);

    private readonly List<Entry> _undo = new();
    private readonly List<Entry> _redo = new();

    public PaintState Current { get; private set; }

    /// <summary>Oldest entries are dropped while the distinct bitmaps referenced by the history exceed this size.</summary>
    public long MaxBytes { get; set; } = 512L * 1024 * 1024;

    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public PaintHistory(PaintState initial)
    {
        Current = initial ?? throw new ArgumentNullException(nameof(initial));
    }

    public void Reset(PaintState state)
    {
        _undo.Clear();
        _redo.Clear();
        Current = state;
    }

    public void Push(PaintState next)
    {
        _undo.Add(new Entry(Current, next));
        _redo.Clear();
        Current = next;
        Trim();
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        var e = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(e);
        Current = e.Before;
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        var e = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(e);
        Current = e.After;
        return true;
    }

    private void Trim()
    {
        while (_undo.Count > 1 && TotalBytes() > MaxBytes) _undo.RemoveAt(0);
    }

    internal long TotalBytesForTest() => TotalBytes();

    private long TotalBytes()
    {
        var seen = new HashSet<SkiaSharp.SKBitmap>(ReferenceEqualityComparer.Instance);
        long total = 0;
        void Add(PaintState s)
        {
            if (seen.Add(s.Base)) total += s.ByteSize;
        }
        Add(Current);
        foreach (var e in _undo) { Add(e.Before); Add(e.After); }
        foreach (var e in _redo) { Add(e.Before); Add(e.After); }
        return total;
    }
}
