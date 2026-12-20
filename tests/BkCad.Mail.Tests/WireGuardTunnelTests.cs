using System.Runtime.InteropServices;
using BkCad.App.Erp;
using BkCad.Tunnel;
using BkCad.TunnelHost;

namespace BkCad.Mail.Tests;

public sealed class WireGuardTunnelTests
{
    private const string SampleConfig =
        "[Interface]\n" +
        "PrivateKey = YWJjZGVmZ2hpamtsbW5vcHFyc3R1dnd4eXoxMjM0NTY=\n" +
        "Address = 10.1.1.15/24\n" +
        "DNS = 223.5.5.5, 119.29.29.29\n" +
        "\n" +
        "[Peer]\n" +
        "PublicKey = C6Yr4VTdRxwNichnyMcOjpp+uV63vEWJQaF4yCIwbWQ=\n" +
        "PresharedKey = cHJlc2hhcmVka2V5cHJlc2hhcmVka2V5MTIzNDU2Nw=\n" +
        "Endpoint = 203.0.113.10:39691\n" +
        "AllowedIPs = 10.1.1.0/24\n";

    private const string HostExe = @"C:\Program Files\BkCad\BkCad.TunnelHost.exe";

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "bkcad_tunnel_tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteTempDir(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class FakeScm : IScm
    {
        public sealed class Entry
        {
            public ServiceSpec Spec = null!;
            public string State = TunnelStates.Stopped;
            public bool Deleted;
            public int Starts;
            public int Stops;
            public int Deletes;
        }

        public Dictionary<string, Entry> Services { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool FailNextStart { get; set; }
        public string FailStartMessage { get; set; } = "start failed";

        public Entry Seed(string name, string imagePath, string state = TunnelStates.Running)
        {
            var entry = new Entry
            {
                Spec = new ServiceSpec(name, name, "", imagePath, ServiceStates.AutoStart, Array.Empty<string>()),
                State = state,
            };
            Services[name] = entry;
            return entry;
        }

        public ServiceRecord? Query(string name) =>
            Services.TryGetValue(name, out Entry? entry) && !entry.Deleted
                ? new ServiceRecord(name, entry.Spec.ImagePath, entry.State, entry.State == TunnelStates.Running ? 4321 : 0, 0, 0)
                : null;

        public void Create(ServiceSpec spec)
        {
            if (Services.TryGetValue(spec.Name, out Entry? existing) && !existing.Deleted)
                throw new ScmException($"Service {spec.Name} already exists.", 1073);
            Services[spec.Name] = new Entry { Spec = spec };
        }

        public void Delete(string name)
        {
            if (Services.TryGetValue(name, out Entry? entry) && !entry.Deleted)
            {
                entry.Deleted = true;
                entry.Deletes++;
            }
        }

        public void Start(string name, TimeSpan timeout)
        {
            Entry entry = Services[name];
            if (entry.State == TunnelStates.Running) return;
            entry.Starts++;
            if (FailNextStart)
            {
                FailNextStart = false;
                entry.State = TunnelStates.Stopped;
                throw new ScmException(FailStartMessage);
            }
            entry.State = TunnelStates.Running;
        }

        public void Stop(string name, TimeSpan timeout)
        {
            Entry entry = Services[name];
            if (entry.State != TunnelStates.Stopped) entry.Stops++;
            entry.State = TunnelStates.Stopped;
        }

        public void Dispose()
        {
        }
    }

    private static TunnelManager NewManager(FakeScm scm, TunnelPaths paths, List<string>? logs = null) =>
        new(scm, paths, HostExe, m => logs?.Add(m),
            _ => new TunnelStats(100, 200, 1_700_000_000), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));

