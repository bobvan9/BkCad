using System;
using System.IO;
using Microsoft.Win32;
using WixToolset.Dtf.WindowsInstaller;

namespace BkCad.SetupCa;

// Removes leftovers placed by older BkCad installers that the MSI major-upgrade uninstall
// cannot reach: legacy ProgIDs/associations (including the retired 3D formats), unused
// culture folders, WebView2 XML docs, pre-folder engine files and the old ProgramData remote
// runtime. Runs after InstallFinalize so the old services are stopped, the old product is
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

    private static readonly string[] LegacyIconFiles =
    {
        "bk3d.ico", "iges.ico", "igs.ico", "sldprt.ico", "step.ico", "stp.ico", "stl.ico", "xt.ico",
    };

    private static readonly string[] LegacyProgIdValues =
    {
        @".step\OpenWithProgids|BkCad.STP",
        @".iges\OpenWithProgids|BkCad.IGS",
        @".stp\OpenWithProgids|BkCad.STEP",
        @".igs\OpenWithProgids|BkCad.IGES",
        @".step\OpenWithProgids|BkCad.STEP",
        @".stp\OpenWithProgids|BkCad.STP",
        @".iges\OpenWithProgids|BkCad.IGES",
        @".igs\OpenWithProgids|BkCad.IGS",
        @".sldprt\OpenWithProgids|BkCad.SLDPRT",
        @".x_t\OpenWithProgids|BkCad.XT",
        @".stl\OpenWithProgids|BkCad.STL",
        @".bk3d\OpenWithProgids|BkCad.BK3D",
    };

    private static readonly string[] AssociatedExtensions =
    {
        ".pdf", ".bk2d", ".dwg", ".dxf", ".cad", ".step", ".stp", ".igs", ".iges",
        ".sldprt", ".x_t", ".stl", ".bk3d",
    };

    private static readonly string[] LegacyThreeDExtensions =
    {
        ".step", ".stp", ".igs", ".iges", ".sldprt", ".x_t", ".stl", ".bk3d",
    };

    private static readonly string[] LegacyThreeDProgIds =
    {
        "BkCad.STEP", "BkCad.STP", "BkCad.IGES", "BkCad.IGS",
        "BkCad.SLDPRT", "BkCad.XT", "BkCad.STL", "BkCad.BK3D",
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
            using (RegistryKey? fileAssociations = baseKey.OpenSubKey(
                @"Software\BkCad\Capabilities\FileAssociations", writable: true))
            {
                if (fileAssociations != null)
                    CleanCapabilities(fileAssociations, log);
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
        foreach (string entry in LegacyProgIdValues)
        {
            string[] parts = entry.Split('|');
            using RegistryKey? openWith = classes.OpenSubKey(parts[0], writable: true);
            if (openWith == null)
                continue;
            if (ContainsValue(openWith, parts[1]))
            {
                openWith.DeleteValue(parts[1], false);
                log("legacy cleanup: removed value " + parts[1] + " from " + parts[0]);
            }
        }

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

        foreach (string progId in LegacyThreeDProgIds)
        {
            if (!SubKeyExists(classes, progId))
                continue;
            try
            {
                classes.DeleteSubKeyTree(progId, false);
                log("legacy cleanup: removed ProgID " + progId);
            }
            catch (Exception ex)
            {
                log("legacy cleanup: could not remove ProgID " + progId + ": " + ex.Message);
            }
        }
    }

    internal static void CleanCapabilities(RegistryKey fileAssociations, Action<string> log)
    {
        foreach (string ext in LegacyThreeDExtensions)
        {
            if (!ContainsValue(fileAssociations, ext))
                continue;
            fileAssociations.DeleteValue(ext, false);
            log("legacy cleanup: removed capability " + ext);
        }
    }

    private static bool SubKeyExists(RegistryKey parent, string name)
    {
        using RegistryKey? key = parent.OpenSubKey(name, writable: false);
        return key != null;
    }

    private static bool ContainsValue(RegistryKey key, string name)
    {
        foreach (string existing in key.GetValueNames())
        {
            if (string.Equals(existing, name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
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

        string iconsDir = Path.Combine(root, "icons");
        foreach (string name in LegacyIconFiles)
        {
            string path = Path.Combine(iconsDir, name);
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
