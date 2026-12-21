// Registers this PC as a remote host under the signed-in ERP account and keeps
// the privileged BKRemoteHost service configured with the account's password,
// rendezvous server and key. The ERP server owns the host list, the permanent
// password and the "hide my hosts" preference; the local store keeps the last
// applied preference so the settings checkbox survives restarts and the
// preference is replayed once if it was changed while signed out.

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
    string OwnerUsername = "", bool HideOwnHosts = false, bool IsAdmin = false, bool RemoteEnabled = false,
    bool CanControl = false, bool Created = false, bool Reassigned = false, string Server = "", string ServerKey = "")
{
    /// <summary>Automatic runs only surface a notice for results that changed the registration.</summary>
    public bool AutoNotify => Status == RemoteProvisionStatus.Registered && (Created || Reassigned);
}

internal sealed record RemoteToggleResult(bool Ok, string Message, bool HideOwnHosts);

internal sealed class RemoteHostProvisioner
{
    private static string SignInMessage =>
        Loc.T("Sign in to ERP with \"Remember me\" to use remote assistance.");

    private static string NetworkMessage =>
        Loc.T("Could not reach the ERP server for remote assistance. Check the network and try again.");

    public static RemoteHostProvisioner Shared { get; } = new(
        RemoteHostClient.Shared,
        ErpRemoteClient.Shared,
        RemoteMachine.Current,
        () => RemotePaths.UserConfigDir(),
        AppStore.LoadRemoteHideOwn,
        hide => AppStore.SaveRemoteHideOwn(hide));

    private readonly RemoteHostClient _host;
    private readonly ErpRemoteClient _erp;
    private readonly Func<RemoteMachineInfo> _machine;
    private readonly Func<string> _viewerConfigDir;
    private readonly Func<bool?> _loadLocalHide;
    private readonly Action<bool> _saveLocalHide;
    private readonly Func<string, CancellationToken, Task<string>> _readRuntimeId;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private volatile RemoteProvisionResult? _lastResult;
    private int _hostId;
    private string _rustDeskId = "";

    internal RemoteHostProvisioner(
        RemoteHostClient host, ErpRemoteClient erp, Func<RemoteMachineInfo> machine, Func<string> viewerConfigDir,
        Func<bool?> loadLocalHide, Action<bool> saveLocalHide,
        Func<string, CancellationToken, Task<string>>? readRuntimeId = null)
    {
        _host = host;
        _erp = erp;
        _machine = machine;
        _viewerConfigDir = viewerConfigDir;
        _loadLocalHide = loadLocalHide;
        _saveLocalHide = saveLocalHide;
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

    /// <summary>
    /// Automatic runs skip when another run is in flight; manual runs wait for
    /// it so the user always gets the result of their own click.
    /// </summary>
    public async Task<RemoteProvisionResult?> TryProvisionAsync(bool manual, CancellationToken ct = default)
    {
        if (!_gate.Wait(0))
        {
            if (!manual) return null;
            await _gate.WaitAsync(ct).ConfigureAwait(false);
        }
        try
        {
            var result = await ProvisionAsync(
                _machine(), _host, _erp, _viewerConfigDir(), _loadLocalHide, _saveLocalHide, ct).ConfigureAwait(false);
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

    public async Task<RemoteToggleResult> SetHideOwnAsync(bool hide, bool manual, CancellationToken ct = default)
    {
        if (!_gate.Wait(0))
        {
            if (!manual)
            {
                var current = _lastResult?.HideOwnHosts ?? _loadLocalHide() ?? false;
                return new RemoteToggleResult(false, "", current);
            }
            await _gate.WaitAsync(ct).ConfigureAwait(false);
        }
        try
        {
            var reply = await _erp.UpdatePreferencesAsync(hide, ct).ConfigureAwait(false);
            _saveLocalHide(reply.HideOwnHosts);
            if (_lastResult is { } last)
                _lastResult = last with { HideOwnHosts = reply.HideOwnHosts };
            string message = reply.HideOwnHosts
                ? Loc.T("Your hosts are now hidden from other ERP users.")
                : Loc.T("Your hosts are now visible to other ERP users.");
            return new RemoteToggleResult(true, message, reply.HideOwnHosts);
        }
        catch (RemoteApiException ex)
        {
            AppLog.Warn("Remote: could not update the hide-own preference: " + ex.Message);
            return new RemoteToggleResult(false, ex.Message, _lastResult?.HideOwnHosts ?? _loadLocalHide() ?? false);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            AppLog.Warn("Remote: could not reach the ERP server to update the hide-own preference.", ex);
            return new RemoteToggleResult(false, NetworkMessage, _lastResult?.HideOwnHosts ?? _loadLocalHide() ?? false);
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

    internal static async Task<RemoteProvisionResult> ProvisionAsync(
        RemoteMachineInfo machine, RemoteHostClient host, ErpRemoteClient erp, string viewerConfigDir,
        Func<bool?> loadLocalHide, Action<bool> saveLocalHide, CancellationToken ct = default)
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
            return new RemoteProvisionResult(RemoteProvisionStatus.Unavailable, statusReply.Message);
        var status = statusReply.Status;
        if (status == null)
            return new RemoteProvisionResult(RemoteProvisionStatus.Unavailable,
                Loc.T("The remote host service is not available. Install or repair the remote component."));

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
        if (!RemoteSessionHost.IsRustDeskId(rustDeskId))
            return new RemoteProvisionResult(RemoteProvisionStatus.NotReady,
                Loc.T("The remote host service is starting. Register this PC again in a moment."),
                RustDeskId: rustDeskId, Server: status.Server);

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
            : RemoteSecrets.IsValidServer(status.Server) ? status.Server!.Trim()
            : RemoteDefaults.ServerHost;
        string key = RemoteSecrets.IsValidKey(reply.ServerKey) ? reply.ServerKey.Trim() : RemoteDefaults.ServerKey;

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

        bool hideOwn = reply.HideOwnHosts;
        try
        {
            bool? local = loadLocalHide();
            if (local != null && local.Value != hideOwn)
            {
                var pref = await erp.UpdatePreferencesAsync(local.Value, ct).ConfigureAwait(false);
                hideOwn = pref.HideOwnHosts;
            }
            if (local == null || local.Value != hideOwn) saveLocalHide(hideOwn);
        }
        catch (RemoteApiException ex)
        {
            AppLog.Warn("Remote: could not replay the hide-own preference: " + ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            AppLog.Warn("Remote: could not reach the ERP server to replay the hide-own preference.", ex);
        }

        string message = reply.Created
            ? Loc.F("This PC was registered as remote host {0}.", reply.Name)
            : reply.Reassigned
                ? Loc.F("This PC was linked to your ERP account as remote host {0}.", reply.Name)
                : Loc.F("This PC is registered as remote host {0}.", reply.Name);

        return new RemoteProvisionResult(
            RemoteProvisionStatus.Registered,
            message,
            reply.HostId,
            reply.Name,
            rustDeskId,
            reply.OwnerUsername,
            hideOwn,
            reply.IsAdmin,
            reply.RemoteEnabled,
            reply.CanControl,
            reply.Created,
            reply.Reassigned,
            server,
            key);
    }
}
