using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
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

    private const string TunnelAdapterPrefix = "BKTunnel$";
    private const string LegacyAdapterPrefix = "WireGuardTunnel$";
    private const string DriverServiceName = "WireGuard";

    /// <summary>Stops and deletes the services registered by the removed engines.</summary>
    public static void Clean(Action<string> log)
    {
        bool keepWireGuard = StandaloneWireGuardInstalled(log);
        List<string> candidates = new List<string>();
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? services = baseKey.OpenSubKey(@"SYSTEM\CurrentControlSet\Services", writable: false);
            if (services == null)
            {
                log("legacy services: service registry not readable.");
                return;
            }
            foreach (string name in services.GetSubKeyNames())
            {
                if (IsLegacyName(name, keepWireGuard, log))
                    candidates.Add(name);
            }
        }
        catch (Exception ex)
        {
            log("legacy services: enumeration failed: " + ex.Message);
            return;
        }

        foreach (string name in ServiceOrder(candidates))
            DeleteService(name, log);

        if (!keepWireGuard)
            RemoveDriverPackage(log);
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
                if (error != 1060)
                    log("legacy services: could not open " + name + " (error " + error + ").");
                return;
            }
            try
            {
                if (!ControlService(service, ServiceControlStop, IntPtr.Zero))
                {
                    int error = Marshal.GetLastWin32Error();
                    // 1062 = not running, 1061 = stop already pending.
                    if (error != 1062 && error != 1061)
                        log("legacy services: stop of " + name + " returned error " + error + ".");
                }
                System.Threading.Thread.Sleep(400);
                if (DeleteService(service))
                {
                    log("legacy cleanup: removed service " + name);
                    return;
                }
                int deleteError = Marshal.GetLastWin32Error();
                if (deleteError == ErrorServiceMarkedForDelete)
                    log("legacy cleanup: service " + name + " was already marked for deletion.");
                else
                    log("legacy cleanup: could not delete service " + name + " (error " + deleteError + ").");
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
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