    [Fact]
    public void TunnelNameFollowsWireGuardRules()
    {
        Assert.True(TunnelName.IsValid("hanxi.bk12-pc"));
        Assert.True(TunnelName.IsValid("a"));
        Assert.True(TunnelName.IsValid(new string('a', TunnelName.MaxLength)));
        Assert.True(TunnelName.IsValid("a_b=c+d-e.f"));
        Assert.False(TunnelName.IsValid(null));
        Assert.False(TunnelName.IsValid(""));
        Assert.False(TunnelName.IsValid(new string('a', TunnelName.MaxLength + 1)));
        Assert.False(TunnelName.IsValid(".abc"));
        Assert.False(TunnelName.IsValid("abc."));
        Assert.False(TunnelName.IsValid("a b"));
        Assert.False(TunnelName.IsValid("a/b"));
        Assert.False(TunnelName.IsValid("a$b"));
        Assert.False(TunnelName.IsValid("CON"));
        Assert.False(TunnelName.IsValid("con.foo"));
        Assert.False(TunnelName.IsValid("COM1"));
        Assert.False(TunnelName.IsValid("lpt9.pc"));

        Assert.Equal("hanxi.bk12-pc", TunnelName.FromDevice(" hanxi.bk12-pc ", 3));
        Assert.Equal("bk-12-01", TunnelName.FromDevice("bk/12:01", 7));
        Assert.Equal("peer-7", TunnelName.FromDevice("", 7));
        Assert.Equal("peer-7", TunnelName.FromDevice("  .  ", 7));
        Assert.Equal("peer-7", TunnelName.FromDevice("CON", 7));
        Assert.Equal(32, TunnelName.FromDevice(new string('x', 120), 7).Length);
        Assert.Equal("a", TunnelName.FromDevice("a. ", 7));
    }

    [Fact]
    public void ConfigPolicyAcceptsWireGuardFilesAndRejectsScripts()
    {
        Assert.True(TunnelConfigPolicy.IsAcceptable(SampleConfig, out _));
        Assert.True(TunnelConfigPolicy.IsAcceptable(SampleConfig.Replace("\n", "\r\n"), out _));
        Assert.True(TunnelConfigPolicy.IsAcceptable("# comment\n" + SampleConfig, out _));

        Assert.False(TunnelConfigPolicy.IsAcceptable("", out string empty));
        Assert.Equal("empty", empty);
        Assert.False(TunnelConfigPolicy.IsAcceptable(null, out _));
        Assert.False(TunnelConfigPolicy.IsAcceptable("[Interface]\nAddress = 10.1.1.2/24\n", out string missingPeer));
        Assert.Equal("missing_section", missingPeer);
        Assert.False(TunnelConfigPolicy.IsAcceptable("[Peer]\nPublicKey = abc\n", out string missingInterface));
        Assert.Equal("missing_section", missingInterface);
        Assert.False(TunnelConfigPolicy.IsAcceptable("[Interface]\nPostUp = calc.exe\n[Peer]\nPublicKey = abc\n", out string script));
        Assert.Equal("script_not_allowed", script);
        Assert.False(TunnelConfigPolicy.IsAcceptable("[Interface]\npreup = calc.exe\n[Peer]\nPublicKey = abc\n", out _));
        Assert.False(TunnelConfigPolicy.IsAcceptable("[Interface]\nPostDown = calc.exe\n[Peer]\nPublicKey = abc\n", out _));
        Assert.False(TunnelConfigPolicy.IsAcceptable("[Interface]\nAddress = 10.1.1.2/24\n[Peer]\nPublicKey = abc\n[Unknown]\nX = 1\n", out string section));
        Assert.Equal("unknown_section", section);
        Assert.False(TunnelConfigPolicy.IsAcceptable("Address = 10.1.1.2/24\n[Peer]\nPublicKey = abc\n", out string outside));
        Assert.Equal("outside_section", outside);
        Assert.False(TunnelConfigPolicy.IsAcceptable("[Interface]\nAddress = 10.1.1.2/24\n[Peer]\nPublicKey = abc\n[Interface\n", out _));
        Assert.False(TunnelConfigPolicy.IsAcceptable("[Interface]\nAddress = 10.1.1.2/24\n[Peer]\nPublicKey = abc\nnot-a-setting\n", out string badLine));
        Assert.Equal("bad_line", badLine);
        Assert.False(TunnelConfigPolicy.IsAcceptable(SampleConfig + "#" + new string('x', TunnelConfigPolicy.MaxConfigChars), out string large));
        Assert.Equal("too_large", large);
    }

