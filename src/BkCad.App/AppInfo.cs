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

    public static string AppLogFolder => AppLog.Dir;

    public static string ServiceLogFolder => UpdateServiceDefaults.UpdateLogsDir;

    public static bool OpenLogFolder() => OpenFolder(AppLogFolder, create: true);

    public static bool OpenServiceLogFolder() => OpenFolder(ServiceLogFolder, create: false);

    private static bool OpenFolder(string dir, bool create)
    {
        try
        {
            if (create) Directory.CreateDirectory(dir);
            if (!Directory.Exists(dir))
            {
                AppLog.Warn($"Log folder {dir} does not exist.");
                return false;
            }
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not open the log folder {dir}.", ex);
            return false;
        }
    }
}
