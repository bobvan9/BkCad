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
        string root = dataRootOverride ?? RemotePaths.Default().RuntimeRoot;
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
