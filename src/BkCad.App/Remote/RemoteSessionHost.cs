// Drives the BkRemote (RustDesk-based) viewer for remote sessions embedded in
// the REMOTE workspace. A session is started with `--connect <id>` (plus the
// host's permanent password for own hosts, or `--request-approval` so the far
// side has to accept), then the viewer's top-level session window
// (class RustdeskMultiWindow) is reparented into a native container owned by
// the WPF host so the desktop appears inside the BkCad workspace.

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using BkCad.Editor;
using BkCad.Remote;
using WpfSize = System.Windows.Size;
using WpfRect = System.Windows.Rect;
using Native = BkCad.App.Remote.RemoteSessionHost.Native;

namespace BkCad.App.Remote;

internal sealed record RemoteConnectRequest(
    string RustDeskId, string? Password, bool RequestApproval, string Server, string ServerKey, string? ViewerExe = null);

internal sealed record RemoteConnectResult(bool Ok, string Error = "", int ViewerPid = 0, bool ReusedViewer = false);

internal sealed class RemoteSessionHost : IDisposable
{
    private const string ViewerTitle = "BkRemote";
    private const string ViewerMainClass = "FLUTTER_RUNNER_WIN32_WINDOW";
    private const string SessionClass = "RustdeskMultiWindow";
    private const string ViewerProcessName = "BkRemote";

    private static readonly TimeSpan ViewerStartTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan SessionTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    private IntPtr _container;
    private IntPtr _session;
    private int _viewerPid;
    private readonly List<Process> _launched = new();
    private bool _disposed;

    public bool IsAttached => _session != IntPtr.Zero && _container != IntPtr.Zero && Native.IsWindow(_session);

    public IntPtr SessionWindow => _session;

    public int ViewerPid => Volatile.Read(ref _viewerPid);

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

    /// <summary>Called by the WPF host when its container window is created or re-created.</summary>
    public void AttachContainer(IntPtr container)
    {
        _container = container;
        if (_session != IntPtr.Zero && Native.IsWindow(_session)) EmbedLocked();
    }

    public void DetachContainer(IntPtr container)
    {
        if (_container == container) _container = IntPtr.Zero;
    }

