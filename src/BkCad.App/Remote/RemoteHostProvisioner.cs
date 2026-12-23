// Registers this PC as a remote host under the signed-in ERP account and keeps
// the privileged BKRemoteHost service configured with the account's password,
// rendezvous server and key. The ERP server owns the host list, the permanent
// password and each host's visibility setting.

using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Security;
using BkCad.App.Chrome;
using BkCad.App.Erp;
using BkCad.Editor;
using BkCad.Remote;

namespace BkCad.App.Remote;

internal sealed record RemoteMachineInfo(
    string MachineId, string HardwareId, string ComputerName, string Platform = "windows");

internal static class RemoteMachine
{
    public static RemoteMachineInfo Current()
    {
        var wg = WireGuardMachine.Current();
        return new RemoteMachineInfo(wg.MachineId, wg.HardwareId, wg.ComputerName, "windows");
    }
}

internal enum RemoteProvisionStatus
{
    NotSignedIn,
    Unavailable,
    NotReady,
    Registered,
    Failed,
}

internal sealed record RemoteProvisionResult(
    RemoteProvisionStatus Status, string Message, int HostId = 0, string HostName = "", string RustDeskId = "",
    string OwnerUsername = "", bool IsAdmin = false, bool RemoteEnabled = false,
    bool CanControl = false, bool Created = false, bool Reassigned = false, string Server = "", string ServerKey = "")
{
    /// <summary>Automatic runs only surface a notice for results that changed the registration.</summary>
    public bool AutoNotify => Status == RemoteProvisionStatus.Registered && (Created || Reassigned);
}

internal sealed class RemoteHostProvisioner
{
    private static string SignInMessage =>
        Loc.T("Sign in to the ERP workspace first to use remote assistance.");

    private static string NetworkMessage =>
        Loc.T("Could not reach the ERP server for remote assistance. Check the network and try again.");

    public static RemoteHostProvisioner Shared { get; } = new(
        RemoteHostClient.Shared,
        ErpRemoteClient.Shared,
        RemoteMachine.Current,
        () => RemotePaths.UserConfigDir());

    private readonly RemoteHostClient _host;
    private readonly ErpRemoteClient _erp;
    private readonly Func<RemoteMachineInfo> _machine;
    private readonly Func<string> _viewerConfigDir;
    private readonly Func<string, CancellationToken, Task<string>> _readRuntimeId;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private volatile RemoteProvisionResult? _lastResult;
    private int _hostId;
    private string _rustDeskId = "";

    internal RemoteHostProvisioner(
        RemoteHostClient host, ErpRemoteClient erp, Func<RemoteMachineInfo> machine, Func<string> viewerConfigDir,
        Func<string, CancellationToken, Task<string>>? readRuntimeId = null)
    {
        _host = host;
        _erp = erp;
        _machine = machine;
        _viewerConfigDir = viewerConfigDir;
        _readRuntimeId = readRuntimeId ?? ReadLocalRuntimeIdAsync;
    }

    public RemoteProvisionResult? LastResult => _lastResult;

    public int HostId => Volatile.Read(ref _hostId);

    public string RustDeskId => Volatile.Read(ref _rustDeskId);

