using System.Net.Http;
using System.Text.Json.Nodes;
using BkCad.App.ThreeD;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed record ReleaseInfo(
    string Version, string Tag, string Name, string Notes, string Url);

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
    private static readonly HttpClient Http = CreateClient();
    private static bool _startupDone;
    private static bool _manualBusy;

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("BkCad/" + AppInfo.VersionText);
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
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
        return new ReleaseInfo(version.ToString(4), tag, Str(o, "name"), notes, url);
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
