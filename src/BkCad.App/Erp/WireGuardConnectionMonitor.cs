// Watches the ERP-provisioned tunnel while the ERP session is active.
// WireGuard does not report a lost peer as a stopped service: a regenerated key
// stops handshakes, and a changed server-side AllowedIP keeps the handshake
// alive while data packets are dropped. The monitor therefore combines the
// tunnel service state with an ICMP probe of the in-tunnel gateway every ten
// minutes and re-provisions (which rewrites the config and restarts the tunnel)
// when a probe finds the tunnel unreachable. A manual disconnect pauses the
// monitor until the next manual fetch/reconnect.

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.Tunnel;

namespace BkCad.App.Erp;

internal sealed class WireGuardConnectionMonitor
{
    public static readonly TimeSpan DefaultProbeInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(30);

    private readonly IWireGuardTunnelController _tunnel;
    private readonly Func<CancellationToken, Task<WireGuardProvisionResult?>> _provision;
    private readonly Func<string, CancellationToken, Task<bool>> _ping;
    private readonly TimeSpan _retryDelay;
    private readonly int _failureThreshold;
    private readonly object _stateLock = new();

    private string _tunnelName = "";
    private string _gateway = "";
    private int _failures;
    private DateTimeOffset _nextAttempt = DateTimeOffset.MinValue;
    private bool _paused;
    private long _generation;

    internal WireGuardConnectionMonitor(
        IWireGuardTunnelController tunnel,
        Func<CancellationToken, Task<WireGuardProvisionResult?>> provision,
        Func<string, CancellationToken, Task<bool>>? ping = null,
        TimeSpan? retryDelay = null,
        int failureThreshold = 1)
    {
        _tunnel = tunnel;
        _provision = provision;
        _ping = ping ?? PingGatewayAsync;
        _retryDelay = retryDelay ?? DefaultRetryDelay;
        _failureThreshold = Math.Max(1, failureThreshold);
    }

    /// <summary>Updates the monitored managed tunnel from a provisioning result.</summary>
    public void Observe(WireGuardProvisionResult result)
    {
        lock (_stateLock)
        {
            if (result.Tunnel is { Outcome: WireGuardTunnelOutcome.Connected or WireGuardTunnelOutcome.AlreadyConnected } connected
                && connected.Name.Length > 0)
            {
                _tunnelName = connected.Name;
                if (!string.IsNullOrWhiteSpace(result.Gateway)) _gateway = result.Gateway.Trim();
                _failures = 0;
                _generation++;
            }
            else if (result.Tunnel is { Outcome: WireGuardTunnelOutcome.External or WireGuardTunnelOutcome.Unavailable }
                     || result.Status is WireGuardProvisionStatus.Adopted or WireGuardProvisionStatus.ManagedExternally)
            {
                _tunnelName = "";
                _gateway = "";
                _failures = 0;
                _generation++;
            }
        }
    }

    /// <summary>Stops auto-repair after the user explicitly disconnects the tunnel.</summary>
    public void Pause()
    {
        lock (_stateLock)
        {
            _paused = true;
            _failures = 0;
            _nextAttempt = DateTimeOffset.MinValue;
            _generation++;
        }
    }

    /// <summary>Re-enables auto-repair after a manual fetch or reconnect.</summary>
    public void Resume()
    {
        lock (_stateLock)
        {
            _paused = false;
            _failures = 0;
            _nextAttempt = DateTimeOffset.MinValue;
            _generation++;
        }
    }

    /// <summary>One probe tick; returns the provisioning result when a repair was attempted.</summary>
    public async Task<WireGuardProvisionResult?> TickAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        string tunnelName;
        string gateway;
        long generation;
        lock (_stateLock)
        {
            if (_paused || _tunnelName.Length == 0) return null;
            tunnelName = _tunnelName;
            gateway = _gateway;
            generation = _generation;
        }

        TunnelStateDto? status;
        try
        {
            status = await _tunnel.GetStatusAsync(tunnelName, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Warn("WireGuard: could not read the tunnel status.", ex);
            return null;
        }
        if (status is null) return null;

        lock (_stateLock)
        {
            if (_generation != generation || _tunnelName != tunnelName || _paused) return null;
        }
        if (status.Foreign)
        {
            lock (_stateLock)
            {
                if (_generation == generation)
                {
                    _tunnelName = "";
                    _gateway = "";
                    _failures = 0;
                }
            }
            return null;
        }

        bool down;
        if (status.State != TunnelStates.Running)
        {
            down = true;
        }
        else if (gateway.Length > 0)
        {
            bool reachable = await SafePingAsync(gateway, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            if (reachable)
            {
                lock (_stateLock)
                {
                    if (_generation == generation) _failures = 0;
                }
                return null;
            }

            bool enough;
            lock (_stateLock)
            {
                if (_generation != generation || _tunnelName != tunnelName || _paused) return null;
                _failures++;
                enough = _failures >= _failureThreshold;
            }
            if (!enough) return null;
            down = true;
        }
        else
        {
            return null;
        }

        lock (_stateLock)
        {
            if (_generation != generation || _tunnelName != tunnelName || _paused) return null;
            if (now < _nextAttempt) return null;
            _nextAttempt = now + _retryDelay;
            _failures = 0;
        }

        WireGuardProvisionResult? result;
        try
        {
            result = await _provision(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Warn("WireGuard: automatic re-provisioning failed.", ex);
            return null;
        }
        if (result is not null) Observe(result);
        return result;
    }

    private async Task<bool> SafePingAsync(string gateway, CancellationToken ct)
    {
        try
        {
            return await _ping(gateway, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is PingException or InvalidOperationException or ArgumentException or SocketException or NotSupportedException or IOException)
        {
            return false;
        }
    }

    private static async Task<bool> PingGatewayAsync(string gateway, CancellationToken ct)
    {
        if (!IPAddress.TryParse(gateway, out IPAddress? address)) return false;
        using var ping = new Ping();
        PingReply reply = await ping.SendPingAsync(address, (int)PingTimeout.TotalMilliseconds)
            .WaitAsync(ct).ConfigureAwait(false);
        return reply.Status == IPStatus.Success;
    }
}
