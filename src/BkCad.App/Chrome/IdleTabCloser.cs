// Closes tabs that have stayed inactive for the configured number of minutes.
// Active tabs and tabs with unsaved changes are kept and restart their idle time.

namespace BkCad.App.Chrome;

internal sealed class IdleTabCloser<T> : IDisposable where T : class
{
    private const int TickMs = 15_000;
    private readonly Dictionary<T, DateTime> _lastActive = new();
    private readonly Func<int> _timeoutMinutes;
    private readonly Func<T, bool> _isActive;
    private readonly Func<T, bool> _canClose;
    private readonly Action<T> _close;
    private readonly Func<DateTime> _clock;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = TickMs };
    private int _lastTimeout;
    private bool _checking;
    private bool _disposed;

    public IdleTabCloser(Func<int> timeoutMinutes, Func<T, bool> isActive, Func<T, bool> canClose, Action<T> close,
        Func<DateTime>? clock = null)
    {
        _timeoutMinutes = timeoutMinutes;
        _isActive = isActive;
        _canClose = canClose;
        _close = close;
        _clock = clock ?? (() => DateTime.UtcNow);
        _lastTimeout = timeoutMinutes();
        _timer.Tick += (_, _) => Check(_clock());
        _timer.Start();
    }

    public void Track(T tab)
    {
        if (_disposed) return;
        _lastActive[tab] = _clock();
    }

    public void Touch(T tab)
    {
        if (_disposed || !_lastActive.ContainsKey(tab)) return;
        _lastActive[tab] = _clock();
    }

    public void Forget(T tab) => _lastActive.Remove(tab);

    public void Check(DateTime now)
    {
        if (_disposed || _checking) return;
        var minutes = _timeoutMinutes();
        if (minutes != _lastTimeout)
        {
            _lastTimeout = minutes;
            foreach (var tab in _lastActive.Keys.ToList()) _lastActive[tab] = now;
        }
        if (minutes <= 0) return;
        var cutoff = now - TimeSpan.FromMinutes(minutes);
        List<T>? due = null;
        foreach (var (tab, since) in _lastActive.ToList())
        {
            if (_isActive(tab) || !_canClose(tab))
            {
                _lastActive[tab] = now;
                continue;
            }
            if (since <= cutoff) (due ??= new()).Add(tab);
        }
        if (due == null) return;
        _checking = true;
        try
        {
            foreach (var tab in due)
            {
                if (!_lastActive.TryGetValue(tab, out var since) || since > cutoff) continue;
                if (_isActive(tab) || !_canClose(tab))
                {
                    _lastActive[tab] = now;
                    continue;
                }
                _lastActive.Remove(tab);
                try
                {
                    _close(tab);
                }
                catch (Exception ex)
                {
                    AppLog.Error("Idle tabs: could not close an inactive tab.", ex);
                }
            }
        }
        finally
        {
            _checking = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Dispose();
        _lastActive.Clear();
    }
}