    /// <summary>
    /// Returns this PC's RustDesk ID even before registration has completed,
    /// so the host list can recognise the local computer and hide its Connect button.
    /// </summary>
    public async Task<string> ResolveLocalRustDeskIdAsync(CancellationToken ct = default)
    {
        string current = RustDeskId;
        if (current.Length > 0) return current;
        string viewerExe = "";
        string id = "";
        try
        {
            var reply = await _host.StatusAsync(ct).ConfigureAwait(false);
            if (reply.Ok)
            {
                if (reply.Status != null)
                {
                    viewerExe = (reply.Status.ViewerExe ?? "").Trim();
                    id = (reply.Status.RustDeskId ?? "").Trim();
                }
                if (!RemoteSessionHost.IsRustDeskId(id))
                {
                    var idReply = await _host.GetIdAsync(ct).ConfigureAwait(false);
                    if (idReply.Ok && idReply.Status != null)
                    {
                        id = (idReply.Status.RustDeskId ?? "").Trim();
                        if (viewerExe.Length == 0) viewerExe = (idReply.Status.ViewerExe ?? "").Trim();
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The service is unavailable; try reading the ID from the local runtime.
        }
        if (!RemoteSessionHost.IsRustDeskId(id))
        {
            try
            {
                id = ((await _readRuntimeId(viewerExe, ct).ConfigureAwait(false)) ?? "").Trim();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception
                                           or InvalidOperationException)
            {
                // No local runtime available either; the list will show Connect buttons.
            }
        }
        if (RemoteSessionHost.IsRustDeskId(id))
        {
            Volatile.Write(ref _rustDeskId, id);
            return id;
        }
        return "";
    }

    private static async Task<string> ReadLocalRuntimeIdAsync(string preferredExe, CancellationToken ct)
    {
        string exe = RemoteComponent.ViewerExe(preferredExe);
        if (exe.Length == 0) return "";
        try
        {
            var start = new ProcessStartInfo(exe, "--get-id")
            {
                WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(start);
            if (process == null) return "";
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return "";
            }
            string output = await stdout.ConfigureAwait(false);
            foreach (string raw in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Reverse())
            {
                string line = raw.Trim();
                if (RemoteSessionHost.IsRustDeskId(line)) return line;
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException
                                       or UnauthorizedAccessException)
        {
            AppLog.Warn("Remote: could not read the local RustDesk ID from BkRemote.", ex);
        }
        return "";
    }

    private async Task<bool> EnterGateAsync(bool manual, CancellationToken ct)
    {
        if (_gate.Wait(0)) return true;
        if (!manual) return false;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Automatic runs skip when another run is in flight; manual runs wait for
    /// it so the user always gets the result of their own click.
    /// </summary>
    public async Task<RemoteProvisionResult?> TryProvisionAsync(bool manual, CancellationToken ct = default)
    {
        if (!await EnterGateAsync(manual, ct).ConfigureAwait(false)) return null;
        try
        {
            var result = await ProvisionAsync(
                _machine(), _host, _erp, _viewerConfigDir(), ct).ConfigureAwait(false);
            _lastResult = result;
            if (result.Status == RemoteProvisionStatus.Registered)
            {
                Volatile.Write(ref _hostId, result.HostId);
                Volatile.Write(ref _rustDeskId, result.RustDeskId);
            }
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Explicitly rebinds this PC to the signed-in account and rotates its remote password.</summary>
    public async Task<RemoteProvisionResult?> TryRebindAsync(bool manual, CancellationToken ct = default)
    {
        if (!await EnterGateAsync(manual, ct).ConfigureAwait(false)) return null;
        try
        {
            var result = await RebindAsync(
                _machine(), _host, _erp, _viewerConfigDir(), ct).ConfigureAwait(false);
            _lastResult = result;
            if (result.Status == RemoteProvisionStatus.Registered)
            {
                Volatile.Write(ref _hostId, result.HostId);
                Volatile.Write(ref _rustDeskId, result.RustDeskId);
            }
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Repairs the local host and viewer configuration from the ERP host list.</summary>
    public async Task<RemoteProvisionResult?> TryRepairAsync(bool manual, CancellationToken ct = default)
    {
        if (!await EnterGateAsync(manual, ct).ConfigureAwait(false)) return null;
        try
        {
            var result = await RepairConfigAsync(_host, _erp, _viewerConfigDir(), ct).ConfigureAwait(false);
            if (result.Status == RemoteProvisionStatus.Registered)
            {
                _lastResult = result;
                Volatile.Write(ref _hostId, result.HostId);
                Volatile.Write(ref _rustDeskId, result.RustDeskId);
            }
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Keeps the host online in the ERP host list; failures are only logged.</summary>
    public async Task<bool> HeartbeatAsync(CancellationToken ct = default)
    {
        int hostId = HostId;
        string rustDeskId = RustDeskId;
        if (hostId <= 0 || rustDeskId.Length == 0) return false;
        try
        {
            await _erp.HeartbeatAsync(hostId, rustDeskId, ct).ConfigureAwait(false);
            return true;
        }
        catch (RemoteApiException ex)
        {
            AppLog.Warn($"Remote: heartbeat for host {hostId} failed: {ex.Message}");
            if (ex.Code is "not_signed_in" or "unauthorized") return false;
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            AppLog.Warn($"Remote: heartbeat for host {hostId} failed.", ex);
            return false;
        }
    }

    private sealed record LocalHostPreparation(
        RemoteStatusDto? Status, string RustDeskId, string BootstrapServer, string BootstrapKey,
        RemoteProvisionResult? Error);

    private static async Task<LocalHostPreparation> PrepareLocalHostAsync(
        RemoteHostClient host, ErpRemoteClient erp, string notReadyMessage, CancellationToken ct)
    {
        RemoteHostReply statusReply;
        try
        {
            statusReply = await host.StatusAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            statusReply = new RemoteHostReply(false, RemoteErrorCodes.Unavailable, "", null);
        }
        if (!statusReply.Ok)
            return new LocalHostPreparation(null, "", "", "",
                new RemoteProvisionResult(RemoteProvisionStatus.Unavailable, statusReply.Message));
        var status = statusReply.Status;
        if (status == null)
            return new LocalHostPreparation(null, "", "", "",
                new RemoteProvisionResult(RemoteProvisionStatus.Unavailable,
                    Loc.T("The remote host service is not available. Install or repair the remote component.")));

        string rustDeskId = (status.RustDeskId ?? "").Trim();
        if (!RemoteSessionHost.IsRustDeskId(rustDeskId))
        {
            var idReply = await host.GetIdAsync(ct).ConfigureAwait(false);
            if (idReply.Ok && idReply.Status != null)
            {
                status = idReply.Status;
                rustDeskId = (status.RustDeskId ?? "").Trim();
            }
        }

        string bootstrapServer = "";
        string bootstrapKey = "";
        if (!RemoteSessionHost.IsRustDeskId(rustDeskId) && !status.Configured)
        {
            RemoteHostsReply hostsReply;
            try
            {
                hostsReply = await erp.GetHostsAsync(ct).ConfigureAwait(false);
            }
            catch (RemoteApiException ex)
            {
                if (ex.Code is "not_signed_in" or "unauthorized")
                    return new LocalHostPreparation(null, rustDeskId, "", "",
                        new RemoteProvisionResult(RemoteProvisionStatus.NotSignedIn, SignInMessage,
                            RustDeskId: rustDeskId, Server: status.Server));
                AppLog.Warn("Remote: could not load remote server settings: " + ex.Message);
                return new LocalHostPreparation(null, rustDeskId, "", "",
                    new RemoteProvisionResult(RemoteProvisionStatus.Failed, ex.Message,
                        RustDeskId: rustDeskId, Server: status.Server));
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
            {
                AppLog.Warn("Remote: could not reach the ERP server for remote server settings.", ex);
                return new LocalHostPreparation(null, rustDeskId, "", "",
                    new RemoteProvisionResult(RemoteProvisionStatus.Failed, NetworkMessage,
                        RustDeskId: rustDeskId, Server: status.Server));
            }
            bootstrapServer = RemoteSecrets.IsValidServer(hostsReply.Server) ? hostsReply.Server.Trim() : "";
            bootstrapKey = RemoteSecrets.IsValidKey(hostsReply.ServerKey) ? hostsReply.ServerKey.Trim() : "";
            if (bootstrapServer.Length == 0 || bootstrapKey.Length == 0)
                return new LocalHostPreparation(null, rustDeskId, "", "",
                    new RemoteProvisionResult(RemoteProvisionStatus.Failed,
                        Loc.T("The ERP server did not return remote server settings."),
                        RustDeskId: rustDeskId, Server: status.Server));

            var bootstrap = await host.ConfigureAsync(
                RemoteSecrets.GeneratePassword(), bootstrapServer, bootstrapServer, bootstrapKey, ct).ConfigureAwait(false);
            if (!bootstrap.Ok)
                return new LocalHostPreparation(null, rustDeskId, bootstrapServer, bootstrapKey,
                    new RemoteProvisionResult(RemoteProvisionStatus.Failed, bootstrap.Message,
                        RustDeskId: rustDeskId, Server: bootstrapServer, ServerKey: bootstrapKey));
            if (bootstrap.Status != null)
            {
                status = bootstrap.Status;
                rustDeskId = (status.RustDeskId ?? "").Trim();
            }
            if (!RemoteSessionHost.IsRustDeskId(rustDeskId))
            {
                var idReply = await host.GetIdAsync(ct).ConfigureAwait(false);
                if (idReply.Ok && idReply.Status != null)
                {
                    status = idReply.Status;
                    rustDeskId = (status.RustDeskId ?? "").Trim();
                }
            }
        }
        if (!RemoteSessionHost.IsRustDeskId(rustDeskId))
            return new LocalHostPreparation(null, rustDeskId, bootstrapServer, bootstrapKey,
                new RemoteProvisionResult(RemoteProvisionStatus.NotReady, notReadyMessage,
                    RustDeskId: rustDeskId, Server: status.Server));

        return new LocalHostPreparation(status, rustDeskId, bootstrapServer, bootstrapKey, null);
    }

    internal static async Task<RemoteProvisionResult> ProvisionAsync(
        RemoteMachineInfo machine, RemoteHostClient host, ErpRemoteClient erp, string viewerConfigDir,
        CancellationToken ct = default)
    {
        var local = await PrepareLocalHostAsync(host, erp,
            Loc.T("The remote host service is starting. Register this PC again in a moment."), ct).ConfigureAwait(false);
        if (local.Error is not null) return local.Error;
        var status = local.Status!;
        string rustDeskId = local.RustDeskId;
        string bootstrapServer = local.BootstrapServer;
        string bootstrapKey = local.BootstrapKey;

        RemoteRegisterReply reply;
        try
        {
            reply = await erp.RegisterAsync(machine, rustDeskId, RemoteComponent.Version, ct).ConfigureAwait(false);
        }
        catch (RemoteApiException ex)
        {
            if (ex.Code is "not_signed_in" or "unauthorized")
                return new RemoteProvisionResult(RemoteProvisionStatus.NotSignedIn, SignInMessage,
                    RustDeskId: rustDeskId, Server: status.Server);
            AppLog.Warn("Remote: host registration was rejected: " + ex.Message);
            return new RemoteProvisionResult(RemoteProvisionStatus.Failed, ex.Message,
                RustDeskId: rustDeskId, Server: status.Server);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            AppLog.Warn("Remote: could not reach the ERP server for host registration.", ex);
            return new RemoteProvisionResult(RemoteProvisionStatus.Failed, NetworkMessage,
                RustDeskId: rustDeskId, Server: status.Server);
        }

        if (!RemoteSecrets.IsValidPassword(reply.Password))
            return new RemoteProvisionResult(RemoteProvisionStatus.Failed,
                Loc.T("The ERP server did not return a valid remote host password."),
                RustDeskId: rustDeskId, Server: status.Server);

        string server = RemoteSecrets.IsValidServer(reply.Server) ? reply.Server.Trim()
            : bootstrapServer.Length > 0 ? bootstrapServer
            : RemoteSecrets.IsValidServer(status.Server) ? status.Server.Trim()
            : "";
        string key = RemoteSecrets.IsValidKey(reply.ServerKey) ? reply.ServerKey.Trim()
            : bootstrapKey;
        if (server.Length == 0 || key.Length == 0)
            return new RemoteProvisionResult(RemoteProvisionStatus.Failed,
                Loc.T("The ERP server did not return remote server settings."),
                RustDeskId: rustDeskId, Server: server);

        string stamp = RemoteSecrets.Stamp(reply.Password, server, server, key);
        if (!status.Configured || !string.Equals(status.ConfigStamp, stamp, StringComparison.Ordinal))
        {
            var configure = await host.ConfigureAsync(reply.Password, server, server, key, ct).ConfigureAwait(false);
            if (!configure.Ok)
                return new RemoteProvisionResult(RemoteProvisionStatus.Failed, configure.Message,
                    RustDeskId: rustDeskId, Server: server, ServerKey: key);
        }

        try
        {
            if (viewerConfigDir.Length > 0)
                BkRemoteConfig.ApplyViewerConfig(viewerConfigDir, server, null, key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            AppLog.Warn("Remote: could not write the BkRemote viewer configuration.", ex);
        }

        string message = reply.Created
            ? Loc.F("This PC was registered as remote host {0}.", reply.Name)
            : reply.Reassigned
                ? Loc.F("This PC was linked to your ERP account as remote host {0}.", reply.Name)
                : Loc.F("This PC is already registered as remote host {0}. No need to register again.", reply.Name);

        return new RemoteProvisionResult(
            RemoteProvisionStatus.Registered,
            message,
            reply.HostId,
            reply.Name,
            rustDeskId,
            reply.OwnerUsername,
            reply.IsAdmin,
            reply.RemoteEnabled,
            reply.CanControl,
            reply.Created,
            reply.Reassigned,
            server,
            key);
    }

    internal static async Task<RemoteProvisionResult> RebindAsync(
        RemoteMachineInfo machine, RemoteHostClient host, ErpRemoteClient erp, string viewerConfigDir,
        CancellationToken ct = default)
    {
        var local = await PrepareLocalHostAsync(host, erp,
            Loc.T("The remote host service is starting. Try again in a moment."), ct).ConfigureAwait(false);
        if (local.Error is not null) return local.Error;
        var status = local.Status!;
        string rustDeskId = local.RustDeskId;

        RemoteRegisterReply reply;
        try
        {
            reply = await erp.RebindAsync(machine, rustDeskId, RemoteComponent.Version, ct).ConfigureAwait(false);
        }
        catch (RemoteApiException ex)
        {
            if (ex.Code is "not_signed_in" or "unauthorized")
                return new RemoteProvisionResult(RemoteProvisionStatus.NotSignedIn, SignInMessage,
                    RustDeskId: rustDeskId, Server: status.Server);
            AppLog.Warn("Remote: host rebind was rejected: " + ex.Message);
            return new RemoteProvisionResult(RemoteProvisionStatus.Failed, ex.Message,
                RustDeskId: rustDeskId, Server: status.Server);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            AppLog.Warn("Remote: could not reach the ERP server for host rebind.", ex);
            return new RemoteProvisionResult(RemoteProvisionStatus.Failed, NetworkMessage,
                RustDeskId: rustDeskId, Server: status.Server);
        }

        if (!RemoteSecrets.IsValidPassword(reply.Password))
            return new RemoteProvisionResult(RemoteProvisionStatus.Failed,
                Loc.T("The ERP server did not return a valid remote host password."),
                RustDeskId: rustDeskId, Server: status.Server);

        string server = RemoteSecrets.IsValidServer(reply.Server) ? reply.Server.Trim()
            : local.BootstrapServer.Length > 0 ? local.BootstrapServer
            : RemoteSecrets.IsValidServer(status.Server) ? status.Server.Trim()
            : "";
        string key = RemoteSecrets.IsValidKey(reply.ServerKey) ? reply.ServerKey.Trim()
            : local.BootstrapKey;
        if (server.Length == 0 || key.Length == 0)
            return new RemoteProvisionResult(RemoteProvisionStatus.Failed,
                Loc.T("The ERP server did not return remote server settings."),
                RustDeskId: rustDeskId, Server: server);

        string stamp = RemoteSecrets.Stamp(reply.Password, server, server, key);
        if (!status.Configured || !string.Equals(status.ConfigStamp, stamp, StringComparison.Ordinal))
        {
            var configure = await host.ConfigureAsync(reply.Password, server, server, key, ct).ConfigureAwait(false);
            if (!configure.Ok)
                return new RemoteProvisionResult(RemoteProvisionStatus.Failed, configure.Message,
                    RustDeskId: rustDeskId, Server: server, ServerKey: key);
        }

        try
        {
            if (viewerConfigDir.Length > 0)
                BkRemoteConfig.ApplyViewerConfig(viewerConfigDir, server, null, key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            AppLog.Warn("Remote: could not write the BkRemote viewer configuration.", ex);
        }

        string message = reply.Reassigned
            ? Loc.F("This PC was rebound to your ERP account as remote host {0}.", reply.Name)
            : Loc.F("This PC was rebound as remote host {0} and its remote password was reset.", reply.Name);

        return new RemoteProvisionResult(
            RemoteProvisionStatus.Registered,
            message,
            reply.HostId,
            reply.Name,
            rustDeskId,
            reply.OwnerUsername,
            reply.IsAdmin,
            reply.RemoteEnabled,
            reply.CanControl,
            reply.Created,
            reply.Reassigned,
            server,
            key);
    }

    internal static async Task<RemoteProvisionResult> RepairConfigAsync(
        RemoteHostClient host, ErpRemoteClient erp, string viewerConfigDir, CancellationToken ct = default)
    {
        var local = await PrepareLocalHostAsync(host, erp,
            Loc.T("The remote host service is starting. Try again in a moment."), ct).ConfigureAwait(false);
        if (local.Error is not null) return local.Error;
        var status = local.Status!;
        string rustDeskId = local.RustDeskId;

        RemoteHostsReply hostsReply;
        try
        {
            hostsReply = await erp.GetHostsAsync(ct).ConfigureAwait(false);
        }
        catch (RemoteApiException ex)
        {
            if (ex.Code is "not_signed_in" or "unauthorized")
                return new RemoteProvisionResult(RemoteProvisionStatus.NotSignedIn, SignInMessage,
                    RustDeskId: rustDeskId, Server: status.Server);
            AppLog.Warn("Remote: could not load hosts to repair the remote configuration: " + ex.Message);
            return new RemoteProvisionResult(RemoteProvisionStatus.Failed, ex.Message,
                RustDeskId: rustDeskId, Server: status.Server);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            AppLog.Warn("Remote: could not reach the ERP server to repair the remote configuration.", ex);
            return new RemoteProvisionResult(RemoteProvisionStatus.Failed, NetworkMessage,
                RustDeskId: rustDeskId, Server: status.Server);
        }

        string server = RemoteSecrets.IsValidServer(hostsReply.Server) ? hostsReply.Server.Trim()
            : RemoteSecrets.IsValidServer(status.Server) ? status.Server.Trim()
            : "";
        string key = RemoteSecrets.IsValidKey(hostsReply.ServerKey) ? hostsReply.ServerKey.Trim()
            : local.BootstrapKey;
        if (server.Length == 0 || key.Length == 0)
            return new RemoteProvisionResult(RemoteProvisionStatus.Failed,
                Loc.T("The ERP server did not return remote server settings."),
                RustDeskId: rustDeskId, Server: server);

        RemoteHostRowDto? hostRow = null;
        RemoteHostRowDto? otherRow = null;
        foreach (var item in hostsReply.Hosts)
        {
            if (!string.Equals((item.RustDeskId ?? "").Trim(), rustDeskId, StringComparison.Ordinal)) continue;
            if (item.IsOwn)
            {
                hostRow = item;
                break;
            }
            otherRow ??= item;
        }
        if (hostRow == null)
        {
            return otherRow != null
                ? new RemoteProvisionResult(RemoteProvisionStatus.Failed,
                    Loc.T("This PC is bound to another ERP account. Rebind this PC first."),
                    RustDeskId: rustDeskId, Server: server, ServerKey: key)
                : new RemoteProvisionResult(RemoteProvisionStatus.Failed,
                    Loc.T("No remote host record was found for this PC. Re-register this PC first."),
                    RustDeskId: rustDeskId, Server: server, ServerKey: key);
        }
        if (!RemoteSecrets.IsValidPassword(hostRow.Password))
            return new RemoteProvisionResult(RemoteProvisionStatus.Failed,
                Loc.T("The ERP server did not return a valid remote host password."),
                RustDeskId: rustDeskId, Server: server, ServerKey: key);

        string stamp = RemoteSecrets.Stamp(hostRow.Password, server, server, key);
        bool hostConfigured = false;
        if (!status.Configured || !status.ServerRunning
            || !string.Equals(status.ConfigStamp, stamp, StringComparison.Ordinal))
        {
            var configure = await host.ConfigureAsync(hostRow.Password, server, server, key, ct).ConfigureAwait(false);
            if (!configure.Ok)
                return new RemoteProvisionResult(RemoteProvisionStatus.Failed, configure.Message,
                    RustDeskId: rustDeskId, Server: server, ServerKey: key);
            hostConfigured = true;
        }

        bool viewerChanged = false;
        try
        {
            if (viewerConfigDir.Length > 0)
                viewerChanged = BkRemoteConfig.ApplyViewerConfig(viewerConfigDir, server, null, key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            AppLog.Warn("Remote: could not write the BkRemote viewer configuration.", ex);
            return new RemoteProvisionResult(RemoteProvisionStatus.Failed,
                Loc.F("Could not write the BkRemote viewer configuration: {0}", ex.Message),
                RustDeskId: rustDeskId, Server: server, ServerKey: key);
        }

        string message = hostConfigured || viewerChanged
            ? Loc.T("Remote configuration was repaired.")
            : Loc.T("Remote configuration is already up to date.");

        return new RemoteProvisionResult(
            RemoteProvisionStatus.Registered,
            message,
            hostRow.Id,
            hostRow.Name,
            rustDeskId,
            hostRow.OwnerUsername,
            hostsReply.IsAdmin,
            hostRow.RemoteEnabled,
            hostRow.CanControl,
            false,
            false,
            server,
            key);
    }
}
