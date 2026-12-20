using BkCad.App.Erp;
using BkCad.Tunnel;

namespace BkCad.Mail.Tests;

public sealed class WireGuardMonitorTests
{
    private sealed class StubTunnel : IWireGuardTunnelController
    {
        public TunnelStateDto? Status { get; set; } = new()
        {
            Name = "bk12-pc",
            State = TunnelStates.Running,
        };
        public int StatusCalls { get; private set; }

        public Task<TunnelStateDto?> GetStatusAsync(string name, CancellationToken ct = default)
        {
            StatusCalls++;
            return Task.FromResult(Status);
        }

        public Task<WireGuardTunnelApplyResult> ApplyAsync(string name, string config, CancellationToken ct = default) =>
            Task.FromResult(new WireGuardTunnelApplyResult(WireGuardTunnelOutcome.AlreadyConnected, "already.", name));

        public Task<WireGuardTunnelDisconnectResult> DisconnectAllAsync(CancellationToken ct = default) =>
            Task.FromResult(new WireGuardTunnelDisconnectResult(true, false, "none."));
    }

    private static WireGuardProvisionResult Provisioned(
        WireGuardProvisionStatus status = WireGuardProvisionStatus.Unchanged,
        WireGuardTunnelOutcome outcome = WireGuardTunnelOutcome.AlreadyConnected,
        string tunnelName = "bk12-pc",
        string gateway = "10.1.1.1")
    {
        return new(status, "ok", 21, "bk12-pc", "10.1.1.15", "C:\\temp\\bk12-pc.conf",
            new WireGuardTunnelApplyResult(outcome, "tunnel", tunnelName), gateway);
    }

    private static (WireGuardConnectionMonitor Monitor, StubTunnel Tunnel, Func<int> ProvisionCalls)
        Create(TunnelStateDto? status, params bool[] pingResults) =>
        Create(status, failureThreshold: 1, pingResults);

    private static (WireGuardConnectionMonitor Monitor, StubTunnel Tunnel, Func<int> ProvisionCalls)
        Create(TunnelStateDto? status, int failureThreshold, params bool[] pingResults)
    {
        var tunnel = new StubTunnel { Status = status };
        int pingIndex = 0;
        int provisionCalls = 0;
        var monitor = new WireGuardConnectionMonitor(
            tunnel,
            _ =>
            {
                provisionCalls++;
                return Task.FromResult<WireGuardProvisionResult?>(Provisioned());
            },
            (gateway, _) =>
            {
                bool value = pingResults.Length == 0 || pingResults[Math.Min(pingIndex, pingResults.Length - 1)];
                pingIndex++;
                return Task.FromResult(value);
            },
            failureThreshold: failureThreshold);
        return (monitor, tunnel, () => provisionCalls);
    }

    private static async Task<WireGuardProvisionResult?> Tick(WireGuardConnectionMonitor monitor, int seconds) =>
        await monitor.TickAsync(DateTimeOffset.UnixEpoch.AddSeconds(seconds), CancellationToken.None);

    [Fact]
    public async Task HealthyRunningTunnelIsLeftAlone()
    {
        var (monitor, _, provisionCalls) = Create(new TunnelStateDto { Name = "bk12-pc", State = TunnelStates.Running }, true);
        monitor.Observe(Provisioned());

        Assert.Null(await Tick(monitor, 10));
        Assert.Equal(0, provisionCalls());
    }

    [Fact]
    public async Task FailedGatewayPingTriggersProvisioning()
    {
        var (monitor, _, provisionCalls) = Create(new TunnelStateDto { Name = "bk12-pc", State = TunnelStates.Running }, false);
        monitor.Observe(Provisioned());

        WireGuardProvisionResult? repaired = await Tick(monitor, 10);
        Assert.NotNull(repaired);
        Assert.Equal(1, provisionCalls());
    }