    [Fact]
    public void ProtocolRoundTripsJson()
    {
        string requestJson = TunnelProtocol.Serialize(new TunnelRequest
        {
            Command = TunnelCommands.Apply,
            Name = "pc-1",
            Config = SampleConfig,
        });
        Assert.Contains("\"command\":\"apply\"", requestJson);
        TunnelRequest? request = TunnelProtocol.Deserialize<TunnelRequest>(requestJson);
        Assert.NotNull(request);
        Assert.Equal(TunnelCommands.Apply, request!.Command);
        Assert.Equal("pc-1", request.Name);
        Assert.Equal(SampleConfig, request.Config);

        var response = new TunnelResponse
        {
            Ok = true,
            Started = true,
            Tunnel = new TunnelStateDto { Name = "pc-1", State = TunnelStates.Running, RxBytes = 5, LastHandshakeUnix = 9 },
        };
        TunnelResponse? back = TunnelProtocol.Deserialize<TunnelResponse>(TunnelProtocol.Serialize(response));
        Assert.NotNull(back);
        Assert.True(back!.Ok);
        Assert.True(back.Started);
        Assert.Equal("pc-1", back.Tunnel!.Name);
        Assert.Equal(TunnelStates.Running, back.Tunnel.State);
        Assert.Equal(5, back.Tunnel.RxBytes);
        Assert.Null(back.Error);
    }

    [Fact]
    public void OwnershipRecognizesOnlyBkCadTunnelServices()
    {
        var paths = new TunnelPaths(@"C:\ProgramData\BkCad\WireGuard");
        string ours = "\"C:\\Program Files\\BkCad\\BkCad.TunnelHost.exe\" --tunnel-service \"C:\\ProgramData\\BkCad\\WireGuard\\configs\\pc-1.conf\"";
        Assert.True(TunnelOwnership.IsOwned("pc-1", ours, paths));
        Assert.False(TunnelOwnership.IsOwned("pc-2", ours, paths));
        string official = "\"C:\\Program Files\\WireGuard\\wireguard.exe\" /tunnelservice \"C:\\ProgramData\\BkCad\\WireGuard\\configs\\pc-1.conf\"";
        Assert.False(TunnelOwnership.IsOwned("pc-1", official, paths));
        Assert.False(TunnelOwnership.IsOwned("pc-1", "", paths));
        Assert.False(TunnelOwnership.IsOwned("pc-1", "\"C:\\Program Files\\BkCad\\BkCad.TunnelHost.exe\" --manager-service", paths));
        Assert.Equal("\"a b\"", CommandLine.Quote("a b"));
        Assert.Equal("plain", CommandLine.Quote("plain"));
        Assert.Equal(new[] { "C:\\Program Files\\BkCad\\BkCad.TunnelHost.exe", "--tunnel-service", "C:\\x.conf" },
            CommandLine.Split(ours).Take(2).Append(@"C:\x.conf").ToArray());
        Assert.Equal(new[] { "C:\\Program Files\\BkCad\\BkCad.TunnelHost.exe", "--tunnel-service", "C:\\x.conf" },
            CommandLine.Split("\"C:\\Program Files\\BkCad\\BkCad.TunnelHost.exe\" --tunnel-service C:\\x.conf"));
    }

