using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WixToolset.Dtf.WindowsInstaller;

namespace BkCad.SetupCa;

// Removes leftovers placed by older BkCad installers that the MSI major-upgrade uninstall
// cannot reach: stale file associations, unused culture folders, WebView2 XML docs,
// pre-folder engine files, the removed tunnel/remote services and the old ProgramData
// runtimes. Runs before InstallFinalize (inside the install transaction, so a failure rolls the
// upgrade back) and after RemoveExistingProducts, so the old product is already uninstalled and
// the new runtime is already extracted next to the engine.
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
        string? installDir = null;
        try
        {
            installDir = ResolveInstallDir(session);
        }
        catch (Exception ex)
        {
            log("legacy cleanup: could not resolve the install folder: " + ex.Message);
        }
        // The services go first: their hosts keep the engine executables open, and a folder
        // delete that runs before the processes are gone fails with access denied and leaves the
        // whole engine folder behind (that is exactly what version 1.0.6.55 did).
        List<string> remaining = new List<string>();
        try
        {
            LegacyServices.Clean(installDir, log);
            remaining = LegacyServices.Remaining(log);
        }
        catch (Exception ex)
        {
            log("legacy cleanup: service step failed: " + ex.Message);
            remaining.Add("(服务清理步骤异常: " + ex.Message + ")");
        }
        // The removed engines must be gone before this version is installed. If a service still
        // exists the machine keeps running an old tunnel/remote-assistance host that nobody
        // maintains, so stop the installation instead of reporting a clean install and leave the
        // user with a stale service they cannot get rid of. An uninstall is never blocked this
        // way: the user is removing the product anyway.
        if (remaining.Count > 0)
        {
            if (IsUninstall(session))
                log("legacy cleanup: services still present (" + string.Join(", ", remaining) +
                    "), continuing because this is an uninstall.");
            else
            {
                AbortInstall(session, remaining, log);
                return ActionResult.Failure;
            }
        }
        try
        {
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

    /// <summary>
    /// True when this run removes the product. A deferred action cannot read REMOVE directly, so
    /// the package passes it as RemoveAll in CustomActionData; the property is the fallback for
    /// an immediate run.
    /// </summary>
    private static bool IsUninstall(Session session)
    {
        try
        {
            if (session.CustomActionData.TryGetValue("RemoveAll", out string? value))
                return string.Equals((value ?? "").Trim(), "ALL", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            // No CustomActionData: use the property.
        }
        return string.Equals(session["REMOVE"], "ALL", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Stops the installation when the removed engines cannot be cleared, and makes sure the
    /// person in front of the machine reads it: a silent install (the update service runs
    /// msiexec /qn) has no MSI dialog, so the notice is pushed to the active console session.
    /// </summary>
    private static void AbortInstall(Session session, List<string> remaining, Action<string> log)
    {
        string names = string.Join("、", remaining);
        string title = "BkCad 安装终止";
        string message =
            "BkCad 安装已终止。\r\n\r\n" +
            "电脑上仍残留旧版的隧道/远程协助服务，无法自动清除：" + names + "\r\n\r\n" +
            "请重启电脑后再安装一次；如果仍然出现此提示，请联络 Bob 处理。";
        log("legacy cleanup: aborting the installation, services still present: " + names);
        try
        {
            session.Message(InstallMessage.Error, new Record { FormatString = message });
        }
        catch (Exception ex)
        {
            log("legacy cleanup: could not queue the installer error message: " + ex.Message);
        }
        ShowInActiveSession(title, message, log);
    }

    private static void ShowInActiveSession(string title, string message, Action<string> log)
    {
        try
        {
            uint currentSession;
            if (!ProcessIdToSessionId((uint)Process.GetCurrentProcess().Id, out currentSession))
                return;
            uint consoleSession = WTSGetActiveConsoleSessionId();
            if (consoleSession == 0xFFFFFFFF || consoleSession == currentSession)
                return; // an interactive install already shows the MSI error dialog
            int response;
            WTSSendMessage(
                IntPtr.Zero,
                (int)consoleSession,
                title,
                (uint)(title.Length * 2),
                message,
                (uint)(message.Length * 2),
                MessageBoxIconError | MessageBoxOk | MessageBoxSetForeground | MessageBoxTopMost,
                120,
                out response,
                wait: false);
            log("legacy cleanup: shown the abort notice in console session " + consoleSession + ".");
        }
        catch (Exception ex)
        {
            log("legacy cleanup: could not show the abort notice: " + ex.Message);
        }
    }

    private const uint MessageBoxOk = 0x00000000;
    private const uint MessageBoxIconError = 0x00000010;
    private const uint MessageBoxSetForeground = 0x00010000;
    private const uint MessageBoxTopMost = 0x00040000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSSendMessage(
        IntPtr server,
        int sessionId,
        string title,
        uint titleLength,
        string message,
        uint messageLength,
        uint style,
        int timeout,
        out int response,
        bool wait);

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
        // The action runs deferred, so INSTALLFOLDER arrives through CustomActionData as
        // "InstallDir=...". The property and the registry are fallbacks for an immediate run.
        try
        {
            if (session.CustomActionData.TryGetValue("InstallDir", out string? fromData)
                && !string.IsNullOrWhiteSpace(fromData))
                return fromData!.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception)
        {
            // No CustomActionData at all: fall through to the properties below.
        }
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
        for (int attempt = 1; attempt <= 4; attempt++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                log("legacy cleanup: removed " + label + " (" + path + ")");
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 4)
                    log("legacy cleanup: could not remove " + label + " (" + path + "): " + ex.Message);
                else
                    System.Threading.Thread.Sleep(400 * attempt);
            }
        }
    }
}
