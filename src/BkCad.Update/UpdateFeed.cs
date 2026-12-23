using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace BkCad.Update;

/// <summary>
/// Release feed parsing, installer source ordering and download/verification.
/// Shared by the app updater (user context) and the BKUpdateService host
/// (LocalSystem, silent installation).
/// </summary>
public static class UpdateFeed
{
    private static readonly TimeSpan MirrorTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan GitHubTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan FeedOverrideTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan IntranetProbeTimeout = TimeSpan.FromMilliseconds(800);

    public static HttpClient CreateClient(string productVersion)
    {
        var c = new HttpClient { Timeout = ClientTimeout };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("BkCad/" + productVersion);
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    public static HttpClient CreateDownloadClient(string productVersion)
    {
        // Installers are large, so the download client has no overall timeout: the
        // header and per-read stall timeouts below bound the wait instead.
        var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("BkCad/" + productVersion);
        return c;
    }

    public static async Task<ReleaseInfo> FetchLatestAsync(HttpClient http,
        Action<string, Exception?>? log = null, CancellationToken ct = default)
    {
        if (Environment.GetEnvironmentVariable(UpdateFeedDefaults.ApiOverrideEnv) is { Length: > 0 } custom)
            return await FetchFeedAsync(http, custom, FeedOverrideTimeout, ct).ConfigureAwait(false);
        try
        {
            return await FetchFeedAsync(http, UpdateFeedDefaults.MirrorReleaseApi, MirrorTimeout, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log?.Invoke("Update mirror is unreachable; falling back to GitHub Releases.", ex);
        }
        return await FetchFeedAsync(http, UpdateFeedDefaults.LatestReleaseApi, GitHubTimeout, ct).ConfigureAwait(false);
    }

    private static async Task<ReleaseInfo> FetchFeedAsync(HttpClient http, string url, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var resp = await http.GetAsync(url, cts.Token).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"GitHub returned {(int)resp.StatusCode} {resp.ReasonPhrase}.");
        return ParseRelease(body);
    }

    public static ReleaseInfo ParseRelease(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject o)
            throw new InvalidOperationException("The update server returned an unexpected response.");
        var tag = Str(o, "tag_name");
        var version = UpdateVersions.NormalizeVersion(tag);
        if (version == new Version(0, 0, 0, 0))
            throw new InvalidOperationException("The latest release has no version number.");
        var notes = Str(o, "body").Replace("\r\n", "\n").Trim();
        var url = Str(o, "html_url");
        if (url.Length == 0) url = UpdateFeedDefaults.ReleasesUrl;
        var assetName = "";
        var assetUrl = "";
        var assetSize = 0L;
        var assetDigest = "";
        if (o["assets"] is JsonArray assets)
        {
            JsonObject? pick = null;
            foreach (var node in assets)
            {
                if (node is not JsonObject asset) continue;
                var name = Str(asset, "name");
                if (!name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.Contains("win-x64", StringComparison.OrdinalIgnoreCase))
                {
                    pick = asset;
                    break;
                }
                pick ??= asset;
            }
            if (pick != null)
            {
                assetName = Path.GetFileName(Str(pick, "name"));
                assetUrl = Str(pick, "browser_download_url");
                assetSize = Long(pick, "size");
                assetDigest = Str(pick, "digest");
            }
        }
        var share = Str(o, "intranet_share");
        if (share.Length == 0) share = Str(o, "intranetShare");
        return new ReleaseInfo(version.ToString(4), tag, Str(o, "name"), notes, url,
            assetName, assetUrl, assetSize, assetDigest, CleanShare(share));
    }

