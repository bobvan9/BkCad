using System.Net;
using System.Net.Sockets;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using BkCad.App;
using BkCad.App.Chrome;
using BkCad.Update;
using BkCad.UpdateHost;

namespace BkCad.Mail.Tests;

public sealed class UpdateTests
{
    private sealed record Route(int Status, string? Location, byte[] Body)
    {
        public static Route Ok(byte[] body) => new(200, null, body);
        public static Route OkText(string body) => new(200, null, Encoding.UTF8.GetBytes(body));
        public static Route Redirect(string location) => new(302, location, Array.Empty<byte>());
        public static Route NotFound() => new(404, null, Array.Empty<byte>());
    }

    /// <summary>Tiny loopback HTTP server so download/failover tests exercise the real HttpClient.</summary>
    private sealed class MiniHttpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Dictionary<string, Route> _routes = new(StringComparer.Ordinal);
        private readonly List<string> _requests = new();

        public MiniHttpServer()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }
        public string BaseUrl => $"http://127.0.0.1:{Port}";

        public IReadOnlyList<string> Requests
        {
            get { lock (_requests) return _requests.ToList(); }
        }

        public void Map(string path, Route route)
        {
            lock (_routes) _routes[path] = route;
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
                {
                    return;
                }
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var requestLine = await ReadRequestLineAsync(stream, _cts.Token);
                    if (requestLine == null) return;
                    var parts = requestLine.Split(' ');
                    var path = parts.Length >= 2 ? parts[1] : "/";
                    var query = path.IndexOf('?');
                    if (query >= 0) path = path[..query];
                    lock (_requests) _requests.Add(path);
                    Route route;
                    lock (_routes)
                    {
                        if (!_routes.TryGetValue(path, out route!)) route = Route.NotFound();
                    }
                    var reason = route.Status switch
                    {
                        200 => "OK",
                        302 => "Found",
                        404 => "Not Found",
                        _ => "Status",
                    };
                    var header = new StringBuilder();
                    header.Append($"HTTP/1.1 {route.Status} {reason}\r\n");
                    header.Append("Connection: close\r\n");
                    if (route.Location != null) header.Append($"Location: {route.Location}\r\n");
                    header.Append($"Content-Length: {route.Body.Length}\r\n\r\n");
                    var headBytes = Encoding.ASCII.GetBytes(header.ToString());
                    await stream.WriteAsync(headBytes, _cts.Token);
                    if (route.Body.Length > 0) await stream.WriteAsync(route.Body, _cts.Token);
                    await stream.FlushAsync(_cts.Token);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    // The client went away; nothing to answer.
                }
            }
        }

        private static async Task<string?> ReadRequestLineAsync(NetworkStream stream, CancellationToken ct)
        {
            var bytes = new List<byte>(256);
            var one = new byte[1];
            while (bytes.Count < 8192)
            {
                var n = await stream.ReadAsync(one, ct);
                if (n == 0) return null;
                bytes.Add(one[0]);
                if (bytes.Count >= 4 &&
                    bytes[^4] == '\r' && bytes[^3] == '\n' && bytes[^2] == '\r' && bytes[^1] == '\n')
                    break;
            }
            return Encoding.ASCII.GetString(bytes.ToArray()).Split("\r\n")[0];
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }
    }

    private sealed class EnvScope : IDisposable
    {
        private readonly string? _oldData;
        private readonly string? _oldApi;

        public EnvScope(string? apiBase = null)
        {
            _oldData = Environment.GetEnvironmentVariable("BKCad_DATA");
            _oldApi = Environment.GetEnvironmentVariable("BKCad_UPDATE_API");
            Dir = Path.Combine(Path.GetTempPath(), "bkcad_update_tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            Environment.SetEnvironmentVariable("BKCad_DATA", Dir);
            Environment.SetEnvironmentVariable("BKCad_UPDATE_API", apiBase);
        }

        public string Dir { get; }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", _oldData);
            Environment.SetEnvironmentVariable("BKCad_UPDATE_API", _oldApi);
            try { Directory.Delete(Dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static async Task WritePipeLineAsync(Stream stream, string line)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        await stream.WriteAsync(bytes);
        await stream.FlushAsync();
    }

    private static byte[] Pattern(int length)
    {
        var bytes = new byte[length];
        new Random(7).NextBytes(bytes);
        return bytes;
    }

    private static string FeedJson(string tag, string? assetName = null, string? assetUrl = null,
        long assetSize = 0, string? digest = null, string? intranetShare = null)
    {
        var o = new JsonObject
        {
            ["tag_name"] = tag,
            ["name"] = "BkCad " + tag.TrimStart('v', 'V'),
            ["body"] = "Release notes for " + tag,
            ["html_url"] = "https://app.bkerp.cn/bkcad/",
        };
        if (intranetShare != null) o["intranet_share"] = intranetShare;
        if (assetName != null)
        {
            var asset = new JsonObject
            {
                ["name"] = assetName,
                ["size"] = assetSize,
                ["browser_download_url"] = assetUrl ?? "",
            };
            if (digest != null) asset["digest"] = digest;
            o["assets"] = new JsonArray(asset);
        }
        return o.ToJsonString();
    }

    [Fact]
    public void ParseRelease_ReadsInstallerAssetFields()
    {
        var payload = Pattern(4096);
        var digest = "sha256:" + Sha256(payload);
        var json = new JsonObject
        {
            ["tag_name"] = "v1.2.3.4",
            ["name"] = "BkCad 1.2.3.4",
            ["body"] = "line 1\r\nline 2",
            ["html_url"] = "https://example.test/releases/v1.2.3.4",
            ["intranet_share"] = @"\\files.example.test\Software\BkCad",
            ["assets"] = new JsonArray(
                new JsonObject
                {
                    ["name"] = "BkCad-1.2.3.4-arm64-setup.msi",
                    ["size"] = 10,
                    ["browser_download_url"] = "https://example.test/arm64.msi",
                },
                new JsonObject
                {
                    ["name"] = "BkCad-1.2.3.4-win-x64-setup.msi",
                    ["size"] = payload.Length,
                    ["browser_download_url"] = "https://github.com/bobvan9/BkCad/releases/download/v1.2.3.4/BkCad-1.2.3.4-win-x64-setup.msi",
                    ["digest"] = digest,
                },
                new JsonObject
                {
                    ["name"] = "notes.zip",
                    ["size"] = 3,
                    ["browser_download_url"] = "https://example.test/notes.zip",
                }),
        };

        var release = UpdateService.ParseRelease(json.ToJsonString());

        Assert.Equal("1.2.3.4", release.Version);
        Assert.Equal("v1.2.3.4", release.Tag);
        Assert.Equal("BkCad 1.2.3.4", release.Name);
        Assert.Equal("line 1\nline 2", release.Notes);
        Assert.Equal("BkCad-1.2.3.4-win-x64-setup.msi", release.AssetName);
        Assert.Equal("https://github.com/bobvan9/BkCad/releases/download/v1.2.3.4/BkCad-1.2.3.4-win-x64-setup.msi", release.AssetUrl);
        Assert.Equal(payload.Length, release.AssetSize);
        Assert.Equal(digest, release.AssetDigest);
        Assert.Equal(@"\\files.example.test\Software\BkCad", release.IntranetShare);
    }

    [Fact]
    public void ParseRelease_WithoutAssets_DerivesSetupFileName()
    {
        var release = UpdateService.ParseRelease(FeedJson("v1.2.3.4"));

        Assert.Equal("", release.AssetName);
        Assert.Equal("", release.AssetUrl);
        Assert.Equal(0, release.AssetSize);
        Assert.Equal("", release.IntranetShare);
        Assert.Equal("BkCad-1.2.3.4-win-x64-setup.msi", UpdateService.SetupFileName(release));
    }

    [Fact]
    public void ParseRelease_CleansAndRejectsInvalidIntranetShare()
    {
        var accepted = UpdateService.ParseRelease(FeedJson("v1.2.3.4",
            intranetShare: @"  \\files.example.test\Software\BkCad  "));
        Assert.Equal(@"\\files.example.test\Software\BkCad", accepted.IntranetShare);

        foreach (var invalid in new[]
                 {
                     "relative\\share",
                     @"\\files.example.test",
                     @"\\files.example.test\",
                     @"\\files.example.test\..\BkCad",
                     @"\\files.example.test\Software\..",
                     @"\\files.example.test\Soft ware?",
                     @"ftp://files.example.test/BkCad",
                 })
        {
            var rejected = UpdateService.ParseRelease(FeedJson("v1.2.3.4", intranetShare: invalid));
            Assert.Equal("", rejected.IntranetShare);
        }
    }

    [Fact]
    public void DownloadSources_UsesFeedIntranetShareThenServerThenGitHub()
    {
        var release = new ReleaseInfo("1.2.3.4", "v1.2.3.4", "BkCad 1.2.3.4", "", "https://app.bkerp.cn/bkcad/",
            "BkCad-1.2.3.4-win-x64-setup.msi", "", 100, "", @"\\files.example.test\Software\BkCad");

        var sources = UpdateService.DownloadSources(release);

        Assert.Equal(3, sources.Count);
        Assert.Equal(UpdateSource.Intranet, sources[0].Source);
        Assert.Equal(@"\\files.example.test\Software\BkCad\BkCad-1.2.3.4-win-x64-setup.msi", sources[0].Location);
        Assert.Equal(UpdateSource.Server, sources[1].Source);
        Assert.Equal("https://app.bkerp.cn/bkcad/BkCad-1.2.3.4-win-x64-setup.msi", sources[1].Location);
        Assert.Equal(UpdateSource.GitHub, sources[2].Source);
        Assert.Equal("https://github.com/bobvan9/BkCad/releases/download/v1.2.3.4/BkCad-1.2.3.4-win-x64-setup.msi", sources[2].Location);
    }

    [Fact]
    public void DownloadSources_HonorsGitHubAssetUrlAndFallsBackWhenFieldsAreEmpty()
    {
        var assetUrl = "https://github.com/bobvan9/BkCad/releases/download/v9.0.0.0/custom-name.msi";
        var release = new ReleaseInfo("9.0.0.0", "", "", "", "", "", assetUrl, 0, "");

        var sources = UpdateService.DownloadSources(release);

        Assert.Equal(2, sources.Count);
        Assert.Equal(UpdateSource.Server, sources[0].Source);
        Assert.Equal("https://app.bkerp.cn/bkcad/BkCad-9.0.0.0-win-x64-setup.msi", sources[0].Location);
        Assert.Equal(UpdateSource.GitHub, sources[1].Source);
        Assert.Equal(assetUrl, sources[1].Location);
        Assert.DoesNotContain(sources, s => s.Source == UpdateSource.Intranet);

        var nonGitHubAsset = new ReleaseInfo("9.0.0.0", "v9.0.0.0", "", "", "", "BkCad-9.0.0.0-win-x64-setup.msi",
            "https://mirror.example.test/BkCad-9.0.0.0-win-x64-setup.msi", 0, "");
        Assert.Equal("https://github.com/bobvan9/BkCad/releases/download/v9.0.0.0/BkCad-9.0.0.0-win-x64-setup.msi",
            UpdateService.DownloadSources(nonGitHubAsset)[1].Location);
    }

    [Fact]
    public async Task DownloadInstaller_FailsOverIntranetServerToGitHub_ThenReusesCache()
    {
        var name = $"BkCad-test-{Guid.NewGuid():N}-win-x64-setup.msi";
        var payload = Pattern(300 * 1024);
        var digest = "sha256:" + Sha256(payload);
        var target = Path.Combine(Path.GetTempPath(), "BkCad", "Updates", name);
        var part = target + ".part";
        var localDir = Path.Combine(Path.GetTempPath(), "bkcad_update_tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(localDir);
        var localFile = Path.Combine(localDir, name);
        File.WriteAllBytes(localFile, Pattern(payload.Length + 7)); // wrong size on the "share"
        using var server = new MiniHttpServer();
        server.Map("/missing/" + name, Route.NotFound());
        server.Map("/redirect/" + name, Route.Redirect(server.BaseUrl + "/files/" + name));
        server.Map("/files/" + name, Route.Ok(payload));
        try
        {
            var release = new ReleaseInfo("9.9.9.9", "v9.9.9.9", "BkCad 9.9.9.9", "", "", name, "", payload.Length, digest);
            var sources = new[]
            {
                new UpdateSourceCandidate(UpdateSource.Intranet, localFile),
                new UpdateSourceCandidate(UpdateSource.Server, server.BaseUrl + "/missing/" + name),
                new UpdateSourceCandidate(UpdateSource.GitHub, server.BaseUrl + "/redirect/" + name),
            };
            var progress = new List<UpdateProgress>();
            var gate = new object();

            var result = await UpdateService.DownloadInstallerAsync(release, sources,
                p => { lock (gate) progress.Add(p); }, CancellationToken.None);

            Assert.Equal(target, result);
            Assert.Equal(payload, File.ReadAllBytes(target));
            Assert.False(File.Exists(part));
            Assert.Equal(new[] { "/missing/" + name, "/redirect/" + name, "/files/" + name }, server.Requests);
            lock (gate)
            {
                Assert.Contains(progress, p => p.Received == 0 && p.Total == payload.Length);
                Assert.Equal(payload.Length, progress[^1].Received);
                Assert.Equal(payload.Length, progress[^1].Total);
            }

            // The cached installer is reused without touching any source.
            var before = server.Requests.Count;
            var cached = await UpdateService.DownloadInstallerAsync(release, Array.Empty<UpdateSourceCandidate>(), null, CancellationToken.None);
            Assert.Equal(target, cached);
            Assert.Equal(before, server.Requests.Count);
        }
        finally
        {
            try { if (File.Exists(target)) File.Delete(target); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { if (File.Exists(part)) File.Delete(part); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { Directory.Delete(localDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task DownloadInstaller_DigestMismatch_ThrowsAndLeavesNoFiles()
    {
        var name = $"BkCad-digest-{Guid.NewGuid():N}-win-x64-setup.msi";
        var payload = Pattern(128 * 1024);
        var target = Path.Combine(Path.GetTempPath(), "BkCad", "Updates", name);
        var part = target + ".part";
        using var server = new MiniHttpServer();
        server.Map("/files/" + name, Route.Ok(payload));
        try
        {
            var release = new ReleaseInfo("9.9.9.9", "v9.9.9.9", "", "", "", name, "", payload.Length,
                "sha256:" + new string('0', 64));
            var sources = new[] { new UpdateSourceCandidate(UpdateSource.Server, server.BaseUrl + "/files/" + name) };

            var ex = await Assert.ThrowsAsync<IOException>(() =>
                UpdateService.DownloadInstallerAsync(release, sources, null, CancellationToken.None));

            Assert.Contains("SHA-256", ex.Message);
            Assert.False(File.Exists(target));
            Assert.False(File.Exists(part));
        }
        finally
        {
            try { if (File.Exists(target)) File.Delete(target); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { if (File.Exists(part)) File.Delete(part); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task DownloadInstaller_WrongSizeFromServer_ThrowsAndLeavesNoFiles()
    {
        var name = $"BkCad-size-{Guid.NewGuid():N}-win-x64-setup.msi";
        var payload = Pattern(64 * 1024);
        var target = Path.Combine(Path.GetTempPath(), "BkCad", "Updates", name);
        var part = target + ".part";
        using var server = new MiniHttpServer();
        server.Map("/files/" + name, Route.Ok(payload));
        try
        {
            var release = new ReleaseInfo("9.9.9.9", "v9.9.9.9", "", "", "", name, "", payload.Length + 5, "");
            var sources = new[] { new UpdateSourceCandidate(UpdateSource.GitHub, server.BaseUrl + "/files/" + name) };

            var ex = await Assert.ThrowsAsync<IOException>(() =>
                UpdateService.DownloadInstallerAsync(release, sources, null, CancellationToken.None));

            Assert.Contains("expected", ex.Message);
            Assert.False(File.Exists(target));
            Assert.False(File.Exists(part));
        }
        finally
        {
            try { if (File.Exists(target)) File.Delete(target); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { if (File.Exists(part)) File.Delete(part); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task CheckForUpdate_ReturnsNewerReleaseAndKeepsExistingStateFields()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        var assetName = "BkCad-99.0.0.0-win-x64-setup.msi";
        var payload = Pattern(2048);
        server.Map("/latest.json", Route.OkText(FeedJson("v99.0.0.0", assetName,
            server.BaseUrl + "/" + assetName, payload.Length, "sha256:" + Sha256(payload))));
        var seed = new UpdateState
        {
            LastRunVersion = "1.0.5.11",
            LastCheckUtc = 123,
            LatestVersion = "1.0.0.0",
            LatestName = "Old",
            LatestNotes = "Old notes",
            LatestUrl = "https://old.test/",
            SkippedVersion = "0.9.0.0",
        };
        UpdateService.SaveState(seed);

        var release = await UpdateService.CheckForUpdateAsync();

        Assert.NotNull(release);
        Assert.Equal("99.0.0.0", release!.Version);
        Assert.Equal("v99.0.0.0", release.Tag);
        Assert.Equal(assetName, release.AssetName);
        Assert.Equal(payload.Length, release.AssetSize);
        var state = UpdateService.LoadState();
        Assert.Equal("99.0.0.0", state.LatestVersion);
        Assert.Equal("BkCad 99.0.0.0", state.LatestName);
        Assert.Equal("Release notes for v99.0.0.0", state.LatestNotes);
        Assert.Equal("https://app.bkerp.cn/bkcad/", state.LatestUrl);
        Assert.True(state.LastCheckUtc > 123);
        Assert.Equal("1.0.5.11", state.LastRunVersion);
        Assert.Equal("0.9.0.0", state.SkippedVersion);
    }

    [Theory]
    [InlineData("2026-12-22T01:59:59", "2026-12-22")]
    [InlineData("2026-12-22T23:30:00", "2026-12-23")]
    public void NextDailyUpdate_BeforeWindow_PicksRandomTimeInThatDaysWindow(string now, string expectedDay)
    {
        var current = DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture);
        var day = DateTime.Parse(expectedDay, System.Globalization.CultureInfo.InvariantCulture);
        var start = day.AddHours(2);
        var end = day.AddHours(5);
        var picked = new HashSet<DateTime>();

        for (int seed = 0; seed < 100; seed++)
        {
            var due = UpdateService.NextDailyUpdate(current, new Random(seed));
            Assert.True(due > start && due < end, $"{due:o} not in ({start:o}, {end:o})");
            Assert.InRange(due, current, end);
            picked.Add(due);
        }
        Assert.True(picked.Count > 50);
    }

    [Fact]
    public void NextDailyUpdate_InsideWindow_PicksLaterTimeInRemainingWindow()
    {
        var current = DateTime.Parse("2026-12-22T03:15:00", System.Globalization.CultureInfo.InvariantCulture);
        var end = current.Date.AddHours(5);

        var due = UpdateService.NextDailyUpdate(current);
        Assert.True(due > current && due < end, $"{due:o} not in ({current:o}, {end:o})");

        for (int seed = 0; seed < 100; seed++)
        {
            var deterministic = UpdateService.NextDailyUpdate(current, new Random(seed));
            Assert.True(deterministic > current && deterministic < end,
                $"{deterministic:o} not in ({current:o}, {end:o})");
        }
    }

    [Theory]
    [InlineData("2026-12-22T04:59:59", "2026-12-23")]
    [InlineData("2026-12-22T05:00:00", "2026-12-23")]
    [InlineData("2026-12-22T03:00:00", "2026-12-22")]
    public void NextDailyUpdate_AtOrAfterWindow_UsesNextDaysWindow(string now, string expectedDay)
    {
        var current = DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture);
        var day = DateTime.Parse(expectedDay, System.Globalization.CultureInfo.InvariantCulture);
        var start = day.AddHours(2);
        var end = day.AddHours(5);

        for (int seed = 0; seed < 100; seed++)
        {
            var due = UpdateService.NextDailyUpdate(current, new Random(seed));
            Assert.True(due > start && due < end, $"{due:o} not in ({start:o}, {end:o})");
        }
    }

    [Fact]
    public async Task AutoUpdate_StartupFindsNewerReleaseAndInstallsIt()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v98.0.0.0")));
        var seed = new UpdateState
        {
            LastRunVersion = AppInfo.VersionText,
            LastCheckUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            LatestVersion = AppInfo.VersionText,
            SkippedVersion = "98.0.0.0",
        };
        UpdateService.SaveState(seed);
        var installer = Path.Combine(env.Dir, "BkCad-98.0.0.0-win-x64-setup.msi");
        File.WriteAllText(installer, "installer");
        var downloaded = false;
        var launched = "";

        var installed = await UpdateService.RunAutoUpdateAsync("startup",
            download: (release, progress, ct) =>
            {
                downloaded = true;
                progress?.Invoke(new UpdateProgress(4, 9));
                return Task.FromResult(installer);
            },
            launch: path =>
            {
                launched = path;
                return Task.CompletedTask;
            });

        Assert.True(installed);
        Assert.True(downloaded);
        Assert.Equal(installer, launched);
        var state = UpdateService.LoadState();
        Assert.Equal("98.0.0.0", state.LatestVersion);
        Assert.Equal("Release notes for v98.0.0.0", state.LatestNotes);
        Assert.True(state.LastCheckUtc >= seed.LastCheckUtc);
        Assert.Equal("98.0.0.0", state.SkippedVersion);
    }

    [Fact]
    public async Task AutoUpdate_UpToDate_DoesNotDownloadOrLaunch()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v" + AppInfo.VersionText)));
        var downloaded = false;
        var launched = false;

        var installed = await UpdateService.RunAutoUpdateAsync("daily",
            download: (release, progress, ct) =>
            {
                downloaded = true;
                return Task.FromResult("installer");
            },
            launch: path =>
            {
                launched = true;
                return Task.CompletedTask;
            });

        Assert.False(installed);
        Assert.False(downloaded);
        Assert.False(launched);
    }

    [Fact]
    public async Task AutoUpdate_StartupUnsavedWork_PostponesInstallerLaunch()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v98.0.0.0")));
        var launched = false;

        var installed = await UpdateService.RunAutoUpdateAsync("startup",
            download: (release, progress, ct) => Task.FromResult("installer.msi"),
            launch: path =>
            {
                launched = true;
                return Task.CompletedTask;
            },
            installBlocked: () => true);

        Assert.False(installed);
        Assert.False(launched);
        Assert.Equal(AutoUpdatePhase.Idle, UpdateService.AutoStatus.Phase);
    }

    [Fact]
    public async Task AutoUpdate_DailyUnsavedWork_InstallsAnyway()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v98.0.0.0")));
        var events = new List<string>();
        var blockedChecks = 0;

        var installed = await UpdateService.RunAutoUpdateAsync("daily",
            download: (release, progress, ct) => Task.FromResult("installer.msi"),
            launch: path =>
            {
                events.Add("launch");
                return Task.CompletedTask;
            },
            installBlocked: () =>
            {
                blockedChecks++;
                return true;
            },
            showUpdateNotice: version =>
            {
                events.Add("notice:" + version);
                return true;
            },
            exitForUpdate: () => events.Add("exit"));

        Assert.True(installed);
        Assert.Equal(new[] { "notice:98.0.0.0", "launch", "exit" }, events);
        Assert.Equal(0, blockedChecks);
    }

    [Fact]
    public async Task ManualUpdate_DownloadsAndLaunchesInstallerSilently()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v97.0.0.0")));
        var installer = Path.Combine(env.Dir, "BkCad-97.0.0.0-win-x64-setup.msi");
        File.WriteAllText(installer, "installer");
        var downloaded = false;
        var launched = "";

        var attempt = await UpdateService.RunManualUpdateAsync(
            download: (release, progress, ct) =>
            {
                downloaded = true;
                progress?.Invoke(new UpdateProgress(5, 10));
                return Task.FromResult(installer);
            },
            launch: path =>
            {
                launched = path;
                return Task.CompletedTask;
            });

        Assert.True(attempt.Updated);
        Assert.False(attempt.Postponed);
        Assert.False(attempt.Busy);
        Assert.Null(attempt.Error);
        Assert.True(downloaded);
        Assert.Equal(installer, launched);
        Assert.Equal("97.0.0.0", UpdateService.LoadState().LatestVersion);
    }

    [Fact]
    public async Task ManualUpdate_UnsavedWork_PostponesInstallerLaunch()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v97.0.0.0")));
        var launched = false;

        var attempt = await UpdateService.RunManualUpdateAsync(
            download: (release, progress, ct) => Task.FromResult("installer.msi"),
            launch: path =>
            {
                launched = true;
                return Task.CompletedTask;
            },
            installBlocked: () => true);

        Assert.False(attempt.Updated);
        Assert.True(attempt.Postponed);
        Assert.Null(attempt.Error);
        Assert.False(launched);
        Assert.Equal(AutoUpdatePhase.Idle, UpdateService.AutoStatus.Phase);
    }

    [Fact]
    public async Task ManualUpdate_DownloadFailure_ReportsError()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v97.0.0.0")));
        var launched = false;

        var attempt = await UpdateService.RunManualUpdateAsync(
            download: (release, progress, ct) => Task.FromException<string>(new IOException("download failed")),
            launch: path =>
            {
                launched = true;
                return Task.CompletedTask;
            });

        Assert.False(attempt.Updated);
        Assert.False(attempt.Postponed);
        Assert.Equal("download failed", attempt.Error);
        Assert.False(launched);
        Assert.Equal(AutoUpdatePhase.Idle, UpdateService.AutoStatus.Phase);
    }

    [Fact]
    public async Task ManualUpdate_CheckFailure_ReportsError()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.NotFound());
        var downloaded = false;

        var attempt = await UpdateService.RunManualUpdateAsync(
            download: (release, progress, ct) =>
            {
                downloaded = true;
                return Task.FromResult("installer.msi");
            },
            launch: path => Task.CompletedTask);

        Assert.False(attempt.Updated);
        Assert.False(attempt.Postponed);
        Assert.False(string.IsNullOrEmpty(attempt.Error));
        Assert.False(downloaded);
        Assert.Equal(AutoUpdatePhase.Idle, UpdateService.AutoStatus.Phase);
    }

    [Fact]
    public async Task CheckForUpdate_UpToDateOrFailed_ReturnsNull()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v" + AppInfo.VersionText)));
        Assert.Null(await UpdateService.CheckForUpdateAsync());
        Assert.Equal(AppInfo.VersionText, UpdateService.LoadState().LatestVersion);

        server.Map("/latest.json", Route.NotFound());
        Assert.Null(await UpdateService.CheckForUpdateAsync());
        Assert.Equal(AppInfo.VersionText, UpdateService.LoadState().LatestVersion);
    }

    [Fact]
    public void UpdateServiceDefaults_UseBkPrefixedServiceName()
    {
        Assert.Equal("BKUpdateService", UpdateServiceDefaults.ServiceName);
        Assert.StartsWith("BK", UpdateServiceDefaults.ServiceName);
        Assert.Equal("BkCad Update Service", UpdateServiceDefaults.ServiceDisplayName);
        Assert.False(string.IsNullOrWhiteSpace(UpdateServiceDefaults.ServiceDescription));
        Assert.Equal("BkCad.UpdateService", UpdateServiceDefaults.PipeName);
        Assert.Equal("UpdateEngineVersion", UpdateServiceDefaults.RegistryVersionValue);
    }

    [Fact]
    public void BuildSilentInstallArguments_QuietNoRestartAndOptionalLog()
    {
        Assert.Equal("/i \"C:\\temp\\a.msi\" /qn /norestart",
            UpdateEngine.BuildSilentInstallArguments(@"C:\temp\a.msi"));
        Assert.Equal("/i \"C:\\temp\\BkCad 1.2.3.4.msi\" /qn /norestart /l*v \"C:\\ProgramData\\BkCad\\Update\\logs\\install.log\"",
            UpdateEngine.BuildSilentInstallArguments(@"C:\temp\BkCad 1.2.3.4.msi",
                @"C:\ProgramData\BkCad\Update\logs\install.log"));
    }

    [Fact]
    public void BuildInstallArguments_RequestAutomaticRelaunchForBothInstallers()
    {
        Assert.Equal("/i \"C:\\temp\\a.msi\" /qn /norestart BKRELAUNCHAPP=1",
            UpdateEngine.BuildSilentInstallArguments(@"C:\temp\a.msi", relaunchApp: true));
        Assert.Equal("/i \"C:\\temp\\a.msi\" /qn /norestart BKRELAUNCHAPP=1 /l*v \"C:\\temp\\install.log\"",
            UpdateEngine.BuildSilentInstallArguments(@"C:\temp\a.msi", @"C:\temp\install.log", relaunchApp: true));
        Assert.Equal("/i \"C:\\temp\\a.msi\" /passive /norestart BKRELAUNCHAPP=1",
            UpdateService.BuildFallbackInstallArguments(@"C:\temp\a.msi"));
    }

    [Fact]
    public async Task UpdateEngine_BeforeInstallCancelled_SkipsInstallingAndLaunch()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v98.0.0.0", "BkCad-98.0.0.0-win-x64-setup.msi", "", 4096)));
        var messages = new List<UpdateMessage>();
        var launched = false;
        ReleaseInfo? prompted = null;
        using var http = UpdateFeed.CreateClient("1.0.0.0");
        using var downloadHttp = UpdateFeed.CreateDownloadClient("1.0.0.0");
        var engine = new UpdateEngine(http, downloadHttp, Path.Combine(env.Dir, "cache"),
            download: (_, _, _) => Task.FromResult(@"C:\temp\BkCad-98.0.0.0-win-x64-setup.msi"),
            launch: _ => { launched = true; return Task.CompletedTask; });

        var outcome = await engine.RunAsync("1.0.0.0", "startup", messages.Add, CancellationToken.None,
            beforeInstall: (release, _) =>
            {
                prompted = release;
                return Task.FromResult(false);
            });

        Assert.False(outcome.Updated);
        Assert.True(outcome.Cancelled);
        Assert.Equal("98.0.0.0", outcome.ReleaseVersion);
        Assert.Null(outcome.Error);
        Assert.NotNull(prompted);
        Assert.Equal("98.0.0.0", prompted!.Version);
        Assert.False(launched);
        Assert.DoesNotContain(messages, m => m.Phase == UpdatePhases.Installing);
    }

    [Fact]
    public async Task UpdateEngine_BeforeInstallApproved_EmitsInstallingAndLaunches()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v98.0.0.0", "BkCad-98.0.0.0-win-x64-setup.msi", "", 4096)));
        var messages = new List<UpdateMessage>();
        string? launched = null;
        using var http = UpdateFeed.CreateClient("1.0.0.0");
        using var downloadHttp = UpdateFeed.CreateDownloadClient("1.0.0.0");
        var engine = new UpdateEngine(http, downloadHttp, Path.Combine(env.Dir, "cache"),
            download: (_, _, _) => Task.FromResult(@"C:\temp\BkCad-98.0.0.0-win-x64-setup.msi"),
            launch: path => { launched = path; return Task.CompletedTask; });

        var outcome = await engine.RunAsync("1.0.0.0", "startup", messages.Add, CancellationToken.None,
            beforeInstall: (_, _) => Task.FromResult(true));

        Assert.True(outcome.Updated);
        Assert.False(outcome.Cancelled);
        Assert.Equal("98.0.0.0", outcome.ReleaseVersion);
        Assert.Equal(@"C:\temp\BkCad-98.0.0.0-win-x64-setup.msi", launched);
        var installing = Assert.Single(messages, m => m.Phase == UpdatePhases.Installing);
        Assert.Equal("98.0.0.0", installing.ReleaseVersion);
    }

    [Fact]
    public async Task ManualUpdate_FallbackNoticeCancelled_DoesNotLaunchOrExit()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v97.0.0.0")));
        var launched = false;
        var exited = false;
        string? noticeVersion = null;

        var attempt = await UpdateService.RunManualUpdateAsync(
            download: (release, progress, ct) => Task.FromResult("installer.msi"),
            launch: path => { launched = true; return Task.CompletedTask; },
            installBlocked: () => false,
            showUpdateNotice: version => { noticeVersion = version; return false; },
            exitForUpdate: () => exited = true);

        Assert.False(attempt.Updated);
        Assert.True(attempt.Cancelled);
        Assert.False(attempt.Postponed);
        Assert.Null(attempt.Error);
        Assert.Equal("97.0.0.0", noticeVersion);
        Assert.False(launched);
        Assert.False(exited);
        Assert.Equal(AutoUpdatePhase.Idle, UpdateService.AutoStatus.Phase);
    }

    [Fact]
    public async Task ManualUpdate_FallbackNoticeApproved_ShowsNoticeThenLaunchesAndExits()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v97.0.0.0")));
        var events = new List<string>();

        var attempt = await UpdateService.RunManualUpdateAsync(
            download: (release, progress, ct) => Task.FromResult("installer.msi"),
            launch: path => { events.Add("launch"); return Task.CompletedTask; },
            showUpdateNotice: version => { events.Add("notice:" + version); return true; },
            exitForUpdate: () => events.Add("exit"));

        Assert.True(attempt.Updated);
        Assert.False(attempt.Cancelled);
        Assert.Equal(new[] { "notice:97.0.0.0", "launch", "exit" }, events);
    }

    [Fact]
    public async Task ManualUpdate_UnsavedWorkAppearsDuringNotice_PostponesInstall()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v97.0.0.0")));
        var blocked = false;
        var launched = false;
        var exited = false;

        var attempt = await UpdateService.RunManualUpdateAsync(
            download: (release, progress, ct) => Task.FromResult("installer.msi"),
            launch: path => { launched = true; return Task.CompletedTask; },
            installBlocked: () => blocked,
            showUpdateNotice: version => { blocked = true; return true; },
            exitForUpdate: () => exited = true);

        Assert.False(attempt.Updated);
        Assert.True(attempt.Postponed);
        Assert.False(attempt.Cancelled);
        Assert.False(launched);
        Assert.False(exited);
        Assert.Equal(AutoUpdatePhase.Idle, UpdateService.AutoStatus.Phase);
    }

    [Fact]
    public async Task UpdateServiceClient_OldServiceRejectsProtocol_ReportsUnavailableForFallback()
    {
        var pipeName = "BkCad.Test.OldService." + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        UpdateRequest? request = null;
        var server = Task.Run(async () =>
        {
            try
            {
                await pipe.WaitForConnectionAsync();
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
                var line = await reader.ReadLineAsync();
                request = line == null ? null : UpdateProtocol.Deserialize<UpdateRequest>(line);
                await WritePipeLineAsync(pipe, UpdateProtocol.Serialize(new UpdateMessage
                {
                    Type = UpdateMessageTypes.Error,
                    Error = "Unsupported protocol version " + UpdateProtocol.Version + ".",
                }));
            }
            finally
            {
                pipe.Dispose();
            }
        });
        try
        {
            var client = new UpdateServiceClient(pipeName);
            var outcome = await client.UpdateNowAsync("startup", holdForProceed: true);
            await server.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.NotNull(request);
            Assert.Equal(UpdateProtocol.Version, request!.Version);
            Assert.True(request.Hold);
            Assert.False(outcome.Handled);
            Assert.False(outcome.Updated);
            Assert.Null(outcome.ReleaseVersion);
            Assert.Null(outcome.Error);
        }
        finally
        {
            try { await server.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { }
            pipe.Dispose();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateHostServer_HoldWaitsForClientDecision(bool proceed)
    {
        var name = $"BkCad-{Guid.NewGuid():N}-win-x64-setup.msi";
        var payload = Pattern(4096);
        var digest = "sha256:" + Sha256(payload);
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v98.0.0.0", name, "", payload.Length, digest)));
        var dataRoot = Path.Combine(env.Dir, "update-data");
        var cache = Path.Combine(dataRoot, "cache");
        Directory.CreateDirectory(cache);
        var pipeName = "BkCad.Test.Hold." + Guid.NewGuid().ToString("N");
        string? launched = null;
        using var http = UpdateFeed.CreateClient("1.0.0.0");
        using var downloadHttp = UpdateFeed.CreateDownloadClient("1.0.0.0");
        var engine = new UpdateEngine(http, downloadHttp, cache,
            download: (release, progress, ct) =>
            {
                progress?.Invoke(new UpdateProgress(payload.Length, payload.Length));
                return Task.FromResult(Path.Combine(cache, name));
            },
            launch: path => { launched = path; return Task.CompletedTask; });
        var logs = new List<string>();
        var host = new UpdateHostServer(new UpdateHostPaths(dataRoot), engine,
            msg => { lock (logs) logs.Add(msg); },
            currentVersion: () => "1.0.0.0", appRunning: () => false, pipeName: pipeName);
        using var cts = new CancellationTokenSource();
        var run = host.RunAsync(cts.Token);
        var client = new UpdateServiceClient(pipeName);
        var seen = new List<UpdateMessage>();
        var approveCount = 0;
        var afterProceedCount = 0;
        string? approvedVersion = null;
        try
        {
            bool pong = false;
            for (int i = 0; i < 50 && !pong; i++)
            {
                pong = await client.PingAsync(200);
                if (!pong) await Task.Delay(50);
            }
            Assert.True(pong);

            var outcome = await client.UpdateNowAsync("startup",
                m => { lock (seen) seen.Add(m); },
                holdForProceed: true,
                approveReady: (version, token) =>
                {
                    Interlocked.Increment(ref approveCount);
                    approvedVersion = version;
                    return proceed;
                },
                afterProceed: () => Interlocked.Increment(ref afterProceedCount));

            Assert.True(outcome.Handled);
            Assert.Equal("98.0.0.0", outcome.ReleaseVersion);
            Assert.Null(outcome.Error);
            Assert.Equal(1, approveCount);
            Assert.Equal("98.0.0.0", approvedVersion);
            Assert.Equal(proceed ? 1 : 0, afterProceedCount);
            if (proceed)
            {
                Assert.True(outcome.Updated);
                Assert.Equal(Path.Combine(cache, name), launched);
                lock (seen)
                {
                    var ready = seen.FindIndex(m => m.Phase == UpdatePhases.Ready);
                    var installing = seen.FindIndex(m => m.Phase == UpdatePhases.Installing);
                    Assert.True(ready >= 0);
                    Assert.True(installing > ready);
                }
                lock (logs)
                    Assert.Contains(logs, l => l.Contains("client approved installing 98.0.0.0", StringComparison.Ordinal));
            }
            else
            {
                Assert.False(outcome.Updated);
                Assert.Null(launched);
                lock (seen)
                {
                    Assert.Contains(seen, m => m.Phase == UpdatePhases.Ready);
                    Assert.DoesNotContain(seen, m => m.Phase == UpdatePhases.Installing);
                }
                lock (logs)
                    Assert.Contains(logs, l => l.Contains("cancelled installing 98.0.0.0", StringComparison.Ordinal));
            }
        }
        finally
        {
            cts.Cancel();
            try { await run.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { }
        }
    }

    [Fact]
    public async Task UpdateEngine_DownloadsSilentlyAndEmitsStatuses()
    {
        var name = $"BkCad-{Guid.NewGuid():N}-win-x64-setup.msi";
        var payload = Pattern(96 * 1024);
        var digest = "sha256:" + Sha256(payload);
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v98.0.0.0", name,
            server.BaseUrl + "/files/" + name, payload.Length, digest)));
        server.Map("/files/" + name, Route.Ok(payload));
        var cache = Path.Combine(env.Dir, "cache");
        Directory.CreateDirectory(cache);
        var stale = Path.Combine(cache, "BkCad-old-win-x64-setup.msi");
        File.WriteAllText(stale, "old");
        var messages = new List<UpdateMessage>();
        string? launched = null;
        using var http = UpdateFeed.CreateClient("1.0.0.0");
        using var downloadHttp = UpdateFeed.CreateDownloadClient("1.0.0.0");
        var engine = new UpdateEngine(http, downloadHttp, cache,
            download: (release, progress, token) => UpdateFeed.DownloadInstallerAsync(downloadHttp, release,
                new[] { new UpdateSourceCandidate(UpdateSource.Server, server.BaseUrl + "/files/" + name) },
                progress, token, cache),
            launch: path => { launched = path; return Task.CompletedTask; });

        var outcome = await engine.RunAsync("1.0.0.0", "startup", messages.Add, CancellationToken.None);

        Assert.True(outcome.Updated);
        Assert.Equal("98.0.0.0", outcome.ReleaseVersion);
        Assert.Null(outcome.Error);
        var expected = Path.Combine(cache, name);
        Assert.Equal(expected, launched);
        Assert.Equal(payload, File.ReadAllBytes(expected));
        Assert.False(File.Exists(stale));
        Assert.Equal(UpdatePhases.Checking, messages[0].Phase);
        Assert.Equal("1.0.0.0", messages[0].CurrentVersion);
        Assert.Contains(messages, m => m.Phase == UpdatePhases.Downloading
            && m.ReleaseVersion == "98.0.0.0" && m.Received == 0 && m.Total == payload.Length);
        Assert.Contains(messages, m => m.Phase == UpdatePhases.Downloading && m.Received == payload.Length);
        var installing = Assert.Single(messages, m => m.Phase == UpdatePhases.Installing);
        Assert.Equal("98.0.0.0", installing.ReleaseVersion);
        Assert.Equal(payload.Length, installing.Total);
    }

    [Fact]
    public async Task UpdateEngine_UpToDate_DoesNotDownloadOrLaunch()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v1.2.3.4")));
        var messages = new List<UpdateMessage>();
        using var http = UpdateFeed.CreateClient("1.2.3.4");
        using var downloadHttp = UpdateFeed.CreateDownloadClient("1.2.3.4");
        var engine = new UpdateEngine(http, downloadHttp, Path.Combine(env.Dir, "cache"),
            download: (_, _, _) => throw new InvalidOperationException("must not download"),
            launch: _ => throw new InvalidOperationException("must not launch"));

        var outcome = await engine.RunAsync("1.2.3.4", "daily", messages.Add);

        Assert.False(outcome.Updated);
        Assert.Equal("1.2.3.4", outcome.ReleaseVersion);
        Assert.Null(outcome.Error);
        var only = Assert.Single(messages);
        Assert.Equal(UpdatePhases.Checking, only.Phase);
    }

    [Fact]
    public async Task UpdateEngine_DownloadFailure_ReturnsErrorWithoutInstalling()
    {
        var name = $"BkCad-{Guid.NewGuid():N}-win-x64-setup.msi";
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v98.0.0.0", name, "", 4096)));
        var messages = new List<UpdateMessage>();
        var launched = false;
        using var http = UpdateFeed.CreateClient("1.0.0.0");
        using var downloadHttp = UpdateFeed.CreateDownloadClient("1.0.0.0");
        var engine = new UpdateEngine(http, downloadHttp, Path.Combine(env.Dir, "cache"),
            download: (_, _, _) => Task.FromException<string>(new IOException("network down")),
            launch: _ => { launched = true; return Task.CompletedTask; });

        var outcome = await engine.RunAsync("1.0.0.0", "startup", messages.Add);

        Assert.False(outcome.Updated);
        Assert.Equal("98.0.0.0", outcome.ReleaseVersion);
        Assert.Equal("Download failed: network down", outcome.Error);
        Assert.False(launched);
        Assert.DoesNotContain(messages, m => m.Phase == UpdatePhases.Installing);
    }

    [Fact]
    public async Task UpdateEngine_CheckFailure_ReturnsError()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.NotFound());
        using var http = UpdateFeed.CreateClient("1.0.0.0");
        using var downloadHttp = UpdateFeed.CreateDownloadClient("1.0.0.0");
        var engine = new UpdateEngine(http, downloadHttp, Path.Combine(env.Dir, "cache"));

        var outcome = await engine.RunAsync("1.0.0.0", "daily");

        Assert.False(outcome.Updated);
        Assert.Null(outcome.ReleaseVersion);
        Assert.NotNull(outcome.Error);
        Assert.Contains("Update check failed:", outcome.Error);
        Assert.Contains("404", outcome.Error);
    }

    [Fact]
    public async Task UpdateServiceClient_NoPipe_ReportsUnavailable()
    {
        var client = new UpdateServiceClient("BkCad.Test.Missing." + Guid.NewGuid().ToString("N"));

        Assert.False(await client.PingAsync(150));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        var outcome = await client.UpdateNowAsync("startup", ct: cts.Token);

        Assert.False(outcome.Handled);
        Assert.False(outcome.Updated);
        Assert.Null(outcome.ReleaseVersion);
        Assert.Null(outcome.Error);
    }

    [Fact]
    public async Task UpdateServiceClient_StreamsStatusesAndResult()
    {
        var pipeName = "BkCad.Test.Update." + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        UpdateRequest? request = null;
        var server = Task.Run(async () =>
        {
            try
            {
                await pipe.WaitForConnectionAsync();
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
                var line = await reader.ReadLineAsync();
                request = line == null ? null : UpdateProtocol.Deserialize<UpdateRequest>(line);
                await WritePipeLineAsync(pipe, UpdateProtocol.Serialize(new UpdateMessage
                {
                    Type = UpdateMessageTypes.Status, Phase = UpdatePhases.Checking, CurrentVersion = "1.0.0.0",
                }));
                await WritePipeLineAsync(pipe, UpdateProtocol.Serialize(new UpdateMessage
                {
                    Type = UpdateMessageTypes.Status, Phase = UpdatePhases.Downloading,
                    ReleaseVersion = "98.0.0.0", Received = 50, Total = 100,
                }));
                await WritePipeLineAsync(pipe, UpdateProtocol.Serialize(new UpdateMessage
                {
                    Type = UpdateMessageTypes.Status, Phase = UpdatePhases.Installing,
                    ReleaseVersion = "98.0.0.0", Received = 100, Total = 100,
                }));
                await WritePipeLineAsync(pipe, UpdateProtocol.Serialize(new UpdateMessage
                {
                    Type = UpdateMessageTypes.Result, Updated = true, ReleaseVersion = "98.0.0.0",
                }));
            }
            finally
            {
                pipe.Dispose();
            }
        });
        var seen = new List<UpdateMessage>();
        try
        {
            var client = new UpdateServiceClient(pipeName);
            var outcome = await client.UpdateNowAsync("startup", m => seen.Add(m));
            await server.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(outcome.Handled);
            Assert.True(outcome.Updated);
            Assert.Equal("98.0.0.0", outcome.ReleaseVersion);
            Assert.Null(outcome.Error);
            Assert.NotNull(request);
            Assert.Equal(UpdateProtocol.Version, request!.Version);
            Assert.Equal(UpdateCommands.Update, request.Command);
            Assert.Equal("startup", request.Reason);
            Assert.Equal(new[] { UpdatePhases.Checking, UpdatePhases.Downloading, UpdatePhases.Installing },
                seen.Select(m => m.Phase).ToArray());
            Assert.Equal(50, seen[1].Received);
            Assert.Equal(100, seen[1].Total);
        }
        finally
        {
            try { await server.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { }
            pipe.Dispose();
        }
    }

    [Fact]
    public async Task UpdateServiceClient_PipeClosedAfterInstalling_ReportsHandled()
    {
        var pipeName = "BkCad.Test.Close." + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var server = Task.Run(async () =>
        {
            try
            {
                await pipe.WaitForConnectionAsync();
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
                _ = await reader.ReadLineAsync();
                await WritePipeLineAsync(pipe, UpdateProtocol.Serialize(new UpdateMessage
                {
                    Type = UpdateMessageTypes.Status, Phase = UpdatePhases.Installing,
                    ReleaseVersion = "98.0.0.0", Received = 10, Total = 10,
                }));
            }
            finally
            {
                pipe.Dispose();
            }
        });
        try
        {
            var client = new UpdateServiceClient(pipeName);
            var outcome = await client.UpdateNowAsync("daily");
            await server.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(outcome.Handled);
            Assert.True(outcome.Updated);
            Assert.Equal("98.0.0.0", outcome.ReleaseVersion);
            Assert.Null(outcome.Error);
        }
        finally
        {
            try { await server.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { }
            pipe.Dispose();
        }
    }

    [Fact]
    public async Task UpdateServiceClient_ErrorResult_IsHandledWithoutFallback()
    {
        var pipeName = "BkCad.Test.Error." + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var server = Task.Run(async () =>
        {
            try
            {
                await pipe.WaitForConnectionAsync();
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
                _ = await reader.ReadLineAsync();
                await WritePipeLineAsync(pipe, UpdateProtocol.Serialize(new UpdateMessage
                {
                    Type = UpdateMessageTypes.Result, Updated = false, Error = "Download failed: boom",
                }));
            }
            finally
            {
                pipe.Dispose();
            }
        });
        try
        {
            var client = new UpdateServiceClient(pipeName);
            var outcome = await client.UpdateNowAsync("startup");
            await server.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(outcome.Handled);
            Assert.False(outcome.Updated);
            Assert.Equal("Download failed: boom", outcome.Error);
        }
        finally
        {
            try { await server.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { }
            pipe.Dispose();
        }
    }

    [Fact]
    public async Task UpdateHostServer_PingAndUpdateNow_UsesSharedEngineAndReportsStatuses()
    {
        var name = $"BkCad-{Guid.NewGuid():N}-win-x64-setup.msi";
        var payload = Pattern(8192);
        var digest = "sha256:" + Sha256(payload);
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v98.0.0.0", name, "", payload.Length, digest)));
        var dataRoot = Path.Combine(env.Dir, "update-data");
        var cache = Path.Combine(dataRoot, "cache");
        Directory.CreateDirectory(cache);
        var pipeName = "BkCad.Test.Host." + Guid.NewGuid().ToString("N");
        string? launched = null;
        using var http = UpdateFeed.CreateClient("1.0.0.0");
        using var downloadHttp = UpdateFeed.CreateDownloadClient("1.0.0.0");
        var engine = new UpdateEngine(http, downloadHttp, cache,
            download: async (release, progress, ct) =>
            {
                progress?.Invoke(new UpdateProgress(0, release.AssetSize));
                var target = Path.Combine(cache, name);
                await File.WriteAllBytesAsync(target, payload, ct);
                progress?.Invoke(new UpdateProgress(payload.Length, release.AssetSize));
                return target;
            },
            launch: path => { launched = path; return Task.CompletedTask; });
        var logs = new List<string>();
        var host = new UpdateHostServer(new UpdateHostPaths(dataRoot), engine,
            msg => { lock (logs) logs.Add(msg); },
            currentVersion: () => "1.0.0.0", appRunning: () => false, pipeName: pipeName);
        using var cts = new CancellationTokenSource();
        var run = host.RunAsync(cts.Token);
        var client = new UpdateServiceClient(pipeName);
        var seen = new List<UpdateMessage>();
        try
        {
            bool pong = false;
            for (int i = 0; i < 50 && !pong; i++)
            {
                pong = await client.PingAsync(200);
                if (!pong) await Task.Delay(50);
            }
            Assert.True(pong);

            var outcome = await client.UpdateNowAsync("startup", m => { lock (seen) seen.Add(m); });

            Assert.True(outcome.Handled);
            Assert.True(outcome.Updated);
            Assert.Equal("98.0.0.0", outcome.ReleaseVersion);
            Assert.Null(outcome.Error);
            Assert.Equal(Path.Combine(cache, name), launched);
            lock (seen)
            {
                Assert.Contains(seen, m => m.Type == UpdateMessageTypes.Status && m.Phase == UpdatePhases.Downloading);
                Assert.Contains(seen, m => m.Type == UpdateMessageTypes.Status && m.Phase == UpdatePhases.Installing);
            }
            lock (logs)
            {
                Assert.Contains(logs, l => l.Contains("update requested (startup)", StringComparison.Ordinal));
            }
        }
        finally
        {
            cts.Cancel();
            try { await run.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { }
        }
    }
}
