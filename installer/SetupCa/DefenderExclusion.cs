using System;
using System.Diagnostics;
using System.IO;
using WixToolset.Dtf.WindowsInstaller;

namespace BkCad.SetupCa;

// Adds the install folder to Microsoft Defender's exclusions during install and removes it on
// full uninstall, so the first 3D open after a fresh install or update does not pay for
// real-time scanning of the OpenCascade native libraries. Only Defender can be configured this
// way; when a third-party antivirus is active or a policy/tamper protection blocks local
// exclusions, the failure is logged and ignored so the installation itself never fails.
public static class DefenderExclusion
{
    private const int TimeoutMs = 15000;

    [CustomAction]
    public static ActionResult AddDefenderExclusion(Session session)
    {
        Action<string> log = line => session.Log(line);
        try
        {
            string? dir = LegacyCleanup.ResolveInstallDir(session);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                log("defender exclusion: install folder not found, skipping.");
                return ActionResult.Success;
            }
            Run("Add-MpPreference", dir!, log);
        }
        catch (Exception ex)
        {
            log("defender exclusion: add step failed: " + ex.Message);
        }
        return ActionResult.Success;
    }

    [CustomAction]
    public static ActionResult RemoveDefenderExclusion(Session session)
    {
        Action<string> log = line => session.Log(line);
        try
        {
            string? dir = LegacyCleanup.ResolveInstallDir(session);
            if (string.IsNullOrEmpty(dir))
            {
                log("defender exclusion: install folder unknown, skipping removal.");
                return ActionResult.Success;
            }
            Run("Remove-MpPreference", dir!, log);
        }
        catch (Exception ex)
        {
            log("defender exclusion: remove step failed: " + ex.Message);
        }
        return ActionResult.Success;
    }

    internal static string PowerShellPath()
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrEmpty(root))
            root = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        return Path.Combine(root, @"System32\WindowsPowerShell\v1.0\powershell.exe");
    }

    internal static string ScriptFor(string cmdlet, string folder)
    {
        string quoted = "'" + folder.Replace("'", "''") + "'";
        return "try { " + cmdlet + " -ExclusionPath " + quoted + " -ErrorAction Stop } catch { Write-Output ($_.Exception.Message); exit 1 }";
    }

    internal static void Run(string cmdlet, string folder, Action<string> log)
    {
        string exe = PowerShellPath();
        if (!File.Exists(exe))
        {
            log("defender exclusion: PowerShell not found (" + exe + "), skipping.");
            return;
        }
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = "-NoProfile -NonInteractive -WindowStyle Hidden -Command \"" + ScriptFor(cmdlet, folder) + "\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using Process? process = Process.Start(psi);
        if (process == null)
        {
            log("defender exclusion: could not start PowerShell, skipping.");
            return;
        }
        if (!process.WaitForExit(TimeoutMs))
        {
            try { process.Kill(); }
            catch (Exception) { }
            log("defender exclusion: " + cmdlet + " timed out, skipping.");
            return;
        }
        string output = process.StandardOutput.ReadToEnd().Trim();
        string error = process.StandardError.ReadToEnd().Trim();
        if (process.ExitCode == 0)
        {
            log("defender exclusion: " + cmdlet + " succeeded for " + folder);
            return;
        }
        string detail = output.Length > 0 ? output : error;
        log("defender exclusion: " + cmdlet + " skipped for " + folder + " (exit " + process.ExitCode + ")" + (detail.Length > 0 ? ": " + detail : ""));
    }
}