    [Fact]
    public void ApplyCreatesStartsAndRestartsOnChange()
    {
        string dir = NewTempDir();
        try
        {
            var paths = new TunnelPaths(dir);
            var scm = new FakeScm();
            TunnelManager manager = NewManager(scm, paths);

            TunnelResponse first = manager.Apply("pc-1", SampleConfig);

            Assert.True(first.Ok);
            Assert.True(first.Started);
            Assert.False(first.Tunnel!.Foreign);
            Assert.Equal(TunnelStates.Running, first.Tunnel.State);
            Assert.Equal(100, first.Tunnel.RxBytes);
            Assert.Equal(200, first.Tunnel.TxBytes);
            Assert.Equal(1_700_000_000, first.Tunnel.LastHandshakeUnix);
            FakeScm.Entry entry = scm.Services["WireGuardTunnel$pc-1"];
            Assert.Equal(ServiceStates.AutoStart, entry.Spec.StartType);
            Assert.Equal(new[] { "Nsi", "TcpIp" }, entry.Spec.Dependencies);
            Assert.Equal(
                CommandLine.Quote(HostExe) + " --tunnel-service " + CommandLine.Quote(paths.ConfigPath("pc-1")),
                entry.Spec.ImagePath);
            Assert.True(TunnelOwnership.IsOwned("pc-1", entry.Spec.ImagePath, paths));
            Assert.Contains("pc-1", entry.Spec.DisplayName);
            Assert.Equal(1, entry.Starts);
            Assert.Equal(SampleConfig, File.ReadAllText(paths.ConfigPath("pc-1")));

            TunnelResponse second = manager.Apply("pc-1", SampleConfig);
            Assert.True(second.Ok);
            Assert.False(second.Started);
            Assert.Equal(1, entry.Starts);
            Assert.Equal(0, entry.Stops);

            string changed = SampleConfig.Replace("Address = 10.1.1.15/24", "Address = 10.1.1.16/24");
            TunnelResponse third = manager.Apply("pc-1", changed);
            Assert.True(third.Ok);
            Assert.True(third.Started);
            Assert.Equal(1, entry.Stops);
            Assert.Equal(2, entry.Starts);
            Assert.Equal(changed, File.ReadAllText(paths.ConfigPath("pc-1")));
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void ForeignTunnelIsNeverTouched()
    {
        string dir = NewTempDir();
        try
        {
            var paths = new TunnelPaths(dir);
            var scm = new FakeScm();
            const string official = "\"C:\\Program Files\\WireGuard\\wireguard.exe\" /tunnelservice \"C:\\Program Files\\WireGuard\\Data\\Configurations\\pc-1.conf.dpapi\"";
            FakeScm.Entry foreign = scm.Seed("WireGuardTunnel$pc-1", official);
            TunnelManager manager = NewManager(scm, paths);

            TunnelResponse applied = manager.Apply("pc-1", SampleConfig);
            Assert.True(applied.Ok);
            Assert.False(applied.Started);
            Assert.True(applied.Tunnel!.Foreign);
            Assert.Equal(0, foreign.Starts);
            Assert.Equal(0, foreign.Stops);
            Assert.True(File.Exists(paths.ConfigPath("pc-1")));

            foreach (TunnelResponse response in new[]
            {
                manager.Start("pc-1"), manager.Stop("pc-1"), manager.Remove("pc-1"),
            })
            {
                Assert.True(response.Ok);
                Assert.True(response.Tunnel!.Foreign);
                Assert.False(response.Started);
            }
            Assert.Equal(0, foreign.Starts);
            Assert.Equal(0, foreign.Stops);
            Assert.Equal(0, foreign.Deletes);
            Assert.True(File.Exists(paths.ConfigPath("pc-1")));

            TunnelResponse status = manager.Status("pc-1");
            Assert.True(status.Ok);
            Assert.True(status.Tunnel!.Foreign);
            Assert.Equal(TunnelStates.Running, status.Tunnel.State);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void InvalidRequestsAndStartFailuresAreReported()
    {
        string dir = NewTempDir();
        try
        {
            var paths = new TunnelPaths(dir);
            var scm = new FakeScm();
            TunnelManager manager = NewManager(scm, paths);

            TunnelResponse badName = manager.Apply("../evil", SampleConfig);
            Assert.False(badName.Ok);
            Assert.Equal(TunnelErrorCodes.InvalidName, badName.Code);
            Assert.Empty(scm.Services);

            TunnelResponse spaceName = manager.Apply("PC 1", SampleConfig);
            Assert.Equal(TunnelErrorCodes.InvalidName, spaceName.Code);

            string script = SampleConfig.Replace("[Peer]", "PostUp = calc.exe\n\n[Peer]");
            TunnelResponse badConfig = manager.Apply("pc-1", script);
            Assert.False(badConfig.Ok);
            Assert.Equal(TunnelErrorCodes.InvalidConfig, badConfig.Code);
            Assert.Contains("script_not_allowed", badConfig.Error);
            Assert.Empty(scm.Services);
            Assert.False(File.Exists(paths.ConfigPath("pc-1")));

            TunnelResponse empty = manager.Apply("pc-1", "");
            Assert.Equal(TunnelErrorCodes.InvalidConfig, empty.Code);

            TunnelResponse missing = manager.Start("pc-1");
            Assert.False(missing.Ok);
            Assert.Equal(TunnelErrorCodes.NotFound, missing.Code);

            scm.FailNextStart = true;
            TunnelResponse failed = manager.Apply("pc-1", SampleConfig);
            Assert.False(failed.Ok);
            Assert.Equal(TunnelErrorCodes.StartFailed, failed.Code);
            Assert.Contains("start failed", failed.Error);
            Assert.True(scm.Services["WireGuardTunnel$pc-1"].Deleted);

            TunnelResponse retry = manager.Apply("pc-1", SampleConfig);
            Assert.True(retry.Ok);
            Assert.True(retry.Started);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void StartStopRemoveLifecycle()
    {
        string dir = NewTempDir();
        try
        {
            var paths = new TunnelPaths(dir);
            var scm = new FakeScm();
            TunnelManager manager = NewManager(scm, paths);

            Assert.True(manager.Apply("pc-1", SampleConfig).Ok);
            TunnelResponse stopped = manager.Stop("pc-1");
            Assert.True(stopped.Ok);
            Assert.Equal(TunnelStates.Stopped, stopped.Tunnel!.State);
            Assert.Equal(TunnelStates.Stopped, manager.Status("pc-1").Tunnel!.State);

            TunnelResponse restarted = manager.Apply("pc-1", SampleConfig);
            Assert.True(restarted.Ok);
            Assert.True(restarted.Started);
            Assert.Equal(TunnelStates.Running, restarted.Tunnel!.State);

            Assert.True(manager.Stop("pc-1").Ok);
            Assert.False(manager.Apply("pc-1", SampleConfig).Tunnel!.Foreign);
            Assert.Equal(TunnelStates.Running, manager.Start("pc-1").Tunnel!.State);

            TunnelResponse removed = manager.Remove("pc-1");
            Assert.True(removed.Ok);
            Assert.Equal(TunnelStates.NotFound, removed.Tunnel!.State);
            Assert.True(scm.Services["WireGuardTunnel$pc-1"].Deleted);
            Assert.False(File.Exists(paths.ConfigPath("pc-1")));
            Assert.Equal(TunnelStates.NotFound, manager.Status("pc-1").Tunnel!.State);
            Assert.False(manager.Start("pc-1").Ok);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void ReconcileRestoresConfigsAndSkipsForeignOrInvalid()
    {
        string dir = NewTempDir();
        try
        {
            var paths = new TunnelPaths(dir);
            Directory.CreateDirectory(paths.ConfigsDir);
            File.WriteAllText(paths.ConfigPath("pc-1"), SampleConfig);
            File.WriteAllText(paths.ConfigPath("pc-2"), SampleConfig);
            var tooling = Path.Combine(dir, "configs", "pc-3.conf");
            File.WriteAllText(tooling, SampleConfig.Replace("[Peer]", "PostUp = calc.exe\r\n\r\n[Peer]"));

            var scm = new FakeScm();
            const string official = "\"C:\\Program Files\\WireGuard\\wireguard.exe\" /tunnelservice \"C:\\Program Files\\WireGuard\\Data\\Configurations\\pc-2.conf.dpapi\"";
            FakeScm.Entry foreign = scm.Seed("WireGuardTunnel$pc-2", official);
            TunnelManager manager = NewManager(scm, paths);

            manager.Reconcile();

            Assert.Equal(TunnelStates.Running, scm.Services["WireGuardTunnel$pc-1"].State);
            Assert.Equal(1, scm.Services["WireGuardTunnel$pc-1"].Starts);
            Assert.Equal(0, foreign.Starts);
            Assert.False(scm.Services.ContainsKey("WireGuardTunnel$pc-3"));

            TunnelResponse list = manager.ListStatus();
            Assert.True(list.Ok);
            Assert.Equal(new[] { "pc-1", "pc-2", "pc-3" }, list.Tunnels!.Select(t => t.Name).ToArray());
            Assert.False(list.Tunnels![0].Foreign);
            Assert.Equal(TunnelStates.Running, list.Tunnels[0].State);
            Assert.True(list.Tunnels[1].Foreign);
            Assert.Equal(TunnelStates.NotFound, list.Tunnels[2].State);

            scm.Services["WireGuardTunnel$pc-1"].State = TunnelStates.Stopped;
            manager.Reconcile();
            Assert.Equal(TunnelStates.Running, scm.Services["WireGuardTunnel$pc-1"].State);
            Assert.Equal(2, scm.Services["WireGuardTunnel$pc-1"].Starts);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void WireGuardStatsParseSumsPeersAndConvertsHandshakeTime()
    {
        int size = 80 + 136 + 24 + 136;
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            for (int i = 0; i < size; i++) Marshal.WriteByte(buffer, i, 0);
            Marshal.WriteInt32(buffer, 72, 2);
            int peer1 = 80;
            Marshal.WriteInt64(buffer, peer1 + 104, 1500);
            Marshal.WriteInt64(buffer, peer1 + 112, 2500);
            long ft1 = (11_644_473_600L + 1_700_000_000L) * 10_000_000L;
            Marshal.WriteInt64(buffer, peer1 + 120, ft1);
            Marshal.WriteInt32(buffer, peer1 + 128, 1);
            int peer2 = peer1 + 136 + 24;
            Marshal.WriteInt64(buffer, peer2 + 104, 500);
            Marshal.WriteInt64(buffer, peer2 + 112, 100);
            long ft2 = (11_644_473_600L + 1_700_000_500L) * 10_000_000L;
            Marshal.WriteInt64(buffer, peer2 + 120, ft2);
            Marshal.WriteInt32(buffer, peer2 + 128, 0);

            TunnelStats stats = WireGuardStats.Parse(buffer, size);

            Assert.Equal(2000, stats.TxBytes);
            Assert.Equal(2600, stats.RxBytes);
            Assert.Equal(1_700_000_500, stats.LastHandshakeUnix);
            Assert.Equal(new TunnelStats(0, 0, 0), WireGuardStats.Parse(buffer, 40));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [Fact]
    public async Task ManagerServerAnswersPipeRequestsAndControllerMapsResults()
    {
        string dir = NewTempDir();
        string pipeName = "BkCad.TunnelManager.test." + Guid.NewGuid().ToString("N");
        try
        {
            var paths = new TunnelPaths(dir);
            var scm = new FakeScm();
            var logs = new List<string>();
            var server = new ManagerServer(scm, paths, HostExe, m => logs.Add(m), pipeName,
                _ => new TunnelStats(11, 22, 1_700_000_000));
            using var cts = new CancellationTokenSource();
            Task run = server.RunAsync(cts.Token);
            var client = new WireGuardTunnelClient(pipeName, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));

            TunnelResponse ping = await client.SendAsync(new TunnelRequest { Command = TunnelCommands.Ping });
            Assert.True(ping.Ok);

            var controller = new WireGuardTunnelController(client);
            WireGuardTunnelApplyResult connected = await controller.ApplyAsync("pc-1", SampleConfig);
            Assert.True(connected.Outcome == WireGuardTunnelOutcome.Connected,
                $"Apply returned {connected.Outcome}: {connected.Message}");
            Assert.Equal("pc-1", connected.Name);
            Assert.False(string.IsNullOrWhiteSpace(connected.Message));

            WireGuardTunnelApplyResult again = await controller.ApplyAsync("pc-1", SampleConfig);
            Assert.Equal(WireGuardTunnelOutcome.AlreadyConnected, again.Outcome);

            TunnelResponse status = await client.SendAsync(new TunnelRequest { Command = TunnelCommands.Status, Name = "pc-1" });
            Assert.True(status.Ok);
            Assert.Equal(TunnelStates.Running, status.Tunnel!.State);
            Assert.Equal(11, status.Tunnel.RxBytes);
            Assert.Equal(22, status.Tunnel.TxBytes);

            TunnelStateDto? mapped = await controller.GetStatusAsync("pc-1");
            Assert.NotNull(mapped);
            Assert.Equal(TunnelStates.Running, mapped!.State);
            Assert.Equal(1_700_000_000, mapped.LastHandshakeUnix);
            Assert.Null(await controller.GetStatusAsync("bad name"));

            TunnelResponse listed = await client.SendAsync(new TunnelRequest { Command = TunnelCommands.Status });
            Assert.Equal("pc-1", Assert.Single(listed.Tunnels!).Name);

            TunnelResponse bad = await client.SendAsync(new TunnelRequest { Command = "nope" });
            Assert.False(bad.Ok);
            Assert.Equal(TunnelErrorCodes.InvalidRequest, bad.Code);

            WireGuardTunnelDisconnectResult disconnected = await controller.DisconnectAllAsync();
            Assert.True(disconnected.Ok);
            Assert.True(disconnected.Changed);
            Assert.False(string.IsNullOrWhiteSpace(disconnected.Message));
            Assert.Equal(TunnelStates.Stopped, scm.Services["WireGuardTunnel$pc-1"].State);

            WireGuardTunnelDisconnectResult nothing = await controller.DisconnectAllAsync();
            Assert.True(nothing.Ok);
            Assert.False(nothing.Changed);

            WireGuardTunnelApplyResult invalid = await controller.ApplyAsync("bad name", SampleConfig);
            Assert.Equal(WireGuardTunnelOutcome.Failed, invalid.Outcome);

            WireGuardTunnelApplyResult rejected = await controller.ApplyAsync("pc-1", "not a config");
            Assert.Equal(WireGuardTunnelOutcome.Failed, rejected.Outcome);
            Assert.Contains("Configuration rejected", rejected.Message);

            server.Stop();
            cts.Cancel();
            await run.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void NativeEngineBinariesExposeExpectedExports()
    {
        string dir = AppContext.BaseDirectory;
        string tunnelPath = Path.Combine(dir, "tunnel.dll");
        string driverPath = Path.Combine(dir, "wireguard.dll");
        Assert.True(File.Exists(tunnelPath), $"tunnel.dll missing from {dir}");
        Assert.True(File.Exists(driverPath), $"wireguard.dll missing from {dir}");
        Assert.True(NativeLibrary.TryLoad(tunnelPath, out IntPtr tunnel), $"could not load {tunnelPath}");
        Assert.True(NativeLibrary.TryGetExport(tunnel, "WireGuardTunnelService", out _));
        Assert.True(NativeLibrary.TryLoad(driverPath, out IntPtr driver), $"could not load {driverPath}");
        Assert.True(NativeLibrary.TryGetExport(driver, "WireGuardOpenAdapter", out _));
        Assert.True(NativeLibrary.TryGetExport(driver, "WireGuardGetConfiguration", out _));
        Assert.True(NativeLibrary.TryGetExport(driver, "WireGuardCloseAdapter", out _));
        Assert.True(File.Exists(Path.Combine(dir, "third-party", "wireguard", "wireguard-windows", "COPYING")));
        Assert.True(File.Exists(Path.Combine(dir, "third-party", "wireguard", "wireguard-nt", "LICENSE.txt")));
    }

    [Fact]
    public async Task ControllerReportsUnavailableWhenNoManagerIsListening()
    {
        string pipeName = "BkCad.TunnelManager.missing." + Guid.NewGuid().ToString("N");
        var client = new WireGuardTunnelClient(pipeName, TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(1));
        var controller = new WireGuardTunnelController(client);

        WireGuardTunnelApplyResult result = await controller.ApplyAsync("pc-1", SampleConfig);

        Assert.Equal(WireGuardTunnelOutcome.Unavailable, result.Outcome);
        WireGuardTunnelDisconnectResult disconnect = await controller.DisconnectAllAsync();
        Assert.False(disconnect.Ok);
    }
}
