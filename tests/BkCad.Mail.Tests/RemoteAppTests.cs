using System.IO.Pipes;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using BkCad.App;
using BkCad.App.Chrome;
using BkCad.App.Remote;
using BkCad.Editor;
using BkCad.Remote;

namespace BkCad.Mail.Tests;

public sealed class RemoteAppTests
{
    private const string Api = "https://erp.test";
    private const string Tok1 = "aaaaaaaaaaaaaaaaaaaa.bbbbbbbbbb.cccccccccc";
    private const string Tok2 = "dddddddddddddddddddd.eeeeeeeeee.ffffffffff";
    private const string Password = "Passw0rdTest";
    private const string MachineId = "ebe020c3-9447-4403-aabd-6965912aaede";
    private const string HardwareId = "smbios-78e89c9c89b4951aaa14047c167aed71";
    private const string RustDeskId = "123456789";

    private static readonly RemoteMachineInfo Machine = new(MachineId, HardwareId, "BK12-PC");

    private sealed class EnglishScope : IDisposable
    {
        private readonly Lang _old = Loc.Current;

        public EnglishScope() => Loc.Set(Lang.En);

        public void Dispose() => Loc.Set(_old);
    }

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "bkremote-app-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteTempDir(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static string NewPipeName() => "bkcad-remote-test-" + Guid.NewGuid().ToString("N");

    private sealed class DataDirScope : IDisposable
    {
        private readonly string? _old = Environment.GetEnvironmentVariable("BKCad_DATA");
        private readonly string _dir = NewTempDir();

        public DataDirScope() => Environment.SetEnvironmentVariable("BKCad_DATA", _dir);

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", _old);
            DeleteTempDir(_dir);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string json) => new(code)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage JsonOk(JsonObject body) => Json(HttpStatusCode.OK, body.ToJsonString());

    private static HttpResponseMessage HostsOk(bool isAdmin, params JsonObject[] rows) => JsonOk(new JsonObject
    {
        ["hosts"] = new JsonArray(rows),
        ["isAdmin"] = isAdmin,
        ["server"] = TestRemoteConfig.Server,
        ["serverKey"] = TestRemoteConfig.ServerKey,
    });

    private static ErpRemoteClient NewErp(RoamTests.FakeErpHandler handler, string? token,
        Func<string, string?>? renew = null, List<string>? renewedFrom = null) =>
        new(new HttpClient(handler), Api,
            () => token,
            (rejected, _) =>
            {
                renewedFrom?.Add(rejected);
                return Task.FromResult(renew?.Invoke(rejected));
            });

