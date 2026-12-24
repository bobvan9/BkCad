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

internal enum RemoteHeartbeatOutcome
{
    Online,
    TransientFailure,
    RegistrationLost,
}

internal sealed record RemoteProvisionResult(
    RemoteProvisionStatus Status, string Message, int HostId = 0, string HostName = "", string RustDeskId = "",
    string OwnerUsername = "", bool IsAdmin = false, bool RemoteEnabled = false,
    bool CanControl = false, bool Created = false, bool Reassigned = false, string Server = "", string ServerKey = "",
    bool Rejected = false)
{
    /// <summary>Automatic runs surface notices for changed registrations and explicit server rejections.</summary>
    public bool AutoNotify =>
        Status == RemoteProvisionStatus.Registered && (Created || Reassigned) ||
        Status == RemoteProvisionStatus.Failed && Rejected;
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
                await LinkBackgroundServiceAsync(result, ct).ConfigureAwait(false);
            }
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Automatic flow: repairs the local config when this PC is already visible
    /// in the ERP host list, and only registers when the host record is missing.
    /// </summary>
    public async Task<RemoteProvisionResult?> TryEnsureRegisteredAsync(CancellationToken ct = default)
    {
        if (!await EnterGateAsync(manual: false, ct).ConfigureAwait(false)) return null;
        try
        {
            var result = await EnsureRegisteredAsync(
                _machine(), _host, _erp, _viewerConfigDir(), ct).ConfigureAwait(false);
            _lastResult = result;
            if (result.Status == RemoteProvisionStatus.Registered)
            {
                Volatile.Write(ref _hostId, result.HostId);
                Volatile.Write(ref _rustDeskId, result.RustDeskId);
                await LinkBackgroundServiceAsync(result, ct).ConfigureAwait(false);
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
                await LinkBackgroundServiceAsync(result, ct).ConfigureAwait(false);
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
                await LinkBackgroundServiceAsync(result, ct).ConfigureAwait(false);
            }
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task LinkBackgroundServiceAsync(RemoteProvisionResult result, CancellationToken ct)
    {
        if (result.HostId <= 0) return;
        try
        {
            var reply = await _host.LinkHostAsync(result.HostId, _erp.BaseUrl, ct).ConfigureAwait(false);
            if (!reply.Ok)
                AppLog.Warn($"Remote: background service link for host {result.HostId} was not accepted: {reply.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            AppLog.Warn($"Remote: could not link the background service to host {result.HostId}.", ex);
        }
    }

    /// <summary>Keeps the host online in the ERP host list.</summary>
    public async Task<RemoteHeartbeatOutcome> HeartbeatAsync(CancellationToken ct = default)
    {
        int hostId = HostId;
        string rustDeskId = RustDeskId;
        if (hostId <= 0 || rustDeskId.Length == 0)
        {
            _lastResult = null;
            Volatile.Write(ref _hostId, 0);
            return RemoteHeartbeatOutcome.RegistrationLost;
        }
        try
        {
            await _erp.HeartbeatAsync(hostId, rustDeskId, ct).ConfigureAwait(false);
            return RemoteHeartbeatOutcome.Online;
        }
        catch (RemoteApiException ex)
        {
            AppLog.Warn($"Remote: heartbeat for host {hostId} failed: {ex.Message}");
            if (ex.Code is "not_signed_in" or "unauthorized") return RemoteHeartbeatOutcome.TransientFailure;
            if (ex.Code is "erp_400" or "erp_404")
            {
                // The server no longer accepts this host record (missing/not owned); register again.
                _lastResult = null;
                Volatile.Write(ref _hostId, 0);
                return RemoteHeartbeatOutcome.RegistrationLost;
            }
            return RemoteHeartbeatOutcome.TransientFailure;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            AppLog.Warn($"Remote: heartbeat for host {hostId} failed.", ex);
            return RemoteHeartbeatOutcome.TransientFailure;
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
                        RustDeskId: rustDeskId, Server: status.Server, Rejected: true));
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
        return await RegisterLocalHostAsync(machine, local, host, erp, viewerConfigDir, ct).ConfigureAwait(false);
    }

    private static async Task<RemoteProvisionResult> RegisterLocalHostAsync(
        RemoteMachineInfo machine, LocalHostPreparation local, RemoteHostClient host, ErpRemoteClient erp,
        string viewerConfigDir, CancellationToken ct)
    {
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
                RustDeskId: rustDeskId, Server: status.Server, Rejected: true);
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

    internal static async Task<RemoteProvisionResult> EnsureRegisteredAsync(
        RemoteMachineInfo machine, RemoteHostClient host, ErpRemoteClient erp, string viewerConfigDir,
        CancellationToken ct = default)
    {
        var local = await PrepareLocalHostAsync(host, erp,
            Loc.T("The remote host service is starting. Register this PC again in a moment."), ct).ConfigureAwait(false);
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
            AppLog.Warn("Remote: could not load hosts to check this PC's registration: " + ex.Message);
            return new RemoteProvisionResult(RemoteProvisionStatus.Failed, ex.Message,
                RustDeskId: rustDeskId, Server: status.Server, Rejected: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            AppLog.Warn("Remote: could not reach the ERP server to check this PC's registration.", ex);
            return new RemoteProvisionResult(RemoteProvisionStatus.Failed, NetworkMessage,
                RustDeskId: rustDeskId, Server: status.Server);
        }

        var (hostRow, _) = FindHostRows(hostsReply, rustDeskId);
        if (hostRow is null)
            return await RegisterLocalHostAsync(machine, local, host, erp, viewerConfigDir, ct).ConfigureAwait(false);

        var (server, key) = ResolveHostServer(local, hostsReply);
        if (server.Length == 0 || key.Length == 0)
            return new RemoteProvisionResult(RemoteProvisionStatus.Failed,
                Loc.T("The ERP server did not return remote server settings."),
                RustDeskId: rustDeskId, Server: server);
        return await RepairHostConfigAsync(local, hostRow, hostsReply, server, key, host,
            viewerConfigDir, ct).ConfigureAwait(false);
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

        var (server, key) = ResolveHostServer(local, hostsReply);
        if (server.Length == 0 || key.Length == 0)
            return new RemoteProvisionResult(RemoteProvisionStatus.Failed,
                Loc.T("The ERP server did not return remote server settings."),
                RustDeskId: rustDeskId, Server: server);

        var (hostRow, otherRow) = FindHostRows(hostsReply, rustDeskId);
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
        return await RepairHostConfigAsync(local, hostRow, hostsReply, server, key, host,
            viewerConfigDir, ct).ConfigureAwait(false);
    }

    private static (RemoteHostRowDto? Own, RemoteHostRowDto? Other) FindHostRows(
        RemoteHostsReply hostsReply, string rustDeskId)
    {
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
        return (hostRow, otherRow);
    }

    private static (string Server, string Key) ResolveHostServer(
        LocalHostPreparation local, RemoteHostsReply hostsReply)
    {
        var status = local.Status!;
        string server = RemoteSecrets.IsValidServer(hostsReply.Server) ? hostsReply.Server.Trim()
            : RemoteSecrets.IsValidServer(status.Server) ? status.Server.Trim()
            : "";
        string key = RemoteSecrets.IsValidKey(hostsReply.ServerKey) ? hostsReply.ServerKey.Trim()
            : local.BootstrapKey;
        return (server, key);
    }

    private static async Task<RemoteProvisionResult> RepairHostConfigAsync(
        LocalHostPreparation local, RemoteHostRowDto hostRow, RemoteHostsReply hostsReply,
        string server, string key, RemoteHostClient host, string viewerConfigDir, CancellationToken ct)
    {
        var status = local.Status!;
        string rustDeskId = local.RustDeskId;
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

internal sealed class RemoteAutoNoticeTracker
{
    private readonly object _gate = new();
    private string _lastMessage = "";

    public void Reset()
    {
        lock (_gate) _lastMessage = "";
    }

    public bool ShouldNotify(RemoteProvisionResult? result)
    {
        if (result is not { AutoNotify: true } || result.Message.Length == 0) return false;
        lock (_gate)
        {
            if (string.Equals(_lastMessage, result.Message, StringComparison.Ordinal)) return false;
            _lastMessage = result.Message;
            return true;
        }
    }
}
