using System.Security;
using System.Text;
using BkCad.Tunnel;

namespace BkCad.TunnelHost;

internal sealed class TunnelManager
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    // Start after the network stack is up (delayed auto start) and let the SCM restart the
    // tunnel if it fails; a tunnel started before the WLAN NIC has an IP binds its UDP socket
    // to the wrong interface and never completes a handshake.
    private static readonly ServiceFailurePolicy TunnelFailurePolicy = new(
        TimeSpan.FromDays(1),
        new[]
        {
            new ServiceFailureAction(ServiceFailureAction.Restart, TimeSpan.FromSeconds(10)),
            new ServiceFailureAction(ServiceFailureAction.Restart, TimeSpan.FromSeconds(60)),
            new ServiceFailureAction(ServiceFailureAction.Restart, TimeSpan.FromSeconds(60)),
        });

    private readonly IScm _scm;
    private readonly TunnelPaths _paths;
    private readonly string _hostExePath;
    private readonly Action<string> _log;
    private readonly Func<string, TunnelStats?> _stats;
    private readonly TimeSpan _startTimeout;
    private readonly TimeSpan _stopTimeout;

    public TunnelManager(
        IScm scm, TunnelPaths paths, string hostExePath, Action<string> log,
        Func<string, TunnelStats?>? stats = null, TimeSpan? startTimeout = null, TimeSpan? stopTimeout = null)
    {
        _scm = scm;
        _paths = paths;
        _hostExePath = hostExePath;
        _log = log;
        _stats = stats ?? WireGuardStats.TryRead;
        _startTimeout = startTimeout ?? TimeSpan.FromSeconds(30);
        _stopTimeout = stopTimeout ?? TimeSpan.FromSeconds(20);
    }

    public TunnelPaths Paths => _paths;

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(_paths.DataRoot);
        Directory.CreateDirectory(_paths.ConfigsDir);
    }

    public TunnelResponse Apply(string? name, string? config)
    {
        if (!TunnelName.IsValid(name))
            return Fail(TunnelErrorCodes.InvalidName, "Invalid tunnel name.");
        if (!TunnelConfigPolicy.IsAcceptable(config, out string reason))
            return Fail(TunnelErrorCodes.InvalidConfig, $"Configuration rejected ({reason}).");
        EnsureDirectories();
        string tunnelName = name!;
        string confPath = _paths.ConfigPath(tunnelName);
        bool changed;
        try
        {
            changed = WriteConfigIfChanged(confPath, config!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log($"apply {tunnelName}: could not save config: {ex.Message}");
            return Fail(TunnelErrorCodes.ServiceError, ex.Message);
        }

        string serviceName;
        ServiceRecord? record;
        try
        {
            (serviceName, record) = Locate(tunnelName);
        }
        catch (ScmException ex)
        {
            return ServiceError(ex);
        }
        if (record != null && !TunnelOwnership.IsOwned(tunnelName, record.ImagePath, _paths))
        {
            _log($"apply {tunnelName}: service exists but is managed by another WireGuard installation");
            return ForeignResponse(tunnelName, record);
        }

        if (record == null)
        {
            try
            {
                _scm.Create(BuildServiceSpec(serviceName, tunnelName, BuildImagePath(confPath)));
                _scm.Start(serviceName, _startTimeout);
            }
            catch (ScmException ex)
            {
                _log($"apply {tunnelName}: could not start tunnel service: {ex.Message}");
                try { _scm.Delete(serviceName); } catch (ScmException) { }
                return Fail(TunnelErrorCodes.StartFailed, ex.Message);
            }
            return OkTunnel(tunnelName, TunnelStates.Running, started: true);
        }

        try
        {
            _scm.Configure(serviceName, delayedAutoStart: true, TunnelFailurePolicy);
        }
        catch (ScmException ex)
        {
            _log($"apply {tunnelName}: could not configure tunnel service: {ex.Message}");
            return ServiceError(ex);
        }

        if (record.State == TunnelStates.Running)
        {
            if (!changed) return OkTunnel(tunnelName, TunnelStates.Running, started: false);
            try
            {
                _scm.Stop(serviceName, _stopTimeout);
                _scm.Start(serviceName, _startTimeout);
            }
            catch (ScmException ex)
            {
                _log($"apply {tunnelName}: could not restart tunnel service: {ex.Message}");
                return Fail(TunnelErrorCodes.StartFailed, ex.Message);
            }
            return OkTunnel(tunnelName, TunnelStates.Running, started: true);
        }

        try
        {
            if (record.State is TunnelStates.StartPending or TunnelStates.StopPending or TunnelStates.Paused)
                _scm.Stop(serviceName, _stopTimeout);
            _scm.Start(serviceName, _startTimeout);
        }
        catch (ScmException ex)
        {
            _log($"apply {tunnelName}: could not start tunnel service: {ex.Message}");
            return Fail(TunnelErrorCodes.StartFailed, ex.Message);
        }
        return OkTunnel(tunnelName, TunnelStates.Running, started: true);
    }

    public TunnelResponse Start(string? name)
    {
        if (!TunnelName.IsValid(name)) return Fail(TunnelErrorCodes.InvalidName, "Invalid tunnel name.");
        string tunnelName = name!;
        string serviceName;
        ServiceRecord? record;
        try { (serviceName, record) = Locate(tunnelName); }
        catch (ScmException ex) { return ServiceError(ex); }
        if (record == null)
            return Fail(TunnelErrorCodes.NotFound, $"No tunnel service exists for {tunnelName}.");
        if (!TunnelOwnership.IsOwned(tunnelName, record.ImagePath, _paths))
            return ForeignResponse(tunnelName, record);
        if (record.State == TunnelStates.Running) return OkTunnel(tunnelName, TunnelStates.Running, started: false);
        try
        {
            _scm.Configure(serviceName, delayedAutoStart: true, TunnelFailurePolicy);
            _scm.Start(serviceName, _startTimeout);
        }
        catch (ScmException ex)
        {
            _log($"start {tunnelName}: {ex.Message}");
            return Fail(TunnelErrorCodes.StartFailed, ex.Message);
        }
        return OkTunnel(tunnelName, TunnelStates.Running, started: true);
    }

    public TunnelResponse Stop(string? name)
    {
        if (!TunnelName.IsValid(name)) return Fail(TunnelErrorCodes.InvalidName, "Invalid tunnel name.");
        string tunnelName = name!;
        string serviceName;
        ServiceRecord? record;
        try { (serviceName, record) = Locate(tunnelName); }
        catch (ScmException ex) { return ServiceError(ex); }
        if (record == null)
            return Fail(TunnelErrorCodes.NotFound, $"No tunnel service exists for {tunnelName}.");
        if (!TunnelOwnership.IsOwned(tunnelName, record.ImagePath, _paths))
            return ForeignResponse(tunnelName, record);
        try
        {
            _scm.Stop(serviceName, _stopTimeout);
        }
        catch (ScmException ex)
        {
            _log($"stop {tunnelName}: {ex.Message}");
            return Fail(TunnelErrorCodes.ServiceError, ex.Message);
        }
        return OkTunnel(tunnelName, TunnelStates.Stopped, started: false);
    }

    public TunnelResponse Remove(string? name)
    {
        if (!TunnelName.IsValid(name)) return Fail(TunnelErrorCodes.InvalidName, "Invalid tunnel name.");
        string tunnelName = name!;
        string serviceName;
        ServiceRecord? record;
        try { (serviceName, record) = Locate(tunnelName); }
        catch (ScmException ex) { return ServiceError(ex); }
        if (record != null && !TunnelOwnership.IsOwned(tunnelName, record.ImagePath, _paths))
            return ForeignResponse(tunnelName, record);
        if (record != null)
        {
            try
            {
                _scm.Stop(serviceName, _stopTimeout);
                _scm.Delete(serviceName);
            }
            catch (ScmException ex)
            {
                _log($"remove {tunnelName}: {ex.Message}");
                return Fail(TunnelErrorCodes.ServiceError, ex.Message);
            }
        }
        try
        {
            string confPath = _paths.ConfigPath(tunnelName);
            if (File.Exists(confPath)) File.Delete(confPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log($"remove {tunnelName}: could not delete config: {ex.Message}");
        }
        return new TunnelResponse
        {
            Ok = true,
            Tunnel = new TunnelStateDto { Name = tunnelName, State = TunnelStates.NotFound },
        };
    }

    public TunnelResponse Status(string? name)
    {
        if (name == null) return ListStatus();
        if (!TunnelName.IsValid(name)) return Fail(TunnelErrorCodes.InvalidName, "Invalid tunnel name.");
        string tunnelName = name;
        ServiceRecord? record;
        try { (_, record) = Locate(tunnelName); }
        catch (ScmException ex) { return ServiceError(ex); }
        if (record == null)
        {
            return new TunnelResponse
            {
                Ok = true,
                Tunnel = new TunnelStateDto { Name = tunnelName, State = TunnelStates.NotFound },
            };
        }
        bool foreign = !TunnelOwnership.IsOwned(tunnelName, record.ImagePath, _paths);
        return new TunnelResponse
        {
            Ok = true,
            Tunnel = BuildDto(tunnelName, record.State, foreign),
        };
    }

    public TunnelResponse ListStatus()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (Directory.Exists(_paths.ConfigsDir))
            {
                foreach (string file in Directory.EnumerateFiles(_paths.ConfigsDir, "*.conf"))
                {
                    string baseName = Path.GetFileNameWithoutExtension(file);
                    if (TunnelName.IsValid(baseName)) names.Add(baseName);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log("status: could not list configurations: " + ex.Message);
        }
        var tunnels = new List<TunnelStateDto>();
        foreach (string tunnelName in names)
        {
            ServiceRecord? record = null;
            try { (_, record) = Locate(tunnelName); }
            catch (ScmException ex) { _log($"status {tunnelName}: {ex.Message}"); }
            if (record == null)
            {
                tunnels.Add(new TunnelStateDto { Name = tunnelName, State = TunnelStates.NotFound });
            }
            else
            {
                bool foreign = !TunnelOwnership.IsOwned(tunnelName, record.ImagePath, _paths);
                tunnels.Add(BuildDto(tunnelName, record.State, foreign));
            }
        }
        return new TunnelResponse { Ok = true, Tunnels = tunnels };
    }

    public void Reconcile() => Reconcile(restoreStopped: true);

    // At service startup, leave stopped delayed auto-start tunnels to the SCM. Starting them
    // here would run them before Windows has brought the network interfaces online.
    public void ReconcileOnStartup() => Reconcile(restoreStopped: false);

    private void Reconcile(bool restoreStopped)
    {
        EnsureDirectories();
        if (!Directory.Exists(_paths.ConfigsDir)) return;
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(_paths.ConfigsDir, "*.conf").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log("reconcile: could not list configurations: " + ex.Message);
            return;
        }
        foreach (string file in files)
        {
            string tunnelName = Path.GetFileNameWithoutExtension(file);
            if (!TunnelName.IsValid(tunnelName)) continue;
            try
            {
                (string serviceName, ServiceRecord? record) = Locate(tunnelName);
                if (record != null && !TunnelOwnership.IsOwned(tunnelName, record.ImagePath, _paths))
                {
                    _log($"reconcile {tunnelName}: skipped, service is managed externally");
                    continue;
                }
                string config = File.ReadAllText(file, Encoding.UTF8);
                if (!TunnelConfigPolicy.IsAcceptable(config, out string reason))
                {
                    _log($"reconcile {tunnelName}: skipped, config rejected ({reason})");
                    continue;
                }
                if (record == null)
                {
                    _scm.Create(BuildServiceSpec(serviceName, tunnelName, BuildImagePath(_paths.ConfigPath(tunnelName))));
                    _scm.Start(serviceName, _startTimeout);
                    _log($"reconcile {tunnelName}: created and started");
                    continue;
                }
                _scm.Configure(serviceName, delayedAutoStart: true, TunnelFailurePolicy);
                if (record.State is TunnelStates.Stopped or TunnelStates.StopPending or TunnelStates.StartPending or TunnelStates.Paused)
                {
                    if (!restoreStopped)
                    {
                        _log($"reconcile {tunnelName}: startup left running to delayed auto start");
                        continue;
                    }
                    if (record.State != TunnelStates.Stopped)
                        _scm.Stop(serviceName, _stopTimeout);
                    _scm.Start(serviceName, _startTimeout);
                    _log($"reconcile {tunnelName}: started");
                }
            }
            catch (Exception ex) when (ex is ScmException or IOException or UnauthorizedAccessException or SecurityException)
            {
                _log($"reconcile {tunnelName}: failed: {ex.Message}");
            }
        }
    }

    private static ServiceSpec BuildServiceSpec(string serviceName, string tunnelName, string imagePath) => new(
        serviceName,
        "BkCad WireGuard Tunnel: " + tunnelName,
        "BkCad built-in WireGuard tunnel for ERP device " + tunnelName + ".",
        imagePath,
        ServiceStates.AutoStart,
        new[] { "Nsi", "TcpIp" },
        DelayedAutoStart: true,
        FailureActions: TunnelFailurePolicy);

    private (string ServiceName, ServiceRecord? Record) Locate(string tunnelName)
    {
        string serviceName = _paths.ServiceName(tunnelName);
        ServiceRecord? record = _scm.Query(serviceName);
        if (record != null) return (serviceName, record);
        string legacyName = TunnelPaths.LegacyTunnelServicePrefix + tunnelName;
        ServiceRecord? legacyRecord = _scm.Query(legacyName);
        if (legacyRecord != null) return (legacyName, legacyRecord);
        return (serviceName, null);
    }

    private string BuildImagePath(string confPath) =>
        CommandLine.Quote(_hostExePath) + " --tunnel-service " + CommandLine.Quote(confPath);

    private TunnelResponse OkTunnel(string name, string state, bool started) => new()
    {
        Ok = true,
        Started = started,
        Tunnel = BuildDto(name, state, foreign: false),
    };

    private TunnelStateDto BuildDto(string name, string state, bool foreign)
    {
        var dto = new TunnelStateDto
        {
            Name = name,
            State = state,
            Foreign = foreign,
            Detail = foreign ? "Managed by another WireGuard installation." : "",
        };
        if (!foreign && state == TunnelStates.Running)
        {
            TunnelStats? stats = _stats(name);
            if (stats != null)
            {
                dto.RxBytes = stats.RxBytes;
                dto.TxBytes = stats.TxBytes;
                dto.LastHandshakeUnix = stats.LastHandshakeUnix;
            }
        }
        return dto;
    }

    private static TunnelResponse ForeignResponse(string name, ServiceRecord record) => new()
    {
        Ok = true,
        Started = false,
        Tunnel = new TunnelStateDto
        {
            Name = name,
            State = record.State,
            Foreign = true,
            Detail = "Managed by another WireGuard installation.",
        },
    };

    private static TunnelResponse Fail(string code, string error) => new()
    {
        Ok = false,
        Code = code,
        Error = error,
    };

    private static TunnelResponse ServiceError(ScmException ex) => Fail(TunnelErrorCodes.ServiceError, ex.Message);

    private static bool WriteConfigIfChanged(string path, string config)
    {
        string normalized = config.Replace("\r\n", "\n").Replace('\r', '\n');
        if (File.Exists(path)
            && string.Equals(File.ReadAllText(path, Encoding.UTF8).Replace("\r\n", "\n"), normalized, StringComparison.Ordinal))
        {
            return false;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, normalized, Utf8NoBom);
        File.Move(temp, path, overwrite: true);
        return true;
    }
}