    private static RemoteHostClient NewHostClient(string pipeName) =>
        new(pipeName, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5));

    private static JsonObject OwnHostJson(bool hidden = false, bool isFixed = false, bool locked = false) => new()
    {
        ["id"] = 7,
        ["rustDeskId"] = RustDeskId,
        ["name"] = "bk12-pc",
        ["computerName"] = "BK12-PC",
        ["platform"] = "windows",
        ["ownerUserId"] = 1,
        ["ownerUsername"] = "bob",
        ["remoteEnabled"] = true,
        ["canControl"] = true,
        ["online"] = true,
        ["lastSeenAt"] = "2026-12-20T08:00:00Z",
        ["note"] = "Office PC",
        ["password"] = Password,
        ["isOwn"] = true,
        ["hidden"] = hidden,
        ["isFixed"] = isFixed,
        ["locked"] = locked,
    };

    private static JsonObject OtherHostJson() => new()
    {
        ["id"] = 12,
        ["rustDeskId"] = "987654321",
        ["name"] = "lab-linux",
        ["computerName"] = "LAB-01",
        ["platform"] = "linux",
        ["ownerUserId"] = 3,
        ["ownerUsername"] = "alice",
        ["remoteEnabled"] = true,
        ["canControl"] = false,
        ["online"] = false,
        ["lastSeenAt"] = null,
        ["note"] = "",
        ["password"] = "",
        ["isOwn"] = false,
        ["hidden"] = false,
    };

    private static JsonObject RegisterBody(string password = Password, bool created = true, bool reassigned = false,
        int hostId = 7) => new()
    {
        ["hostId"] = hostId,
        ["name"] = "bk12-pc",
        ["computerName"] = "BK12-PC",
        ["rustDeskId"] = RustDeskId,
        ["platform"] = "windows",
        ["remoteEnabled"] = true,
        ["canControl"] = true,
        ["password"] = password,
        ["isAdmin"] = true,
        ["ownerUsername"] = "bob",
        ["server"] = TestRemoteConfig.Server,
        ["serverKey"] = TestRemoteConfig.ServerKey,
        ["created"] = created,
        ["reassigned"] = reassigned,
    };

    private static RemoteResponse StatusOk(string rustDeskId, bool configured = false, string stamp = "",
        string viewerExe = "") => new()
    {
        Ok = true,
        Status = new RemoteStatusDto
        {
            State = "running",
            Ready = true,
            RustDeskId = rustDeskId,
            Server = TestRemoteConfig.Server,
            Configured = configured,
            ConfigStamp = stamp,
            ServerRunning = true,
            ViewerExe = viewerExe,
        },
    };

    /// <summary>Single-instance named pipe server answering one JSON request line per connection.</summary>
    private sealed class FakePipeHost : IDisposable
    {
        private readonly NamedPipeServerStream _pipe;
        private readonly CancellationTokenSource _cts = new();
        private readonly Func<RemoteRequest, RemoteResponse> _handle;
        private readonly List<RemoteRequest> _requests = new();
        private readonly Task _loop;
        private bool _disposed;

        public FakePipeHost(string pipeName, Func<RemoteRequest, RemoteResponse> handle)
        {
            _handle = handle;
            _pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            _loop = RunAsync();
        }

        public IReadOnlyList<RemoteRequest> Requests
        {
            get { lock (_requests) return _requests.ToList(); }
        }

        private async Task RunAsync()
        {
            var utf8 = new UTF8Encoding(false);
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    await _pipe.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                    using var reader = new StreamReader(_pipe, utf8, detectEncodingFromByteOrderMarks: false, 4096,
                        leaveOpen: true);
                    string? line = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                    RemoteResponse response;
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        response = new RemoteResponse
                        {
                            Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "empty request",
                        };
                    }
                    else
                    {
                        var request = RemoteProtocol.Deserialize<RemoteRequest>(line!)!;
                        lock (_requests) _requests.Add(request);
                        response = _handle(request);
                    }
                    byte[] payload = utf8.GetBytes(RemoteProtocol.Serialize(response) + "\n");
                    await _pipe.WriteAsync(payload, _cts.Token).ConfigureAwait(false);
                    await _pipe.FlushAsync(_cts.Token).ConfigureAwait(false);
                    _pipe.WaitForPipeDrain();
                    _pipe.Disconnect();
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
                // Shutting down.
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _cts.Cancel();
            try { _pipe.Dispose(); } catch (ObjectDisposedException) { }
            try { _loop.Wait(2000); } catch (AggregateException) { }
            _cts.Dispose();
        }
    }

    [Fact]
    public async Task GetHostsParsesOwnAndOtherRows()
    {
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call =>
            {
                Assert.Equal("GET", call.Method);
                Assert.Equal("/Remote/Get/Hosts", call.Path);
                Assert.Equal(Tok1, call.Token);
                return JsonOk(new JsonObject
                {
                    ["hosts"] = new JsonArray(OwnHostJson(isFixed: true, locked: true), OtherHostJson()),
                    ["isAdmin"] = true,
                    ["server"] = TestRemoteConfig.Server,
                    ["serverKey"] = TestRemoteConfig.ServerKey,
                });
            },
        };

        var reply = await NewErp(handler, Tok1).GetHostsAsync();

        Assert.True(reply.IsAdmin);
        Assert.Equal(TestRemoteConfig.Server, reply.Server);
        Assert.Equal(TestRemoteConfig.ServerKey, reply.ServerKey);
        Assert.Equal(2, reply.Hosts.Count);

        var own = reply.Hosts[0];
        Assert.Equal(7, own.Id);
        Assert.Equal(RustDeskId, own.RustDeskId);
        Assert.Equal("bk12-pc", own.Name);
        Assert.Equal("BK12-PC", own.ComputerName);
        Assert.True(own.IsOwn);
        Assert.True(own.IsWindows);
        Assert.Equal("Windows", own.PlatformLabel);
        Assert.True(own.RemoteEnabled);
        Assert.True(own.CanControl);
        Assert.True(own.Online);
        Assert.Equal(new DateTime(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc), own.LastSeenAt!.Value.ToUniversalTime());
        Assert.Equal("Office PC", own.Note);
        Assert.Equal(Password, own.Password);
        Assert.False(own.Hidden);
        Assert.True(own.IsFixed);
        Assert.True(own.Locked);

        var other = reply.Hosts[1];
        Assert.Equal(12, other.Id);
        Assert.False(other.IsOwn);
        Assert.False(other.IsFixed);
        Assert.False(other.Locked);
        Assert.False(other.IsWindows);
        Assert.Equal("Linux", other.PlatformLabel);
        Assert.False(other.CanControl);
        Assert.False(other.Online);
        Assert.Null(other.LastSeenAt);
        Assert.Equal("alice", other.OwnerUsername);
    }

    [Fact]
    public async Task RegisterPostsMachineInfoAndParsesReply()
    {
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = _ => JsonOk(RegisterBody(created: false, reassigned: true)),
        };

        var reply = await NewErp(handler, Tok1).RegisterAsync(Machine, RustDeskId, "1.0.0.0");

        var call = Assert.Single(handler.Calls);
        Assert.Equal("POST", call.Method);
        Assert.Equal("/Remote/Post/Register", call.Path);
        Assert.Equal(Tok1, call.Token);
        var body = JsonNode.Parse(call.Body)!.AsObject();
        Assert.Equal(MachineId, (string?)body["machineId"]);
        Assert.Equal(HardwareId, (string?)body["hardwareId"]);
        Assert.Equal("BK12-PC", (string?)body["computerName"]);
        Assert.Equal("windows", (string?)body["platform"]);
        Assert.Equal(RustDeskId, (string?)body["rustDeskId"]);
        Assert.Equal("1.0.0.0", (string?)body["version"]);

        Assert.Equal(7, reply.HostId);
        Assert.Equal("bk12-pc", reply.Name);
        Assert.Equal(Password, reply.Password);
        Assert.True(reply.IsAdmin);
        Assert.Equal("bob", reply.OwnerUsername);
        Assert.Equal(TestRemoteConfig.Server, reply.Server);
        Assert.Equal(TestRemoteConfig.ServerKey, reply.ServerKey);
        Assert.False(reply.Created);
        Assert.True(reply.Reassigned);
    }

    [Fact]
    public async Task ClientWithoutTokenIsNotSignedInAndSkipsNetwork()
    {
        var handler = new RoamTests.FakeErpHandler();
        var client = NewErp(handler, null);

        var ex = await Assert.ThrowsAsync<RemoteApiException>(() => client.GetHostsAsync());

        Assert.Equal("not_signed_in", ex.Code);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task ClientRenewsExpiredTokenAndRetriesWithTheSameBody()
    {
        int calls = 0;
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = _ => ++calls == 1
                ? Json(HttpStatusCode.Unauthorized, "")
                : JsonOk(OwnHostJson(hidden: true)),
        };
        var renewed = new List<string>();
        var client = NewErp(handler, Tok1, _ => Tok2, renewed);

        var reply = await client.UpdateHostVisibilityAsync(7, true);

        Assert.True(reply.Hidden);
        Assert.Equal(new[] { Tok1 }, renewed);
        Assert.Equal(2, handler.Calls.Count);
        Assert.Equal(Tok1, handler.Calls[0].Token);
        Assert.Equal(Tok2, handler.Calls[1].Token);
        Assert.Equal("POST", handler.Calls[1].Method);
        Assert.Equal("/Remote/Patch/HostVisibility", handler.Calls[1].Path);
        Assert.Equal(handler.Calls[0].Body, handler.Calls[1].Body);
        Assert.True((bool)JsonNode.Parse(handler.Calls[1].Body)!["hidden"]!);
    }

    [Fact]
    public async Task UpdateHostVisibilityPostsIdAndHiddenAndParsesRow()
    {
        JsonObject? sent = null;
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call =>
            {
                sent = JsonNode.Parse(call.Body)!.AsObject();
                return JsonOk(OwnHostJson(hidden: true));
            },
        };
        var client = NewErp(handler, Tok1);

        var row = await client.UpdateHostVisibilityAsync(7, true);

        var call = Assert.Single(handler.Calls);
        Assert.Equal("POST", call.Method);
        Assert.Equal("/Remote/Patch/HostVisibility", call.Path);
        Assert.Equal(Tok1, call.Token);
        Assert.Equal(7, (int)sent!["id"]!);
        Assert.True((bool)sent["hidden"]!);
        Assert.Equal(7, row.Id);
        Assert.True(row.IsOwn);
        Assert.True(row.Hidden);
    }

    [Fact]
    public async Task ClientReportsExpiredSessionWhenRenewalFails()
    {
        var handler = new RoamTests.FakeErpHandler { Respond = _ => Json(HttpStatusCode.Unauthorized, "") };
        var client = NewErp(handler, Tok1, _ => null);

        var ex = await Assert.ThrowsAsync<RemoteApiException>(() => client.GetHostsAsync());

        Assert.Equal("unauthorized", ex.Code);
        Assert.Single(handler.Calls);
    }

    [Fact]
    public async Task ServerErrorStringBecomesRemoteApiException()
    {
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = _ => Json(HttpStatusCode.BadRequest, "\"Host id already bound.\""),
        };

        var ex = await Assert.ThrowsAsync<RemoteApiException>(
            () => NewErp(handler, Tok1).HeartbeatAsync(7, RustDeskId));

        Assert.Equal("erp_400", ex.Code);
        Assert.Equal("Host id already bound.", ex.Message);
    }

    [Fact]
    public async Task HeartbeatPostsHostIdAndRustDeskId()
    {
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = _ => JsonOk(new JsonObject
            {
                ["hostId"] = 7,
                ["remoteEnabled"] = false,
                ["canControl"] = false,
                ["lastSeenAt"] = "2026-12-20T09:30:00Z",
            }),
        };

        var reply = await NewErp(handler, Tok1).HeartbeatAsync(7, RustDeskId);

        var call = Assert.Single(handler.Calls);
        Assert.Equal("POST", call.Method);
        Assert.Equal("/Remote/Post/Heartbeat", call.Path);
        var body = JsonNode.Parse(call.Body)!.AsObject();
        Assert.Equal(7, (int)body["hostId"]!);
        Assert.Equal(RustDeskId, (string?)body["rustDeskId"]);
        Assert.Equal(7, reply.HostId);
        Assert.False(reply.RemoteEnabled);
        Assert.False(reply.CanControl);
        Assert.Equal(new DateTime(2026, 12, 20, 9, 30, 0, DateTimeKind.Utc), reply.LastSeenAt!.Value.ToUniversalTime());
    }

    [Fact]
    public async Task UpdateHostSendsOnlyProvidedFieldsAndParsesRow()
    {
        JsonObject? sent = null;
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call =>
            {
                sent = JsonNode.Parse(call.Body)!.AsObject();
                return JsonOk(new JsonObject
                {
                    ["id"] = 12,
                    ["rustDeskId"] = "987654321",
                    ["name"] = "Rename",
                    ["computerName"] = "LAB-01",
                    ["platform"] = "linux",
                    ["ownerUserId"] = 3,
                    ["ownerUsername"] = "alice",
                    ["remoteEnabled"] = false,
                    ["canControl"] = false,
                    ["online"] = true,
                    ["lastSeenAt"] = "2026-12-20T08:00:00Z",
                    ["note"] = "Lab PC",
                    ["password"] = "",
                    ["isOwn"] = false,
                    ["hidden"] = false,
                });
            },
        };
        var client = NewErp(handler, Tok1);

        var row = await client.UpdateHostAsync(12, false, "Rename", "Lab PC");

        var call = Assert.Single(handler.Calls);
        Assert.Equal("POST", call.Method);
        Assert.Equal("/Remote/Patch/Host", call.Path);
        Assert.Equal(12, (int)sent!["id"]!);
        Assert.False((bool)sent["remoteEnabled"]!);
        Assert.Equal("Rename", (string?)sent["name"]);
        Assert.Equal("Lab PC", (string?)sent["note"]);
        Assert.Equal(12, row.Id);
        Assert.Equal("Rename", row.Name);
        Assert.False(row.IsWindows);
        Assert.Equal("Linux", row.PlatformLabel);
        Assert.False(row.RemoteEnabled);
        Assert.False(row.CanControl);
        Assert.True(row.Online);
        Assert.Equal("Lab PC", row.Note);
        Assert.False(row.IsOwn);

        await client.UpdateHostAsync(12, null, null, null);

        Assert.Equal(2, handler.Calls.Count);
        var second = JsonNode.Parse(handler.Calls[1].Body)!.AsObject();
        Assert.Equal(12, (int)second["id"]!);
        Assert.False(second.ContainsKey("remoteEnabled"));
        Assert.False(second.ContainsKey("name"));
        Assert.False(second.ContainsKey("note"));
    }

    [Fact]
    public async Task HostClientSendsCommandsAndParsesStatus()
    {
        string pipe = NewPipeName();
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Ping => new RemoteResponse { Ok = true },
            RemoteCommands.Status => StatusOk(RustDeskId),
            _ => new RemoteResponse
            {
                Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected command",
            },
        });
        var client = NewHostClient(pipe);

        var ping = await client.PingAsync();
        var status = await client.StatusAsync();

        Assert.True(ping.Ok);
        Assert.True(status.Ok);
        Assert.NotNull(status.Status);
        Assert.Equal(RustDeskId, status.Status!.RustDeskId);
        Assert.Equal(TestRemoteConfig.Server, status.Status.Server);
        Assert.Equal(new[] { RemoteCommands.Ping, RemoteCommands.Status },
            server.Requests.Select(r => r.Command).ToArray());
    }

    [Fact]
    public async Task HostClientSurfacesServiceErrorsAndTimeouts()
    {
        string pipe = NewPipeName();
        using var server = new FakePipeHost(pipe, _ => new RemoteResponse
        {
            Ok = false, Code = RemoteErrorCodes.ServiceError, Error = "host exploded",
        });
        var reply = await NewHostClient(pipe).StatusAsync();
        Assert.False(reply.Ok);
        Assert.False(reply.Unavailable);
        Assert.Equal(RemoteErrorCodes.ServiceError, reply.Code);
        Assert.Equal("host exploded", reply.Message);

        string missing = NewPipeName();
        var absent = new RemoteHostClient(missing, TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(1));
        var unavailable = await absent.PingAsync();
        Assert.True(unavailable.Unavailable);
        Assert.Equal(RemoteErrorCodes.Unavailable, unavailable.Code);
        Assert.NotEmpty(unavailable.Message);
    }

    [Fact]
    public void SharedHostClientUsesNonZeroTimeouts()
    {
        var type = typeof(RemoteHostClient);
        var connect = (TimeSpan)type.GetField("_connectTimeout", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(RemoteHostClient.Shared)!;
        var exchange = (TimeSpan)type.GetField("_exchangeTimeout", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(RemoteHostClient.Shared)!;
        Assert.True(connect > TimeSpan.Zero);
        Assert.True(exchange > TimeSpan.Zero);
    }

    [Fact]
    public void LocalHostMatchesOnlyTheCurrentMachinesRustDeskId()
    {
        var own = new RemoteHostRowDto(7, RustDeskId, "bk12-pc", "BK12-PC", "windows", 1, "bob",
            true, true, true, null, "", Password, true, false);

        Assert.True(RemoteHostListControl.IsLocalHost(own, RustDeskId));
        Assert.True(RemoteHostListControl.IsLocalHost(own, " " + RustDeskId + " "));
        Assert.False(RemoteHostListControl.IsLocalHost(own, "987654321"));
        Assert.False(RemoteHostListControl.IsLocalHost(own, ""));
        Assert.False(RemoteHostListControl.IsLocalHost(own, null));
        Assert.False(RemoteHostListControl.IsLocalHost(own with { RustDeskId = "987654321" }, RustDeskId));
    }

    [Fact]
    public void ConnectIsDisabledWhenHostIsOfflineOrControlIsOff()
    {
        var row = new RemoteHostRowDto(7, RustDeskId, "bob-pc", "BOB-PC", "windows", 1, "bob",
            true, true, true, null, "", Password, true, false);

        Assert.True(RemoteHostListControl.CanConnect(row));
        Assert.False(RemoteHostListControl.CanConnect(row with { Online = false }));
        Assert.False(RemoteHostListControl.CanConnect(row with { CanControl = false }));
        Assert.False(RemoteHostListControl.CanConnect(row with { CanControl = false, Online = false }));
    }

    [Fact]
    public void RegistrationResultMessageAlwaysHasFallbackText()
    {
        using var lang = new EnglishScope();
        var registered = new RemoteProvisionResult(RemoteProvisionStatus.Registered,
            "This PC was registered as remote host bk12-pc.");

        Assert.Equal("This PC was registered as remote host bk12-pc.",
            RemoteWorkspace.RegistrationResultMessage(registered));
        Assert.Equal("This PC is registered as a remote host.",
            RemoteWorkspace.RegistrationResultMessage(registered with { Message = "" }));
        Assert.Equal("Could not register this PC as a remote host.",
            RemoteWorkspace.RegistrationResultMessage(
                new RemoteProvisionResult(RemoteProvisionStatus.Failed, " ")));
        Assert.Equal("Could not register this PC as a remote host.",
            RemoteWorkspace.RegistrationResultMessage(null));
    }

    [Fact]
    public async Task ProvisionerResolvesLocalRustDeskIdFromHostServiceBeforeRegistration()
    {
        using var lang = new EnglishScope();
        string pipe = NewPipeName();
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        var provisioner = new RemoteHostProvisioner(NewHostClient(pipe), NewErp(new RoamTests.FakeErpHandler(), Tok1),
            () => Machine, () => "");

        Assert.Equal("", provisioner.RustDeskId);
        Assert.Equal(RustDeskId, await provisioner.ResolveLocalRustDeskIdAsync());
        Assert.Equal(RustDeskId, provisioner.RustDeskId);
        Assert.Equal(RustDeskId, await provisioner.ResolveLocalRustDeskIdAsync());
        Assert.Equal(new[] { RemoteCommands.Status }, server.Requests.Select(r => r.Command).ToArray());
    }

    [Fact]
    public async Task ProvisionerResolvesLocalRustDeskIdFromGetIdWhenStatusIsNotReady()
    {
        using var lang = new EnglishScope();
        string pipe = NewPipeName();
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk("", configured: false),
            RemoteCommands.GetId => StatusOk(RustDeskId),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        var provisioner = new RemoteHostProvisioner(NewHostClient(pipe), NewErp(new RoamTests.FakeErpHandler(), Tok1),
            () => Machine, () => "");

        Assert.Equal(RustDeskId, await provisioner.ResolveLocalRustDeskIdAsync());
        Assert.Equal(RustDeskId, provisioner.RustDeskId);
        Assert.Equal(new[] { RemoteCommands.Status, RemoteCommands.GetId },
            server.Requests.Select(r => r.Command).ToArray());
    }

    [Fact]
    public async Task ProvisionerFallsBackToLocalRuntimeWhenHostServiceCannotReportId()
    {
        using var lang = new EnglishScope();
        string pipe = NewPipeName();
        string viewerExe = Path.Combine("C:", "BkCad", "Remote", "runtime", "legacy", "BkRemote.exe");
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk("", configured: false, viewerExe: viewerExe),
            RemoteCommands.GetId => new RemoteResponse
            {
                Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "Unknown command 'getId'.",
            },
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        string? preferred = null;
        int runtimeReads = 0;
        var provisioner = new RemoteHostProvisioner(NewHostClient(pipe), NewErp(new RoamTests.FakeErpHandler(), Tok1),
            () => Machine, () => "", (exe, _) =>
            {
                preferred = exe;
                runtimeReads++;
                return Task.FromResult(RustDeskId);
            });

        Assert.Equal(RustDeskId, await provisioner.ResolveLocalRustDeskIdAsync());
        Assert.Equal(viewerExe, preferred);
        Assert.Equal(1, runtimeReads);
        Assert.Equal(RustDeskId, provisioner.RustDeskId);
        Assert.Equal(RustDeskId, await provisioner.ResolveLocalRustDeskIdAsync());
        Assert.Equal(1, runtimeReads);
        Assert.Equal(new[] { RemoteCommands.Status, RemoteCommands.GetId },
            server.Requests.Select(r => r.Command).ToArray());
    }

    [Fact]
    public async Task ProvisionRegistersConfiguresHostAndWritesViewerConfig()
    {
        using var lang = new EnglishScope();
        string dir = NewTempDir();
        string pipe = NewPipeName();
        string configDir = Path.Combine(dir, "viewer-config");
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call => call.Path == "/Remote/Post/Register"
                ? JsonOk(RegisterBody())
                : new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId),
            RemoteCommands.Configure => StatusOk(RustDeskId, configured: true),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        try
        {
            var result = await RemoteHostProvisioner.ProvisionAsync(Machine, NewHostClient(pipe),
                NewErp(handler, Tok1), configDir);

            Assert.Equal(RemoteProvisionStatus.Registered, result.Status);
            Assert.True(result.Created);
            Assert.False(result.Reassigned);
            Assert.True(result.AutoNotify);
            Assert.Equal(7, result.HostId);
            Assert.Equal("bk12-pc", result.HostName);
            Assert.Equal(RustDeskId, result.RustDeskId);
            Assert.Equal("bob", result.OwnerUsername);
            Assert.True(result.IsAdmin);
            Assert.True(result.RemoteEnabled);
            Assert.True(result.CanControl);
            Assert.Equal(TestRemoteConfig.Server, result.Server);
            Assert.Equal(TestRemoteConfig.ServerKey, result.ServerKey);
            Assert.Equal("This PC was registered as remote host bk12-pc.", result.Message);

            var register = Assert.Single(handler.Calls);
            Assert.Equal("POST", register.Method);
            Assert.Equal("/Remote/Post/Register", register.Path);
            Assert.Equal(Tok1, register.Token);
            var body = JsonNode.Parse(register.Body)!.AsObject();
            Assert.Equal(MachineId, (string?)body["machineId"]);
            Assert.Equal(HardwareId, (string?)body["hardwareId"]);
            Assert.Equal("BK12-PC", (string?)body["computerName"]);
            Assert.Equal("windows", (string?)body["platform"]);
            Assert.Equal(RustDeskId, (string?)body["rustDeskId"]);

            Assert.Equal(new[] { RemoteCommands.Status, RemoteCommands.Configure },
                server.Requests.Select(r => r.Command).ToArray());
            var configure = server.Requests[1];
            Assert.Equal(Password, configure.Password);
            Assert.Equal(TestRemoteConfig.Server, configure.Server);
            Assert.Equal(TestRemoteConfig.Server, configure.Relay);
            Assert.Equal(TestRemoteConfig.ServerKey, configure.Key);

            string viewerOptions = File.ReadAllText(Path.Combine(configDir, RemotePaths.OptionsFileName));
            Assert.Contains("custom-rendezvous-server = '203.0.113.10'", viewerOptions);
            Assert.Contains("relay-server = '203.0.113.10'", viewerOptions);
            Assert.Contains("key = '" + TestRemoteConfig.ServerKey + "'", viewerOptions);
            Assert.DoesNotContain("approve-mode", viewerOptions);
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public async Task ProvisionSkipsConfigureWhenHostAlreadyUsesTheSameConfig()
    {
        using var lang = new EnglishScope();
        string dir = NewTempDir();
        string pipe = NewPipeName();
        string stamp = RemoteSecrets.Stamp(Password, TestRemoteConfig.Server, TestRemoteConfig.Server,
            TestRemoteConfig.ServerKey);
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = _ => JsonOk(RegisterBody(created: false)),
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId, configured: true, stamp: stamp),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        try
        {
            var result = await RemoteHostProvisioner.ProvisionAsync(Machine, NewHostClient(pipe),
                NewErp(handler, Tok1), "");

            Assert.Equal(RemoteProvisionStatus.Registered, result.Status);
            Assert.False(result.Created);
            Assert.False(result.AutoNotify);
            Assert.Equal("This PC is already registered as remote host bk12-pc. No need to register again.", result.Message);
            Assert.Equal(new[] { RemoteCommands.Status }, server.Requests.Select(r => r.Command).ToArray());

            // A different password produces a different stamp, so a stale host config is reconfigured.
            Assert.NotEqual(stamp, RemoteSecrets.Stamp("OtherPassw0rd", TestRemoteConfig.Server,
                TestRemoteConfig.Server, TestRemoteConfig.ServerKey));
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public async Task ProvisionReportsUnavailableWhenHostServiceIsNotRunning()
    {
        using var lang = new EnglishScope();
        string pipe = NewPipeName();
        var handler = new RoamTests.FakeErpHandler();
        var client = new RemoteHostClient(pipe, TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(1));

        var result = await RemoteHostProvisioner.ProvisionAsync(Machine, client, NewErp(handler, Tok1), "");

        Assert.Equal(RemoteProvisionStatus.Unavailable, result.Status);
        Assert.NotEmpty(result.Message);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task ProvisionWaitsForHostIdAndReportsNotReady()
    {
        using var lang = new EnglishScope();
        string dir = NewTempDir();
        string pipe = NewPipeName();
        var handler = new RoamTests.FakeErpHandler();
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk("", configured: true),
            RemoteCommands.GetId => StatusOk("", configured: true),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        try
        {
            var result = await RemoteHostProvisioner.ProvisionAsync(Machine, NewHostClient(pipe),
                NewErp(handler, Tok1), "");

            Assert.Equal(RemoteProvisionStatus.NotReady, result.Status);
            Assert.Equal("The remote host service is starting. Register this PC again in a moment.", result.Message);
            Assert.Equal(new[] { RemoteCommands.Status, RemoteCommands.GetId },
                server.Requests.Select(r => r.Command).ToArray());
            Assert.Empty(handler.Calls);
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public async Task ProvisionBootstrapsUnconfiguredHostFromApiServerSettings()
    {
        using var lang = new EnglishScope();
        string dir = NewTempDir();
        string pipe = NewPipeName();
        string configDir = Path.Combine(dir, "viewer-config");
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call => call.Path switch
            {
                "/Remote/Get/Hosts" => JsonOk(new JsonObject
                {
                    ["hosts"] = new JsonArray(),
                    ["isAdmin"] = false,
                    ["server"] = TestRemoteConfig.Server,
                    ["serverKey"] = TestRemoteConfig.ServerKey,
                }),
                "/Remote/Post/Register" => JsonOk(RegisterBody()),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            },
        };
        int configures = 0;
        RemoteResponse OnConfigure()
        {
            configures++;
            return StatusOk("", configured: true);
        }
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk("", configured: false),
            RemoteCommands.GetId => configures == 0 ? StatusOk("") : StatusOk(RustDeskId, configured: true),
            RemoteCommands.Configure => OnConfigure(),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        try
        {
            var result = await RemoteHostProvisioner.ProvisionAsync(Machine, NewHostClient(pipe),
                NewErp(handler, Tok1), configDir);

            Assert.Equal(RemoteProvisionStatus.Registered, result.Status);
            Assert.Equal(RustDeskId, result.RustDeskId);
            Assert.Equal(TestRemoteConfig.Server, result.Server);
            Assert.Equal(TestRemoteConfig.ServerKey, result.ServerKey);
            Assert.Equal(new[] { "/Remote/Get/Hosts", "/Remote/Post/Register" },
                handler.Calls.Select(c => c.Path).ToArray());
            Assert.Equal(new[]
                {
                    RemoteCommands.Status, RemoteCommands.GetId, RemoteCommands.Configure,
                    RemoteCommands.GetId, RemoteCommands.Configure,
                },
                server.Requests.Select(r => r.Command).ToArray());

            var bootstrap = server.Requests[2];
            Assert.True(RemoteSecrets.IsValidPassword(bootstrap.Password));
            Assert.NotEqual(Password, bootstrap.Password);
            Assert.Equal(TestRemoteConfig.Server, bootstrap.Server);
            Assert.Equal(TestRemoteConfig.Server, bootstrap.Relay);
            Assert.Equal(TestRemoteConfig.ServerKey, bootstrap.Key);

            var configure = server.Requests[4];
            Assert.Equal(Password, configure.Password);
            Assert.Equal(TestRemoteConfig.Server, configure.Server);
            Assert.Equal(TestRemoteConfig.Server, configure.Relay);
            Assert.Equal(TestRemoteConfig.ServerKey, configure.Key);

            string viewerOptions = File.ReadAllText(Path.Combine(configDir, RemotePaths.OptionsFileName));
            Assert.Contains("custom-rendezvous-server = '" + TestRemoteConfig.Server + "'", viewerOptions);
            Assert.Contains("key = '" + TestRemoteConfig.ServerKey + "'", viewerOptions);
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public async Task ProvisionFailsWhenErpOmitsRemoteServerSettings()
    {
        using var lang = new EnglishScope();
        string dir = NewTempDir();
        string pipe = NewPipeName();
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call => call.Path == "/Remote/Get/Hosts"
                ? JsonOk(new JsonObject
                {
                    ["hosts"] = new JsonArray(),
                    ["isAdmin"] = false,
                    ["server"] = "",
                    ["serverKey"] = "",
                })
                : new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk("", configured: false),
            RemoteCommands.GetId => StatusOk(""),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        try
        {
            var result = await RemoteHostProvisioner.ProvisionAsync(Machine, NewHostClient(pipe),
                NewErp(handler, Tok1), "");

            Assert.Equal(RemoteProvisionStatus.Failed, result.Status);
            Assert.Equal("The ERP server did not return remote server settings.", result.Message);
            Assert.Equal(new[] { RemoteCommands.Status, RemoteCommands.GetId },
                server.Requests.Select(r => r.Command).ToArray());
            Assert.Equal(new[] { "/Remote/Get/Hosts" }, handler.Calls.Select(c => c.Path).ToArray());
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public async Task ProvisionAsksHostForIdWhenStatusHasNoneYet()
    {
        using var lang = new EnglishScope();
        string dir = NewTempDir();
        string pipe = NewPipeName();
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = _ => JsonOk(RegisterBody()),
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(""),
            RemoteCommands.GetId => StatusOk(RustDeskId),
            RemoteCommands.Configure => StatusOk(RustDeskId, configured: true),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        try
        {
            var result = await RemoteHostProvisioner.ProvisionAsync(Machine, NewHostClient(pipe),
                NewErp(handler, Tok1), "");

            Assert.Equal(RemoteProvisionStatus.Registered, result.Status);
            Assert.Equal(RustDeskId, result.RustDeskId);
            Assert.Equal(new[] { RemoteCommands.Status, RemoteCommands.GetId, RemoteCommands.Configure },
                server.Requests.Select(r => r.Command).ToArray());
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public async Task ProvisionReportsSignInRequiredAndServerRejections()
    {
        using var lang = new EnglishScope();
        string pipe = NewPipeName();
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId, configured: true,
                stamp: RemoteSecrets.Stamp(Password, TestRemoteConfig.Server, TestRemoteConfig.Server,
                    TestRemoteConfig.ServerKey)),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });

        var unsignedHandler = new RoamTests.FakeErpHandler();
        var unsigned = await RemoteHostProvisioner.ProvisionAsync(Machine, NewHostClient(pipe),
            NewErp(unsignedHandler, null), "");
        Assert.Equal(RemoteProvisionStatus.NotSignedIn, unsigned.Status);
        Assert.Contains(Loc.T("Sign in to the ERP workspace first to use remote assistance."), unsigned.Message);
        Assert.Empty(unsignedHandler.Calls);

        var rejectingHandler = new RoamTests.FakeErpHandler
        {
            Respond = _ => Json(HttpStatusCode.BadRequest, "\"This PC is bound to another user.\""),
        };
        var rejected = await RemoteHostProvisioner.ProvisionAsync(Machine, NewHostClient(pipe),
            NewErp(rejectingHandler, Tok1), "");
        Assert.Equal(RemoteProvisionStatus.Failed, rejected.Status);
        Assert.Equal("This PC is bound to another user.", rejected.Message);
        Assert.True(rejected.Rejected);
        Assert.True(rejected.AutoNotify);
        Assert.False(unsigned.Rejected);
        Assert.False(unsigned.AutoNotify);

        var offlineHandler = new RoamTests.FakeErpHandler
        {
            Respond = _ => throw new HttpRequestException("offline"),
        };
        var offline = await RemoteHostProvisioner.ProvisionAsync(Machine, NewHostClient(pipe),
            NewErp(offlineHandler, Tok1), "");
        Assert.Equal(RemoteProvisionStatus.Failed, offline.Status);
        Assert.Equal(Loc.T("Could not reach the ERP server for remote assistance. Check the network and try again."),
            offline.Message);
        Assert.False(offline.Rejected);
        Assert.False(offline.AutoNotify);
    }

    [Fact]
    public async Task ProvisionerRegistersAndSendsHeartbeats()
    {
        using var lang = new EnglishScope();
        string dir = NewTempDir();
        string pipe = NewPipeName();
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call => call.Path switch
            {
                "/Remote/Post/Register" => JsonOk(RegisterBody()),
                "/Remote/Post/Heartbeat" => JsonOk(new JsonObject
                {
                    ["hostId"] = 7,
                    ["remoteEnabled"] = true,
                    ["canControl"] = true,
                    ["lastSeenAt"] = "2026-12-20T08:00:00Z",
                }),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            },
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId),
            RemoteCommands.Configure => StatusOk(RustDeskId, configured: true),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        try
        {
            var provisioner = new RemoteHostProvisioner(NewHostClient(pipe), NewErp(handler, Tok1), () => Machine,
                () => Path.Combine(dir, "config"));

            var first = await provisioner.TryProvisionAsync(manual: true);
            Assert.NotNull(first);
            Assert.Equal(RemoteProvisionStatus.Registered, first!.Status);
            Assert.Equal(7, provisioner.HostId);
            Assert.Equal(RustDeskId, provisioner.RustDeskId);

            Assert.Equal(RemoteHeartbeatOutcome.Online, await provisioner.HeartbeatAsync());
            var heartbeat = Assert.Single(handler.Calls, c => c.Path == "/Remote/Post/Heartbeat");
            var hbBody = JsonNode.Parse(heartbeat.Body)!.AsObject();
            Assert.Equal(7, (int)hbBody["hostId"]!);
            Assert.Equal(RustDeskId, (string?)hbBody["rustDeskId"]);
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public async Task HeartbeatLostRegistrationClearsStateAndReRegisters()
    {
        using var lang = new EnglishScope();
        string dir = NewTempDir();
        string pipe = NewPipeName();
        const string newPassword = "NewPassw0rd1";
        int registers = 0;
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call => call.Path switch
            {
                "/Remote/Get/Hosts" => HostsOk(false),
                "/Remote/Post/Register" => JsonOk(++registers == 1
                    ? RegisterBody()
                    : RegisterBody(password: newPassword, created: true, hostId: 9)),
                "/Remote/Post/Heartbeat" => Json(HttpStatusCode.BadRequest, "\"Remote host record is missing.\""),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            },
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId),
            RemoteCommands.Configure => StatusOk(RustDeskId, configured: true),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        try
        {
            var provisioner = new RemoteHostProvisioner(NewHostClient(pipe), NewErp(handler, Tok1), () => Machine,
                () => Path.Combine(dir, "config"));

            var first = await provisioner.TryProvisionAsync(manual: true);
            Assert.NotNull(first);
            Assert.Equal(RemoteProvisionStatus.Registered, first!.Status);
            Assert.NotNull(provisioner.LastResult);

            var outcome = await provisioner.HeartbeatAsync();
            Assert.Equal(RemoteHeartbeatOutcome.RegistrationLost, outcome);
            Assert.Null(provisioner.LastResult);
            Assert.Equal(0, provisioner.HostId);

            var recovered = await provisioner.TryEnsureRegisteredAsync();
            Assert.NotNull(recovered);
            Assert.Equal(RemoteProvisionStatus.Registered, recovered!.Status);
            Assert.True(recovered.Created);
            Assert.True(recovered.AutoNotify);
            Assert.Equal(9, recovered.HostId);
            Assert.Equal(9, provisioner.HostId);

            var configures = server.Requests.Where(r => r.Command == RemoteCommands.Configure).ToList();
            Assert.Equal(2, configures.Count);
            Assert.Equal(Password, configures[0].Password);
            Assert.Equal(newPassword, configures[1].Password);
            Assert.Equal(new[]
                {
                    "/Remote/Post/Register", "/Remote/Post/Heartbeat", "/Remote/Get/Hosts", "/Remote/Post/Register",
                },
                handler.Calls.Select(c => c.Path).ToArray());
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public async Task EnsureRegisteredRepairsVisibleOwnHostWithoutRegistering()
    {
        using var lang = new EnglishScope();
        string dir = NewTempDir();
        string pipe = NewPipeName();
        string oldStamp = RemoteSecrets.Stamp("OldPassw0rd1", TestRemoteConfig.Server, TestRemoteConfig.Server,
            TestRemoteConfig.ServerKey);
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call => call.Path == "/Remote/Get/Hosts"
                ? HostsOk(true, OwnHostJson(isFixed: true, locked: true))
                : throw new InvalidOperationException("unexpected ERP call: " + call.Path),
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId, configured: true, stamp: oldStamp),
            RemoteCommands.Configure => StatusOk(RustDeskId, configured: true),
            RemoteCommands.LinkHost => StatusOk(RustDeskId, configured: true),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        try
        {
            var provisioner = new RemoteHostProvisioner(NewHostClient(pipe), NewErp(handler, Tok1), () => Machine,
                () => Path.Combine(dir, "config"));

            var result = await provisioner.TryEnsureRegisteredAsync();

            Assert.NotNull(result);
            Assert.Equal(RemoteProvisionStatus.Registered, result!.Status);
            Assert.Equal(7, result.HostId);
            Assert.False(result.Created);
            Assert.False(result.Reassigned);
            Assert.False(result.AutoNotify);
            Assert.Equal("Remote configuration was repaired.", result.Message);
            Assert.Equal(7, provisioner.HostId);
            Assert.NotNull(provisioner.LastResult);
            Assert.Equal(new[] { "/Remote/Get/Hosts" }, handler.Calls.Select(c => c.Path).ToArray());
            Assert.Equal(new[] { RemoteCommands.Status, RemoteCommands.Configure, RemoteCommands.LinkHost },
                server.Requests.Select(r => r.Command).ToArray());
            Assert.Equal(Password, server.Requests[1].Password);
            Assert.Equal(7, server.Requests[2].HostId);
            Assert.Equal(Api, server.Requests[2].ApiBaseUrl);
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public async Task EnsureRegisteredRegistersWhenOwnHostIsNotInTheList()
    {
        using var lang = new EnglishScope();
        string dir = NewTempDir();
        string pipe = NewPipeName();
        var foreign = OtherHostJson();
        foreign["rustDeskId"] = RustDeskId;
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call => call.Path switch
            {
                "/Remote/Get/Hosts" => HostsOk(false, foreign),
                "/Remote/Post/Register" => JsonOk(RegisterBody()),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            },
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId),
            RemoteCommands.Configure => StatusOk(RustDeskId, configured: true),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        try
        {
            var provisioner = new RemoteHostProvisioner(NewHostClient(pipe), NewErp(handler, Tok1), () => Machine,
                () => Path.Combine(dir, "config"));

            var result = await provisioner.TryEnsureRegisteredAsync();

            Assert.NotNull(result);
            Assert.Equal(RemoteProvisionStatus.Registered, result!.Status);
            Assert.True(result.Created);
            Assert.True(result.AutoNotify);
            Assert.Equal(7, provisioner.HostId);
            Assert.Equal(new[] { "/Remote/Get/Hosts", "/Remote/Post/Register" },
                handler.Calls.Select(c => c.Path).ToArray());
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public async Task EnsureRegisteredRegistersWhenOwnHostHasOldRustDeskId()
    {
        using var lang = new EnglishScope();
        string dir = NewTempDir();
        string pipe = NewPipeName();
        var stale = OwnHostJson();
        stale["rustDeskId"] = "987654321";
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call => call.Path switch
            {
                "/Remote/Get/Hosts" => HostsOk(false, stale),
                "/Remote/Post/Register" => JsonOk(RegisterBody(created: false)),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            },
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId),
            RemoteCommands.Configure => StatusOk(RustDeskId, configured: true),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        try
        {
            var provisioner = new RemoteHostProvisioner(NewHostClient(pipe), NewErp(handler, Tok1), () => Machine,
                () => Path.Combine(dir, "config"));

            var result = await provisioner.TryEnsureRegisteredAsync();

            Assert.NotNull(result);
            Assert.Equal(RemoteProvisionStatus.Registered, result!.Status);
            Assert.Equal(new[] { "/Remote/Get/Hosts", "/Remote/Post/Register" },
                handler.Calls.Select(c => c.Path).ToArray());
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public async Task EnsureRegisteredDoesNotRegisterWhenHostListCannotBeLoaded()
    {
        using var lang = new EnglishScope();
        string dir = NewTempDir();
        string pipe = NewPipeName();
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = _ => throw new HttpRequestException("offline"),
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        try
        {
            var provisioner = new RemoteHostProvisioner(NewHostClient(pipe), NewErp(handler, Tok1), () => Machine,
                () => Path.Combine(dir, "config"));

            var result = await provisioner.TryEnsureRegisteredAsync();

            Assert.NotNull(result);
            Assert.Equal(RemoteProvisionStatus.Failed, result!.Status);
            Assert.Equal(Loc.T("Could not reach the ERP server for remote assistance. Check the network and try again."),
                result.Message);
            Assert.False(result.AutoNotify);
            Assert.Equal(new[] { "/Remote/Get/Hosts" }, handler.Calls.Select(c => c.Path).ToArray());
            Assert.Equal(new[] { RemoteCommands.Status }, server.Requests.Select(r => r.Command).ToArray());
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public async Task HeartbeatTransientFailureKeepsRegistration()
    {
        using var lang = new EnglishScope();
        string dir = NewTempDir();
        string pipe = NewPipeName();
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call => call.Path == "/Remote/Post/Register"
                ? JsonOk(RegisterBody())
                : throw new HttpRequestException("offline"),
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId),
            RemoteCommands.Configure => StatusOk(RustDeskId, configured: true),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        try
        {
            var provisioner = new RemoteHostProvisioner(NewHostClient(pipe), NewErp(handler, Tok1), () => Machine,
                () => Path.Combine(dir, "config"));

            var first = await provisioner.TryProvisionAsync(manual: true);
            Assert.NotNull(first);
            Assert.Equal(RemoteProvisionStatus.Registered, first!.Status);

            var outcome = await provisioner.HeartbeatAsync();
            Assert.Equal(RemoteHeartbeatOutcome.TransientFailure, outcome);
            Assert.Same(first, provisioner.LastResult);
            Assert.Equal(7, provisioner.HostId);
            Assert.Equal(RustDeskId, provisioner.RustDeskId);
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public void RemoteAutoNoticeTrackerDeduplicatesUntilResetOrMessageChanges()
    {
        var tracker = new RemoteAutoNoticeTracker();
        var rejected = new RemoteProvisionResult(RemoteProvisionStatus.Failed, "Host is locked.", Rejected: true);
        Assert.True(tracker.ShouldNotify(rejected));
        Assert.False(tracker.ShouldNotify(rejected));
        Assert.False(tracker.ShouldNotify(rejected with { Message = "Host is locked." }));
        Assert.False(tracker.ShouldNotify(new RemoteProvisionResult(RemoteProvisionStatus.Failed, "Offline")));
        Assert.False(tracker.ShouldNotify(new RemoteProvisionResult(
            RemoteProvisionStatus.Failed, "", Rejected: true)));

        var created = new RemoteProvisionResult(RemoteProvisionStatus.Registered, "Registered as host 7.",
            HostId: 7, Created: true);
        Assert.True(tracker.ShouldNotify(created));
        Assert.True(tracker.ShouldNotify(rejected with { Message = "Host is still locked." }));
        tracker.Reset();
        Assert.True(tracker.ShouldNotify(rejected with { Message = "Host is still locked." }));
    }

    [Fact]
    public async Task RebindPostsMachineInfoToRebindEndpointAndParsesReply()
    {
        const string newPassword = "NewPassw0rd1";
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = _ => JsonOk(RegisterBody(password: newPassword, created: false, reassigned: true)),
        };

        var reply = await NewErp(handler, Tok1).RebindAsync(Machine, RustDeskId, "1.0.6.16");

        var call = Assert.Single(handler.Calls);
        Assert.Equal("POST", call.Method);
        Assert.Equal("/Remote/Post/Rebind", call.Path);
        Assert.Equal(Tok1, call.Token);
        var body = JsonNode.Parse(call.Body)!.AsObject();
        Assert.Equal(MachineId, (string?)body["machineId"]);
        Assert.Equal(HardwareId, (string?)body["hardwareId"]);
        Assert.Equal("BK12-PC", (string?)body["computerName"]);
        Assert.Equal("windows", (string?)body["platform"]);
        Assert.Equal(RustDeskId, (string?)body["rustDeskId"]);
        Assert.Equal("1.0.6.16", (string?)body["version"]);

        Assert.Equal(7, reply.HostId);
        Assert.Equal("bk12-pc", reply.Name);
        Assert.Equal(newPassword, reply.Password);
        Assert.True(reply.IsAdmin);
        Assert.Equal("bob", reply.OwnerUsername);
        Assert.Equal(TestRemoteConfig.Server, reply.Server);
        Assert.Equal(TestRemoteConfig.ServerKey, reply.ServerKey);
        Assert.False(reply.Created);
        Assert.True(reply.Reassigned);
    }

    [Fact]
    public async Task RebindConfiguresHostWithRotatedPasswordAndWritesViewerConfig()
    {
        using var lang = new EnglishScope();
        string dir = NewTempDir();
        string pipe = NewPipeName();
        string configDir = Path.Combine(dir, "viewer-config");
        const string newPassword = "RotatedPass123";
        string oldStamp = RemoteSecrets.Stamp(Password, TestRemoteConfig.Server, TestRemoteConfig.Server,
            TestRemoteConfig.ServerKey);
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call => call.Path == "/Remote/Post/Rebind"
                ? JsonOk(RegisterBody(password: newPassword, created: false, reassigned: true))
                : new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId, configured: true, stamp: oldStamp),
            RemoteCommands.Configure => StatusOk(RustDeskId, configured: true),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        try
        {
            var result = await RemoteHostProvisioner.RebindAsync(Machine, NewHostClient(pipe),
                NewErp(handler, Tok1), configDir);

            Assert.Equal(RemoteProvisionStatus.Registered, result.Status);
            Assert.True(result.Reassigned);
            Assert.False(result.Created);
            Assert.Equal(7, result.HostId);
            Assert.Equal("bk12-pc", result.HostName);
            Assert.Equal(RustDeskId, result.RustDeskId);
            Assert.Equal("bob", result.OwnerUsername);
            Assert.True(result.IsAdmin);
            Assert.True(result.RemoteEnabled);
            Assert.True(result.CanControl);
            Assert.Equal(TestRemoteConfig.Server, result.Server);
            Assert.Equal(TestRemoteConfig.ServerKey, result.ServerKey);
            Assert.Equal("This PC was rebound to your ERP account as remote host bk12-pc.", result.Message);

            var rebind = Assert.Single(handler.Calls);
            Assert.Equal("POST", rebind.Method);
            Assert.Equal("/Remote/Post/Rebind", rebind.Path);
            Assert.Equal(Tok1, rebind.Token);
            var body = JsonNode.Parse(rebind.Body)!.AsObject();
            Assert.Equal(MachineId, (string?)body["machineId"]);
            Assert.Equal(HardwareId, (string?)body["hardwareId"]);
            Assert.Equal(RustDeskId, (string?)body["rustDeskId"]);

            Assert.Equal(new[] { RemoteCommands.Status, RemoteCommands.Configure },
                server.Requests.Select(r => r.Command).ToArray());
            var configure = server.Requests[1];
            Assert.Equal(newPassword, configure.Password);
            Assert.Equal(TestRemoteConfig.Server, configure.Server);
            Assert.Equal(TestRemoteConfig.Server, configure.Relay);
            Assert.Equal(TestRemoteConfig.ServerKey, configure.Key);

            string viewerOptions = File.ReadAllText(Path.Combine(configDir, RemotePaths.OptionsFileName));
            Assert.Contains("custom-rendezvous-server = '" + TestRemoteConfig.Server + "'", viewerOptions);
            Assert.Contains("relay-server = '" + TestRemoteConfig.Server + "'", viewerOptions);
            Assert.Contains("key = '" + TestRemoteConfig.ServerKey + "'", viewerOptions);
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public async Task RebindOwnHostSkipsConfigureWhenHostAlreadyMatchesAndReportsPasswordReset()
    {
        using var lang = new EnglishScope();
        string pipe = NewPipeName();
        const string newPassword = "OwnRebound123";
        string newStamp = RemoteSecrets.Stamp(newPassword, TestRemoteConfig.Server, TestRemoteConfig.Server,
            TestRemoteConfig.ServerKey);
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call => call.Path == "/Remote/Post/Rebind"
                ? JsonOk(RegisterBody(password: newPassword, created: false, reassigned: false))
                : new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId, configured: true, stamp: newStamp),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });

        var result = await RemoteHostProvisioner.RebindAsync(Machine, NewHostClient(pipe),
            NewErp(handler, Tok1), "");

        Assert.Equal(RemoteProvisionStatus.Registered, result.Status);
        Assert.False(result.Reassigned);
        Assert.False(result.Created);
        Assert.Equal("This PC was rebound as remote host bk12-pc and its remote password was reset.", result.Message);
        Assert.Equal(new[] { RemoteCommands.Status }, server.Requests.Select(r => r.Command).ToArray());
        Assert.Single(handler.Calls);
    }

    [Fact]
    public async Task RebindReportsSignInRejectionAndNetworkFailure()
    {
        using var lang = new EnglishScope();
        string pipe = NewPipeName();
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId, configured: true),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });

        var unsignedHandler = new RoamTests.FakeErpHandler();
        var unsigned = await RemoteHostProvisioner.RebindAsync(Machine, NewHostClient(pipe),
            NewErp(unsignedHandler, null), "");
        Assert.Equal(RemoteProvisionStatus.NotSignedIn, unsigned.Status);
        Assert.Contains(Loc.T("Sign in to the ERP workspace first to use remote assistance."), unsigned.Message);
        Assert.Empty(unsignedHandler.Calls);

        var rejectingHandler = new RoamTests.FakeErpHandler
        {
            Respond = _ => Json(HttpStatusCode.BadRequest, "\"No matching remote host.\""),
        };
        var rejected = await RemoteHostProvisioner.RebindAsync(Machine, NewHostClient(pipe),
            NewErp(rejectingHandler, Tok1), "");
        Assert.Equal(RemoteProvisionStatus.Failed, rejected.Status);
        Assert.Equal("No matching remote host.", rejected.Message);

        var offlineHandler = new RoamTests.FakeErpHandler
        {
            Respond = _ => throw new HttpRequestException("offline"),
        };
        var offline = await RemoteHostProvisioner.RebindAsync(Machine, NewHostClient(pipe),
            NewErp(offlineHandler, Tok1), "");
        Assert.Equal(RemoteProvisionStatus.Failed, offline.Status);
        Assert.Equal(Loc.T("Could not reach the ERP server for remote assistance. Check the network and try again."),
            offline.Message);
    }

    [Fact]
    public async Task RepairConfigRepairsStaleHostConfigAndWritesViewerConfig()
    {
        using var lang = new EnglishScope();
        string dir = NewTempDir();
        string pipe = NewPipeName();
        string configDir = Path.Combine(dir, "viewer-config");
        string oldStamp = RemoteSecrets.Stamp("OldPassw0rd1", TestRemoteConfig.Server, TestRemoteConfig.Server,
            TestRemoteConfig.ServerKey);
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call => call.Path == "/Remote/Get/Hosts"
                ? JsonOk(new JsonObject
                {
                    ["hosts"] = new JsonArray(OwnHostJson()),
                    ["isAdmin"] = true,
                    ["server"] = TestRemoteConfig.Server,
                    ["serverKey"] = TestRemoteConfig.ServerKey,
                })
                : new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId, configured: true, stamp: oldStamp),
            RemoteCommands.Configure => StatusOk(RustDeskId, configured: true),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        try
        {
            var result = await RemoteHostProvisioner.RepairConfigAsync(NewHostClient(pipe),
                NewErp(handler, Tok1), configDir);

            Assert.Equal(RemoteProvisionStatus.Registered, result.Status);
            Assert.False(result.Created);
            Assert.False(result.Reassigned);
            Assert.Equal(7, result.HostId);
            Assert.Equal("bk12-pc", result.HostName);
            Assert.Equal(RustDeskId, result.RustDeskId);
            Assert.Equal("bob", result.OwnerUsername);
            Assert.True(result.IsAdmin);
            Assert.True(result.RemoteEnabled);
            Assert.True(result.CanControl);
            Assert.Equal(TestRemoteConfig.Server, result.Server);
            Assert.Equal(TestRemoteConfig.ServerKey, result.ServerKey);
            Assert.Equal("Remote configuration was repaired.", result.Message);

            var hosts = Assert.Single(handler.Calls);
            Assert.Equal("GET", hosts.Method);
            Assert.Equal("/Remote/Get/Hosts", hosts.Path);
            Assert.Equal(Tok1, hosts.Token);

            Assert.Equal(new[] { RemoteCommands.Status, RemoteCommands.Configure },
                server.Requests.Select(r => r.Command).ToArray());
            var configure = server.Requests[1];
            Assert.Equal(Password, configure.Password);
            Assert.Equal(TestRemoteConfig.Server, configure.Server);
            Assert.Equal(TestRemoteConfig.Server, configure.Relay);
            Assert.Equal(TestRemoteConfig.ServerKey, configure.Key);

            string viewerOptions = File.ReadAllText(Path.Combine(configDir, RemotePaths.OptionsFileName));
            Assert.Contains("custom-rendezvous-server = '" + TestRemoteConfig.Server + "'", viewerOptions);
            Assert.Contains("relay-server = '" + TestRemoteConfig.Server + "'", viewerOptions);
            Assert.Contains("key = '" + TestRemoteConfig.ServerKey + "'", viewerOptions);
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public async Task RepairConfigSkipsConfigureWhenHostAndViewerAreUpToDate()
    {
        using var lang = new EnglishScope();
        string dir = NewTempDir();
        string pipe = NewPipeName();
        string configDir = Path.Combine(dir, "viewer-config");
        string stamp = RemoteSecrets.Stamp(Password, TestRemoteConfig.Server, TestRemoteConfig.Server,
            TestRemoteConfig.ServerKey);
        Assert.True(BkRemoteConfig.ApplyViewerConfig(configDir, TestRemoteConfig.Server, null,
            TestRemoteConfig.ServerKey));
        Assert.False(BkRemoteConfig.ApplyViewerConfig(configDir, TestRemoteConfig.Server, null,
            TestRemoteConfig.ServerKey));
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call => call.Path == "/Remote/Get/Hosts"
                ? JsonOk(new JsonObject
                {
                    ["hosts"] = new JsonArray(OwnHostJson()),
                    ["isAdmin"] = false,
                    ["server"] = TestRemoteConfig.Server,
                    ["serverKey"] = TestRemoteConfig.ServerKey,
                })
                : new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId, configured: true, stamp: stamp),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        try
        {
            var result = await RemoteHostProvisioner.RepairConfigAsync(NewHostClient(pipe),
                NewErp(handler, Tok1), configDir);

            Assert.Equal(RemoteProvisionStatus.Registered, result.Status);
            Assert.Equal("Remote configuration is already up to date.", result.Message);
            Assert.Equal(TestRemoteConfig.Server, result.Server);
            Assert.Equal(TestRemoteConfig.ServerKey, result.ServerKey);
            Assert.Equal(new[] { RemoteCommands.Status }, server.Requests.Select(r => r.Command).ToArray());
            Assert.Single(handler.Calls);
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public async Task RepairConfigConfiguresWhenHostServiceIsStopped()
    {
        using var lang = new EnglishScope();
        string pipe = NewPipeName();
        string stamp = RemoteSecrets.Stamp(Password, TestRemoteConfig.Server, TestRemoteConfig.Server,
            TestRemoteConfig.ServerKey);
        var status = StatusOk(RustDeskId, configured: true, stamp: stamp);
        status.Status!.ServerRunning = false;
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call => call.Path == "/Remote/Get/Hosts"
                ? JsonOk(new JsonObject
                {
                    ["hosts"] = new JsonArray(OwnHostJson()),
                    ["isAdmin"] = true,
                    ["server"] = TestRemoteConfig.Server,
                    ["serverKey"] = TestRemoteConfig.ServerKey,
                })
                : new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => status,
            RemoteCommands.Configure => StatusOk(RustDeskId, configured: true),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });

        var result = await RemoteHostProvisioner.RepairConfigAsync(NewHostClient(pipe),
            NewErp(handler, Tok1), "");

        Assert.Equal(RemoteProvisionStatus.Registered, result.Status);
        Assert.Equal("Remote configuration was repaired.", result.Message);
        Assert.Equal(new[] { RemoteCommands.Status, RemoteCommands.Configure },
            server.Requests.Select(r => r.Command).ToArray());
        Assert.Equal(Password, server.Requests[1].Password);
    }

    [Fact]
    public async Task RepairConfigReportsMissingForeignAndInvalidHostRows()
    {
        using var lang = new EnglishScope();
        string stamp = RemoteSecrets.Stamp(Password, TestRemoteConfig.Server, TestRemoteConfig.Server,
            TestRemoteConfig.ServerKey);

        async Task<RemoteProvisionResult> RepairWithHostsAsync(JsonArray rows)
        {
            string pipe = NewPipeName();
            var handler = new RoamTests.FakeErpHandler
            {
                Respond = call => call.Path == "/Remote/Get/Hosts"
                    ? JsonOk(new JsonObject
                    {
                        ["hosts"] = rows,
                        ["isAdmin"] = true,
                        ["server"] = TestRemoteConfig.Server,
                        ["serverKey"] = TestRemoteConfig.ServerKey,
                    })
                    : new HttpResponseMessage(HttpStatusCode.NotFound),
            };
            using var server = new FakePipeHost(pipe, request => request.Command switch
            {
                RemoteCommands.Status => StatusOk(RustDeskId, configured: true, stamp: stamp),
                _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
            });
            var result = await RemoteHostProvisioner.RepairConfigAsync(NewHostClient(pipe),
                NewErp(handler, Tok1), "");
            Assert.Equal(new[] { RemoteCommands.Status }, server.Requests.Select(r => r.Command).ToArray());
            Assert.Single(handler.Calls);
            return result;
        }

        var missing = await RepairWithHostsAsync(new JsonArray());
        Assert.Equal(RemoteProvisionStatus.Failed, missing.Status);
        Assert.Equal("No remote host record was found for this PC. Re-register this PC first.", missing.Message);

        var foreignRow = OtherHostJson();
        foreignRow["rustDeskId"] = RustDeskId;
        foreignRow["password"] = Password;
        var foreign = await RepairWithHostsAsync(new JsonArray(foreignRow));
        Assert.Equal(RemoteProvisionStatus.Failed, foreign.Status);
        Assert.Equal("This PC is bound to another ERP account. Rebind this PC first.", foreign.Message);

        var invalidPasswordRow = OwnHostJson();
        invalidPasswordRow["password"] = "bad";
        var invalid = await RepairWithHostsAsync(new JsonArray(invalidPasswordRow));
        Assert.Equal(RemoteProvisionStatus.Failed, invalid.Status);
        Assert.Equal("The ERP server did not return a valid remote host password.", invalid.Message);
    }

    [Fact]
    public async Task RepairConfigReportsUnavailableNotSignedInAndNetworkFailure()
    {
        using var lang = new EnglishScope();
        string missingPipe = NewPipeName();
        var unsignedHandler = new RoamTests.FakeErpHandler();
        var unavailable = await RemoteHostProvisioner.RepairConfigAsync(
            new RemoteHostClient(missingPipe, TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(1)),
            NewErp(unsignedHandler, Tok1), "");
        Assert.Equal(RemoteProvisionStatus.Unavailable, unavailable.Status);
        Assert.NotEmpty(unavailable.Message);
        Assert.Empty(unsignedHandler.Calls);

        string pipe = NewPipeName();
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId, configured: true),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });

        var unsigned = await RemoteHostProvisioner.RepairConfigAsync(NewHostClient(pipe),
            NewErp(unsignedHandler, null), "");
        Assert.Equal(RemoteProvisionStatus.NotSignedIn, unsigned.Status);
        Assert.Contains(Loc.T("Sign in to the ERP workspace first to use remote assistance."), unsigned.Message);
        Assert.Empty(unsignedHandler.Calls);

        var offlineHandler = new RoamTests.FakeErpHandler
        {
            Respond = _ => throw new HttpRequestException("offline"),
        };
        var offline = await RemoteHostProvisioner.RepairConfigAsync(NewHostClient(pipe),
            NewErp(offlineHandler, Tok1), "");
        Assert.Equal(RemoteProvisionStatus.Failed, offline.Status);
        Assert.Equal(Loc.T("Could not reach the ERP server for remote assistance. Check the network and try again."),
            offline.Message);
        Assert.Single(offlineHandler.Calls);
    }

    [Fact]
    public async Task RepairConfigFailsWhenViewerConfigCannotBeWritten()
    {
        using var lang = new EnglishScope();
        string dir = NewTempDir();
        string pipe = NewPipeName();
        string blockedPath = Path.Combine(dir, "viewer-config");
        File.WriteAllText(blockedPath, "not a directory");
        string stamp = RemoteSecrets.Stamp(Password, TestRemoteConfig.Server, TestRemoteConfig.Server,
            TestRemoteConfig.ServerKey);
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call => call.Path == "/Remote/Get/Hosts"
                ? JsonOk(new JsonObject
                {
                    ["hosts"] = new JsonArray(OwnHostJson()),
                    ["isAdmin"] = true,
                    ["server"] = TestRemoteConfig.Server,
                    ["serverKey"] = TestRemoteConfig.ServerKey,
                })
                : new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId, configured: true, stamp: stamp),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        try
        {
            var result = await RemoteHostProvisioner.RepairConfigAsync(NewHostClient(pipe),
                NewErp(handler, Tok1), blockedPath);

            Assert.Equal(RemoteProvisionStatus.Failed, result.Status);
            Assert.StartsWith("Could not write the BkRemote viewer configuration: ", result.Message);
            Assert.Equal(new[] { RemoteCommands.Status }, server.Requests.Select(r => r.Command).ToArray());
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public async Task ProvisionerTryRebindUpdatesHostState()
    {
        using var lang = new EnglishScope();
        string pipe = NewPipeName();
        string stamp = RemoteSecrets.Stamp(Password, TestRemoteConfig.Server, TestRemoteConfig.Server,
            TestRemoteConfig.ServerKey);
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call => call.Path == "/Remote/Post/Rebind"
                ? JsonOk(RegisterBody(created: false, reassigned: true))
                : new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId, configured: true, stamp: stamp),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        var provisioner = new RemoteHostProvisioner(NewHostClient(pipe), NewErp(handler, Tok1), () => Machine,
            () => "");

        var result = await provisioner.TryRebindAsync(manual: true);

        Assert.NotNull(result);
        Assert.Equal(RemoteProvisionStatus.Registered, result!.Status);
        Assert.Equal(7, provisioner.HostId);
        Assert.Equal(RustDeskId, provisioner.RustDeskId);
        Assert.Same(result, provisioner.LastResult);
    }

    [Fact]
    public async Task ProvisionerTryRepairUpdatesStateAndKeepsPreviousResultOnFailure()
    {
        using var lang = new EnglishScope();
        string pipe = NewPipeName();
        string stamp = RemoteSecrets.Stamp(Password, TestRemoteConfig.Server, TestRemoteConfig.Server,
            TestRemoteConfig.ServerKey);
        int calls = 0;
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call =>
            {
                if (++calls == 1 && call.Path == "/Remote/Get/Hosts")
                    return JsonOk(new JsonObject
                    {
                        ["hosts"] = new JsonArray(OwnHostJson()),
                        ["isAdmin"] = false,
                        ["server"] = TestRemoteConfig.Server,
                        ["serverKey"] = TestRemoteConfig.ServerKey,
                    });
                return Json(HttpStatusCode.BadRequest, "\"server rejected repair\"");
            },
        };
        using var server = new FakePipeHost(pipe, request => request.Command switch
        {
            RemoteCommands.Status => StatusOk(RustDeskId, configured: true, stamp: stamp),
            _ => new RemoteResponse { Ok = false, Code = RemoteErrorCodes.InvalidRequest, Error = "unexpected" },
        });
        var provisioner = new RemoteHostProvisioner(NewHostClient(pipe), NewErp(handler, Tok1), () => Machine,
            () => "");

        var first = await provisioner.TryRepairAsync(manual: true);
        Assert.NotNull(first);
        Assert.Equal(RemoteProvisionStatus.Registered, first!.Status);
        Assert.Equal(7, provisioner.HostId);
        Assert.Equal(RustDeskId, provisioner.RustDeskId);
        Assert.Same(first, provisioner.LastResult);

        var second = await provisioner.TryRepairAsync(manual: true);
        Assert.NotNull(second);
        Assert.Equal(RemoteProvisionStatus.Failed, second!.Status);
        Assert.Equal("server rejected repair", second.Message);
        Assert.Same(first, provisioner.LastResult);
        Assert.Equal(7, provisioner.HostId);
        Assert.Equal(RustDeskId, provisioner.RustDeskId);
    }

    [Fact]
    public void RebindAndRepairResultMessagesAlwaysHaveFallbackText()
    {
        using var lang = new EnglishScope();
        var rebound = new RemoteProvisionResult(RemoteProvisionStatus.Registered,
            "This PC was rebound as remote host bk12-pc and its remote password was reset.");
        Assert.Equal(rebound.Message, RemoteWorkspace.RebindResultMessage(rebound));
        Assert.Equal("This PC is rebound as a remote host.",
            RemoteWorkspace.RebindResultMessage(rebound with { Message = "" }));
        Assert.Equal("Could not rebind this PC as a remote host.",
            RemoteWorkspace.RebindResultMessage(new RemoteProvisionResult(RemoteProvisionStatus.Failed, " ")));
        Assert.Equal("Could not rebind this PC as a remote host.",
            RemoteWorkspace.RebindResultMessage(null));

        var repaired = new RemoteProvisionResult(RemoteProvisionStatus.Registered,
            "Remote configuration was repaired.");
        Assert.Equal(repaired.Message, RemoteWorkspace.RepairResultMessage(repaired));
        Assert.Equal("Remote configuration is repaired.",
            RemoteWorkspace.RepairResultMessage(repaired with { Message = "" }));
        Assert.Equal("Could not repair the remote configuration.",
            RemoteWorkspace.RepairResultMessage(new RemoteProvisionResult(RemoteProvisionStatus.Failed, " ")));
        Assert.Equal("Could not repair the remote configuration.",
            RemoteWorkspace.RepairResultMessage(null));
    }

    [Fact]
    public void RemoteHostActionMessagesAreLocalized()
    {
        foreach (string key in new[]
                 {
                     "Register this PC",
                     "Register or refresh this PC as a remote host under your ERP account.",
                     "Registering this PC...",
                     "Rebind this PC",
                     "Bind this PC to your ERP account again and reset its remote password.",
                     "Rebinding this PC...",
                     "Repair remote config",
                     "Fetch the host settings from the ERP server and repair the local remote configuration.",
                     "Repairing remote configuration...",
                     "The remote host service is starting. Try again in a moment.",
                     "This PC was rebound to your ERP account as remote host {0}.",
                     "This PC was rebound as remote host {0} and its remote password was reset.",
                     "This PC is rebound as a remote host.",
                     "Could not rebind this PC as a remote host.",
                     "Could not rebind this PC as a remote host: {0}",
                     "This PC is bound to another ERP account. Rebind this PC first.",
                     "No remote host record was found for this PC. Re-register this PC first.",
                     "Remote configuration was repaired.",
                     "Remote configuration is already up to date.",
                     "Remote configuration is repaired.",
                     "Could not repair the remote configuration.",
                     "Could not repair the remote configuration: {0}",
                     "Could not write the BkRemote viewer configuration: {0}",
                     "Fixed",
                     "Locked",
                 })
        {
            Assert.True(TranslationsZh.Map.TryGetValue(key, out string? zh), key);
            Assert.False(string.IsNullOrWhiteSpace(zh), key);
        }
        Assert.Equal("重新注册", TranslationsZh.Map["Register this PC"]);
        Assert.Equal("重新绑定", TranslationsZh.Map["Rebind this PC"]);
        Assert.Equal("修复远程配置", TranslationsZh.Map["Repair remote config"]);
        Assert.Equal("固定", TranslationsZh.Map["Fixed"]);
        Assert.Equal("锁定", TranslationsZh.Map["Locked"]);
    }

    [Fact]
    public void ViewerExePrefersEnvironmentThenReportedThenNewestRuntime()
    {
        string dir = NewTempDir();
        string? oldEnv = Environment.GetEnvironmentVariable(RemoteComponent.ViewerEnvVar);
        try
        {
            string root = Path.Combine(dir, "runtime");
            string oldDir = Path.Combine(root, "aaaaaaaaaaaaaaaa");
            string newDir = Path.Combine(root, "bbbbbbbbbbbbbbbb");
            string oldExe = Path.Combine(oldDir, RemotePaths.ViewerExeName);
            string newExe = Path.Combine(newDir, RemotePaths.ViewerExeName);
            Directory.CreateDirectory(oldDir);
            Directory.CreateDirectory(newDir);
            File.WriteAllText(oldExe, "old");
            File.WriteAllText(newExe, "new");
            Directory.SetLastWriteTimeUtc(oldDir, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            Directory.SetLastWriteTimeUtc(newDir, new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));

            Environment.SetEnvironmentVariable(RemoteComponent.ViewerEnvVar, null);
            Assert.Equal(newExe, RemoteComponent.ViewerExe(null, root));
            Assert.Equal(oldExe, RemoteComponent.ViewerExe(oldExe, root));
            Assert.Equal(newExe, RemoteComponent.ViewerExe(Path.Combine(dir, "missing", RemotePaths.ViewerExeName), root));
            Assert.Equal("", RemoteComponent.ViewerExe(null, Path.Combine(dir, "absent")));

            string envExe = Path.Combine(dir, "custom", RemotePaths.ViewerExeName);
            Directory.CreateDirectory(Path.GetDirectoryName(envExe)!);
            File.WriteAllText(envExe, "custom");
            Environment.SetEnvironmentVariable(RemoteComponent.ViewerEnvVar, envExe);
            Assert.Equal(envExe, RemoteComponent.ViewerExe(oldExe, root));
        }
        finally
        {
            Environment.SetEnvironmentVariable(RemoteComponent.ViewerEnvVar, oldEnv);
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void RemoteTrayEntryIsHiddenWhenComponentIsNotInstalled()
    {
        using var data = new DataDirScope();
        using var lang = new EnglishScope();
        AppModules.SetKeys(Array.Empty<string>());
        try
        {
            RemoteComponent.SetInstalledForTests(false);
            Assert.False(RemoteComponent.IsInstalled);
            Assert.DoesNotContain(TrayIcon.WorkspaceItems(_ => { }), i => i.Module == ModuleKind.Remote);

            RemoteComponent.SetInstalledForTests(true);
            Assert.True(RemoteComponent.IsInstalled);
            Assert.Equal("0.0.0.0", RemoteComponent.Version);
            var item = Assert.Single(TrayIcon.WorkspaceItems(_ => { }), i => i.Module == ModuleKind.Remote);
            Assert.Equal("REMOTE", item.Label);

            // Turning the module off in settings hides it even while the component is installed.
            AppModules.Save(new[] { AppModule.Remote });
            Assert.DoesNotContain(TrayIcon.WorkspaceItems(_ => { }), i => i.Module == ModuleKind.Remote);
        }
        finally
        {
            AppModules.SetKeys(Array.Empty<string>());
            RemoteComponent.SetInstalledForTests(null);
        }
    }

    [Fact]
    public void ConnectArgumentsUsePasswordForOwnHostsAndApprovalForOthers()
    {
        Assert.Equal(new[] { "--connect", RustDeskId, "--password", Password },
            RemoteSessionHost.BuildConnectArguments(RustDeskId, Password, requestApproval: false));
        Assert.Equal(new[] { "--connect", RustDeskId, "--password", Password },
            RemoteSessionHost.BuildConnectArguments(RustDeskId, Password, requestApproval: true));
        Assert.Equal(new[] { "--connect", RustDeskId, "--request-approval" },
            RemoteSessionHost.BuildConnectArguments(RustDeskId, null, requestApproval: true));
        Assert.Equal(new[] { "--connect", RustDeskId },
            RemoteSessionHost.BuildConnectArguments(RustDeskId, "", requestApproval: false));
    }

    [Fact]
    public void RustDeskIdValidation()
    {
        Assert.True(RemoteSessionHost.IsRustDeskId("123456"));
        Assert.True(RemoteSessionHost.IsRustDeskId("123456789012345"));
        Assert.False(RemoteSessionHost.IsRustDeskId("12345"));
        Assert.False(RemoteSessionHost.IsRustDeskId("1234567890123456"));
        Assert.False(RemoteSessionHost.IsRustDeskId("12345a"));
        Assert.False(RemoteSessionHost.IsRustDeskId(""));
        Assert.False(RemoteSessionHost.IsRustDeskId(null));
    }

    [Fact]
    public async Task GetNasParsesFoldersAndAddresses()
    {
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call =>
            {
                Assert.Equal("GET", call.Method);
                Assert.Equal("/Remote/Get/Nas", call.Path);
                Assert.Equal(Tok1, call.Token);
                return JsonOk(new JsonObject
                {
                    ["folders"] = new JsonArray(
                        new JsonObject { ["name"] = "bob", ["path"] = "bob" },
                        new JsonObject { ["name"] = " 财务部 ", ["path"] = " public/财务部 " },
                        new JsonObject { ["name"] = "no-path", ["path"] = "" },
                        new JsonObject { ["name"] = "", ["path"] = "ignored" }),
                    ["addresses"] = new JsonArray(
                        new JsonObject { ["localPrefix"] = "192.0.2.", ["host"] = "192.0.2.9" },
                        new JsonObject { ["localPrefix"] = "", ["host"] = " 10.1.1.5 " },
                        new JsonObject { ["localPrefix"] = "", ["host"] = "bad host" }),
                });
            },
        };

        var reply = await NewErp(handler, Tok1).GetNasAsync();

        Assert.Equal(3, reply.Folders.Count);
        Assert.Equal(new RemoteNasFolderDto("bob", "bob"), reply.Folders[0]);
        Assert.Equal(new RemoteNasFolderDto("财务部", "public/财务部"), reply.Folders[1]);
        Assert.Equal(new RemoteNasFolderDto("no-path", "no-path"), reply.Folders[2]);

        Assert.Equal(2, reply.Addresses.Count);
        Assert.Equal(new RemoteNasAddressDto("192.0.2.", "192.0.2.9"), reply.Addresses[0]);
        Assert.Equal(new RemoteNasAddressDto("", "10.1.1.5"), reply.Addresses[1]);
    }

    [Fact]
    public async Task GetNasCredentialParsesAccountAndRejectsIncompleteReplies()
    {
        var handler = new RoamTests.FakeErpHandler
        {
            Respond = call =>
            {
                Assert.Equal("GET", call.Method);
                Assert.Equal("/Remote/Get/NasCredential", call.Path);
                Assert.Equal(Tok1, call.Token);
                return JsonOk(new JsonObject
                {
                    ["username"] = "  Bob ",
                    ["password"] = " P@ss word ",
                });
            },
        };

        var credential = await NewErp(handler, Tok1).GetNasCredentialAsync();
        Assert.Equal("bob", credential.Username);
        Assert.Equal(" P@ss word ", credential.Password);

        foreach (var body in new[]
                 {
                     new JsonObject { ["username"] = "", ["password"] = "secret" },
                     new JsonObject { ["username"] = "bob", ["password"] = "" },
                     new JsonObject { ["username"] = "bad user", ["password"] = "secret" },
                 })
        {
            var invalid = new RoamTests.FakeErpHandler { Respond = _ => JsonOk(body) };
            var ex = await Assert.ThrowsAsync<RemoteApiException>(
                () => NewErp(invalid, Tok1).GetNasCredentialAsync());
            Assert.Equal("bad_response", ex.Code);
        }
    }

    [Fact]
    public void NasShareRootReducesUncPathToTheShare()
    {
        Assert.Equal(@"\\192.0.2.9\bob", RemoteNasRouting.BuildShareRoot(@"\\192.0.2.9\bob"));
        Assert.Equal(@"\\192.0.2.9\public",
            RemoteNasRouting.BuildShareRoot(@"\\192.0.2.9\public\财务部\docs"));
        Assert.Null(RemoteNasRouting.BuildShareRoot(@"192.0.2.9\bob"));
        Assert.Null(RemoteNasRouting.BuildShareRoot(@"\\192.0.2.9"));
        Assert.Null(RemoteNasRouting.BuildShareRoot(@"\\bad host\bob"));
        Assert.Null(RemoteNasRouting.BuildShareRoot(@"\\192.0.2.9\"));
        Assert.Null(RemoteNasRouting.BuildShareRoot(@"\\192.0.2.9\..\bob"));
    }

    [Fact]
    public void NasOpenerConnectsWithErpCredentialsBeforeOpening()
    {
        string? connectedRoot = null, connectedUser = null, connectedPassword = null;
        string? opened = null;
        var opener = new RemoteNasOpener(
            path => opened = path,
            (root, user, password) =>
            {
                connectedRoot = root;
                connectedUser = user;
                connectedPassword = password;
                return RemoteNasConnection.ErrorSuccess;
            });

        Assert.True(opener.TryOpen(@"\\192.0.2.9\public\财务部",
            new RemoteNasCredentialDto("bob", " P@ss word "), out string error));
        Assert.Equal("", error);
        Assert.Equal(@"\\192.0.2.9\public", connectedRoot);
        Assert.Equal("bob", connectedUser);
        Assert.Equal(" P@ss word ", connectedPassword);
        Assert.Equal(@"\\192.0.2.9\public\财务部", opened);
    }

    [Fact]
    public void NasOpenerUsesExistingWindowsCredentialsBeforeAskingErp()
    {
        foreach (int usable in new[] { RemoteNasConnection.ErrorSuccess, RemoteNasConnection.ErrorAlreadyAssigned,
                     RemoteNasConnection.ErrorSessionCredentialConflict })
        {
            bool opened = false, erpConnectCalled = false;
            var opener = new RemoteNasOpener(
                _ => opened = true,
                (_, _, _) =>
                {
                    erpConnectCalled = true;
                    return RemoteNasConnection.ErrorSuccess;
                },
                _ => usable);

            Assert.True(opener.TryOpenExisting(@"\\192.0.2.9\bob\docs", out bool needsCredential, out string error));
            Assert.False(needsCredential);
            Assert.Equal("", error);
            Assert.True(opened);
            Assert.False(erpConnectCalled);
        }

        bool fallbackOpen = false, credentialConnectCalled = false;
        var fallback = new RemoteNasOpener(
            _ => fallbackOpen = true,
            (_, _, _) =>
            {
                credentialConnectCalled = true;
                return RemoteNasConnection.ErrorSuccess;
            },
            _ => 1326);
        Assert.False(fallback.TryOpenExisting(@"\\192.0.2.9\bob", out bool need, out string fallbackError));
        Assert.True(need);
        Assert.Equal("", fallbackError);
        Assert.False(fallbackOpen);
        Assert.False(credentialConnectCalled);

        bool invalidOpen = false;
        var invalid = new RemoteNasOpener(_ => invalidOpen = true, connectExisting: _ => 0);
        Assert.False(invalid.TryOpenExisting(@"\\bad host\bob", out bool invalidNeedsCredential,
            out string invalidError));
        Assert.False(invalidNeedsCredential);
        Assert.NotEmpty(invalidError);
        Assert.False(invalidOpen);

        var unreachable = new RemoteNasOpener(connectExisting: _ => 53);
        Assert.False(unreachable.TryOpenExisting(@"\\192.0.2.9\bob", out bool unreachableNeedsCredential,
            out string unreachableError));
        Assert.False(unreachableNeedsCredential);
        Assert.NotEmpty(unreachableError);
    }

    [Fact]
    public void NasOpenerTreatsExistingConnectionsAsUsableButReportsAccessFailures()
    {
        foreach (int existing in new[] { RemoteNasConnection.ErrorAlreadyAssigned,
                     RemoteNasConnection.ErrorSessionCredentialConflict })
        {
            bool opened = false;
            var opener = new RemoteNasOpener(_ => opened = true, (_, _, _) => existing);
            Assert.True(opener.TryOpen(@"\\192.0.2.9\bob",
                new RemoteNasCredentialDto("bob", "secret"), out string loopError));
            Assert.Equal("", loopError);
            Assert.True(opened);
        }

        bool failedOpen = false;
        var failing = new RemoteNasOpener(_ => failedOpen = true, (_, _, _) => 1326);
        Assert.False(failing.TryOpen(@"\\192.0.2.9\bob",
            new RemoteNasCredentialDto("bob", "bad-secret"), out string error));
        Assert.False(failedOpen);
        Assert.NotEmpty(error);
        Assert.DoesNotContain("bad-secret", error);

        bool untouchedOpen = false;
        var untouched = new RemoteNasOpener(_ => untouchedOpen = true, (_, _, _) => 0);
        Assert.True(untouched.TryOpen(@"\\192.0.2.9\bob", out _));
        Assert.True(untouchedOpen);
    }

    [Fact]
    public void NasCredentialMessagesAreLocalized()
    {
        foreach (string key in new[]
                 {
                     "The ERP server did not return valid NAS credentials.",
                     "The NAS denied this ERP account access to the folder.",
                     "The NAS did not accept the ERP account user name or password. If you changed your ERP password recently, ask the administrator to sync it to the NAS.",
                     "The NAS cannot be reached. Check the network or VPN connection and try again.",
                     "Windows could not connect to the NAS: {0}",
                 })
        {
            Assert.True(TranslationsZh.Map.TryGetValue(key, out string? zh), key);
            Assert.False(string.IsNullOrWhiteSpace(zh), key);
        }
    }

    [Fact]
    public void NasHostSelectionUsesPrefixRulesThenConfiguredFallback()
    {
        RemoteNasAddressDto[] addresses =
        [
            new("", "10.1.1.5"),
            new("192.0.2.", "192.0.2.9"),
        ];

        Assert.Equal("192.0.2.9",
            RemoteNasRouting.SelectHost(addresses, new[] { "10.1.1.8", "192.0.2.25" }));
        Assert.Equal("10.1.1.5",
            RemoteNasRouting.SelectHost(addresses, new[] { "10.1.1.8" }));
        // "192.0.20.x" does not match the "192.0.2." prefix.
        Assert.Equal("10.1.1.5",
            RemoteNasRouting.SelectHost(addresses, new[] { "192.0.20.5" }));
        Assert.Equal("10.1.1.5", RemoteNasRouting.SelectHost(addresses, Array.Empty<string>()));
        Assert.Equal("192.0.2.9",
            RemoteNasRouting.SelectHost(addresses, new[] { " 192.0.2.7 " }));

        // Without a fallback entry, unmatched addresses mean no usable host.
        Assert.Equal("",
            RemoteNasRouting.SelectHost(new[] { new RemoteNasAddressDto("192.0.2.", "192.0.2.9") },
                new[] { "10.1.1.8" }));
        // Invalid hosts are ignored even if they come from a malformed reply.
        Assert.Equal("",
            RemoteNasRouting.SelectHost(
                new[] { new RemoteNasAddressDto("", "bad host"), new RemoteNasAddressDto("", "") },
                new[] { "10.1.1.8" }));
    }

    [Fact]
    public void NasUncPathValidatesHostAndFolderSegments()
    {
        Assert.Equal(@"\\192.0.2.9\bob", RemoteNasRouting.BuildUncPath("192.0.2.9", "bob"));
        Assert.Equal(@"\\192.0.2.9\财务部",
            RemoteNasRouting.BuildUncPath(" 192.0.2.9 ", " /财务部/ "));
        Assert.Equal(@"\\nas.local\public\docs",
            RemoteNasRouting.BuildUncPath("nas.local", @"public\\docs"));
        Assert.Equal(@"\\192.0.2.9\bob", RemoteNasRouting.BuildUncPath("192.0.2.9", "bob/"));

        Assert.Null(RemoteNasRouting.BuildUncPath("", "bob"));
        Assert.Null(RemoteNasRouting.BuildUncPath("bad host", "bob"));
        Assert.Null(RemoteNasRouting.BuildUncPath("192.0.2.9/x", "bob"));
        Assert.Null(RemoteNasRouting.BuildUncPath("192.0.2.9", ""));
        Assert.Null(RemoteNasRouting.BuildUncPath("192.0.2.9", "   "));
        Assert.Null(RemoteNasRouting.BuildUncPath("192.0.2.9", "public/../secret"));
        Assert.Null(RemoteNasRouting.BuildUncPath("192.0.2.9", "."));
        Assert.Null(RemoteNasRouting.BuildUncPath("192.0.2.9", "public/a:b"));
        Assert.Null(RemoteNasRouting.BuildUncPath("192.0.2.9", "public/a*b"));
        Assert.Null(RemoteNasRouting.BuildUncPath("192.0.2.9", "public/\nsecret"));
    }

    [Fact]
    public void NasOpenerInvokesShellAndReportsFailures()
    {
        string? opened = null;
        var opener = new RemoteNasOpener(path => opened = path);

        Assert.True(opener.TryOpen(@"\\192.0.2.9\bob", out string error));
        Assert.Equal("", error);
        Assert.Equal(@"\\192.0.2.9\bob", opened);

        var failing = new RemoteNasOpener(_ => throw new System.ComponentModel.Win32Exception("boom"));
        Assert.False(failing.TryOpen(@"\\192.0.2.9\bob", out error));
        Assert.Equal("boom", error);
    }

    [Fact]
    public void EachConnectionPicksItsOwnNewSessionWindow()
    {
        IntPtr first = new(101), second = new(202), third = new(303);
        Assert.Equal(third, RemoteSessionHost.PickNewSessionWindow(new[] { first, second }, new[] { first, second, third }));
        Assert.Equal(third, RemoteSessionHost.PickNewSessionWindow(new[] { first, second }, new[] { second, third }));
        Assert.Equal(IntPtr.Zero, RemoteSessionHost.PickNewSessionWindow(new[] { first, second }, new[] { first, second }));
        Assert.Equal(first, RemoteSessionHost.PickNewSessionWindow(Array.Empty<IntPtr>(), new[] { first, second }));
        Assert.Equal(IntPtr.Zero, RemoteSessionHost.PickNewSessionWindow(Array.Empty<IntPtr>(), Array.Empty<IntPtr>()));
    }

    [Fact]
    public void ConfigStampIsStableAndChangesWithEveryInput()
    {
        string server = TestRemoteConfig.Server;
        string key = TestRemoteConfig.ServerKey;
        string stamp = RemoteSecrets.Stamp(Password, server, server, key);
        Assert.Equal(16, stamp.Length);
        Assert.Equal(stamp, RemoteSecrets.Stamp(Password, server, server, key));
        Assert.NotEqual(stamp, RemoteSecrets.Stamp("OtherPassw0rd", server, server, key));
        Assert.NotEqual(stamp, RemoteSecrets.Stamp(Password, "203.0.113.11", "203.0.113.11", key));
        Assert.NotEqual(stamp, RemoteSecrets.Stamp(Password, server, "relay.example.com", key));
        Assert.NotEqual(stamp, RemoteSecrets.Stamp(Password, server, server, "AAAAAAAAAAAAAAAAAAAAAA=="));
    }
}