    public async Task<RemoteConnectResult> ConnectAsync(RemoteConnectRequest request, CancellationToken ct = default)
    {
        if (_disposed)
            return new RemoteConnectResult(false, Loc.T("The remote session has been closed."));
        if (!IsRustDeskId(request.RustDeskId))
            return new RemoteConnectResult(false, Loc.T("The remote host id is invalid."));

        string exe = RemoteComponent.ViewerExe(request.ViewerExe);
        if (exe.Length == 0)
            return new RemoteConnectResult(false,
                Loc.T("The BkRemote program is not installed. Reinstall the BkCad remote component."));

        string server = RemoteSecrets.IsValidServer(request.Server) ? request.Server.Trim() : RemoteDefaults.ServerHost;
        string key = RemoteSecrets.IsValidKey(request.ServerKey) ? request.ServerKey.Trim() : RemoteDefaults.ServerKey;
        try
        {
            BkRemoteConfig.ApplyViewerConfig(RemotePaths.UserConfigDir(), server, null, key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Warn("Remote: could not write the BkRemote viewer configuration.", ex);
        }

        Disconnect();

        int existing = FindViewerProcessId();
        bool reused = existing > 0;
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
        lock (_launched) _launched.Add(started);

        int pid;
        if (reused)
        {
            pid = existing;
        }
        else
        {
            pid = await WaitForViewerPidAsync(started, ct).ConfigureAwait(true);
            if (pid == 0)
                return new RemoteConnectResult(false, Loc.T("The BkRemote viewer did not start."));
        }

        IntPtr session = await WaitForSessionWindowAsync(pid, ct).ConfigureAwait(true);
        if (session == IntPtr.Zero)
        {
            KillViewer();
            return new RemoteConnectResult(false,
                Loc.T("The remote desktop window did not appear. Check the network and try again."));
        }

        Volatile.Write(ref _viewerPid, pid);
        _session = session;
        if (_container != IntPtr.Zero) EmbedLocked();
        return new RemoteConnectResult(true, "", pid, reused);
    }

    public void ResizeEmbedded()
    {
        if (_session == IntPtr.Zero || _container == IntPtr.Zero || !Native.IsWindow(_session)) return;
        if (!Native.GetClientRect(_container, out Native.RECT rect)) return;
        int w = Math.Max(1, rect.Right - rect.Left);
        int h = Math.Max(1, rect.Bottom - rect.Top);
        Native.SetWindowPos(_session, IntPtr.Zero, 0, 0, w, h,
            Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    public void FocusSession()
    {
        if (_session != IntPtr.Zero && Native.IsWindow(_session)) Native.SetFocus(_session);
    }

    /// <summary>Closes the embedded session and stops the viewer process.</summary>
    public void Disconnect()
    {
        IntPtr session = _session;
        _session = IntPtr.Zero;
        if (session != IntPtr.Zero && Native.IsWindow(session)) Native.ShowWindow(session, Native.SW_HIDE);
        KillViewer();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Disconnect();
    }

    private void EmbedLocked()
    {
        Native.SetParent(_session, _container);

        long style = Native.GetWindowLongPtr(_session, Native.GWL_STYLE).ToInt64();
        style &= ~(Native.WS_POPUP | Native.WS_CAPTION | Native.WS_THICKFRAME | Native.WS_MINIMIZEBOX |
            Native.WS_MAXIMIZEBOX | Native.WS_SYSMENU);
        style |= Native.WS_CHILD | Native.WS_VISIBLE | Native.WS_CLIPSIBLINGS | Native.WS_CLIPCHILDREN;
        Native.SetWindowLongPtr(_session, Native.GWL_STYLE, new IntPtr(style));

        long exStyle = Native.GetWindowLongPtr(_session, Native.GWL_EXSTYLE).ToInt64();
        exStyle &= ~Native.WS_EX_WINDOWEDGE;
        Native.SetWindowLongPtr(_session, Native.GWL_EXSTYLE, new IntPtr(exStyle));

        Native.GetClientRect(_container, out Native.RECT rect);
        int w = Math.Max(1, rect.Right - rect.Left);
        int h = Math.Max(1, rect.Bottom - rect.Top);
        Native.SetWindowPos(_session, IntPtr.Zero, 0, 0, w, h,
            Native.SWP_FRAMECHANGED | Native.SWP_SHOWWINDOW | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        Native.ShowWindow(_session, Native.SW_SHOW);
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

    private static async Task<IntPtr> WaitForSessionWindowAsync(int viewerPid, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            while (watch.Elapsed < SessionTimeout)
            {
                IntPtr hwnd = FindSessionWindow(viewerPid);
                if (hwnd != IntPtr.Zero) return hwnd;
                if (FindViewerProcessId() == 0) return IntPtr.Zero;
                await Task.Delay(PollInterval, ct).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            return IntPtr.Zero;
        }
        return FindSessionWindow(viewerPid);
    }

    private void KillViewer()
    {
        Process[] launched;
        lock (_launched)
        {
            launched = _launched.ToArray();
            _launched.Clear();
        }
        int pid = Interlocked.Exchange(ref _viewerPid, 0);
        if (pid > 0 && IsViewerProcessName(pid)) KillPid(pid);
        foreach (var process in launched)
        {
            try
            {
                if (!process.HasExited && IsViewerProcessName(process.Id))
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(2000);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // Already gone.
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    private static void KillPid(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited) return;
            process.Kill(entireProcessTree: true);
            process.WaitForExit(2000);
            AppLog.Info($"Remote: stopped BkRemote viewer process {pid}");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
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

    internal static IntPtr FindSessionWindow(int viewerPid)
    {
        IntPtr found = IntPtr.Zero;
        Native.EnumWindows((hwnd, _) =>
        {
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != (uint)viewerPid) return true;
            if (Native.ReadClassName(hwnd) != SessionClass) return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        return found;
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
        public const int GWL_STYLE = -16;
        public const int GWL_EXSTYLE = -20;
        public const long WS_POPUP = 0x80000000L;
        public const int WS_CAPTION = 0x00C00000;
        public const int WS_THICKFRAME = 0x00040000;
        public const int WS_MINIMIZEBOX = 0x00020000;
        public const int WS_MAXIMIZEBOX = 0x00010000;
        public const int WS_SYSMENU = 0x00080000;
        public const int WS_CHILD = 0x40000000;
        public const int WS_VISIBLE = 0x10000000;
        public const int WS_CLIPSIBLINGS = 0x04000000;
        public const int WS_CLIPCHILDREN = 0x02000000;
        public const long WS_EX_WINDOWEDGE = 0x00000080L;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_FRAMECHANGED = 0x0020;
        public const uint SWP_SHOWWINDOW = 0x0040;
        public const int SW_HIDE = 0;
        public const int SW_SHOW = 5;
        public const int WM_SIZE = 0x0005;
        public const int WM_SETFOCUS = 0x0007;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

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
        public static extern IntPtr SetParent(IntPtr child, IntPtr parent);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        public static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        public static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hwnd, int cmd);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern bool GetClientRect(IntPtr hwnd, out RECT rect);

        [DllImport("user32.dll")]
        public static extern IntPtr SetFocus(IntPtr hwnd);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandle(string? moduleName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateWindowExW")]
        public static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyWindow(IntPtr hwnd);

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

/// <summary>Native container window hosted by WPF; the BkRemote session window becomes its child.</summary>
internal sealed class RemoteHwndHost : System.Windows.Interop.HwndHost
{
    private IntPtr _hwnd;

    public RemoteSessionHost? Session { get; set; }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        _hwnd = Native.CreateWindowEx(0, "static", "",
            Native.WS_CHILD | Native.WS_VISIBLE | Native.WS_CLIPCHILDREN | Native.WS_CLIPSIBLINGS,
            0, 0, 1, 1, hwndParent.Handle, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);
        Session?.AttachContainer(_hwnd);
        return new HandleRef(this, _hwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        Session?.DetachContainer(hwnd.Handle);
        if (_hwnd != IntPtr.Zero)
        {
            Native.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }

    protected override IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (hwnd == _hwnd && _hwnd != IntPtr.Zero)
        {
            if (msg == Native.WM_SIZE)
            {
                Session?.ResizeEmbedded();
                handled = true;
                return IntPtr.Zero;
            }
            if (msg == Native.WM_SETFOCUS) Session?.FocusSession();
        }
        return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
    }
}

/// <summary>Layout-managed shim control that docks the native remote desktop host.</summary>
internal sealed class RemoteViewHost : Control
{
    private readonly RemoteHwndHost _host = new();

    public RemoteViewHost()
    {
        Focusable = true;
        Children.Add(_host);
    }

    public RemoteHwndHost NativeHost => _host;

    public new bool Focus() => _host.Focus();

    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        _host.Measure(availableSize);
        var w = _wSet ? _w : double.IsInfinity(availableSize.Width) ? _host.DesiredSize.Width : availableSize.Width;
        var h = _hSet ? _h : double.IsInfinity(availableSize.Height) ? _host.DesiredSize.Height : availableSize.Height;
        return ClampDesired(w, h);
    }

    protected override WpfSize ArrangeOverride(WpfSize finalSize)
    {
        _host.Arrange(new WpfRect(0, 0, finalSize.Width, finalSize.Height));
        return finalSize;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _host.Dispose();
        base.Dispose(disposing);
    }
}
