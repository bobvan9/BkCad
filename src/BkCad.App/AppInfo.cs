using System.Diagnostics;
using System.Reflection;
using BkCad.Update;

namespace BkCad.App;

internal static class AppInfo
{
    public static Version Version { get; } = Normalize(Assembly.GetExecutingAssembly().GetName().Version);
    public static string VersionText { get; } = Version.ToString(4);

    public const string RepoUrl = UpdateFeedDefaults.RepoUrl;
    public const string ReleasesUrl = UpdateFeedDefaults.ReleasesUrl;
    public const string LatestReleaseApi = UpdateFeedDefaults.LatestReleaseApi;
    // Company-reachable mirror of the GitHub release feed (same JSON shape); tried first.
    public const string MirrorBase = UpdateFeedDefaults.MirrorBase;
    public const string MirrorReleaseApi = UpdateFeedDefaults.MirrorReleaseApi;

    public static Version Normalize(Version? v) => UpdateVersions.Normalize(v);

    public static string NoticesPath => Path.Combine(AppContext.BaseDirectory, "licenses", "THIRD_PARTY_NOTICES.txt");

    public static bool OpenUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not open {uri.AbsoluteUri} in the browser.", ex);
            return false;
        }
    }

    public static bool OpenNotices()
    {
        if (!File.Exists(NoticesPath)) return false;
        try
        {
            Process.Start(new ProcessStartInfo(NoticesPath) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not open {NoticesPath} in the browser.", ex);
            return false;
        }
    }

    public static bool OpenLogFolder()
    {
        try
        {
            var dir = AppLog.Dir;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not open the log folder {AppLog.Dir}.", ex);
            return false;
        }
    }
}
