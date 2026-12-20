// Client side of the BkCad tunnel manager pipe: applies the ERP provisioned
// WireGuard configuration to the built-in engine (BkCad.TunnelHost.exe, run as
// the BkCadTunnelManager service) and disconnects its tunnels from the Tools
// menu. Errors are mapped to localized outcome records for the UI.

using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.Tunnel;

namespace BkCad.App.Erp;

internal sealed class WireGuardTunnelClient
{
    public static WireGuardTunnelClient Shared { get; } = new();

    private readonly string _pipeName;
    private readonly TimeSpan _connectTimeout;
    private readonly TimeSpan _quickTimeout;
    private readonly TimeSpan _applyTimeout;

    internal WireGuardTunnelClient(
        string pipeName = TunnelProtocol.PipeName,
        TimeSpan? connectTimeout = null, TimeSpan? quickTimeout = null, TimeSpan? applyTimeout = null)
    {
        _pipeName = pipeName;
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(3);
        _quickTimeout = quickTimeout ?? TimeSpan.FromSeconds(5);
        _applyTimeout = applyTimeout ?? TimeSpan.FromSeconds(45);
    }

    public async Task<TunnelResponse> SendAsync(TunnelRequest request, CancellationToken ct = default)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connectCts.CancelAfter(_connectTimeout);
                await pipe.ConnectAsync(connectCts.Token).ConfigureAwait(false);
            }
            bool slow = request.Command is TunnelCommands.Apply or TunnelCommands.Start
                or TunnelCommands.Stop or TunnelCommands.Remove or TunnelCommands.Reconcile;
            using var commandCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            commandCts.CancelAfter(slow ? _applyTimeout : _quickTimeout);
            byte[] payload = Encoding.UTF8.GetBytes(TunnelProtocol.Serialize(request) + "\n");
            await pipe.WriteAsync(payload, commandCts.Token).ConfigureAwait(false);
            await pipe.FlushAsync(commandCts.Token).ConfigureAwait(false);
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
            string? line = await reader.ReadLineAsync(commandCts.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line))
                return Unavailable("The BkCad tunnel service returned an empty response.");
            try
            {
                TunnelResponse? response = TunnelProtocol.Deserialize<TunnelResponse>(line);
                return response ?? Unavailable("The BkCad tunnel service returned an invalid response.");
            }
            catch (JsonException)
            {
                return Unavailable("The BkCad tunnel service returned an invalid response.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or IOException or UnauthorizedAccessException)
        {
            return Unavailable(ex.Message);
        }
    }

    private static TunnelResponse Unavailable(string detail) => new()
    {
        Ok = false,
        Code = TunnelErrorCodes.Unavailable,
        Error = detail,
    };
}

internal enum WireGuardTunnelOutcome
{
    Connected,
    AlreadyConnected,
    External,
    Unavailable,
    Failed,
}

internal sealed record WireGuardTunnelApplyResult(WireGuardTunnelOutcome Outcome, string Message, string Name = "");

internal sealed record WireGuardTunnelDisconnectResult(bool Ok, bool Changed, string Message);

internal interface IWireGuardTunnelController
{
    Task<WireGuardTunnelApplyResult> ApplyAsync(string name, string config, CancellationToken ct = default);
    Task<WireGuardTunnelDisconnectResult> DisconnectAllAsync(CancellationToken ct = default);
    //Null when the tunnel manager is unavailable (service not installed/not reachable).
    Task<TunnelStateDto?> GetStatusAsync(string name, CancellationToken ct = default);
}

internal sealed class WireGuardTunnelController : IWireGuardTunnelController
{
    public static WireGuardTunnelController Shared { get; } = new(WireGuardTunnelClient.Shared);

    private readonly WireGuardTunnelClient _client;

    internal WireGuardTunnelController(WireGuardTunnelClient client)
    {
        _client = client;
    }

    public async Task<WireGuardTunnelApplyResult> ApplyAsync(string name, string config, CancellationToken ct = default)
    {
        TunnelResponse response = await _client.SendAsync(new TunnelRequest
        {
            Command = TunnelCommands.Apply,
            Name = name,
            Config = config,
        }, ct).ConfigureAwait(false);
        return Interpret(response, name);
    }

