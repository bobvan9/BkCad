using BkCad.Remote;

namespace BkCad.RemoteHost;

internal sealed class RemoteHostSupervisor
{
    private readonly RemotePaths _paths;
    private readonly string _zipPath;
    private readonly Action<string> _log;
    private readonly IRemoteProcessLauncher _launcher;
    private readonly object _gate = new();

    private bool _stateLoaded;
    private bool _configReady;
    private bool _runtimeReady;
    private string _runtimeDir = "";
    private string _viewerExe = "";
    private RemoteHostState _state = new();
    private IRemoteProcess? _process;
    private int _sessionId;
    private DateTime _launchedAt = DateTime.MinValue;
    private string _id = "";
    private string _stateText = "starting";
    private string _detail = "";
    private string _lastInitError = "";
    private DateTime _lastInitAttempt = DateTime.MinValue;
    private bool _loggedExit;

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;

    public RemoteHostSupervisor(RemotePaths paths, string zipPath, Action<string> log,
        IRemoteProcessLauncher? launcher = null)
    {
        _paths = paths;
        _zipPath = zipPath;
        _log = log;
        _launcher = launcher ?? new WindowsRemoteProcessLauncher();
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_loopTask != null) return;
            _loopCts = new CancellationTokenSource();
            _loopTask = Task.Run(() => RunLoopAsync(_loopCts.Token));
        }
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_gate)
        {
            cts = _loopCts;
            task = _loopTask;
            _loopCts = null;
            _loopTask = null;
        }
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        if (task != null)
        {
            try { await task.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        cts?.Dispose();
        lock (_gate)
        {
            StopProcessLocked("service stopped");
        }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            lock (_gate)
            {
                try { TickLocked(); }
                catch (Exception ex) { _log("supervisor tick failed: " + ex); }
            }
            try { await Task.Delay(1000, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    public RemoteStatusDto Snapshot()
    {
        lock (_gate) return SnapshotLocked();
    }

    public RemoteStatusDto RefreshId()
    {
        lock (_gate)
        {
            TickLocked();
            if (_runtimeReady && _configReady && _process != null && !_process.HasExited && _id.Length == 0)
                TryReadIdLocked(retries: true);
            return SnapshotLocked();
        }
    }

    public RemoteStatusDto Configure(RemoteRequest request)
    {
        if (string.IsNullOrEmpty(request.Password) || !RemoteSecrets.IsValidPassword(request.Password))
            throw new ArgumentException("A valid permanent password is required.");
        string server = string.IsNullOrWhiteSpace(request.Server) ? _state.Server : request.Server!.Trim();
        if (!RemoteSecrets.IsValidServer(server))
            throw new ArgumentException("The remote server address is invalid.");
        string relay = string.IsNullOrWhiteSpace(request.Relay) ? server : request.Relay!.Trim();
        if (!RemoteSecrets.IsValidServer(relay))
            throw new ArgumentException("The relay server address is invalid.");
        string key = string.IsNullOrWhiteSpace(request.Key) ? _state.Key : request.Key!.Trim();
        if (!RemoteSecrets.IsValidKey(key))
            throw new ArgumentException("The remote public key is invalid.");

        lock (_gate)
        {
            EnsureDirectoriesLocked();
            if (!_stateLoaded)
            {
                _state = RemoteHostStateStore.Load(_paths.StateFile, _log);
                _stateLoaded = true;
            }
            HostConfigApplyResult result = BkRemoteConfig.ApplyHostConfig(
                _paths.SystemConfigDir, request.Password!, _state.Salt, server, relay, key);
            _state.Password = request.Password!;
            _state.Server = server;
            _state.Relay = relay;
            _state.Key = key;
            _state.Salt = result.Salt;
            if (!RemoteHostStateStore.Save(_paths.StateFile, _state, _log))
                throw new IOException("The remote host state could not be saved.");
            _configReady = true;
            _detail = "";
            _log($"configured remote host for server {server} (config changed={result.ConfigChanged}, options changed={result.OptionsChanged})");
            StopProcessLocked("configuration changed");
            _id = "";
            TickLocked();
            return SnapshotLocked();
        }
    }

    public RemoteStatusDto Restart()
    {
        lock (_gate)
        {
            StopProcessLocked("restart requested");
            _id = "";
            TickLocked();
            return SnapshotLocked();
        }
    }

    private void TickLocked()
    {
        if (!_runtimeReady || !_configReady)
        {
            if (_lastInitAttempt != DateTime.MinValue && DateTime.UtcNow - _lastInitAttempt < TimeSpan.FromSeconds(5)) return;
            TryInitializeLocked();
            if (!_runtimeReady || !_configReady) return;
        }

        int session = _launcher.GetActiveSessionId();
        if (session <= 0)
        {
            StopProcessLocked("no active user session");
            _stateText = "waiting";
            _detail = "No active user session.";
            return;
        }

        if (_process != null)
        {
            if (_process.HasExited)
            {
                if (!_loggedExit)
                {
                    _log($"BkRemote server process {_process.Id} exited" +
                        (_process.ExitCode is int code ? $" with code {code}" : ""));
                    _loggedExit = true;
                }
                _process.Dispose();
                _process = null;
                _id = "";
            }
            else if (_sessionId != session)
            {
                _log($"active session changed from {_sessionId} to {session}; restarting BkRemote server");
                StopProcessLocked("session changed");
                _id = "";
            }
        }

        if (_process == null)
        {
            IRemoteProcess? launched = _launcher.LaunchServer(_viewerExe, _runtimeDir, session);
            if (launched == null)
            {
                _stateText = "degraded";
                _detail = $"Could not start the BkRemote server in session {session}.";
                return;
            }
            _process = launched;
            _sessionId = session;
            _launchedAt = DateTime.UtcNow;
            _loggedExit = false;
            _detail = "";
            _stateText = "starting";
            _log($"started BkRemote server process {launched.Id} in session {session}");
        }

        if (_id.Length == 0 && DateTime.UtcNow - _launchedAt > TimeSpan.FromMilliseconds(800))
            TryReadIdLocked(retries: false);

        _stateText = _id.Length > 0 ? "ready" : "starting";
        if (_id.Length > 0) _detail = "";
    }

    private void TryInitializeLocked()
    {
        _lastInitAttempt = DateTime.UtcNow;
        try
        {
            EnsureDirectoriesLocked();
            if (!_stateLoaded)
            {
                _state = RemoteHostStateStore.Load(_paths.StateFile, _log);
                _stateLoaded = true;
            }
            if (!_state.HasPassword)
            {
                _state.Password = RemoteSecrets.GeneratePassword();
                _state.Salt = RemoteSecrets.GenerateSalt();
                if (!RemoteHostStateStore.Save(_paths.StateFile, _state, _log))
                    throw new IOException("The remote host state could not be saved.");
            }
            if (!_runtimeReady)
            {
                _runtimeDir = RuntimeArchive.EnsureExtracted(_paths, _zipPath, _log);
                RuntimeArchive.CleanupOldRuntimes(_paths, _runtimeDir, _log);
                _viewerExe = Path.Combine(_runtimeDir, RemotePaths.ViewerExeName);
                _runtimeReady = true;
            }
            if (!_state.HasServerConfig)
            {
                _configReady = false;
                _stateText = "unconfigured";
                _detail = "Waiting for remote server configuration.";
                _lastInitError = "";
                return;
            }
            TryApplyConfigLocked();
            _lastInitError = "";
        }
        catch (Exception ex)
        {
            if (!_runtimeReady)
            {
                _stateText = "degraded";
                _detail = ex.Message;
            }
            else if (!_configReady)
            {
                _stateText = "degraded";
                _detail = ex.Message;
            }
            if (!string.Equals(_lastInitError, ex.Message, StringComparison.Ordinal))
            {
                _lastInitError = ex.Message;
                _log("remote host initialization failed: " + ex.Message);
            }
        }
    }

    private void TryApplyConfigLocked()
    {
        try
        {
            HostConfigApplyResult result = BkRemoteConfig.ApplyHostConfig(
                _paths.SystemConfigDir, _state.Password, _state.Salt, _state.Server, _state.Relay, _state.Key);
            if (string.IsNullOrEmpty(_state.Salt) || !string.Equals(result.Salt, _state.Salt, StringComparison.Ordinal))
            {
                _state.Salt = result.Salt;
                RemoteHostStateStore.Save(_paths.StateFile, _state, _log);
            }
            _configReady = true;
            _detail = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _configReady = false;
            _stateText = "degraded";
            _detail = ex.Message;
            throw;
        }
    }

    private void EnsureDirectoriesLocked()
    {
        ServiceInstaller.TryEnsureSecureDirectory(_paths, _log);
        try { Directory.CreateDirectory(_paths.LogsDir); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        ServiceInstaller.TryEnsureRuntimeDirectory(_paths, _log);
    }

    private void TryReadIdLocked(bool retries)
    {
        if (_process == null || _process.HasExited) return;
        int attempts = retries ? 10 : 1;
        for (int i = 0; i < attempts; i++)
        {
            string? id = _launcher.ReadId(_viewerExe, _runtimeDir);
            if (!string.IsNullOrWhiteSpace(id))
            {
                string trimmed = id.Trim();
                if (!string.Equals(_id, trimmed, StringComparison.Ordinal))
                {
                    _id = trimmed;
                    _log("BkRemote id " + _id);
                }
                return;
            }
            if (i + 1 < attempts) Thread.Sleep(500);
        }
    }

    private void StopProcessLocked(string reason)
    {
        IRemoteProcess? process = _process;
        _process = null;
        if (process == null) return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(2000);
            }
            _log($"stopped BkRemote server process {process.Id} ({reason})");
        }
        finally
        {
            process.Dispose();
        }
    }

    private RemoteStatusDto SnapshotLocked()
    {
        bool running = _process != null && !_process.HasExited;
        bool ready = _runtimeReady && _configReady && running && _id.Length > 0;
        return new RemoteStatusDto
        {
            State = _stateText,
            Ready = ready,
            RustDeskId = _id,
            Version = RemoteEngineVersion.Current,
            Server = _state.Server,
            Relay = _state.Relay,
            Configured = _state.HasPassword && _configReady,
            ConfigStamp = _state.HasPassword && _configReady
                ? RemoteSecrets.Stamp(_state.Password, _state.Server, _state.Relay, _state.Key)
                : "",
            ServerRunning = running,
            SessionId = _sessionId,
            RuntimeDir = _runtimeDir,
            ViewerExe = _viewerExe,
            Detail = _detail,
        };
    }
}