    [Fact]
    public async Task FailureThresholdCanRequireMultipleChecks()
    {
        var (monitor, _, provisionCalls) = Create(new TunnelStateDto { Name = "bk12-pc", State = TunnelStates.Running },
            failureThreshold: 2, pingResults: [false]);
        monitor.Observe(Provisioned());

        Assert.Null(await Tick(monitor, 10));
        Assert.Equal(0, provisionCalls());
        Assert.NotNull(await Tick(monitor, 610));
        Assert.Equal(1, provisionCalls());
    }

    [Fact]
    public async Task StoppedTunnelTriggersProvisioningEvenWithoutGateway()
    {
        var (monitor, _, provisionCalls) = Create(new TunnelStateDto { Name = "bk12-pc", State = TunnelStates.Stopped });
        monitor.Observe(Provisioned(gateway: ""));

        Assert.NotNull(await Tick(monitor, 10));
        Assert.Equal(1, provisionCalls());
    }

    [Fact]
    public async Task ManualDisconnectPausesUntilResumed()
    {
        var tunnel = new StubTunnel { Status = new TunnelStateDto { Name = "bk12-pc", State = TunnelStates.Stopped } };
        int provisionCalls = 0;
        var monitor = new WireGuardConnectionMonitor(tunnel, _ =>
        {
            provisionCalls++;
            return Task.FromResult<WireGuardProvisionResult?>(Provisioned());
        });
        monitor.Observe(Provisioned());
        monitor.Pause();

        Assert.Null(await Tick(monitor, 10));
        Assert.Equal(0, provisionCalls);

        monitor.Resume();
        Assert.NotNull(await Tick(monitor, 20));
        Assert.Equal(1, provisionCalls);
    }

    [Fact]
    public async Task RetryDelaySuppressesRepeatedProvisioning()
    {
        var (monitor, _, provisionCalls) = Create(new TunnelStateDto { Name = "bk12-pc", State = TunnelStates.Running }, false);
        monitor.Observe(Provisioned());

        Assert.NotNull(await Tick(monitor, 10));
        Assert.Equal(1, provisionCalls());

        Assert.Null(await Tick(monitor, 20));
        Assert.Equal(1, provisionCalls());

        Assert.NotNull(await Tick(monitor, 40));
        Assert.Equal(2, provisionCalls());
    }

    [Fact]
    public async Task ForeignOrUnavailableServiceIsNotReprovisioned()
    {
        var (foreign, foreignTunnel, foreignProvision) = Create(new TunnelStateDto
        {
            Name = "bk12-pc",
            State = TunnelStates.Running,
            Foreign = true,
        });
        foreign.Observe(Provisioned());
        Assert.Null(await Tick(foreign, 10));
        Assert.Equal(0, foreignProvision());
        Assert.Equal(1, foreignTunnel.StatusCalls);

        // Once disarmed as foreign, a later running status no longer triggers probes.
        foreignTunnel.Status = new TunnelStateDto { Name = "bk12-pc", State = TunnelStates.Stopped };
        Assert.Null(await Tick(foreign, 20));
        Assert.Equal(1, foreignTunnel.StatusCalls);

        var (unavailable, _, unavailableProvision) = Create(null);
        unavailable.Observe(Provisioned());
        Assert.Null(await Tick(unavailable, 10));
        Assert.Equal(0, unavailableProvision());
    }

    [Fact]
    public async Task ExternalOrUnavailableApplyDisarmsMonitor()
    {
        var (monitor, _, provisionCalls) = Create(new TunnelStateDto { Name = "bk12-pc", State = TunnelStates.Stopped });
        monitor.Observe(Provisioned(outcome: WireGuardTunnelOutcome.External));
        Assert.Null(await Tick(monitor, 10));
        Assert.Equal(0, provisionCalls());

        monitor.Observe(Provisioned(outcome: WireGuardTunnelOutcome.Unavailable));
        Assert.Null(await Tick(monitor, 20));
        Assert.Equal(0, provisionCalls());
    }
}
