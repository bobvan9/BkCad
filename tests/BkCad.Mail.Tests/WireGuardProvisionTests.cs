using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using BkCad.App.Erp;
using BkCad.Editor;

namespace BkCad.Mail.Tests;

public sealed class WireGuardProvisionTests
{
    private const string Api = "https://erp.test";
    private const string Tok1 = "aaaaaaaaaaaaaaaaaaaa.bbbbbbbbbb.cccccccccc";
    private const string Tok2 = "dddddddddddddddddddd.eeeeeeeeee.ffffffffff";
    private const string Guid1 = "ebe020c3-9447-4403-aabd-6965912aaede";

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

    private static WireGuardMachineInfo Machine => new(Guid1, "bk12-pc", Tunnels);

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

        var reply = await client.ProvisionAsync(Guid1, "bk12-pc", Tunnels);

        var call = Assert.Single(handler.Calls);
        Assert.Equal("POST", call.Method);
        Assert.Equal("/WireGuard/Post/Client", call.Path);
        Assert.Equal(Tok1, call.Token);
        var body = JsonNode.Parse(call.Body)!.AsObject();
        Assert.Equal(Guid1, (string?)body["machineId"]);
        Assert.Equal("bk12-pc", (string?)body["computerName"]);
        Assert.Equal(new[] { "hanxi.bk12-pc", "other-tunnel" },
            body["tunnelNames"]!.AsArray().Select(n => (string?)n).ToArray());
        Assert.Equal(21, reply.PeerId);
        Assert.Equal("bk12-pc", reply.Name);
        Assert.Equal("10.1.1.15", reply.AllowedIp);
        Assert.True(reply.Created);
        Assert.False(reply.Adopted);
        Assert.Equal(SampleConfig, reply.Config);
    }

    [Fact]
    public async Task ClientWithoutTokenIsNotSignedInAndSkipsNetwork()
    {
        var handler = new RoamTests.FakeErpHandler();
        var client = NewClient(handler, null);

        var ex = await Assert.ThrowsAsync<WireGuardApiException>(() => client.ProvisionAsync(Guid1, "bk12-pc", Tunnels));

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

        var reply = await client.ProvisionAsync(Guid1, "bk12-pc", Tunnels);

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

        var ex = await Assert.ThrowsAsync<WireGuardApiException>(() => client.ProvisionAsync(Guid1, "bk12-pc", Tunnels));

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
        Assert.Equal("bk_12_01", WireGuardProvisioner.SafeFileName("bk/12:01", 7));
        Assert.Equal("peer-7", WireGuardProvisioner.SafeFileName("", 7));
        Assert.Equal("peer-7", WireGuardProvisioner.SafeFileName("  .  ", 7));
        Assert.Equal("peer-7", WireGuardProvisioner.SafeFileName("CON", 7));
        Assert.Equal("peer-7", WireGuardProvisioner.SafeFileName("nul", 7));
        Assert.Equal("a", WireGuardProvisioner.SafeFileName("a. ", 7));
        Assert.Equal(80, WireGuardProvisioner.SafeFileName(new string('x', 120), 7).Length);
    }

    [Fact]
    public void MachineInfoReadsRegistryGuidHostNameAndTunnels()
    {
        var info = WireGuardMachine.Current();

        Assert.True(WireGuardMachine.IsValidId(info.MachineId), $"Invalid machine id: {info.MachineId}");
        Assert.Equal(info.MachineId.ToLowerInvariant(), info.MachineId);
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
    }
}
