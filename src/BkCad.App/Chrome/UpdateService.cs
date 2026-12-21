using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using BkCad.App.ThreeD;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed record ReleaseInfo(
    string Version, string Tag, string Name, string Notes, string Url,
    string AssetName = "", string AssetUrl = "", long AssetSize = 0, string AssetDigest = "",
    string IntranetShare = "");

internal enum UpdateSource
{
    Intranet,
    Server,
    GitHub,
}

internal sealed record UpdateSourceCandidate(UpdateSource Source, string Location);

internal sealed record UpdateProgress(long Received, long Total);

internal sealed class UpdateState
{
    public string LastRunVersion = "";
    public long LastCheckUtc;
    public string LatestVersion = "";
    public string LatestName = "";
    public string LatestNotes = "";
    public string LatestUrl = "";
    public string SkippedVersion = "";
}

/// <summary>
/// Update checks against GitHub Releases (through the company mirror first) plus
/// the post-update notice: the last version that ran is kept in update.json, so
/// a version change shows what's new on the next launch, and one check a day
/// prompts when a newer release exists.
/// </summary>
internal static class UpdateService
{
    private const long CheckIntervalSeconds = 24 * 60 * 60;
    private static readonly TimeSpan MirrorTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan IntranetProbeTimeout = TimeSpan.FromMilliseconds(800);
    private static readonly HttpClient Http = CreateClient();
    // Installers are large, so the download client has no overall timeout: the
    // header and per-read stall timeouts below bound the wait instead.
    private static readonly HttpClient DownloadHttp = CreateDownloadClient();
    private static bool _startupDone;
    private static bool _manualBusy;

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("BkCad/" + AppInfo.VersionText);
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    private static HttpClient CreateDownloadClient()
    {
        var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("BkCad/" + AppInfo.VersionText);
        return c;
    }

    private static string StatePath => Path.Combine(AppStore.Dir, "update.json");

    public static UpdateState LoadState()
    {
        var s = new UpdateState();
        try
        {
            if (!File.Exists(StatePath)) return s;
            if (JsonNode.Parse(File.ReadAllText(StatePath)) is not JsonObject o) return s;
            s.LastRunVersion = Str(o, "lastRun");
            s.LastCheckUtc = Long(o, "lastCheckUtc");
            s.LatestVersion = Str(o, "latest");
            s.LatestName = Str(o, "latestName");
            s.LatestNotes = Str(o, "latestNotes");
            s.LatestUrl = Str(o, "latestUrl");
            s.SkippedVersion = Str(o, "skipped");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            AppLog.Warn("Update state could not be read; starting fresh.", ex);
        }
        return s;
    }

