using System.Reflection;
using System.Security;
using Microsoft.Win32;

namespace BkCad.TunnelHost;

internal static class TunnelEngineVersion
{
    public const string RegistryKeyPath = @"Software\BkCad";
    public const string RegistryValueName = "TunnelEngineVersion";

    public static string Current { get; } = Format(
        typeof(TunnelEngineVersion).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version);

    public static string Format(string? version)
    {
        if (Version.TryParse(version, out Version? parsed))
        {
            int build = parsed.Build < 0 ? 0 : parsed.Build;
            int revision = parsed.Revision < 0 ? 0 : parsed.Revision;
            return $"{parsed.Major}.{parsed.Minor}.{build}.{revision}";
        }
        return "0.0.0.0";
    }

    public static bool RecordInstalled(Action<string> log)
    {
        try
        {
            using RegistryKey key = RegistryKey
                .OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .CreateSubKey(RegistryKeyPath);
            key.SetValue(RegistryValueName, Current, RegistryValueKind.String);
            return true;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            log("could not record tunnel engine version: " + ex.Message);
            return false;
        }
    }

    public static void ClearInstalled(Action<string> log)
    {
        try
        {
            using RegistryKey? key = RegistryKey
                .OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(RegistryKeyPath, writable: true);
            key?.DeleteValue(RegistryValueName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            log("could not clear installed tunnel engine version: " + ex.Message);
        }
    }
}
