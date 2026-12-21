// Launches the BkRemote (RustDesk-based) viewer for remote sessions opened from
// the REMOTE workspace. Each connection is a standalone BkRemote/RustDesk
// session window (with its own toolbar and fullscreen support); BkCad does not
// embed or reparent it, and several remote PCs can stay connected at once
// because every --connect opens another session window in the viewer.

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using BkCad.App.Translate;
using BkCad.Editor;
using BkCad.Remote;

namespace BkCad.App.Remote;

internal sealed record RemoteConnectRequest(
    string RustDeskId, string? Password, bool RequestApproval, string Server, string ServerKey, string? ViewerExe = null);

internal sealed record RemoteConnectResult(bool Ok, string Error = "", int ViewerPid = 0, bool ReusedViewer = false);

internal sealed class RemoteSessionHost
{
    private const string ViewerTitle = "BkRemote";
    private const string ViewerMainClass = "FLUTTER_RUNNER_WIN32_WINDOW";
    private const string SessionClass = "RustdeskMultiWindow";
    private const string ViewerProcessName = "BkRemote";

    private static readonly TimeSpan ViewerStartTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan SessionTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    public static bool IsRustDeskId(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length is < 6 or > 15) return false;
        foreach (char ch in value)
            if (ch is < '0' or > '9') return false;
        return true;
    }

    public static IReadOnlyList<string> BuildConnectArguments(string rustDeskId, string? password, bool requestApproval)
    {
        var args = new List<string> { "--connect", rustDeskId };
        if (!string.IsNullOrEmpty(password))
        {
            args.Add("--password");
            args.Add(password);
        }
        else if (requestApproval)
        {
            args.Add("--request-approval");
        }
        return args;
    }

    public async Task<RemoteConnectResult> ConnectAsync(RemoteConnectRequest request, CancellationToken ct = default)
    {
        if (!IsRustDeskId(request.RustDeskId))
            return new RemoteConnectResult(false, Loc.T("The remote host id is invalid."));

        string exe = RemoteComponent.ViewerExe(request.ViewerExe);
        if (exe.Length == 0)
            return new RemoteConnectResult(false,
                Loc.T("The BkRemote program is not installed. Reinstall the BkCad remote component."));

        if (!RemoteSecrets.IsValidServer(request.Server) || !RemoteSecrets.IsValidKey(request.ServerKey))
            return new RemoteConnectResult(false, Loc.T("The ERP server did not return remote server settings."));
        string server = request.Server.Trim();
        string key = request.ServerKey.Trim();
        try
        {
            BkRemoteConfig.ApplyViewerConfig(RemotePaths.UserConfigDir(), server, null, key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Warn("Remote: could not write the BkRemote viewer configuration.", ex);
        }

        int existing = FindViewerProcessId();
        bool reused = existing > 0;
        var before = SnapshotSessionWindows(existing);
        var startInfo = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
            UseShellExecute = false,
        };
        foreach (string arg in BuildConnectArguments(request.RustDeskId, request.Password, request.RequestApproval))
            startInfo.ArgumentList.Add(arg);

        Process? started;
        try
        {
            started = Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return new RemoteConnectResult(false, Loc.F("The BkRemote viewer could not be started: {0}", ex.Message));
        }
        if (started == null)
            return new RemoteConnectResult(false, Loc.T("The BkRemote viewer did not start."));

        try
        {
            int viewerPid;
            if (reused)
            {
                viewerPid = existing;
            }
            else
            {
                viewerPid = await WaitForViewerPidAsync(started, ct).ConfigureAwait(true);
                if (viewerPid == 0)
                    return new RemoteConnectResult(false, Loc.T("The BkRemote viewer did not start."));
            }

            IntPtr session = await WaitForNewSessionWindowAsync(viewerPid, before, ct).ConfigureAwait(true);
            if (session == IntPtr.Zero)
            {
                if (!reused) StopStartedViewer(started);
                return new RemoteConnectResult(false,
                    Loc.T("The remote desktop window did not appear. Check the network and try again."));
            }

            Native.ShowWindow(session, Native.SW_SHOW);
            WindowFocus.Force(session);
            return new RemoteConnectResult(true, "", viewerPid, reused);
        }
        finally
        {
            started.Dispose();
        }
    }

    private async Task<int> WaitForViewerPidAsync(Process started, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            while (watch.Elapsed < ViewerStartTimeout)
            {
                int pid = FindViewerProcessId();
                if (pid > 0) return pid;
                if (started.HasExited)
                {
                    // A second --connect exits right away after handing the URI
                    // to a running viewer; give that viewer a moment to appear.
                    if (started.ExitCode == 0)
                    {
                        int forwarded = await WaitForViewerProcessAppearAsync(TimeSpan.FromSeconds(2), ct)
                            .ConfigureAwait(true);
                        if (forwarded > 0) return forwarded;
                    }
                    return 0;
                }
                await Task.Delay(PollInterval, ct).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        if (!started.HasExited && IsViewerProcessName(started.Id)) return started.Id;
        return FindViewerProcessId();
    }

    private static async Task<int> WaitForViewerProcessAppearAsync(TimeSpan timeout, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            int pid = FindViewerProcessId();
            if (pid > 0) return pid;
            await Task.Delay(PollInterval, ct).ConfigureAwait(true);
        }
        return 0;
    }

    private static async Task<IntPtr> WaitForNewSessionWindowAsync(int viewerPid, IReadOnlySet<IntPtr> before,
        CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            while (watch.Elapsed < SessionTimeout)
            {
                IntPtr hwnd = FindNewSessionWindow(viewerPid, before);
                if (hwnd != IntPtr.Zero) return hwnd;
                if (FindViewerProcessId() == 0) return IntPtr.Zero;
                await Task.Delay(PollInterval, ct).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            return IntPtr.Zero;
        }
        return FindNewSessionWindow(viewerPid, before);
    }

    private static void StopStartedViewer(Process started)
    {
        try
        {
            if (started.HasExited || !IsViewerProcessName(started.Id)) return;
            started.Kill(entireProcessTree: true);
            started.WaitForExit(2000);
            AppLog.Info($"Remote: stopped BkRemote viewer process {started.Id}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Already gone.
        }
    }

    internal static int FindViewerProcessId()
    {
        int found = 0;
        Native.EnumWindows((hwnd, _) =>
        {
            if (Native.ReadClassName(hwnd) != ViewerMainClass) return true;
            if (Native.ReadWindowText(hwnd) != ViewerTitle) return true;
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || !IsViewerProcessName((int)pid)) return true;
            found = (int)pid;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private static HashSet<IntPtr> SnapshotSessionWindows(int viewerPid)
    {
        var windows = new HashSet<IntPtr>();
        Native.EnumWindows((hwnd, _) =>
        {
            if (Native.ReadClassName(hwnd) != SessionClass) return true;
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (viewerPid > 0 ? pid == (uint)viewerPid : IsViewerProcessName((int)pid)) windows.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    internal static IntPtr FindNewSessionWindow(int viewerPid, IReadOnlySet<IntPtr> before)
    {
        var current = new List<IntPtr>();
        Native.EnumWindows((hwnd, _) =>
        {
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != (uint)viewerPid) return true;
            if (Native.ReadClassName(hwnd) != SessionClass) return true;
            current.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return PickNewSessionWindow(before, current);
    }

    internal static IntPtr PickNewSessionWindow(IEnumerable<IntPtr> before, IEnumerable<IntPtr> current)
    {
        var known = new HashSet<IntPtr>(before);
        foreach (IntPtr hwnd in current)
            if (hwnd != IntPtr.Zero && !known.Contains(hwnd)) return hwnd;
        return IntPtr.Zero;
    }

    internal static bool IsViewerProcessName(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            return string.Equals(process.ProcessName, ViewerProcessName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    internal static class Native
    {
        public const int SW_SHOW = 5;

        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
        private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextW")]
        private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hwnd, int cmd);

        public static string ReadClassName(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            int n = GetClassName(hwnd, sb, sb.Capacity);
            return n > 0 ? sb.ToString(0, n) : "";
        }

        public static string ReadWindowText(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            int n = GetWindowText(hwnd, sb, sb.Capacity);
            return n > 0 ? sb.ToString(0, n) : "";
        }
    }
}
