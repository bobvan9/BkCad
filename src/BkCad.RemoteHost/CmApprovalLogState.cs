namespace BkCad.RemoteHost;

internal sealed class CmApprovalLogState
{
    private const string Type1Marker = "Clipboard is enabled from client peer: type 1";
    private const string Type2Marker = "Clipboard is enabled from client peer, actually useless: type 2";
    private const string ConnIdMarker = "] conn_id: ";

    private readonly List<PendingConnection> _pending = new();
    private int _unclassifiedConnId;
    private bool _hasUnclassified;
    private int _idleTasks;
    private int _authorizedTasks;
    private int _ambiguousTaskEnds;

    public bool HasPending => _pending.Count > 0;
    public int PendingCount => _pending.Count;
    public int AuthorizedCount => _authorizedTasks;
    public int AmbiguousTaskEnds => _ambiguousTaskEnds;

    public void Reset()
    {
        _pending.Clear();
        _hasUnclassified = false;
        _unclassifiedConnId = 0;
        _idleTasks = 0;
        _authorizedTasks = 0;
        _ambiguousTaskEnds = 0;
    }

    public void ClearPending()
    {
        _pending.Clear();
        _ambiguousTaskEnds = 0;
    }

    public void RemoveExpired(DateTime now, TimeSpan maxAge)
    {
        _pending.RemoveAll(p => now - p.ObservedAt > maxAge);
    }

    public void ProcessLine(string line, DateTime now)
    {
        if (string.IsNullOrEmpty(line)) return;
        if (line.Contains("Started ipc_cm server at path:", StringComparison.Ordinal)
            || line.Contains("quit cm", StringComparison.Ordinal))
        {
            Reset();
            return;
        }
        if (line.Contains("ipc task begin", StringComparison.Ordinal))
        {
            _idleTasks++;
            return;
        }
        if (line.Contains("ipc task end", StringComparison.Ordinal))
        {
            OnTaskEnded();
            return;
        }
        if (TryReadConnId(line, out int connId))
        {
            _unclassifiedConnId = connId;
            _hasUnclassified = true;
            return;
        }
        if (line.Contains(Type1Marker, StringComparison.Ordinal))
        {
            OnAuthorized(now);
            return;
        }
        if (line.Contains(Type2Marker, StringComparison.Ordinal))
        {
            OnPending(now);
        }
    }

    private void OnAuthorized(DateTime now)
    {
        if (_hasUnclassified)
        {
            int id = _unclassifiedConnId;
            _hasUnclassified = false;
            _unclassifiedConnId = 0;
            if (_idleTasks > 0) _idleTasks--;
            RemovePending(id);
        }
        else if (_pending.Count > 0)
        {
            _pending.RemoveAt(0);
        }
        _authorizedTasks++;
    }

    private void OnPending(DateTime now)
    {
        if (!_hasUnclassified) return;
        int id = _unclassifiedConnId;
        _hasUnclassified = false;
        _unclassifiedConnId = 0;
        if (_idleTasks > 0) _idleTasks--;
        RemovePending(id);
        _pending.Add(new PendingConnection(id, now));
    }

    private void OnTaskEnded()
    {
        if (_pending.Count > 0 && _authorizedTasks > 0)
        {
            _ambiguousTaskEnds++;
            return;
        }
        if (_pending.Count > 0)
        {
            _pending.RemoveAt(0);
            return;
        }
        if (_authorizedTasks > 0)
        {
            _authorizedTasks--;
            return;
        }
        if (_idleTasks > 0)
        {
            _idleTasks--;
        }
    }

    public void ResolveAmbiguousTaskEnd(bool pendingEnded)
    {
        if (_ambiguousTaskEnds <= 0) return;
        _ambiguousTaskEnds--;
        if (pendingEnded)
        {
            if (_pending.Count > 0) _pending.RemoveAt(_pending.Count - 1);
        }
        else if (_authorizedTasks > 0)
        {
            _authorizedTasks--;
        }
    }

    private void RemovePending(int connId)
    {
        for (int i = 0; i < _pending.Count; i++)
        {
            if (_pending[i].ConnId != connId) continue;
            _pending.RemoveAt(i);
            return;
        }
    }

    private static bool TryReadConnId(string line, out int connId)
    {
        connId = 0;
        int marker = line.LastIndexOf(ConnIdMarker, StringComparison.Ordinal);
        if (marker < 0) return false;
        if (!line.Contains("ui_cm_interface.rs", StringComparison.Ordinal)) return false;
        int start = marker + ConnIdMarker.Length;
        int end = start;
        while (end < line.Length && char.IsAsciiDigit(line[end])) end++;
        if (end == start) return false;
        for (int i = end; i < line.Length; i++)
        {
            if (!char.IsWhiteSpace(line[i])) return false;
        }
        return int.TryParse(line.AsSpan(start, end - start), out connId);
    }

    private readonly record struct PendingConnection(int ConnId, DateTime ObservedAt);
}
