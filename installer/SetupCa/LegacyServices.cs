using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace BkCad.SetupCa;

// The tunnel and remote-assistance engines used to be Windows services installed from the
// engine folder. The MSI major upgrade only removes services that the package itself
// declared, so services registered by an engine (or by an installer version that shipped the
// engines as optional features) survive an upgrade. This removes them together with their
// version markers. Nothing here touches the shared WireGuard kernel driver: other WireGuard
// software on the machine uses the same driver, and it never contains BkCad code.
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

    /// <summary>Stops and deletes the services registered by the removed engines.</summary>
    public static void Clean(Action<string> log)
    {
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
                if (IsLegacyName(name, log))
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
    }

    /// <summary>
    /// The ${prefix}name adapters carry the same prefix as a plain WireGuard tunnel, so the
    /// decision comes from the image path: only adapters that pointed into the BkCad engine
    /// folder belong to BkCad.
    /// </summary>
    private static bool IsLegacyName(string name, Action<string> log)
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
        string image = ReadImagePath(name);
        if (image.Length == 0)
            return false;
        bool owned = image.IndexOf("BkCad.TunnelHost", StringComparison.OrdinalIgnoreCase) >= 0
            || image.IndexOf(@"\TunnelEngine\", StringComparison.OrdinalIgnoreCase) >= 0;
        if (!owned)
            log("legacy services: keeping " + name + " (not a BkCad tunnel).");
        return owned;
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
