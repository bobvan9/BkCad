// Per-user Windows startup entry (HKCU Run). The value points at the running
// executable so an installed copy registers its own path; StartupApproved is
// cleared on enable so a previously disabled entry (Task Manager / Settings)
// starts again.

using System.Security;
using Microsoft.Win32;

namespace BkCad.App.Chrome;

internal sealed class AutoStartRegistration
{
    public const string DefaultRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string DefaultApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    public const string DefaultValueName = "BkCad";

    private readonly string _runKey;
    private readonly string _approvedKey;
    private readonly string _valueName;
    private readonly string _executable;
    private readonly string _command;

    public AutoStartRegistration(string? command = null, string runKey = DefaultRunKey, string approvedKey = DefaultApprovedKey, string valueName = DefaultValueName)
    {
        var defaultExecutable = Environment.ProcessPath ?? "";
        _runKey = runKey;
        _approvedKey = approvedKey;
        _valueName = valueName;
        _command = command ?? (defaultExecutable.Length > 0 ? "\"" + defaultExecutable + "\"" : "");
        _executable = _command.Length > 0 ? ExecutableOf(_command) : defaultExecutable;
    }

    public string Command => _command;

    public bool IsEnabled()
    {
        if (_command.Length == 0) return false;
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(_runKey, writable: false);
            if (run?.GetValue(_valueName) is not string value) return false;
            if (!string.Equals(ExecutableOf(value), _executable, StringComparison.OrdinalIgnoreCase)) return false;
            using var approved = Registry.CurrentUser.OpenSubKey(_approvedKey, writable: false);
            if (approved?.GetValue(_valueName) is byte[] data && data.Length > 0 && (data[0] & 1) != 0) return false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            AppLog.Warn("Auto-start: the Windows startup entry could not be read.", ex);
            return false;
        }
    }

    public bool SetEnabled(bool enabled)
    {
        if (enabled && _command.Length == 0) return false;
        try
        {
            if (enabled)
            {
                using var run = Registry.CurrentUser.CreateSubKey(_runKey);
                if (run == null) return false;
                run.SetValue(_valueName, _command, RegistryValueKind.String);
                using var approved = Registry.CurrentUser.OpenSubKey(_approvedKey, writable: true);
                approved?.DeleteValue(_valueName, throwOnMissingValue: false);
                return true;
            }
            using (var run = Registry.CurrentUser.OpenSubKey(_runKey, writable: true))
                run?.DeleteValue(_valueName, throwOnMissingValue: false);
            using (var approved = Registry.CurrentUser.OpenSubKey(_approvedKey, writable: true))
                approved?.DeleteValue(_valueName, throwOnMissingValue: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            AppLog.Warn("Auto-start: the Windows startup entry could not be updated.", ex);
            return false;
        }
    }

    private static string ExecutableOf(string command)
    {
        var text = command.Trim();
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end] : text.Trim('"');
        }
        var exeEnd = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exeEnd >= 0 ? text[..(exeEnd + 4)] : text;
    }
}

internal static class AutoStart
{
    public static bool IsEnabled() => new AutoStartRegistration().IsEnabled();

    public static bool SetEnabled(bool enabled) => new AutoStartRegistration().SetEnabled(enabled);
}
