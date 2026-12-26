using BkCad.Remote;

namespace BkCad.RemoteHost;

internal sealed class RemoteHostSupervisor
{
    private readonly RemotePaths _paths;
    private readonly string _zipPath;
    private readonly string _hostExePath;
    private readonly Action<string> _log;
    private readonly IRemoteProcessLauncher _launcher;
    private readonly Func<RemoteHostHeartbeatSnapshot, CancellationToken, Task<RemoteHostHeartbeatResult>> _heartbeatSender;
    private readonly TimeSpan _heartbeatInterval;
    private readonly object _gate = new();

    private bool _stateLoaded;
    private bool _configReady;
    private bool _runtimeReady;
    private string _runtimeDir = "";
    private string _viewerExe = "";
    private RemoteHostState _state = new();
    private IRemoteProcess? _process;
    private IRemoteProcess? _cmGuard;
    private bool _guardFailureLogged;
    private bool _guardExitLogged;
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
    private Task? _heartbeatTask;
    private DateTime _lastHeartbeatAttempt = DateTime.MinValue;
    private bool _heartbeatLoggedActive;
    private string _lastHeartbeatError = "";

    public RemoteHostSupervisor(RemotePaths paths, string zipPath, Action<string> log,
        IRemoteProcessLauncher? launcher = null,
        Func<RemoteHostHeartbeatSnapshot, CancellationToken, Task<RemoteHostHeartbeatResult>>? heartbeatSender = null,
        TimeSpan? heartbeatInterval = null)
    {
        _paths = paths;
        _zipPath = zipPath;
        _hostExePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "BkCad.RemoteHost.exe");
        _log = log;
        _launcher = launcher ?? new WindowsRemoteProcessLauncher();
        _heartbeatSender = heartbeatSender ?? RemoteHostHeartbeatHttp.SendAsync;
        _heartbeatInterval = heartbeatInterval ?? TimeSpan.FromSeconds(45);
        if (_heartbeatInterval <= TimeSpan.Zero) _heartbeatInterval = TimeSpan.FromSeconds(45);
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_loopTask != null) return;
            _loopCts = new CancellationTokenSource();
            var token = _loopCts.Token;
            _loopTask = Task.Run(() => RunLoopAsync(token));
            _heartbeatTask = Task.Run(() => RunHeartbeatLoopAsync(token));
        }
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? task;
        Task? heartbeatTask;
        lock (_gate)
        {
            cts = _loopCts;
            task = _loopTask;
            heartbeatTask = _heartbeatTask;
            _loopCts = null;
            _loopTask = null;
            _heartbeatTask = null;
        }
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        foreach (Task? pending in new[] { task, heartbeatTask })
        {
            if (pending == null) continue;
            try { await pending.ConfigureAwait(false); }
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

    private async Task RunHeartbeatLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await HeartbeatOnceAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { _log("background heartbeat failed: " + ex.Message); }
            try { await Task.Delay(500, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task HeartbeatOnceAsync(CancellationToken ct)
    {
        RemoteHostHeartbeatSnapshot? snapshot = null;
        lock (_gate)
        {
            if (!_runtimeReady || !_configReady || !_state.HasPassword || _state.HostId <= 0
                || !RemoteSecrets.IsValidApiBaseUrl(_state.ApiBaseUrl)
                || _process == null || _process.HasExited || _id.Length == 0)
                return;
            DateTime now = DateTime.UtcNow;
            if (now - _lastHeartbeatAttempt < _heartbeatInterval) return;
            _lastHeartbeatAttempt = now;
            string id = _id.Trim();
            snapshot = new RemoteHostHeartbeatSnapshot(
                _state.ApiBaseUrl,
                _state.HostId,
                id,
                RemoteSecrets.HeartbeatProof(_state.Password, _state.HostId, id));
        }

        if (snapshot is null) return;
        RemoteHostHeartbeatResult result;
        try { result = await _heartbeatSender(snapshot, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { result = RemoteHostHeartbeatResult.Failure(ex.Message); }

        lock (_gate)
        {
            if (result.Ok)
            {
                if (!_heartbeatLoggedActive || _lastHeartbeatError.Length > 0)
                    _log($"background heartbeat online for host {snapshot.HostId}");
                _heartbeatLoggedActive = true;
                _lastHeartbeatError = "";
                return;
            }
            if (!string.Equals(_lastHeartbeatError, result.Error, StringComparison.Ordinal))
            {
                _lastHeartbeatError = result.Error;
                _log($"background heartbeat for host {snapshot.HostId} failed: {result.Error}");
            }
            _heartbeatLoggedActive = false;
            TimeSpan retry = TimeSpan.FromSeconds(Math.Min(15, _heartbeatInterval.TotalSeconds));
            _lastHeartbeatAttempt = DateTime.UtcNow - _heartbeatInterval + retry;
        }
    }

    public RemoteStatusDto LinkHost(RemoteRequest request)
    {
        int hostId = request.HostId ?? 0;
        if (hostId <= 0) throw new ArgumentException("A valid remote host id is required.");
        string apiBaseUrl = (request.ApiBaseUrl ?? "").Trim().TrimEnd('/');
        if (!RemoteSecrets.IsValidApiBaseUrl(apiBaseUrl))
            throw new ArgumentException("The ERP API address is invalid.");

        lock (_gate)
        {
            if (!_stateLoaded)
            {
                _state = RemoteHostStateStore.Load(_paths.StateFile, _log);
                _stateLoaded = true;
            }
            bool changed = _state.HostId != hostId
                || !string.Equals(_state.ApiBaseUrl, apiBaseUrl, StringComparison.Ordinal);
            _state.HostId = hostId;
            _state.ApiBaseUrl = apiBaseUrl;
            if (!RemoteHostStateStore.Save(_paths.StateFile, _state, _log))
                throw new IOException("The remote host state could not be saved.");
            _lastHeartbeatAttempt = DateTime.MinValue;
            _heartbeatLoggedActive = false;
            _lastHeartbeatError = "";
            if (changed) _log($"linked ERP host {hostId} for background heartbeat");
            return SnapshotLocked();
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
            _lastHeartbeatAttempt = DateTime.MinValue;
            _heartbeatLoggedActive = false;
            _lastHeartbeatError = "";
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
            _lastHeartbeatAttempt = DateTime.MinValue;
            _heartbeatLoggedActive = false;
            _lastHeartbeatError = "";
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
                StopGuardLocked("server exited");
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

        EnsureGuardLocked(session);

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

    private void EnsureGuardLocked(int session)
    {
        if (_process == null || _process.HasExited) return;
        if (_cmGuard != null)
        {
            if (!_cmGuard.HasExited) return;
            if (!_guardExitLogged)
            {
                _log($"CM guard process {_cmGuard.Id} exited; restarting");
                _guardExitLogged = true;
            }
            _cmGuard.Dispose();
            _cmGuard = null;
        }
        IRemoteProcess? guard = _launcher.LaunchCmGuard(_hostExePath, _viewerExe, _process.Id, session);
        if (guard == null)
        {
            if (!_guardFailureLogged)
            {
                _guardFailureLogged = true;
                _log("could not start CM guard process");
            }
            return;
        }
        _cmGuard = guard;
        _guardFailureLogged = false;
        _guardExitLogged = false;
        _log($"started CM guard process {guard.Id} in session {session}");
    }

    private void StopGuardLocked(string reason)
    {
        IRemoteProcess? guard = _cmGuard;
        _cmGuard = null;
        if (guard == null) return;
        try
        {
            if (!guard.HasExited)
            {
                guard.Kill();
                guard.WaitForExit(2000);
            }
            _log($"stopped CM guard process {guard.Id} ({reason})");
        }
        finally
        {
            guard.Dispose();
        }
    }

    private void StopProcessLocked(string reason)
    {
        StopGuardLocked(reason);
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