    public async Task<TunnelStateDto?> GetStatusAsync(string name, CancellationToken ct = default)
    {
        if (!TunnelName.IsValid(name)) return null;
        TunnelResponse response = await _client.SendAsync(new TunnelRequest
        {
            Command = TunnelCommands.Status,
            Name = name,
        }, ct).ConfigureAwait(false);
        return response.Ok ? response.Tunnel : null;
    }

    public async Task<WireGuardTunnelDisconnectResult> DisconnectAllAsync(CancellationToken ct = default)
    {
        TunnelResponse status = await _client.SendAsync(
            new TunnelRequest { Command = TunnelCommands.Status }, ct).ConfigureAwait(false);
        if (!status.Ok) return new(false, false, DescribeDisconnectError(status));

        var active = (status.Tunnels ?? new List<TunnelStateDto>())
            .Where(t => !t.Foreign && t.State is TunnelStates.Running or TunnelStates.StartPending
                or TunnelStates.StopPending or TunnelStates.Paused)
            .ToList();
        if (active.Count == 0)
            return new(true, false, Loc.T("No BkCad WireGuard tunnel is running."));

        int stopped = 0;
        string? error = null;
        foreach (TunnelStateDto tunnel in active)
        {
            TunnelResponse response = await _client.SendAsync(
                new TunnelRequest { Command = TunnelCommands.Stop, Name = tunnel.Name }, ct).ConfigureAwait(false);
            if (!response.Ok)
            {
                error = DescribeDisconnectError(response);
                continue;
            }
            if (response.Tunnel?.Foreign == true)
            {
                error ??= Loc.F("The WireGuard tunnel {0} is managed outside BkCad.", tunnel.Name);
                continue;
            }
            stopped++;
        }
        if (stopped == 0 && error != null) return new(false, false, error!);
        string message = Loc.F("Disconnected {0} BkCad WireGuard tunnel(s).", stopped);
        if (error != null) message += " " + error;
        return new(stopped > 0, stopped > 0, message);
    }

    private static WireGuardTunnelApplyResult Interpret(TunnelResponse response, string name)
    {
        if (response.Ok)
        {
            if (response.Tunnel?.Foreign == true)
                return new(WireGuardTunnelOutcome.External,
                    Loc.F("The existing WireGuard tunnel {0} on this PC already provides the connection; BkCad did not create a second tunnel.", name),
                    name);
            if (response.Started)
                return new(WireGuardTunnelOutcome.Connected,
                    Loc.F("BkCad built-in WireGuard tunnel {0} is connected.", name), name);
            return new(WireGuardTunnelOutcome.AlreadyConnected,
                Loc.F("BkCad built-in WireGuard tunnel {0} is already running.", name), name);
        }
        if (string.Equals(response.Code, TunnelErrorCodes.Unavailable, StringComparison.Ordinal))
            return new(WireGuardTunnelOutcome.Unavailable, UnavailableMessage(), name);
        return new(WireGuardTunnelOutcome.Failed,
            Loc.F("Could not connect the BkCad WireGuard tunnel: {0}", response.Error ?? response.Code ?? "unknown error"), name);
    }

    private static string DescribeDisconnectError(TunnelResponse response)
    {
        if (string.Equals(response.Code, TunnelErrorCodes.Unavailable, StringComparison.Ordinal))
            return UnavailableMessage();
        return Loc.F("Could not disconnect the BkCad WireGuard tunnel: {0}", response.Error ?? response.Code ?? "unknown error");
    }

    private static string UnavailableMessage() =>
        Loc.T("The BkCad tunnel service is not available. Run the BkCad installer and select the built-in WireGuard tunnel engine (use Change for an existing installation, or reinstall BkCad).");
}

internal static class WireGuardSavedConfig
{
    /// <summary>The newest locally saved ERP WireGuard configuration whose file name is a valid tunnel name.</summary>
    public static (string Name, string Config)? Latest(string? dataDir = null)
    {
        try
        {
            string dir = Path.Combine(dataDir ?? AppStore.Dir, WireGuardProvisioner.FolderName);
            if (!Directory.Exists(dir)) return null;
            foreach (FileInfo file in new DirectoryInfo(dir).EnumerateFiles("*.conf").OrderByDescending(f => f.LastWriteTimeUtc))
            {
                string name = Path.GetFileNameWithoutExtension(file.Name);
                if (!TunnelName.IsValid(name)) continue;
                return (name, File.ReadAllText(file.FullName, Encoding.UTF8));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }
}
