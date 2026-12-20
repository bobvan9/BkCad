using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using BkCad.App.Erp;
using BkCad.Editor;
using BkCad.Tunnel;

namespace BkCad.Mail.Tests;

public sealed class WireGuardProvisionTests
{
    private const string Api = "https://erp.test";
    private const string Tok1 = "aaaaaaaaaaaaaaaaaaaa.bbbbbbbbbb.cccccccccc";
    private const string Tok2 = "dddddddddddddddddddd.eeeeeeeeee.ffffffffff";
    private const string Guid1 = "ebe020c3-9447-4403-aabd-6965912aaede";
    private const string Hw1 = "smbios-78e89c9c89b4951aaa14047c167aed71";

    private static readonly string[] Tunnels = ["hanxi.bk12-pc", "other-tunnel"];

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

    private static HttpResponseMessage Json(HttpStatusCode code, string json) => new(code)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Reply(int peerId, string name, string ip, bool created, bool adopted, string config) =>
        Json(HttpStatusCode.OK, new JsonObject
        {
            ["peerId"] = peerId,
            ["name"] = name,
            ["allowedIp"] = ip,
            ["created"] = created,
            ["adopted"] = adopted,
            ["config"] = config,
            ["gateway"] = "10.1.1.1",
        }.ToJsonString());

    private static ErpWireGuardClient NewClient(
        RoamTests.FakeErpHandler handler, string? token, Func<string, string?>? renew = null, List<string>? renewedFrom = null) =>
        new(new HttpClient(handler), Api,
            () => token,
            (rejected, _) =>
            {
                renewedFrom?.Add(rejected);
                return Task.FromResult(renew?.Invoke(rejected));
            });

    private static WireGuardMachineInfo Machine => new(Guid1, Hw1, "bk12-pc", Tunnels);

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bkcad_wg_tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteTempDir(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task ClientPostsMachineInfoWithTokenAndParsesReply()
    {
        var handler = new RoamTests.FakeErpHandler { Respond = _ => Reply(21, "bk12-pc", "10.1.1.15", true, false, SampleConfig) };
        var client = NewClient(handler, Tok1);

        var reply = await client.ProvisionAsync(Guid1, Hw1, "bk12-pc", Tunnels);

        var call = Assert.Single(handler.Calls);
        Assert.Equal("POST", call.Method);
        Assert.Equal("/WireGuard/Post/Client", call.Path);
        Assert.Equal(Tok1, call.Token);
        var body = JsonNode.Parse(call.Body)!.AsObject();
        Assert.Equal(Guid1, (string?)body["machineId"]);
        Assert.Equal(Hw1, (string?)body["hardwareId"]);
        Assert.Equal("bk12-pc", (string?)body["computerName"]);
        Assert.Equal(new[] { "hanxi.bk12-pc", "other-tunnel" },
            body["tunnelNames"]!.AsArray().Select(n => (string?)n).ToArray());
        Assert.Equal(21, reply.PeerId);
        Assert.Equal("bk12-pc", reply.Name);
        Assert.Equal("10.1.1.15", reply.AllowedIp);
        Assert.True(reply.Created);
        Assert.False(reply.Adopted);
        Assert.Equal(SampleConfig, reply.Config);
        Assert.Equal("10.1.1.1", reply.Gateway);
    }

    [Fact]
    public async Task ClientWithoutTokenIsNotSignedInAndSkipsNetwork()
    {
        var handler = new RoamTests.FakeErpHandler();
        var client = NewClient(handler, null);

        var ex = await Assert.ThrowsAsync<WireGuardApiException>(() => client.ProvisionAsync(Guid1, Hw1, "bk12-pc", Tunnels));

        Assert.Equal("not_signed_in", ex.Code);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task ClientRenewsExpiredTokenAndRetriesOnce()
    {
        int calls = 0;
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call => ++calls == 1
                ? Json(HttpStatusCode.Unauthorized, "")
                : Reply(3, "bk12-pc", "10.1.1.9", false, false, SampleConfig),
        };
        var renewedFrom = new List<string>();
        var client = NewClient(handler, Tok1, _ => Tok2, renewedFrom);

        var reply = await client.ProvisionAsync(Guid1, Hw1, "bk12-pc", Tunnels);

        Assert.Equal(3, reply.PeerId);
        Assert.Equal(new[] { Tok1 }, renewedFrom);
        Assert.Equal(2, handler.Calls.Count);
        Assert.Equal(Tok1, handler.Calls[0].Token);
        Assert.Equal(Tok2, handler.Calls[1].Token);
    }

    [Fact]
    public async Task ClientSurfacesServerErrorMessage()
    {
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = _ => Json(HttpStatusCode.BadRequest, "\"本机对应的 WireGuard 设备已被管理员禁用，请联系管理员。\""),
        };
        var client = NewClient(handler, Tok1);

        var ex = await Assert.ThrowsAsync<WireGuardApiException>(() => client.ProvisionAsync(Guid1, Hw1, "bk12-pc", Tunnels));

        Assert.Equal("erp_400", ex.Code);
        Assert.Equal("本机对应的 WireGuard 设备已被管理员禁用，请联系管理员。", ex.Message);
    }

