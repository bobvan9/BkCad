// Best-effort identification of the application that owns a global shortcut.
// Windows exposes no user-mode API for reading the RegisterHotKey owner table,
// so when the user presses the conflicting shortcut we watch for the window
// that appears or comes to the foreground and resolve its process.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using BkCad.Editor;

namespace BkCad.App.Translate;

internal sealed record HotkeyOwnerInfo(string DisplayName, string ProcessName, int ProcessId)
{
    public string Label => HotkeyOwnerDetector.FormatOwnerLabel(DisplayName, ProcessName);
}

internal sealed class HotkeyOwnerDetector : IDisposable
{
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint EVENT_OBJECT_SHOW = 0x8002;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    private const uint GA_ROOT = 2;
    private const int DWMWA_CLOAKED = 14;

    private static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "TextInputHost", "ctfmon", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp",
        "Widgets", "LockApp", "ApplicationFrameHost", "RuntimeBroker", "dwm", "csrss", "winlogon", "LogonUI",
        "taskhostw", "sihost", "fontdrvhost", "WUDFHost", "SecurityHealthSystray",
    };

    private static readonly HashSet<string> IgnoredWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "tooltips_class32", "SysShadow", "#32768", "IME", "MSCTFIME UI", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Progman", "WorkerW", "Windows.UI.Core.CoreWindow", "ForegroundStaging", "EdgeUiInputTopWndClass",
        "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland", "XamlExplorerHostIslandWindow",
        "MultitaskingViewFrame", "TaskSwitcherWnd",
    };

    private delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint thread, uint time);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    private readonly Action<HotkeyOwnerInfo?> _completed;
    private readonly WinEventDelegate _callback;
    private readonly DispatcherTimer _timer;
    private readonly int _ownProcessId = Environment.ProcessId;
    private IntPtr _foregroundHook;
    private IntPtr _showHook;
    private bool _done;

    public HotkeyOwnerDetector(TimeSpan timeout, Action<HotkeyOwnerInfo?> completed)
    {
        _completed = completed;
        _callback = OnWinEvent;
        _timer = new DispatcherTimer { Interval = timeout };
        _timer.Tick += (_, _) => Finish(null);
    }

    public bool IsDone => _done;

    public void Start()
    {
        if (_done) return;
        _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _callback,
            0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        _showHook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _callback,
            0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        if (_foregroundHook == IntPtr.Zero && _showHook == IntPtr.Zero)
        {
            Finish(null);
            return;
        }
        _timer.Start();
    }

    public void Cancel()
    {
        if (_done) return;
        _done = true;
        Stop();
    }

    public void Dispose() => Cancel();

    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (_done) return;
        try
        {
            var owner = DescribeWindow(hwnd, eventType, idObject, idChild, _ownProcessId);
            if (owner != null) Finish(owner);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Hotkey owner detection event failed.", ex);
        }
    }

    private void Finish(HotkeyOwnerInfo? owner)
    {
        if (_done) return;
        _done = true;
        Stop();
        try
        {
            _completed(owner);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Hotkey owner detection callback failed.", ex);
        }
    }

    private void Stop()
    {
        _timer.Stop();
        if (_foregroundHook != IntPtr.Zero)
        {
            UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }
        if (_showHook != IntPtr.Zero)
        {
            UnhookWinEvent(_showHook);
            _showHook = IntPtr.Zero;
        }
    }

    internal static HotkeyOwnerInfo? DescribeWindow(IntPtr hwnd, uint eventType, int idObject, int idChild, int ownProcessId)
    {
        if (hwnd == IntPtr.Zero) return null;
        if (eventType == EVENT_OBJECT_SHOW && (idObject != 0 || idChild != 0)) return null;
        if (GetAncestor(hwnd, GA_ROOT) != hwnd) return null;
        if (!IsWindowVisible(hwnd)) return null;
        if (!GetWindowRect(hwnd, out var rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top) return null;
        if (IsCloaked(hwnd)) return null;
        var className = ClassName(hwnd);
        if (IsIgnoredWindowClass(className)) return null;
        GetWindowThreadProcessId(hwnd, out var pid);
        return DescribeProcess((int)pid, ownProcessId);
    }

    internal static bool IsIgnoredWindowClass(string? className) =>
        !string.IsNullOrEmpty(className) && IgnoredWindowClasses.Contains(className.Trim());

    internal static bool IsCandidateProcess(string? processName) =>
        !string.IsNullOrWhiteSpace(processName) && !IgnoredProcesses.Contains(processName.Trim());

    internal static HotkeyOwnerInfo? DescribeProcess(int pid, int ownProcessId)
    {
        if (pid <= 0 || pid == ownProcessId) return null;
        try
        {
            using var process = Process.GetProcessById(pid);
            var processName = process.ProcessName;
            if (!IsCandidateProcess(processName)) return null;
            string? description = null;
            string? product = null;
            try
            {
                var path = process.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(path))
                {
                    var version = FileVersionInfo.GetVersionInfo(path);
                    description = version.FileDescription;
                    product = version.ProductName;
                }
            }
            catch (Exception)
            {
                // Protected or exiting processes may refuse MainModule; the process name still helps.
            }
            return new HotkeyOwnerInfo(ChooseAppName(description, product, processName), processName, pid);
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static string ChooseAppName(string? description, string? product, string? processName)
    {
        foreach (var candidate in new[] { description, product })
        {
            var trimmed = candidate?.Trim();
            if (!string.IsNullOrEmpty(trimmed)) return trimmed;
        }
        return processName?.Trim() ?? "";
    }

    internal static string FormatOwnerLabel(string? displayName, string? processName)
    {
        var name = displayName?.Trim() ?? "";
        var process = processName?.Trim() ?? "";
        if (process.Length > 0 && !process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            process += ".exe";
        if (process.Length == 0) return name.Length > 0 ? name : Loc.T("Unknown application");
        if (name.Length == 0) return process;
        var baseName = Path.GetFileNameWithoutExtension(process);
        if (string.Equals(name, process, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, baseName, StringComparison.OrdinalIgnoreCase))
            return process;
        return $"{name} ({process})";
    }

    private static bool IsCloaked(IntPtr hwnd)
    {
        try
        {
            return DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string ClassName(IntPtr hwnd)
    {
        var buffer = new StringBuilder(256);
        var length = GetClassName(hwnd, buffer, buffer.Capacity);
        return length > 0 ? buffer.ToString(0, length) : "";
    }
}
