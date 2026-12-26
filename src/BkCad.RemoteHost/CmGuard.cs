using System.Runtime.InteropServices;
using System.Text;

namespace BkCad.RemoteHost;

internal static class CmGuard
{
    private const string CmWindowClass = "FLUTTER_RUNNER_WIN32_WINDOW";
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint STILL_ACTIVE = 259;
    private const int ERROR_ACCESS_DENIED = 5;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const long WS_EX_LAYERED = 0x00080000L;
    private const uint LWA_ALPHA = 0x00000002;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;
    private const int SW_RESTORE = 9;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const int ProcessCommandLineInformation = 60;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const int COINIT_APARTMENTTHREADED = 0x2;
    private static readonly TimeSpan PendingLifetime = TimeSpan.FromSeconds(200);
    private static readonly TimeSpan HiddenGrace = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan AmbiguousGrace = TimeSpan.FromMilliseconds(500);
    private static readonly int PollIntervalMs = 50;

    public static int Run(string[] args)
    {
        int watchPid = 0;
        string? logDir = null;
        string? cmExe = null;
        for (int i = 1; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--watch-pid", StringComparison.OrdinalIgnoreCase)
                && i + 1 < args.Length && int.TryParse(args[++i], out int pid))
            {
                watchPid = pid;
            }
            else if (string.Equals(args[i], "--log-dir", StringComparison.OrdinalIgnoreCase)
                && i + 1 < args.Length)
            {
                logDir = args[++i];
            }
            else if (string.Equals(args[i], "--cm-exe", StringComparison.OrdinalIgnoreCase)
                && i + 1 < args.Length)
            {
                cmExe = args[++i];
            }
        }
        if (string.IsNullOrWhiteSpace(cmExe)) return 1;
        if (string.IsNullOrWhiteSpace(logDir))
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(appData)) return 1;
            logDir = Path.Combine(appData, "BkRemote", "log", "cm");
        }
        var guard = new WindowGuard(logDir!, cmExe!, watchPid);
        guard.Run();
        return 0;
    }

    private sealed class WindowGuard
    {
        private readonly string _logDir;
        private readonly string _cmExePath;
        private readonly int _watchPid;
        private readonly CmApprovalLogState _state = new();
        private readonly Dictionary<IntPtr, WindowTrack> _tracked = new();
        private CmLogTailer? _tailer;
        private ITaskbarList? _taskbar;
        private bool _comInitialized;
        private DateTime? _hiddenSince;
        private bool _hadPending;
        private string _pendingTitle = "";
        private DateTime? _ambiguousSince;

        public WindowGuard(string logDir, string cmExePath, int watchPid)
        {
            _logDir = logDir;
            _cmExePath = cmExePath;
            _watchPid = watchPid;
        }

        public void Run()
        {
            _tailer = new CmLogTailer(_logDir, _state);
            try
            {
                InitializeCom();
                while (true)
                {
                    if (!IsWatchedProcessAlive(_watchPid)) break;
                    try
                    {
                        DateTime now = DateTime.UtcNow;
                        _tailer.Poll(now);
                        _state.RemoveExpired(now, PendingLifetime);
                        ProcessWindows(now);
                    }
                    catch (Exception)
                    {
                    }
                    Thread.Sleep(PollIntervalMs);
                }
            }
            finally
            {
                _taskbar = null;
                if (_comInitialized)
                {
                    try { CoUninitialize(); } catch (Exception) { }
                    _comInitialized = false;
                }
            }
        }

        private void InitializeCom()
        {
            int hr = CoInitializeEx(IntPtr.Zero, COINIT_APARTMENTTHREADED);
            _comInitialized = hr >= 0;
            try
            {
                Type? type = Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11D0-958A-006097C9A090"));
                if (type == null) return;
                object? instance = Activator.CreateInstance(type);
                if (instance is ITaskbarList list)
                {
                    list.HrInit();
                    _taskbar = list;
                }
            }
            catch (Exception)
            {
                _taskbar = null;
            }
        }

        private void ProcessWindows(DateTime now)
        {
            List<IntPtr> windows = FindCmWindows();
            if (windows.Count == 0)
            {
                _tracked.Clear();
                _hiddenSince = null;
                _hadPending = false;
                ResetPendingTitle();
                return;
            }
            for (int i = _tracked.Count - 1; i >= 0; i--)
            {
                IntPtr key = _tracked.Keys.ElementAt(i);
                if (!windows.Contains(key)) _tracked.Remove(key);
            }

            string title = GetFirstWindowTitle(windows);
            TrackPendingTitle(title);
            ResolveAmbiguousTaskEnds(now, title);
            bool pending = _state.HasPending;
            if (!pending)
            {
                _hadPending = false;
                ResetPendingTitle();
            }
            bool allTransparent = true;
            foreach (IntPtr hwnd in windows)
            {
                bool visible = IsWindowVisible(hwnd);
                bool iconic = IsIconic(hwnd);
                int alpha = GetWindowAlpha(hwnd);
                if (alpha != 0) allTransparent = false;

                ApplyTaskbarStyle(hwnd);
                long tick = Environment.TickCount64;
                if (!_tracked.TryGetValue(hwnd, out WindowTrack? track))
                {
                    track = new WindowTrack();
                    _tracked[hwnd] = track;
                    DeleteTaskbarTab(hwnd);
                    track.LastTaskbarStrip = tick;
                }
                else if (track.Visible != visible || track.Iconic != iconic || tick - track.LastTaskbarStrip >= 1000)
                {
                    DeleteTaskbarTab(hwnd);
                    track.LastTaskbarStrip = tick;
                }
                track.Visible = visible;
                track.Iconic = iconic;

                if (pending)
                {
                    if (alpha == 0) continue;
                    if (!visible || iconic)
                    {
                        ShowWindow(hwnd, iconic ? SW_RESTORE : SW_SHOWNOACTIVATE);
                        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                            SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW | SWP_NOACTIVATE);
                        DeleteTaskbarTab(hwnd);
                        track.LastTaskbarStrip = tick;
                        track.Visible = true;
                        track.Iconic = false;
                    }
                }
                else if (visible)
                {
                    ShowWindow(hwnd, SW_HIDE);
                    track.Visible = false;
                    DeleteTaskbarTab(hwnd);
                    track.LastTaskbarStrip = tick;
                }
            }

            if (pending && allTransparent)
            {
                _hiddenSince ??= now;
                if (now - _hiddenSince.Value >= HiddenGrace)
                {
                    _state.ClearPending();
                    _hadPending = false;
                    ResetPendingTitle();
                    _hiddenSince = null;
                }
            }
            else
            {
                _hiddenSince = null;
            }
        }

        private void TrackPendingTitle(string title)
        {
            if (!_state.HasPending)
            {
                _hadPending = false;
                ResetPendingTitle();
                return;
            }
            if (!_hadPending)
            {
                _hadPending = true;
                _pendingTitle = title;
                _ambiguousSince = null;
                return;
            }
            if (_state.AmbiguousTaskEnds == 0 && title.Length > 0)
            {
                _pendingTitle = title;
            }
            else if (_pendingTitle.Length == 0 && title.Length > 0)
            {
                _pendingTitle = title;
            }
        }

        private void ResolveAmbiguousTaskEnds(DateTime now, string title)
        {
            if (_state.AmbiguousTaskEnds == 0)
            {
                _ambiguousSince = null;
                return;
            }
            if (_pendingTitle.Length > 0 && title.Length > 0
                && !string.Equals(title, _pendingTitle, StringComparison.Ordinal))
            {
                _state.ResolveAmbiguousTaskEnd(pendingEnded: true);
                _ambiguousSince = null;
                if (_state.HasPending) _pendingTitle = title;
                return;
            }
            _ambiguousSince ??= now;
            if (now - _ambiguousSince.Value >= AmbiguousGrace)
            {
                _state.ResolveAmbiguousTaskEnd(pendingEnded: false);
                _ambiguousSince = null;
            }
        }

        private void ResetPendingTitle()
        {
            _pendingTitle = "";
            _ambiguousSince = null;
        }

        private static string GetFirstWindowTitle(List<IntPtr> windows)
        {
            foreach (IntPtr hwnd in windows)
            {
                var title = new StringBuilder(512);
                int length = GetWindowTextW(hwnd, title, title.Capacity);
                if (length > 0) return title.ToString(0, length);
            }
            return "";
        }

        private List<IntPtr> FindCmWindows()
        {
            var result = new List<IntPtr>();
            EnumWindows((hwnd, _) =>
            {
                try
                {
                    var className = new StringBuilder(64);
                    if (GetClassNameW(hwnd, className, className.Capacity) <= 0) return true;
                    if (!string.Equals(className.ToString(), CmWindowClass, StringComparison.Ordinal)) return true;
                    GetWindowThreadProcessId(hwnd, out uint pid);
                    string? imagePath = GetProcessImagePath(pid);
                    if (imagePath == null || !PathsEqual(imagePath, _cmExePath)) return true;
                    string? commandLine = GetProcessCommandLine(pid);
                    if (commandLine == null) return true;
                    string[] args = CommandLine.Split(commandLine);
                    bool isCm = false;
                    foreach (string arg in args)
                    {
                        if (string.Equals(arg, "--cm", StringComparison.OrdinalIgnoreCase))
                        {
                            isCm = true;
                            break;
                        }
                    }
                    if (isCm) result.Add(hwnd);
                }
                catch (Exception)
                {
                }
                return true;
            }, IntPtr.Zero);
            return result;
        }

        private void ApplyTaskbarStyle(IntPtr hwnd)
        {
            long style = GetWindowLongPtrW(hwnd, GWL_EXSTYLE).ToInt64();
            long desired = (style | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
            if (desired != style)
                SetWindowLongPtrW(hwnd, GWL_EXSTYLE, new IntPtr(desired));
        }

        private void DeleteTaskbarTab(IntPtr hwnd)
        {
            ITaskbarList? taskbar = _taskbar;
            if (taskbar == null) return;
            try { taskbar.DeleteTab(hwnd); }
            catch (Exception) { }
        }

        private static int GetWindowAlpha(IntPtr hwnd)
        {
            long style = GetWindowLongPtrW(hwnd, GWL_EXSTYLE).ToInt64();
            if ((style & WS_EX_LAYERED) == 0) return 255;
            if (!GetLayeredWindowAttributes(hwnd, out _, out byte alpha, out uint flags)) return 255;
            return (flags & LWA_ALPHA) != 0 ? alpha : 255;
        }
    }

    private sealed class WindowTrack
    {
        public bool Visible;
        public bool Iconic;
        public long LastTaskbarStrip;
    }

    private static bool IsWatchedProcessAlive(int pid)
    {
        if (pid <= 0) return true;
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (handle == IntPtr.Zero)
            return Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED;
        try
        {
            if (!GetExitCodeProcess(handle, out uint code))
                return Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED;
            return code == STILL_ACTIVE;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static bool PathsEqual(string left, string right)
    {
        try
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string? GetProcessImagePath(uint pid)
    {
        if (pid == 0) return null;
        IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            int size = buffer.Capacity;
            if (!QueryFullProcessImageNameW(process, 0, buffer, ref size)) return null;
            return buffer.ToString(0, size);
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static string? GetProcessCommandLine(uint pid)
    {
        if (pid == 0) return null;
        IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero) return null;
        try
        {
            int size = 1024;
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                int status = NtQueryInformationProcess(process, ProcessCommandLineInformation,
                    buffer, size, out int required);
                if (status == StatusInfoLengthMismatch && required > size)
                {
                    Marshal.FreeHGlobal(buffer);
                    size = required + 16;
                    buffer = Marshal.AllocHGlobal(size);
                    status = NtQueryInformationProcess(process, ProcessCommandLineInformation,
                        buffer, size, out required);
                }
                if (status != 0) return null;
                var value = Marshal.PtrToStructure<UNICODE_STRING>(buffer);
                if (value.Length == 0) return "";
                long offset = value.Buffer.ToInt64() - buffer.ToInt64();
                if (offset < 0 || offset + value.Length > size) return null;
                return Marshal.PtrToStringUni(value.Buffer, value.Length / 2) ?? "";
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    [ComImport]
    [Guid("56FDF342-FD6D-11D0-958A-006097C9A090")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UNICODE_STRING
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassNameW(IntPtr hwnd, StringBuilder name, int maxCount);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLayeredWindowAttributes(IntPtr hwnd,
        out uint colorKey, out byte alpha, out uint flags);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int informationClass,
        IntPtr information, int informationLength, out int returnLength);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags,
        StringBuilder exeName, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access,
        [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, int coInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();
}