    public static void SaveState(UpdateState s)
    {
        var path = StatePath;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(AppStore.Dir);
            var o = new JsonObject
            {
                ["lastRun"] = s.LastRunVersion,
                ["lastCheckUtc"] = s.LastCheckUtc,
                ["latest"] = s.LatestVersion,
                ["latestName"] = s.LatestName,
                ["latestNotes"] = s.LatestNotes,
                ["latestUrl"] = s.LatestUrl,
                ["skipped"] = s.SkippedVersion,
            };
            File.WriteAllText(temp, o.ToJsonString());
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Update state could not be saved.", ex);
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Update state: temporary file could not be removed.", cleanup);
            }
        }
    }

    public static Version NormalizeVersion(string? text)
    {
        var zero = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(text)) return zero;
        var t = text.Trim();
        if (t.StartsWith("v", StringComparison.OrdinalIgnoreCase)) t = t[1..];
        var end = 0;
        while (end < t.Length && (char.IsDigit(t[end]) || t[end] == '.')) end++;
        if (end == 0 || !Version.TryParse(t[..end], out var v)) return zero;
        return AppInfo.Normalize(v);
    }

    public static bool IsNewer(string candidate, string current) =>
        NormalizeVersion(candidate).CompareTo(NormalizeVersion(current)) > 0;

    public static bool SameVersion(string a, string b) =>
        NormalizeVersion(a).CompareTo(NormalizeVersion(b)) == 0;

    public static async Task<ReleaseInfo> FetchLatestAsync()
    {
        if (Environment.GetEnvironmentVariable("BKCad_UPDATE_API") is { Length: > 0 } custom)
            return await FetchFeedAsync(custom, Http.Timeout);
        try
        {
            return await FetchFeedAsync(AppInfo.MirrorReleaseApi, MirrorTimeout);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Update mirror is unreachable; falling back to GitHub Releases.", ex);
        }
        return await FetchFeedAsync(AppInfo.LatestReleaseApi, Http.Timeout);
    }

    private static async Task<ReleaseInfo> FetchFeedAsync(string url, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var resp = await Http.GetAsync(url, cts.Token);
        var body = await resp.Content.ReadAsStringAsync(cts.Token);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"GitHub returned {(int)resp.StatusCode} {resp.ReasonPhrase}.");
        return ParseRelease(body);
    }

    public static ReleaseInfo ParseRelease(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject o)
            throw new InvalidOperationException("The update server returned an unexpected response.");
        var tag = Str(o, "tag_name");
        var version = NormalizeVersion(tag);
        if (version == new Version(0, 0, 0, 0))
            throw new InvalidOperationException("The latest release has no version number.");
        var notes = Str(o, "body").Replace("\r\n", "\n").Trim();
        var url = Str(o, "html_url");
        if (url.Length == 0) url = AppInfo.ReleasesUrl;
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
            : $"{AppInfo.RepoUrl}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(file)}";
        var sources = new List<UpdateSourceCandidate>();
        if (release.IntranetShare.Length > 0)
            sources.Add(new UpdateSourceCandidate(UpdateSource.Intranet, Path.Combine(release.IntranetShare, file)));
        sources.Add(new UpdateSourceCandidate(UpdateSource.Server, AppInfo.MirrorBase + Uri.EscapeDataString(file)));
        sources.Add(new UpdateSourceCandidate(UpdateSource.GitHub, github));
        return sources;
    }

    /// <summary>Checks for a newer release for the start page and records the daily-check state.</summary>
    public static async Task<ReleaseInfo?> CheckStartPageAsync()
    {
        ReleaseInfo release;
        try
        {
            release = await FetchLatestAsync();
        }
        catch (Exception ex)
        {
            // Offline or throttled: no update button, the workspace prompt keeps its own retry.
            AppLog.Warn("Start page update check failed.", ex);
            return null;
        }
        var state = LoadState();
        state.LastCheckUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        state.LatestVersion = release.Version;
        state.LatestName = release.Name;
        state.LatestNotes = release.Notes;
        state.LatestUrl = release.Url;
        SaveState(state);
        return IsNewer(release.Version, AppInfo.VersionText) ? release : null;
    }

    public static Task<string> DownloadInstallerAsync(ReleaseInfo release, Action<UpdateProgress>? progress, CancellationToken ct) =>
        DownloadInstallerAsync(release, DownloadSources(release), progress, ct);

    /// <summary>Downloads the installer into the update cache, trying each source until one passes the size and digest checks.</summary>
    public static async Task<string> DownloadInstallerAsync(ReleaseInfo release, IReadOnlyList<UpdateSourceCandidate> sources,
        Action<UpdateProgress>? progress, CancellationToken ct)
    {
        var file = Path.GetFileName(SetupFileName(release));
        var dir = Path.Combine(Path.GetTempPath(), "BkCad", "Updates");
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
                    await CopyFromLocalAsync(source.Location, temp, release.AssetSize, progress, ct);
                else
                    await CopyFromHttpAsync(source.Location, temp, release.AssetSize, progress, ct);
                await Task.Run(() => VerifyInstaller(temp, release), ct);
                var length = new FileInfo(temp).Length;
                progress?.Invoke(new UpdateProgress(length, release.AssetSize > 0 ? release.AssetSize : length));
                File.Move(temp, target, overwrite: true);
                AppLog.Info($"Update {release.Version} downloaded from {source.Source} ({source.Location}).");
                return target;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                TryDelete(temp);
                throw;
            }
            catch (Exception ex)
            {
                TryDelete(temp);
                failures.Add($"{source.Source}: {ex.Message}");
                AppLog.Warn($"Update download from {source.Source} failed; trying the next source.", ex);
            }
        }
        throw new IOException("The update could not be downloaded. " + string.Join("; ", failures));
    }

    /// <summary>Starts the downloaded MSI elevated in the passive progress UI.</summary>
    public static void LaunchInstaller(string msiPath)
    {
        var msiexec = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
        var psi = new ProcessStartInfo(msiexec, $"/i \"{msiPath}\" /passive /norestart")
        {
            UseShellExecute = true,
            Verb = "runas",
        };
        Process.Start(psi)?.Dispose();
    }

    private static async Task CopyFromLocalAsync(string path, string temp, long expectedSize,
        Action<UpdateProgress>? progress, CancellationToken ct)
    {
        if (IsUncPath(path))
        {
            if (!await ShareReachableAsync(path, ct))
                throw new IOException("The intranet share is unreachable.");
            // File metadata calls on a share block; keep them off the UI thread.
            var length = await Task.Run(() =>
            {
                var info = new FileInfo(path);
                return info.Exists ? info.Length : -1L;
            }, ct);
            if (length < 0)
                throw new FileNotFoundException("The installer is not on the intranet share.", path);
            if (expectedSize > 0 && length != expectedSize)
                throw new IOException($"The installer on the intranet share is {length} bytes; expected {expectedSize}.");
        }
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var total = expectedSize > 0 ? expectedSize : input.Length;
        await using var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
        await CopyWithProgressAsync(input, output, total, progress, ct);
    }

    private static async Task CopyFromHttpAsync(string url, string temp, long expectedSize,
        Action<UpdateProgress>? progress, CancellationToken ct)
    {
        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headerCts.CancelAfter(HeaderTimeout);
        using var resp = await DownloadHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, headerCts.Token);
        // Headers arrived: let the body take as long as it needs; stalled reads are caught per read below.
        headerCts.CancelAfter(Timeout.InfiniteTimeSpan);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"The server returned {(int)resp.StatusCode} {resp.ReasonPhrase}.");
        var contentLength = resp.Content.Headers.ContentLength ?? 0;
        var total = expectedSize > 0 ? expectedSize : contentLength;
        await using var input = await resp.Content.ReadAsStreamAsync(ct);
        await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous))
            await CopyWithProgressAsync(input, output, total, progress, ct);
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
                    n = await input.ReadAsync(buffer.AsMemory(), stall.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new IOException("The download stalled.");
                }
            }
            if (n == 0) break;
            await output.WriteAsync(buffer.AsMemory(0, n), ct);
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

    private static void VerifyInstaller(string path, ReleaseInfo release)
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
            await client.ConnectAsync(host, 445, timeout.Token);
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

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Update: could not remove {path}.", ex);
        }
    }

    /// <summary>Runs once after the main window appears: post-update notice, then the daily check.</summary>
    public static async Task OnStartupAsync(Form owner)
    {
        if (_startupDone) return;
        _startupDone = true;
        var state = LoadState();
        var current = AppInfo.VersionText;
        var previous = state.LastRunVersion;
        var upgraded = previous.Length > 0 && IsNewer(current, previous);
        state.LastRunVersion = current;
        SaveState(state);
        if (upgraded)
        {
            var notes = ReleaseNotes.For(current);
            if (notes.Length == 0 && SameVersion(state.LatestVersion, current)) notes = state.LatestNotes;
            Show(owner, UpdateDialog.WhatsNew(current, previous, notes));
        }
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (now - state.LastCheckUtc < CheckIntervalSeconds) return;
        ReleaseInfo release;
        try
        {
            release = await FetchLatestAsync();
        }
        catch (Exception ex)
        {
            // Offline or throttled: stay silent to the user and try again on the next day's launch.
            AppLog.Warn("Automatic update check failed; will retry on the next launch.", ex);
            var retry = LoadState();
            retry.LastRunVersion = current;
            retry.LastCheckUtc = now;
            SaveState(retry);
            return;
        }
        var fresh = LoadState();
        fresh.LastRunVersion = current;
        fresh.LastCheckUtc = now;
        fresh.LatestVersion = release.Version;
        fresh.LatestName = release.Name;
        fresh.LatestNotes = release.Notes;
        fresh.LatestUrl = release.Url;
        SaveState(fresh);
        if (IsNewer(release.Version, current) && !SameVersion(fresh.SkippedVersion, release.Version))
            PromptAvailable(owner, release);
    }

    /// <summary>The Help / app menu "Check for updates..." action.</summary>
    public static async Task CheckNowAsync(Form owner)
    {
        if (_manualBusy) return;
        _manualBusy = true;
        try
        {
            ReleaseInfo release;
            if (!owner.IsDisposed) owner.UseWaitCursor = true;
            try
            {
                release = await FetchLatestAsync();
            }
            catch (Exception e)
            {
                if (!owner.IsDisposed) owner.UseWaitCursor = false;
                Show(owner, UpdateDialog.Failed(Describe(e)));
                return;
            }
            if (owner.IsDisposed) return;
            owner.UseWaitCursor = false;
            var state = LoadState();
            state.LastCheckUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            state.LatestVersion = release.Version;
            state.LatestName = release.Name;
            state.LatestNotes = release.Notes;
            state.LatestUrl = release.Url;
            SaveState(state);
            if (IsNewer(release.Version, AppInfo.VersionText)) PromptAvailable(owner, release);
            else Show(owner, UpdateDialog.UpToDate());
        }
        finally
        {
            _manualBusy = false;
        }
    }

    private static void PromptAvailable(Form owner, ReleaseInfo release)
    {
        using var dlg = UpdateDialog.Available(release);
        if (Show(owner, dlg) && dlg.ResultValue == "download")
        {
            if (!AppInfo.OpenUrl(release.Url)) AppInfo.OpenUrl(AppInfo.ReleasesUrl);
        }
        else if (dlg.ResultValue == "skip")
        {
            var state = LoadState();
            state.SkippedVersion = release.Version;
            SaveState(state);
        }
    }

    private static bool Show(Form owner, UpdateDialog dlg)
    {
        if (owner.IsDisposed) return false;
        dlg.ShowDialog(owner);
        return true;
    }

    private static string Describe(Exception e) => e switch
    {
        TaskCanceledException => Loc.T("The request timed out."),
        _ => e.Message,
    };

    private static string Str(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s ?? "" : "";

    private static long Long(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<long>(out var n) ? n : 0;
}
