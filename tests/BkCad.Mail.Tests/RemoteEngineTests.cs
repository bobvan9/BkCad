using System.IO.Compression;
using System.IO.Pipes;
using System.Text;
using BkCad.Remote;
using BkCad.RemoteHost;

namespace BkCad.Mail.Tests;

public class RemoteEngineTests
{
    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "bkremote-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [Fact]
    public void HostConfigWritesServerPasswordApprovalAndPreservesOtherKeys()
    {
        string dir = TempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "BkRemote.toml"), "enc_id = 'abc'\npassword = 'old'\n");
            File.WriteAllText(Path.Combine(dir, "BkRemote2.toml"),
                "rendezvous_server = 'old:21116'\nnat_type = 1\n[options]\napprove-mode = 'password'\nkeep-me = 'yes'\n");
            var first = BkRemoteConfig.ApplyHostConfig(dir, "Passw0rdTest", null,
                "203.0.113.10", "relay.example.com", TestRemoteConfig.ServerKey);
            Assert.True(first.ConfigChanged);
            Assert.True(first.OptionsChanged);
            Assert.Equal(RemoteSecrets.SaltLength, first.Salt.Length);

            string config = File.ReadAllText(Path.Combine(dir, "BkRemote.toml"));
            Assert.Contains("password = 'Passw0rdTest'", config);
            Assert.Contains("enc_id = 'abc'", config);
            string options = File.ReadAllText(Path.Combine(dir, "BkRemote2.toml"));
            Assert.Contains("rendezvous_server = '203.0.113.10:21116'", options);
            Assert.Contains("custom-rendezvous-server = '203.0.113.10'", options);
            Assert.Contains("relay-server = 'relay.example.com'", options);
            Assert.Contains("key = '" + TestRemoteConfig.ServerKey + "'", options);
            Assert.Contains("approve-mode = 'both'", options);
            Assert.Contains("verification-method = 'use-permanent-password'", options);
            Assert.Contains("allow-hide-cm = 'N'", options);
            Assert.Contains("disable-change-id = 'Y'", options);
            Assert.Contains("disable-change-permanent-password = 'Y'", options);
            Assert.Contains("nat_type = 1", options);
            Assert.Contains("keep-me = 'yes'", options);

            var second = BkRemoteConfig.ApplyHostConfig(dir, "Passw0rdTest", first.Salt,
                "203.0.113.10", "relay.example.com", TestRemoteConfig.ServerKey);
            Assert.False(second.ConfigChanged);
            Assert.False(second.OptionsChanged);
            Assert.Equal(first.Salt, second.Salt);
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void ViewerConfigDoesNotAddHostOnlyOptions()
    {
        string dir = TempDir();
        try
        {
            Assert.True(BkRemoteConfig.ApplyViewerConfig(dir, "203.0.113.10", null, TestRemoteConfig.ServerKey));
            string options = File.ReadAllText(Path.Combine(dir, "BkRemote2.toml"));
            Assert.Contains("custom-rendezvous-server = '203.0.113.10'", options);
            Assert.Contains("relay-server = '203.0.113.10'", options);
            Assert.Contains("key = '" + TestRemoteConfig.ServerKey + "'", options);
            Assert.DoesNotContain("approve-mode", options);
            Assert.DoesNotContain("disable-change-id", options);
            string local = File.ReadAllText(Path.Combine(dir, RemotePaths.LocalConfigFileName));
            Assert.Contains("enable-open-new-connections-in-tabs = 'N'", local);
            Assert.False(BkRemoteConfig.ApplyViewerConfig(dir, "203.0.113.10", null, TestRemoteConfig.ServerKey));
            Assert.False(BkRemoteConfig.ApplyViewerConfig(dir, "bad host!", null, TestRemoteConfig.ServerKey));
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void ViewerConfigForcesSeparateWindowsAndPreservesLocalSettings()
    {
        string dir = TempDir();
        try
        {
            string localPath = Path.Combine(dir, RemotePaths.LocalConfigFileName);
            File.WriteAllText(localPath,
                "remote_id = '123456789'\n[options]\nenable-open-new-connections-in-tabs = 'Y'\nother = 'keep'\n[ui_flutter]\nwindow = 'value'\n");
            Assert.True(BkRemoteConfig.ApplyViewerConfig(dir, "203.0.113.10", null, TestRemoteConfig.ServerKey));
            string local = File.ReadAllText(localPath);
            Assert.Contains("remote_id = '123456789'", local);
            Assert.Contains("enable-open-new-connections-in-tabs = 'N'", local);
            Assert.Contains("other = 'keep'", local);
            Assert.Contains("[ui_flutter]", local);
            Assert.Contains("window = 'value'", local);
            Assert.DoesNotContain("rendezvous_server", local);
            Assert.DoesNotContain("custom-rendezvous-server", local);
            Assert.False(BkRemoteConfig.ApplyViewerConfig(dir, "203.0.113.10", null, TestRemoteConfig.ServerKey));
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void ViewerConfigFitsRemoteDesktopAndPreservesPeerSettings()
    {
        string dir = TempDir();
        try
        {
            string peers = Path.Combine(dir, RemotePaths.PeersDirName);
            Directory.CreateDirectory(peers);
            string peerPath = Path.Combine(peers, "388434675.toml");
            File.WriteAllText(peerPath,
                "view_style = 'original'\n" +
                "scroll_style = 'scrollauto'\n" +
                "disable_audio = false\n" +
                "edge_scroll_edge_thickness = 100\n" +
                "keyboard_mode = 'map'\n" +
                "[options]\n" +
                "custom = 'keep'\n" +
                "[ui_flutter]\n" +
                "window = 'value'\n" +
                "[info]\n" +
                "platform = 'Windows'\n");
            string legacyPeerPath = Path.Combine(peers, "123456789.toml");
            File.WriteAllText(legacyPeerPath,
                "# legacy peer\n[options]\nquality = 'best'\n");
            string defaultPath = Path.Combine(dir, RemotePaths.DefaultConfigFileName);
            File.WriteAllText(defaultPath,
                "[options]\nview_style = 'original'\nscroll_style = 'scrollauto'\nkeep = 'yes'\n");

            Assert.True(BkRemoteConfig.ApplyViewerConfig(dir, "203.0.113.10", null, TestRemoteConfig.ServerKey));

            string peer = File.ReadAllText(peerPath);
            Assert.Contains("view_style = 'adaptive'", peer);
            Assert.Contains("scroll_style = 'scrollbar'", peer);
            Assert.Contains("disable_audio = true", peer);
            Assert.Contains("edge_scroll_edge_thickness = 100", peer);
            Assert.Contains("keyboard_mode = 'map'", peer);
            Assert.Contains("[options]\ncustom = 'keep'", peer);
            Assert.Contains("[ui_flutter]\nwindow = 'value'\n[info]\nplatform = 'Windows'", peer);
            Assert.DoesNotContain("view_style = 'original'", peer);
            Assert.DoesNotContain("scroll_style = 'scrollauto'", peer);
            Assert.DoesNotContain("disable_audio = false", peer);
            Assert.DoesNotContain("disable_audio = 'true'", peer);

            string legacy = File.ReadAllText(legacyPeerPath);
            Assert.StartsWith("# legacy peer\nview_style = 'adaptive'\nscroll_style = 'scrollbar'\ndisable_audio = true\n", legacy);
            Assert.Contains("[options]\nquality = 'best'", legacy);

            string defaults = File.ReadAllText(defaultPath);
            Assert.Contains("view_style = 'adaptive'", defaults);
            Assert.Contains("scroll_style = 'scrollbar'", defaults);
            Assert.Contains("disable_audio = 'Y'", defaults);
            Assert.Contains("keep = 'yes'", defaults);
            Assert.DoesNotContain("view_style = 'original'", defaults);
            Assert.DoesNotContain("scroll_style = 'scrollauto'", defaults);

            Assert.False(BkRemoteConfig.ApplyViewerConfig(dir, "203.0.113.10", null, TestRemoteConfig.ServerKey));
            Assert.False(BkRemoteConfig.ApplyViewerConfig(dir, "bad host!", null, TestRemoteConfig.ServerKey));

            string newConfigDir = Path.Combine(dir, "fresh");
            Assert.True(BkRemoteConfig.ApplyViewerConfig(newConfigDir, "203.0.113.10", null, TestRemoteConfig.ServerKey));
            string freshDefaults = File.ReadAllText(Path.Combine(newConfigDir, RemotePaths.DefaultConfigFileName));
            Assert.Contains("view_style = 'adaptive'", freshDefaults);
            Assert.Contains("scroll_style = 'scrollbar'", freshDefaults);
            Assert.Contains("disable_audio = 'Y'", freshDefaults);
            Assert.False(Directory.Exists(Path.Combine(newConfigDir, RemotePaths.PeersDirName)));
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void SecretsAndProtocolValidation()
    {
        string password = RemoteSecrets.GeneratePassword();
        Assert.Equal(RemoteSecrets.PasswordLength, password.Length);
        Assert.True(RemoteSecrets.IsValidPassword(password));
        Assert.False(RemoteSecrets.IsValidPassword("123"));
        Assert.False(RemoteSecrets.IsValidPassword("bad password"));
        Assert.True(RemoteSecrets.IsValidServer("203.0.113.10:21116"));
        Assert.False(RemoteSecrets.IsValidServer("http://bad"));
        Assert.True(RemoteSecrets.IsValidKey(TestRemoteConfig.ServerKey));
        var response = new RemoteResponse { Ok = true, Status = new RemoteStatusDto { RustDeskId = "123456789", Ready = true } };
        string json = RemoteProtocol.Serialize(response);
        RemoteResponse? parsed = RemoteProtocol.Deserialize<RemoteResponse>(json);
        Assert.NotNull(parsed);
        Assert.True(parsed!.Ok);
        Assert.Equal("123456789", parsed.Status?.RustDeskId);
    }

    [Fact]
    public void CmApprovalStateTracksPendingUntilAccepted()
    {
        var state = new CmApprovalLogState();
        DateTime now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
        ProcessCmLog(state, now,
            CmLog("src\\ui_cm_interface.rs:862", "Got new connection"),
            CmLog("src\\ui_cm_interface.rs:816", "ipc task begin"),
            CmLog("src\\ui_cm_interface.rs:522", "Clipboard is enabled from client peer, actually useless: type 2"),
            CmLog("src\\ui_cm_interface.rs:536", "Clipboard is enabled"));
        Assert.False(state.HasPending);

        ProcessCmLog(state, now,
            CmLog("src\\ui_cm_interface.rs:558", "conn_id: 42"),
            CmLog("src\\ui_cm_interface.rs:522", "Clipboard is enabled from client peer, actually useless: type 2"));
        Assert.True(state.HasPending);
        Assert.Equal(1, state.PendingCount);
        Assert.Equal(0, state.AuthorizedCount);

        ProcessCmLog(state, now,
            CmLog("src\\ui_cm_interface.rs:509", "Clipboard is enabled from client peer: type 1"),
            CmLog("src\\ui_cm_interface.rs:536", "Clipboard is enabled"));
        Assert.False(state.HasPending);
        Assert.Equal(1, state.AuthorizedCount);

        ProcessCmLog(state, now, CmLog("src\\ui_cm_interface.rs:841", "ipc task end"));
        Assert.Equal(0, state.AuthorizedCount);
    }

    [Fact]
    public void CmApprovalStateClearsPendingWhenRequestEndsAndIgnoresIdleTasks()
    {
        var state = new CmApprovalLogState();
        DateTime now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
        ProcessCmLog(state, now,
            CmLog("src\\ui_cm_interface.rs:816", "ipc task begin"),
            CmLog("src\\ui_cm_interface.rs:522", "Clipboard is enabled from client peer, actually useless: type 2"),
            CmLog("src\\ui_cm_interface.rs:558", "conn_id: 44"),
            CmLog("src\\ui_cm_interface.rs:509", "Clipboard is enabled from client peer: type 1"));
        Assert.False(state.HasPending);
        Assert.Equal(1, state.AuthorizedCount);

        ProcessCmLog(state, now,
            CmLog("src\\ui_cm_interface.rs:816", "ipc task begin"),
            CmLog("src\\ui_cm_interface.rs:522", "Clipboard is enabled from client peer, actually useless: type 2"),
            CmLog("src\\ui_cm_interface.rs:558", "conn_id: 45"),
            CmLog("src\\ui_cm_interface.rs:522", "Clipboard is enabled from client peer, actually useless: type 2"));
        Assert.True(state.HasPending);

        ProcessCmLog(state, now,
            CmLog("src\\ui_cm_interface.rs:569", "cm ipc connection closed from connection request"),
            CmLog("src\\ui_cm_interface.rs:841", "ipc task end"));
        Assert.True(state.HasPending);
        Assert.Equal(1, state.AuthorizedCount);
        Assert.Equal(1, state.AmbiguousTaskEnds);
        state.ResolveAmbiguousTaskEnd(pendingEnded: true);
        Assert.False(state.HasPending);
        Assert.Equal(1, state.AuthorizedCount);
        Assert.Equal(0, state.AmbiguousTaskEnds);

        ProcessCmLog(state, now,
            CmLog("src\\ui_cm_interface.rs:816", "ipc task begin"),
            CmLog("src\\ui_cm_interface.rs:522", "Clipboard is enabled from client peer, actually useless: type 2"),
            CmLog("src\\ui_cm_interface.rs:558", "conn_id: 46"),
            CmLog("src\\ui_cm_interface.rs:522", "Clipboard is enabled from client peer, actually useless: type 2"));
        Assert.True(state.HasPending);
        ProcessCmLog(state, now,
            CmLog("src\\ui_cm_interface.rs:569", "cm ipc connection closed from connection request"),
            CmLog("src\\ui_cm_interface.rs:841", "ipc task end"));
        Assert.Equal(1, state.AmbiguousTaskEnds);
        state.ResolveAmbiguousTaskEnd(pendingEnded: false);
        Assert.True(state.HasPending);
        Assert.Equal(0, state.AuthorizedCount);
        ProcessCmLog(state, now, CmLog("src\\ui_cm_interface.rs:841", "ipc task end"));
        Assert.False(state.HasPending);
    }

    [Fact]
    public void CmApprovalStateResetsOnCmRestartAndExpiresStaleRequests()
    {
        var state = new CmApprovalLogState();
        DateTime now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
        ProcessCmLog(state, now,
            CmLog("src\\ui_cm_interface.rs:816", "ipc task begin"),
            CmLog("src\\ui_cm_interface.rs:558", "conn_id: 46"),
            CmLog("src\\ui_cm_interface.rs:522", "Clipboard is enabled from client peer, actually useless: type 2"));
        Assert.True(state.HasPending);

        state.RemoveExpired(now + TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(200));
        Assert.True(state.HasPending);
        state.RemoveExpired(now + TimeSpan.FromSeconds(201), TimeSpan.FromSeconds(200));
        Assert.False(state.HasPending);

        ProcessCmLog(state, now,
            CmLog("src\\ui_cm_interface.rs:816", "ipc task begin"),
            CmLog("src\\ui_cm_interface.rs:558", "conn_id: 47"),
            CmLog("src\\ui_cm_interface.rs:522", "Clipboard is enabled from client peer, actually useless: type 2"));
        Assert.True(state.HasPending);
        ProcessCmLog(state, now,
            CmLog("src\\ipc.rs:776", "quit cm"));
        Assert.False(state.HasPending);
        Assert.Equal(0, state.AuthorizedCount);
    }

    [Fact]
    public void CmLogTailerSkipsHistoryHandlesPartialLinesAndTruncation()
    {
        string dir = TempDir();
        try
        {
            string logDir = Path.Combine(dir, "cm");
            Directory.CreateDirectory(logDir);
            string logPath = Path.Combine(logDir, CmLogTailer.CurrentLogName);
            DateTime now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
            File.WriteAllText(logPath,
                CmLog("src\\ui_cm_interface.rs:816", "ipc task begin") + "\n" +
                CmLog("src\\ui_cm_interface.rs:558", "conn_id: 90") + "\n" +
                CmLog("src\\ui_cm_interface.rs:522", "Clipboard is enabled from client peer, actually useless: type 2") + "\n");

            var state = new CmApprovalLogState();
            var tailer = new CmLogTailer(logDir, state);
            tailer.Poll(now);
            Assert.False(state.HasPending);

            File.AppendAllText(logPath,
                CmLog("src\\ui_cm_interface.rs:558", "conn_id: 91") + "\n" +
                CmLog("src\\ui_cm_interface.rs:522", "Clipboard is enabled from client peer, actually useless: type 2") + "\n");
            tailer.Poll(now);
            Assert.True(state.HasPending);

            string accepted = CmLog("src\\ui_cm_interface.rs:509", "Clipboard is enabled from client peer: type 1") + "\n";
            int split = accepted.Length / 2;
            File.AppendAllText(logPath, accepted[..split]);
            tailer.Poll(now);
            Assert.True(state.HasPending);
            File.AppendAllText(logPath, accepted[split..]);
            tailer.Poll(now);
            Assert.False(state.HasPending);

            File.WriteAllText(logPath,
                CmLog("src\\ipc.rs:776", "Started ipc_cm server at path: \\\\.\\pipe\\BkRemote\\query_cm") + "\n" +
                CmLog("src\\ui_cm_interface.rs:558", "conn_id: 92") + "\n" +
                CmLog("src\\ui_cm_interface.rs:522", "Clipboard is enabled from client peer, actually useless: type 2") + "\n");
            tailer.Poll(now);
            Assert.True(state.HasPending);
        }
        finally { Cleanup(dir); }
    }

    private static string CmLog(string source, string message) =>
        $"[2026-12-26 12:00:00.000000 +08:00] DEBUG [{source}] {message}";

    private static void ProcessCmLog(CmApprovalLogState state, DateTime now, params string[] lines)
    {
        foreach (string line in lines) state.ProcessLine(line, now);
    }

    private static string BuildRuntimeZip(string dir, string exeContent = "stub")
    {
        string src = Path.Combine(dir, "src");
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, RemotePaths.ViewerExeName), exeContent);
        string zip = Path.Combine(dir, "runtime.zip");
        ZipFile.CreateFromDirectory(src, zip);
        return zip;
    }

    [Fact]
    public void RuntimeArchiveExtractsAndReusesMarker()
    {
        string dir = TempDir();
        try
        {
            string zip = BuildRuntimeZip(dir);
            var paths = new RemotePaths(Path.Combine(dir, "data"), Path.Combine(dir, "config"));
            string first = RuntimeArchive.EnsureExtracted(paths, zip, _ => { });
            Assert.True(File.Exists(Path.Combine(first, RemotePaths.ViewerExeName)));
            Assert.True(RuntimeArchive.IsReady(first, RuntimeArchive.Sha256File(zip)));
            Assert.Equal(first, RuntimeArchive.FindReadyRuntime(paths, zip));
            Assert.Equal(first, RuntimeArchive.EnsureExtracted(paths, zip, _ => { }));
            Directory.CreateDirectory(Path.Combine(paths.RuntimeRoot, "0123456789abcdef"));
            RuntimeArchive.CleanupOldRuntimes(paths, first, _ => { });
            Assert.False(Directory.Exists(Path.Combine(paths.RuntimeRoot, "0123456789abcdef")));
            Assert.True(Directory.Exists(first));
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void RuntimeCanLiveOutsideDataRoot()
    {
        string dir = TempDir();
        try
        {
            string zip = BuildRuntimeZip(dir);
            string dataRoot = Path.Combine(dir, "data");
            string customRoot = Path.Combine(dir, "install", "Remote", "runtime");
            var defaultPaths = new RemotePaths(dataRoot, Path.Combine(dir, "config"));
            Assert.Equal(Path.Combine(dataRoot, "runtime"), defaultPaths.RuntimeRoot);
            var relocated = new RemotePaths(dataRoot, Path.Combine(dir, "config"), customRoot);
            Assert.Equal(customRoot, relocated.RuntimeRoot);
            string extracted = RuntimeArchive.EnsureExtracted(relocated, zip, _ => { });
            Assert.StartsWith(customRoot, extracted, StringComparison.OrdinalIgnoreCase);
            Assert.True(RuntimeArchive.IsReady(extracted, RuntimeArchive.Sha256File(zip)));
            Assert.False(Directory.Exists(Path.Combine(dataRoot, "runtime")));
            Assert.Equal(extracted, RuntimeArchive.FindReadyRuntime(relocated, zip));
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void DefaultPathsHonorRuntimeOverride()
    {
        string dir = TempDir();
        string? oldData = Environment.GetEnvironmentVariable(RemotePaths.DataEnvVar);
        string? oldRuntime = Environment.GetEnvironmentVariable(RemotePaths.RuntimeEnvVar);
        try
        {
            string data = Path.Combine(dir, "data");
            string runtime = Path.Combine(dir, "install", "Remote", "runtime");
            Environment.SetEnvironmentVariable(RemotePaths.DataEnvVar, data);
            Environment.SetEnvironmentVariable(RemotePaths.RuntimeEnvVar, runtime);
            var paths = RemotePaths.Default();
            Assert.Equal(data, paths.DataRoot);
            Assert.Equal(runtime, paths.RuntimeRoot);
        }
        finally
        {
            Environment.SetEnvironmentVariable(RemotePaths.DataEnvVar, oldData);
            Environment.SetEnvironmentVariable(RemotePaths.RuntimeEnvVar, oldRuntime);
            Cleanup(dir);
        }
    }

    private sealed class FakeProcess : IRemoteProcess
    {
        public int Id => 4242;
        public bool HasExited { get; private set; }
        public int? ExitCode => HasExited ? 0 : null;
        public bool Killed { get; private set; }
        public void Kill() { Killed = true; HasExited = true; }
        public bool WaitForExit(int milliseconds) => true;
        public void Dispose() { }
    }

    private sealed class FakeLauncher : IRemoteProcessLauncher
    {
        public int Session { get; set; } = 7;
        public int Launches { get; private set; }
        public string? NextId { get; set; } = "123456789";
        public FakeProcess? LastProcess { get; private set; }
        public List<FakeProcess> Processes { get; } = new();
        public int GuardLaunches { get; private set; }
        public FakeProcess? LastGuard { get; private set; }
        public List<FakeProcess> Guards { get; } = new();
        public int GetActiveSessionId() => Session;
        public IRemoteProcess? LaunchServer(string exePath, string workingDir, int sessionId)
        {
            Assert.True(File.Exists(exePath));
            Launches++;
            LastProcess = new FakeProcess();
            Processes.Add(LastProcess);
            return LastProcess;
        }
        public IRemoteProcess? LaunchCmGuard(string hostExePath, string viewerExePath, int watchPid, int sessionId)
        {
            GuardLaunches++;
            LastGuard = new FakeProcess();
            Guards.Add(LastGuard);
            return LastGuard;
        }
        public string? ReadId(string exePath, string workingDir) => NextId;
    }

    private static async Task<RemoteResponse?> SendRequestAsync(
        string pipeName, RemoteRequest request, CancellationToken ct)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(4000, ct);
        byte[] payload = Encoding.UTF8.GetBytes(RemoteProtocol.Serialize(request) + "\n");
        await pipe.WriteAsync(payload, ct);
        await pipe.FlushAsync(ct);
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        string? line = await reader.ReadLineAsync(ct);
        return line == null ? null : RemoteProtocol.Deserialize<RemoteResponse>(line);
    }

    [Fact]
    public async Task SupervisorStaysIdleUntilConfiguredThenRestarts()
    {
        string dir = TempDir();
        try
        {
            string zip = BuildRuntimeZip(dir);
            var paths = new RemotePaths(Path.Combine(dir, "data"), Path.Combine(dir, "config"));
            var fake = new FakeLauncher();
            var supervisor = new RemoteHostSupervisor(paths, zip, _ => { }, fake);
            supervisor.Start();
            RemoteStatusDto? idle = null;
            for (int i = 0; i < 100; i++)
            {
                idle = supervisor.Snapshot();
                if (idle.State == "unconfigured") break;
                await Task.Delay(100);
            }
            Assert.NotNull(idle);
            Assert.Equal("unconfigured", idle!.State);
            Assert.False(idle.Configured);
            Assert.False(idle.Ready);
            Assert.Equal("", idle.Server);
            Assert.Equal(0, fake.Launches);
            Assert.Equal(0, fake.GuardLaunches);
            Assert.False(File.Exists(paths.SystemConfigFile));

            RemoteStatusDto configured = supervisor.Configure(new RemoteRequest
            {
                Command = RemoteCommands.Configure,
                Password = "NewPassw0rd1",
                Server = TestRemoteConfig.Server,
                Key = TestRemoteConfig.ServerKey,
            });
            Assert.True(configured.Configured);
            Assert.True(configured.ServerRunning);
            Assert.Equal(1, fake.Launches);
            Assert.Equal(1, fake.GuardLaunches);
            Assert.NotNull(fake.LastGuard);
            Assert.False(fake.LastGuard!.Killed);
            Assert.True(File.Exists(paths.StateFile));
            Assert.True(File.Exists(paths.SystemConfigFile));
            Assert.Contains("password = 'NewPassw0rd1'", File.ReadAllText(paths.SystemConfigFile));

            RemoteStatusDto refreshed = supervisor.RefreshId();
            Assert.True(refreshed.Ready);
            Assert.Equal("123456789", refreshed.RustDeskId);
            Assert.Equal(TestRemoteConfig.Server, refreshed.Server);

            fake.NextId = "987654321";
            configured = supervisor.Configure(new RemoteRequest
            {
                Command = RemoteCommands.Configure,
                Password = "ChangedPassw0rd2",
                Server = TestRemoteConfig.Server,
                Key = TestRemoteConfig.ServerKey,
            });
            Assert.True(configured.ServerRunning);
            Assert.Equal(2, fake.Launches);
            Assert.Equal(2, fake.GuardLaunches);
            Assert.True(fake.Processes[0].Killed);
            Assert.False(fake.Processes[1].Killed);
            Assert.True(fake.Guards[0].Killed);
            Assert.False(fake.Guards[1].Killed);
            Assert.Contains("password = 'ChangedPassw0rd2'", File.ReadAllText(paths.SystemConfigFile));

            refreshed = supervisor.RefreshId();
            Assert.Equal("987654321", refreshed.RustDeskId);

            await supervisor.StopAsync();
            Assert.True(fake.LastProcess!.Killed);
            Assert.True(fake.LastGuard!.Killed);
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public async Task SupervisorSendsBackgroundHeartbeatWhenReadyAndLinked()
    {
        string dir = TempDir();
        try
        {
            string zip = BuildRuntimeZip(dir);
            var paths = new RemotePaths(Path.Combine(dir, "data"), Path.Combine(dir, "config"));
            var fake = new FakeLauncher { NextId = "123456789" };
            var sent = new List<RemoteHostHeartbeatSnapshot>();
            var supervisor = new RemoteHostSupervisor(paths, zip, _ => { }, fake,
                (snapshot, _) =>
                {
                    lock (sent) sent.Add(snapshot);
                    return Task.FromResult(RemoteHostHeartbeatResult.Success);
                },
                TimeSpan.FromMilliseconds(50));
            supervisor.Start();
            try
            {
                supervisor.Configure(new RemoteRequest
                {
                    Command = RemoteCommands.Configure,
                    Password = "NewPassw0rd1",
                    Server = TestRemoteConfig.Server,
                    Key = TestRemoteConfig.ServerKey,
                });
                RemoteStatusDto linked = supervisor.LinkHost(new RemoteRequest
                {
                    Command = RemoteCommands.LinkHost,
                    HostId = 42,
                    ApiBaseUrl = "https://erp.example.test/",
                });
                Assert.True(linked.Configured);
                supervisor.RefreshId();
                RemoteHostHeartbeatSnapshot? heartbeat = null;
                for (int i = 0; i < 100 && heartbeat == null; i++)
                {
                    lock (sent) heartbeat = sent.FirstOrDefault();
                    if (heartbeat == null) await Task.Delay(50);
                }
                Assert.NotNull(heartbeat);
                Assert.Equal("https://erp.example.test", heartbeat!.ApiBaseUrl);
                Assert.Equal(42, heartbeat.HostId);
                Assert.Equal("123456789", heartbeat.RustDeskId);
                Assert.Equal(RemoteSecrets.HeartbeatProof("NewPassw0rd1", 42, "123456789"), heartbeat.Proof);

                RemoteHostState saved = RemoteHostStateStore.Load(paths.StateFile, _ => { });
                Assert.Equal(42, saved.HostId);
                Assert.Equal("https://erp.example.test", saved.ApiBaseUrl);
                Assert.Equal("NewPassw0rd1", saved.Password);
            }
            finally
            {
                await supervisor.StopAsync();
            }
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void SupervisorLinkHostValidatesArguments()
    {
        string dir = TempDir();
        try
        {
            string zip = BuildRuntimeZip(dir);
            var paths = new RemotePaths(Path.Combine(dir, "data"), Path.Combine(dir, "config"));
            var supervisor = new RemoteHostSupervisor(paths, zip, _ => { }, new FakeLauncher());
            Assert.Throws<ArgumentException>(() => supervisor.LinkHost(new RemoteRequest
            {
                Command = RemoteCommands.LinkHost, HostId = 0, ApiBaseUrl = "https://erp.example.test",
            }));
            Assert.Throws<ArgumentException>(() => supervisor.LinkHost(new RemoteRequest
            {
                Command = RemoteCommands.LinkHost, HostId = 5, ApiBaseUrl = "file:///etc/passwd",
            }));
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public async Task PipeDispatchConfiguresThenAcceptsCamelCaseGetIdCommand()
    {
        string dir = TempDir();
        using var cts = new CancellationTokenSource();
        RemoteHostServer? server = null;
        Task? run = null;
        try
        {
            string zip = BuildRuntimeZip(dir);
            var paths = new RemotePaths(Path.Combine(dir, "data"), Path.Combine(dir, "config"));
            var fake = new FakeLauncher { NextId = "239204740" };
            var supervisor = new RemoteHostSupervisor(paths, zip, _ => { }, fake);
            string pipeName = "bkcad-remote-host-test-" + Guid.NewGuid().ToString("N");
            server = new RemoteHostServer(supervisor, _ => { }, pipeName);
            run = server.RunAsync(cts.Token);

            RemoteResponse? configured = await SendRequestAsync(pipeName, new RemoteRequest
            {
                Command = RemoteCommands.Configure,
                Password = "PipePassw0rd1",
                Server = TestRemoteConfig.Server,
                Key = TestRemoteConfig.ServerKey,
            }, cts.Token);
            Assert.NotNull(configured);
            Assert.True(configured!.Ok);
            Assert.True(configured.Status!.Configured);
            Assert.Equal(1, fake.Launches);

            RemoteResponse? response = await SendRequestAsync(pipeName,
                new RemoteRequest { Command = RemoteCommands.GetId }, cts.Token);

            Assert.NotNull(response);
            Assert.True(response!.Ok);
            Assert.NotNull(response.Status);
            Assert.Equal("239204740", response.Status!.RustDeskId);
            Assert.Equal(1, fake.Launches);
        }
        finally
        {
            cts.Cancel();
            server?.Stop();
            if (run != null)
            {
                try { await run; } catch (OperationCanceledException) { }
            }
            Cleanup(dir);
        }
    }

    [Fact]
    public void ServiceDefinitionsUseBkPrefixAndTunnelDependency()
    {
        Assert.Equal("BKRemoteHost", RemotePaths.ServiceName);
        Assert.Equal("BKTunnelManager", RemoteDefaults.TunnelManagerServiceName);
        Assert.Equal("RemoteEngineVersion", RemoteDefaults.RegistryVersionValue);
        Assert.StartsWith("BK", RemotePaths.ServiceName);
        Assert.Matches(@"^\d+\.\d+\.\d+\.\d+$", RemoteEngineVersion.Current);
    }
}
