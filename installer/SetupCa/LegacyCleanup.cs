using System;
using System.IO;
using Microsoft.Win32;
using WixToolset.Dtf.WindowsInstaller;

namespace BkCad.SetupCa;

// Removes leftovers placed by older BkCad installers that the MSI major-upgrade uninstall
// cannot reach: stale file associations, unused culture folders, WebView2 XML docs,
// pre-folder engine files, the removed tunnel/remote services and the old ProgramData
// runtimes. Runs after InstallFinalize so the old services are stopped, the old product is
// uninstalled and the new runtime is already extracted next to the engine.
public static class LegacyCleanup
{
    private static readonly string[] LegacyCultureDirs =
    {
        "cs", "de", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "tr",
    };

    private static readonly string[] LegacyRootFiles =
    {
        "BkCad.TunnelHost.exe", "BkCad.TunnelHost.dll", "BkCad.TunnelHost.deps.json",
        "BkCad.TunnelHost.runtimeconfig.json", "BkCad.TunnelHost.pdb",
        "BkCad.RemoteHost.exe", "BkCad.RemoteHost.dll", "BkCad.RemoteHost.deps.json",
        "BkCad.RemoteHost.runtimeconfig.json", "BkCad.RemoteHost.pdb",
        "tunnel.dll", "wireguard.dll",
        "Microsoft.Web.WebView2.Core.xml", "Microsoft.Web.WebView2.WinForms.xml",
        "Microsoft.Web.WebView2.Wpf.xml",
    };

    private static readonly string[] AssociatedExtensions =
    {
        ".pdf", ".bk2d", ".dwg", ".dxf", ".cad",
    };

    [CustomAction]
    public static ActionResult CleanLegacyLeftovers(Session session)
    {
        Action<string> log = line => session.Log(line);
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using (RegistryKey? classes = baseKey.OpenSubKey(@"Software\Classes", writable: true))
            {
                if (classes == null)
                    log("legacy cleanup: HKLM\\Software\\Classes not accessible.");
                else
                    CleanRegistry(classes, log);
            }
        }
        catch (Exception ex)
        {
            log("legacy cleanup: registry step failed: " + ex.Message);
        }
        try
        {
            string? installDir = ResolveInstallDir(session);
            if (string.IsNullOrEmpty(installDir))
                log("legacy cleanup: install folder not found, skipping file cleanup.");
            else
                CleanInstallFolder(installDir!, log);
        }
        catch (Exception ex)
        {
            log("legacy cleanup: install folder step failed: " + ex.Message);
        }
        // The services go after the file sweep so an engine that was still registered cannot
        // recreate its folder, and the version markers go last so a failed service removal
        // stays visible on the next run.
        try
        {
            LegacyServices.Clean(log);
        }
        catch (Exception ex)
        {
            log("legacy cleanup: service step failed: " + ex.Message);
        }
        try
        {
            LegacyServices.CleanVersionMarkers(log);
        }
        catch (Exception ex)
        {
            log("legacy cleanup: version marker step failed: " + ex.Message);
        }
        try
        {
            string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (!string.IsNullOrEmpty(common))
                CleanProgramData(common, log);
        }
        catch (Exception ex)
        {
            log("legacy cleanup: ProgramData step failed: " + ex.Message);
        }
        return ActionResult.Success;
    }

    internal static void CleanRegistry(RegistryKey classes, Action<string> log)
    {
        foreach (string ext in AssociatedExtensions)
        {
            using RegistryKey? extKey = classes.OpenSubKey(ext, writable: false);
            string? defaultValue = extKey?.GetValue("") as string;
            if (defaultValue == null || !defaultValue.StartsWith("BkCad.", StringComparison.OrdinalIgnoreCase))
                continue;
            using RegistryKey? writable = classes.OpenSubKey(ext, writable: true);
            if (writable == null)
                continue;
            writable.DeleteValue("", false);
            log("legacy cleanup: removed default handler " + defaultValue + " from " + ext);
        }
    }

    internal static string? ResolveInstallDir(Session session)
    {
        string? dir = session["INSTALLFOLDER"];
        if (string.IsNullOrWhiteSpace(dir))
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? bk = baseKey.OpenSubKey(@"Software\BkCad", writable: false);
            dir = bk?.GetValue("InstallDir") as string;
        }
        if (string.IsNullOrWhiteSpace(dir))
            return null;
        return dir!.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    internal static void CleanInstallFolder(string installDir, Action<string> log)
    {
        string root = (installDir ?? "").Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (root.Length == 0 || !Directory.Exists(root))
        {
            log("legacy cleanup: install folder not found, skipping file cleanup.");
            return;
        }

        foreach (string name in LegacyCultureDirs)
            DeleteDirectory(Path.Combine(root, name), "legacy culture folder " + name, log);

        // The tunnel and remote-assistance engines are no longer part of BkCad; remove the
        // folders left behind by earlier versions together with their configs.
        DeleteDirectory(Path.Combine(root, "TunnelEngine"), "removed tunnel engine folder", log);
        DeleteDirectory(Path.Combine(root, "Remote"), "removed remote assistance folder", log);

        foreach (string name in LegacyRootFiles)
        {
            string path = Path.Combine(root, name);
            if (!File.Exists(path))
                continue;
            try
            {
                File.Delete(path);
                log("legacy cleanup: removed " + path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log("legacy cleanup: could not remove " + path + ": " + ex.Message);
            }
        }

        string thirdParty = Path.Combine(root, "third-party");
        DeleteDirectory(Path.Combine(thirdParty, "wireguard"), "legacy root wireguard folder", log);
        try
        {
            if (Directory.Exists(thirdParty) && Directory.GetFileSystemEntries(thirdParty).Length == 0)
            {
                Directory.Delete(thirdParty, false);
                log("legacy cleanup: removed empty " + thirdParty);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log("legacy cleanup: could not remove " + thirdParty + ": " + ex.Message);
        }
    }

    internal static void CleanProgramData(string commonDirectory, Action<string> log)
    {
        if (string.IsNullOrWhiteSpace(commonDirectory))
            return;
        string legacyRuntime = Path.Combine(commonDirectory, "BkCad", "Remote", "runtime");
        DeleteDirectory(legacyRuntime, "legacy remote runtime", log);
        DeleteDirectory(Path.Combine(commonDirectory, "BkCad", "Remote"), "removed remote state", log);
        DeleteDirectory(Path.Combine(commonDirectory, "BkCad", "WireGuard"), "removed tunnel configs", log);
    }

    [CustomAction]
    public static ActionResult RemoveSharedLogs(Session session)
    {
        try
        {
            string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrWhiteSpace(common))
                return ActionResult.Success;
            string logs = Path.Combine(common, "BkCad", "logs");
            DeleteDirectory(logs, "shared service logs", line => session.Log("uninstall cleanup: " + line));
        }
        catch (Exception ex)
        {
            session.Log("uninstall cleanup: shared service logs step failed: " + ex.Message);
        }
        return ActionResult.Success;
    }

    private static void DeleteDirectory(string path, string label, Action<string> log)
    {
        if (!Directory.Exists(path))
            return;
        try
        {
            Directory.Delete(path, recursive: true);
            log("legacy cleanup: removed " + label + " (" + path + ")");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log("legacy cleanup: could not remove " + label + " (" + path + "): " + ex.Message);
        }
    }
}
