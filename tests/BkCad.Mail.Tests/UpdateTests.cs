using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using BkCad.App;
using BkCad.App.Chrome;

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
    public async Task CheckStartPage_ReturnsNewerReleaseAndKeepsExistingStateFields()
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

        var release = await UpdateService.CheckStartPageAsync();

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

    [Fact]
    public async Task CheckStartPage_UpToDateOrFailed_ReturnsNull()
    {
        using var server = new MiniHttpServer();
        using var env = new EnvScope(server.BaseUrl + "/latest.json");
        server.Map("/latest.json", Route.OkText(FeedJson("v" + AppInfo.VersionText)));
        Assert.Null(await UpdateService.CheckStartPageAsync());
        Assert.Equal(AppInfo.VersionText, UpdateService.LoadState().LatestVersion);

        server.Map("/latest.json", Route.NotFound());
        Assert.Null(await UpdateService.CheckStartPageAsync());
        Assert.Equal(AppInfo.VersionText, UpdateService.LoadState().LatestVersion);
    }
}
