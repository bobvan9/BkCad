using System.Buffers.Binary;
using System.Net;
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
        "PresharedKey = cHJlc2hhcmVka2V5cHJlc2hhcmVka2V5MTIzNDU2Nzg=\n" +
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

        public IReadOnlyList<ServiceRecord> Enumerate(string namePrefix) =>
            Services.Keys
                .Where(name => name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .Select(Query)
                .Where(record => record != null)
                .Select(record => record!)
                .ToList();

        public void Create(ServiceSpec spec)
        {
            if (Services.TryGetValue(spec.Name, out Entry? existing) && !existing.Deleted)
                throw new ScmException($"Service {spec.Name} already exists.", 1073);
            Services[spec.Name] = new Entry { Spec = spec };
        }

        public void Configure(string name, bool delayedAutoStart, ServiceFailurePolicy? failureActions)
        {
            if (!Services.TryGetValue(name, out Entry? entry) || entry.Deleted)
                throw new ScmException($"Service {name} does not exist.", 1060);
            entry.Spec = entry.Spec with
            {
                DelayedAutoStart = delayedAutoStart,
                FailureActions = failureActions,
            };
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

    private static void AssertTunnelHardening(FakeScm.Entry entry)
    {
        Assert.True(entry.Spec.DelayedAutoStart);
        ServiceFailurePolicy policy = Assert.IsType<ServiceFailurePolicy>(entry.Spec.FailureActions);
        Assert.Equal(TimeSpan.FromDays(1), policy.ResetPeriod);
        Assert.Equal(3, policy.Actions.Count);
        Assert.All(policy.Actions, action => Assert.Equal(ServiceFailureAction.Restart, action.Type));
        Assert.Equal(
            new[] { TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60) },
            policy.Actions.Select(action => action.Delay).ToArray());
    }

    [Fact]
    public void StartupReconcileHardensExistingServicesWithoutStartingThem()
    {
        string dir = NewTempDir();
        try
        {
            var paths = new TunnelPaths(dir);
            Directory.CreateDirectory(paths.ConfigsDir);
            File.WriteAllText(paths.ConfigPath("pc-1"), SampleConfig);
            var scm = new FakeScm();
            string imagePath = CommandLine.Quote(HostExe) + " --tunnel-service " + CommandLine.Quote(paths.ConfigPath("pc-1"));
            FakeScm.Entry existing = scm.Seed("BKTunnel$pc-1", imagePath, TunnelStates.Stopped);
            Assert.False(existing.Spec.DelayedAutoStart);
            Assert.Null(existing.Spec.FailureActions);
            TunnelManager manager = NewManager(scm, paths);

            manager.ReconcileOnStartup();

            Assert.Equal(TunnelStates.Stopped, existing.State);
            Assert.Equal(0, existing.Starts);
            AssertTunnelHardening(existing);

            manager.Reconcile();

            Assert.Equal(TunnelStates.Running, existing.State);
            Assert.Equal(1, existing.Starts);
            AssertTunnelHardening(existing);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void ApplyHardensExistingOwnedService()
    {
        string dir = NewTempDir();
        try
        {
            var paths = new TunnelPaths(dir);
            Directory.CreateDirectory(paths.ConfigsDir);
            File.WriteAllText(paths.ConfigPath("pc-1"), SampleConfig);
            var scm = new FakeScm();
            string imagePath = CommandLine.Quote(HostExe) + " --tunnel-service " + CommandLine.Quote(paths.ConfigPath("pc-1"));
            FakeScm.Entry existing = scm.Seed("BKTunnel$pc-1", imagePath, TunnelStates.Running);
            TunnelManager manager = NewManager(scm, paths);

            TunnelResponse applied = manager.Apply("pc-1", SampleConfig);

            Assert.True(applied.Ok);
            Assert.False(applied.Started);
            Assert.Equal(0, existing.Starts);
            AssertTunnelHardening(existing);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void TunnelEngineVersionIsIndependentFourPartVersion()
    {
        Assert.Equal("1.0.0.0", TunnelEngineVersion.Format("1.0.0"));
        Assert.Equal("2.3.4.5", TunnelEngineVersion.Format("2.3.4.5"));
        Assert.Equal("0.0.0.0", TunnelEngineVersion.Format(null));
        Assert.Equal("0.0.0.0", TunnelEngineVersion.Format("not-a-version"));
        Assert.Matches(@"^\d+\.\d+\.\d+\.\d+$", TunnelEngineVersion.Current);
        Assert.NotEqual("0.0.0.0", TunnelEngineVersion.Current);
        Assert.Equal(TunnelEngineVersion.Current, TunnelEngineVersion.Format(TunnelEngineVersion.Current));
    }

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
    public void TunnelConfigParsesAndBuildsNativeDriverLayout()
    {
        const string privateKey = "YWJjZGVmZ2hpamtsbW5vcHFyc3R1dnd4eXoxMjM0NTY=";
        const string publicKey = "C6Yr4VTdRxwNichnyMcOjpp+uV63vEWJQaF4yCIwbWQ=";
        const string peer2Key = "AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA=";
        const string preshared = "cHJlc2hhcmVka2V5cHJlc2hhcmVka2V5MTIzNDU2Nzg=";
        string configText =
            "[Interface]\n" +
            $"PrivateKey = {privateKey}\n" +
            "Address = 10.1.1.15/24, fd00::15/64, 10.1.1.15/24\n" +
            "DNS = 223.5.5.5, 2400:3200::1\n" +
            "ListenPort = 51820\n" +
            "MTU = 1420\n" +
            "Table = off\n" +
            "SaveConfig = false\n" +
            "[Peer]\n" +
            $"PublicKey = {publicKey}\n" +
            $"PresharedKey = {preshared}\n" +
            "Endpoint = 203.0.113.10:39691\n" +
            "AllowedIPs = 10.1.1.0/24, 10.1.1.128/25, fd00::/64, 10.1.1.5/24\n" +
            "PersistentKeepalive = 25\n" +
            "[Peer]\n" +
            $"PublicKey = {peer2Key}\n" +
            "Endpoint = [2001:db8::1]:51820\n" +
            "AllowedIPs = 0.0.0.0/0\n" +
            "PersistentKeepalive = off\n";

        WireGuardTunnelConfig config = WireGuardTunnelConfig.Parse("pc-1", configText);
        Assert.Equal("pc-1", config.Name);
        Assert.Equal(Convert.FromBase64String(privateKey), config.Interface.PrivateKey);
        Assert.Equal((ushort)51820, config.Interface.ListenPort);
        Assert.Equal(1420, config.Interface.Mtu);
        Assert.Equal(2, config.Interface.Addresses.Count);
        Assert.Equal(2, config.Interface.Dns.Count);
        Assert.Equal(2, config.Peers.Count);
        Assert.Equal(Convert.FromBase64String(publicKey), config.Peers[0].PublicKey);
        Assert.Equal(Convert.FromBase64String(preshared), config.Peers[0].PresharedKey);
        Assert.Equal((ushort)25, config.Peers[0].PersistentKeepalive);
        Assert.Equal(4, config.Peers[0].AllowedIps.Count);
        Assert.Equal((ushort)0, config.Peers[1].PersistentKeepalive);
        Assert.Null(config.Peers[1].PresharedKey);

        IReadOnlyList<WireGuardIpPrefix> routes = config.Routes();
        Assert.Equal(new[] { "10.1.1.0/24", "10.1.1.128/25", "fd00::/64", "0.0.0.0/0" },
            routes.Select(r => r.ToString()).ToArray());

        config.ResolveEndpoints();
        Assert.Equal(IPAddress.Parse("203.0.113.10"), config.Peers[0].EndpointAddress);
        Assert.Equal(IPAddress.Parse("2001:db8::1"), config.Peers[1].EndpointAddress);

        byte[] driver = config.BuildDriverConfiguration();
        Assert.Equal(80 + 136 + 4 * 24 + 136 + 24, driver.Length);
        Assert.Equal(2u | 4u | 8u, BinaryPrimitives.ReadUInt32LittleEndian(driver.AsSpan(0, 4)));
        Assert.Equal((ushort)51820, BinaryPrimitives.ReadUInt16LittleEndian(driver.AsSpan(4, 2)));
        Assert.Equal(Convert.FromBase64String(privateKey), driver.AsSpan(6, 32).ToArray());
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(driver.AsSpan(72, 4)));

        int peer0 = 80;
        Assert.Equal(1u | 2u | 4u | 8u | 32u, BinaryPrimitives.ReadUInt32LittleEndian(driver.AsSpan(peer0, 4)));
        Assert.Equal(Convert.FromBase64String(publicKey), driver.AsSpan(peer0 + 8, 32).ToArray());
        Assert.Equal(Convert.FromBase64String(preshared), driver.AsSpan(peer0 + 40, 32).ToArray());
        Assert.Equal((ushort)25, BinaryPrimitives.ReadUInt16LittleEndian(driver.AsSpan(peer0 + 72, 2)));
        int endpoint0 = peer0 + 76;
        Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(driver.AsSpan(endpoint0, 2)));
        Assert.Equal((byte)0x9B, driver[endpoint0 + 2]);
        Assert.Equal((byte)0x0B, driver[endpoint0 + 3]);
        Assert.Equal(new byte[] { 203, 0, 113, 10 }, driver.AsSpan(endpoint0 + 4, 4).ToArray());
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(driver.AsSpan(peer0 + 128, 4)));
        int allowed0 = peer0 + 136;
        Assert.Equal(new byte[] { 10, 1, 1, 0 }, driver.AsSpan(allowed0, 4).ToArray());
        Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(driver.AsSpan(allowed0 + 16, 2)));
        Assert.Equal((byte)24, driver[allowed0 + 18]);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(driver.AsSpan(allowed0 + 20, 4)));
        Assert.Equal(new byte[] { 10, 1, 1, 128 }, driver.AsSpan(allowed0 + 24, 4).ToArray());
        Assert.Equal((byte)25, driver[allowed0 + 24 + 18]);
        int allowed2 = allowed0 + 48;
        Assert.Equal((ushort)23, BinaryPrimitives.ReadUInt16LittleEndian(driver.AsSpan(allowed2 + 16, 2)));
        Assert.Equal((byte)64, driver[allowed2 + 18]);

        int peer1 = peer0 + 136 + 4 * 24;
        Assert.Equal(1u | 8u | 32u, BinaryPrimitives.ReadUInt32LittleEndian(driver.AsSpan(peer1, 4)));
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(driver.AsSpan(peer1 + 72, 2)));
        int endpoint1 = peer1 + 76;
        Assert.Equal((ushort)23, BinaryPrimitives.ReadUInt16LittleEndian(driver.AsSpan(endpoint1, 2)));
        Assert.Equal((byte)0xCA, driver[endpoint1 + 2]);
        Assert.Equal((byte)0x6C, driver[endpoint1 + 3]);
        Assert.Equal(IPAddress.Parse("2001:db8::1").GetAddressBytes(), driver.AsSpan(endpoint1 + 8, 16).ToArray());
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(driver.AsSpan(peer1 + 128, 4)));
        int allowed1 = peer1 + 136;
        Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(driver.AsSpan(allowed1 + 16, 2)));
        Assert.Equal((byte)0, driver[allowed1 + 18]);
    }

    [Theory]
    [InlineData("[Peer]\nPublicKey = C6Yr4VTdRxwNichnyMcOjpp+uV63vEWJQaF4yCIwbWQ=\n")]
    [InlineData("[Interface]\nPrivateKey = YWJjZGVmZ2hpamtsbW5vcHFyc3R1dnd4eXoxMjM0NTY=\n[Peer]\nAllowedIPs = 10.0.0.0/8\n")]
    [InlineData("[Interface]\nPrivateKey = short\n[Peer]\nPublicKey = C6Yr4VTdRxwNichnyMcOjpp+uV63vEWJQaF4yCIwbWQ=\n")]
    [InlineData("[Interface]\nPrivateKey = AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=\n[Peer]\nPublicKey = C6Yr4VTdRxwNichnyMcOjpp+uV63vEWJQaF4yCIwbWQ=\n")]
    [InlineData("[Interface]\nPrivateKey = YWJjZGVmZ2hpamtsbW5vcHFyc3R1dnd4eXoxMjM0NTY=\n[Peer]\nPublicKey = C6Yr4VTdRxwNichnyMcOjpp+uV63vEWJQaF4yCIwbWQ=\nEndpoint = ::1:51820\n")]
    [InlineData("[Interface]\nPrivateKey = YWJjZGVmZ2hpamtsbW5vcHFyc3R1dnd4eXoxMjM0NTY=\n[Peer]\nPublicKey = C6Yr4VTdRxwNichnyMcOjpp+uV63vEWJQaF4yCIwbWQ=\nAllowedIPs = 10.0.0.0/33\n")]
    [InlineData("[Interface]\nPrivateKey = YWJjZGVmZ2hpamtsbW5vcHFyc3R1dnd4eXoxMjM0NTY=\nPostUp = calc.exe\n[Peer]\nPublicKey = C6Yr4VTdRxwNichnyMcOjpp+uV63vEWJQaF4yCIwbWQ=\n")]
    [InlineData("[Interface]\nPrivateKey = YWJjZGVmZ2hpamtsbW5vcHFyc3R1dnd4eXoxMjM0NTY=\n[Interface]\nPrivateKey = YWJjZGVmZ2hpamtsbW5vcHFyc3R1dnd4eXoxMjM0NTY=\n[Peer]\nPublicKey = C6Yr4VTdRxwNichnyMcOjpp+uV63vEWJQaF4yCIwbWQ=\n")]
    public void TunnelConfigRejectsInvalidOrUnsupportedSettings(string text)
    {
        Assert.Throws<WireGuardConfigException>(() => WireGuardTunnelConfig.Parse("pc-1", text));
    }

    [Fact]
    public void DeterministicAdapterGuidIsStableAndDistinct()
    {
        Guid first = WireGuardNative.DeterministicGuid("pc-1");
        Guid again = WireGuardNative.DeterministicGuid("pc-1");
        Guid other = WireGuardNative.DeterministicGuid("pc-2");
        Assert.NotEqual(Guid.Empty, first);
        Assert.Equal(first, again);
        Assert.NotEqual(first, other);
    }

    [Fact]
    public void DriverInteropStructsMatchWindowsLayout()
    {
        Assert.Equal(28, Marshal.SizeOf<WireGuardNetwork.SOCKADDR_INET>());
        Assert.Equal(32, Marshal.SizeOf<WireGuardNetwork.IP_ADDRESS_PREFIX>());
        Assert.Equal(80, Marshal.SizeOf<WireGuardNetwork.MIB_UNICASTIPADDRESS_ROW>());
        Assert.Equal(104, Marshal.SizeOf<WireGuardNetwork.MIB_IPFORWARD_ROW2>());
        Assert.Equal(168, Marshal.SizeOf<WireGuardNetwork.MIB_IPINTERFACE_ROW>());
        Assert.Equal(64, Marshal.SizeOf<WireGuardNetwork.DNS_INTERFACE_SETTINGS>());

        Assert.Equal(28, (int)Marshal.OffsetOf<WireGuardNetwork.IP_ADDRESS_PREFIX>(
            nameof(WireGuardNetwork.IP_ADDRESS_PREFIX.PrefixLength)));
        Assert.Equal(32, (int)Marshal.OffsetOf<WireGuardNetwork.MIB_UNICASTIPADDRESS_ROW>(
            nameof(WireGuardNetwork.MIB_UNICASTIPADDRESS_ROW.InterfaceLuid)));
        Assert.Equal(60, (int)Marshal.OffsetOf<WireGuardNetwork.MIB_UNICASTIPADDRESS_ROW>(
            nameof(WireGuardNetwork.MIB_UNICASTIPADDRESS_ROW.OnLinkPrefixLength)));
        Assert.Equal(64, (int)Marshal.OffsetOf<WireGuardNetwork.MIB_UNICASTIPADDRESS_ROW>(
            nameof(WireGuardNetwork.MIB_UNICASTIPADDRESS_ROW.DadState)));
        Assert.Equal(12, (int)Marshal.OffsetOf<WireGuardNetwork.MIB_IPFORWARD_ROW2>(
            nameof(WireGuardNetwork.MIB_IPFORWARD_ROW2.DestinationPrefix)));
        Assert.Equal(44, (int)Marshal.OffsetOf<WireGuardNetwork.MIB_IPFORWARD_ROW2>(
            nameof(WireGuardNetwork.MIB_IPFORWARD_ROW2.NextHop)));
        Assert.Equal(88, (int)Marshal.OffsetOf<WireGuardNetwork.MIB_IPFORWARD_ROW2>(
            nameof(WireGuardNetwork.MIB_IPFORWARD_ROW2.Protocol)));
        Assert.Equal(8, (int)Marshal.OffsetOf<WireGuardNetwork.MIB_IPINTERFACE_ROW>(
            nameof(WireGuardNetwork.MIB_IPINTERFACE_ROW.InterfaceLuid)));
        Assert.Equal(24, (int)Marshal.OffsetOf<WireGuardNetwork.MIB_IPINTERFACE_ROW>(
            nameof(WireGuardNetwork.MIB_IPINTERFACE_ROW.InterfaceIdentifier)));
        Assert.Equal(52, (int)Marshal.OffsetOf<WireGuardNetwork.MIB_IPINTERFACE_ROW>(
            nameof(WireGuardNetwork.MIB_IPINTERFACE_ROW.RouterDiscoveryBehavior)));
        Assert.Equal(160, (int)Marshal.OffsetOf<WireGuardNetwork.MIB_IPINTERFACE_ROW>(
            nameof(WireGuardNetwork.MIB_IPINTERFACE_ROW.ReachableTime)));
        Assert.Equal(8, (int)Marshal.OffsetOf<WireGuardNetwork.DNS_INTERFACE_SETTINGS>(
            nameof(WireGuardNetwork.DNS_INTERFACE_SETTINGS.Flags)));
        Assert.Equal(24, (int)Marshal.OffsetOf<WireGuardNetwork.DNS_INTERFACE_SETTINGS>(
            nameof(WireGuardNetwork.DNS_INTERFACE_SETTINGS.NameServer)));
        Assert.Equal(56, (int)Marshal.OffsetOf<WireGuardNetwork.DNS_INTERFACE_SETTINGS>(
            nameof(WireGuardNetwork.DNS_INTERFACE_SETTINGS.ProfileNameServer)));

        var v4 = WireGuardNetwork.SOCKADDR_INET.FromAddress(IPAddress.Parse("203.0.113.10"), 39691);
        Assert.Equal((ushort)2, v4.Family);
        Assert.Equal(IPAddress.Parse("203.0.113.10"), v4.ToAddress());
        IntPtr native = Marshal.AllocHGlobal(28);
        try
        {
            Marshal.WriteByte(native, 0, 0);
            Marshal.StructureToPtr(v4, native, false);
            var raw = new byte[28];
            Marshal.Copy(native, raw, 0, raw.Length);
            Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(0, 2)));
            Assert.Equal((byte)0x9B, raw[2]);
            Assert.Equal((byte)0x0B, raw[3]);
            Assert.Equal(new byte[] { 203, 0, 113, 10 }, raw.AsSpan(4, 4).ToArray());
        }
        finally
        {
            Marshal.FreeHGlobal(native);
        }

        var v6 = WireGuardNetwork.SOCKADDR_INET.FromAddress(IPAddress.Parse("2001:db8::1"), 51820);
        Assert.Equal((ushort)23, v6.Family);
        Assert.Equal(IPAddress.Parse("2001:db8::1"), v6.ToAddress());
        Assert.Equal((ushort)BinaryPrimitives.ReverseEndianness((ushort)51820), v6.Port);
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
    public void Ipv4SubnetsParseNormalizeAndOverlap()
    {
        Assert.True(Ipv4Subnet.TryParse("10.1.1.0/24", out Ipv4Subnet network));
        Assert.True(Ipv4Subnet.TryParse(" 10.1.1.15/24 ", out Ipv4Subnet host));
        Assert.Equal("10.1.1.0/24", host.ToString());
        Assert.True(network.Overlaps(host));
        Assert.True(network.Overlaps(host with { PrefixLength = 25 }));
        Assert.False(network.Overlaps(new Ipv4Subnet(0x0A010200, 25)));

        Assert.True(Ipv4Subnet.TryParse("10.2.0.1/16", out Ipv4Subnet other));
        Assert.False(network.Overlaps(other));
        Assert.True(Ipv4Subnet.TryParse("10.1.1.5", out Ipv4Subnet single));
        Assert.Equal("10.1.1.5/32", single.ToString());
        Assert.True(network.Overlaps(single));

        Assert.False(Ipv4Subnet.TryParse("", out _));
        Assert.False(Ipv4Subnet.TryParse("10.1.1.0/33", out _));
        Assert.False(Ipv4Subnet.TryParse("10.1.1.0/-1", out _));
        Assert.False(Ipv4Subnet.TryParse("::1/128", out _));
        Assert.False(Ipv4Subnet.TryParse("not-an-ip/24", out _));
    }

    [Fact]
    public void ConflictTargetsCollectBkCadConfigsAndDefaultSubnet()
    {
        string dir = NewTempDir();
        try
        {
            var paths = new TunnelPaths(Path.Combine(dir, "managed"));
            Directory.CreateDirectory(paths.ConfigsDir);
            File.WriteAllText(paths.ConfigPath("pc-1"), SampleConfig);
            string userDir = Path.Combine(dir, "profile", "wireguard");
            Directory.CreateDirectory(userDir);
            File.WriteAllText(Path.Combine(userDir, "laptop.conf"),
                SampleConfig.Replace("Address = 10.1.1.15/24", "Address = 10.8.8.20/24")
                    .Replace("AllowedIPs = 10.1.1.0/24", "AllowedIPs = 10.8.8.0/24"));
            File.WriteAllText(Path.Combine(userDir, "broken.conf"), "not a config");
            File.WriteAllText(Path.Combine(userDir, "bad name.conf"), SampleConfig);

            TunnelConflictTargets targets = TunnelConflictTargets.Collect(paths, _ => { }, new[] { userDir });

            Assert.True(targets.HasName("pc-1"));
            Assert.True(targets.HasName("PC-1"));
            Assert.True(targets.HasName("laptop"));
            Assert.False(targets.HasName("broken"));
            Assert.False(targets.HasName("bad name"));
            Assert.Contains(targets.Subnets, s => s == new Ipv4Subnet(0x0A010100, 24));
            Assert.Contains(targets.Subnets, s => s == new Ipv4Subnet(0x0A080800, 24));
            Assert.True(Ipv4Subnet.TryParse(TunnelConflictTargets.DefaultCompanySubnet, out Ipv4Subnet company));
            Assert.Contains(targets.Subnets, s => s == company);

            TunnelConflictTargets fallback = TunnelConflictTargets.Collect(
                new TunnelPaths(Path.Combine(dir, "empty")), _ => { }, Array.Empty<string>());
            Assert.Empty(fallback.Names);
            Assert.Contains(fallback.Subnets, s => s == company);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void ConflictCleanerRemovesOnlyConflictingExternalTunnels()
    {
        string dir = NewTempDir();
        try
        {
            var paths = new TunnelPaths(Path.Combine(dir, "data"));
            var targets = new TunnelConflictTargets();
            Assert.True(targets.AddConfig("pc-1", SampleConfig));
            Assert.True(targets.AddConfig("pc-3", SampleConfig));
            const string official = "\"C:\\Program Files\\WireGuard\\wireguard.exe\" /tunnelservice \"C:\\Program Files\\WireGuard\\Data\\Configurations\\{0}.conf.dpapi\"";
            var scm = new FakeScm();
            FakeScm.Entry sameName = scm.Seed("WireGuardTunnel$pc-1", string.Format(official, "pc-1"));
            FakeScm.Entry sameSubnet = scm.Seed("WireGuardTunnel$office-vpn", string.Format(official, "office-vpn"));
            FakeScm.Entry unrelated = scm.Seed("WireGuardTunnel$other-vpn", string.Format(official, "other-vpn"));
            string ownedImage = CommandLine.Quote(HostExe) + " --tunnel-service " + CommandLine.Quote(paths.ConfigPath("pc-2"));
            FakeScm.Entry owned = scm.Seed("WireGuardTunnel$pc-2", ownedImage);
            FakeScm.Entry stoppedSameSubnet = scm.Seed("WireGuardTunnel$stopped-vpn", string.Format(official, "stopped-vpn"), TunnelStates.Stopped);
            FakeScm.Entry stoppedSameName = scm.Seed("WireGuardTunnel$pc-3", string.Format(official, "pc-3"), TunnelStates.Stopped);

            Assert.True(Ipv4Subnet.TryParse("10.1.1.0/24", out Ipv4Subnet company));
            Assert.True(Ipv4Subnet.TryParse("10.9.9.0/24", out Ipv4Subnet otherSubnet));
            var adapterSubnets = new Dictionary<string, IReadOnlyList<Ipv4Subnet>>(StringComparer.OrdinalIgnoreCase)
            {
                ["office-vpn"] = new[] { company },
                ["pc-2"] = new[] { company },
                ["other-vpn"] = new[] { otherSubnet },
                ["stopped-vpn"] = new[] { company },
            };
            IReadOnlyList<Ipv4Subnet> ReadAdapters(string name) =>
                adapterSubnets.TryGetValue(name, out IReadOnlyList<Ipv4Subnet>? found) ? found : Array.Empty<Ipv4Subnet>();
            var logs = new List<string>();
            var cleaner = new TunnelConflictCleaner(scm, paths, targets, logs.Add, ReadAdapters,
                _ => Array.Empty<Ipv4Subnet>(), TimeSpan.FromSeconds(1));

            ConflictCleanupResult result = cleaner.Clean();

            Assert.Equal(3, result.Removed);
            Assert.Equal(0, result.Failures);
            Assert.Equal(1, sameName.Stops);
            Assert.True(sameName.Deleted);
            Assert.Equal(1, sameSubnet.Stops);
            Assert.True(sameSubnet.Deleted);
            Assert.Equal(0, unrelated.Stops);
            Assert.False(unrelated.Deleted);
            Assert.Equal(0, owned.Starts);
            Assert.Equal(0, owned.Stops);
            Assert.Equal(0, owned.Deletes);
            Assert.False(owned.Deleted);
            Assert.Equal(0, stoppedSameSubnet.Stops);
            Assert.Equal(0, stoppedSameSubnet.Deletes);
            Assert.False(stoppedSameSubnet.Deleted);
            Assert.Equal(0, stoppedSameName.Stops);
            Assert.Equal(1, stoppedSameName.Deletes);
            Assert.True(stoppedSameName.Deleted);
            Assert.Contains(logs, line => line.Contains("WireGuardTunnel$office-vpn") && line.Contains("same IP subnet"));
            Assert.Contains(logs, line => line.Contains("removed 3 conflicting"));
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void ConflictScanReportsConflictsWithoutRemovingThem()
    {
        string dir = NewTempDir();
        try
        {
            var paths = new TunnelPaths(Path.Combine(dir, "data"));
            var targets = new TunnelConflictTargets();
            Assert.True(targets.AddConfig("pc-1", SampleConfig));
            const string official = "\"C:\\Program Files\\WireGuard\\wireguard.exe\" /tunnelservice \"C:\\Program Files\\WireGuard\\Data\\Configurations\\{0}.conf.dpapi\"";
            var scm = new FakeScm();
            FakeScm.Entry sameName = scm.Seed("WireGuardTunnel$pc-1", string.Format(official, "pc-1"));
            FakeScm.Entry sameSubnet = scm.Seed("WireGuardTunnel$office-vpn", string.Format(official, "office-vpn"));
            FakeScm.Entry unrelated = scm.Seed("WireGuardTunnel$other-vpn", string.Format(official, "other-vpn"));
            string ownedImage = CommandLine.Quote(HostExe) + " --tunnel-service " + CommandLine.Quote(paths.ConfigPath("pc-2"));
            FakeScm.Entry owned = scm.Seed("WireGuardTunnel$pc-2", ownedImage);
            FakeScm.Entry stoppedSameSubnet = scm.Seed("WireGuardTunnel$stopped-vpn", string.Format(official, "stopped-vpn"), TunnelStates.Stopped);

            Assert.True(Ipv4Subnet.TryParse("10.1.1.0/24", out Ipv4Subnet company));
            Assert.True(Ipv4Subnet.TryParse("10.9.9.0/24", out Ipv4Subnet otherSubnet));
            var adapterSubnets = new Dictionary<string, IReadOnlyList<Ipv4Subnet>>(StringComparer.OrdinalIgnoreCase)
            {
                ["office-vpn"] = new[] { company },
                ["pc-2"] = new[] { company },
                ["other-vpn"] = new[] { otherSubnet },
                ["stopped-vpn"] = new[] { company },
            };
            IReadOnlyList<Ipv4Subnet> ReadAdapters(string name) =>
                adapterSubnets.TryGetValue(name, out IReadOnlyList<Ipv4Subnet>? found) ? found : Array.Empty<Ipv4Subnet>();
            var logs = new List<string>();
            var cleaner = new TunnelConflictCleaner(scm, paths, targets, logs.Add, ReadAdapters,
                _ => Array.Empty<Ipv4Subnet>(), TimeSpan.FromSeconds(1));

            IReadOnlyList<TunnelConflict> conflicts = cleaner.FindConflicts();

            Assert.Equal(2, conflicts.Count);
            TunnelConflict nameConflict = Assert.Single(conflicts, c => c.ServiceName == "WireGuardTunnel$pc-1");
            Assert.Equal("pc-1", nameConflict.TunnelName);
            Assert.Equal(TunnelConflictReason.SameName, nameConflict.Reason);
            Assert.Equal("", nameConflict.Detail);
            Assert.True(nameConflict.Running);
            TunnelConflict subnetConflict = Assert.Single(conflicts, c => c.ServiceName == "WireGuardTunnel$office-vpn");
            Assert.Equal(TunnelConflictReason.SameSubnet, subnetConflict.Reason);
            Assert.Equal("10.1.1.0/24", subnetConflict.Detail);
            Assert.True(subnetConflict.Running);
            Assert.Equal(0, sameName.Stops + sameName.Deletes);
            Assert.Equal(0, sameSubnet.Stops + sameSubnet.Deletes);
            Assert.Equal(0, unrelated.Stops + unrelated.Deletes);
            Assert.Equal(0, owned.Stops + owned.Deletes);
            Assert.Equal(0, stoppedSameSubnet.Stops + stoppedSameSubnet.Deletes);
            Assert.False(sameName.Deleted);
            Assert.False(sameSubnet.Deleted);
            Assert.Empty(logs);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void ConflictCleanerUsesPlainConfigWhenAdapterIsUnavailable()
    {
        string dir = NewTempDir();
        try
        {
            var paths = new TunnelPaths(Path.Combine(dir, "data"));
            string plainConfigPath = Path.Combine(dir, "foreign.conf");
            string foreignConfig = SampleConfig
                .Replace("Address = 10.1.1.15/24", "Address = 10.7.7.20/24")
                .Replace("AllowedIPs = 10.1.1.0/24", "AllowedIPs = 10.7.7.0/24");
            File.WriteAllText(plainConfigPath, foreignConfig);
            var targets = new TunnelConflictTargets();
            Assert.True(targets.AddConfig("pc-1", foreignConfig.Replace("10.7.7.20/24", "10.7.7.15/24")));
            var scm = new FakeScm();
            FakeScm.Entry foreign = scm.Seed("WireGuardTunnel$plain-vpn",
                $"\"C:\\Program Files\\WireGuard\\wireguard.exe\" /service \"{plainConfigPath}\"");
            var cleaner = new TunnelConflictCleaner(scm, paths, targets, _ => { },
                _ => Array.Empty<Ipv4Subnet>(), stopTimeout: TimeSpan.FromSeconds(1));

            TunnelConflict detected = Assert.Single(cleaner.FindConflicts());
            Assert.Equal(TunnelConflictReason.SameSubnet, detected.Reason);
            Assert.Equal("10.7.7.0/24", detected.Detail);

            ConflictCleanupResult result = cleaner.Clean();

            Assert.Equal(1, result.Removed);
            Assert.Equal(1, foreign.Stops);
            Assert.True(foreign.Deleted);
        }
        finally
        {
            DeleteTempDir(dir);
        }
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
            FakeScm.Entry entry = scm.Services["BKTunnel$pc-1"];
            Assert.Equal(ServiceStates.AutoStart, entry.Spec.StartType);
            AssertTunnelHardening(entry);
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
            Assert.True(scm.Services["BKTunnel$pc-1"].Deleted);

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
            Assert.True(scm.Services["BKTunnel$pc-1"].Deleted);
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

            Assert.Equal(TunnelStates.Running, scm.Services["BKTunnel$pc-1"].State);
            Assert.Equal(1, scm.Services["BKTunnel$pc-1"].Starts);
            Assert.Equal(0, foreign.Starts);
            Assert.False(scm.Services.ContainsKey("BKTunnel$pc-3"));

            TunnelResponse list = manager.ListStatus();
            Assert.True(list.Ok);
            Assert.Equal(new[] { "pc-1", "pc-2", "pc-3" }, list.Tunnels!.Select(t => t.Name).ToArray());
            Assert.False(list.Tunnels![0].Foreign);
            Assert.Equal(TunnelStates.Running, list.Tunnels[0].State);
            Assert.True(list.Tunnels[1].Foreign);
            Assert.Equal(TunnelStates.NotFound, list.Tunnels[2].State);

            scm.Services["BKTunnel$pc-1"].State = TunnelStates.Stopped;
            manager.Reconcile();
            Assert.Equal(TunnelStates.Running, scm.Services["BKTunnel$pc-1"].State);
            Assert.Equal(2, scm.Services["BKTunnel$pc-1"].Starts);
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
            Assert.Equal(TunnelStates.Stopped, scm.Services["BKTunnel$pc-1"].State);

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
        Assert.False(File.Exists(tunnelPath), $"tunnel.dll should no longer be shipped in {dir}");
        Assert.True(File.Exists(driverPath), $"wireguard.dll missing from {dir}");
        Assert.True(NativeLibrary.TryLoad(driverPath, out IntPtr driver), $"could not load {driverPath}");
        foreach (string export in new[]
        {
            "WireGuardCreateAdapter", "WireGuardOpenAdapter", "WireGuardCloseAdapter",
            "WireGuardGetAdapterLUID", "WireGuardSetConfiguration", "WireGuardGetConfiguration",
            "WireGuardSetAdapterState", "WireGuardGetAdapterState", "WireGuardSetAdapterLogging",
            "WireGuardGetRunningDriverVersion", "WireGuardDeleteDriver",
        })
        {
            Assert.True(NativeLibrary.TryGetExport(driver, export, out _), $"wireguard.dll missing export {export}");
        }
        Assert.True(File.Exists(Path.Combine(dir, "third-party", "wireguard", "wireguard-windows", "COPYING")));
        Assert.True(File.Exists(Path.Combine(dir, "third-party", "wireguard", "wireguard-nt", "LICENSE.txt")));
    }

    [Fact]
    public void ServiceNamesUseBkPrefix()
    {
        var paths = new TunnelPaths(@"C:\ProgramData\BkCad\WireGuard");
        Assert.Equal("BKTunnelManager", TunnelPaths.ManagerServiceName);
        Assert.Equal("BkCadTunnelManager", TunnelPaths.LegacyManagerServiceName);
        Assert.Equal("BKTunnel$", TunnelPaths.TunnelServicePrefix);
        Assert.Equal("WireGuardTunnel$", TunnelPaths.LegacyTunnelServicePrefix);
        Assert.Equal("BKTunnel$pc-1", paths.ServiceName("pc-1"));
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
