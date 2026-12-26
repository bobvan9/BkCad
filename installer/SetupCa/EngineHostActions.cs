using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using WixToolset.Dtf.WindowsInstaller;

namespace BkCad.SetupCa;

// Runs the engine host executables (stop/uninstall/install service, relaunch app) and
// removes engine folders/version markers on uninstall. Deferred MSI custom actions cannot
// use FileRef executable actions reliably: Windows Installer fails with error 2753 when
// the referenced file is not marked for installation (unchanged engine version, upgrade
// from an engine with the same version, feature removal, full uninstall). Invoking the
// installed host by path avoids that and keeps the engine behavior intact.
public static class EngineHostActions
{
    private const int ServiceCommandTimeoutMs = 120000;
    private const int RelaunchTimeoutMs = 15000;

    private const string TunnelFolder = "TunnelEngine";
    private const string TunnelExe = "BkCad.TunnelHost.exe";
    private const string RemoteFolder = "Remote";
    private const string RemoteExe = "BkCad.RemoteHost.exe";
    private const string UpdateFolder = "Update";
    private const string UpdateExe = "BkCad.UpdateHost.exe";

    [CustomAction]
    public static ActionResult DetectInstallDir(Session session)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(session["CMDLINE_INSTALLFOLDER"]))
                return ActionResult.Success;
            string current = (session["INSTALLFOLDER"] ?? "").Trim();
            if (current.Length > 0 && Directory.Exists(current.TrimEnd('\\', '/')))
                return ActionResult.Success;
            string? detected = DetectFromServices();
            if (!string.IsNullOrEmpty(detected))
            {
                session["INSTALLFOLDER"] = detected;
                session.Log("DetectInstallDir: using existing installation folder " + detected);
            }
        }
        catch (Exception ex)
        {
            session.Log("DetectInstallDir failed: " + ex.Message);
        }
        return ActionResult.Success;
    }

    [CustomAction]
    public static ActionResult StopTunnelServicesBeforeInstall(Session session) =>
        RunHost(session, TunnelFolder, TunnelExe, "--uninstall-service --keep-config", false, "stop tunnel services");

    [CustomAction]
    public static ActionResult InstallTunnelService(Session session) =>
        RunHost(session, TunnelFolder, TunnelExe, "--install-service", true, "install tunnel service");

    [CustomAction]
    public static ActionResult UninstallTunnelServiceClean(Session session) =>
        RunHost(session, TunnelFolder, TunnelExe, "--uninstall-service", false, "uninstall tunnel service");

    [CustomAction]
    public static ActionResult UninstallTunnelServiceForRemovedFeature(Session session) =>
        RunHost(session, TunnelFolder, TunnelExe, "--uninstall-service --keep-config --forget-version", false, "remove tunnel service for removed feature");

    [CustomAction]
    public static ActionResult RemoveTunnelEngineFiles(Session session) => RemoveEngineFolder(session, TunnelFolder);

    [CustomAction]
    public static ActionResult ClearTunnelEngineVersion(Session session) => ClearEngineVersion(session, "TunnelEngineVersion");

    [CustomAction]
    public static ActionResult StopRemoteHostBeforeInstall(Session session) =>
        RunHost(session, RemoteFolder, RemoteExe, "--uninstall-service --keep-config", false, "stop remote host");

    [CustomAction]
    public static ActionResult InstallRemoteService(Session session) =>
        RunHost(session, RemoteFolder, RemoteExe, "--install-service", true, "install remote service");

    [CustomAction]
    public static ActionResult UninstallRemoteServiceClean(Session session) =>
        RunHost(session, RemoteFolder, RemoteExe, "--uninstall-service", false, "uninstall remote service");

    [CustomAction]
    public static ActionResult UninstallRemoteServiceForRemovedFeature(Session session) =>
        RunHost(session, RemoteFolder, RemoteExe, "--uninstall-service --keep-config --forget-version", false, "remove remote service for removed feature");

    [CustomAction]
    public static ActionResult RemoveRemoteFiles(Session session) => RemoveEngineFolder(session, RemoteFolder);

    [CustomAction]
    public static ActionResult ClearRemoteEngineVersion(Session session) => ClearEngineVersion(session, "RemoteEngineVersion");

    [CustomAction]
    public static ActionResult StopUpdateServiceBeforeInstall(Session session) =>
        RunHost(session, UpdateFolder, UpdateExe, "--uninstall-service --keep-config", false, "stop update service");

    [CustomAction]
    public static ActionResult InstallUpdateService(Session session) =>
        RunHost(session, UpdateFolder, UpdateExe, "--install-service", true, "install update service");

    [CustomAction]
    public static ActionResult UninstallUpdateServiceClean(Session session) =>
        RunHost(session, UpdateFolder, UpdateExe, "--uninstall-service", false, "uninstall update service");

    [CustomAction]
    public static ActionResult RemoveUpdateFiles(Session session) => RemoveEngineFolder(session, UpdateFolder);

    [CustomAction]
    public static ActionResult ClearUpdateEngineVersion(Session session) => ClearEngineVersion(session, "UpdateEngineVersion");

    [CustomAction]
    public static ActionResult RelaunchBkCad(Session session)
    {
        try
        {
            string? installDir = LegacyCleanup.ResolveInstallDir(session);
            if (string.IsNullOrEmpty(installDir))
            {
                session.Log("relaunch: install folder unknown, skipping.");
                return ActionResult.Success;
            }
            string exe = Path.Combine(installDir!, UpdateFolder, UpdateExe);
            if (!File.Exists(exe))
            {
                session.Log("relaunch: update host not found at " + exe + ", skipping.");
                return ActionResult.Success;
            }
            RunProcess(session, exe, "--relaunch-app", RelaunchTimeoutMs, "relaunch");
        }
        catch (Exception ex)
        {
            session.Log("relaunch failed: " + ex.Message);
        }
        return ActionResult.Success;
    }

    private static ActionResult RunHost(Session session, string folder, string exeName, string arguments, bool checkExit, string label)
    {
        string installDir = ReadInstallDir(session, line => session.Log(label + ": " + line));
        if (installDir.Length == 0)
        {
            session.Log(label + ": install folder missing from custom action data, skipping.");
            return checkExit ? ActionResult.Failure : ActionResult.Success;
        }
        string exe = Path.Combine(installDir, folder, exeName);
        if (!File.Exists(exe))
        {
            session.Log(label + ": host executable not found at " + exe + ", skipping.");
            return checkExit ? ActionResult.Failure : ActionResult.Success;
        }
        int exitCode = RunProcess(session, exe, arguments, ServiceCommandTimeoutMs, label);
        if (exitCode == 0)
            return ActionResult.Success;
        if (checkExit)
        {
            session.Log(label + ": failed with exit code " + exitCode + ".");
            return ActionResult.Failure;
        }
        session.Log(label + ": ignored exit code " + exitCode + ".");
        return ActionResult.Success;
    }

    private static int RunProcess(Session session, string exe, string arguments, int timeoutMs, string label)
    {
        string? workingDir = Path.GetDirectoryName(exe);
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = arguments,
            WorkingDirectory = string.IsNullOrEmpty(workingDir) ? exe : workingDir,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        try
        {
            using Process? process = Process.Start(psi);
            if (process == null)
            {
                session.Log(label + ": could not start " + exe + " " + arguments + ".");
                return -1;
            }
            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(); } catch (Exception) { }
                session.Log(label + ": " + exe + " " + arguments + " timed out.");
                return -1;
            }
            session.Log(label + ": " + exe + " " + arguments + " exited with code " + process.ExitCode + ".");
            return process.ExitCode;
        }
        catch (Exception ex)
        {
            session.Log(label + ": running " + exe + " failed: " + ex.Message);
            return -1;
        }
    }

    private static string ReadInstallDir(Session session, Action<string> log)
    {
        try
        {
            if (session.CustomActionData.TryGetValue("InstallDir", out string? dir) && !string.IsNullOrWhiteSpace(dir))
                return dir!.Trim().TrimEnd('\\', '/');
        }
        catch (Exception ex)
        {
            log("could not read custom action data: " + ex.Message);
        }
        return "";
    }

    private static ActionResult RemoveEngineFolder(Session session, string folder)
    {
        string installDir = ReadInstallDir(session, line => session.Log("remove engine files: " + line));
        if (installDir.Length == 0)
        {
            session.Log("remove engine files: install folder missing from custom action data, skipping " + folder + ".");
            return ActionResult.Success;
        }
        string target = Path.Combine(installDir, folder);
        try
        {
            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
                session.Log("remove engine files: removed " + target);
            }
        }
        catch (Exception ex)
        {
            session.Log("remove engine files: could not remove " + target + ": " + ex.Message);
        }
        return ActionResult.Success;
    }

    private static ActionResult ClearEngineVersion(Session session, string valueName)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = baseKey.OpenSubKey(@"Software\BkCad", writable: true);
            if (key != null && key.GetValue(valueName) != null)
            {
                key.DeleteValue(valueName, false);
                session.Log("clear engine version: removed HKLM\\Software\\BkCad\\" + valueName);
            }
        }
        catch (Exception ex)
        {
            session.Log("clear engine version: could not remove " + valueName + ": " + ex.Message);
        }
        return ActionResult.Success;
    }

    private static string? DetectFromServices()
    {
        foreach (var (serviceName, folder, exeName) in new[]
        {
            ("BKUpdateService", UpdateFolder, UpdateExe),
            ("BKTunnelManager", TunnelFolder, TunnelExe),
            ("BKRemoteHost", RemoteFolder, RemoteExe),
        })
        {
            string? exe = TryGetServiceExecutable(serviceName);
            if (exe == null)
                continue;
            string engineDir = Path.GetDirectoryName(exe) ?? "";
            string installDir = Path.GetDirectoryName(engineDir) ?? "";
            if (!string.Equals(Path.GetFileName(exe), exeName, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileName(engineDir), folder, StringComparison.OrdinalIgnoreCase))
                continue;
            if (installDir.Length == 0 || !Directory.Exists(installDir))
                continue;
            return installDir.TrimEnd('\\', '/');
        }
        return null;
    }

    private static string? TryGetServiceExecutable(string serviceName)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = baseKey.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + serviceName);
            string? imagePath = key?.GetValue("ImagePath") as string;
            if (string.IsNullOrWhiteSpace(imagePath))
                return null;
            string text = imagePath!.Trim();
            if (text.StartsWith("\"", StringComparison.Ordinal))
            {
                int end = text.IndexOf('"', 1);
                return end > 1 ? text.Substring(1, end - 1) : null;
            }
            int exeIndex = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exeIndex >= 0 ? text.Substring(0, exeIndex + 4) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
