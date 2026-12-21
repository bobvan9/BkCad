// Install state of the optional remote-control component: the BKRemoteHost
// service, the extracted BkRemote viewer runtime and the RemoteEngineVersion
// marker the installer writes. The app hides the REMOTE workspace while the
// component is not installed.

using System.Security;
using BkCad.Editor;
using BkCad.Remote;
using Microsoft.Win32;

namespace BkCad.App.Remote;

internal static class RemoteComponent
{
    private const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";
    // Both service image paths embed the executable name the installer ships.
    private const string HostServiceMarker = "BkCad.RemoteHost";
    private const string TunnelServiceMarker = "BkCad.TunnelHost";
    public const string ViewerEnvVar = "BKCad_REMOTE_VIEWER";

    // Tests run on machines without the component installed.
    private static bool? _installedForTests;

    internal static void SetInstalledForTests(bool? installed) => _installedForTests = installed;

    public static bool IsInstalled => _installedForTests
        ?? (EngineVersion().Length > 0 && ServiceInstalled(RemotePaths.ServiceName, HostServiceMarker));

    public static bool TunnelInstalled => ServiceInstalled(RemoteDefaults.TunnelManagerServiceName, TunnelServiceMarker);

    public static string Version => _installedForTests == true ? "0.0.0.0" : EngineVersion();

    /// <summary>
    /// The BkRemote viewer executable: BKCad_REMOTE_VIEWER when set, the runtime
    /// path the host service reported, or the most recently extracted runtime.
    /// </summary>
    public static string ViewerExe(string? preferred = null, string? dataRootOverride = null)
    {
        string env = (Environment.GetEnvironmentVariable(ViewerEnvVar) ?? "").Trim();
        if (env.Length > 0 && File.Exists(env)) return env;
        if (!string.IsNullOrWhiteSpace(preferred) && File.Exists(preferred)) return preferred!;
        foreach (string root in ViewerRoots(dataRootOverride))
        {
            string found = FindViewerIn(root);
            if (found.Length > 0) return found;
        }
        return "";
    }

    private static IEnumerable<string> ViewerRoots(string? dataRootOverride)
    {
        if (!string.IsNullOrWhiteSpace(dataRootOverride))
        {
            yield return dataRootOverride!;
            yield break;
        }
        string defaultRoot = RemotePaths.Default().RuntimeRoot;
        yield return defaultRoot;
        // The app may be running outside the install folder (for example a developer build);
        // fall back to the runtime under the installed location recorded by the MSI.
        string? installDir = InstallDir();
        if (!string.IsNullOrEmpty(installDir))
        {
            string installedRoot = Path.Combine(installDir!, "Remote", "runtime");
            if (!string.Equals(Path.GetFullPath(installedRoot), Path.GetFullPath(defaultRoot), StringComparison.OrdinalIgnoreCase))
                yield return installedRoot;
        }
    }

    private static string FindViewerIn(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return "";
            string? best = null;
            DateTime bestTime = DateTime.MinValue;
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                string exe = Path.Combine(dir, RemotePaths.ViewerExeName);
                if (!File.Exists(exe)) continue;
                DateTime time = Directory.GetLastWriteTimeUtc(dir);
                if (best == null || time > bestTime)
                {
                    best = exe;
                    bestTime = time;
                }
            }
            return best ?? "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            AppLog.Warn("Remote: could not look up the BkRemote viewer executable.", ex);
            return "";
        }
    }

    private static string? InstallDir()
    {
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(RemoteDefaults.RegistryKeyPath);
            string dir = (key?.GetValue("InstallDir") as string) ?? "";
            return dir.Trim();
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    internal static string EngineVersion()
    {
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(RemoteDefaults.RegistryKeyPath);
            return ((key?.GetValue(RemoteDefaults.RegistryVersionValue) as string) ?? "").Trim();
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            AppLog.Warn("Remote: could not read the installed remote engine version.", ex);
            return "";
        }
    }

    internal static bool ServiceInstalled(string serviceName, string imageMarker)
    {
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(ServicesKey + "\\" + serviceName);
            string image = (key?.GetValue("ImagePath") as string) ?? "";
            return image.Contains(imageMarker, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}
