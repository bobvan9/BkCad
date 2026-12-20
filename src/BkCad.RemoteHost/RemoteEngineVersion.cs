using System.Reflection;
using System.Security;
using BkCad.Remote;
using Microsoft.Win32;

namespace BkCad.RemoteHost;

internal static class RemoteEngineVersion
{
    public const string RegistryKeyPath = RemoteDefaults.RegistryKeyPath;
    public const string RegistryValueName = RemoteDefaults.RegistryVersionValue;

    public static string Current { get; } = Format(
        typeof(RemoteEngineVersion).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version);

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
            log("could not record remote engine version: " + ex.Message);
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
            log("could not clear installed remote engine version: " + ex.Message);
        }
    }
}