    [Fact]
    public async Task CreatedWritesUtf8ConfigFileAndRepeatIsUnchanged()
    {
        var dir = NewTempDir();
        try
        {
            var handler = new RoamTests.FakeErpHandler { Respond = _ => Reply(21, "bk12-pc", "10.1.1.15", true, false, SampleConfig) };
            var provisioner = new WireGuardProvisioner(NewClient(handler, Tok1));

            var first = await provisioner.ProvisionAsync(Machine, dir);
            string expectedPath = Path.Combine(dir, "wireguard", "bk12-pc.conf");
            Assert.Equal(WireGuardProvisionStatus.Created, first.Status);
            Assert.Null(first.Tunnel);
            Assert.True(first.AutoNotify);
            Assert.Equal(21, first.PeerId);
            Assert.Equal("10.1.1.15", first.AllowedIp);
            Assert.Equal(expectedPath, first.FilePath);
            Assert.Contains(expectedPath, first.Message);
            Assert.Contains("bk12-pc", first.Message);
            byte[] bytes = File.ReadAllBytes(expectedPath);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "Config file must not have a BOM");
            Assert.Equal(SampleConfig, File.ReadAllText(expectedPath));
            Assert.False(File.Exists(expectedPath + ".tmp"));

            handler.Respond = _ => Reply(21, "bk12-pc", "10.1.1.15", false, false, SampleConfig);
            var second = await provisioner.ProvisionAsync(Machine, dir);
            Assert.Equal(WireGuardProvisionStatus.Unchanged, second.Status);
            Assert.False(second.AutoNotify);
            Assert.Equal(expectedPath, second.FilePath);
            Assert.Equal(SampleConfig, File.ReadAllText(expectedPath));
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public async Task ChangedConfigOrMissingFileIsUpdated()
    {
        var dir = NewTempDir();
        try
        {
            var handler = new RoamTests.FakeErpHandler { Respond = _ => Reply(21, "bk12-pc", "10.1.1.15", false, false, SampleConfig) };
            var provisioner = new WireGuardProvisioner(NewClient(handler, Tok1));

            // First sight of an ERP device registered elsewhere: the file is new locally.
            var first = await provisioner.ProvisionAsync(Machine, dir);
            Assert.Equal(WireGuardProvisionStatus.Updated, first.Status);
            Assert.True(first.AutoNotify);
            string path = first.FilePath;
            Assert.True(File.Exists(path));

            string changed = SampleConfig.Replace("PresharedKey = ", "PresharedKey = AAA");
            handler.Respond = _ => Reply(21, "bk12-pc", "10.1.1.15", false, false, changed);
            var second = await provisioner.ProvisionAsync(Machine, dir);
            Assert.Equal(WireGuardProvisionStatus.Updated, second.Status);
            Assert.Equal(changed, File.ReadAllText(path));

            // Line endings the server sends with CRLF match the LF file on disk.
            handler.Respond = _ => Reply(21, "bk12-pc", "10.1.1.15", false, false, changed.Replace("\n", "\r\n"));
            var third = await provisioner.ProvisionAsync(Machine, dir);
            Assert.Equal(WireGuardProvisionStatus.Unchanged, third.Status);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public async Task AdoptedDeviceWithoutConfigWritesNoFile()
    {
        var dir = NewTempDir();
        try
        {
            var handler = new RoamTests.FakeErpHandler { Respond = _ => Reply(12, "e2e-old-tunnel", "10.1.1.10", false, true, "") };
            var provisioner = new WireGuardProvisioner(NewClient(handler, Tok1));

            var result = await provisioner.ProvisionAsync(Machine, dir);

            Assert.Equal(WireGuardProvisionStatus.Adopted, result.Status);
            Assert.True(result.AutoNotify);
            Assert.Equal(12, result.PeerId);
            Assert.Equal("e2e-old-tunnel", result.Name);
            Assert.Equal("10.1.1.10", result.AllowedIp);
            Assert.Equal("", result.FilePath);
            Assert.Contains("e2e-old-tunnel", result.Message);
            Assert.False(Directory.Exists(Path.Combine(dir, "wireguard")));
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public async Task ExistingDeviceWithoutServerKeyIsManagedExternally()
    {
        var dir = NewTempDir();
        try
        {
            var handler = new RoamTests.FakeErpHandler { Respond = _ => Reply(12, "e2e-old-tunnel", "10.1.1.10", false, false, "") };
            var provisioner = new WireGuardProvisioner(NewClient(handler, Tok1));

            var result = await provisioner.ProvisionAsync(Machine, dir);

            Assert.Equal(WireGuardProvisionStatus.ManagedExternally, result.Status);
            Assert.False(result.AutoNotify);
            Assert.Equal("", result.FilePath);
            Assert.False(Directory.Exists(Path.Combine(dir, "wireguard")));
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public async Task SignedOutAndRejectedRequestsReportStatusWithoutWriting()
    {
        var dir = NewTempDir();
        try
        {
            var handler = new RoamTests.FakeErpHandler();
            var signedOut = new WireGuardProvisioner(NewClient(handler, null));
            var none = await signedOut.ProvisionAsync(Machine, dir);
            Assert.Equal(WireGuardProvisionStatus.NotSignedIn, none.Status);
            Assert.False(none.AutoNotify);
            Assert.Empty(handler.Calls);

            handler.Respond = _ => Json(HttpStatusCode.BadRequest, "\"设备名称不能为空。\"");
            var rejected = new WireGuardProvisioner(NewClient(handler, Tok1));
            var failed = await rejected.ProvisionAsync(Machine, dir);
            Assert.Equal(WireGuardProvisionStatus.Failed, failed.Status);
            Assert.False(failed.AutoNotify);
            Assert.Equal("设备名称不能为空。", failed.Message);

            handler.Respond = _ => throw new HttpRequestException("network down");
            var offline = new WireGuardProvisioner(NewClient(handler, Tok1));
            var unreachable = await offline.ProvisionAsync(Machine, dir);
            Assert.Equal(WireGuardProvisionStatus.Failed, unreachable.Status);
            Assert.False(Directory.Exists(Path.Combine(dir, "wireguard")));
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void ConfigFileNameIsSanitized()
    {
        Assert.Equal("bk12-pc", WireGuardProvisioner.SafeFileName("bk12-pc", 7));
        Assert.Equal("bk-12-01", WireGuardProvisioner.SafeFileName("bk/12:01", 7));
        Assert.Equal("peer-7", WireGuardProvisioner.SafeFileName("", 7));
        Assert.Equal("peer-7", WireGuardProvisioner.SafeFileName("  .  ", 7));
        Assert.Equal("peer-7", WireGuardProvisioner.SafeFileName("CON", 7));
        Assert.Equal("peer-7", WireGuardProvisioner.SafeFileName("nul", 7));
        Assert.Equal("a", WireGuardProvisioner.SafeFileName("a. ", 7));
        Assert.Equal(32, WireGuardProvisioner.SafeFileName(new string('x', 120), 7).Length);
        Assert.True(BkCad.Tunnel.TunnelName.IsValid(WireGuardProvisioner.SafeFileName("bk/12:01", 7)));
    }

    [Fact]
    public void HardwareFingerprintReadsSmbiosSystemUuid()
    {
        byte[] uuid = Convert.FromHexString("9C9CE878B4891A95AA14047C167AED71");
        byte[] raw = RawSmbios(
            SmbiosStructure(0, [], "Vendor", "BIOS"),
            SmbiosStructure(1, Type1Body(uuid), "Mfg", "Product", "1.0", "Serial"),
            SmbiosStructure(127, []));

        Assert.Equal(Hw1, HardwareFingerprint.Parse(raw));
    }

    [Fact]
    public void HardwareFingerprintRejectsPlaceholderOrMalformedTables()
    {
        byte[] uuid = Convert.FromHexString("9C9CE878B4891A95AA14047C167AED71");
        Assert.Equal("", HardwareFingerprint.Parse([]));
        Assert.Equal("", HardwareFingerprint.Parse(RawSmbios(SmbiosStructure(0, []))));
        Assert.Equal("", HardwareFingerprint.Parse(RawSmbios(SmbiosStructure(1, Type1Body(new byte[16])))));
        Assert.Equal("", HardwareFingerprint.Parse(RawSmbios(SmbiosStructure(1, Type1Body(Enumerable.Repeat((byte)0xFF, 16).ToArray())))));
        // System Information too short to hold a UUID.
        Assert.Equal("", HardwareFingerprint.Parse(RawSmbios(SmbiosStructure(1, new byte[19]))));

        // Declared table length exceeds the buffer.
        byte[] truncated = RawSmbios(SmbiosStructure(1, Type1Body(uuid)));
        BinaryPrimitives.WriteInt32LittleEndian(truncated.AsSpan(4, 4), truncated.Length);
        Assert.Equal("", HardwareFingerprint.Parse(truncated));

        // String set of an earlier structure is missing the double-NUL terminator.
        byte[] badStrings = [0, 4, 0, 0, (byte)'A', 0, (byte)'B'];
        byte[] rawBad = new byte[8 + badStrings.Length];
        BinaryPrimitives.WriteInt32LittleEndian(rawBad.AsSpan(4, 4), badStrings.Length);
        badStrings.CopyTo(rawBad, 8);
        Assert.Equal("", HardwareFingerprint.Parse(rawBad));
    }

    private static byte[] RawSmbios(params byte[][] structures)
    {
        int length = structures.Sum(s => s.Length);
        var raw = new byte[8 + length];
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(4, 4), length);
        int offset = 8;
        foreach (byte[] structure in structures)
        {
            structure.CopyTo(raw, offset);
            offset += structure.Length;
        }
        return raw;
    }

    private static byte[] SmbiosStructure(byte type, byte[] body, params string[] strings)
    {
        var bytes = new List<byte> { type, (byte)(4 + body.Length), 0, 0 };
        bytes.AddRange(body);
        if (strings.Length == 0)
        {
            bytes.Add(0);
            bytes.Add(0);
        }
        else
        {
            foreach (string text in strings)
            {
                bytes.AddRange(Encoding.ASCII.GetBytes(text));
                bytes.Add(0);
            }
            bytes.Add(0);
        }
        return bytes.ToArray();
    }

    private static byte[] Type1Body(byte[] uuid)
    {
        var body = new byte[20];
        uuid.CopyTo(body, 4);
        return body;
    }

    [Fact]
    public void MachineInfoReadsRegistryGuidHostNameAndTunnels()
    {
        var info = WireGuardMachine.Current();

        Assert.True(WireGuardMachine.IsValidId(info.MachineId), $"Invalid machine id: {info.MachineId}");
        Assert.Equal(info.MachineId.ToLowerInvariant(), info.MachineId);
        if (info.HardwareId.Length > 0)
        {
            Assert.True(info.HardwareId.StartsWith("smbios-", StringComparison.Ordinal), $"Unexpected hardware id: {info.HardwareId}");
            Assert.True(WireGuardMachine.IsValidId(info.HardwareId), $"Invalid hardware id: {info.HardwareId}");
            Assert.Equal(info.HardwareId.ToLowerInvariant(), info.HardwareId);
        }
        Assert.Equal(Environment.MachineName, info.ComputerName);
        Assert.NotNull(info.TunnelNames);
        foreach (string name in info.TunnelNames)
            Assert.False(name.StartsWith("WireGuardTunnel$", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MenuLabelAndNoticesHaveChineseText()
    {
        Assert.Equal("获取本机 WireGuard 配置", TranslationsZh.Map["Get WireGuard config for this PC"]);
        Assert.Equal("已为本机在 ERP 中登记 WireGuard 设备 {0}（{1}），配置已保存到 {2}。",
            TranslationsZh.Map["This PC is registered in ERP as WireGuard device {0} ({1}); the configuration was saved to {2}."]);
        Assert.Equal("WireGuard 配置已是最新（{0}，{1}）：{2}",
            TranslationsZh.Map["WireGuard configuration for {0} ({1}) is up to date: {2}"]);
        Assert.Equal("无法连接 ERP 服务器获取 WireGuard 配置，请检查网络后重试。",
            TranslationsZh.Map["Could not reach the ERP server to get the WireGuard configuration. Check the network and try again."]);
        Assert.Equal("重新连接 BkCad 隧道", TranslationsZh.Map["Reconnect BkCad WireGuard tunnel"]);
        Assert.Equal("断开 BkCad 隧道", TranslationsZh.Map["Disconnect BkCad WireGuard tunnel"]);
        Assert.Equal("BkCad 内置 WireGuard 隧道 {0} 已连接。",
            TranslationsZh.Map["BkCad built-in WireGuard tunnel {0} is connected."]);
        Assert.Equal("连接 BkCad WireGuard 隧道失败：{0}",
            TranslationsZh.Map["Could not connect the BkCad WireGuard tunnel: {0}"]);
    }

    private sealed class FakeTunnel : IWireGuardTunnelController
    {
        public List<(string Name, string Config)> Applied { get; } = new();
        public WireGuardTunnelApplyResult Next { get; set; } = new(WireGuardTunnelOutcome.Connected, "built-in tunnel connected.");
        public int Disconnects { get; private set; }

        public Task<WireGuardTunnelApplyResult> ApplyAsync(string name, string config, CancellationToken ct = default)
        {
            Applied.Add((name, config));
            return Task.FromResult(Next);
        }

        public Task<WireGuardTunnelDisconnectResult> DisconnectAllAsync(CancellationToken ct = default)
        {
            Disconnects++;
            return Task.FromResult(new WireGuardTunnelDisconnectResult(true, true, "disconnected."));
        }

        public Task<TunnelStateDto?> GetStatusAsync(string name, CancellationToken ct = default) =>
            Task.FromResult<TunnelStateDto?>(null);
    }

    [Fact]
    public async Task ProvisionAppliesConfigToBuiltInTunnel()
    {
        var dir = NewTempDir();
        try
        {
            var handler = new RoamTests.FakeErpHandler
            {
                Respond = _ => Reply(21, "bk/12:01", "10.1.1.15", true, false, SampleConfig),
            };
            var tunnel = new FakeTunnel();
            var provisioner = new WireGuardProvisioner(NewClient(handler, Tok1), tunnel);

            var result = await provisioner.ProvisionAsync(Machine, dir);

            Assert.Equal(WireGuardProvisionStatus.Created, result.Status);
            var applied = Assert.Single(tunnel.Applied);
            Assert.Equal("bk-12-01", applied.Name);
            Assert.Equal(SampleConfig, applied.Config);
            Assert.Equal(Path.Combine(dir, "wireguard", "bk-12-01.conf"), result.FilePath);
            Assert.NotNull(result.Tunnel);
            Assert.Equal(WireGuardTunnelOutcome.Connected, result.Tunnel!.Outcome);
            Assert.Contains("built-in tunnel connected.", result.Message);
            Assert.True(result.AutoNotify);

            handler.Respond = _ => Reply(21, "bk/12:01", "10.1.1.15", false, false, SampleConfig);
            tunnel.Next = new(WireGuardTunnelOutcome.AlreadyConnected, "already running.");
            var second = await provisioner.ProvisionAsync(Machine, dir);
            Assert.Equal(WireGuardProvisionStatus.Unchanged, second.Status);
            Assert.Equal(WireGuardTunnelOutcome.AlreadyConnected, second.Tunnel!.Outcome);
            Assert.Contains("already running.", second.Message);
            Assert.False(second.AutoNotify);
            Assert.Equal(2, tunnel.Applied.Count);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public async Task UnchangedConfigStillNotifiesWhenTunnelConnects()
    {
        var dir = NewTempDir();
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "wireguard"));
            File.WriteAllText(Path.Combine(dir, "wireguard", "bk12-pc.conf"), SampleConfig);
            var handler = new RoamTests.FakeErpHandler
            {
                Respond = _ => Reply(21, "bk12-pc", "10.1.1.15", false, false, SampleConfig),
            };
            var tunnel = new FakeTunnel { Next = new(WireGuardTunnelOutcome.Connected, "connected now.") };
            var provisioner = new WireGuardProvisioner(NewClient(handler, Tok1), tunnel);

            var result = await provisioner.ProvisionAsync(Machine, dir);

            Assert.Equal(WireGuardProvisionStatus.Unchanged, result.Status);
            Assert.True(result.AutoNotify);
            Assert.Equal("bk12-pc", Assert.Single(tunnel.Applied).Name);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public async Task ExternalOrUnavailableTunnelKeepsProvisioningResult()
    {
        var dir = NewTempDir();
        try
        {
            var handler = new RoamTests.FakeErpHandler
            {
                Respond = _ => Reply(21, "bk12-pc", "10.1.1.15", true, false, SampleConfig),
            };
            var tunnel = new FakeTunnel { Next = new(WireGuardTunnelOutcome.External, "existing WireGuard tunnel is in use.") };
            var provisioner = new WireGuardProvisioner(NewClient(handler, Tok1), tunnel);

            var created = await provisioner.ProvisionAsync(Machine, dir);
            Assert.Equal(WireGuardProvisionStatus.Created, created.Status);
            Assert.Equal(WireGuardTunnelOutcome.External, created.Tunnel!.Outcome);
            Assert.Contains("existing WireGuard tunnel is in use.", created.Message);
            Assert.True(created.AutoNotify);

            handler.Respond = _ => Reply(21, "bk12-pc", "10.1.1.15", false, false, SampleConfig);
            tunnel.Next = new(WireGuardTunnelOutcome.Unavailable, "tunnel service is unavailable.");
            var unchanged = await provisioner.ProvisionAsync(Machine, dir);
            Assert.Equal(WireGuardProvisionStatus.Unchanged, unchanged.Status);
            Assert.Equal(WireGuardTunnelOutcome.Unavailable, unchanged.Tunnel!.Outcome);
            Assert.Contains("tunnel service is unavailable.", unchanged.Message);
            Assert.False(unchanged.AutoNotify);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }
}