    private static string CleanShare(string value)
    {
        var t = value.Trim();
        if (!t.StartsWith(@"\\", StringComparison.Ordinal) || t.StartsWith(@"\\\", StringComparison.Ordinal))
            return "";
        var parts = t[2..].Split('\\');
        if (parts.Length < 2) return "";
        foreach (var part in parts)
        {
            if (part.Length == 0 || part is "." or "..") return "";
            if (part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "";
        }
        return t;
    }

    /// <summary>The installer file name of a release, derived from the version when the feed lists no asset.</summary>
    public static string SetupFileName(ReleaseInfo release) =>
        release.AssetName.Length > 0
            ? Path.GetFileName(release.AssetName)
            : $"BkCad-{release.Version}-win-x64-setup.msi";

    /// <summary>Download points in preference order: office share, company server, then GitHub.</summary>
    public static IReadOnlyList<UpdateSourceCandidate> DownloadSources(ReleaseInfo release)
    {
        var file = SetupFileName(release);
        var tag = release.Tag.Length > 0 ? release.Tag : "v" + release.Version;
        var github = release.AssetUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
            ? release.AssetUrl
            : $"{UpdateFeedDefaults.RepoUrl}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(file)}";
        var sources = new List<UpdateSourceCandidate>();
        if (release.IntranetShare.Length > 0)
            sources.Add(new UpdateSourceCandidate(UpdateSource.Intranet, Path.Combine(release.IntranetShare, file)));
        sources.Add(new UpdateSourceCandidate(UpdateSource.Server, UpdateFeedDefaults.MirrorBase + Uri.EscapeDataString(file)));
        sources.Add(new UpdateSourceCandidate(UpdateSource.GitHub, github));
        return sources;
    }

    public static Task<string> DownloadInstallerAsync(HttpClient downloadHttp, ReleaseInfo release,
        Action<UpdateProgress>? progress, CancellationToken ct,
        string? cacheDir = null, Action<string, Exception?>? log = null) =>
        DownloadInstallerAsync(downloadHttp, release, DownloadSources(release), progress, ct, cacheDir, log);

    /// <summary>Downloads the installer into the update cache, trying each source until one passes the size and digest checks.</summary>
    public static async Task<string> DownloadInstallerAsync(HttpClient downloadHttp, ReleaseInfo release,
        IReadOnlyList<UpdateSourceCandidate> sources, Action<UpdateProgress>? progress, CancellationToken ct,
        string? cacheDir = null, Action<string, Exception?>? log = null)
    {
        var file = Path.GetFileName(SetupFileName(release));
        var dir = cacheDir ?? Path.Combine(Path.GetTempPath(), "BkCad", "Updates");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, file);
        if (release.AssetSize > 0 && File.Exists(target) && new FileInfo(target).Length == release.AssetSize)
            return target;
        var failures = new List<string>();
        foreach (var source in sources)
        {
            ct.ThrowIfCancellationRequested();
            var temp = target + ".part";
            try
            {
                if (source.Source == UpdateSource.Intranet)
                    await CopyFromLocalAsync(source.Location, temp, release.AssetSize, progress, ct).ConfigureAwait(false);
                else
                    await CopyFromHttpAsync(downloadHttp, source.Location, temp, release.AssetSize, progress, ct).ConfigureAwait(false);
                await Task.Run(() => VerifyInstaller(temp, release), ct).ConfigureAwait(false);
                var length = new FileInfo(temp).Length;
                progress?.Invoke(new UpdateProgress(length, release.AssetSize > 0 ? release.AssetSize : length));
                File.Move(temp, target, overwrite: true);
                log?.Invoke($"Update {release.Version} downloaded from {source.Source} ({source.Location}).", null);
                return target;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                TryDelete(temp, log);
                throw;
            }
            catch (Exception ex)
            {
                TryDelete(temp, log);
                failures.Add($"{source.Source}: {ex.Message}");
                log?.Invoke($"Update download from {source.Source} failed; trying the next source.", ex);
            }
        }
        throw new IOException("The update could not be downloaded. " + string.Join("; ", failures));
    }

    private static async Task CopyFromLocalAsync(string path, string temp, long expectedSize,
        Action<UpdateProgress>? progress, CancellationToken ct)
    {
        if (IsUncPath(path))
        {
            if (!await ShareReachableAsync(path, ct).ConfigureAwait(false))
                throw new IOException("The intranet share is unreachable.");
            // File metadata calls on a share block; keep them off the UI thread.
            var length = await Task.Run(() =>
            {
                var info = new FileInfo(path);
                return info.Exists ? info.Length : -1L;
            }, ct).ConfigureAwait(false);
            if (length < 0)
                throw new FileNotFoundException("The installer is not on the intranet share.", path);
            if (expectedSize > 0 && length != expectedSize)
                throw new IOException($"The installer on the intranet share is {length} bytes; expected {expectedSize}.");
        }
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var total = expectedSize > 0 ? expectedSize : input.Length;
        await using var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
        await CopyWithProgressAsync(input, output, total, progress, ct).ConfigureAwait(false);
    }

    private static async Task CopyFromHttpAsync(HttpClient downloadHttp, string url, string temp, long expectedSize,
        Action<UpdateProgress>? progress, CancellationToken ct)
    {
        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headerCts.CancelAfter(HeaderTimeout);
        using var resp = await downloadHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, headerCts.Token).ConfigureAwait(false);
        // Headers arrived: let the body take as long as it needs; stalled reads are caught per read below.
        headerCts.CancelAfter(Timeout.InfiniteTimeSpan);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"The server returned {(int)resp.StatusCode} {resp.ReasonPhrase}.");
        var contentLength = resp.Content.Headers.ContentLength ?? 0;
        var total = expectedSize > 0 ? expectedSize : contentLength;
        await using var input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous))
            await CopyWithProgressAsync(input, output, total, progress, ct).ConfigureAwait(false);
        var written = new FileInfo(temp).Length;
        if (contentLength > 0 && written != contentLength)
            throw new IOException($"The downloaded installer has {written} bytes; the server announced {contentLength}.");
    }

    private static async Task CopyWithProgressAsync(Stream input, Stream output, long total,
        Action<UpdateProgress>? progress, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        long received = 0;
        long lastReported = -1;
        var lastPercent = -1;
        progress?.Invoke(new UpdateProgress(0, total));
        while (true)
        {
            int n;
            using (var stall = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                stall.CancelAfter(StallTimeout);
                try
                {
                    n = await input.ReadAsync(buffer.AsMemory(), stall.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new IOException("The download stalled.");
                }
            }
            if (n == 0) break;
            await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            received += n;
            if (total > 0)
            {
                var percent = (int)Math.Min(100, received * 100 / total);
                if (percent == lastPercent) continue;
                lastPercent = percent;
            }
            else if (received - Math.Max(0, lastReported) < 512 * 1024)
            {
                continue;
            }
            lastReported = received;
            progress?.Invoke(new UpdateProgress(received, total));
        }
    }

    public static void VerifyInstaller(string path, ReleaseInfo release)
    {
        var length = new FileInfo(path).Length;
        if (release.AssetSize > 0 && length != release.AssetSize)
            throw new IOException($"The downloaded installer is {length} bytes; expected {release.AssetSize}.");
        var digest = release.AssetDigest.Trim();
        if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return;
        var expected = digest["sha256:".Length..].Trim();
        if (expected.Length != 64) return;
        using var stream = File.OpenRead(path);
        var actual = Convert.ToHexString(SHA256.HashData(stream));
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The downloaded installer does not match its SHA-256 digest.");
    }

    private static async Task<bool> ShareReachableAsync(string uncPath, CancellationToken ct)
    {
        var host = uncPath.TrimStart('\\').Split('\\', 2)[0];
        if (host.Length == 0) return false;
        try
        {
            using var client = new TcpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(IntranetProbeTimeout);
            await client.ConnectAsync(host, 445, timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or IOException or ArgumentException)
        {
            return false;
        }
    }

    private static bool IsUncPath(string path) => path.StartsWith(@"\\", StringComparison.Ordinal);

    private static void TryDelete(string path, Action<string, Exception?>? log)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"Update: could not remove {path}.", ex);
        }
    }

    private static string Str(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s ?? "" : "";

    private static long Long(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<long>(out var n) ? n : 0;
}
