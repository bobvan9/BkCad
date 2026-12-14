// Ported from reference/everything/src/cad/src/core/drawing.js (AGPL-3.0-only).
//
// In-memory drawing with transactional edits and undo/redo.
// Entities are treated as immutable: an edit replaces the stored object with
// a new one. Every committed change is reported to listeners as a ChangeInfo.

namespace BkCad.Core;

public enum TableKind { Layers, Linetypes, TextStyles, DimStyles }

/// <summary>Committed-change description handed to listeners.</summary>
public sealed class ChangeInfo
{
    public HashSet<int> Ids { get; } = new();
    public bool Tables;
    public HashSet<string> TableNames { get; } = new();
    public HashSet<string> TableKeys { get; } = new();
    public bool Header;
    public HashSet<string> HeaderKeys { get; } = new();
    public HashSet<string> Blocks { get; } = new();
    public bool Order;
    public bool Resort;
    public List<int>? Restored;
}

public abstract record ChangeRecord;

public sealed record EntRecord(int Id, Entity? Before, Entity? After) : ChangeRecord;

public sealed record TableRecord(TableKind Table, string Key, object? Before, object? After) : ChangeRecord;

public sealed record BlockRecord(string Key, Block? Before, Block? After) : ChangeRecord;

public sealed record HeaderRecord(Header Before, Header After) : ChangeRecord;

public sealed record OrderRecord(List<int> Before, List<int> After) : ChangeRecord;

/// <summary>Entities in draw order with O(1) add/remove by id.</summary>
public sealed class EntityStore : IEnumerable<Entity>
{
    private LinkedList<Entity> _list = new();
    private Dictionary<int, LinkedListNode<Entity>> _map = new();

    public int Count => _map.Count;
    public bool Contains(int id) => _map.ContainsKey(id);
    public Entity? Get(int id) => _map.TryGetValue(id, out var n) ? n.Value : null;

    public void Set(int id, Entity e)
    {
        if (_map.TryGetValue(id, out var n)) n.Value = e;
        else _map[id] = _list.AddLast(e);
    }

    public bool Remove(int id)
    {
        if (!_map.TryGetValue(id, out var n)) return false;
        _list.Remove(n);
        _map.Remove(id);
        return true;
    }

    public void Clear()
    {
        _list.Clear();
        _map.Clear();
    }

    /// <summary>Rebuild the list in the given id order; ids not listed keep their relative place at the end.</summary>
    public void ReorderTo(IReadOnlyList<int> ids)
    {
        var newList = new LinkedList<Entity>();
        var newMap = new Dictionary<int, LinkedListNode<Entity>>(ids.Count);
        var seen = new HashSet<int>();
        foreach (var id in ids)
        {
            if (!_map.TryGetValue(id, out var node) || !seen.Add(id)) continue;
            newMap[id] = newList.AddLast(node.Value);
        }
        foreach (var (id, node) in _map)
            if (!seen.Contains(id)) newMap[id] = newList.AddLast(node.Value);
        _list = newList;
        _map = newMap;
    }

