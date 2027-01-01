using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace BkCad.SetupCa;

// The tunnel and remote-assistance engines used to be Windows services installed from the
// engine folder, and the tunnel put a WireGuard kernel driver on the machine. The MSI major
// upgrade only removes services that the package itself declared, so everything registered
// by an engine (or by an installer version that shipped the engines as optional features)
// survives an upgrade. This removes the services, the tunnel adapters, the engine version
// markers and the driver package the tunnel brought along.
//
// The driver is only removed when the tunnel is the only thing using it: a standalone
// WireGuard for Windows installation keeps its driver and its own tunnels, because the
// tunnel prefix (WireGuardTunnel$name) is shared with the plain WireGuard product.
public static class LegacyServices
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceStop = 0x0020;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceDelete = 0x10000;
    private const uint ServiceControlStop = 0x00000001;
    private const int ErrorServiceMarkedForDelete = 1072;

    private static readonly string[] ExactNames =
    {
        "BKRemoteHost", "BkCadRemoteHost", "BKTunnelManager", "BkCadTunnelManager",
    };

    /// <summary>Process names the removed engines registered as Windows services.</summary>
    private static readonly string[] EngineProcessNames =
    {
        "BkCad.RemoteHost", "BkCad.TunnelHost",
    };

    private const string TunnelAdapterPrefix = "BKTunnel$";
    private const string LegacyAdapterPrefix = "WireGuardTunnel$";
    private const string DriverServiceName = "WireGuard";

    /// <summary>
    /// Kills the engine processes, then deletes the services they registered. The engine hosts
    /// ignore the SCM stop control (the upgrade log shows error 487), so a polite stop leaves
    /// them running: the service entry survives, the engine keeps holding its executables (the
    /// folder delete then fails with access denied) and the stale service stays visible in
    /// services.msc. Terminating the process is the only reliable way out.
    /// </summary>
    public static void Clean(string? installDir, Action<string> log)
    {
        // A host that a service failure action respawns gets killed again; three rounds are enough
        // and keep a broken engine from turning the install into an endless loop.
        for (int round = 1; round <= 3; round++)
        {
            if (KillEngineProcesses(installDir, log) == 0)
                break;
            Thread.Sleep(400);
        }
        List<string> candidates = EnumerateLegacy(log);
        if (candidates.Count == 0)
        {
            log("legacy services: none registered.");
        }
        else
        {
            foreach (string name in ServiceOrder(candidates))
                DeleteService(name, log);
        }

        // A service configured with failure actions may respawn its host right after the kill,
        // which would lock the engine files again; sweep once more now that the services are
        // marked for deletion, before the caller deletes the folders.
        for (int round = 1; round <= 2; round++)
        {
            if (KillEngineProcesses(installDir, log) == 0)
                break;
            Thread.Sleep(400);
        }

        if (!StandaloneWireGuardInstalled(log))
            RemoveDriverPackage(log);
    }

    /// <summary>
    /// The legacy services still registered after the cleanup ran. DeleteService only marks a
    /// service; the SCM drops the entry once its process has exited, so poll before calling
    /// anything a failure.
    /// </summary>
    public static List<string> Remaining(Action<string> log)
    {
        List<string> left = EnumerateLegacy(log);
        for (int attempt = 0; attempt < 30 && left.Count > 0; attempt++)
        {
            Thread.Sleep(500);
            left = EnumerateLegacy(line => { });
        }
        if (left.Count > 0)
            log("legacy services: still registered after cleanup: " + string.Join(", ", left));
        return left;
    }

    /// <summary>Service names that belong to the removed engines.</summary>
    private static List<string> EnumerateLegacy(Action<string> log)
    {
        List<string> names = new List<string>();
        bool keepWireGuard = StandaloneWireGuardInstalled(log);
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? services = baseKey.OpenSubKey(@"SYSTEM\CurrentControlSet\Services", writable: false);
            if (services == null)
            {
                log("legacy services: service registry not readable.");
                return names;
            }
            foreach (string name in services.GetSubKeyNames())
            {
                if (IsLegacyName(name, keepWireGuard, log))
                    names.Add(name);
            }
        }
        catch (Exception ex)
        {
            log("legacy services: enumeration failed: " + ex.Message);
        }
        return names;
    }

    /// <summary>
    /// Terminates the removed engines so the service entries can actually disappear and the
    /// engine folders stop being locked. A process is ours when it is one of the engine hosts by
    /// name, or when its image lives in one of the engine folders (install folder or the old
    /// ProgramData runtime), which also catches renamed builds of the same engine. The app and
    /// the update host are never touched.
    /// </summary>
    private static int KillEngineProcesses(string? installDir, Action<string> log)
    {
        // The engine hosts run as LocalSystem; opening them for termination needs the debug
        // privilege even when the installer itself is running elevated.
        EnableDebugPrivilege(log);
        List<string> roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(installDir))
        {
            string root = installDir!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            roots.Add(Path.Combine(root, "Remote"));
            roots.Add(Path.Combine(root, "TunnelEngine"));
        }
        string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!string.IsNullOrWhiteSpace(common))
        {
            roots.Add(Path.Combine(common, "BkCad", "Remote"));
            roots.Add(Path.Combine(common, "BkCad", "WireGuard"));
        }

        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch (Exception ex)
        {
            log("legacy cleanup: could not enumerate processes: " + ex.Message);
            return 0;
        }

        int matched = 0;
        foreach (Process process in processes)
        {
            using (process)
            {
                string name;
                try
                {
                    name = process.ProcessName;
                }
                catch (Exception)
                {
                    continue;
                }
                if (string.Equals(name, "BkCad.App", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "BkCad.UpdateHost", StringComparison.OrdinalIgnoreCase))
                    continue;

                bool byName = false;
                foreach (string host in EngineProcessNames)
                {
                    if (string.Equals(name, host, StringComparison.OrdinalIgnoreCase))
                    {
                        byName = true;
                        break;
                    }
                }
                string path = TryGetImagePath(process);
                bool byPath = path.Length > 0 && StartsInsideAny(path, roots);
                if (!byName && !byPath)
                    continue;

                matched++;
                try
                {
                    process.Kill();
                    if (process.WaitForExit(10_000))
                        log("legacy cleanup: terminated " + name + " (pid " + process.Id + ", " + path + ").");
                    else
                        log("legacy cleanup: " + name + " (pid " + process.Id + ") did not exit in time.");
                }
                catch (Exception ex)
                {
                    log("legacy cleanup: could not terminate " + name + " (pid " + process.Id + "): " + ex.Message);
                }
            }
        }
        // Give Windows a moment to release the image handles before the service and file steps.
        Thread.Sleep(500);
        return matched;
    }

    private static string TryGetImagePath(Process process)
    {
        try
        {
            return process.MainModule?.FileName ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>Enables SeDebugPrivilege for the installer process (best effort).</summary>
    private static void EnableDebugPrivilege(Action<string> log)
    {
        IntPtr token = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out token))
            {
                log("legacy cleanup: could not open the process token (error " + Marshal.GetLastWin32Error() + ").");
                return;
            }
            if (!LookupPrivilegeValue(null, SeDebugPrivilege, out long luid))
            {
                log("legacy cleanup: could not look up SeDebugPrivilege.");
                return;
            }
            TokenPrivileges privileges = new TokenPrivileges
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SePrivilegeEnabled,
            };
            int size = Marshal.SizeOf(typeof(TokenPrivileges));
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(privileges, buffer, false);
                if (!AdjustTokenPrivileges(token, false, buffer, 0, IntPtr.Zero, IntPtr.Zero))
                    log("legacy cleanup: could not enable SeDebugPrivilege (error " + Marshal.GetLastWin32Error() + ").");
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (Exception ex)
        {
            log("legacy cleanup: SeDebugPrivilege step failed: " + ex.Message);
        }
        finally
        {
            if (token != IntPtr.Zero)
                CloseHandle(token);
        }
    }

    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint SePrivilegeEnabled = 0x00000002;
    private const string SeDebugPrivilege = "SeDebugPrivilege";

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges
    {
        public int PrivilegeCount;
        public long Luid;
        public uint Attributes;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string? systemName, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle, bool disableAllPrivileges, IntPtr newState, int bufferLength, IntPtr previousState, IntPtr returnLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private static bool StartsInsideAny(string path, List<string> roots)
    {
        foreach (string root in roots)
        {
            string prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// The WireGuardTunnel$name adapters share their prefix with a plain WireGuard tunnel, so
    /// they are only ours when the tunnel engine created them (image path) or when a matching
    /// BkCad tunnel config exists. A standalone WireGuard installation means hands off.
    /// </summary>
    private static bool IsLegacyName(string name, bool keepWireGuard, Action<string> log)
    {
        foreach (string exact in ExactNames)
        {
            if (string.Equals(name, exact, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        if (name.StartsWith(TunnelAdapterPrefix, StringComparison.OrdinalIgnoreCase))
            return true;
        if (!name.StartsWith(LegacyAdapterPrefix, StringComparison.OrdinalIgnoreCase))
            return false;
        if (keepWireGuard)
        {
            log("legacy services: keeping " + name + " (a separate WireGuard installation owns it).");
            return false;
        }
        string image = ReadImagePath(name);
        string tunnelName = name.Substring(LegacyAdapterPrefix.Length);
        bool owned = image.IndexOf("BkCad.TunnelHost", StringComparison.OrdinalIgnoreCase) >= 0
            || image.IndexOf(@"\TunnelEngine\", StringComparison.OrdinalIgnoreCase) >= 0
            || TunnelConfigExists(tunnelName);
        if (!owned)
            log("legacy services: keeping " + name + " (no BkCad evidence for it).");
        return owned;
    }

    private static bool TunnelConfigExists(string tunnelName)
    {
        try
        {
            string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrWhiteSpace(common) || string.IsNullOrWhiteSpace(tunnelName))
                return false;
            return File.Exists(Path.Combine(common, "BkCad", "WireGuard", "configs", tunnelName + ".conf"));
        }
        catch (Exception)
        {
            return false;
        }
    }


    private static string ReadImagePath(string name)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = baseKey.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\" + name, writable: false);
            return key?.GetValue("ImagePath") as string ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>Adapters first, the manager services last: a manager restart would only recreate them.</summary>
    private static IEnumerable<string> ServiceOrder(List<string> names)
    {
        foreach (string name in names)
        {
            if (name.StartsWith(TunnelAdapterPrefix, StringComparison.OrdinalIgnoreCase)
                || name.StartsWith(LegacyAdapterPrefix, StringComparison.OrdinalIgnoreCase))
                yield return name;
        }
        foreach (string name in names)
        {
            if (!name.StartsWith(TunnelAdapterPrefix, StringComparison.OrdinalIgnoreCase)
                && !name.StartsWith(LegacyAdapterPrefix, StringComparison.OrdinalIgnoreCase))
                yield return name;
        }
    }

    /// <summary>
    /// A real WireGuard for Windows installation (the client app) means the driver and its
    /// tunnels belong to the user, not to the removed BkCad tunnel. BkCad only ever shipped
    /// the embeddable driver DLL, never the client.
    /// </summary>
    private static bool StandaloneWireGuardInstalled(Action<string> log)
    {
        string[] roots =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        };
        foreach (string root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            try
            {
                if (File.Exists(Path.Combine(root, "WireGuard", "wireguard.exe")))
                {
                    log("legacy services: WireGuard for Windows is installed; keeping the driver and its tunnels.");
                    return true;
                }
            }
            catch (Exception)
            {
                // An unreadable Program Files does not prove anything either way.
            }
        }
        return false;
    }

    /// <summary>
    /// Removes the WireGuard driver package the tunnel deployed (the embeddable driver DLL
    /// installs it the first time an adapter is created) and its driver service.
    /// </summary>
    private static void RemoveDriverPackage(Action<string> log)
    {
        string? inf = ReadDriverInfName(log);
        if (inf == null)
        {
            log("legacy cleanup: no WireGuard driver package found; nothing to remove.");
            return;
        }
        if (!IsWireGuardInf(inf, log))
            return;
        try
        {
            ProcessStartInfo start = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "pnputil.exe"),
                Arguments = "/delete-driver " + inf + " /uninstall /force",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using Process process = Process.Start(start);
            string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            if (!process.WaitForExit(60_000))
            {
                log("legacy cleanup: pnputil did not finish removing " + inf + ".");
                try { process.Kill(); } catch (Exception) { }
            }
            log("legacy cleanup: pnputil " + inf + " exit " + process.ExitCode + ": " + Compact(output));
        }
        catch (Exception ex)
        {
            log("legacy cleanup: could not run pnputil for " + inf + ": " + ex.Message);
        }
        // The driver service is usually gone once the package is uninstalled; delete it if the
        // package removal was blocked, and treat a pending delete as success.
        DeleteService(DriverServiceName, log);
    }

    /// <summary>
    /// The driver service stores its display name as "@oemN.inf,%WireGuard.Name%;WireGuard",
    /// which is the only place the published INF name is recorded.
    /// </summary>
    private static string? ReadDriverInfName(Action<string> log)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = baseKey.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\" + DriverServiceName, writable: false);
            if (key == null)
                return null;
            string display = key.GetValue("DisplayName") as string ?? "";
            int at = display.IndexOf("oem", StringComparison.OrdinalIgnoreCase);
            int inf = display.IndexOf(".inf", StringComparison.OrdinalIgnoreCase);
            if (at < 0 || inf <= at)
            {
                log("legacy cleanup: the WireGuard driver service does not name its INF: " + display);
                return null;
            }
            return display.Substring(at, inf - at + 4);
        }
        catch (Exception ex)
        {
            log("legacy cleanup: could not read the WireGuard driver service: " + ex.Message);
            return null;
        }
    }

    private static bool IsWireGuardInf(string inf, Action<string> log)
    {
        try
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", inf);
            if (!File.Exists(path))
            {
                log("legacy cleanup: driver package " + inf + " is not in the INF folder.");
                return false;
            }
            string text = File.ReadAllText(path);
            if (text.IndexOf("wireguard", StringComparison.OrdinalIgnoreCase) < 0)
            {
                log("legacy cleanup: " + inf + " is not the WireGuard driver; leaving it alone.");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            log("legacy cleanup: could not inspect " + inf + ": " + ex.Message);
            return false;
        }
    }

    private static string Compact(string text)
    {
        string[] lines = (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < lines.Length; i++)
            lines[i] = lines[i].Trim();
        return string.Join(" / ", lines).Trim();
    }

    private static void DeleteService(string name, Action<string> log)
    {
        IntPtr scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero)
        {
            log("legacy services: could not open the service manager (error " + Marshal.GetLastWin32Error() + ").");
            return;
        }
        try
        {
            IntPtr service = OpenService(scm, name, ServiceStop | ServiceQueryStatus | ServiceDelete);
            if (service == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                // 1060 = no such service: already gone, nothing to do.
                if (error != 1060)
                    log("legacy services: could not open " + name + " (error " + error + ").");
                return;
            }
            bool deleted;
            int deleteError = 0;
            try
            {
                if (!ControlService(service, ServiceControlStop, IntPtr.Zero))
                {
                    int error = Marshal.GetLastWin32Error();
                    // 1062 = not running, 1061 = stop already pending. Anything else (the engine
                    // hosts answer 487) is covered by the process termination that ran first.
                    if (error != 1062 && error != 1061)
                        log("legacy services: stop of " + name + " returned error " + error + "; the engine process was terminated instead.");
                }
                Thread.Sleep(400);
                deleted = DeleteService(service);
                if (!deleted)
                    deleteError = Marshal.GetLastWin32Error();
            }
            finally
            {
                // The entry only disappears once the last handle to the service is closed.
                CloseServiceHandle(service);
            }

            if (!deleted)
            {
                if (deleteError == ErrorServiceMarkedForDelete)
                    log("legacy cleanup: service " + name + " was already marked for deletion.");
                else
                    log("legacy cleanup: could not delete service " + name + " (error " + deleteError + ").");
                return;
            }
            if (WaitForServiceRemoval(name, 8000))
                log("legacy cleanup: removed service " + name);
            else
                log("legacy cleanup: deleted service " + name +
                    "; the entry clears when its process exits or at the next reboot.");
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    /// <summary>
    /// DeleteService only marks the service; the SCM drops the registry entry once the service
    /// has stopped and every handle is closed. Poll so the install log says whether the service
    /// is really gone instead of claiming success while services.msc still lists it.
    /// </summary>
    private static bool WaitForServiceRemoval(string name, int timeoutMs)
    {
        int waited = 0;
        while (waited <= timeoutMs)
        {
            IntPtr scm = OpenSCManager(null, null, ScManagerConnect);
            if (scm == IntPtr.Zero)
                return false;
            try
            {
                IntPtr service = OpenService(scm, name, ServiceQueryStatus);
                if (service == IntPtr.Zero)
                    return Marshal.GetLastWin32Error() == 1060;
                CloseServiceHandle(service);
            }
            finally
            {
                CloseServiceHandle(scm);
            }
            Thread.Sleep(250);
            waited += 250;
        }
        return false;
    }

    /// <summary>Removes the engine version markers the old installers wrote next to InstallDir.</summary>
    public static void CleanVersionMarkers(Action<string> log)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? bk = baseKey.OpenSubKey(@"Software\BkCad", writable: true);
            if (bk == null)
                return;
            foreach (string valueName in new[] { "TunnelEngineVersion", "RemoteEngineVersion" })
            {
                if (bk.GetValue(valueName) == null)
                    continue;
                bk.DeleteValue(valueName, throwOnMissingValue: false);
                log("legacy cleanup: removed registry value " + valueName);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            log("legacy cleanup: could not remove the engine version markers: " + ex.Message);
        }
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManager(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenService(IntPtr scManager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr service, uint control, IntPtr status);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DeleteService(IntPtr service);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
