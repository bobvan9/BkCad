using System.Runtime.InteropServices;

namespace BkCad.App.Translate;

/// <summary>
/// Brings a hotkey/tray-invoked window to the foreground even when our process
/// is in the background (Windows' foreground lock otherwise ignores activation).
/// </summary>
internal static class WindowFocus
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint attach, uint attachTo, bool attachFlag);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    public static void Force(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        var foreground = GetForegroundWindow();
        var targetThread = foreground == IntPtr.Zero ? 0u : GetWindowThreadProcessId(foreground, out _);
        var current = GetCurrentThreadId();
        var attached = targetThread != 0 && targetThread != current && AttachThreadInput(current, targetThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(current, targetThread, false);
        }
    }
}