    public IEnumerator<Entity> GetEnumerator() => _list.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class Drawing
{
    private sealed class Tx
    {
        public required string Label;
        public List<ChangeRecord> Records = new();
        public ChangeInfo Change = new();
    }

    private sealed class UndoStep
    {
        public string Label;
        public List<ChangeRecord> Records;
        public object? Tag;
        public long? Rev0;
        public long? Rev1;
        public UndoStep(string label, List<ChangeRecord> records, object? tag, long? rev0, long? rev1)
        { Label = label; Records = records; Tag = tag; Rev0 = rev0; Rev1 = rev1; }
    }

    private const int UndoLimit = 500;

    public Header Header { get; private set; } = new();
    public EntityStore Entities { get; } = new();
    /// <summary>Draw-order key per id, kept after removal so undo can put an object back in place.</summary>
    public Dictionary<int, long> OrderKey { get; } = new();
    private long _nextOrder;

    public Dictionary<string, Layer> Layers { get; private set; } = new();
    public Dictionary<string, Linetype> Linetypes { get; private set; } = new();
    public Dictionary<string, TextStyle> TextStyles { get; private set; } = new();
    public Dictionary<string, DimStyle> DimStyles { get; private set; } = new();
    public Dictionary<string, Block> Blocks { get; private set; } = new();

    private readonly List<UndoStep> _undoStack = new();
    private readonly List<UndoStep> _redoStack = new();
    private readonly List<Action<ChangeInfo>> _listeners = new();
    private Tx? _tx;
    private int _shifted;

    /// <summary>Total steps ever pushed (survives the undo limit dropping old ones).</summary>
    public int UndoCount => _undoStack.Count + _shifted;

    /// <summary>Steps dropped from the front of the undo stack by the limit.</summary>
    public int Shifted => _shifted;

    /// <summary>Identifies the current content; used for "modified" tracking.</summary>
    public long Revision { get; private set; }
    private long _revSeq;
    public long SavedRevision { get; private set; }

    /// <summary>Tag stored on steps committed now (the running command), see GroupSince().</summary>
    public object? StepTag { get; set; }

    public Drawing()
    {
        EnsureDefaults();
    }

    private void EnsureDefaults()
    {
        if (!Layers.ContainsKey("0")) Layers["0"] = Layer.Default("0");
        var ct = Linetype.Standard[0];
        if (!Linetypes.ContainsKey(ct.Name)) Linetypes[ct.Name] = ct.Clone();
        if (!TextStyles.ContainsKey("Standard")) TextStyles["Standard"] = TextStyle.Default();
        if (!DimStyles.ContainsKey("Standard")) DimStyles["Standard"] = DimStyle.Default();
        if (!Layers.ContainsKey(Header.Clayer)) Header.Clayer = "0";
    }

    public bool Modified => Revision != SavedRevision;

    /// <summary>Record the revision that was written (defaults to the current one).</summary>
    public void MarkSaved(long? rev = null) => SavedRevision = rev ?? Revision;

    public IDisposable On(Action<ChangeInfo> fn)
    {
        _listeners.Add(fn);
        return new Unsubscriber(_listeners, fn);
    }

    private sealed class Unsubscriber : IDisposable
    {
        private readonly List<Action<ChangeInfo>> _l;
        private readonly Action<ChangeInfo> _fn;
        public Unsubscriber(List<Action<ChangeInfo>> l, Action<ChangeInfo> fn) { _l = l; _fn = fn; }
        public void Dispose() => _l.Remove(_fn);
    }

    private void Emit(ChangeInfo change)
    {
        foreach (var fn in _listeners) fn(change);
    }

    public int NewId() => Header.NextId++;

    // Transactions -------------------------------------------------------

    /// <summary>Run fn as one undoable step; nested calls join the outer transaction.</summary>
    public T Transaction<T>(string label, Func<T> fn)
    {
        if (_tx != null)
        {
            try { return fn(); }
            finally { }
        }
        _tx = new Tx { Label = label };
        T result;
        try
        {
            result = fn();
        }
        catch
        {
            // Roll back whatever was applied, then rethrow.
            var tx = _tx;
            _tx = null;
            for (var i = tx.Records.Count - 1; i >= 0; i--) Apply(tx.Records[i], true, tx.Change);
            if (tx.Records.Count > 0) Emit(Finish(tx.Change));
            throw;
        }
        var done = _tx;
        _tx = null;
        // Entities replaced by equal copies (a move by nothing) are no edit.
        if (done.Records.Count > 0 && done.Records.All(r =>
                r is EntRecord { Before: not null, After: not null } er && er.Before.ContentEquals(er.After)))
        {
            for (var i = done.Records.Count - 1; i >= 0; i--) Apply(done.Records[i], true, done.Change);
            return result;
        }
        if (done.Records.Count > 0)
        {
            var rev0 = Revision;
            var rev1 = ++_revSeq;
            _undoStack.Add(new UndoStep(done.Label, done.Records, StepTag, rev0, rev1));
            if (_undoStack.Count > UndoLimit)
            {
                _undoStack.RemoveAt(0);
                _shifted++;
            }
            _redoStack.Clear();
            Revision = rev1;
            Emit(Finish(done.Change));
        }
        return result;
    }

    public void Transaction(string label, Action fn) =>
        Transaction<object?>(label, () => { fn(); return null; });

    private void Record(ChangeRecord rec)
    {
        if (_tx == null) throw new InvalidOperationException("Drawing edits must run inside Transaction()");
        _tx.Records.Add(rec);
        Apply(rec, false, _tx.Change);
    }

    /// <summary>
    /// Put re-added objects back in their draw-order place before reporting:
    /// they were appended, the rest is still in order, so merge them in.
    /// </summary>
    private ChangeInfo Finish(ChangeInfo change)
    {
        if (change.Resort)
        {
            var back = new HashSet<int>(change.Restored!.Where(Entities.Contains));
            var ins = back.OrderBy(id => OrderKey[id]).ToList();
            var order = new List<int>();
            var i = 0;
            foreach (var e in Entities)
            {
                if (back.Contains(e.Id)) continue;
                var k = OrderKey[e.Id];
                while (i < ins.Count && OrderKey[ins[i]] < k) order.Add(ins[i++]);
                order.Add(e.Id);
            }
            while (i < ins.Count) order.Add(ins[i++]);
            Entities.ReorderTo(order);
        }
        change.Restored = null;
        return change;
    }

    private void Apply(ChangeRecord rec, bool reverse, ChangeInfo change)
    {
        switch (rec)
        {
            case EntRecord r:
            {
                var value = reverse ? r.Before : r.After;
                if (value != null)
                {
                    if (!Entities.Contains(r.Id))
                    {
                        if (!OrderKey.TryGetValue(r.Id, out var key)) OrderKey[r.Id] = ++_nextOrder;
                        else if (key < _nextOrder)
                        {
                            // Coming back (undo of an erase): restore its place in the draw order.
                            change.Resort = true;
                            (change.Restored ??= new()).Add(r.Id);
                        }
                    }
                    Entities.Set(r.Id, value);
                }
                else Entities.Remove(r.Id);
                change.Ids.Add(r.Id);
                break;
            }
            case TableRecord t:
            {
                var value = reverse ? t.Before : t.After;
                switch (t.Table)
                {
                    case TableKind.Layers:
                        if (value != null) Layers[t.Key] = (Layer)value; else Layers.Remove(t.Key);
                        break;
                    case TableKind.Linetypes:
                        if (value != null) Linetypes[t.Key] = (Linetype)value; else Linetypes.Remove(t.Key);
                        break;
                    case TableKind.TextStyles:
                        if (value != null) TextStyles[t.Key] = (TextStyle)value; else TextStyles.Remove(t.Key);
                        break;
                    case TableKind.DimStyles:
                        if (value != null) DimStyles[t.Key] = (DimStyle)value; else DimStyles.Remove(t.Key);
                        break;
                }
                var tableName = t.Table switch
                {
                    TableKind.Layers => "layers",
                    TableKind.Linetypes => "linetypes",
                    TableKind.TextStyles => "textStyles",
                    TableKind.DimStyles => "dimStyles",
                    _ => "?",
                };
                change.Tables = true;
                change.TableNames.Add(tableName);
                change.TableKeys.Add($"{tableName}:{t.Key}");
                break;
            }
            case BlockRecord b:
            {
                var value = reverse ? b.Before : b.After;
                if (value != null) Blocks[b.Key] = value;
                else Blocks.Remove(b.Key);
                change.Blocks.Add(b.Key);
                break;
            }
            case HeaderRecord h:
            {
                var value = reverse ? h.Before : h.After;
                var prev = reverse ? h.After : h.Before;
                foreach (var k in HeaderFields.Diff(prev, value)) change.HeaderKeys.Add(k);
                Header = value;
                change.Header = true;
                break;
            }
            case OrderRecord o:
            {
                var value = reverse ? o.Before : o.After;
                Entities.ReorderTo(value);
                // Fill the slots of the reordered ids in the full key order, so
                // erased entities keep their place between neighbours if they come back.
                var inSeq = new HashSet<int>(value);
                var all = OrderKey.Keys.OrderBy(id => OrderKey[id]).ToList();
                var merged = new List<int>(all.Count);
                var i = 0;
                foreach (var id in all) merged.Add(inSeq.Contains(id) ? value[i++] : id);
                while (i < value.Count) merged.Add(value[i++]);
                long n = 0;
                foreach (var id in merged) OrderKey[id] = ++n;
                _nextOrder = n;
                change.Order = true;
                break;
            }
        }
    }

    // Entity edits -------------------------------------------------------

    /// <summary>Add an entity (an id is assigned when missing). Returns the stored entity.</summary>
    public Entity Add(Entity ent)
    {
        Entity e = ent;
        if (ent.Id != 0 && !Entities.Contains(ent.Id))
        {
            // keep given id
        }
        else
        {
            e = ent.Clone();
            e.Id = NewId();
        }
        Record(new EntRecord(e.Id, null, e));
        return e;
    }

    public void Remove(int id)
    {
        var before = Entities.Get(id);
        if (before == null) return;
        Record(new EntRecord(id, before, null));
    }

    /// <summary>Replace an entity with a new object (same id).</summary>
    public Entity? Replace(int id, Entity next)
    {
        var before = Entities.Get(id);
        if (before == null) return before;
        if (ReferenceEquals(before, next) || before.ContentEquals(next)) return before;
        var after = next.Id == id ? next : WithId(next, id);
        Record(new EntRecord(id, before, after));
        return after;
    }

    private static Entity WithId(Entity e, int id)
    {
        var c = e.Clone();
        c.Id = id;
        return c;
    }

    public Entity? Get(int id) => Entities.Get(id);

    /// <summary>Reorder: move the given ids to the front (drawn last) or back.</summary>
    public void Reorder(IReadOnlyCollection<int> ids, bool toFront)
    {
        var set = new HashSet<int>(ids);
        var before = Entities.Select(e => e.Id).ToList();
        var moved = before.Where(set.Contains).ToList();
        var rest = before.Where(id => !set.Contains(id)).ToList();
        var after = toFront ? rest.Concat(moved).ToList() : moved.Concat(rest).ToList();
        Record(new OrderRecord(before, after));
    }

    /// <summary>Reorder: move the given ids to just before target (drawn under it).</summary>
    public void MoveBefore(IReadOnlyCollection<int> ids, int target)
    {
        var set = new HashSet<int>(ids);
        if (set.Contains(target) || !Entities.Contains(target)) return;
        var before = Entities.Select(e => e.Id).ToList();
        var after = new List<int>();
        foreach (var id in before)
        {
            if (id == target) after.AddRange(before.Where(set.Contains));
            if (!set.Contains(id)) after.Add(id);
        }
        Record(new OrderRecord(before, after));
    }

    // Tables -------------------------------------------------------------

    /// <summary>Set or delete (value = null) a table entry.</summary>
    public void SetTable<T>(TableKind table, string key, T? value) where T : class
    {
        object? before = table switch
        {
            TableKind.Layers => Layers.GetValueOrDefault(key),
            TableKind.Linetypes => Linetypes.GetValueOrDefault(key),
            TableKind.TextStyles => TextStyles.GetValueOrDefault(key),
            TableKind.DimStyles => DimStyles.GetValueOrDefault(key),
            _ => throw new ArgumentOutOfRangeException(nameof(table)),
        };
        if (ReferenceEquals(before, value)) return;
        if (before != null && value != null && TablesEqual(before, value)) return;
        Record(new TableRecord(table, key, before, value));
    }

    private static bool TablesEqual(object a, object b) => a switch
    {
        Layer l => b is Layer o && l.Name == o.Name && l.Color == o.Color && l.TrueColor == o.TrueColor
            && l.Linetype == o.Linetype && l.Lineweight == o.Lineweight && l.On == o.On && l.Frozen == o.Frozen
            && l.Locked == o.Locked && l.Plot == o.Plot && l.Transparency == o.Transparency && l.Description == o.Description,
        TextStyle t => b is TextStyle s && t.Name == s.Name && t.Font == s.Font && t.Height == s.Height
            && t.WidthFactor == s.WidthFactor && t.Oblique == s.Oblique,
        DimStyle d => b is DimStyle e && DimStyleEqual(d, e),
        _ => false,
    };

    private static bool DimStyleEqual(DimStyle a, DimStyle b) =>
        a.Name == b.Name && a.TextHeight == b.TextHeight && a.TextStyle == b.TextStyle && a.TextGap == b.TextGap
        && a.TextPlacement == b.TextPlacement && a.TextAlign == b.TextAlign && a.ArrowType == b.ArrowType
        && a.ArrowSize == b.ArrowSize && a.ExtOffset == b.ExtOffset && a.ExtExtend == b.ExtExtend
        && a.CenterMark == b.CenterMark && a.Precision == b.Precision && a.TrailingZeros == b.TrailingZeros
        && a.Prefix == b.Prefix && a.Suffix == b.Suffix && a.Scale == b.Scale && a.LineColor == b.LineColor
        && a.TextColor == b.TextColor;

    public void SetBlock(string name, Block? block)
    {
        var before = Blocks.GetValueOrDefault(name);
        if (ReferenceEquals(before, block)) return;
        Record(new BlockRecord(name, before, block));
    }

    /// <summary>Replace the header with a modified copy; no undo step when nothing changed.</summary>
    public void UpdateHeader(Action<Header> mutate)
    {
        var before = Header;
        var after = before.Clone();
        mutate(after);
        if (HeaderFields.Diff(before, after).Count == 0) return;
        Record(new HeaderRecord(before, after));
    }

    // History ------------------------------------------------------------

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    /// <summary>Drop the undo history (the reference sample does this after building).</summary>
    public void ClearHistory()
    {
        _undoStack.Clear();
        _redoStack.Clear();
        _shifted = 0;
    }

    public string? Undo()
    {
        if (_undoStack.Count == 0) return null;
        var step = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        var change = new ChangeInfo();
        for (var i = step.Records.Count - 1; i >= 0; i--) Apply(step.Records[i], true, change);
        _redoStack.Add(step);
        Revision = step.Rev1 == Revision && step.Rev0.HasValue ? step.Rev0.Value : ++_revSeq;
        Emit(Finish(change));
        return step.Label;
    }

    public string? Redo()
    {
        if (_redoStack.Count == 0) return null;
        var step = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        var change = new ChangeInfo();
        foreach (var rec in step.Records) Apply(rec, false, change);
        _undoStack.Add(step);
        Revision = step.Rev0 == Revision && step.Rev1.HasValue ? step.Rev1.Value : ++_revSeq;
        Emit(Finish(change));
        return step.Label;
    }

    /// <summary>Merge every undo step pushed after index into one step.</summary>
    public void MergeSince(int index, string? label = null)
    {
        var n = _undoStack.Count - index;
        if (n <= 1)
        {
            if (n == 1 && label != null) _undoStack[^1].Label = label;
            return;
        }
        var steps = _undoStack.GetRange(index, n);
        _undoStack.RemoveRange(index, n);
        _undoStack.Add(new UndoStep(label ?? steps[^1].Label, steps.SelectMany(s => s.Records).ToList(), null, null, null));
    }

    /// <summary>
    /// Merge each run of consecutive steps after index tagged tag into one step,
    /// so a command undoes as a unit while changes made outside it in the
    /// meantime (a palette edit, a redo) stay separate steps.
    /// </summary>
    public void GroupSince(int index, object? tag, string? label = null)
    {
        var output = _undoStack.Take(index).ToList();
        UndoStep? run = null;
        for (var i = index; i < _undoStack.Count; i++)
        {
            var s = _undoStack[i];
            if (tag == null || !Equals(s.Tag, tag))
            {
                run = null;
                output.Add(s);
            }
            else if (run == null)
            {
                run = new UndoStep(label ?? s.Label, s.Records.ToList(), tag, s.Rev0, s.Rev1);
                output.Add(run);
            }
            else
            {
                run.Records.AddRange(s.Records);
                // Revisions stay contiguous only while nothing else happened in between.
                run.Rev1 = run.Rev1.HasValue && run.Rev1 == s.Rev0 ? s.Rev1 : null;
            }
        }
        // A command that took back everything it did (LINE then U) leaves no
        // step, and a drawing it found saved is saved again.
        var final = new List<UndoStep>(output.Count);
        for (var i = 0; i < output.Count; i++)
        {
            var s = output[i];
            if (i < index || tag == null || !Equals(s.Tag, tag) || !IsNoop(s.Records)) { final.Add(s); continue; }
            var saved = s.Rev0 == SavedRevision && s.Rev1 == Revision;
            if (saved) SavedRevision = Revision;
        }
        _undoStack.Clear();
        _undoStack.AddRange(final);
    }

    public string? UndoLabel => _undoStack.Count > 0 ? _undoStack[^1].Label : null;
    public string? RedoLabel => _redoStack.Count > 0 ? _redoStack[^1].Label : null;

    private static bool IsNoop(List<ChangeRecord> records)
    {
        var first = new Dictionary<string, object?>();
        var last = new Dictionary<string, object?>();
        foreach (var r in records)
        {
            if (r is OrderRecord) return false;
            var key = r switch
            {
                EntRecord e => "ent:" + e.Id,
                TableRecord t => $"table:{t.Table}:{t.Key}",
                BlockRecord b => "block:" + b.Key,
                HeaderRecord => "header",
                _ => "?",
            };
            if (r is HeaderRecord) return false;
            if (!first.ContainsKey(key)) first[key] = r switch { EntRecord e => e.Before, TableRecord t => t.Before, BlockRecord b => b.Before, _ => null };
            last[key] = r switch { EntRecord e => e.After, TableRecord t => t.After, BlockRecord b => b.After, _ => null };
        }
        foreach (var (key, before) in first)
            if (!ReferenceEquals(last[key], before)) return false;
        return true;
    }

    // Lookups ------------------------------------------------------------

    public Layer GetLayer(string name) => Layers.GetValueOrDefault(name) ?? Layers["0"];

    /// <summary>True if entities on this layer are drawn.</summary>
    public bool LayerVisible(string name)
    {
        var l = Layers.GetValueOrDefault(name);
        return l == null || (l.On && !l.Frozen);
    }

    /// <summary>True if entities on this layer can be selected and edited.</summary>
    public bool LayerEditable(string name)
    {
        var l = Layers.GetValueOrDefault(name);
        return l == null || (l.On && !l.Frozen && !l.Locked);
    }

    /// <summary>Key of a layer, block or style entry in any letter case, or null.</summary>
    public static string? TableKey<T>(Dictionary<string, T> map, string name)
    {
        if (map.ContainsKey(name)) return name;
        foreach (var k in map.Keys) if (string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) return k;
        return null;
    }
}

/// <summary>Header field-by-field difference used for change reporting.</summary>
public static class HeaderFields
{
    public static List<string> Diff(Header a, Header b)
    {
        var diff = new List<string>();
        void Cmp(string name, object x, object y) { if (!x.Equals(y)) diff.Add(name); }
        Cmp(nameof(Header.Units), a.Units, b.Units);
        Cmp(nameof(Header.LinearFormat), a.LinearFormat, b.LinearFormat);
        Cmp(nameof(Header.LinearPrecision), a.LinearPrecision, b.LinearPrecision);
        Cmp(nameof(Header.AngularFormat), a.AngularFormat, b.AngularFormat);
        Cmp(nameof(Header.AngularPrecision), a.AngularPrecision, b.AngularPrecision);
        Cmp(nameof(Header.Ltscale), a.Ltscale, b.Ltscale);
        Cmp(nameof(Header.Clayer), a.Clayer, b.Clayer);
        Cmp(nameof(Header.Ccolor), a.Ccolor, b.Ccolor);
        Cmp(nameof(Header.Cltype), a.Cltype, b.Cltype);
        Cmp(nameof(Header.Clweight), a.Clweight, b.Clweight);
        Cmp(nameof(Header.TextStyle), a.TextStyle, b.TextStyle);
        Cmp(nameof(Header.DimStyle), a.DimStyle, b.DimStyle);
        Cmp(nameof(Header.TextHeight), a.TextHeight, b.TextHeight);
        Cmp(nameof(Header.Pdmode), a.Pdmode, b.Pdmode);
        Cmp(nameof(Header.Pdsize), a.Pdsize, b.Pdsize);
        Cmp(nameof(Header.NextId), a.NextId, b.NextId);
        var la = a.Layiso;
        var lb = b.Layiso;
        if ((la == null) != (lb == null) || (la != null && !la.SequenceEqual(lb!)))
            diff.Add(nameof(Header.Layiso));
        return diff;
    }
}
