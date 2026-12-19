using System.Diagnostics;
using System.Reflection;

namespace BkCad.App;

internal static class AppInfo
{
    public static Version Version { get; } = Normalize(Assembly.GetExecutingAssembly().GetName().Version);
    public static string VersionText { get; } = Version.ToString(4);

    public const string RepoUrl = "https://github.com/bobvan9/BkCad";
    public const string ReleasesUrl = RepoUrl + "/releases";
    public const string LatestReleaseApi = "https://api.github.com/repos/bobvan9/BkCad/releases/latest";
    // Company-reachable mirror of the GitHub release feed (same JSON shape); tried first.
    public const string MirrorBase = "https://app.bkerp.cn/bkcad/";
    public const string MirrorReleaseApi = MirrorBase + "latest.json";
    // Office share holding the current installer; tried first when downloading an update.
    public const string IntranetShare = @"\\files.example.test\Software\BkCad";

    public static Version Normalize(Version? v) =>
        v == null
            ? new Version(0, 0, 0, 0)
            : new Version(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build), Math.Max(0, v.Revision));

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
}
